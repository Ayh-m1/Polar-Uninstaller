using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Win32;

namespace PolarUninstallerWpf.Services;

public sealed record StorePackageRemovalResult(bool Removed, int ExitCode, string Error, IReadOnlyList<string> Messages);

/// <summary>One exact MSIX package registration belonging to a Store product row.</summary>
public sealed record StorePackageMember(string FullName, string Location);

/// <summary>A running process whose image is inside a selected Store package folder.</summary>
public sealed record StorePackageProcess(int Id, string Name, string FileName);

/// <summary>
/// Discovers per-user Microsoft Store (MSIX/Appx) packages for the current user
/// and removes only an exact, re-validated package through Windows package
/// management (<c>Remove-AppxPackage</c>). It never deletes package files
/// directly, so Windows package ownership and protections stay authoritative.
/// </summary>
public static class StorePackageService
{
    public const string IdentifierPrefix = "msstore:";
    public const string DirectGameTarget = "polar:msstore-direct";
    public const string SourceName = "Microsoft Store";
    internal const string RepositoryPath = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages";

    private static readonly Regex SafeFullName = new(@"^[A-Za-z0-9._-]{1,256}$", RegexOptions.CultureInvariant);
    private static readonly Regex SafeIdentity = new(@"^[A-Za-z0-9.-]{1,200}$", RegexOptions.CultureInvariant);
    private static readonly Regex SafeFamily = new(@"^[A-Za-z0-9.-]{1,200}_[A-Za-z0-9]{1,40}$", RegexOptions.CultureInvariant);

    // Components, helpers and shared services are not offered as removable apps.
    private static readonly string[] ExcludedIdentities =
    [
        "Microsoft.WindowsStore",
        "Microsoft.StorePurchaseApp",
        "Microsoft.GamingServices",
        "Microsoft.GamingApp",
        "Microsoft.XboxGamingOverlay",
        "Microsoft.XboxGameOverlay",
        "Microsoft.Xbox.TCUI",
        "Microsoft.XboxIdentityProvider",
        "Microsoft.XboxSpeechToTextOverlay",
        "Microsoft.XboxApp",
        "Microsoft.DesktopAppInstaller",
        "Microsoft.SecHealthUI"
    ];

    private static readonly string[] ExcludedIdentityPrefixes =
    [
        "MicrosoftCorporationII.WinAppRuntime",
        "Microsoft.WindowsAppRuntime",
        "MicrosoftCorporationII.QuickAssist",
        "Microsoft.UI.Xaml",
        "Microsoft.VCLibs",
        "Microsoft.NET.Native",
        "MicrosoftWindows."
    ];

    private static readonly string[] StoreGameIdentityTokens =
    [
        "roblox", "minecraft", "solitaire", "seaofthieves", "forza", "halo",
        "gearsofwar", "ageofempires", "flightsimulator", "msflight", "candycrush",
        "amongus", "fallguys", "callofduty", "diablo", "overwatch", "starcraft",
        "warcraft", "hearthstone", "doom", "wolfenstein", "skyrim", "fallout"
    ];

    public static bool IsStorePackage(InstalledProgram? program) =>
        program != null && !string.IsNullOrWhiteSpace(program.Identifier) &&
        program.Identifier.StartsWith(IdentifierPrefix, StringComparison.OrdinalIgnoreCase);

    public static bool IsSafePackageFullName(string? value) => value != null && SafeFullName.IsMatch(value);

    /// <summary>Package family name: identity name + "_" + publisher id.</summary>
    public static string FamilyFromFullName(string fullName)
    {
        if (!IsSafePackageFullName(fullName)) return "";
        int first = fullName.IndexOf('_'), last = fullName.LastIndexOf('_');
        if (first <= 0 || last <= first || last == fullName.Length - 1) return "";
        string family = fullName[..first] + "_" + fullName[(last + 1)..];
        return SafeFamily.IsMatch(family) ? family : "";
    }

    public static bool IsSafePackageFamily(string? value) => value != null && SafeFamily.IsMatch(value);

    public static string FamilyOf(InstalledProgram program) =>
        IsStorePackage(program) ? program.Identifier![IdentifierPrefix.Length..] : "";

