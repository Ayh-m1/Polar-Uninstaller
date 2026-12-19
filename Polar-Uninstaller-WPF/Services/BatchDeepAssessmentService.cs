using System.IO;

namespace PolarUninstallerWpf.Services;

/// <summary>One item surfaced in the unified batch review. Uncertain and
/// protected items appear here; only NeedsReview items are selectable.</summary>
public sealed record DeepReviewItem(
    string ProgramName,
    string Category,
    string Path,
    long Bytes,
    string Reason,
    bool Selectable,
    bool Restorable,
    bool NeedsReview);

/// <summary>Read-only pre-removal assessment for one selected program. It never
/// deletes, moves or changes anything; it only informs the batch review.</summary>
public sealed record DeepAssessmentItem(
    string ProgramName,
    bool Supported,
    string Explanation,
    string Status,
    int ConfirmedLeftovers,
    int NeedsReview,
    int Protected,
    bool Partial,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<DeepReviewItem> Items);

/// <summary>
/// Shared read-only assessment used by the batch deep removal review. It uses
/// the same capture, plan, data policy and owned-data evidence as the single
/// removal flow, so batch depth is never reduced.
/// </summary>
public static class BatchDeepAssessmentService
{
    public static string ReviewKey(string category, string path) => category + "|" + path;

    public static Task<DeepAssessmentItem> AssessAsync(InstalledProgram program,
        IReadOnlyList<InstalledProgram> inventory, bool deep, CancellationToken token, bool arabic = false) =>
        Task.Run(() => AssessCoreAsync(program, inventory, deep, token, arabic), token);

