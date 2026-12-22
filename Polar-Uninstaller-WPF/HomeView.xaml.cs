using System.Windows;
using System.Windows.Controls;
using PolarUninstallerWpf.Services;

namespace PolarUninstallerWpf;

public partial class HomeView : UserControl
{
    private readonly bool arabic;
    private readonly ApplicationInventoryService inventory;
    private bool hasVerifiedCount;
    public event Action<string>? NavigationRequested;
    public event Action? EffectsToggleRequested;

    public HomeView(bool arabic, ApplicationInventoryService inventory)
    {
        InitializeComponent();
        this.arabic = arabic;
        this.inventory = inventory;
        FlowDirection = arabic ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        bool day = DateTime.Now.Hour is >= 5 and < 17;
        Greeting.Text = DateTime.Now.Hour is >= 4 and < 12 ? (arabic ? "صباح الخير" : "Good morning") : arabic ? "مساء الخير" : DateTime.Now.Hour is >= 12 and < 17 ? "Good afternoon" : "Good evening";
        var sky = SidebarIcons.Create(day ? "sun" : "moon", (System.Windows.Media.Brush)Application.Current.Resources["HomeAccentBrush"], 19);
        sky.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "HomeAccentBrush");
        GreetingIcon.Content = sky;
        Heading.Text = arabic ? "نظافة جهازك تبدأ من هنا" : "A cleaner PC starts here";
        Subtitle.Text = arabic ? "احذف البرامج مع بقاياها، أو أخلِ مساحة من الملفات المؤقتة." : "Remove apps with their leftovers, or free up space from temporary files.";
        DriveCaption.Text = arabic ? "مساحة فارغة" : "free space";
        DriveFree.Text = "…";
        Count.Text = "…";
        CountCaption.Text = arabic ? "جارٍ تحميل البرامج…" : "Loading programs…";
        ProgramsAction.Content = arabic ? "عرض البرامج" : "Show programs";
        CleanAction.Content = arabic ? "تنظيف سريع" : "Quick clean";
        SetEffects(Motion.Allowed);
        UninstallTitle.Text = arabic ? "الإزالة العميقة" : "Deep Uninstaller";
        UninstallDesc.Text = arabic ? "احذف برنامجًا أو لعبة مع الملفات التي تبقى بعدها." : "Remove an app or game and the files it leaves behind.";
        CleanerTitle.Text = arabic ? "التنظيف السريع" : "Quick Cleaner";
        CleanerDesc.Text = arabic ? "افحص الملفات المؤقتة واحذف ما تختاره منها." : "Scan temporary files and delete the ones you pick.";
        DashboardTitle.Text = arabic ? "لوحة المعلومات" : "Dashboard";
        DashboardDesc.Text = arabic ? "اعرف ما الذي يملأ أقراصك." : "See what is filling your drives.";
        FilesTitle.Text = arabic ? "متصفح الملفات" : "File Browser";
        FilesDesc.Text = arabic ? "تصفّح مجلداتك وأحجامها وابحث عن المكرر." : "Browse folders by size and find duplicates.";
        SetCard(UninstallCard, UninstallIcon, "uninstall", UninstallTitle.Text);
        SetCard(CleanerCard, CleanerIcon, "cleaner", CleanerTitle.Text);
        SetCard(DashboardCard, DashboardIcon, "dashboard", DashboardTitle.Text);
        SetCard(FilesCard, FilesIcon, "files", FilesTitle.Text);
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    // Edit these labels to change the wording of the Home Effects button.
    private string EffectsLabel(bool enabled) => enabled
        ? (arabic ? "المؤثرات: مفعّلة" : "Effects: On")
        : (arabic ? "المؤثرات: متوقفة" : "Effects: Off");

    /// <summary>Shows the effects state on Home: gold PrimaryButton when on, outlined ChromeButton when off.</summary>
    public void SetEffects(bool enabled)
    {
        string label = EffectsLabel(enabled);
        string tip = enabled
            ? (arabic ? "إيقاف المؤثرات" : "Turn effects off")
            : (arabic ? "تشغيل المؤثرات" : "Turn effects on");
        EffectsAction.Content = label;
        EffectsAction.ToolTip = tip;
        System.Windows.Automation.AutomationProperties.SetName(EffectsAction, label + " — " + tip);
        EffectsAction.Style = (Style)Application.Current.Resources[enabled ? "PrimaryButton" : "ChromeButton"];
        if (enabled)
        {
            EffectsAction.ClearValue(BackgroundProperty);
            EffectsAction.ClearValue(BorderBrushProperty);
            EffectsAction.ClearValue(ForegroundProperty);
        }
        else
        {
            EffectsAction.Background = System.Windows.Media.Brushes.Transparent;
            EffectsAction.SetResourceReference(BorderBrushProperty, "ChromeBorder");
            EffectsAction.SetResourceReference(ForegroundProperty, "ChromeText");
        }
        // Rebind the hover overlay after a template change so hover feedback keeps working.
        CalmHover.SetEnabled(EffectsAction, false);
        CalmHover.SetEnabled(EffectsAction, true);
    }

    private void EffectsClick(object sender, RoutedEventArgs e) => EffectsToggleRequested?.Invoke();

