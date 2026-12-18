using System.IO;

namespace PolarUninstallerWpf.Services;

public sealed record BrokenRegistrationResult(int Removed, int Failed, bool RegistrationGone,
    IReadOnlyList<string> Messages);

/// <summary>
/// A Windows uninstall registration is "broken" when its registered
/// uninstaller is missing AND no installation payload remains. Such an entry
/// can be backed up and removed exactly, without deleting any file. A live
/// payload or a runnable uninstaller keeps the normal verified route.
/// </summary>
public static class BrokenRegistrationService
{
    public static bool IsBroken(InstalledProgram program) => IsBroken(program, CancellationToken.None);

    public static bool IsBroken(InstalledProgram program, CancellationToken token)
    {
        if (program.Registration is null) return false;
        token.ThrowIfCancellationRequested();
        bool commandAvailable = UninstallCommandService.TryParse(program.Uninstall, out var executable, out _) &&
            executable.Length > 0 &&
            File.Exists(Environment.ExpandEnvironmentVariables(executable.Trim().Trim('"')));
        if (commandAvailable) return false;
        string location = InventoryMerger.NormalizePath(program.Location);
        if (location.Length > 0 && Directory.Exists(location) &&
            LauncherMetadataDiscovery.HasPayload(location, token)) return false;
        return true;
    }

    public static async Task<BrokenRegistrationResult> CleanAsync(InstalledProgram program,
        string? backupDirectory = null, CancellationToken token = default)
    {
        if (program.Registration is not { } record)
            return new(0, 0, true, new[] { "No exact uninstall registration was captured." });
        token.ThrowIfCancellationRequested();
        if (!LeftoverService.RegistrationExists(record))
            return new(0, 0, true, new[] { "The uninstall registration is already gone." });
        var messages = await new LeftoverService(backupDirectory).RemoveAsync(
            new LeftoverReport(Array.Empty<string>(), new[] { record }));
        token.ThrowIfCancellationRequested();
        bool gone = !LeftoverService.RegistrationExists(record);
        int removed = messages.Count(message => message.StartsWith("Removed exact registration", StringComparison.Ordinal));
        return new(removed, gone ? 0 : 1, gone, messages);
    }
}
