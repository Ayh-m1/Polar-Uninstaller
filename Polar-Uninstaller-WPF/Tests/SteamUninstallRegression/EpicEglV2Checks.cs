using System.Text.Json;
using PolarUninstallerWpf.Services;

internal static class EpicEglV2Checks
{
    internal static int Run()
    {
        int passed = 0, failed = 0;
        void Check(bool ok, string label)
        {
            if (ok) passed++; else failed++;
            Console.WriteLine((ok ? "PASS " : "FAIL ") + label);
        }

        string root = Path.Combine(AppContext.BaseDirectory, "fixtures", "epic-eglv2-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            const string id = "A1B2C3D4E5F60718293A4B5C6D7E8F90";
            const string ns = "0123456789ABCDEF0123456789ABCDEF";
            const string item = "11112222333344445555666677778888";
            const string artifact = "9999AAAABBBBCCCCDDDDEEEEFFFF0000";
            string gameDir = Path.Combine(root, "GameDir");
            const string launchRelative = "Binaries/Win64/Game.exe";
            string launch = CreateGame(gameDir, launchRelative, id, magic: 0x44BEC00C);
            string launcher = Path.Combine(root, "EpicGamesLauncher.exe");
            File.WriteAllText(launcher, "unexecuted fixture stub");
            string uninstallUri = "com.epicgames.launcher://apps/" + ns + ":" + item + ":" + artifact + "?action=uninstall";
            string officialCommand = "\"" + launcher + "\" \"" + uninstallUri + "\"";
            string logs = Path.Combine(root, "logs");
            Directory.CreateDirectory(logs);
            int logCounter = 0;
            string NewLog(params object[] records)
            {
                string path = Path.Combine(logs, "installations-" + (++logCounter) + ".jsonl");
                var lines = new List<string> { JsonSerializer.Serialize(new { version = 1, writtenAt = "2026-12-16T11:02:06Z", entries = records.Length }) };
                foreach (var record in records) lines.Add(JsonSerializer.Serialize(record));
                File.WriteAllLines(path, lines);
                return path;
            }
            object Record(string installationId, bool complete, string dir, string itemId = item,
                string catalogNamespace = ns, string artifactId = artifact, string launchExecutable = launchRelative) =>
                new { installationId, complete, dir, @namespace = catalogNamespace, itemId, artifactId, version = "1.2.3", launchExecutable };

            // Valid complete new-layout record is discovered as a verified Epic game.
            string goodLog = NewLog(Record(id, true, gameDir));
            var games = LauncherMetadataDiscovery.Epic(CancellationToken.None, _ => { },
                Array.Empty<string>(), Array.Empty<string>(), new[] { goodLog });
            Check(games.Count == 1, "Complete EGL v2 record is discovered");
            var game = games[0];
            Check(game.Identifier == "epic:" + item && game.Location == gameDir && game.Name == "GameDir" &&
                  game.Publisher == "Epic Games" && game.Version == "1.2.3" && game.IconPath == launch &&
                  game.Source == "Epic Games" && game.RequiresOfficialRemoval,
                "EGL v2 game identity, folder-name fallback and metadata are populated");
            Check(game.LaunchUri == "com.epicgames.launcher://apps/" +
                  Uri.EscapeDataString(ns + ":" + item + ":" + artifact) + "?action=launch&silent=true",
                "EGL v2 game exposes the old-style launch URI");
            Check(GameClassificationService.Classify(game) == GameClassificationService.Classification.VerifiedGame,
                "EGL v2 game classifies as VerifiedGame");

            // ARP uninstall URI supplies the Epic product identity.
            Check(WindowsInventoryService.EpicProductId(officialCommand) == "epic:" + item,
                "ARP uninstall URI yields epic:<catalogItemId>");
            Check(WindowsInventoryService.EpicProductId("com.epicgames.launcher://apps/" + ns + ":" + item + ":Sugar?action=uninstall") == "epic:" + item,
                "ARP uninstall URI accepts alphanumeric artifact names");
            Check(WindowsInventoryService.EpicProductId("com.epicgames.launcher://apps/" + ns + ":not-hex:" + artifact + "?action=uninstall") == "",
                "ARP uninstall URI rejects a non-hex catalog id");
            Check(WindowsInventoryService.EpicProductId("com.epicgames.launcher://apps/" + ns + ":" + item + "?action=uninstall") == "",
                "ARP uninstall URI requires all three identity segments");
            Check(WindowsInventoryService.EpicProductId(launcher + " --uninstall") == "",
                "Unrelated uninstall command cannot invent an Epic identity");
            Check(WindowsInventoryService.EpicProductId("") == "", "Empty uninstall command yields no Epic identity");

            // Registered official command resolves through the Game route, including after ARP merge.
            var withCommand = game with { Uninstall = officialCommand };
            var route = SmartUninstallSelectionService.ResolveGame(withCommand);
            Check(route is { DirectEpic: false, ManualInteraction: false } && route.Target == launcher &&
                  route.Arguments.Count == 1 && route.Arguments[0] == uninstallUri,
                "Registered Epic launcher URI selects the official Game route, not direct deletion");
            var arp = new InstalledProgram("Displayed Game", "EGFG LLC", "", game.Location, "", null, officialCommand,
                "Windows", WindowsInventoryService.EpicProductId(officialCommand), null, null, true);
            var inventory = InventoryMerger.Merge(new[] { arp, game });
            Check(inventory.Count == 1 && inventory[0].Identifier == "epic:" + item &&
                  inventory[0].Uninstall == officialCommand && inventory[0].Name == "Displayed Game",
                "ARP row and EGL v2 row merge into one game with the registered command");
            var decision = SmartUninstallSelectionService.Evaluate(inventory[0], inventory);
            Check(decision.GamesEnabled && decision.GameRoute is { DirectEpic: false } &&
                  decision.GameRoute.Target == launcher && decision.GameRoute.Arguments.Contains(uninstallUri),
                "Merged EGL v2 game enables Games Uninstall with the official Epic route");

            // Latest record per installation ID wins; completeness is required for discovery.
            string latestIncomplete = NewLog(Record(id, true, gameDir), Record(id, false, gameDir));
            Check(LauncherMetadataDiscovery.Epic(CancellationToken.None, _ => { }, Array.Empty<string>(),
                    Array.Empty<string>(), new[] { latestIncomplete }).Count == 0,
                "Latest incomplete update hides discovery even after an earlier complete line");
            string latestComplete = NewLog(Record(id, false, gameDir), Record(id, true, gameDir));
            Check(LauncherMetadataDiscovery.Epic(CancellationToken.None, _ => { }, Array.Empty<string>(),
                    Array.Empty<string>(), new[] { latestComplete }).Count == 1,
                "Latest complete record is discovered after an earlier incomplete line");
            const string otherId = "B1B2C3D4E5F60718293A4B5C6D7E8F90";
            const string otherItem = "88887777666655554444333322221111";
            string otherDir = Path.Combine(root, "OtherGame");
            CreateGame(otherDir, "Other.exe", otherId, 0x44BEC00C);
            string independentIds = NewLog(Record(id, true, gameDir), Record(otherId, true, otherDir, itemId: otherItem, launchExecutable: "Other.exe"),
                Record(id, false, gameDir));
            var multiple = LauncherMetadataDiscovery.Epic(CancellationToken.None, _ => { }, Array.Empty<string>(),
                Array.Empty<string>(), new[] { independentIds });
            Check(multiple.Count == 1 && multiple[0].Location == otherDir && multiple[0].Identifier == "epic:" + otherItem,
                "Each installation ID keeps its own latest record");
            string truncatedTail = Path.Combine(logs, "truncated-tail.jsonl");
            File.WriteAllLines(truncatedTail, new[]
            {
                JsonSerializer.Serialize(new { version = 1, entries = 1 }),
                JsonSerializer.Serialize(Record(id, true, gameDir)),
                "{\"installationId\":\"" + id + "\""
            });
            Check(LauncherMetadataDiscovery.Epic(CancellationToken.None, _ => { }, Array.Empty<string>(),
                    Array.Empty<string>(), new[] { truncatedTail }).Count == 1,
                "Malformed trailing line does not invalidate the latest valid complete record");

            // Validation failures reject the record.
            string missingDir = Path.Combine(root, "MissingGame");
            Check(LauncherMetadataDiscovery.Epic(CancellationToken.None, _ => { }, Array.Empty<string>(),
                    Array.Empty<string>(), new[] { NewLog(Record(id, true, missingDir)) }).Count == 0,
                "Missing installation directory is rejected");
            string missingManifestDir = Path.Combine(root, "NoManifest");
            CreateGame(missingManifestDir, "Game.exe", id, 0x44BEC00C, writeManifest: false);
            Check(LauncherMetadataDiscovery.Epic(CancellationToken.None, _ => { }, Array.Empty<string>(),
                    Array.Empty<string>(), new[] { NewLog(Record(id, true, missingManifestDir, launchExecutable: "Game.exe")) }).Count == 0,
                "Missing .egstore manifest is rejected");
            string wrongMagicDir = Path.Combine(root, "WrongMagic");
            CreateGame(wrongMagicDir, "Game.exe", id, 0x12345678);
            Check(LauncherMetadataDiscovery.Epic(CancellationToken.None, _ => { }, Array.Empty<string>(),
                    Array.Empty<string>(), new[] { NewLog(Record(id, true, wrongMagicDir, launchExecutable: "Game.exe")) }).Count == 0,
                "Manifest without Epic build magic is rejected");
            string missingLaunchDir = Path.Combine(root, "MissingLaunch");
            CreateGame(missingLaunchDir, "Game.exe", id, 0x44BEC00C, writeLaunch: false);
            Check(LauncherMetadataDiscovery.Epic(CancellationToken.None, _ => { }, Array.Empty<string>(),
                    Array.Empty<string>(), new[] { NewLog(Record(id, true, missingLaunchDir, launchExecutable: "Game.exe")) }).Count == 0,
                "Missing launch executable is rejected");
            string outside = Path.Combine(root, "Outside.exe");
            File.WriteAllText(outside, "unexecuted fixture stub");
            Check(LauncherMetadataDiscovery.Epic(CancellationToken.None, _ => { }, Array.Empty<string>(),
                    Array.Empty<string>(), new[] { NewLog(Record(id, true, gameDir, launchExecutable: "../Outside.exe")) }).Count == 0,
                "Parent-traversal launch executable is rejected");
            Check(LauncherMetadataDiscovery.Epic(CancellationToken.None, _ => { }, Array.Empty<string>(),
                    Array.Empty<string>(), new[] { NewLog(Record(id, true, gameDir, launchExecutable: outside)) }).Count == 0,
                "Absolute launch executable outside the folder is rejected");
            Check(LauncherMetadataDiscovery.Epic(CancellationToken.None, _ => { }, Array.Empty<string>(),
                    Array.Empty<string>(), new[] { NewLog(Record("not-hex", true, gameDir)) }).Count == 0,
                "Non-hex installation ID is rejected");
            Check(LauncherMetadataDiscovery.Epic(CancellationToken.None, _ => { }, Array.Empty<string>(),
                    Array.Empty<string>(), new[] { NewLog(Record(id[..31], true, gameDir)) }).Count == 0,
                "Short installation ID is rejected");
            Check(LauncherMetadataDiscovery.Epic(CancellationToken.None, _ => { }, Array.Empty<string>(),
                    Array.Empty<string>(), new[] { NewLog(Record(id, true, gameDir, catalogNamespace: "bad:ns")) }).Count == 0,
                "Unsafe namespace token is rejected");
            Check(LauncherMetadataDiscovery.Epic(CancellationToken.None, _ => { }, Array.Empty<string>(),
                    Array.Empty<string>(), new[] { NewLog(Record(id, true, gameDir, itemId: "bad item")) }).Count == 0,
                "Unsafe itemId token is rejected");
            Check(LauncherMetadataDiscovery.Epic(CancellationToken.None, _ => { }, Array.Empty<string>(),
                    Array.Empty<string>(), new[] { NewLog(Record(id, true, gameDir, artifactId: "bad/artifact")) }).Count == 0,
                "Unsafe artifactId token is rejected");

            // Removal monitor treats any matching latest record (even incomplete) as present.
            Check(LauncherMetadataDiscovery.EpicInstallationPresent(item, gameDir, new[] { goodLog }),
                "Monitor presence check sees a matching complete record");
            Check(LauncherMetadataDiscovery.EpicInstallationPresent(item, gameDir, new[] { latestIncomplete }),
                "Monitor presence check counts an incomplete latest record");
            Check(LauncherMetadataDiscovery.EpicInstallationPresent("ffffffffffffffffffffffffffffffff", gameDir, new[] { latestComplete }),
                "Monitor presence check matches by installation path");
            string brokenLineLog = Path.Combine(logs, "broken.jsonl");
            File.WriteAllLines(brokenLineLog, new[] { JsonSerializer.Serialize(new { version = 1, entries = 1 }), "{\"broken\":\"" + item });
            Check(LauncherMetadataDiscovery.EpicInstallationPresent(item, gameDir, new[] { brokenLineLog }),
                "Monitor presence check treats an unparseable line naming the product as present");

            var present = UninstallMonitorService.ProbeEpic(game, item, false,
                Array.Empty<string>(), Array.Empty<string>(), new[] { goodLog });
            Check(!present.Confirmed && present.LauncherRecordPresent && present.InstallationFolderPresent,
                "Epic probe refuses confirmation while the EGL v2 record and folder exist");
            var incompleteProbe = UninstallMonitorService.ProbeEpic(game, item, false,
                Array.Empty<string>(), Array.Empty<string>(), new[] { latestIncomplete });
            Check(!incompleteProbe.Confirmed && incompleteProbe.LauncherRecordPresent,
                "Epic probe refuses confirmation while the latest EGL v2 record is incomplete");
            Directory.Delete(gameDir, true);
            var recordOnly = UninstallMonitorService.ProbeEpic(game, item, false,
                Array.Empty<string>(), Array.Empty<string>(), new[] { goodLog });
            Check(!recordOnly.Confirmed && recordOnly.LauncherRecordPresent && !recordOnly.InstallationFolderPresent,
                "Epic probe refuses confirmation when only the EGL v2 record remains");
            string unrelatedLog = NewLog(Record(otherId, true, otherDir, itemId: "ffffffffffffffffffffffffffffffff", launchExecutable: "Other.exe"));
            var removed = UninstallMonitorService.ProbeEpic(game, item, false,
                Array.Empty<string>(), Array.Empty<string>(), new[] { unrelatedLog });
            Check(removed.Confirmed && !removed.LauncherRecordPresent && !removed.InstallationFolderPresent,
                "Epic probe confirms only after the EGL v2 record and folder are gone");
        }
        catch (Exception ex)
        {
            Check(false, "EGL v2 fixture threw: " + ex);
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
        Console.WriteLine($"{passed} EGL v2 checks passed, {failed} failures. Fixtures only; no installed game was changed or launched.");
        return failed == 0 ? 0 : 1;
    }

    private static string CreateGame(string directory, string launchRelative, string installationId,
        uint magic, bool writeManifest = true, bool writeLaunch = true)
    {
        Directory.CreateDirectory(directory);
        string launch = Path.GetFullPath(Path.Combine(directory, launchRelative));
        if (writeLaunch)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(launch)!);
            File.WriteAllText(launch, "unexecuted fixture stub");
        }
        if (writeManifest)
        {
            string metadata = Path.Combine(directory, ".egstore");
            Directory.CreateDirectory(metadata);
            File.WriteAllBytes(Path.Combine(metadata, installationId + ".manifest"),
                BitConverter.GetBytes(magic).Concat(new byte[] { 0, 0, 0, 0 }).ToArray());
        }
        return launch;
    }
}
