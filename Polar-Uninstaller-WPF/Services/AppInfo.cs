using System.Reflection;

namespace PolarUninstallerWpf.Services;

public static class AppInfo
{
    public const string Name="Polar Uninstaller";
    public const string Publisher="Polar";
    /// <summary>True: the title bar update button and startup check use the published Polar
    /// Uninstaller releases. The Feedback window always sends reports directly to the feedback
    /// service.</summary>
    public static readonly bool OfficialServices=true;
    public static string Version
    {
        get
        {
            var version=typeof(AppInfo).Assembly.GetName().Version!;
            return $"{version.Major}.{version.Minor}.{version.Build}";
        }
    }
}
