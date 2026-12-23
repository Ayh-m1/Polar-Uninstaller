using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using PolarUninstallerWpf;
using PolarUninstallerWpf.Services;
using IOPath = System.IO.Path;
using Path = System.Windows.Shapes.Path;

internal static partial class Parts146Checks
{
    private const string LiveAppA = "Sample App";
    private const string LiveArabicTitle = "عملية الإزالة — Sample App";
    private const string LiveArabicProgram = "تطبيق تجريبي";

    // ───────────────────────── shared live-window test helpers ─────────────────────────

    private static string LivePlain(string? text) =>
        string.IsNullOrEmpty(text) ? "" : Regex.Replace(text, @"[\u2066-\u2069\u200E\u200F\u202A-\u202E]", "");

    private static IEnumerable<T> LiveDescendants<T>(DependencyObject root) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var nested in LiveDescendants<T>(child)) yield return nested;
        }
    }

    private static T? LiveFind<T>(DependencyObject root, string automationId) where T : DependencyObject
    {
        if (root is T self && root is FrameworkElement element && AutomationProperties.GetAutomationId(element) == automationId)
            return self;
        foreach (var child in LiveDescendants<DependencyObject>(root))
        {
            if (child is FrameworkElement fe && AutomationProperties.GetAutomationId(fe) == automationId && child is T found)
                return found;
        }
        return null;
    }

    private static Rect LiveBounds(FrameworkElement element, Visual ancestor) =>
        element.TransformToAncestor(ancestor).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));

    private static Color? LiveBrushColor(Brush? brush) => (brush as SolidColorBrush)?.Color;

    private static void LiveClick(Button button)
    {
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump();
    }

    private static void LiveArrange(FrameworkElement frame)
    {
        frame.Measure(new Size(frame.Width, frame.Height));
        frame.Arrange(new Rect(0, 0, frame.Width, frame.Height));
        frame.UpdateLayout();
        Pump();
        frame.UpdateLayout();
    }

    private static void LiveRelayout(OperationLiveWindow live, FrameworkElement frame)
    {
        Invoke(live, "RefreshView");
        Pump();
        LiveArrange(frame);
    }

    private static Button? LiveDetailsToggle(FrameworkElement frame) =>
        LiveFind<Button>(frame, "OpDetailsToggle");

    private static bool LiveDetailsOpen(FrameworkElement frame) =>
        LiveDetailsToggle(frame)?.Content is TextBlock label && label.Text is "Hide details" or "إخفاء التفاصيل";

    private static string LiveChipText(FrameworkElement frame) =>
        string.Concat(LiveDescendants<TextBlock>(LiveFind<Border>(frame, "OpLiveChip")!).Select(block => block.Text));

    private static void LiveOpenDetails(OperationLiveWindow live, FrameworkElement frame)
    {
        if (LiveDetailsOpen(frame)) return;
        if (LiveDetailsToggle(frame) is not { } toggle) throw new InvalidOperationException("Details toggle missing");
        LiveClick(toggle);
        LiveArrange(frame);
    }

    /// <summary>Detaches the window's content into a headless fixed-size frame so the
    /// real visual tree (layout, wrapping, clipping, templates) can be measured without
    /// showing a native window. Must be called once per window.</summary>
    private static Border LiveMount(OperationLiveWindow live, double width, double height)
    {
        var content = (FrameworkElement)live.Content;
        live.Content = null;
        var frame = new Border
        {
            Width = width,
            Height = height,
            Background = live.Background,
            FlowDirection = live.FlowDirection,
            Child = content
        };
        TextElement.SetFontFamily(frame, live.FontFamily);
        TextElement.SetForeground(frame, live.Foreground);
        LiveArrange(frame);
        return frame;
    }

    private static RemovalStageExplanation LiveEx(string why, string verified, string notChecked, string? technical = null) =>
        new(new LocalizedStageText(why), new LocalizedStageText(verified), new LocalizedStageText(notChecked),
            technical == null ? null : new LocalizedStageText(technical));

    private static RemovalStageExplanation LiveExBi(
        string whyEn, string whyAr, string verifiedEn, string verifiedAr,
        string notEn, string notAr, string? techEn = null, string? techAr = null) =>
        new(new LocalizedStageText(whyEn, whyAr), new LocalizedStageText(verifiedEn, verifiedAr),
            new LocalizedStageText(notEn, notAr),
            techEn == null ? null : new LocalizedStageText(techEn, techAr ?? techEn));

    private static RemovalStageSnapshot LiveSnap(string operation, string program, RemovalStage stage,
        RemovalStageState state, string message, long examined = 0, long found = 0, long processed = 0,
        long errors = 0, long warnings = 0, long progressCurrent = 0, long progressTotal = 0,
        RemovalStageExplanation? explanation = null) =>
        new(operation, program, stage, state, message, examined, found, processed, errors, warnings,
            progressCurrent, progressTotal, explanation);

    private static void LiveReport(RemovalOperationReporter reporter, OperationLiveWindow live, RemovalStage stage,
        RemovalStageState state, string message, long examined = 0, long found = 0, long processed = 0,
        long errors = 0, long warnings = 0, long progressCurrent = -1, long progressTotal = 0,
        RemovalStageExplanation? explanation = null)
    {
        reporter.Report(stage, state, message, examined, found, processed, errors, warnings,
            progressCurrent, progressTotal, explanation);
        Pump();
    }

    private static CornerRadius LiveChromeRadius(Button button)
    {
        button.ApplyTemplate();
        var chrome = button.Template?.FindName("Chrome", button) as Border
            ?? LiveDescendants<Border>(button).FirstOrDefault(border => border.Name == "Chrome");
        return chrome?.CornerRadius ?? new CornerRadius(-1);
    }

    private static void LiveAssertRectangular(FrameworkElement frame, bool allowLiveDot, string context)
    {
        var allowed = new HashSet<double>
        {
            0, UiRadii.ProgressSegment, UiRadii.Badge, UiRadii.Chip, UiRadii.TabButton, UiRadii.Button,
            UiRadii.TabTrack, UiRadii.Row, UiRadii.IconTile, UiRadii.Code, UiRadii.Card, UiRadii.Hero
        };
        bool LiveInScrollBarChrome(DependencyObject element)
        {
            for (var parent = VisualTreeHelper.GetParent(element); parent != null; parent = VisualTreeHelper.GetParent(parent))
                if (parent is System.Windows.Controls.Primitives.ScrollBar) return true;
            return false;
        }

        var badBorders = LiveDescendants<Border>(frame).Where(border => !LiveInScrollBarChrome(border)).Where(border =>
        {
            var r = border.CornerRadius;
            bool uniform = Math.Abs(r.TopLeft - r.TopRight) < 0.01 && Math.Abs(r.TopLeft - r.BottomRight) < 0.01 &&
                           Math.Abs(r.TopLeft - r.BottomLeft) < 0.01;
            return !uniform || !allowed.Contains(Math.Round(r.TopLeft, 2));
        }).Select(border => $"{border.Name}:{border.CornerRadius.TopLeft}").Take(5).ToArray();
        Check(badBorders.Length == 0,
            $"{context}: every border uses a rectangular token radius from UiRadii ({string.Join(", ", badBorders)})");

        var ellipses = LiveDescendants<Ellipse>(frame).ToArray();
        if (!allowLiveDot)
            Check(ellipses.Length == 0, $"{context}: no oval or circular decorative shapes are drawn");
        else
            Check(ellipses.Length == 1 && ellipses[0].Width is >= 8 and <= 10 && ellipses[0].Height == ellipses[0].Width,
                $"{context}: the only circle is the small 9px live dot");
        Check(ellipses.All(ellipse => ellipse.Width is >= 8 and <= 10 && ellipse.Height == ellipse.Width),
            $"{context}: no pill/oval shapes exist anywhere (only the <=10px live dot may be circular)");

        var textBlocks = LiveDescendants<TextBlock>(frame).ToArray();
        Check(textBlocks.All(block => block.TextTrimming == TextTrimming.None),
            $"{context}: no text is truncated with an ellipsis");
        Check(LiveDescendants<Path>(frame).All(path => !path.IsHitTestVisible && !path.Focusable),
            $"{context}: icons never take hit-testing or keyboard focus");
        Check(textBlocks.All(block => block.FontFamily.Source.Length > 0),
            $"{context}: all text uses the interface Arabic/Latin fonts");
    }

    private static RemovalFinalSummary LiveSummary(BatchItemOutcome outcome, bool verified, int warnings = 0,
        int errors = 0, int quarantined = 3, int protectedSkipped = 2, int uncertain = 4,
        IReadOnlyList<string>? incompleteScans = null) =>
        new(outcome, verified, 9, 10, quarantined, protectedSkipped, uncertain, warnings, errors,
            incompleteScans ?? Array.Empty<string>(), verified ? "Program removed and verified." : "Removal was not verified.",
            verified ? "Program removed and verified." : "Removal was not verified.",
            verified ? "تمت إزالة البرنامج والتحقق من ذلك." : "لم يتم التحقق من الإزالة.");

    private static readonly LocalizedStageText LiveArabicNoErrors = new("No errors", "بلا أخطاء");
    private static readonly LocalizedStageText LiveArabicNoWarnings = new("No warnings", "بلا تحذيرات");

    // ───────────────────────── 1. Core view, running flow, evidence, finish ─────────────────────────

    private static void LiveWindow158Checks()
    {
        LiveCounterClamp158Checks();
        LiveInitialAndRunning158Checks();
        LiveCleanCompleted158Checks();
        LiveArabicCoverage158Checks();
        LiveFailed158Checks();
        LiveCancelledBatch158Checks();
        LiveCancelAndMotion158Checks();
        LiveAutoClose160Checks();
        LiveOwnerPlacementChecks();
        LiveRecheck161Checks();
        LiveMetadataAndArabic158Checks();
        LiveNarrow158Checks();
        LiveTenPrograms158Checks();
    }

    private static void LiveCounterClamp158Checks()
    {
        var clamped = OperationViewBuilder.ClampStageCounter(10, 5);
        Check(clamped == (5, 5) && OperationViewBuilder.ClampStageCounter(3, 5) == (3, 5) &&
              OperationViewBuilder.ClampStageCounter(-2, 4) == (0, 4) && OperationViewBuilder.ClampStageCounter(2, 0) == (0, 0),
            "stage counter clamps completed stages to the distinct total, so 10/5 can never render as more than 5/5");

        var allStages = new OperationProgramState("All done");
        foreach (RemovalStage stage in RemovalStages.Checklist)
            allStages.Snapshots[stage] = LiveSnap("op", "All done", stage, RemovalStageState.Completed, "done");
        allStages.Started = true;
        allStages.Outcome = BatchItemOutcome.Succeeded;
        var view = OperationViewBuilder.Build(allStages, 0, false);
        Check(view.Stages.Count == 4 && view.DoneStages == 4 && view.TotalStages == 4 &&
              view.DoneStages <= view.TotalStages && view.StageBarTitle == "4 of 4 stages completed" &&
              string.IsNullOrEmpty(view.StageBarNote),
            "completed/total are computed from the distinct four-item stage list; ten internal stages produce 4/4, never 10/4");
    }

    private static void LiveInitialAndRunning158Checks()
    {
        var live = new OperationLiveWindow(false, "Removal operation — " + LiveAppA, new[] { LiveAppA }, null,
            "Removal operation — " + LiveAppA, LiveArabicTitle, motionEnabled: true) { ShowInTaskbar = false };
        Check(live.Title == "Removal operation — " + LiveAppA && live.Width == 1000 && live.Height == 900 &&
              live.MinWidth is >= 400 and <= 560 && live.FlowDirection == FlowDirection.LeftToRight &&
              live.ProgramTabs.Count == 0 && live.CurrentView is { } initial && initial.Status == OperationProgramStatus.Queued &&
              live.MotionEnabled,
            "A single-program live window opens at 1000x900 with a >=500px minimum, LTR English chrome and no program selector");
        Check(RemovalStages.Checklist.All(stage =>
              RemovalSummaryStages.InternalStages(RemovalSummaryStages.StageFor(stage)).Count(item => item == stage) == 1) &&
              RemovalSummaryStages.All.SelectMany(RemovalSummaryStages.InternalStages)
                  .OrderBy(stage => stage).SequenceEqual(RemovalStages.Checklist.OrderBy(stage => stage)),
            "The four visible stages still map every one of the ten engine stages exactly once");

        var frame = LiveMount(live, 1000, 900);
        var initialView = live.CurrentView!;
        var hero = LiveFind<Border>(frame, "OpHero")!;
        Check(hero.Background == Brushes.Transparent && hero.Padding == new Thickness(0, 4, 0, 0) &&
              LiveFind<Border>(frame, "OpHeroStatus") is null &&
              LiveDescendants<LampRing>(frame).Count() == 1 &&
              LiveDetailsToggle(frame) is { Content: TextBlock toggleLabel } && toggleLabel.Text == "Show details" &&
              live.ProgramCardElement is not null && LiveFind<Border>(frame, "OpProgramCard") is null &&
              live.LedgerCards.Count == 0 && live.StageCards.Count == 0,
            "Initial hero is a quiet centered ring-and-result panel; details stay collapsed behind a Show details toggle");
        Check(live.HeroHeadlineText.FontSize == 28 && live.HeroHeadlineText.FontWeight == FontWeights.Bold &&
              live.HeroHeadlineText.Text == initialView.Headline && live.HeroHeadlineText.TextWrapping == TextWrapping.Wrap &&
              live.HeroHeadlineText.TextAlignment == TextAlignment.Center &&
              live.HeroSummaryText.FontSize == 15.5 && Math.Abs(live.HeroSummaryText.LineHeight - 15.5 * 1.7) < 0.05 &&
              live.HeroSummaryText.TextAlignment == TextAlignment.Center,
            "Hero headline is centered 28/700 and the summary is centered 15.5px wrapping text at 1.7 line-height");
        Check(LiveDescendants<TextBlock>(frame).Count(block => block.Text == initialView.Headline) == 1,
            "The result headline sentence appears exactly once, in the hero only");

        LiveClick(LiveDetailsToggle(frame)!);
        LiveArrange(frame);
        var openedToggle = LiveDetailsToggle(frame);
        Check(LiveDetailsOpen(frame) && openedToggle is { MinHeight: 44 } &&
              openedToggle.Content is TextBlock openedLabel && openedLabel.Text == "Hide details" &&
              LiveChromeRadius(openedToggle) == UiRadii.ButtonRadius &&
              LiveFind<Border>(frame, "OpProgramCard") is not null,
            "Show details opens the program card, ledger and timeline and flips its label to Hide details");

        var programCard = LiveFind<Border>(frame, "OpProgramCard")!;
        var programName = LiveFind<TextBlock>(frame, "OpProgramName")!;
        Check(programCard.CornerRadius == UiRadii.CardRadius && programName.Text == LiveAppA &&
              programName.FontSize == 17 && programName.FlowDirection == FlowDirection.LeftToRight &&
              LiveFind<Border>(frame, "OpProgramIcon") is { Width: 56, Height: 56 } iconTile &&
              iconTile.CornerRadius == UiRadii.IconTileRadius &&
              LiveFind<TextBlock>(frame, "OpProgramResult") is { } initialResultText &&
              initialResultText.Text == "Waiting to start",
            "Program card is a 16px-radius card with a 12px icon tile (package fallback when no icon is resolved), LTR name and result line");

        var stageCards = live.StageCards.ToArray();
        Check(stageCards.Length == 4 &&
              stageCards.Select(card => card.Stage).SequenceEqual(RemovalSummaryStages.All) &&
              stageCards.All(card => !card.Expanded && !card.HeaderButton.IsEnabled &&
                  card.HeaderButton.Focusable && card.HeaderButton.MinHeight == 44 &&
                  ((Border)card.Node).Width == 44 && ((Border)card.Node).Height == 44 &&
                  ((Border)card.Node).CornerRadius == UiRadii.IconTileRadius &&
                  ((Border)card.Card).CornerRadius == UiRadii.CardRadius),
            "Initial timeline shows four ordered collapsed stages whose pending headers are not expandable; each 44px node and 16px card is rectangular");
        Check(live.StageBarSegments.Count == 4 && live.StageBarSegments.All(segment =>
                  segment.Height == 8 && segment.CornerRadius == UiRadii.ProgressSegmentRadius &&
                  LiveBrushColor(segment.Background) is { } color && color == ReleaseNotesPalette.Mix(
                      live.Palette.SurfaceSubtle, live.Palette.TextMuted, 0.30)) &&
              live.StageBarTitleText!.Text == "0 of 4 stages completed" &&
              live.StageBarNoteText is { } initialNote && initialNote.Text == "4 stages waiting",
            "Stage bar draws four equal 8px segments with 4px rounded corners colored by real status, with an honest 0 of 4 title and a waiting note");

        Check(live.LedgerCards.Count == 2 && LiveFind<Border>(frame, "OpLedgerRemoved") is not null &&
              LiveFind<Border>(frame, "OpLedgerPreserved") is not null &&
              LiveFind<Border>(frame, "OpLedgerNotChecked") is null && live.CoverageSection is null &&
              live.LedgerCards.All(card => card.CornerRadius == UiRadii.CardRadius) &&
              LiveDescendants<Border>(live.LedgerCards[0]).Count(box => box.CornerRadius == UiRadii.RowRadius && box.Width != 40) == 2 &&
              LiveDescendants<Border>(live.LedgerCards[1]).Count(box => box.CornerRadius == UiRadii.RowRadius && box.Width != 40) == 3,
            "Ledger shows Removed and Preserved 16px cards with 12px stat boxes pinned at the bottom; no Not-checked card yet");
        var tlTitle = LiveFind<TextBlock>(frame, "OpTimelineTitle")?.Text ?? "<null>";
        double expandMin = live.ExpandAllButton?.MinHeight ?? -1;
        double expandRad = live.ExpandAllButton == null ? -1 : LiveChromeRadius(live.ExpandAllButton).TopLeft;
        Check(tlTitle == "What is the program doing now?" &&
              live.ExpandAllButton is { MinHeight: 44 } && expandRad == UiRadii.Button,
            $"Timeline asks what the program is doing now while running; Expand all is a 44px rectangular button (title={tlTitle}, min={expandMin}, radius={expandRad})");

        var cancelNow = live.CancelButton;
        double cancelMin = cancelNow?.MinHeight ?? -1;
        double cancelRad = cancelNow == null ? -1 : LiveChromeRadius(cancelNow).TopLeft;
        string reasonNow = LiveFind<TextBlock>(frame, "OpCancelReason")?.Text ?? "<null>";
        Check(cancelNow is { IsEnabled: false } && live.CloseButton is null &&
              cancelMin == 46 &&
              live.CancelNoteText == "Stopping is not available at this stage." &&
              reasonNow == live.CancelNoteText &&
              cancelRad == UiRadii.Button,
            $"Running footer shows a disabled rectangular Stop button and explains that stopping is not available without a cancellation hook (enabled={cancelNow?.IsEnabled}, min={cancelMin}, radius={cancelRad}, note='{live.CancelNoteText}', reason='{reasonNow}')");
        LiveAssertRectangular(frame, allowLiveDot: false, "initial pending");
        Check(LiveDescendants<TextBlock>(frame).All(block => block.TextWrapping == TextWrapping.Wrap ||
              block.FontFamily.Source.Contains("Cascadia") || block.Text.Trim().Length <= 2),
            "All prose wraps (never truncated); only short labels or monospace code keep a single line");

        // ── Start and run ──
        live.StartProgram(LiveAppA, 1, 1);
        Pump();
        LiveRelayout(live, frame);
        var reporter = new RemovalOperationReporter(LiveAppA);
        reporter.Updated += snapshot => live.Update(snapshot);

        Check(live.CurrentView!.Status == OperationProgramStatus.Running &&
              LiveFind<Border>(frame, "OpLiveChip") is { } liveChip && live.LiveDots.Count == 0 &&
              AutomationProperties.GetLiveSetting(liveChip) == AutomationLiveSetting.Polite &&
              LiveDescendants<Path>(liveChip).Any() &&
              LiveChipText(frame).StartsWith("Now:", StringComparison.Ordinal),
            "Starting a program shows a polite live chip with an icon and a truthful waiting message (no circular dot)");

        LiveReport(reporter, live, RemovalStage.Analyzing, RemovalStageState.Running, "Checking removal capabilities");
        LiveRelayout(live, frame);
        Check(live.CurrentView!.Stages[0].IsRunning && live.CurrentView.CurrentStep is { Length: > 0 } step &&
              LivePlain(LiveChipText(frame)).Contains(step, StringComparison.Ordinal) &&
              live.StageCards[0].Expanded && live.StageCards.Skip(1).All(card => !card.HeaderButton.IsEnabled) &&
              LiveFind<StackPanel>(frame, "OpStageBody_AnalyzeProgram") is not null,
            "The active stage auto-expands with its purpose, sub-checks and numbers; pending stages stay locked and cannot be expanded");
        var runningSegments = live.StageBarSegments.ToArray();
        Check(LiveBrushColor(runningSegments[0].Background) == live.Palette.Info &&
              runningSegments.Skip(1).All(segment => LiveBrushColor(segment.Background) ==
                  ReleaseNotesPalette.Mix(live.Palette.SurfaceSubtle, live.Palette.TextMuted, 0.30)),
            "Only the running stage segment lights up in the info tone; pending segments stay neutral");
        Check(LiveDescendants<Path>(frame).Any(path => path.RenderTransform is RotateTransform rotate &&
                  rotate.HasAnimatedProperties) == live.MotionEnabled,
            "The spinner glyph rotates only while motion is enabled");
        var analyzeHeaderButton = live.StageCards[0].HeaderButton;
        Check(AutomationProperties.GetItemStatus(analyzeHeaderButton) == "Expanded" &&
              analyzeHeaderButton.Template.Triggers.OfType<Trigger>().Any(trigger =>
                  trigger.Property == UIElement.IsKeyboardFocusedProperty && trigger.Value is true) &&
              analyzeHeaderButton.FocusVisualStyle is null,
            "Stage disclosure exposes aria-expanded state and a real identical-accent focus ring on keyboard focus");

        // Manual disclosure: collapse then expand by clicking the header.
        LiveClick(analyzeHeaderButton);
        LiveRelayout(live, frame);
        Check(!live.StageCards[0].Expanded && LiveFind<StackPanel>(frame, "OpStageBody_AnalyzeProgram") is null &&
              AutomationProperties.GetItemStatus(live.StageCards[0].HeaderButton) == "Collapsed",
            "Clicking a stage header collapses its body and updates the expanded state");
        LiveClick(live.StageCards[0].HeaderButton);
        LiveRelayout(live, frame);
        Check(live.StageCards[0].Expanded, "Clicking the stage header again expands it");
        LiveClick(live.StageCards[0].HeaderButton);
        LiveRelayout(live, frame);
        Check(!live.StageCards[0].Expanded,
            "A stage the user explicitly collapsed stays collapsed when more engine events arrive");

        // No automatic scrolling when engine updates arrive.
        var scrolling = live.ContentScroll;
        LiveArrange(frame);
        Check(scrolling.ScrollableHeight > 80, "Running window content is scrollable in the 900px viewport");
        scrolling.ScrollToVerticalOffset(200);
        LiveArrange(frame);
        double offsetBefore = scrolling.VerticalOffset;
        Check(offsetBefore > 50, "Test scrolled the report to a non-zero offset");
        LiveReport(reporter, live, RemovalStage.Analyzing, RemovalStageState.Completed, "Removal plan prepared",
            examined: 2, found: 3, processed: 2);
        LiveRelayout(live, frame);
        Check(Math.Abs(scrolling.VerticalOffset - offsetBefore) < 2,
            "An engine update that rebuilds the report preserves the user's scroll offset (never auto-scrolls)");
        var afterAnalyze = live.StageCards.ToArray();
        Check(afterAnalyze[0].Expanded == false && afterAnalyze[0].View.Status == OperationCheckStatus.Done &&
              live.StageBarSegments[0].Background is SolidColorBrush { Color: var doneColor } &&
              doneColor == live.Palette.Success,
            "A cleanly completed stage stays collapsed when the user had collapsed it, and its segment turns success-toned");
        Check(afterAnalyze[0].HeaderButton.IsEnabled, "A completed stage remains expandable for evidence review");

        // Remove program: official uninstaller skipped, direct removal runs.
        LiveReport(reporter, live, RemovalStage.OfficialUninstaller, RemovalStageState.Skipped,
            "Direct removal route; the official uninstaller is not used");
        LiveReport(reporter, live, RemovalStage.DirectRemoval, RemovalStageState.Running,
            "Backing up and removing the broken uninstall registration", progressCurrent: 1, progressTotal: 4);
        LiveRelayout(live, frame);
        Check(live.CurrentView!.Stages[1].IsRunning && live.StageCards[1].Expanded &&
              live.StageCards[2].View.IsRunning == false && !live.StageCards[3].Expanded &&
              live.StageBarSegments[1].Background is SolidColorBrush { Color: var removeColor } && removeColor == live.Palette.Info,
            "The removal stage auto-expands while running; sibling pending stages remain locked");
        LiveReport(reporter, live, RemovalStage.DirectRemoval, RemovalStageState.Completed, "Files removed",
            examined: 3, found: 3, processed: 3, progressCurrent: 4, progressTotal: 4);
        LiveReport(reporter, live, RemovalStage.ProgramFiles, RemovalStageState.Running,
            "Scanning the verified installation folder", examined: 12, found: 5, processed: 3, warnings: 1,
            progressCurrent: 3, progressTotal: 5);
        LiveRelayout(live, frame);
        Check(live.CurrentView.Stages[1].Status == OperationCheckStatus.Done && !live.StageCards[1].Expanded &&
              live.CurrentView.Stages[2].IsRunning && live.StageCards[2].Expanded,
            "Cleanup auto-expands when it becomes active after a cleanly completed removal stage");

        var scanBody = LiveFind<StackPanel>(frame, "OpStageBody_ScanAndCleanLeftovers")!;
        var numbersBlock = LiveFind<TextBlock>(frame, "OpStageNumbers_ScanAndCleanLeftovers")!;
        Check(numbersBlock.Text.Contains("examined 12", StringComparison.Ordinal) &&
              numbersBlock.Text.Contains("found 5", StringComparison.Ordinal) &&
              numbersBlock.Text.Contains("warnings 1", StringComparison.Ordinal) &&
              !numbersBlock.Text.Contains("errors", StringComparison.Ordinal) &&
              LiveDescendants<TextBlock>(scanBody).Any(block => block.Text.Contains("What this stage does:", StringComparison.Ordinal)),
            "Stage body shows its purpose, an aggregate numbers line without zero errors, and sub-checks");

        // Partial leftovers with concatenated labeled evidence and long paths.
        string sharedPath = @"C:\Program Files\Common Files\Shared\very-long-company-folder-name\another-really-long-subfolder\deep\nested\library-name-with-many-parts-x64.dll";
        string sampleExe = @"C:\Program Files\Sample App\app.exe";
        const string reason = "Two leftover items need manual review because they may belong to another application.";
        const string verified = "The installation folder C:\\Program Files\\Sample App was scanned and 3 confirmed cache files were moved to Quarantine.";
        string notChecked = "Shared libraries in C:\\Program Files\\Common Files\\Shared and the registered service were not removed.";
        string details = "Details: " + sharedPath + " HKCU\\Software\\SampleApp\\Settings %APPDATA%\\SampleApp\\profile.dat";
        var partialExplanation = LiveEx(reason, verified, notChecked, details);
        LiveReport(reporter, live, RemovalStage.ProgramFiles, RemovalStageState.Partial,
            "4 of 6 leftover files were quarantined; 2 were preserved for review",
            examined: 6, found: 6, processed: 3, warnings: 1, explanation: partialExplanation);
        LiveReport(reporter, live, RemovalStage.AppDataProgramData, RemovalStageState.Completed, "AppData checked",
            examined: 2, found: 2, processed: 2);
        LiveReport(reporter, live, RemovalStage.Registry, RemovalStageState.Completed, "Registry entries checked",
            examined: 1, found: 1, processed: 1);
        LiveReport(reporter, live, RemovalStage.ServicesAndTasks, RemovalStageState.Unsupported,
            "Service and scheduled-task leftover scanning is not supported in this build.");
        LiveReport(reporter, live, RemovalStage.QuarantineOrDelete, RemovalStageState.Completed, "Quarantine completed",
            examined: 1, found: 1, processed: 1);
        LiveRelayout(live, frame);
        var scanView = live.CurrentView.Stages.Single(stage => stage.Stage == RemovalSummaryStage.ScanAndCleanLeftovers);
        Check(scanView.Status == OperationCheckStatus.Partial && scanView.StatusLabel == "Partially completed" &&
              scanView.Notes.Any(note => note.Text.Contains("Services & scheduled tasks", StringComparison.Ordinal)),
            "Cleanup becomes Partially completed when a non-permanent check only partially succeeds, keeping the unsupported-services note");

        var checkProgramFiles = live.CheckRows.Single(row => row.Stage == RemovalStage.ProgramFiles);
        Check(live.StageCards[2].Expanded && checkProgramFiles.Expanded == false &&
              checkProgramFiles.HeaderButton.IsEnabled &&
              AutomationProperties.GetItemStatus(checkProgramFiles.HeaderButton) == "Collapsed",
            "Sub-checks start collapsed and are disclosed by their own rectangular aria-expanded buttons");
        LiveClick(checkProgramFiles.HeaderButton);
        LiveRelayout(live, frame);
        var checkRow = live.CheckRows.Single(row => row.Stage == RemovalStage.ProgramFiles);
        Check(checkRow.Expanded && AutomationProperties.GetItemStatus(checkRow.HeaderButton) == "Expanded",
            "Opening a sub-check expands its evidence panel");
        var evidence = LiveFind<Border>(frame, "OpEvidence_ScanAndCleanLeftovers_ProgramFiles")!;
        Check(evidence.CornerRadius == UiRadii.RowRadius &&
              LiveDescendants<TextBlock>(evidence).Any(block => block.Text == reason) &&
              LiveDescendants<TextBlock>(evidence).Any(block => block.Text == notChecked) &&
              LiveDescendants<TextBlock>(evidence).Any(block => block.Text.Contains("Details", StringComparison.Ordinal)),
            "Expanded evidence splits concatenated labeled engine text into Reason, Verified, Not checked and Details");
        var codeTexts = LiveDescendants<TextBlock>(evidence).Where(block => block.FontFamily.Source.Contains("Cascadia")).ToArray();
        Check(codeTexts.Any(block => block.Text == sharedPath && block.FlowDirection == FlowDirection.LeftToRight) &&
              codeTexts.Any(block => block.Text == @"HKCU\Software\SampleApp\Settings" && block.FlowDirection == FlowDirection.LeftToRight) &&
              codeTexts.Any(block => block.Text == @"%APPDATA%\SampleApp\profile.dat" && block.FlowDirection == FlowDirection.LeftToRight) &&
              LiveDescendants<TextBlock>(evidence).Any(block => block.Text == verified) &&
              LiveDescendants<TextBlock>(evidence).Any(label => label.Text == "What we verified"),
            "Paths, registry keys and environment paths are extracted into LTR monospace code chips; the verified text and its label stay in the evidence grid");
        var twoColumnLabel = LiveDescendants<TextBlock>(evidence).First(block => block.Text == "Why");
        var reasonBlock = LiveDescendants<TextBlock>(evidence).First(block => block.Text == reason);
        Check(LiveBounds(reasonBlock, evidence).Left > LiveBounds(twoColumnLabel, evidence).Right - 1,
            "At the default width evidence renders as a two-column grid (130px label column + text column)");
        Check(LiveDescendants<TextBlock>(evidence).First(block => block.FontFamily.Source.Contains("Cascadia") &&
                  block.Text.Contains("Scanning program files and folders", StringComparison.Ordinal) &&
                  block.Text.Contains("4 of 6 leftover files", StringComparison.Ordinal)).FlowDirection == FlowDirection.LeftToRight,
            "The original raw engine log is shown in LTR monospace");

        LiveClick(live.CheckRows.Single(row => row.Stage == RemovalStage.ProgramFiles).HeaderButton);
        LiveRelayout(live, frame);
        Check(!live.CheckRows.Single(row => row.Stage == RemovalStage.ProgramFiles).Expanded, "Sub-check collapses again on second click");

        // Finish with notes.
        var reporterCompleted = reporter;
        live.FinishProgram(LiveAppA, BatchItemOutcome.Succeeded, null,
            LiveSummary(BatchItemOutcome.Succeeded, verified: true, warnings: 2, errors: 0, quarantined: 3,
                protectedSkipped: 2, uncertain: 4,
                incompleteScans: new[] { "Shared libraries in Common Files were not checked." }));
        live.FinishBatch("Completed with notes.", "اكتملت مع ملاحظات.");
        Pump();
        LiveRelayout(live, frame);

        var view = live.CurrentView!;
        Check(live.IsFinished && view.Status == OperationProgramStatus.CompletedWithNotes &&
              view.Tone == OperationTone.Warning && view.StatusLabel == "Completed with notes" &&
              view.Ledger.Removed && view.Ledger.RemovedTone == OperationTone.Success &&
              view.DoneStages == 3 && view.TotalStages == 4 && LivePlain(view.Ledger.RemovedStat1Value) == "3/4" &&
              view.Ledger.NotExecutedCount == 2 && view.Ledger.ShowNotCheckedCard && view.Ledger.ShowCoverage,
            $"Completed-with-notes run is warning-toned, shows 3/4 completed stages and keeps the Not-checked card for genuinely incomplete required checks while unsupported checks stay in coverage (status={view.Status}, tone={view.Tone}, done={view.DoneStages}/{view.TotalStages}, stat={view.Ledger.RemovedStat1Value}, notExec={view.Ledger.NotExecutedCount}, card={view.Ledger.ShowNotCheckedCard}, coverage={view.Ledger.ShowCoverage}, removed={view.Ledger.Removed})");
        Check(LiveDescendants<TextBlock>(frame).Count(block => block.Text == view.Headline) == 1 &&
              LiveFind<TextBlock>(frame, "OpTimelineTitle")!.Text == "What did the program do?" &&
              LiveFind<TextBlock>(frame, "OpStageBarTitle")!.Text == "3 of 4 stages completed" &&
              LiveFind<TextBlock>(frame, "OpStageBarNote")!.Text.Contains("1 stage partial", StringComparison.Ordinal),
            "Finished timeline uses the past-tense heading, the headline appears once and the stage bar adds an honest note");

        var chipTexts = view.Chips.Select(chip => chip.Text).ToArray();
        Check(chipTexts.Contains("No errors") && chipTexts.Contains("2 warnings") &&
              chipTexts.Contains("2 required checks did not finish") &&
              view.Chips.Any(chip => chip.Text == "No errors" && chip.Tone == OperationTone.Success && chip.Icon == "check") &&
              view.Chips.Any(chip => chip.Text == "2 warnings" && chip.Tone == OperationTone.Warning && chip.Icon == "alert") &&
              view.Chips.Any(chip => chip.Text == "2 required checks did not finish" && chip.Tone == OperationTone.Warning && chip.Icon == "alert"),
            "Hero chips report No errors, the real warning count and only the genuinely incomplete required checks, each with an icon and tone");
        var chipBorders = live.HeroChipElements.ToArray();
        Check(chipBorders.Length == 3 && chipBorders.All(chip => chip.CornerRadius == UiRadii.ChipRadius &&
                  LiveDescendants<Path>(chip).Any() && LiveDescendants<TextBlock>(chip).Any()) &&
              chipBorders.All(chip => LiveDescendants<TextBlock>(chip).All(block => block.TextWrapping == TextWrapping.Wrap)),
            "Every hero chip is a rectangular 8px label with an icon and text (never color-only)");

        Check(live.LedgerCards.Count == 3 && LiveFind<Border>(frame, "OpLedgerNotChecked") is not null &&
              live.CoverageSection is not null &&
              view.Ledger.NotCheckedItems.Any(item => item.Contains("Shared libraries in Common Files", StringComparison.Ordinal)) &&
              view.Ledger.NotCheckedItems.All(item => !item.Contains("Services & scheduled tasks", StringComparison.Ordinal)) &&
              view.Ledger.CoverageItems.Any(item => item.Contains("Services & scheduled tasks", StringComparison.Ordinal)) &&
              view.Ledger.CoverageTargets.Contains(RemovalStage.ServicesAndTasks) &&
              LiveDescendants<TextBlock>(live.LedgerCards[0]).Any(block => LivePlain(block.Text) == "3/4") &&
              LiveDescendants<TextBlock>(live.LedgerCards[1]).Any(block => block.Text == "In quarantine") &&
              LiveDescendants<TextBlock>(live.LedgerCards[1]).Any(block => block.Text == "Protected & kept") &&
              LiveDescendants<TextBlock>(live.LedgerCards[1]).Any(block => block.Text == "Uncertain, preserved") &&
              LiveDescendants<TextBlock>(live.LedgerCards[2]).Any(block => LivePlain(block.Text) == "2"),
            $"Ledger shows three cards; the Not-checked card lists only genuinely incomplete required checks while the unsupported check lives quietly in Coverage; stat boxes show real counts (cards={live.LedgerCards.Count}, coverage={(live.CoverageSection != null)}, items={string.Join(" | ", view.Ledger.NotCheckedItems)}, coverageItems={string.Join(" | ", view.Ledger.CoverageItems)})");
        var notCheckedCard = live.LedgerCards[2];
        Check(LiveDescendants<TextBlock>(notCheckedCard).Any(block => block.Text.Contains("Shared libraries in Common Files", StringComparison.Ordinal)) &&
              LiveDescendants<TextBlock>(notCheckedCard).All(block => !block.Text.Contains("Services & scheduled tasks", StringComparison.Ordinal)) &&
              LiveDescendants<TextBlock>(live.CoverageSection!).Any(block => block.Text.Contains("Services & scheduled tasks", StringComparison.Ordinal)),
            "The Not-checked card contains only incomplete required checks; the coverage section lists the unsupported services check");

        var finishedCards = live.StageCards.ToArray();
        Check(finishedCards.Single(card => card.Stage == RemovalSummaryStage.ScanAndCleanLeftovers).Expanded &&
              finishedCards.Where(card => card.Stage != RemovalSummaryStage.ScanAndCleanLeftovers).All(card => !card.Expanded),
            "After finishing, only the first Partial stage is expanded by default; every other stage is collapsed");
        var scanNode = (Border)finishedCards.Single(card => card.Stage == RemovalSummaryStage.ScanAndCleanLeftovers).Node;
        Check(LiveBrushColor(scanNode.BorderBrush) == live.Palette.ToneBorder(OperationTone.Warning),
            "Partial stage node uses warning tone border while its icon and label carry the status");

        // Expand all / collapse all.
        var expandAll = live.ExpandAllButton!;
        Check(LivePlain(expandAll.Content is TextBlock expandText ? expandText.Text : expandAll.Content?.ToString()) == "Expand all",
            "Expand-all button reads Expand all when any stage is still collapsed");
        LiveClick(expandAll);
        LiveRelayout(live, frame);
        Check(live.StageCards.All(card => card.Expanded) &&
              LivePlain(live.ExpandAllButton!.Content is TextBlock allText ? allText.Text : "") == "Collapse all" &&
              live.StageCards.All(card => card.Checks.Count > 0),
            "Expand all opens every expandable stage and exposes all sub-check rows");
        LiveClick(live.ExpandAllButton!);
        LiveRelayout(live, frame);
        Check(live.StageCards.All(card => !card.Expanded) &&
              LivePlain(live.ExpandAllButton!.Content is TextBlock allText2 ? allText2.Text : "") == "Expand all",
            "Collapse all closes every stage and resets the label");
        LiveClick(live.ExpandAllButton!);
        LiveRelayout(live, frame);

        Check(live.CloseButton is { IsEnabled: true, MinHeight: 46 } close &&
              LiveBrushColor(close.Background) == live.Palette.HighlightFill &&
              LiveChromeRadius(close) == UiRadii.ButtonRadius &&
              live.CopyReportButton is { IsEnabled: true, MinHeight: 46 } copy &&
              LiveChromeRadius(copy) == UiRadii.ButtonRadius &&
              live.CancelButton is null &&
              LiveFind<TextBlock>(frame, "OpFooterNote")!.Text == "Protected or unconfirmed data is never deleted automatically.",
            "Finished footer shows a 46px highlight-filled Close button, a secondary Copy report button and the protected-data note");
        string report = live.ReportText;
        Check(report.Contains("Completed with notes", StringComparison.Ordinal) &&
              report.Contains("Sample App", StringComparison.Ordinal) &&
              report.Contains("Original log", StringComparison.Ordinal) &&
              report.Contains("HKCU\\Software\\SampleApp\\Settings", StringComparison.Ordinal) &&
              report.Contains("Shared libraries in Common Files were not checked.", StringComparison.Ordinal),
            $"Copy report text contains the overall status, per-stage evidence with original logs, code paths and the ledger, ready for the clipboard (length={report.Length}, hasLog={report.Contains("Original log", StringComparison.Ordinal)}, hasKey={report.Contains("HKCU\\Software\\SampleApp\\Settings", StringComparison.Ordinal)}, hasNotChecked={report.Contains("Shared libraries in Common Files were not checked.", StringComparison.Ordinal)})");
        try { LiveClick(live.CopyReportButton!); } catch (Exception ex) { Check(false, "Copy report click threw: " + ex.Message); }

        // Finished windows ignore further engine events and StartProgram. A
        // repeated FinishBatch may still refresh the batch summary only.
        string frozenReport = live.ReportText;
        live.Update(LiveSnap("late", LiveAppA, RemovalStage.Verification, RemovalStageState.Running, "late event"));
        live.StartProgram(LiveAppA, 1, 1);
        Pump();
        Check(!live.ReportText.Contains("late event", StringComparison.Ordinal) &&
              live.CurrentView!.Status == OperationProgramStatus.CompletedWithNotes,
            "After FinishProgram/FinishBatch the window ignores late engine updates and StartProgram");
        live.FinishBatch("Different summary.", "ملخص مختلف.");
        Pump();
        Check(live.CurrentView!.Status == OperationProgramStatus.CompletedWithNotes &&
              live.CurrentView.Name == LiveAppA,
            "A repeated FinishBatch updates only the batch summary; per-program results stay frozen");
        _ = frozenReport;
        LiveAssertRectangular(frame, allowLiveDot: false, "completed with notes");
        frame.Child = null;
    }

    private static void LiveArabicCoverage158Checks()
    {
        foreach (bool arabic in new[] { false, true })
        {
            var state = new OperationProgramState("Sample App");
            void Snap(RemovalStage stage, RemovalStageState status, string message) =>
                state.Snapshots[stage] = LiveSnap("op-coverage", "Sample App", stage, status, message);
            Snap(RemovalStage.Analyzing, RemovalStageState.Completed, "Removal plan prepared");
            Snap(RemovalStage.OfficialUninstaller, RemovalStageState.Skipped, "Direct removal route; the official uninstaller is not used");
            Snap(RemovalStage.DirectRemoval, RemovalStageState.Completed, "Files removed");
            Snap(RemovalStage.ProgramFiles, RemovalStageState.Completed, "Program files removed");
            Snap(RemovalStage.AppDataProgramData, RemovalStageState.Completed, "AppData checked");
            Snap(RemovalStage.Registry, RemovalStageState.Completed, "Registry entries removed");
            Snap(RemovalStage.ServicesAndTasks, RemovalStageState.Unsupported,
                "Service and scheduled-task leftover scanning is not supported in this build.");
            Snap(RemovalStage.QuarantineOrDelete, RemovalStageState.Completed, "Quarantine completed");
            Snap(RemovalStage.Verification, RemovalStageState.Completed, "Removal verified");
            state.Started = true;
            state.Outcome = BatchItemOutcome.Succeeded;
            state.Result = LiveSummary(BatchItemOutcome.Succeeded, true);
            var view = OperationViewBuilder.Build(state, 0, arabic);
            if (arabic)
                Check(view.Status == OperationProgramStatus.Completed && view.Tone == OperationTone.Success &&
                      view.StatusLabel == OperationStatusInfo.ProgramStatusLabel(OperationProgramStatus.Completed, true) &&
                      view.Headline == "تمت الإزالة بنجاح" &&
                      view.Chips.Select(chip => chip.Text).SequenceEqual(new[] { "بلا أخطاء", "بلا تحذيرات" }) &&
                      view.Ledger.ShowCoverage && !view.Ledger.ShowNotCheckedCard && view.Ledger.NotExecutedCount == 0 &&
                      view.Ledger.CoverageLabel == "التغطية" &&
                      view.Ledger.CoverageHeading == "لا تنطبق على هذه الإزالة" &&
                      OperationViewBuilder.ContainsArabic(view.Ledger.CoverageBody) &&
                      view.Ledger.CoverageItems.Any(item => item.Contains("الخدمات والمهام المجدولة", StringComparison.Ordinal) &&
                          item.Contains("هذا الإصدار لا يملك فاحصًا لها", StringComparison.Ordinal)) &&
                      view.Ledger.CoverageTargets.Contains(RemovalStage.ServicesAndTasks) &&
                      view.Stages.Single(stage => stage.Stage == RemovalSummaryStage.ScanAndCleanLeftovers).Status == OperationCheckStatus.Done,
                    "Arabic clean verified removal shows the green success headline تمت الإزالة بنجاح and quiet Arabic Coverage labels without warning chips");
            else
                Check(view.Status == OperationProgramStatus.Completed && view.Tone == OperationTone.Success &&
                      view.Headline == "Removed successfully" &&
                      view.Chips.Select(chip => chip.Text).SequenceEqual(new[] { "No errors", "No warnings" }) &&
                      view.Ledger.ShowCoverage && !view.Ledger.ShowNotCheckedCard &&
                      view.Ledger.CoverageLabel == "Coverage" &&
                      view.Ledger.CoverageHeading == "Not applicable to this removal" &&
                      view.Ledger.CoverageItems.Any(item => item.Contains("Services & scheduled tasks", StringComparison.Ordinal)) &&
                      view.Ledger.CoverageItems.Any(item => item.Contains("official uninstaller", StringComparison.OrdinalIgnoreCase)) &&
                      view.Ledger.CoverageTargets.Contains(RemovalStage.ServicesAndTasks) &&
                      view.Ledger.CoverageTargets.Contains(RemovalStage.OfficialUninstaller),
                    "English clean verified removal shows the green success headline Removed successfully and quiet English Coverage labels without warning chips");
        }
    }

    // ───────────────────────── 2. Clean completed + permanent limitation notice ─────────────────────────

    private static void LiveCleanCompleted158Checks()
    {
        var live = new OperationLiveWindow(false, "Removal operation — " + LiveAppA, new[] { LiveAppA }, null,
            "Removal operation — " + LiveAppA, LiveArabicTitle, motionEnabled: false) { ShowInTaskbar = false };
        var frame = LiveMount(live, 1000, 900);
        live.StartProgram(LiveAppA, 1, 1);
        Pump();
        var reporter = new RemovalOperationReporter(LiveAppA);
        reporter.Updated += snapshot => live.Update(snapshot);
        LiveReport(reporter, live, RemovalStage.Analyzing, RemovalStageState.Completed, "Removal plan prepared",
            examined: 2, found: 3, processed: 2);
        LiveReport(reporter, live, RemovalStage.OfficialUninstaller, RemovalStageState.Skipped,
            "Direct removal route; the official uninstaller is not used");
        LiveReport(reporter, live, RemovalStage.DirectRemoval, RemovalStageState.Completed, "Files removed",
            examined: 3, found: 3, processed: 3);
        LiveReport(reporter, live, RemovalStage.ProgramFiles, RemovalStageState.Completed, "Program files removed",
            examined: 8, found: 8, processed: 8);
        LiveReport(reporter, live, RemovalStage.AppDataProgramData, RemovalStageState.Completed, "AppData checked",
            examined: 2, found: 2, processed: 2);
        LiveReport(reporter, live, RemovalStage.Registry, RemovalStageState.Completed, "Registry entries removed",
            examined: 4, found: 4, processed: 4);
        LiveReport(reporter, live, RemovalStage.ServicesAndTasks, RemovalStageState.Unsupported,
            "Service and scheduled-task leftover scanning is not supported in this build.");
        LiveReport(reporter, live, RemovalStage.QuarantineOrDelete, RemovalStageState.Completed, "Quarantine completed",
            examined: 1, found: 1, processed: 1);
        LiveReport(reporter, live, RemovalStage.Verification, RemovalStageState.Completed, "Removal verified",
            examined: 3, found: 3, processed: 3);
        live.FinishProgram(LiveAppA, BatchItemOutcome.Succeeded, null,
            LiveSummary(BatchItemOutcome.Succeeded, verified: true, warnings: 0, errors: 0));
        live.FinishBatch("Removed and verified.", "تمت الإزالة والتحقق.");
        Pump();
        LiveRelayout(live, frame);

        var view = live.CurrentView!;
        Check(view.Status == OperationProgramStatus.Completed && view.Tone == OperationTone.Success &&
              view.StatusLabel == "Operation completed" && view.Headline == "Removed successfully" &&
              view.DoneStages == 4 && view.TotalStages == 4 && view.StageBarTitle == "4 of 4 stages completed",
            "A clean verified removal reads Completed in the success tone with the Removed successfully headline, 4 of 4 stages completed and no misleading partial bar");
        var scanStage = view.Stages.Single(stage => stage.Stage == RemovalSummaryStage.ScanAndCleanLeftovers);
        Check(scanStage.Status == OperationCheckStatus.Done && !scanStage.NeedsAttention &&
              scanStage.Checks.Single(check => check.Stage == RemovalStage.ServicesAndTasks).Status == OperationCheckStatus.Unsupported &&
              scanStage.Checks.Single(check => check.Stage == RemovalStage.ServicesAndTasks).StatusLabel == "Not supported" &&
              scanStage.Notes.Any(note => note.Tone == OperationTone.Neutral &&
                  note.Text.Contains("Services & scheduled tasks", StringComparison.Ordinal)),
            "The permanent services/tasks limitation stays visible as a quiet neutral note and a Not supported check, without blocking stage completion");
        Check(view.Chips.Select(chip => chip.Text).SequenceEqual(new[] { "No errors", "No warnings" }) &&
              view.Ledger.ShowCoverage && !view.Ledger.ShowNotCheckedCard && view.Ledger.NotExecutedCount == 0 &&
              view.Ledger.CoverageItems.Any(item => item.Contains("Services & scheduled tasks", StringComparison.Ordinal)) &&
              view.Ledger.CoverageItems.All(item => !item.Contains("Shared libraries", StringComparison.Ordinal)) &&
              view.Ledger.CoverageTargets.Contains(RemovalStage.ServicesAndTasks),
            "A clean run with only unsupported or not-required checks shows No errors and No warnings, with no not-run warning chip; those checks live in Coverage");
        Check(!LiveDetailsOpen(frame) && LiveFind<Border>(frame, "OpProgramCard") is null &&
              live.LedgerCards.Count == 0 && live.StageCards.Count == 0 &&
              LiveDetailsToggle(frame) is { Content: TextBlock quietLabel } && quietLabel.Text == "Show details",
            "A clean completed run stays quiet: details are collapsed behind Show details by default");
        LiveOpenDetails(live, frame);
        Check(live.LedgerCards.Count == 2 && LiveFind<Border>(frame, "OpLedgerNotChecked") is null &&
              live.CoverageSection is { CornerRadius: var noticeRadius } coverage &&
              noticeRadius == UiRadii.NoticeRadius &&
              LiveBrushColor(coverage.Background) == live.Palette.SurfaceSubtle &&
              LiveBrushColor(coverage.BorderBrush) == live.Palette.Border,
            "With only coverage notes the ledger keeps two cards and shows a quiet 12px-radius neutral Coverage section instead of a warning card or amber row");
        var notice = live.CoverageSection!;
        Check(LiveDescendants<TextBlock>(notice).Any(block => block.Text.Contains("Services & scheduled tasks", StringComparison.Ordinal)) &&
              LiveDescendants<TextBlock>(notice).Any(block => block.Text == "Coverage") &&
              LiveDescendants<Path>(notice).All(path => LiveBrushColor(path.Stroke) != live.Palette.Warning) &&
              live.ShowDetailsButton is { MinHeight: 40 } &&
              LiveDescendants<TextBlock>(live.ShowDetailsButton).Any(block => block.Text == "Show details"),
            "The quiet Coverage section uses neutral iconography and text and still offers a Show details link");
        Check(live.StageCards.All(card => !card.Expanded),
            "A clean completed run starts with every stage collapsed (no Partial/Failed stage to open)");
        LiveClick(live.ShowDetailsButton!);
        LiveRelayout(live, frame);
        Check(live.StageCards.Single(card => card.Stage == RemovalSummaryStage.ScanAndCleanLeftovers).Expanded &&
              live.CheckRows.Any(row => row.Stage == RemovalStage.ServicesAndTasks && row.Expanded) &&
              LiveFind<Border>(frame, "OpEvidence_ScanAndCleanLeftovers_ServicesAndTasks") is not null,
            "Show details opens the relevant stage and sub-check, revealing the evidence for the permanent limitation");
        Check(live.CheckRows.Single(row => row.Stage == RemovalStage.ServicesAndTasks).View.Evidence.RawLog
                  .Contains("Scanning services and scheduled tasks", StringComparison.Ordinal),
            "The permanent limitation's evidence includes the original English engine log");
        LiveAssertRectangular(frame, allowLiveDot: false, "clean completed");
        frame.Child = null;
    }

    // ───────────────────────── 3. Failed state ─────────────────────────

    private static void LiveFailed158Checks()
    {
        var live = new OperationLiveWindow(false, "Removal operation — " + LiveAppA, new[] { LiveAppA }, null,
            "Removal operation — " + LiveAppA, LiveArabicTitle, motionEnabled: false) { ShowInTaskbar = false };
        var frame = LiveMount(live, 1000, 900);
        live.StartProgram(LiveAppA, 1, 1);
        Pump();
        var reporter = new RemovalOperationReporter(LiveAppA);
        reporter.Updated += snapshot => live.Update(snapshot);
        LiveReport(reporter, live, RemovalStage.Analyzing, RemovalStageState.Completed, "Removal plan prepared",
            examined: 2, found: 3, processed: 2);
        LiveReport(reporter, live, RemovalStage.OfficialUninstaller, RemovalStageState.Skipped,
            "Direct removal route; the official uninstaller is not used");
        string blockedPath = @"C:\Program Files\Sample App\app.exe";
        var failure = LiveEx(
            "Access was denied while removing the broken uninstall registration and program executable.",
            "Removal plan and backup registration were prepared before the failure.",
            "The application files and registry entries after " + blockedPath + " were not removed.",
            "Details: " + blockedPath + " HKCU\\Software\\SampleApp");
        LiveReport(reporter, live, RemovalStage.DirectRemoval, RemovalStageState.Failed,
            "Access denied while removing " + blockedPath, examined: 2, found: 2, processed: 1, errors: 1,
            explanation: failure);
        live.FinishProgram(LiveAppA, BatchItemOutcome.Failed, null,
            LiveSummary(BatchItemOutcome.Failed, verified: false, warnings: 0, errors: 1));
        live.FinishBatch("Operation failed.", "فشلت العملية.");
        Pump();
        LiveRelayout(live, frame);

        var view = live.CurrentView!;
        Check(view.Status == OperationProgramStatus.Failed && view.Tone == OperationTone.Danger &&
              live.Palette.Tone(view.Tone) == live.Palette.Danger && view.StatusLabel == "Operation failed" &&
              view.Headline == "The program removal did not complete" && !view.Ledger.Removed &&
              view.Ledger.RemovedTone == OperationTone.Danger && view.Ledger.RemovedLabel == "Removal" &&
              view.Ledger.RemovedHeading == "Removal could not be verified",
            "Failed run is danger-toned everywhere and its ledger says removal could not be verified instead of claiming success");
        var failedResult = LiveFind<TextBlock>(frame, "OpProgramResult");
        var failedResultRow = failedResult == null ? null : VisualTreeHelper.GetParent(failedResult) as StackPanel;
        Check(LiveDetailsOpen(frame) && failedResult != null && failedResult.Text == "Operation failed" &&
              LiveBrushColor(failedResult.Foreground) == live.Palette.Danger &&
              failedResultRow != null && LiveDescendants<Path>(failedResultRow).Any(path => LiveBrushColor(path.Stroke) == live.Palette.Danger),
            "A failed run opens its details automatically; the program card result label is danger-toned with its icon and text (status is never color-only)");
        Check(view.Chips.Any(chip => chip.Text == "1 error" && chip.Tone == OperationTone.Danger && chip.Icon == "x") &&
              view.Chips.Any(chip => chip.Text == "No warnings" && chip.Tone == OperationTone.Success),
            "Failure chips report the real error count in danger tone and No warnings in success tone");
        var removeCard = live.StageCards.Single(card => card.Stage == RemovalSummaryStage.RemoveProgram);
        Check(removeCard.Expanded && removeCard.View.Status == OperationCheckStatus.Failed &&
              removeCard.View.StatusLabel == "Failed" &&
              live.StageCards.Where(card => card.Stage != RemovalSummaryStage.RemoveProgram).All(card => !card.Expanded),
            "The first Failed stage opens by default so the failure reason is immediately visible; other stages stay collapsed");
        var failedCheck = live.CheckRows.Single(row => row.Stage == RemovalStage.DirectRemoval);
        Check(failedCheck.View.Status == OperationCheckStatus.Failed && failedCheck.View.StatusLabel == "Failed" &&
              failedCheck.HeaderButton.IsEnabled,
            "The failed sub-check exposes its own Failed status label and disclosure button");
        LiveClick(failedCheck.HeaderButton);
        LiveRelayout(live, frame);
        var evidence = LiveFind<Border>(frame, "OpEvidence_ScanAndCleanLeftovers_DirectRemoval") ??
                       LiveFind<Border>(frame, "OpEvidence_RemoveProgram_DirectRemoval");
        var failedTexts = evidence == null ? Array.Empty<string>()
            : LiveDescendants<TextBlock>(evidence).Select(block => block.Text).ToArray();
        Check(evidence is not null &&
              failedTexts.Any(text => text.StartsWith("Access was denied", StringComparison.Ordinal)) &&
              failedTexts.Any(text => text.StartsWith("Removal plan and backup", StringComparison.Ordinal)) &&
              failedTexts.Any(text => text.StartsWith("The application files", StringComparison.Ordinal)) &&
              failedTexts.Any(text => text == blockedPath),
            $"Failed check evidence shows the reason, what was verified before failing, what was left unchecked and the exact blocked path (evidence={evidence != null}, texts={string.Join(" | ", failedTexts.Take(12))})");
        LiveAssertRectangular(frame, allowLiveDot: false, "failed");
        frame.Child = null;
    }

    // ───────────────────────── 4. Cancelled batch + multi-program selector ─────────────────────────

    private static void LiveCancelledBatch158Checks()
    {
        Check(OperationViewBuilder.LooksCancelled("Operation cancelled at the user's request.") &&
              OperationViewBuilder.LooksCancelled("أُلغيت العملية بناءً على طلب المستخدم.") &&
              OperationViewBuilder.LooksCancelled("تم إلغاء العملية") &&
              !OperationViewBuilder.LooksCancelled("Removal completed."),
            "Cancellation detection recognises English and Arabic engine cancellation messages");

        var names = new[] { "App A", "App B", "App C" };
        var live = new OperationLiveWindow(false, "Polar Batch Deep Removal — live operation", names, null,
            "Polar Batch Deep Removal — live operation", "الإزالة العميقة الجماعية — التنفيذ المباشر",
            motionEnabled: false) { ShowInTaskbar = false };
        Check(live.ProgramTabs.Count == 3 && live.OverallLine is not null &&
              live.OverallLine!.Text == "3 programs: 3 waiting",
            "Multi-program mode shows three rectangular program tabs and a one-line overall summary above them");
        var frame = LiveMount(live, 1000, 900);
        Check(LiveFind<Border>(frame, "OpTabs") is { } tabsTrack && tabsTrack.CornerRadius == UiRadii.TabTrackRadius &&
              tabsTrack.Padding == new Thickness(4) &&
              live.ProgramTabs.All(tab => tab.MinHeight == 44) &&
              live.ProgramTabs.All(tab => LiveChromeRadius(tab) == UiRadii.TabButtonRadius),
            "Program tabs sit in a 12px-radius track with 4px padding; each tab button is a 44px-tall 9px-radius rectangle");
        Check(!LiveDetailsOpen(frame) && live.StageCards.Count == 0,
            "Queued programs keep the report details collapsed and quiet by default");
        LiveOpenDetails(live, frame);
        Check(live.StageCards.All(card => !card.Expanded && !card.HeaderButton.IsEnabled),
            "Queued programs show only pending, non-expandable stages");

        live.StartProgram("App A", 1, 3);
        Pump();
        LiveRelayout(live, frame);
        Check(live.SelectedProgramIndex == 0 && live.OverallLine!.Text == "3 programs: 1 in progress, 2 waiting",
            "Starting the first program marks it in progress without claiming the queued ones started");
        var reporter = new RemovalOperationReporter("App A");
        reporter.Updated += snapshot => live.Update(snapshot);
        LiveReport(reporter, live, RemovalStage.Analyzing, RemovalStageState.Completed, "Removal plan prepared", examined: 2, found: 2, processed: 2);
        LiveReport(reporter, live, RemovalStage.DirectRemoval, RemovalStageState.Running, "Removing program files", progressCurrent: 1, progressTotal: 4);
        live.FinishProgram("App A", BatchItemOutcome.Manual, "Operation cancelled at the user's request.",
            new RemovalFinalSummary(BatchItemOutcome.Manual, false, 2, 10, 0, 0, 0, 0, 0,
                new[] { "Operation cancelled at the user's request." }, "Cancelled before verification.",
                "Cancelled before verification.", "أُلغيت قبل التحقق."));
        live.FinishBatch("Batch stopped by the user.", "أوقفت الدفعة بناءً على طلب المستخدم.");
        Pump();
        LiveRelayout(live, frame);

        var view = live.CurrentView!;
        Check(live.IsFinished && view.Status == OperationProgramStatus.Cancelled &&
              view.Tone == OperationTone.Warning && view.StatusLabel == "Operation stopped" &&
              view.Headline == "The operation was stopped before completion" &&
              !view.Ledger.Removed && view.Ledger.RemovedTone != OperationTone.Success &&
              view.Ledger.RemovedLabel == "Removal" &&
              view.Ledger.RemovedHeading == "Stopped before verification completed",
            "Cancelled program is warning-toned, never claims removal success, and its ledger says it stopped before verification");
        Check(view.Stages.Single(stage => stage.Stage == RemovalSummaryStage.AnalyzeProgram).Status == OperationCheckStatus.Done &&
              view.Stages.Single(stage => stage.Stage == RemovalSummaryStage.RemoveProgram).Status == OperationCheckStatus.Partial &&
              view.Stages.Single(stage => stage.Stage == RemovalSummaryStage.ScanAndCleanLeftovers).Status == OperationCheckStatus.NotRequired &&
              view.Stages.Single(stage => stage.Stage == RemovalSummaryStage.VerifyRemoval).Status == OperationCheckStatus.Partial &&
              view.Stages.SelectMany(stage => stage.Checks).Single(check => check.Stage == RemovalStage.Completed).Status != OperationCheckStatus.Done,
            "After cancellation only genuinely completed work stays Done; interrupted and never-run stages become Incomplete/Skipped, never completed");
        Check(view.DoneStages == 1 && view.DoneStages <= view.TotalStages &&
              view.StageBarTitle == "1 of 4 stages completed" &&
              view.StageBarNote is { } note && note.Contains("stage failed", StringComparison.Ordinal) == false &&
              note.Contains("partial", StringComparison.Ordinal),
            $"Cancelled stage bar reports 1 of 4 and never counts skipped/unfinished stages as completed (done={view.DoneStages}/{view.TotalStages}, titleOk={view.StageBarTitle == "1 of 4 stages completed"}, note='{view.StageBarNote}', partialOk={view.StageBarNote?.Contains("stage partial", StringComparison.Ordinal)}, failedAbsent={view.StageBarNote?.Contains("stage failed", StringComparison.Ordinal) == false})");
        Check(live.StageCards.Single(card => card.Stage == RemovalSummaryStage.RemoveProgram).Expanded &&
              !live.StageCards.Single(card => card.Stage == RemovalSummaryStage.AnalyzeProgram).Expanded,
            "The interrupted Partial removal stage opens by default when the cancelled run finishes");
        Check(live.CloseButton is not null && live.CopyReportButton is not null && live.CancelButton is null &&
              live.ReportText.Contains("Stopped", StringComparison.Ordinal),
            "Cancelled window ends with the finished footer (Close + Copy report) and a stopped overall status");
        Check(live.OverallLine!.Text == "3 programs: 1 stopped, 2 skipped" &&
              live.ProgramTabs.Count == 3 &&
              live.ProgramStates.Single(state => state.Name == "App B").Outcome == BatchItemOutcome.Skipped,
            "Programs that never started because the batch stopped are marked skipped in the summary and tabs");
        LiveClick(live.ProgramTabs[1]);
        int indexAfterTabClick = live.SelectedProgramIndex;
        LiveArrange(frame);
        Check(live.SelectedProgramIndex == 1 && live.CurrentView!.Name == "App B" &&
              live.CurrentView.Status == OperationProgramStatus.Skipped &&
              live.CurrentView.StatusLabel == "Program skipped" && live.CurrentView.Tone == OperationTone.Neutral &&
              !live.CurrentView.Ledger.Removed && live.StageCards.All(card => !card.Expanded),
            $"Selecting a skipped program tab shows its neutral skipped state with all stages collapsed (index={live.SelectedProgramIndex}, afterClick={indexAfterTabClick}, name={live.CurrentView.Name}, status={live.CurrentView.Status}, label={live.CurrentView.StatusLabel}, tone={live.CurrentView.Tone}, removed={live.CurrentView.Ledger.Removed}, expanded={live.StageCards.Count(card => card.Expanded)})");
        Check(live.ProgramStates.Single(state => state.Name == "App C").Outcome == BatchItemOutcome.Skipped,
            "Every unstarted batch program is normalized to an explicit Skipped outcome");
        live.StartProgram("App C", 3, 3);
        Pump();
        Check(live.SelectedProgramIndex == 1 && live.CurrentView!.Name == "App B",
            "Starting a program after FinishBatch is ignored");
        live.SelectProgram(0);
        LiveRelayout(live, frame);
        Check(live.SelectedProgramIndex == 0 && live.CurrentView!.Name == "App A",
            "SelectProgram switches back to the cancelled program view");
        LiveAssertRectangular(frame, allowLiveDot: false, "cancelled batch");
        frame.Child = null;
    }

    // ───────────────────────── 5. Cancel wiring and motion override ─────────────────────────

    private static void LiveCancelAndMotion158Checks()
    {
        int cancelCalls = 0;
        bool allowCancel = true;
        var live = new OperationLiveWindow(false, "Removal operation — " + LiveAppA, new[] { LiveAppA }, null,
            null, null, null, () => allowCancel, () => cancelCalls++, motionEnabled: false) { ShowInTaskbar = false };
        var frame = LiveMount(live, 1000, 900);
        live.StartProgram(LiveAppA, 1, 1);
        Pump();
        LiveRelayout(live, frame);
        Check(live.CancelButton is { IsEnabled: true } cancel && live.CancelAvailable &&
              live.CancelNoteText == "You can stop the operation during the leftover scan." &&
              LiveBrushColor(cancel.Background) == live.Palette.Surface &&
              LiveBrushColor(cancel.BorderBrush) == live.Palette.Danger &&
              LiveDescendants<TextBlock>(cancel).Any(block => LiveBrushColor(block.Foreground) == live.Palette.Danger),
            "Cancel is a danger-outline rectangular button enabled when the host reports cancellation is available, with guidance text");
        var cancelChip = LiveFind<Border>(frame, "OpLiveChip");
        Check(live.LiveDots.Count == 0 && cancelChip is not null &&
              LiveDescendants<Path>(cancelChip).All(path => !(path.RenderTransform is RotateTransform rotate && rotate.HasAnimatedProperties)),
            "With motion disabled the live chip icon never animates");
        LiveClick(live.CancelButton!);
        LiveRelayout(live, frame);
        Check(cancelCalls == 1, "Clicking Stop operation invokes the host cancellation request");

        var reporter = new RemovalOperationReporter(LiveAppA);
        reporter.Updated += snapshot => live.Update(snapshot);
        LiveReport(reporter, live, RemovalStage.OfficialUninstaller, RemovalStageState.Running, "Running the vendor uninstaller");
        LiveRelayout(live, frame);
        Check(live.CancelButton is { IsEnabled: false } && !live.CancelAvailable &&
              live.CancelNoteText == "The official uninstaller cannot be stopped from here; you can stop during the leftover scan.",
            "Cancellation is disabled and explained while the official uninstaller process is running");
        LiveReport(reporter, live, RemovalStage.OfficialUninstaller, RemovalStageState.Completed, "Vendor uninstaller finished");
        LiveReport(reporter, live, RemovalStage.ProgramFiles, RemovalStageState.Running, "Scanning leftover files");
        LiveRelayout(live, frame);
        Check(live.CancelButton is { IsEnabled: true } && live.CancelAvailable,
            "Once the official uninstaller has finished, cancellation becomes available again during other stages");
        allowCancel = false;
        LiveReport(reporter, live, RemovalStage.ProgramFiles, RemovalStageState.Running, "Scanning leftover files");
        LiveRelayout(live, frame);
        Check(live.CancelButton is { IsEnabled: false } && !live.CancelAvailable &&
              live.CancelNoteText == "Stopping is unavailable right now; you can stop during the leftover scan.",
            "When the host reports cancellation is not currently allowed, Stop is disabled with a reason");
        allowCancel = true;

        var noHook = new OperationLiveWindow(false, "Removal operation — " + LiveAppA, new[] { LiveAppA }, null,
            null, null, null, () => true, null, motionEnabled: false) { ShowInTaskbar = false };
        noHook.StartProgram(LiveAppA, 1, 1);
        Pump();
        Check(noHook.CancelButton is { IsEnabled: false } && !noHook.CancelAvailable &&
              noHook.CancelNoteText == "Stopping is not available at this stage.",
            "Without a cancellation request hook the Stop button is disabled with an explanation");
        frame.Child = null;
    }

    // ───────────────────────── 5b. Auto-close after the removal finishes ─────────────────────────

    private static void LiveAutoClose160Checks()
    {
        var headless = new OperationLiveWindow(false, "Removal operation — " + LiveAppA, new[] { LiveAppA }, null,
            "Removal operation — " + LiveAppA, LiveArabicTitle, motionEnabled: false) { ShowInTaskbar = false };
        Check(headless.AutoCloseDelay == TimeSpan.FromSeconds(4) && !headless.AutoClosePending,
            "The removal operation window arms a 4-second auto-close only after the removal finishes");
        headless.StartProgram(LiveAppA, 1, 1);
        headless.FinishProgram(LiveAppA, BatchItemOutcome.Succeeded, null, LiveSummary(BatchItemOutcome.Succeeded, true));
        headless.FinishBatch("Removed and verified.", "تمت الإزالة والتحقق.");
        Check(headless.IsFinished && !headless.AutoClosePending,
            "A finished window that is not shown to the user is not auto-closed behind the test harness");

        bool defaultClosed = false;
        var defaults = new OperationLiveWindow(false, "Removal operation — " + LiveAppA, new[] { LiveAppA }, null,
            "Removal operation — " + LiveAppA, LiveArabicTitle, motionEnabled: false, resolveProgramIcons: false)
        {
            Left = -4000, Top = -4000, Width = 600, Height = 460, ShowInTaskbar = false, ShowActivated = false,
            WindowStartupLocation = WindowStartupLocation.Manual
        };
        defaults.Closed += (_, _) => defaultClosed = true;
        try
        {
            defaults.Show();
            Pump();
            defaults.StartProgram(LiveAppA, 1, 1);
            defaults.FinishProgram(LiveAppA, BatchItemOutcome.Succeeded, null, LiveSummary(BatchItemOutcome.Succeeded, true));
            defaults.FinishBatch("Removed and verified.", "تمت الإزالة والتحقق.");
            defaults.UpdateLayout();
            Pump();
            var countdown = LiveFind<Border>(defaults.FooterHost, "OpAutoCloseCountdown");
            var countdownHost = countdown == null ? null : VisualTreeHelper.GetParent(countdown);
            var countdownText = countdown == null ? null : LiveDescendants<TextBlock>(countdown).FirstOrDefault();
            var close = defaults.CloseButton;
            var copy = defaults.CopyReportButton;
            var panel = close == null ? null : VisualTreeHelper.GetParent(close) as Panel;
            bool besideClose = panel != null && countdownHost is UIElement host && copy != null &&
                ReferenceEquals(VisualTreeHelper.GetParent(countdownHost), panel) &&
                panel.Children.IndexOf(close!) + 2 == panel.Children.IndexOf(host) &&
                panel.Children.IndexOf(copy) == panel.Children.IndexOf(host) + 1;
            Check(defaults.IsFinished && defaults.AutoClosePending && defaults.AutoCloseCountdownVisible &&
                  LivePlain(defaults.AutoCloseCountdownText).Trim() == "4" &&
                  defaults.AutoCloseRemainingSeconds == 4 && besideClose &&
                  countdown is { CornerRadius: var badgeRadius } && badgeRadius == UiRadii.ChipRadius &&
                  countdownText is not null && LivePlain(countdownText.Text).Trim() == "4",
                $"A finished window shows a 4-second countdown badge immediately beside Close (text='{LivePlain(defaults.AutoCloseCountdownText)}', visible={defaults.AutoCloseCountdownVisible}, besideClose={besideClose})");
            defaults.Close();
            Pump();
            Check(defaultClosed, "Closing the finished window manually cancels its countdown and closes it");
        }
        finally
        {
            if (defaults.IsVisible) defaults.Close();
        }

        bool autoClosed = false;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var live = new OperationLiveWindow(false, "Removal operation — " + LiveAppA, new[] { LiveAppA }, null,
            "Removal operation — " + LiveAppA, LiveArabicTitle, motionEnabled: false, resolveProgramIcons: false,
            autoCloseDelay: TimeSpan.FromMilliseconds(1150))
        {
            Left = -4000, Top = -4000, Width = 600, Height = 460, ShowInTaskbar = false, ShowActivated = false,
            WindowStartupLocation = WindowStartupLocation.Manual
        };
        live.Closed += (_, _) => autoClosed = true;
        try
        {
            live.Show();
            Pump();
            live.StartProgram(LiveAppA, 1, 1);
            live.FinishProgram(LiveAppA, BatchItemOutcome.Succeeded, null, LiveSummary(BatchItemOutcome.Succeeded, true));
            live.FinishBatch("Removed and verified.", "تمت الإزالة والتحقق.");
            Pump();
            Check(live.IsFinished && live.AutoClosePending && LivePlain(live.AutoCloseCountdownText).Trim() == "2",
                $"A shown operation window starts its visible countdown as soon as the removal finishes (countdown='{LivePlain(live.AutoCloseCountdownText)}')");
            var watch = System.Diagnostics.Stopwatch.StartNew();
            while (!autoClosed && watch.Elapsed < TimeSpan.FromSeconds(6))
            {
                if (live.AutoClosePending)
                {
                    string shown = LivePlain(live.AutoCloseCountdownText).Trim();
                    if (shown.Length > 0) seen.Add(shown);
                }
                Pump();
                System.Threading.Thread.Sleep(15);
            }
            Check(autoClosed && !live.IsVisible && !live.AutoClosePending &&
                  seen.Contains("2") && seen.Contains("1"),
                $"The countdown ticks down one number per second before the window closes itself (seen={string.Join(",", seen.OrderBy(item => item))})");
        }
        finally
        {
            if (live.IsVisible) live.Close();
        }

        bool keptOpen = false, heldClosed = false;
        var held = new OperationLiveWindow(false, "Removal operation — " + LiveAppA, new[] { LiveAppA }, null,
            "Removal operation — " + LiveAppA, LiveArabicTitle, motionEnabled: false, resolveProgramIcons: false,
            autoCloseDelay: TimeSpan.FromMilliseconds(250))
        {
            Left = -4000, Top = -4000, Width = 600, Height = 460, ShowInTaskbar = false, ShowActivated = false,
            WindowStartupLocation = WindowStartupLocation.Manual
        };
        held.Closed += (_, _) => heldClosed = true;
        try
        {
            held.Show();
            Pump();
            held.StartProgram(LiveAppA, 1, 1);
            held.FinishProgram(LiveAppA, BatchItemOutcome.Succeeded, null, LiveSummary(BatchItemOutcome.Succeeded, true));
            held.FinishBatch("Removed and verified.", "تمت الإزالة والتحقق.");
            Pump();
            bool shown = held.AutoCloseCountdownVisible;
            var source = PresentationSource.FromVisual(held);
            if (source != null)
                held.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Escape)
                {
                    RoutedEvent = Keyboard.PreviewKeyDownEvent
                });
            Pump();
            Check(shown && !held.AutoClosePending && !held.AutoCloseCountdownVisible,
                "Pressing a key in the finished window cancels the countdown and hides it");
            var watch = System.Diagnostics.Stopwatch.StartNew();
            while (watch.Elapsed < TimeSpan.FromMilliseconds(450))
            {
                Pump();
                System.Threading.Thread.Sleep(15);
            }
            keptOpen = !heldClosed && held.IsVisible && held.IsFinished && !held.AutoClosePending;
            Check(keptOpen,
                "Clicking or pressing a key in the finished window keeps it open for review or copying the report");
        }
        finally
        {
            if (held.IsVisible) held.Close();
        }
        Pump();
        Check(heldClosed, "The held-open finished window still closes normally when the user closes it");
    }

    // ───────────────────────── 5c. Closing the live window leaves the owner unchanged (v1.1.3) ─────────────────────────

    private static void LiveOwnerPlacementChecks()
    {
        static Rect OwnerRect(Window window) => new(window.Left, window.Top, window.Width, window.Height);
        static bool SameRect(Rect a, Rect b) =>
            Math.Abs(a.Left - b.Left) <= 0.5 && Math.Abs(a.Top - b.Top) <= 0.5 &&
            Math.Abs(a.Width - b.Width) <= 0.5 && Math.Abs(a.Height - b.Height) <= 0.5;
        void FinishLive(OperationLiveWindow live)
        {
            live.StartProgram(LiveAppA, 1, 1);
            Pump();
            live.FinishProgram(LiveAppA, BatchItemOutcome.Succeeded, null, LiveSummary(BatchItemOutcome.Succeeded, true));
            live.FinishBatch("Removed and verified.", "تمت الإزالة والتحقق.");
            Pump();
        }
        void WaitClosed(Func<bool> condition)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            while (!condition() && watch.Elapsed < TimeSpan.FromSeconds(2))
            {
                Pump();
                System.Threading.Thread.Sleep(15);
            }
            Pump();
        }

        // 1. Normal owner: a manual close restores it even if closing transiently shrinks it.
        var owner = new Window
        {
            Left = -4000, Top = -4000, Width = 640, Height = 420, WindowStartupLocation = WindowStartupLocation.Manual,
            ShowInTaskbar = false, ShowActivated = false, Content = new Border { Width = 120, Height = 80 }
        };
        bool normalClosed = false;
        try
        {
            owner.Show();
            Pump();
            var original = OwnerRect(owner);
            var live = new OperationLiveWindow(false, "Removal operation — " + LiveAppA, new[] { LiveAppA }, owner,
                "Removal operation — " + LiveAppA, LiveArabicTitle, motionEnabled: false, resolveProgramIcons: false)
            { ShowInTaskbar = false, ShowActivated = false };
            live.Closing += (_, _) =>
            {
                // Simulate a transient owner resize during the operation window's close.
                owner.Width = 320; owner.Height = 180;
            };
            live.Closed += (_, _) =>
            {
                normalClosed = true;
                // Even a late Closed handler cannot leave the owner shrunk; the
                // queued dispatcher verification re-applies the snapshot.
                owner.Width = 300; owner.Height = 170;
            };
            live.Show();
            Pump();
            FinishLive(live);
            live.Close();
            WaitClosed(() => normalClosed);
            Check(normalClosed && !live.IsVisible && owner.IsVisible && owner.WindowState == WindowState.Normal &&
                  SameRect(OwnerRect(owner), original) && owner.Owner == null,
                $"Closing the finished operation window manually leaves a normal owner at its exact pre-operation bounds ({OwnerRect(owner)} vs {original})");
        }
        finally
        {
            owner.Close();
            Pump();
        }

        // 2. Maximized owner keeps maximized state and restore bounds.
        var maxOwner = new Window
        {
            Left = -4000, Top = -4000, Width = 700, Height = 450, WindowStartupLocation = WindowStartupLocation.Manual,
            ShowInTaskbar = false, Content = new Border { Width = 120, Height = 80 }
        };
        bool maxClosed = false;
        try
        {
            maxOwner.Show();
            Pump();
            maxOwner.WindowState = WindowState.Maximized;
            Pump();
            var restore = maxOwner.RestoreBounds;
            var liveMax = new OperationLiveWindow(false, "Removal operation — " + LiveAppA, new[] { LiveAppA }, maxOwner,
                "Removal operation — " + LiveAppA, LiveArabicTitle, motionEnabled: false, resolveProgramIcons: false)
            { ShowInTaskbar = false };
            liveMax.Closed += (_, _) => maxClosed = true;
            liveMax.Show();
            Pump();
            FinishLive(liveMax);
            liveMax.Close();
            WaitClosed(() => maxClosed);
            Check(maxClosed && !liveMax.IsVisible && maxOwner.IsVisible &&
                  maxOwner.WindowState == WindowState.Maximized && SameRect(maxOwner.RestoreBounds, restore),
                $"Closing the operation window leaves a maximized owner maximized with its restore bounds unchanged (state={maxOwner.WindowState}, restore={maxOwner.RestoreBounds} vs {restore})");
        }
        finally
        {
            maxOwner.Close();
            Pump();
        }

        // 3. Auto-close after completion restores the owner too.
        var autoOwner = new Window
        {
            Left = -4000, Top = -4000, Width = 720, Height = 440, WindowStartupLocation = WindowStartupLocation.Manual,
            ShowInTaskbar = false, ShowActivated = false, Content = new Border { Width = 120, Height = 80 }
        };
        bool autoClosed = false;
        try
        {
            autoOwner.Show();
            Pump();
            var original = OwnerRect(autoOwner);
            var liveAuto = new OperationLiveWindow(false, "Removal operation — " + LiveAppA, new[] { LiveAppA }, autoOwner,
                "Removal operation — " + LiveAppA, LiveArabicTitle, motionEnabled: false, resolveProgramIcons: false,
                autoCloseDelay: TimeSpan.FromMilliseconds(150))
            { ShowInTaskbar = false, ShowActivated = false };
            liveAuto.Closed += (_, _) => autoClosed = true;
            liveAuto.Show();
            Pump();
            FinishLive(liveAuto);
            WaitClosed(() => autoClosed);
            Check(autoClosed && !liveAuto.IsVisible && autoOwner.IsVisible &&
                  autoOwner.WindowState == WindowState.Normal && SameRect(OwnerRect(autoOwner), original),
                $"Auto-closing a finished operation window leaves the owner at its exact pre-operation bounds ({OwnerRect(autoOwner)} vs {original})");
        }
        finally
        {
            autoOwner.Close();
            Pump();
        }
    }

    // ───────────────────────── 5b. Recheck action after warnings/failures (v1.1.2) ─────────────────────────

    private static OperationRecheckUpdate LiveCleanRecheck(string program) =>
        new(program, new[]
        {
            LiveSnap("recheck", program, RemovalStage.Analyzing, RemovalStageState.Completed,
                "Removal plan prepared", examined: 2, found: 3, processed: 2),
            LiveSnap("recheck", program, RemovalStage.OfficialUninstaller, RemovalStageState.Skipped,
                "Direct removal route; the official uninstaller is not used"),
            LiveSnap("recheck", program, RemovalStage.DirectRemoval, RemovalStageState.Completed,
                "Files removed", examined: 3, found: 3, processed: 3),
            LiveSnap("recheck", program, RemovalStage.ProgramFiles, RemovalStageState.Completed,
                "Program files checked", examined: 8, found: 8, processed: 8),
            LiveSnap("recheck", program, RemovalStage.AppDataProgramData, RemovalStageState.Completed,
                "AppData checked", examined: 2, found: 2, processed: 2),
            LiveSnap("recheck", program, RemovalStage.Registry, RemovalStageState.Completed,
                "Registry entries checked", examined: 4, found: 4, processed: 4),
            LiveSnap("recheck", program, RemovalStage.ServicesAndTasks, RemovalStageState.Unsupported,
                "Service and scheduled-task leftover scanning is not supported in this build."),
            LiveSnap("recheck", program, RemovalStage.QuarantineOrDelete, RemovalStageState.Completed,
                "Quarantine completed", examined: 1, found: 1, processed: 1),
            LiveSnap("recheck", program, RemovalStage.Verification, RemovalStageState.Completed,
                "Removal verified", examined: 3, found: 3, processed: 3)
        }, BatchItemOutcome.Succeeded, null, LiveSummary(BatchItemOutcome.Succeeded, verified: true, warnings: 0, errors: 0));

    private static void LiveRecheck161Checks()
    {
        string title = "Removal operation — " + LiveAppA;
        var partialExplanation = LiveEx(
            "Two leftover items need manual review because they may belong to another application.",
            "The installation folder was scanned and confirmed cache files were moved to Quarantine.",
            "Shared libraries in Common Files were not checked.",
            @"Details: C:\Program Files\Common Files\Shared\library.dll");

        void RunWarning(OperationLiveWindow window, RemovalOperationReporter reporter)
        {
            LiveReport(reporter, window, RemovalStage.Analyzing, RemovalStageState.Completed, "Removal plan prepared",
                examined: 2, found: 3, processed: 2);
            LiveReport(reporter, window, RemovalStage.OfficialUninstaller, RemovalStageState.Skipped,
                "Direct removal route; the official uninstaller is not used");
            LiveReport(reporter, window, RemovalStage.DirectRemoval, RemovalStageState.Completed, "Files removed",
                examined: 3, found: 3, processed: 3);
            LiveReport(reporter, window, RemovalStage.ProgramFiles, RemovalStageState.Partial,
                "4 of 6 leftover files were quarantined; 2 were preserved for review",
                examined: 6, found: 6, processed: 3, warnings: 1, explanation: partialExplanation);
            LiveReport(reporter, window, RemovalStage.AppDataProgramData, RemovalStageState.Completed, "AppData checked",
                examined: 2, found: 2, processed: 2);
            LiveReport(reporter, window, RemovalStage.Registry, RemovalStageState.Completed, "Registry entries checked",
                examined: 1, found: 1, processed: 1);
            LiveReport(reporter, window, RemovalStage.ServicesAndTasks, RemovalStageState.Unsupported,
                "Service and scheduled-task leftover scanning is not supported in this build.");
            LiveReport(reporter, window, RemovalStage.QuarantineOrDelete, RemovalStageState.Completed,
                "Quarantine completed", examined: 1, found: 1, processed: 1);
            window.FinishProgram(LiveAppA, BatchItemOutcome.Succeeded, null,
                LiveSummary(BatchItemOutcome.Succeeded, verified: true, warnings: 2, errors: 0, quarantined: 3,
                    protectedSkipped: 2, uncertain: 4,
                    incompleteScans: new[] { "Shared libraries in Common Files were not checked." }));
            window.FinishBatch("Completed with notes.", "اكتملت مع ملاحظات.");
            Pump();
        }

        static void WaitUntil(Func<bool> condition)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            while (!condition() && watch.Elapsed < TimeSpan.FromSeconds(3))
            {
                Pump();
                System.Threading.Thread.Sleep(10);
            }
            Pump();
        }

        static string ButtonText(Button button) =>
            LiveDescendants<TextBlock>(button).Select(block => block.Text).FirstOrDefault() ?? "";

        // 1. Warning card offers the action, shows busy state, then refreshes to a clean result.
        var gate = new TaskCompletionSource<OperationRecheckUpdate?>();
        int calls = 0;
        string? requested = null;
        var live = new OperationLiveWindow(false, title, new[] { LiveAppA }, null, title, LiveArabicTitle,
            motionEnabled: false, resolveProgramIcons: false,
            recheckChecks: name => { calls++; requested = name; return gate.Task; },
            canRecheck: _ => true) { ShowInTaskbar = false };
        var frame = LiveMount(live, 1000, 900);
        live.StartProgram(LiveAppA, 1, 1);
        Pump();
        var reporter = new RemovalOperationReporter(LiveAppA);
        reporter.Updated += snapshot => live.Update(snapshot);
        RunWarning(live, reporter);
        LiveRelayout(live, frame);
        LiveOpenDetails(live, frame);
        LiveRelayout(live, frame);

        var warningAction = LiveFind<Button>(frame, "OpLedgerNotChecked_Action");
        Check(warningAction != null && ReferenceEquals(live.RecheckButton, warningAction) && warningAction.IsEnabled &&
              ButtonText(warningAction) == "Re-run checks" &&
              AutomationProperties.GetName(warningAction) == "Re-run checks" &&
              live.CurrentView!.Ledger.ShowNotCheckedCard && !live.IsRechecking && live.CanRecheck(LiveAppA),
            $"A yellow warning card shows one enabled Re-run checks button under the explanation ready to re-run the unfinished checks (button={warningAction != null}, text='{(warningAction == null ? "" : ButtonText(warningAction))}')");

        LiveClick(warningAction!);
        Pump();
        LiveRelayout(live, frame);
        var busyAction = live.RecheckButton;
        Check(live.IsRechecking && calls == 1 && requested == LiveAppA && busyAction != null &&
              !busyAction.IsEnabled && ButtonText(busyAction) == "Re-running checks…" && live.CanRecheck(LiveAppA),
            $"While checks are being re-run the button stays visible, disables and reads Re-running checks… (busy={live.IsRechecking}, calls={calls}, enabled={busyAction?.IsEnabled}, text='{(busyAction == null ? "" : ButtonText(busyAction))}')");

        gate.SetResult(LiveCleanRecheck(LiveAppA));
        WaitUntil(() => !live.IsRechecking);
        LiveRelayout(live, frame);
        Check(live.CurrentView!.Status == OperationProgramStatus.Completed && live.CurrentView.Tone == OperationTone.Success &&
              !live.CurrentView.Ledger.ShowNotCheckedCard && live.RecheckButton == null &&
              LiveFind<Button>(frame, "OpLedgerNotChecked_Action") == null &&
              live.CurrentView.Chips.All(chip => chip.Text != "required checks did not finish"),
            "After refreshed checks finish cleanly the warning card and its button disappear and the result turns Completed");
        frame.Child = null;

        // 2. No action when the host says checks cannot be re-run.
        var blocked = new OperationLiveWindow(false, title, new[] { LiveAppA }, null, title, LiveArabicTitle,
            motionEnabled: false, resolveProgramIcons: false,
            recheckChecks: _ => Task.FromResult<OperationRecheckUpdate?>(null),
            canRecheck: _ => false) { ShowInTaskbar = false };
        var blockedFrame = LiveMount(blocked, 1000, 900);
        blocked.StartProgram(LiveAppA, 1, 1);
        Pump();
        var blockedReporter = new RemovalOperationReporter(LiveAppA);
        blockedReporter.Updated += snapshot => blocked.Update(snapshot);
        RunWarning(blocked, blockedReporter);
        LiveRelayout(blocked, blockedFrame);
        LiveOpenDetails(blocked, blockedFrame);
        LiveRelayout(blocked, blockedFrame);
        Check(blocked.CurrentView!.Ledger.ShowNotCheckedCard && blocked.RecheckButton == null &&
              LiveFind<Button>(blockedFrame, "OpLedgerNotChecked_Action") == null &&
              !blocked.CanRecheck(LiveAppA),
            "No recheck button is shown when the host reports checks cannot be re-run right now");
        blockedFrame.Child = null;

        // 3. A red Failed removal card gets the action; with no handler it never appears.
        var failedPlain = new OperationLiveWindow(false, title, new[] { LiveAppA }, null, title, LiveArabicTitle,
            motionEnabled: false, resolveProgramIcons: false) { ShowInTaskbar = false };
        var failedPlainFrame = LiveMount(failedPlain, 1000, 900);
        failedPlain.StartProgram(LiveAppA, 1, 1);
        Pump();
        var failedPlainReporter = new RemovalOperationReporter(LiveAppA);
        failedPlainReporter.Updated += snapshot => failedPlain.Update(snapshot);
        LiveReport(failedPlainReporter, failedPlain, RemovalStage.Analyzing, RemovalStageState.Completed,
            "Removal plan prepared", examined: 2, found: 3, processed: 2);
        LiveReport(failedPlainReporter, failedPlain, RemovalStage.OfficialUninstaller, RemovalStageState.Skipped,
            "Direct removal route; the official uninstaller is not used");
        var failureExplanation = LiveEx("Access was denied while removing the program.", "The plan was prepared.",
            "Files and registry entries after the failure were not removed.");
        LiveReport(failedPlainReporter, failedPlain, RemovalStage.DirectRemoval, RemovalStageState.Failed,
            "Access denied while removing files", examined: 2, found: 2, processed: 1, errors: 1,
            explanation: failureExplanation);
        failedPlain.FinishProgram(LiveAppA, BatchItemOutcome.Failed, null,
            LiveSummary(BatchItemOutcome.Failed, verified: false, warnings: 0, errors: 1));
        failedPlain.FinishBatch("Operation failed.", "فشلت العملية.");
        Pump();
        LiveRelayout(failedPlain, failedPlainFrame);
        LiveOpenDetails(failedPlain, failedPlainFrame);
        LiveRelayout(failedPlain, failedPlainFrame);
        Check(failedPlain.CurrentView!.Status == OperationProgramStatus.Failed && failedPlain.RecheckButton == null &&
              LiveFind<Button>(failedPlainFrame, "OpLedgerRemoved_Action") == null &&
              !failedPlain.CanRecheck(LiveAppA),
            "A red Failed card shows no recheck button when no recheck handler is available");
        failedPlainFrame.Child = null;

        bool failedInvoked = false;
        var failed = new OperationLiveWindow(false, title, new[] { LiveAppA }, null, title, LiveArabicTitle,
            motionEnabled: false, resolveProgramIcons: false,
            recheckChecks: name => { failedInvoked = true; return Task.FromResult<OperationRecheckUpdate?>(LiveCleanRecheck(name)); },
            canRecheck: _ => true) { ShowInTaskbar = false };
        var failedFrame = LiveMount(failed, 1000, 900);
        failed.StartProgram(LiveAppA, 1, 1);
        Pump();
        var failedReporter = new RemovalOperationReporter(LiveAppA);
        failedReporter.Updated += snapshot => failed.Update(snapshot);
        LiveReport(failedReporter, failed, RemovalStage.Analyzing, RemovalStageState.Completed,
            "Removal plan prepared", examined: 2, found: 3, processed: 2);
        LiveReport(failedReporter, failed, RemovalStage.OfficialUninstaller, RemovalStageState.Skipped,
            "Direct removal route; the official uninstaller is not used");
        LiveReport(failedReporter, failed, RemovalStage.DirectRemoval, RemovalStageState.Completed,
            "Files removed", examined: 3, found: 3, processed: 3);
        LiveReport(failedReporter, failed, RemovalStage.ProgramFiles, RemovalStageState.Completed,
            "Program files removed", examined: 8, found: 8, processed: 8);
        LiveReport(failedReporter, failed, RemovalStage.AppDataProgramData, RemovalStageState.Completed,
            "AppData checked", examined: 2, found: 2, processed: 2);
        LiveReport(failedReporter, failed, RemovalStage.Registry, RemovalStageState.Completed,
            "Registry entries checked", examined: 4, found: 4, processed: 4);
        LiveReport(failedReporter, failed, RemovalStage.ServicesAndTasks, RemovalStageState.Unsupported,
            "Service and scheduled-task leftover scanning is not supported in this build.");
        LiveReport(failedReporter, failed, RemovalStage.QuarantineOrDelete, RemovalStageState.Completed,
            "Quarantine completed", examined: 1, found: 1, processed: 1);
        LiveReport(failedReporter, failed, RemovalStage.Verification, RemovalStageState.Skipped,
            "Verification was skipped after removal failed");
        failed.FinishProgram(LiveAppA, BatchItemOutcome.Failed, null,
            LiveSummary(BatchItemOutcome.Failed, verified: false, warnings: 0, errors: 1));
        failed.FinishBatch("Operation failed.", "فشلت العملية.");
        Pump();
        LiveRelayout(failed, failedFrame);
        LiveOpenDetails(failed, failedFrame);
        LiveRelayout(failed, failedFrame);
        var failedAction = LiveFind<Button>(failedFrame, "OpLedgerRemoved_Action");
        Check(failed.CurrentView!.Status == OperationProgramStatus.Failed &&
              !failed.CurrentView.Ledger.ShowNotCheckedCard &&
              failedAction != null && ReferenceEquals(failed.RecheckButton, failedAction) && failedAction.IsEnabled &&
              ButtonText(failedAction) == "Re-run checks" &&
              LiveFind<Button>(failedFrame, "OpLedgerNotChecked_Action") == null,
            "A red Failed removal card shows the Re-run checks action under its explanation when no yellow Not-checked card is shown");
        LiveClick(failedAction!);
        WaitUntil(() => failedInvoked && !failed.IsRechecking);
        LiveRelayout(failed, failedFrame);
        Check(failedInvoked && failed.CurrentView!.Status == OperationProgramStatus.Completed &&
              failed.CurrentView.Tone == OperationTone.Success &&
              LiveFind<Button>(failedFrame, "OpLedgerRemoved_Action") == null && failed.RecheckButton == null,
            "Re-running checks from the red Failed card replaces the failure with the refreshed Completed result");
        failedFrame.Child = null;

        // 4. Arabic label and busy label.
        var arabicGate = new TaskCompletionSource<OperationRecheckUpdate?>();
        var arabicLive = new OperationLiveWindow(true, LiveArabicTitle, new[] { LiveAppA }, null, title, LiveArabicTitle,
            motionEnabled: false, resolveProgramIcons: false,
            recheckChecks: _ => arabicGate.Task, canRecheck: _ => true) { ShowInTaskbar = false };
        var arabicFrame = LiveMount(arabicLive, 1000, 900);
        arabicLive.StartProgram(LiveAppA, 1, 1);
        Pump();
        var arabicReporter = new RemovalOperationReporter(LiveAppA);
        arabicReporter.Updated += snapshot => arabicLive.Update(snapshot);
        RunWarning(arabicLive, arabicReporter);
        LiveRelayout(arabicLive, arabicFrame);
        LiveOpenDetails(arabicLive, arabicFrame);
        LiveRelayout(arabicLive, arabicFrame);
        var arabicAction = LiveFind<Button>(arabicFrame, "OpLedgerNotChecked_Action");
        Check(arabicAction != null && ButtonText(arabicAction) == "إعادة تشغيل الفحوص",
            $"Arabic warning card localises the recheck action (text='{(arabicAction == null ? "" : ButtonText(arabicAction))}')");
        LiveClick(arabicAction!);
        Pump();
        LiveRelayout(arabicLive, arabicFrame);
        var arabicBusyAction = arabicLive.RecheckButton;
        Check(arabicLive.IsRechecking && arabicBusyAction != null && !arabicBusyAction.IsEnabled &&
              ButtonText(arabicBusyAction) == "جارٍ إعادة تشغيل الفحوص…",
            $"Arabic busy state reads جارٍ إعادة تشغيل الفحوص… (text='{(arabicBusyAction == null ? "" : ButtonText(arabicBusyAction))}')");
        arabicGate.SetResult(LiveCleanRecheck(LiveAppA));
        WaitUntil(() => !arabicLive.IsRechecking);
        arabicFrame.Child = null;

        // 5. A warning that can be rechecked keeps the window open instead of auto-closing.
        bool warningClosed = false;
        var shown = new OperationLiveWindow(false, title, new[] { LiveAppA }, null, title, LiveArabicTitle,
            motionEnabled: false, resolveProgramIcons: false,
            autoCloseDelay: TimeSpan.FromMilliseconds(250),
            recheckChecks: _ => Task.FromResult<OperationRecheckUpdate?>(LiveCleanRecheck(LiveAppA)),
            canRecheck: _ => true)
        {
            Left = -4000, Top = -4000, Width = 600, Height = 460, ShowInTaskbar = false, ShowActivated = false,
            WindowStartupLocation = WindowStartupLocation.Manual
        };
        shown.Closed += (_, _) => warningClosed = true;
        try
        {
            shown.Show();
            Pump();
            shown.StartProgram(LiveAppA, 1, 1);
            Pump();
            var shownReporter = new RemovalOperationReporter(LiveAppA);
            shownReporter.Updated += snapshot => shown.Update(snapshot);
            RunWarning(shown, shownReporter);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            while (watch.Elapsed < TimeSpan.FromMilliseconds(550))
            {
                Pump();
                System.Threading.Thread.Sleep(15);
            }
            Check(!warningClosed && shown.IsVisible && shown.IsFinished && !shown.AutoClosePending &&
                  !shown.AutoCloseCountdownVisible && shown.RecheckButton != null,
                $"A finished window with a recheckable warning suppresses auto-close and keeps its Re-run checks button (closed={warningClosed}, pending={shown.AutoClosePending}, countdown={shown.AutoCloseCountdownVisible})");
        }
        finally
        {
            if (shown.IsVisible) shown.Close();
        }
        Pump();
    }

    // ───────────────────────── 6. Program metadata, store package ID, Arabic/BIDI ─────────────────────────

    private static void LiveMetadataAndArabic158Checks()
    {
        var storeInfo = new InstalledProgram("Paint Studio Pro", "Contoso Studios", "2.4.1",
            SizeKb: 153600, Source: "Microsoft Store", Identifier: "msstore:Contoso.PaintStudioPro_8wekyb3d8bbwe");
        var live = new OperationLiveWindow(false, "Removal operation — Paint Studio Pro", new[] { storeInfo.Name }, null,
            "Removal operation — Paint Studio Pro", "عملية الإزالة — Paint Studio Pro",
            installedPrograms: new[] { storeInfo }, resolveProgramIcons: false, motionEnabled: false) { ShowInTaskbar = false };
        live.StartProgram(storeInfo.Name, 1, 1);
        Pump();
        var frame = LiveMount(live, 1000, 900);
        var reporter = new RemovalOperationReporter(storeInfo.Name);
        reporter.Updated += snapshot => live.Update(snapshot);
        LiveReport(reporter, live, RemovalStage.Analyzing, RemovalStageState.Running, "Checking package registration");
        LiveRelayout(live, frame);
        LiveOpenDetails(live, frame);

        var view = live.CurrentView!;
        Check(view.PublisherText == "Contoso Studios" &&
              view.MetaText.Contains("150 MB", StringComparison.Ordinal) &&
              view.MetaText.Contains("Microsoft Store package", StringComparison.Ordinal) &&
              view.PackageId == "Contoso.PaintStudioPro_8wekyb3d8bbwe",
            "Store program metadata shows publisher, real size, install type and the exact package family id");
        var publisher = LiveFind<TextBlock>(frame, "OpProgramPublisher")!;
        var meta = LiveFind<TextBlock>(frame, "OpProgramMeta")!;
        Check(publisher.Text == "Contoso Studios" && publisher.FlowDirection == FlowDirection.LeftToRight &&
              meta.FlowDirection == FlowDirection.LeftToRight &&
              LiveFind<Border>(frame, "OpStageCodeChip") is { CornerRadius: var codeRadius } &&
              codeRadius == UiRadii.CodeRadius &&
              LiveDescendants<TextBlock>(LiveFind<Border>(frame, "OpStageCodeChip")!).Any(block =>
                  block.Text == "Contoso.PaintStudioPro_8wekyb3d8bbwe" && block.FlowDirection == FlowDirection.LeftToRight &&
                  block.FontFamily.Source.Contains("Cascadia")),
            "English program card keeps publisher/meta LTR and the Store package id appears as an LTR monospace 10px code chip in Analyze");
        LiveAssertRectangular(frame, allowLiveDot: false, "store running");
        frame.Child = null;

        // Arabic window with the same store package and a bilingual explanation.
        var arabic = new OperationLiveWindow(true, "عملية الإزالة — Paint Studio Pro", new[] { storeInfo.Name }, null,
            "Removal operation — Paint Studio Pro", "عملية الإزالة — Paint Studio Pro",
            installedPrograms: new[] { storeInfo }, resolveProgramIcons: false, motionEnabled: false) { ShowInTaskbar = false };
        var arabicFrame = LiveMount(arabic, 1000, 900);
        Check(arabic.FlowDirection == FlowDirection.RightToLeft && arabic.Title == "عملية الإزالة — Paint Studio Pro" &&
              arabic.ThemeBackground.FlowDirection == FlowDirection.LeftToRight &&
              arabic.Logo.FlowDirection == FlowDirection.LeftToRight &&
              arabic.ThemeBackground.Children.OfType<Rectangle>().Count() == 4 &&
              arabic.FontFamily == (FontFamily)app.Resources["TajawalFont"] &&
              live.FontFamily == (FontFamily)app.Resources["InterFont"],
            "Arabic window is RTL with an Arabic title and Tajawal font (Inter for English), while theme layers and logo stay LTR");
        LiveOpenDetails(arabic, arabicFrame);
        var arabicView0 = arabic.CurrentView!;
        var arProgramResult = LiveFind<TextBlock>(arabicFrame, "OpProgramResult");
        Check(arabicView0.StatusLabel == OperationStatusInfo.ProgramStatusLabel(OperationProgramStatus.Queued, true) &&
              OperationViewBuilder.ContainsArabic(arabicView0.StatusLabel) &&
              arProgramResult is not null && arProgramResult.Text == arabicView0.StatusLabel &&
              OperationViewBuilder.ContainsArabic(arProgramResult.Text) &&
              arProgramResult.FlowDirection == FlowDirection.RightToLeft &&
              LiveFind<TextBlock>(arabicFrame, "OpHeroHeadline") is { } heroHeadlineAr &&
              OperationViewBuilder.ContainsArabic(heroHeadlineAr.Text) && heroHeadlineAr.FlowDirection == FlowDirection.RightToLeft,
            "Arabic program status and headline are localized, contain real Arabic text and flow right-to-left");
        var arabicProgramName = LiveFind<TextBlock>(arabicFrame, "OpProgramName")!;
        var arabicPublisher = LiveFind<TextBlock>(arabicFrame, "OpProgramPublisher")!;
        var arabicMeta = LiveFind<TextBlock>(arabicFrame, "OpProgramMeta")!;
        Check(arabicProgramName.Text == "Paint Studio Pro" && arabicProgramName.FlowDirection == FlowDirection.LeftToRight &&
              arabicPublisher.Text == "Contoso Studios" && arabicPublisher.FlowDirection == FlowDirection.LeftToRight,
            "Pure Latin program name and publisher keep their own LTR order inside the Arabic layout");
        Check(arabicMeta.Text.Contains("\u2066Microsoft Store\u2069", StringComparison.Ordinal) &&
              arabicMeta.Text.Contains('\u2066') && arabicMeta.Text.Contains('\u2069') &&
              OperationViewBuilder.ContainsArabic(arabicMeta.Text),
            "Arabic card metadata isolates each Latin/technical run (e.g. Microsoft Store) inside mixed right-to-left text");
        var arCard = LiveFind<Border>(arabicFrame, "OpProgramCard")!;
        var arIconTile = LiveFind<Border>(arabicFrame, "OpProgramIcon")!;
        var arResultText = LiveFind<TextBlock>(arabicFrame, "OpProgramResult")!;
        var arCardBox = LiveBounds(arCard, arabicFrame);
        var arResultRow = (StackPanel)VisualTreeHelper.GetParent(arResultText);
        var arContentLeft = arCardBox.Left + 16;
        Check(arabicProgramName.TextAlignment == TextAlignment.Right &&
              arabicPublisher.TextAlignment == TextAlignment.Right &&
              arabicMeta.TextAlignment == TextAlignment.Right &&
              Math.Abs(LiveBounds(arIconTile, arabicFrame).Left - arContentLeft) < 2.5 &&
              Math.Abs(LiveBounds(arResultRow, arabicFrame).Left - arContentLeft) < 2.5 &&
              arCardBox.Width > 400 &&
              LiveBounds(arIconTile, arabicFrame).Right <= arCardBox.Right - 16 &&
              LiveBounds(arResultRow, arabicFrame).Right <= arCardBox.Right - 16,
            $"Arabic program card sits in the full-width details area, keeps its icon and status inside the card padding, and aligns name, publisher and meta to the right (card={arCardBox}, icon={LiveBounds(arIconTile, arabicFrame)}, resultRow={LiveBounds(arResultRow, arabicFrame)})");
        Check(arabic.StageCards.All(card => card.View.Title == RemovalSummaryStages.Title(card.Stage, true) &&
                  OperationViewBuilder.ContainsArabic(card.View.Title)) &&
              arabic.StageBarTitleText is { } arBarTitle && OperationViewBuilder.ContainsArabic(arBarTitle.Text) &&
              arBarTitle.FlowDirection == FlowDirection.RightToLeft,
            "Arabic window localizes all stage titles and the stage-bar counter");

        arabic.StartProgram(storeInfo.Name, 1, 1);
        Pump();
        var arabicReporter = new RemovalOperationReporter(storeInfo.Name);
        arabicReporter.Updated += snapshot => arabic.Update(snapshot);
        var packageExplanation = LiveExBi(
            "Exact package folder is owned by Windows package management.",
            "مجلد الحزمة الدقيق مملوك لإدارة حزم Windows.",
            "Exact folder absence was verified read-only for C:\\Program Files\\WindowsApps\\Contoso.PaintStudioPro.",
            "تم التحقق من غياب المجلد الدقيق للقراءة فقط في C:\\Program Files\\WindowsApps\\Contoso.PaintStudioPro.",
            "Shared dependencies and other profiles were not examined.",
            "لم يتم فحص التبعيات المشتركة وملفات التعريف الأخرى.",
            "السبب: التحقق من C:\\Program Files\\WindowsApps\\Contoso.PaintStudioPro — المتحقق منه: المجلد غير موجود — غير المفحوص: C:\\ProgramData\\Shared — التفاصيل: HKCU\\Software\\Contoso\\PaintStudio",
            "السبب: التحقق من C:\\Program Files\\WindowsApps\\Contoso.PaintStudioPro — المتحقق منه: المجلد غير موجود — غير المفحوص: C:\\ProgramData\\Shared — التفاصيل: HKCU\\Software\\Contoso\\PaintStudio");
        LiveReport(arabicReporter, arabic, RemovalStage.ProgramFiles, RemovalStageState.Partial,
            "Windows package management owns the exact package folder and it is absent.",
            examined: 4, found: 2, processed: 2, warnings: 1, explanation: packageExplanation);
        LiveReport(arabicReporter, arabic, RemovalStage.AppDataProgramData, RemovalStageState.Completed, "Current-user package data folder is absent.");
        LiveReport(arabicReporter, arabic, RemovalStage.Registry, RemovalStageState.NotRequired, "No broad registry cleanup is needed.");
        LiveReport(arabicReporter, arabic, RemovalStage.ServicesAndTasks, RemovalStageState.Unsupported,
            "Service and scheduled-task leftover scanning is not supported in this build.");
        LiveReport(arabicReporter, arabic, RemovalStage.QuarantineOrDelete, RemovalStageState.SkippedSafely, "No confirmed cache or temp leftovers required quarantine.");
        LiveRelayout(arabic, arabicFrame);
        Check(arabic.CurrentView!.Stages.Single(stage => stage.Stage == RemovalSummaryStage.ScanAndCleanLeftovers).Status ==
              OperationCheckStatus.Partial &&
              arabic.StageCards.Single(card => card.Stage == RemovalSummaryStage.ScanAndCleanLeftovers).Expanded,
            "Arabic running window shows the partially decided cleanup stage with a warning status");
        var arRows = arabic.CheckRows.ToArray();
        var arProgramFiles = arRows.Single(row => row.Stage == RemovalStage.ProgramFiles);
        Check(arProgramFiles.View.StatusLabel == OperationStatusInfo.CheckStatusLabel(OperationCheckStatus.Partial, true) &&
              OperationViewBuilder.ContainsArabic(arProgramFiles.View.StatusLabel) &&
              arProgramFiles.View.Evidence.Reason.Contains("مجلد الحزمة", StringComparison.Ordinal),
            "Arabic sub-check row uses the Arabic status label and parsed Arabic reasoning");
        LiveClick(arProgramFiles.HeaderButton);
        LiveRelayout(arabic, arabicFrame);
        var arEvidence = LiveFind<Border>(arabicFrame, "OpEvidence_ScanAndCleanLeftovers_ProgramFiles")!;
        var arTexts = LiveDescendants<TextBlock>(arEvidence).ToArray();
        Check(arTexts.Any(block => block.Text == "السبب") &&
              arTexts.Any(block => block.Text == "تحققنا من" || block.Text == "المتحقق منه") &&
              arTexts.Any(block => block.Text.StartsWith("لم نفحص", StringComparison.Ordinal) ||
                  block.Text.Contains("لم نفحص", StringComparison.Ordinal)) &&
              arTexts.Any(block => block.Text == "التفاصيل" || block.Text.Contains("التفاصيل", StringComparison.Ordinal)) &&
              arTexts.Any(block => block.Text.Contains("السجل الأصلي", StringComparison.Ordinal)),
            "Arabic evidence columns are labeled in Arabic (السبب / المتحقق منه / لم نفحص / التفاصيل / السجل الأصلي)");
        var arCodeBlocks = arTexts.Where(block => block.FontFamily.Source.Contains("Cascadia")).ToArray();
        Check(arProgramFiles.View.Evidence.CodeLines.Contains(@"HKCU\Software\Contoso\PaintStudio") &&
              arCodeBlocks.Any(block => block.Text == @"HKCU\Software\Contoso\PaintStudio" &&
                  block.FlowDirection == FlowDirection.LeftToRight) &&
              arTexts.Any(block => LivePlain(block.Text).Contains(@"C:\Program Files\WindowsApps\Contoso.PaintStudioPro",
                  StringComparison.Ordinal)) &&
              arTexts.All(block => block.TextTrimming == TextTrimming.None),
            $"Arabic evidence keeps code paths and registry keys in LTR monospace chips, wraps all text and never uses ellipsis (codes={string.Join(" | ", arProgramFiles.View.Evidence.CodeLines)}, blocks={string.Join(" | ", arCodeBlocks.Select(block => block.Text))})");
        Check(arCodeBlocks.Length > 0 && arCodeBlocks.All(block => block.FlowDirection == FlowDirection.LeftToRight),
            "The mixed Arabic/labeled raw explanation is parsed; technical code runs stay LTR");
        var arIconPaths = LiveDescendants<Path>(arabicFrame).ToArray();
        Check(arIconPaths.Length > 0 && arIconPaths.All(path => path.FlowDirection == FlowDirection.LeftToRight),
            $"Arabic status icons are not mirrored by RTL ({arIconPaths.Length} vector icons keep their true orientation)");
        LiveAssertRectangular(arabicFrame, allowLiveDot: false, "arabic running");

        // Language switching on an open window flips direction, font and all text.
        arabic.SetLanguage(false);
        Pump();
        Check(!arabic.IsArabic && arabic.FlowDirection == FlowDirection.LeftToRight &&
              arabic.Title == "Removal operation — Paint Studio Pro" &&
              LivePlain(arabic.HeroHeadlineText.Text).Contains("Removing", StringComparison.Ordinal) &&
              arabic.StageCards.Count == 4,
            "SetLanguage flips the open window between Arabic RTL and English LTR including its title");
        arabic.SetLanguage(true);
        Pump();
        Check(arabic.IsArabic && arabic.FlowDirection == FlowDirection.RightToLeft && arabic.Title == "عملية الإزالة — Paint Studio Pro",
            "Switching back to Arabic restores the Arabic title and RTL flow");

        // The finished window stays open after the operation ends; a later app
        // language switch must still re-render that final report.
        arabic.FinishProgram(storeInfo.Name, BatchItemOutcome.Succeeded, "Removed with notes.",
            LiveSummary(BatchItemOutcome.Succeeded, verified: true, warnings: 1, errors: 0));
        arabic.FinishBatch("Completed with notes.", "اكتملت العملية مع ملاحظات.");
        Pump();
        arabic.SetLanguage(false);
        Pump();
        var finishedResult = LiveFind<TextBlock>(arabicFrame, "OpProgramResult");
        var finishedStatusText = finishedResult?.Text ?? "";
        Check(!arabic.IsArabic && arabic.FlowDirection == FlowDirection.LeftToRight &&
              arabic.Title == "Removal operation — Paint Studio Pro" &&
              arabic.CurrentView!.Status == OperationProgramStatus.CompletedWithNotes &&
              arabic.CurrentView.StatusLabel == "Completed with notes" &&
              finishedStatusText == "Completed with notes" &&
              arabic.HeroHeadlineText.Text == "The program was removed, with notes to review" &&
              arabic.CloseButton is not null && arabic.CancelButton is null,
            $"A finished live window still switches to English when the app language changes after the operation ends (title='{arabic.Title}', status='{arabic.CurrentView.StatusLabel}', result='{finishedStatusText}')");
        arabic.SetLanguage(true);
        Pump();
        Check(arabic.IsArabic && arabic.FlowDirection == FlowDirection.RightToLeft &&
              OperationViewBuilder.ContainsArabic(arabic.CurrentView.StatusLabel) &&
              arabic.Title == "عملية الإزالة — Paint Studio Pro",
            "Switching back to Arabic after finishing restores the Arabic report");
        arabicFrame.Child = null;
    }

    // ───────────────────────── 7. 560px narrow window ─────────────────────────

    private static void LiveNarrow158Checks()
    {
        var live = new OperationLiveWindow(false, "Removal operation — " + LiveAppA, new[] { LiveAppA }, null,
            "Removal operation — " + LiveAppA, LiveArabicTitle, motionEnabled: false) { ShowInTaskbar = false };
        live.Width = 560;
        live.Height = 780;
        var reporter = new RemovalOperationReporter(LiveAppA);
        reporter.Updated += snapshot => live.Update(snapshot);
        live.StartProgram(LiveAppA, 1, 1);
        Pump();
        var frame = LiveMount(live, 560, 780);
        string longPath = @"C:\Program Files\Sample App\" + string.Join("\\", Enumerable.Repeat("very-long-folder-name", 12)) + @"\application-binary-with-a-long-name.exe";
        LiveReport(reporter, live, RemovalStage.Analyzing, RemovalStageState.Completed, "Removal plan prepared", examined: 2, found: 2, processed: 2);
        LiveReport(reporter, live, RemovalStage.OfficialUninstaller, RemovalStageState.Skipped,
            "Direct removal route; the official uninstaller is not used");
        var partial = LiveEx(
            "A long explanation that has to wrap across many lines when the window is only five hundred and sixty pixels wide, because the evidence grid has to stack its labels above its values.",
            "The registry key HKCU\\Software\\SampleApp and the file " + longPath + " were checked before the failure.",
            "Files under C:\\ProgramData\\SampleApp and shared COM registrations were not examined.",
            "Details: " + longPath + " HKCU\\Software\\SampleApp\\Settings HKEY_LOCAL_MACHINE\\SOFTWARE\\SampleApp %LOCALAPPDATA%\\SampleApp\\cache");
        LiveReport(reporter, live, RemovalStage.ProgramFiles, RemovalStageState.Partial,
            "Some leftover files were quarantined; others were preserved.", examined: 6, found: 6, processed: 4,
            warnings: 1, explanation: partial);
        LiveReport(reporter, live, RemovalStage.AppDataProgramData, RemovalStageState.Completed, "AppData checked");
        LiveReport(reporter, live, RemovalStage.Registry, RemovalStageState.Completed, "Registry checked");
        LiveReport(reporter, live, RemovalStage.ServicesAndTasks, RemovalStageState.Unsupported,
            "Service and scheduled-task leftover scanning is not supported in this build.");
        LiveReport(reporter, live, RemovalStage.QuarantineOrDelete, RemovalStageState.Completed, "Quarantine completed");
        live.FinishProgram(LiveAppA, BatchItemOutcome.Succeeded, null,
            LiveSummary(BatchItemOutcome.Succeeded, true, warnings: 1,
                incompleteScans: new[] { "Shared libraries in Common Files were not checked." }));
        live.FinishBatch("Completed with notes.", "اكتملت مع ملاحظات.");
        Pump();
        LiveRelayout(live, frame);

        var scroll = live.ContentScroll;
        Check(live.Width == 560 && scroll.ActualWidth <= 560 && scroll.ScrollableWidth <= 1.5 &&
              live.ContentColumn.ActualWidth is > 400 and <= 497 &&
              live.StageCards.Count == 4 && live.LedgerCards.Count == 3,
            $"560px window lays out without horizontal overflow (column {live.ContentColumn.ActualWidth:F0}px, scrollable width {scroll.ScrollableWidth:F1})");
        var cards = live.LedgerCards.ToArray();
        var boxes = cards.Select(card => LiveBounds(card, frame)).ToArray();
        var coverageBox = live.CoverageSection is null ? default : LiveBounds(live.CoverageSection, frame);
        Check(boxes[0].Width > 400 && Math.Abs(boxes[0].Left - boxes[1].Left) < 1 &&
              boxes[1].Top > boxes[0].Top + boxes[0].Height && boxes[2].Top > boxes[1].Top + boxes[1].Height &&
              boxes.All(box => box.Right <= 560 - 30) &&
              live.CoverageSection is not null &&
              coverageBox.Top > boxes[2].Top + boxes[2].Height && coverageBox.Right <= 560 - 30,
            "Below 760px the three ledger cards and the Coverage section stack into one column inside the content padding");
        var programCard = LiveFind<Border>(frame, "OpProgramCard")!;
        var detailsToggle = LiveDetailsToggle(frame)!;
        var programCardBox = LiveBounds(programCard, frame);
        var toggleBox = LiveBounds(detailsToggle, frame);
        var contentBox = LiveBounds(live.ContentColumn, frame);
        Check(LiveDetailsOpen(frame) && programCardBox.Top >= toggleBox.Bottom - 0.5 &&
              Math.Abs(programCardBox.Left - contentBox.Left) <= 1 &&
              programCardBox.Width <= contentBox.Width + 1 && programCardBox.Width > 400,
            "At 560px the auto-opened details place the program card beneath the details toggle, spanning the content column");
        var scanCard = live.StageCards.Single(card => card.Stage == RemovalSummaryStage.ScanAndCleanLeftovers);
        Check(scanCard.Expanded && LiveBounds((FrameworkElement)scanCard.Card, frame).Right <= 560 - 30,
            "Timeline stage cards stay inside the 560px window");
        LiveClick(live.CheckRows.Single(row => row.Stage == RemovalStage.ProgramFiles).HeaderButton);
        LiveRelayout(live, frame);
        var evidence = LiveFind<Border>(frame, "OpEvidence_ScanAndCleanLeftovers_ProgramFiles")!;
        var whyLabel = LiveDescendants<TextBlock>(evidence).First(block => block.Text == "Why");
        var whyValue = LiveDescendants<TextBlock>(evidence).First(block => block.Text.StartsWith("A long explanation", StringComparison.Ordinal));
        var whyLabelBox = LiveBounds(whyLabel, evidence);
        var whyValueBox = LiveBounds(whyValue, evidence);
        Check(whyValueBox.Top >= whyLabelBox.Bottom - 0.5 &&
              Math.Abs(whyValueBox.Left - whyLabelBox.Left) <= 1.5 &&
              whyValue.ActualWidth <= evidence.ActualWidth &&
              whyValue.ActualHeight > whyValue.LineHeight * 2,
            "Below 560px inner width evidence stacks each label above its value and lets long text wrap");
        var codeChipText = LiveDescendants<TextBlock>(evidence).First(block => block.FontFamily.Source.Contains("Cascadia") && block.Text == longPath);
        var codeChip = (Border)VisualTreeHelper.GetParent(codeChipText);
        Check(scroll.ScrollableWidth <= 1.5 &&
              codeChipText.ActualWidth <= codeChip.ActualWidth + 1 &&
              codeChipText.ActualHeight > codeChipText.LineHeight * 2 &&
              codeChipText.FlowDirection == FlowDirection.LeftToRight &&
              codeChip.FlowDirection == FlowDirection.LeftToRight,
            "A very long unbroken Windows path wraps inside its LTR code chip at 560px without widening the report");
        LiveAssertRectangular(frame, allowLiveDot: false, "narrow 560px completed-with-notes");
        frame.Child = null;
    }

    // ───────────────────────── 8. Ten programs in the selector ─────────────────────────

    private static void LiveTenPrograms158Checks()
    {
        var names = Enumerable.Range(1, 10).Select(index => $"Installed Program {index:00}").ToArray();
        var live = new OperationLiveWindow(false, "Polar Batch Deep Removal — live operation", names, null,
            "Polar Batch Deep Removal — live operation", "الإزالة العميقة الجماعية — التنفيذ المباشر",
            motionEnabled: false) { ShowInTaskbar = false };
        var frame = LiveMount(live, 1000, 900);
        Check(live.ProgramTabs.Count == 10 && live.ProgramTabs.All(tab => tab.MinHeight == 44 && tab.Focusable && tab.IsTabStop) &&
              live.OverallLine!.Text == "10 programs: 10 waiting" &&
              live.ContentScroll.ScrollableWidth <= 1,
            "Ten selected programs all appear as keyboard-focusable 44px rectangular tabs that wrap without horizontal overflow");
        live.SelectProgram(9);
        Pump();
        LiveRelayout(live, frame);
        Check(live.SelectedProgramIndex == 9 && live.CurrentView!.Name == "Installed Program 10" &&
              live.ProgramTabs.Count == 10 && live.ContentScroll.ScrollableWidth <= 1,
            "Selecting the tenth program shows its view and keeps the selector within the column");
        LiveAssertRectangular(frame, allowLiveDot: false, "ten programs");
        frame.Child = null;
    }

    // ───────────────────────── 9. All themes, contrasts, live switch ─────────────────────────

    private static void LiveTheme158Checks()
    {
        var picker = (ComboBox)main.FindName("ThemePicker");
        string[] themes = ThemeCatalog.All.Keys.ToArray();
        Check(themes.Length == 16 && themes.Length == ThemeCatalog.All.Count,
            "theme catalog exposes all 16 themes for the Deep Uninstall matrix");

        var live = new OperationLiveWindow(false, "Removal operation — " + LiveAppA, new[] { LiveAppA }, null,
            "Removal operation — " + LiveAppA, LiveArabicTitle, motionEnabled: false) { ShowInTaskbar = false };
        live.StartProgram(LiveAppA, 1, 1);
        Pump();
        var layers = live.ThemeBackground.Children.OfType<Rectangle>().ToArray();
        Check(layers.Length == 4 && live.ThemeBackground.FlowDirection == FlowDirection.LeftToRight &&
              live.FontFamily == (FontFamily)app.Resources["InterFont"],
            "Live window background uses the same four ordered theme layers as the main window");

        static double Ratio(Color foreground, Color background) => CalmThemeBrushes.Contrast(foreground, background);
        static double Hue(Color color) => ReleaseNotesPalette.ToHsl(color).H;
        static double HueDistance(double a, double b)
        {
            double d = Math.Abs(((a - b) % 360 + 360) % 360);
            return d > 180 ? 360 - d : d;
        }

        string? previousBase = null;
        foreach (string theme in themes)
        {
            picker.SelectedItem = theme;
            Invoke(main, "Render", true, true);
            Pump();
            var resources = app.Resources;
            var expected = OperationPalette.FromResources(resources);
            var palette = live.Palette;
            Check(palette == expected, $"{theme}: the open live window recomputes its palette from the active theme resources");
            string[] layerKeys = { "WindowThemeBase", "WindowThemeCenter", "WindowThemeTop", "WindowThemeBottom" };
            bool layersMatch = layerKeys.Select((key, index) => SameLiveBrush(layers[index].Fill, resources[key])).All(ok => ok);
            string baseSignature = LiveBrushSignature(layers[0].Fill);
            bool changed = previousBase != null && baseSignature != previousBase;
            Check(layersMatch &&
                  SameLiveBrush(live.Background, resources["ChromeBackground"]) &&
                  SameLiveBrush(live.Foreground, resources["ChromeText"]) &&
                  SameLiveBrush(live.Logo.Source, resources["PolarLogoSmallImage"] as ImageSource) &&
                  palette.Surface == expected.Surface && palette.Accent == expected.Accent,
                $"{theme}: live window theme layers, chrome text and logo follow the theme dynamically");

            var pairs = new (string Name, Color Fg, Color Bg)[]
            {
                ("text/surface", palette.Text, palette.Surface),
                ("text/surface-subtle", palette.Text, palette.SurfaceSubtle),
                ("text/success-tint", palette.Text, palette.SuccessTint),
                ("text/warning-tint", palette.Text, palette.WarningTint),
                ("text/danger-tint", palette.Text, palette.DangerTint),
                ("text/info-tint", palette.Text, palette.InfoTint),
                ("muted/surface", palette.TextMuted, palette.Surface),
                ("muted/surface-subtle", palette.TextMuted, palette.SurfaceSubtle),
                ("faint/surface", palette.TextFaint, palette.Surface),
                ("accent/surface", palette.Accent, palette.Surface),
                ("on-highlight/highlight-fill", palette.OnHighlight, palette.HighlightFill),
                ("success/surface", palette.Success, palette.Surface),
                ("success/success-tint", palette.Success, palette.SuccessTint),
                ("warning/surface", palette.Warning, palette.Surface),
                ("warning/warning-tint", palette.Warning, palette.WarningTint),
                ("danger/surface", palette.Danger, palette.Surface),
                ("danger/danger-tint", palette.Danger, palette.DangerTint),
                ("info/surface", palette.Info, palette.Surface),
                ("info/info-tint", palette.Info, palette.InfoTint),
                ("code/code-background", palette.CodeText, palette.CodeBackground),
                ("text/chip-background", palette.Text, palette.ChipBackground),
                ("muted/chip-background", palette.TextMuted, palette.ChipBackground)
            };
            var worst = pairs.Select(pair => (pair.Name, Ratio: Ratio(pair.Fg, pair.Bg)))
                .OrderBy(item => item.Ratio).First();
            Check(pairs.All(pair => Ratio(pair.Fg, pair.Bg) >= 4.5),
                $"{theme}: every status, text and code pair clears WCAG AA 4.5:1 (worst {worst.Ratio:F2} on {worst.Name})");

            double successH = Hue(palette.Success), warningH = Hue(palette.Warning), dangerH = Hue(palette.Danger),
                   infoH = Hue(palette.Info), accentH = Hue(palette.Accent);
            Check(ReleaseNotesPalette.ToHsl(palette.Success).S >= 0.20 &&
                  ReleaseNotesPalette.ToHsl(palette.Warning).S >= 0.20 &&
                  ReleaseNotesPalette.ToHsl(palette.Danger).S >= 0.20 &&
                  ReleaseNotesPalette.ToHsl(palette.Info).S >= 0.20 &&
                  HueDistance(successH, warningH) >= 24 && HueDistance(successH, dangerH) >= 24 &&
                  HueDistance(warningH, dangerH) >= 20 &&
                  HueDistance(infoH, successH) >= 24 && HueDistance(infoH, warningH) >= 24 &&
                  HueDistance(infoH, dangerH) >= 24,
                $"{theme}: success, warning, danger and info stay chromatic and hue-distinct even when the theme logs are achromatic");
            Check(palette.SuccessTint != palette.Surface && palette.WarningTint != palette.Surface &&
                  palette.DangerTint != palette.Surface && palette.InfoTint != palette.Surface &&
                  palette.AccentTint != palette.Surface,
                $"{theme}: status labels sit on visible ~14% tone tints over the surface");
            if (previousBase != null && theme is "Purple" or "Espresso" or "White")
                Check(changed, $"{theme}: live window switches visibly to the new theme without being recreated");
            previousBase = baseSignature;
        }

        picker.SelectedItem = ThemeCatalog.DefaultTheme;
        Invoke(main, "Render", true, true);
        Pump();
        var defaultBase = LiveBrushSignature(layers[0].Fill);
        picker.SelectedItem = "Espresso";
        Invoke(main, "Render", true, true);
        Pump();
        Check(LiveBrushSignature(layers[0].Fill) != defaultBase &&
              SameLiveBrush(layers[0].Fill, app.Resources["WindowThemeBase"]) &&
              live.Palette == OperationPalette.FromResources(app.Resources),
            "An open live window switches its layered background and palette dynamically when the theme changes");
        picker.SelectedItem = ThemeCatalog.DefaultTheme;
        Invoke(main, "Render", true, true);
        Pump();
        Check(live.Palette == OperationPalette.FromResources(app.Resources),
            "Switching back to the default theme restores the live window palette");
    }

    private static bool SameLiveBrush(object? actual, object? expected)
    {
        if (actual is Brush actualBrush && expected is Brush expectedBrush)
        {
            if (ReferenceEquals(actualBrush, expectedBrush)) return true;
            return LiveBrushSignature(actualBrush) == LiveBrushSignature(expectedBrush);
        }
        if (actual is ImageSource actualImage && expected is ImageSource expectedImage)
        {
            if (ReferenceEquals(actualImage, expectedImage)) return true;
            if (actualImage is BitmapSource a && expectedImage is BitmapSource b)
            {
                try
                {
                    var encoderA = new PngBitmapEncoder(); encoderA.Frames.Add(BitmapFrame.Create(a));
                    var encoderB = new PngBitmapEncoder(); encoderB.Frames.Add(BitmapFrame.Create(b));
                    using var streamA = new MemoryStream(); encoderA.Save(streamA);
                    using var streamB = new MemoryStream(); encoderB.Save(streamB);
                    return streamA.ToArray().AsSpan().SequenceEqual(streamB.ToArray());
                }
                catch
                {
                    return false;
                }
            }
            return false;
        }
        return Equals(actual, expected);
    }

    private static string LiveBrushSignature(Brush? brush) => brush switch
    {
        SolidColorBrush solid => $"solid:{solid.Color}",
        LinearGradientBrush linear => $"linear:{linear.StartPoint};{linear.EndPoint};" +
            string.Join(",", linear.GradientStops.Select(stop => $"{stop.Offset}:{stop.Color}")),
        RadialGradientBrush radial => $"radial:{radial.Center};{radial.GradientOrigin};{radial.RadiusX};{radial.RadiusY};" +
            string.Join(",", radial.GradientStops.Select(stop => $"{stop.Offset}:{stop.Color}")),
        null => "null",
        _ => brush.GetType().Name
    };

    // ───────────────────────── 10. Evidence parser unit checks (12 themes × AR/EN screenshots) ─────────────────────────

    private static void CaptureLive158Screenshots()
    {
        string evidence = IOPath.Combine(project, "Build", "Validation", "DeepUninstall158Evidence", "Operation");
        Directory.CreateDirectory(evidence);
        var picker = (ComboBox)main.FindName("ThemePicker");
        string[] themes = ThemeCatalog.All.Keys.ToArray();
        var produced = new List<string>();

        // Pure view-model checks for labeled-string parsing and permanent notice localization.
        var unlabeled = LiveSnap("op", "App", RemovalStage.ProgramFiles, RemovalStageState.Completed,
            "Scanned 12 folders and removed 4 confirmed cache files.");
        var unlabeledEvidence = EvidenceBuilder.Build(unlabeled, false);
        Check(unlabeledEvidence.Reason.Length == 0 && unlabeledEvidence.Verified.Length == 0 &&
              unlabeledEvidence.NotExamined.Length == 0 &&
              unlabeledEvidence.Details == "Scanned 12 folders and removed 4 confirmed cache files." &&
              unlabeledEvidence.RawLog.Contains("Scanning program files and folders", StringComparison.Ordinal) &&
              unlabeledEvidence.RawLog.Contains("Scanned 12 folders and removed 4 confirmed cache files.", StringComparison.Ordinal),
            "An unlabeled engine message is kept unchanged under Details, with the original English line as the raw log");
        var labeled = LiveSnap("op", "App", RemovalStage.Registry, RemovalStageState.Partial,
            "Why: Key is owned by another product. Verified: The product registration was removed. Not checked: Shared COM classes. Details: HKCU\\Software\\Shared HKEY_LOCAL_MACHINE\\SOFTWARE\\Other %ProgramFiles%\\Other");
        var labeledEvidence = EvidenceBuilder.Build(labeled, false);
        Check(labeledEvidence.Reason == "Key is owned by another product." &&
              labeledEvidence.Verified == "The product registration was removed." &&
              labeledEvidence.NotExamined == "Shared COM classes." &&
              string.IsNullOrWhiteSpace(labeledEvidence.Details) &&
              labeledEvidence.CodeLines.SequenceEqual(new[]
              {
                  @"HKCU\Software\Shared", @"HKEY_LOCAL_MACHINE\SOFTWARE\Other", @"%ProgramFiles%\Other"
              }) && labeledEvidence.RawLog.Contains("Why: Key is owned", StringComparison.Ordinal),
            "A concatenated English labeled engine message is split into reason, verified, not-checked and code lines");
        var labeledArabic = LiveSnap("op", "App", RemovalStage.Registry, RemovalStageState.Partial,
            "السبب: المفتاح مملوك لمنتج آخر. المتحقق منه: أُزيل تسجيل المنتج. غير المفحوص: فئات COM المشتركة. التفاصيل: HKCU\\Software\\Shared");
        var arabicEvidence = EvidenceBuilder.Build(labeledArabic, true);
        Check(arabicEvidence.Reason.Contains("المفتاح مملوك", StringComparison.Ordinal) &&
              arabicEvidence.Verified.Contains("أُزيل تسجيل المنتج", StringComparison.Ordinal) &&
              arabicEvidence.NotExamined.Contains("فئات COM المشتركة", StringComparison.Ordinal) &&
              arabicEvidence.CodeLines.SequenceEqual(new[] { @"HKCU\Software\Shared" }),
            "A concatenated Arabic labeled engine message is split across the same evidence columns and extracts the code line");
        Check(OperationViewBuilder.PermanentNotice(OperationViewBuilder.PERMANENT_LIMITATIONS[0], false) ==
              "Not checked: Services & scheduled tasks - this build has no scanner for them" &&
              OperationViewBuilder.PermanentNotice(OperationViewBuilder.PERMANENT_LIMITATIONS[0], true)
                  .Contains("الخدمات والمهام المجدولة", StringComparison.Ordinal) &&
              OperationViewBuilder.PermanentNotice(OperationViewBuilder.PERMANENT_LIMITATIONS[0], true)
                  .Contains("هذا الإصدار لا يملك فاحصًا لها", StringComparison.Ordinal) &&
              OperationViewBuilder.IsPermanentLimitationMessage("Service and scheduled-task scanning is not supported in this build.") == false &&
              OperationViewBuilder.IsPermanentLimitationMessage(OperationViewBuilder.PERMANENT_LIMITATIONS[0].StageMessage),
            "Permanent services/tasks notice is localized in English and Arabic and recognised by its engine limitation message");

        // Screenshot matrix: every theme x 2 locales x 5 states at 1000x900.
        foreach (bool arabic in new[] { false, true })
        {
            string locale = arabic ? "ar" : "en";
            foreach (string theme in themes)
            {
                picker.SelectedItem = theme;
                Invoke(main, "Render", true, true);
                Pump();
                foreach (string state in new[] { "running", "completed", "completed-with-notes", "failed", "cancelled" })
                {
                    var live = BuildLiveScenario(arabic, state);
                    double width = 1000, height = 900;
                    var frame = LiveMount(live, width, height);
                    if (state == "completed-with-notes")
                    {
                        var scan = live.StageCards.Single(card => card.Stage == RemovalSummaryStage.ScanAndCleanLeftovers);
                        if (scan.Expanded)
                        {
                            var pf = live.CheckRows.FirstOrDefault(row => row.Stage == RemovalStage.ProgramFiles);
                            if (pf != null && !pf.Expanded) { LiveClick(pf.HeaderButton); LiveArrange(frame); }
                        }
                    }
                    var scroll = live.ContentScroll;
                    Check(scroll.ScrollableWidth <= 1.5,
                        $"op-{theme}-{locale}-{state}: no horizontal overflow or clipped content");
                    var bitmap = new RenderTargetBitmap((int)Math.Ceiling(width), (int)Math.Ceiling(height), 96, 96, PixelFormats.Pbgra32);
                    bitmap.Render(frame);
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(bitmap));
                    string file = IOPath.Combine(evidence, $"op-{theme.Replace(" ", "-")}-{locale}-{state}.png");
                    using (var stream = File.Create(file)) encoder.Save(stream);
                    produced.Add(file);
                    frame.Child = null;
                }
            }
        }

        // Narrow (560px) states in the default theme and both locales.
        picker.SelectedItem = ThemeCatalog.DefaultTheme;
        Invoke(main, "Render", true, true);
        Pump();
        foreach (bool arabic in new[] { false, true })
        {
            string locale = arabic ? "ar" : "en";
            var live = BuildLiveScenario(arabic, "completed-with-notes", 560);
            var frame = LiveMount(live, 560, 900);
            var scan = live.StageCards.Single(card => card.Stage == RemovalSummaryStage.ScanAndCleanLeftovers);
            if (scan.Expanded)
            {
                var pf = live.CheckRows.FirstOrDefault(row => row.Stage == RemovalStage.ProgramFiles);
                if (pf != null && !pf.Expanded) { LiveClick(pf.HeaderButton); LiveArrange(frame); }
            }
            Check(live.ContentScroll.ScrollableWidth <= 1.5,
                $"op-narrow-560-{locale}: no horizontal overflow at 560px");
            var bitmap = new RenderTargetBitmap(560, 900, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(frame);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            string file = IOPath.Combine(evidence, $"op-narrow-560-{locale}-completed-with-notes.png");
            using (var stream = File.Create(file)) encoder.Save(stream);
            produced.Add(file);
            frame.Child = null;
        }

        Check(produced.Count == themes.Length * 2 * 5 + 2,
            $"rendered {produced.Count} Deep Uninstall operation screenshots across all {themes.Length} themes x AR/EN states (1000x900) plus 560px narrow states");
    }

    private static OperationLiveWindow BuildLiveScenario(bool arabic, string state, double? narrowWidth = null)
    {
        double width = narrowWidth ?? 1000;
        var info = new InstalledProgram("Paint Studio Pro", "Contoso Studios", "2.4.1",
            SizeKb: 153600, Source: "Microsoft Store", Identifier: "msstore:Contoso.PaintStudioPro_8wekyb3d8bbwe");
        string name = "Paint Studio Pro";
        string englishTitle = "Removal operation — " + name;
        string arabicTitleText = "عملية الإزالة — " + name;
        var live = new OperationLiveWindow(arabic, arabic ? arabicTitleText : englishTitle, new[] { name }, null,
            englishTitle, arabicTitleText, installedPrograms: new[] { info }, motionEnabled: false,
            resolveProgramIcons: false) { ShowInTaskbar = false };
        if (state == "cancelled")
        {
            live = new OperationLiveWindow(arabic, arabic ? "الإزالة العميقة الجماعية — التنفيذ المباشر" : "Polar Batch Deep Removal — live operation",
                new[] { name, arabic ? "تطبيق ثانٍ" : "Second Program", "Third Program" }, null,
                "Polar Batch Deep Removal — live operation", "الإزالة العميقة الجماعية — التنفيذ المباشر",
                installedPrograms: new[] { info }, motionEnabled: false, resolveProgramIcons: false) { ShowInTaskbar = false };
        }
        live.Width = width;
        live.Height = 900;
        live.StartProgram(name, 1, state == "cancelled" ? 3 : 1);
        Pump();
        var reporter = new RemovalOperationReporter(name);
        reporter.Updated += snapshot => live.Update(snapshot);
        string whyEn = "Two leftover items need manual review because they may belong to another application.";
        string whyAr = "عنصران متبقيان يحتاجان إلى مراجعة يدوية لأنهما قد يعودان إلى تطبيق آخر.";
        string verEn = "The installation folder C:\\Program Files\\Sample App was scanned and 3 confirmed cache files were moved to Quarantine.";
        string verAr = "تم فحص مجلد التثبيت C:\\Program Files\\Sample App ونُقلت 3 ملفات مؤقتة مؤكدة إلى الحجر.";
        string notEn = "Shared libraries in C:\\Program Files\\Common Files\\Shared were not removed.";
        string notAr = "لم تُحذف مكتبات DLL المشتركة في C:\\Program Files\\Common Files\\Shared.";
        string techEn = "Details: C:\\Program Files\\Sample App\\shared.dll HKCU\\Software\\SampleApp\\Settings";
        string techAr = "التفاصيل: C:\\Program Files\\Sample App\\shared.dll HKCU\\Software\\SampleApp\\Settings";
        var partial = LiveExBi(whyEn, whyAr, verEn, verAr, notEn, notAr, techEn, techAr);
        var failure = LiveExBi(
            "Access was denied while removing the uninstall registration and application executable.",
            "تم رفض الوصول أثناء حذف تسجيل إلغاء التثبيت وملف التطبيق.",
            "The removal plan and backup registration were prepared before the failure.",
            "تم تجهيز خطة الإزالة ونسخة التسجيل الاحتياطية قبل الفشل.",
            "Files under C:\\Program Files\\Sample App and registry entries were not removed.",
            "لم تُحذف الملفات في C:\\Program Files\\Sample App وإدخالات السجل.",
            "Details: C:\\Program Files\\Sample App\\app.exe HKCU\\Software\\SampleApp",
            "التفاصيل: C:\\Program Files\\Sample App\\app.exe HKCU\\Software\\SampleApp");
        string q = state == "failed" ? "failed" : state == "cancelled" ? "cancelled" : "ok";
        switch (state)
        {
            case "running":
                LiveReport(reporter, live, RemovalStage.Analyzing, RemovalStageState.Completed, "Removal plan prepared", examined: 2, found: 3, processed: 2);
                LiveReport(reporter, live, RemovalStage.OfficialUninstaller, RemovalStageState.Skipped, "Direct removal route; the official uninstaller is not used");
                LiveReport(reporter, live, RemovalStage.DirectRemoval, RemovalStageState.Completed, "Files removed", examined: 3, found: 3, processed: 3);
                LiveReport(reporter, live, RemovalStage.ProgramFiles, RemovalStageState.Running,
                    "Scanning the verified installation folder", examined: 12, found: 5, processed: 3, warnings: 1,
                    progressCurrent: 3, progressTotal: 5);
                return live;
            case "failed":
                LiveReport(reporter, live, RemovalStage.Analyzing, RemovalStageState.Completed, "Removal plan prepared", examined: 2, found: 3, processed: 2);
                LiveReport(reporter, live, RemovalStage.OfficialUninstaller, RemovalStageState.Skipped, "Direct removal route; the official uninstaller is not used");
                LiveReport(reporter, live, RemovalStage.DirectRemoval, RemovalStageState.Failed,
                    "Access denied while removing C:\\Program Files\\Sample App\\app.exe", examined: 2, found: 2, processed: 1,
                    errors: 1, explanation: failure);
                live.FinishProgram(name, BatchItemOutcome.Failed, null,
                    LiveSummary(BatchItemOutcome.Failed, false, warnings: 0, errors: 1));
                live.FinishBatch(arabic ? "فشلت العملية." : "Operation failed.", arabic ? "Operation failed." : "فشلت العملية.");
                return live;
            case "cancelled":
                LiveReport(reporter, live, RemovalStage.Analyzing, RemovalStageState.Completed, "Removal plan prepared", examined: 2, found: 3, processed: 2);
                LiveReport(reporter, live, RemovalStage.OfficialUninstaller, RemovalStageState.Skipped, "Direct removal route; the official uninstaller is not used");
                LiveReport(reporter, live, RemovalStage.DirectRemoval, RemovalStageState.Running, "Removing application files", progressCurrent: 1, progressTotal: 4);
                live.FinishProgram(name, BatchItemOutcome.Manual, "Operation cancelled at the user's request.",
                    new RemovalFinalSummary(BatchItemOutcome.Manual, false, 2, 10, 0, 0, 0, 0, 0,
                        new[] { "Operation cancelled at the user's request." }, "Cancelled before verification.",
                        "Cancelled before verification.", "أُلغيت قبل التحقق."));
                live.FinishBatch(arabic ? "أُلغيت الدفعة بناءً على طلب المستخدم." : "Batch stopped at the user's request.",
                    arabic ? "Batch stopped at the user's request." : "أُلغيت الدفعة بناءً على طلب المستخدم.");
                return live;
            case "completed":
                LiveReport(reporter, live, RemovalStage.Analyzing, RemovalStageState.Completed, "Removal plan prepared", examined: 2, found: 3, processed: 2);
                LiveReport(reporter, live, RemovalStage.OfficialUninstaller, RemovalStageState.Skipped, "Direct removal route; the official uninstaller is not used");
                LiveReport(reporter, live, RemovalStage.DirectRemoval, RemovalStageState.Completed, "Files removed", examined: 3, found: 3, processed: 3);
                LiveReport(reporter, live, RemovalStage.ProgramFiles, RemovalStageState.Completed, "Program files removed", examined: 8, found: 8, processed: 8);
                LiveReport(reporter, live, RemovalStage.AppDataProgramData, RemovalStageState.Completed, "AppData checked", examined: 2, found: 2, processed: 2);
                LiveReport(reporter, live, RemovalStage.Registry, RemovalStageState.Completed, "Registry entries removed", examined: 4, found: 4, processed: 4);
                LiveReport(reporter, live, RemovalStage.ServicesAndTasks, RemovalStageState.Unsupported,
                    "Service and scheduled-task leftover scanning is not supported in this build.");
                LiveReport(reporter, live, RemovalStage.QuarantineOrDelete, RemovalStageState.Completed, "Quarantine completed", examined: 1, found: 1, processed: 1);
                LiveReport(reporter, live, RemovalStage.Verification, RemovalStageState.Completed, "Removal verified", examined: 3, found: 3, processed: 3);
                live.FinishProgram(name, BatchItemOutcome.Succeeded, null, LiveSummary(BatchItemOutcome.Succeeded, true));
                live.FinishBatch(arabic ? "تمت الإزالة والتحقق." : "Removed and verified.", arabic ? "Removed and verified." : "تمت الإزالة والتحقق.");
                return live;
            default:
                LiveReport(reporter, live, RemovalStage.Analyzing, RemovalStageState.Completed, "Removal plan prepared", examined: 2, found: 3, processed: 2);
                LiveReport(reporter, live, RemovalStage.OfficialUninstaller, RemovalStageState.Skipped, "Direct removal route; the official uninstaller is not used");
                LiveReport(reporter, live, RemovalStage.DirectRemoval, RemovalStageState.Completed, "Files removed", examined: 3, found: 3, processed: 3);
                LiveReport(reporter, live, RemovalStage.ProgramFiles, RemovalStageState.Partial,
                    "4 of 6 leftover files were quarantined; 2 were preserved for review",
                    examined: 6, found: 6, processed: 3, warnings: 1, explanation: partial);
                LiveReport(reporter, live, RemovalStage.AppDataProgramData, RemovalStageState.Completed, "AppData checked", examined: 2, found: 2, processed: 2);
                LiveReport(reporter, live, RemovalStage.Registry, RemovalStageState.Completed, "Registry entries checked", examined: 1, found: 1, processed: 1);
                LiveReport(reporter, live, RemovalStage.ServicesAndTasks, RemovalStageState.Unsupported,
                    "Service and scheduled-task leftover scanning is not supported in this build.");
                LiveReport(reporter, live, RemovalStage.QuarantineOrDelete, RemovalStageState.Completed, "Quarantine completed", examined: 1, found: 1, processed: 1);
                live.FinishProgram(name, BatchItemOutcome.Succeeded, null,
                    LiveSummary(BatchItemOutcome.Succeeded, true, warnings: 2, quarantined: 3, protectedSkipped: 2,
                        uncertain: 4,
                        incompleteScans: new[] { "Shared libraries in Common Files were not checked." }));
                live.FinishBatch(arabic ? "اكتملت مع ملاحظات." : "Completed with notes.", arabic ? "Completed with notes." : "اكتملت مع ملاحظات.");
                return live;
        }
    }
}
