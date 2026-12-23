using System.ComponentModel;
using System.IO;
using System.Security.Cryptography;
using Microsoft.Win32;

namespace PolarUninstallerWpf.Services;

public sealed record DeepLeftoverOutcome(
    bool Removed,
    bool Skipped,
    bool Failed,
    long Bytes,
    IReadOnlyList<string> Messages,
    bool Quarantined = false,
    string? EntryId = null);

public enum DeepLeftoverClass
{
    /// <summary>Verified non-personal routine leftovers that may be quarantined
    /// after the user's unified removal consent.</summary>
    Confirmed,
    /// <summary>Ownership exists but user data/settings may be involved; never
    /// selected or removed automatically.</summary>
    NeedsReview,
    /// <summary>Personal, shared, system or other-user items. Never selectable.</summary>
    Protected
}

public sealed record DeepLeftoverCandidate(
    string Category,
    string Path,
    long Bytes,
    string Reason,
    bool DefaultSelected,
    Func<CancellationToken, Task<DeepLeftoverOutcome>> Remove,
    Func<bool> Exists)
{
    public DeepLeftoverClass Classification { get; init; } = DeepLeftoverClass.Confirmed;
    public bool Restorable { get; init; }
    public string Kind { get; init; } = "";
    public bool Selectable => Classification != DeepLeftoverClass.Protected;
}

public sealed record DeepLeftoverScan(
    IReadOnlyList<DeepLeftoverCandidate> Candidates,
    bool IsPartial,
    IReadOnlyList<string> PartialReasons,
    long EntriesExamined);

public sealed record DeepLeftoverLimits(
    int MaxFiles = DeepLeftoverService.DefaultMaxReviewFiles,
    int MaxDirectories = DeepLeftoverService.DefaultMaxReviewDirectories,
    int MaxEntries = DeepLeftoverService.DefaultMaxReviewEntries,
    long MaxHashedFileBytes = DeepLeftoverService.DefaultMaxHashedReviewFileBytes);

public sealed record DeepLeftoverResult(
    int Removed,
    int Skipped,
    int Failed,
    long ReclaimedBytes,
    IReadOnlyList<string> RemovedPaths,
    IReadOnlyList<string> SkippedPaths,
    IReadOnlyList<string> FailedPaths,
    IReadOnlyList<string> RemainingPaths,
    IReadOnlyList<string> Messages)
{
    public int Quarantined { get; init; }
    public IReadOnlyList<string> QuarantinedPaths { get; init; } = Array.Empty<string>();
    public int ProtectedExcluded { get; init; }
    public IReadOnlyList<string> ProtectedPaths { get; init; } = Array.Empty<string>();
    public int NeedsReview { get; init; }
    public bool Partial { get; init; }
    public IReadOnlyList<string> PartialReasons { get; init; } = Array.Empty<string>();
}

/// <summary>
/// Verified post-uninstall leftover scan. It only runs after removal has been
/// verified and never treats a product-name match alone as ownership.
/// Confirmed routine files are moved to Quarantine (restorable). Settings keys
/// and owned-data folders need explicit review and are never selected
/// automatically. Personal, shared and other-user items are protected and
/// cannot be selected or removed through this service.
/// </summary>
public sealed class DeepLeftoverService
{
    internal const int DefaultMaxReviewFiles = 32768;
    internal const int DefaultMaxReviewDirectories = 16384;
    internal const int DefaultMaxReviewEntries = 131072;
    internal const long DefaultMaxHashedReviewFileBytes = 64L * 1024 * 1024;
    private const int MaxReportedReasons = 24;
    private readonly string? backupDirectory;
    private readonly QuarantineService quarantine;
    private readonly DeepLeftoverLimits limits;

    public DeepLeftoverService(string? backupDirectory = null, QuarantineService? quarantine = null,
        string? quarantineDirectory = null, DeepLeftoverLimits? limits = null)
    {
        this.backupDirectory = backupDirectory;
        this.quarantine = quarantine ?? new QuarantineService(quarantineDirectory);
        this.limits = limits ?? new DeepLeftoverLimits();
    }

    public async Task<IReadOnlyList<DeepLeftoverCandidate>> ScanAsync(UninstallSnapshot before,
        IReadOnlyList<InstalledProgram> inventory, bool removalVerified, CancellationToken token) =>
        (await ScanWithReportAsync(before, inventory, removalVerified, token)).Candidates;

