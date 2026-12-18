using System.ComponentModel;
using System.IO;
using System.Security.Cryptography;
using Microsoft.Win32;

namespace PolarUninstallerWpf.Services;

public sealed record DeepLeftoverOutcome(
    bool Removed,
    bool Skipped,
    bool Failed,
    long Bytes,
    IReadOnlyList<string> Messages);

public sealed record DeepLeftoverCandidate(
    string Category,
    string Path,
    long Bytes,
    string Reason,
    bool DefaultSelected,
    Func<CancellationToken, Task<DeepLeftoverOutcome>> Remove,
    Func<bool> Exists);

public sealed record DeepLeftoverResult(
    int Removed,
    int Skipped,
    int Failed,
    long ReclaimedBytes,
    IReadOnlyList<string> RemovedPaths,
    IReadOnlyList<string> SkippedPaths,
    IReadOnlyList<string> FailedPaths,
    IReadOnlyList<string> RemainingPaths,
    IReadOnlyList<string> Messages);

/// <summary>
/// Explicit post-uninstall review scan. It only runs after removal has been
/// verified and never treats a product-name match alone as ownership.
/// Verified settings keys, owned data folders, and remaining files inside a
/// validated original installation root can be reviewed and permanently
/// deleted; personal data is offered but is not selected automatically.
/// </summary>
public sealed class DeepLeftoverService
{
    private const int MaxReviewFiles = 4096;
    private const int MaxReviewDirectories = 2048;
    private const int MaxReviewEntries = 8192;
    private const long MaxHashedReviewFileBytes = 64L * 1024 * 1024;
    private readonly string? backupDirectory;

    public DeepLeftoverService(string? backupDirectory = null) => this.backupDirectory = backupDirectory;

