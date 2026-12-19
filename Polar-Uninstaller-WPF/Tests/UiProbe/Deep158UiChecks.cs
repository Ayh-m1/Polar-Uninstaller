using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PolarUninstallerWpf;
using PolarUninstallerWpf.Services;

internal static partial class Parts146Checks
{
    private static string Plain158(string text) =>
        text.Replace("\u2066", "").Replace("\u2067", "").Replace("\u2068", "").Replace("\u2069", "");

    internal static int RunDeep158Ui()
    {
        checks = 0; failures = 0;
        Setup("Deep158Ui");
        try
        {
            try { BatchReview158Checks(); }
            catch (Exception ex) { Check(false, "Batch review UI checks threw: " + ex); }
            try { LeftoverReviewProtected158Checks(); }
            catch (Exception ex) { Check(false, "Leftover review protected checks threw: " + ex); }
            try { QuarantineWindow158Checks(); }
            catch (Exception ex) { Check(false, "Quarantine window checks threw: " + ex); }
            try { LiveWindow158Checks(); }
            catch (Exception ex) { Check(false, "Live operation window checks threw: " + ex); }
            try { LiveTheme158Checks(); }
            catch (Exception ex) { Check(false, "Live operation theme checks threw: " + ex); }
            try { CaptureLive158Screenshots(); }
            catch (Exception ex) { Check(false, "Live operation rendering evidence threw: " + ex); }
        }
        catch (Exception ex) { Check(false, "Deep158 UI setup threw: " + ex); }
        return Finish("Deep158Ui");
    }

    private static void BatchReview158Checks()
    {
        var settingsItem = new DeepReviewItem("App A", "Settings", @"HKCU\Software\AppA", 0,
            "settings key; Registry backup required; needs explicit review", true, false, true);
        var ownedItem = new DeepReviewItem("App A", "Owned data", @"C:\Users\Fixture\AppData\Roaming\AppA", 128,
            "owned folder; moved intact to Quarantine only after approval", true, true, true);
        var protectedItem = new DeepReviewItem("App A", "Personal data", @"C:\Fixture\AppA\settings.json", 20,
            "personal; protected and never removed automatically", false, false, false);
        var appA = new DeepAssessmentItem("App A", true, "verified", "Complete", 2, 2, 1, false,
            new[] { "One inspection warning" }, new[] { settingsItem, ownedItem, protectedItem });
        var appB = new DeepAssessmentItem("App B", false, "No verified route", "Not supported", 0, 0, 0, false,
            Array.Empty<string>(), Array.Empty<DeepReviewItem>());

        var window = new BatchRemovalWindow(false, new[] { appA, appB }, true) { ShowInTaskbar = false };
        Check(window.Title == "Polar Batch Deep Removal" &&
              Equals(window.UninstallButton.Content, "Uninstall All Selected") &&
              Equals(window.CancelButton.Content, "Cancel"),
            "Batch confirmation uses the Polar Batch Deep Removal title and single Uninstall All Selected action");
        Check(window.SummaryText.Contains("Selected programs: 2", StringComparison.Ordinal) &&
              window.SummaryText.Contains("Deep scan complete: 1", StringComparison.Ordinal) &&
              window.SummaryText.Contains("skipped: 1", StringComparison.Ordinal) &&
              window.SummaryText.Contains("needs review: 2", StringComparison.Ordinal) &&
              window.SummaryText.Contains("protected: 1", StringComparison.Ordinal) &&
              window.SummaryText.Contains("warnings: 1", StringComparison.Ordinal),
            "Batch summary shows selected count, per-program scan status, protected, needs-review and warnings");
        Check(LogicalTree<CheckBox>(window).Count() == 0 &&
              window.ReviewItems.Count == 3 && window.ApprovedByProgram.Count == 0,
            "Batch confirmation is read-only with no leftover checkboxes and no per-item approval");
        var batchTexts = LogicalTree<TextBlock>(window).Select(text => text.Text).ToArray();
        Check(batchTexts.Any(text => text.Contains(@"C:\Fixture\AppA\settings.json", StringComparison.Ordinal) &&
                                     text.Contains("Protected", StringComparison.Ordinal) &&
                                     text.Contains("cannot be selected", StringComparison.Ordinal)) &&
              batchTexts.Any(text => text.Contains(@"HKCU\Software\AppA", StringComparison.Ordinal) &&
                                     text.Contains("preserved automatically", StringComparison.Ordinal) &&
                                     text.Contains("never deleted", StringComparison.Ordinal)) &&
              batchTexts.Any(text => text.Contains(@"AppData\Roaming\AppA", StringComparison.Ordinal) &&
                                     text.Contains("Uncertain / needs review", StringComparison.Ordinal)),
            "Batch confirmation lists uncertain and protected items as automatically preserved without selection");
        Check(batchTexts.Any(text => text.Contains("App B", StringComparison.Ordinal)) &&
              batchTexts.Any(text => text.Contains("Skipped: No verified route", StringComparison.Ordinal)),
            "Batch confirmation lists every selected program including unsupported ones with the reason");

        Exception? scriptError = null;
        window.Loaded += (_, _) =>
        {
            try { window.UninstallButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); }
            catch (Exception ex) { scriptError = ex; if (window.IsVisible) window.Close(); }
        };
        bool? dialogResult = window.ShowDialog();
        Check(scriptError == null && dialogResult == true && window.ApprovedByProgram.Count == 0,
            "Uninstall All Selected is the single batch confirmation; it approves no individual leftovers" + (scriptError == null ? "" : ": " + scriptError));