    public async Task<DeepLeftoverScan> ScanWithReportAsync(UninstallSnapshot before,
        IReadOnlyList<InstalledProgram> inventory, bool removalVerified, CancellationToken token,
        RemovalOperationReporter? reporter = null)
    {
        token.ThrowIfCancellationRequested();
        var results = new List<DeepLeftoverCandidate>();
        var registryProblems = new List<string>();
        var appDataProblems = new List<string>();
        var programFileProblems = new List<string>();
        long examined = 0;
        static void AddProblem(List<string> list, string reason)
        {
            if (list.Count < MaxReportedReasons && !list.Contains(reason, StringComparer.Ordinal))
                list.Add(reason);
            else if (list.Count == MaxReportedReasons)
                list.Add("Additional partial-scan reasons were omitted.");
        }
        DeepLeftoverScan Finish()
        {
            var reasons = registryProblems.Concat(appDataProblems).Concat(programFileProblems)
                .Distinct(StringComparer.Ordinal).ToArray();
            return new DeepLeftoverScan(results, reasons.Length > 0, reasons, examined);
        }
        void ReportUnsupportedStage() =>
            reporter?.Report(RemovalStage.ServicesAndTasks, RemovalStageState.Unsupported,
                "Service and scheduled-task leftover scanning is not supported in this build.",
                explanation: RemovalStageExplanationFactory.Create(
                    "This build has no service or scheduled-task scanner.",
                    "هذا الإصدار لا يملك فاحصًا للخدمات أو المهام المجدولة.",
                    "No service or scheduled-task cleanup was attempted or claimed.",
                    "لم تُجرَ أو يُدَّعَ أي تنظيف للخدمات أو المهام المجدولة.",
                    "Services and scheduled tasks remain unchecked by Polar in this build.",
                    "تبقى الخدمات والمهام المجدولة غير مفحوصة بواسطة Polar في هذا الإصدار."));

        var program = before.Program;
        string root = InventoryMerger.NormalizePath(program.Location);
        if (!removalVerified || RiotGameService.IsProtectedComponent(program) ||
            UninstallVerificationService.AnyExecutablePresent(before.Executables) ||
            (root.Length > 0 && DirectRemovalService.RunningProcesses(root).Count > 0) ||
            (root.Length > 0 && inventory.Any(other =>
                UninstallVerificationService.Matches(program, other) &&
                InventoryMerger.NormalizePath(other.Location).Length > 0 &&
                !LeftoverService.EqualPath(other.Location, root) && Directory.Exists(other.Location))))
        {
            const string skipped = "Deep leftover scan skipped: verified removal and ownership checks did not pass.";
            var skippedExplanation = RemovalStageExplanationFactory.Create(
                "The deep leftover scan was skipped because the verified-removal, running-process or ownership checks did not pass.",
                "تُخطّي فحص البقايا العميق لأن فحوص الإزالة المتحقق منها أو العمليات قيد التشغيل أو الملكية لم تنجح.",
                "No leftover was claimed as verified or removed by this skipped scan.",
                "لم يُدَّعَ أن أي بقايا متحقق منها أو أُزيلت بواسطة هذا الفحص المتخطى.",
                "Leftovers in this scope remain unchecked; resolve the reported condition and re-run the checks.",
                "تبقى البقايا في هذا النطاق غير مفحوصة؛ عالج الحالة المبلغ عنها ثم أعد تشغيل الفحوص.");
            reporter?.Report(RemovalStage.ProgramFiles, RemovalStageState.Skipped, skipped, explanation: skippedExplanation);
            reporter?.Report(RemovalStage.AppDataProgramData, RemovalStageState.Skipped, skipped, explanation: skippedExplanation);
            reporter?.Report(RemovalStage.Registry, RemovalStageState.Skipped, skipped, explanation: skippedExplanation);
            ReportUnsupportedStage();
            return Finish();
        }

        string product = InstallationPathResolver.NormalizeProduct(program.Name);
        bool ambiguousProduct = product.Length > 0 && inventory.Any(other =>
            !UninstallVerificationService.Matches(program, other) &&
            InstallationPathResolver.NormalizeProduct(other.Name) == product);

        reporter?.Report(RemovalStage.Registry, RemovalStageState.Running, "Checking exact uninstall registration and settings keys");
        foreach (var record in before.Registry)
        {
            token.ThrowIfCancellationRequested();
            if (!RegistrationExists(record)) continue;
            string display = $"{record.Hive} [{record.View}]\\{record.Path}";
            results.Add(new DeepLeftoverCandidate("Registry", display, 0,
                "Exact pre-uninstall Windows uninstall registration; Registry backup required", true,
                ct => RemoveRegistrationAsync(record, ct), () => RegistrationExistsSafe(record))
            {
                Classification = DeepLeftoverClass.Confirmed, Restorable = false, Kind = "registry"
            });
        }
        int settingsFound = 0;
        {
            var settings = new Dictionary<string, RegistryCleanupTarget>(StringComparer.OrdinalIgnoreCase);
            IReadOnlyList<RegistryCleanupTarget> fresh;
            try { fresh = await Task.Run(() => RegistryCleanupService.CaptureSettings(program, inventory, token), token); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) when (RemovalEngine.IsItemError(ex))
            {
                fresh = Array.Empty<RegistryCleanupTarget>();
                AddProblem(registryProblems, "Registry settings keys could not be fully scanned: " + RemovalEngine.Reason(ex));
            }
            foreach (var target in fresh)
            {
                token.ThrowIfCancellationRequested();
                if (!RegistryCleanupService.Exists(target)) continue;
                settings[SettingsKey(target)] = target;
            }
            if (before.Settings != null)
            {
                foreach (var target in before.Settings)
                {
                    token.ThrowIfCancellationRequested();
                    string key = SettingsKey(target);
                    if (settings.ContainsKey(key) || !RegistryCleanupService.Exists(target)) continue;
                    if (!RegistryCleanupService.MatchesSnapshot(target)) continue;
                    settings[key] = target;
                }
            }
            foreach (var target in settings.Values.OrderBy(item => item.Path, StringComparer.OrdinalIgnoreCase))
            {
                token.ThrowIfCancellationRequested();
                string display = $"{target.Hive} [{target.View}]\\{target.Path}";
                settingsFound++;
                results.Add(new DeepLeftoverCandidate("Settings", display, 0,
                    target.Evidence + "; Registry backup required; needs explicit review and is not removed automatically", false,
                    ct => RemoveSettingsAsync(target, ct), () => RegistryCleanupService.Exists(target))
                {
                    Classification = DeepLeftoverClass.NeedsReview, Restorable = false, Kind = "settings"
                });
            }
        }
        int registryPartialCount = registryProblems.Count;
        // Terminal stage reports are emitted at the end in checklist order
        // (Program Files, AppData/ProgramData, Registry, Services) so a later
        // stage is never Completed while an earlier stage is still Running.
        int appDataPartialCount = 0;

        reporter?.Report(RemovalStage.AppDataProgramData, RemovalStageState.Running,
            "Scanning AppData and ProgramData for application-owned folders");
        int ownedFound = 0, ownedProtected = 0;
        {
            IReadOnlyList<OwnedDataFolder> scanned = Array.Empty<OwnedDataFolder>();
            var ownedIssues = new List<string>();
            try { scanned = await OwnedDataService.ScanAsync(program, token, issue => { lock (ownedIssues) ownedIssues.Add(issue); }); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) when (RemovalEngine.IsItemError(ex))
            { ownedIssues.Add("AppData/ProgramData scan failed: " + RemovalEngine.Reason(ex)); }
            foreach (string issue in ownedIssues.Take(4)) AddProblem(appDataProblems, issue);

            foreach (var data in before.Data.Concat(scanned)
                         .GroupBy(item => item.Path, StringComparer.OrdinalIgnoreCase)
                         .Select(group => group.OrderByDescending(item => item.Evidence.Length).First()))
            {
                token.ThrowIfCancellationRequested();
                if (!Directory.Exists(data.Path) || IsReparsePoint(data.Path)) continue;
                if (RiotGameService.IsSharedPath(data.Path)) continue;
                if (root.Length > 0 && (PathWithin(data.Path, root) || PathWithin(root, data.Path))) continue;
                ownedFound++;
                string evidence = string.IsNullOrWhiteSpace(data.Evidence)
                    ? "Verified application-owned data folder; product and publisher evidence matched"
                    : data.Evidence;
                if (ambiguousProduct)
                    evidence += "; another installed application shares the product name, so this folder is preserved for explicit review and never removed automatically";
                bool otherProfile = data.OtherUserProfile || IsOtherUserProfilePath(data.Path);
                if (otherProfile)
                {
                    ownedProtected++;
                    results.Add(new DeepLeftoverCandidate("Owned data", data.Path, data.Bytes,
                        evidence + "; belongs to another Windows user profile; protected and never removed automatically", false,
                        ct => Task.FromResult(Failed("Data folder belongs to another Windows user profile and was not touched: " + data.Path)),
                        () => Directory.Exists(data.Path))
                    {
                        Classification = DeepLeftoverClass.Protected, Restorable = false, Kind = "owned-data"
                    });
                    continue;
                }
                var owner = program with
                {
                    Location = data.Path, RequiresOfficialRemoval = false, Identifier = "",
                    Registration = null, Uninstall = "", Source = "Windows"
                };
                bool valid = true;
                try { DirectRemovalService.Validate(owner, inventory); }
                catch (Exception ex) when (RemovalEngine.IsItemError(ex)) { valid = false; }
                if (!valid) continue;
                int personal = CountPersonalFiles(data.Path, token);
                string personalNote = ambiguousProduct
                    ? "; preserved for explicit review because another installed application shares the product name; never removed automatically"
                    : personal > 0
                        ? $"; contains {personal} personal-looking file(s). The folder is moved intact to Quarantine (restorable) only after explicit review"
                        : "; needs explicit review; moved intact to Quarantine (restorable) only after approval";
                results.Add(new DeepLeftoverCandidate("Owned data", data.Path, data.Bytes,
                    evidence + personalNote, false,
                    ct => QuarantineOwnedDataAsync(owner, inventory, data, ct), () => Directory.Exists(data.Path))
                {
                    Classification = DeepLeftoverClass.NeedsReview, Restorable = true, Kind = "owned-data"
                });
            }
        }
        appDataPartialCount = appDataProblems.Count;

        reporter?.Report(RemovalStage.ProgramFiles, RemovalStageState.Running,
            "Scanning the verified installation folder");
        if (root.Length > 0 && Directory.Exists(root))
        {
            var rootScan = await AddInstallationRootCandidatesAsync(results, program, root, inventory, token,
                reason => AddProblem(programFileProblems, reason));
            examined += rootScan.Examined;
        }
        var finalReasons = programFileProblems.Distinct(StringComparer.Ordinal).ToArray();
        var registryReasons = registryProblems.Distinct(StringComparer.Ordinal).ToArray();
        var appDataReasons = appDataProblems.Distinct(StringComparer.Ordinal).ToArray();
        reporter?.Report(RemovalStage.ProgramFiles,
            finalReasons.Length > 0 ? RemovalStageState.Incomplete : RemovalStageState.Completed,
            finalReasons.Length > 0 ? "Installation folder scan was partial: " + string.Join(" | ", finalReasons.Take(3)) : "Installation folder scan finished",
            examined: examined, found: results.Count,
            explanation: finalReasons.Length > 0
                ? RemovalStageExplanationFactory.Partial("installation-folder scan", "فحص مجلد التثبيت", finalReasons,
                    "Every file and folder that could be read was classified; confirmed routine leftovers are handled and uncertain items are preserved.",
                    "صُنّف كل ملف ومجلد أمكنت قراءته؛ وتُعالج البقايا الروتينية المؤكدة وتُحفظ العناصر غير المؤكدة.",
                    "Unreadable folders and entries skipped by scan limits remain unchecked and are not assumed clean.",
                    "المجلدات والعناصر غير المقروءة أو التي تجاوزها حد الفحص تبقى غير مفحوصة ولا يُفترض نظافتها.")
                : null);
        reporter?.Report(RemovalStage.AppDataProgramData,
            appDataPartialCount > 0 ? RemovalStageState.Incomplete : RemovalStageState.Completed,
            appDataPartialCount > 0
                ? "AppData and ProgramData scan finished with issues: " + string.Join(" | ", appDataReasons.Take(3))
                : "AppData and ProgramData scan finished", examined: ownedFound, found: ownedFound,
            warnings: ownedProtected,
            explanation: appDataPartialCount > 0
                ? RemovalStageExplanationFactory.Partial("AppData/ProgramData scan", "فحص AppData وProgramData", appDataReasons,
                    "All readable owned-data locations were checked and protected or uncertain folders were preserved.",
                    "فُحصت مواقع البيانات المملوكة القابلة للقراءة وحُفظت المجلدات المحمية أو غير المؤكدة.",
                    "Unreadable data locations remain unchecked and are not assumed clean.",
                    "مواقع البيانات غير المقروءة تبقى غير مفحوصة ولا يُفترض نظافتها.")
                : null);
        reporter?.Report(RemovalStage.Registry,
            registryPartialCount > 0 ? RemovalStageState.Incomplete : RemovalStageState.Completed,
            registryPartialCount > 0
                ? "Uninstall registration and settings scan finished with issues: " + string.Join(" | ", registryReasons.Take(3))
                : "Uninstall registration and settings scan finished", examined: before.Registry.Count + settingsFound,
            found: settingsFound + results.Count(candidate => candidate.Category == "Registry"),
            warnings: registryPartialCount,
            explanation: registryPartialCount > 0
                ? RemovalStageExplanationFactory.Partial("Registry settings scan", "فحص إعدادات Registry", registryReasons,
                    "The exact uninstall registration and every readable settings key were checked.",
                    "فُحص تسجيل إلغاء التثبيت المطابق وكل مفتاح إعدادات قابل للقراءة.",
                    "Settings keys that could not be read remain unchecked and are not assumed absent.",
                    "مفاتيح الإعدادات التي تعذرت قراءتها تبقى غير مفحوصة ولا يُفترض غيابها.")
                : null);
        ReportUnsupportedStage();
        return Finish();
    }

