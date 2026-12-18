using Microsoft.Win32;
using PolarUninstallerWpf.Services;

internal static class RemovalDepthChecks
{
    internal static async Task<int> RunAsync()
    {
        int passed = 0, failed = 0;
        void Check(bool ok, string label)
        {
            if (ok) passed++; else failed++;
            Console.WriteLine((ok ? "PASS " : "FAIL ") + label);
        }

        // One-time update notice logic.
        Check(UpdateNoticeService.ShouldShow(null, "1.0.156", true), "Upgrade from a build without a stored version shows the notice");
        Check(!UpdateNoticeService.ShouldShow(null, "1.0.156", false), "Fresh installation does not show the upgrade notice");
        Check(UpdateNoticeService.ShouldShow("1.0.155", "1.0.156", true), "Upgrade from 1.0.155 shows the notice");
        Check(!UpdateNoticeService.ShouldShow("1.0.156", "1.0.156", true), "The notice is not repeated on the same version");
        Check(!UpdateNoticeService.ShouldShow("1.0.160", "1.0.156", true), "A newer stored version does not show an older notice");
        Check(!UpdateNoticeService.ShouldShow("not-a-version", "1.0.156", true), "Malformed stored version is ignored");
        Check(UpdateNoticeService.Lines(false).Count == 3 && UpdateNoticeService.Lines(false)[^1] == "Polar Team Management",
            "English notice has three lines and the team signature");
        Check(UpdateNoticeService.Lines(true).Count == 3 && UpdateNoticeService.Lines(true)[^1] == "إدارة فريق بولار",
            "Arabic notice has three lines and the team signature");

        // Multi-user data roots.
        string root = Path.Combine(AppContext.BaseDirectory, "fixtures", "depth156-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string first = Path.Combine(root, "FirstUser"), second = Path.Combine(root, "SecondUser");
            foreach (string profile in new[] { first, second })
                foreach (string relative in new[] { @"AppData\Local", @"AppData\Roaming", @"AppData\LocalLow" })
                    Directory.CreateDirectory(Path.Combine(profile, relative));
            Directory.CreateDirectory(Path.Combine(first, @"AppData\LocalLow"));
            var roots = OwnedDataService.ProfileDataRoots(new[] { first, second, Path.Combine(root, "Missing") })
                .Select(path => path.ToLowerInvariant()).ToArray();
            Check(roots.Length == 6 && roots.All(path => path.StartsWith(first.ToLowerInvariant()) || path.StartsWith(second.ToLowerInvariant())),
                "Profile data roots cover every existing profile and skip missing ones");
            Check(roots.Distinct().Count() == roots.Length, "Profile data roots are not duplicated");

            // Loaded other-user hives are judged by the shared-key rules.
            Check(RegistryCleanupService.IsProtectedPath(@"S-1-5-21-1-2-3-4\Software\Microsoft\Windows"),
                "A SID-prefixed shared Registry root stays protected");
            Check(RegistryCleanupService.IsProtectedPath(@"S-1-5-21-1-2-3-4\Software\Riot Games"),
                "A SID-prefixed Riot key stays protected");
            Check(!RegistryCleanupService.IsProtectedPath(@"S-1-5-21-1-2-3-4\Software\Acme\Widget"),
                "An ordinary SID-prefixed product key is not protected");

            // Broken uninstall registration: exact key is backed up and removed.
            string keyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PolarBrokenFixture-" + Guid.NewGuid().ToString("N");
            string backup = Path.Combine(root, "registry-backup");
            try
            {
                using (var key = Registry.CurrentUser.CreateSubKey(keyPath))
                {
                    key!.SetValue("DisplayName", "Polar Broken Fixture");
                    key.SetValue("DisplayVersion", "1.0");
                    key.SetValue("UninstallString", "\"" + Path.Combine(root, "missing", "unins000.exe") + "\"");
                }
                using (var key = Registry.CurrentUser.OpenSubKey(keyPath))
                {
                    string name = Convert.ToString(key!.GetValue("DisplayName")) ?? "";
                    string command = Convert.ToString(key.GetValue("UninstallString")) ?? "";
                    string version = Convert.ToString(key.GetValue("DisplayVersion")) ?? "";
                    var record = new RegistryLeftover(RegistryHive.CurrentUser, RegistryView.Registry64,
                        keyPath, name, "", command, version);
                    var program = new InstalledProgram(name, "PolarFixture", "1.0", "", "", null, command,
                        "Windows", "", null, null, false) { Registration = record };
                    Check(BrokenRegistrationService.IsBroken(program), "A registration with a missing uninstaller and no payload is broken");
                    Check(SmartUninstallSelectionService.Evaluate(program, new[] { program }).DeepEnabled,
                        "A broken registration enables Deep Uninstall");
                    var result = await BrokenRegistrationService.CleanAsync(program, backup);
                    Check(result.RegistrationGone && result.Removed == 1, "The exact broken registration is removed");
                    Check(!LeftoverService.RegistrationExists(record), "The broken registration no longer exists");
                    Check(Directory.Exists(backup) && Directory.GetFiles(backup, "*.reg").Length > 0,
                        "A Registry backup is written before removing the broken registration");
                }
            }
            finally { try { Registry.CurrentUser.DeleteSubKeyTree(keyPath, false); } catch { } }

            // A live payload keeps the normal verified route instead.
            string game = Path.Combine(root, "Installed Game");
            Directory.CreateDirectory(game);
            File.WriteAllText(Path.Combine(game, "Game.exe"), "fixture payload");
            var noCommand = new InstalledProgram("Polar Payload Fixture", "PolarFixture", "1",
                game, Source: "Windows");
            Check(!BrokenRegistrationService.IsBroken(noCommand),
                "A live installation payload is not treated as a broken registration");

            // Registrations without InstallLocation match through their command path.
            string appFolder = Path.Combine(root, "Command Path App");
            Directory.CreateDirectory(appFolder);
            File.WriteAllText(Path.Combine(appFolder, "unins000.exe"), "unexecuted fixture stub");
            string appKeyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PolarCommandFixture-" + Guid.NewGuid().ToString("N");
            try
            {
                using (var key = Registry.CurrentUser.CreateSubKey(appKeyPath))
                {
                    key!.SetValue("DisplayName", "Polar Command Fixture");
                    key.SetValue("UninstallString", "\"" + Path.Combine(appFolder, "unins000.exe") + "\" /S");
                }
                var app = new InstalledProgram("Polar Command Fixture", "PolarFixture", "1", appFolder,
                    Source: "Windows");
                var captured = await new LeftoverService(Path.Combine(root, "leftover-backup")).CaptureAsync(app);
                Check(captured.Any(record => record.Path.EndsWith(Path.GetFileName(appKeyPath), StringComparison.OrdinalIgnoreCase)),
                    "A registration without InstallLocation matches the command path inside the application folder");
                var unrelated = app with { Location = Path.Combine(root, "Unrelated Folder") };
                Directory.CreateDirectory(unrelated.Location);
                var notCaptured = await new LeftoverService(Path.Combine(root, "leftover-backup")).CaptureAsync(unrelated);
                Check(notCaptured.All(record => !record.Path.EndsWith(Path.GetFileName(appKeyPath), StringComparison.OrdinalIgnoreCase)),
                    "A command outside the application folder cannot claim the registration");
            }
            finally { try { Registry.CurrentUser.DeleteSubKeyTree(appKeyPath, false); } catch { } }
        }
        finally { try { Directory.Delete(root, true); } catch { } }

        Console.WriteLine($"{passed} removal-depth checks passed, {failed} failures. Disposable fixtures only; no installed application was changed.");
        return failed == 0 ? 0 : 1;
    }
}
