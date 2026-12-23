using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using System.IO;
using System.Diagnostics;
using PolarUninstallerWpf.Services;

namespace PolarUninstallerWpf;

public partial class MainWindow : Window
{
    private readonly string[] keys = ["home", "uninstall", "cleaner", "dashboard", "files", "whatsnew"];
    private readonly Dictionary<string, (string En, string Ar)> labels = new()
    {
        ["home"] = ("Home", "الرئيسية"), ["uninstall"] = ("Deep Uninstaller", "الإزالة العميقة"),
        ["cleaner"] = ("Quick Cleaner", "التنظيف السريع"), ["dashboard"] = ("Dashboard", "لوحة المعلومات"),
        ["files"] = ("File Browser", "متصفح الملفات"), ["whatsnew"] = ("What's New", "ما الجديد")
    };
    private readonly IReadOnlyDictionary<string,ThemePalette> palettes=ThemeCatalog.All;
    private string page = "home";
    private const int DesignRevision = 3;
    private bool arabic, ready, navigationCompact, navigationPlaced;
    private ThemePalette palette;
    private ThemeGalleryView? themeGallery;
    private readonly System.Windows.Shapes.Rectangle backgroundBase = new() { IsHitTestVisible = false };
    private readonly System.Windows.Shapes.Rectangle backgroundTopLeft = new() { IsHitTestVisible = false };
    private readonly System.Windows.Shapes.Rectangle backgroundCenter = new() { IsHitTestVisible = false };
    private readonly System.Windows.Shapes.Rectangle backgroundBottomRight = new() { IsHitTestVisible = false };
    private readonly WindowsInventoryService inventory = new();
    private readonly ApplicationInventoryService applicationInventory = new();
    private readonly FileBrowserService browser = new();
    private readonly SettingsService settingsService;
    private readonly ActivityMetricsService metrics;
    private string currentDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    private string? pendingFileReveal;
    private FileBrowserView? fileBrowserPage;
    private DashboardView? dashboardPage;
    private DashboardScanSession? dashboardScan;
    private Action? cleanerLanguageChanged;
    private CancellationTokenSource? pageLoad;
    private bool cleanerOperationActive;
    private readonly HashSet<TempCleanerService.Category> cleanerCategories = new();
    private readonly ActivityLogService activity;
    private bool followLog = true, settingsErrorReported, logCollapsed;
    private ActivityEntry? latestEntry;
    private bool lastNonMinimizedMaximized;
    private readonly DispatcherTimer placementSaveTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private readonly WpfUpdateService updates = new();
    private UpdateResult updateResult = new(UpdateState.Checking);
    private UpdateCenterWindow? updateWindow;
    private bool autoUpdatePromptShown;