    public async Task<DeepLeftoverResult> ApplyAsync(IEnumerable<DeepLeftoverCandidate> selected,
        IProgress<string>? progress, CancellationToken token, RemovalOperationReporter? reporter = null,
        bool partial = false, IReadOnlyList<string>? partialReasons = null, bool deferTerminal = false)
    {
        var items = selected
            .GroupBy(candidate => candidate.Category + "|" + candidate.Path, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .ToArray();
        // Files, Registry entries and owned-data folders are removed first so
        // selected parent folders can then be pruned only when truly empty.
        var ordered = items.Where(candidate => !IsFolder(candidate))
            .Concat(items.Where(IsFolder).OrderByDescending(candidate => candidate.Path.Length))
            .ToArray();
        int removed = 0, skipped = 0, failed = 0, quarantined = 0, protectedExcluded = 0;
        long bytes = 0;
        var removedPaths = new List<string>();
        var skippedPaths = new List<string>();
        var failedPaths = new List<string>();
        var quarantinedPaths = new List<string>();
        var protectedPaths = new List<string>();
        var messages = new List<string>();
        int handled = 0, reportedProcessed = 0, reportedErrors = 0, reportedWarnings = 0;
        int progressStep = Math.Max(1, ordered.Length / 100);
        void ReportProgress(bool force = false)
        {
            if (reporter == null) return;
            if (!force && handled < ordered.Length && handled % progressStep != 0) return;
            int newProcessed = removed - reportedProcessed;
            int newErrors = failed - reportedErrors;
            int newWarnings = skipped + protectedExcluded - reportedWarnings;
            reporter.Report(RemovalStage.QuarantineOrDelete, RemovalStageState.Running,
                $"Processing approved item {handled} of {ordered.Length}",
                processed: Math.Max(0, newProcessed), errors: Math.Max(0, newErrors),
                warnings: Math.Max(0, newWarnings),
                progressCurrent: handled, progressTotal: ordered.Length);
            reportedProcessed = removed; reportedErrors = failed; reportedWarnings = skipped + protectedExcluded;
        }
        reporter?.Report(RemovalStage.QuarantineOrDelete, RemovalStageState.Running,
            $"Processing {ordered.Length} approved item(s)", progressCurrent: 0, progressTotal: ordered.Length);
        foreach (var candidate in ordered)
        {
            token.ThrowIfCancellationRequested();
            handled++;
            if (candidate.Classification == DeepLeftoverClass.Protected)
            {
                skipped++; protectedExcluded++;
                skippedPaths.Add(candidate.Path); protectedPaths.Add(candidate.Path);
                messages.Add("Protected item was preserved and not removed: " + candidate.Path + " (" + candidate.Reason + ")");
                progress?.Report(candidate.Path);
                ReportProgress();
                continue;
            }
            DeepLeftoverOutcome outcome;
            if (!ExistsSafe(candidate))
            {
                outcome = Skipped("Skipped already absent leftover: " + candidate.Path);
            }
            else
            {
                try { outcome = await candidate.Remove(token); }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) when (RemovalEngine.IsItemError(ex) || ex is Win32Exception)
                {
                    outcome = Failed($"Failed to remove leftover: {candidate.Path} ({ex.GetType().Name})");
                }
            }
            token.ThrowIfCancellationRequested();
            messages.AddRange(outcome.Messages);
            if (outcome.Failed)
            {
                failed++;
                failedPaths.Add(candidate.Path);
            }
            else if (outcome.Removed)
            {
                removed++;
                removedPaths.Add(candidate.Path);
                if (outcome.Quarantined) { quarantined++; quarantinedPaths.Add(candidate.Path); }
                bytes += Math.Max(0, outcome.Bytes);
            }
            else
            {
                skipped++;
                skippedPaths.Add(candidate.Path);
            }
            progress?.Report(candidate.Path);
            ReportProgress();
        }
        if (handled > 0) ReportProgress(force: true);
        var remaining = ordered.Where(ExistsSafe).Select(candidate => candidate.Path)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var reasons = partialReasons ?? Array.Empty<string>();
        var applyState = failed > 0 || partial ? RemovalStageState.Incomplete : RemovalStageState.Completed;
        string applyMessage = $"Removed {removed} (quarantined {quarantined}), skipped {skipped}, failed {failed}, protected {protectedExcluded}";
        var applyExplanation = applyState == RemovalStageState.Incomplete
            ? RemovalStageExplanationFactory.Create(
                failed > 0
                    ? $"{failed} verified leftover item(s) could not be cleaned and remain in place."
                    : "Leftover cleanup ran on a partial scan, so some locations were not included in the cleanup.",
                failed > 0
                    ? $"تعذر تنظيف {failed} من عناصر البقايا المتحقق منها وبقيت في مكانها."
                    : "جُري تنظيف البقايا على فحص جزئي؛ لذلك لم تُشمل بعض المواقع في التنظيف.",
                $"{removed} item(s) were handled and {quarantined} were quarantined; every confirmed item that could be read was processed.",
                $"عُولج {removed} عنصرًا وحُجر {quarantined}؛ وعُولج كل عنصر مؤكد أمكنت قراءته.",
                failed > 0
                    ? "Failed items remain in place and unchecked leftovers were not assumed gone."
                    : "Locations outside the completed scan remain unchecked and were not assumed clean.",
                failed > 0
                    ? "العناصر التي تعذر تنظيفها بقيت في مكانها ولم يُفترض اختفاء البقايا غير المفحوصة."
                    : "المواقع خارج الفحص المكتمل تبقى غير مفحوصة ولم يُفترض نظافتها.",
                failed > 0 ? applyMessage : string.Join(" | ", reasons.Take(4)))
            : null;
        if (deferTerminal)
            // Counters were already reported as real deltas by ReportProgress;
            // only the terminal state and measured position are deferred.
            reporter?.DeferTerminal(RemovalStage.QuarantineOrDelete, applyState, applyMessage,
                progressCurrent: handled, progressTotal: ordered.Length, explanation: applyExplanation);
        else
            reporter?.Report(RemovalStage.QuarantineOrDelete, applyState, applyMessage,
                progressCurrent: handled, progressTotal: ordered.Length, explanation: applyExplanation);
        return new DeepLeftoverResult(removed, skipped, failed, bytes,
            removedPaths, skippedPaths, failedPaths, remaining, messages)
        {
            Quarantined = quarantined,
            QuarantinedPaths = quarantinedPaths,
            ProtectedExcluded = protectedExcluded,
            ProtectedPaths = protectedPaths,
            Partial = partial,
            PartialReasons = reasons
        };
    }

