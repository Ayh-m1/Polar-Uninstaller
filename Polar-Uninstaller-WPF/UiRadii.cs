using System.Windows;

namespace PolarUninstallerWpf;

/// <summary>
/// Shared corner-radius tokens for the redesigned release-notes and deep-uninstall
/// surfaces. Rectangular silhouettes only: no pills, ovals or circles other than
/// the small live dot and the spinner glyph.
/// </summary>
public static class UiRadii
{
    public const double Chip = 8;
    public const double Badge = 6;
    public const double Button = 10;
    public const double TabButton = 9;
    public const double TabTrack = 12;
    public const double Row = 12;
    public const double IconTile = 12;
    public const double Code = 10;
    public const double Card = 16;
    public const double Hero = 20;
    public const double ProgressSegment = 4;
    public const double Notice = 12;
    public const double ChevronBox = 8;

    public static CornerRadius ChipRadius => new(Chip);
    public static CornerRadius BadgeRadius => new(Badge);
    public static CornerRadius ButtonRadius => new(Button);
    public static CornerRadius TabButtonRadius => new(TabButton);
    public static CornerRadius TabTrackRadius => new(TabTrack);
    public static CornerRadius RowRadius => new(Row);
    public static CornerRadius IconTileRadius => new(IconTile);
    public static CornerRadius CodeRadius => new(Code);
    public static CornerRadius CardRadius => new(Card);
    public static CornerRadius HeroRadius => new(Hero);
    public static CornerRadius ProgressSegmentRadius => new(ProgressSegment);
    public static CornerRadius NoticeRadius => new(Notice);
    public static CornerRadius ChevronBoxRadius => new(ChevronBox);
}