    public MainWindow():this(new SettingsService(),ActivityMetricsService.Instance) { }
    internal MainWindow(SettingsService settingsService,ActivityMetricsService metrics)
    {
        this.settingsService=settingsService;this.metrics=metrics;
        InitializeComponent();
        InitializeCaption();
        LogClearButton.Background = Brushes.Transparent; LogClearButton.BorderBrush = Brushes.Transparent;
        LogToggleButton.Background = Brushes.Transparent; LogToggleButton.BorderBrush = Brushes.Transparent;
        Log.ItemContainerStyle = (Style)Application.Current.Resources["LogEntryContainer"];
        activity = new ActivityLogService(Dispatcher);AppSafety.AttachLog(activity,()=>arabic);
        applicationInventory.Diagnostic += message => activity.Write("INFO", message);
        metrics.Record(true);
        PreviewMouseDown += (_, _) => metrics.Record(false);
        Log.ItemsSource = activity.Entries;
        Log.CommandBindings.Add(new CommandBinding(ApplicationCommands.Copy, (_, e) =>
        {
            var lines = Log.Items.Cast<ActivityEntry>().Where(entry => Log.SelectedItems.Contains(entry)).Select(entry => entry.Display);
            try { Clipboard.SetText(string.Join(Environment.NewLine, lines)); }
            catch (System.Runtime.InteropServices.ExternalException) { System.Media.SystemSounds.Beep.Play(); }
            e.Handled = true;
        }, (_, e) =>
        {
            e.CanExecute = Log.SelectedItems.Count > 0;
            e.Handled = true;
        }));
        Log.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, e) =>
        {
            if (e.ExtentHeightChange == 0 && e.OriginalSource is ScrollViewer scroller)
                followLog = scroller.VerticalOffset >= scroller.ScrollableHeight - 2;
        }));
        activity.BatchAdded += entry => { latestEntry = entry; ShowLatestEntry(); if (followLog && !logCollapsed) Log.ScrollIntoView(entry); };
        var settings = settingsService.Load();
        // Fresh installs open with Obsidian Gold; every saved choice is restored on later launches.
        var selectedTheme = ThemeCatalog.Resolve(settings.Theme);
        palette = palettes[selectedTheme];
        arabic = settings.Arabic;
        logCollapsed = settings.LogCollapsed;
        ApplyLogState();
        ApplySavedWindowPlacement(settings);
        placementSaveTimer.Tick += (_, _) =>
        {
            placementSaveTimer.Stop();
            if (!ready) return;
            if (OperationWindowOwnsPlacement()) { placementSaveTimer.Start(); return; }
            SaveSettings();
        };
        StateChanged += (_, _) =>
        {
            if (WindowState != WindowState.Minimized)
                lastNonMinimizedMaximized = WindowState == WindowState.Maximized;
            SchedulePlacementSave();
        };
        LocationChanged += (_, _) => SchedulePlacementSave();
        foreach (var category in CleanerSelection.Parse(settings.CleanerCategories)) cleanerCategories.Add(category);
        ThemePicker.ItemsSource = palettes.Keys;
        ThemePicker.SelectedItem = selectedTheme;
        ready = true;
        SourceInitialized += (_, _) => ApplyNativeTitleBar();
        SizeChanged += (_, e) =>
        {
            SchedulePlacementSave();
            bool compact = e.NewSize.Width < 1080;
            if (compact == navigationCompact) return;
            navigationCompact = compact;
            BuildNavigation();
        };
        var backgroundLayer = new Grid { IsHitTestVisible = false };
        backgroundLayer.Children.Add(backgroundBase);
        backgroundLayer.Children.Add(backgroundCenter);
        backgroundLayer.Children.Add(backgroundTopLeft);
        backgroundLayer.Children.Add(backgroundBottomRight);
        WindowSurface.Children.Insert(0, backgroundLayer);
        InitializeEffects(settings.Effects);
        StartBanner();
        Render();
        ContentRendered += async (_, _) =>
        {
            await SafeTasks.Run(PlayOpeningAsync, "Opening animation");
            ShowUpdateNotice();
            await SafeTasks.Run(StartupUpdateCheckAsync, "Startup update notification");
        };
        activity.Write("INFO", AppInfo.Name+" v"+AppInfo.Version+" started.");
        if (settingsService.LoadError is string loadError) activity.Write("WARNING", "Settings could not be loaded: " + loadError);
        Closing += SaveOnClose;
    }

    private void ApplySavedWindowPlacement(AppSettings settings)
    {
        if (WindowPlacementService.TryRestore(settings.WindowLeft, settings.WindowTop,
                settings.WindowWidth, settings.WindowHeight, MinWidth, MinHeight,
                new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                    SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight),
                out var bounds))
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = bounds.Left;
            Top = bounds.Top;
            Width = bounds.Width;
            Height = bounds.Height;
        }
        if (settings.WindowMaximized) WindowState = WindowState.Maximized;
        lastNonMinimizedMaximized = settings.WindowMaximized;
    }

    private AppSettings WithWindowPlacement(AppSettings settings)
    {
        // The window can only report a real placement after it has been shown.
        // Before that, keep any saved placement untouched.
        if (!IsLoaded || !IsVisible) return settings;
        // A live removal-operation window covers the main window; its lifetime
        // must never rewrite the saved placement or state of the main window.
        if (OperationWindowOwnsPlacement()) return settings;
        Rect bounds = WindowState == WindowState.Normal
            ? new Rect(Left, Top, Width, Height)
            : RestoreBounds;
        if (!double.IsFinite(bounds.Left) || !double.IsFinite(bounds.Top) ||
            !double.IsFinite(bounds.Width) || !double.IsFinite(bounds.Height) ||
            bounds.Width <= 0 || bounds.Height <= 0) return settings;
        bool maximized = WindowState == WindowState.Maximized ||
            (WindowState == WindowState.Minimized && lastNonMinimizedMaximized);
        return settings with
        {
            WindowLeft = bounds.Left,
            WindowTop = bounds.Top,
            WindowWidth = bounds.Width,
            WindowHeight = bounds.Height,
            WindowMaximized = maximized
        };
    }

    private bool OperationWindowOwnsPlacement() =>
        OwnedWindows.OfType<OperationLiveWindow>().Any(window => window.IsVisible);

    private void SchedulePlacementSave()
    {
        if (!ready || !IsLoaded || !IsVisible) return;
        // An owned removal-operation window may briefly activate or cover the
        // main window; never persist a transient placement while it is open.
        if (OperationWindowOwnsPlacement()) return;
        placementSaveTimer.Stop();
        placementSaveTimer.Start();
    }

    private bool shutdownReady,shutdownPending;
    private async void SaveOnClose(object? sender,System.ComponentModel.CancelEventArgs e)
    {
        if(shutdownReady)return;e.Cancel=true;if(shutdownPending)return;shutdownPending=true;placementSaveTimer.Stop();pageLoad?.Cancel();dashboardPage?.CancelWork();
        SaveSettings();
        try{await settingsService.FlushAsync().WaitAsync(TimeSpan.FromSeconds(2));await SafeTasks.Run(()=>Task.Run(()=>AtomicStateFile.Write(Path.Combine(AppSafety.LogDirectory,"performance.json"),System.Text.Json.JsonSerializer.Serialize(PerformanceTrace.Snapshot()),false)),"Save performance timings").WaitAsync(TimeSpan.FromSeconds(1));}
        catch(Exception error){CrashDiagnostics.Record("Shutdown settings flush",error);}
        shutdownReady=true;IconWorkerPool.StopAll();activity.Write("INFO","Application shutting down.");_=Dispatcher.BeginInvoke(new Action(Close));
    }

    /// <summary>Shows the one-time notice after an upgrade, then remembers the
    /// running version. A fresh installation has no stored settings and is
    /// never shown the upgrade notice.</summary>
    private void ShowUpdateNotice()
    {
        try
        {
            var settings = settingsService.Load();
            string current = AppInfo.Version;
            if (UpdateNoticeService.ShouldShow(settings.LastSeenVersion, current, settingsService.HasStoredSettings))
            {
                var notice = new UpdateNoticeWindow(arabic) { Owner = this };
                notice.ShowDialog();
            }
            if (!string.Equals(settings.LastSeenVersion, current, StringComparison.OrdinalIgnoreCase))
                settingsService.Save(settings with { LastSeenVersion = current });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            activity.Write("WARNING", "The update notice could not be shown or saved: " + error.Message);
        }
    }
    private string L(string en, string ar) => BidiText.Localize(arabic,en,ar);
    private static Brush B(string color) => (Brush)new BrushConverter().ConvertFromString(color)!;
    private static Color ContrastText(Color accent) =>
        (0.299 * accent.R + 0.587 * accent.G + 0.114 * accent.B) / 255.0 > 0.62
            ? Color.FromRgb(0x12, 0x18, 0x1F)
            : Colors.White;
    private void Render(bool rebuildPage=true, bool? rebuildNavigation=null)
    {
        if(rebuildPage)pageLoad?.Cancel();
        var bg = B(palette.Background); var text = B(palette.Text); var dim = B(palette.Dim); var accent = B(palette.Accent);
        Background=bg;
        bool isNavy=ThemePicker.SelectedItem as string==ThemeCatalog.DefaultTheme;
        var cardColor = (Color)ColorConverter.ConvertFromString(palette.Card); cardColor.A = (byte)(isNavy?255:185);
        var borderColor = (Color)ColorConverter.ConvertFromString(palette.Border); borderColor.A = (byte)120;
        var card = new SolidColorBrush(cardColor); var border = new SolidColorBrush(borderColor);
        var resources = Application.Current.Resources;
        BrandingAssets.Apply(resources,ThemePicker.SelectedItem as string??ThemeCatalog.DefaultTheme);
        DialogThemeResources.Apply(resources,palette.Background,palette.Card,palette.Border,palette.Accent,palette.Text,palette.Dim,palette.AccentText);
        bool isBeige = ThemePicker.SelectedItem as string == "Beige";
        resources["InterfaceFont"] = resources[arabic ? "TajawalFont" : "InterFont"];
        // The naskh has one weight; asking for bold would make WPF smear it.
        resources["DisplayFont"] = resources[arabic ? "NaskhFont" : "InterFont"];
        resources["DisplayWeight"] = arabic ? FontWeights.Normal : FontWeights.Bold;
        SetThemeBrush(resources,"HomeCardBrush",card); SetThemeBrush(resources,"HomeBorderBrush",border);
        SetThemeBrush(resources,"HomeTextBrush",text); SetThemeBrush(resources,"HomeDimBrush",dim); SetThemeBrush(resources,"HomeAccentBrush",accent);
        SetThemeBrush(resources,"ChromeBackground",card); SetThemeBrush(resources,"ChromeBorder",border);
        SetThemeBrush(resources,"ChromeText",text); SetThemeBrush(resources,"ChromeHover",B(palette.Glow)); SetThemeBrush(resources,"ChromeAccent",accent);
        SetThemeBrush(resources,"ChromeAccentText",palette.AccentText is string accentText
            ? B(accentText) : new SolidColorBrush(ContrastText((Color)ColorConverter.ConvertFromString(palette.Accent))));
        SetThemeBrush(resources,"SidebarSelected",card); SetThemeBrush(resources,"SidebarHover",border);
        SetThemeBrush(resources,"SidebarSelectedHover",border);
        SetThemeBrush(resources,"SidebarActiveText",text);
        SetThemeBrush(resources,"ChromeSecondaryBackground",B(palette.SecondaryBackground??palette.Background));
        SetThemeBrush(resources,"ChromeSecondaryAccent",B(palette.HoverAccent??palette.SecondaryAccent??palette.Accent));
        var hoverHome = (Color)ColorConverter.ConvertFromString("#EBD6B9"); hoverHome.A = 210;
        SetThemeBrush(resources,"HomeHoverBrush",isBeige ? new SolidColorBrush(hoverHome) : card);
        if (isBeige)
        {
            var hoverCard = (Color)ColorConverter.ConvertFromString("#EBD7BC"); hoverCard.A = 200;
            var selectedCard = (Color)ColorConverter.ConvertFromString("#F0DFCA"); selectedCard.A = 215;
            var hoverBorder = (Color)ColorConverter.ConvertFromString("#DBC0A0"); hoverBorder.A = 170;
            SetThemeBrush(resources,"ChromeHover",new SolidColorBrush(hoverCard));
            SetThemeBrush(resources,"SidebarSelected",new SolidColorBrush(selectedCard));
            SetThemeBrush(resources,"SidebarHover",new SolidColorBrush(hoverBorder));
        }
        resources["LogoGlowColor"] = (Color)ColorConverter.ConvertFromString(isBeige ? "#C6A36D" : palette.Accent);
        SetThemeBrush(resources,"LogInfo",dim); SetThemeBrush(resources,"LogSuccess",B(palette.Accent));
        SetThemeBrush(resources,"LogWarning",B(ThemePicker.SelectedItem as string is "White" or "Beige" or "Dawn Sand" ? "#956014" : "#F0C274"));
        SetThemeBrush(resources,"LogError",B(ThemePicker.SelectedItem as string is "White" or "Beige" or "Dawn Sand" ? "#A22C2C" : "#FF8B88"));
        ApplyNativeTitleBar();
        foreach(Window child in Application.Current.Windows)
            if(!ReferenceEquals(child,this))NativeTitleBarService.Apply(child,(Color)ColorConverter.ConvertFromString(palette.Card),(Color)ColorConverter.ConvertFromString(palette.Text));
        Root.Background = Brushes.Transparent;
        backgroundBase.Fill = B(palette.Background);
        if ((ThemePicker.SelectedItem as string) == "Black")
            backgroundBase.Fill = B("#050505");
        if ((ThemePicker.SelectedItem as string) == "Beige")
            backgroundBase.Fill = B("#E5D1B4");

        string glowHexTop;
        string glowHexBottom;
        byte glowAlphaTop;
        byte glowAlphaBottom;
        if ((ThemePicker.SelectedItem as string) == "Beige")
        {
            glowHexTop = "#F4E8D7";
            glowHexBottom = "#C8A884";
            glowAlphaTop = 44;
            glowAlphaBottom = 34;
        }
        else if ((ThemePicker.SelectedItem as string) == "Black")
        {
            glowHexTop = "#FFFFFF";
            glowHexBottom = "#FFFFFF";
            glowAlphaTop = 46;
            glowAlphaBottom = 46;
        }
        else
        {
            glowHexTop = isNavy?palette.Glow:palette.Accent;
            glowHexBottom = isNavy?palette.Glow:palette.Accent;
            glowAlphaTop = (byte)(isNavy?24:40);
            glowAlphaBottom = (byte)(isNavy?18:40);
        }
        Color glowColorTop = (Color)ColorConverter.ConvertFromString(glowHexTop);
        Color glowColorBottom = (Color)ColorConverter.ConvertFromString(glowHexBottom);

        RadialGradientBrush MakeGlow(Color color, byte alpha, Point center)
        {
            return new RadialGradientBrush
            {
                Center = center,
                GradientOrigin = center,
                RadiusX = 0.42,
                RadiusY = 0.42,
                GradientStops = new GradientStopCollection
                {
                    new(Color.FromArgb(alpha, color.R, color.G, color.B), 0.0),
                    new(Color.FromArgb((byte)(alpha / 2), color.R, color.G, color.B), 0.35),
                    new(Color.FromArgb(0, color.R, color.G, color.B), 1.0)
                }
            };
        }

        backgroundTopLeft.Fill = isNavy?ChampagneLighting.UpperLeft:MakeGlow(glowColorTop, glowAlphaTop, new Point(0, 0));
        backgroundCenter.Fill=isNavy?ChampagneLighting.Center:Brushes.Transparent;
        backgroundBottomRight.Fill = isNavy?ChampagneLighting.LowerRight:MakeGlow(glowColorBottom, glowAlphaBottom, new Point(1, 1));
        if((ThemePicker.SelectedItem as string)=="Pure Black")
        {
            backgroundTopLeft.Fill=backgroundBottomRight.Fill=Brushes.Transparent;
            resources["LogoGlowOpacity"]=0d;
            SetThemeBrush(resources,"HomeCardBrush",B(palette.Card));
            SetThemeBrush(resources,"HomeHoverBrush",B("#111111"));
            SetThemeBrush(resources,"ChromeBackground",B(palette.Card));
            SetThemeBrush(resources,"ChromeBorder",B("#727272"));
            SetThemeBrush(resources,"SidebarSelected",B("#151515"));
            SetThemeBrush(resources,"SidebarHover",B("#101010"));
            SetThemeBrush(resources,"LogWarning",B("#CECECE"));SetThemeBrush(resources,"LogError",B("#FFFFFF"));
            SetThemeBrush(resources,"AccentButtonBackground",B("#111111"));SetThemeBrush(resources,"ChromeAccentText",B("#FFFFFF"));
            SetThemeBrush(resources,"NotesFeatureBrush",B("#F4F4F4"));SetThemeBrush(resources,"NotesFixBrush",B("#CECECE"));
        }
        else
        {
            resources["LogoGlowOpacity"]=.65d;
            SetThemeBrush(resources,"AccentButtonBackground",accent);
            SetThemeBrush(resources,"NotesFeatureBrush",B((ThemePicker.SelectedItem as string)=="Rose Noir"?palette.Accent:"#7FD6A3"));
            SetThemeBrush(resources,"NotesFixBrush",B((ThemePicker.SelectedItem as string)=="Rose Noir"?"#EBAAC8":"#F08B88"));
            if((ThemePicker.SelectedItem as string)=="Rose Noir")
            {
                backgroundTopLeft.Fill=MakeGlow((Color)ColorConverter.ConvertFromString(palette.Accent),88,new Point(0,0));
                backgroundBottomRight.Fill=MakeGlow((Color)ColorConverter.ConvertFromString(palette.Accent),68,new Point(1,1));
                SetThemeBrush(resources,"SidebarSelected",B("#371527"));
                SetThemeBrush(resources,"HomeHoverBrush",B("#382034"));
            }
        }
        SetThemeBrush(resources,"SidebarSelectedHover",(Brush)resources["SidebarHover"]);
        if(isNavy)
        {
            // Static native brushes: WPF stretches them during resize without
            // image generation, new timers or size-dependent callbacks.
            backgroundBase.Fill=ChampagneLighting.Background;
            backgroundTopLeft.Fill=ChampagneLighting.UpperLeft;
            backgroundCenter.Fill=ChampagneLighting.Center;
            backgroundBottomRight.Fill=ChampagneLighting.LowerRight;
            SetThemeBrush(resources,"SidebarSelected",accent);
            SetThemeBrush(resources,"SidebarSelectedHover",B(palette.SecondaryAccent!));
            SetThemeBrush(resources,"SidebarActiveText",B(palette.Sidebar!));
            SetThemeBrush(resources,"SidebarHover",B(palette.Hover!));
            SetThemeBrush(resources,"ChromeHover",B(palette.Hover!));
            SetThemeBrush(resources,"HomeHoverBrush",B(palette.Hover!));
            SetThemeBrush(resources,"NotesFeatureBrush",accent);
            SetThemeBrush(resources,"NotesFixBrush",B(palette.SecondaryAccent!));
            resources["LogoGlowOpacity"]=.20d;
        }
        if(ThemePicker.SelectedItem as string is ThemeCatalog.SignatureTheme or ThemeCatalog.OpeningTheme)
        {
            // One lamp above the window instead of the two corner lights.
            var lamp=(Color)ColorConverter.ConvertFromString(palette.Accent);
            var light=MakeGlow(lamp,58,new Point(.5,-.12));light.RadiusX=.62;light.RadiusY=.75;
            backgroundTopLeft.Fill=light;backgroundBottomRight.Fill=Brushes.Transparent;
        }
        CalmThemeBrushes.Apply(resources,palette);
        resources["WindowThemeBase"]=backgroundBase.Fill;
        resources["WindowThemeCenter"]=backgroundCenter.Fill;
        resources["WindowThemeTop"]=backgroundTopLeft.Fill;
        resources["WindowThemeBottom"]=backgroundBottomRight.Fill;
        NavHost.FlowDirection = arabic ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        PreviewLabel.Foreground = dim;
        PreviewLabel.Text="v"+AppInfo.Version+" · "+AppInfo.Publisher;
        SidebarVersion.ToolTip=Services.BrowserText.Get("SidebarWhatsNew",arabic);
        System.Windows.Automation.AutomationProperties.SetName(SidebarVersion,PreviewLabel.Text+" · "+Services.BrowserText.Get("SidebarWhatsNew",arabic));
        LangButton.Content = arabic ? "English" : "العربية";
        ThemeButtonLabel.Text = L("  Theme  ▾", "  المظهر  ▾");
        RefreshCaptionLabels();
        System.Windows.Automation.AutomationProperties.SetName(ThemeButton, L("Theme", "المظهر"));
        LogTitle.Text = L("Activity Log", "سجل النشاط");
        LogHeader.FlowDirection = arabic ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        ShowLatestEntry();
        UpdateButton.Visibility = AppInfo.OfficialServices ? Visibility.Visible : Visibility.Collapsed;
        LogClearButton.Content = L("Clear", "مسح");
        UpdateLogToggleLabel();
        UpdateText.Text = UpdateStatusText(updateResult);
        UpdateText.Foreground = accent; LogTitle.Foreground = accent; LogBorder.Background = card; LogBorder.BorderBrush = border;
        Log.Background = bg; Log.Foreground = dim; PageContent.FlowDirection = arabic ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        RefreshEffects();
        if(rebuildNavigation ?? rebuildPage) BuildNavigation();
        if(rebuildPage) PageContent.Content = BuildPageSafely();
    }

    private void BuildNavigation()
    {
        Nav.Children.Clear();
        foreach (string key in keys)
        {
            bool active = key == page;
            string name = L(labels[key].En, labels[key].Ar), brush = active ? "ChromeAccentText" : "HomeDimBrush";
            var content = new StackPanel { Orientation = Orientation.Horizontal };
            var icon = SidebarIcons.Create(key, (Brush)Application.Current.Resources[brush], 19);
            icon.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, brush);
            content.Children.Add(icon);
            if (active && navigationPlaced) Motion.Pop(icon);
            // In a narrow window only the open page keeps its name; the rest stay as icons with tooltips.
            if (active || !navigationCompact)
                content.Children.Add(new TextBlock { Text = name, FontWeight = active ? FontWeights.Bold : FontWeights.Normal, Margin = new Thickness(9, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
            // Tag is object-typed, so it holds the string values that the style's triggers compare.
            var button = new Button { Style = (Style)Application.Current.Resources["NavTab"], Content = content, Tag = active.ToString(), ToolTip = name + "  (Ctrl+" + (Array.IndexOf(keys, key) + 1) + ")" };
            button.SetResourceReference(Control.ForegroundProperty, brush);
            System.Windows.Automation.AutomationProperties.SetName(button, name);
            button.Click += (_, _) => NavigateTo(key);
            Nav.Children.Add(button);
        }
        _ = Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(PlaceNavigationPill));

        BuildContact();
    }

    /// <summary>Slides the highlight to the open page's tab after layout has given it a position.</summary>
    private void PlaceNavigationPill()
    {
        var active = Nav.Children.OfType<Button>().FirstOrDefault(button => button.Tag as string == bool.TrueString);
        if (active is null || active.ActualWidth <= 0) return;
        Motion.Glide(NavPill, NavPillShift, active.TranslatePoint(new Point(0, 0), NavHost).X, active.ActualWidth, !navigationPlaced);
        navigationPlaced = true;
    }

    private void OpenVersionNotes(object sender,RoutedEventArgs e)=>NavigateTo("whatsnew");
    private void OpenCommunityLink(string url)
    {
        try
        {
            // Ask the interactive Windows shell to open the HTTPS URL with its default handler.
            var start = new ProcessStartInfo("explorer.exe") { UseShellExecute = false };
            start.ArgumentList.Add(url);
            Process.Start(start);
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException or System.Security.SecurityException)
        {
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
            catch (Exception fallbackError) when (fallbackError is System.ComponentModel.Win32Exception or InvalidOperationException or System.Security.SecurityException)
            {
                activity.Write("WARNING", "Could not open the community link.");
                MessageBox.Show(this, L("Could not open the link in your browser. You can open it manually:\n", "تعذر فتح الرابط في المتصفح. يمكنك فتحه يدويًا:\n") + url, "Polar Uninstaller", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
    }

    private void OpenSupport()
    {
        activity.Write("INFO", "Support window opened.");
        var dialog = new SupportWindow(arabic, OpenCommunityLink) { Owner = this, Icon = Icon };
        dialog.ShowDialog();
    }

    private void OpenFeedback()
    {
        activity.Write("INFO", "Feedback window opened.");
        var dialog = new FeedbackWindow(arabic, activity) { Owner = this, Icon = Icon };
        dialog.ShowDialog();
    }
    private string UpdateStatusText(UpdateResult result) => result.State switch
    {
        UpdateState.Checking => L("◌  Checking…", "◌  جارٍ التحقق…"),
        UpdateState.Available => L($"↓  Update available · {result.Release?.Version}", $"↓  تحديث متاح · {result.Release?.Version}"),
        UpdateState.UpToDate => L("✓  Up to date", "✓  أحدث إصدار"),
        UpdateState.NoCompatibleRelease => L("!  No compatible update", "!  لا يوجد تحديث متوافق"),
        _ => L("⚠  Check failed", "⚠  تعذر التحقق")
    };
    private async Task CheckUpdates(bool force = false)
    {
        updateResult = new(UpdateState.Checking); UpdateText.Text = UpdateStatusText(updateResult); updateWindow?.ShowResult(updateResult);
        activity.Write("INFO", "Checking compatible Polar releases.");
        updateResult = await updates.CheckAsync(force);
        UpdateText.Text = UpdateStatusText(updateResult); updateWindow?.ShowResult(updateResult);
        activity.Write(updateResult.State == UpdateState.Failed ? "WARNING" : "INFO", "Update check: " + updateResult.State + (updateResult.Error == null ? "" : " (" + updateResult.Error + ")"));
    }
    private async Task StartupUpdateCheckAsync()
    {
        if (!AppInfo.OfficialServices) return;
        await CheckUpdates();
        if (updateResult.State == UpdateState.Available && !autoUpdatePromptShown)
        {
            // The automatic notification appears at most once per session.
            // Choosing Update Later or closing the window will not make it
            // reappear until the next launch.
            autoUpdatePromptShown = true;
            activity.Write("INFO", "New version " + updateResult.Release?.Version + " available; opening the update window.");
            ShowUpdateWindow();
        }
    }
    private async void OpenUpdateCenter(object sender, RoutedEventArgs e) =>
        await SafeTasks.Run(OpenUpdateCenterAsync,"Open update center");

    private async Task OpenUpdateCenterAsync()
    {
        if (updateResult.State == UpdateState.Checking) return;
        if (updateResult.State != UpdateState.Available)
        {
            await CheckUpdates(true);
            if (updateResult.State != UpdateState.Available) return;
        }
        ShowUpdateWindow();
    }
    private void ShowUpdateWindow()
    {
        if (updateWindow != null) { updateWindow.Activate(); return; }
        var window = new UpdateCenterWindow(arabic, updateResult) { Owner=this,Icon=Icon };
        window.Closed += (_, _) => updateWindow=null;
        window.Show();
        updateWindow=window;
        window.Activate();
    }
    private UIElement BuildPageSafely()
    {
        using var timing=PerformanceTrace.Measure("page."+page);
        try{return BuildPage();}
        catch(Exception error)when(error is not OutOfMemoryException and not StackOverflowException)
        {
            AppSafety.Report("Load page "+page,error);var panel=new StackPanel{Margin=new Thickness(24)};
            panel.Children.Add(new TextBlock{Text=L("This page could not load. Please retry.","تعذر تحميل هذه الصفحة. أعد المحاولة."),TextWrapping=TextWrapping.Wrap});
            var retry=new Button{Content=L("Retry","أعد المحاولة"),Style=(Style)Application.Current.Resources["ChromeButton"],Margin=new Thickness(0,12,0,0)};retry.Click+=(_,_)=>PageContent.Content=BuildPageSafely();panel.Children.Add(retry);return panel;
        }
    }
    private UIElement BuildPage()
    {
        if (page == "home")
        {
            var home = new HomeView(arabic, applicationInventory);
            home.NavigationRequested += NavigateTo;
            home.EffectsToggleRequested += ToggleEffects;
            return home;
        }
        if (page == "whatsnew") return new ReleaseNotesView(arabic);
        if (page == "uninstall") return new DeepUninstallerView(arabic, activity, applicationInventory,settingsService);
        if (page == "dashboard")
        {
            if(dashboardPage==null)
            {
                dashboardPage=new DashboardView(arabic,activity,OpenStorageItem,applicationInventory,scanSession:dashboardScan ??= new DashboardScanSession(activity));
                dashboardPage.NavigationRequested+=NavigateTo;
            }
            else dashboardPage.SetLanguage(arabic);
            return dashboardPage;
        }
        if (page == "files")
        {
            string? reveal = pendingFileReveal;
            pendingFileReveal = null;
            if(fileBrowserPage==null)
            {
                EnsureFileBrowserCreated();
            }
            else
            {
                fileBrowserPage.SetLanguage(arabic);
                if(reveal!=null||!string.Equals(fileBrowserPage.CurrentDirectory,currentDirectory,StringComparison.OrdinalIgnoreCase))
                    _=fileBrowserPage.ShowFolderAsync(currentDirectory,reveal);
            }
            return fileBrowserPage!;
        }
        var body = new Grid(); body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var header = new StackPanel { Margin = new Thickness(0, 6, 0, 10) };
        var title = Text(L(labels[page].En, labels[page].Ar), 40, palette.Text);
        title.SetResourceReference(TextBlock.FontFamilyProperty, "DisplayFont");
        title.SetResourceReference(TextBlock.FontWeightProperty, "DisplayWeight");
        header.Children.Add(title);

        body.Children.Add(header);
        UIElement content = Cleaner();
        Grid.SetRow(content, 1); body.Children.Add(content); return body;
    }
    private TextBlock Text(string value, double size, string color, bool bold = false)
    {
        var block=new TextBlock{Text=value,FontSize=size,FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,TextWrapping=TextWrapping.Wrap};
        block.SetResourceReference(TextBlock.ForegroundProperty,color==palette.Accent?"ChromeAccent":color==palette.Dim?"HomeDimBrush":"HomeTextBrush");
        return block;
    }
    private Border Card(UIElement content) => new() { Background = B(palette.Card), BorderBrush = B(palette.Border), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14), Padding = new Thickness(18), Margin = new Thickness(5), Child = content };
    private UIElement Items(string kind)
    {
        pageLoad?.Cancel();
        var source = pageLoad = new CancellationTokenSource();
        var panel = new DockPanel();
        var input = new TextBox { Text = kind == "files" ? currentDirectory : "", Margin = new Thickness(5, 0, 5, 8), Padding = new Thickness(8), Background = B(palette.Card), Foreground = B(palette.Text), BorderBrush = B(palette.Border), ToolTip = kind == "files" ? L("Enter a folder path", "أدخل مسار مجلد") : L("Filter applications", "تصفية البرامج") };
        DockPanel.SetDock(input, Dock.Top); panel.Children.Add(input);
        var status = Text(L("Loading…", "جارٍ التحميل…"), 12, palette.Dim); DockPanel.SetDock(status, Dock.Top); panel.Children.Add(status);
        var list = new ListBox { Background = B(palette.Card), Foreground = B(palette.Text), BorderBrush = B(palette.Border), HorizontalContentAlignment = HorizontalAlignment.Stretch };
        VirtualizingPanel.SetIsVirtualizing(list, true); VirtualizingPanel.SetVirtualizationMode(list, VirtualizationMode.Recycling); ScrollViewer.SetCanContentScroll(list, true); panel.Children.Add(list);
        if (kind == "uninstall")
        {
            IReadOnlyList<InstalledProgram> items = Array.Empty<InstalledProgram>();
            void Filter() => list.ItemsSource = items.Where(x => x.Name.Contains(input.Text, StringComparison.CurrentCultureIgnoreCase)).Select(x => $"{x.Name}    {x.Version}    {x.Publisher}").ToArray();
            input.TextChanged += (_, _) => Filter();
            async void Load()
            {
                activity.Write("INFO", "Reading registered Windows applications.");
                try { items = await inventory.GetInstalledAsync(source.Token); if (source.IsCancellationRequested) return; Filter(); status.Text = L($"{items.Count} registered applications · uninstall is not implemented", $"{items.Count} برنامج مسجل · الإزالة غير متاحة بعد"); activity.Write("SUCCESS", $"Found {items.Count} registered applications."); }
                catch (OperationCanceledException) { }
                catch (Exception error) { status.Text = L("Could not read applications: ", "تعذرت قراءة البرامج: ") + error.Message; activity.Write("ERROR", "Application inventory failed: " + error.Message); }
            }
            Load();
        }
        else
        {
            IReadOnlyList<BrowserEntry> entries = Array.Empty<BrowserEntry>();
            int navigationGeneration = 0;
            async void Navigate(string path)
            {
                int request = ++navigationGeneration;
                try { status.Text = L("Loading…", "جارٍ التحميل…"); var result = await browser.ListAsync(path, source.Token); if (source.IsCancellationRequested || request != navigationGeneration) return; entries = result; currentDirectory = path; input.Text = path; list.ItemsSource = entries.Select(x => (x.IsDirectory ? "📁  " : "📄  ") + x.Name + (x.Size is long size ? $"    {size:N0} B" : "")).ToArray(); status.Text = L($"{entries.Count} items · double-click a folder to open", $"{entries.Count} عنصر · انقر مرتين لفتح مجلد"); activity.Write("INFO", $"Opened folder: {path}"); }
                catch (OperationCanceledException) { }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException) { if (!source.IsCancellationRequested && request == navigationGeneration) { status.Text = L("Cannot open folder: ", "تعذر فتح المجلد: ") + error.Message; activity.Write("WARNING", "Folder could not be opened: " + error.Message); } }
            }
            input.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) Navigate(input.Text); };
            var toolbar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(5, 0, 5, 8) };
            void AddAction(string label, Action action) { var button = new Button { Content = label, Style = (Style)Application.Current.Resources["ChromeButton"], Margin = new Thickness(0, 0, 6, 0) }; button.Click += (_, _) => action(); toolbar.Children.Add(button); }
            AddAction(L("Up", "للأعلى"), () => { var parent = Directory.GetParent(currentDirectory); if (parent != null) Navigate(parent.FullName); });
            AddAction(L("Refresh", "تحديث"), () => Navigate(currentDirectory));
            AddAction(L("Desktop", "سطح المكتب"), () => Navigate(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)));
            AddAction(L("Documents", "المستندات"), () => Navigate(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)));
            DockPanel.SetDock(toolbar, Dock.Top); panel.Children.Insert(0, toolbar);
            list.MouseDoubleClick += (_, _) => { var index = list.SelectedIndex; if (index >= 0 && index < entries.Count && entries[index].IsDirectory) Navigate(entries[index].FullPath); };
            Navigate(currentDirectory);
        }
        return panel;
    }
    private UIElement Cleaner()
    {
        var language = new LocalizedPresentation();
        language.Refresh(arabic);
        var outer = new StackPanel();
        static SelectableText CleanerText(double fontSize)
        {
            var text = new SelectableText { FontSize = fontSize };
            text.SetResourceReference(Control.ForegroundProperty, "HomeDimBrush");
            return text;
        }
        var introduction = CleanerText(14);
        outer.Children.Add(introduction);
        language.Text(introduction,"Scans temporary files of all ages. Locked and inaccessible items are skipped. Prefetch cleanup is optional and generally unnecessary.", "يشمل الفحص الملفات المؤقتة بجميع أعمارها، مع تجاوز الملفات المقفلة أو التي يتعذر الوصول إليها. تنظيف Prefetch اختياري وغير ضروري عادةً.");
        var list = new StackPanel();
        var categories = new[] { (TempCleanerService.Category.UserTemp, "User Temp", "ملفات المستخدم المؤقتة"), (TempCleanerService.Category.SystemTemp, "System Temp", "ملفات النظام المؤقتة"), (TempCleanerService.Category.Prefetch, "Windows Prefetch", "ملفات Prefetch"), (TempCleanerService.Category.RecycleBin, "Recycle Bin", "سلة المحذوفات"),
            (TempCleanerService.Category.BrokenShortcuts, "Broken Shortcuts", "الاختصارات المعطلة"),
            (TempCleanerService.Category.RamCache, "RAM Cache", "ذاكرة الرام المؤقتة") };
        var controls = new Dictionary<TempCleanerService.Category, (CheckBox Check, SelectableText Summary)>();
        foreach (var (kind, en, ar) in categories)
        {
            var content = new StackPanel(); var check = new CheckBox { Style = (Style)Application.Current.Resources["ToggleSwitch"], Content = L(en, ar), FontSize = 16, IsChecked = cleanerCategories.Contains(kind) };
            if(kind==TempCleanerService.Category.RecycleBin)check.ToolTip=L("Emptying the Recycle Bin permanently deletes its contents.","إفراغ سلة المحذوفات يحذف محتوياتها نهائيًا.");
            language.Set(check,ContentControl.ContentProperty,lang=>BidiText.Localize(lang,en,ar));
            var summary = CleanerText(12);
            language.Text(summary,"Not scanned","لم يُفحص"); summary.Margin = new Thickness(-5, 2, 60, 0);
            var icon = SidebarIcons.Create(kind.ToString(), (Brush)Application.Current.Resources["HomeAccentBrush"], 24);
            icon.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "HomeAccentBrush");
            content.Children.Add(check);
            content.Children.Add(summary);
            if (kind == TempCleanerService.Category.RamCache)
            {
                var warning = CleanerText(12);
                warning.Margin = new Thickness(-5, 4, 60, 0);
                language.Text(warning, "Windows manages cached memory automatically. Frequent RAM cache cleaning is unnecessary and may temporarily reduce system performance.",
                    "يدير ويندوز ذاكرة التخزين المؤقت تلقائيًا. لا يُنصح بتنظيف ذاكرة الرام بشكل متكرر، فقد يؤدي ذلك إلى انخفاض مؤقت في أداء النظام.");
                content.Children.Add(warning);
            }
            list.Children.Add(CleanerRow(icon, content, list.Children.Count == 0));
            controls[kind] = (check, summary);
        }
        var status = CleanerText(13);
        language.Text(status,"Scanning…","جارٍ الفحص…");
        var cleanButton = new Button { Content = L("Clean selected", "نظّف المحدد"), Style = (Style)Application.Current.Resources["PrimaryButton"], IsEnabled = false, Height = 54, FontSize = 16, HorizontalContentAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 22, 0, 14) };
        var estimateCaption = Text(L("Selected for cleaning", "حجم ما حددته"), 14, palette.Dim);
        language.Text(estimateCaption, "Selected for cleaning", "حجم ما حددته");
        var estimateValue = Text("…", 40, palette.Text, true);
        // The ring holds the selected share of what the scan found, then empties as each category finishes.
        var ring = new LampRing(248, closed: false) { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, -6, 0, -26) };
        estimateValue.FontSize = 30; estimateValue.HorizontalAlignment = estimateCaption.HorizontalAlignment = HorizontalAlignment.Center;
        ring.Middle.Content = new StackPanel { Children = { estimateValue, estimateCaption } };
        double shownEstimate = 0; System.Windows.Threading.DispatcherTimer? counting = null;
        var summaryPanel = new StackPanel();
        foreach (var element in new UIElement[] { ring, cleanButton, status }) summaryPanel.Children.Add(element);
        var body = new Grid { Margin = new Thickness(0, 20, 0, 8) };
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(320) });
        var summaryCard = CleanerCard(summaryPanel);
        Grid.SetColumn(summaryCard, 1);
        body.Children.Add(list); body.Children.Add(summaryCard);
        outer.Children.Add(body);
        var service = new TempCleanerService(); CancellationTokenSource? running = null;
        var history = new UninstallHistoryService();
        IReadOnlyList<BrokenShortcutCleaner.Candidate> shortcutCandidates = [];
        var scanned = new HashSet<TempCleanerService.Category>();
        var estimatedBytes = new Dictionary<TempCleanerService.Category,long>();
        bool scanComplete = false;
        bool bulkSelection = false;
        var selectionActions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        var selectAllButton = new Button { Style = (Style)Application.Current.Resources["ChromeButton"], MinWidth = 120, Height = 40, Margin = new Thickness(0, 0, 8, 0) };
        var clearAllButton = new Button { Style = (Style)Application.Current.Resources["ChromeButton"], MinWidth = 120, Height = 40 };
        language.Set(selectAllButton, ContentControl.ContentProperty, lang => BidiText.Localize(lang, "Select All", "تحديد الكل"));
        language.Set(clearAllButton, ContentControl.ContentProperty, lang => BidiText.Localize(lang, "Clear All", "إلغاء الكل"));
        selectionActions.Children.Add(selectAllButton);
        selectionActions.Children.Add(clearAllButton);
        list.Children.Add(selectionActions);
        void PersistSelection()
        {
            cleanerCategories.Clear();
            foreach (var pair in controls) if (pair.Value.Check.IsChecked == true) cleanerCategories.Add(pair.Key);
            SaveSettings();
        }
        void UpdateCleanEnabled()
        {
            cleanButton.IsEnabled = running is null && scanComplete && controls.Any(c => c.Value.Check.IsChecked == true);
            bool idle = running is null && !cleanerOperationActive;
            selectAllButton.IsEnabled = idle && controls.Values.Any(c => c.Check.IsChecked != true);
            clearAllButton.IsEnabled = idle && controls.Values.Any(c => c.Check.IsChecked == true);
            long estimate=CleanerSelection.EstimatedBytes(controls.Where(c=>c.Value.Check.IsChecked==true).Select(c=>c.Key),estimatedBytes);
            bool includesDisk = controls.Any(item => item.Key != TempCleanerService.Category.RamCache && item.Value.Check.IsChecked == true);
            cleanButton.Content = L("Clean selected", "نظّف المحدد");
            long foundBytes = CleanerSelection.EstimatedBytes(estimatedBytes.Keys, estimatedBytes);
            if (running is null) ring.SetLevel(scanComplete && foundBytes > 0 ? estimate / (double)foundBytes : 0);
            counting?.Stop();
            if (!scanComplete || !includesDisk) { LocalizedPresentation.SetRuns(estimateValue, scanComplete ? "—" : "…"); shownEstimate = 0; }
            else counting = Motion.Count(shownEstimate, estimate, value => { shownEstimate = value; LocalizedPresentation.SetRuns(estimateValue, DisplayFormat.Size((long)value, arabic)); }, 500);
        }
        void SetAllSelected(bool selected)
        {
            if (running is not null || cleanerOperationActive) return;
            bulkSelection = true;
            try
            {
                foreach (var entry in controls.Values) entry.Check.IsChecked = selected;
            }
            finally { bulkSelection = false; }
            PersistSelection();
            UpdateCleanEnabled();
        }
        foreach (var entry in controls.Values)
        {
            entry.Check.Checked += (_, _) => { if (bulkSelection) return; PersistSelection(); UpdateCleanEnabled(); };
            entry.Check.Unchecked += (_, _) => { if (bulkSelection) return; PersistSelection(); UpdateCleanEnabled(); };
        }
        selectAllButton.Click += (_, _) => SetAllSelected(true);
        clearAllButton.Click += (_, _) => SetAllSelected(false);
        UpdateCleanEnabled();
        cleanerLanguageChanged = () =>
        {
            language.Refresh(arabic);
            if (PageContent.Content is Grid pageGrid && pageGrid.Children[0] is StackPanel header && header.Children[0] is TextBlock heading)
                heading.Text = L(labels["cleaner"].En,labels["cleaner"].Ar);
            UpdateCleanEnabled();
        };
        async Task Run(bool delete, bool silent = false)
        {
            if (running != null || cleanerOperationActive) { if (!silent) status.Text = L("A cleanup operation is already running.", "توجد عملية تنظيف جارية بالفعل."); return; }
            var selected = controls.Where(pair => !delete || pair.Value.Check.IsChecked == true).Select(pair => pair.Key).ToArray();
            var reviewedShortcuts = Array.Empty<BrokenShortcutCleaner.Candidate>();
            if (selected.Length == 0) { if (!silent) status.Text = L("Select at least one category.", "اختر فئة واحدة على الأقل."); return; }
            if (delete && selected.Any(kind => !scanned.Contains(kind))) { if (!silent) status.Text = L("A selected category could not be scanned and cannot be cleaned.", "تعذر فحص فئة محددة، لذلك لا يمكن تنظيفها."); return; }
            if (delete)
            {
                if (selected.Contains(TempCleanerService.Category.BrokenShortcuts) && shortcutCandidates.Count > 0)
                {
                    var choices = shortcutCandidates.Select(candidate => new LeftoverChoice(
                        L("Broken shortcut", "اختصار معطّل"), DisplayFormat.Directional(candidate.Link.Path, arabic),
                        DisplayFormat.Size(candidate.Bytes, arabic), candidate.Owner.Name, () => Task.FromResult<IReadOnlyList<string>>([]))).ToArray();
                    var review = new LeftoverReviewWindow(arabic, choices, shortcutsOnly: true) { Owner = this };
                    if (review.ShowDialog() == true)
                        reviewedShortcuts = shortcutCandidates.Where((_, index) => review.Selected.Contains(choices[index])).ToArray();
                }
                if (reviewedShortcuts.Length == 0)
                    selected = selected.Where(kind => kind != TempCleanerService.Category.BrokenShortcuts).ToArray();
                if (selected.Length == 0) return;
                var confirmations = new List<string>();
                if (selected.Contains(TempCleanerService.Category.RecycleBin))
                    confirmations.Add(L("Permanently empty the Recycle Bin.", "إفراغ سلة المحذوفات نهائيًا."));
                if (selected.Contains(TempCleanerService.Category.RamCache))
                    confirmations.Add(L("Release standby memory now. Windows may rebuild this cache.", "تحرير ذاكرة الاستعداد الآن. قد يعيد Windows بناءها."));
                if (confirmations.Count > 0 && MessageBox.Show(this, string.Join("\n", confirmations),
                    L("Confirm Quick Cleanup", "تأكيد التنظيف السريع"), MessageBoxButton.OKCancel,
                    MessageBoxImage.Warning, MessageBoxResult.Cancel, arabic ? MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign : 0) != MessageBoxResult.OK)
                    return;
            }
            using var cts = new CancellationTokenSource(); running = cts; cleanerOperationActive = true; cleanButton.IsEnabled = false; ring.Spin(true); int categoriesStarted = 0;
            selectAllButton.IsEnabled = false; clearAllButton.IsEnabled = false;
            if (!delete){scanned.Clear();estimatedBytes.Clear();}
            foreach (var entry in controls.Values) entry.Check.IsEnabled = false;
            activity.WriteBilingual("INFO",delete?"Quick cleanup started.":"Quick cleanup scan started.",delete?"بدأ التنظيف السريع.":"بدأ فحص التنظيف السريع.");
            long cleanedBytes = 0; int cleanedFiles = 0, cleanedDirectories = 0, skippedTotal = 0, failedCategories = 0;
            StandbyMemoryCleaner.Result? releasedRam = null;
            try
            {
                var progress = new Progress<int>(n => { if (!silent && ReferenceEquals(running,cts)) language.Text(status,$"Processed {DisplayFormat.Number(n)} files…", $"تمت معالجة {DisplayFormat.Isolate(DisplayFormat.Number(n))} ملف…"); });
                foreach (var kind in selected)
                {
                    if (delete) ring.SetLevel(1 - categoriesStarted++ / (double)selected.Length);
                    try
                    {
                        if (kind == TempCleanerService.Category.RamCache)
                        {
                            long standby;
                            if (delete)
                            {
                                releasedRam = await StandbyMemoryCleaner.ReleaseAsync(cts.Token);
                                standby = releasedRam.Value.After;
                                var ram = releasedRam.Value;
                                activity.WriteBilingual("INFO", RamOutcome(ram, false), RamOutcome(ram, true));
                            }
                            else standby = await StandbyMemoryCleaner.ScanAsync(cts.Token);
                            language.Text(controls[kind].Summary, lang => BidiText.Localize(lang,"Standby memory: ","ذاكرة الاستعداد: ") + DisplayFormat.Size(standby,lang));
                            scanned.Add(kind);
                            continue;
                        }
                        TempCleanerService.Result result;
                        if (kind == TempCleanerService.Category.BrokenShortcuts)
                        {
                            if (delete)
                            {
                                var inventory = await applicationInventory.RefreshAsync(cts.Token);
                                var log = new Progress<string>(message => activity.Write(message.StartsWith("Removed",StringComparison.Ordinal) ? "INFO" : "WARNING",message));
                                result = await BrokenShortcutCleaner.CleanAsync(reviewedShortcuts, inventory, log, cts.Token);
                            }
                            else
                            {
                                shortcutCandidates = [];
                                var entries = await history.LoadAsync(cts.Token);
                                if (entries.Count > 0)
                                    shortcutCandidates = await BrokenShortcutCleaner.ScanAsync(entries, await applicationInventory.RefreshAsync(cts.Token), cts.Token);
                                result = new(shortcutCandidates.Count, shortcutCandidates.Sum(item => item.Bytes), 0);
                            }
                        }
                        else result = await service.RunCategoryAsync(kind, delete, progress, cts.Token);
                        language.Text(controls[kind].Summary,lang=>DisplayFormat.CategorySummary(result.Files,result.Directories,result.Bytes,result.Skipped,delete,lang));
                        if (!delete){scanned.Add(kind);estimatedBytes[kind]=result.Bytes;UpdateCleanEnabled();}
                        else { estimatedBytes[kind] = 0; cleanedBytes += result.Bytes; cleanedFiles += result.Files; cleanedDirectories += result.Directories; }
                        skippedTotal += result.Skipped;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or System.Runtime.InteropServices.ExternalException or ArgumentException or NotSupportedException)
                    {
                        language.Text(controls[kind].Summary,"Unavailable or access denied","غير متاح أو تعذر الوصول");
                        failedCategories++;
                        activity.Write("WARNING", $"Quick Cleaner {kind}: {ex.GetType().Name} · 0x{ex.HResult:X8} · {ex.Message}");
                        CrashDiagnostics.Record("Quick Cleaner "+kind,ex);
                    }
                }
                if (!delete)
                {
                    scanComplete = true;
                    if (!silent) language.Text(status,"","");
                    activity.Write("INFO", "Quick cleanup scan finished.");
                }
                else
                {
                    if(cleanedBytes>0)await SpaceFreedService.Instance.AddAsync(cleanedBytes,"clean:"+Guid.NewGuid().ToString("N"));
                    string Summary(bool lang)
                    {
                        string disk = selected.Any(kind => kind != TempCleanerService.Category.RamCache) || failedCategories > 0
                            ? DisplayFormat.CleanOutcomeSummary(cleanedBytes,cleanedFiles,cleanedDirectories,skippedTotal,failedCategories,lang) : "";
                        return releasedRam is { } ram ? (disk.Length == 0 ? "" : disk + "\n") + RamOutcome(ram, lang) : disk;
                    }
                    ring.SetLevel(0);
                    string summary = Summary(arabic);
                    if (cleanedFiles > 0 || cleanedBytes > 0) Decor.Burst(WindowSurface, ring);
                    language.Text(status, Summary);
                    status.SetResourceReference(TextBlock.ForegroundProperty,cleanedFiles>0||cleanedBytes>0?"ChromeAccent":"HomeDimBrush");
                    activity.Write(failedCategories>0||skippedTotal>0 ? "WARNING" : cleanedFiles > 0 || cleanedBytes > 0 ? "SUCCESS" : "INFO", summary);
                }
            }
            catch (OperationCanceledException) { if (!silent) language.Text(status,"Cancelled; completed deletions cannot be undone.", "أُلغي العمل؛ لا يمكن التراجع عن الملفات التي حُذفت بالفعل."); activity.WriteBilingual("INFO","Quick Cleaner cancelled.","أُلغي التنظيف السريع."); }
            catch (Exception ex) { if (!silent) status.Text = L("Scan or cleanup failed; see Activity Log.", "تعذر الفحص أو التنظيف؛ راجع سجل النشاط."); scanComplete = false; activity.Write("ERROR", $"Quick Cleaner: {ex.GetType().Name}"); }
            finally { running = null; cleanerOperationActive = false; ring.Spin(false); foreach (var entry in controls.Values) entry.Check.IsEnabled = true; UpdateCleanEnabled(); }
            // Refresh category summaries after cleaning without overwriting the success result.
            if (delete && outer.IsLoaded) await Run(false, true);
        }
        for (int index = 0; index < list.Children.Count; index++) Motion.Enter(list.Children[index], 16, 60 + index * 45);
        Motion.Enter(summaryCard, 16, 160);
        outer.Loaded += async (_, _) => await Run(false);  cleanButton.Click += async (_, _) => await Run(true);
        return new ScrollViewer { Content = outer, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    }
    private static string RamOutcome(StandbyMemoryCleaner.Result ram,bool arabic) =>
        BidiText.Localize(arabic,"Standby RAM released: ","ذاكرة الرام المحرّرة: ") + DisplayFormat.Size(ram.Released,arabic)
        + BidiText.Localize(arabic," · Before: "," · قبل التنظيف: ") + DisplayFormat.Size(ram.Before,arabic)
        + BidiText.Localize(arabic," · After: "," · بعد التنظيف: ") + DisplayFormat.Size(ram.After,arabic);
    private static Border CleanerCard(UIElement content)
    {
        var card = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(22), Padding = new Thickness(26, 24, 26, 22), Margin = new Thickness(36, 0, 0, 0), VerticalAlignment = VerticalAlignment.Top, Child = content };
        card.SetResourceReference(Border.BackgroundProperty, "HomeCardBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "HomeBorderBrush");
        return card;
    }
    private static Border CleanerRow(FrameworkElement icon, UIElement content, bool first)
    {
        icon.Margin = new Thickness(4, 0, 20, 0);
        var layout = new DockPanel();
        DockPanel.SetDock(icon, Dock.Left);
        layout.Children.Add(icon); layout.Children.Add(content);
        var row = new Border { BorderThickness = new Thickness(0, first ? 0 : 1, 0, 0), Padding = new Thickness(0, 15, 0, 15), Child = layout };
        row.SetResourceReference(Border.BorderBrushProperty, "HomeBorderBrush");
        return row;
    }
    private void NavigateTo(string key)
    {
        if (page == key || !keys.Contains(key) || !CanLeavePage()) return;
        page = key; activity.Write("INFO", "Opened section: " + key); Render();
        if (key != "home") Motion.Enter(PageContent);
    }
    private bool CanLeavePage()
    {
        if (!cleanerOperationActive && PageContent.Content is not DeepUninstallerView { IsOperationActive: true }
            && PageContent.Content is not FileBrowserView { IsOperationActive: true }) return true;
        activity.Write("WARNING", L("Finish or cancel the current operation before leaving this page.", "أكمل العملية الحالية أو ألغها قبل مغادرة الصفحة."));
        return false;
    }
    private void EnsureFileBrowserCreated()
    {
        if(fileBrowserPage!=null)return;
        fileBrowserPage=new FileBrowserView(arabic,currentDirectory,activity,null,settingsService,applicationInventory);
        fileBrowserPage.LocationChanged+=path=>currentDirectory=path;
    }
    private void OpenStorageItem(string directory, string? reveal)
    {
        EnsureFileBrowserCreated();
        try
        {
            string target = Path.GetFullPath(directory);
            currentDirectory = target;
            pendingFileReveal = reveal;
        }
        catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            currentDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            pendingFileReveal = null;
            activity.Write("WARNING", "Storage item could not be opened in File Browser: " + e.Message);
        }
        NavigateTo("files");
    }
    private void ApplyNativeTitleBar() => NativeTitleBarService.Apply(this,
        (Color)ColorConverter.ConvertFromString(palette.Sidebar??palette.Card),
        (Color)ColorConverter.ConvertFromString(palette.Text));
    private void ClearLog(object sender, RoutedEventArgs e) { activity.Clear(); activity.Write("INFO", "Activity log cleared."); }
    private void ToggleLog(object sender, RoutedEventArgs e)
    {
        logCollapsed = !logCollapsed;
        ApplyLogState();
        UpdateLogToggleLabel();
        ShowLatestEntry();
        if (!logCollapsed && followLog && latestEntry is not null) Log.ScrollIntoView(latestEntry);
        SaveSettings();
    }
    private void ApplyLogState()
    {
        Log.Visibility = logCollapsed ? Visibility.Collapsed : Visibility.Visible;
        LogRow.Height = new GridLength(logCollapsed ? 46 : 210);
        // Segoe MDL2 Assets: ChevronUp opens the panel, ChevronDown closes it.
        LogToggleButton.Content = logCollapsed ? "\uE70E" : "\uE70D";
    }
    private void UpdateLogToggleLabel()
    {
        string label = logCollapsed ? L("Expand log", "توسيع السجل") : L("Collapse log", "طي السجل");
        LogToggleButton.ToolTip = label;
        System.Windows.Automation.AutomationProperties.SetName(LogToggleButton, label);
    }
    /// <summary>While the log is folded, its header shows the newest entry in that entry's severity colour.</summary>
    private void ShowLatestEntry()
    {
        LogLatest.Text = logCollapsed && latestEntry is { } entry ? entry.Display : "";
        LogLatest.SetResourceReference(TextBlock.ForegroundProperty, latestEntry?.Severity switch
        {
            "SUCCESS" => "LogSuccess", "WARNING" => "LogWarning", "ERROR" => "LogError", _ => "LogInfo"
        });
    }
    private void SaveSettings()
    {
        try
        {
            // Preserve preferences owned by other pages (deep-uninstaller and
            // File Browser sorting) instead of resetting them to their defaults.
            var existing = settingsService.Load();
            var updated = WithWindowPlacement(existing with{Theme=ThemePicker.SelectedItem as string??ThemeCatalog.DefaultTheme,Arabic=arabic,LogCollapsed=logCollapsed,Effects=Motion.Allowed,DesignRevision=DesignRevision,CleanerCategories=CleanerSelection.Serialize(cleanerCategories)});
            _=SafeTasks.Run(()=>settingsService.SaveAsync(updated),"Save settings");
            settingsErrorReported = false;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            if (!settingsErrorReported) { activity.Write("WARNING", "Settings could not be saved; changes apply for this session. " + error.Message); settingsErrorReported = true; }
        }
    }
    private void ToggleThemeGallery(object sender,RoutedEventArgs e)
    {
        if(ThemeGalleryHost.Visibility==Visibility.Visible){CloseThemeGallery();return;}
        if(themeGallery==null)
        {
            string ArabicName(string name)=>name switch{ThemeCatalog.SignatureTheme=>"ضوء السراج","Obsidian Gold"=>"أسود وذهبي","Oasis"=>"الواحة","Dawn Sand"=>"رمال الفجر","Midnight Champagne"=>"شامبانيا منتصف الليل","Blue"=>"الأزرق","Black"=>"الأسود","White"=>"الأبيض","Beige"=>"البيج","Espresso"=>"إسبريسو","Rose Noir"=>"الوردي الداكن","Pure Black"=>"الأسود الداكن",
                "Emerald"=>"الزمردي","Purple"=>"البنفسجي","Crimson"=>"القرمزي","Teal"=>"الفيروزي",_=>name};
            var preferred=new[]{ThemeCatalog.OpeningTheme,ThemeCatalog.SignatureTheme,"Oasis","Dawn Sand",ThemeCatalog.DefaultTheme,"Blue","Black","White","Beige","Pure Black","Espresso","Rose Noir"};
            var options=preferred.Concat(palettes.Keys.Except(preferred)).Where(palettes.ContainsKey).Select(name=>
            {var p=palettes[name];return new ThemeOption(name,ArabicName(name),p.Background,p.Glow,p.Card,p.Border,p.Accent,p.Text,p.Dim,p.Sidebar,p.Hover,p.SecondaryBackground,p.SecondaryAccent,p.AccentText);}).ToArray();
            themeGallery=new ThemeGalleryView(options);
            themeGallery.CancelRequested+=CloseThemeGallery;
            themeGallery.ApplyRequested+=name=>{CloseThemeGallery();ThemePicker.SelectedItem=name;};
            ThemeGalleryHost.Content=themeGallery;
        }
        ThemeGalleryHost.Visibility=Visibility.Visible;
        themeGallery.Open(ThemePicker.SelectedItem as string??ThemeCatalog.DefaultTheme,arabic);
    }
    private void CloseThemeGallery(){themeGallery?.RestorePreview();ThemeGalleryHost.Visibility=Visibility.Collapsed;ThemeButton.Focus();}
    private static void SetThemeBrush(ResourceDictionary resources,string key,Brush value)
    {
        // Keep shared brushes alive: theme changes must not reconstruct pages
        // or cancel an active uninstall, scan or download.
        if(resources[key] is SolidColorBrush old&&!old.IsFrozen&&value is SolidColorBrush next)
            old.Color=next.Color;
        else resources[key]=value.CloneCurrentValue();
    }
    private void SwitchLanguage(object sender, RoutedEventArgs e)
    {
        arabic = !arabic;
        activity.SetLanguage(arabic);
        activity.Write("INFO", "Language changed to " + (arabic ? "Arabic" : "English"));
        SaveSettings();
        Render(false, true);
        switch (PageContent.Content)
        {
            case DashboardView dashboard: dashboard.SetLanguage(arabic); break;
            case DeepUninstallerView deep: deep.SetLanguage(arabic); break;
            case FileBrowserView browserPage: browserPage.SetLanguage(arabic); break;
            case Grid when page == "cleaner": cleanerLanguageChanged?.Invoke(); break;
            default: PageContent.Content = BuildPageSafely(); break;
        }
        updateWindow?.SetLanguage(arabic);
        // Finished live-operation windows stay open so their report can be read
        // or copied; they outlive the active reference, so update every open one.
        foreach (Window window in Application.Current.Windows)
            if (window is OperationLiveWindow live) live.SetLanguage(arabic);
    }
    private void ChangeTheme(object sender, SelectionChangedEventArgs e) { if (!ready || ThemePicker.SelectedItem is not string name) return; var before = Decor.Snapshot(WindowSurface); palette = palettes[name]; activity.Write("INFO", "Theme changed to " + name); SaveSettings(); Render(false); if (before is not null) Decor.Reveal(WindowSurface, before, ThemeButton.TranslatePoint(new Point(ThemeButton.ActualWidth / 2, ThemeButton.ActualHeight / 2), WindowSurface)); }

}