        var cancelWindow = new BatchRemovalWindow(false, new[] { appA }, true) { ShowInTaskbar = false };
        cancelWindow.Loaded += (_, _) =>
        {
            try { cancelWindow.CancelButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); }
            catch { if (cancelWindow.IsVisible) cancelWindow.Close(); }
        };
        bool? cancelResult = cancelWindow.ShowDialog();
        Check(cancelResult == false && cancelWindow.ApprovedByProgram.Count == 0,
            "Cancel at the batch confirmation approves and removes nothing");

        var arabicWindow = new BatchRemovalWindow(true, new[] { appA }, true);
        Check(arabicWindow.Title.Contains("الإزالة العميقة الجماعية", StringComparison.Ordinal) &&
              arabicWindow.Title.Contains("Polar", StringComparison.Ordinal) &&
              Equals(arabicWindow.UninstallButton.Content, "إلغاء تثبيت كل المحدد") &&
              arabicWindow.FlowDirection == FlowDirection.RightToLeft &&
              arabicWindow.SummaryText.Contains("البرامج المحددة", StringComparison.Ordinal) &&
              LogicalTree<CheckBox>(arabicWindow).Count() == 0 &&
              LogicalTree<TextBlock>(arabicWindow).Any(text => text.Text.Contains("يُحفظ تلقائيًا", StringComparison.Ordinal)),
            "Arabic batch confirmation is localized, right-to-left and read-only");
    }

    private static void LeftoverReviewProtected158Checks()
    {
        static Task<IReadOnlyList<string>> Noop() => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
        string personalPath = @"C:\Fixture\protected\settings.json";
        string settingsPath = @"HKCU\Software\FixtureSettings";
        string confirmedPath = @"C:\Fixture\routine.tmp";
        var personal = new LeftoverChoice("Personal data", personalPath, "20 B", "protected", Noop, false)
        { Selectable = false, State = "Protected — kept, cannot be selected" };
        var settings = new LeftoverChoice("Settings", settingsPath, "", "needs review", Noop, false)
        { State = "Needs review — not selected automatically" };
        var confirmed = new LeftoverChoice("File", confirmedPath, "12 B", "confirmed", Noop, true)
        { State = "Confirmed leftover — moved to Polar Quarantine (restorable)" };
        string summary = "Confirmed: 1 · needs review: 1 · protected kept: 1";
        var window = new LeftoverReviewWindow(false, new[] { personal, settings, confirmed }, deepCleanup: true, summary: summary);
        Check(LogicalTree<TextBlock>(window).Any(text => text.Text == summary),
            "Single-program leftover review shows the unified classification summary");
        Check(!BoxFor(window, personalPath).IsEnabled &&
              BoxFor(window, confirmedPath).IsEnabled && BoxFor(window, confirmedPath).IsChecked == true &&
              BoxFor(window, settingsPath).IsEnabled && BoxFor(window, settingsPath).IsChecked != true,
            "Protected items are disabled and Needs review items start unchecked while Confirmed items start checked");
        NamedButton(window, "Select All").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(BoxFor(window, personalPath).IsChecked != true &&
              BoxFor(window, settingsPath).IsChecked == true &&
              window.Selected.Count == 2 && window.Selected.Contains(confirmed) &&
              window.Selected.Contains(settings) && !window.Selected.Contains(personal),
            "Select All never selects Protected items and the returned selection excludes them");
        NamedButton(window, "Deselect All").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(window.Selected.Count == 0, "Deselect All clears the selectable items");

        var arabicPersonal = new LeftoverChoice("بيانات شخصية", @"C:\Fixture\ar\settings.json", "20 B", "محمي", Noop, false)
        { Selectable = false, State = "محمي — يُحفظ ولا يمكن تحديده" };
        var arabicWindow = new LeftoverReviewWindow(true, new[] { arabicPersonal }, deepCleanup: true);
        Check(arabicWindow.FlowDirection == FlowDirection.RightToLeft &&
              !BoxFor(arabicWindow, @"C:\Fixture\ar\settings.json").IsEnabled &&
              BoxFor(arabicWindow, @"C:\Fixture\ar\settings.json").IsChecked != true,
            "Arabic leftover review keeps Protected items disabled and unchecked");
    }

    private static void QuarantineWindow158Checks()
    {
        string qRoot = Path.Combine(root, "quarantine-ui");
        var quarantine = new QuarantineService(qRoot);
        string original = Path.Combine(root, "quarantine-ui-originals", "item.tmp");
        Directory.CreateDirectory(Path.GetDirectoryName(original)!);
        File.WriteAllText(original, "quarantine window fixture");
        var moveTask = quarantine.QuarantineFileAsync(original, "File", "Fixture App", "verified leftover", "op", default);
        Wait(moveTask);
        Check(moveTask.Result.Success, "Quarantine window fixture moved into storage");

        string indexPath = Path.Combine(qRoot, "index.json");
        var entries = JsonSerializer.Deserialize<List<QuarantineEntry>>(File.ReadAllText(indexPath))!;
        entries.Add(new QuarantineEntry("backup-only", @"HKCU\Software\Fixture", "", false, 0, "Registry",
            "Fixture App", "Registry backup only", DateTimeOffset.Now, Restorable: false));
        string missingOriginal = Path.Combine(root, "missing-original.tmp");
        entries.Add(new QuarantineEntry("missing-copy", missingOriginal,
            Path.Combine(qRoot, "payload", "missing", "missing-original.tmp"), false, 12, "File",
            "Fixture App", "recorded copy is missing", DateTimeOffset.Now, Restorable: true));
        File.WriteAllText(indexPath, JsonSerializer.Serialize(entries, new JsonSerializerOptions { WriteIndented = true }));

        var window = new QuarantineWindow(false, quarantine) { ShowInTaskbar = false };
        Check(window.Title == "Polar Quarantine", "Quarantine window uses its localized title");
        var restoreButtons = LogicalTree<Button>(window).Where(button => Equals(button.Content, "Restore")).ToArray();
        var texts = LogicalTree<TextBlock>(window).Select(text => text.Text).ToArray();
        Check(restoreButtons.Length == 1,
            "Restore is offered only for the entry that has a verified stored copy");
        Check(texts.Any(text => text.Contains(@"HKCU\Software\Fixture", StringComparison.Ordinal) &&
                                text.Contains("Backup only — not restorable from quarantine", StringComparison.Ordinal)) &&
              texts.Any(text => text.Contains("missing-original.tmp", StringComparison.Ordinal) &&
                                text.Contains("Quarantined copy is missing — not restorable", StringComparison.Ordinal)),
            "Non-restorable and missing-copy entries are clearly labelled and never show Restore");
        restoreButtons[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var watch = Stopwatch.StartNew();
        while (!File.Exists(original) && watch.Elapsed < TimeSpan.FromSeconds(10))
        {
            var frame = new DispatcherFrame();
            app.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
        }
        Check(File.Exists(original) && File.ReadAllText(original) == "quarantine window fixture" &&
              window.RestoredAny &&
              LogicalTree<Button>(window).Count(button => Equals(button.Content, "Restore")) == 0,
            "Clicking Restore puts the file back at its original path and refreshes the list");

        var arabicWindow = new QuarantineWindow(true, quarantine);
        Check(arabicWindow.Title.Contains("حجر", StringComparison.Ordinal) &&
              arabicWindow.Title.Contains("Polar", StringComparison.Ordinal) &&
              arabicWindow.FlowDirection == FlowDirection.RightToLeft,
            "Arabic Quarantine window is localized and right-to-left");
    }
}
