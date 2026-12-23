using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using PolarUninstallerWpf.Services;
using Path = System.Windows.Shapes.Path;

namespace PolarUninstallerWpf;

/// <summary>
/// The Deep Uninstall process window: a result-first, disclosure-based report
/// of what the removal engine actually did for each selected program. The
/// window only observes real <see cref="RemovalStageSnapshot"/> events and
/// final summaries; it never invents progress, checks or verification.
/// </summary>
public sealed class OperationLiveWindow : Window
{
    private static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas, Courier New");
    private static readonly Dictionary<string, Geometry> Geometries = BuildGeometries();

    public sealed class LiveCheckRow
    {
        public RemovalStage Stage { get; }
        public OperationCheckView View { get; }
        public Button HeaderButton { get; }
        public FrameworkElement Body { get; }
        public FrameworkElement Root { get; }
        public bool Expanded { get; }

        internal LiveCheckRow(RemovalStage stage, OperationCheckView view, Button headerButton,
            FrameworkElement body, FrameworkElement root, bool expanded)
        {
            Stage = stage;
            View = view;
            HeaderButton = headerButton;
            Body = body;
            Root = root;
            Expanded = expanded;
        }
    }

    public sealed class LiveStageCard
    {
        public RemovalSummaryStage Stage { get; }
        public OperationStageView View { get; }
        public Button HeaderButton { get; }
        public FrameworkElement Card { get; }
        public FrameworkElement Body { get; }
        public FrameworkElement Node { get; }
        public bool Expanded { get; }
        public IReadOnlyList<LiveCheckRow> Checks { get; }

        internal LiveStageCard(RemovalSummaryStage stage, OperationStageView view, Button headerButton,
            FrameworkElement card, FrameworkElement body, FrameworkElement node, bool expanded,
            IReadOnlyList<LiveCheckRow> checks)
        {
            Stage = stage;
            View = view;
            HeaderButton = headerButton;
            Card = card;
            Body = body;
            Node = node;
            Expanded = expanded;
            Checks = checks;
        }
    }

    private bool arabic;
    private readonly string? englishTitle;
    private readonly string? arabicTitle;
    private readonly bool motionAllowed;
    private readonly bool resolveProgramIcons;
    private readonly Func<bool>? canCancel;
    private readonly Action? cancelRequested;
    private readonly Func<string, Task<OperationRecheckUpdate?>>? recheckChecks;
    private readonly Func<string, bool>? canRecheck;
    private readonly HashSet<string> recheckingPrograms = new(StringComparer.OrdinalIgnoreCase);
    private bool finished;
    private string? activeProgram;
    private string finalSummaryEnglish = "";
    private string finalSummaryArabic = "";
    private int updateSequence;
    private int selectedIndex;
    private OperationPalette palette;
    private OperationProgramView? currentView;
    private bool compactLedger, compactHero, compactEvidence;
    private bool cancelAvailable;
    private string cancelNote = "";
    private static readonly TimeSpan DefaultAutoCloseDelay = TimeSpan.FromSeconds(4);
    private readonly TimeSpan autoCloseDelay;
    private DispatcherTimer? autoCloseTimer;
    private bool autoClosePending;
    private DateTime autoCloseDeadlineUtc;
    private int autoCloseRemaining;
    private FrameworkElement? autoCloseCountdownHost;
    private TextBlock? autoCloseCountdownText;
    private readonly Window? placementOwner;
    private readonly WindowPlacementSnapshot? ownerPlacement;
    private readonly record struct WindowPlacementSnapshot(WindowState State, Rect Bounds);

    private readonly List<OperationProgramState> programs = new();
    private readonly Dictionary<string, ImageSource> resolvedIcons = new();
    private readonly HashSet<string> iconRequested = new();
    private readonly HashSet<string> expandedStages = new();
    private readonly HashSet<string> expandedChecks = new();
    private readonly HashSet<string> userToggledStages = new();
    private readonly HashSet<string> runningAutoOpened = new();

    private readonly Grid themeBackground;
    private readonly Image logoImage;
    private readonly TextBlock appBarText;
    private readonly Border appBarHost;
    private readonly ScrollViewer scroll;
    private readonly StackPanel contentColumn;
    private readonly Border footerHost;
    private readonly Grid footerInner;

    private TextBlock heroHeadline = new();
    private TextBlock heroSummary = new();
    private Border? heroCard;
    private FrameworkElement? programCard;
    private TextBlock? overallLine;
    private TextBlock? stageBarTitle;
    private TextBlock? stageBarNote;
    private Border? coverageSection;
    private Button? showDetailsButton;
    private Button? expandAllButton;
    private Button? closeButton;
    private Button? copyReportButton;
    private Button? cancelButton;
    private Button? recheckButton;

    private readonly List<Button> programTabs = new();
    private readonly List<Border> stageBarSegments = new();
    private readonly List<Border> heroChipElements = new();
    private readonly List<Ellipse> liveDots = new();
    private readonly List<Border> ledgerCards = new();
    private readonly List<LiveStageCard> stageCards = new();
    private readonly List<LiveCheckRow> checkRows = new();

