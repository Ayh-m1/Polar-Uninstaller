using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;
using PolarUninstallerWpf;
using PolarUninstallerWpf.Services;
using Path=System.IO.Path;

internal static partial class Parts146Checks
{
    internal static int RunVersion156()
    {
        Setup("Version156");
        try
        {
            try { ReleaseNotes156Checks(); }
            catch (Exception ex) { Check(false, "v1.0.156 release-note checks threw: " + ex); }
            try { ReviewWindow156Checks(); }
            catch (Exception ex) { Check(false, "v1.0.156 review-window checks threw: " + ex); }
            try { OwnedData156Checks(); }
            catch (Exception ex) { Check(false, "v1.0.156 owned-data checks threw: " + ex); }
            try { DeepLeftover156Checks(); }
            catch (Exception ex) { Check(false, "v1.0.156 deep-leftover checks threw: " + ex); }
            try { UpdateNotice156Checks(); }
            catch (Exception ex) { Check(false, "v1.0.156 update-notice checks threw: " + ex); }
            try { SharedCleanup156Checks(); }
            catch (Exception ex) { Check(false, "v1.0.156 shared-cleanup checks threw: " + ex); }
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
        return Finish("Version156");
    }

    private static void ReleaseNotes156Checks()
    {
        var english = ReleaseNotesService.LoadCurrent(false);
        var arabic = ReleaseNotesService.LoadCurrent(true);
        Check(AppInfo.Version == "1.0.159" && english?.Version == "1.0.159" && arabic?.Version == "1.0.159" &&
              english?.Entries.Count == 4 && arabic?.Entries.Count == 4,
            "Version is v1.0.159 and both bilingual release-note entries are embedded");
        Check(english != null && arabic != null &&
              english.Entries.All(entry => !entry.Any(character => character >= '\u0600' && character <= '\u06FF')) &&
              arabic.Entries.All(entry => entry.Any(character => character >= '\u0600' && character <= '\u06FF')) &&
              english.Entries.Any(entry => entry.Contains("Registry", StringComparison.Ordinal)) &&
              arabic.Entries.Any(entry => entry.Contains("فحص Registry", StringComparison.Ordinal)) &&
              arabic.Entries.Any(entry => entry.Contains("التغطية", StringComparison.Ordinal)),
            "English notes stay English and Arabic notes are fully localized");
    }

    private static void UpdateNotice156Checks()
    {
        var english = new UpdateNoticeWindow(false) { ShowInTaskbar = false };
        Check(english.Title == "Important update" && english.FlowDirection == FlowDirection.LeftToRight,
            "English update notice is titled and left-to-right");
        var englishText = LogicalTree<TextBlock>(english).Select(text => text.Text).ToArray();
        Check(englishText.Any(text => text.Contains("Deep Uninstall", StringComparison.Ordinal)) &&
              englishText.Any(text => text.Contains("Polar Team Management", StringComparison.Ordinal)),
            "English update notice carries the message and team signature");
        var arabicWindow = new UpdateNoticeWindow(true) { ShowInTaskbar = false };
        Check(arabicWindow.Title == "تحديث مهم" && arabicWindow.FlowDirection == FlowDirection.RightToLeft,
            "Arabic update notice is localized and right-to-left");
        Check(LogicalTree<TextBlock>(arabicWindow).Any(text => text.Text.Contains("إدارة فريق بولار", StringComparison.Ordinal)),
            "Arabic update notice carries the team signature");
    }

    private static IEnumerable<T> LogicalTree<T>(object parent) where T : DependencyObject
    {
        var seen = new HashSet<DependencyObject>();
        var pending = new Stack<object>();
        pending.Push(parent);
        while (pending.Count > 0)
        {
            object current = pending.Pop();
            if (current is DependencyObject element)
            {
                if (!seen.Add(element)) continue;
                if (element is T match) yield return match;
                foreach (object child in LogicalTreeHelper.GetChildren(element)) pending.Push(child);
            }
            else if (current is FrameworkContentElement content)
            {
                foreach (object child in LogicalTreeHelper.GetChildren(content)) pending.Push(child);
            }
        }
    }

    private static Button NamedButton(Window window, string label) =>
        LogicalTree<Button>(window).Single(button => Equals(button.Content, label));

    private static CheckBox BoxFor(Window window, string path) =>
        LogicalTree<CheckBox>(window).Single(box =>
            box.Content is TextBlock text && text.Text.Contains(path, StringComparison.Ordinal));

    private static TextBlock TitleFor(Window window) =>
        ((DockPanel)window.Content).Children.OfType<TextBlock>().First();

    private static void ReviewWindow156Checks()
    {
        static Task<IReadOnlyList<string>> Noop() => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
        string filePath = @"C:\Fixture\leftover.bin";
        string registryPath = @"HKCU\Software\Fixture";
        string personalPath = @"C:\Fixture\settings.json";

        // English window: defaults, explicit selection, and the two-click
        // destructive confirmation are exercised through a real modal loop.
        var file = new LeftoverChoice("Remaining application files", filePath, "12 B", "reason", Noop, true);
        var registry = new LeftoverChoice("Registry (uninstall entry)", registryPath, "", "reason", Noop, true);
        var personal = new LeftoverChoice("Personal data", personalPath, "20 B", "reason", Noop, false);
        var window = new LeftoverReviewWindow(false, new[] { personal, file, registry }, deepCleanup: true) { ShowInTaskbar = false };
        Check(window.Title == "Review uninstall leftovers" && window.Width == 760 && window.Height == 600,
            "Deep cleanup review opens with its dedicated title and size");
        Check(window.Selected.Count == 2 && window.Selected.Contains(file) && window.Selected.Contains(registry) &&
              !window.Selected.Contains(personal),
            "Verified files and Registry entries are selected by default while personal data stays unchecked");

        var title = TitleFor(window);
        var remove = NamedButton(window, "Remove Selected");
        var selectAll = NamedButton(window, "Select All");
        var deselectAll = NamedButton(window, "Deselect All");
        var skip = NamedButton(window, "Skip Cleanup");
        Check(skip != null, "Review offers an explicit skip action");
        selectAll.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(window.Selected.Count == 3, "Select All checks every listed leftover including personal data");
        deselectAll.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(window.Selected.Count == 0, "Deselect All clears every choice");
        remove.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(Equals(remove.Content, "Remove Selected") && window.DialogResult == null,
            "Remove Selected does nothing when no item is selected");

        BoxFor(window, filePath).IsChecked = true;
        BoxFor(window, registryPath).IsChecked = true;
        bool firstConfirmation = false, personalConfirmation = false, confirmedAfterSecondClick = false;
        bool? dialogResult = null;
        Exception? scriptError = null;
        window.Loaded += (_, _) =>
        {
            try
            {
                remove.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                firstConfirmation = Equals(remove.Content, "Confirm removal (2)") &&
                    title.Text.Contains("Confirm permanent removal of 2 selected leftover(s)?", StringComparison.Ordinal) &&
                    title.Text.Contains("Registry entries are backed up first", StringComparison.Ordinal) &&
                    !title.Text.Contains("personal data item", StringComparison.Ordinal);
                BoxFor(window, personalPath).IsChecked = true;
                remove.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                personalConfirmation = Equals(remove.Content, "Confirm removal (3)") &&
                    title.Text.Contains("including 1 personal data item", StringComparison.Ordinal) &&
                    title.Text.Contains("permanently deleted", StringComparison.Ordinal);
                remove.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                confirmedAfterSecondClick = true;
            }
            catch (Exception ex)
            {
                scriptError = ex;
                if (window.IsVisible) window.Close();
            }
        };
        var timeout = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
        timeout.Tick += (_, _) => { timeout.Stop(); if (window.IsVisible) window.Close(); };
        timeout.Start();
        try { dialogResult = window.ShowDialog(); }
        finally { timeout.Stop(); }
        Check(scriptError == null, "Review confirmation script completed without error" + (scriptError == null ? "" : ": " + scriptError));
        Check(firstConfirmation, "First confirmation names the selected count and Registry backups before any personal item is checked");
        Check(personalConfirmation, "Confirming personal data states how many personal items will be permanently deleted");
        Check(confirmedAfterSecondClick && dialogResult == true, "A second identical click returns the confirmed selection to the caller");

        static Task<IReadOnlyList<string>> ArabicNoop() => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
        var arRegistry = new LeftoverChoice("الريجستري (إدخال إلغاء التثبيت)", "HKCU\\Software\\ArabicFixture", "", "سبب", ArabicNoop, true);
        var arPersonal = new LeftoverChoice("بيانات شخصية", @"C:\ArabicFixture\settings.json", "20 بايت", "سبب", ArabicNoop, false);
        var arabicWindow = new LeftoverReviewWindow(true, new[] { arRegistry, arPersonal }, deepCleanup: true);
        Check(arabicWindow.Title == "مراجعة بقايا إلغاء التثبيت" && arabicWindow.FlowDirection == FlowDirection.RightToLeft &&
              arabicWindow.Selected.Count == 1 && arabicWindow.Selected[0] == arRegistry,
            "Arabic deep review is right-to-left, localized, and keeps personal data unchecked");
        BoxFor(arabicWindow, @"C:\ArabicFixture\settings.json").IsChecked = true;
        var arabicRemove = NamedButton(arabicWindow, "حذف المحدد");
        arabicRemove.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(arabicRemove.Content is string arabicButton && arabicButton.Contains("تأكيد الحذف", StringComparison.Ordinal) &&
              arabicButton.Contains("2", StringComparison.Ordinal) &&
              TitleFor(arabicWindow).Text.Contains("من البيانات الشخصية", StringComparison.Ordinal) &&
              TitleFor(arabicWindow).Text.Contains("تُنسخ إدخالات الريجستري احتياطيًا", StringComparison.Ordinal),
            "Arabic confirmation reports selected personal items and Registry backups");
    }

    private static void OwnedData156Checks()
    {
        string fixture = Path.Combine(root, "owned-evidence");
        string product = "Polar156Owned" + Guid.NewGuid().ToString("N")[..6];
        string publisher = "Polar156Vendor" + Guid.NewGuid().ToString("N")[..6];
        string install = Directory.CreateDirectory(Path.Combine(fixture, "install")).FullName;
        var program = new InstalledProgram(product, publisher, "1.0", install);

        string nestedRoot = Directory.CreateDirectory(Path.Combine(fixture, "nested-root")).FullName;
        string nested = Directory.CreateDirectory(Path.Combine(nestedRoot, publisher, product)).FullName;
        File.WriteAllText(Path.Combine(nested, "data.bin"), "owned nested fixture");
        var nestedScan = OwnedDataService.ScanAsync(program, new[] { nestedRoot }, CancellationToken.None);
        Wait(nestedScan);
        Check(nestedScan.Result.Count == 1 && LeftoverService.EqualPath(nestedScan.Result[0].Path, nested) &&
              nestedScan.Result[0].Evidence.Contains("folder names", StringComparison.Ordinal),
            "Nested publisher/product folder is verified by folder identity");

        string metadataRoot = Directory.CreateDirectory(Path.Combine(fixture, "metadata-root")).FullName;
        string metadataFolder = Directory.CreateDirectory(Path.Combine(metadataRoot, "Polar Uninstaller")).FullName;
        File.Copy(typeof(AppInfo).Assembly.Location, Path.Combine(metadataFolder, "stub.dll"));
        var metadataProgram = new InstalledProgram("Polar Uninstaller", "Polar", "1.0", install);
        var metadataScan = OwnedDataService.ScanAsync(metadataProgram, new[] { metadataRoot }, CancellationToken.None);
        Wait(metadataScan);
        Check(metadataScan.Result.Count == 1 && LeftoverService.EqualPath(metadataScan.Result[0].Path, metadataFolder) &&
              metadataScan.Result[0].Evidence.Contains("metadata", StringComparison.Ordinal),
            "A plain product-named folder is verified only by matching executable product and publisher metadata");

        string nameRoot = Directory.CreateDirectory(Path.Combine(fixture, "name-only-root")).FullName;
        string nameOnly = Directory.CreateDirectory(Path.Combine(nameRoot, product)).FullName;
        File.WriteAllText(Path.Combine(nameOnly, "notes.txt"), "name-only fixture is not ownership evidence");
        var nameScan = OwnedDataService.ScanAsync(program, new[] { nameRoot }, CancellationToken.None);
        Wait(nameScan);
        Check(nameScan.Result.Count == 0, "A similar folder name without product and publisher evidence is rejected");

        string overlapRoot = Directory.CreateDirectory(Path.Combine(install, publisher, product)).Parent!.FullName;
        var overlapScan = OwnedDataService.ScanAsync(program, new[] { install }, CancellationToken.None);
        Wait(overlapScan);
        Check(overlapScan.Result.Count == 0 && Directory.Exists(overlapRoot),
            "Data folders overlapping the installation folder are excluded");

        var rootsMethod = typeof(OwnedDataService).GetMethod("DefaultRoots", BindingFlags.NonPublic | BindingFlags.Static)!;
        var defaultRoots = (IReadOnlyList<string>)rootsMethod.Invoke(null, null)!;
        string localLow = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "LocalLow");
        bool hasLocal = defaultRoots.Any(path => LeftoverService.EqualPath(path, Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)));
        bool hasRoaming = defaultRoots.Any(path => LeftoverService.EqualPath(path, Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)));
        bool hasProgramData = defaultRoots.Any(path => LeftoverService.EqualPath(path, Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)));
        bool hasLocalLow = !Directory.Exists(localLow) || defaultRoots.Any(path => LeftoverService.EqualPath(path, localLow));
        Check(hasLocal && hasRoaming && hasProgramData && hasLocalLow,
            "Default owned-data roots cover Local, Roaming, ProgramData and LocalLow");
    }

    private static void DeepLeftover156Checks()
    {
        string fixture = Path.Combine(root, "deep-leftovers");
        string token = Guid.NewGuid().ToString("N")[..6];
        string product = "Polar156App" + token;
        string publisher = "Polar156Vendor" + token;
        string install = Directory.CreateDirectory(Path.Combine(fixture, "install", product)).FullName;
        string main = Path.Combine(install, product + ".exe");
        string safeFile = Path.Combine(install, "leftover.bin");
        string safeDir = Directory.CreateDirectory(Path.Combine(install, "cache")).FullName;
        string safeNested = Path.Combine(safeDir, "cache.bin");
        string personalSettings = Path.Combine(install, "settings.json");
        string personalDir = Directory.CreateDirectory(Path.Combine(install, "profiles")).FullName;
        string personalProfile = Path.Combine(personalDir, "user.sav");
        File.WriteAllText(main, "disposable fixture executable-shaped file");
        File.WriteAllText(safeFile, "safe remaining fixture file");
        File.WriteAllText(safeNested, "safe nested fixture file");
        File.WriteAllText(personalSettings, "personal fixture settings");
        File.WriteAllText(personalProfile, "personal fixture profile");
        string owned = Directory.CreateDirectory(Path.Combine(fixture, "data", publisher, product)).FullName;
        File.WriteAllText(Path.Combine(owned, "owned.dat"), "owned fixture data");
        string moved = Directory.CreateDirectory(Path.Combine(fixture, "moved")).FullName;
        string registrationKey = "Software\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\Polar156Fixture" + token;
        string settingsKey = "Software\\" + publisher + "\\" + product;
        string changedKey = "Software\\" + product;
        string backup = Path.Combine(fixture, "registry-backups");
        string quarantineDir = Path.Combine(fixture, "quarantine");
        var service = new DeepLeftoverService(backup, quarantineDirectory: quarantineDir);
        try
        {
            using (var key = Registry.CurrentUser.CreateSubKey(registrationKey))
            {
                key!.SetValue("DisplayName", product);
                key.SetValue("InstallLocation", install);
                key.SetValue("UninstallString", "\"" + Path.Combine(install, "unins000.exe") + "\"");
                key.SetValue("DisplayVersion", "1.0");
            }
            using (var key = Registry.CurrentUser.CreateSubKey(settingsKey))
            {
                key!.SetValue("InstallPath", install);
                key.SetValue("Theme", "Dark");
            }
            using (var key = Registry.CurrentUser.CreateSubKey(changedKey))
            {
                key!.SetValue("InstallPath", install);
                key.SetValue("Theme", "Dark");
            }

            var program = new InstalledProgram(product, publisher, "1.0", install, "",
                null, "\"" + Path.Combine(install, "unins000.exe") + "\"");
            var registryService = new LeftoverService(backup);
            var captured = registryService.CaptureAsync(program);
            Wait(captured);
            var record = captured.Result.SingleOrDefault(item =>
                item.Path.Equals(registrationKey, StringComparison.OrdinalIgnoreCase));
            Check(record != null, "Fixture uninstall registration is captured by exact display name and location");

            var settingsTargets = RegistryCleanupService.CaptureSettings(program);
            var settingsTarget = settingsTargets.FirstOrDefault(item =>
                item.Path.Equals(settingsKey, StringComparison.OrdinalIgnoreCase));
            var changedTarget = settingsTargets.FirstOrDefault(item =>
                item.Path.Equals(changedKey, StringComparison.OrdinalIgnoreCase));
            Check(settingsTarget != null && settingsTarget.Fingerprint.Length > 0 &&
                  changedTarget != null && RegistryCleanupService.MatchesSnapshot(settingsTarget) &&
                  RegistryCleanupService.MatchesSnapshot(changedTarget),
                "Captured settings keys carry a matching content fingerprint");

            var before = new UninstallSnapshot(program, new[] { record! }, Array.Empty<ShortcutLeftover>(),
                new[] { new OwnedDataFolder(owned, 19, 0, "Fixture product and publisher evidence") },
                new[] { main }, settingsTargets);
            var inventory = new[] { program };

            var live = service.ScanAsync(before, inventory, removalVerified: true, CancellationToken.None);
            Wait(live);
            Check(live.Result.Count == 0, "Review scan refuses while a captured executable is still present");

            File.Delete(main); // simulate the verified removal of the disposable app's main executable
            var unverified = service.ScanAsync(before, inventory, removalVerified: false, CancellationToken.None);
            Wait(unverified);
            Check(unverified.Result.Count == 0, "Review scan stays empty until removal is verified");

            var identified = before with { Program = program with { Identifier = "fixture:" + token } };
            var movedInventory = new[] { identified.Program with { Location = moved } };
            Check(Directory.Exists(moved) && !LeftoverService.EqualPath(moved, install), "Moved fixture location is separate from the original installation");
            var movedScan = service.ScanAsync(identified, movedInventory, removalVerified: true, CancellationToken.None);
            Wait(movedScan);
            Check(movedScan.Result.Count == 0, "A matching installation at a different live location blocks the review");

            var scan = service.ScanAsync(before, inventory, removalVerified: true, CancellationToken.None);
            Wait(scan);
            var candidates = scan.Result;
            var registryCandidates = candidates.Where(candidate => candidate.Category == "Registry").ToArray();
            Check(registryCandidates.Length == 1 &&
                  registryCandidates[0].Path.Contains(registrationKey, StringComparison.OrdinalIgnoreCase) &&
                  registryCandidates[0].DefaultSelected,
                "Exact uninstall registration is offered selected by default");
            Check(candidates.Count(candidate => candidate.Category == "Settings") == 2 &&
                  candidates.Any(candidate => candidate.Category == "Settings" &&
                      candidate.Path.EndsWith(settingsKey, StringComparison.OrdinalIgnoreCase) &&
                      !candidate.DefaultSelected && candidate.Classification == DeepLeftoverClass.NeedsReview && candidate.Selectable) &&
                  candidates.Any(candidate => candidate.Category == "Settings" &&
                      candidate.Path.EndsWith(changedKey, StringComparison.OrdinalIgnoreCase) &&
                      !candidate.DefaultSelected && candidate.Classification == DeepLeftoverClass.NeedsReview),
                "Both verified settings keys are offered once each as Needs review and are never selected automatically");
            var ownedCandidate = candidates.SingleOrDefault(candidate => candidate.Category == "Owned data");
            Check(ownedCandidate != null && LeftoverService.EqualPath(ownedCandidate.Path, owned) &&
                  !ownedCandidate.DefaultSelected && ownedCandidate.Classification == DeepLeftoverClass.NeedsReview &&
                  ownedCandidate.Selectable && ownedCandidate.Restorable,
                "Verified owned-data folder needs explicit review, is not selected automatically and is restorable via Quarantine");
            Check(candidates.Any(candidate => candidate.Category == "File" && candidate.Path == safeFile && candidate.DefaultSelected) &&
                  candidates.Any(candidate => candidate.Category == "File" && candidate.Path == safeNested && candidate.DefaultSelected) &&
                  candidates.Any(candidate => candidate.Category == "Folder" && LeftoverService.EqualPath(candidate.Path, safeDir) && candidate.DefaultSelected),
                "Remaining safe files and folders are offered selected by default");
            var personalCandidates = candidates.Where(candidate => candidate.Category == "Personal data").ToArray();
            Check(personalCandidates.Length == 2 && personalCandidates.All(candidate => !candidate.DefaultSelected &&
                      !candidate.Selectable && candidate.Classification == DeepLeftoverClass.Protected) &&
                  personalCandidates.Any(candidate => candidate.Path == personalSettings) &&
                  personalCandidates.Any(candidate => candidate.Path == personalProfile),
                "Personal settings and profile files inside the installation folder are listed as Protected and cannot be selected");

            using (var key = Registry.CurrentUser.OpenSubKey(changedKey, true))
                key!.SetValue("Theme", "Changed after scan");
            Check(!RegistryCleanupService.MatchesSnapshot(changedTarget!) &&
                  !RegistryCleanupService.MatchesSnapshot(changedTarget! with { Fingerprint = "" }),
                "Changed or missing fingerprint no longer matches the captured settings key");
            var changedCandidate = candidates.Single(candidate => candidate.Category == "Settings" &&
                candidate.Path.EndsWith(changedKey, StringComparison.OrdinalIgnoreCase));
            var changedApply = service.ApplyAsync(new[] { changedCandidate }, null, CancellationToken.None);
            Wait(changedApply);
            Check(changedApply.Result.Failed == 1 && changedApply.Result.Removed == 0 &&
                  changedApply.Result.RemainingPaths.Contains(changedCandidate.Path),
                "A settings key changed after review is retained and reported as failed");
            using (var key = Registry.CurrentUser.OpenSubKey(changedKey))
                Check(key != null && Equals(key.GetValue("Theme"), "Changed after scan"),
                    "The changed settings key keeps its new value");

            var selected = candidates
                .Where(candidate => candidate.Category is "Registry" or "Settings" or "Owned data" or "File" or "Folder")
                .Where(candidate => !candidate.Path.EndsWith(changedKey, StringComparison.OrdinalIgnoreCase))
                .ToArray();
            var apply = service.ApplyAsync(selected, null, CancellationToken.None);
            Wait(apply);
            var result = apply.Result;
            Check(!File.Exists(safeFile) && !File.Exists(safeNested) && !Directory.Exists(safeDir),
                "Selected remaining files and empty subfolders are removed from the verified installation folder");
            Check(File.Exists(personalSettings) && File.ReadAllText(personalSettings) == "personal fixture settings" &&
                  File.Exists(personalProfile) && File.ReadAllText(personalProfile) == "personal fixture profile",
                "Unselected personal settings and profile data are preserved exactly");
            Check(Directory.Exists(install) && result.SkippedPaths.Any(path => LeftoverService.EqualPath(path, install)),
                "The installation folder is retained while preserved personal data remains");
            Check(!Directory.Exists(owned) && result.RemovedPaths.Any(path => LeftoverService.EqualPath(path, owned)),
                "Selected verified owned-data folder is removed");
            Check(!LeftoverService.RegistrationExists(record!) && !RegistryCleanupService.Exists(settingsTarget!),
                "Selected uninstall registration and settings key are removed");
            string[] backups = Directory.Exists(backup) ? Directory.GetFiles(backup, "*.reg") : Array.Empty<string>();
            Check(backups.Length == 2 && backups.All(file => new FileInfo(file).Length > 0),
                "Registry backups are written for the uninstall registration and the removed settings key");
            Check(result.Failed == 0 && result.Messages.Any(message => message.StartsWith("Removed exact registration", StringComparison.Ordinal)) &&
                  result.Messages.Any(message => message.StartsWith("Removed Registry key", StringComparison.Ordinal)),
                "Reviewed removals report Registry removal results without failures");
            var quarantine = new QuarantineService(quarantineDir);
            var quarantinedEntries = quarantine.List();
            Check(result.Quarantined >= 3 && quarantinedEntries.Any(entry => entry.OriginalPath == safeFile) &&
                  quarantinedEntries.Any(entry => LeftoverService.EqualPath(entry.OriginalPath, owned)) &&
                  result.Messages.Any(message => message.StartsWith("Quarantined owned data folder:", StringComparison.Ordinal)),
                "Reviewed files and the owned-data folder are moved to restorable Quarantine instead of being permanently deleted");
            var safeEntry = quarantinedEntries.Single(entry => entry.OriginalPath == safeFile);
            Check(File.Exists(safeEntry.StoredPath), "Quarantined file payload exists in Polar Quarantine storage");
            var restore = quarantine.RestoreAsync(safeEntry.Id);
            Wait(restore);
            Check(restore.Result.Success && restore.Result.Restored && File.Exists(safeFile) &&
                  File.ReadAllText(safeFile) == "safe remaining fixture file" &&
                  !quarantine.List().Any(entry => entry.Id == safeEntry.Id),
                "A quarantined file is restored to its original path with identical content");
            var ownedEntry = quarantinedEntries.Single(entry => LeftoverService.EqualPath(entry.OriginalPath, owned));
            var restoreOwned = quarantine.RestoreAsync(ownedEntry.Id);
            Wait(restoreOwned);
            Check(restoreOwned.Result.Success && File.Exists(Path.Combine(owned, "owned.dat")),
                "A quarantined owned-data folder is restored intact");
            var registryEntry = quarantinedEntries.FirstOrDefault(entry => entry.Category == "Registry");
            Check(registryEntry == null, "Registry entries are never listed as file-restorable quarantine items");
        }
        finally
        {
            try { Registry.CurrentUser.DeleteSubKeyTree(registrationKey, false); } catch { }
            try { Registry.CurrentUser.DeleteSubKeyTree(settingsKey, false); } catch { }
            try { Registry.CurrentUser.DeleteSubKeyTree("Software\\" + publisher, false); } catch { }
            try { Registry.CurrentUser.DeleteSubKeyTree(changedKey, false); } catch { }
        }
    }

    private static void SharedCleanup156Checks()
    {
        string fixture = Path.Combine(root, "shared-verified");
        string token = Guid.NewGuid().ToString("N")[..6];
        string product = "Polar156Shared" + token;
        string publisher = "Polar156SharedVendor" + token;
        string install = Directory.CreateDirectory(Path.Combine(fixture, product)).FullName;
        string main = Path.Combine(install, product + ".exe");
        string personalSettings = Path.Combine(install, "settings.json");
        string logFile = Path.Combine(install, "cleanup.log");
        File.WriteAllText(main, "disposable fixture executable-shaped file");
        File.WriteAllText(personalSettings, "personal settings fixture");
        File.WriteAllText(logFile, "routine verified log fixture");
        string registrationKey = "Software\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\Polar156SharedFixture" + token;
        string backup = Path.Combine(fixture, "registry-backups");
        try
        {
            using (var key = Registry.CurrentUser.CreateSubKey(registrationKey))
            {
                key!.SetValue("DisplayName", product);
                key.SetValue("InstallLocation", install);
                key.SetValue("UninstallString", "\"" + Path.Combine(install, "unins000.exe") + "\"");
                key.SetValue("DisplayVersion", "1.0");
            }
            var program = new InstalledProgram(product, publisher, "1.0", install, "",
                null, "\"" + Path.Combine(install, "unins000.exe") + "\"");
            var registryService = new LeftoverService(backup);
            var captured = registryService.CaptureAsync(program);
            Wait(captured);
            var record = captured.Result.SingleOrDefault(item =>
                item.Path.Equals(registrationKey, StringComparison.OrdinalIgnoreCase));
            Check(record != null, "Shared cleanup fixture registration is captured");
            var before = new UninstallSnapshot(program, new[] { record! }, Array.Empty<ShortcutLeftover>(),
                Array.Empty<OwnedDataFolder>(), new[] { main });
            File.Delete(main); // main executable is gone; only preserved personal data and a routine log remain
            var scanner = new SharedLeftoverScanner(new LeftoverService(backup));
            var cleanup = scanner.CleanupAsync(before, new[] { program }, null, CancellationToken.None, removalVerified: true);
            Wait(cleanup);
            var result = cleanup.Result;
            Check(result.RegistryRemoved == 1 && result.RegistryFailed == 0 && !LeftoverService.RegistrationExists(record!),
                "Confirmed removal with preserved files cleans the exact uninstall registration and verifies it is gone");
            Check(File.Exists(personalSettings) && File.ReadAllText(personalSettings) == "personal settings fixture",
                "Automatic verified cleanup preserves personal settings.json");
            Check(!File.Exists(logFile), "Routine verified log file is still cleaned automatically");
            Check(Directory.Exists(install), "Installation folder remains while preserved personal files exist");
            string[] backups = Directory.Exists(backup) ? Directory.GetFiles(backup, "*.reg") : Array.Empty<string>();
            Check(backups.Length == 1 && new FileInfo(backups[0]).Length > 0,
                "Automatic registration cleanup writes a Registry backup before deletion");
        }
        finally
        {
            try { Registry.CurrentUser.DeleteSubKeyTree(registrationKey, false); } catch { }
        }
    }
}
