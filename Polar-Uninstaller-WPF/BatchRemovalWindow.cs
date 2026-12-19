using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PolarUninstallerWpf.Services;

namespace PolarUninstallerWpf;

/// <summary>
/// One initial confirmation for "Polar Batch Deep Removal". It shows a
/// read-only pre-assessment summary for every selected program. Confirmed
/// leftovers will be processed automatically by the engine; uncertain items
/// are always preserved and protected items are kept. There is no per-item or
/// per-program leftover selection here — only the single initial
/// "Uninstall All Selected" confirmation before the automatic live run.
/// </summary>
public sealed class BatchRemovalWindow : Window
{
    private readonly bool arabic;
    public Dictionary<string, HashSet<string>> ApprovedByProgram { get; } = new(StringComparer.OrdinalIgnoreCase);
    public string SummaryText { get; }
    public IReadOnlyList<DeepAssessmentItem> Assessments { get; }
    public Button UninstallButton { get; }
    public Button CancelButton { get; }
    public IReadOnlyList<DeepReviewItem> ReviewItems { get; }

    public BatchRemovalWindow(bool arabic, IReadOnlyList<DeepAssessmentItem> assessments, bool deep)
    {
        this.arabic = arabic;
        Assessments = assessments;
        ReviewItems = assessments.SelectMany(item => item.Items).ToArray();
        string L(string en, string ar) => BidiText.Localize(arabic, en, ar);
        Title = L("Polar Batch Deep Removal", "الإزالة العميقة الجماعية من Polar");
        Width = 860; Height = 700; MinWidth = 560; MinHeight = 440;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FlowDirection = arabic ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        SetResourceReference(BackgroundProperty, "ChromeBackground");
        SetResourceReference(ForegroundProperty, "ChromeText");
        SetResourceReference(FontFamilyProperty, "InterfaceFont");

        var root = new DockPanel { Margin = new Thickness(20) };
        Content = root;

        var title = new TextBlock { Text = Title, FontSize = 22, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8), TextWrapping = TextWrapping.Wrap };
        DockPanel.SetDock(title, Dock.Top); root.Children.Add(title);

        SummaryText = BuildSummary(arabic, assessments, deep);
        var summary = new TextBlock { Text = SummaryText, TextWrapping = TextWrapping.Wrap, FontSize = 13.5, Margin = new Thickness(0, 0, 0, 6) };
        summary.SetResourceReference(TextBlock.ForegroundProperty, "HomeDimBrush");
        DockPanel.SetDock(summary, Dock.Top); root.Children.Add(summary);
        var automaticNote = new TextBlock
        {
            Text = L(
                "Confirmed and verified leftovers are processed automatically during the live operation. Uncertain and protected items are preserved automatically and never deleted.",
                "تُعالج البقايا المؤكدة والمتحقق منها تلقائيًا أثناء العملية الحية. تُحفظ العناصر غير المؤكدة والمحمية تلقائيًا ولا تُحذف أبدًا."),
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12.5,
            Margin = new Thickness(0, 0, 0, 10)
        };
        automaticNote.SetResourceReference(TextBlock.ForegroundProperty, "HomeDimBrush");
        DockPanel.SetDock(automaticNote, Dock.Top); root.Children.Add(automaticNote);

        var actions = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
        DockPanel.SetDock(actions, Dock.Bottom); root.Children.Add(actions);
        UninstallButton = new Button
        {
            Content = L("Uninstall All Selected", "إلغاء تثبيت كل المحدد"),
            Style = (Style)Application.Current.Resources["ChromeButton"],
            Margin = new Thickness(0, 0, 8, 0),
            MinWidth = 190,
            FontWeight = FontWeights.SemiBold
        };
        UninstallButton.Click += (_, _) =>
        {
            ApprovedByProgram.Clear();
            DialogResult = true;
        };
        actions.Children.Add(UninstallButton);
        CancelButton = new Button
        {
            Content = L("Cancel", "إلغاء"),
            Style = (Style)Application.Current.Resources["ChromeButton"],
            Margin = new Thickness(0, 0, 8, 0)
        };
        CancelButton.Click += (_, _) => DialogResult = false;
        actions.Children.Add(CancelButton);

        var panel = new StackPanel();
        var scroll = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        root.Children.Add(scroll);

        panel.Children.Add(new TextBlock
        {
            Text = L("Per-program deep scan status", "حالة الفحص العميق لكل برنامج"),
            FontWeight = FontWeights.SemiBold, FontSize = 15, Margin = new Thickness(0, 4, 0, 6)
        });
        foreach (var item in assessments)
            panel.Children.Add(BuildProgramCard(item, L));

