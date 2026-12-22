using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using PolarUninstallerWpf.Services;

namespace PolarUninstallerWpf;

/// <summary>The round chat button in the bottom corner. It opens a short menu for reports, support and Discord.</summary>
public partial class MainWindow
{
    private const string BubbleShape = "M12 3 C6.5 3 2.5 6.6 2.5 11 C2.5 13.4 3.7 15.5 5.6 17 L5 21 L9.2 18.7 C10.1 18.9 11 19 12 19 C17.5 19 21.5 15.4 21.5 11 C21.5 6.6 17.5 3 12 3 Z";
    private const string HeartShape = "M12 14.8 L8.9 11.7 A2.05 2.05 0 0 1 12 9.1 A2.05 2.05 0 0 1 15.1 11.7 Z";
    private readonly StackPanel contactMenu = new() { Visibility = Visibility.Collapsed, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 0, 12) };
    private Button? contactButton;
    private bool? contactArabic;
    private bool contactReady;
    private Ellipse? contactRipple;
    private readonly System.Windows.Threading.DispatcherTimer knockTimer = new() { Interval = TimeSpan.FromSeconds(35) };

    private void BuildContact()
    {
        if (contactArabic == arabic) return;
        contactArabic = arabic;
        if (!contactReady)
        {
            contactReady = true;
            knockTimer.Tick += (_, _) => { knockTimer.Interval = TimeSpan.FromSeconds(60); Knock(); };
            Closed += (_, _) => knockTimer.Stop();
            knockTimer.Start();
            PreviewMouseDown += (_, _) => { if (!ContactLayer.IsMouseOver) CloseContact(); };
            PreviewKeyDown += (_, e) =>
            {
                if (e.Key != Key.Escape || contactMenu.Visibility != Visibility.Visible) return;
                e.Handled = true;
                CloseContact();
                contactButton?.Focus();
            };
        }
        ContactLayer.Children.Clear();
        // The menu is kept across language changes, so it must leave its old parent first.
        if (contactMenu.Parent is Panel previous) previous.Children.Remove(contactMenu);
        contactMenu.Children.Clear();
        contactMenu.Visibility = Visibility.Collapsed;
        ContactLayer.FlowDirection = arabic ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        ContactLayer.HorizontalAlignment = arabic ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        // The activity bar gives up this corner, so the button never sits on top of its controls.
        LogBorder.Padding = arabic ? new Thickness(82, 5, 18, 5) : new Thickness(18, 5, 82, 5);

        AddContactRow("report", L("Report a problem", "أبلغ عن مشكلة"), L("Or suggest an idea", "أو اقترح فكرة"), OpenFeedback);
        AddContactRow("heart", L("Support the project", "ادعم المشروع"), L("Goes to the original developer", "يصل إلى المطوّر الأصلي"), OpenSupport);
        AddContactRow("discord", L("Discord", "ديسكورد"), L("The original project's server", "سيرفر المشروع الأصلي"), () => OpenCommunityLink("https://discord.gg/plr"));

        var pulse = new Ellipse { Width = 54, Height = 54, Opacity = 0, IsHitTestVisible = false, RenderTransformOrigin = new Point(.5, .5), RenderTransform = new ScaleTransform(1, 1) };
        pulse.SetResourceReference(Shape.FillProperty, "ChromeAccent");
        contactButton = new Button { Style = (Style)Application.Current.Resources["PrimaryButton"], Width = 54, Height = 54, Padding = new Thickness(0), Content = ContactGlyph(false), ToolTip = L("Help and support", "المساعدة والدعم") };
        CalmHover.SetRadius(contactButton, new CornerRadius(27));
        System.Windows.Automation.AutomationProperties.SetName(contactButton, L("Help and support", "المساعدة والدعم"));
        contactButton.Click += (_, _) => { if (contactMenu.Visibility == Visibility.Visible) CloseContact(); else OpenContact(); };
        var corner = new Grid { HorizontalAlignment = HorizontalAlignment.Right, Children = { pulse, contactButton } };

        ContactLayer.Children.Add(new StackPanel { Children = { contactMenu, corner } });
        contactRipple = pulse;
    }

    private void AddContactRow(string icon, string title, string note, Action action)
    {
        var badge = new Border { Width = 42, Height = 42, CornerRadius = new CornerRadius(21), Margin = new Thickness(0, 0, 14, 0) };
        badge.SetResourceReference(Border.BackgroundProperty, "AccentButtonBackground");
        var glyph = SidebarIcons.Create(icon, (Brush)Application.Current.Resources["ChromeAccentText"], 21);
        glyph.SetResourceReference(glyph.Stroke is null ? Shape.FillProperty : Shape.StrokeProperty, "ChromeAccentText");
        badge.Child = glyph;
        var name = new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeights.Bold };
        name.SetResourceReference(TextBlock.ForegroundProperty, "HomeTextBrush");
        var detail = new TextBlock { Text = note, FontSize = 12 };
        detail.SetResourceReference(TextBlock.ForegroundProperty, "HomeDimBrush");
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { name, detail } };
        var row = new Button { Style = (Style)Application.Current.Resources["ChromeButton"], Width = 280, MinHeight = 64, Padding = new Thickness(12, 9, 16, 9), Margin = new Thickness(0, 0, 0, 8), HorizontalContentAlignment = HorizontalAlignment.Left, Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { badge, words } } };
        CalmHover.SetRadius(row, new CornerRadius(20));
        row.SetResourceReference(Control.BackgroundProperty, "ChromeSecondaryBackground");
        System.Windows.Automation.AutomationProperties.SetName(row, title);
        System.Windows.Automation.AutomationProperties.SetHelpText(row, note);
        row.Click += (_, _) => { CloseContact(); action(); };
        contactMenu.Children.Add(row);
    }

    private static FrameworkElement ContactGlyph(bool open)
    {
        var glyph = new Grid { Width = 28, Height = 28 };
        void Add(string shape, bool filled)
        {
            var path = new Path { Data = Geometry.Parse(shape), StrokeThickness = open ? 2.4 : 1.9, StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
            path.SetResourceReference(filled ? Shape.FillProperty : Shape.StrokeProperty, "ChromeAccentText");
            glyph.Children.Add(new Viewbox { Child = new Canvas { Width = 24, Height = 24, Children = { path } } });
        }
        if (open) Add("M6 6 L18 18 M18 6 L6 18", false);
        else { Add(BubbleShape, false); Add(HeartShape, true); }
        return glyph;
    }

    private void OpenContact()
    {
        if (contactButton is null) return;
        contactMenu.Visibility = Visibility.Visible;
        SetContactGlyph(true);
        for (int index = 0; index < contactMenu.Children.Count; index++)
            Motion.Enter(contactMenu.Children[index], 18, (contactMenu.Children.Count - 1 - index) * 50, 240);
    }

    private void CloseContact()
    {
        if (contactMenu.Visibility != Visibility.Visible) return;
        contactMenu.Visibility = Visibility.Collapsed;
        SetContactGlyph(false);
    }

    private void SetContactGlyph(bool open)
    {
        if (contactButton is null) return;
        var glyph = ContactGlyph(open);
        contactButton.Content = glyph;
        Motion.Pop(glyph);
    }

    /// <summary>Two quick taps with a soft ripple after each, like someone knocking. Once a minute, half-way
    /// between two notices, and never while the app is busy.</summary>
    private void Knock()
    {
        if (!Motion.Enabled || contactButton is null || BannerMustWait()) return;
        var lean = new RotateTransform();
        var push = new TranslateTransform();
        contactButton.RenderTransformOrigin = new Point(.5, .5);
        contactButton.RenderTransform = new TransformGroup { Children = { lean, push } };
        double inward = arabic ? 5 : -5;
        lean.BeginAnimation(RotateTransform.AngleProperty, Taps(arabic ? -9 : 9));
        push.BeginAnimation(TranslateTransform.XProperty, Taps(inward));
        push.BeginAnimation(TranslateTransform.YProperty, Taps(-6));
        if (contactRipple?.RenderTransform is not ScaleTransform scale) return;
        var wave = new Duration(TimeSpan.FromMilliseconds(300));
        var twice = new RepeatBehavior(2);
        var begin = TimeSpan.FromMilliseconds(110);
        var grow = new DoubleAnimation(1, 1.6, wave) { BeginTime = begin, RepeatBehavior = twice, FillBehavior = FillBehavior.Stop };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
        contactRipple.BeginAnimation(OpacityProperty, new DoubleAnimation(.4, 0, wave) { BeginTime = begin, RepeatBehavior = twice, FillBehavior = FillBehavior.Stop });

        static DoubleAnimationUsingKeyFrames Taps(double reach)
        {
            var taps = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
            void At(int milliseconds, double value) => taps.KeyFrames.Add(new EasingDoubleKeyFrame(value, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(milliseconds)), new SineEase { EasingMode = EasingMode.EaseInOut }));
            At(0, 0); At(100, reach); At(190, -reach * .2); At(270, 0);
            At(330, 0); At(430, reach); At(520, -reach * .2); At(640, 0);
            return taps;
        }
    }
}