    /// <summary>
    /// Exact, syntactically validated package families represented by this row's
    /// verified package targets. Grouped Store rows may contain side-by-side
    /// packages from more than one family, so every exact target family is
    /// returned; unsafe or unparseable names are never included.
    /// </summary>
    public static IReadOnlyList<string> VerifiedFamilies(InstalledProgram program)
    {
        if (!IsStorePackage(program)) return Array.Empty<string>();
        string representative = FamilyOf(program);
        // An unsafe or unparseable representative family invalidates the whole
        // row; member full names must never rescue a malformed identity.
        if (!IsSafePackageFamily(representative)) return Array.Empty<string>();
        var families = new List<string>();
        void AddFamily(string? family)
        {
            if (IsSafePackageFamily(family) &&
                !families.Contains(family!, StringComparer.OrdinalIgnoreCase))
                families.Add(family!);
        }
        if (IsSafePackageFamily(representative) &&
            IsSafePackageFullName(program.PackageFullName) &&
            FamilyFromFullName(program.PackageFullName).Equals(representative, StringComparison.OrdinalIgnoreCase))
            AddFamily(representative);
        foreach (var member in program.StorePackages)
        {
            if (!IsSafePackageFullName(member.FullName)) continue;
            AddFamily(FamilyFromFullName(member.FullName));
        }
        return families.ToArray();
    }

    /// <summary>True only when verified Store game evidence exists for the package.</summary>
    public static bool IsVerifiedGame(InstalledProgram program)
    {
        if (!IsStorePackage(program)) return false;
        string family = FamilyOf(program);
        int split = family.LastIndexOf('_');
        string identity = (split > 0 ? family[..split] : family).ToLowerInvariant();
        string name = (program.Name ?? "").Trim().ToLowerInvariant();
        string publisher = (program.Publisher ?? "").Trim().ToLowerInvariant();
        // Editors, creators, runtimes and vendor tools are never games, even
        // when they share a game publisher's brand.
        if (new[] { "studio", "creator", "uninstaller", "redistributable", "runtime", "helper", "sdk", "driver" }
            .Any(token => name.Contains(token, StringComparison.Ordinal) || identity.Contains(token, StringComparison.Ordinal)))
            return false;

        // osu! (lazer): osu!/ppy package identity and ppy Pty Ltd publisher.
        if (publisher.Contains("ppy pty", StringComparison.Ordinal) || publisher.Equals("ppy", StringComparison.Ordinal) ||
            name == "osu!" || name.StartsWith("osu! ", StringComparison.Ordinal) ||
            identity.StartsWith("osu.", StringComparison.Ordinal) || identity.StartsWith("ppy.osu", StringComparison.Ordinal) ||
            identity.Contains(".osu", StringComparison.Ordinal))
            return true;
        if (publisher.Contains("roblox corporation", StringComparison.Ordinal) ||
            identity.Contains("roblox", StringComparison.Ordinal) || name.Contains("roblox", StringComparison.Ordinal))
            return true;
        if (StoreGameIdentityTokens.Any(token => identity.Contains(token, StringComparison.Ordinal) ||
                name.Contains(token, StringComparison.Ordinal)))
            return true;
        if (publisher.Contains("xbox game studios", StringComparison.Ordinal) &&
            (name.Contains("game", StringComparison.Ordinal) || name.Contains("edition", StringComparison.Ordinal)))
            return true;
        return false;
    }

    /// <summary>Reads per-user Store packages without touching package files.</summary>
    public static Task<IReadOnlyList<InstalledProgram>> GetInstalledAsync(CancellationToken token = default) =>
        Task.Run<IReadOnlyList<InstalledProgram>>(() => GetInstalled(token), token);

    public static IReadOnlyList<InstalledProgram> GetInstalled(CancellationToken token = default) =>
        GroupInstalledPackages(ReadInstalledPackages(token));

