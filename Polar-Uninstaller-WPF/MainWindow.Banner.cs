using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using PolarUninstallerWpf.Services;

namespace PolarUninstallerWpf;

/// <summary>A phone-style notice that drops from the top once a minute. It waits while the app is
/// busy or in the background, and the close button stops it until the next launch.</summary>
public partial class MainWindow
{
    private static readonly TimeSpan BannerEvery = TimeSpan.FromSeconds(53), BannerStays = TimeSpan.FromSeconds(7);
    private readonly DispatcherTimer bannerTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private readonly DispatcherTimer bannerHideTimer = new();
    private Border? banner;

    private void StartBanner()
    {
        bannerTimer.Tick += (_, _) => { bannerTimer.Interval = BannerEvery; ShowBanner(); };
        bannerHideTimer.Tick += (_, _) =>
        {
            // Someone reading it or about to press it gets a little longer.
            if (banner is { IsMouseOver: true }) { bannerHideTimer.Interval = TimeSpan.FromSeconds(2); return; }
            HideBanner();
        };
        PreviewMouseDown += (_, _) => { if (banner is { IsMouseOver: false }) HideBanner(); };
        Closed += (_, _) => { bannerTimer.Stop(); bannerHideTimer.Stop(); };
        bannerTimer.Start();
    }

    private bool BannerMustWait() =>
        !IsActive || WindowState == WindowState.Minimized || opening is not null || banner is not null || cleanerOperationActive
        || contactMenu.Visibility == Visibility.Visible || ThemeGalleryHost.Visibility == Visibility.Visible
        || PageContent.Content is DeepUninstallerView { IsOperationActive: true } or FileBrowserView { IsOperationActive: true };

    private void ShowBanner()
    {
        if (BannerMustWait()) return;
        var badge = new Border { Width = 44, Height = 44, CornerRadius = new CornerRadius(13), Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center, Child = ContactGlyph(false) };
        badge.SetResourceReference(Border.BackgroundProperty, "AccentButtonBackground");
        var title = new TextBlock { Text = AppInfo.Name, FontSize = 12, FlowDirection = FlowDirection.LeftToRight, HorizontalAlignment = HorizontalAlignment.Left };
        title.SetResourceReference(TextBlock.ForegroundProperty, "HomeDimBrush");
        var message = new TextBlock { Text = L("Want to support the app, suggest something or report a problem? Tap here", "ودك تدعم البرنامج، أو عندك اقتراح أو بلاغ؟ اضغط هنا"), FontSize = 14, FontWeight = FontWeights.Bold, TextWrapping = TextWrapping.Wrap, MaxWidth = 310 };
        message.SetResourceReference(TextBlock.ForegroundProperty, "HomeTextBrush");
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { title, message } };

        var choices = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(14, 2, 14, 12), Visibility = Visibility.Collapsed };
        void Choice(string text, bool primary, Action action)
        {
            var button = new Button { Style = (Style)Application.Current.Resources[primary ? "PrimaryButton" : "ChromeButton"], Content = text, MinHeight = 40, FontSize = 14, Padding = new Thickness(20, 6, 20, 6), Margin = new Thickness(0, 0, 8, 0) };
            button.Click += (_, _) => { HideBanner(); action(); };
            choices.Children.Add(button);
        }
        Choice(L("Report", "بلاغ"), true, OpenFeedback);
        Choice(L("Suggestion", "اقتراح"), false, OpenSuggestion);
        Choice(L("Support", "دعم"), false, OpenSupport);

        var open = new Button { Style = (Style)Application.Current.Resources["ChromeButton"], Background = Brushes.Transparent, BorderBrush = Brushes.Transparent, Padding = new Thickness(14, 11, 6, 11), HorizontalContentAlignment = HorizontalAlignment.Left, Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { badge, words } } };
        CalmHover.SetRadius(open, new CornerRadius(20));
        System.Windows.Automation.AutomationProperties.SetName(open, message.Text);
        open.Click += (_, _) =>
        {
            bannerHideTimer.Stop();
            if (choices.Visibility == Visibility.Visible) return;
            choices.Visibility = Visibility.Visible;
            for (int index = 0; index < choices.Children.Count; index++) Motion.Enter(choices.Children[index], -10, index * 50, 220);
        };
        var close = new Button { Style = (Style)Application.Current.Resources["ChromeButton"], Content = "×", FontSize = 18, Width = 34, Height = 34, Padding = new Thickness(0), Margin = new Thickness(0, 6, 6, 0), VerticalAlignment = VerticalAlignment.Top, Background = Brushes.Transparent, BorderBrush = Brushes.Transparent, ToolTip = L("Hide until the next launch", "إخفاء حتى التشغيل القادم") };
        System.Windows.Automation.AutomationProperties.SetName(close, L("Hide until the next launch", "إخفاء حتى التشغيل القادم"));
        close.Click += (_, _) => { bannerTimer.Stop(); HideBanner(); };

        var top = new DockPanel();
        DockPanel.SetDock(close, Dock.Right);
        top.Children.Add(close); top.Children.Add(open);
        banner = new Border
        {
            CornerRadius = new CornerRadius(22), BorderThickness = new Thickness(1), Width = 450, Margin = new Thickness(16, 72, 16, 0),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top,
            FlowDirection = arabic ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
            Child = new StackPanel { Children = { top, choices } }
        };
        banner.SetResourceReference(Border.BackgroundProperty, "ChromeSecondaryBackground");
        banner.SetResourceReference(Border.BorderBrushProperty, "ChromeAccent");
        System.Windows.Automation.AutomationProperties.SetLiveSetting(message, System.Windows.Automation.AutomationLiveSetting.Polite);
        Grid.SetRowSpan(banner, 3);
        Panel.SetZIndex(banner, 60);
        Root.Children.Add(banner);
        Motion.Enter(banner, -80, 0, 420);
        bannerHideTimer.Interval = BannerStays;
        bannerHideTimer.Start();
    }

    private void HideBanner()
    {
        bannerHideTimer.Stop();
        if (banner is not { } shown) return;
        banner = null;
        shown.IsHitTestVisible = false;
        Motion.Fade(shown, 0, 0, 200);
        Decor.RemoveLater(Root, shown, 220);
        if (!bannerTimer.IsEnabled) return;
        // 53 seconds of rest and 7 on screen: one a minute.
        bannerTimer.Stop();
        bannerTimer.Start();
    }

    private void OpenSuggestion()
    {
        activity.Write("INFO", "Feedback window opened.");
        new FeedbackWindow(arabic, activity, suggestion: true) { Owner = this, Icon = Icon }.ShowDialog();
    }
}
