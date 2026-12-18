using System.Buffers.Binary;
using System.IO;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace PolarUninstallerWpf.Services;

internal sealed record EpicInstallationLogEntry(string InstallationId, bool Complete, string Directory,
    string Namespace, string ItemId, string ArtifactId, string LaunchExecutable, string Version);

/// <summary>Read-only launcher installation evidence, independent of ARP registrations.
/// Paths come from launcher records, never from a game-name list or a drive crawl.</summary>
internal static class LauncherMetadataDiscovery
{
    internal static bool ReadFailure(Exception e) => e is IOException or UnauthorizedAccessException
        or System.Security.SecurityException or ArgumentException or JsonException or InvalidOperationException
        or FormatException or OverflowException or InvalidDataException or NotSupportedException;
    internal static string Text(JsonElement root, string key) => root.ValueKind == JsonValueKind.Object &&
        root.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    internal static IEnumerable<string> EpicDataRoots()
    {
        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Epic", "EpicGamesLauncher", "Data"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "EpicGamesLauncher", "Saved", "Data")
        };
        foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
        foreach (var view in new[] { RegistryView.Registry32, RegistryView.Registry64 })
            try
            {
                using var registry = RegistryKey.OpenBaseKey(hive, view);
                using var key = registry.OpenSubKey(@"SOFTWARE\Epic Games\EpicGamesLauncher");
                var path = Convert.ToString(key?.GetValue("AppDataPath"));
                if (!string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path))
                {
                    roots.Add(path); roots.Add(Path.Combine(path, "Data"));
                }
            }
            catch (Exception e) when (ReadFailure(e)) { }
        return roots;
    }

    internal static IEnumerable<string> EpicManifestFiles()
    {
        foreach (var root in EpicDataRoots())
        {
            var directory = Path.Combine(root, "Manifests");
            if (!Directory.Exists(directory)) continue;
            // Materialize here so enumeration failures are caught by the caller.
            foreach (var file in Directory.GetFiles(directory, "*.item", new EnumerationOptions
                { RecurseSubdirectories=true, MaxRecursionDepth=8, AttributesToSkip=FileAttributes.ReparsePoint, IgnoreInaccessible=false })) yield return file;
        }
    }

    internal static IEnumerable<string> EpicIndexFiles() => new[]
    {
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Epic", "UnrealEngineLauncher", "LauncherInstalled.dat")
    }.Concat(EpicDataRoots().Select(x => Path.Combine(x, "LauncherInstalled.dat"))).Distinct(StringComparer.OrdinalIgnoreCase);

    // EGL v2 keeps one append-only installation log per user. These records are
    // read-only discovery evidence; they never feed the old-item direct remover.
    internal static IEnumerable<string> EpicEglLogs() => new[]
    {
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "com.epicgames.eglv2", "installations.jsonl")
    }.Where(File.Exists);

    private static bool ValidEpicInstallationId(string id) =>
        id.Length == 32 && id.All(char.IsAsciiHexDigit);

    private static bool SafeEpicToken(string value) =>
        value.Length is > 0 and <= 128 && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');

    /// <summary>Matches a registry-recorded Ubisoft installation by its exact path.</summary>
    internal static string UbisoftIdAtLocation(string location)
    {
        if (!Path.IsPathFullyQualified(location) || !Directory.Exists(location)) return "";
        foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                using var installs = baseKey.OpenSubKey(@"SOFTWARE\Ubisoft\Launcher\Installs");
                if (installs == null) continue;
                foreach (var id in installs.GetSubKeyNames())
                {
                    if (!SafeEpicToken(id)) continue;
                    using var game = installs.OpenSubKey(id);
                    string loc = Convert.ToString(game?.GetValue("InstallDir") ?? game?.GetValue("InstallPath") ??
                        game?.GetValue("InstallLocation") ?? game?.GetValue("InstallFolder") ?? game?.GetValue("Path")) ?? "";
                    if (loc.Length > 0 && LeftoverService.EqualPath(loc, location)) return id;
                }
            }
            catch (Exception e) when (ReadFailure(e)) { }
        }
        return "";
    }

    /// <summary>Matches a registry-recorded Rockstar installation by its exact path.</summary>
    internal static string RockstarNameAtLocation(string location)
    {
        if (!Path.IsPathFullyQualified(location) || !Directory.Exists(location)) return "";
        foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                using var rockstar = baseKey.OpenSubKey(@"SOFTWARE\Rockstar Games");
                if (rockstar == null) continue;
                foreach (var name in rockstar.GetSubKeyNames())
                {
                    if (!SafeEpicToken(name) || name.Contains("launcher", StringComparison.OrdinalIgnoreCase) ||
                        name.Contains("social club", StringComparison.OrdinalIgnoreCase)) continue;
                    using var game = rockstar.OpenSubKey(name);
                    string loc = Convert.ToString(game?.GetValue("InstallFolder") ?? game?.GetValue("Install Folder") ??
                        game?.GetValue("InstallFolderX64") ?? game?.GetValue("InstallLocation") ?? game?.GetValue("InstallPath") ??
                        game?.GetValue("Path")) ?? "";
                    if (loc.Length > 0 && LeftoverService.EqualPath(loc, location)) return name;
                }
            }
            catch (Exception e) when (ReadFailure(e)) { }
        }
        return "";
    }

    private static Dictionary<string, EpicInstallationLogEntry> ReadEpicInstallationLogs(
        IEnumerable<string> logs, List<string>? malformed, CancellationToken token)
    {
        var latest = new Dictionary<string, EpicInstallationLogEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in logs)
        {
            token.ThrowIfCancellationRequested();
            if (!File.Exists(file)) continue;
            foreach (var raw in File.ReadLines(file))
            {
                token.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(raw)) continue;
                try
                {
                    using var doc = JsonDocument.Parse(raw);
                    var root = doc.RootElement;
                    if (root.ValueKind != JsonValueKind.Object) continue;
                    string id = Text(root, "installationId");
                    if (!ValidEpicInstallationId(id)) continue;
                    bool complete = root.TryGetProperty("complete", out var flag) && flag.ValueKind == JsonValueKind.True;
                    latest[id] = new EpicInstallationLogEntry(id, complete, Text(root, "dir"),
                        Text(root, "namespace"), Text(root, "itemId"), Text(root, "artifactId"),
                        Text(root, "launchExecutable"), Text(root, "version"));
                }
                catch (JsonException) { malformed?.Add(raw); }
            }
        }
        return latest;
    }

    internal static IReadOnlyList<EpicInstallationLogEntry> EpicInstallationLogEntries(
        IEnumerable<string>? logs = null, CancellationToken token = default) =>
        ReadEpicInstallationLogs(logs ?? EpicEglLogs(), null, token).Values.ToArray();

    /// <summary>Conservative read-only presence check used by the removal monitor.
    /// The latest record per installation ID counts even while incomplete, and an
    /// unparseable line that still names the product counts as present.</summary>
    internal static bool EpicInstallationPresent(string itemId, string location,
        IEnumerable<string>? logs = null, CancellationToken token = default)
    {
        var malformed = new List<string>();
        var latest = ReadEpicInstallationLogs(logs ?? EpicEglLogs(), malformed, token);
        foreach (var entry in latest.Values)
            if ((itemId.Length > 0 && entry.ItemId.Equals(itemId, StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrWhiteSpace(location) && !string.IsNullOrWhiteSpace(entry.Directory) &&
                 LeftoverService.EqualPath(entry.Directory, location)))
                return true;
        if (itemId.Length > 0)
            foreach (var raw in malformed)
                if (raw.Contains(itemId, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private static bool EpicManifestMagicPresent(string location, string installationId)
    {
        string file = Path.Combine(location, ".egstore", installationId + ".manifest");
        try
        {
            if (!File.Exists(file)) return false;
            if ((File.GetAttributes(file) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0) return false;
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, 16, FileOptions.SequentialScan);
            Span<byte> magic = stackalloc byte[4];
            return stream.Read(magic) == 4 && BinaryPrimitives.ReadUInt32LittleEndian(magic) == 0x44BEC00C;
        }
        catch (Exception e) when (ReadFailure(e)) { return false; }
    }

    private static string EpicLaunchPath(string root, string relative)
    {
        if (relative.Length == 0 || Path.IsPathRooted(relative) || relative.Contains('\0')) return "";
        try
        {
            string full = Path.GetFullPath(Path.Combine(root, relative));
            if (!full.StartsWith(Path.GetFullPath(root).TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase) ||
                !File.Exists(full)) return "";
            return full;
        }
        catch (Exception e) when (ReadFailure(e) || e is NotSupportedException) { return ""; }
    }

    internal static IReadOnlyList<InstalledProgram> Epic(CancellationToken token, Action<string> diagnostic,
        IEnumerable<string>? manifests = null, IEnumerable<string>? indexes = null, IEnumerable<string>? eglLogs = null)
    {
        var results = new List<InstalledProgram>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Read(JsonElement entry, bool index)
        {
            token.ThrowIfCancellationRequested();
            var location = Text(entry, "InstallLocation");
            if (!Directory.Exists(location) || InventoryMerger.NormalizePath(location).Length == 0) return;
            if (entry.TryGetProperty("bIsIncompleteInstall", out var incomplete) && incomplete.ValueKind == JsonValueKind.True) return;
            if (entry.TryGetProperty("bIsInstallationComplete", out var complete) && complete.ValueKind == JsonValueKind.False) return;
            string app = Text(entry, "AppName"), catalog = Text(entry, "CatalogItemId");
            if (catalog.Length == 0) catalog = Text(entry, "ItemId");
            if (app.Length == 0 && catalog.Length == 0) return;
            string exe = Text(entry, "LaunchExecutable"), icon = "";
            if (exe.Length > 0)
            {
                icon = Path.GetFullPath(Path.Combine(location, exe));
                if (!icon.StartsWith(Path.GetFullPath(location).TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase) || !File.Exists(icon)) return;
            }
            else if (!HasPayload(location, token)) return;
            if (index)
            {
                // The launcher index alone can survive an interrupted download.
                // Require the game's own installed manifest to agree with its AppName.
                var metadata = Path.Combine(location, ".egstore");
                if (!Directory.Exists(metadata) || !Directory.GetFiles(metadata, "*.mancpn").Any(file =>
                {
                    try { using var doc = JsonDocument.Parse(File.ReadAllText(file)); return app.Length > 0 && Text(doc.RootElement, "AppName").Equals(app, StringComparison.OrdinalIgnoreCase); }
                    catch (Exception e) when (ReadFailure(e)) { return false; }
                })) return;
            }
            if (!seen.Add(Path.GetFullPath(location))) return;
            string name = Text(entry, "DisplayName");
            if (name.Length == 0) name = Path.GetFileName(location.TrimEnd('\\', '/'));
            long? size = null;
            if (entry.TryGetProperty("InstallSize", out var value) && long.TryParse(value.ToString(), System.Globalization.NumberStyles.Integer,
                DisplayFormat.NumericCulture, out var bytes) && bytes > 0) size = bytes / 1024;
            var game = new InstalledProgram(name, "Epic Games", Text(entry, "AppVersionString"), location, icon, size, "", "Epic Games", "epic:" + (catalog.Length > 0 ? catalog : app), RequiresOfficialRemoval: true);
            string ns = Text(entry, "CatalogNamespace"); if (ns.Length == 0) ns = Text(entry, "NamespaceId");
            if (app.Length > 0 && ns.Length > 0 && catalog.Length > 0)
                game = game with { LaunchUri = "com.epicgames.launcher://apps/" + Uri.EscapeDataString(ns + ":" + catalog + ":" + app) + "?action=launch&silent=true" };
            results.Add(game);
        }
        try
        {
            foreach (var file in manifests ?? EpicManifestFiles())
                try { using var doc = JsonDocument.Parse(File.ReadAllText(file)); Read(doc.RootElement, false); }
                catch (Exception e) when (ReadFailure(e)) { diagnostic("Epic Games: manifest could not be read (" + e.GetType().Name + ")."); }
        }
        catch (Exception e) when (ReadFailure(e)) { diagnostic("Epic Games: manifest directory unavailable (" + e.GetType().Name + ")."); }
        foreach (var file in (indexes ?? EpicIndexFiles()).Where(File.Exists))
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                if (doc.RootElement.TryGetProperty("InstallationList", out var entries) && entries.ValueKind == JsonValueKind.Array)
                    foreach (var entry in entries.EnumerateArray())
                        try { Read(entry, true); } catch (Exception e) when (ReadFailure(e)) { diagnostic("Epic Games: invalid installation-index record."); }
            }
            catch (Exception e) when (ReadFailure(e)) { diagnostic("Epic Games: installation index unreadable (" + e.GetType().Name + ")."); }
        try
        {
            foreach (var entry in EpicInstallationLogEntries(eglLogs, token))
            {
                token.ThrowIfCancellationRequested();
                if (!entry.Complete) continue;
                string location = InventoryMerger.NormalizePath(entry.Directory);
                if (location.Length == 0 || !Directory.Exists(location)) continue;
                if (!SafeEpicToken(entry.Namespace) || !SafeEpicToken(entry.ItemId) || !SafeEpicToken(entry.ArtifactId)) continue;
                string launch = EpicLaunchPath(location, entry.LaunchExecutable);
                if (launch.Length == 0) continue;
                if (!EpicManifestMagicPresent(location, entry.InstallationId)) continue;
                if (!seen.Add(Path.GetFullPath(location))) continue;
                string name = Path.GetFileName(location.TrimEnd('\\', '/'));
                if (name.Length == 0) continue;
                string launchUri = "com.epicgames.launcher://apps/" +
                    Uri.EscapeDataString(entry.Namespace + ":" + entry.ItemId + ":" + entry.ArtifactId) + "?action=launch&silent=true";
                results.Add(new InstalledProgram(name, "Epic Games", entry.Version, location, launch, null, "", "Epic Games",
                    "epic:" + entry.ItemId, RequiresOfficialRemoval: true) { LaunchUri = launchUri });
            }
        }
        catch (Exception e) when (ReadFailure(e)) { diagnostic("Epic Games: installation log unreadable (" + e.GetType().Name + ")."); }
        return results;
    }

    // Battle.net ProductDb fields follow the Agent schema also used by Lutris:
    // https://github.com/lutris/lutris/blob/master/lutris/util/battlenet/product_db.py
    // Unknown protobuf fields are skipped; malformed/truncated records fail closed.
    /// <summary>Conservative read-only presence check used by the removal monitor.
    /// Any Agent product record naming this UID or installation path counts as
    /// present, even when its installed-state bit was cleared. Malformed data throws
    /// so the caller fails closed instead of reporting a false completion.</summary>
    internal static bool BattleNetPresent(string productUid, string location, string? database = null,
        CancellationToken token = default)
    {
        string file = database ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Battle.net", "Agent", "product.db");
        if (!File.Exists(file)) return false;
        if (new FileInfo(file).Length > 32 * 1024 * 1024) throw new InvalidDataException("Battle.net database exceeds read limit.");
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var memory = new MemoryStream();
        byte[] buffer = new byte[65536]; int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            token.ThrowIfCancellationRequested();
            if (memory.Length + read > 32 * 1024 * 1024) throw new InvalidDataException("Battle.net database exceeds read limit.");
            memory.Write(buffer, 0, read);
        }
        foreach (var field in Fields(memory.ToArray()).Where(x => x.Number == 1 && x.Bytes != null))
        {
            token.ThrowIfCancellationRequested();
            var product = Fields(field.Bytes!);
            string uid = StringField(product, 1);
            var settings = Fields(BytesField(product, 3));
            string installedAt = StringField(settings, 1);
            if ((productUid.Length > 0 && uid.Equals(productUid, StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrWhiteSpace(location) && !string.IsNullOrWhiteSpace(installedAt) &&
                 LeftoverService.EqualPath(installedAt, location))) return true;
        }
        return false;
    }

    internal static IReadOnlyList<InstalledProgram> BattleNet(CancellationToken token, bool requirePayload = true, string? database = null)
    {
        string file = database ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Battle.net", "Agent", "product.db");
        if (!File.Exists(file)) return Array.Empty<InstalledProgram>();
        if (new FileInfo(file).Length > 32 * 1024 * 1024) throw new InvalidDataException("Battle.net database exceeds read limit.");
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var memory = new MemoryStream();
        byte[] buffer = new byte[65536]; int read;
        while ((read = stream.Read(buffer)) > 0)
        {
            token.ThrowIfCancellationRequested();
            if (memory.Length + read > 32 * 1024 * 1024) throw new InvalidDataException("Battle.net database exceeds read limit.");
            memory.Write(buffer, 0, read);
        }
        var games = new List<InstalledProgram>();
        foreach (var field in Fields(memory.ToArray()).Where(x => x.Number == 1 && x.Bytes != null))
        {
            token.ThrowIfCancellationRequested(); var product = Fields(field.Bytes!);
            string uid = StringField(product, 1), code = StringField(product, 2);
            if (uid.Length == 0 || code.Length == 0 || new[] { "agent", "bna", "battle.net" }.Contains(code, StringComparer.OrdinalIgnoreCase)) continue;
            var settings = BytesField(product, 3); var state = BytesField(product, 4);
            string location = StringField(Fields(settings), 1);
            var baseState = Fields(BytesField(Fields(state), 1));
            if (!baseState.Any(x => x.Number == 1 && x.Value == 1) || InventoryMerger.NormalizePath(location).Length == 0) continue;
            if (requirePayload && (!Directory.Exists(location) || !File.Exists(Path.Combine(location, ".build.info")) || !HasPayload(location, token))) continue;
            string name = Path.GetFileName(location.TrimEnd('\\', '/'));
            games.Add(new(name, "Blizzard Entertainment", StringField(baseState, 7), location, "", null, "", "Battle.net", "battlenet:" + uid, RequiresOfficialRemoval: true));
        }
        return games;
    }

    /// <summary>Reads the single verified GOG game identity from the game's own
    /// top-level goggame-&lt;id&gt;.info metadata next to its payload.</summary>
    internal static string GogInfoId(string location, CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(location)) return "";
        try
        {
            if (!Path.IsPathFullyQualified(location) || !Directory.Exists(location)) return "";
            string full = Path.GetFullPath(location);
            for (string? path = full; path != null; path = Path.GetDirectoryName(path))
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return "";
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var file in Directory.EnumerateFiles(full, "goggame-*.info", SearchOption.TopDirectoryOnly))
            {
                token.ThrowIfCancellationRequested();
                var info = new FileInfo(file);
                if (info.Length > 2 * 1024 * 1024 || (info.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                using var json = JsonDocument.Parse(File.ReadAllBytes(file));
                var entry = json.RootElement;
                string id = Text(entry, "gameId");
                if (id.Length == 0 && entry.ValueKind == JsonValueKind.Object &&
                    entry.TryGetProperty("gameId", out var numeric) && numeric.ValueKind == JsonValueKind.Number)
                    id = numeric.GetRawText();
                if (id.Length == 0 || !id.All(char.IsAsciiDigit)) continue;
                if (!Path.GetFileName(file).Equals("goggame-" + id + ".info", StringComparison.OrdinalIgnoreCase)) continue;
                ids.Add(id);
            }
            return ids.Count == 1 ? ids.First() : "";
        }
        catch (Exception e) when (ReadFailure(e)) { return ""; }
    }

    internal static IReadOnlyList<InstalledProgram> Gog(CancellationToken token, Action<string> diagnostic)
    {
        var results = new List<InstalledProgram>();
        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
        foreach (var view in new[] { RegistryView.Registry32, RegistryView.Registry64 })
            try
            {
                using var registry = RegistryKey.OpenBaseKey(hive, view);
                using var games = registry.OpenSubKey(@"SOFTWARE\GOG.com\Games");
                if (games == null) continue;
                foreach (var id in games.GetSubKeyNames())
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        using var key = games.OpenSubKey(id);
                        string location = Convert.ToString(key?.GetValue("path")) ?? "";
                        if (!HasPayload(location, token)) continue;
                        roots.Add(location);
                        string name = Convert.ToString(key?.GetValue("gameName")) ?? Path.GetFileName(location.TrimEnd('\\', '/'));
                        string icon = Convert.ToString(key?.GetValue("exe")) ?? "";
                        if (icon.Length > 0 && !Path.IsPathRooted(icon)) icon = Path.Combine(location, icon);
                        results.Add(new(name, "GOG.com", Convert.ToString(key?.GetValue("buildId")) ?? "", location, icon,
                            null, "", "GOG", "gog:" + id, RequiresOfficialRemoval: true));
                    }
                    catch (Exception e) when (ReadFailure(e)) { diagnostic("GOG: an installation registration is unreadable."); }
                }
            }
            catch (Exception e) when (ReadFailure(e)) { diagnostic("GOG: registry view unavailable (" + e.GetType().Name + ")."); }
        foreach (var programFiles in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) })
            foreach (var parent in new[] { Path.Combine(programFiles, "GOG Galaxy", "Games"), Path.Combine(programFiles, "GOG Games") })
                try { if (Directory.Exists(parent)) foreach (var dir in Directory.GetDirectories(parent)) roots.Add(dir); }
                catch (Exception e) when (ReadFailure(e)) { diagnostic("GOG: library directory unavailable."); }
        // A folder containing an EXE is not sufficient to invent a GOG game.
        // Actual goggame-<id>.info metadata supplies the persistent product identity.
        foreach (var root in roots)
            try
            {
                if (!HasPayload(root, token)) continue;
                foreach (var file in Directory.GetFiles(root, "goggame-*.info"))
                {
                    token.ThrowIfCancellationRequested();
                    using var json = JsonDocument.Parse(File.ReadAllText(file)); var entry = json.RootElement;
                    string id = Text(entry, "gameId");
                    if (id.Length == 0 && entry.TryGetProperty("gameId", out var numeric) && numeric.ValueKind == JsonValueKind.Number) id = numeric.GetRawText();
                    if (id.Length == 0 || !id.All(char.IsAsciiDigit)) continue;
                    // The GOG registry and the same game's info file often describe the
                    // same installation; keep one record so diagnostics and counts agree.
                    if (results.Any(existing => existing.Identifier.Equals("gog:" + id, StringComparison.OrdinalIgnoreCase) &&
                            LeftoverService.EqualPath(existing.Location, root))) continue;
                    string name = Text(entry, "name"); if (name.Length == 0) name = Path.GetFileName(root);
                    results.Add(new(name, "GOG.com", "", root, "", null, "", "GOG", "gog:" + id, RequiresOfficialRemoval: true));
                }
            }
            catch (Exception e) when (ReadFailure(e)) { diagnostic("GOG: installed game metadata unavailable (" + e.GetType().Name + ")."); }
        return results;
    }

    private sealed record Field(int Number, ulong Value, byte[]? Bytes);
    private static List<Field> Fields(byte[] data)
    {
        var fields = new List<Field>(); int offset = 0;
        ulong Varint()
        {
            ulong value = 0;
            for (int shift = 0; shift < 70; shift += 7)
            {
                if (offset >= data.Length) throw new InvalidDataException("Truncated protobuf varint.");
                byte b = data[offset++]; if (shift == 63 && b > 1) throw new InvalidDataException("Overflowing protobuf varint.");
                value |= (ulong)(b & 127) << shift; if ((b & 128) == 0) return value;
            }
            throw new InvalidDataException("Invalid protobuf varint.");
        }
        while (offset < data.Length)
        {
            ulong tag = Varint(); int number = checked((int)(tag >> 3));
            if (number <= 0) throw new InvalidDataException("Invalid protobuf field.");
            int wire = (int)(tag & 7);
            if (wire == 0) fields.Add(new(number, Varint(), null));
            else
            {
                int length = wire switch { 1 => 8, 5 => 4, 2 => checked((int)Varint()), _ => throw new InvalidDataException("Unsupported protobuf wire type.") };
                if (length < 0 || length > data.Length - offset) throw new InvalidDataException("Truncated protobuf field.");
                if (wire == 2) fields.Add(new(number, 0, data.AsSpan(offset, length).ToArray()));
                offset += length;
            }
        }
        return fields;
    }
    private static byte[] BytesField(List<Field> fields, int number) => fields.FirstOrDefault(x => x.Number == number && x.Bytes != null)?.Bytes ?? Array.Empty<byte>();
    private static string StringField(List<Field> fields, int number) => new UTF8Encoding(false, true).GetString(BytesField(fields, number));

    internal static bool HasPayload(string root, CancellationToken token)
    {
        if (InventoryMerger.NormalizePath(root).Length == 0) return false;
        int visited = 0;
        var queue = new Queue<(string Path, int Depth)>(); queue.Enqueue((root, 0));
        while (queue.Count > 0 && visited++ < 256)
        {
            token.ThrowIfCancellationRequested(); var current = queue.Dequeue();
            try
            {
                if ((File.GetAttributes(current.Path) & FileAttributes.ReparsePoint) != 0) continue;
                if (Directory.EnumerateFiles(current.Path, "*.exe").Any(p => !Path.GetFileName(p).StartsWith("unins", StringComparison.OrdinalIgnoreCase)
                    && !Path.GetFileName(p).Contains("crash", StringComparison.OrdinalIgnoreCase))) return true;
                if (current.Depth < 3) foreach (var dir in Directory.EnumerateDirectories(current.Path).Take(256))
                    if (!new[] { ".egstore", "__Installer", "_CommonRedist", "redist" }.Contains(Path.GetFileName(dir), StringComparer.OrdinalIgnoreCase)) queue.Enqueue((dir, current.Depth + 1));
            }
            catch (Exception e) when (ReadFailure(e)) { }
        }
        return false;
    }
}