        panel.Children.Add(new TextBlock
        {
            Text = L("Uncertain and protected items (automatically preserved)", "العناصر غير المؤكدة والمحمية (تُحفظ تلقائيًا)"),
            FontWeight = FontWeights.SemiBold, FontSize = 15, Margin = new Thickness(0, 14, 0, 6), TextWrapping = TextWrapping.Wrap
        });
        var allItems = assessments.SelectMany(item => item.Items).ToArray();
        if (allItems.Length == 0)
        {
            panel.Children.Add(new TextBlock
            {
                Text = L("No uncertain or protected items were found in the pre-removal assessment.", "لم يُعثر على عناصر غير مؤكدة أو محمية في تقييم ما قبل الإزالة."),
                TextWrapping = TextWrapping.Wrap
            });
        }
        foreach (var item in allItems)
        {
            string state = item.NeedsReview
                ? L("Uncertain / needs review — preserved automatically; never deleted without explicit review",
                    "غير مؤكد / يحتاج مراجعة — يُحفظ تلقائيًا؛ لا يُحذف أبدًا دون مراجعة صريحة")
                : L("Protected — kept automatically; cannot be selected",
                    "محمي — يُحفظ تلقائيًا ولا يمكن تحديده");
            string size = item.Bytes > 0 ? " · " + DisplayFormat.Size(item.Bytes, arabic) : "";
            var text = new TextBlock
            {
                Text = $"{item.Category} · {item.ProgramName}{size}\n{item.Path}\n{state}\n{item.Reason}",
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 720,
                FontSize = 12.5
            };
            text.SetResourceReference(TextBlock.ForegroundProperty, "ChromeText");
            var border = new Border
            {
                Child = text,
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12),
                Margin = new Thickness(0, 3, 0, 3),
                Opacity = item.NeedsReview ? 0.92 : 0.78
            };
            border.SetResourceReference(Border.BackgroundProperty, "DialogSurfaceBrush");
            panel.Children.Add(border);
        }

        SourceInitialized += (_, _) =>
        {
            try
            {
                NativeTitleBarService.Apply(this,
                    ((SolidColorBrush)Application.Current.Resources["ChromeBackground"]).Color,
                    ((SolidColorBrush)Application.Current.Resources["ChromeText"]).Color);
            }
            catch (Exception ex) when (ex is InvalidOperationException or InvalidCastException) { }
        };
    }

    private Border BuildProgramCard(DeepAssessmentItem item, Func<string, string, string> L)
    {
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock { Text = item.ProgramName, FontWeight = FontWeights.SemiBold, FontSize = 14, TextWrapping = TextWrapping.Wrap });
        string status = item.Supported
            ? L(
                $"Deep scan: {item.Status} · confirmed leftovers {item.ConfirmedLeftovers} (processed automatically) · needs review {item.NeedsReview} (preserved) · protected {item.Protected}" + (item.Warnings.Count > 0 ? $" · warnings {item.Warnings.Count}" : ""),
                $"الفحص العميق: {LocalizedStatus(item.Status)} · بقايا مؤكدة {DisplayFormat.Isolate(item.ConfirmedLeftovers.ToString())} (تُعالج تلقائيًا) · تحتاج مراجعة {DisplayFormat.Isolate(item.NeedsReview.ToString())} (تُحفظ) · محمية {DisplayFormat.Isolate(item.Protected.ToString())}" + (item.Warnings.Count > 0 ? $" · تحذيرات {DisplayFormat.Isolate(item.Warnings.Count.ToString())}" : ""))
            : L("Skipped: ", "تم تخطيه: ") + item.Explanation;
        var statusText = new TextBlock { Text = status, TextWrapping = TextWrapping.Wrap, FontSize = 12.5, Margin = new Thickness(0, 3, 0, 0) };
        statusText.SetResourceReference(TextBlock.ForegroundProperty, "HomeDimBrush");
        stack.Children.Add(statusText);
        foreach (string warning in item.Warnings.Take(5))
        {
            var warningText = new TextBlock { Text = "! " + warning, TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 2, 0, 0) };
            warningText.SetResourceReference(TextBlock.ForegroundProperty, "ChromeAccent");
            stack.Children.Add(warningText);
        }
        if (item.Warnings.Count > 5)
        {
            var more = new TextBlock { Text = L($"! {item.Warnings.Count - 5} more warning(s)", $"! {item.Warnings.Count - 5} تحذير/تحذيرات أخرى"), FontSize = 12, Margin = new Thickness(0, 2, 0, 0) };
            more.SetResourceReference(TextBlock.ForegroundProperty, "ChromeAccent");
            stack.Children.Add(more);
        }
        var border = new Border { Child = stack, CornerRadius = new CornerRadius(10), Padding = new Thickness(12), Margin = new Thickness(0, 3, 0, 3) };
        border.SetResourceReference(Border.BackgroundProperty, "DialogSurfaceBrush");
        return border;
    }

    private string LocalizedStatus(string status) => arabic
        ? status switch { "Complete" => "مكتمل", "Partial" => "جزئي", "Incomplete" => "غير مكتمل", _ => status }
        : status;

    public static string BuildSummary(bool arabic, IReadOnlyList<DeepAssessmentItem> assessments, bool deep)
    {
        int selected = assessments.Count;
        int confirmed = assessments.Sum(item => item.ConfirmedLeftovers);
        int review = assessments.Sum(item => item.NeedsReview);
        int protectedCount = assessments.Sum(item => item.Protected);
        int warnings = assessments.Sum(item => item.Warnings.Count);
        int partial = assessments.Count(item => item.Supported && item.Partial);
        int unsupported = assessments.Count(item => !item.Supported);
        string N(int value) => arabic ? DisplayFormat.Isolate(DisplayFormat.Number(value)) : DisplayFormat.Number(value);
        if (!arabic)
            return $"Selected programs: {N(selected)} · Deep scan complete: {N(assessments.Count(item => item.Supported && !item.Partial))} · partial/incomplete: {N(partial)} · skipped: {N(unsupported)} · confirmed leftovers: {N(confirmed)} · needs review: {N(review)} · protected: {N(protectedCount)} · warnings: {N(warnings)}";
        return $"البرامج المحددة: {N(selected)} · الفحص العميق مكتمل: {N(assessments.Count(item => item.Supported && !item.Partial))} · جزئي/غير مكتمل: {N(partial)} · متخطى: {N(unsupported)} · البقايا المؤكدة: {N(confirmed)} · تحتاج مراجعة: {N(review)} · محمية: {N(protectedCount)} · تحذيرات: {N(warnings)}";
    }
}
