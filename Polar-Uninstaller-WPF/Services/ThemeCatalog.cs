namespace PolarUninstallerWpf.Services;

public sealed record ThemePalette(string Background,string Glow,string Card,string Border,
    string Accent,string Text,string Dim,string? Sidebar=null,string? Hover=null,
    string? SecondaryBackground=null,string? SecondaryAccent=null,string? AccentText=null,string? HoverAccent=null);

/// <summary>One source for selectable identities, defaults and palette values.</summary>
public static class ThemeCatalog
{
    public const string DefaultTheme="Midnight Champagne";
    /// <summary>The look this edition opens with on every new computer.</summary>
    public const string OpeningTheme="Obsidian Gold";
    /// <summary>Dark walnut under a warm lamp.</summary>
    public const string SignatureTheme="Lamplight";
    public static bool IsLegacyDefault(string? name)=>string.Equals(name?.Trim(),"Polar Navy",StringComparison.OrdinalIgnoreCase);
    public static IReadOnlyDictionary<string,ThemePalette> All {get;}=
        new System.Collections.ObjectModel.ReadOnlyDictionary<string,ThemePalette>(new Dictionary<string,ThemePalette>
        {
            [SignatureTheme]=new("#15100C","#5A3A17","#231A13","#6B5138","#F2B45C","#F7ECDD","#C2AD95",
                Sidebar:"#1B140F",Hover:"#33261B",SecondaryBackground:"#1B140F",SecondaryAccent:"#D8923A",AccentText:"#1D1206",HoverAccent:"#FFCB80"),
            ["Obsidian Gold"]=new("#0B0B0A","#3A3113","#161512","#5C5030","#E3C15A","#F6F2E6","#B9B2A0",AccentText:"#171204"),
            ["Oasis"]=new("#0A1714","#1D4A3C","#12251F","#3C6353","#E0C58A","#F0F5EC","#A9C0B4",AccentText:"#17200F"),
            ["Dawn Sand"]=new("#EFE3D6","#FFF6EC","#FBF3EA","#D3BBA6","#9A4326","#35221A","#6C5447",AccentText:"#FFFFFF"),
            [DefaultTheme]=new("#0A1626","#203A52","#14263B","#8C795D","#F0D7A7","#F5F2EA","#B8C0CB",
                Sidebar:"#0A1728",Hover:"#1B3048",SecondaryBackground:"#0D1B2D",SecondaryAccent:"#D9B878"),
            ["Blue"]=new("#061125","#214D80","#101F36","#213C5A","#34C5F5","#EAF4FF","#A4B9CE"),
            ["Black"]=new("#08090C","#31353C","#171A20","#3A404B","#B5D7E9","#F4F7FA","#AAB3C1"),
            ["White"]=new("#EDF1F5","#FFFFFF","#FFFFFF","#CED7E1","#126CAC","#172333","#566578"),
            ["Beige"]=new("#E3D0B3","#F2E7D5","#F7EDDE","#B99B78","#79512F","#302219","#65503E"),
            ["Espresso"]=new("#100C0B","#604634","#302018","#765239","#DEA66E","#F9EAD9","#C4A78D"),
            ["Rose Noir"]=new("#0C070D","#3B1429","#1E101C","#71304F","#E865A5","#FFF0F7","#C6A3B5",AccentText:"#1A0711"),
            ["Pure Black"]=new("#030303","#111111","#090909","#909090","#F4F4F4","#F4F4F4","#A3A3A3"),
            ["Emerald"]=new("#071C18","#102D27","#123D32","#205447","#10B981","#F0FFF8","#A0C9BA",
                Sidebar:"#0A2420",SecondaryBackground:"#102D27",AccentText:"#071C18",HoverAccent:"#16D49A"),
            ["Purple"]=new("#100D1C","#1D142D","#241637","#493069","#A78BFA","#F5F0FF","#BBA9D5",
                Sidebar:"#191127",SecondaryBackground:"#1D142D",AccentText:"#100D1C",HoverAccent:"#BFA9FC"),
            ["Crimson"]=new("#190B10","#2B111A","#38151F","#63303E","#E8748A","#FFF0F3","#D4A6B1",
                Sidebar:"#240D15",SecondaryBackground:"#2B111A",AccentText:"#190B10",HoverAccent:"#F08FA2"),
            ["Teal"]=new("#07191D","#0C2B31","#10343B","#20565B","#24B8B0","#EEFFFD","#9BCAC8",
                Sidebar:"#0A2429",SecondaryBackground:"#0C2B31",AccentText:"#07191D",HoverAccent:"#35D5CC")
        });
    public static string Resolve(string? name)=>IsLegacyDefault(name)?DefaultTheme:
        All.Keys.FirstOrDefault(key=>string.Equals(key,name?.Trim(),StringComparison.OrdinalIgnoreCase))??DefaultTheme;
}