    private static async Task<DeepAssessmentItem> AssessCoreAsync(InstalledProgram program,
        IReadOnlyList<InstalledProgram> inventory, bool deep, CancellationToken token, bool arabic)
    {
        token.ThrowIfCancellationRequested();
        var warnings = new List<string>();
        var items = new List<DeepReviewItem>();
        int confirmed = 0, needsReview = 0, protectedCount = 0;
        bool partial = false;
        string explanation;
        try
        {
            var decision = SmartUninstallSelectionService.Evaluate(program, inventory);
            explanation = decision.Explanation(arabic);
            bool supported = deep ? decision.DeepEnabled : decision.GamesEnabled;
            if (!supported)
                return new(program.Name, false, explanation, "Not supported", 0, 0, 0, false,
                    Array.Empty<string>(), Array.Empty<DeepReviewItem>());

            // 1) Personal data inside the installation folder is protected and
            // is never part of the removal scope.
            string root = InventoryMerger.NormalizePath(program.Location);
            if (root.Length > 0 && Directory.Exists(root))
            {
                int personal = 0;
                var pending = new Stack<string>();
                pending.Push(root);
                int visited = 0;
                while (pending.TryPop(out string? directory) && visited < 8192 && personal < 256)
                {
                    token.ThrowIfCancellationRequested();
                    IEnumerable<FileSystemInfo> children;
                    try { children = new DirectoryInfo(directory).EnumerateFileSystemInfos(); }
                    catch (Exception ex) when (RemovalEngine.IsItemError(ex))
                    {
                        partial = true;
                        if (warnings.Count < 12) warnings.Add("Folder could not be inspected: " + directory + " (" + RemovalEngine.Reason(ex) + ")");
                        continue;
                    }
                    foreach (var entry in children)
                    {
                        token.ThrowIfCancellationRequested();
                        if (++visited > 8192) { partial = true; warn("Pre-assessment inspection limit was reached; the deep scan after removal will report the exact result."); break; }
                        try
                        {
                            if ((entry.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                            if (entry is DirectoryInfo child)
                            {
                                if (RemovalDataPolicy.Preserve(child.FullName, root))
                                {
                                    // A personal folder is surfaced as one Protected
                                    // item so it is visible in the unified review.
                                    personal++;
                                    if (personal <= 24)
                                        items.Add(new(program.Name, "Personal data", child.FullName,
                                            PersonalFolderBytes(child.FullName),
                                            "Personal settings or data folder inside the installation folder; protected and never removed automatically",
                                            false, false, false));
                                    continue;
                                }
                                pending.Push(child.FullName);
                                continue;
                            }
                            if (entry is FileInfo file && RemovalDataPolicy.Preserve(file.FullName, root))
                            {
                                personal++;
                                if (personal <= 24)
                                    items.Add(new(program.Name, "Personal data", file.FullName, file.Length,
                                        "Personal settings or data inside the installation folder; protected and never removed automatically",
                                        false, false, false));
                            }
                        }
                        catch (Exception ex) when (RemovalEngine.IsItemError(ex)) { partial = true; }
                    }
                }
                if (personal > 0)
                {
                    protectedCount += personal;
                    if (personal > 24)
                        warn($"{personal - 24} additional personal item(s) inside the installation folder are protected as well.");
                }
            }

            // 2) Same capture + plan as the single removal engine (read-only).
            var scanner = new SharedLeftoverScanner();
            var snapshot = await scanner.CaptureAsync(program, token, includePersonalData: true);
            token.ThrowIfCancellationRequested();
            bool direct = deep && !decision.UsesOfficialUninstaller;
            var plan = await new RemovalEngine(scanner).PlanAsync(snapshot, inventory, direct, token);
            token.ThrowIfCancellationRequested();

            if (RiotGameService.IsProtectedComponent(program))
            {
                protectedCount++;
                partial = true;
                warn("Shared or protected component: direct removal is blocked and only the official uninstaller route may run.");
            }
            foreach (string note in plan.Notes)
            {
                partial = true;
                if (warnings.Count < 16) warnings.Add(note);
            }
            if (plan.Root == null && direct)
            {
                partial = true;
                warn("No verified installation folder is available for direct removal; the official uninstaller route is required.");
            }
            if (plan.Files.Count == 0 && snapshot.Registry.Count == 0 && plan.Notes.Count > 0)
            {
                // Nothing confirmed planned, notes already explain why.
            }

            foreach (var record in snapshot.Registry)
                confirmed++;

            if (snapshot.Settings != null)
            {
                foreach (var target in snapshot.Settings)
                {
                    token.ThrowIfCancellationRequested();
                    if (!RegistryCleanupService.Exists(target)) continue;
                    if (RegistryCleanupService.IsProtectedPath(target.Path)) continue;
                    needsReview++;
                    string display = $"{target.Hive} [{target.View}]\\{target.Path}";
                    items.Add(new(program.Name, "Settings", display, 0,
                        target.Evidence + "; Registry backup required; needs explicit review and is never removed automatically",
                        true, false, true));
                }
            }

            foreach (var data in snapshot.Data
                         .GroupBy(item => item.Path, StringComparer.OrdinalIgnoreCase)
                         .Select(group => group.OrderByDescending(item => item.Evidence.Length).First()))
            {
                token.ThrowIfCancellationRequested();
                if (!Directory.Exists(data.Path)) continue;
                try { if ((File.GetAttributes(data.Path) & FileAttributes.ReparsePoint) != 0) continue; }
                catch (Exception ex) when (RemovalEngine.IsItemError(ex)) { continue; }
                if (RiotGameService.IsSharedPath(data.Path)) continue;
                string evidence = string.IsNullOrWhiteSpace(data.Evidence)
                    ? "Verified application-owned data folder" : data.Evidence;
                if (data.OtherUserProfile)
                {
                    protectedCount++;
                    items.Add(new(program.Name, "Owned data (other user)", data.Path, data.Bytes,
                        evidence + "; belongs to another Windows user profile; protected and never removed automatically",
                        false, false, false));
                    continue;
                }
                needsReview++;
                items.Add(new(program.Name, "Owned data", data.Path, data.Bytes,
                    evidence + "; moved intact to Quarantine (restorable) only after explicit approval",
                    true, true, true));
            }

            string status = partial ? "Partial" : "Complete";
            var distinctWarnings = warnings.Distinct(StringComparer.Ordinal).ToArray();
            return new(program.Name, true, explanation, status, confirmed, needsReview, protectedCount,
                partial, distinctWarnings, items);

            void warn(string message)
            {
                if (warnings.Count < 16 && !warnings.Contains(message, StringComparer.Ordinal)) warnings.Add(message);
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (RemovalEngine.IsItemError(ex) || ex is System.ComponentModel.Win32Exception || ex is InvalidOperationException)
        {
            partial = true;
            string message = "Deep assessment could not finish: " + RemovalEngine.Reason(ex);
            warnings.Add(message);
            return new(program.Name, true, "Deep assessment incomplete", "Incomplete", confirmed, needsReview,
                protectedCount, true, warnings.Distinct(StringComparer.Ordinal).ToArray(), items);
        }
    }

    private static long PersonalFolderBytes(string folder)
    {
        long bytes = 0;
        int visited = 0;
        var pending = new Stack<string>();
        pending.Push(folder);
        while (pending.TryPop(out string? directory) && visited < 2048)
        {
            IEnumerable<string> entries;
            try { entries = Directory.EnumerateFileSystemEntries(directory); }
            catch (Exception ex) when (RemovalEngine.IsItemError(ex)) { continue; }
            foreach (string entry in entries)
            {
                if (++visited >= 2048) break;
                try
                {
                    var attributes = File.GetAttributes(entry);
                    if ((attributes & FileAttributes.ReparsePoint) != 0) continue;
                    if ((attributes & FileAttributes.Directory) != 0) { pending.Push(entry); continue; }
                    bytes += new FileInfo(entry).Length;
                }
                catch (Exception ex) when (RemovalEngine.IsItemError(ex)) { }
            }
        }
        return bytes;
    }
}