    /// <summary>
    /// Groups genuine side-by-side registrations of the same Store product
    /// (same display name and publisher, such as old and new Claude or Roblox
    /// packages) into one row while keeping every exact package target for
    /// verified removal.
    /// </summary>
    public static IReadOnlyList<InstalledProgram> GroupInstalledPackages(IReadOnlyList<InstalledProgram> packages)
    {
        var result = new List<InstalledProgram>();
        var storeGroups = new List<List<InstalledProgram>>();
        foreach (var package in packages)
        {
            if (!IsStorePackage(package)) { result.Add(package); continue; }
            string name = (package.Name ?? "").Trim();
            string publisher = (package.Publisher ?? "").Trim();
            List<InstalledProgram>? group = null;
            if (name.Length > 0 && publisher.Length > 0)
                group = storeGroups.FirstOrDefault(candidate =>
                    string.Equals((candidate[0].Name ?? "").Trim(), name, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals((candidate[0].Publisher ?? "").Trim(), publisher, StringComparison.OrdinalIgnoreCase));
            if (group == null) { group = new List<InstalledProgram>(); storeGroups.Add(group); }
            group.Add(package);
        }
        foreach (var group in storeGroups)
        {
            var members = group
                .GroupBy(item => item.PackageFullName, StringComparer.OrdinalIgnoreCase)
                .Select(duplicates => duplicates.First())
                .OrderByDescending(item => item, Comparer<InstalledProgram>.Create((a, b) => CompareVersion(a.Version, b.Version)))
                .ThenBy(item => item.PackageFullName, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            var representative = members[0];
            result.Add(representative with
            {
                StorePackages = members.Select(member => new StorePackageMember(member.PackageFullName, member.Location)).ToArray()
            });
        }
        return result
            .OrderBy(program => program.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(program => program.Identifier, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static int CompareVersion(string? left, string? right)
    {
        string a = (left ?? "").Trim(), b = (right ?? "").Trim();
        if (Version.TryParse(a, out var first) && Version.TryParse(b, out var second))
            return first.CompareTo(second);
        return string.Compare(a, b, StringComparison.OrdinalIgnoreCase);
    }

    internal static IReadOnlyList<InstalledProgram> ReadInstalledPackages(CancellationToken token = default)
    {
        var result = new List<InstalledProgram>();
        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (programFiles.Length == 0) return result;
        string windowsApps = Path.TrimEndingDirectorySeparator(Path.Combine(programFiles, "WindowsApps"));
        try
        {
            using var repository = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Default).OpenSubKey(RepositoryPath);
            if (repository == null) return result;
            foreach (string fullName in repository.GetSubKeyNames())
            {
                token.ThrowIfCancellationRequested();
                if (!IsSafePackageFullName(fullName)) continue;
                try
                {
                    using var package = repository.OpenSubKey(fullName);
                    string root = (Convert.ToString(package?.GetValue("PackageRootFolder")) ?? "").Trim();
                    if (root.Length == 0 || !Path.IsPathFullyQualified(root)) continue;
                    string normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
                    if (!normalized.StartsWith(windowsApps + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue;
                    string registryName = Convert.ToString(package?.GetValue("DisplayName")) ?? "";
                    var program = ReadPackage(fullName, normalized, registryName);
                    if (program != null) result.Add(program);
                }
                catch (Exception ex) when (ReadFailure(ex) || ex is XmlException) { }
            }
        }
        catch (Exception ex) when (ReadFailure(ex)) { }
        return result.OrderBy(program => program.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    /// <summary>
    /// Builds one Store entry from its manifest. Package identity, the package
    /// root and the exact manifest identity must all agree; hidden helper
    /// packages, frameworks and resource packages are skipped.
    /// </summary>
    public static InstalledProgram? ReadPackage(string fullName, string root, string? registryDisplayName)
    {
        if (!IsSafePackageFullName(fullName) || !Path.IsPathFullyQualified(root) || !Directory.Exists(root)) return null;
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        string manifest = Path.Combine(root, "AppxManifest.xml");
        if (!File.Exists(manifest)) return null;

        XDocument xml;
        try
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                IgnoreComments = true,
                IgnoreProcessingInstructions = true,
                MaxCharactersInDocument = 2 * 1024 * 1024
            };
            using var stream = new FileStream(manifest, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 16 * 1024, FileOptions.SequentialScan);
            using var reader = XmlReader.Create(stream, settings);
            xml = XDocument.Load(reader);
        }
        catch (Exception ex) when (ReadFailure(ex) || ex is XmlException) { return null; }

        var package = xml.Root;
        if (package == null || package.Name.LocalName != "Package") return null;
        var identity = package.Elements().FirstOrDefault(element => element.Name.LocalName == "Identity");
        string identityName = identity?.Attribute("Name")?.Value?.Trim() ?? "";
        string version = identity?.Attribute("Version")?.Value?.Trim() ?? "";
        if (identityName.Length == 0 || version.Length == 0 || !SafeIdentity.IsMatch(identityName)) return null;
        // The full name is Name_Version_Architecture_ResourceId_PublisherId.
        // Name and Version must match the manifest identity exactly; the family
        // is always Name_PublisherId and must survive parsing.
        string expectedPrefix = identityName + "_" + version + "_";
        if (!fullName.StartsWith(expectedPrefix, StringComparison.OrdinalIgnoreCase)) return null;
        if (IsExcludedIdentity(identityName)) return null;

        var properties = package.Elements().FirstOrDefault(element => element.Name.LocalName == "Properties");
        if (properties == null) return null;
        string Property(string local) => properties.Elements().FirstOrDefault(element => element.Name.LocalName == local)?.Value?.Trim() ?? "";
        if (Property("Framework").Equals("true", StringComparison.OrdinalIgnoreCase) ||
            Property("ResourcePackage").Equals("true", StringComparison.OrdinalIgnoreCase))
            return null;

        var applications = package.Elements().Where(element => element.Name.LocalName == "Applications")
            .SelectMany(element => element.Elements().Where(child => child.Name.LocalName == "Application")).ToArray();
        if (applications.Length == 0) return null;
        bool listed = false;
        foreach (var application in applications)
        {
            var visuals = application.Elements().FirstOrDefault(element => element.Name.LocalName == "VisualElements");
            if (visuals == null) continue;
            string entry = visuals.Attribute("AppListEntry")?.Value?.Trim() ?? "";
            if (!entry.Equals("none", StringComparison.OrdinalIgnoreCase)) { listed = true; break; }
        }
        if (!listed) return null;

        string displayName = ResolveDisplayName(Property("DisplayName"), registryDisplayName);
        string name = CleanText(displayName, 200);
        if (name.Length == 0) return null;
        string publisher = CleanText(Property("PublisherDisplayName"), 160);
        string family = FamilyFromFullName(fullName);
        if (family.Length == 0) return null;

        string iconPath = "";
        string logo = Property("Logo");
        if (logo.Length > 0)
        {
            try
            {
                string resolved = Path.GetFullPath(Path.Combine(root, logo.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar)));
                if (StorageCacheUpdates.Within(resolved, root) && File.Exists(resolved)) iconPath = resolved;
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { }
        }

        return new InstalledProgram(name, publisher, version, root, iconPath, null, "", SourceName,
            IdentifierPrefix + family, null, null, RequiresOfficialRemoval: true)
        {
            PackageFullName = fullName,
            StorePackages = new[] { new StorePackageMember(fullName, root) }
        };
    }

    internal static bool IsExcludedIdentity(string identityName) =>
        ExcludedIdentities.Any(item => item.Equals(identityName, StringComparison.OrdinalIgnoreCase)) ||
        ExcludedIdentityPrefixes.Any(prefix => identityName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

    private static string ResolveDisplayName(string? manifestName, string? registryName)
    {
        static bool Usable(string? value) => !string.IsNullOrWhiteSpace(value) &&
            !value.TrimStart().StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase);
        if (Usable(manifestName)) return manifestName!.Trim();
        if (Usable(registryName)) return registryName!.Trim();
        return "";
    }

    private static string CleanText(string? value, int maximum)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        var builder = new StringBuilder();
        bool pendingSpace = false;
        foreach (char character in value.Trim())
        {
            if (char.IsWhiteSpace(character) || char.IsControl(character)) { pendingSpace = builder.Length > 0; continue; }
            if (pendingSpace && builder.Length > 0) builder.Append(' ');
            pendingSpace = false;
            builder.Append(character);
            if (builder.Length >= maximum) break;
        }
        return builder.ToString().Trim();
    }

    /// <summary>Exact package registration check; read failures count as present.</summary>
    public static bool IsPackageRegistered(string fullName, string? expectedRoot = null)
    {
        if (!IsSafePackageFullName(fullName)) return false;
        try
        {
            using var key = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Default).OpenSubKey(RepositoryPath + "\\" + fullName);
            if (key == null) return false;
            if (expectedRoot == null) return true;
            string root = (Convert.ToString(key.GetValue("PackageRootFolder")) ?? "").Trim();
            if (root.Length == 0 || expectedRoot.Length == 0) return false;
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(root))
                .Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(expectedRoot)), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ReadFailure(ex) || ex is NotSupportedException or PathTooLongException)
        {
            // Unknown state is treated as still present so removal is never confirmed from a read failure.
            return true;
        }
    }

    /// <summary>Validated package folders represented by one Store product row.</summary>
    internal static string[] PackageRoots(InstalledProgram live)
    {
        if (!IsStorePackage(live)) return Array.Empty<string>();
        var members = live.StorePackages.Count > 0
            ? live.StorePackages
            : new[] { new StorePackageMember(live.PackageFullName, live.Location) };
        string windowsApps = Path.TrimEndingDirectorySeparator(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps"));
        var roots = new List<string>();
        foreach (var member in members)
        {
            if (!IsSafePackageFullName(member.FullName) || string.IsNullOrWhiteSpace(member.Location) ||
                !Path.IsPathFullyQualified(member.Location)) continue;
            try
            {
                string normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(member.Location));
                string? volumeRoot = Path.GetPathRoot(normalized);
                if (normalized.Length == 0 ||
                    string.Equals(normalized, volumeRoot, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(normalized.TrimEnd(Path.DirectorySeparatorChar), windowsApps, StringComparison.OrdinalIgnoreCase)) continue;
                if (!roots.Contains(normalized, StringComparer.OrdinalIgnoreCase)) roots.Add(normalized);
            }
            catch (Exception ex) when (ReadFailure(ex)) { }
        }
        return roots.ToArray();
    }

    private static bool IsWithinRoot(string file, string root)
    {
        try
        {
            string normalized = Path.GetFullPath(file);
            return normalized.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ReadFailure(ex)) { return false; }
    }

    /// <summary>
    /// Lists processes whose live executable path is inside one of the exact
    /// package folders. Processes outside the package are never reported.
    /// </summary>
    public static IReadOnlyList<StorePackageProcess> FindRunningProcesses(InstalledProgram live)
    {
        var roots = PackageRoots(live);
        if (roots.Length == 0) return Array.Empty<StorePackageProcess>();
        var result = new List<StorePackageProcess>();
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    string? file = process.MainModule?.FileName;
                    if (string.IsNullOrEmpty(file) || !roots.Any(root => IsWithinRoot(file, root))) continue;
                    result.Add(new StorePackageProcess(process.Id, process.ProcessName, Path.GetFullPath(file)));
                }
                catch (Exception ex) when (ReadFailure(ex)) { }
            }
        }
        return result.OrderBy(item => item.Id).ToArray();
    }

