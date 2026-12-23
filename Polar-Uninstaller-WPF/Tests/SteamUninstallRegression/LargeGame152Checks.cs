using System.Diagnostics;
using System.IO;
using Microsoft.Win32;
using PolarUninstallerWpf.Services;

internal static class LargeGame152Checks
{
    internal static async Task<int> RunAsync()
    {
        string fixture = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "fixtures", "large-games-" + Guid.NewGuid().ToString("N"))).FullName;
        var prefixes = new[] { "steam", "epic", "ubisoft", "battlenet", "gog", "rockstar", "riot", "ea" };
        int checks = 0;
        void Check(bool pass, string name)
        {
            if (!pass) throw new InvalidOperationException(name);
            checks++;
            Console.WriteLine("PASS: " + name);
        }
        foreach (string prefix in prefixes)
        {
            string gameId = prefix is "steam" or "ubisoft" or "gog" ? "1998123456" : "polar-fixture-" + Guid.NewGuid().ToString("N");
            string folder = Directory.CreateDirectory(Path.Combine(fixture, prefix, "steamapps", "common", "Disposable Game")).FullName;
            string executable = Path.Combine(folder, "Game.exe");
            string payload = Path.Combine(folder, "content.pak");
            File.WriteAllText(executable, "Never run this fixture.");
            File.WriteAllText(payload, "Small file standing in for a large payload.");
            var program = new InstalledProgram("Polar Large Game Fixture " + prefix, "Fixture", "1", folder,
                SizeKb: 100L * 1024 * 1024, Identifier: prefix + ":" + gameId, RequiresOfficialRemoval: true);
            var registration = new RegistryLeftover(RegistryHive.CurrentUser, RegistryView.Registry64,
                @"Software\Microsoft\Windows\CurrentVersion\Uninstall\PolarTest-" + Guid.NewGuid().ToString("N"), program.Name, folder);
            var snapshot = new UninstallSnapshot(program, [registration], [], [], [executable]);
            var pending = UninstallMonitorService.Probe(program, snapshot);
            Check(!pending.Confirmed && pending.MainExecutablePresent,
                $"{prefix}: a captured executable prevents success while game files remain");
            var (window, delay) = UninstallMonitorService.PollingPolicy(true, false, pending, 100);
            Check(window == TimeSpan.FromMinutes(15) && delay <= TimeSpan.FromSeconds(4),
                $"{prefix}: launcher-managed removal may take longer without a fixed wait after completion");
            var registrationGone = new RemovalProbe(false, false, true, "Game files remain", true);
            Check(UninstallMonitorService.PollingPolicy(true, true, registrationGone, 100) ==
                (TimeSpan.FromMinutes(15), TimeSpan.FromSeconds(1)), $"{prefix}: fast polling resumes after the record disappears");
            File.Delete(executable);
            File.Delete(payload);
            var watch = Stopwatch.StartNew();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            var confirmed = await UninstallMonitorService.MonitorAsync(() => UninstallMonitorService.Probe(program, snapshot),
                Task.CompletedTask, true, null, timeout.Token);
            Check(confirmed.Confirmed && !confirmed.MainExecutablePresent,
                $"{prefix}: first post-exit probe verifies the removed payload ({watch.ElapsedMilliseconds} ms on this fixture)");
        }
        Check(UninstallMonitorService.PollingPolicy(false, true, new(false, false, true, "App files"), 0).Window == TimeSpan.FromSeconds(8),
            "The tracked application timing remains unchanged");
        var history = new UninstallHistoryService();
        File.WriteAllText(Path.Combine(fixture, "payload.txt"), "Unknown size fixture.");
        var unknown = new InstalledProgram("Unknown Game Size", "Fixture", "1", fixture, Identifier: "steam:1998123456");
        var fast = await history.CaptureAsync(unknown, includeIcon: false, measureFolder: false);
        var reported = await history.CaptureAsync(unknown with { SizeKb = 32768 }, includeIcon: false, measureFolder: false);
        Check(fast.SizeBytes is null && reported.SizeBytes == 32L * 1024 * 1024,
            "Game history uses launcher size when available and does not measure a folder when measurement is skipped");
        var known = await history.CaptureAsync(unknown, includeIcon: false, measureFolder: false, knownSizeBytes: 64L * 1024 * 1024);
        Check(known.SizeBytes == 64L * 1024 * 1024,
            "History keeps the size already measured by a Deep Uninstaller card even when folder measurement is skipped");
        string measuredRoot = Directory.CreateDirectory(Path.Combine(fixture, "measured-card")).FullName;
        File.WriteAllText(Path.Combine(measuredRoot, "game.pak"), "Measured payload");
        var measuredProgram = new InstalledProgram("Measured Card Game", "Fixture", "1", measuredRoot, Identifier: "steam:1998123457");
        long? measuredBytes = await ApplicationSizeService.MeasureAsync(measuredRoot);
        var cached = await history.CaptureAsync(measuredProgram, includeIcon: false, measureFolder: false);
        Check(measuredBytes > 0 && cached.SizeBytes == measuredBytes,
            "History reuses the cached Deep Uninstaller measurement for a game without rescanning the folder");
        var fallbackMeasured = await history.CaptureAsync(unknown, includeIcon: false);
        Check(fallbackMeasured.SizeBytes is > 0,
            "History measures an unknown game folder before removal when no size was cached or measured yet");

        // v1.1.3: old rows saved without a size are resolved from the real sources and persisted.
        string historyRoot = Directory.CreateDirectory(Path.Combine(fixture, "history-resolve")).FullName;
        var isolatedHistory = new UninstallHistoryService(historyRoot);
        UninstallHistoryCapture MissingSize(string name, string location, string id) =>
            new(id, name, "Fixture", "Windows", "", location, null, "");
        string goneInventory = Path.Combine(fixture, "gone-inventory");
        string goneSnapshot = Path.Combine(fixture, "gone-snapshot");
        string cachedLocation = Directory.CreateDirectory(Path.Combine(fixture, "cached-app")).FullName;
        File.WriteAllBytes(Path.Combine(cachedLocation, "cached.bin"), new byte[5000]);
        long? cachedMeasurement = await ApplicationSizeService.MeasureAsync(cachedLocation);
        Directory.Delete(cachedLocation, true);
        string measuredLocation = Directory.CreateDirectory(Path.Combine(fixture, "measured-older-app")).FullName;
        File.WriteAllBytes(Path.Combine(measuredLocation, "one.bin"), new byte[1234]);
        Directory.CreateDirectory(Path.Combine(measuredLocation, "nested"));
        File.WriteAllBytes(Path.Combine(measuredLocation, "nested", "two.bin"), new byte[2345]);
        ApplicationSizeService.Invalidate(measuredLocation);
        string goneUnknown = Path.Combine(fixture, "gone-unknown");
        string keptLocation = Directory.CreateDirectory(Path.Combine(fixture, "kept-size-app")).FullName;
        File.WriteAllBytes(Path.Combine(keptLocation, "tiny.bin"), new byte[100]);
        await isolatedHistory.RecordAsync(MissingSize("Inventory Sized App", goneInventory, "res-inventory"), DateTimeOffset.Now.AddMinutes(-6));
        await isolatedHistory.RecordAsync(MissingSize("Snapshot Sized App", goneSnapshot, "res-snapshot"), DateTimeOffset.Now.AddMinutes(-5));
        await isolatedHistory.RecordAsync(MissingSize("Cached Sized App", cachedLocation, "res-cached"), DateTimeOffset.Now.AddMinutes(-4));
        await isolatedHistory.RecordAsync(MissingSize("Measured Older App", measuredLocation, "res-measured"), DateTimeOffset.Now.AddMinutes(-3));
        await isolatedHistory.RecordAsync(MissingSize("Still Unknown App", goneUnknown, "res-unknown"), DateTimeOffset.Now.AddMinutes(-2));
        await isolatedHistory.RecordAsync(new UninstallHistoryCapture("res-kept", "Kept Size App", "Fixture", "Windows", "", keptLocation, 999999, ""),
            DateTimeOffset.Now.AddMinutes(-1));
        var currentSized = new[] { new InstalledProgram("Inventory Sized App", "Fixture", "1", goneInventory, SizeKb: 2048) };
        var snapshotSized = new[] { new InstalledProgram("Snapshot Sized App", "Fixture", "1", goneSnapshot, SizeKb: 4096) };
        var storedBefore = await isolatedHistory.LoadAsync();
        var resolvedEntries = await isolatedHistory.ResolveMissingSizesAsync(storedBefore, currentSized, default, snapshotSized);
        UninstallHistoryEntry Resolved(string name) => resolvedEntries.Single(entry => entry.Name == name);
        Check(cachedMeasurement == 5000 &&
              Resolved("Inventory Sized App").SizeBytes == 2048L * 1024 &&
              Resolved("Snapshot Sized App").SizeBytes == 4096L * 1024 &&
              Resolved("Cached Sized App").SizeBytes == 5000 &&
              Resolved("Measured Older App").SizeBytes == 1234 + 2345,
            "Missing history sizes resolve from the current inventory, the saved snapshot, the shared size cache and bounded folder measurement (v1.1.3)");
        Check(Resolved("Still Unknown App").SizeBytes is null &&
              Resolved("Kept Size App").SizeBytes == 999999 &&
              UninstallHistoryFormat.Size(Resolved("Still Unknown App"), false) == "Unknown" &&
              UninstallHistoryFormat.Size(Resolved("Still Unknown App"), true) == "غير معروف" &&
              UninstallHistoryFormat.Size(0, false) == "Unknown" &&
              UninstallHistoryFormat.Size((long?)null, true) == "غير معروف" &&
              UninstallHistoryFormat.Size(Resolved("Measured Older App"), false).Length > 0 &&
              UninstallHistoryFormat.Size(Resolved("Measured Older App"), false) != "Unknown",
            "Only genuinely unavailable sizes stay Unknown, zero/negative sizes are never shown as a real size, and existing sizes are not overwritten (v1.1.3)");
        var reloadedHistory = await new UninstallHistoryService(historyRoot).LoadAsync();
        Check(reloadedHistory.Single(entry => entry.Name == "Inventory Sized App").SizeBytes == 2048L * 1024 &&
              reloadedHistory.Single(entry => entry.Name == "Snapshot Sized App").SizeBytes == 4096L * 1024 &&
              reloadedHistory.Single(entry => entry.Name == "Cached Sized App").SizeBytes == 5000 &&
              reloadedHistory.Single(entry => entry.Name == "Measured Older App").SizeBytes == 1234 + 2345 &&
              reloadedHistory.Single(entry => entry.Name == "Still Unknown App").SizeBytes is null,
            "Resolved history sizes are persisted back to history.json so later Dashboard loads show them immediately (v1.1.3)");
        string loadRoot = Directory.CreateDirectory(Path.Combine(fixture, "history-load-resolved")).FullName;
        var loadHistory = new UninstallHistoryService(loadRoot);
        string loadFolder = Directory.CreateDirectory(Path.Combine(fixture, "history-load-folder")).FullName;
        File.WriteAllBytes(Path.Combine(loadFolder, "payload.bin"), new byte[4321]);
        ApplicationSizeService.Invalidate(loadFolder);
        await loadHistory.RecordAsync(MissingSize("Loaded Resolved App", loadFolder, "res-load"));
        var loadedEntries = await loadHistory.LoadWithResolvedSizesAsync(Array.Empty<InstalledProgram>(), default, Array.Empty<InstalledProgram>());
        Check(loadedEntries.Single().SizeBytes == 4321 &&
              (await new UninstallHistoryService(loadRoot).LoadAsync()).Single().SizeBytes == 4321,
            "Dashboard history loading resolves missing sizes and persists the result without needing another inventory match (v1.1.3)");
        Console.WriteLine($"LargeGames152: {checks} checks passed.");
        return 0;
    }
}
