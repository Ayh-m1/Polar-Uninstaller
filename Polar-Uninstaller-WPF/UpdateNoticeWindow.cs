using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PolarUninstallerWpf.Services;

namespace PolarUninstallerWpf;

/// <summary>One-time, themed notice shown after upgrading. It never blocks
/// the first launch of a fresh installation and is shown once per version.</summary>
public sealed class UpdateNoticeWindow : Window
{
    public UpdateNoticeWindow(bool arabic)
    {
        string L(string en, string ar) => BidiText.Localize(arabic, en, ar);
        Title = L("Important update", "تحديث مهم");
        Width = 620; Height = 400; MinWidth = 460; MinHeight = 300;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        FlowDirection = arabic ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        SetResourceReference(BackgroundProperty, "ChromeBackground");
        SetResourceReference(ForegroundProperty, "ChromeText");
        SetResourceReference(FontFamilyProperty, "InterfaceFont");

        var root = new DockPanel { Margin = new Thickness(24) };
        Content = root;

        var heading = new TextBlock
        {
            Text = L("Polar Uninstaller v" + UpdateNoticeService.NoticeVersion,
                "Polar Uninstaller الإصدار " + UpdateNoticeService.NoticeVersion),
            FontSize = 22, FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 16)
        };
        DockPanel.SetDock(heading, Dock.Top);
        root.Children.Add(heading);

        var actions = new WrapPanel { Margin = new Thickness(0, 16, 0, 0) };
        DockPanel.SetDock(actions, Dock.Bottom);
        root.Children.Add(actions);
        var close = new Button
        {
            Content = L("Continue", "متابعة"),
            Style = Application.Current?.TryFindResource("ChromeButton") as Style,
            MinWidth = 110,
            IsDefault = true
        };
        close.Click += (_, _) => DialogResult = true;
        actions.Children.Add(close);

        var panel = new StackPanel();
        root.Children.Add(new ScrollViewer
        {
            Content = panel,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        });
        var lines = UpdateNoticeService.Lines(arabic);
        for (int index = 0; index < lines.Count; index++)
        {
            panel.Children.Add(new TextBlock
            {
                Text = lines[index],
                TextWrapping = TextWrapping.Wrap,
                FontSize = 15,
                Margin = new Thickness(0, 0, 0, 12),
                LineHeight = 24,
                FontWeight = index == lines.Count - 1 ? FontWeights.SemiBold : FontWeights.Normal
            });
        }

        SourceInitialized += (_, _) =>
        {
            if (Application.Current?.TryFindResource("ChromeBackground") is SolidColorBrush background &&
                Application.Current.TryFindResource("ChromeText") is SolidColorBrush text)
                NativeTitleBarService.Apply(this, background.Color, text.Color);
        };
    }
}
