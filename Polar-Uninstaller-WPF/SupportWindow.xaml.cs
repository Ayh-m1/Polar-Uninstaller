using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PolarUninstallerWpf.Services;

namespace PolarUninstallerWpf;

public partial class SupportWindow : Window
{
    public const string SupportUrl = "https://polarwolves.com/supportus/p1682342912";
    public static readonly string[] SupporterNames = ["Ayhm", "moon_ayhm", "أيهم"];

    private const string CopyGlyph = "\uE8C8";
    private const string CopiedGlyph = "\uE73E";

    private readonly bool arabic;
    private readonly Action<string> openLink;
    private readonly Dictionary<Button, CancellationTokenSource> copyFeedback = [];

    private string L(string en, string ar) => BidiText.Localize(arabic, en, ar);

    public SupportWindow(bool arabic, Action<string> openLink)
    {
        this.arabic = arabic;
        this.openLink = openLink;
        InitializeComponent();
        FlowDirection = arabic ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        Title = L("Support & Donate", "الدعم والتبرع");
        Heading.Text = L("Support & Donate", "الدعم والتبرع");
        MessageLine1.Text = L(
            "Polar Uninstaller is completely free.",
            "البرنامج مجاني بالكامل.");
        MessageLine2.Text = L(
            "If you'd like to support the developer, press the button and type the name below.",
            "إذا حبيت تدعم المطوّر، اضغط على الزر واكتب الاسم التالي.");
        SupportButton.Content = L("Open Support Page", "افتح صفحة الدعم");
        CloseButton.Content = L("Maybe Later", "ربما لاحقًا");
        foreach (var copy in new[] { CopyAyhm, CopyMoon, CopyAiham })
        {
            copy.ToolTip = L("Copy name", "نسخ الاسم");
            System.Windows.Automation.AutomationProperties.SetName(copy, L("Copy name", "نسخ الاسم") + ": " + copy.Tag);
        }
        SourceInitialized += (_, _) =>
        {
            if (Application.Current?.Resources["ChromeBackground"] is SolidColorBrush background &&
                Application.Current.Resources["ChromeText"] is SolidColorBrush foreground)
                NativeTitleBarService.Apply(this, background.Color, foreground.Color);
        };
        Closed += (_, _) =>
        {
            foreach (var pending in copyFeedback.Values) pending.Cancel();
            copyFeedback.Clear();
        };
    }

    private void SupportClick(object sender, RoutedEventArgs e) => openLink(SupportUrl);
    private void CloseClick(object sender, RoutedEventArgs e) => Close();

    private async void CopyClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not string name || button.Content is not TextBlock glyph) return;
        try { Clipboard.SetText(name); }
        catch (Exception error) when (error is COMException or ExternalException or InvalidOperationException or System.ComponentModel.Win32Exception) { return; }

        glyph.Text = CopiedGlyph;
        if (copyFeedback.Remove(button, out var previous)) previous.Cancel();
        var pending = new CancellationTokenSource();
        copyFeedback[button] = pending;
        try { await Task.Delay(1200, pending.Token); }
        catch (OperationCanceledException) { return; }
        if (!copyFeedback.TryGetValue(button, out var current) || current != pending) return;
        copyFeedback.Remove(button);
        glyph.Text = CopyGlyph;
    }
}
