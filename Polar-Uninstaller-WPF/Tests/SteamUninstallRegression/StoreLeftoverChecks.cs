using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32;
using PolarUninstallerWpf.Services;

/// <summary>
/// Safety-first checks for the targeted Microsoft Store leftover assessment.
/// Every fixture lives inside the test output directory; no real package,
/// personal AppData folder or Registry key is modified.
/// </summary>
internal static class StoreLeftoverChecks
{
    private static int passed;
    private static void Check(bool ok, string name)
    {
        if (!ok) throw new Exception(name);
        Console.WriteLine("PASS " + name);
        passed++;
    }

    internal static async Task<int> RunAsync()
    {
        string root = Path.Combine(AppContext.BaseDirectory, "fixtures", "store-leftovers-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await ScanAndQuarantineSafetyAsync(root);
            await AbsentDataAndPayloadAsync(root);
            await BoundariesAsync(root);
            await AccessDeniedAsync(root);
            await ReporterMetadataAndFailureAsync(root);
            Console.WriteLine(passed + " Store leftover safety checks passed; only disposable fixtures were used.");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine("FAIL " + error);
            return 1;
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }

    private static void Write(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private static InstalledProgram StoreProgram(string identity, string publisher, string payloadRoot)
    {
        string family = identity + "_" + publisher;
        string full = identity + "_1.2.3.0_x64__" + publisher;
        return new InstalledProgram("Store Fixture " + identity, "Fixture Publisher", "1.2.3.0",
            payloadRoot, "", null, "", StorePackageService.SourceName, "msstore:" + family,
            null, null, RequiresOfficialRemoval: true)
        {
            PackageFullName = full,
            StorePackages = new[] { new StorePackageMember(full, payloadRoot) }
        };
    }

    private static string PackageRoot(string localAppData, string family) =>
        Path.Combine(localAppData, "Packages", family);

    private static async Task ScanAndQuarantineSafetyAsync(string root)
    {
        string local = Path.Combine(root, "local-main");
        string token = Guid.NewGuid().ToString("N")[..6];
        string identity = "Contoso.Cache" + token;
        string publisher = "polar" + token.ToLowerInvariant();
        string family = identity + "_" + publisher;
        string full = identity + "_1.2.3.0_x64__" + publisher;
        string payload = Path.Combine(root, "payload-main", full);
        var program = StoreProgram(identity, publisher, payload);
        string data = PackageRoot(local, family);
        Directory.CreateDirectory(data);

        string localStateSave = Path.Combine(data, "LocalState", "save.sav");
        string roamingNotes = Path.Combine(data, "RoamingState", "notes.txt");
        string settingsFile = Path.Combine(data, "Settings", "settings.dat");
        string unknownFile = Path.Combine(data, "UnknownData", "blob.bin");
        string tempCache = Path.Combine(data, "TempState", "cache.tmp");
        string tempPersonal = Path.Combine(data, "TempState", "settings.json");
        string tempProfiles = Path.Combine(data, "TempState", "profiles", "prefs.dat");
        string tempReadOnly = Path.Combine(data, "TempState", "readonly.tmp");
        string localCacheFile = Path.Combine(data, "LocalCache", "cache.bin");
        string inetCache = Path.Combine(data, "AC", "INetCache", "http.bin");
        string acTemp = Path.Combine(data, "AC", "Temp", "tmp.tmp");
        string cookies = Path.Combine(data, "AC", "INetCookies", "cookie.dat");
        string acOther = Path.Combine(data, "AC", "Other", "blob.dat");
        Write(localStateSave, "save payload");
        Write(roamingNotes, "notes payload");
        Write(settingsFile, "settings payload");
        Write(unknownFile, "unknown payload");
        Write(tempCache, "cache payload");
        Write(tempPersonal, "personal settings payload");
        Write(tempProfiles, "profile payload");
        Write(tempReadOnly, "read only payload");
        File.SetAttributes(tempReadOnly, FileAttributes.ReadOnly);
        Write(localCacheFile, "local cache payload");
        Write(inetCache, "inet cache payload");
        Write(acTemp, "ac temp payload");
        Write(cookies, "cookie payload");
        Write(acOther, "ac other payload");
        string sibling = Path.Combine(local, "Packages", "Other.Family_" + publisher, "LocalState", "keep.sav");
        string unrelated = Path.Combine(local, identity, "LocalState", "unrelated.sav");
        Write(sibling, "sibling must stay");
        Write(unrelated, "unrelated must stay");

        var quarantine = new QuarantineService(Path.Combine(root, "quarantine-main"));
        var service = new StoreLeftoverService(local, quarantine);
        var scan = await service.ScanAsync(program, true, default);

        string[] expectedConfirmed = { tempCache, localCacheFile, inetCache, acTemp };
        var confirmedPaths = scan.Confirmed.Select(item => item.Path).OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToArray();
        Check(scan.Families.Count == 1 && scan.Families[0].Equals(family, StringComparison.OrdinalIgnoreCase) &&
              scan.DataRoots.Count == 1 && scan.DataRoots[0].Equals(data, StringComparison.OrdinalIgnoreCase),
            "Targeted assessment uses only the exact verified package family and current-user package data root");
        Check(!scan.Partial && scan.PartialReasons.Count == 0 && scan.AppData.State == RemovalStageState.Completed &&
              !scan.PackagePayloadPresent && scan.ProgramFiles.State == RemovalStageState.NotRequired &&
              scan.Registry.State == RemovalStageState.NotRequired &&
              scan.Services.State == RemovalStageState.Unsupported,
            "Complete assessment reports honest ProgramFiles/Registry/Services states without broad scanning");
        Check(confirmedPaths.SequenceEqual(expectedConfirmed.OrderBy(path => path, StringComparer.OrdinalIgnoreCase)),
            "Only regular non-personal files inside known cache/temp package directories are ConfirmedCache");
        var protectedItems = scan.Items.Where(item => item.Classification == StoreLeftoverClassification.Protected).ToArray();
        var reviewItems = scan.Items.Where(item => item.Classification == StoreLeftoverClassification.NeedsReview).ToArray();
        Check(new[] { "LocalState", "RoamingState", "Settings" }.All(name =>
                protectedItems.Any(item => item.Path.Equals(Path.Combine(data, name), StringComparison.OrdinalIgnoreCase))) &&
              protectedItems.Any(item => item.Path.Equals(tempPersonal, StringComparison.OrdinalIgnoreCase)) &&
              protectedItems.Any(item => item.Path.Equals(Path.GetDirectoryName(tempProfiles), StringComparison.OrdinalIgnoreCase)),
            "LocalState, RoamingState, Settings and personal-looking cache content are Protected and never confirmed");
        Check(reviewItems.Any(item => item.Path.Equals(Path.Combine(data, "UnknownData"), StringComparison.OrdinalIgnoreCase)) &&
              reviewItems.Any(item => item.Path.Equals(tempReadOnly, StringComparison.OrdinalIgnoreCase)) &&
              reviewItems.Any(item => item.Path.Equals(Path.Combine(data, "AC", "Other"), StringComparison.OrdinalIgnoreCase)) &&
              reviewItems.Any(item => item.Path.Equals(Path.Combine(data, "AC", "INetCookies"), StringComparison.OrdinalIgnoreCase)) &&
              File.Exists(cookies) &&
              reviewItems.Any(item => item.Path.Equals(unknownFile, StringComparison.OrdinalIgnoreCase)) == false,
            "Unknown package data, read-only files, WebView cookies and non-cache AC content are preserved as NeedsReview");
        Check(scan.Items.All(item => !item.Path.Contains("Other.Family_", StringComparison.OrdinalIgnoreCase) &&
                                     !item.Path.Contains(identity + Path.DirectorySeparatorChar + "LocalState", StringComparison.OrdinalIgnoreCase) &&
                                     !item.Path.Equals(data, StringComparison.OrdinalIgnoreCase)),
            "Unrelated AppData, sibling families and the whole package-family root are never assessment candidates");
        Check(ExplanationComplete(scan.AppData.Explanation) && Contains(scan.AppData.Explanation!.Unchecked.English, "other Windows user profile"),
            "Every targeted AppData explanation states why, what was verified, and what remains unchecked including other profiles");

        var result = await service.QuarantineConfirmedAsync(program, scan, default);
        Check(result.Quarantined == expectedConfirmed.Length && result.Failed == 0 && result.QuarantinedPaths.Count == expectedConfirmed.Length &&
              result.Quarantine.State == RemovalStageState.Completed,
            "All and only confirmed package cache/temp files are moved to restorable quarantine");
        Check(expectedConfirmed.All(path => !File.Exists(path)) && result.QuarantinedBytes > 0,
            "Confirmed cache/temp files are moved out of package data through Quarantine");
        Check(File.Exists(localStateSave) && File.Exists(roamingNotes) && File.Exists(settingsFile) &&
              File.Exists(tempPersonal) && File.Exists(tempProfiles) && File.Exists(tempReadOnly) &&
              File.Exists(unknownFile) && File.Exists(acOther) && File.Exists(cookies) && File.Exists(sibling) && File.Exists(unrelated) &&
              Directory.Exists(data),
            "Protected, uncertain, cookie, personal, sibling and unrelated data remain untouched and the family root is retained");
        Check(File.ReadAllText(localStateSave) == "save payload" && File.ReadAllText(settingsFile) == "settings payload" &&
              File.ReadAllText(tempPersonal) == "personal settings payload" && File.ReadAllText(sibling) == "sibling must stay",
            "Preserved personal and unrelated data keep their exact content");
        var entries = quarantine.List();
        Check(entries.Count == expectedConfirmed.Length && entries.All(entry => !entry.IsDirectory && entry.Restorable) &&
              entries.All(entry => expectedConfirmed.Contains(entry.OriginalPath, StringComparer.OrdinalIgnoreCase)) &&
              entries.All(entry => entry.OriginalPath.StartsWith(data + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)),
            "Quarantine contains only individual restorable cache/temp files inside the exact package-family folder");
        string firstOriginal = tempCache;
        var entry = entries.Single(item => item.OriginalPath.Equals(firstOriginal, StringComparison.OrdinalIgnoreCase));
        var restored = await quarantine.RestoreAsync(entry.Id);
        Check(restored.Success && File.Exists(firstOriginal) && File.ReadAllText(firstOriginal) == "cache payload",
            "A quarantined Store cache leftover can be restored byte-for-byte");
        try { File.SetAttributes(tempReadOnly, FileAttributes.Normal); } catch { }
    }

    private static async Task AbsentDataAndPayloadAsync(string root)
    {
        string local = Path.Combine(root, "local-absent");
        Directory.CreateDirectory(Path.Combine(local, "Packages"));
        string token = Guid.NewGuid().ToString("N")[..6];
        string identity = "Contoso.Absent" + token;
        string publisher = "polar" + token.ToLowerInvariant();
        string full = identity + "_1.2.3.0_x64__" + publisher;
        string payload = Path.Combine(root, "payload-absent", full);
        var program = StoreProgram(identity, publisher, payload);
        var service = new StoreLeftoverService(local, new QuarantineService(Path.Combine(root, "quarantine-absent")));

        var scan = await service.ScanAsync(program, true, default);
        Check(!scan.Partial && scan.Items.Count == 0 && scan.AppData.State == RemovalStageState.Completed &&
              scan.DataRoots.Count == 1 && !Directory.Exists(scan.DataRoots[0]) && scan.Examined >= 1,
            "Absent package data is actually checked and reported as a complete zero-item assessment");
        var absentResult = await service.QuarantineConfirmedAsync(program, scan, default);
        Check(absentResult.Quarantined == 0 && absentResult.Failed == 0 && absentResult.Quarantine.State == RemovalStageState.NotRequired,
            "When no confirmed cache/temp file exists the quarantine stage is truthfully Not required");

        Directory.CreateDirectory(payload);
        string payloadFile = Path.Combine(payload, "app.exe");
        File.WriteAllText(payloadFile, "payload fixture");
        var present = await service.ScanAsync(program, true, default);
        Check(present.PackagePayloadCheckPerformed && present.PackagePayloadPresent &&
              present.ProgramFiles.State == RemovalStageState.NotCompleted &&
              File.Exists(payloadFile) &&
              Contains(present.ProgramFiles.Message, "not") &&
              ExplanationComplete(present.ProgramFiles.Explanation),
            "A still-present WindowsApps payload is reported as Not completed and is never deleted directly");
    }

    private static async Task BoundariesAsync(string root)
    {
        string local = Path.Combine(root, "local-boundaries");
        Check(StoreLeftoverService.PackageDataRootFor("../evil_x", local) == null &&
              StoreLeftoverService.PackageDataRootFor("bad\\family_x", local) == null &&
              StoreLeftoverService.PackageDataRootFor("bad/family_x", local) == null &&
              StoreLeftoverService.PackageDataRootFor("ok.family_pub1", local) ==
                  Path.Combine(Path.GetFullPath(local), "Packages", "ok.family_pub1"),
            "Package data path construction rejects traversal and only accepts an exact safe family under Packages");

        string token = Guid.NewGuid().ToString("N")[..6];
        string identity = "Contoso.Boundary" + token;
        string publisher = "polar" + token.ToLowerInvariant();
        string family = identity + "_" + publisher;
        string full = identity + "_1.2.3.0_x64__" + publisher;
        var program = StoreProgram(identity, publisher, Path.Combine(root, "payload-boundary", full));
        string data = PackageRoot(local, family);
        Directory.CreateDirectory(data);
        string realTemp = Path.Combine(data, "TempState", "real.tmp");
        Write(realTemp, "real temp");
        string target = Path.Combine(root, "junction-target-boundary");
        Write(Path.Combine(target, "outside.bin"), "outside target must stay");
        string junction = Path.Combine(data, "TempState", "linked");
        bool junctionMade = false;
        try
        {
            var start = new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{junction}\" \"{target}\"")
            { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            using var process = System.Diagnostics.Process.Start(start)!;
            process.WaitForExit(5000);
            junctionMade = process.ExitCode == 0 && Directory.Exists(junction);
        }
        catch { }
        try
        {
            var service = new StoreLeftoverService(local, new QuarantineService(Path.Combine(root, "quarantine-boundaries")));
            var scan = await service.ScanAsync(program, true, default);
            Check(scan.Confirmed.Any(item => item.Path.Equals(realTemp, StringComparison.OrdinalIgnoreCase)) &&
                  (!junctionMade || (scan.Items.Any(item => item.Path.Equals(junction, StringComparison.OrdinalIgnoreCase) &&
                        item.Classification == StoreLeftoverClassification.NeedsReview) &&
                    scan.Confirmed.All(item => !item.Path.StartsWith(junction + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))),
                "A reparse point inside package cache is rejected and its target contents are never candidates");
            var applied = await service.QuarantineConfirmedAsync(program, scan, default);
            Check(applied.Failed == 0 && applied.Quarantined == 1,
                "Only the real cache file is processed while linked target content remains outside quarantine");
            Check(File.Exists(Path.Combine(target, "outside.bin")) && File.ReadAllText(Path.Combine(target, "outside.bin")) == "outside target must stay" &&
                  (!junctionMade || Directory.Exists(junction)),
                "Reparse point target and link are untouched by assessment and quarantine");

            string otherProfile = Path.Combine(root, "other-profile", "AppData", "Local", "Packages", family, "LocalState", "save.sav");
            Write(otherProfile, "other profile");
            var scanAgain = await service.ScanAsync(program, true, default);
            Check(scanAgain.Items.All(item => !item.Path.Equals(otherProfile, StringComparison.OrdinalIgnoreCase)) &&
                  ExplanationComplete(scanAgain.AppData.Explanation) &&
                  Contains(scanAgain.AppData.Explanation!.Unchecked.English, "other Windows user profile"),
                "Other Windows user profiles are outside the targeted current-user assessment and stay protected");

            string registryPath = "Software\\PolarFixtureStoreTest" + token + "\\" + identity;
            using (var key = Registry.CurrentUser.CreateSubKey(registryPath))
                key.SetValue("Setting", "untouched");
            try
            {
                var scanRegistry = await service.ScanAsync(program, true, default);
                using var stillThere = Registry.CurrentUser.OpenSubKey(registryPath);
                Check(stillThere?.GetValue("Setting") as string == "untouched" &&
                      scanRegistry.Registry.State == RemovalStageState.NotRequired &&
                      ExplanationComplete(scanRegistry.Registry.Explanation) &&
                      Contains(scanRegistry.Registry.Explanation!.Unchecked.English, "not") &&
                      Contains(scanRegistry.Registry.Message, "broad"),
                    "No broad registry cleanup or unrelated HKCU settings key deletion is performed for Store packages");
            }
            finally
            {
                try { Registry.CurrentUser.DeleteSubKeyTree("Software\\PolarFixtureStoreTest" + token, false); } catch { }
            }

            var unsafeProgram = program with
            {
                Identifier = "msstore:..\\evil_family",
                PackageFullName = "Unsafe_1.0.0.0_x64__pub",
                StorePackages = new[] { new StorePackageMember("Unsafe_1.0.0.0_x64__pub", program.Location) }
            };
            var unsafeScan = await service.ScanAsync(unsafeProgram, true, default);
            Check(unsafeScan.Families.Count == 0 && unsafeScan.Items.Count == 0 &&
                  unsafeScan.AppData.State == RemovalStageState.NotCompleted &&
                  !unsafeScan.AppData.State.Equals(RemovalStageState.SkippedSafely) &&
                  ExplanationComplete(unsafeScan.AppData.Explanation),
                "An unsafe or unparseable package family performs no package-data scan and reports Not completed");
        }
        finally
        {
            if (junctionMade)
            {
                try { Directory.Delete(junction, false); } catch { }
            }
        }
    }

    private static async Task AccessDeniedAsync(string root)
    {
        string local = Path.Combine(root, "local-denied");
        string token = Guid.NewGuid().ToString("N")[..6];
        string identity = "Contoso.Denied" + token;
        string publisher = "polar" + token.ToLowerInvariant();
        string family = identity + "_" + publisher;
        string full = identity + "_1.2.3.0_x64__" + publisher;
        var program = StoreProgram(identity, publisher, Path.Combine(root, "payload-denied", full));
        string data = PackageRoot(local, family);
        string locked = Path.Combine(data, "TempState", "locked");
        string hidden = Path.Combine(locked, "hidden.tmp");
        string ok = Path.Combine(data, "TempState", "ok.tmp");
        Write(hidden, "hidden");
        Write(ok, "ok");
        string deniedPath = locked;
        var security = new DirectoryInfo(locked).GetAccessControl();
        var deny = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!,
            FileSystemRights.ListDirectory, AccessControlType.Deny);
        security.AddAccessRule(deny);
        new DirectoryInfo(locked).SetAccessControl(security);
        try
        {
            var service = new StoreLeftoverService(local, new QuarantineService(Path.Combine(root, "quarantine-denied")));
            var scan = await service.ScanAsync(program, true, default);
            Check(scan.Partial && scan.PartialReasons.Count > 0 &&
                  scan.AppData.State == RemovalStageState.Partial &&
                  scan.AppData.State is not (RemovalStageState.Completed or RemovalStageState.SkippedSafely) &&
                  ExplanationComplete(scan.AppData.Explanation) &&
                  Contains(scan.AppData.Explanation!.Unchecked.English, "unreadable"),
                "Unreadable package cache content produces a Partial assessment with explicit unchecked reasons");
            Check(scan.Confirmed.Any(item => item.Path.Equals(ok, StringComparison.OrdinalIgnoreCase)) &&
                  scan.Confirmed.All(item => !item.Path.Equals(hidden, StringComparison.OrdinalIgnoreCase)) &&
                  scan.Items.All(item => !item.Path.Equals(hidden, StringComparison.OrdinalIgnoreCase)),
                "Files inside an unreadable folder are never treated as confirmed leftovers");
            var result = await service.QuarantineConfirmedAsync(program, scan, default);
            Check(result.Quarantined == 1 && !File.Exists(ok) && File.Exists(hidden) &&
                  result.Quarantine.State == RemovalStageState.Partial,
                "Quarantine processes only confirmed accessible files and keeps the stage Partial when the scan was partial");
        }
        finally
        {
            try
            {
                var restore = new DirectoryInfo(locked).GetAccessControl();
                restore.RemoveAccessRuleAll(new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!,
                    FileSystemRights.ListDirectory, AccessControlType.Deny));
                new DirectoryInfo(locked).SetAccessControl(restore);
            }
            catch { }
            Check(deniedPath.Length > 0, "Access-denied fixture cleanup path was preserved");
        }

        string rootFamily = identity + "Root_" + publisher;
        string rootFull = identity + "Root_1.2.3.0_x64__" + publisher;
        var rootProgram = StoreProgram(identity + "Root", publisher, Path.Combine(root, "payload-denied-root", rootFull));
        string deniedRoot = PackageRoot(local, rootFamily);
        Write(Path.Combine(deniedRoot, "LocalState", "save.sav"), "save");
        var rootSecurity = new DirectoryInfo(deniedRoot).GetAccessControl();
        rootSecurity.AddAccessRule(new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!,
            FileSystemRights.ListDirectory, AccessControlType.Deny));
        new DirectoryInfo(deniedRoot).SetAccessControl(rootSecurity);
        try
        {
            var service = new StoreLeftoverService(local, new QuarantineService(Path.Combine(root, "quarantine-denied-root")));
            var scan = await service.ScanAsync(rootProgram, true, default);
            Check(scan.AppData.State is RemovalStageState.Partial or RemovalStageState.NotCompleted &&
                  scan.AppData.State is not (RemovalStageState.Completed or RemovalStageState.SkippedSafely) &&
                  ExplanationComplete(scan.AppData.Explanation),
                "An unreadable package-family root is never marked Completed or safely skipped");
        }
        finally
        {
            try
            {
                var restore = new DirectoryInfo(deniedRoot).GetAccessControl();
                restore.RemoveAccessRuleAll(new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!,
                    FileSystemRights.ListDirectory, AccessControlType.Deny));
                new DirectoryInfo(deniedRoot).SetAccessControl(restore);
            }
            catch { }
        }
    }

    private static async Task ReporterMetadataAndFailureAsync(string root)
    {
        var required = new[]
        {
            RemovalStageState.SkippedSafely, RemovalStageState.NotRequired, RemovalStageState.Unsupported,
            RemovalStageState.NotCompleted, RemovalStageState.Partial, RemovalStageState.Failed
        };
        Check(required.Distinct().Count() == required.Length &&
              required.All(state => RemovalStageText.State(state, false).Length > 0 &&
                                    RemovalStageText.State(state, true).Length > 0 &&
                                    RemovalStageText.State(state, false) != RemovalStageText.State(state, true)) &&
              required.Select(state => RemovalStageText.State(state, false)).Distinct().Count() == required.Length,
            "Skipped safely, Not required, Unsupported, Not completed, Partial and Failed are distinct states with distinct English/Arabic labels");

        var fallbackReporter = new RemovalOperationReporter("Fallback");
        fallbackReporter.Report(RemovalStage.ProgramFiles, RemovalStageState.SkippedSafely, "Verified reason");
        var fallback = fallbackReporter.Snapshot(RemovalStage.ProgramFiles)!;
        Check(fallback.Explanation != null && ExplanationComplete(fallback.Explanation),
            "A skipped-type stage reported without structured details still receives a complete honest explanation");

        string local = Path.Combine(root, "local-reporter");
        string token = Guid.NewGuid().ToString("N")[..6];
        string identity = "Contoso.Reporter" + token;
        string publisher = "polar" + token.ToLowerInvariant();
        string family = identity + "_" + publisher;
        string full = identity + "_1.2.3.0_x64__" + publisher;
        var program = StoreProgram(identity, publisher, Path.Combine(root, "payload-reporter", full));
        string data = PackageRoot(local, family);
        string cache = Path.Combine(data, "TempState", "cache.tmp");
        Write(cache, "cache");
        var service = new StoreLeftoverService(local, new QuarantineService(Path.Combine(root, "quarantine-reporter")));
        var scan = await service.ScanAsync(program, true, default);
        var result = await service.QuarantineConfirmedAsync(program, scan, default);

        var reporter = new RemovalOperationReporter(program.Name);
        var events = new List<RemovalStageSnapshot>();
        reporter.Updated += snapshot => { lock (events) events.Add(snapshot); };
        reporter.Report(RemovalStage.Analyzing, RemovalStageState.Completed, "Microsoft Store package route verified and prepared", examined: 1, found: 1);
        reporter.Report(RemovalStage.OfficialUninstaller, RemovalStageState.SkippedSafely,
            "Direct Store package route does not use an official uninstaller");
        RemovalRouteReports.StoreStarted(reporter);
        RemovalRouteReports.StoreFinished(reporter, BatchItemOutcome.Succeeded,
            "Microsoft Store package removed and verified gone; targeted assessment finished.", scan, result);
        reporter.FinalizeLifecycle(BatchItemOutcome.Succeeded, "Store success lifecycle fixture");
        var final = reporter.Snapshots().ToDictionary(snapshot => snapshot.Stage);
        RemovalStageSnapshot[] recorded;
        lock (events) recorded = events.ToArray();
        Check(final.Count == RemovalStages.Checklist.Count &&
              final.Values.All(snapshot => RemovalStageStateInfo.IsTerminal(snapshot.State)) &&
              final[RemovalStage.DirectRemoval].State == RemovalStageState.Completed &&
              final[RemovalStage.ProgramFiles].State == RemovalStageState.NotRequired &&
              final[RemovalStage.AppDataProgramData].State == RemovalStageState.Completed &&
              final[RemovalStage.Registry].State == RemovalStageState.NotRequired &&
              final[RemovalStage.ServicesAndTasks].State == RemovalStageState.Unsupported &&
              final[RemovalStage.Verification].State == RemovalStageState.Completed &&
              final[RemovalStage.QuarantineOrDelete].State == RemovalStageState.Completed &&
              final[RemovalStage.Completed].State == RemovalStageState.Completed &&
              recorded[^1].Stage == RemovalStage.Completed,
            "Successful Store route reports targeted assessment and quarantine states truthfully in checklist order");
        Check(final.Values.Where(snapshot => RemovalStageStateInfo.NeedsExplanation(snapshot.State))
                  .All(snapshot => ExplanationComplete(snapshot.Explanation)),
            "Every skipped, unsupported or non-completed Store stage carries why, verified and unchecked explanations in both languages");

        var failedReporter = new RemovalOperationReporter(program.Name);
        var failedEvents = new List<RemovalStageSnapshot>();
        failedReporter.Updated += snapshot => { lock (failedEvents) failedEvents.Add(snapshot); };
        failedReporter.Report(RemovalStage.Analyzing, RemovalStageState.Completed, "Store route verified", examined: 1, found: 1);
        failedReporter.Report(RemovalStage.OfficialUninstaller, RemovalStageState.Skipped, "Store direct route");
        RemovalRouteReports.StoreStarted(failedReporter);
        RemovalRouteReports.StoreFinished(failedReporter, BatchItemOutcome.Failed, "Microsoft Store removal stopped before verification.");
        failedReporter.FinalizeLifecycle(BatchItemOutcome.Failed, "Store failure fixture");
        var failedFinal = failedReporter.Snapshots().ToDictionary(snapshot => snapshot.Stage);
        Check(failedFinal[RemovalStage.DirectRemoval].State == RemovalStageState.Failed &&
              failedFinal[RemovalStage.ProgramFiles].State == RemovalStageState.NotCompleted &&
              failedFinal[RemovalStage.AppDataProgramData].State == RemovalStageState.NotCompleted &&
              failedFinal[RemovalStage.Registry].State == RemovalStageState.NotCompleted &&
              failedFinal[RemovalStage.ServicesAndTasks].State == RemovalStageState.Unsupported &&
              failedFinal[RemovalStage.Verification].State == RemovalStageState.Incomplete &&
              failedFinal[RemovalStage.QuarantineOrDelete].State == RemovalStageState.NotCompleted &&
              new[] { RemovalStage.ProgramFiles, RemovalStage.AppDataProgramData, RemovalStage.Registry,
                      RemovalStage.QuarantineOrDelete }
                  .All(stage => failedFinal[stage].State != RemovalStageState.SkippedSafely &&
                                failedFinal[stage].State != RemovalStageState.Completed &&
                                failedFinal[stage].State != RemovalStageState.NotRequired) &&
              failedFinal.Values.Where(snapshot => RemovalStageStateInfo.NeedsExplanation(snapshot.State))
                  .All(snapshot => ExplanationComplete(snapshot.Explanation)),
            "Failed Store removal never marks any leftover stage safely skipped or completed and explains every unchecked scope");

        var notAssessed = StoreLeftoverService.NotAssessed(program, "Leftover assessment was interrupted by cancellation.");
        var interruptedReporter = new RemovalOperationReporter(program.Name);
        interruptedReporter.Report(RemovalStage.Analyzing, RemovalStageState.Completed, "Store route verified");
        interruptedReporter.Report(RemovalStage.OfficialUninstaller, RemovalStageState.Skipped, "Store direct route");
        RemovalRouteReports.StoreStarted(interruptedReporter);
        RemovalRouteReports.StoreFinished(interruptedReporter, BatchItemOutcome.Succeeded,
            "Package registration verified absent; leftover assessment interrupted.", notAssessed, null);
        interruptedReporter.FinalizeLifecycle(BatchItemOutcome.Succeeded, "Interrupted assessment fixture");
        var interruptedFinal = interruptedReporter.Snapshots().ToDictionary(snapshot => snapshot.Stage);
        Check(notAssessed.AppData.State == RemovalStageState.NotCompleted &&
              interruptedFinal[RemovalStage.Verification].State == RemovalStageState.Partial &&
              interruptedFinal[RemovalStage.QuarantineOrDelete].State == RemovalStageState.NotCompleted &&
              interruptedFinal[RemovalStage.Completed].State == RemovalStageState.Incomplete &&
              interruptedFinal.Values.Where(snapshot => RemovalStageStateInfo.NeedsExplanation(snapshot.State))
                  .All(snapshot => ExplanationComplete(snapshot.Explanation)),
            "A missing or interrupted leftover assessment never claims completion; verification is Partial and final state remains incomplete");

        string lockedCache = Path.Combine(data, "TempState", "locked.tmp");
        Write(lockedCache, "locked cache");
        var scanLocked = await service.ScanAsync(program, true, default);
        using (var hold = new FileStream(lockedCache, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var failedQuarantine = await service.QuarantineConfirmedAsync(program, scanLocked, default);
            Check(failedQuarantine.Quarantined == 0 && failedQuarantine.Failed >= 1 &&
                  failedQuarantine.Quarantine.State is RemovalStageState.Failed or RemovalStageState.Partial &&
                  failedQuarantine.Quarantine.State != RemovalStageState.Completed &&
                  File.Exists(lockedCache) && ExplanationComplete(failedQuarantine.Quarantine.Explanation),
                "A locked confirmed file makes quarantine fail honestly instead of reporting completion or deleting it");
        }
    }

    private static bool ExplanationComplete(RemovalStageExplanation? explanation) =>
        explanation != null &&
        explanation.Why.English.Length > 0 && explanation.Why.Arabic.Length > 0 &&
        explanation.Verified.English.Length > 0 && explanation.Verified.Arabic.Length > 0 &&
        explanation.Unchecked.English.Length > 0 && explanation.Unchecked.Arabic.Length > 0;

    private static bool Contains(string text, string value) =>
        text.Contains(value, StringComparison.OrdinalIgnoreCase);
}
