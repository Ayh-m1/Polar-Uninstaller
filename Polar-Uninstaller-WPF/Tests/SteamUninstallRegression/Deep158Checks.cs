using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using Microsoft.Win32;
using PolarUninstallerWpf;
using PolarUninstallerWpf.Services;

/// <summary>
/// Focused checks for the unified deep-removal engine: restorable quarantine,
/// protection rules (personal/other/shared), partial-scan reporting, real stage
/// events, read-only batch pre-assessment and batch failure isolation. Every
/// fixture lives under the test output directory and nothing real is uninstalled.
/// </summary>
internal static class Deep158Checks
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
        string root = Path.Combine(AppContext.BaseDirectory, "fixtures", "deep158-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await QuarantineChecksAsync(root);
            await DataPolicyChecksAsync(root);
            await DeepScanAndReporterChecksAsync(root);
            await LifecycleChecksAsync(root);
            await PartialLimitChecksAsync(root);
            await StageIsolationAndAmbiguityChecksAsync(root);
            await BatchAssessmentChecksAsync(root);
            await BatchIsolationChecksAsync();
            RecheckGuidanceChecks();
            SourceParityChecks();
            Console.WriteLine(passed + " deep-removal engine checks passed; only disposable fixtures were used.");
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

    private static async Task QuarantineChecksAsync(string root)
    {
        string qRoot = Path.Combine(root, "quarantine");
        var quarantine = new QuarantineService(qRoot);
        string app = Directory.CreateDirectory(Path.Combine(root, "q-app")).FullName;
        string routine = Path.Combine(app, "cache.tmp");
        File.WriteAllText(routine, "disposable routine content");

        var moved = await quarantine.QuarantineFileAsync(routine, "File", "Fixture", "verified leftover", "op", default);
        Check(moved.Success && moved.Entry != null && !File.Exists(routine) && File.Exists(moved.Entry!.StoredPath),
            "Routine file is moved into Quarantine storage instead of being permanently deleted");
        Check(quarantine.List().Any(entry => entry.Id == moved.Entry!.Id &&
              LeftoverService.EqualPath(entry.OriginalPath, routine) && entry.Restorable),
            "Quarantine index records original path and restore metadata");

        var restored = await quarantine.RestoreAsync(moved.Entry!.Id);
        Check(restored.Success && restored.Restored && File.Exists(routine) &&
              File.ReadAllText(routine) == "disposable routine content" &&
              quarantine.List().All(entry => entry.Id != moved.Entry.Id),
            "Restoring a quarantined file returns identical content and removes the index entry");

        var second = await quarantine.QuarantineFileAsync(routine, "File", "Fixture", "verified leftover", "op", default);
        File.WriteAllText(routine, "existing original must not be overwritten");
        var blocked = await quarantine.RestoreAsync(second.Entry!.Id);
        Check(!blocked.Success && File.ReadAllText(routine) == "existing original must not be overwritten" &&
              File.Exists(second.Entry.StoredPath),
            "Restore never overwrites an existing original path and keeps the quarantined copy");
        File.Delete(routine);
        var afterBlocked = await quarantine.RestoreAsync(second.Entry!.Id);
        Check(afterBlocked.Success && File.ReadAllText(routine) == "disposable routine content",
            "The preserved copy can still be restored once the original path is free");

        string readOnly = Path.Combine(app, "readonly.tmp");
        File.WriteAllText(readOnly, "read-only fixture");
        File.SetAttributes(readOnly, FileAttributes.ReadOnly);
        try
        {
            var refused = await quarantine.QuarantineFileAsync(readOnly, "File", "Fixture", "verified", "op", default);
            Check(!refused.Success && File.Exists(readOnly) &&
                  refused.Message.Contains("access denied", StringComparison.OrdinalIgnoreCase),
                "Read-only files are refused by Quarantine with an access-denied reason and preserved");
        }
        finally { File.SetAttributes(readOnly, FileAttributes.Normal); }

        string protectedTarget = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            "polar-should-never-exist-" + Guid.NewGuid().ToString("N") + ".tmp");
        var protectedRefusal = await quarantine.QuarantineFileAsync(protectedTarget, "File", "Fixture", "verified", "op", default);
        Check(!protectedRefusal.Success && !File.Exists(protectedTarget),
            "Paths inside protected system roots are refused before any file operation");

        string realTarget = Directory.CreateDirectory(Path.Combine(root, "junction-target")).FullName;
        File.WriteAllText(Path.Combine(realTarget, "data.tmp"), "junction target fixture");
        string junction = Path.Combine(root, "junction-link");
        bool junctionMade = false;
        try
        {
            var start = new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{junction}\" \"{realTarget}\"")
            { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            using var process = Process.Start(start)!;
            process.WaitForExit(5000);
            junctionMade = process.ExitCode == 0 && Directory.Exists(junction);
        }
        catch { }
        if (junctionMade)
        {
            string linkedFile = Path.Combine(junction, "data.tmp");
            var linkRefusal = await quarantine.QuarantineFileAsync(linkedFile, "File", "Fixture", "verified", "op", default);
            Check(!linkRefusal.Success && File.Exists(Path.Combine(realTarget, "data.tmp")) &&
                  (linkRefusal.Message.Contains("link", StringComparison.OrdinalIgnoreCase) ||
                   linkRefusal.Message.Contains("junction", StringComparison.OrdinalIgnoreCase)),
                "Reparse points (junctions) are refused by Quarantine and their target is untouched");
            try { Directory.Delete(junction, false); } catch { }
        }
        else Console.WriteLine("NOTE Junction creation is unavailable in this environment; reparse-point refusal was not exercised.");

        string owned = Directory.CreateDirectory(Path.Combine(app, "owned-data")).FullName;
        Directory.CreateDirectory(Path.Combine(owned, "profiles"));
        File.WriteAllText(Path.Combine(owned, "cache.bin"), "routine owned file");
        File.WriteAllText(Path.Combine(owned, "profiles", "save.sav"), "personal save payload");
        var movedDir = await quarantine.QuarantineDirectoryAsync(owned, "Owned data", "Fixture", "explicit review approved", "op", default);
        Check(movedDir.Success && movedDir.Entry != null && !Directory.Exists(owned) && movedDir.Bytes > 0,
            "An approved owned-data folder is moved intact into Quarantine");
        var dirRestore = await quarantine.RestoreAsync(movedDir.Entry!.Id);
        Check(dirRestore.Success && File.Exists(Path.Combine(owned, "profiles", "save.sav")) &&
              File.ReadAllText(Path.Combine(owned, "profiles", "save.sav")) == "personal save payload" &&
              File.ReadAllText(Path.Combine(owned, "cache.bin")) == "routine owned file",
            "Restoring a quarantined owned-data folder keeps personal and routine contents intact");
    }

    private static async Task DataPolicyChecksAsync(string root)
    {
        var quarantine = new QuarantineService(Path.Combine(root, "quarantine-dp"));
        string dataRoot = Directory.CreateDirectory(Path.Combine(root, "owned-routine")).FullName;
        Directory.CreateDirectory(Path.Combine(dataRoot, "saves"));
        File.WriteAllText(Path.Combine(dataRoot, "cache.tmp"), "routine owned cache");
        File.WriteAllText(Path.Combine(dataRoot, "settings.json"), "personal settings");
        File.WriteAllText(Path.Combine(dataRoot, "saves", "slot1.sav"), "personal save");
        var owner = new InstalledProgram("Data Policy Fixture " + Guid.NewGuid().ToString("N"),
            "Fixture Publisher", "1.0", dataRoot);
        var result = await new DirectRemovalService().RemoveFilesAsync(owner, Array.Empty<InstalledProgram>(),
            null, default, quarantine);
        Check(!File.Exists(Path.Combine(dataRoot, "cache.tmp")) && result.Removed == 1 && result.Bytes > 0 &&
              quarantine.List().Any(entry => LeftoverService.EqualPath(entry.OriginalPath, Path.Combine(dataRoot, "cache.tmp")) && entry.Restorable),
            "Owned-data routine files go through Quarantine in DirectRemovalService");
        Check(File.Exists(Path.Combine(dataRoot, "settings.json")) &&
              File.ReadAllText(Path.Combine(dataRoot, "saves", "slot1.sav")) == "personal save" &&
              File.ReadAllText(Path.Combine(dataRoot, "settings.json")) == "personal settings" &&
              result.Messages.Any(message => message.Contains("Preserved personal/settings data", StringComparison.Ordinal)),
            "The central data policy blocks personal settings and saves inside owned data even on direct calls");
        Check(Directory.Exists(Path.Combine(dataRoot, "saves")) && Directory.Exists(dataRoot),
            "Folders that still hold personal data are retained");
        foreach (string name in new[] { "settings.json", "saves\\slot1.sav", "app.config", "userdata\\profile.dat" })
            Check(RemovalDataPolicy.Preserve(Path.Combine(dataRoot, name), dataRoot),
                "Central data policy protects " + name);
        Check(RemovalDataPolicy.Preserve(Path.Combine(root, "outside.tmp"), dataRoot),
            "Central data policy rejects paths outside the verified root");
    }

    private static async Task DeepScanAndReporterChecksAsync(string root)
    {
        var quarantine = new QuarantineService(Path.Combine(root, "quarantine-deep"));
        string backup = Path.Combine(root, "registry-backups");
        string install = Directory.CreateDirectory(Path.Combine(root, "DeepApp")).FullName;
        Directory.CreateDirectory(Path.Combine(install, "profiles"));
        string routine = Path.Combine(install, "routine.tmp");
        string large = Path.Combine(install, "large.bin");
        string personalSettings = Path.Combine(install, "settings.json");
        string personalProfile = Path.Combine(install, "profiles", "user.sav");
        File.WriteAllText(routine, "disposable routine leftover");
        File.WriteAllText(large, new string('x', 200));
        File.WriteAllText(personalSettings, "personal settings fixture");
        File.WriteAllText(personalProfile, "personal profile fixture");
        string token = Guid.NewGuid().ToString("N")[..6];
        var app = new InstalledProgram("DeepEngine" + token, "DeepVendor" + token, "1.0", install);
        var snapshot = new UninstallSnapshot(app, Array.Empty<RegistryLeftover>(), Array.Empty<ShortcutLeftover>(),
            Array.Empty<OwnedDataFolder>(), new[] { Path.Combine(install, "DeepApp.exe") });
        var service = new DeepLeftoverService(backup, quarantine,
            limits: new DeepLeftoverLimits(MaxFiles: 100, MaxDirectories: 100, MaxEntries: 1000, MaxHashedFileBytes: 64));

        var reporter = new RemovalOperationReporter(app.Name);
        var events = new List<RemovalStageSnapshot>();
        reporter.Updated += snapshotEvent => { lock (events) events.Add(snapshotEvent); };
        var scan = await service.ScanWithReportAsync(snapshot, new[] { app }, true, default, reporter);

        var routineCandidate = scan.Candidates.SingleOrDefault(candidate =>
            candidate.Category == "File" && candidate.Path == routine);
        var largeCandidate = scan.Candidates.SingleOrDefault(candidate =>
            candidate.Category == "File" && candidate.Path == large);
        var personalCandidates = scan.Candidates.Where(candidate => candidate.Category == "Personal data").ToArray();
        Check(routineCandidate is { Classification: DeepLeftoverClass.Confirmed, Restorable: true, Selectable: true, DefaultSelected: true },
            "A routine unhashed-then-verified installation file is Confirmed and restorable");
        Check(largeCandidate is { Classification: DeepLeftoverClass.NeedsReview, DefaultSelected: false, Selectable: true, Restorable: true },
            "A file above the hash limit needs explicit review and is never selected automatically");
        Check(personalCandidates.Length == 2 &&
              personalCandidates.Any(candidate => candidate.Path == personalSettings) &&
              personalCandidates.Any(candidate => candidate.Path == personalProfile) &&
              personalCandidates.All(candidate => candidate.Classification == DeepLeftoverClass.Protected &&
                  !candidate.Selectable && !candidate.DefaultSelected),
            "Personal settings and profile files are Protected and can never be selected");
        Check(!scan.IsPartial && scan.PartialReasons.Count == 0 &&
              largeCandidate.Classification == DeepLeftoverClass.NeedsReview && File.Exists(large),
            "Unverified large files are preserved for explicit review without making the deep scan partial");

        var confirmed = scan.Candidates.Where(candidate => candidate.Classification == DeepLeftoverClass.Confirmed).ToList();
        var protectedItems = scan.Candidates.Where(candidate => candidate.Classification == DeepLeftoverClass.Protected).ToList();
        var applied = await service.ApplyAsync(confirmed.Concat(protectedItems), null, default, reporter,
            scan.IsPartial, scan.PartialReasons);
        Check(!File.Exists(routine) && applied.Quarantined >= 1 && applied.QuarantinedPaths.Contains(routine) &&
              applied.Messages.Any(message => message.StartsWith("Quarantined remaining file:", StringComparison.Ordinal)),
            "Confirmed routine file is moved to Quarantine by the unified Apply path");
        Check(quarantine.List().Any(entry => LeftoverService.EqualPath(entry.OriginalPath, routine) && entry.Restorable),
            "Applied routine file is listed in Quarantine with restore metadata");
        Check(quarantine.List().All(entry => entry.Category != "Registry"),
            "Registry entries are never stored as file-restorable quarantine items");
        Check(File.Exists(personalSettings) && File.Exists(personalProfile) && File.Exists(large) &&
              File.ReadAllText(personalSettings) == "personal settings fixture" &&
              File.ReadAllText(personalProfile) == "personal profile fixture",
            "Protected and unapproved items are left untouched even if passed to Apply");
        Check(applied.ProtectedExcluded >= 2 && applied.ProtectedPaths.Contains(personalSettings) &&
              applied.ProtectedPaths.Contains(personalProfile),
            "Protected items are counted and excluded with their paths reported");
        Check(!applied.Partial && applied.PartialReasons.Count == 0,
            "Apply keeps a complete status when only unverified large files were preserved for review");

        RemovalStageSnapshot[] reported;
        lock (events) reported = events.ToArray();
        Check(reported.All(item => item.ProgramName == app.Name && item.OperationId == reporter.OperationId),
            "Every live event carries the real operation and program identity");
        Check(reported.Any(item => item.Stage == RemovalStage.Registry && item.State == RemovalStageState.Completed) &&
              reported.Any(item => item.Stage == RemovalStage.AppDataProgramData && item.State == RemovalStageState.Running) &&
              reported.Any(item => item.Stage == RemovalStage.ProgramFiles && item.State == RemovalStageState.Running) &&
              reported.Any(item => item.Stage == RemovalStage.ProgramFiles && item.State == RemovalStageState.Completed &&
                  item.Message.Contains("scan finished", StringComparison.OrdinalIgnoreCase)),
            "Engine reports real Registry, AppData/ProgramData and Program Files stage events; a complete scan ends Completed even when unverified files are preserved");
        Check(reported.Any(item => item.Stage == RemovalStage.ServicesAndTasks && item.State == RemovalStageState.Unsupported),
            "Services and scheduled tasks are reported as explicitly Unsupported instead of faked");
        Check(reported.Any(item => item.Stage == RemovalStage.QuarantineOrDelete && item.State == RemovalStageState.Running) &&
              reported.Any(item => item.Stage == RemovalStage.QuarantineOrDelete && item.State == RemovalStageState.Completed &&
                  item.Processed >= 1 && item.Processed <= confirmed.Count && item.Errors == 0 && item.Warnings >= applied.ProtectedExcluded),
            "Quarantine/Delete stage events carry real processed/errors/warnings counters and complete when cleanup finished");
        int orderedCount = confirmed.Count + protectedItems.Count;
        var quarantineStage = reporter.Snapshot(RemovalStage.QuarantineOrDelete);
        Check(quarantineStage != null && quarantineStage.HasMeasurableProgress &&
              quarantineStage.ProgressTotal == orderedCount && quarantineStage.ProgressCurrent == orderedCount &&
              reported.Any(item => item.Stage == RemovalStage.QuarantineOrDelete && item.State == RemovalStageState.Running &&
                  item.HasMeasurableProgress && item.ProgressTotal == orderedCount && item.ProgressCurrent == 0) &&
              reported.Any(item => item.Stage == RemovalStage.QuarantineOrDelete && item.State == RemovalStageState.Running &&
                  item.HasMeasurableProgress && item.ProgressTotal == orderedCount && item.ProgressCurrent > 0 && item.ProgressCurrent < orderedCount),
            "Deep cleanup reports real item-position progress with a known total from the actual selected item count");

        var progressReporter = new RemovalOperationReporter("ProgressFixtures");
        RemovalStageSnapshot? progressEvent = null;
        progressReporter.Updated += snapshotEvent => progressEvent = snapshotEvent;
        progressReporter.Report(RemovalStage.ProgramFiles, RemovalStageState.Running, "phase one",
            progressCurrent: 2, progressTotal: 4);
        Check(progressEvent != null && progressEvent.HasMeasurableProgress &&
              progressEvent.ProgressCurrent == 2 && progressEvent.ProgressTotal == 4 &&
              Math.Abs(progressEvent.ProgressFraction - 0.5) < 0.0001,
            "Reporter exposes real progress current/total and a measurable fraction");
        progressReporter.Report(RemovalStage.ProgramFiles, RemovalStageState.Running, "phase two without a total");
        Check(progressEvent != null && !progressEvent.HasMeasurableProgress && progressEvent.ProgressTotal == 0 &&
              progressEvent.ProgressCurrent == 0,
            "A new running phase with no known total clears stale progress back to indeterminate");
        progressReporter.Report(RemovalStage.ProgramFiles, RemovalStageState.Completed, "phase two done");
        Check(progressReporter.Snapshots().Count == 1 &&
              progressReporter.Snapshots()[0].State == RemovalStageState.Completed &&
              RemovalStages.Checklist.Count == 10 && RemovalStages.Checklist.Distinct().Count() == 10,
            "Reporter returns consistent snapshots and the checklist covers every real stage once");
        var programFiles = reporter.Snapshot(RemovalStage.ProgramFiles);
        Check(programFiles != null && programFiles.Examined > 0 && programFiles.Found >= scan.Candidates.Count,
            "Program Files stage counters come from the completed scan");
        Check(RemovalStageText.Line(reported.First(), false).Contains("—", StringComparison.Ordinal) &&
              RemovalStageText.Line(reported.First(), true).Contains("—", StringComparison.Ordinal) &&
              RemovalStageText.Title(RemovalStage.QuarantineOrDelete, false).Contains("Quarantining", StringComparison.Ordinal) &&
              RemovalStageText.Title(RemovalStage.QuarantineOrDelete, true).Contains("عزل", StringComparison.Ordinal),
            "Stage lines are produced in both English and Arabic from real snapshots");

        var restore = await quarantine.RestoreAsync(quarantine.List().Single(entry => LeftoverService.EqualPath(entry.OriginalPath, routine)).Id);
        Check(restore.Success && File.ReadAllText(routine) == "disposable routine leftover",
            "The unified engine's quarantined leftover can be restored byte-for-byte");
    }

    private static (RemovalOperationReporter Reporter, List<RemovalStageSnapshot> Events) TrackedReporter(string name)
    {
        var reporter = new RemovalOperationReporter(name);
        var events = new List<RemovalStageSnapshot>();
        reporter.Updated += snapshot => { lock (events) events.Add(snapshot); };
        return (reporter, events);
    }

    private static void AssertNoRunningAfterFinalize(RemovalOperationReporter reporter, List<RemovalStageSnapshot> events, BatchItemOutcome outcome,
        string label, RemovalStageState expectedCompleted, bool requireCompletedStageLast = true)
    {
        RemovalStageSnapshot[] recorded;
        lock (events) recorded = events.ToArray();
        var final = reporter.Snapshots();
        Check(final.Select(snapshot => snapshot.Stage).OrderBy(stage => stage).SequenceEqual(RemovalStages.Checklist.OrderBy(stage => stage)) &&
              final.All(snapshot => snapshot.State != RemovalStageState.Running && snapshot.State != RemovalStageState.Pending) &&
              final.Where(snapshot => snapshot.Stage != RemovalStage.Completed)
                  .All(snapshot => !string.IsNullOrWhiteSpace(snapshot.Message)),
            label + ": every checklist stage settles with an explicit terminal state and reason");
        Check(final.Single(snapshot => snapshot.Stage == RemovalStage.Completed).State == expectedCompleted &&
              (!requireCompletedStageLast || recorded[^1].Stage == RemovalStage.Completed) &&
              recorded.Count(snapshot => snapshot.Stage == RemovalStage.Completed) >= 1,
            label + ": completion is published last with the expected terminal state");
        // Replay every published event: no later stage may show Completed
        // while any earlier checklist stage is still Running.
        var states = new Dictionary<RemovalStage, RemovalStageState>();
        foreach (var item in recorded)
        {
            states[item.Stage] = item.State;
            int index = RemovalStages.Checklist.ToList().IndexOf(item.Stage);
            if (item.State == RemovalStageState.Completed)
                for (int earlier = 0; earlier < index; earlier++)
                    Check(!(states.TryGetValue(RemovalStages.Checklist[earlier], out var state) && state == RemovalStageState.Running),
                        label + ": " + RemovalStages.Checklist[earlier] + " never remains Running when later " + item.Stage + " completes");
        }
    }

    private static async Task LifecycleChecksAsync(string root)
    {
        // 1) Microsoft Store package route: success, partial/manual and failure
        // use exactly the same checklist lifecycle and terminal summary.
        foreach (var outcome in new[] { BatchItemOutcome.Succeeded, BatchItemOutcome.Manual, BatchItemOutcome.Failed })
        {
            var (storeReporter, storeEvents) = TrackedReporter("Store App " + outcome);
            storeReporter.Report(RemovalStage.Analyzing, RemovalStageState.Running, "Verifying Store package route");
            storeReporter.Report(RemovalStage.Analyzing, RemovalStageState.Completed, "Microsoft Store package route verified and prepared", examined: 1, found: 1);
            storeReporter.Report(RemovalStage.OfficialUninstaller, RemovalStageState.Skipped, "Microsoft Store package removal route; the official uninstaller is not used");
            RemovalRouteReports.StoreStarted(storeReporter);
            static StoreStageOutcome StoreOutcome(RemovalStageState state, string message) =>
                new(state, message, RemovalStageStateInfo.FallbackExplanation(state, message));
            StoreLeftoverScan? storeScan = null;
            StoreLeftoverResult? storeLeftovers = null;
            if (outcome == BatchItemOutcome.Succeeded)
            {
                storeScan = new StoreLeftoverScan(
                    new[] { "Store.Fixture_app" }, new[] { @"C:\fixtures\Packages\Store.Fixture_app" },
                    Array.Empty<StoreLeftoverItem>(), false, Array.Empty<string>(), 1, true, false,
                    StoreOutcome(RemovalStageState.NotRequired, "Exact package folder absent; Windows manages WindowsApps"),
                    StoreOutcome(RemovalStageState.Completed, "Targeted package data assessment finished"),
                    StoreOutcome(RemovalStageState.NotRequired, "Exact package registration verified absent; no broad registry cleanup"),
                    StoreLeftoverService.ServicesOutcome());
                storeLeftovers = new StoreLeftoverResult(storeScan, 0, 0, 0,
                    Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>(),
                    StoreOutcome(RemovalStageState.NotRequired, "No confirmed cache/temp leftover required quarantine"));
            }
            RemovalRouteReports.StoreFinished(storeReporter, outcome,
                outcome == BatchItemOutcome.Succeeded ? "Microsoft Store package removed and verified gone."
                : outcome == BatchItemOutcome.Failed ? "Microsoft Store removal stopped before verification."
                : "Microsoft Store package removal is incomplete; verification did not confirm removal.",
                storeScan, storeLeftovers);
            storeReporter.FinalizeLifecycle(outcome, "Store lifecycle fixture");
            var storeFinal = storeReporter.Snapshots().ToDictionary(snapshot => snapshot.Stage);
            var expectedDirect = outcome == BatchItemOutcome.Succeeded ? RemovalStageState.Completed
                : outcome == BatchItemOutcome.Failed ? RemovalStageState.Failed : RemovalStageState.Incomplete;
            var expectedVerify = outcome == BatchItemOutcome.Succeeded ? RemovalStageState.Completed : RemovalStageState.Incomplete;
            var expectedFinal = outcome == BatchItemOutcome.Succeeded ? RemovalStageState.Completed
                : outcome == BatchItemOutcome.Failed ? RemovalStageState.Failed : RemovalStageState.Incomplete;
            var expectedProgramFiles = outcome == BatchItemOutcome.Succeeded ? RemovalStageState.NotRequired : RemovalStageState.NotCompleted;
            var expectedAppData = outcome == BatchItemOutcome.Succeeded ? RemovalStageState.Completed : RemovalStageState.NotCompleted;
            var expectedRegistry = outcome == BatchItemOutcome.Succeeded ? RemovalStageState.NotRequired : RemovalStageState.NotCompleted;
            var expectedQuarantine = outcome == BatchItemOutcome.Succeeded ? RemovalStageState.NotRequired : RemovalStageState.NotCompleted;
            AssertNoRunningAfterFinalize(storeReporter, storeEvents, outcome,
                "Store " + outcome + " lifecycle", expectedFinal);
            Check(storeFinal[RemovalStage.DirectRemoval].State == expectedDirect &&
                  storeFinal[RemovalStage.ProgramFiles].State == expectedProgramFiles &&
                  storeFinal[RemovalStage.AppDataProgramData].State == expectedAppData &&
                  storeFinal[RemovalStage.Registry].State == expectedRegistry &&
                  storeFinal[RemovalStage.ServicesAndTasks].State == RemovalStageState.Unsupported &&
                  storeFinal[RemovalStage.ServicesAndTasks].Message.Contains("not supported", StringComparison.OrdinalIgnoreCase) &&
                  storeFinal[RemovalStage.Verification].State == expectedVerify &&
                  storeFinal[RemovalStage.QuarantineOrDelete].State == expectedQuarantine &&
                  storeFinal[RemovalStage.QuarantineOrDelete].Message.Length > 20 &&
                  storeFinal.Values.Where(snapshot => snapshot.Stage != RemovalStage.Completed &&
                          RemovalStageStateInfo.NeedsExplanation(snapshot.State))
                      .All(snapshot => snapshot.Explanation is { } explanation &&
                          explanation.Why.English.Length > 0 && explanation.Why.Arabic.Length > 0 &&
                          explanation.Verified.English.Length > 0 && explanation.Unchecked.Arabic.Length > 0),
                "Store " + outcome + ": route stages report real DirectRemoval and Verification states, targeted leftover states with explanations, and unsupported services");
            Check(storeEvents.All(item => !(item.Stage == RemovalStage.ServicesAndTasks && item.State == RemovalStageState.Completed)),
                "Store " + outcome + ": unsupported services are never reported Completed");
        }

        // 2) Successful conventional (official) uninstaller route using the real
        // engine cleanup and a fixture removed before its completion callback.
        string officialRoot = Directory.CreateDirectory(Path.Combine(root, "OfficialFixture", "OfficialFixtureApp")).FullName;
        string officialFile = Path.Combine(officialRoot, "leftover.tmp");
        File.WriteAllText(officialFile, "official cleanup fixture");
        var officialApp = new InstalledProgram("OfficialFixtureApp", "OfficialFixtureVendor", "1.0", officialRoot);
        var officialSnapshot = new UninstallSnapshot(officialApp, Array.Empty<RegistryLeftover>(), Array.Empty<ShortcutLeftover>(),
            Array.Empty<OwnedDataFolder>(), new[] { Path.Combine(officialRoot, "OfficialFixtureApp.exe") });
        string officialQuarantineRoot = Path.Combine(root, "quarantine-official");
        var officialEngine = new RemovalEngine(quarantine: new QuarantineService(officialQuarantineRoot));
        var officialPlan = await officialEngine.PlanAsync(officialSnapshot, new[] { officialApp }, false, default);
        // The official uninstaller has removed the installation before
        // CompleteRemovalAsync verifies and cleans what remains.
        Directory.Delete(officialRoot, true);
        var (officialReporter, officialEvents) = TrackedReporter(officialApp.Name);
        officialReporter.Report(RemovalStage.Analyzing, RemovalStageState.Running, "Verifying official uninstall route");
        officialReporter.Report(RemovalStage.Analyzing, RemovalStageState.Completed, "Uninstall route verified and removal plan prepared", examined: 1, found: 1);
        officialReporter.Report(RemovalStage.OfficialUninstaller, RemovalStageState.Running, "Official uninstaller started; monitoring the installation state");
        officialReporter.Report(RemovalStage.OfficialUninstaller, RemovalStageState.Completed, "Official removal verified: main executable removed", examined: 1, found: 1, processed: 1);
        var officialPass = await officialEngine.ExecuteAsync(officialPlan, new[] { officialApp }, null, default,
            removalVerified: true, reporter: officialReporter, deferVerificationTerminal: true);
        var officialDeep = new DeepLeftoverService(Path.Combine(root, "backup-official"),
            new QuarantineService(officialQuarantineRoot), limits: new DeepLeftoverLimits(MaxFiles: 100, MaxDirectories: 100, MaxEntries: 1000));
        var officialScan = await officialDeep.ScanWithReportAsync(officialSnapshot, new[] { officialApp }, true, default, officialReporter);
        var officialConfirmed = officialScan.Candidates.Where(candidate => candidate.Classification == DeepLeftoverClass.Confirmed && candidate.Selectable).ToArray();
        if (officialConfirmed.Length > 0)
            await officialDeep.ApplyAsync(officialConfirmed, null, default, officialReporter, officialScan.IsPartial, officialScan.PartialReasons, deferTerminal: true);
        else
            officialReporter.DeferTerminal(RemovalStage.QuarantineOrDelete, RemovalStageState.Skipped,
                officialScan.IsPartial ? "Deep scan was partial; no confirmed leftover was available for quarantine" : "No verified leftover was found for quarantine");
        officialReporter.FinalizeLifecycle(BatchItemOutcome.Succeeded, "Official removal verified and cleanup finished");
        AssertNoRunningAfterFinalize(officialReporter, officialEvents, BatchItemOutcome.Succeeded,
            "Official uninstaller success lifecycle", RemovalStageState.Completed);
        var officialFinal = officialReporter.Snapshots().ToDictionary(snapshot => snapshot.Stage);
        Check(officialFinal[RemovalStage.OfficialUninstaller].State == RemovalStageState.Completed &&
              officialFinal[RemovalStage.Analyzing].State == RemovalStageState.Completed &&
              officialFinal[RemovalStage.Verification].State == RemovalStageState.Completed &&
              officialFinal.Values.All(snapshot => snapshot.State != RemovalStageState.Running),
            "Conventional uninstaller success finalizes Analyzing, OfficialUninstaller and Verification without a stuck Running stage");

        // 3) Successful direct removal route using the real engine, quarantine
        // and post-removal deep scan.
        string directRoot = Directory.CreateDirectory(Path.Combine(root, "DirectFixture", "DirectFixtureApp")).FullName;
        string routineFile = Path.Combine(directRoot, "cache.tmp");
        File.WriteAllText(routineFile, "direct lifecycle leftover");
        Directory.CreateDirectory(Path.Combine(directRoot, "empty-child"));
        var directApp = new InstalledProgram("DirectFixtureApp", "DirectFixtureVendor", "1.0", directRoot);
        var directSnapshot = new UninstallSnapshot(directApp, Array.Empty<RegistryLeftover>(), Array.Empty<ShortcutLeftover>(),
            Array.Empty<OwnedDataFolder>(), new[] { Path.Combine(directRoot, "DirectFixtureApp.exe") });
        string directQuarantineRoot = Path.Combine(root, "quarantine-direct");
        var directQuarantine = new QuarantineService(directQuarantineRoot);
        var directEngine = new RemovalEngine(quarantine: directQuarantine);
        var directPlan = await directEngine.PlanAsync(directSnapshot, new[] { directApp }, true, default);
        var (directReporter, directEvents) = TrackedReporter(directApp.Name);
        directReporter.Report(RemovalStage.Analyzing, RemovalStageState.Running, "Checking direct removal capabilities");
        directReporter.Report(RemovalStage.Analyzing, RemovalStageState.Completed, "Removal plan prepared", examined: directPlan.Files.Count, found: directPlan.Files.Count + directPlan.Directories.Count);
        directReporter.Report(RemovalStage.OfficialUninstaller, RemovalStageState.Skipped, "Direct removal route; the official uninstaller is not used");
        var directPass = await directEngine.ExecuteAsync(directPlan, new[] { directApp }, null, default,
            removalVerified: false, reporter: directReporter, deferVerificationTerminal: true);
        var directDeep = new DeepLeftoverService(Path.Combine(root, "backup-direct"), directQuarantine,
            limits: new DeepLeftoverLimits(MaxFiles: 100, MaxDirectories: 100, MaxEntries: 1000));
        var directScan = await directDeep.ScanWithReportAsync(directSnapshot, new[] { directApp }, true, default, directReporter);
        var directConfirmed = directScan.Candidates.Where(candidate => candidate.Classification == DeepLeftoverClass.Confirmed && candidate.Selectable).ToArray();
        if (directConfirmed.Length > 0)
            await directDeep.ApplyAsync(directConfirmed, null, default, directReporter, directScan.IsPartial, directScan.PartialReasons, deferTerminal: true);
        else
            directReporter.DeferTerminal(RemovalStage.QuarantineOrDelete, RemovalStageState.Skipped,
                directScan.IsPartial ? "Deep scan was partial; no confirmed leftover was available for quarantine" : "No verified leftover was found for quarantine");
        // Before finalization the deferred later stages are not falsely
        // published Completed while Verification has not settled.
        Check(directReporter.Snapshot(RemovalStage.Verification)?.State == RemovalStageState.Running &&
              directReporter.Snapshot(RemovalStage.QuarantineOrDelete)?.State == RemovalStageState.Running &&
              directReporter.Snapshot(RemovalStage.Completed) == null,
            "Direct removal: deferred Verification and Quarantine stay Running until their checklist turn instead of completing early");
        directReporter.FinalizeLifecycle(BatchItemOutcome.Succeeded, "Direct removal verified and cleanup finished");
        AssertNoRunningAfterFinalize(directReporter, directEvents, BatchItemOutcome.Succeeded,
            "Direct removal success lifecycle", RemovalStageState.Completed);
        var directFinal = directReporter.Snapshots().ToDictionary(snapshot => snapshot.Stage);
        Check(!File.Exists(routineFile) && !Directory.Exists(directRoot) &&
              directFinal[RemovalStage.DirectRemoval].State == RemovalStageState.Completed &&
              directFinal[RemovalStage.ProgramFiles].State == RemovalStageState.Completed &&
              directFinal[RemovalStage.Verification].State == RemovalStageState.Completed &&
              directFinal[RemovalStage.ServicesAndTasks].State == RemovalStageState.Unsupported &&
              directEvents.All(item => !(item.Stage == RemovalStage.ServicesAndTasks && item.State == RemovalStageState.Completed)),
            "Direct removal success executes real quarantine, reports unsupported stages honestly and settles every stage");

        // 4) Failed removal and finalization while stages are still Running.
        var (failedReporter, failedEvents) = TrackedReporter("Failed App");
        failedReporter.Report(RemovalStage.Analyzing, RemovalStageState.Completed, "Removal plan prepared");
        failedReporter.Report(RemovalStage.OfficialUninstaller, RemovalStageState.Skipped, "Direct route; official uninstaller not used");
        failedReporter.Report(RemovalStage.DirectRemoval, RemovalStageState.Running, "Removing verified files", progressCurrent: 1, progressTotal: 4);
        failedReporter.Report(RemovalStage.ProgramFiles, RemovalStageState.Running, "Processing verified file 1 of 4", progressCurrent: 1, progressTotal: 4);
        failedReporter.FinalizeLifecycle(BatchItemOutcome.Failed, "Synthetic item failure while stages were running");
        AssertNoRunningAfterFinalize(failedReporter, failedEvents, BatchItemOutcome.Failed,
            "Failed removal while Running", RemovalStageState.Failed);
        var failedFinal = failedReporter.Snapshots().ToDictionary(snapshot => snapshot.Stage);
        Check(failedFinal[RemovalStage.DirectRemoval].State == RemovalStageState.Failed &&
              failedFinal[RemovalStage.ProgramFiles].State == RemovalStageState.Failed &&
              failedFinal[RemovalStage.ServicesAndTasks].State == RemovalStageState.Unsupported &&
              failedFinal[RemovalStage.Verification].State == RemovalStageState.Skipped &&
              failedFinal[RemovalStage.Completed].Message.Contains("Synthetic item failure", StringComparison.Ordinal),
            "Failed removal turns Running stages into Failed, fills missing stages with Skipped/Unsupported reasons and never fakes completion");

        var (manualReporter, manualEvents) = TrackedReporter("Cancelled App");
        manualReporter.Report(RemovalStage.Analyzing, RemovalStageState.Completed, "Removal plan prepared");
        manualReporter.Report(RemovalStage.DirectRemoval, RemovalStageState.Running, "Removing verified files");
        manualReporter.FinalizeLifecycle(BatchItemOutcome.Manual, "Cancelled while DirectRemoval was running");
        AssertNoRunningAfterFinalize(manualReporter, manualEvents, BatchItemOutcome.Manual,
            "Finalization while Running (manual)", RemovalStageState.Incomplete);
        var manualFinal = manualReporter.Snapshots().ToDictionary(snapshot => snapshot.Stage);
        Check(manualFinal[RemovalStage.DirectRemoval].State == RemovalStageState.Incomplete,
            "Finalization while a stage is Running shows Incomplete rather than a fake Completed checkmark");

        // 5) Partial scan + deferred deep Apply: counters merge without double
        // counting and the terminal stage order is ordered and truthful.
        string partialRoot = Directory.CreateDirectory(Path.Combine(root, "PartialLifecycle", "PartialLifecycleApp")).FullName;
        for (int i = 0; i < 4; i++) File.WriteAllText(Path.Combine(partialRoot, $"part{i}.tmp"), "partial lifecycle " + i);
        var partialApp = new InstalledProgram("PartialLifecycleApp", "PartialLifecycleVendor", "1.0", partialRoot);
        var partialSnapshot = new UninstallSnapshot(partialApp, Array.Empty<RegistryLeftover>(), Array.Empty<ShortcutLeftover>(),
            Array.Empty<OwnedDataFolder>(), new[] { Path.Combine(partialRoot, "PartialLifecycleApp.exe") });
        var partialService = new DeepLeftoverService(Path.Combine(root, "backup-partial"),
            new QuarantineService(Path.Combine(root, "quarantine-partial")),
            limits: new DeepLeftoverLimits(MaxFiles: 1, MaxDirectories: 50, MaxEntries: 100, MaxHashedFileBytes: 64 * 1024 * 1024));
        var (partialReporter, partialEvents) = TrackedReporter(partialApp.Name);
        partialReporter.Report(RemovalStage.Analyzing, RemovalStageState.Completed, "Removal plan prepared");
        partialReporter.Report(RemovalStage.OfficialUninstaller, RemovalStageState.Skipped, "Direct route; official uninstaller not used");
        partialReporter.Report(RemovalStage.DirectRemoval, RemovalStageState.Running, "Removing verified files");
        partialReporter.Report(RemovalStage.DirectRemoval, RemovalStageState.Completed, "Removing verified files finished", processed: 1);
        var partialScan = await partialService.ScanWithReportAsync(partialSnapshot, new[] { partialApp }, true, default, partialReporter);
        var partialSelected = partialScan.Candidates.Where(candidate => candidate.Classification != DeepLeftoverClass.Protected).ToArray();
        var partialApplied = await partialService.ApplyAsync(partialSelected, null, default, partialReporter,
            partialScan.IsPartial, partialScan.PartialReasons, deferTerminal: true);
        partialReporter.Report(RemovalStage.Verification, RemovalStageState.Running, "Verifying that nothing remains");
        partialReporter.DeferTerminal(RemovalStage.Verification, RemovalStageState.Incomplete, "Removal verified, but the deep leftover scan was partial");
        Check(partialReporter.Snapshot(RemovalStage.Completed) == null &&
              partialReporter.Snapshot(RemovalStage.QuarantineOrDelete)?.State == RemovalStageState.Running &&
              partialReporter.Snapshot(RemovalStage.Verification)?.State == RemovalStageState.Running,
            "Partial scan: deferred cleanup and verification do not publish a premature Completed stage");
        partialReporter.FinalizeLifecycle(BatchItemOutcome.Succeeded, "Partial scan completed with explicit incomplete state");
        AssertNoRunningAfterFinalize(partialReporter, partialEvents, BatchItemOutcome.Succeeded,
            "Partial scan lifecycle", RemovalStageState.Incomplete);
        var partialFinal = partialReporter.Snapshots().ToDictionary(snapshot => snapshot.Stage);
        int selectedCount = partialSelected.Length;
        Check(partialScan.IsPartial && partialFinal[RemovalStage.ProgramFiles].State == RemovalStageState.Incomplete &&
              partialFinal[RemovalStage.QuarantineOrDelete].State == RemovalStageState.Incomplete &&
              partialFinal[RemovalStage.Verification].State == RemovalStageState.Incomplete &&
              partialFinal[RemovalStage.QuarantineOrDelete].Processed == partialApplied.Removed &&
              partialFinal[RemovalStage.QuarantineOrDelete].Processed <= selectedCount &&
              partialFinal[RemovalStage.ProgramFiles].Message.Contains("partial", StringComparison.OrdinalIgnoreCase),
            "Partial scan finalization keeps ProgramFiles, Verification and QuarantineIncomplete with real counters and reasons");

        // 6) Missing unsupported services are finalized explicitly as
        // Unsupported, never as Completed, and the Completed stage is last.
        var (unsupportedReporter, unsupportedEvents) = TrackedReporter("Unsupported Stage App");
        unsupportedReporter.Report(RemovalStage.Analyzing, RemovalStageState.Completed, "Removal plan prepared");
        unsupportedReporter.Report(RemovalStage.DirectRemoval, RemovalStageState.Completed, "Direct plan finished", processed: 1);
        unsupportedReporter.Report(RemovalStage.ProgramFiles, RemovalStageState.Completed, "Scan finished", found: 1);
        unsupportedReporter.Report(RemovalStage.Verification, RemovalStageState.Completed, "Verification finished", examined: 1);
        unsupportedReporter.FinalizeLifecycle(BatchItemOutcome.Succeeded, "Lifecycle finalized with explicit unsupported stages");
        AssertNoRunningAfterFinalize(unsupportedReporter, unsupportedEvents, BatchItemOutcome.Succeeded,
            "Unsupported-stage finalization", RemovalStageState.Completed);
        var unsupportedFinal = unsupportedReporter.Snapshots().ToDictionary(snapshot => snapshot.Stage);
        Check(unsupportedFinal[RemovalStage.ServicesAndTasks].State == RemovalStageState.Unsupported &&
              unsupportedFinal[RemovalStage.ServicesAndTasks].Message.Contains("not supported", StringComparison.OrdinalIgnoreCase) &&
              unsupportedFinal[RemovalStage.AppDataProgramData].State == RemovalStageState.Skipped &&
              unsupportedFinal[RemovalStage.Registry].State == RemovalStageState.Skipped &&
              unsupportedFinal[RemovalStage.QuarantineOrDelete].State == RemovalStageState.Skipped &&
              unsupportedEvents.All(item => !(item.Stage == RemovalStage.ServicesAndTasks && item.State == RemovalStageState.Completed)),
            "Unsupported stages are explicitly Unsupported with a reason and skipped stages are filled before the terminal Completed event");

        // 7) Finalization is idempotent and cannot fake completion after a
        // later Running event is followed by another finalize call.
        int completedEventsBefore;
        lock (unsupportedEvents) completedEventsBefore = unsupportedEvents.Count;
        unsupportedReporter.FinalizeLifecycle(BatchItemOutcome.Succeeded, "Lifecycle finalized with explicit unsupported stages");
        lock (unsupportedEvents)
            Check(unsupportedEvents.Count == completedEventsBefore && unsupportedReporter.IsFinalized,
                "Finalizing an already finalized lifecycle is idempotent and emits no duplicate stage events");
    }

    private static async Task PartialLimitChecksAsync(string root)
    {
        string limited = Directory.CreateDirectory(Path.Combine(root, "LimitedApp")).FullName;
        for (int i = 0; i < 4; i++) File.WriteAllText(Path.Combine(limited, $"f{i}.tmp"), "limit fixture " + i);
        string token = Guid.NewGuid().ToString("N")[..6];
        var app = new InstalledProgram("Limited" + token, "LimitVendor" + token, "1.0", limited);
        var snapshot = new UninstallSnapshot(app, Array.Empty<RegistryLeftover>(), Array.Empty<ShortcutLeftover>(),
            Array.Empty<OwnedDataFolder>(), new[] { Path.Combine(limited, "Limited.exe") });
        var service = new DeepLeftoverService(Path.Combine(root, "regbackup-limit"),
            new QuarantineService(Path.Combine(root, "quarantine-limit")),
            limits: new DeepLeftoverLimits(MaxFiles: 1, MaxDirectories: 50, MaxEntries: 100, MaxHashedFileBytes: 64 * 1024 * 1024));
        var reporter = new RemovalOperationReporter(app.Name);
        var scan = await service.ScanWithReportAsync(snapshot, new[] { app }, true, default, reporter);
        Check(scan.IsPartial && scan.PartialReasons.Any(reason => reason.Contains("file limit", StringComparison.OrdinalIgnoreCase)),
            "The scan file limit surfaces a PARTIAL result with an explicit file-limit reason");
        Check(scan.Candidates.Count(candidate => candidate.Category == "File") <= 1,
            "A limited scan never claims more results than the limit allows");
        var programStage = reporter.Snapshot(RemovalStage.ProgramFiles);
        Check(programStage is { State: RemovalStageState.Incomplete },
            "The engine reports the Program Files stage as Incomplete when limits were reached");

        var cancelService = new DeepLeftoverService(Path.Combine(root, "regbackup-cancel"),
            new QuarantineService(Path.Combine(root, "quarantine-cancel")));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        bool cancelledHonored = false;
        try { await cancelService.ScanWithReportAsync(snapshot, new[] { app }, true, cancelled.Token); }
        catch (OperationCanceledException) { cancelledHonored = true; }
        Check(cancelledHonored, "Cancellation stops the deep scan instead of reporting a fake completion");
    }

    private static async Task StageIsolationAndAmbiguityChecksAsync(string root)
    {
        string fixture = Directory.CreateDirectory(Path.Combine(root, "v159-ambiguous")).FullName;
        string token = Guid.NewGuid().ToString("N")[..6];
        string product = "Polar159App" + token;
        string publisher = "Polar159Vendor" + token;
        string install = Directory.CreateDirectory(Path.Combine(fixture, "install")).FullName;
        string otherInstall = Directory.CreateDirectory(Path.Combine(fixture, "other-install")).FullName;
        File.WriteAllText(Path.Combine(install, "leftover.bin"), "first leftover fixture");
        File.WriteAllText(Path.Combine(install, "second.bin"), "second leftover fixture");
        string owned = Directory.CreateDirectory(Path.Combine(fixture, "owned", publisher, product)).FullName;
        File.WriteAllText(Path.Combine(owned, "data.bin"), "owned fixture data");

        string ourKey = "Software\\" + publisher + "\\" + product;
        string otherVendor = publisher + "Other";
        string otherKey = "Software\\" + otherVendor + "\\" + product;
        string sharedVendor = publisher + "Shared";
        string sharedKey = "Software\\" + sharedVendor + "\\" + product;
        string backup = Path.Combine(fixture, "backups");
        string quarantine = Path.Combine(fixture, "quarantine");
        try
        {
            using (var key = Registry.CurrentUser.CreateSubKey(ourKey))
            {
                key!.SetValue("InstallPath", install);
                key.SetValue("Theme", "Dark");
            }
            using (var key = Registry.CurrentUser.CreateSubKey(otherKey))
                key!.SetValue("InstallPath", otherInstall);
            using (var key = Registry.CurrentUser.CreateSubKey(sharedKey))
            {
                key!.SetValue("InstallPath", install);
                key.SetValue("OtherInstallPath", otherInstall);
            }

            var program = new InstalledProgram(product, publisher, "1.0", install);
            var conflicting = new InstalledProgram(product, publisher, "1.0", otherInstall);
            var inventory = new[] { program, conflicting };

            var captured = RegistryCleanupService.CaptureSettings(program, inventory);
            Check(captured.Any(target => target.Path.Equals(ourKey, StringComparison.OrdinalIgnoreCase)),
                "v1.0.159: a shared product name still scans and captures our clearly owned Registry settings");
            Check(captured.All(target => !target.Path.Equals(otherKey, StringComparison.OrdinalIgnoreCase)) &&
                  captured.All(target => !target.Path.Equals(sharedKey, StringComparison.OrdinalIgnoreCase)),
                "v1.0.159: keys referencing the conflicting app or both installations are never claimed");

            var snapshot = new UninstallSnapshot(program, Array.Empty<RegistryLeftover>(), Array.Empty<ShortcutLeftover>(),
                new[] { new OwnedDataFolder(owned, 18, 0, "Fixture product and publisher evidence") },
                new[] { Path.Combine(install, "App.exe") });
            var service = new DeepLeftoverService(backup, new QuarantineService(quarantine),
                limits: new DeepLeftoverLimits(MaxFiles: 1, MaxDirectories: 50, MaxEntries: 100, MaxHashedFileBytes: 64 * 1024 * 1024));
            var reporter = new RemovalOperationReporter(program.Name);
            var scan = await service.ScanWithReportAsync(snapshot, inventory, true, default, reporter);
            var registryStage = reporter.Snapshot(RemovalStage.Registry);
            var programStage = reporter.Snapshot(RemovalStage.ProgramFiles);
            Check(!scan.PartialReasons.Any(reason => reason.Contains("shares the product name", StringComparison.OrdinalIgnoreCase) ||
                                                       reason.Contains("was skipped", StringComparison.OrdinalIgnoreCase)),
                "v1.0.159: an ambiguous product name no longer skips or partially completes the Registry or AppData scan");
            Check(registryStage is { State: RemovalStageState.Completed } &&
                  programStage is { State: RemovalStageState.Incomplete } &&
                  registryStage.Message.Contains("settings scan finished", StringComparison.Ordinal) &&
                  !registryStage.Message.Contains("issues", StringComparison.Ordinal),
                "v1.0.159: Program Files scan issues no longer mark the Registry stage Incomplete; each stage reports its own result");
            Check(scan.Candidates.Any(candidate => candidate.Category == "Settings" &&
                      candidate.Path.Contains("Software\\" + publisher + "\\" + product, StringComparison.OrdinalIgnoreCase) &&
                      candidate.Classification == DeepLeftoverClass.NeedsReview),
                "v1.0.159: the Registry settings candidate is still found for a verified removal with a shared product name");
            var ownedCandidate = scan.Candidates.SingleOrDefault(candidate => candidate.Category == "Owned data" &&
                candidate.Path.Equals(owned, StringComparison.OrdinalIgnoreCase));
            Check(ownedCandidate is { Classification: DeepLeftoverClass.NeedsReview } &&
                  ownedCandidate.Reason.Contains("shares the product name", StringComparison.OrdinalIgnoreCase) &&
                  ownedCandidate.Reason.Contains("preserved", StringComparison.OrdinalIgnoreCase),
                "v1.0.159: owned AppData remains visible for explicit review with a preserved note when another app shares the product name");
        }
        finally
        {
            try { Registry.CurrentUser.DeleteSubKeyTree("Software\\" + publisher, false); } catch { }
            try { Registry.CurrentUser.DeleteSubKeyTree("Software\\" + otherVendor, false); } catch { }
            try { Registry.CurrentUser.DeleteSubKeyTree("Software\\" + sharedVendor, false); } catch { }
            try { Directory.Delete(fixture, true); } catch { }
        }
    }

    private static async Task BatchAssessmentChecksAsync(string root)
    {
        string token = Guid.NewGuid().ToString("N")[..6];
        string product = "Assess" + token;
        string install = Directory.CreateDirectory(Path.Combine(root, "assess", product)).FullName;
        Directory.CreateDirectory(Path.Combine(install, "profiles"));
        string routine = Path.Combine(install, "routine.tmp");
        string settings = Path.Combine(install, "settings.json");
        string notes = Path.Combine(install, "notes.txt");
        string profile = Path.Combine(install, "profiles", "user.sav");
        File.WriteAllText(routine, "assessment routine file");
        File.WriteAllText(settings, "assessment personal settings");
        File.WriteAllText(notes, "assessment personal note");
        File.WriteAllText(profile, "assessment personal profile");
        string[] personalPaths = { settings, notes, profile };
        var hashesBefore = personalPaths.ToDictionary(path => path, Hash);
        var app = new InstalledProgram(product, "AssessVendor" + token, "1.0", install);
        int quarantineBefore = new QuarantineService(Path.Combine(root, "quarantine-assess")).List().Count;

        string profilesFolder = Path.GetDirectoryName(profile)!;
        var assessment = await BatchDeepAssessmentService.AssessAsync(app, new[] { app }, true, default);
        Check(assessment.Supported && assessment.Status == "Complete" &&
              assessment.Protected >= 3 &&
              assessment.Items.Any(item => item.Category == "Personal data" && item.Path == settings && !item.Selectable && !item.NeedsReview) &&
              assessment.Items.Any(item => item.Category == "Personal data" && item.Path == notes && !item.Selectable) &&
              assessment.Items.Any(item => item.Category == "Personal data" && item.Path == profilesFolder && !item.Selectable && item.Bytes > 0),
            "Batch pre-assessment surfaces personal files and folders as non-selectable Protected items");
        Check(assessment.Items.All(item => !item.Selectable || item.NeedsReview),
            "Only Needs review items are selectable in the unified batch review");
        Check(personalPaths.All(path => File.Exists(path) && Hash(path) == hashesBefore[path]) &&
              File.Exists(routine) &&
              new QuarantineService(Path.Combine(root, "quarantine-assess")).List().Count == quarantineBefore,
            "Batch pre-assessment is read-only: nothing was moved, deleted or modified");
        Check(BatchDeepAssessmentService.ReviewKey("Settings", @"HKCU\Software\Fixture") == @"Settings|HKCU\Software\Fixture",
            "Unified batch review keys combine category and exact path");

        var summary = BatchRemovalWindow.BuildSummary(false, new[] { assessment }, true);
        Check(summary.Contains("Selected programs: 1", StringComparison.Ordinal) &&
              summary.Contains("Deep scan complete: 1", StringComparison.Ordinal) &&
              assessment.Protected >= 2 && summary.Contains("protected: " + assessment.Protected, StringComparison.Ordinal),
            "Batch summary reports selected count, deep scan status and protected count");
        var arabicSummary = BatchRemovalWindow.BuildSummary(true, new[] { assessment }, true);
        Check(arabicSummary.Contains("البرامج المحددة", StringComparison.Ordinal) &&
              arabicSummary.Contains("الفحص العميق مكتمل", StringComparison.Ordinal),
            "Batch summary is localized in Arabic");

        // Parity: the read-only assessment and the post-removal deep scan see
        // the same personal files as Protected with the same engine policies.
        File.Delete(routine);
        var snapshot = new UninstallSnapshot(app, Array.Empty<RegistryLeftover>(), Array.Empty<ShortcutLeftover>(),
            Array.Empty<OwnedDataFolder>(), new[] { Path.Combine(install, product + ".exe") });
        var deepService = new DeepLeftoverService(Path.Combine(root, "regbackup-assess"),
            new QuarantineService(Path.Combine(root, "quarantine-assess")),
            limits: new DeepLeftoverLimits(MaxFiles: 100, MaxDirectories: 100, MaxEntries: 1000, MaxHashedFileBytes: 64));
        var deepScan = await deepService.ScanWithReportAsync(snapshot, new[] { app }, true, default);
        foreach (string personal in personalPaths)
            Check(deepScan.Candidates.Any(candidate => candidate.Path == personal &&
                  candidate.Classification == DeepLeftoverClass.Protected && !candidate.Selectable),
                "Post-removal deep scan protects the same personal file as the pre-assessment: " + Path.GetFileName(personal));
        int deepProtected = deepScan.Candidates.Count(candidate => candidate.Classification == DeepLeftoverClass.Protected);
        Check(deepProtected >= 3 && assessment.Protected >= 3,
            "Both the batch pre-assessment and the post-removal deep scan cover the same protected depth");
        foreach (var item in assessment.Items.Where(item => !item.Selectable))
            Check(item.Path == profilesFolder
                    ? deepScan.Candidates.Any(candidate => candidate.Classification == DeepLeftoverClass.Protected &&
                        candidate.Path.StartsWith(item.Path + "\\", StringComparison.OrdinalIgnoreCase))
                    : deepScan.Candidates.Any(candidate => candidate.Classification == DeepLeftoverClass.Protected && candidate.Path == item.Path),
                "Every protected pre-assessment item is also protected by the post-removal deep scan: " + Path.GetFileName(item.Path));
    }

    private static async Task BatchIsolationChecksAsync()
    {
        var visited = new List<string>();
        var errors = new List<Exception>();
        var progress = new List<(int Index, int Total)>();
        var result = await UninstallBatchService.RunAsync(new[] { "First", "Second", "Third" },
            async (name, token) =>
            {
                await Task.Yield();
                token.ThrowIfCancellationRequested();
                visited.Add(name);
                if (name == "Second") throw new InvalidOperationException("synthetic per-program failure");
                return BatchItemOutcome.Succeeded;
            }, default, (index, total) => progress.Add((index, total)), errors.Add);
        Check(result.Succeeded == 2 && result.Failed == 1 && result.Skipped == 0 && !result.Cancelled &&
              visited.SequenceEqual(new[] { "First", "Second", "Third" }),
            "One program failure is isolated and the remaining batch continues sequentially");
        Check(errors.Count == 1 && errors[0] is InvalidOperationException &&
              progress.Select(item => item.Index).SequenceEqual(new[] { 1, 2, 3 }) &&
              progress.All(item => item.Total == 3),
            "Isolated failure is reported and real sequential progress indices are emitted");

        var manualSkipped = await UninstallBatchService.RunAsync(new[] { "Manual", "Skipped", "Done" },
            (name, _) => Task.FromResult(name switch
            {
                "Manual" => BatchItemOutcome.Manual,
                "Skipped" => BatchItemOutcome.Skipped,
                _ => BatchItemOutcome.Succeeded
            }), default);
        Check(manualSkipped.Succeeded == 1 && manualSkipped.Manual == 1 && manualSkipped.Skipped == 1 && manualSkipped.Failed == 0,
            "Batch result distinguishes succeeded, manual, skipped and failed outcomes");
    }

    /// <summary>Every user-caused blocker left after a re-check must explain
    /// the exact action the user can take, in both interface languages.</summary>
    private static void RecheckGuidanceChecks()
    {
        var method = typeof(DeepUninstallerView).GetMethod("RecheckUserGuidance",
            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)
            ?? throw new Exception("RecheckUserGuidance must exist");
        (string En, string Ar) Guide(IEnumerable<string> reasons, DeepLeftoverResult? review = null, string? blocker = null) =>
            ((string En, string Ar))method.Invoke(null, new object?[] { reasons, review, blocker })!;

        var store = Guide(new[] { "Microsoft Store package is still registered" });
        Check(store.En.Contains("Microsoft Store", StringComparison.Ordinal) &&
              store.En.Contains("Windows Settings", StringComparison.Ordinal) &&
              store.En.Contains("administrator", StringComparison.Ordinal) &&
              store.En.Contains("Re-run checks", StringComparison.Ordinal) &&
              store.Ar.Contains("Microsoft Store", StringComparison.Ordinal) &&
              store.Ar.Contains("إعدادات Windows", StringComparison.Ordinal) &&
              store.Ar.Contains("كمسؤول", StringComparison.Ordinal) &&
              store.Ar.Contains("إعادة تشغيل الفحوص", StringComparison.Ordinal),
            "Re-check guidance explains how to close Microsoft Store, remove it from Windows Settings and retry as administrator in English and Arabic (v1.1.3)");

        var game = Guide(new[] { "The game is still registered, or its installation folder or executable still appears present." });
        Check(game.En.Contains("game and its launcher", StringComparison.Ordinal) &&
              game.En.Contains("Close the game", StringComparison.Ordinal) &&
              !game.En.Contains("Microsoft Store", StringComparison.Ordinal) &&
              game.Ar.Contains("اللعبة واللانشر", StringComparison.Ordinal) &&
              !game.Ar.Contains("Microsoft Store", StringComparison.Ordinal),
            "A still-registered game gets game/launcher instructions and is never misrouted to Microsoft Store guidance (v1.1.3)");

        var running = Guide(new[] { "Removal could not finish: locked by a process (Sample.exe)" });
        Check(running.En.Contains("Close the application", StringComparison.Ordinal) &&
              running.En.Contains("Task Manager", StringComparison.Ordinal) &&
              running.En.Contains("Re-run checks", StringComparison.Ordinal) &&
              running.Ar.Contains("إدارة المهام", StringComparison.Ordinal) &&
              running.Ar.Contains("إعادة تشغيل الفحوص", StringComparison.Ordinal),
            "A locked/running-process blocker tells the user to close the named app from Task Manager and re-run checks (v1.1.3)");

        var blocked = Guide(new[] { "Automatic removal is blocked by a verified safety policy" });
        Check(!blocked.En.Contains("Task Manager", StringComparison.Ordinal) &&
              blocked.En.Contains("Close the program", StringComparison.Ordinal) &&
              !blocked.Ar.Contains("إدارة المهام", StringComparison.Ordinal),
            "The word blocked is not mistaken for a file lock in re-check guidance (v1.1.3)");

        var otherUser = Guide(new[] { "The data belongs to another Windows user profile and was preserved." });
        Check(otherUser.En.Contains("another Windows user profile", StringComparison.Ordinal) &&
              otherUser.En.Contains("Sign in", StringComparison.Ordinal) &&
              otherUser.Ar.Contains("ملف تعريف مستخدم Windows آخر", StringComparison.Ordinal),
            "Protected other-user data tells the user to sign in to that Windows account in English and Arabic (v1.1.3)");

        var shared = Guide(new[] { "The folder belongs to another installed application or a shared component." });
        Check(shared.En.Contains("intentionally preserved", StringComparison.Ordinal) &&
              shared.En.Contains("its own application", StringComparison.Ordinal) &&
              shared.Ar.Contains("تطبيقًا آخر", StringComparison.Ordinal) &&
              shared.Ar.Contains("مشتركًا", StringComparison.Ordinal),
            "Shared/protected items explain they are intentionally preserved and must be removed by their own app (v1.1.3)");

        var limit = Guide(new[] { "The folder contains a file larger than the scan safety limit." });
        Check(limit.En.Contains("safety limit", StringComparison.Ordinal) &&
              limit.En.Contains("manually", StringComparison.Ordinal) &&
              limit.Ar.Contains("حد الأمان", StringComparison.Ordinal),
            "Scan-limit blockers explain the safety limit and manual review in English and Arabic (v1.1.3)");

        string failedPath = @"C:\Program Files\Example\data.bin";
        var review = new DeepLeftoverResult(0, 0, 1, 0, Array.Empty<string>(), Array.Empty<string>(),
            new[] { failedPath }, Array.Empty<string>(), new[] { "Could not be cleaned: access denied" })
        { Partial = true, PartialReasons = new[] { "Access denied while cleaning leftovers" } };
        var access = Guide(new[] { "Access was denied while removing the application files." }, review);
        Check(access.En.Contains("administrator", StringComparison.Ordinal) &&
              access.En.Contains(failedPath, StringComparison.Ordinal) &&
              access.En.Contains("Re-run checks", StringComparison.Ordinal) &&
              access.Ar.Contains("كمسؤول", StringComparison.Ordinal) &&
              access.Ar.Contains(failedPath, StringComparison.Ordinal),
            "Access-denied and failed-cleanup blockers tell the user which path failed, to run as administrator and to re-run checks in English and Arabic (v1.1.3)");

        var fallback = Guide(Array.Empty<string>(), null, null);
        Check(fallback.En.Contains("Close the program", StringComparison.Ordinal) &&
              fallback.En.Contains("Windows Settings", StringComparison.Ordinal) &&
              fallback.Ar.Contains("أغلق البرنامج", StringComparison.Ordinal) &&
              fallback.En != fallback.Ar,
            "The generic re-check blocker still gives explicit bilingual close-app/Windows Settings/administrator guidance (v1.1.3)");
    }

    private static void SourceParityChecks()
    {
        string project = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(project, "PolarUninstallerWpf.csproj")))
            project = Directory.GetParent(project)!.FullName;
        string main = File.ReadAllText(Path.Combine(project, "DeepUninstallerView.xaml.cs"));
        string batch = File.ReadAllText(Path.Combine(project, "DeepUninstallerView.Batch.cs"));
        string live = File.ReadAllText(Path.Combine(project, "OperationLiveWindow.cs"));
        string confirm = File.ReadAllText(Path.Combine(project, "BatchRemovalWindow.cs"));
        string engine = File.ReadAllText(Path.Combine(project, "Services", "RemovalEngine.cs"));
        string deep = File.ReadAllText(Path.Combine(project, "Services", "DeepLeftoverService.cs"));
        string scanner = File.ReadAllText(Path.Combine(project, "Services", "SharedLeftoverScanner.cs"));
        string operations = File.ReadAllText(Path.Combine(project, "Services", "RemovalOperations.cs"));

        int start = main.IndexOf("private async Task<DeepLeftoverResult?> CleanVerifiedLeftoversAsync", StringComparison.Ordinal);
        int end = main.IndexOf("private void SetReviewedStatus", StringComparison.Ordinal);
        Check(start >= 0 && end > start, "The unified verified-leftover cleanup method exists in the deep uninstaller");
        string cleanup = main.Substring(start, end - start);
        Check(!cleanup.Contains("if(batchActive)return null;", StringComparison.Ordinal) &&
              !cleanup.Contains("if (batchActive) return null;", StringComparison.Ordinal),
            "Batch removal no longer bypasses the unified verified-leftover scan");
        Check(main.Contains("if(gone) review=await CleanVerifiedLeftoversAsync(pass.Plan.Snapshot,current,token,reporter);", StringComparison.Ordinal) &&
              main.Contains("review=await CleanVerifiedLeftoversAsync(original,current,token,reporter);", StringComparison.Ordinal),
            "Direct and official removal paths both call the same deep cleanup engine with the real reporter");
        Check(cleanup.Contains("var selected=new List<DeepLeftoverCandidate>(confirmed);", StringComparison.Ordinal) &&
              cleanup.Contains("var unapproved=needsReview;", StringComparison.Ordinal) &&
              cleanup.Contains("DeepLeftoverClass.Protected", StringComparison.Ordinal) &&
              !cleanup.Contains("BatchDeepAssessmentService.ReviewKey", StringComparison.Ordinal) &&
              !cleanup.Contains("ShowLeftoverReview", StringComparison.Ordinal) &&
              !cleanup.Contains("LeftoverReviewWindow", StringComparison.Ordinal) &&
              !main.Contains("ShowLeftoverReview(", StringComparison.Ordinal),
            "Automatic leftover cleanup processes only verified Confirmed items and preserves uncertain and protected items without a review dialog");
        Check(main.Contains("EnsureLiveWindow(card.Name);", StringComparison.Ordinal) &&
              main.Contains("if(!batchActive)liveWindow?.StartProgram(card.Name,1,1);", StringComparison.Ordinal) &&
              main.Contains("officialReporter=activeReporter??CreateReporter(card.Name);", StringComparison.Ordinal) &&
              main.Contains("if(!batchActive){FinishLiveProgram(card,operationOutcome);FinishLiveWindow();}", StringComparison.Ordinal) &&
              !main.Contains("batchApprovedNeedsReview", StringComparison.Ordinal) &&
              !main.Contains("suppressInteractiveReview", StringComparison.Ordinal),
            "Single removal opens the live window at start, reuses one real reporter across its stages and finishes with a real per-program summary");
        Check(batch.Contains("new BatchRemovalWindow(arabic,assessments,deep)", StringComparison.Ordinal) &&
              batch.Contains("new OperationLiveWindow(arabic,", StringComparison.Ordinal) &&
              batch.Contains("UninstallBatchService.RunAsync(selected,", StringComparison.Ordinal) &&
              batch.Contains("FinishLiveProgram(card,operationOutcome)", StringComparison.Ordinal) &&
              !batch.Contains("batchApprovedNeedsReview", StringComparison.Ordinal) &&
              !batch.Contains("suppressInteractiveReview", StringComparison.Ordinal) &&
              !batch.Contains("ApprovedByProgram", StringComparison.Ordinal),
            "Batch flow wires one read-only confirmation, one live window and sequential automatic execution without per-item approvals");
        Check(batch.Contains("stageSink=snapshot=>live.Update(snapshot);", StringComparison.Ordinal) &&
              batch.Contains("stageSink?.Invoke(snapshot);", StringComparison.Ordinal) &&
              batch.Contains("if(log)", StringComparison.Ordinal),
            "The live window is fed only by real RemovalStageSnapshot events and running progress does not flood the Activity Log");
        Check(confirm.Contains("ApprovedByProgram") &&
              !confirm.Contains("CheckBox", StringComparison.Ordinal) &&
              confirm.Contains("Uninstall All Selected", StringComparison.Ordinal) &&
              confirm.Contains("preserved automatically", StringComparison.Ordinal),
            "Batch confirmation is read-only: no leftover checkboxes and no per-leftover selection; only the single Uninstall All Selected confirmation remains");
        Check(live.Contains("OperationViewBuilder.Build", StringComparison.Ordinal) &&
              live.Contains("UiRadii.TabTrackRadius", StringComparison.Ordinal) &&
              live.Contains("UiRadii.CardRadius", StringComparison.Ordinal) &&
              live.Contains("UiRadii.RowRadius", StringComparison.Ordinal) &&
              live.Contains("UiRadii.ChipRadius", StringComparison.Ordinal) &&
              live.Contains("UiRadii.IconTileRadius", StringComparison.Ordinal) &&
              live.Contains("UiRadii.ButtonRadius", StringComparison.Ordinal) &&
              live.Contains("\"OpHero\"", StringComparison.Ordinal) &&
              live.Contains("\"OpLedger\"", StringComparison.Ordinal) &&
              live.Contains("\"OpTimeline\"", StringComparison.Ordinal) &&
              live.Contains("OpEvidence_", StringComparison.Ordinal) &&
              live.Contains("\"OpStageBar\"", StringComparison.Ordinal) &&
              live.Contains("\"OpClose\"", StringComparison.Ordinal) &&
              live.Contains("\"OpCopyReport\"", StringComparison.Ordinal) &&
              live.Contains("\"OpCancel\"", StringComparison.Ordinal) &&
              !live.Contains("SkippedSafely =>", StringComparison.Ordinal),
            "The live window renders the result-first report: hero, ledger, timeline, evidence, shared radius tokens, real footer actions and cancellation");
        Check(engine.Contains("progressCurrent:handled,progressTotal:plan.Files.Count", StringComparison.Ordinal) &&
              deep.Contains("progressCurrent: handled, progressTotal: ordered.Length", StringComparison.Ordinal) &&
              scanner.Contains("progressCurrent: handled, progressTotal: candidates.Count", StringComparison.Ordinal) &&
              operations.Contains("HasMeasurableProgress", StringComparison.Ordinal) &&
              operations.Contains("Snapshots()", StringComparison.Ordinal),
            "File-loop, deep cleanup and routine cleanup all report real progress totals to the live reporter");
        Check(!main.Contains("CleanLeftoversAutomatically", StringComparison.Ordinal),
            "No fake UI-only cleanup path is introduced");
        string routes = File.ReadAllText(Path.Combine(project, "Services", "RemovalOperations.cs"));
        Check(live.Contains("WindowThemeBase", StringComparison.Ordinal) &&
              live.Contains("WindowThemeCenter", StringComparison.Ordinal) &&
              live.Contains("WindowThemeTop", StringComparison.Ordinal) &&
              live.Contains("WindowThemeBottom", StringComparison.Ordinal) &&
              live.Contains("PolarLogoSmallImage", StringComparison.Ordinal) &&
              live.Contains("PolarLogoImage", StringComparison.Ordinal) &&
              live.Contains("ChromeBackground", StringComparison.Ordinal) &&
              live.Contains("InterfaceFont", StringComparison.Ordinal),
            "Live window reuses the main theme layers, chrome brushes, interface font and Polar logo without oval chrome");
        string mainWindow = File.ReadAllText(Path.Combine(project, "MainWindow.xaml.cs"));
        Check(mainWindow.Contains("foreach (Window window in Application.Current.Windows)", StringComparison.Ordinal) &&
              mainWindow.Contains("if (window is OperationLiveWindow live) live.SetLanguage(arabic);", StringComparison.Ordinal),
            "Switching the app language also updates every open live-operation window, including finished reports");
        Check(batch.Contains("FinalizeLifecycle(outcome,detail)", StringComparison.Ordinal) &&
              routes.Contains("FinalizeLifecycle(BatchItemOutcome", StringComparison.Ordinal) &&
              routes.Contains("DeferTerminal(RemovalStage stage", StringComparison.Ordinal) &&
              main.Contains("RemovalRouteReports.StoreStarted(activeReporter)", StringComparison.Ordinal) &&
              main.Contains("RemovalRouteReports.StoreFinished(activeReporter,operationOutcome,lastVerificationDetail,scan,leftovers)", StringComparison.Ordinal) &&
              main.Contains("deferVerificationTerminal:true", StringComparison.Ordinal) &&
              main.Contains("new StoreLeftoverService()", StringComparison.Ordinal) &&
              main.Contains("ScanAsync(program,true,token)", StringComparison.Ordinal) &&
              main.Contains("QuarantineConfirmedAsync(program,scan,token,cleanupProgress)", StringComparison.Ordinal) &&
              !main.Contains("no separate program-file, AppData or Registry leftover scan was required", StringComparison.Ordinal) &&
              batch.Contains("await Uninstall(deep,card)", StringComparison.Ordinal),
            "Removal routes report ordered stages, Store removal uses the shared lifecycle helper and finishing finalizes every operation");
        string recheck = File.ReadAllText(Path.Combine(project, "DeepUninstallerView.Recheck.cs"));
        Check(!cleanup.Contains("TimeSpan.FromSeconds(90)", StringComparison.Ordinal) &&
              !cleanup.Contains("budget", StringComparison.OrdinalIgnoreCase),
            "Verified-leftover checks run to completion without artificial scan/apply time budgets");
        Check(recheck.Contains("private bool CanRecheckProgram(string programName)", StringComparison.Ordinal) &&
              recheck.Contains("context.Snapshot==null&&!context.StoreRoute", StringComparison.Ordinal) &&
              recheck.Contains("!busy&&!batchActive&&monitorCancellation==null", StringComparison.Ordinal) &&
              recheck.Contains("RecheckProgramChecksAsync(string programName)", StringComparison.Ordinal) &&
              recheck.Contains("SeedRecheckBaseline(reporter,context.Baseline,context.Outcome,includeComputed:true)", StringComparison.Ordinal) &&
              recheck.Contains("CleanVerifiedLeftoversAsync(context.Snapshot,current,cts.Token,reporter,reportVerification:false)", StringComparison.Ordinal) &&
              recheck.Contains("MarkRemovalStagesComplete(reporter)", StringComparison.Ordinal) &&
              recheck.Contains("reporter.FlushDeferredTerminal(RemovalStage.QuarantineOrDelete)", StringComparison.Ordinal) &&
              recheck.Contains("StorePackageStillRegistered(context.Program,current)", StringComparison.Ordinal) &&
              recheck.Contains("RemovalRouteReports.StoreFinished(reporter,BatchItemOutcome.Succeeded,absentDetail,scan,leftovers)", StringComparison.Ordinal) &&
              recheck.Contains("recheckContexts[context.Program.Name]=context with", StringComparison.Ordinal),
            "Re-running checks re-confirms removal from real state first, reruns cleanup only when gone, flushes deferred cleanup results and persists refreshed context for both direct and Store routes");
        Check(main.Contains("recheckContexts.Remove(card.Name)", StringComparison.Ordinal) &&
              batch.Contains("recheckChecks:RecheckProgramChecksAsync,canRecheck:CanRecheckProgram)", StringComparison.Ordinal) &&
              batch.Contains("foreach(var card in selected)recheckContexts.Remove(card.Name);", StringComparison.Ordinal) &&
              live.Contains("Func<string, Task<OperationRecheckUpdate?>>? recheckChecks", StringComparison.Ordinal) &&
              live.Contains("Func<string, bool>? canRecheck", StringComparison.Ordinal) &&
              live.Contains("private async Task RecheckAsync(string programName)", StringComparison.Ordinal) &&
              live.Contains("private void ApplyRecheckCore(OperationRecheckUpdate update)", StringComparison.Ordinal) &&
              live.Contains("hasRecheckableWarning", StringComparison.Ordinal) &&
              live.Contains("\"Re-running checks…\"", StringComparison.Ordinal) &&
              live.Contains("\"إعادة تشغيل الفحوص\"", StringComparison.Ordinal) &&
              live.Contains("\"جارٍ إعادة تشغيل الفحوص…\"", StringComparison.Ordinal),
            "Live window wires optional recheck callbacks, shows busy state and localised action labels, and suppresses auto-close while a warning needs action");
        Check(live.Contains("ownerPlacement = CaptureOwnerPlacement(owner);", StringComparison.Ordinal) &&
              live.Contains("RestoreOwnerPlacement();", StringComparison.Ordinal) &&
              live.Contains("owner.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => ApplyOwnerPlacement(owner, snapshot)));", StringComparison.Ordinal) &&
              live.Contains("owner.RestoreBounds", StringComparison.Ordinal) &&
              mainWindow.Contains("OperationWindowOwnsPlacement()", StringComparison.Ordinal) &&
              mainWindow.Contains("OwnedWindows.OfType<OperationLiveWindow>().Any(window => window.IsVisible)", StringComparison.Ordinal) &&
              mainWindow.Contains("if (OperationWindowOwnsPlacement()) return;", StringComparison.Ordinal) &&
              mainWindow.Contains("if (OperationWindowOwnsPlacement()) { placementSaveTimer.Start(); return; }", StringComparison.Ordinal) &&
              mainWindow.Contains("if (OperationWindowOwnsPlacement()) return settings;", StringComparison.Ordinal),
            "Closing the operation window restores the owner's exact pre-operation state and bounds on the dispatcher, and the main window never saves placement while an owned operation window is visible (v1.1.3)");
        Check(recheck.Contains("CloseRecheckProcessesAsync(context.Program,cts.Token)", StringComparison.Ordinal) &&
              recheck.Contains("DirectRemovalService.RunningProcesses(root)", StringComparison.Ordinal) &&
              recheck.Contains("process.Kill();", StringComparison.Ordinal) &&
              recheck.Contains("LauncherRemovalCoordinator.Supports(program)", StringComparison.Ordinal) &&
              recheck.Contains("RiotGameService.IsProtectedComponent(program)", StringComparison.Ordinal) &&
              recheck.Contains("decision.UsesOfficialUninstaller||decision.GamesEnabled", StringComparison.Ordinal) &&
              recheck.Contains("TryRetryDirectRemovalAsync(context,current,reporter,cts.Token)", StringComparison.Ordinal) &&
              recheck.Contains("new RemovalEngine(new SharedLeftoverScanner(quarantine:quarantine),quarantine)", StringComparison.Ordinal) &&
              recheck.Contains("RemoveFromSnapshot(program);", StringComparison.Ordinal) &&
              recheck.Contains("StorePackageService.FindRunningProcesses(live)", StringComparison.Ordinal) &&
              recheck.Contains("StorePackageService.CloseRunningProcessesAsync(live,running,token)", StringComparison.Ordinal) &&
              recheck.Contains("StorePackageService.RemoveAsync(live,current,progress,token)", StringComparison.Ordinal) &&
              recheck.Contains("RecheckUserGuidance(reasons,review,unconfirmedReason)", StringComparison.Ordinal) &&
              recheck.Contains("What you need to do: ", StringComparison.Ordinal) &&
              recheck.Contains("ما عليك فعله: ", StringComparison.Ordinal) &&
              recheck.Contains("Microsoft Store package is still registered after closing the app and retrying its removal.", StringComparison.Ordinal),
            "Re-running checks now really closes blocking processes, retries verified direct and Store removals, records confirmed removals and attaches explicit EN/AR user guidance to genuine remaining blockers (v1.1.3)");
        string storeLeftover = File.ReadAllText(Path.Combine(project, "Services", "StoreLeftoverService.cs"));
        Check(storeLeftover.Contains("QuarantineFileAsync", StringComparison.Ordinal) &&
              !storeLeftover.Contains("Directory.Delete", StringComparison.Ordinal) &&
              !storeLeftover.Contains("File.Delete", StringComparison.Ordinal) &&
              !storeLeftover.Contains("Registry.CurrentUser.Delete", StringComparison.Ordinal) &&
              storeLeftover.Contains("LocalState", StringComparison.Ordinal) &&
              storeLeftover.Contains("RoamingState", StringComparison.Ordinal) &&
              storeLeftover.Contains("Settings", StringComparison.Ordinal) &&
              storeLeftover.Contains("Packages", StringComparison.Ordinal),
            "Store leftover service only uses restorable file quarantine and never deletes whole folders, payloads or registry keys directly");
    }

    private static string Hash(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }
}