    // These outlive every rebuild of the report, so the ring never restarts halfway.
    private readonly LampRing ring = new(300, closed: true) { HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock sizeValue = new() { FontSize = 46, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly StackPanel ringHost = new();
    private readonly Grid surface;
    private readonly Dictionary<RemovalSummaryStage, OperationCheckStatus> shownStages = new();
    private int ringProgram = -1;
    private OperationProgramStatus? ringStatus;
    private ImageSource? ringIcon;
    private bool? detailsOpen;

    private bool pendingScrollToTop;
    private string? pendingBringAutomationId;

    public bool IsFinished => finished;
    public bool IsArabic => arabic;
    public bool MotionEnabled => motionAllowed;
    public Grid ThemeBackground => themeBackground;
    public Image Logo => logoImage;
    public ScrollViewer ContentScroll => scroll;
    public FrameworkElement ContentColumn => contentColumn;
    public Border FooterHost => footerHost;
    public OperationPalette Palette => palette;
    public OperationProgramView? CurrentView => currentView;
    public IReadOnlyList<OperationProgramState> ProgramStates => programs;
    public IReadOnlyList<Button> ProgramTabs => programTabs;
    public TextBlock? OverallLine => overallLine;
    public Border? HeroCard => heroCard;
    public TextBlock HeroHeadlineText => heroHeadline;
    public TextBlock HeroSummaryText => heroSummary;
    public IReadOnlyList<Border> HeroChipElements => heroChipElements;
    public IReadOnlyList<Ellipse> LiveDots => liveDots;
    public FrameworkElement? ProgramCardElement => programCard;
    public IReadOnlyList<Border> StageBarSegments => stageBarSegments;
    public TextBlock? StageBarTitleText => stageBarTitle;
    public TextBlock? StageBarNoteText => stageBarNote;
    public IReadOnlyList<Border> LedgerCards => ledgerCards;
    public Border? CoverageSection => coverageSection;
    public Button? ShowDetailsButton => showDetailsButton;
    public Button? ExpandAllButton => expandAllButton;
    public IReadOnlyList<LiveStageCard> StageCards => stageCards;
    public IReadOnlyList<LiveCheckRow> CheckRows => checkRows;
    public Button? CloseButton => closeButton;
    public Button? CopyReportButton => copyReportButton;
    public Button? CancelButton => cancelButton;
    public Button? RecheckButton => recheckButton;
    public bool IsRechecking => recheckingPrograms.Count > 0;
    public bool CanRecheck(string programName) =>
        recheckChecks != null && finished &&
        (recheckingPrograms.Contains(programName) || (canRecheck?.Invoke(programName) ?? true));
    public bool CancelAvailable => cancelAvailable;
    public string CancelNoteText => cancelNote;
    public TimeSpan AutoCloseDelay => autoCloseDelay;
    public bool AutoClosePending => autoClosePending;
    public int AutoCloseRemainingSeconds => autoCloseRemaining;
    public string AutoCloseCountdownText => autoCloseCountdownText?.Text ?? "";
    public bool AutoCloseCountdownVisible => autoCloseCountdownHost is { Visibility: Visibility.Visible };
    public string ReportText { get; private set; } = "";
    public int SelectedProgramIndex => selectedIndex;
    public string HeadingText => heroHeadline.Text;
    public string SummaryText => heroSummary.Text;

    public OperationLiveWindow(bool arabic, string title, IReadOnlyList<string> programNames, Window? owner = null,
        string? englishTitle = null, string? arabicTitle = null,
        IReadOnlyList<InstalledProgram>? installedPrograms = null,
        Func<bool>? canCancel = null, Action? cancelRequested = null,
        bool? motionEnabled = null, bool resolveProgramIcons = true, TimeSpan? autoCloseDelay = null,
        Func<string, Task<OperationRecheckUpdate?>>? recheckChecks = null,
        Func<string, bool>? canRecheck = null)
    {
        this.arabic = arabic;
        this.autoCloseDelay = autoCloseDelay ?? DefaultAutoCloseDelay;
        this.recheckChecks = recheckChecks;
        this.canRecheck = canRecheck;
        this.englishTitle = englishTitle ?? (LooksLikeArabic(title) ? null : title);
        this.arabicTitle = arabicTitle ?? (LooksLikeArabic(title) ? title : null);
        if (string.IsNullOrWhiteSpace(this.englishTitle) && string.IsNullOrWhiteSpace(this.arabicTitle))
            this.englishTitle = title;
        this.canCancel = canCancel;
        this.cancelRequested = cancelRequested;
        this.resolveProgramIcons = resolveProgramIcons;
        motionAllowed = motionEnabled ?? Motion.Enabled;
        palette = OperationPalette.FromResources(Application.Current?.Resources ?? new ResourceDictionary());

        for (int i = 0; i < programNames.Count; i++)
        {
            string name = programNames[i];
            InstalledProgram? info = null;
            if (installedPrograms != null)
            {
                if (i < installedPrograms.Count && string.Equals(installedPrograms[i].Name, name, StringComparison.OrdinalIgnoreCase))
                    info = installedPrograms[i];
                else
                    info = installedPrograms.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
            }
            programs.Add(new OperationProgramState(name, info));
        }
        if (programs.Count == 0) programs.Add(new OperationProgramState(title));

        Title = CustomTitle() ?? L(arabic, "Removal operation", "عملية الإزالة");
        Width = 1000;
        Height = 900;
        MinWidth = 500;
        MinHeight = 420;
        WindowStartupLocation = owner == null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        if (owner != null)
        {
            placementOwner = owner;
            ownerPlacement = CaptureOwnerPlacement(owner);
            Owner = owner;
            // Cover the main window so the removal is the only thing on screen. It stays a normal window: move it, resize it.
            if (owner.WindowState == WindowState.Maximized) WindowState = WindowState.Maximized;
            else if (owner.WindowState == WindowState.Normal && owner.ActualWidth > 0)
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = owner.Left; Top = owner.Top;
                Width = Math.Max(MinWidth, owner.ActualWidth); Height = Math.Max(MinHeight, owner.ActualHeight);
            }
        }
        ShowInTaskbar = false;
        FlowDirection = arabic ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        SetResourceReference(Control.BackgroundProperty, "ChromeBackground");
        SetResourceReference(Control.ForegroundProperty, "ChromeText");
        SetResourceReference(Window.IconProperty, "PolarLogoImage");
        ApplyLanguageFont();

        themeBackground = new Grid { FlowDirection = FlowDirection.LeftToRight, IsHitTestVisible = false };
        foreach (string name in new[] { "WindowThemeBase", "WindowThemeCenter", "WindowThemeTop", "WindowThemeBottom" })
        {
            var layer = new Rectangle();
            layer.SetResourceReference(Shape.FillProperty, name);
            themeBackground.Children.Add(layer);
        }

        var appBarGrid = new Grid { MaxWidth = 920, HorizontalAlignment = HorizontalAlignment.Center };
        appBarGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        appBarGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        logoImage = new Image
        {
            Width = 28, Height = 28,
            VerticalAlignment = VerticalAlignment.Center,
            FlowDirection = FlowDirection.LeftToRight
        };
        logoImage.SetResourceReference(Image.SourceProperty, "PolarLogoSmallImage");
        logoImage.Name = "LivePolarLogo";
        appBarText = new TextBlock
        {
            FontSize = 15.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(10, 0, 0, 0)
        };
        AutomationProperties.SetAutomationId(appBarText, "OpAppBarText");
        var appBarInner = new StackPanel { Orientation = Orientation.Horizontal };
        appBarInner.Children.Add(logoImage);
        appBarInner.Children.Add(appBarText);
        appBarGrid.Children.Add(appBarInner);
        appBarHost = new Border
        {
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(32, 12, 32, 12),
            Background = Brushes.Transparent,
            Child = appBarGrid
        };
        AutomationProperties.SetAutomationId(appBarHost, "OpAppBar");

        contentColumn = new StackPanel
        {
            MaxWidth = 920,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(32, 22, 32, 24)
        };
        scroll = new ScrollViewer
        {
            Content = contentColumn,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Focusable = false,
            Background = Brushes.Transparent,
            Padding = new Thickness(0)
        };
        AutomationProperties.SetAutomationId(scroll, "OpScroll");

        footerInner = new Grid { MaxWidth = 920, HorizontalAlignment = HorizontalAlignment.Center };
        footerHost = new Border
        {
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(32, 12, 32, 12),
            Child = footerInner
        };
        AutomationProperties.SetAutomationId(footerHost, "OpFooter");

        var dock = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(appBarHost, Dock.Top);
        dock.Children.Add(appBarHost);
        DockPanel.SetDock(footerHost, Dock.Bottom);
        dock.Children.Add(footerHost);
        dock.Children.Add(scroll);
        surface = new Grid { Children = { themeBackground, dock } };
        Content = surface;
        ringHost.Children.Add(ring);
        ringHost.Children.Add(sizeValue);
        Loaded += (_, _) => Motion.Enter(scroll, 24, 0, 420);

        SourceInitialized += (_, _) =>
        {
            try
            {
                NativeTitleBarService.Apply(this,
                    ((SolidColorBrush)Application.Current.Resources["ChromeBackground"]).Color,
                    ((SolidColorBrush)Application.Current.Resources["ChromeText"]).Color);
            }
            catch (Exception ex) when (ex is InvalidOperationException or InvalidCastException or KeyNotFoundException)
            {
            }
        };
        Closing += (_, e) =>
        {
            if ((!finished && activeProgram != null) || recheckingPrograms.Count > 0) e.Cancel = true;
        };
        SizeChanged += (_, e) =>
        {
            if (!e.WidthChanged) return;
            double inner = InnerWidth();
            if ((inner < 760) != compactLedger || (inner < 700) != compactHero || (inner < 560) != compactEvidence)
                RefreshView();
        };
        CalmThemeBrushes.Changed += OnThemeChanged;
        Closed += (_, _) =>
        {
            CancelAutoClose();
            CalmThemeBrushes.Changed -= OnThemeChanged;
            RestoreOwnerPlacement();
        };
        PreviewMouseDown += (_, _) => CancelAutoClose();
        PreviewKeyDown += (_, _) => CancelAutoClose();

        RefreshView();
    }

    private static WindowPlacementSnapshot? CaptureOwnerPlacement(Window owner)
    {
        try
        {
            if (owner.Dispatcher.HasShutdownStarted || owner.Dispatcher.HasShutdownFinished) return null;
            WindowState state = owner.WindowState;
            // Capture the restored (normal) bounds for maximized/minimized
            // windows as well, so closing the operation window can put the
            // main window back exactly as it was, without resizing it.
            Rect bounds = state == WindowState.Normal
                ? new Rect(owner.Left, owner.Top, owner.Width, owner.Height)
                : owner.RestoreBounds;
            return new WindowPlacementSnapshot(state, bounds);
        }
        catch (InvalidOperationException) { return null; }
    }

    private void RestoreOwnerPlacement()
    {
        if (placementOwner is not { } owner || ownerPlacement is not { } snapshot) return;
        ApplyOwnerPlacement(owner, snapshot);
        try
        {
            if (owner.Dispatcher.HasShutdownStarted || owner.Dispatcher.HasShutdownFinished) return;
            // WPF can apply a deferred activation/restore step after Closed;
            // verify once more on the dispatcher so the main window keeps its
            // exact pre-operation size and state.
            owner.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => ApplyOwnerPlacement(owner, snapshot)));
        }
        catch (InvalidOperationException) { }
    }

    private static void ApplyOwnerPlacement(Window owner, WindowPlacementSnapshot snapshot)
    {
        try
        {
            if (owner.Dispatcher.HasShutdownStarted || owner.Dispatcher.HasShutdownFinished) return;
            if (PresentationSource.FromVisual(owner) == null) return;
            Rect bounds = snapshot.Bounds;
            bool usable = double.IsFinite(bounds.Left) && double.IsFinite(bounds.Top) &&
                double.IsFinite(bounds.Width) && double.IsFinite(bounds.Height) &&
                bounds.Width > 0 && bounds.Height > 0;
            static bool Differs(Rect current, Rect wanted) =>
                Math.Abs(current.Left - wanted.Left) > 0.5 || Math.Abs(current.Top - wanted.Top) > 0.5 ||
                Math.Abs(current.Width - wanted.Width) > 0.5 || Math.Abs(current.Height - wanted.Height) > 0.5;
            static void SetBounds(Window target, Rect wanted)
            {
                target.Left = wanted.Left;
                target.Top = wanted.Top;
                target.Width = wanted.Width;
                target.Height = wanted.Height;
            }
            switch (snapshot.State)
            {
                case WindowState.Normal:
                    if (owner.WindowState != WindowState.Normal) owner.WindowState = WindowState.Normal;
                    if (usable && Differs(new Rect(owner.Left, owner.Top, owner.Width, owner.Height), bounds))
                        SetBounds(owner, bounds);
                    break;
                case WindowState.Maximized:
                    if (owner.WindowState == WindowState.Maximized)
                    {
                        if (usable && Differs(owner.RestoreBounds, bounds))
                        {
                            owner.WindowState = WindowState.Normal;
                            SetBounds(owner, bounds);
                            owner.WindowState = WindowState.Maximized;
                        }
                    }
                    else if (owner.WindowState == WindowState.Normal)
                    {
                        if (usable && Differs(new Rect(owner.Left, owner.Top, owner.Width, owner.Height), bounds))
                            SetBounds(owner, bounds);
                        owner.WindowState = WindowState.Maximized;
                    }
                    else
                    {
                        owner.WindowState = WindowState.Normal;
                        if (usable) SetBounds(owner, bounds);
                        owner.WindowState = WindowState.Maximized;
                    }
                    break;
                case WindowState.Minimized:
                    if (owner.WindowState != WindowState.Minimized)
                    {
                        if (usable)
                        {
                            owner.WindowState = WindowState.Normal;
                            SetBounds(owner, bounds);
                        }
                        owner.WindowState = WindowState.Minimized;
                    }
                    break;
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or InvalidCastException) { }
    }

    private static Dictionary<string, Geometry> BuildGeometries()
    {
        var map = new Dictionary<string, Geometry>(StringComparer.Ordinal)
        {
            ["check"] = Geometry.Parse("M4.5 12.5 L9.5 17.5 L19.5 6.5"),
            ["x"] = Geometry.Parse("M6 6 L18 18 M18 6 L6 18"),
            ["alert"] = Geometry.Parse("M12 3.5 L21.5 20.5 H2.5 Z M12 9.5 V14.5 M12 17.2 V17.4"),
            ["minus"] = Geometry.Parse("M5.5 12 H18.5"),
            ["shield"] = Geometry.Parse("M12 2.5 L20 5.5 V11.5 C20 16.2 16.8 19.8 12 21.5 C7.2 19.8 4 16.2 4 11.5 V5.5 Z M8.5 11.8 L11 14.3 L15.8 9.2"),
            ["archive"] = Geometry.Parse("M3.5 7.5 H20.5 V11.5 H3.5 Z M5.5 11.5 V20 H18.5 V11.5 M10 14.8 H14"),
            ["package"] = Geometry.Parse("M12 2.5 L20.5 7 V17 L12 21.5 L3.5 17 V7 Z M3.5 7 L12 11.5 L20.5 7 M12 11.5 V21.5"),
            ["chevron"] = Geometry.Parse("M6.5 9.5 L12 15 L17.5 9.5"),
            ["spinner"] = Geometry.Parse("M12 3 A9 9 0 1 1 3.6 9.2"),
            ["pending"] = Geometry.Parse("M6.5 6.5 H17.5 V17.5 H6.5 Z"),
            ["link"] = Geometry.Parse("M9.5 14.5 L14.5 9.5 M11 6.5 L13.5 4 A4.2 4.2 0 0 1 20 10.5 L17.5 13 M13 17.5 L10.5 20 A4.2 4.2 0 0 1 4 13.5 L6.5 11"),
            ["checklist"] = Geometry.Parse("M4 6.5 H20 M4 12 H20 M4 17.5 H20")
        };
        foreach (var geometry in map.Values) geometry.Freeze();
        return map;
    }

    private static bool LooksLikeArabic(string? text) => OperationViewBuilder.ContainsArabic(text);

    private static string L(bool arabic, string english, string arabicText) => arabic ? arabicText : english;

    private static string N(long value) => DisplayFormat.Isolate(DisplayFormat.Number(value));

    private static SolidColorBrush B(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static string StageKey(int program, RemovalSummaryStage stage) => program + ":s:" + stage;
    private static string CheckKey(int program, RemovalSummaryStage stage, RemovalStage check) => program + ":c:" + stage + ":" + check;

    private double InnerWidth()
    {
        // Prefer the fresh outer width: during a live resize SizeChanged fires
        // before the content column has been arranged at its new width, and
        // the compact thresholds must react on the same pass.
        double width = ActualWidth > 1 ? ActualWidth : Width;
        if (double.IsNaN(width) || double.IsInfinity(width) || width <= 1) width = 1000;
        return Math.Clamp(width - 64, 0, 920);
    }

    private Thickness LeadingMargin(double value) => arabic ? new Thickness(0, 0, value, 0) : new Thickness(value, 0, 0, 0);

    private Thickness TrailingGap(double value) => arabic ? new Thickness(value, 0, 0, 0) : new Thickness(0, 0, value, 0);

    private string? CustomTitle() => arabic ? arabicTitle : englishTitle;

    private void ApplyLanguageFont()
    {
        string key = arabic ? "TajawalFont" : "InterFont";
        if (TryFindResource(key) is FontFamily family) FontFamily = family;
        else SetResourceReference(Control.FontFamilyProperty, "InterfaceFont");
    }

    private void OnThemeChanged()
    {
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
        if (Dispatcher.CheckAccess()) RefreshView();
        else Dispatcher.BeginInvoke(new Action(RefreshView));
    }

    private void RunOnUi(Action action)
    {
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
        if (Dispatcher.CheckAccess())
        {
            action();
            return;
        }
        try
        {
            Dispatcher.InvokeAsync(action);
        }
        catch (TaskCanceledException)
        {
        }
    }

    private static string FinalSummaryForLanguage(string english, string arabic, bool useArabic)
    {
        if (useArabic)
        {
            if (!string.IsNullOrWhiteSpace(arabic)) return arabic;
            if (LooksLikeArabic(english)) return english;
            return "اكتملت العملية.";
        }
        if (!string.IsNullOrWhiteSpace(english)) return english;
        if (LooksLikeArabic(arabic)) return "Operation finished.";
        return arabic.Length > 0 ? arabic : "Operation finished.";
    }

    private void StoreFinalSummary(string finalSummary, string? alternateLanguageSummary)
    {
        finalSummary ??= "";
        if (arabic)
        {
            finalSummaryArabic = finalSummary;
            if (alternateLanguageSummary != null) finalSummaryEnglish = alternateLanguageSummary;
            else if (!LooksLikeArabic(finalSummary) && string.IsNullOrWhiteSpace(finalSummaryEnglish))
                finalSummaryEnglish = finalSummary;
        }
        else
        {
            finalSummaryEnglish = finalSummary;
            if (alternateLanguageSummary != null) finalSummaryArabic = alternateLanguageSummary;
            else if (LooksLikeArabic(finalSummary) && string.IsNullOrWhiteSpace(finalSummaryArabic))
                finalSummaryArabic = finalSummary;
        }
    }

    // ───────────────────────── Public control surface ─────────────────────────

    public void SetLanguage(bool value)
    {
        RunOnUi(() =>
        {
            arabic = value;
            ApplyLanguageFont();
            RefreshView();
        });
    }

    public void SelectProgram(int index)
    {
        if (index < 0 || index >= programs.Count || index == selectedIndex) return;
        selectedIndex = index;
        pendingScrollToTop = true;
        RefreshView();
    }

    public void StartProgram(string programName, int index, int total)
    {
        RunOnUi(() =>
        {
            if (finished) return;
            int programIndex = ProgramIndexFor(programName);
            if (programIndex < 0) return;
            var state = programs[programIndex];
            state.Snapshots.Clear();
            state.Sequence.Clear();
            state.Outcome = null;
            state.Detail = null;
            state.Result = null;
            state.Started = true;
            shownStages.Clear();
            ClearExpansionFor(programIndex);
            activeProgram = programName;
            selectedIndex = programIndex;
            pendingScrollToTop = true;
            RefreshView();
        });
    }

    public void Update(RemovalStageSnapshot snapshot)
    {
        RunOnUi(() =>
        {
            if (finished) return;
            int programIndex = ProgramIndexFor(snapshot.ProgramName);
            if (programIndex < 0 && programs.Count == 1) programIndex = 0;
            if (programIndex < 0) return;
            var state = programs[programIndex];
            if (state.Outcome != null) return;
            state.Started = true;
            state.Snapshots[snapshot.Stage] = snapshot;
            state.Sequence[snapshot.Stage] = ++updateSequence;
            if (activeProgram == null) activeProgram = state.Name;
            var stages = OperationViewBuilder.Build(state, programIndex, arabic).Stages;
            ApplyLiveExpansion(programIndex, stages);
            RefreshView();
        });
    }

    public void FinishProgram(string programName, BatchItemOutcome outcome, string? detail = null, RemovalFinalSummary? result = null)
    {
        RunOnUi(() =>
        {
            if (finished) return;
            int programIndex = ProgramIndexFor(programName);
            if (programIndex < 0 && programs.Count == 1) programIndex = 0;
            if (programIndex < 0) return;
            var state = programs[programIndex];
            state.Started = true;
            state.Outcome = outcome;
            state.Detail = detail;
            state.Result = result;
            NormalizeProgram(state);
            ApplyFinishedExpansion(programIndex);
            RefreshView();
        });
    }

    public void FinishBatch(string finalSummary, string? alternateLanguageSummary = null)
    {
        RunOnUi(() =>
        {
            if (finished)
            {
                StoreFinalSummary(finalSummary, alternateLanguageSummary);
                RefreshView();
                return;
            }
            finished = true;
            activeProgram = null;
            StoreFinalSummary(finalSummary, alternateLanguageSummary);
            for (int i = 0; i < programs.Count; i++)
            {
                NormalizeProgram(programs[i]);
                ApplyFinishedExpansion(i);
            }
            bool armedNow = false;
            bool hasRecheckableWarning = recheckChecks != null && programs.Any(program =>
            {
                var built = OperationViewBuilder.Build(program, 0, arabic);
                return built.IsFinished && (built.Ledger.ShowNotCheckedCard || built.Status == OperationProgramStatus.Failed);
            });
            if (IsVisible && autoCloseDelay > TimeSpan.Zero && !autoClosePending && !hasRecheckableWarning)
            {
                autoClosePending = true;
                autoCloseDeadlineUtc = DateTime.UtcNow + autoCloseDelay;
                autoCloseRemaining = Math.Max(1, (int)Math.Ceiling(autoCloseDelay.TotalSeconds));
                armedNow = true;
            }
            RefreshView();
            if (armedNow) StartAutoCloseTimer();
        });
    }

    private async Task RecheckAsync(string programName)
    {
        if (recheckChecks == null || !finished) return;
        if (!recheckingPrograms.Add(programName)) return;
        CancelAutoClose();
        RefreshView();
        OperationRecheckUpdate? update = null;
        try { update = await recheckChecks(programName); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { update = null; }
        RunOnUi(() =>
        {
            recheckingPrograms.Remove(programName);
            if (update != null) ApplyRecheckCore(update);
            RefreshView();
        });
    }

    private void ApplyRecheckCore(OperationRecheckUpdate update)
    {
        int programIndex = ProgramIndexFor(update.ProgramName);
        if (programIndex < 0 && programs.Count == 1) programIndex = 0;
        if (programIndex < 0) return;
        var state = programs[programIndex];
        state.Snapshots.Clear();
        state.Sequence.Clear();
        foreach (var snapshot in update.Snapshots)
        {
            state.Snapshots[snapshot.Stage] = snapshot;
            state.Sequence[snapshot.Stage] = ++updateSequence;
        }
        state.Started = true;
        state.Outcome = update.Outcome;
        state.Detail = update.Detail;
        state.Result = update.Summary;
        ClearExpansionFor(programIndex);
        NormalizeProgram(state);
        detailsOpen = null;
    }

    private void StartAutoCloseTimer()
    {
        autoCloseTimer?.Stop();
        var timer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(100)
        };
        timer.Tick += (_, _) =>
        {
            if (!ReferenceEquals(autoCloseTimer, timer)) return;
            if (!autoClosePending)
            {
                timer.Stop();
                return;
            }
            TimeSpan left = autoCloseDeadlineUtc - DateTime.UtcNow;
            if (left <= TimeSpan.Zero)
            {
                timer.Stop();
                autoCloseTimer = null;
                autoClosePending = false;
                if (IsVisible) Close();
                return;
            }
            int seconds = Math.Max(1, (int)Math.Ceiling(left.TotalSeconds));
            if (seconds != autoCloseRemaining)
            {
                autoCloseRemaining = seconds;
                UpdateAutoCloseCountdown();
            }
        };
        autoCloseTimer = timer;
        timer.Start();
    }

    private void UpdateAutoCloseCountdown()
    {
        if (autoCloseCountdownText != null)
            autoCloseCountdownText.Text = N(autoCloseRemaining);
        if (autoCloseCountdownHost != null)
            AutomationProperties.SetName(autoCloseCountdownHost, AutoCloseCountdownLabel());
    }

    private string AutoCloseCountdownLabel() => L(arabic,
        autoCloseRemaining == 1 ? "The window closes in 1 second" : $"The window closes in {autoCloseRemaining} seconds",
        autoCloseRemaining == 1 ? "تُغلق النافذة خلال ثانية واحدة" : $"تُغلق النافذة خلال {autoCloseRemaining} ثوانٍ");

    private void CancelAutoClose()
    {
        autoCloseTimer?.Stop();
        autoCloseTimer = null;
        bool wasPending = autoClosePending;
        autoClosePending = false;
        if (wasPending && autoCloseCountdownHost != null)
        {
            autoCloseCountdownHost.Visibility = Visibility.Hidden;
            autoCloseCountdownHost = null;
            autoCloseCountdownText = null;
        }
    }

    // ───────────────────────── State helpers ─────────────────────────

    private int ProgramIndexFor(string? name)
    {
        if (string.IsNullOrEmpty(name)) return -1;
        for (int i = 0; i < programs.Count; i++)
            if (string.Equals(programs[i].Name, name, StringComparison.OrdinalIgnoreCase)) return i;
        return -1;
    }

    private void NormalizeProgram(OperationProgramState state)
    {
        if (state.Outcome == null) state.Outcome = BatchItemOutcome.Skipped;
        var outcome = state.Outcome.Value;
        foreach (RemovalStage stage in RemovalStages.Checklist)
        {
            state.Snapshots.TryGetValue(stage, out var value);
            if (value != null && RemovalStageStateInfo.IsTerminal(value.State)) continue;
            RemovalStageState newState;
            string message;
            if (value != null && value.State == RemovalStageState.Running)
            {
                newState = outcome switch
                {
                    BatchItemOutcome.Skipped => RemovalStageState.Skipped,
                    BatchItemOutcome.Failed => RemovalStageState.Failed,
                    _ => RemovalStageState.Incomplete
                };
                message = "Operation ended before this stage reported completion";
            }
            else if (stage == RemovalStage.Completed)
            {
                newState = outcome switch
                {
                    BatchItemOutcome.Succeeded => RemovalStageState.Completed,
                    BatchItemOutcome.Failed => RemovalStageState.Failed,
                    BatchItemOutcome.Skipped => RemovalStageState.Skipped,
                    _ => RemovalStageState.Incomplete
                };
                message = "Operation finished";
            }
            else if (stage == RemovalStage.ServicesAndTasks)
            {
                newState = RemovalStageState.Unsupported;
                message = "Service and scheduled-task leftover scanning is not supported in this build.";
            }
            else
            {
                newState = RemovalStageState.Skipped;
                message = value != null && value.State == RemovalStageState.Pending
                    ? "Stage was still pending when the operation ended"
                    : "Stage was not reported before the operation ended";
            }
            state.Snapshots[stage] = new RemovalStageSnapshot(
                value?.OperationId ?? "", state.Name, stage, newState, message,
                value?.Examined ?? 0, value?.Found ?? 0, value?.Processed ?? 0,
                value?.Errors ?? 0, value?.Warnings ?? 0,
                value?.ProgressCurrent ?? 0, value?.ProgressTotal ?? 0,
                value?.Explanation ?? (RemovalStageStateInfo.NeedsExplanation(newState)
                    ? RemovalStageStateInfo.FallbackExplanation(newState, message) : null));
            state.Sequence[stage] = ++updateSequence;
        }
    }

    private void ClearExpansionFor(int programIndex)
    {
        string prefix = programIndex + ":";
        expandedStages.RemoveWhere(key => key.StartsWith(prefix, StringComparison.Ordinal));
        expandedChecks.RemoveWhere(key => key.StartsWith(prefix, StringComparison.Ordinal));
        userToggledStages.RemoveWhere(key => key.StartsWith(prefix, StringComparison.Ordinal));
        runningAutoOpened.RemoveWhere(key => key.StartsWith(prefix, StringComparison.Ordinal));
    }

    private void ApplyLiveExpansion(int programIndex, IReadOnlyList<OperationStageView> stages)
    {
        foreach (var stage in stages)
        {
            string key = StageKey(programIndex, stage.Stage);
            if (userToggledStages.Contains(key)) continue;
            if (stage.IsPending)
            {
                expandedStages.Remove(key);
                runningAutoOpened.Remove(key);
            }
            else if (stage.IsRunning)
            {
                expandedStages.Add(key);
                runningAutoOpened.Add(key);
            }
            else if (stage.NeedsAttention && runningAutoOpened.Contains(key))
            {
                // A stage that failed or only partially completed while it was
                // the active stage stays open so the reason is visible.
            }
            else if (runningAutoOpened.Remove(key))
            {
                expandedStages.Remove(key);
            }
        }
    }

    private void ApplyFinishedExpansion(int programIndex)
    {
        var state = programs[programIndex];
        var stages = OperationViewBuilder.Build(state, programIndex, arabic).Stages;
        expandedStages.RemoveWhere(key => key.StartsWith(programIndex + ":s:", StringComparison.Ordinal) &&
                                          !userToggledStages.Contains(key));
        foreach (var stage in stages)
        {
            string key = StageKey(programIndex, stage.Stage);
            if (!userToggledStages.Contains(key)) runningAutoOpened.Remove(key);
        }
        var attention = stages.FirstOrDefault(stage => stage.NeedsAttention);
        if (attention != null && attention.Expandable)
        {
            string key = StageKey(programIndex, attention.Stage);
            if (!userToggledStages.Contains(key)) expandedStages.Add(key);
        }
    }

    private void ToggleStage(int programIndex, RemovalSummaryStage stage)
    {
        string key = StageKey(programIndex, stage);
        if (expandedStages.Remove(key))
        {
            string checkPrefix = programIndex + ":c:" + stage + ":";
            expandedChecks.RemoveWhere(item => item.StartsWith(checkPrefix, StringComparison.Ordinal));
        }
        else
        {
            expandedStages.Add(key);
        }
        userToggledStages.Add(key);
        runningAutoOpened.Remove(key);
        RefreshView();
    }

    private void ToggleCheck(int programIndex, RemovalSummaryStage stage, RemovalStage check)
    {
        string key = CheckKey(programIndex, stage, check);
        if (!expandedChecks.Remove(key)) expandedChecks.Add(key);
        RefreshView();
    }

    private void ToggleAllStages()
    {
        if (currentView == null) return;
        int programIndex = currentView.Index;
        var expandable = currentView.Stages.Where(stage => stage.Expandable).ToList();
        bool allExpanded = expandable.Count > 0 &&
            expandable.All(stage => expandedStages.Contains(StageKey(programIndex, stage.Stage)));
        foreach (var stage in expandable)
        {
            string key = StageKey(programIndex, stage.Stage);
            if (allExpanded)
            {
                expandedStages.Remove(key);
                string prefix = programIndex + ":c:" + stage.Stage + ":";
                expandedChecks.RemoveWhere(item => item.StartsWith(prefix, StringComparison.Ordinal));
            }
            else
            {
                expandedStages.Add(key);
            }
            userToggledStages.Add(key);
            runningAutoOpened.Remove(key);
        }
        RefreshView();
    }

    private void ShowCoverageDetails()
    {
        if (currentView == null) return;
        foreach (var target in currentView.Ledger.CoverageTargets)
        {
            var visible = RemovalSummaryStages.StageFor(target);
            var stageView = currentView.Stages.FirstOrDefault(stage => stage.Stage == visible);
            if (stageView == null || stageView.IsPending) continue;
            string stageKey = StageKey(currentView.Index, visible);
            expandedStages.Add(stageKey);
            userToggledStages.Add(stageKey);
            runningAutoOpened.Remove(stageKey);
            expandedChecks.Add(CheckKey(currentView.Index, visible, target));
            pendingBringAutomationId = $"OpCheck_{visible}_{target}";
        }
        RefreshView();
    }

    private void CopyReport()
    {
        try
        {
            Clipboard.SetText(ReportText ?? "");
        }
        catch (Exception ex) when (ex is COMException or ExternalException or InvalidOperationException or ThreadStateException)
        {
        }
    }

    // ───────────────────────── View assembly ─────────────────────────

    private void RefreshView()
    {
        palette = OperationPalette.FromResources(Application.Current?.Resources ?? new ResourceDictionary());
        double inner = InnerWidth();
        compactLedger = inner < 760;
        compactHero = inner < 700;
        compactEvidence = inner < 560;

        double scrollOffset = scroll.VerticalOffset;
        string? focusId = CaptureFocusId();

        RefreshChrome();

        var views = new List<OperationProgramView>(programs.Count);
        for (int i = 0; i < programs.Count; i++)
            views.Add(OperationViewBuilder.Build(programs[i], i, arabic));
        if (selectedIndex < 0 || selectedIndex >= views.Count) selectedIndex = 0;
        currentView = views[selectedIndex];

        programTabs.Clear();
        stageBarSegments.Clear();
        heroChipElements.Clear();
        liveDots.Clear();
        ledgerCards.Clear();
        stageCards.Clear();
        checkRows.Clear();
        overallLine = null;
        heroCard = null;
        programCard = null;
        stageBarTitle = null;
        stageBarNote = null;
        coverageSection = null;
        showDetailsButton = null;
        expandAllButton = null;
        closeButton = null;
        copyReportButton = null;
        cancelButton = null;
        recheckButton = null;
        heroHeadline = new TextBlock();
        heroSummary = new TextBlock();

        contentColumn.Children.Clear();
        if (views.Count > 1)
            contentColumn.Children.Add(BuildProgramSelector(views));
        contentColumn.Children.Add(BuildHero(currentView));
        // Anything that needs attention opens by itself; a clean run stays quiet until asked.
        bool open = detailsOpen ?? (currentView.IsFinished && currentView.Tone is OperationTone.Warning or OperationTone.Danger);
        contentColumn.Children.Add(BuildDetailsToggle(open));
        if (open)
        {
            if (programCard != null) contentColumn.Children.Add(programCard);
            contentColumn.Children.Add(BuildLedgerSection(currentView));
            contentColumn.Children.Add(BuildTimelineSection(currentView));
        }

        BuildFooter(currentView, views);

        var overall = OperationViewBuilder.Overall(views, finished);
        string? batchSummary = finished ? FinalSummaryForLanguage(finalSummaryEnglish, finalSummaryArabic, arabic) : null;
        ReportText = OperationViewBuilder.BuildPlainReport(views, overall, batchSummary, arabic);

        bool bringTop = pendingScrollToTop;
        pendingScrollToTop = false;
        string? bringId = pendingBringAutomationId;
        pendingBringAutomationId = null;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (bringTop) scroll.ScrollToTop();
            else if (scrollOffset > 0) scroll.ScrollToVerticalOffset(scrollOffset);
            if (bringId != null && FindByAutomationId(this, bringId) is FrameworkElement target)
                target.BringIntoView();
            if (focusId != null && FindByAutomationId(this, focusId) is FrameworkElement focusTarget && focusTarget.IsLoaded)
                focusTarget.Focus();
        }), DispatcherPriority.Loaded);
    }

    private string? CaptureFocusId()
    {
        if (Keyboard.FocusedElement is not DependencyObject focused) return null;
        string id = AutomationProperties.GetAutomationId(focused);
        if (!string.IsNullOrEmpty(id)) return id;
        return focused is FrameworkElement element && !string.IsNullOrEmpty(element.Name) ? element.Name : null;
    }

    private static FrameworkElement? FindByAutomationId(DependencyObject root, string id)
    {
        if (root is FrameworkElement element && AutomationProperties.GetAutomationId(element) == id) return element;
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var found = FindByAutomationId(VisualTreeHelper.GetChild(root, i), id);
            if (found != null) return found;
        }
        return null;
    }

    private void RefreshChrome()
    {
        Title = CustomTitle() ?? L(arabic, "Removal operation", "عملية الإزالة");
        FlowDirection = arabic ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        themeBackground.FlowDirection = FlowDirection.LeftToRight;
        logoImage.FlowDirection = FlowDirection.LeftToRight;
        appBarText.Text = L(arabic, "Removal operation", "عملية الإزالة");
        appBarText.Foreground = B(palette.TextMuted);
        appBarText.FlowDirection = arabic ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        appBarText.TextAlignment = arabic ? TextAlignment.Right : TextAlignment.Left;
        appBarHost.BorderBrush = B(palette.Border);
        footerHost.Background = B(palette.Surface);
        footerHost.BorderBrush = B(palette.Border);
    }

    // ───────────────────────── Selector ─────────────────────────

    private FrameworkElement BuildProgramSelector(IReadOnlyList<OperationProgramView> views)
    {
        var section = new StackPanel { Margin = new Thickness(0, 0, 0, 20) };
        var overall = DirectionTextBlock(OperationViewBuilder.MultiProgramSummary(views, finished, arabic),
            14.5, FontWeights.SemiBold, palette.TextMuted, 1.6);
        overall.Margin = new Thickness(0, 0, 0, 10);
        AutomationProperties.SetAutomationId(overall, "OpOverallLine");
        overallLine = overall;
        section.Children.Add(overall);

        var track = new Border
        {
            CornerRadius = UiRadii.TabTrackRadius,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(4),
            Background = B(palette.SurfaceSubtle),
            BorderBrush = B(palette.Border)
        };
        AutomationProperties.SetAutomationId(track, "OpTabs");
        var wrap = new ReleaseNotesWrapPanel { HorizontalGap = 6, VerticalGap = 6 };
        for (int i = 0; i < views.Count; i++)
        {
            var view = views[i];
            bool active = i == selectedIndex;
            Color tone = palette.Tone(view.Tone);
            Color background = active ? palette.HighlightFill : palette.Surface;
            Color foreground = active ? palette.OnHighlight : palette.Text;
            Color iconColor = active ? palette.OnHighlight : tone;
            Color border = active ? palette.HighlightFill : palette.Border;
            Color hoverBackground = active ? palette.HighlightFill : palette.SurfaceSubtle;
            Color hoverBorder = active ? palette.Highlight : palette.BorderStrong;

            var content = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var icon = MakeStatusIcon(view.Status switch
            {
                OperationProgramStatus.Completed => "check",
                OperationProgramStatus.CompletedWithNotes => "alert",
                OperationProgramStatus.Failed => "x",
                OperationProgramStatus.Cancelled => "minus",
                OperationProgramStatus.Skipped => "minus",
                OperationProgramStatus.Running => "spinner",
                _ => "pending"
            }, 15, iconColor);
            content.Children.Add(icon);
            content.Children.Add(new Border { Width = 6 });
            var name = DirectionTextBlock(view.Name, 14, FontWeights.SemiBold, foreground, 1.4);
            name.MaxWidth = 240;
            content.Children.Add(name);
            content.Children.Add(new Border { Width = 8 });
            var shortResult = DirectionTextBlock(view.OutcomeShort, 12.5, FontWeights.Medium, foreground, 1.4);
            content.Children.Add(shortResult);

            int programIndexTab = i;
            var button = MakeButton(content, "OpProgramTab_" + i,
                $"{view.Name} — {view.StatusLabel}", UiRadii.TabButtonRadius, 44,
                new Thickness(14, 8, 14, 8), background, foreground, border,
                hoverBackground, hoverBorder, palette.Accent, () => SelectProgram(programIndexTab),
                stretchContent: false, borderThickness: 1);
            button.MinHeight = 44;
            button.Margin = new Thickness(0);
            button.Padding = new Thickness(14, 8, 14, 8);
            button.HorizontalAlignment = HorizontalAlignment.Left;
            programTabs.Add(button);
            wrap.Children.Add(button);
        }
        track.Child = wrap;
        section.Children.Add(track);
        return section;
    }

    // ───────────────────────── Hero ─────────────────────────

    private FrameworkElement BuildDetailsToggle(bool open)
    {
        string text = open ? L(arabic, "Hide details", "إخفاء التفاصيل") : L(arabic, "Show details", "عرض التفاصيل");
        var label = DirectionTextBlock(text, 14, FontWeights.SemiBold, palette.Text, 1.5);
        var button = MakeButton(label, "OpDetailsToggle", text, UiRadii.ButtonRadius, 44, new Thickness(22, 0, 22, 0),
            palette.Surface, palette.Text, palette.Border, palette.SurfaceSubtle, palette.BorderStrong,
            palette.Accent, () => { detailsOpen = !open; RefreshView(); }, stretchContent: false);
        button.HorizontalAlignment = HorizontalAlignment.Center;
        button.Margin = new Thickness(0, 22, 0, 18);
        return button;
    }

    /// <summary>One quarter of the ring per real stage. Colour means that stage has reported its result.</summary>
    private void UpdateRing(OperationProgramView view)
    {
        ring.SetSegments(view.Stages.Select(stage => stage.Status switch
        {
            OperationCheckStatus.Done => palette.Success,
            OperationCheckStatus.Partial or OperationCheckStatus.Unsupported => palette.Warning,
            OperationCheckStatus.Failed => palette.Danger,
            OperationCheckStatus.NotRequired => palette.TextMuted,
            _ => (Color?)null
        }).ToArray());
        ring.Spin(view.IsRunning);

        resolvedIcons.TryGetValue(view.Name, out var icon);
        if (ringProgram == view.Index && ringStatus == view.Status && ReferenceEquals(ringIcon, icon)) return;
        bool changedNow = ringProgram == view.Index && ringStatus != view.Status;
        ringProgram = view.Index; ringStatus = view.Status; ringIcon = icon;

        var middle = new Grid { Width = 130, Height = 130, FlowDirection = FlowDirection.LeftToRight };
        FrameworkElement picture = icon != null
            ? new Image { Source = icon, Width = 96, Height = 96, Stretch = Stretch.Uniform }
            : MakeIcon("package", 84, palette.Accent, 1.4);
        picture.HorizontalAlignment = HorizontalAlignment.Center;
        picture.VerticalAlignment = VerticalAlignment.Center;
        middle.Children.Add(picture);
        ring.Middle.Content = middle;

        bool removed = view.IsFinished && view.Ledger.Removed;
        if (removed)
        {
            var mark = MakeIcon(view.Tone == OperationTone.Success ? "check" : "alert", 92, palette.Tone(view.Tone), 1.8);
            mark.HorizontalAlignment = HorizontalAlignment.Center;
            mark.VerticalAlignment = VerticalAlignment.Center;
            middle.Children.Add(mark);
            if (changedNow) { Motion.Fade(picture, 0, 0, 320); Motion.Appear(mark, 220, 200); Motion.Pop(mark); }
            else picture.Opacity = 0;
            if (changedNow && view.Tone == OperationTone.Success) Decor.Burst(surface, ring);
        }

        // The engine does not measure reclaimed space, so this is labelled as the program's own registered size.
        long bytes = removed && view.Info?.SizeKb is long kilobytes and > 0 and <= long.MaxValue / 1024 ? kilobytes * 1024 : 0;
        sizeValue.Visibility = bytes > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (bytes > 0)
        {
            void Show(double value) => LocalizedPresentation.SetRuns(sizeValue, DisplayFormat.Size((long)value, arabic));
            if (changedNow) Motion.Count(0, bytes, Show, 1200); else Show(bytes);
        }
    }

    private FrameworkElement BuildHero(OperationProgramView view)
    {
        var hero = new Border { Background = Brushes.Transparent, Padding = new Thickness(0, 4, 0, 0) };
        AutomationProperties.SetAutomationId(hero, "OpHero");
        heroCard = hero;
        BuildProgramCard(view);
        programCard!.Margin = new Thickness(0, 0, 0, 22);

        var column = new StackPanel { MaxWidth = 720, HorizontalAlignment = HorizontalAlignment.Stretch };
        hero.Child = column;
        if (ringHost.Parent is Panel previous) previous.Children.Remove(ringHost);
        column.Children.Add(ringHost);
        sizeValue.Foreground = B(palette.Text);
        UpdateRing(view);
        if (sizeValue.Visibility == Visibility.Visible)
        {
            var sizeLabel = DirectionTextBlock(L(arabic, "size of the program you removed", "حجم البرنامج الذي أُزيل"), 14, FontWeights.Normal, palette.TextMuted, 1.5);
            Centre(sizeLabel);
            column.Children.Add(sizeLabel);
        }

        heroHeadline = DirectionTextBlock(view.Headline, 28, FontWeights.Bold, palette.Text, 1.35);
        heroHeadline.Margin = new Thickness(0, 14, 0, 0);
        AutomationProperties.SetAutomationId(heroHeadline, "OpHeroHeadline");
        Centre(heroHeadline);
        column.Children.Add(heroHeadline);

        heroSummary = BodyText(view.Summary, 15.5, 1.7, palette.TextMuted);
        heroSummary.Margin = new Thickness(0, 6, 0, 0);
        AutomationProperties.SetAutomationId(heroSummary, "OpHeroSummary");
        Centre(heroSummary);
        column.Children.Add(heroSummary);

        if (view.Chips.Count > 0)
        {
            var chipRow = new ReleaseNotesWrapPanel { HorizontalGap = 8, VerticalGap = 8, Margin = new Thickness(0, 14, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
            AutomationProperties.SetAutomationId(chipRow, "OpHeroChips");
            for (int i = 0; i < view.Chips.Count; i++)
            {
                var chip = view.Chips[i];
                var element = MakeChip(chip.Text, palette.Tone(chip.Tone), palette.Tint(chip.Tone), 13, true, chip.Icon,
                    chip.Live ? "OpLiveChip" : "OpHeroChip_" + i, palette.ToneBorder(chip.Tone));
                if (chip.Live) AutomationProperties.SetLiveSetting(element, AutomationLiveSetting.Polite);
                element.Margin = new Thickness(0);
                heroChipElements.Add(element);
                chipRow.Children.Add(element);
            }
            column.Children.Add(chipRow);
        }

        column.Children.Add(BuildStageBar(view));
        return hero;

        static void Centre(TextBlock text) { text.TextAlignment = TextAlignment.Center; text.HorizontalAlignment = HorizontalAlignment.Center; }
    }

    private FrameworkElement BuildStageBar(OperationProgramView view)
    {
        var block = new StackPanel { Margin = new Thickness(0, 20, 0, 0) };
        var segments = new Grid();
        var labels = new Grid();
        int count = view.Stages.Count;
        for (int i = 0; i < count; i++)
        {
            if (i > 0)
            {
                segments.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
                labels.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            }
            segments.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            labels.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }
        AutomationProperties.SetAutomationId(segments, "OpStageBar");
        for (int i = 0; i < count; i++)
        {
            var stage = view.Stages[i];
            int column = i * 2;
            Color segmentColor = stage.Status switch
            {
                OperationCheckStatus.Done => palette.Success,
                OperationCheckStatus.Running => palette.Info,
                OperationCheckStatus.Partial or OperationCheckStatus.Unsupported => palette.Warning,
                OperationCheckStatus.Failed => palette.Danger,
                OperationCheckStatus.NotRequired => palette.TextMuted,
                _ => ReleaseNotesPalette.Mix(palette.SurfaceSubtle, palette.TextMuted, 0.30)
            };
            var segment = new Border
            {
                Height = 8,
                CornerRadius = UiRadii.ProgressSegmentRadius,
                Background = B(segmentColor),
                SnapsToDevicePixels = true
            };
            AutomationProperties.SetAutomationId(segment, "OpStageSegment_" + stage.Stage);
            AutomationProperties.SetName(segment, $"{stage.Title} — {stage.StatusLabel}");
            Grid.SetColumn(segment, column);
            stageBarSegments.Add(segment);
            segments.Children.Add(segment);

            Color iconTone = palette.Tone(stage.Tone);
            var labelStack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(2, 6, 2, 0) };
            var icon = MakeStatusIcon(OperationStatusInfo.IconKey(stage.Status), 24, iconTone);
            icon.HorizontalAlignment = HorizontalAlignment.Center;
            labelStack.Children.Add(icon);
            var shortLabel = new TextBlock
            {
                Text = stage.ShortTitle,
                FontSize = 13,
                FontWeight = FontWeights.Medium,
                Foreground = B(stage.Status == OperationCheckStatus.Pending ? palette.TextMuted : palette.Text),
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 3, 0, 0)
            };
            ApplyDirection(shortLabel, shortLabel.Text, arabic);
            shortLabel.TextAlignment = TextAlignment.Center;
            labelStack.Children.Add(shortLabel);
            // A step lights up once, at the moment its status changes.
            if (shownStages.TryGetValue(stage.Stage, out var before) && before != stage.Status) Motion.Pop(labelStack);
            shownStages[stage.Stage] = stage.Status;
            Grid.SetColumn(labelStack, column);
            labels.Children.Add(labelStack);
        }
        block.Children.Add(labels);

        stageBarTitle = DirectionTextBlock(view.StageBarTitle, 13.5, FontWeights.SemiBold, palette.Text, 1.5);
        stageBarTitle.Margin = new Thickness(0, 14, 0, 0);
        stageBarTitle.HorizontalAlignment = HorizontalAlignment.Center;
        AutomationProperties.SetAutomationId(stageBarTitle, "OpStageBarTitle");
        block.Children.Add(stageBarTitle);
        if (view.StageBarNote.Length > 0)
        {
            stageBarNote = DirectionTextBlock(view.StageBarNote, 12.5, FontWeights.Normal, palette.TextMuted, 1.5);
            stageBarNote.Margin = new Thickness(0, 2, 0, 0);
            stageBarNote.HorizontalAlignment = HorizontalAlignment.Center;
            AutomationProperties.SetAutomationId(stageBarNote, "OpStageBarNote");
            block.Children.Add(stageBarNote);
        }
        return block;
    }

    private FrameworkElement BuildProgramCard(OperationProgramView view)
    {
        var stack = new StackPanel();
        var iconTile = new Border
        {
            Width = 56,
            Height = 56,
            CornerRadius = UiRadii.IconTileRadius,
            Background = B(palette.AccentTint),
            BorderBrush = B(palette.ToneBorder(OperationTone.Info)),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Left
        };
        AutomationProperties.SetAutomationId(iconTile, "OpProgramIcon");
        var iconGrid = new Grid();
        var fallback = MakeIcon("package", 30, palette.Accent, 1.7);
        iconGrid.Children.Add(fallback);
        var image = new Image
        {
            Width = 38,
            Height = 38,
            Stretch = Stretch.Uniform,
            FlowDirection = FlowDirection.LeftToRight,
            Visibility = Visibility.Collapsed
        };
        iconGrid.Children.Add(image);
        iconTile.Child = iconGrid;
        if (view.Info != null)
        {
            if (resolvedIcons.TryGetValue(view.Name, out var cached))
            {
                image.Source = cached;
                image.Visibility = Visibility.Visible;
                fallback.Visibility = Visibility.Collapsed;
            }
            else if (resolveProgramIcons && iconRequested.Add(view.Name))
            {
                RequestIcon(view.Info, view.Name);
            }
        }
        stack.Children.Add(iconTile);

        var name = DirectionTextBlock(view.Name, 17, FontWeights.SemiBold, palette.Text, 1.45);
        name.Margin = new Thickness(0, 12, 0, 0);
        if (arabic) name.TextAlignment = TextAlignment.Right;
        AutomationProperties.SetAutomationId(name, "OpProgramName");
        stack.Children.Add(name);

        if (view.PublisherText.Length > 0)
        {
            var publisher = BodyText(view.PublisherText, 13, 1.6, palette.TextMuted);
            publisher.Margin = new Thickness(0, 3, 0, 0);
            if (arabic) publisher.TextAlignment = TextAlignment.Right;
            AutomationProperties.SetAutomationId(publisher, "OpProgramPublisher");
            stack.Children.Add(publisher);
        }
        if (view.MetaText.Length > 0)
        {
            var meta = BodyText(view.MetaText, 13, 1.6, palette.TextMuted);
            meta.Margin = new Thickness(0, 2, 0, 0);
            if (arabic) meta.TextAlignment = TextAlignment.Right;
            AutomationProperties.SetAutomationId(meta, "OpProgramMeta");
            stack.Children.Add(meta);
        }
        var resultRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 12, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left
        };
        Color tone = palette.Tone(view.Tone);
        var resultIcon = MakeStatusIcon(view.Status switch
        {
            OperationProgramStatus.Completed => "check",
            OperationProgramStatus.CompletedWithNotes => "alert",
            OperationProgramStatus.Failed => "x",
            OperationProgramStatus.Cancelled => "minus",
            OperationProgramStatus.Skipped => "minus",
            OperationProgramStatus.Running => "spinner",
            _ => "pending"
        }, 15, tone);
        resultRow.Children.Add(resultIcon);
        resultRow.Children.Add(new Border { Width = 6 });
        var resultText = DirectionTextBlock(view.StatusLabel, 13, FontWeights.SemiBold, tone, 1.5);
        AutomationProperties.SetAutomationId(resultText, "OpProgramResult");
        resultRow.Children.Add(resultText);
        stack.Children.Add(resultRow);

        var card = new Border
        {
            CornerRadius = UiRadii.CardRadius,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(16),
            Background = B(palette.SurfaceSubtle),
            BorderBrush = B(palette.Border),
            Child = stack
        };
        AutomationProperties.SetAutomationId(card, "OpProgramCard");
        programCard = card;
        return card;
    }

    private void RequestIcon(InstalledProgram info, string programName)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                var icon = await ApplicationIconResolver.ResolveAsync(info, 96, CancellationToken.None, true).ConfigureAwait(false);
                if (icon?.Image == null) return;
                RunOnUi(() =>
                {
                    resolvedIcons[programName] = icon.Image;
                    // Repaint only the icon instances currently on screen.
                    UpdateProgramIcon(programName, icon.Image);
                });
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or NotSupportedException or UnauthorizedAccessException)
            {
            }
        });
    }

    private void UpdateProgramIcon(string programName, ImageSource source)
    {
        if (currentView != null) UpdateRing(currentView);
        if (currentView == null || !string.Equals(currentView.Name, programName, StringComparison.OrdinalIgnoreCase)) return;
        if (programCard == null) return;
        void Walk(DependencyObject node)
        {
            if (node is Image image && image.Width == 38 && image.Height == 38)
            {
                image.Source = source;
                image.Visibility = Visibility.Visible;
                if (VisualTreeHelper.GetParent(node) is Grid grid && grid.Children.Count > 0 && grid.Children[0] is Path fallback)
                    fallback.Visibility = Visibility.Collapsed;
            }
            int count = VisualTreeHelper.GetChildrenCount(node);
            for (int i = 0; i < count; i++) Walk(VisualTreeHelper.GetChild(node, i));
        }
        Walk(programCard);
    }

    // ───────────────────────── Ledger ("The bottom line") ─────────────────────────

    private FrameworkElement BuildLedgerSection(OperationProgramView view)
    {
        var ledger = view.Ledger;
        var section = new StackPanel { Margin = new Thickness(0, 26, 0, 0) };
        AutomationProperties.SetAutomationId(section, "OpLedger");
        var title = DirectionTextBlock(L(arabic, "The bottom line", "الخلاصة"), 22, FontWeights.Bold, palette.Text, 1.4);
        AutomationProperties.SetAutomationId(title, "OpLedgerTitle");
        section.Children.Add(title);
        var subtitle = BodyText(L(arabic,
            "What was actually done, what was preserved, and what was not checked.",
            "ما تم إنجازه فعليًا، وما حُفظ، وما لم يُفحص."), 14, 1.6, palette.TextMuted);
        subtitle.Margin = new Thickness(0, 4, 0, 0);
        section.Children.Add(subtitle);

        // A finished program with a yellow or red warning gets one visible
        // action directly inside that warning card to re-run the checks that
        // did not finish. It is shown only when a real recheck handler exists
        // for this program.
        (string Text, Action OnClick, bool Enabled)? warningRecheckAction = null;
        (string Text, Action OnClick, bool Enabled)? failedRecheckAction = null;
        bool recheckInProgress = recheckingPrograms.Count > 0;
        bool canOfferRecheck = finished && view.IsFinished && recheckChecks != null &&
            (recheckInProgress || CanRecheck(view.Name));
        if (canOfferRecheck)
        {
            bool busy = recheckingPrograms.Contains(view.Name);
            string label = busy
                ? L(arabic, "Re-running checks…", "جارٍ إعادة تشغيل الفحوص…")
                : L(arabic, "Re-run checks", "إعادة تشغيل الفحوص");
            var action = ((string Text, Action OnClick, bool Enabled)?)(label, () =>
            {
                if (!recheckingPrograms.Contains(view.Name)) _ = RecheckAsync(view.Name);
            }, !recheckInProgress);
            if (ledger.ShowNotCheckedCard) warningRecheckAction = action;
            else if (view.Status == OperationProgramStatus.Failed) failedRecheckAction = action;
        }

        var removed = BuildLedgerCard("OpLedgerRemoved", ledger.RemovedLabel, ledger.RemovedTone,
            ledger.Removed ? "check" : view.Status == OperationProgramStatus.Failed ? "x"
                : view.Status is OperationProgramStatus.Running or OperationProgramStatus.Queued ? "pending" : "alert",
            ledger.RemovedHeading, ledger.RemovedBody,
            new[]
            {
                (ledger.RemovedStat1Label, ledger.RemovedStat1Value),
                (ledger.RemovedStat2Label, ledger.RemovedStat2Value)
            }, null, failedRecheckAction);

        var preserved = BuildLedgerCard("OpLedgerPreserved", ledger.PreservedLabel, OperationTone.Info, "shield",
            ledger.PreservedHeading, ledger.PreservedBody,
            new[]
            {
                (ledger.QuarantinedLabel, DisplayFormat.Number(ledger.Quarantined)),
                (ledger.ProtectedLabel, DisplayFormat.Number(ledger.ProtectedSkipped)),
                (ledger.UncertainLabel, DisplayFormat.Number(ledger.UncertainPreserved))
            }, null);

        Border? notChecked = ledger.ShowNotCheckedCard
            ? BuildLedgerCard("OpLedgerNotChecked", ledger.NotCheckedLabel, OperationTone.Warning, "alert",
                ledger.NotCheckedHeading, ledger.NotCheckedBody,
                new[] { (ledger.NotCheckedStatLabel, ledger.NotCheckedStatValue) }, ledger.NotCheckedItems,
                warningRecheckAction)
            : null;

        var cards = new List<Border> { removed, preserved };
        if (notChecked != null) cards.Add(notChecked);
        ledgerCards.AddRange(cards);

        var grid = new Grid { Margin = new Thickness(0, 14, 0, 0) };
        if (compactLedger)
        {
            for (int i = 0; i < cards.Count; i++)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                cards[i].Margin = new Thickness(0, i == 0 ? 0 : 12, 0, 0);
                Grid.SetRow(cards[i], i);
                grid.Children.Add(cards[i]);
            }
        }
        else
        {
            for (int i = 0; i < cards.Count; i++)
            {
                if (i > 0)
                {
                    grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
                }
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                Grid.SetColumn(cards[i], i * 2);
                grid.Children.Add(cards[i]);
            }
        }
        section.Children.Add(grid);

        if (ledger.ShowCoverage)
        {
            Color neutral = palette.TextMuted;
            var coverageStack = new StackPanel();
            var headerGrid = new Grid();
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var icon = MakeIcon("checklist", 17, neutral);
            icon.VerticalAlignment = VerticalAlignment.Center;
            icon.Margin = TrailingGap(8);
            Grid.SetColumn(icon, 0);
            headerGrid.Children.Add(icon);
            var label = DirectionTextBlock(ledger.CoverageLabel, 13, FontWeights.SemiBold, neutral, 1.6);
            label.VerticalAlignment = VerticalAlignment.Center;
            AutomationProperties.SetAutomationId(label, "OpCoverageLabel");
            Grid.SetColumn(label, 1);
            headerGrid.Children.Add(label);
            if (ledger.CoverageTargets.Count > 0)
            {
                var linkLabel = new TextBlock
                {
                    Text = L(arabic, "Show details", "اعرض التفاصيل"),
                    FontSize = 13.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = B(palette.Accent),
                    TextDecorations = TextDecorations.Underline,
                    TextWrapping = TextWrapping.Wrap
                };
                var link = MakeButton(linkLabel, "OpShowDetailsLink",
                    L(arabic, "Show details of the coverage checks", "اعرض تفاصيل فحوص التغطية"),
                    UiRadii.ButtonRadius, 40, new Thickness(10, 4, 10, 4),
                    Colors.Transparent, palette.Accent, Colors.Transparent, palette.AccentTint, palette.ToneBorder(OperationTone.Info),
                    palette.Accent, ShowCoverageDetails, stretchContent: false, borderThickness: 0);
                link.VerticalAlignment = VerticalAlignment.Center;
                link.Margin = LeadingMargin(12);
                Grid.SetColumn(link, 2);
                headerGrid.Children.Add(link);
                showDetailsButton = link;
            }
            coverageStack.Children.Add(headerGrid);

            var heading = DirectionTextBlock(ledger.CoverageHeading, 15, FontWeights.SemiBold, palette.Text, 1.5);
            heading.Margin = new Thickness(0, 6, 0, 0);
            AutomationProperties.SetAutomationId(heading, "OpCoverageHeading");
            coverageStack.Children.Add(heading);
            var body = BodyText(ledger.CoverageBody, 13, 1.65, palette.TextMuted);
            body.Margin = new Thickness(0, 2, 0, 0);
            coverageStack.Children.Add(body);

            var itemStack = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
            foreach (string item in ledger.CoverageItems)
            {
                var row = new Grid();
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var bulletIcon = MakeIcon("minus", 14, neutral);
                bulletIcon.VerticalAlignment = VerticalAlignment.Top;
                bulletIcon.Margin = new Thickness(0, 4, 0, 0);
                Grid.SetColumn(bulletIcon, 0);
                row.Children.Add(bulletIcon);
                row.Children.Add(new Border { Width = 8 });
                var itemText = BodyText(item, 13, 1.65, palette.Text);
                Grid.SetColumn(itemText, 2);
                row.Children.Add(itemText);
                row.Margin = new Thickness(0, itemStack.Children.Count == 0 ? 0 : 4, 0, 0);
                itemStack.Children.Add(row);
            }
            coverageStack.Children.Add(itemStack);

            var coverage = new Border
            {
                CornerRadius = UiRadii.NoticeRadius,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(16, 12, 16, 12),
                Background = B(palette.SurfaceSubtle),
                BorderBrush = B(palette.Border),
                Margin = new Thickness(0, 14, 0, 0),
                Child = coverageStack
            };
            AutomationProperties.SetAutomationId(coverage, "OpCoverage");
            coverageSection = coverage;
            section.Children.Add(coverage);
        }
        return section;
    }

    private Border BuildLedgerCard(string automationId, string label, OperationTone tone, string iconKind,
        string heading, string body, IReadOnlyList<(string Label, string Value)> stats, IReadOnlyList<string>? bullets,
        (string Text, Action OnClick, bool Enabled)? action = null)
    {
        Color toneColor = palette.Tone(tone);
        Color tint = palette.Tint(tone);
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var top = new StackPanel { Orientation = Orientation.Horizontal };
        var tile = new Border
        {
            Width = 40,
            Height = 40,
            CornerRadius = UiRadii.IconTileRadius,
            Background = B(tint),
            BorderBrush = B(palette.ToneBorder(tone)),
            BorderThickness = new Thickness(1),
            Child = MakeIcon(iconKind, 22, toneColor)
        };
        top.Children.Add(tile);
        top.Children.Add(new Border { Width = 12 });
        var labelText = DirectionTextBlock(label, 12.5, FontWeights.SemiBold, toneColor, 1.5);
        labelText.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetAutomationId(labelText, automationId + "_Label");
        top.Children.Add(labelText);
        Grid.SetRow(top, 0);
        grid.Children.Add(top);

        var headingText = DirectionTextBlock(heading, 18, FontWeights.Bold, palette.Text, 1.45);
        headingText.Margin = new Thickness(0, 12, 0, 0);
        AutomationProperties.SetAutomationId(headingText, automationId + "_Heading");
        Grid.SetRow(headingText, 1);
        grid.Children.Add(headingText);

        var contentStack = new StackPanel();
        var bodyText = BodyText(body, 14.5, 1.75, palette.TextMuted);
        contentStack.Children.Add(bodyText);
        if (bullets != null && bullets.Count > 0)
        {
            var bulletStack = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
            foreach (string item in bullets)
            {
                var row = new Grid();
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var bulletIcon = MakeIcon("minus", 14, toneColor);
                bulletIcon.VerticalAlignment = VerticalAlignment.Top;
                bulletIcon.Margin = new Thickness(0, 4, 0, 0);
                Grid.SetColumn(bulletIcon, 0);
                row.Children.Add(bulletIcon);
                row.Children.Add(new Border { Width = 8 });
                var itemText = BodyText(item, 13.5, 1.65, palette.Text);
                Grid.SetColumn(itemText, 2);
                row.Children.Add(itemText);
                row.Margin = new Thickness(0, bulletStack.Children.Count == 0 ? 0 : 5, 0, 0);
                bulletStack.Children.Add(row);
            }
            contentStack.Children.Add(bulletStack);
        }
        if (action is { } recheckAction)
        {
            var actionLabel = DirectionTextBlock(recheckAction.Text, 14, FontWeights.SemiBold, palette.OnHighlight, 1.5);
            var actionButton = MakeButton(actionLabel, automationId + "_Action", recheckAction.Text,
                UiRadii.ButtonRadius, 42, new Thickness(18, 0, 18, 0),
                palette.HighlightFill, palette.OnHighlight, palette.HighlightFill,
                ReleaseNotesPalette.Mix(palette.HighlightFill, palette.OnHighlight, 0.12), palette.Highlight,
                palette.Accent, recheckAction.OnClick, enabled: recheckAction.Enabled,
                stretchContent: false, borderThickness: 1);
            actionButton.HorizontalAlignment = HorizontalAlignment.Left;
            actionButton.Margin = new Thickness(0, 14, 0, 0);
            AutomationProperties.SetName(actionButton, recheckAction.Text);
            recheckButton = actionButton;
            contentStack.Children.Add(actionButton);
        }
        contentStack.Margin = new Thickness(0, 6, 0, 0);
        Grid.SetRow(contentStack, 2);
        grid.Children.Add(contentStack);

        var statGrid = new Grid { Margin = new Thickness(0, 14, 0, 0) };
        for (int i = 0; i < stats.Count; i++)
        {
            if (i > 0) statGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            statGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var box = new Border
            {
                CornerRadius = UiRadii.RowRadius,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 8, 10, 8),
                Background = B(palette.SurfaceSubtle),
                BorderBrush = B(palette.Border)
            };
            var boxStack = new StackPanel();
            var value = new TextBlock
            {
                Text = stats[i].Value,
                FontSize = 20,
                FontWeight = FontWeights.Bold,
                Foreground = B(palette.Text),
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = arabic ? TextAlignment.Right : TextAlignment.Left,
                FlowDirection = arabic ? FlowDirection.RightToLeft : FlowDirection.LeftToRight
            };
            boxStack.Children.Add(value);
            var boxLabel = BodyText(stats[i].Label, 12, 1.5, palette.TextMuted);
            boxLabel.Margin = new Thickness(0, 2, 0, 0);
            boxStack.Children.Add(boxLabel);
            box.Child = boxStack;
            Grid.SetColumn(box, i * 2);
            statGrid.Children.Add(box);
        }
        Grid.SetRow(statGrid, 4);
        grid.Children.Add(statGrid);

        var card = new Border
        {
            CornerRadius = UiRadii.CardRadius,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(20),
            Background = B(palette.Surface),
            BorderBrush = B(palette.Border),
            Child = grid
        };
        AutomationProperties.SetAutomationId(card, automationId);
        return card;
    }

    // ───────────────────────── Timeline ─────────────────────────

    private FrameworkElement BuildTimelineSection(OperationProgramView view)
    {
        var section = new StackPanel { Margin = new Thickness(0, 28, 0, 4) };
        AutomationProperties.SetAutomationId(section, "OpTimeline");

        var headerGrid = new Grid();
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var headingStack = new StackPanel();
        string headingText = view.IsFinished
            ? L(arabic, "What did the program do?", "ما الذي فعله البرنامج؟")
            : L(arabic, "What is the program doing now?", "ما الذي يفعله البرنامج الآن؟");
        var title = DirectionTextBlock(headingText, 22, FontWeights.Bold, palette.Text, 1.4);
        AutomationProperties.SetAutomationId(title, "OpTimelineTitle");
        headingStack.Children.Add(title);
        var subtitle = BodyText(L(arabic,
            "Each stage shows its outcome first; expand any stage for its purpose, sub-checks and evidence.",
            "كل مرحلة تعرض نتيجتها أولًا؛ وسّع أي مرحلة لرؤية الغرض منها والفحوصات الفرعية والأدلة."),
            14, 1.65, palette.TextMuted);
        subtitle.Margin = new Thickness(0, 4, 0, 0);
        headingStack.Children.Add(subtitle);
        Grid.SetColumn(headingStack, 0);
        headerGrid.Children.Add(headingStack);

        int programIndex = view.Index;
        var expandable = view.Stages.Where(stage => stage.Expandable).ToList();
        bool allExpanded = expandable.Count > 0 &&
            expandable.All(stage => expandedStages.Contains(StageKey(programIndex, stage.Stage)));
        string expandLabel = allExpanded ? L(arabic, "Collapse all", "طي الكل") : L(arabic, "Expand all", "توسيع الكل");
        var expandContent = DirectionTextBlock(expandLabel, 13.5, FontWeights.SemiBold, palette.Text, 1.5);
        var expandButton = MakeButton(expandContent, "OpExpandAll",
            allExpanded ? L(arabic, "Collapse all stages", "طي كل المراحل") : L(arabic, "Expand all stages", "توسيع كل المراحل"),
            UiRadii.ButtonRadius, 44, new Thickness(16, 0, 16, 0),
            palette.Surface, palette.Text, palette.Border, palette.SurfaceSubtle, palette.BorderStrong,
            palette.Accent, ToggleAllStages, stretchContent: false);
        expandButton.VerticalAlignment = VerticalAlignment.Top;
        expandButton.Margin = LeadingMargin(16);
        expandButton.HorizontalAlignment = arabic ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        expandAllButton = expandButton;
        Grid.SetColumn(expandButton, 1);
        headerGrid.Children.Add(expandButton);
        section.Children.Add(headerGrid);

        var rows = new StackPanel { Margin = new Thickness(0, 16, 0, 0) };
        AutomationProperties.SetAutomationId(rows, "OpTimelineRows");
        for (int i = 0; i < view.Stages.Count; i++)
        {
            bool isLast = i == view.Stages.Count - 1;
            rows.Children.Add(BuildStageRow(view.Index, view.Stages[i], isLast));
        }
        section.Children.Add(rows);
        return section;
    }

    private FrameworkElement BuildStageRow(int programIndex, OperationStageView stage, bool isLast)
    {
        Color tone = palette.Tone(stage.Tone);
        Color tint = palette.Tint(stage.Tone);
        string stageKey = StageKey(programIndex, stage.Stage);
        bool expanded = expandedStages.Contains(stageKey);
        bool expandable = stage.Expandable;

        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // Node column: connector + rounded-square node.
        var nodeColumn = new Grid();
        var connector = new Border
        {
            Width = 2,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Stretch,
            Margin = new Thickness(0, 36, 0, 0),
            Background = B(stage.Status == OperationCheckStatus.Done ? palette.Success : palette.Border),
            Visibility = isLast ? Visibility.Collapsed : Visibility.Visible,
            IsHitTestVisible = false
        };
        AutomationProperties.SetAutomationId(connector, "OpStageConnector_" + stage.Stage);
        nodeColumn.Children.Add(connector);
        var node = new Border
        {
            Width = 44,
            Height = 44,
            CornerRadius = UiRadii.IconTileRadius,
            Background = B(stage.Status == OperationCheckStatus.Pending ? palette.SurfaceSubtle : tint),
            BorderBrush = B(palette.ToneBorder(stage.Tone)),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Child = MakeStatusIcon(OperationStatusInfo.IconKey(stage.Status), 20,
                stage.Status == OperationCheckStatus.Pending ? palette.TextMuted : tone)
        };
        AutomationProperties.SetAutomationId(node, "OpStageNode_" + stage.Stage);
        nodeColumn.Children.Add(node);
        Grid.SetColumn(nodeColumn, 0);
        row.Children.Add(nodeColumn);

        // Card column.
        var cardStack = new StackPanel();
        var headerContent = new Grid();
        headerContent.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerContent.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var headerText = new StackPanel();
        var titleRow = new ReleaseNotesWrapPanel { HorizontalGap = 10, VerticalGap = 6 };
        var stageTitle = DirectionTextBlock(stage.Title, 18, FontWeights.SemiBold, palette.Text, 1.45);
        titleRow.Children.Add(stageTitle);
        titleRow.Children.Add(MakeChip(stage.StatusLabel, tone, tint, 12.5, true,
            OperationStatusInfo.IconKey(stage.Status), "OpStageStatus_" + stage.Stage, palette.ToneBorder(stage.Tone)));
        headerText.Children.Add(titleRow);
        var outcomeText = BodyText(stage.Outcome, 14.5, 1.65, palette.TextMuted);
        outcomeText.Margin = new Thickness(0, 4, 0, 0);
        AutomationProperties.SetAutomationId(outcomeText, "OpStageOutcome_" + stage.Stage);
        headerText.Children.Add(outcomeText);
        Grid.SetColumn(headerText, 0);
        headerContent.Children.Add(headerText);

        if (expandable)
        {
            var chevron = MakeIcon("chevron", 18, palette.TextMuted);
            chevron.RenderTransformOrigin = new Point(0.5, 0.5);
            chevron.RenderTransform = new RotateTransform(expanded ? 180 : 0);
            var chevronBox = new Grid { Width = 24, Height = 24, VerticalAlignment = VerticalAlignment.Center, Margin = LeadingMargin(12) };
            chevronBox.Children.Add(chevron);
            Grid.SetColumn(chevronBox, 1);
            headerContent.Children.Add(chevronBox);
        }

        var header = MakeButton(headerContent, "OpStageHeader_" + stage.Stage,
            $"{stage.Title} — {stage.StatusLabel}. {stage.Outcome}", UiRadii.CardRadius, 44,
            new Thickness(18, 14, 16, 14), Colors.Transparent, palette.Text, Colors.Transparent,
            palette.SurfaceSubtle, palette.Border, palette.Accent, () => ToggleStage(programIndex, stage.Stage),
            enabled: expandable, stretchContent: true, borderThickness: 0);
        AutomationProperties.SetItemStatus(header, expanded ? "Expanded" : "Collapsed");
        cardStack.Children.Add(header);

        LiveStageCard? liveCard = null;
        var checkList = new List<LiveCheckRow>();
        FrameworkElement? body = null;
        if (expanded && expandable)
        {
            body = BuildStageBody(programIndex, stage, checkList);
            cardStack.Children.Add(body);
        }
        // Even when collapsed, keep the check rows discoverable for tests by building them into checkRows on demand.
        var card = new Border
        {
            CornerRadius = UiRadii.CardRadius,
            BorderThickness = new Thickness(1),
            Background = B(palette.Surface),
            BorderBrush = B(stage.NeedsAttention ? palette.ToneBorder(OperationTone.Warning) : palette.Border),
            Child = cardStack,
            Margin = new Thickness(0, 0, 0, isLast ? 0 : 16)
        };
        AutomationProperties.SetAutomationId(card, "OpStageCard_" + stage.Stage);
        liveCard = new LiveStageCard(stage.Stage, stage, header, card, body ?? new Grid(), node, expanded, checkList);
        stageCards.Add(liveCard);
        Grid.SetColumn(card, 1);
        row.Children.Add(card);
        return row;
    }

    private FrameworkElement BuildStageBody(int programIndex, OperationStageView stage, List<LiveCheckRow> checkList)
    {
        var panel = new StackPanel { Margin = new Thickness(18, 0, 18, 16) };
        AutomationProperties.SetAutomationId(panel, "OpStageBody_" + stage.Stage);
        var separator = new Border { Height = 1, Background = B(palette.Border), Margin = new Thickness(0, 0, 0, 14) };
        panel.Children.Add(separator);

        var purposeLabel = DirectionTextBlock(L(arabic, "What this stage does:", "ما تفعله هذه المرحلة:"), 12.5,
            FontWeights.SemiBold, palette.TextMuted, 1.5);
        panel.Children.Add(purposeLabel);
        var purpose = BodyText(stage.Purpose, 14.5, 1.7, palette.Text);
        purpose.Margin = new Thickness(0, 2, 0, 0);
        panel.Children.Add(purpose);

        for (int i = 0; i < stage.Notes.Count; i++)
        {
            var note = stage.Notes[i];
            Color noteColor = note.Tone == OperationTone.Warning ? palette.Warning : palette.TextMuted;
            var noteRow = new Grid { Margin = new Thickness(0, 8, 0, 0) };
            noteRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            noteRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            noteRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var noteIcon = MakeIcon(note.Tone == OperationTone.Warning ? "alert" : "minus", 15, noteColor);
            noteIcon.VerticalAlignment = VerticalAlignment.Top;
            noteIcon.Margin = new Thickness(0, 3, 0, 0);
            Grid.SetColumn(noteIcon, 0);
            noteRow.Children.Add(noteIcon);
            noteRow.Children.Add(new Border { Width = 8 });
            var noteText = BodyText(note.Text, 13.5, 1.65, noteColor);
            Grid.SetColumn(noteText, 2);
            noteRow.Children.Add(noteText);
            AutomationProperties.SetAutomationId(noteRow, $"OpStageNote_{stage.Stage}_{i}");
            panel.Children.Add(noteRow);
        }

        if (!string.IsNullOrEmpty(stage.CodeValue))
        {
            var codeBlock = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
            codeBlock.Children.Add(DirectionTextBlock(stage.CodeLabel ?? L(arabic, "Package ID:", "معرّف الحزمة:"),
                12.5, FontWeights.SemiBold, palette.TextMuted, 1.5));
            var chip = new Border
            {
                CornerRadius = UiRadii.CodeRadius,
                BorderThickness = new Thickness(1),
                Background = B(palette.CodeBackground),
                BorderBrush = B(palette.CodeBorder),
                Padding = new Thickness(10, 6, 10, 6),
                Margin = new Thickness(0, 5, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Left,
                Child = CodeText(stage.CodeValue!, 12.5)
            };
            AutomationProperties.SetAutomationId(chip, "OpStageCodeChip");
            codeBlock.Children.Add(chip);
            panel.Children.Add(codeBlock);
        }

        var checksHeader = DirectionTextBlock(arabic
                ? $"الفحوصات الفرعية ({N(stage.Checks.Count)})"
                : $"Sub-checks ({stage.Checks.Count})",
            13, FontWeights.SemiBold, palette.TextMuted, 1.5);
        checksHeader.Margin = new Thickness(0, 16, 0, 0);
        AutomationProperties.SetAutomationId(checksHeader, "OpChecksHeader_" + stage.Stage);
        panel.Children.Add(checksHeader);

        var checksStack = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        foreach (var check in stage.Checks)
            checksStack.Children.Add(BuildCheckRow(programIndex, stage, check, checkList));
        panel.Children.Add(checksStack);

        if (stage.Numbers.HasAny)
        {
            string numbers = arabic
                ? $"الأرقام: فُحص {N(stage.Numbers.Examined)} · وُجد {N(stage.Numbers.Found)} · عُولج {N(stage.Numbers.Processed)}"
                : $"Numbers: examined {stage.Numbers.Examined} · found {stage.Numbers.Found} · processed {stage.Numbers.Processed}";
            if (stage.Numbers.Errors > 0)
                numbers += arabic ? $" · أخطاء {N(stage.Numbers.Errors)}" : $" · errors {stage.Numbers.Errors}";
            if (stage.Numbers.Warnings > 0)
                numbers += arabic ? $" · تحذيرات {N(stage.Numbers.Warnings)}" : $" · warnings {stage.Numbers.Warnings}";
            var numbersText = DirectionTextBlock(numbers, 13, FontWeights.Normal, palette.TextMuted, 1.6);
            numbersText.Margin = new Thickness(0, 10, 0, 0);
            AutomationProperties.SetAutomationId(numbersText, "OpStageNumbers_" + stage.Stage);
            panel.Children.Add(numbersText);
        }
        return panel;
    }

    private FrameworkElement BuildCheckRow(int programIndex, OperationStageView stage, OperationCheckView check, List<LiveCheckRow> checkList)
    {
        Color tone = palette.Tone(check.Tone);
        Color tint = palette.Tint(check.Tone);
        bool expanded = expandedChecks.Contains(CheckKey(programIndex, stage.Stage, check.Stage));

        var root = new Border
        {
            CornerRadius = UiRadii.RowRadius,
            BorderThickness = new Thickness(1),
            Background = B(palette.SurfaceSubtle),
            BorderBrush = B(palette.Border),
            Margin = new Thickness(0, 0, 0, 8)
        };
        AutomationProperties.SetAutomationId(root, $"OpCheck_{stage.Stage}_{check.Stage}");
        var stack = new StackPanel();

        var content = new Grid();
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var icon = MakeStatusIcon(OperationStatusInfo.IconKey(check.Status), 18,
            check.Status == OperationCheckStatus.Pending ? palette.TextMuted : tone);
        icon.VerticalAlignment = VerticalAlignment.Top;
        icon.Margin = new Thickness(0, 2, 0, 0);
        Grid.SetColumn(icon, 0);
        content.Children.Add(icon);
        content.Children.Add(new Border { Width = 8 });

        var textStack = new StackPanel();
        var title = DirectionTextBlock(check.Title, 14.5, FontWeights.SemiBold, palette.Text, 1.55);
        textStack.Children.Add(title);
        if (check.Summary.Length > 0)
        {
            var summary = BodyText(check.Summary, 13, 1.6, palette.TextMuted);
            summary.Margin = new Thickness(0, 2, 0, 0);
            textStack.Children.Add(summary);
        }
        Grid.SetColumn(textStack, 2);
        content.Children.Add(textStack);

        var statusChip = MakeChip(check.StatusLabel,
            check.Status == OperationCheckStatus.Pending ? palette.TextMuted : tone,
            check.Status == OperationCheckStatus.Pending ? palette.SurfaceSubtle : tint,
            12, false, null, "OpCheckStatus_" + stage.Stage + "_" + check.Stage, palette.Border);
        statusChip.VerticalAlignment = VerticalAlignment.Top;
        statusChip.Margin = LeadingMargin(10);
        Grid.SetColumn(statusChip, 3);
        content.Children.Add(statusChip);

        if (check.Expandable)
        {
            var chevron = MakeIcon("chevron", 16, palette.TextMuted);
            chevron.RenderTransformOrigin = new Point(0.5, 0.5);
            chevron.RenderTransform = new RotateTransform(expanded ? 180 : 0);
            var chevronBox = new Grid { Width = 20, Height = 20, VerticalAlignment = VerticalAlignment.Top, Margin = LeadingMargin(8) };
            chevronBox.Children.Add(chevron);
            Grid.SetColumn(chevronBox, 4);
            content.Children.Add(chevronBox);
        }

        var header = MakeButton(content, $"OpCheckHeader_{stage.Stage}_{check.Stage}",
            $"{check.Title} — {check.StatusLabel}. {check.Summary}", UiRadii.RowRadius, 44,
            new Thickness(14, 10, 12, 10), Colors.Transparent, palette.Text, Colors.Transparent,
            ReleaseNotesPalette.Mix(palette.SurfaceSubtle, palette.Text, 0.04), palette.Border,
            palette.Accent, () => ToggleCheck(programIndex, stage.Stage, check.Stage),
            enabled: check.Expandable, stretchContent: true, borderThickness: 0);
        AutomationProperties.SetItemStatus(header, expanded ? "Expanded" : "Collapsed");
        stack.Children.Add(header);

        FrameworkElement body = new Grid();
        if (expanded && check.Expandable)
        {
            body = BuildEvidence(stage.Stage, check);
            stack.Children.Add(body);
        }
        root.Child = stack;
        var liveRow = new LiveCheckRow(check.Stage, check, header, body, root, expanded);
        checkList.Add(liveRow);
        checkRows.Add(liveRow);
        return root;
    }

    private FrameworkElement BuildEvidence(RemovalSummaryStage stage, OperationCheckView check)
    {
        var ev = check.Evidence;
        var rows = new List<(string Label, Color LabelColor, FrameworkElement Value)>();

        if (ev.HasReason)
            rows.Add((L(arabic, "Why", "السبب"), palette.Info, BodyText(ev.Reason, 14.5, 1.7, palette.Text)));
        if (ev.HasVerified)
            rows.Add((L(arabic, "What we verified", "تحققنا من"), palette.Success, BodyText(ev.Verified, 14.5, 1.7, palette.Text)));
        if (ev.HasNotExamined)
            rows.Add((L(arabic, "Not examined", "لم نفحص"), palette.Warning, BodyText(ev.NotExamined, 14.5, 1.7, palette.Text)));
        if (ev.HasDetails)
        {
            var detailStack = new StackPanel();
            if (ev.Details.Length > 0)
                detailStack.Children.Add(BodyText(ev.Details, 14.5, 1.7, palette.Text));
            for (int i = 0; i < ev.CodeLines.Count; i++)
            {
                var chip = new Border
                {
                    CornerRadius = UiRadii.CodeRadius,
                    BorderThickness = new Thickness(1),
                    Background = B(palette.CodeBackground),
                    BorderBrush = B(palette.CodeBorder),
                    Padding = new Thickness(10, 6, 10, 6),
                    Margin = new Thickness(0, i == 0 && ev.Details.Length == 0 ? 0 : 6, 0, 0),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Child = CodeText(ev.CodeLines[i], 12.5)
                };
                AutomationProperties.SetAutomationId(chip, $"OpEvidenceCode_{stage}_{check.Stage}_{i}");
                detailStack.Children.Add(chip);
            }
            rows.Add((L(arabic, "Details", "التفاصيل"), palette.TextMuted, detailStack));
        }
        if (ev.HasRawLog)
        {
            var rawBorder = new Border
            {
                CornerRadius = UiRadii.CodeRadius,
                BorderThickness = new Thickness(1),
                Background = B(palette.CodeBackground),
                BorderBrush = B(palette.CodeBorder),
                Padding = new Thickness(10, 8, 10, 8),
                Child = CodeText(ev.RawLog, 12.5)
            };
            AutomationProperties.SetAutomationId(rawBorder, $"OpEvidenceRaw_{stage}_{check.Stage}");
            rows.Add((L(arabic, "Original log", "السجل الأصلي"), palette.TextMuted, rawBorder));
        }

        var grid = new Grid();
        if (compactEvidence)
        {
            var stack = new StackPanel();
            for (int i = 0; i < rows.Count; i++)
            {
                var rowStack = new StackPanel { Margin = new Thickness(0, i == 0 ? 0 : 12, 0, 0) };
                rowStack.Children.Add(DirectionTextBlock(rows[i].Label, 12.5, FontWeights.SemiBold, rows[i].LabelColor, 1.5));
                rows[i].Value.Margin = new Thickness(0, 3, 0, 0);
                rowStack.Children.Add(rows[i].Value);
                stack.Children.Add(rowStack);
            }
            grid.Children.Add(stack);
        }
        else
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (int i = 0; i < rows.Count; i++)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var label = DirectionTextBlock(rows[i].Label, 12.5, FontWeights.SemiBold, rows[i].LabelColor, 1.55);
                label.Margin = new Thickness(0, i == 0 ? 0 : 12, 12, 0);
                Grid.SetRow(label, i);
                Grid.SetColumn(label, 0);
                grid.Children.Add(label);
                rows[i].Value.Margin = new Thickness(0, i == 0 ? 0 : 12, 0, 0);
                Grid.SetRow(rows[i].Value, i);
                Grid.SetColumn(rows[i].Value, 1);
                grid.Children.Add(rows[i].Value);
            }
        }

        var evidence = new Border
        {
            CornerRadius = UiRadii.RowRadius,
            BorderThickness = new Thickness(1),
            Background = B(palette.Surface),
            BorderBrush = B(palette.Border),
            Padding = new Thickness(14),
            Margin = new Thickness(14, 0, 14, 12),
            Child = grid
        };
        AutomationProperties.SetAutomationId(evidence, $"OpEvidence_{stage}_{check.Stage}");
        return evidence;
    }

    // ───────────────────────── Footer ─────────────────────────

    private void BuildFooter(OperationProgramView view, IReadOnlyList<OperationProgramView> views)
    {
        footerInner.Children.Clear();
        footerInner.ColumnDefinitions.Clear();
        footerInner.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footerInner.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        autoCloseCountdownHost = null;
        autoCloseCountdownText = null;

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        string noteText;
        if (finished)
        {
            var closeLabel = DirectionTextBlock(L(arabic, "Close", "إغلاق"), 15, FontWeights.SemiBold, palette.OnHighlight, 1.4);
            var close = MakeButton(closeLabel, "OpClose", L(arabic, "Close", "إغلاق"),
                UiRadii.ButtonRadius, 46, new Thickness(26, 0, 26, 0),
                palette.HighlightFill, palette.OnHighlight, palette.HighlightFill,
                ReleaseNotesPalette.Mix(palette.HighlightFill, palette.OnHighlight, 0.10), palette.Highlight,
                palette.Accent, Close, stretchContent: false);
            close.HorizontalAlignment = HorizontalAlignment.Left;
            closeButton = close;
            buttons.Children.Add(close);
            buttons.Children.Add(new Border { Width = 10 });
            if (autoClosePending)
            {
                var countdownLabel = DirectionTextBlock(N(autoCloseRemaining), 14, FontWeights.SemiBold,
                    palette.TextMuted, 1.4);
                countdownLabel.TextAlignment = TextAlignment.Center;
                var countdownHost = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    VerticalAlignment = VerticalAlignment.Center
                };
                var countdown = new Border
                {
                    CornerRadius = UiRadii.ChipRadius,
                    BorderThickness = new Thickness(1),
                    Background = B(palette.SurfaceSubtle),
                    BorderBrush = B(palette.Border),
                    Padding = new Thickness(10, 0, 10, 0),
                    MinWidth = 38,
                    Height = 34,
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = countdownLabel
                };
                AutomationProperties.SetAutomationId(countdown, "OpAutoCloseCountdown");
                AutomationProperties.SetName(countdown, AutoCloseCountdownLabel());
                countdownHost.Children.Add(countdown);
                countdownHost.Children.Add(new Border { Width = 10 });
                autoCloseCountdownHost = countdownHost;
                autoCloseCountdownText = countdownLabel;
                buttons.Children.Add(countdownHost);
            }

            var copyLabel = DirectionTextBlock(L(arabic, "Copy report", "نسخ التقرير"), 14.5, FontWeights.SemiBold, palette.Text, 1.4);
            var copy = MakeButton(copyLabel, "OpCopyReport", L(arabic, "Copy report", "نسخ التقرير"),
                UiRadii.ButtonRadius, 46, new Thickness(20, 0, 20, 0),
                palette.Surface, palette.Text, palette.Border, palette.SurfaceSubtle, palette.BorderStrong,
                palette.Accent, CopyReport, stretchContent: false);
            copy.HorizontalAlignment = HorizontalAlignment.Left;
            copyReportButton = copy;
            buttons.Children.Add(copy);

            noteText = L(arabic,
                "Protected or unconfirmed data is never deleted automatically.",
                "البيانات المحمية أو غير المؤكدة لا تُحذف تلقائيًا.");
            cancelAvailable = false;
            cancelNote = "";
        }
        else
        {
            ComputeCancelState(out bool canStop, out string cancelText);
            cancelAvailable = canStop;
            cancelNote = cancelText;
            var cancelLabel = DirectionTextBlock(L(arabic, "Stop operation", "إيقاف العملية"), 14.5, FontWeights.SemiBold,
                palette.Danger, 1.4);
            var cancel = MakeButton(cancelLabel, "OpCancel", L(arabic, "Stop operation", "إيقاف العملية"),
                UiRadii.ButtonRadius, 46, new Thickness(20, 0, 20, 0),
                palette.Surface, palette.Danger, palette.Danger, palette.DangerTint, palette.Danger,
                palette.Accent, () =>
                {
                    cancelRequested?.Invoke();
                    RefreshView();
                }, enabled: canStop, stretchContent: false);
            cancel.HorizontalAlignment = HorizontalAlignment.Left;
            cancelButton = cancel;
            buttons.Children.Add(cancel);
            noteText = cancelText;
        }

        Grid.SetColumn(buttons, 0);
        footerInner.Children.Add(buttons);

        var note = DirectionTextBlock(noteText, 13.5, FontWeights.Normal, palette.TextMuted, 1.6);
        note.VerticalAlignment = VerticalAlignment.Center;
        note.Margin = LeadingMargin(16);
        AutomationProperties.SetAutomationId(note, finished ? "OpFooterNote" : "OpCancelReason");
        Grid.SetColumn(note, 1);
        footerInner.Children.Add(note);
    }

    private void ComputeCancelState(out bool canStop, out string note)
    {
        bool officialRunning = currentView != null && currentView.Stages.Any(stage =>
            stage.IsRunning && stage.Checks.Any(check => check.Stage == RemovalStage.OfficialUninstaller &&
                                                        check.Status == OperationCheckStatus.Running));
        bool allowed = false;
        if (cancelRequested != null && !officialRunning)
        {
            try
            {
                allowed = canCancel == null || canCancel();
            }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
            {
                allowed = false;
            }
        }
        canStop = allowed;
        if (cancelRequested == null)
            note = L(arabic, "Stopping is not available at this stage.", "الإيقاف غير متاح في هذه المرحلة.");
        else if (allowed)
            note = L(arabic, "You can stop the operation during the leftover scan.", "يمكنك إيقاف العملية أثناء فحص المخلفات.");
        else if (officialRunning)
            note = L(arabic, "The official uninstaller cannot be stopped from here; you can stop during the leftover scan.",
                "لا يمكن إيقاف المزيل الرسمي من هنا؛ يمكنك إيقاف العملية أثناء فحص المخلفات.");
        else
            note = L(arabic, "Stopping is unavailable right now; you can stop during the leftover scan.",
                "الإيقاف غير متاح الآن؛ يمكنك إيقاف العملية أثناء فحص المخلفات.");
    }

    // ───────────────────────── UI building blocks ─────────────────────────

    private Path MakeStatusIcon(string kind, double size, Color color)
    {
        var icon = MakeIcon(kind, size, color, kind == "check" ? 2.1 : 1.9);
        if (kind == "spinner" && motionAllowed)
        {
            var rotate = new RotateTransform();
            icon.RenderTransformOrigin = new Point(0.5, 0.5);
            icon.RenderTransform = rotate;
            rotate.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(900))
            {
                RepeatBehavior = RepeatBehavior.Forever
            });
        }
        return icon;
    }

    private static Path MakeIcon(string kind, double size, Color color, double thickness = 1.9)
    {
        Geometry geometry = Geometries.TryGetValue(kind, out var found) ? found : Geometries["pending"];
        return new Path
        {
            Data = geometry,
            Width = size,
            Height = size,
            Stroke = B(color),
            StrokeThickness = thickness,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            Fill = Brushes.Transparent,
            Stretch = Stretch.Uniform,
            // WPF mirrors vector shapes under RightToLeft; icons are not
            // directional text, so keep their geometry unmirrored in Arabic.
            FlowDirection = FlowDirection.LeftToRight,
            SnapsToDevicePixels = true,
            IsHitTestVisible = false,
            Focusable = false,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
    }

    private Border MakeChip(string text, Color tone, Color tint, double fontSize, bool showIcon, string? iconKind,
        string automationId, Color border)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        if (showIcon && !string.IsNullOrEmpty(iconKind))
        {
            content.Children.Add(MakeStatusIcon(iconKind!, fontSize + 1.5, tone));
            content.Children.Add(new Border { Width = 5 });
        }
        var label = DirectionTextBlock(text, fontSize, FontWeights.SemiBold, tone, 1.5);
        content.Children.Add(label);
        var chip = new Border
        {
            CornerRadius = UiRadii.ChipRadius,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(9, 4, 9, 4),
            Background = B(tint),
            BorderBrush = B(border),
            Child = content,
            VerticalAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetAutomationId(chip, automationId);
        return chip;
    }

    private Button MakeButton(UIElement content, string automationId, string accessibleName, CornerRadius radius,
        double minHeight, Thickness padding, Color background, Color foreground, Color border,
        Color hoverBackground, Color hoverBorder, Color focusColor, Action? onClick,
        bool enabled = true, bool stretchContent = false, double borderThickness = 1)
    {
        double focusRadius = Math.Max(radius.TopLeft, radius.BottomRight);
        var button = new Button
        {
            Content = content,
            Padding = padding,
            MinHeight = minHeight,
            Background = B(background),
            Foreground = B(foreground),
            BorderBrush = B(border),
            BorderThickness = new Thickness(borderThickness),
            Focusable = true,
            IsTabStop = true,
            FocusVisualStyle = null,
            Cursor = Cursors.Hand,
            IsEnabled = enabled,
            HorizontalAlignment = stretchContent ? HorizontalAlignment.Stretch : HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalContentAlignment = stretchContent ? HorizontalAlignment.Stretch : HorizontalAlignment.Center
        };

        var template = new ControlTemplate(typeof(Button));
        var root = new FrameworkElementFactory(typeof(Grid));
        var chrome = new FrameworkElementFactory(typeof(Border), "Chrome");
        chrome.SetValue(Border.BackgroundProperty, B(background));
        chrome.SetValue(Border.BorderBrushProperty, B(border));
        chrome.SetValue(Border.BorderThicknessProperty, new Thickness(borderThickness));
        chrome.SetValue(Border.CornerRadiusProperty, radius);
        chrome.SetValue(UIElement.IsHitTestVisibleProperty, false);
        root.AppendChild(chrome);
        var focusRing = new FrameworkElementFactory(typeof(Border), "FocusRing");
        focusRing.SetValue(Border.BorderBrushProperty, Brushes.Transparent);
        focusRing.SetValue(Border.BorderThicknessProperty, new Thickness(2));
        focusRing.SetValue(Border.CornerRadiusProperty, new CornerRadius(focusRadius));
        focusRing.SetValue(FrameworkElement.MarginProperty, new Thickness(-3));
        focusRing.SetValue(UIElement.IsHitTestVisibleProperty, false);
        root.AppendChild(focusRing);
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter), "Presenter");
        presenter.SetValue(ContentPresenter.MarginProperty, padding);
        presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty,
            stretchContent ? HorizontalAlignment.Stretch : HorizontalAlignment.Center);
        presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        root.AppendChild(presenter);
        template.VisualTree = root;

        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter { Property = Border.BackgroundProperty, Value = B(hoverBackground), TargetName = "Chrome" });
        if (hoverBorder != border)
            hover.Setters.Add(new Setter { Property = Border.BorderBrushProperty, Value = B(hoverBorder), TargetName = "Chrome" });
        template.Triggers.Add(hover);

        var pressed = new Trigger { Property = System.Windows.Controls.Primitives.ButtonBase.IsPressedProperty, Value = true };
        pressed.Setters.Add(new Setter { Property = UIElement.OpacityProperty, Value = 0.82 });
        template.Triggers.Add(pressed);

        var focused = new Trigger { Property = UIElement.IsKeyboardFocusedProperty, Value = true };
        focused.Setters.Add(new Setter { Property = Border.BorderBrushProperty, Value = B(focusColor), TargetName = "FocusRing" });
        template.Triggers.Add(focused);

        var disabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
        disabled.Setters.Add(new Setter { Property = UIElement.OpacityProperty, Value = 0.5 });
        template.Triggers.Add(disabled);

        button.Template = template;
        AutomationProperties.SetAutomationId(button, automationId);
        if (!string.IsNullOrEmpty(accessibleName)) AutomationProperties.SetName(button, accessibleName);
        if (onClick != null) button.Click += (_, _) => onClick();
        return button;
    }

    private TextBlock DirectionTextBlock(string text, double size, FontWeight weight, Color color,
        double lineHeightFactor = 0, bool wrap = true)
    {
        var block = new TextBlock
        {
            Text = text ?? "",
            FontSize = size,
            FontWeight = weight,
            Foreground = B(color),
            TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
            TextTrimming = TextTrimming.None
        };
        if (lineHeightFactor > 0)
        {
            block.LineHeight = size * lineHeightFactor;
            block.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        }
        ApplyDirection(block, block.Text, arabic);
        return block;
    }

    private TextBlock BodyText(string text, double size, double lineHeightFactor, Color color)
        => DirectionTextBlock(text, size, FontWeights.Normal, color, lineHeightFactor);

    private void ApplyDirection(TextBlock block, string text, bool uiArabic)
    {
        if (string.IsNullOrEmpty(text)) return;
        bool hasArabic = OperationViewBuilder.ContainsArabic(text);
        if (hasArabic)
        {
            if (uiArabic)
            {
                block.Text = BidiText.IsolateLatin(text);
                block.FlowDirection = FlowDirection.RightToLeft;
                block.TextAlignment = TextAlignment.Right;
            }
            else
            {
                block.FlowDirection = FlowDirection.LeftToRight;
                block.TextAlignment = TextAlignment.Left;
            }
        }
        else
        {
            // Pure Latin/technical content: hold its own left-to-right order
            // inside both layouts.
            block.FlowDirection = FlowDirection.LeftToRight;
            block.TextAlignment = TextAlignment.Left;
        }
    }

    private TextBlock CodeText(string text, double size) => new()
    {
        Text = text ?? "",
        FontFamily = MonoFont,
        FontSize = size,
        LineHeight = size * 1.55,
        LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
        Foreground = B(palette.CodeText),
        TextWrapping = TextWrapping.Wrap,
        TextTrimming = TextTrimming.None,
        FlowDirection = FlowDirection.LeftToRight,
        TextAlignment = TextAlignment.Left,
        HorizontalAlignment = HorizontalAlignment.Stretch
    };
}
