using System.IO;
using Microsoft.Win32;

namespace PolarUninstallerWpf.Services;

public static class LauncherRouteService
{
    // Used only for games identified by launcher metadata. Opening the launcher
    // never implies that an uninstall completed or authorizes leftover deletion.
    public static string? Find(InstalledProgram game) => Candidates(game).FirstOrDefault(File.Exists);

    /// <summary>Ordered verified launcher executable candidates for a game's
    /// official owned launcher. The list is read-only; Find returns the first
    /// candidate that actually exists.</summary>
    internal static IReadOnlyList<string> Candidates(InstalledProgram game)
    {
        string id = game.Identifier;
        var candidates = new List<string>();
        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        void Add(string path)
        {
            if (!string.IsNullOrWhiteSpace(path)) candidates.Add(path);
        }
        if (LauncherRemovalCoordinator.Enabled && id.StartsWith("ea:", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var baseFolder in new[] { programFiles, programFilesX86 })
            {
                Add(Path.Combine(baseFolder, "Electronic Arts", "EA Desktop", "EA Desktop", "EADesktop.exe"));
                Add(Path.Combine(baseFolder, "Electronic Arts", "EA Desktop", "EADesktop.exe"));
                Add(Path.Combine(baseFolder, "Origin", "Origin.exe"));
            }
            Add(Path.Combine(localAppData, "Electronic Arts", "EA Desktop", "EADesktop.exe"));
            foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
                try
                {
                    using var root = RegistryKey.OpenBaseKey(hive, view);
                    using var app = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\EADesktop.exe");
                    string path = Environment.ExpandEnvironmentVariables(Convert.ToString(app?.GetValue("")) ?? "").Trim('"');
                    if (Path.IsPathFullyQualified(path)) candidates.Insert(0, path);
                    foreach (var name in new[] { "EA app", "Origin" })
                    {
                        using var registered = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\" + name);
                        string install = Convert.ToString(registered?.GetValue("InstallLocation")) ?? "";
                        if (Path.IsPathFullyQualified(install))
                        {
                            Add(Path.Combine(install, "EA Desktop", "EADesktop.exe"));
                            Add(Path.Combine(install, "EADesktop.exe"));
                            Add(Path.Combine(install, "Origin.exe"));
                        }
                    }
                }
                catch (Exception error) when (LauncherMetadataDiscovery.ReadFailure(error)) { }
            return candidates.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }
        if (id.StartsWith("epic:", StringComparison.OrdinalIgnoreCase))
        {
            // Newer EGL installs per-user under LocalAppData; older installs are machine-wide.
            Add(Path.Combine(localAppData, "Epic Games", "Launcher", "Portal", "Binaries", "Win64", "EpicGamesLauncher.exe"));
            Add(Path.Combine(localAppData, "Epic Games", "Launcher", "EpicGamesLauncher.exe"));
            Add(Path.Combine(programFilesX86, "Epic Games", "Launcher", "Portal", "Binaries", "Win64", "EpicGamesLauncher.exe"));
            Add(Path.Combine(programFiles, "Epic Games", "Launcher", "Portal", "Binaries", "Win64", "EpicGamesLauncher.exe"));
            Add(Path.Combine(programFilesX86, "Epic Games", "Launcher", "EpicGamesLauncher.exe"));
            Add(Path.Combine(programFiles, "Epic Games", "Launcher", "EpicGamesLauncher.exe"));
        }
        else if (id.StartsWith("ubisoft:", StringComparison.OrdinalIgnoreCase))
        {
            Add(Path.Combine(programFilesX86, "Ubisoft", "Ubisoft Game Launcher", "UbisoftConnect.exe"));
            Add(Path.Combine(programFiles, "Ubisoft", "Ubisoft Game Launcher", "UbisoftConnect.exe"));
            Add(Path.Combine(programFilesX86, "Ubisoft", "Ubisoft Game Launcher", "upc.exe"));
            Add(Path.Combine(programFiles, "Ubisoft", "Ubisoft Game Launcher", "upc.exe"));
            Add(Path.Combine(programFilesX86, "Ubisoft", "Ubisoft Game Launcher", "Uplay.exe"));
        }
        else if (id.StartsWith("rockstar:", StringComparison.OrdinalIgnoreCase))
        {
            Add(Path.Combine(programFiles, "Rockstar Games", "Launcher", "Launcher.exe"));
            Add(Path.Combine(programFilesX86, "Rockstar Games", "Launcher", "Launcher.exe"));
            Add(Path.Combine(localAppData, "Rockstar Games", "Launcher", "Launcher.exe"));
        }
        else if (id.StartsWith("battlenet:", StringComparison.OrdinalIgnoreCase))
        {
            Add(Path.Combine(programFilesX86, "Battle.net", "Battle.net Launcher.exe"));
            Add(Path.Combine(programFiles, "Battle.net", "Battle.net Launcher.exe"));
            Add(Path.Combine(localAppData, "Battle.net", "Battle.net Launcher.exe"));
        }
        else if (id.StartsWith("riot:", StringComparison.OrdinalIgnoreCase))
        {
            // The verified Riot Client location wins over guessed paths.
            string? client = RiotGameService.FindClientExecutable();
            if (client != null) candidates.Add(client);
            Add(Path.Combine(localAppData, "Riot Games", "Riot Client", "RiotClientServices.exe"));
            Add(Path.Combine(programFilesX86, "Riot Games", "Riot Client", "RiotClientServices.exe"));
            Add(Path.Combine(programFiles, "Riot Games", "Riot Client", "RiotClientServices.exe"));
            string? systemDrive = Path.GetPathRoot(Environment.SystemDirectory);
            if (!string.IsNullOrWhiteSpace(systemDrive))
                Add(Path.Combine(systemDrive, "Riot Games", "Riot Client", "RiotClientServices.exe"));
        }
        else if (id.StartsWith("gog:", StringComparison.OrdinalIgnoreCase))
        {
            Add(Path.Combine(programFilesX86, "GOG Galaxy", "GalaxyClient.exe"));
            Add(Path.Combine(programFiles, "GOG Galaxy", "GalaxyClient.exe"));
            Add(Path.Combine(localAppData, "GOG Galaxy", "GalaxyClient.exe"));
        }
        else return Array.Empty<string>();
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
        {
            try
            {
                using var root = RegistryKey.OpenBaseKey(hive, view);
                string? appPath = id.StartsWith("epic:", StringComparison.OrdinalIgnoreCase) ? "EpicGamesLauncher.exe" :
                    id.StartsWith("battlenet:", StringComparison.OrdinalIgnoreCase) ? "Battle.net.exe" :
                    id.StartsWith("ubisoft:", StringComparison.OrdinalIgnoreCase) ? "UbisoftConnect.exe" :
                    id.StartsWith("rockstar:", StringComparison.OrdinalIgnoreCase) ? "Launcher.exe" :
                    id.StartsWith("riot:", StringComparison.OrdinalIgnoreCase) ? "RiotClientServices.exe" :
                    id.StartsWith("gog:", StringComparison.OrdinalIgnoreCase) ? "GalaxyClient.exe" : null;
                if (appPath != null)
                {
                    foreach (var appName in appPath == "Battle.net.exe" ? new[] { appPath, "Battle.net Launcher.exe" } : new[] { appPath })
                    {
                        using var registeredApp = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\" + appName);
                        string executable = Environment.ExpandEnvironmentVariables(Convert.ToString(registeredApp?.GetValue("")) ?? "").Trim('"');
                        if (Path.IsPathFullyQualified(executable)) candidates.Insert(0, executable);
                    }
                }
                if (id.StartsWith("battlenet:", StringComparison.OrdinalIgnoreCase))
                {
                    using var battleNet = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Battle.net");
                    string install = Convert.ToString(battleNet?.GetValue("InstallLocation")) ?? "";
                    if (Path.IsPathFullyQualified(install)) candidates.Insert(0, Path.Combine(install, "Battle.net Launcher.exe"));
                }
                if (id.StartsWith("ubisoft:", StringComparison.OrdinalIgnoreCase))
                {
                    using var uplay = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Uplay");
                    string install = Convert.ToString(uplay?.GetValue("InstallLocation")) ?? "";
                    if (Path.IsPathFullyQualified(install))
                    {
                        foreach (var name in new[] { "UbisoftConnect.exe", "upc.exe", "Uplay.exe" })
                            candidates.Insert(0, Path.Combine(install, name));
                    }
                }
                if (id.StartsWith("rockstar:", StringComparison.OrdinalIgnoreCase))
                {
                    using var rockstar = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Rockstar Games Launcher");
                    string install = Convert.ToString(rockstar?.GetValue("InstallLocation")) ?? "";
                    if (Path.IsPathFullyQualified(install)) candidates.Insert(0, Path.Combine(install, "Launcher.exe"));
                }
                if (id.StartsWith("gog:", StringComparison.OrdinalIgnoreCase))
                {
                    using var gog = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\GOG GALAXY");
                    string install = Convert.ToString(gog?.GetValue("InstallLocation")) ?? "";
                    if (Path.IsPathFullyQualified(install)) candidates.Insert(0, Path.Combine(install, "GalaxyClient.exe"));
                }
                string keyName = id.StartsWith("ubisoft:", StringComparison.OrdinalIgnoreCase) ? @"SOFTWARE\Ubisoft\Launcher" :
                    id.StartsWith("rockstar:", StringComparison.OrdinalIgnoreCase) ? @"SOFTWARE\Rockstar Games\Launcher" :
                    id.StartsWith("epic:", StringComparison.OrdinalIgnoreCase) ? @"SOFTWARE\Epic Games\EpicGamesLauncher" :
                    id.StartsWith("gog:", StringComparison.OrdinalIgnoreCase) ? @"SOFTWARE\GOG.com\GalaxyClient" : "";
                using var key = keyName.Length == 0 ? null : root.OpenSubKey(keyName);
                using var galaxyPaths = id.StartsWith("gog:", StringComparison.OrdinalIgnoreCase) ? key?.OpenSubKey("paths") : null;
                string directory = Environment.ExpandEnvironmentVariables(Convert.ToString(key?.GetValue("InstallDir") ?? key?.GetValue("InstallFolder") ?? key?.GetValue("InstallationFolder") ?? key?.GetValue("path") ?? galaxyPaths?.GetValue("client")) ?? "").Trim('"');
                if (Path.IsPathFullyQualified(directory))
                {
                    string[] executables = id.StartsWith("ubisoft:", StringComparison.OrdinalIgnoreCase) ? new[] { "UbisoftConnect.exe", "upc.exe", "Uplay.exe" } :
                        id.StartsWith("epic:", StringComparison.OrdinalIgnoreCase) ? new[] { @"Portal\Binaries\Win64\EpicGamesLauncher.exe", @"Portal\Binaries\Win32\EpicGamesLauncher.exe" } :
                        id.StartsWith("gog:", StringComparison.OrdinalIgnoreCase) ? new[] { "GalaxyClient.exe" } : new[] { "Launcher.exe" };
                    foreach (var executableName in executables) candidates.Insert(0, Path.Combine(directory, executableName));
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        }
        return candidates.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }
}