    /// <summary>
    /// Closes only the supplied processes after re-checking that each live image
    /// still belongs to the selected Store package. The UI asks the user first.
    /// </summary>
    public static async Task<IReadOnlyList<string>> CloseRunningProcessesAsync(InstalledProgram live,
        IReadOnlyList<StorePackageProcess> processes, CancellationToken token = default)
    {
        var roots = PackageRoots(live);
        var messages = new List<string>();
        if (roots.Length == 0)
            return new[] { "No running processes were closed because the Store package folder could not be validated." };
        foreach (var item in processes.GroupBy(entry => entry.Id).Select(group => group.First()))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                using var process = Process.GetProcessById(item.Id);
                if (process.HasExited) continue;
                string? image = process.MainModule?.FileName;
                if (string.IsNullOrEmpty(image) || !roots.Any(root => IsWithinRoot(image, root)))
                {
                    messages.Add("Skipped a process that no longer belongs to the selected Store package: " +
                        item.Name + " (" + item.Id + ")");
                    continue;
                }
                bool closed = await CloseProcessAsync(process, token).ConfigureAwait(false);
                messages.Add(closed
                    ? "Closed running app process: " + item.Name + " (" + item.Id + ")"
                    : "Could not close the running app process: " + item.Name + " (" + item.Id + "). Close the app manually and retry.");
            }
            catch (ArgumentException) { /* The process already exited. */ }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException)
            {
                messages.Add("Could not close the running app process: " + item.Name + " (" + item.Id + "). Close the app manually and retry.");
            }
        }
        return messages;
    }

    private static async Task<bool> CloseProcessAsync(Process process, CancellationToken token)
    {
        if (process.HasExited) return true;
        if (process.CloseMainWindow())
        {
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(token);
            wait.CancelAfter(TimeSpan.FromSeconds(4));
            try
            {
                await process.WaitForExitAsync(wait.Token).ConfigureAwait(false);
                return true;
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
            token.ThrowIfCancellationRequested();
        }
        if (process.HasExited) return true;
        try
        {
            process.Kill();
            await process.WaitForExitAsync(token).ConfigureAwait(false);
            return true;
        }
        catch (InvalidOperationException) { return process.HasExited; }
    }

    /// <summary>
    /// Removes one exact Store package for the current user through
    /// <c>Remove-AppxPackage</c> and confirms its registration is gone.
    /// </summary>
    public static async Task<StorePackageRemovalResult> RemoveAsync(InstalledProgram requested,
        IReadOnlyList<InstalledProgram> inventory, IProgress<string>? progress, CancellationToken token)
    {
        static StorePackageRemovalResult Blocked(string message) =>
            new(false, -1, message, new[] { "Microsoft Store removal blocked: " + message });

        if (!IsStorePackage(requested)) return Blocked("This is not a Microsoft Store package.");
        var live = inventory.FirstOrDefault(item => IsStorePackage(item) &&
            string.Equals(item.Identifier, requested.Identifier, StringComparison.OrdinalIgnoreCase));
        if (live == null || !IsSafePackageFullName(live.PackageFullName))
            return Blocked("The package registration is no longer present in the current inventory. Refresh before retrying.");
        if (!FamilyFromFullName(live.PackageFullName).Equals(FamilyOf(live), StringComparison.OrdinalIgnoreCase))
            return Blocked("The package identity did not match its installed family.");
        var targets = (live.StorePackages.Count > 0
                ? live.StorePackages
                : new[] { new StorePackageMember(live.PackageFullName, live.Location) })
            .Where(target => IsSafePackageFullName(target.FullName))
            .GroupBy(target => target.FullName, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .ToArray();
        if (targets.Length == 0 ||
            !targets.Any(target => string.Equals(target.FullName, live.PackageFullName, StringComparison.OrdinalIgnoreCase)))
            return Blocked("The package identity did not match its installed family.");
        foreach (var target in targets)
        {
            if (FamilyFromFullName(target.FullName).Length == 0 ||
                !IsPackageRegistered(target.FullName, target.Location))
                return Blocked("The package registration changed or its folder no longer matches. Refresh before retrying.");
        }
        token.ThrowIfCancellationRequested();
        if (FindRunningProcesses(live).Count > 0)
            return Blocked("Close the running app first; it may still be using the package. No changes were made.");

        progress?.Report(live.Name);
        var completed = new List<string>();
        foreach (var target in targets)
        {
            string script;
            try { script = BuildRemovalScript(target.FullName); }
            catch (ArgumentException) { return Blocked("The exact package name is not valid for Windows package management."); }
            var run = await RunPowerShellAsync(script, token).ConfigureAwait(false);
            if (run.ExitCode != 0)
            {
                string detail = CleanError(run.Error.Length > 0 ? run.Error : run.Output);
                completed.Add("Remove-AppxPackage failed (exit " + run.ExitCode + "): " +
                    (detail.Length > 0 ? detail : "no diagnostic output") + " (" + target.FullName + ")");
                return new(false, run.ExitCode, detail, completed);
            }

            // Windows may finish unregistering the package asynchronously. Confirm
            // this exact registration disappears before moving to the next one.
            bool gone = false;
            for (int attempt = 0; attempt < 30; attempt++)
            {
                if (!IsPackageRegistered(target.FullName)) { gone = true; break; }
                await Task.Delay(300, token).ConfigureAwait(false);
            }
            if (!gone)
            {
                completed.Add("Package registration still present after Remove-AppxPackage: " + target.FullName);
                return new(false, run.ExitCode, "Package registration still present after Remove-AppxPackage.", completed);
            }
            completed.Add("Removed Microsoft Store package: " + live.Name + " (" + target.FullName + ")");
        }
        return new(true, 0, "", completed);
    }

    internal static string BuildRemovalScript(string fullName)
    {
        if (!IsSafePackageFullName(fullName))
            throw new ArgumentException("The package full name contains unsafe characters.", nameof(fullName));
        return "$ErrorActionPreference='Stop'; Remove-AppxPackage -Package '" + fullName + "'; exit 0";
    }

    private static string CleanError(string value)
    {
        string cleaned = CleanText(value, 300);
        return cleaned.Length > 0 ? cleaned : "";
    }

    private static async Task<(int ExitCode, string Output, string Error)> RunPowerShellAsync(string script, CancellationToken token)
    {
        string system = Environment.GetFolderPath(Environment.SpecialFolder.System);
        string executable = Path.Combine(system, @"WindowsPowerShell\v1.0\powershell.exe");
        if (!File.Exists(executable)) executable = "powershell.exe";
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (string argument in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", script })
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Windows PowerShell could not be started.");
        var output = process.StandardOutput.ReadToEndAsync(token);
        var error = process.StandardError.ReadToEndAsync(token);
        try
        {
            await process.WaitForExitAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(true); } catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException) { }
            throw;
        }
        string stdout = await output.ConfigureAwait(false);
        string stderr = await error.ConfigureAwait(false);
        return (process.ExitCode, stdout.Trim(), stderr.Trim());
    }

    private static bool ReadFailure(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or SecurityException or ArgumentException or InvalidOperationException or Win32Exception or NotSupportedException or PathTooLongException;
}
