using System.ComponentModel;
using System.IO;
using System.Text.Json;

namespace PolarUninstallerWpf.Services;

/// <summary>One safely moved item. OriginalPath is the only restore target;
/// StoredPath is inside Polar's own quarantine storage.</summary>
public sealed record QuarantineEntry(
    string Id,
    string OriginalPath,
    string StoredPath,
    bool IsDirectory,
    long Bytes,
    string Category,
    string ProgramName,
    string Reason,
    DateTimeOffset QuarantinedAt,
    bool Restorable = true);

public sealed record QuarantineResult(bool Success, long Bytes, string Message, QuarantineEntry? Entry = null)
{
    public bool Restored { get; init; }
}

/// <summary>
/// Move-instead-of-delete storage for leftover items that can be restored
/// safely. Items are never deleted when the move fails. Registry keys are not
/// handled here; they keep their .reg backup and are reported as not restorable.
/// </summary>
public sealed class QuarantineService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly object gate = new();

    public string Root { get; }
    private string IndexPath => Path.Combine(Root, "index.json");
    private string PayloadRoot => Path.Combine(Root, "payload");

    public QuarantineService(string? root = null)
    {
        string? configured = root;
        if (string.IsNullOrWhiteSpace(configured))
            configured = Environment.GetEnvironmentVariable("POLAR_QUARANTINE_ROOT");
        if (string.IsNullOrWhiteSpace(configured))
            configured = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "PolarUninstallerWPF-Development", "Quarantine");
        Root = Path.GetFullPath(configured);
    }

    public IReadOnlyList<QuarantineEntry> List()
    {
        lock (gate) return ReadIndex().OrderByDescending(entry => entry.QuarantinedAt).ToArray();
    }

    public async Task<QuarantineResult> QuarantineFileAsync(string path, string category, string programName,
        string reason, string? operationId, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string source;
        try { source = Path.GetFullPath(path); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        { return new(false, 0, "Invalid path: " + ex.Message); }
        if (!File.Exists(source)) return new(false, 0, "Skipped already absent file: " + source);
        FileAttributes attributes;
        try { attributes = File.GetAttributes(source); }
        catch (Exception ex) when (RemovalEngine.IsItemError(ex))
        { return Failure("Could not inspect file before quarantine", ex); }
        if ((attributes & FileAttributes.ReparsePoint) != 0)
            return new(false, 0, "Skipped link or junction: " + source);
        if ((attributes & (FileAttributes.ReadOnly | FileAttributes.System)) != 0)
            return new(false, 0, "access denied; read-only or system file was not quarantined: " + source);
        try { DirectRemovalService.ValidateRoot(Path.GetDirectoryName(source)!); }
        catch (Exception ex) when (RemovalEngine.IsItemError(ex))
        { return new(false, 0, "Protected location was not quarantined: " + ex.Message); }
        long length;
        try { length = new FileInfo(source).Length; }
        catch (Exception ex) when (RemovalEngine.IsItemError(ex))
        { return Failure("Could not read file size before quarantine", ex); }

        string id = Guid.NewGuid().ToString("N");
        string directory = Path.Combine(PayloadRoot, id);
        string stored = Path.Combine(directory, Path.GetFileName(source));
        try
        {
            Directory.CreateDirectory(directory);
            token.ThrowIfCancellationRequested();
            File.Move(source, stored);
            if (File.Exists(source) || !File.Exists(stored))
                throw new IOException("The file could not be moved into quarantine safely.");
        }
        catch (OperationCanceledException)
        {
            TryDeleteDirectory(directory);
            throw;
        }
        catch (Exception ex) when (RemovalEngine.IsItemError(ex) || ex is Win32Exception)
        {
            TryDeleteDirectory(directory);
            return Failure("File was not quarantined; it was preserved", ex);
        }

        var entry = new QuarantineEntry(id, source, stored, false, length, category, programName, reason,
            DateTimeOffset.Now);
        lock (gate)
        {
            try
            {
                var entries = ReadIndex();
                entries.Add(entry);
                WriteIndex(entries);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                // Do not leave an untracked item: move it back so it stays restorable and visible.
                try { File.Move(stored, source); TryDeleteDirectory(directory); } catch { }
                return new(false, 0, "Quarantine index could not be written; the file was preserved: " + ex.Message);
            }
        }
        return new(true, length, "Quarantined file: " + source, entry);
    }

    public async Task<QuarantineResult> QuarantineDirectoryAsync(string path, string category, string programName,
        string reason, string? operationId, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string source;
        try { source = Path.GetFullPath(path).TrimEnd('\\'); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        { return new(false, 0, "Invalid path: " + ex.Message); }
        if (!Directory.Exists(source)) return new(false, 0, "Skipped already absent folder: " + source);
        try
        {
            if ((File.GetAttributes(source) & FileAttributes.ReparsePoint) != 0)
                return new(false, 0, "Skipped link or junction: " + source);
            DirectRemovalService.ValidateRoot(source);
        }
        catch (Exception ex) when (RemovalEngine.IsItemError(ex))
        { return new(false, 0, "Protected folder was not quarantined: " + ex.Message); }
        if (Directory.EnumerateFileSystemEntries(source).Any() == false)
        {
            // An empty folder carries no data to quarantine; callers may remove it when allowed.
            return new(false, 0, "Skipped empty folder: " + source);
        }

        string id = Guid.NewGuid().ToString("N");
        string directory = Path.Combine(PayloadRoot, id);
        Directory.CreateDirectory(directory);
        string stored = Path.Combine(directory, Path.GetFileName(source));
        long bytes;
        bool copied = false;
        try
        {
            bool sameVolume = string.Equals(Path.GetPathRoot(source), Path.GetPathRoot(directory), StringComparison.OrdinalIgnoreCase);
            if (sameVolume)
            {
                bytes = Measure(source, token);
                Directory.Move(source, stored);
                if (Directory.Exists(source) || !Directory.Exists(stored))
                    throw new IOException("The folder could not be moved into quarantine safely.");
            }
            else
            {
                bytes = await CopyTreeAsync(source, stored, token);
                copied = true;
                if (Directory.Exists(source)) throw new IOException("Source folder still present after copy.");
            }
        }
        catch (OperationCanceledException)
        {
            if (copied && Directory.Exists(source)) TryDeleteDirectory(directory);
            throw;
        }
        catch (Exception ex) when (RemovalEngine.IsItemError(ex) || ex is Win32Exception)
        {
            if (Directory.Exists(source)) TryDeleteDirectory(directory);
            return Failure("Folder was not quarantined; it was preserved", ex);
        }

        var entry = new QuarantineEntry(id, source, stored, true, bytes, category, programName, reason,
            DateTimeOffset.Now);
        try
        {
            lock (gate)
            {
                var entries = ReadIndex();
                entries.Add(entry);
                WriteIndex(entries);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            if (copied)
            {
                // Cross-volume copy: no source was deleted yet, so discard the copy safely.
                TryDeleteDirectory(directory);
                return new(false, 0, "Quarantine index could not be written; the folder was preserved: " + ex.Message);
            }
            try { Directory.Move(stored, source); TryDeleteDirectory(directory); } catch { }
            return new(false, 0, "Quarantine index could not be written; the folder was preserved: " + ex.Message);
        }

        if (copied)
        {
            // The verified copy is indexed first, so deleting the source can never lose data.
            try
            {
                DeleteSourceTree(source, token);
            }
            catch (Exception ex) when (RemovalEngine.IsItemError(ex))
            {
                return new(false, bytes, "Copied to quarantine (restorable) but the original folder could not be fully cleared: " +
                    RemovalEngine.Reason(ex), entry);
            }
            if (Directory.Exists(source))
                return new(false, bytes, "Copied to quarantine (restorable) but the original folder still exists: " + source, entry);
        }
        return new(true, bytes, "Quarantined folder: " + source, entry);
    }

    public Task<QuarantineResult> RestoreAsync(string id, CancellationToken token = default) => Task.Run(() =>
    {
        token.ThrowIfCancellationRequested();
        lock (gate)
        {
            var entries = ReadIndex();
            var entry = entries.FirstOrDefault(item => item.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            if (entry == null) return new QuarantineResult(false, 0, "Quarantine entry was not found.");
            if (!entry.Restorable) return new QuarantineResult(false, 0, "This item is not restorable; only its backup is available.");
            bool storedExists = entry.IsDirectory ? Directory.Exists(entry.StoredPath) : File.Exists(entry.StoredPath);
            if (!storedExists) return new QuarantineResult(false, 0, "The quarantined copy is missing: " + entry.StoredPath);
            bool originalExists = entry.IsDirectory ? Directory.Exists(entry.OriginalPath) : File.Exists(entry.OriginalPath);
            if (originalExists) return new QuarantineResult(false, 0, "The original path already exists; nothing was overwritten: " + entry.OriginalPath);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(entry.OriginalPath)!);
                if (entry.IsDirectory)
                {
                    bool sameVolume = string.Equals(Path.GetPathRoot(entry.OriginalPath), Path.GetPathRoot(entry.StoredPath), StringComparison.OrdinalIgnoreCase);
                    if (sameVolume || Directory.GetParent(entry.OriginalPath) == null) Directory.Move(entry.StoredPath, entry.OriginalPath);
                    else
                    {
                        CopyTreeAsync(entry.StoredPath, entry.OriginalPath, token).GetAwaiter().GetResult();
                        DeleteSourceTree(entry.StoredPath, token);
                    }
                    if (!Directory.Exists(entry.OriginalPath) || Directory.Exists(entry.StoredPath))
                        throw new IOException("The folder could not be restored completely.");
                }
                else
                {
                    File.Move(entry.StoredPath, entry.OriginalPath);
                    if (!File.Exists(entry.OriginalPath) || File.Exists(entry.StoredPath))
                        throw new IOException("The file could not be restored completely.");
                }
            }
            catch (Exception ex) when (RemovalEngine.IsItemError(ex) || ex is Win32Exception)
            {
                return new QuarantineResult(false, 0, "Restore failed; the quarantined copy was kept: " + RemovalEngine.Reason(ex));
            }
            entries.Remove(entry);
            try { WriteIndex(entries); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                // The item is restored; restoring the index is retried on next change.
                return new QuarantineResult(true, entry.Bytes, "Restored: " + entry.OriginalPath + " (index update pending)") { Restored = true, Entry = entry };
            }
            TryDeleteDirectory(Path.GetDirectoryName(entry.StoredPath) ?? "");
            return new QuarantineResult(true, entry.Bytes, "Restored: " + entry.OriginalPath) { Restored = true, Entry = entry };
        }
    }, token);

    /// <summary>Permanently removes quarantined payloads that are inside Polar's
    /// own storage and clears their index entries. Entries whose stored data
    /// lies outside quarantine storage are never touched and remain listed.</summary>
    public Task<QuarantineResult> EmptyAsync(CancellationToken token = default) => Task.Run(() =>
    {
        token.ThrowIfCancellationRequested();
        lock (gate)
        {
            var entries = ReadIndex();
            if (entries.Count == 0) return new QuarantineResult(true, 0, "Quarantine is already empty.");
            string payloadRoot = Path.GetFullPath(PayloadRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var kept = new List<QuarantineEntry>();
            long clearedBytes = 0;
            int cleared = 0;
            string? firstError = null;
            foreach (var entry in entries)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    if (!string.IsNullOrWhiteSpace(entry.StoredPath))
                    {
                        string stored = Path.GetFullPath(entry.StoredPath);
                        bool insidePayload = stored.StartsWith(payloadRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
                        if (!insidePayload)
                        {
                            kept.Add(entry);
                            firstError ??= "Entry points outside quarantine storage: " + entry.StoredPath;
                            continue;
                        }
                        DeleteStoredEntry(stored);
                        TryDeleteDirectory(Path.GetDirectoryName(stored) ?? "");
                    }
                    cleared++;
                    clearedBytes += Math.Max(0, entry.Bytes);
                }
                catch (Exception ex) when (RemovalEngine.IsItemError(ex) || ex is Win32Exception or NotSupportedException)
                {
                    kept.Add(entry);
                    firstError ??= RemovalEngine.Reason(ex);
                }
            }
            try
            {
                if (kept.Count > 0 || File.Exists(IndexPath)) WriteIndex(kept);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                return new QuarantineResult(false, clearedBytes,
                    "Quarantined payloads were removed but the quarantine index could not be updated: " + ex.Message);
            }
            TryDeleteDirectory(payloadRoot);
            if (kept.Count > 0)
                return new QuarantineResult(false, clearedBytes,
                    "Some quarantined items could not be removed: " + (firstError ?? "unknown error"));
            return new QuarantineResult(true, clearedBytes,
                cleared == 0 ? "Quarantine is already empty." : $"Emptied quarantine: {cleared} item(s) permanently deleted.");
        }
    }, token);

    private void DeleteStoredEntry(string stored)
    {
        if (!File.Exists(stored) && !Directory.Exists(stored)) return;
        var attributes = File.GetAttributes(stored);
        if ((attributes & FileAttributes.Directory) != 0) DeleteTreeNoFollow(stored);
        else File.Delete(stored);
    }

    /// <summary>Deletes an owned quarantine payload tree without traversing
    /// symbolic links or junctions.</summary>
    private static void DeleteTreeNoFollow(string root)
    {
        var attributes = File.GetAttributes(root);
        if ((attributes & FileAttributes.Directory) == 0)
        {
            File.Delete(root);
            return;
        }
        if ((attributes & FileAttributes.ReparsePoint) != 0)
        {
            Directory.Delete(root, false);
            return;
        }
        foreach (string entry in Directory.EnumerateFileSystemEntries(root).ToArray())
        {
            var childAttributes = File.GetAttributes(entry);
            if ((childAttributes & FileAttributes.ReparsePoint) != 0)
            {
                if ((childAttributes & FileAttributes.Directory) != 0) Directory.Delete(entry, false);
                else File.Delete(entry);
            }
            else if ((childAttributes & FileAttributes.Directory) != 0) DeleteTreeNoFollow(entry);
            else File.Delete(entry);
        }
        Directory.Delete(root, false);
    }

    private List<QuarantineEntry> ReadIndex()
    {
        try
        {
            if (!File.Exists(IndexPath)) return new();
            string text = File.ReadAllText(IndexPath);
            return JsonSerializer.Deserialize<List<QuarantineEntry>>(text, JsonOptions) ?? new();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return new();
        }
    }

    private void WriteIndex(List<QuarantineEntry> entries)
    {
        Directory.CreateDirectory(Root);
        AtomicStateFile.Write(IndexPath, JsonSerializer.Serialize(entries, JsonOptions), backup: false);
    }

    private static QuarantineResult Failure(string prefix, Exception ex) =>
        new(false, 0, prefix + ": " + RemovalEngine.Reason(ex));

    private static long Measure(string root, CancellationToken token)
    {
        long bytes = 0;
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.TryPop(out string? directory))
        {
            token.ThrowIfCancellationRequested();
            foreach (string entry in Directory.EnumerateFileSystemEntries(directory))
            {
                token.ThrowIfCancellationRequested();
                var attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0) continue;
                if ((attributes & FileAttributes.Directory) != 0) pending.Push(entry);
                else bytes += new FileInfo(entry).Length;
            }
        }
        return bytes;
    }

    /// <summary>Copies a folder tree without following links. Any unreadable,
    /// linked, read-only or system item aborts the copy before any deletion.</summary>
    private static async Task<long> CopyTreeAsync(string source, string target, CancellationToken token)
    {
        long bytes = 0;
        int files = 0;
        var pending = new Stack<(string From, string To)>();
        pending.Push((source, target));
        while (pending.TryPop(out var pair))
        {
            token.ThrowIfCancellationRequested();
            Directory.CreateDirectory(pair.To);
            foreach (string entry in Directory.EnumerateFileSystemEntries(pair.From))
            {
                token.ThrowIfCancellationRequested();
                string name = Path.GetFileName(entry);
                string destination = Path.Combine(pair.To, name);
                var attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Folder contains a symbolic link or junction and was not quarantined.");
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    pending.Push((entry, destination));
                    continue;
                }
                if ((attributes & (FileAttributes.ReadOnly | FileAttributes.System)) != 0)
                    throw new UnauthorizedAccessException("read-only or system file inside folder was not quarantined");
                await using (var input = new FileStream(entry, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true))
                await using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
                {
                    await input.CopyToAsync(output, token);
                }
                var copied = new FileInfo(destination);
                var original = new FileInfo(entry);
                if (copied.Length != original.Length)
                    throw new IOException("Quarantine copy size verification failed for " + entry);
                bytes += original.Length;
                files++;
            }
        }
        if (files == 0 && bytes == 0 && !Directory.EnumerateFileSystemEntries(source).Any())
            throw new IOException("The folder became empty before it could be quarantined.");
        return bytes;
    }

    private static void DeleteSourceTree(string root, CancellationToken token)
    {
        var directories = new List<string>();
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.TryPop(out string? directory))
        {
            token.ThrowIfCancellationRequested();
            directories.Add(directory);
            foreach (string entry in Directory.EnumerateFileSystemEntries(directory))
            {
                token.ThrowIfCancellationRequested();
                if ((File.GetAttributes(entry) & FileAttributes.Directory) != 0) pending.Push(entry);
                else File.Delete(entry);
            }
        }
        foreach (string directory in directories.OrderByDescending(path => path.Length))
            Directory.Delete(directory, false);
    }

    private static void TryDeleteDirectory(string directory)
    {
        try
        {
            if (directory.Length > 0 && Directory.Exists(directory) && !Directory.EnumerateFileSystemEntries(directory).Any())
                Directory.Delete(directory, false);
        }
        catch (Exception ex) when (RemovalEngine.IsItemError(ex)) { }
    }
}
