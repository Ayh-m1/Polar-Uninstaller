using Microsoft.Win32;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace PolarUninstallerWpf.Services;

public sealed record InstalledProgram(string Name, string Publisher, string Version, string Location = "", string IconPath = "", long? SizeKb = null, string Uninstall = "", string Source = "Windows", string Identifier = "", IReadOnlyList<string>? Sources = null, IReadOnlyList<string>? IconCandidates = null,bool RequiresOfficialRemoval=false)
{
    public string RegisteredIcon { get; init; } = "";
    public string LaunchUri { get; init; } = "";
    public RegistryLeftover? Registration {get;init;}
    /// <summary>Exact MSIX package full name for Microsoft Store entries.</summary>
    public string PackageFullName { get; init; } = "";
    /// <summary>All exact package registrations represented by this Store row.</summary>
    public IReadOnlyList<StorePackageMember> StorePackages { get; init; } = Array.Empty<StorePackageMember>();
}

public sealed class WindowsInventoryService
{
    /// <summary>Reads the official product identity from an Epic Games ARP
    /// uninstall URI (com.epicgames.launcher://apps/namespace:catalog:app).</summary>
    internal static string EpicProductId(string uninstall)
    {
        if (string.IsNullOrEmpty(uninstall)) return "";
        var match = System.Text.RegularExpressions.Regex.Match(uninstall,
            "com\\.epicgames\\.launcher://apps/([0-9a-fA-F]{32}):([0-9a-fA-F]{32}):([A-Za-z0-9._-]{1,128})(?=[/?#\\s\"']|$)",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return match.Success ? "epic:" + match.Groups[2].Value : "";
    }

    /// <summary>Reads the official product identity exposed by each launcher's
    /// Windows uninstall registration, without trusting a display name alone.</summary>
    internal static string LauncherProductId(string keyName, string publisher, string location, string command)
    {
        if (string.IsNullOrWhiteSpace(keyName)) return "";
        // Ubisoft registers each game as "Uplay Install <productId>".
        var uplay = System.Text.RegularExpressions.Regex.Match(keyName, @"^Uplay Install ([A-Za-z0-9._-]{1,128})$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (uplay.Success && (publisher.Contains("Ubisoft", StringComparison.OrdinalIgnoreCase) ||
            command.Contains("Ubisoft", StringComparison.OrdinalIgnoreCase) || command.Contains("Uplay", StringComparison.OrdinalIgnoreCase) ||
            LauncherMetadataDiscovery.UbisoftIdAtLocation(location).Length > 0))
            return "ubisoft:" + uplay.Groups[1].Value;
        // Battle.net games use Blizzard Uninstaller.exe --uid=<productId>.
        if (command.Contains("Blizzard Uninstaller.exe", StringComparison.OrdinalIgnoreCase))
        {
            var uids = System.Text.RegularExpressions.Regex.Matches(command, @"--uid=(?:""([^""]+)""|([^\s""]+))",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (uids.Count == 1)
            {
                string uid = (uids[0].Groups[1].Success && uids[0].Groups[1].Value.Length > 0
                    ? uids[0].Groups[1].Value : uids[0].Groups[2].Value).Trim().Trim('"');
                if (Regex.IsMatch(uid, @"^[A-Za-z0-9._-]{1,128}$") &&
                    !new[] { "battle.net", "agent", "bna" }.Contains(uid, StringComparer.OrdinalIgnoreCase))
                    return "battlenet:" + uid;
            }
        }
        // GOG games carry their exact numeric product id in goggame-<id>.info.
        if (location.Length > 0 && Directory.Exists(location) &&
            (publisher.Contains("GOG", StringComparison.OrdinalIgnoreCase) ||
             Regex.IsMatch(keyName, @"^(?:GOG Game )?\d+_is1$", System.Text.RegularExpressions.RegexOptions.IgnoreCase) ||
             Regex.IsMatch(keyName, @"^GOG Game \d+$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)))
        {
            string gog = LauncherMetadataDiscovery.GogInfoId(location);
            if (gog.Length > 0) return "gog:" + gog;
        }
        // Ubisoft/Rockstar fallbacks match an official registry install path.
        if (publisher.Contains("Ubisoft", StringComparison.OrdinalIgnoreCase) ||
            command.Contains("Ubisoft", StringComparison.OrdinalIgnoreCase) || command.Contains("Uplay", StringComparison.OrdinalIgnoreCase))
        {
            string ubisoft = LauncherMetadataDiscovery.UbisoftIdAtLocation(location);
            if (ubisoft.Length > 0) return "ubisoft:" + ubisoft;
        }
        if (publisher.Contains("Rockstar", StringComparison.OrdinalIgnoreCase) ||
            command.Contains("Rockstar", StringComparison.OrdinalIgnoreCase))
        {
            string rockstar = LauncherMetadataDiscovery.RockstarNameAtLocation(location);
            if (rockstar.Length > 0) return "rockstar:" + rockstar;
        }
        // EA games are identified by their game-specific installerdata.xml next
        // to an official EA publisher registration with a parseable uninstaller.
        if (location.Length > 0 && Directory.Exists(location) &&
            (publisher.Contains("Electronic Arts", StringComparison.OrdinalIgnoreCase) || publisher.Equals("EA", StringComparison.OrdinalIgnoreCase)) &&
            UninstallCommandService.TryParse(command, out _, out _))
        {
            string ea = EaGameDiscovery.ProductId(Path.Combine(location, "__Installer", "installerdata.xml"));
            if (ea.Length > 0) return "ea:" + ea;
        }
        return "";
    }

    public Task<IReadOnlyList<InstalledProgram>> GetInstalledAsync(CancellationToken cancellationToken = default) =>
        Task.Run<IReadOnlyList<InstalledProgram>>(() =>
        {
            var programs = new List<InstalledProgram>();
            foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                    using var uninstall = baseKey.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
                    if (uninstall is null) continue;
                    var appIcons=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
                    using(var paths=baseKey.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths"))
                    {
                        if(paths!=null)foreach(var executableName in paths.GetSubKeyNames())
                        {
                            using var app=paths.OpenSubKey(executableName);string target=Environment.ExpandEnvironmentVariables(Convert.ToString(app?.GetValue(""))??"").Trim('"');
                            if(System.IO.File.Exists(target))appIcons[InstallationPathResolver.NormalizeProduct(System.IO.Path.GetFileNameWithoutExtension(executableName))]=target;
                        }
                    }
                    foreach (var keyName in uninstall.GetSubKeyNames())
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        try
                        {
                            using var item = uninstall.OpenSubKey(keyName);
                            var name = item?.GetValue("DisplayName") as string;
                            if (string.IsNullOrWhiteSpace(name) || Convert.ToString(item?.GetValue("SystemComponent")) == "1") continue;
                            var size = item?.GetValue("EstimatedSize");
                            long? sizeKb = long.TryParse(Convert.ToString(size), out long parsed) && parsed > 0 ? parsed : null;
                            string uninstallString = Convert.ToString(item?.GetValue("UninstallString")) ?? "";
                            string command = UninstallCommandService.ResolveRegistered(
                                uninstallString,Convert.ToString(item?.GetValue("QuietUninstallString"))??"",
                                Convert.ToString(item?.GetValue("ModifyPath"))??"",keyName,Convert.ToString(item?.GetValue("WindowsInstaller"))=="1");
                            var steam = System.Text.RegularExpressions.Regex.Match(keyName + " " + command, @"(?:Steam App\s+|steam://uninstall/)(\d+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                            string identifier = steam.Success ? "steam:" + steam.Groups[1].Value : "";
                            string publisher = Convert.ToString(item?.GetValue("Publisher")) ?? "";
                            var icons = new List<string>();
                            string icon = Convert.ToString(item?.GetValue("DisplayIcon")) ?? "";
                            if (icon.Length > 0) icons.Add(icon);
                            if(appIcons.TryGetValue(InstallationPathResolver.NormalizeProduct(name),out var applicationIcon))icons.Add(applicationIcon);
                            // Some installers keep their logo beside the uninstaller rather
                            // than supplying DisplayIcon. Do not execute any command here.
                            var executable = System.Text.RegularExpressions.Regex.Match(command, "^\\s*(?:\"(?<path>[^\"]+\\.exe)\"|(?<path>[^\"]+?\\.exe))(?:\\s|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                            if (executable.Success)
                            {
                                string path = Environment.ExpandEnvironmentVariables(executable.Groups["path"].Value);
                                if (System.IO.Path.IsPathFullyQualified(path) && System.IO.File.Exists(path)) icons.Add(path);
                            }
                            string location=InstallationPathResolver.Resolve(name,Convert.ToString(item?.GetValue("InstallLocation"))??"",icon,command);
                            if(location.Length==0)foreach(var candidateIcon in icons){location=InstallationPathResolver.Resolve(name,"",candidateIcon,command);if(location.Length>0)break;}
                            // Riot Client and Riot Vanguard are shared components. Riot
                            // games are identified by their registered product id and are
                            // always routed through the official uninstaller.
                            bool riotProtected = RiotGameService.IsProtectedComponentName(name, location, publisher);
                            if (identifier.Length == 0 && !riotProtected)
                            {
                                string riotProduct = RiotGameService.ParseProductId(command);
                                if (riotProduct.Length > 0) identifier = "riot:" + riotProduct;
                                else
                                {
                                    string epicProduct = EpicProductId(uninstallString);
                                    if (epicProduct.Length > 0) identifier = epicProduct;
                                    else identifier = LauncherProductId(keyName, publisher, location, uninstallString);
                                }
                            }
                            bool managed=Convert.ToString(item?.GetValue("WindowsInstaller"))=="1" || !string.IsNullOrEmpty(Convert.ToString(item?.GetValue("ReleaseType"))) || !string.IsNullOrEmpty(Convert.ToString(item?.GetValue("ParentKeyName"))) || Convert.ToString(item?.GetValue("NoRemove"))=="1" || riotProtected || identifier.StartsWith("riot:", StringComparison.OrdinalIgnoreCase) || identifier.StartsWith("epic:", StringComparison.OrdinalIgnoreCase) || identifier.StartsWith("battlenet:", StringComparison.OrdinalIgnoreCase) || identifier.StartsWith("ubisoft:", StringComparison.OrdinalIgnoreCase) || identifier.StartsWith("rockstar:", StringComparison.OrdinalIgnoreCase) || identifier.StartsWith("gog:", StringComparison.OrdinalIgnoreCase) || identifier.StartsWith("ea:", StringComparison.OrdinalIgnoreCase);
                            programs.Add(new(name.Trim(), publisher, Convert.ToString(item?.GetValue("DisplayVersion")) ?? "", location, icon, sizeKb, command, "Windows", identifier, null, icons,managed)
                            {RegisteredIcon=icon,Registration=new(hive,view,@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\"+keyName,name.Trim(),Convert.ToString(item?.GetValue("InstallLocation"))??"",Convert.ToString(item?.GetValue("UninstallString"))??"",Convert.ToString(item?.GetValue("DisplayVersion"))??"")});
                        }
                        catch (Exception error) when (error is UnauthorizedAccessException or System.Security.SecurityException or System.IO.IOException) { }
                    }
                }
                catch (Exception error) when (error is UnauthorizedAccessException or System.Security.SecurityException or System.IO.IOException) { }
            }
            return programs.Distinct().OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        }, cancellationToken);
}