    public async Task<IReadOnlyList<DeepLeftoverCandidate>> ScanAsync(UninstallSnapshot before,
        IReadOnlyList<InstalledProgram> inventory, bool removalVerified, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var results = new List<DeepLeftoverCandidate>();
        var program = before.Program;
        string root = InventoryMerger.NormalizePath(program.Location);
        if (!removalVerified || RiotGameService.IsProtectedComponent(program)) return results;
        if (UninstallVerificationService.AnyExecutablePresent(before.Executables)) return results;
        if (root.Length > 0 && DirectRemovalService.RunningProcesses(root).Count > 0) return results;
        if (root.Length > 0 && inventory.Any(other =>
                UninstallVerificationService.Matches(program, other) &&
                InventoryMerger.NormalizePath(other.Location).Length > 0 &&
                !LeftoverService.EqualPath(other.Location, root) && Directory.Exists(other.Location)))
            return results;

        string product = InstallationPathResolver.NormalizeProduct(program.Name);
        bool ambiguousProduct = product.Length > 0 && inventory.Any(other =>
            !UninstallVerificationService.Matches(program, other) &&
            InstallationPathResolver.NormalizeProduct(other.Name) == product);

        foreach (var record in before.Registry)
        {
            token.ThrowIfCancellationRequested();
            if (!RegistrationExists(record)) continue;
            string display = $"{record.Hive} [{record.View}]\\{record.Path}";
            results.Add(new DeepLeftoverCandidate("Registry", display, 0,
                "Exact pre-uninstall Windows uninstall registration; Registry backup required",
                true, ct => RemoveRegistrationAsync(record, ct), () => RegistrationExistsSafe(record)));
        }

        if (!ambiguousProduct)
        {
            var settings = new Dictionary<string, RegistryCleanupTarget>(StringComparer.OrdinalIgnoreCase);
            IReadOnlyList<RegistryCleanupTarget> fresh;
            try { fresh = await Task.Run(() => RegistryCleanupService.CaptureSettings(program, inventory, token), token); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) when (RemovalEngine.IsItemError(ex)) { fresh = Array.Empty<RegistryCleanupTarget>(); }
            foreach (var target in fresh)
            {
                token.ThrowIfCancellationRequested();
                if (!RegistryCleanupService.Exists(target)) continue;
                settings[SettingsKey(target)] = target;
            }
            if (before.Settings != null)
            {
                foreach (var target in before.Settings)
                {
                    token.ThrowIfCancellationRequested();
                    string key = SettingsKey(target);
                    if (settings.ContainsKey(key) || !RegistryCleanupService.Exists(target)) continue;
                    if (!RegistryCleanupService.MatchesSnapshot(target)) continue;
                    settings[key] = target;
                }
            }
            foreach (var target in settings.Values.OrderBy(item => item.Path, StringComparer.OrdinalIgnoreCase))
            {
                token.ThrowIfCancellationRequested();
                string display = $"{target.Hive} [{target.View}]\\{target.Path}";
                results.Add(new DeepLeftoverCandidate("Settings", display, 0,
                    target.Evidence + "; Registry backup required", true,
                    ct => RemoveSettingsAsync(target, ct), () => RegistryCleanupService.Exists(target)));
            }
        }

        if (!ambiguousProduct)
        {
            IReadOnlyList<OwnedDataFolder> scanned = Array.Empty<OwnedDataFolder>();
            try { scanned = await OwnedDataService.ScanAsync(program, token); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) when (RemovalEngine.IsItemError(ex)) { }
            foreach (var data in before.Data.Concat(scanned)
                         .GroupBy(item => item.Path, StringComparer.OrdinalIgnoreCase)
                         .Select(group => group.OrderByDescending(item => item.Evidence.Length).First()))
            {
                token.ThrowIfCancellationRequested();
                if (!Directory.Exists(data.Path) || IsReparsePoint(data.Path)) continue;
                if (RiotGameService.IsSharedPath(data.Path)) continue;
                if (root.Length > 0 && (PathWithin(data.Path, root) || PathWithin(root, data.Path))) continue;
                var owner = program with
                {
                    Location = data.Path, RequiresOfficialRemoval = false, Identifier = "",
                    Registration = null, Uninstall = "", Source = "Windows"
                };
                try { DirectRemovalService.Validate(owner, inventory); }
                catch (Exception ex) when (RemovalEngine.IsItemError(ex)) { continue; }
                string evidence = string.IsNullOrWhiteSpace(data.Evidence)
                    ? "Verified application-owned data folder; product and publisher evidence matched"
                    : data.Evidence;
                results.Add(new DeepLeftoverCandidate("Owned data", data.Path, data.Bytes, evidence, true,
                    ct => RemoveOwnedDataAsync(owner, inventory, data, ct), () => Directory.Exists(data.Path)));
            }
        }

        if (root.Length > 0 && Directory.Exists(root))
            await AddInstallationRootCandidatesAsync(results, program, root, inventory, token);
        return results;
    }

    public async Task<DeepLeftoverResult> ApplyAsync(IEnumerable<DeepLeftoverCandidate> selected,
        IProgress<string>? progress, CancellationToken token)
    {
        var items = selected
            .GroupBy(candidate => candidate.Category + "|" + candidate.Path, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .ToArray();
        // Files, Registry entries and owned-data folders are removed first so
        // selected parent folders can then be pruned only when truly empty.
        var ordered = items.Where(candidate => !IsFolder(candidate))
            .Concat(items.Where(IsFolder).OrderByDescending(candidate => candidate.Path.Length))
            .ToArray();
        int removed = 0, skipped = 0, failed = 0;
        long bytes = 0;
        var removedPaths = new List<string>();
        var skippedPaths = new List<string>();
        var failedPaths = new List<string>();
        var messages = new List<string>();
        foreach (var candidate in ordered)
        {
            token.ThrowIfCancellationRequested();
            DeepLeftoverOutcome outcome;
            if (!ExistsSafe(candidate))
            {
                outcome = Skipped("Skipped already absent leftover: " + candidate.Path);
            }
            else
            {
                try { outcome = await candidate.Remove(token); }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) when (RemovalEngine.IsItemError(ex) || ex is Win32Exception)
                {
                    outcome = Failed($"Failed to remove leftover: {candidate.Path} ({ex.GetType().Name})");
                }
            }
            token.ThrowIfCancellationRequested();
            messages.AddRange(outcome.Messages);
            if (outcome.Failed)
            {
                failed++;
                failedPaths.Add(candidate.Path);
            }
            else if (outcome.Removed)
            {
                removed++;
                removedPaths.Add(candidate.Path);
                bytes += Math.Max(0, outcome.Bytes);
            }
            else
            {
                skipped++;
                skippedPaths.Add(candidate.Path);
            }
            progress?.Report(candidate.Path);
        }
        var remaining = ordered.Where(ExistsSafe).Select(candidate => candidate.Path)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return new DeepLeftoverResult(removed, skipped, failed, bytes,
            removedPaths, skippedPaths, failedPaths, remaining, messages);
    }