    private static void SetCard(Button card, ContentControl slot, string key, string name)
    {
        var icon = SidebarIcons.Create(key, (System.Windows.Media.Brush)Application.Current.Resources["HomeAccentBrush"], 26);
        icon.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "HomeAccentBrush");
        slot.Content = icon;
        System.Windows.Automation.AutomationProperties.SetName(card, name);
    }

    private sealed record DriveSpace(string Name, long Total, long Free);
    private IReadOnlyList<DriveSpace> drives = [];
    private DriveSpace? shownDrive;
    private System.Windows.Threading.DispatcherTimer? driveCount, programCount;

    /// <summary>Reads the fixed drives off the UI thread. The page stays usable when none can be read.</summary>
    private async Task ShowDrivesAsync()
    {
        string windows = (System.IO.Path.GetPathRoot(Environment.SystemDirectory) ?? "C:").TrimEnd('\\');
        drives = await Task.Run(() =>
        {
            var found = new List<DriveSpace>();
            foreach (var info in System.IO.DriveInfo.GetDrives())
            {
                try
                {
                    if (info.DriveType == System.IO.DriveType.Fixed && info.IsReady && info.TotalSize > 0)
                        found.Add(new DriveSpace(info.Name.TrimEnd('\\'), info.TotalSize, info.AvailableFreeSpace));
                }
                catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException) { CrashDiagnostics.Record("Home drive summary", error); }
            }
            return (IReadOnlyList<DriveSpace>)found;
        });
        var first = drives.FirstOrDefault(drive => string.Equals(drive.Name, windows, StringComparison.OrdinalIgnoreCase)) ?? drives.FirstOrDefault();
        if (first is null)
        {
            DriveFree.Text = "—";
            DriveUsed.Text = arabic ? "تعذرت قراءة القرص" : "The drive could not be read";
            return;
        }
        ShowDrive(first);
    }

    private void ShowDrive(DriveSpace drive)
    {
        shownDrive = drive;
        long used = Math.Clamp(drive.Total - drive.Free, 0, drive.Total);
        // Under 10% free, the dial changes colour and the text says so too.
        bool low = drive.Free < drive.Total / 10;
        string name = DisplayFormat.Directional(drive.Name, arabic);
        LocalizedPresentation.SetRuns(DriveCaption, (arabic ? "فارغة على " : "free on ") + name + (!low ? "" : arabic ? " (قاربت على الامتلاء)" : " (almost full)"));
        LocalizedPresentation.SetRuns(DriveUsed, arabic
            ? "المستخدم " + DisplayFormat.Size(used, true) + " من " + DisplayFormat.Size(drive.Total, true)
            : DisplayFormat.Size(used, false) + " used of " + DisplayFormat.Size(drive.Total, false));
        driveCount?.Stop();
        driveCount = Motion.Count(0, drive.Free, value => LocalizedPresentation.SetRuns(DriveFree, DisplayFormat.Size((long)value, arabic)), 1100);
        Decor.DrawRing(Dial, (double)used / drive.Total, low ? "LogError" : "HomeAccentBrush", 13);

        DriveChoices.Children.Clear();
        if (drives.Count < 2) return;
        foreach (var choice in drives.Take(5))
        {
            bool active = choice == drive;
            var button = new Button { Content = choice.Name, Style = (Style)Application.Current.Resources[active ? "PrimaryButton" : "ChromeButton"], MinHeight = 28, Height = 28, MinWidth = 40, FontSize = 12, Padding = new Thickness(8, 0, 8, 0), Margin = new Thickness(3, 0, 3, 0) };
            button.Click += (_, _) => { if (choice != shownDrive) ShowDrive(choice); };
            DriveChoices.Children.Add(button);
        }
    }

    /// <summary>Plays the entrance again once the opening screen has cleared.</summary>
    public void Replay()
    {
        PlayEntrance();
        if (shownDrive is { } drive) ShowDrive(drive);
    }

    private void PlayEntrance()
    {
        Motion.Enter(Intro);
        int order = 0;
        foreach (UIElement action in Actions.Children) Motion.Enter(action, 22, 140 + 60 * order++);
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        PlayEntrance();
        _ = SafeTasks.Run(ShowDrivesAsync, "Home drive summary");
        inventory.Changed -= InventoryChanged;
        inventory.Changed += InventoryChanged;
        if (inventory.Current is { IsComplete: true } cached) Apply(cached);
        else if (!hasVerifiedCount)
        {
            Count.Text = "…";
            CountCaption.Text = arabic ? "جارٍ الفحص…" : "scanning…";
        }

        try
        {
            var snapshot = await inventory.RefreshAsync();
            if (inventory.IsCurrent(snapshot)) Apply(snapshot);
        }
        catch (Exception error)
        {
            CrashDiagnostics.Record("Home inventory", error);
            if (IsLoaded && !hasVerifiedCount) ShowUnavailable();
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) => inventory.Changed -= InventoryChanged;

    private void InventoryChanged(ApplicationInventory snapshot)
    {
        if (!Dispatcher.CheckAccess())
        {
            _ = Dispatcher.InvokeAsync(() => InventoryChanged(snapshot));
            return;
        }
        if (IsLoaded && ReferenceEquals(inventory.Current, snapshot)) Apply(snapshot);
    }

    private void Apply(ApplicationInventory snapshot)
    {
        if (!IsLoaded) return;
        if (!snapshot.IsComplete)
        {
            if (!hasVerifiedCount) ShowUnavailable();
            return;
        }

        if (!hasVerifiedCount) programCount = Motion.Count(0, snapshot.Count, value => Count.Text = DisplayFormat.Number((long)value));
        else { programCount?.Stop(); Count.Text = DisplayFormat.Number(snapshot.Count); }
        hasVerifiedCount = true;
        CountCaption.Text = arabic ? "برنامج مثبّت" : "programs installed";
    }

    private void ShowUnavailable()
    {
        Count.Text = "—";
        CountCaption.Text = arabic ? "تعذر الفحص" : "Scan unavailable";
    }

    private void Navigate(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string key }) NavigationRequested?.Invoke(key);
    }
}
