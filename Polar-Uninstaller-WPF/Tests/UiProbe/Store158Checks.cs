using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using PolarUninstallerWpf;
using PolarUninstallerWpf.Services;
using Path = System.IO.Path;

internal static partial class Parts146Checks
{
    internal static int RunStore158()
    {
        Setup("Store158");
        try
        {
            try { ReleaseNotes158Checks(); }
            catch (Exception ex) { Check(false, "v1.0.158 release-note checks threw: " + ex); }
            try { Identity158Checks(); }
            catch (Exception ex) { Check(false, "Store package identity checks threw: " + ex); }
            try { Manifest158Checks(); }
            catch (Exception ex) { Check(false, "Store manifest checks threw: " + ex); }
            try { Duplicate158Checks(); }
            catch (Exception ex) { Check(false, "Store duplicate checks threw: " + ex); }
            try { Inventory158Checks(); }
            catch (Exception ex) { Check(false, "Store inventory checks threw: " + ex); }
            try { RemovalSafety158ChecksAsync().GetAwaiter().GetResult(); }
            catch (Exception ex) { Check(false, "Store removal-safety checks threw: " + ex); }
            try { RunningProcess158ChecksAsync().GetAwaiter().GetResult(); }
            catch (Exception ex) { Check(false, "Store running-process checks threw: " + ex); }
            try { Discovery158Checks(); }
            catch (Exception ex) { Check(false, "Store discovery checks threw: " + ex); }
            try { DeepView158Checks(); }
            catch (Exception ex) { Check(false, "Store Deep Uninstaller view checks threw: " + ex); }
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
        return Finish("Store158");
    }

    private static void ReleaseNotes158Checks()
    {
        var english = ReleaseNotesService.LoadCurrent(false);
        var arabic = ReleaseNotesService.LoadCurrent(true);
        Check(AppInfo.Version == "1.1.3" && english?.Version == "1.1.3" && arabic?.Version == "1.1.3" &&
              english?.Entries.Count == 3 && arabic?.Entries.Count == 3,
            "Version is v1.1.3 and both bilingual release-note entries are embedded");
        Check(!UpdateNoticeService.ShouldShow("1.0.160", "1.1.0", true) &&
              !UpdateNoticeService.ShouldShow(null, "1.1.0", true) &&
              !UpdateNoticeService.ShouldShow("1.1.0", "1.1.1", true) &&
              !UpdateNoticeService.ShouldShow(null, "1.1.1", true) &&
              !UpdateNoticeService.ShouldShow("1.1.1", "1.1.2", true) &&
              !UpdateNoticeService.ShouldShow(null, "1.1.2", true) &&
              !UpdateNoticeService.ShouldShow("1.1.2", "1.1.3", true) &&
              !UpdateNoticeService.ShouldShow(null, "1.1.3", true) &&
              UpdateNoticeService.ShouldShow("1.0.155", "1.0.156", true),
            "The one-time important update notice is suppressed for v1.1.0, v1.1.1, v1.1.2 and v1.1.3 only");
        var storeEnglish = ReleaseNotesService.FindCurrent(ReleaseNotesService.Load(false), "1.0.158");
        var storeArabic = ReleaseNotesService.FindCurrent(ReleaseNotesService.Load(true), "1.0.158");
        Check(storeEnglish?.Entries.Any(entry => entry.Contains("Microsoft Store", StringComparison.Ordinal) &&
                  entry.Contains("Roblox", StringComparison.Ordinal) && entry.Contains("osu!", StringComparison.Ordinal)) == true &&
              storeEnglish?.Entries.Any(entry => entry.Contains("Claude", StringComparison.Ordinal) &&
                  entry.Contains("removed together", StringComparison.Ordinal)) == true &&
              storeArabic?.Entries.Any(entry => entry.Contains("Microsoft Store", StringComparison.Ordinal) &&
                  entry.Contains("Roblox", StringComparison.Ordinal) && entry.Contains("osu!", StringComparison.Ordinal)) == true &&
              storeArabic?.Entries.Any(entry => entry.Contains("Claude", StringComparison.Ordinal) &&
                  entry.Contains("مدخل واحد", StringComparison.Ordinal)) == true &&
              storeEnglish?.Entries.Any(entry => entry.Contains("closes the app automatically", StringComparison.Ordinal)) == true &&
              storeArabic?.Entries.Any(entry => entry.Contains("يغلق Polar التطبيق تلقائيًا", StringComparison.Ordinal)) == true,
            "The v1.0.158 release notes document Microsoft Store support, duplicate-product grouping and automatic app closing");
    }

    private static void Identity158Checks()
    {
        string location = Path.Combine(root, "identity");
        var roblox = new InstalledProgram("Roblox", "Roblox Corporation", "2.699.877.0", location,
            "", null, "", "Microsoft Store", "msstore:ROBLOXCORPORATION.ROBLOX_55nm5eh3cm0pr");
        var steam = new InstalledProgram("Steam", "Valve", "1", location, "", null, "", "Steam", "steam:123");
        Check(StorePackageService.IsStorePackage(roblox) && !StorePackageService.IsStorePackage(steam) &&
              !StorePackageService.IsStorePackage(null),
            "Only msstore identifiers are treated as Microsoft Store packages");
        Check(StorePackageService.FamilyOf(roblox) == "ROBLOXCORPORATION.ROBLOX_55nm5eh3cm0pr",
            "Package family is read from the msstore identifier");
        string full = "ROBLOXCORPORATION.ROBLOX_2.699.877.0_x64__55nm5eh3cm0pr";
        Check(StorePackageService.IsSafePackageFullName(full) &&
              StorePackageService.FamilyFromFullName(full) == "ROBLOXCORPORATION.ROBLOX_55nm5eh3cm0pr",
            "Package full name yields the exact package family");
        Check(StorePackageService.FamilyFromFullName("Microsoft.XboxSpeechToTextOverlay_1.97.17002.0_neutral_split.scale-125_8wekyb3d8bbwe") ==
              "Microsoft.XboxSpeechToTextOverlay_8wekyb3d8bbwe",
            "Resource package full names keep the publisher suffix as family");
        Check(StorePackageService.FamilyFromFullName("Invalid") == "" &&
              StorePackageService.FamilyFromFullName("_1.0.0.0_x64__pub") == "" &&
              StorePackageService.FamilyFromFullName(full + "'") == "",
            "Malformed package full names have no family");

        foreach (string unsafeName in new[]
                 {
                     "", " ", full + "'", full + "\"", full + "; calc", full + "`n", full + "\nRemove-Item x",
                     full + "\0", full + "/../x", full.Replace("_", " _"), new string('A', 257)
                 })
            Check(!StorePackageService.IsSafePackageFullName(unsafeName) &&
                  StorePackageService.FamilyFromFullName(unsafeName) == "",
                "Unsafe package full name rejected: " + (unsafeName.Length > 40 ? unsafeName[..40] : unsafeName));

        var build = typeof(StorePackageService).GetMethod("BuildRemovalScript",
            BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        Check(build != null, "Removal script builder exists for argument-safety verification");
        if (build != null)
        {
            string script = (string)build.Invoke(null, new object[] { full })!;
            Check(script == "$ErrorActionPreference='Stop'; Remove-AppxPackage -Package '" + full + "'; exit 0",
                "Remove-AppxPackage receives only the quoted exact package full name");
            foreach (string unsafeName in new[] { full + "'; calc; '", full + "\nRemove-Item x", "APP_1.0.0.0_x64__pub\"" })
            {
                bool rejected = false;
                try { build.Invoke(null, new object[] { unsafeName }); }
                catch (TargetInvocationException ex) when (ex.InnerException is ArgumentException) { rejected = true; }
                Check(rejected, "Unsafe Remove-AppxPackage package argument is rejected before execution");
            }
        }

        var osu = new InstalledProgram("osu!", "ppy Pty Ltd", "2026.1117.0", location, "", null, "",
            "Microsoft Store", "msstore:ppy.osu_q3y2z1w0v9u8t");
        var studio = new InstalledProgram("Roblox Studio", "Roblox Corporation", "1.0", location, "", null, "",
            "Microsoft Store", "msstore:ROBLOXCORPORATION.ROBLOXSTUDIO_55nm5eh3cm0pr");
        var notes = new InstalledProgram("Contoso Notes", "Contoso Inc", "1.0", location, "", null, "",
            "Microsoft Store", "msstore:Contoso.Notes_abcdefghijklm");
        Check(StorePackageService.IsVerifiedGame(roblox) && StorePackageService.IsVerifiedGame(osu) &&
              !StorePackageService.IsVerifiedGame(studio) && !StorePackageService.IsVerifiedGame(notes),
            "Roblox and osu! Store packages are verified games; Studio and regular apps are not");
    }

    private static string StoreManifestXml(string name, string version, string displayName, string publisher,
        string? appEntry = null, bool framework = false, bool resource = false,
        string? logo = @"Assets\logo.png", string? identityName = null, string? identityVersion = null,
        bool includeApplication = true, bool visualElements = true, string? propertiesDisplayName = null)
    {
        static string E(string? value) => SecurityElement.Escape(value ?? "") ?? "";
        string properties = "<Properties>" +
            "<DisplayName>" + E(propertiesDisplayName ?? displayName) + "</DisplayName>" +
            "<PublisherDisplayName>" + E(publisher) + "</PublisherDisplayName>" +
            (logo != null ? "<Logo>" + E(logo) + "</Logo>" : "") +
            (framework ? "<Framework>true</Framework>" : "") +
            (resource ? "<ResourcePackage>true</ResourcePackage>" : "") +
            "</Properties>";
        string application = "";
        if (includeApplication)
        {
            string visual = visualElements
                ? "<uap:VisualElements DisplayName=\"" + E(displayName) + "\" Square150x150Logo=\"Assets\\logo.png\" Square44x44Logo=\"Assets\\logo.png\" Description=\"fixture\" BackgroundColor=\"transparent\"" +
                  (appEntry != null ? " AppListEntry=\"" + E(appEntry) + "\"" : "") + " />"
                : "";
            application = "<Applications><Application Id=\"App\" Executable=\"app.exe\" EntryPoint=\"Windows.FullTrustApplication\">" +
                visual + "</Application></Applications>";
        }
        return "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
            "<Package xmlns=\"http://schemas.microsoft.com/appx/manifest/foundation/windows10\" xmlns:uap=\"http://schemas.microsoft.com/appx/manifest/uap/windows10\">" +
            "<Identity Name=\"" + E(identityName ?? name) + "\" Publisher=\"CN=PolarFixture\" Version=\"" + E(identityVersion ?? version) + "\" />" +
            properties + application + "</Package>";
    }

    private static string CreateStoreFixture(string parent, string folder, string manifest, bool writeManifest = true)
    {
        string packageRoot = Path.Combine(parent, folder);
        Directory.CreateDirectory(Path.Combine(packageRoot, "Assets"));
        File.WriteAllText(Path.Combine(packageRoot, "Assets", "logo.png"), "fixture-icon");
        if (writeManifest) File.WriteAllText(Path.Combine(packageRoot, "AppxManifest.xml"), manifest);
        return packageRoot;
    }

    private static void Manifest158Checks()
    {
        string fixtures = Path.Combine(root, "store-manifests");
        Directory.CreateDirectory(fixtures);
        const string RobloxFull = "ROBLOXCORPORATION.ROBLOX_2.699.877.0_x64__55nm5eh3cm0pr";
        string robloxRoot = CreateStoreFixture(fixtures, "roblox", StoreManifestXml(
            "ROBLOXCORPORATION.ROBLOX", "2.699.877.0", "Roblox", "Roblox Corporation"));
        var roblox = StorePackageService.ReadPackage(RobloxFull, robloxRoot, "Roblox");
        Check(roblox is not null && roblox.Name == "Roblox" && roblox.Publisher == "Roblox Corporation" &&
              roblox.Version == "2.699.877.0" && roblox.Source == "Microsoft Store" &&
              roblox.Identifier == "msstore:ROBLOXCORPORATION.ROBLOX_55nm5eh3cm0pr" &&
              roblox.PackageFullName == RobloxFull && roblox.RequiresOfficialRemoval &&
              roblox.Uninstall == "" &&
              roblox.Location.Equals(Path.GetFullPath(robloxRoot).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase) &&
              roblox.IconPath.Equals(Path.Combine(robloxRoot, "Assets", "logo.png"), StringComparison.OrdinalIgnoreCase) &&
              roblox.StorePackages.Count == 1 && roblox.StorePackages[0].FullName == RobloxFull &&
              roblox.StorePackages[0].Location.Equals(roblox.Location, StringComparison.OrdinalIgnoreCase),
            "A readable Store manifest becomes an exact removable package entry with its icon");
        if (roblox != null)
        {
            Check(GameClassificationService.Classify(roblox) == GameClassificationService.Classification.VerifiedGame &&
                  GameClassificationService.IsGame(roblox) &&
                  SmartUninstallSelectionService.ResolveGame(roblox)?.Target == StorePackageService.DirectGameTarget,
                "Roblox Store package is classified as a verified game with the Store game target");
            var gameDecision = SmartUninstallSelectionService.Evaluate(roblox, new[] { roblox });
            Check(gameDecision.Method == UninstallMethod.Games && gameDecision.GamesEnabled && !gameDecision.DeepEnabled &&
                  gameDecision.GameRoute is { ManualInteraction: false } route &&
                  route.Target == StorePackageService.DirectGameTarget && route.Arguments.Count == 0,
                "Roblox Store package enables only the Games action");
        }

        const string OsuFull = "ppy.osu_2026.1117.0_x64__q3y2z1w0v9u8t";
        var osu = StorePackageService.ReadPackage(OsuFull, CreateStoreFixture(fixtures, "osu", StoreManifestXml(
            "ppy.osu", "2026.1117.0", "osu!", "ppy Pty Ltd")), "osu!");
        Check(osu is not null && osu.Identifier == "msstore:ppy.osu_q3y2z1w0v9u8t" &&
              StorePackageService.IsVerifiedGame(osu) &&
              SmartUninstallSelectionService.Evaluate(osu, new[] { osu }).Method == UninstallMethod.Games,
            "osu! Store package is classified as a verified game and enables the Games action");

        const string NotesFull = "Contoso.Notes_1.2.3.0_x64__abcdefghijklm";
        var notes = StorePackageService.ReadPackage(NotesFull, CreateStoreFixture(fixtures, "notes", StoreManifestXml(
            "Contoso.Notes", "1.2.3.0", "  Contoso   Notes\tPro  ", "Contoso Inc")), "Contoso Notes Pro");
        Check(notes is not null && notes.Name == "Contoso Notes Pro" && !StorePackageService.IsVerifiedGame(notes) &&
              GameClassificationService.Classify(notes) == GameClassificationService.Classification.RegularApplication &&
              SmartUninstallSelectionService.ResolveGame(notes) == null,
            "A regular Store app is not a game and has no game route");
        if (notes != null)
        {
            var appDecision = SmartUninstallSelectionService.Evaluate(notes, new[] { notes });
            Check(appDecision.Method == UninstallMethod.Deep && appDecision.DeepEnabled && !appDecision.GamesEnabled &&
                  !appDecision.UsesOfficialUninstaller,
                "A regular Store app enables only the Deep Uninstall action");
        }

        foreach (string excluded in new[]
                 {
                     "Microsoft.WindowsStore", "Microsoft.StorePurchaseApp", "Microsoft.GamingServices",
                     "Microsoft.GamingApp", "Microsoft.XboxGamingOverlay", "Microsoft.XboxIdentityProvider",
                     "Microsoft.DesktopAppInstaller", "Microsoft.VCLibs.140.00", "Microsoft.WindowsAppRuntime.1.6",
                     "MicrosoftCorporationII.WinAppRuntime.Main.1.6"
                 })
        {
            string full = excluded + "_1.0.0.0_x64__8wekyb3d8bbwe";
            string folder = "excluded-" + Guid.NewGuid().ToString("N");
            var package = StorePackageService.ReadPackage(full, CreateStoreFixture(fixtures, folder,
                StoreManifestXml(excluded, "1.0.0.0", "Store Fixture", "Microsoft Corporation")), "Store Fixture");
            Check(package == null, "Excluded system or shared package is skipped: " + excluded);
        }

        Check(StorePackageService.ReadPackage("Framework.App_1.0.0.0_x64__pub1234567890a",
                  CreateStoreFixture(fixtures, "framework", StoreManifestXml("Framework.App", "1.0.0.0", "Framework App", "Fixture", framework: true)),
                  "Framework App") == null,
            "Framework packages are skipped");
        Check(StorePackageService.ReadPackage("Resource.App_1.0.0.0_x64__pub1234567890a",
                  CreateStoreFixture(fixtures, "resource", StoreManifestXml("Resource.App", "1.0.0.0", "Resource App", "Fixture", resource: true)),
                  "Resource App") == null,
            "Resource packages are skipped");
        Check(StorePackageService.ReadPackage("Hidden.App_1.0.0.0_x64__pub1234567890a",
                  CreateStoreFixture(fixtures, "hidden", StoreManifestXml("Hidden.App", "1.0.0.0", "Hidden App", "Fixture", appEntry: "none")),
                  "Hidden App") == null,
            "Hidden AppListEntry=none helper packages are skipped");
        Check(StorePackageService.ReadPackage("NoVisuals.App_1.0.0.0_x64__pub1234567890a",
                  CreateStoreFixture(fixtures, "novisuals", StoreManifestXml("NoVisuals.App", "1.0.0.0", "No Visuals", "Fixture", visualElements: false)),
                  "No Visuals") == null,
            "Applications without VisualElements are skipped");
        Check(StorePackageService.ReadPackage("NoApps.App_1.0.0.0_x64__pub1234567890a",
                  CreateStoreFixture(fixtures, "noapps", StoreManifestXml("NoApps.App", "1.0.0.0", "No Apps", "Fixture", includeApplication: false)),
                  "No Apps") == null,
            "Packages without applications are skipped");

        string multiApp = "<Package xmlns=\"http://schemas.microsoft.com/appx/manifest/foundation/windows10\" xmlns:uap=\"http://schemas.microsoft.com/appx/manifest/uap/windows10\">" +
            "<Identity Name=\"Multi.App\" Publisher=\"CN=PolarFixture\" Version=\"1.0.0.0\" />" +
            "<Properties><DisplayName>Multi App</DisplayName><PublisherDisplayName>Fixture</PublisherDisplayName></Properties>" +
            "<Applications>" +
            "<Application Id=\"Helper\" Executable=\"helper.exe\"><uap:VisualElements DisplayName=\"Helper\" AppListEntry=\"none\" /></Application>" +
            "<Application Id=\"App\" Executable=\"app.exe\"><uap:VisualElements DisplayName=\"Multi App\" Square44x44Logo=\"Assets\\logo.png\" /></Application>" +
            "</Applications></Package>";
        var multi = StorePackageService.ReadPackage("Multi.App_1.0.0.0_x64__pub1234567890a",
            CreateStoreFixture(fixtures, "multi", multiApp), "Multi App");
        Check(multi is not null && multi.Name == "Multi App",
            "A package with one listed application remains visible despite hidden helper entries");

        const string ResourceDisplayFull = "Contoso.Resource_1.2.3.0_x64__abcdefghijklm";
        string resourceDisplayRoot = CreateStoreFixture(fixtures, "msresource", StoreManifestXml(
            "Contoso.Resource", "1.2.3.0", "ms-resource:AppName", "Contoso Inc"));
        Check(StorePackageService.ReadPackage(ResourceDisplayFull, resourceDisplayRoot, null) == null &&
              StorePackageService.ReadPackage(ResourceDisplayFull, resourceDisplayRoot, "ms-resource:Other/Name") == null,
            "Packages whose manifest and registry display names are unresolved resources are skipped");
        var fallback = StorePackageService.ReadPackage(ResourceDisplayFull, resourceDisplayRoot, "Registry Notes");
        Check(fallback is not null && fallback.Name == "Registry Notes",
            "An unresolved manifest display name uses a literal registry display name when available");

        Check(StorePackageService.ReadPackage(NotesFull,
                  CreateStoreFixture(fixtures, "tampered-name", StoreManifestXml("Other.App", "1.2.3.0", "Contoso Notes", "Contoso Inc")),
                  "Contoso Notes") == null,
            "Manifest identity name that disagrees with the package full name is rejected");
        Check(StorePackageService.ReadPackage(NotesFull,
                  CreateStoreFixture(fixtures, "tampered-version", StoreManifestXml("Contoso.Notes", "9.9.9.9", "Contoso Notes", "Contoso Inc")),
                  "Contoso Notes") == null,
            "Manifest identity version that disagrees with the package full name is rejected");
        Check(StorePackageService.ReadPackage("Contoso_Notes_1.2.3.0_x64__abcdefghijklm",
                  CreateStoreFixture(fixtures, "underscore-identity", StoreManifestXml("Contoso_Notes", "1.2.3.0", "Contoso Notes", "Contoso Inc")),
                  "Contoso Notes") == null,
            "Identity names with underscores are rejected");
        Check(StorePackageService.ReadPackage(NotesFull + "'; calc",
                  CreateStoreFixture(fixtures, "unsafe-fullname", StoreManifestXml("Contoso.Notes", "1.2.3.0", "Contoso Notes", "Contoso Inc")),
                  "Contoso Notes") == null &&
              StorePackageService.ReadPackage(NotesFull, "relative\\package", "Contoso Notes") == null &&
              StorePackageService.ReadPackage(NotesFull, Path.Combine(fixtures, "missing"), "Contoso Notes") == null,
            "Unsafe or missing package roots and full names are rejected");

        Check(StorePackageService.ReadPackage(NotesFull,
                  CreateStoreFixture(fixtures, "wrong-root", "<NotPackage />"), "Contoso Notes") == null &&
              StorePackageService.ReadPackage(NotesFull,
                  CreateStoreFixture(fixtures, "malformed", "<Package><Identity"), "Contoso Notes") == null &&
              StorePackageService.ReadPackage(NotesFull,
                  CreateStoreFixture(fixtures, "xxe", "<?xml version=\"1.0\"?><!DOCTYPE Package [<!ENTITY xxe SYSTEM \"file:///c:/windows/win.ini\">]><Package>&xxe;</Package>"),
                  "Contoso Notes") == null &&
              StorePackageService.ReadPackage(NotesFull, CreateStoreFixture(fixtures, "no-manifest", "", writeManifest: false), "Contoso Notes") == null,
            "Wrong-root, malformed, DTD/XXE and missing manifests are rejected");
        string noProperties = "<Package xmlns=\"http://schemas.microsoft.com/appx/manifest/foundation/windows10\" xmlns:uap=\"http://schemas.microsoft.com/appx/manifest/uap/windows10\">" +
            "<Identity Name=\"Contoso.Notes\" Publisher=\"CN=PolarFixture\" Version=\"1.2.3.0\" />" +
            "<Applications><Application Id=\"App\" Executable=\"app.exe\"><uap:VisualElements DisplayName=\"Contoso Notes\" /></Application></Applications></Package>";
        Check(StorePackageService.ReadPackage(NotesFull, CreateStoreFixture(fixtures, "no-properties", noProperties), "Contoso Notes") == null,
            "Manifests without Properties are rejected");

        File.WriteAllText(Path.Combine(fixtures, "outside.png"), "outside-icon");
        var traversal = StorePackageService.ReadPackage(NotesFull,
            CreateStoreFixture(fixtures, "logo-traversal", StoreManifestXml("Contoso.Notes", "1.2.3.0", "Contoso Notes", "Contoso Inc", logo: @"..\outside.png")),
            "Contoso Notes");
        Check(traversal is not null && traversal.IconPath == "",
            "A manifest logo outside the package root is ignored");
    }

    private static void Duplicate158Checks()
    {
        static InstalledProgram StoreRaw(string name, string publisher, string version, string folder,
            string family, string fullName)
        {
            string location = Path.Combine(root, "store-duplicates", folder);
            Directory.CreateDirectory(location);
            return new InstalledProgram(name, publisher, version, location,
                "", null, "", "Microsoft Store", "msstore:" + family, null, null,
                RequiresOfficialRemoval: true)
            {
                PackageFullName = fullName,
                StorePackages = new[] { new StorePackageMember(fullName, location) }
            };
        }

        const string ClaudeOldFull = "AnthropicPBC.Claude_19.39161.1.0_x64__fnn82j28hfe8t";
        const string ClaudeNewFull = "Claude_5.11492.5.0_x64__pzs8sxrjxfjjc";
        var claudeStoreOld = StoreRaw("Claude", "Anthropic, PBC", "19.39161.1.0", "claude-old",
            "AnthropicPBC.Claude_fnn82j28hfe8t", ClaudeOldFull);
        var claudePackage = StoreRaw("Claude", "Anthropic, PBC", "5.11492.5.0", "claude-new",
            "Claude_pzs8sxrjxfjjc", ClaudeNewFull);
        var claudeStoreUser = StoreRaw("Claude", "Anthropic, PBC", "1.0.0.0", "claude-user",
            "AnthropicPBC.Claude_fnn82j28hfe8t", ClaudeOldFull);
        var robloxOld = StoreRaw("Roblox", "Roblox Corporation", "2.699.877.0", "roblox-old",
            "ROBLOXCORPORATION.ROBLOX_55nm5eh3cm0pr", "ROBLOXCORPORATION.ROBLOX_2.699.877.0_x64__55nm5eh3cm0pr");
        var robloxNew = StoreRaw("Roblox", "Roblox Corporation", "2.751.1594.0", "roblox-new",
            "ROBLOXCORPORATION.ROBLOX_55nm5eh3cm0pr", "ROBLOXCORPORATION.ROBLOX_2.751.1594.0_x64__55nm5eh3cm0pr");
        var robloxGdk = StoreRaw("Roblox GDK", "Roblox Corporation", "2.751.1594.0", "roblox-gdk",
            "ROBLOXCorporation.RobloxGDK_55nm5eh3cm0pr", "ROBLOXCorporation.RobloxGDK_2.751.1594.0_x64__55nm5eh3cm0pr");
        var otherPublisher = StoreRaw("Claude", "Other Publisher", "9.0.0.0", "claude-other",
            "Other.Claude_otherpublisher1", "Other.Claude_9.0.0.0_x64__otherpublisher1");
        var windowsSameName = new InstalledProgram("Claude", "Anthropic, PBC", "1.0", 
            Path.Combine(root, "store-duplicates", "windows-claude"), "", null, "", "Windows", "");
        var osu = StoreRaw("osu!", "ppy Pty Ltd", "2026.1117.0", "osu",
            "ppy.osu_q3y2z1w0v9u8t", "ppy.osu_2026.1117.0_x64__q3y2z1w0v9u8t");

        var grouped = StorePackageService.GroupInstalledPackages(new[]
            { claudeStoreOld, claudeStoreUser, claudePackage, robloxOld, robloxNew, robloxGdk,
              otherPublisher, windowsSameName, osu });
        var claudeRow = grouped.SingleOrDefault(item => item.Name == "Claude" &&
            item.Publisher == "Anthropic, PBC" && StorePackageService.IsStorePackage(item));
        Check(claudeRow != null && grouped.Count(item => item.Name == "Claude" &&
                  item.Publisher == "Anthropic, PBC" && StorePackageService.IsStorePackage(item)) == 1 &&
              claudeRow.StorePackages.Count == 2 &&
              claudeRow.StorePackages.Any(member => member.FullName == ClaudeOldFull) &&
              claudeRow.StorePackages.Any(member => member.FullName == ClaudeNewFull) &&
              claudeRow.PackageFullName == ClaudeOldFull && claudeRow.Version == "19.39161.1.0" &&
              claudeRow.RequiresOfficialRemoval && claudeRow.Source == "Microsoft Store",
            "Old and new Claude Store packages with the same name and publisher are grouped into one row with both exact targets");

        var robloxRow = grouped.SingleOrDefault(item => item.Name == "Roblox" &&
            item.Publisher == "Roblox Corporation");
        Check(robloxRow != null && robloxRow.StorePackages.Count == 2 &&
              robloxRow.PackageFullName == "ROBLOXCORPORATION.ROBLOX_2.751.1594.0_x64__55nm5eh3cm0pr" &&
              robloxRow.StorePackages.Any(member =>
                  member.FullName == "ROBLOXCORPORATION.ROBLOX_2.699.877.0_x64__55nm5eh3cm0pr"),
            "Old and new Roblox Store registrations are grouped and keep the newest version as representative");
        Check(grouped.Count(item => item.Name == "Roblox GDK") == 1 &&
              grouped.Count(item => item.Name == "osu!") == 1 &&
              grouped.Count(item => item.Publisher == "Other Publisher") == 1 &&
              grouped.Count(item => item.Publisher == "Anthropic, PBC") == 2 &&
              grouped.Any(item => !StorePackageService.IsStorePackage(item) && item.Source == "Windows"),
            "Grouping keeps distinct names, other publishers and non-Store entries separate");
        if (robloxRow != null)
        {
            Check(GameClassificationService.Classify(robloxRow) == GameClassificationService.Classification.VerifiedGame &&
                  SmartUninstallSelectionService.Evaluate(robloxRow, grouped).Method == UninstallMethod.Games,
                "A grouped Roblox Store row remains a verified game using only the Games action");
        }
        if (claudeRow != null)
        {
            Check(GameClassificationService.Classify(claudeRow) == GameClassificationService.Classification.RegularApplication &&
                  SmartUninstallSelectionService.Evaluate(claudeRow, grouped).Method == UninstallMethod.Deep,
                "A grouped Claude Store row remains a regular app using only Deep Uninstall");
        }
    }

    private static void Inventory158Checks()
    {
        string location = Path.Combine(root, "store-inventory", "Roblox");
        Directory.CreateDirectory(location);
        const string Full = "ROBLOXCORPORATION.ROBLOX_2.699.877.0_x64__55nm5eh3cm0pr";
        var store = new InstalledProgram("Roblox", "Roblox Corporation", "2.699.877.0", location,
            "", null, "", "Microsoft Store", "msstore:ROBLOXCORPORATION.ROBLOX_55nm5eh3cm0pr",
            null, null, RequiresOfficialRemoval: true) { PackageFullName = Full };
        var other = new InstalledProgram("Fixture App", "Fixture Publisher", "1.0",
            Path.Combine(root, "store-inventory", "Other"), "", null, "", "Windows", "");
        var merged = InventoryMerger.Merge(new[] { other, store, store with { Name = "Roblox" } });
        var robloxRow = merged.SingleOrDefault(item => item.Identifier == store.Identifier);
        Check(merged.Count == 2 && robloxRow is not null && robloxRow.PackageFullName == Full &&
              robloxRow.RequiresOfficialRemoval && robloxRow.Source == "Microsoft Store" &&
              StorePackageService.IsStorePackage(robloxRow) &&
              ExternalRemovalDetector.StillPresent(robloxRow, robloxRow with { Version = "3.0.0.0" }),
            "Inventory merge preserves the exact Store package full name and identity without duplicating it");
    }

    private static async Task RemovalSafety158ChecksAsync()
    {
        string location = Path.Combine(root, "store-removal-safety");
        Directory.CreateDirectory(location);
        var notStore = new InstalledProgram("Fixture", "Fixture", "1", location, "", null, "", "Windows", "steam:123");
        var first = await StorePackageService.RemoveAsync(notStore, new[] { notStore }, null, CancellationToken.None);
        Check(!first.Removed && first.ExitCode == -1 &&
              first.Messages.Any(message => message.Contains("not a Microsoft Store package", StringComparison.Ordinal)),
            "Store removal refuses non-Store programs before running any command");

        const string MissingFamily = "PolarFixture.Missing_polarfixture1";
        const string MissingFull = "PolarFixture.Missing_1.0.0.0_x64__polarfixture1";
        var missing = new InstalledProgram("Missing Store Fixture", "PolarFixture", "1.0.0.0", location,
            "", null, "", "Microsoft Store", "msstore:" + MissingFamily,
            null, null, RequiresOfficialRemoval: true) { PackageFullName = MissingFull };
        var progress = new List<string>();
        var reporter = new InlineProgressStore(progress);
        var absentFromInventory = await StorePackageService.RemoveAsync(missing, Array.Empty<InstalledProgram>(), reporter, CancellationToken.None);
        Check(!absentFromInventory.Removed && absentFromInventory.ExitCode == -1 && progress.Count == 0 &&
              absentFromInventory.Messages.Any(message => message.Contains("no longer present", StringComparison.Ordinal)),
            "Store removal refuses a package absent from the fresh inventory without reporting progress");

        var noFullName = missing with { PackageFullName = "" };
        var missingNameResult = await StorePackageService.RemoveAsync(missing, new[] { noFullName }, reporter, CancellationToken.None);
        Check(!missingNameResult.Removed && progress.Count == 0 &&
              missingNameResult.Messages.Any(message => message.Contains("no longer present", StringComparison.Ordinal)),
            "Store removal refuses entries without a safe exact package full name");

        var mismatched = missing with { PackageFullName = "PolarFixture.Missing_1.0.0.0_x64__otherpublisher1" };
        var mismatchResult = await StorePackageService.RemoveAsync(missing, new[] { mismatched }, reporter, CancellationToken.None);
        Check(!mismatchResult.Removed && progress.Count == 0 &&
              mismatchResult.Messages.Any(message => message.Contains("identity did not match", StringComparison.Ordinal)),
            "Store removal refuses a package full name outside the installed family");

        var unregisteredResult = await StorePackageService.RemoveAsync(missing, new[] { missing }, reporter, CancellationToken.None);
        Check(!unregisteredResult.Removed && unregisteredResult.ExitCode == -1 && progress.Count == 0 &&
              unregisteredResult.Messages.Any(message => message.Contains("registration changed", StringComparison.Ordinal)) &&
              !StorePackageService.IsPackageRegistered(MissingFull) &&
              !StorePackageService.IsPackageRegistered(MissingFull, location),
            "Store removal refuses an unregistered exact package before launching PowerShell");

        const string SecondMissingFull = "PolarFixture.Missing_2.0.0.0_x64__polarfixture1";
        var groupedMissing = missing with
        {
            StorePackages = new[]
            {
                new StorePackageMember(MissingFull, location),
                new StorePackageMember(SecondMissingFull, location)
            }
        };
        var groupedResult = await StorePackageService.RemoveAsync(missing, new[] { groupedMissing }, reporter, CancellationToken.None);
        Check(!groupedResult.Removed && progress.Count == 0 &&
              groupedResult.Messages.Any(message => message.Contains("registration changed", StringComparison.Ordinal)),
            "Grouped Store removal verifies every exact package registration before running any removal");

        var foreignTarget = missing with
        {
            PackageFullName = MissingFull,
            StorePackages = new[] { new StorePackageMember(SecondMissingFull, location) }
        };
        var foreignResult = await StorePackageService.RemoveAsync(missing, new[] { foreignTarget }, reporter, CancellationToken.None);
        Check(!foreignResult.Removed && progress.Count == 0 &&
              foreignResult.Messages.Any(message => message.Contains("identity did not match", StringComparison.Ordinal)),
            "Grouped Store removal requires the representative exact package inside the target list");
    }

    private static async Task RunningProcess158ChecksAsync()
    {
        const string Full = "Contoso.Running_1.0.0.0_x64__polarfixture1";
        string folder = Path.Combine(root, "store-running", "Contoso.Running_1.0.0.0_x64__polarfixture1");
        Directory.CreateDirectory(folder);
        string fixtureExe = Path.Combine(folder, "polar-ping-fixture.exe");
        string ping = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "ping.exe");
        File.Copy(ping, fixtureExe, true);
        var live = new InstalledProgram("Contoso Running", "PolarFixture", "1.0.0.0", folder,
            "", null, "", "Microsoft Store", "msstore:Contoso.Running_polarfixture1",
            null, null, RequiresOfficialRemoval: true)
        {
            PackageFullName = Full,
            StorePackages = new[] { new StorePackageMember(Full, folder) }
        };
        Check(StorePackageService.FindRunningProcesses(live).Count == 0,
            "A Store package with no running processes reports none");

        var start = new ProcessStartInfo(fixtureExe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.ArgumentList.Add("-n");
        start.ArgumentList.Add("60");
        start.ArgumentList.Add("127.0.0.1");
        using var process = Process.Start(start);
        Check(process != null, "The disposable package process fixture could be started");
        if (process == null) return;
        try
        {
            var watch = Stopwatch.StartNew();
            while (StorePackageService.FindRunningProcesses(live).All(item => item.Id != process.Id) &&
                   watch.Elapsed < TimeSpan.FromSeconds(5))
            {
                Thread.Sleep(50);
                process.Refresh();
            }
            var running = StorePackageService.FindRunningProcesses(live);
            Check(running.Any(item => item.Id == process.Id) &&
                  running.Single(item => item.Id == process.Id).FileName.Equals(Path.GetFullPath(fixtureExe), StringComparison.OrdinalIgnoreCase),
                "A running app process is detected only from its exact Store package folder");

            var current = Process.GetCurrentProcess();
            string currentImage = current.MainModule!.FileName!;
            var mixed = running.Concat(new[]
            {
                new StorePackageProcess(current.Id, current.ProcessName, currentImage)
            }).ToArray();
            var messages = await StorePackageService.CloseRunningProcessesAsync(live, mixed, CancellationToken.None);
            process.WaitForExit(5000);
            Check(process.HasExited && StorePackageService.FindRunningProcesses(live).Count == 0 &&
                  messages.Any(message => message.Contains("Closed running app process", StringComparison.Ordinal)) &&
                  messages.Any(message => message.Contains("Skipped a process that no longer belongs", StringComparison.Ordinal)) &&
                  !current.HasExited,
                "Closing Store processes stops the verified package process but skips unrelated processes");

            string volumeRoot = Path.GetPathRoot(folder)!;
            var invalid = live with
            {
                Location = volumeRoot,
                StorePackages = new[] { new StorePackageMember(Full, volumeRoot) }
            };
            Check(StorePackageService.FindRunningProcesses(invalid).Count == 0 &&
                  (await StorePackageService.CloseRunningProcessesAsync(invalid, running, CancellationToken.None))
                      .Any(message => message.Contains("could not be validated", StringComparison.Ordinal)),
                "Drive roots and unvalidated folders are never used to find or close processes");
        }
        finally
        {
            if (!process.HasExited)
            {
                try { process.Kill(); process.WaitForExit(3000); } catch { }
            }
        }
    }

    private sealed class InlineProgressStore(List<string> values) : IProgress<string>
    {
        public void Report(string value) => values.Add(value);
    }

    private static void Discovery158Checks()
    {
        var discovered = StorePackageService.GetInstalled();
        string windowsApps = Path.TrimEndingDirectorySeparator(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps"));
        Check(discovered.All(program =>
                StorePackageService.IsStorePackage(program) && program.Source == "Microsoft Store" &&
                program.RequiresOfficialRemoval && program.Uninstall == "" &&
                !string.IsNullOrWhiteSpace(program.Name) &&
                !program.Name.TrimStart().StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase) &&
                StorePackageService.IsSafePackageFullName(program.PackageFullName) &&
                StorePackageService.FamilyFromFullName(program.PackageFullName)
                    .Equals(StorePackageService.FamilyOf(program), StringComparison.OrdinalIgnoreCase) &&
                program.StorePackages.Count > 0 &&
                program.StorePackages.Any(member =>
                    string.Equals(member.FullName, program.PackageFullName, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(member.Location, program.Location, StringComparison.OrdinalIgnoreCase)) &&
                program.StorePackages.All(member =>
                    StorePackageService.IsSafePackageFullName(member.FullName) &&
                    member.Location.StartsWith(windowsApps + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) &&
                program.StorePackages.Select(member => member.FullName)
                    .Distinct(StringComparer.OrdinalIgnoreCase).Count() == program.StorePackages.Count &&
                program.Location.StartsWith(windowsApps + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)),
            "Real Store discovery returns only validated per-user packages under WindowsApps");
        Check(discovered.All(program =>
                discovered.Count(other =>
                    string.Equals(other.Name?.Trim(), program.Name?.Trim(), StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(other.Publisher?.Trim(), program.Publisher?.Trim(), StringComparison.OrdinalIgnoreCase)) == 1),
            "Real Store discovery lists each Store product name and publisher only once");
        Check(discovered.Select(program => program.Identifier)
                    .Distinct(StringComparer.OrdinalIgnoreCase).Count() == discovered.Count,
            "Real Store rows have unique identifiers after duplicate-product grouping");
        int packageCount = discovered.Sum(program => program.StorePackages.Count);
        Console.WriteLine($"INFO Store158: discovered {discovered.Count} Store row(s) from {packageCount} package registration(s) without modifying anything.");
        foreach (var program in discovered.Where(item => item.StorePackages.Count > 1))
            Console.WriteLine($"INFO Store158: grouped Store row '{program.Name}' ({program.Publisher}) keeps {program.StorePackages.Count} exact package targets.");
    }

    private static bool WaitForStore158(Func<bool> condition)
    {
        var watch = Stopwatch.StartNew();
        while (!condition() && watch.Elapsed < TimeSpan.FromSeconds(10))
        {
            Pump();
            Thread.Sleep(20);
        }
        return condition();
    }

    private static void DeepView158Checks()
    {
        string settingsDir = Path.Combine(root, "store-view-settings");
        var log = new ActivityLogService(app.Dispatcher);
        var view = new DeepUninstallerView(false, log, new ApplicationInventoryService(), new SettingsService(settingsDir));
        var list = (ListBox)view.FindName("List")!;
        var gamesButton = (Button)view.FindName("Games")!;
        var deepButton = (Button)view.FindName("Deep")!;
        string gameLocation = Path.Combine(root, "store-view-game");
        string appLocation = Path.Combine(root, "store-view-app");
        Directory.CreateDirectory(gameLocation);
        Directory.CreateDirectory(appLocation);
        var game = new InstalledProgram("Roblox", "Roblox Corporation", "2.699.877.0", gameLocation,
            "", null, "", "Microsoft Store", "msstore:ROBLOXCORPORATION.ROBLOX_55nm5eh3cm0pr",
            null, null, RequiresOfficialRemoval: true)
            { PackageFullName = "ROBLOXCORPORATION.ROBLOX_2.699.877.0_x64__55nm5eh3cm0pr" };
        var appProgram = new InstalledProgram("Contoso Notes", "Contoso Inc", "1.2.3.0", appLocation,
            "", null, "", "Microsoft Store", "msstore:Contoso.Notes_abcdefghijklm",
            null, null, RequiresOfficialRemoval: true)
            { PackageFullName = "Contoso.Notes_1.2.3.0_x64__abcdefghijklm" };
        var gameCard = new ProgramCard(game, false);
        var appCard = new ProgramCard(appProgram, false);
        list.ItemsSource = new[] { gameCard, appCard };
        list.SelectedItem = gameCard;
        Check(WaitForStore158(() => gamesButton.IsEnabled && !deepButton.IsEnabled),
            "Selecting a verified Store game enables only Games Uninstall in the Deep Uninstaller view");
        list.SelectedItem = null;
        list.SelectedItem = appCard;
        Check(WaitForStore158(() => deepButton.IsEnabled && !gamesButton.IsEnabled),
            "Selecting a regular Store app enables only Deep Uninstall in the Deep Uninstaller view");
        list.SelectedItem = null;
        list.SelectedItem = gameCard;
        Check(WaitForStore158(() => gamesButton.IsEnabled && !deepButton.IsEnabled),
            "Returning to the Store game restores only the Games Uninstall action");
    }
}
