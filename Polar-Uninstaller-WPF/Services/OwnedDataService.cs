using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace PolarUninstallerWpf.Services;

public sealed record OwnedDataFolder(string Path, long Bytes, int Skipped, string Evidence = "", bool OtherUserProfile = false);

public static class OwnedDataService
{
    private const int MaxEvidenceDirectories = 32;
    private const int MaxEvidenceFiles = 64;

    public static Task<IReadOnlyList<OwnedDataFolder>> ScanAsync(InstalledProgram program, CancellationToken token) =>
        ScanAsync(program, DefaultRoots(), token, null);

    /// <summary>Default-root scan that reports unreadable roots/profile issues so
    /// callers can label the scan as partial instead of silently incomplete.</summary>
    public static Task<IReadOnlyList<OwnedDataFolder>> ScanAsync(InstalledProgram program, CancellationToken token,
        Action<string>? onIssue) => ScanAsync(program, DefaultRootsWithIssues(onIssue), token, onIssue);

    /// <summary>
    /// Locates application-owned data folders using product and publisher
    /// evidence. A similar folder name alone is never sufficient: either an
    /// executable/DLL inside carries matching product and publisher metadata,
    /// or the folder is the verified publisher\product pair below a data root.
    /// </summary>
    public static Task<IReadOnlyList<OwnedDataFolder>> ScanAsync(InstalledProgram program,
        IEnumerable<string> roots, CancellationToken token, Action<string>? onIssue = null) => Task.Run<IReadOnlyList<OwnedDataFolder>>(async () =>
    {
        token.ThrowIfCancellationRequested();
        var results = new List<OwnedDataFolder>();
        string product = InstallationPathResolver.NormalizeProduct(program.Name);
        string publisherText = program.Publisher?.Trim() ?? "";
        string publisher = InstallationPathResolver.NormalizeProduct(publisherText);
        if (product.Length < 3 || publisher.Length < 3)
        {
            // Without both product and publisher identity there is no safe
            // ownership evidence to claim data folders. That is a quiet
            // not-applicable scan for this program, not a failed check.
            return results;
        }

        string installation = InventoryMerger.NormalizePath(program.Location);
        string currentProfile = Path.TrimEndingDirectorySeparator(Path.GetFullPath(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));
        var candidates = new List<(string Path, bool PublisherProductIdentity)>();
        foreach (string root in roots.Where(path => !string.IsNullOrWhiteSpace(path))
                     .Select(path => Path.GetFullPath(path)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            token.ThrowIfCancellationRequested();
            if (!Directory.Exists(root) || IsReparsePoint(root)) continue;
            // Another user's profile data is always protected and never removed
            // automatically. An unreadable other-profile folder is skipped
            // quietly instead of marking the current user's AppData check partial.
            bool otherProfileRoot = !Within(root, currentProfile) &&
                root.Contains(@"\AppData\", StringComparison.OrdinalIgnoreCase);
            Action<string>? rootIssue = otherProfileRoot ? null : onIssue;
            foreach (string directory in SafeDirectories(root, rootIssue))
            {
                token.ThrowIfCancellationRequested();
                string name = Path.GetFileName(directory);
                string normalized = InstallationPathResolver.NormalizeProduct(name);
                if (normalized == product)
                    candidates.Add((directory, false));
                if (normalized != publisher) continue;
                foreach (string child in SafeDirectories(directory, rootIssue))
                {
                    token.ThrowIfCancellationRequested();
                    if (InstallationPathResolver.NormalizeProduct(Path.GetFileName(child)) == product &&
                        !IsReparsePoint(child))
                        candidates.Add((child, true));
                }
            }
        }

        foreach (var candidate in candidates
                     .GroupBy(item => item.Path, StringComparer.OrdinalIgnoreCase)
                     .Select(group => (Path: group.Key, PublisherProductIdentity: group.Any(item => item.PublisherProductIdentity))))
        {
            token.ThrowIfCancellationRequested();
            string path = candidate.Path;
            if (!Directory.Exists(path) || IsReparsePoint(path)) continue;
            if (installation.Length > 0 && (Within(path, installation) || Within(installation, path))) continue;
            if (RiotGameService.IsSharedPath(path)) continue;
            var evidence = OwnershipEvidence(path, product, publisherText, candidate.PublisherProductIdentity, token);
            if (evidence == null) continue;
            long bytes = 0;
            int skipped = 0;
            try
            {
                var size = await new BrowserOperationsService().SizeAsync(path, token);
                bytes = size.Bytes;
                skipped = size.Skipped;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) when (RemovalEngine.IsItemError(ex)) { }
            bool otherUser = !Within(path, currentProfile) &&
                path.Contains(@"\AppData\", StringComparison.OrdinalIgnoreCase);
            results.Add(new(path, bytes, skipped, evidence, otherUser));
        }
        return results.OrderBy(item => item.Path, StringComparer.OrdinalIgnoreCase).ToArray();
    }, token);

    private static IReadOnlyList<string> DefaultRoots() => DefaultRootsWithIssues(null);

    private static IReadOnlyList<string> DefaultRootsWithIssues(Action<string>? onIssue)
    {
        var roots = new List<string>();
        foreach (var folder in new[]
                 {
                     Environment.SpecialFolder.LocalApplicationData,
                     Environment.SpecialFolder.ApplicationData,
                     Environment.SpecialFolder.CommonApplicationData
                 })
        {
            string path = Environment.GetFolderPath(folder);
            if (path.Length > 0) roots.Add(path);
        }
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (profile.Length > 0)
        {
            string localLow = Path.Combine(profile, "AppData", "LocalLow");
            if (Directory.Exists(localLow)) roots.Add(localLow);
        }
        // Every local profile can hold installation data for a per-user install.
        // Ownership evidence is still required before anything is offered.
        var profiles = AllUserProfiles(onIssue);
        roots.AddRange(ProfileDataRoots(profiles));
        return roots.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    /// <summary>AppData roots of the given user profiles that actually exist.</summary>
    internal static IEnumerable<string> ProfileDataRoots(IEnumerable<string> profiles)
    {
        foreach (string raw in profiles)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            string profile;
            try { profile = Path.GetFullPath(raw); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { continue; }
            if (!Directory.Exists(profile)) continue;
            foreach (string relative in new[] { @"AppData\Local", @"AppData\Roaming", @"AppData\LocalLow" })
            {
                string path = Path.Combine(profile, relative);
                if (Directory.Exists(path)) yield return path;
            }
        }
    }

    /// <summary>Local user profile folders registered in Windows, excluding the
    /// current profile (already covered) and non-profile system entries.</summary>
    private static IEnumerable<string> AllUserProfiles(Action<string>? onIssue = null)
    {
        string current = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var profiles = new List<string>();
        bool readRegistry = false;
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList");
            if (key != null)
            {
                readRegistry = true;
                foreach (string sid in key.GetSubKeyNames())
                {
                    using var entry = key.OpenSubKey(sid);
                    string path = Environment.ExpandEnvironmentVariables(Convert.ToString(entry?.GetValue("ProfileImagePath")) ?? "");
                    if (path.Length == 0 || !Directory.Exists(path)) continue;
                    if (current.Length > 0 && string.Equals(Path.TrimEndingDirectorySeparator(path),
                            Path.TrimEndingDirectorySeparator(current), StringComparison.OrdinalIgnoreCase)) continue;
                    profiles.Add(path);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException)
        {
            readRegistry = false;
            _ = ex;
        }
        if (!readRegistry)
        {
            // Fall back to the actual Users folder so a restricted HKLM view
            // does not mark every AppData check as partial.
            try
            {
                string parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(current))) ?? "";
                if (parent.Length > 0 && Directory.Exists(parent))
                {
                    foreach (string directory in Directory.GetDirectories(parent))
                    {
                        string name = Path.GetFileName(directory);
                        if (name.Equals("Public", StringComparison.OrdinalIgnoreCase) ||
                            name.Equals("Default", StringComparison.OrdinalIgnoreCase) ||
                            name.Equals("Default User", StringComparison.OrdinalIgnoreCase) ||
                            name.Equals("All Users", StringComparison.OrdinalIgnoreCase) ||
                            name.Equals("defaultuser0", StringComparison.OrdinalIgnoreCase)) continue;
                        if (current.Length > 0 && string.Equals(Path.TrimEndingDirectorySeparator(directory),
                                Path.TrimEndingDirectorySeparator(current), StringComparison.OrdinalIgnoreCase)) continue;
                        profiles.Add(directory);
                    }
                }
                else onIssue?.Invoke("Other Windows user profiles could not be enumerated; profile list is unavailable.");
            }
            catch (Exception ex) when (RemovalEngine.IsItemError(ex))
            {
                onIssue?.Invoke("Other Windows user profiles could not be enumerated: " + RemovalEngine.Reason(ex));
            }
        }
        return profiles;
    }

    private static IEnumerable<string> SafeDirectories(string root, Action<string>? onIssue = null)
    {
        string[] directories;
        try { directories = Directory.GetDirectories(root); }
        catch (Exception ex) when (RemovalEngine.IsItemError(ex))
        {
            onIssue?.Invoke("Could not read a data folder near " + root + ": " + RemovalEngine.Reason(ex));
            return Array.Empty<string>();
        }
        return directories;
    }

    private static string? OwnershipEvidence(string path, string product, string publisher,
        bool publisherProductIdentity, CancellationToken token)
    {
        bool metadataSeen = false;
        bool publisherConflict = false;
        var pending = new Stack<(string Path, int Depth)>();
        pending.Push((path, 0));
        int directories = 0, files = 0;
        while (pending.TryPop(out var current))
        {
            token.ThrowIfCancellationRequested();
            if (++directories > MaxEvidenceDirectories) break;
            IEnumerable<string> entries;
            try { entries = Directory.EnumerateFileSystemEntries(current.Path); }
            catch (Exception ex) when (RemovalEngine.IsItemError(ex)) { continue; }
            foreach (string entry in entries)
            {
                token.ThrowIfCancellationRequested();
                if (files >= MaxEvidenceFiles) break;
                try
                {
                    var attributes = File.GetAttributes(entry);
                    if ((attributes & FileAttributes.ReparsePoint) != 0) continue;
                    if ((attributes & FileAttributes.Directory) != 0)
                    {
                        if (current.Depth < 2) pending.Push((entry, current.Depth + 1));
                        continue;
                    }
                    string extension = Path.GetExtension(entry);
                    if (!extension.Equals(".exe", StringComparison.OrdinalIgnoreCase) &&
                        !extension.Equals(".dll", StringComparison.OrdinalIgnoreCase)) continue;
                    files++;
                    var version = FileVersionInfo.GetVersionInfo(entry);
                    string? company = version.CompanyName?.Trim();
                    string productName = InstallationPathResolver.NormalizeProduct(version.ProductName ?? "");
                    if (productName.Length == 0 && string.IsNullOrWhiteSpace(company)) continue;
                    metadataSeen = true;
                    bool productMatch = productName == product;
                    bool publisherMatch = string.Equals(company, publisher, StringComparison.OrdinalIgnoreCase);
                    if (productMatch && publisherMatch)
                        return "Executable product and publisher metadata match the verified application";
                    if (productMatch && !publisherMatch) publisherConflict = true;
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) when (RemovalEngine.IsItemError(ex) || ex is FormatException) { }
            }
        }
        if (publisherProductIdentity && (!metadataSeen || !publisherConflict))
            return "Verified publisher and product folder names match the application identity";
        return null;
    }

    private static bool IsReparsePoint(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        catch (Exception ex) when (RemovalEngine.IsItemError(ex)) { return true; }
    }

    private static bool Within(string child, string parent)
    {
        try
        {
            string full = Path.GetFullPath(child).TrimEnd('\\');
            string root = Path.GetFullPath(parent).TrimEnd('\\');
            return full.Equals(root, StringComparison.OrdinalIgnoreCase) ||
                   full.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (RemovalEngine.IsItemError(ex)) { return true; }
    }
}