    private async Task<(long Examined, int Files)> AddInstallationRootCandidatesAsync(List<DeepLeftoverCandidate> results,
        InstalledProgram original, string root, IReadOnlyList<InstalledProgram> inventory, CancellationToken token,
        Action<string> partial)
    {
        var others = inventory.Where(program => !UninstallVerificationService.Matches(original, program)).ToArray();
        var reviewOwner = original with
        {
            Location = root, RequiresOfficialRemoval = false, Identifier = "",
            Registration = null, Uninstall = "", Source = "Windows"
        };
        try { DirectRemovalService.Validate(reviewOwner, others); }
        catch (Exception ex) when (RemovalEngine.IsItemError(ex))
        {
            partial("The installation folder could not be reviewed safely: " + RemovalEngine.Reason(ex));
            return (0, 0);
        }
        var otherLocations = others.Select(program => InventoryMerger.NormalizePath(program.Location))
            .Where(path => path.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

        var files = new List<(string Path, long Bytes, DateTime Written, string Hash)>();
        var directories = new List<string> { root };
        var pending = new Stack<string>();
        pending.Push(root);
        int entries = 0;
        bool fileLimit = false, directoryLimit = false, entryLimit = false;
        while (pending.TryPop(out string? directory))
        {
            token.ThrowIfCancellationRequested();
            if (entries >= limits.MaxEntries || directories.Count > limits.MaxDirectories || files.Count >= limits.MaxFiles) break;
            if (!Directory.Exists(directory) || IsReparsePoint(directory)) continue;
            IEnumerable<FileSystemInfo> children;
            try { children = new DirectoryInfo(directory).EnumerateFileSystemInfos(); }
            catch (Exception ex) when (RemovalEngine.IsItemError(ex))
            {
                partial("Folder could not be read (" + directory + "): " + RemovalEngine.Reason(ex));
                continue;
            }
            foreach (var entry in children)
            {
                token.ThrowIfCancellationRequested();
                if (++entries > limits.MaxEntries) { entryLimit = true; break; }
                try
                {
                    if ((entry.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    if (entry is DirectoryInfo child)
                    {
                        if (directories.Count >= limits.MaxDirectories) { directoryLimit = true; continue; }
                        directories.Add(child.FullName);
                        pending.Push(child.FullName);
                    }
                    else if (entry is FileInfo file)
                    {
                        if (files.Count >= limits.MaxFiles) { fileLimit = true; continue; }
                        files.Add((file.FullName, file.Length, file.LastWriteTimeUtc, ""));
                    }
                }
                catch (Exception ex) when (RemovalEngine.IsItemError(ex))
                {
                    partial("An item could not be inspected: " + RemovalEngine.Reason(ex));
                }
            }
        }
        if (entryLimit || entries > limits.MaxEntries) partial($"Deep scan stopped at the entry limit ({DisplayFormat.Number(limits.MaxEntries)}).");
        if (directoryLimit) partial($"Deep scan stopped adding folders at the folder limit ({DisplayFormat.Number(limits.MaxDirectories)}).");
        if (fileLimit) partial($"Deep scan stopped adding files at the file limit ({DisplayFormat.Number(limits.MaxFiles)}).");

        // Hash independent files in parallel; this is the dominant cost for a
        // large installation. Personal files are never selected for deletion,
        // so they are not hashed at all.
        var reviewed = new (ReviewFile File, bool Personal, bool HashFailed)?[files.Count];
        await Parallel.ForEachAsync(Enumerable.Range(0, files.Count),
            new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = token },
            async (index, ct) =>
            {
                var item = files[index];
                bool personal = RemovalDataPolicy.Preserve(item.Path, root);
                string hash = "";
                bool hashFailed = false;
                if (!personal && item.Bytes <= limits.MaxHashedFileBytes)
                {
                    try
                    {
                        await using var stream = new FileStream(item.Path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true);
                        hash = Convert.ToHexString(await SHA256.HashDataAsync(stream, ct));
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) when (RemovalEngine.IsItemError(ex)) { hashFailed = true; }
                }
                reviewed[index] = (new ReviewFile(item.Path, item.Bytes, item.Written, hash), personal, hashFailed);
            });
        int unverifiedFiles = 0;
        foreach (var entry in reviewed)
        {
            if (entry is not { } value) continue;
            var fingerprint = value.File;
            if (value.Personal)
            {
                results.Add(new DeepLeftoverCandidate("Personal data", fingerprint.Path, fingerprint.Bytes,
                    "Personal settings or data inside the verified installation folder; protected and never removed automatically",
                    false,
                    ct => Task.FromResult(Failed("Personal data is protected and was not removed: " + fingerprint.Path)),
                    () => File.Exists(fingerprint.Path))
                {
                    Classification = DeepLeftoverClass.Protected, Restorable = false, Kind = "personal"
                });
                continue;
            }
            if (fingerprint.Hash.Length > 0)
            {
                results.Add(new DeepLeftoverCandidate("File", fingerprint.Path, fingerprint.Bytes,
                    "Remaining routine file inside the verified installation folder; fingerprint verified; moved to Quarantine (restorable)",
                    true,
                    ct => QuarantineReviewFileAsync(fingerprint, root, otherLocations, original.Name, ct),
                    () => File.Exists(fingerprint.Path))
                {
                    Classification = DeepLeftoverClass.Confirmed, Restorable = true, Kind = "file"
                });
                continue;
            }
            unverifiedFiles++;
            string reason = fingerprint.Bytes > limits.MaxHashedFileBytes
                ? "File is larger than the content-hash limit; it was not fingerprint-verified and needs explicit review before it is moved to Quarantine (restorable)"
                : "File content could not be read for verification; it needs explicit review before it is moved to Quarantine (restorable)";
            results.Add(new DeepLeftoverCandidate("File", fingerprint.Path, fingerprint.Bytes, reason, false,
                ct => QuarantineReviewFileAsync(fingerprint, root, otherLocations, original.Name, ct),
                () => File.Exists(fingerprint.Path))
            {
                Classification = DeepLeftoverClass.NeedsReview, Restorable = true, Kind = "file-unverified"
            });
        }
        // Files that could not be content-verified are intentionally classified
        // as NeedsReview and preserved. The scan itself finished and enumerated
        // them, so they are reported as preserved review items rather than as an
        // incomplete required check.
        foreach (string directory in directories)
        {
            token.ThrowIfCancellationRequested();
            string target = directory;
            results.Add(new DeepLeftoverCandidate("Folder", target, 0,
                "Verified installation folder; removed only when empty", true,
                ct => RemoveEmptyReviewFolderAsync(target, root, otherLocations, ct),
                () => Directory.Exists(target))
            {
                Classification = DeepLeftoverClass.Confirmed, Restorable = false, Kind = "folder"
            });
        }
        return (entries, files.Count);
    }

    private async Task<DeepLeftoverOutcome> RemoveRegistrationAsync(RegistryLeftover record, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            var messages = await new LeftoverService(backupDirectory).RemoveAsync(
                new LeftoverReport(Array.Empty<string>(), new[] { record }));
            token.ThrowIfCancellationRequested();
            if (messages.Any(message => message.StartsWith("Removed exact registration", StringComparison.Ordinal)) &&
                !LeftoverService.RegistrationExists(record)) return Removed(0, messages);
            if (!LeftoverService.RegistrationExists(record)) return Skipped(messages);
            return Failed(messages.Count > 0 ? messages : new[] { "Failed to remove uninstall registration: " + record.Path });
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (RemovalEngine.IsItemError(ex) || ex is Win32Exception)
        {
            return Failed($"Failed to remove uninstall registration: {record.Path} ({ex.GetType().Name})");
        }
    }

    private async Task<DeepLeftoverOutcome> RemoveSettingsAsync(RegistryCleanupTarget target, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var result = await RegistryCleanupService.RemoveAsync(new[] { target }, backupDirectory, token);
        token.ThrowIfCancellationRequested();
        if (result.Removed > 0) return Removed(0, result.Messages);
        if (!RegistryCleanupService.Exists(target)) return Skipped(result.Messages);
        return Failed(result.Messages.Count > 0
            ? result.Messages
            : new[] { $"Failed to remove Registry settings key: {target.Path}" });
    }

    /// <summary>Owned-data folders are moved intact to Quarantine. The folder is
    /// never permanently deleted; if it cannot be quarantined safely it stays.</summary>
    private async Task<DeepLeftoverOutcome> QuarantineOwnedDataAsync(InstalledProgram owner,
        IReadOnlyList<InstalledProgram> inventory, OwnedDataFolder data, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            DirectRemovalService.Validate(owner, inventory);
            if (RiotGameService.IsSharedPath(data.Path)) return Failed("Shared paths are never quarantined: " + data.Path);
            if (IsReparsePoint(data.Path)) return Skipped("Skipped link or junction: " + data.Path);
            if (RemovalDataPolicy.Preserve(data.Path, owner.Location))
                return Skipped("Preserved personal/settings folder: " + data.Path);
        }
        catch (Exception ex) when (RemovalEngine.IsItemError(ex))
        {
            return Failed("Owned data was not quarantined: " + ex.Message);
        }
        var evidence = string.IsNullOrWhiteSpace(data.Evidence) ? "Verified application-owned data folder" : data.Evidence;
        var result = await quarantine.QuarantineDirectoryAsync(data.Path, "Owned data", owner.Name,
            evidence, null, token);
        token.ThrowIfCancellationRequested();
        if (result.Entry != null && result.Success)
            return new DeepLeftoverOutcome(true, false, false, result.Bytes,
                new[] { "Quarantined owned data folder: " + data.Path + " (restorable, id " + result.Entry.Id + ")" }, true, result.Entry.Id);
        if (result.Entry != null && !result.Success && !Directory.Exists(data.Path))
            return new DeepLeftoverOutcome(true, false, false, result.Bytes,
                new[] { result.Message + " (restorable, id " + result.Entry.Id + ")" }, true, result.Entry.Id);
        if (!Directory.Exists(data.Path)) return Skipped("Skipped already absent folder: " + data.Path);
        return Failed(result.Message.Length > 0 ? result.Message : "Owned data folder could not be quarantined and was preserved: " + data.Path);
    }

    private async Task<DeepLeftoverOutcome> QuarantineReviewFileAsync(ReviewFile file, string root,
        IReadOnlyList<string> otherLocations, string programName, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            ValidateReviewTarget(file.Path, root, otherLocations);
            if (!File.Exists(file.Path)) return Skipped("Skipped already absent file: " + file.Path);
            var attributes = File.GetAttributes(file.Path);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                return Skipped("Skipped link or junction: " + file.Path);
            var info = new FileInfo(file.Path);
            if (info.Length != file.Bytes || info.LastWriteTimeUtc != file.WrittenUtc)
                return Skipped("Skipped changed file: " + file.Path);
            if (file.Hash.Length > 0)
            {
                await using var stream = new FileStream(file.Path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true);
                string current = Convert.ToHexString(await SHA256.HashDataAsync(stream, token));
                if (!current.Equals(file.Hash, StringComparison.Ordinal))
                    return Skipped("Skipped changed file: " + file.Path);
            }
            var moved = await quarantine.QuarantineFileAsync(file.Path, "File", programName,
                "Verified remaining installation file", null, token);
            if (!moved.Success)
                return Failed("Leftover file was preserved; quarantine failed: " + file.Path + " (" + moved.Message + ")");
            if (File.Exists(file.Path)) return Failed("File remains after quarantine: " + file.Path);
            await FileChangeHub.PublishAsync(new[] { new FileChange(file.Path, true, moved.Bytes) });
            return new DeepLeftoverOutcome(true, false, false, moved.Bytes,
                new[] { "Quarantined remaining file: " + file.Path + " (restorable, id " + (moved.Entry?.Id ?? "?") + ")" },
                true, moved.Entry?.Id);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (RemovalEngine.IsItemError(ex) || ex is Win32Exception)
        {
            return Failed($"Failed to remove file: {file.Path} ({RemovalEngine.Reason(ex)})");
        }
    }

    private async Task<DeepLeftoverOutcome> RemoveEmptyReviewFolderAsync(string directory, string root,
        IReadOnlyList<string> otherLocations, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            ValidateReviewTarget(directory, root, otherLocations);
            if (!Directory.Exists(directory)) return Skipped("Skipped already absent folder: " + directory);
            if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                return Skipped("Skipped link or junction: " + directory);
            if (Directory.EnumerateFileSystemEntries(directory).Any())
                return Skipped("Skipped non-empty folder: " + directory);
            Directory.Delete(directory, false);
            BrowserOperationsService.VerifyAbsent(directory);
            await FileChangeHub.PublishAsync(new[] { new FileChange(directory, true, 0, true) });
            return Removed(0, "Removed empty folder: " + directory);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (RemovalEngine.IsItemError(ex) || ex is Win32Exception)
        {
            return Failed($"Failed to remove empty folder: {directory} ({RemovalEngine.Reason(ex)})");
        }
    }

    private static void ValidateReviewTarget(string target, string root, IReadOnlyList<string> otherLocations)
    {
        RemovalEngine.EnsurePath(target, root);
        foreach (string other in otherLocations)
            if (PathWithin(other, root) || PathWithin(root, other))
                throw new IOException("The installation folder is shared with another installed application.");
    }

    private static int CountPersonalFiles(string folder, CancellationToken token)
    {
        int personal = 0;
        var pending = new Stack<string>();
        pending.Push(folder);
        int visited = 0;
        while (pending.TryPop(out string? directory) && visited < 2048)
        {
            token.ThrowIfCancellationRequested();
            IEnumerable<string> entries;
            try { entries = Directory.EnumerateFileSystemEntries(directory); }
            catch (Exception ex) when (RemovalEngine.IsItemError(ex)) { continue; }
            foreach (string entry in entries)
            {
                if (++visited >= 2048 || personal >= 100) break;
                try
                {
                    if (IsReparsePoint(entry)) continue;
                    if ((File.GetAttributes(entry) & FileAttributes.Directory) != 0) { pending.Push(entry); continue; }
                    if (RemovalDataPolicy.Preserve(entry, folder)) personal++;
                }
                catch (Exception ex) when (RemovalEngine.IsItemError(ex)) { }
            }
        }
        return personal;
    }

    private static bool IsOtherUserProfilePath(string path)
    {
        string current = Path.TrimEndingDirectorySeparator(Path.GetFullPath(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));
        return path.Contains(@"\AppData\", StringComparison.OrdinalIgnoreCase) && !PathWithin(path, current);
    }

    // HKCU and a loaded HKU hive are not redirected between 32/64 views, so one
    // user key must be offered once; HKLM views can hold genuinely separate keys.
    private static string SettingsKey(RegistryCleanupTarget target) =>
        target.Hive is RegistryHive.CurrentUser or RegistryHive.Users
            ? $"{target.Hive}|{target.Path}"
            : $"{target.Hive}|{target.View}|{target.Path}";

    private static bool RegistrationExists(RegistryLeftover record)
    {
        try { return LeftoverService.RegistrationExists(record); }
        catch (Exception ex) when (RemovalEngine.IsItemError(ex)) { return true; }
    }

    private static bool RegistrationExistsSafe(RegistryLeftover record) => RegistrationExists(record);

    private static bool ExistsSafe(DeepLeftoverCandidate candidate)
    {
        try { return candidate.Exists(); }
        catch (Exception ex) when (RemovalEngine.IsItemError(ex)) { return true; }
    }

    private static bool IsFolder(DeepLeftoverCandidate candidate) =>
        candidate.Category.Equals("Folder", StringComparison.OrdinalIgnoreCase);

    private static bool IsReparsePoint(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        catch (Exception ex) when (RemovalEngine.IsItemError(ex)) { return true; }
    }

    private static bool PathWithin(string child, string parent)
    {
        if (string.IsNullOrWhiteSpace(child) || string.IsNullOrWhiteSpace(parent)) return false;
        try
        {
            string full = Path.GetFullPath(child).TrimEnd('\\');
            string root = Path.GetFullPath(parent).TrimEnd('\\');
            return full.Equals(root, StringComparison.OrdinalIgnoreCase) ||
                   full.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (RemovalEngine.IsItemError(ex)) { return true; }
    }

    private static DeepLeftoverOutcome Removed(long bytes, IEnumerable<string> messages) =>
        new(true, false, false, bytes, messages.ToArray());

    private static DeepLeftoverOutcome Removed(long bytes, string message) =>
        new(true, false, false, bytes, new[] { message });

    private static DeepLeftoverOutcome Skipped(string message) =>
        new(false, true, false, 0, new[] { message });

    private static DeepLeftoverOutcome Skipped(IEnumerable<string> messages) =>
        new(false, true, false, 0, messages.ToArray());

    private static DeepLeftoverOutcome Failed(string message) =>
        new(false, false, true, 0, new[] { message });

    private static DeepLeftoverOutcome Failed(IEnumerable<string> messages) =>
        new(false, false, true, 0, messages.ToArray());

    private sealed record ReviewFile(string Path, long Bytes, DateTime WrittenUtc, string Hash);
}