    private async Task AddInstallationRootCandidatesAsync(List<DeepLeftoverCandidate> results,
        InstalledProgram original, string root, IReadOnlyList<InstalledProgram> inventory, CancellationToken token)
    {
        var others = inventory.Where(program => !UninstallVerificationService.Matches(original, program)).ToArray();
        var reviewOwner = original with
        {
            Location = root, RequiresOfficialRemoval = false, Identifier = "",
            Registration = null, Uninstall = "", Source = "Windows"
        };
        try { DirectRemovalService.Validate(reviewOwner, others); }
        catch (Exception ex) when (RemovalEngine.IsItemError(ex)) { return; }
        var otherLocations = others.Select(program => InventoryMerger.NormalizePath(program.Location))
            .Where(path => path.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

        var files = new List<(string Path, long Bytes, DateTime Written, string Hash)>();
        var directories = new List<string> { root };
        var pending = new Stack<string>();
        pending.Push(root);
        int entries = 0;
        while (pending.TryPop(out string? directory))
        {
            token.ThrowIfCancellationRequested();
            if (entries >= MaxReviewEntries || directories.Count > MaxReviewDirectories || files.Count >= MaxReviewFiles) break;
            if (!Directory.Exists(directory) || IsReparsePoint(directory)) continue;
            IEnumerable<FileSystemInfo> children;
            try { children = new DirectoryInfo(directory).EnumerateFileSystemInfos(); }
            catch (Exception ex) when (RemovalEngine.IsItemError(ex)) { continue; }
            foreach (var entry in children)
            {
                token.ThrowIfCancellationRequested();
                if (++entries > MaxReviewEntries) break;
                try
                {
                    if ((entry.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    if (entry is DirectoryInfo child)
                    {
                        if (directories.Count >= MaxReviewDirectories) continue;
                        directories.Add(child.FullName);
                        pending.Push(child.FullName);
                    }
                    else if (entry is FileInfo file)
                    {
                        if (files.Count >= MaxReviewFiles) continue;
                        files.Add((file.FullName, file.Length, file.LastWriteTimeUtc, ""));
                    }
                }
                catch (Exception ex) when (RemovalEngine.IsItemError(ex)) { }
            }
        }

        // Hash independent files in parallel; this is the dominant cost for a
        // large installation. Personal files are never selected for deletion,
        // so they are not hashed at all.
        var reviewed = new (ReviewFile File, bool Personal)?[files.Count];
        await Parallel.ForEachAsync(Enumerable.Range(0, files.Count),
            new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = token },
            async (index, ct) =>
            {
                var item = files[index];
                bool personal = RemovalDataPolicy.Preserve(item.Path, root);
                string hash = "";
                if (!personal && item.Bytes <= MaxHashedReviewFileBytes)
                {
                    try
                    {
                        await using var stream = new FileStream(item.Path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true);
                        hash = Convert.ToHexString(await SHA256.HashDataAsync(stream, ct));
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) when (RemovalEngine.IsItemError(ex)) { return; }
                }
                reviewed[index] = (new ReviewFile(item.Path, item.Bytes, item.Written, hash), personal);
            });
        foreach (var entry in reviewed)
        {
            if (entry is not { } value) continue;
            var fingerprint = value.File;
            results.Add(new DeepLeftoverCandidate(value.Personal ? "Personal data" : "File", fingerprint.Path, fingerprint.Bytes,
                value.Personal
                    ? "Personal settings or data inside the verified installation folder; not selected automatically"
                    : "Remaining file inside the verified installation folder; checked before deletion",
                !value.Personal,
                ct => RemoveReviewFileAsync(fingerprint, root, otherLocations, ct),
                () => File.Exists(fingerprint.Path)));
        }
        foreach (string directory in directories)
        {
            token.ThrowIfCancellationRequested();
            string target = directory;
            results.Add(new DeepLeftoverCandidate("Folder", target, 0,
                "Verified installation folder; removed only when empty", true,
                ct => RemoveEmptyReviewFolderAsync(target, root, otherLocations, ct),
                () => Directory.Exists(target)));
        }
    }

    private async Task<DeepLeftoverOutcome> RemoveRegistrationAsync(RegistryLeftover record, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            var messages = await new LeftoverService(backupDirectory).RemoveAsync(
                new LeftoverReport(Array.Empty<string>(), new[] { record }));
            token.ThrowIfCancellationRequested();
            if (messages.Any(message => message.StartsWith("Removed exact registration", StringComparison.Ordinal)) &&
                !LeftoverService.RegistrationExists(record)) return Removed(0, messages);
            if (!LeftoverService.RegistrationExists(record)) return Skipped(messages);
            return Failed(messages.Count > 0 ? messages : new[] { "Failed to remove uninstall registration: " + record.Path });
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (RemovalEngine.IsItemError(ex) || ex is Win32Exception)
        {
            return Failed($"Failed to remove uninstall registration: {record.Path} ({ex.GetType().Name})");
        }
    }

    private async Task<DeepLeftoverOutcome> RemoveSettingsAsync(RegistryCleanupTarget target, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var result = await RegistryCleanupService.RemoveAsync(new[] { target }, backupDirectory, token);
        token.ThrowIfCancellationRequested();
        if (result.Removed > 0) return Removed(0, result.Messages);
        if (!RegistryCleanupService.Exists(target)) return Skipped(result.Messages);
        return Failed(result.Messages.Count > 0
            ? result.Messages
            : new[] { $"Failed to remove Registry settings key: {target.Path}" });
    }

    private async Task<DeepLeftoverOutcome> RemoveOwnedDataAsync(InstalledProgram owner,
        IReadOnlyList<InstalledProgram> inventory, OwnedDataFolder data, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var result = await new DirectRemovalService().RemoveFilesAsync(owner, inventory, null, token);
        token.ThrowIfCancellationRequested();
        string summary = $"Owned data folder {data.Path}: {result.Removed} files and {result.FoldersRemoved} folders";
        if (!Directory.Exists(data.Path))
            return Removed(result.Bytes, new[] { "Removed owned data folder: " + summary }.Concat(result.Messages));
        var messages = result.Messages.Append("Failed to remove all owned data: " + summary).ToArray();
        return new DeepLeftoverOutcome(false, false, true, result.Bytes, messages);
    }

    private async Task<DeepLeftoverOutcome> RemoveReviewFileAsync(ReviewFile file, string root,
        IReadOnlyList<string> otherLocations, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            ValidateReviewTarget(file.Path, root, otherLocations);
            if (!File.Exists(file.Path)) return Skipped("Skipped already absent file: " + file.Path);
            var attributes = File.GetAttributes(file.Path);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                return Skipped("Skipped link or junction: " + file.Path);
            var info = new FileInfo(file.Path);
            if (info.Length != file.Bytes || info.LastWriteTimeUtc != file.WrittenUtc)
                return Skipped("Skipped changed file: " + file.Path);
            if (file.Hash.Length > 0)
            {
                await using var stream = new FileStream(file.Path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true);
                string current = Convert.ToHexString(await SHA256.HashDataAsync(stream, token));
                if (!current.Equals(file.Hash, StringComparison.Ordinal))
                    return Skipped("Skipped changed file: " + file.Path);
            }
            File.Delete(file.Path);
            BrowserOperationsService.VerifyAbsent(file.Path);
            await FileChangeHub.PublishAsync(new[] { new FileChange(file.Path, true, file.Bytes) });
            return Removed(file.Bytes, "Removed remaining file: " + file.Path);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (RemovalEngine.IsItemError(ex) || ex is Win32Exception)
        {
            return Failed($"Failed to remove file: {file.Path} ({ex.GetType().Name})");
        }
    }

    private async Task<DeepLeftoverOutcome> RemoveEmptyReviewFolderAsync(string directory, string root,
        IReadOnlyList<string> otherLocations, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            ValidateReviewTarget(directory, root, otherLocations);
            if (!Directory.Exists(directory)) return Skipped("Skipped already absent folder: " + directory);
            if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                return Skipped("Skipped link or junction: " + directory);
            if (Directory.EnumerateFileSystemEntries(directory).Any())
                return Skipped("Skipped non-empty folder: " + directory);
            Directory.Delete(directory, false);
            BrowserOperationsService.VerifyAbsent(directory);
            await FileChangeHub.PublishAsync(new[] { new FileChange(directory, true, 0, true) });
            return Removed(0, "Removed empty folder: " + directory);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (RemovalEngine.IsItemError(ex) || ex is Win32Exception)
        {
            return Failed($"Failed to remove empty folder: {directory} ({ex.GetType().Name})");
        }
    }

    private static void ValidateReviewTarget(string target, string root, IReadOnlyList<string> otherLocations)
    {
        RemovalEngine.EnsurePath(target, root);
        foreach (string other in otherLocations)
            if (PathWithin(other, root) || PathWithin(root, other))
                throw new IOException("The installation folder is shared with another installed application.");
    }

    // HKCU and a loaded HKU hive are not redirected between 32/64 views, so one
    // user key must be offered once; HKLM views can hold genuinely separate keys.
    private static string SettingsKey(RegistryCleanupTarget target) =>
        target.Hive is RegistryHive.CurrentUser or RegistryHive.Users
            ? $"{target.Hive}|{target.Path}"
            : $"{target.Hive}|{target.View}|{target.Path}";

    private static bool RegistrationExists(RegistryLeftover record)
    {
        try { return LeftoverService.RegistrationExists(record); }
        catch (Exception ex) when (RemovalEngine.IsItemError(ex)) { return true; }
    }

    private static bool RegistrationExistsSafe(RegistryLeftover record) => RegistrationExists(record);

    private static bool ExistsSafe(DeepLeftoverCandidate candidate)
    {
        try { return candidate.Exists(); }
        catch (Exception ex) when (RemovalEngine.IsItemError(ex)) { return true; }
    }

    private static bool IsFolder(DeepLeftoverCandidate candidate) =>
        candidate.Category.Equals("Folder", StringComparison.OrdinalIgnoreCase);

    private static bool IsReparsePoint(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        catch (Exception ex) when (RemovalEngine.IsItemError(ex)) { return true; }
    }

    private static bool PathWithin(string child, string parent)
    {
        if (string.IsNullOrWhiteSpace(child) || string.IsNullOrWhiteSpace(parent)) return false;
        try
        {
            string full = Path.GetFullPath(child).TrimEnd('\\');
            string root = Path.GetFullPath(parent).TrimEnd('\\');
            return full.Equals(root, StringComparison.OrdinalIgnoreCase) ||
                   full.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (RemovalEngine.IsItemError(ex)) { return true; }
    }

    private static DeepLeftoverOutcome Removed(long bytes, IEnumerable<string> messages) =>
        new(true, false, false, bytes, messages.ToArray());

    private static DeepLeftoverOutcome Removed(long bytes, string message) =>
        new(true, false, false, bytes, new[] { message });

    private static DeepLeftoverOutcome Skipped(string message) =>
        new(false, true, false, 0, new[] { message });

    private static DeepLeftoverOutcome Skipped(IEnumerable<string> messages) =>
        new(false, true, false, 0, messages.ToArray());

    private static DeepLeftoverOutcome Failed(string message) =>
        new(false, false, true, 0, new[] { message });

    private static DeepLeftoverOutcome Failed(IEnumerable<string> messages) =>
        new(false, false, true, 0, messages.ToArray());

    private sealed record ReviewFile(string Path, long Bytes, DateTime WrittenUtc, string Hash);
}
