using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using PolarUninstallerWpf.Services;
using Path = System.Windows.Shapes.Path;

namespace PolarUninstallerWpf;

/// <summary>
/// The What's New page content. It reads its colours from the active theme
/// resources, keeps the installed version selected dynamically, and renders
/// both enriched release data and legacy plain-string changelogs.
/// </summary>
public sealed class ReleaseNotesView : UserControl
{
    private const string WrenchGeometry =
        "M14.7 6.3a1 1 0 0 0 0 1.4l1.6 1.6a1 1 0 0 0 1.4 0l3.77-3.77a6 6 0 0 1-7.94 7.94l-6.91 6.91a2.12 2.12 0 0 1-3-3l6.91-6.91a6 6 0 0 1 7.94-7.94l-3.76 3.76z";
    private const string TrendingGeometry = "M22 7 L13.5 15.5 L8.5 10.5 L2 17 M16 7 H22 V13";
    private const string CheckGeometry = "M4 12 L9.5 17.5 L20 6.5";
    private const string ChevronGeometry = "M7.5 10 L12 14.5 L16.5 10";

    private readonly bool arabic;
    private readonly ReleaseNote? release;
    private readonly IReadOnlyList<ReleaseNote> earlierReleases;
    private readonly List<Action<ReleaseNotesPalette>> paletteUpdates = new();
    private readonly Dictionary<string, TabVisuals> tabVisuals = new();
    private ReleaseNotesPalette palette;
    private ReleaseNotesCardGrid? cardGrid;
    private StackPanel? earlierHost;
    private Button? showAllButton;
    private RotateTransform? chevronRotation;
    private string activeFilter = "all";
    private bool expanded;
    private bool earlierBuilt;

    private sealed record TabVisuals(Button Button, Border Badge, TextBlock Count, TextBlock Label, string LabelText, int CountValue);

    public ReleaseNotesPalette Palette => palette;

    public ReleaseNotesView(bool arabic) : this(arabic, null, null, false)
    {
    }

    /// <summary>Creates a preview for a specific release; production uses the installed version.</summary>
    public ReleaseNotesView(bool arabic, ReleaseNote release, IReadOnlyList<ReleaseNote>? earlierReleases = null)
        : this(arabic, release, earlierReleases, true)
    {
    }

    private ReleaseNotesView(bool arabic, ReleaseNote? explicitRelease, IReadOnlyList<ReleaseNote>? explicitEarlier, bool useExplicit)
    {
        this.arabic = arabic;
        FlowDirection = arabic ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        Background = Brushes.Transparent;
        palette = ReleaseNotesPalette.FromResources(Application.Current?.Resources ?? new ResourceDictionary());

        var allReleases = ReleaseNotesService.Load(arabic);
        if (useExplicit && explicitRelease is not null)
        {
            release = explicitRelease;
            if (explicitEarlier is not null)
                earlierReleases = explicitEarlier;
            else
            {
                int index = FindReleaseIndex(allReleases, explicitRelease.Version);
                earlierReleases = index >= 0 ? allReleases.Skip(index + 1).ToArray() : Array.Empty<ReleaseNote>();
            }
        }
        else
        {
            release = ReleaseNotesService.FindCurrent(allReleases, AppInfo.Version);
            int index = release is null ? -1 : FindReleaseIndex(allReleases, release.Version);
            earlierReleases = index >= 0 ? allReleases.Skip(index + 1).ToArray() : Array.Empty<ReleaseNote>();
        }

        Loaded += (_, _) => CalmThemeBrushes.Changed += OnThemeChanged;
        Unloaded += (_, _) => CalmThemeBrushes.Changed -= OnThemeChanged;

        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Background = Brushes.Transparent,
            Focusable = false
        };
        var outer = new Border
        {
            Padding = new Thickness(44, 40, 44, 40),
            Background = Brushes.Transparent
        };
        var panel = new StackPanel
        {
            MaxWidth = 1000,
            HorizontalAlignment = HorizontalAlignment.Center,
            Width = 1000
        };
        outer.SizeChanged += (_, e) =>
        {
            double available = Math.Max(0, e.NewSize.Width - outer.Padding.Left - outer.Padding.Right);
            panel.Width = Math.Min(1000, available);
        };
        outer.Child = panel;
        scroll.Content = outer;
        Content = scroll;

        BuildTitle(panel);
        if (release is null)
        {
            var missing = new TextBlock
            {
                Text = T("NotesNoReleaseNotes", AppInfo.Version),
                FontSize = 17,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignmentForFlow,
                Margin = new Thickness(0, 24, 0, 0)
            };
            Register(p => missing.Foreground = B(p.TextMuted));
            panel.Children.Add(missing);
            return;
        }

        panel.Children.Add(BuildHero(release));
        panel.Children.Add(BuildSectionHeader(release));

