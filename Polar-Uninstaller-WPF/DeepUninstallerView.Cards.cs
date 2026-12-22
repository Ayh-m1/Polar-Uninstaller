using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using PolarUninstallerWpf.Services;

namespace PolarUninstallerWpf;

/// <summary>The card view and the card that grows when it is opened. Its buttons press the page's
/// own removal buttons, so both views go through exactly the same checks.</summary>
public partial class DeepUninstallerView
{
    private bool cards = true;
    private ProgramCard? openCard;
    private Border? openPanel;
    private readonly Button viewToggle = new() { Width = 46, Height = 46, Padding = new Thickness(0), Margin = new Thickness(8, 0, 0, 0) };

    private void InitializeCards()
    {
        cards = settingsService.Load().ProgramCards;
        viewToggle.Style = (Style)FindResource("ChromeButton");
        viewToggle.Click += (_, _) =>
        {
            cards = !cards;
            ApplyCardMode();
            _ = SafeTasks.Run(() => settingsService.SaveAsync(settingsService.Load() with { ProgramCards = cards }), "Save program view");
        };
        language.Set(viewToggle, ToolTipProperty, ViewToggleLabel);
        language.Set(viewToggle, System.Windows.Automation.AutomationProperties.NameProperty, ViewToggleLabel);
        DockPanel.SetDock(viewToggle, Dock.Right);
        ((DockPanel)SortSelector.Parent).Children.Insert(0, viewToggle);
        List.SelectionChanged += (_, _) => { if (openCard is not null && !(List.SelectedItems.Count == 1 && ReferenceEquals(List.SelectedItem, openCard))) CloseCard(); };
        List.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, e) => { if (e.VerticalChange != 0) CloseCard(); }));
        List.SizeChanged += (_, _) => CloseCard();
        List.IsEnabledChanged += (_, _) => CloseCard();
        List.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || !cards || SelectionLocked || List.SelectedItems.Count != 1 || List.SelectedItem is not ProgramCard card ||
                List.ItemContainerGenerator.ContainerFromItem(card) is not ListBoxItem row) return;
            e.Handled = true;
            OpenCard(card, row);
        };
        ApplyCardMode();
    }

    private string ViewToggleLabel(bool lang) => cards
        ? BidiText.Localize(lang, "Switch to list view", "التبديل إلى عرض القائمة")
        : BidiText.Localize(lang, "Switch to cards view", "التبديل إلى عرض البطاقات");

    private static Canvas ViewToggleIcon(bool showListIcon)
    {
        // The button previews the other view: rows while cards are open, and a square grid while rows are open.
        string data = showListIcon
            ? "M 2,4.5 H 16 M 2,9 H 16 M 2,13.5 H 16"
            : "M 2.5,2.5 H 7.5 V 7.5 H 2.5 Z M 10.5,2.5 H 15.5 V 7.5 H 10.5 Z M 2.5,10.5 H 7.5 V 15.5 H 2.5 Z M 10.5,10.5 H 15.5 V 15.5 H 10.5 Z";
        var path = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse(data),
            StrokeThickness = 1.8,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round
        };
        path.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "ChromeText");
        var icon = new Canvas { Width = 18, Height = 18 };
        icon.Children.Add(path);
        return icon;
    }

    private void ApplyCardMode()
    {
        CloseCard();
        List.ItemTemplate = (DataTemplate)Resources[cards ? "CardTemplate" : "RowTemplate"];
        List.ItemsPanel = (ItemsPanelTemplate)Resources[cards ? "CardPanel" : "RowPanel"];
        viewToggle.Content = ViewToggleIcon(cards);
        string label = ViewToggleLabel(arabic);
        viewToggle.ToolTip = label;
        System.Windows.Automation.AutomationProperties.SetName(viewToggle, label);
    }

    private void OpenCard(ProgramCard card, FrameworkElement source)
    {
        if (!cards || ReferenceEquals(openCard, card)) return;
        CloseCard();
        double layerWidth = OpenLayer.ActualWidth, layerHeight = OpenLayer.ActualHeight;
        if (layerWidth < 260 || layerHeight < 200) return;
        var origin = source.TranslatePoint(new Point(0, 0), OpenLayer);
        var from = new Rect(origin.X, origin.Y, Math.Max(1, source.ActualWidth), Math.Max(1, source.ActualHeight));
        double width = Math.Min(480, layerWidth), height = Math.Min(344, layerHeight);
        var to = new Rect(Math.Clamp(from.X + (from.Width - width) / 2, 0, layerWidth - width), Math.Clamp(from.Y + (from.Height - height) / 2, 0, layerHeight - height), width, height);

        var icon = new ProgramIconView { Width = 76, Height = 76, DataContext = card, HorizontalAlignment = HorizontalAlignment.Left };
        var wash = new Border { CornerRadius = new CornerRadius(22), IsHitTestVisible = false };
        var colour = new IconWash { CornerRadius = new CornerRadius(22) };
        colour.SetBinding(IconWash.SourceProperty, new Binding(nameof(ProgramIconView.IconSource)) { Source = icon });
        wash.Child = colour;

        var close = new Button { Content = "×", Width = 36, Height = 36, Padding = new Thickness(0), FontSize = 20, Style = (Style)FindResource("ChromeButton"), Background = Brushes.Transparent, BorderBrush = Brushes.Transparent, VerticalAlignment = VerticalAlignment.Top, ToolTip = L("Close", "إغلاق") };
        System.Windows.Automation.AutomationProperties.SetName(close, L("Close", "إغلاق"));
        close.Click += (_, _) => CloseCard();
        var top = new DockPanel();
        DockPanel.SetDock(close, Dock.Right); top.Children.Add(close); top.Children.Add(icon);

        var name = new TextBlock { Text = card.Name, FontSize = 22, FontWeight = FontWeights.Bold, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = card.Name, Margin = new Thickness(0, 14, 0, 8) };
        name.SetResourceReference(TextBlock.ForegroundProperty, "HomeTextBrush");
        var facts = new Grid();
        facts.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        facts.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        void Fact(string label, string value)
        {
            int row = facts.RowDefinitions.Count;
            facts.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var caption = new TextBlock { Text = label, FontSize = 13, Margin = new Thickness(0, 2, 18, 2) };
            caption.SetResourceReference(TextBlock.ForegroundProperty, "HomeDimBrush");
            var text = new TextBlock { FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = value, Margin = new Thickness(0, 2, 0, 2) };
            LocalizedPresentation.SetRuns(text, DisplayFormat.Isolate(value.Replace("\u2066", "").Replace("\u2069", "")));
            text.SetResourceReference(TextBlock.ForegroundProperty, "HomeTextBrush");
            Grid.SetRow(caption, row); Grid.SetRow(text, row); Grid.SetColumn(text, 1);
            facts.Children.Add(caption); facts.Children.Add(text);
        }
        Fact(L("Size", "الحجم"), card.Size);
        Fact(L("Version", "الإصدار"), card.Version);
        Fact(L("Publisher", "الناشر"), card.Publisher);
        Fact(L("Location", "المكان"), card.Location);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom };
        actions.Children.Add(Twin(Deep, "PrimaryButton"));
        actions.Children.Add(Twin(Games, "ChromeButton"));
        actions.Children.Add(Twin(advancedDeepRemoval, "ChromeButton"));

        var content = new DockPanel { Margin = new Thickness(24, 20, 20, 22), LastChildFill = true };
        DockPanel.SetDock(top, Dock.Top); DockPanel.SetDock(name, Dock.Top); DockPanel.SetDock(actions, Dock.Bottom);
        content.Children.Add(top); content.Children.Add(name); content.Children.Add(actions); content.Children.Add(facts);
        var panel = new Border { CornerRadius = new CornerRadius(23), BorderThickness = new Thickness(1.5), ClipToBounds = true, Child = new Grid { Children = { wash, content } } };
        panel.SetResourceReference(Border.BackgroundProperty, "ChromeSecondaryBackground");
        panel.SetResourceReference(Border.BorderBrushProperty, "ChromeAccent");
        panel.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; CloseCard(); source.Focus(); } };
        KeyboardNavigation.SetTabNavigation(panel, KeyboardNavigationMode.Cycle);

        openCard = card; openPanel = panel;
        OpenLayer.Children.Add(panel);
        Motion.Expand(panel, from, to);
        Motion.Appear(content, 120, 220);
    }

    private Button Twin(Button original, string style)
    {
        var twin = new Button { Style = (Style)FindResource(style), MinHeight = 44, Margin = new Thickness(0, 0, 8, 0) };
        foreach (var property in new[] { ContentProperty, IsEnabledProperty, VisibilityProperty, ToolTipProperty })
            twin.SetBinding(property, new Binding(property.Name) { Source = original });
        ToolTipService.SetShowOnDisabled(twin, true);
        twin.Click += (_, _) => { CloseCard(); original.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, original)); };
        return twin;
    }

    private void CloseCard()
    {
        if (openPanel is not { } panel) return;
        openPanel = null; openCard = null;
        panel.IsHitTestVisible = false;
        Motion.Fade(panel, 0, 0, 140);
        Decor.RemoveLater(OpenLayer, panel, 160);
    }
}