        cardGrid = new ReleaseNotesCardGrid { Margin = new Thickness(0, 20, 0, 0) };
        AutomationProperties.SetAutomationId(cardGrid, "NotesCards");
        int cardIndex = 0;
        foreach (var change in release.Changes)
        {
            var card = BuildChangeCard(change, cardIndex, "NotesCard_" + cardIndex);
            cardIndex++;
            card.Visibility = MatchesFilter(change, activeFilter) ? Visibility.Visible : Visibility.Collapsed;
            cardGrid.Children.Add(card);
        }
        panel.Children.Add(cardGrid);
        panel.Children.Add(BuildFooter());
        earlierHost = new StackPanel { Visibility = Visibility.Collapsed };
        AutomationProperties.SetAutomationId(earlierHost, "NotesEarlier");
        panel.Children.Add(earlierHost);
        UpdateAllTabs();
    }

    // WPF mirrors HorizontalAlignment/TextAlignment/Margin/Padding when
    // FlowDirection is RightToLeft, so logical "Left/Right" values describe the
    // leading/trailing edges in both writing directions.
    private TextAlignment TextAlignmentForFlow => TextAlignment.Left;
    private HorizontalAlignment LeadingAlignment => HorizontalAlignment.Left;
    private HorizontalAlignment TrailingAlignment => HorizontalAlignment.Right;

    private string T(string key, params object[] values) => BrowserText.Get(key, arabic, values);

    private string DataText(string? text) => string.IsNullOrEmpty(text) ? "" : arabic ? BidiText.IsolateLatin(text) : text;

    /// <summary>Card titles may mix Arabic with Latin/technical runs. Every
    /// Latin run is wrapped in its own LTR isolate (the Unicode equivalent of
    /// &lt;bdi dir="ltr"&gt;), and a Latin-leading title is additionally wrapped in
    /// an auto-direction isolate so trailing punctuation stays on the correct
    /// side. Titles always wrap; they are never trimmed with an ellipsis.</summary>
    private string MixedText(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        if (!arabic) return text;
        string isolated = BidiText.IsolateLatin(text);
        char first = text.FirstOrDefault(c => !char.IsWhiteSpace(c));
        if (first is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9'))
            return "\u2068" + isolated + "\u2069";
        return isolated;
    }

    private string Uppercase(string text) => arabic ? text : text.ToUpperInvariant();

    private static Thickness TrailingGap(double gap) => new(0, 0, gap, 0);
    private static Thickness MirroredPadding(double leading, double top, double trailing, double bottom) =>
        new(leading, top, trailing, bottom);

    private static SolidColorBrush B(Color color) => new(color);

    private void Register(Action<ReleaseNotesPalette> apply)
    {
        apply(palette);
        paletteUpdates.Add(apply);
    }

    private void OnThemeChanged()
    {
        if (Dispatcher.CheckAccess())
            RefreshPalette();
        else
            Dispatcher.BeginInvoke(new Action(RefreshPalette));
    }

    private void RefreshPalette()
    {
        palette = ReleaseNotesPalette.FromResources(Application.Current?.Resources ?? new ResourceDictionary());
        foreach (var update in paletteUpdates) update(palette);
    }

    private static int FindReleaseIndex(IReadOnlyList<ReleaseNote> releases, string version)
    {
        string target = version.Trim().TrimStart('v', 'V');
        for (int index = 0; index < releases.Count; index++)
            if (string.Equals(releases[index].Version.Trim().TrimStart('v', 'V'), target, StringComparison.OrdinalIgnoreCase))
                return index;
        return -1;
    }

    private void BuildTitle(StackPanel panel)
    {
        var title = new TextBlock
        {
            Text = T("NotesTitle"),
            FontSize = 40,
            LineHeight = 40 * 1.45,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignmentForFlow,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        title.SetResourceReference(TextBlock.FontFamilyProperty, "DisplayFont");
        title.SetResourceReference(TextBlock.FontWeightProperty, "DisplayWeight");
        Register(p => title.Foreground = B(p.Text));
        panel.Children.Add(title);

        var subtitle = new TextBlock
        {
            Text = T("NotesSubtitle"),
            FontSize = 16,
            LineHeight = 16 * (arabic ? 1.6 : 1.5),
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignmentForFlow,
            Margin = new Thickness(0, 8, 0, 0)
        };
        Register(p => subtitle.Foreground = B(p.TextMuted));
        panel.Children.Add(subtitle);
    }

    private Border BuildHero(ReleaseNote note)
    {
        var heroGrid = new Grid();
        var hero = new Border
        {
            CornerRadius = UiRadii.HeroRadius,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(36, 32, 36, 32),
            Margin = new Thickness(0, 28, 0, 0),
            ClipToBounds = true,
            Child = heroGrid
        };
        AutomationProperties.SetAutomationId(hero, "NotesHero");
        Register(p =>
        {
            hero.Background = B(p.Surface);
            hero.BorderBrush = B(p.Border);
        });

        // The decorative crystal lives on a Canvas overlay: Canvas measures to
        // zero, so the crystal never adds layout height and the hero always
        // hugs its real content. The hero border clips it.
        var snowflakeCanvas = new Canvas
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            IsHitTestVisible = false
        };
        var snowflake = CreateSnowflake();
        AutomationProperties.SetAutomationId(snowflake, "NotesSnowflake");
        Register(p =>
        {
            snowflake.Stroke = new SolidColorBrush(p.Accent) { Opacity = 0.20 };
        });
        snowflakeCanvas.Children.Add(snowflake);
        heroGrid.Children.Add(snowflakeCanvas);

        var content = new StackPanel
        {
            HorizontalAlignment = LeadingAlignment,
            MaxWidth = 640
        };
        heroGrid.Children.Add(content);

        void UpdateCrystal(double innerWidth)
        {
            // Trailing edge: right in LTR, left in RTL. Canvas mirrors child
            // offsets in RTL, so the same value puts the crystal on the left
            // there; negative offsets push it partly outside the clipped hero.
            Canvas.SetLeft(snowflake, Math.Max(0, innerWidth - 340 + 70));
            Canvas.SetTop(snowflake, -60);
            snowflake.Visibility = innerWidth >= 760 ? Visibility.Visible : Visibility.Collapsed;
        }

        void AddRow(UIElement child, double topGap)
        {
            if (child is FrameworkElement element)
                element.Margin = new Thickness(0, content.Children.Count == 0 ? 0 : topGap, 0, 0);
            content.Children.Add(child);
        }

        // Pill row: current version, improvements count, fixes count.
        var pillRow = new ReleaseNotesWrapPanel { HorizontalGap = 10, VerticalGap = 10 };
        AutomationProperties.SetAutomationId(pillRow, "NotesPills");
        var currentPill = new Border
        {
            CornerRadius = UiRadii.ChipRadius,
            Padding = new Thickness(12, 6, 12, 6),
            Child = new TextBlock
            {
                Text = Uppercase(T("NotesCurrentVersion")),
                FontSize = 12,
                FontWeight = FontWeights.Bold,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        var currentPillText = (TextBlock)currentPill.Child;
        Register(p =>
        {
            currentPill.Background = B(p.AccentTint);
            currentPillText.Foreground = B(p.Accent);
        });
        pillRow.Children.Add(currentPill);

        if (note.ImprovementCount > 0)
        {
            var pill = BuildCountPill(T("NotesImprovements"), note.ImprovementCount, false, TrendingGeometry);
            pillRow.Children.Add(pill);
        }
        if (note.FixCount > 0)
        {
            var pill = BuildCountPill(T("NotesFixes"), note.FixCount, true, WrenchGeometry);
            pillRow.Children.Add(pill);
        }
        AddRow(pillRow, 18);

        // Version number, always LTR even inside the Arabic layout.
        var version = new TextBlock
        {
            Text = "v" + note.Version,
            FontSize = 80,
            LineHeight = 80,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            FontWeight = FontWeights.Bold,
            TextWrapping = TextWrapping.NoWrap,
            FlowDirection = FlowDirection.LeftToRight,
            TextAlignment = TextAlignment.Left,
            HorizontalAlignment = LeadingAlignment
        };
        AutomationProperties.SetAutomationId(version, "NotesVersion");
        version.SetResourceReference(TextBlock.FontFamilyProperty, "InterFont");
        Register(p => version.Foreground = B(p.Highlight));
        AddRow(version, 18);

        if (note.HasSummary)
        {
            var summary = new TextBlock
            {
                Text = MixedText(note.Summary),
                FontSize = 20,
                LineHeight = 20 * (arabic ? 1.55 : 1.45),
                LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 520,
                TextAlignment = TextAlignmentForFlow,
                HorizontalAlignment = LeadingAlignment
            };
            Register(p => summary.Foreground = B(p.Text));
            AddRow(summary, 18);
        }

        if (note.Highlights.Count > 0)
        {
            var highlightRow = new ReleaseNotesWrapPanel { HorizontalGap = 10, VerticalGap = 10 };
            AutomationProperties.SetAutomationId(highlightRow, "NotesHighlights");
            foreach (var highlight in note.Highlights)
            {
                var chipIcon = CreateIcon(CheckGeometry, 14, 2);
                var chipText = new TextBlock
                {
                    Text = MixedText(highlight),
                    FontSize = 14,
                    FontWeight = FontWeights.Medium,
                    VerticalAlignment = VerticalAlignment.Center,
                    FlowDirection = arabic ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
                    TextWrapping = TextWrapping.Wrap,
                    TextAlignment = TextAlignmentForFlow
                };
                var chipGrid = new Grid();
                chipGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                chipGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                chipIcon.Margin = TrailingGap(7);
                chipIcon.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(chipIcon, 0);
                Grid.SetColumn(chipText, 1);
                chipGrid.Children.Add(chipIcon);
                chipGrid.Children.Add(chipText);
                var chip = new Border
                {
                    CornerRadius = UiRadii.ChipRadius,
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(14, 8, 14, 8),
                    Child = chipGrid
                };
                Register(p =>
                {
                    chip.Background = B(p.HighlightChipBackground);
                    chip.BorderBrush = B(p.HighlightChipBorder);
                    chipIcon.Stroke = B(p.Highlight);
                    chipText.Foreground = B(p.Text);
                });
                highlightRow.Children.Add(chip);
            }
            AddRow(highlightRow, 18);
        }

        void UpdateHeroLayout()
        {
            double innerWidth = heroGrid.ActualWidth;
            if (innerWidth <= 0) return;
            bool showSnowflake = innerWidth >= 760;
            snowflake.Visibility = showSnowflake ? Visibility.Visible : Visibility.Collapsed;
            content.MaxWidth = showSnowflake ? Math.Min(640, Math.Max(320, innerWidth - 288)) : 640;
            UpdateCrystal(innerWidth);
        }
        heroGrid.SizeChanged += (_, _) => UpdateHeroLayout();
        heroGrid.Loaded += (_, _) => UpdateHeroLayout();

        return hero;
    }

    private Border BuildCountPill(string label, int count, bool fixTone, string geometry)
    {
        var icon = CreateIcon(geometry, 16, 1.9);
        icon.Margin = TrailingGap(6);
        var countText = new TextBlock
        {
            Text = count.ToString(CultureInfo.InvariantCulture),
            FontSize = 13,
            FontWeight = FontWeights.Bold,
            VerticalAlignment = VerticalAlignment.Center,
            FlowDirection = FlowDirection.LeftToRight
        };
        countText.Margin = TrailingGap(4);
        var labelText = new TextBlock
        {
            Text = label,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        content.Children.Add(icon);
        content.Children.Add(countText);
        content.Children.Add(labelText);
        var pill = new Border
        {
            CornerRadius = UiRadii.ChipRadius,
            Padding = new Thickness(12, 6, 12, 6),
            Child = content
        };
        Register(p =>
        {
            Color tone = fixTone ? p.Accent : p.Accent2;
            pill.Background = B(fixTone ? p.AccentTint : p.Accent2Tint);
            icon.Stroke = B(tone);
            countText.Foreground = B(tone);
            labelText.Foreground = B(tone);
        });
        return pill;
    }

    private Path CreateIcon(string geometry, double size, double strokeThickness)
    {
        return new Path
        {
            Data = Geometry.Parse(geometry),
            Width = size,
            Height = size,
            Stretch = Stretch.Uniform,
            StrokeThickness = strokeThickness,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            // WPF mirrors vector shapes in RightToLeft; status and card icons
            // must keep their true orientation in Arabic.
            FlowDirection = FlowDirection.LeftToRight,
            IsHitTestVisible = false,
            Focusable = false
        };
    }

    private static Path CreateSnowflake()
    {
        const double size = 340;
        const double center = size / 2;
        const double radius = 158;
        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            for (int arm = 0; arm < 6; arm++)
            {
                double angle = (-90 + arm * 60) * Math.PI / 180.0;
                double dx = Math.Cos(angle), dy = Math.Sin(angle);
                var tip = new Point(center + dx * radius, center + dy * radius);
                context.BeginFigure(new Point(center, center), false, false);
                context.LineTo(tip, true, true);
                foreach (double fraction in new[] { 0.44, 0.70 })
                {
                    double distance = radius * fraction;
                    var origin = new Point(center + dx * distance, center + dy * distance);
                    double branchLength = radius * (1 - fraction) * 0.44;
                    foreach (int sign in new[] { -1, 1 })
                    {
                        double branchAngle = angle + sign * 42 * Math.PI / 180.0;
                        var branchTip = new Point(origin.X + Math.Cos(branchAngle) * branchLength,
                            origin.Y + Math.Sin(branchAngle) * branchLength);
                        context.BeginFigure(origin, false, false);
                        context.LineTo(branchTip, true, true);
                    }
                }
            }
        }
        geometry.Freeze();
        return new Path
        {
            Data = geometry,
            Width = size,
            Height = size,
            Stretch = Stretch.Fill,
            StrokeThickness = 2,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            IsHitTestVisible = false,
            Focusable = false,
            FlowDirection = FlowDirection.LeftToRight,
            RenderTransformOrigin = new Point(0.5, 0.5)
        };
    }

    private Grid BuildSectionHeader(ReleaseNote note)
    {
        var header = new Grid { Margin = new Thickness(0, 40, 0, 0) };
        AutomationProperties.SetAutomationId(header, "NotesHeader");
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        header.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var heading = new TextBlock
        {
            Text = T("NotesChangesIn", note.Version),
            FontSize = 24,
            FontWeight = FontWeights.Bold,
            LineHeight = 30,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            TextAlignment = TextAlignmentForFlow
        };
        Register(p => heading.Foreground = B(p.Text));
        AutomationProperties.SetAutomationId(heading, "NotesHeading");
        Grid.SetColumn(heading, 0);
        Grid.SetRow(heading, 0);
        header.Children.Add(heading);

        var tabsTrack = new Border
        {
            CornerRadius = UiRadii.TabTrackRadius,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(4),
            VerticalAlignment = VerticalAlignment.Center
        };
        Register(p =>
        {
            tabsTrack.Background = B(p.SurfaceSubtle);
            tabsTrack.BorderBrush = B(p.Border);
        });
        AutomationProperties.SetAutomationId(tabsTrack, "NotesTabs");
        var tabStack = new StackPanel { Orientation = Orientation.Horizontal };
        tabsTrack.Child = tabStack;

        var filters = new List<(string Key, string Label, int Count)>
        {
            ("all", T("NotesAllChanges"), note.Changes.Count)
        };
        if (note.ImprovementCount > 0)
            filters.Add(("improvement", T("NotesImprovements"), note.ImprovementCount));
        if (note.FixCount > 0)
            filters.Add(("fix", T("NotesBugFixes"), note.FixCount));

        var tabButtons = new List<Button>();
        foreach (var (key, label, count) in filters)
        {
            var labelText = new TextBlock
            {
                Text = label,
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            };
            var countText = new TextBlock
            {
                Text = count.ToString(CultureInfo.InvariantCulture),
                FontSize = 12,
                FontWeight = FontWeights.Bold,
                HorizontalAlignment = HorizontalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                FlowDirection = FlowDirection.LeftToRight
            };
            var badge = new Border
            {
                CornerRadius = UiRadii.BadgeRadius,
                MinWidth = 24,
                Height = 22,
                Padding = new Thickness(6, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = countText
            };
            var content = new StackPanel { Orientation = Orientation.Horizontal };
            labelText.Margin = TrailingGap(8);
            content.Children.Add(labelText);
            content.Children.Add(badge);

            var button = new Button
            {
                Style = Application.Current?.TryFindResource("ChromeButton") as Style,
                Content = content,
                Height = 44,
                MinHeight = 44,
                Padding = new Thickness(18, 0, 18, 0),
                BorderThickness = new Thickness(1),
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Cursor = Cursors.Hand,
                VerticalContentAlignment = VerticalAlignment.Center,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                Tag = key
            };
            CalmHover.SetRadius(button, UiRadii.TabButtonRadius);
            AutomationProperties.SetAutomationId(button, "NotesTab_" + key);
            button.Click += (_, _) => ApplyFilter(key);
            tabVisuals[key] = new TabVisuals(button, badge, countText, labelText, label, count);
            tabButtons.Add(button);
            tabStack.Children.Add(button);
        }
        for (int index = 1; index < tabButtons.Count; index++)
            tabButtons[index].Margin = new Thickness(0, 0, 4, 0);
        Register(p =>
        {
            foreach (var key in tabVisuals.Keys) UpdateTabVisual(key, p);
        });

        Grid.SetColumn(tabsTrack, 1);
        Grid.SetRow(tabsTrack, 0);
        tabsTrack.HorizontalAlignment = TrailingAlignment;
        header.Children.Add(tabsTrack);

        void UpdateHeaderLayout(double width)
        {
            bool narrow = width > 0 && width < 640;
            if (narrow)
            {
                Grid.SetColumn(tabsTrack, 0);
                Grid.SetRow(tabsTrack, 1);
                tabsTrack.HorizontalAlignment = LeadingAlignment;
                tabsTrack.Margin = new Thickness(0, 14, 0, 0);
            }
            else
            {
                Grid.SetColumn(tabsTrack, 1);
                Grid.SetRow(tabsTrack, 0);
                tabsTrack.HorizontalAlignment = TrailingAlignment;
                tabsTrack.Margin = new Thickness(0);
            }
        }
        header.SizeChanged += (_, e) => UpdateHeaderLayout(e.NewSize.Width);
        header.Loaded += (_, _) => UpdateHeaderLayout(header.ActualWidth);
        return header;
    }

    private void UpdateTabVisual(string key, ReleaseNotesPalette p)
    {
        if (!tabVisuals.TryGetValue(key, out var visuals)) return;
        bool active = string.Equals(activeFilter, key, StringComparison.Ordinal);
        // The Changes (non-fix) category keeps its red identity when its tab is active.
        bool changeTone = active && string.Equals(key, "improvement", StringComparison.Ordinal);
        if (changeTone)
        {
            visuals.Button.Background = B(p.Accent2Tint);
            visuals.Button.BorderBrush = B(p.Accent2);
            visuals.Button.Foreground = B(p.Accent2);
            visuals.Label.Foreground = B(p.Accent2);
            visuals.Badge.Background = B(p.Accent2);
            visuals.Count.Foreground = B(p.Surface);
        }
        else
        {
            visuals.Button.Background = active ? B(p.HighlightFill) : Brushes.Transparent;
            visuals.Button.BorderBrush = active ? B(p.HighlightFill) : Brushes.Transparent;
            visuals.Button.Foreground = active ? B(p.OnHighlight) : B(p.TextMuted);
            visuals.Label.Foreground = active ? B(p.OnHighlight) : B(p.TextMuted);
            visuals.Badge.Background = active ? B(p.BadgeActiveBackground) : B(p.BadgeInactiveBackground);
            visuals.Count.Foreground = active ? B(p.OnHighlight) : B(p.TextMuted);
        }
        CalmHover.SetKind(visuals.Button, active ? "Primary" : "");
        AutomationProperties.SetItemStatus(visuals.Button, active ? "pressed" : "not pressed");
        AutomationProperties.SetName(visuals.Button, $"{visuals.LabelText} {visuals.CountValue}");
    }

    private void UpdateAllTabs()
    {
        foreach (var key in tabVisuals.Keys) UpdateTabVisual(key, palette);
    }

    private void ApplyFilter(string key)
    {
        activeFilter = key;
        UpdateAllTabs();
        if (cardGrid is null) return;
        foreach (var child in cardGrid.Children.OfType<FrameworkElement>())
        {
            if (child.Tag is not ReleaseChange change) continue;
            child.Visibility = MatchesFilter(change, activeFilter) ? Visibility.Visible : Visibility.Collapsed;
        }
        cardGrid.InvalidateMeasure();
    }

    private static bool MatchesFilter(ReleaseChange change, string filter) => filter switch
    {
        "fix" => change.IsFix,
        "improvement" => change.IsImprovement,
        _ => true
    };

    private Border BuildChangeCard(ReleaseChange change, int index, string automationId = "NotesCard")
    {
        bool fix = change.IsFix;
        var card = new Border
        {
            CornerRadius = UiRadii.CardRadius,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(24),
            RenderTransform = new TranslateTransform(0, 0),
            RenderTransformOrigin = new Point(0.5, 0.5),
            Tag = change
        };
        AutomationProperties.SetAutomationId(card, automationId);
        AutomationProperties.SetName(card, change.Title);
        var translate = (TranslateTransform)card.RenderTransform;
        bool hovered = false;

        var icon = CreateIcon(fix ? WrenchGeometry : TrendingGeometry, 22, 1.9);
        var iconTile = new Border
        {
            Width = 44,
            Height = 44,
            CornerRadius = UiRadii.IconTileRadius,
            Child = icon
        };
        var typeLabel = new TextBlock
        {
            Text = Uppercase(T(fix ? "NotesFixed" : "NotesImproved")),
            FontSize = 12,
            FontWeight = FontWeights.Bold,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap
        };
        var header = new StackPanel { Orientation = Orientation.Horizontal };
        iconTile.Margin = TrailingGap(12);
        header.Children.Add(iconTile);
        header.Children.Add(typeLabel);

        var title = new TextBlock
        {
            Text = MixedText(change.Title),
            FontSize = 20,
            FontWeight = FontWeights.SemiBold,
            LineHeight = 20 * (arabic ? 1.4 : 1.3),
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.None,
            TextAlignment = TextAlignmentForFlow,
            Margin = new Thickness(0, 16, 0, 0)
        };

        var top = new StackPanel();
        top.Children.Add(header);
        top.Children.Add(title);

        TextBlock? body = null;
        if (!string.IsNullOrWhiteSpace(change.Body))
        {
            body = new TextBlock
            {
                Text = MixedText(change.Body),
                FontSize = 15,
                LineHeight = 15 * (arabic ? 1.7 : 1.6),
                LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignmentForFlow,
                Margin = new Thickness(0, 16, 0, 0)
            };
            top.Children.Add(body);
        }

        TextBlock? codeLabel = null;
        Border? codeBorder = null;
        TextBlock? codeText = null;
        if (change.HasCode)
        {
            var codeStack = new StackPanel { Margin = new Thickness(0, 16, 0, 0) };
            if (!string.IsNullOrWhiteSpace(change.CodeLabel))
            {
                codeLabel = new TextBlock
                {
                    Text = Uppercase(DataText(change.CodeLabel)),
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold,
                    TextWrapping = TextWrapping.Wrap,
                    TextAlignment = TextAlignmentForFlow,
                    Margin = new Thickness(0, 0, 0, 6)
                };
                codeStack.Children.Add(codeLabel);
            }
            codeText = new TextBlock
            {
                Text = change.Code,
                FontFamily = new FontFamily("Cascadia Mono, Consolas, Courier New"),
                FontSize = 13,
                LineHeight = 19,
                LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                TextWrapping = TextWrapping.Wrap,
                FlowDirection = FlowDirection.LeftToRight,
                TextAlignment = TextAlignment.Left
            };
            AutomationProperties.SetName(codeText, change.Code);
            codeBorder = new Border
            {
                CornerRadius = UiRadii.CodeRadius,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(14, 10, 14, 10),
                Child = codeText
            };
            codeStack.Children.Add(codeBorder);
            top.Children.Add(codeStack);
        }

        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(top, 0);
        layout.Children.Add(top);

        StackPanel? chipsBlock = null;
        TextBlock? chipsLabel = null;
        var chipBorders = new List<Border>();
        var chipTexts = new List<TextBlock>();
        if (change.HasChips)
        {
            chipsBlock = new StackPanel { Margin = new Thickness(0, 16, 0, 0) };
            if (!string.IsNullOrWhiteSpace(change.ChipsLabel))
            {
                chipsLabel = new TextBlock
                {
                    Text = Uppercase(DataText(change.ChipsLabel)),
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold,
                    TextWrapping = TextWrapping.Wrap,
                    TextAlignment = TextAlignmentForFlow,
                    Margin = new Thickness(0, 0, 0, 8)
                };
                chipsBlock.Children.Add(chipsLabel);
            }
            var chipWrap = new ReleaseNotesWrapPanel { HorizontalGap = 8, VerticalGap = 8 };
            foreach (var chipValue in change.ChipList)
            {
                var chipText = new TextBlock
                {
                    Text = MixedText(chipValue),
                    FontSize = 13,
                    FontWeight = FontWeights.Medium,
                    TextWrapping = TextWrapping.Wrap,
                    TextAlignment = TextAlignmentForFlow
                };
                if (!ContainsArabic(chipValue)) chipText.FlowDirection = FlowDirection.LeftToRight;
                var chip = new Border
                {
                    CornerRadius = UiRadii.ChipRadius,
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(12, 6, 12, 6),
                    Child = chipText
                };
                chipBorders.Add(chip);
                chipTexts.Add(chipText);
                chipWrap.Children.Add(chip);
            }
            chipsBlock.Children.Add(chipWrap);
            Grid.SetRow(chipsBlock, 1);
            layout.Children.Add(chipsBlock);
        }
        card.Child = layout;

        void ApplyCardPalette(ReleaseNotesPalette p)
        {
            Color tone = fix ? p.Accent : p.Accent2;
            card.Background = B(p.Surface);
            card.BorderBrush = B(hovered ? p.BorderStrong : p.Border);
            iconTile.Background = B(fix ? p.AccentTint : p.Accent2Tint);
            icon.Stroke = B(tone);
            typeLabel.Foreground = B(tone);
            title.Foreground = B(p.Text);
            if (body is not null) body.Foreground = B(p.TextMuted);
            if (codeLabel is not null) codeLabel.Foreground = B(p.TextFaint);
            if (codeBorder is not null) codeBorder.Background = B(p.CodeBackground);
            if (codeBorder is not null) codeBorder.BorderBrush = B(p.CodeBorder);
            if (codeText is not null) codeText.Foreground = B(p.CodeText);
            if (chipsLabel is not null) chipsLabel.Foreground = B(p.TextFaint);
            foreach (var chip in chipBorders)
            {
                chip.Background = B(p.ChipBackground);
                chip.BorderBrush = B(p.ChipBorder);
            }
            foreach (var text in chipTexts) text.Foreground = B(p.Text);
        }
        ApplyCardPalette(palette);
        paletteUpdates.Add(ApplyCardPalette);

        void SetHover(bool on)
        {
            hovered = on;
            card.BorderBrush = B(hovered ? palette.BorderStrong : palette.Border);
            bool motion = SystemParameters.ClientAreaAnimation && !SystemParameters.IsRemoteSession;
            if (!motion)
            {
                translate.BeginAnimation(TranslateTransform.YProperty, null);
                translate.Y = 0;
                return;
            }
            var animation = new DoubleAnimation(on ? -2 : 0, TimeSpan.FromMilliseconds(200))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            translate.BeginAnimation(TranslateTransform.YProperty, animation);
        }
        card.MouseEnter += (_, _) => SetHover(true);
        card.MouseLeave += (_, _) => SetHover(false);
        return card;
    }

    private static bool ContainsArabic(string? text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        foreach (char c in text)
            if ((c >= '\u0600' && c <= '\u06FF') || (c >= '\u0750' && c <= '\u077F') ||
                (c >= '\uFB50' && c <= '\uFDFF') || (c >= '\uFE70' && c <= '\uFEFF'))
                return true;
        return false;
    }

    private Border BuildFooter()
    {
        var footerGrid = new Grid();
        footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footerGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        footerGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var chevronPath = new Path
        {
            Data = Geometry.Parse(ChevronGeometry),
            Width = 24,
            Height = 24,
            Stretch = Stretch.None,
            StrokeThickness = 1.9,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            FlowDirection = FlowDirection.LeftToRight,
            RenderTransformOrigin = new Point(0.5, 0.5),
            IsHitTestVisible = false
        };
        chevronRotation = new RotateTransform(0);
        chevronPath.RenderTransform = chevronRotation;
        // Rounded-square chevron frame (no circle: only the live dot and spinner may be round).
        var chevronFrame = new Border
        {
            Width = 22,
            Height = 22,
            CornerRadius = UiRadii.ChevronBoxRadius,
            BorderThickness = new Thickness(1.8),
            Background = Brushes.Transparent,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            Child = chevronPath
        };
        chevronPath.RenderTransformOrigin = new Point(0.5, 0.5);
        var circleGrid = new Grid { Width = 24, Height = 24 };
        circleGrid.Children.Add(chevronFrame);

        var buttonLabel = new TextBlock
        {
            Text = T("NotesShowAllChanges"),
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap
        };
        var buttonContent = new StackPanel { Orientation = Orientation.Horizontal };
        circleGrid.Margin = TrailingGap(8);
        buttonContent.Children.Add(circleGrid);
        buttonContent.Children.Add(buttonLabel);

        showAllButton = new Button
        {
            Style = Application.Current?.TryFindResource("ChromeButton") as Style,
            Content = buttonContent,
            Height = 44,
            MinHeight = 44,
            Padding = MirroredPadding(12, 0, 20, 0),
            BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        CalmHover.SetRadius(showAllButton, UiRadii.ButtonRadius);
        AutomationProperties.SetAutomationId(showAllButton, "NotesShowAll");
        AutomationProperties.SetName(showAllButton, T("NotesShowAllChanges"));
        AutomationProperties.SetItemStatus(showAllButton, "collapsed");
        showAllButton.IsEnabled = earlierReleases.Any(item => item.Changes.Count > 0);
        showAllButton.Click += (_, _) => ToggleEarlierVersions();
        Register(p =>
        {
            showAllButton.Background = Brushes.Transparent;
            showAllButton.BorderBrush = B(p.Border);
            showAllButton.Foreground = B(p.Text);
            buttonLabel.Foreground = B(p.Text);
            chevronFrame.BorderBrush = B(p.Highlight);
            chevronPath.Stroke = B(p.Highlight);
        });

        var caption = new TextBlock
        {
            Text = T("NotesEarlierVersions"),
            FontSize = 13,
            LineHeight = 20,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center
        };
        Register(p => caption.Foreground = B(p.TextMuted));

        footerGrid.Children.Add(showAllButton);
        footerGrid.Children.Add(caption);

        void UpdateFooterLayout(double width)
        {
            bool narrow = width > 0 && width < 640;
            footerGrid.ColumnDefinitions.Clear();
            footerGrid.RowDefinitions.Clear();
            if (narrow)
            {
                footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                footerGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                footerGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Grid.SetColumn(showAllButton, 0);
                Grid.SetRow(showAllButton, 0);
                showAllButton.HorizontalAlignment = LeadingAlignment;
                Grid.SetColumn(caption, 0);
                Grid.SetRow(caption, 1);
                caption.HorizontalAlignment = LeadingAlignment;
                caption.TextAlignment = TextAlignmentForFlow;
                caption.Margin = new Thickness(0, 12, 0, 0);
            }
            else
            {
                footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                footerGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Grid.SetColumn(showAllButton, 0);
                Grid.SetRow(showAllButton, 0);
                showAllButton.HorizontalAlignment = LeadingAlignment;
                Grid.SetColumn(caption, 1);
                Grid.SetRow(caption, 0);
                caption.HorizontalAlignment = TrailingAlignment;
                caption.TextAlignment = TrailingAlignment == HorizontalAlignment.Right ? TextAlignment.Right : TextAlignment.Left;
                caption.Margin = new Thickness(0, 0, 0, 0);
            }
        }
        footerGrid.SizeChanged += (_, e) => UpdateFooterLayout(e.NewSize.Width);
        footerGrid.Loaded += (_, _) => UpdateFooterLayout(footerGrid.ActualWidth);

        var footer = new Border
        {
            BorderThickness = new Thickness(0, 1, 0, 0),
            Margin = new Thickness(0, 32, 0, 0),
            Padding = new Thickness(0, 24, 0, 0),
            Child = footerGrid
        };
        AutomationProperties.SetAutomationId(footer, "NotesFooter");
        AutomationProperties.SetAutomationId(caption, "NotesEarlierCaption");
        Register(p => footer.BorderBrush = B(p.Border));
        return footer;
    }

    private void ToggleEarlierVersions()
    {
        if (showAllButton is null || earlierHost is null) return;
        if (!expanded && earlierReleases.All(item => item.Changes.Count == 0)) return;
        expanded = !expanded;
        if (expanded) EnsureEarlierBuilt();
        earlierHost.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetItemStatus(showAllButton, expanded ? "expanded" : "collapsed");
        if (chevronRotation is null) return;
        bool motion = SystemParameters.ClientAreaAnimation && !SystemParameters.IsRemoteSession;
        double target = expanded ? 180 : 0;
        if (!motion)
        {
            chevronRotation.BeginAnimation(RotateTransform.AngleProperty, null);
            chevronRotation.Angle = target;
            return;
        }
        var animation = new DoubleAnimation(target, TimeSpan.FromMilliseconds(200))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        chevronRotation.BeginAnimation(RotateTransform.AngleProperty, animation);
    }

    private void EnsureEarlierBuilt()
    {
        if (earlierBuilt || earlierHost is null) return;
        earlierBuilt = true;
        foreach (var earlier in earlierReleases.Where(item => item.Changes.Count > 0))
        {
            var section = new StackPanel { Margin = new Thickness(0, 32, 0, 0) };
            var heading = new TextBlock
            {
                Text = T("NotesChangesIn", earlier.Version),
                FontSize = 18,
                FontWeight = FontWeights.Bold,
                LineHeight = 24,
                LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignmentForFlow
            };
            Register(p => heading.Foreground = B(p.Text));
            section.Children.Add(heading);
            var grid = new ReleaseNotesCardGrid { Margin = new Thickness(0, 12, 0, 0) };
            AutomationProperties.SetAutomationId(grid, "NotesEarlierCards_" + earlier.Version);
            int index = 0;
            foreach (var change in earlier.Changes)
            {
                grid.Children.Add(BuildChangeCard(change, index, $"NotesEarlierCard_{earlier.Version}_{index}"));
                index++;
            }
            section.Children.Add(grid);
            earlierHost.Children.Add(section);
        }
    }
}

/// <summary>Responsive two-column card grid (one column under 720 DIP) that mirrors in RTL.</summary>
internal sealed class ReleaseNotesCardGrid : Panel
{
    public double ColumnGap { get; set; } = 20;
    public double RowGap { get; set; } = 20;
    public double TwoColumnBreakpoint { get; set; } = 720;

    private List<UIElement> VisibleChildren() =>
        InternalChildren.Cast<UIElement>().Where(child => child.Visibility != Visibility.Collapsed).ToList();

    private double WidthOf(Size available) => double.IsInfinity(available.Width) ? 1000 : Math.Max(0, available.Width);

    private int ColumnsFor(double width) => width >= TwoColumnBreakpoint ? 2 : 1;

    private double ItemWidthFor(double width, int columns) =>
        columns == 2 ? Math.Max(0, (width - ColumnGap) / 2) : width;

    protected override Size MeasureOverride(Size availableSize)
    {
        double width = WidthOf(availableSize);
        int columns = ColumnsFor(width);
        double itemWidth = ItemWidthFor(width, columns);
        var visible = VisibleChildren();
        double totalHeight = 0;
        for (int index = 0; index < visible.Count; index += columns)
        {
            double rowHeight = 0;
            for (int column = 0; column < columns && index + column < visible.Count; column++)
            {
                var child = visible[index + column];
                child.Measure(new Size(itemWidth, double.PositiveInfinity));
                rowHeight = Math.Max(rowHeight, child.DesiredSize.Height);
            }
            if (index > 0) totalHeight += RowGap;
            totalHeight += rowHeight;
        }
        return new Size(width, totalHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double width = finalSize.Width;
        int columns = ColumnsFor(width);
        double itemWidth = ItemWidthFor(width, columns);
        // WPF mirrors the panel's arrange output when FlowDirection is RTL,
        // so positions are always computed in leading-to-trailing order.
        var visible = VisibleChildren();
        double y = 0;
        for (int index = 0; index < visible.Count; index += columns)
        {
            int count = Math.Min(columns, visible.Count - index);
            double rowHeight = 0;
            for (int column = 0; column < count; column++)
                rowHeight = Math.Max(rowHeight, visible[index + column].DesiredSize.Height);
            for (int column = 0; column < count; column++)
            {
                double x = column == 0 ? 0 : itemWidth + ColumnGap;
                visible[index + column].Arrange(new Rect(x, y, itemWidth, rowHeight));
            }
            y += rowHeight + RowGap;
        }
        return finalSize;
    }
}

/// <summary>Small wrapping row that keeps exact gaps and mirrors cleanly in RTL.</summary>
internal sealed class ReleaseNotesWrapPanel : Panel
{
    public double HorizontalGap { get; set; } = 10;
    public double VerticalGap { get; set; } = 10;

    private List<UIElement> VisibleChildren() =>
        InternalChildren.Cast<UIElement>().Where(child => child.Visibility != Visibility.Collapsed).ToList();

    protected override Size MeasureOverride(Size availableSize)
    {
        double maxWidth = double.IsInfinity(availableSize.Width) ? double.PositiveInfinity : Math.Max(0, availableSize.Width);
        var visible = VisibleChildren();
        double rowWidth = 0, rowHeight = 0, totalHeight = 0, maxUsed = 0;
        bool hasRow = false;
        foreach (var child in visible)
        {
            child.Measure(new Size(maxWidth, double.PositiveInfinity));
            var desired = child.DesiredSize;
            double needed = hasRow ? rowWidth + HorizontalGap + desired.Width : desired.Width;
            if (hasRow && needed > maxWidth + 0.01)
            {
                totalHeight += rowHeight + VerticalGap;
                maxUsed = Math.Max(maxUsed, rowWidth);
                rowWidth = desired.Width;
                rowHeight = desired.Height;
            }
            else
            {
                rowWidth = needed;
                rowHeight = Math.Max(rowHeight, desired.Height);
            }
            hasRow = true;
        }
        if (hasRow)
        {
            totalHeight += rowHeight;
            maxUsed = Math.Max(maxUsed, rowWidth);
        }
        return new Size(double.IsInfinity(maxWidth) ? maxUsed : Math.Min(maxUsed, maxWidth), totalHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var visible = VisibleChildren();
        // WPF mirrors the panel's arrange output when FlowDirection is RTL;
        // always lay rows out from the leading edge.
        double y = 0;
        int index = 0;
        while (index < visible.Count)
        {
            var row = new List<UIElement>();
            double rowWidth = 0, rowHeight = 0;
            while (index < visible.Count)
            {
                var child = visible[index];
                double desiredWidth = child.DesiredSize.Width;
                double needed = row.Count == 0 ? desiredWidth : rowWidth + HorizontalGap + desiredWidth;
                if (row.Count > 0 && needed > finalSize.Width + 0.01) break;
                row.Add(child);
                rowWidth = needed;
                rowHeight = Math.Max(rowHeight, child.DesiredSize.Height);
                index++;
            }
            if (row.Count == 0) break;
            double cursor = 0;
            foreach (var child in row)
            {
                double childWidth = child.DesiredSize.Width;
                child.Arrange(new Rect(cursor, y, childWidth, rowHeight));
                cursor += childWidth + HorizontalGap;
            }
            y += rowHeight + VerticalGap;
        }
        return finalSize;
    }
}
