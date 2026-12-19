using System.IO;
using System.Security;

namespace PolarUninstallerWpf.Services;

public enum StoreLeftoverClassification
{
    ConfirmedCache,
    NeedsReview,
    Protected
}

public sealed record StoreLeftoverItem(
    string Path,
    string RelativePath,
    string Category,
    string Reason,
    long Bytes,
    StoreLeftoverClassification Classification);

public sealed record StoreStageOutcome(
    RemovalStageState State,
    string Message,
    RemovalStageExplanation Explanation,
    long Examined = 0,
    long Found = 0,
    long Processed = 0,
    long Errors = 0,
    long Warnings = 0);

public sealed record StoreLeftoverScan(
    IReadOnlyList<string> Families,
    IReadOnlyList<string> DataRoots,
    IReadOnlyList<StoreLeftoverItem> Items,
    bool Partial,
    IReadOnlyList<string> PartialReasons,
    long Examined,
    bool PackagePayloadCheckPerformed,
    bool PackagePayloadPresent,
    StoreStageOutcome ProgramFiles,
    StoreStageOutcome AppData,
    StoreStageOutcome Registry,
    StoreStageOutcome Services)
{
    public IReadOnlyList<StoreLeftoverItem> Confirmed =>
        Items.Where(item => item.Classification == StoreLeftoverClassification.ConfirmedCache).ToArray();
    public int ProtectedPreserved =>
        Items.Count(item => item.Classification == StoreLeftoverClassification.Protected);
    public int UncertainPreserved =>
        Items.Count(item => item.Classification == StoreLeftoverClassification.NeedsReview);
}

public sealed record StoreLeftoverResult(
    StoreLeftoverScan Scan,
    int Quarantined,
    int Failed,
    long QuarantinedBytes,
    IReadOnlyList<string> QuarantinedPaths,
    IReadOnlyList<string> FailedPaths,
    IReadOnlyList<string> Messages,
    StoreStageOutcome Quarantine);

/// <summary>
/// Targeted, conservative assessment for an exact Microsoft Store package
/// family. It reads only the current user's <c>%LOCALAPPDATA%\Packages\&lt;Family&gt;</c>
/// folder (when removal was verified), preserves LocalState/RoamingState/
/// Settings and every personal or ambiguous item,, and can move only regular
/// files from recognized cache/temp subfolders into restorable quarantine.
/// It never deletes package payloads under WindowsApps and never performs a
/// broad Registry scan.
/// </summary>
public sealed class StoreLeftoverService
{
    private static readonly string[] ReservedDataFolders = { "LocalState", "RoamingState", "Settings" };
    private static readonly string[] TopLevelCacheFolders = { "TempState", "LocalCache" };
    private static readonly string[] AcCacheFolders = { "Temp", "INetCache" };
    private static readonly HashSet<string> PersonalStemTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        "setting", "settings", "preference", "preferences", "profile", "profiles",
        "save", "saves", "saved", "document", "documents", "account", "accounts",
        "userdata", "backup", "backups", "config", "configuration"
    };

    public StoreLeftoverService(string? localAppDataRoot = null, QuarantineService? quarantine = null)
    {
        string root = string.IsNullOrWhiteSpace(localAppDataRoot)
            ? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
            : localAppDataRoot;
        LocalAppDataRoot = Path.GetFullPath(root);
        Quarantine = quarantine ?? new QuarantineService();
    }

    public string LocalAppDataRoot { get; }
    public QuarantineService Quarantine { get; }

    /// <summary>Returns the exact current-user package data folder, or null when
    /// the family or root is not safe to combine into a path.</summary>
    public static string? PackageDataRootFor(string? family, string localAppDataRoot)
    {
        if (!StorePackageService.IsSafePackageFamily(family) ||
            string.IsNullOrWhiteSpace(localAppDataRoot) ||
            !Path.IsPathFullyQualified(localAppDataRoot)) return null;
        try
        {
            string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(localAppDataRoot));
            string packages = Path.Combine(root, "Packages");
            string candidate = Path.GetFullPath(Path.Combine(packages, family!));
            string prefix = Path.TrimEndingDirectorySeparator(packages) + Path.DirectorySeparatorChar;
            if (!candidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
            return Path.TrimEndingDirectorySeparator(candidate);
        }
        catch (Exception ex) when (IsItemError(ex))
        {
            return null;
        }
    }

    public Task<StoreLeftoverScan> ScanAsync(InstalledProgram live, bool removalVerified,
        CancellationToken token = default) => Task.Run(() =>
    {
        token.ThrowIfCancellationRequested();
        return Scan(live, removalVerified, token);
    }, token);

    private StoreLeftoverScan Scan(InstalledProgram live, bool removalVerified, CancellationToken token)
    {
        if (!StorePackageService.IsStorePackage(live))
            return NotAssessed(live, "This item is not a Microsoft Store package; no package data assessment was started.");
        if (!removalVerified)
            return NotAssessed(live, "Package removal was not verified; targeted package data assessment was not started.");

        var families = StorePackageService.VerifiedFamilies(live);
        if (families.Count == 0)
            return NotAssessed(live, "No safe verified package family is available for a targeted Store assessment.");

        var programFiles = AssessPackagePayload(live);
        token.ThrowIfCancellationRequested();
        var appData = AssessPackageData(live, families, token);
        token.ThrowIfCancellationRequested();
        var registry = AssessRegistration(live);
        token.ThrowIfCancellationRequested();
        var services = ServicesOutcome();

        return new StoreLeftoverScan(
            families,
            appData.DataRoots,
            appData.Items,
            appData.PartialReasons.Count > 0,
            appData.PartialReasons,
            appData.Examined,
            programFiles.Performed,
            programFiles.Present,
            programFiles.Outcome,
            appData.Outcome,
            registry,
            services);
    }

    /// <summary>Honest placeholder for an assessment that did not run or was
    /// interrupted. No stage is reported Completed or Skipped safely.</summary>
    public static StoreLeftoverScan NotAssessed(InstalledProgram live, string reason)
    {
        string text = string.IsNullOrWhiteSpace(reason)
            ? "Targeted Store package leftover assessment was not performed."
            : reason.Trim();
        var families = StorePackageService.IsStorePackage(live)
            ? StorePackageService.VerifiedFamilies(live)
            : Array.Empty<string>();
        var programFiles = new StoreStageOutcome(
            RemovalStageState.NotCompleted,
            "The exact package payload folder was not checked because targeted assessment did not run.",
            new RemovalStageExplanation(
                new LocalizedStageText(text + " No Program Files payload check was completed.",
                    "لم يُنفذ التقييم الموجّه لبقايا حزمة Microsoft Store؛ لذلك لم يكتمل فحص مجلد الحزمة."),
                new LocalizedStageText("No exact package folder check was completed.",
                    "لم يكتمل أي فحص لمجلد الحزمة المطابق."),
                new LocalizedStageText("WindowsApps payload and shared package dependencies were not inspected or modified.",
                    "لم تُفحص حمولة WindowsApps وتبعيات الحزمة المشتركة ولم تُعدّل.")));
        var appData = new StoreStageOutcome(
            RemovalStageState.NotCompleted,
            "Targeted package data assessment did not run: " + text,
            new RemovalStageExplanation(
                new LocalizedStageText(text,
                    "لم يُنفذ التقييم الموجّه لبيانات الحزمة: " + text),
                new LocalizedStageText("No current-user package data folder was inspected or changed.",
                    "لم يُفحص أو يُعدّل أي مجلد بيانات حزمة للمستخدم الحالي."),
                new LocalizedStageText("Unreadable locations, other Windows user profiles, shared vendor folders and all package data remain unchecked; nothing was deleted or quarantined.",
                    "المواقع غير المقروءة وملفات تعريف مستخدمي Windows الآخرين ومجلدات الجهات المشتركة وكل بيانات الحزمة تبقى غير مفحوصة؛ لم يُحذف أو يُحجر شيء.")));
        var registry = new StoreStageOutcome(
            RemovalStageState.NotCompleted,
            "Package registration cleanup was not assessed because targeted assessment did not run.",
            new RemovalStageExplanation(
                new LocalizedStageText(text,
                    "لم يُقيَّم تنظيف تسجيل الحزمة لأن التقييم الموجّه لم يُنفذ: " + text),
                new LocalizedStageText("No registry key or package registration was changed.",
                    "لم يُعدّل أي مفتاح ريجستري أو تسجيل حزمة."),
                new LocalizedStageText("Exact package registration and application-specific settings keys remain unchecked.",
                    "تسجيل الحزمة المطابق ومفاتيح إعدادات التطبيق تبقى غير مفحوصة.")));
        return new StoreLeftoverScan(
            families,
            Array.Empty<string>(),
            Array.Empty<StoreLeftoverItem>(),
            false,
            Array.Empty<string>(),
            0,
            false,
            false,
            programFiles,
            appData,
            registry,
            ServicesOutcome());
    }

    public Task<StoreLeftoverResult> QuarantineConfirmedAsync(InstalledProgram live, StoreLeftoverScan scan,
        CancellationToken token = default, IProgress<string>? progress = null) => Task.Run(async () =>
    {
        token.ThrowIfCancellationRequested();
        var confirmed = scan.Confirmed;
        int quarantined = 0, failed = 0, skipped = 0;
        long bytes = 0;
        var quarantinedPaths = new List<string>();
        var failedPaths = new List<string>();
        var messages = new List<string>();

        if (confirmed.Count == 0)
        {
            bool partial = scan.Partial;
            var stage = new StoreStageOutcome(
                partial ? RemovalStageState.Partial : RemovalStageState.NotRequired,
                partial
                    ? "No confirmed cache/temp leftover was available to quarantine; the package data assessment was partial, so unchecked locations remain."
                    : "No verified cache/temp leftover was found; quarantine was not required and only preservation applied.",
                new RemovalStageExplanation(
                    new LocalizedStageText(
                        partial
                            ? "The targeted package data assessment was partial, so no complete cache/temp cleanup could be claimed."
                            : "The targeted assessment found no confirmed cache/temp file that required quarantine or deletion.",
                        partial
                            ? "كان التقييم الموجّه لبيانات الحزمة جزئيًا، لذلك لا يمكن الجزم بتنظيف كامل لملفات الذاكرة المؤقتة."
                            : "لم يجد التقييم الموجّه أي ملف ذاكرة مؤقتة مؤكد يحتاج إلى حجر أو حذف؛ لذلك لم يكن الحجر مطلوبًا."),
                    new LocalizedStageText(
                        "The exact package-family data folder was checked where readable; protected, personal, read-only and uncertain items were preserved.",
                        "فُحص مجلد بيانات عائلة الحزمة المطابق حيث كان مقروءًا؛ واحتُفظ بالعناصر المحمية والشخصية والمقروءة فقط وغير المؤكدة."),
                    new LocalizedStageText(
                        "Unreadable locations and other Windows user profiles remain unchecked; no whole package-family folder and no personal or ambiguous data was deleted or quarantined.",
                        "المواقع غير المقروءة وملفات تعريف مستخدمي Windows الآخرين تبقى غير مفحوصة؛ لم يُحذف أو يُحجر مجلد عائلة الحزمة كاملًا ولا أي بيانات شخصية أو غير واضحة."),
                    new LocalizedStageText(
                        "Confirmed cache/temp files: 0; preserved personal: " + scan.ProtectedPreserved +
                        "; preserved uncertain: " + scan.UncertainPreserved + "; partial: " + (partial ? "yes" : "no") + ".",
                        "ملفات الذاكرة المؤقتة المؤكدة: 0؛ المحفوظ الشخصي: " + scan.ProtectedPreserved +
                        "؛ المحفوظ غير المؤكد: " + scan.UncertainPreserved + "؛ جزئي: " + (partial ? "نعم" : "لا") + ".")));
            return new StoreLeftoverResult(scan, 0, 0, 0, Array.Empty<string>(), Array.Empty<string>(),
                Array.Empty<string>(), stage);
        }

        foreach (var item in confirmed)
        {
            token.ThrowIfCancellationRequested();
            progress?.Report(item.Path);
            if (!IsStillVerifiedCacheItem(item, scan, out string rejection))
            {
                failed++;
                failedPaths.Add(item.Path);
                messages.Add("Refused an unverified or changed Store cache candidate (" + rejection + "): " + item.Path);
                continue;
            }
            try
            {
                var attributes = File.GetAttributes(item.Path);
                if ((attributes & FileAttributes.ReparsePoint) != 0 || (attributes & FileAttributes.Directory) != 0)
                {
                    failed++;
                    failedPaths.Add(item.Path);
                    messages.Add("Refused a link or folder candidate during Store cache quarantine: " + item.Path);
                    continue;
                }
                if ((attributes & (FileAttributes.ReadOnly | FileAttributes.System)) != 0)
                {
                    failed++;
                    failedPaths.Add(item.Path);
                    messages.Add("Refused a read-only or system Store cache file; it was preserved: " + item.Path);
                    continue;
                }
            }
            catch (FileNotFoundException)
            {
                skipped++;
                messages.Add("Skipped already absent Store cache file: " + item.Path);
                continue;
            }
            catch (DirectoryNotFoundException)
            {
                skipped++;
                messages.Add("Skipped already absent Store cache file: " + item.Path);
                continue;
            }
            catch (Exception ex) when (IsItemError(ex))
            {
                failed++;
                failedPaths.Add(item.Path);
                messages.Add("Could not inspect Store cache candidate before quarantine: " + item.Path + " (" + RemovalEngine.Reason(ex) + ")");
                continue;
            }

            try
            {
                var moved = await Quarantine.QuarantineFileAsync(item.Path, "Package cache", live.Name,
                    "Verified Microsoft Store package cache/temp leftover; moved to restorable quarantine only",
                    null, token).ConfigureAwait(false);
                if (moved.Success)
                {
                    quarantined++;
                    bytes += Math.Max(0, moved.Bytes);
                    quarantinedPaths.Add(item.Path);
                    messages.Add(moved.Message);
                }
                else
                {
                    failed++;
                    failedPaths.Add(item.Path);
                    messages.Add(moved.Message);
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) when (IsItemError(ex) || ex is System.ComponentModel.Win32Exception)
            {
                failed++;
                failedPaths.Add(item.Path);
                messages.Add("Store cache quarantine failed; the file was preserved: " + item.Path + " (" + RemovalEngine.Reason(ex) + ")");
            }
        }

        RemovalStageState state;
        string message;
        if (failed > 0 && quarantined == 0)
        {
            state = RemovalStageState.Failed;
            message = "Quarantine failed for " + failed + " verified package cache/temp file(s); every file was preserved and no deletion was used.";
        }
        else if (failed > 0 || skipped > 0 || scan.Partial)
        {
            state = RemovalStageState.Partial;
            message = "Quarantined " + quarantined + " verified package cache/temp file(s), skipped " + skipped +
                ", failed " + failed + "; some package leftovers remain because the assessment was partial or a file could not be moved.";
        }
        else
        {
            state = RemovalStageState.Completed;
            message = "Quarantined " + quarantined + " verified package cache/temp file(s) into restorable quarantine; no permanent deletion was used.";
        }

        string technical = string.Join(" | ", messages.Take(12));
        var outcome = new StoreStageOutcome(
            state,
            message,
            new RemovalStageExplanation(
                new LocalizedStageText(
                    failed > 0 || skipped > 0 || scan.Partial
                        ? "Only individually verified cache/temp files that could be moved were quarantined; the remaining scope is not reported as complete."
                        : "The targeted package data assessment found verified cache/temp files and moved each individual file into restorable quarantine.",
                    failed > 0 || skipped > 0 || scan.Partial
                        ? "حُجرت فقط ملفات الذاكرة المؤقتة الفردية المتحقق منها والتي أمكن نقلها؛ ولا يُعتبر النطاق المتبقي مكتملًا."
                        : "وجد التقييم الموجّه ملفات ذاكرة مؤقتة متحققًا منها، ونُقل كل ملف على حدة إلى حجر قابل للاستعادة."),
                new LocalizedStageText(
                    "Only regular files under TempState, LocalCache, AC\\Temp or AC\\INetCache inside the exact package-family folder were eligible; protected, personal, read-only and uncertain data was never selected. No whole package-family folder was quarantined or deleted.",
                    "لم تكن مؤهلة إلا الملفات العادية داخل TempState أو LocalCache أو AC\\Temp أو AC\\INetCache ضمن مجلد عائلة الحزمة المطابق؛ ولم تُحدد أي بيانات محمية أو شخصية أو للقراءة فقط أو غير مؤكدة. ولم يُحجر أو يُحذف مجلد عائلة الحزمة كاملًا."),
                new LocalizedStageText(
                    "Read-only, system, locked, personal, uncertain, unreadable and partial-scan leftovers remain untouched; other Windows user profiles and shared folders were not touched. Quarantined files are restorable from Polar Quarantine.",
                    "تبقى البقايا المقروءة فقط أو النظامية أو المقفلة أو الشخصية أو غير المؤكدة أو غير المقروءة أو ضمن فحص جزئي دون تغيير؛ ولم تُمس ملفات تعريف مستخدمي Windows الآخرين والمجلدات المشتركة. الملفات المحجورة قابلة للاستعادة من حجر Polar."),
                new LocalizedStageText(
                    string.IsNullOrWhiteSpace(technical) ? "No file needed to be moved." : technical,
                    string.IsNullOrWhiteSpace(technical) ? "لم يكن هناك ملف يحتاج إلى نقل." : technical)),
            Examined: confirmed.Count,
            Found: confirmed.Count,
            Processed: quarantined,
            Errors: failed,
            Warnings: skipped + scan.ProtectedPreserved + scan.UncertainPreserved);

        return new StoreLeftoverResult(scan, quarantined, failed, bytes, quarantinedPaths, failedPaths, messages, outcome);
    }, token);

    private (bool Performed, bool Present, StoreStageOutcome Outcome) AssessPackagePayload(InstalledProgram live)
    {
        var roots = StorePackageService.PackageRoots(live);
        var states = new List<(string Path, string State)>();
        bool anyPresent = false, anyUnknown = false;
        foreach (string root in roots)
        {
            var probe = InspectPath(root);
            if (probe.Exists)
            {
                anyPresent = true;
                states.Add((root, "present"));
            }
            else if (probe.Error == null)
            {
                states.Add((root, "absent"));
            }
            else
            {
                anyUnknown = true;
                states.Add((root, "unreadable: " + probe.Error));
            }
        }
        string technicalList = states.Count == 0
            ? "No validated package root was available."
            : string.Join(" | ", states.Select(entry => entry.Path + " [" + entry.State + "]"));
        string technicalArabic = states.Count == 0
            ? "لم يتوفر جذر حزمة متحقق منه."
            : string.Join(" | ", states.Select(entry => entry.Path + " [" + entry.State + "]"));

        if (roots.Length == 0)
        {
            return (true, false, new StoreStageOutcome(
                RemovalStageState.NotCompleted,
                "No validated exact package folder was available for a payload check; WindowsApps was not modified.",
                new RemovalStageExplanation(
                    new LocalizedStageText("The exact package root could not be validated, so no program-file conclusion was drawn.",
                        "تعذر التحقق من جذر الحزمة المطابق؛ لذلك لم يُستنتج أي حكم حول ملفات البرنامج."),
                    new LocalizedStageText("Only the package identity was validated; no package folder existence check was possible.",
                        "جُرّب التحقق من هوية الحزمة فقط؛ ولم يكن فحص وجود مجلد الحزمة ممكنًا."),
                    new LocalizedStageText("WindowsApps was not scanned, modified or deleted directly; shared package dependencies and other profiles were not checked.",
                        "لم يُفحص WindowsApps أو يُعدّل أو يُحذف مباشرة؛ ولم تُفحص تبعيات الحزمة المشتركة وملفات تعريف المستخدمين الآخرين."),
                    new LocalizedStageText(technicalList, technicalArabic)),
                0, 0, 0, 0, 0));
        }
        if (anyPresent)
        {
            return (true, true, new StoreStageOutcome(
                RemovalStageState.NotCompleted,
                "The exact package folder still exists after package unregistration; WindowsApps payloads are managed by Windows and were not modified directly.",
                new RemovalStageExplanation(
                    new LocalizedStageText("At least one exact package folder still exists after unregistration, so the Program Files payload stage is not complete.",
                        "ما زال مجلد حزمة مطابق واحد على الأقل موجودًا بعد إلغاء التسجيل؛ لذلك مرحلة حمولة Program Files غير مكتملة."),
                    new LocalizedStageText("Exact package folder existence was checked read-only and a package root is still present.",
                        "فُحص وجود مجلد الحزمة المطابق للقراءة فقط، وتبيّن أن أحد جذور الحزمة ما زال موجودًا."),
                    new LocalizedStageText("WindowsApps was never scanned recursively, modified or deleted directly; shared package dependencies and other profiles were not checked.",
                        "لم يُفحص WindowsApps تكراريًا ولا عُدّل ولا حُذف مباشرة؛ ولم تُفحص تبعيات الحزمة المشتركة وملفات تعريف المستخدمين الآخرين."),
                    new LocalizedStageText(technicalList, technicalArabic)),
                1, 1, 0, 0, 0));
        }
        if (anyUnknown)
        {
            return (true, false, new StoreStageOutcome(
                RemovalStageState.NotCompleted,
                "The exact package folder could not be verified absent; WindowsApps was not modified directly.",
                new RemovalStageExplanation(
                    new LocalizedStageText("The exact package folder could not be read reliably, so absence was not assumed.",
                        "تعذرت قراءة مجلد الحزمة المطابق بثقة؛ لذلك لم يُفترض أنه غير موجود."),
                    new LocalizedStageText("A package root existence probe was attempted read-only but did not return a complete result.",
                        "جُرّب فحص وجود جذر الحزمة للقراءة فقط لكنه لم يُرجع نتيجة كاملة."),
                    new LocalizedStageText("Whether the exact folder remains is unverified; WindowsApps was not scanned recursively, modified or deleted directly. Shared package dependencies and other profiles were not checked.",
                        "بقاء المجلد المطابق غير متحقق منه؛ ولم يُفحص WindowsApps تكراريًا أو يُعدّل أو يُحذف مباشرة. ولم تُفحص تبعيات الحزمة المشتركة وملفات تعريف المستخدمين الآخرين."),
                    new LocalizedStageText(technicalList, technicalArabic)),
                1, 0, 0, 0, 1));
        }
        return (true, false, new StoreStageOutcome(
            RemovalStageState.NotRequired,
            "Windows package management owns the package payload and every exact package folder is absent; no direct Program Files scan or deletion was required.",
            new RemovalStageExplanation(
                new LocalizedStageText("The exact package folders are absent and WindowsApps is owned by Windows package management, so no direct program-file scan is required.",
                    "مجلدات الحزمة المطابقة غير موجودة وWindowsApps مملوك لإدارة حزم Windows؛ لذلك لا يلزم فحص مباشر لملفات البرنامج."),
                new LocalizedStageText("Exact package folder existence was checked read-only and every validated package root was absent.",
                    "فُحص وجود مجلدات الحزمة المطابقة للقراءة فقط، وتبيّن أن كل جذور الحزمة المتحقق منها غير موجودة."),
                new LocalizedStageText("WindowsApps was never scanned recursively, modified or deleted directly; shared package dependencies and other Windows user profiles were not checked.",
                    "لم يُفحص WindowsApps تكراريًا ولا عُدّل ولا حُذف مباشرة؛ ولم تُفحص تبعيات الحزمة المشتركة وملفات تعريف مستخدمي Windows الآخرين."),
                new LocalizedStageText(technicalList, technicalArabic)),
            roots.Length, roots.Length, 0, 0, 0));
    }

    private (List<string> DataRoots, List<StoreLeftoverItem> Items, List<string> PartialReasons, long Examined, StoreStageOutcome Outcome)
        AssessPackageData(InstalledProgram live, IReadOnlyList<string> families, CancellationToken token)
    {
        var dataRoots = new List<string>();
        var items = new List<StoreLeftoverItem>();
        var partialReasons = new List<string>();
        long examined = 0;

        foreach (string family in families)
        {
            token.ThrowIfCancellationRequested();
            string? root = PackageDataRootFor(family, LocalAppDataRoot);
            if (root == null)
            {
                partialReasons.Add("The package family could not be mapped to a safe package data folder.");
                continue;
            }
            if (!dataRoots.Contains(root, StringComparer.OrdinalIgnoreCase)) dataRoots.Add(root);
            var probe = InspectPath(root);
            examined++;
            if (!probe.Exists)
            {
                if (probe.Error != null)
                    partialReasons.Add("Could not inspect package data folder " + root + ": " + probe.Error);
                continue;
            }
            if ((probe.Attributes & FileAttributes.Directory) == 0 || (probe.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                items.Add(new StoreLeftoverItem(root, Path.GetFileName(root), "Uncertain package data",
                    "Package data path is a reparse point or not a directory; it was not traversed or changed.",
                    0, StoreLeftoverClassification.NeedsReview));
                continue;
            }

            string[] entries;
            try { entries = Directory.EnumerateFileSystemEntries(root).ToArray(); }
            catch (Exception ex) when (IsItemError(ex))
            {
                partialReasons.Add("Could not read package data folder " + root + ": " + RemovalEngine.Reason(ex));
                continue;
            }

            foreach (string entry in entries)
            {
                token.ThrowIfCancellationRequested();
                examined++;
                try
                {
                    var attributes = File.GetAttributes(entry);
                    if ((attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        items.Add(new StoreLeftoverItem(entry, Path.GetRelativePath(root, entry), "Package data",
                            "Reparse point skipped; its target was not inspected or changed.", 0,
                            StoreLeftoverClassification.NeedsReview));
                        continue;
                    }
                    bool isDirectory = (attributes & FileAttributes.Directory) != 0;
                    if (!isDirectory)
                    {
                        long size = TryLength(entry);
                        items.Add(new StoreLeftoverItem(entry, Path.GetRelativePath(root, entry), "Uncertain package data",
                            "Loose file directly inside package data is ambiguous; it was preserved and not auto-quarantined.",
                            size, StoreLeftoverClassification.NeedsReview));
                        continue;
                    }

                    string name = Path.GetFileName(entry);
                    if (ReservedDataFolders.Contains(name, StringComparer.OrdinalIgnoreCase))
                    {
                        items.Add(new StoreLeftoverItem(entry, name, "Protected package data",
                            name + " may contain saves, documents, account data or settings; it was preserved without traversal.",
                            0, StoreLeftoverClassification.Protected));
                        continue;
                    }
                    if (TopLevelCacheFolders.Contains(name, StringComparer.OrdinalIgnoreCase))
                    {
                        TraverseCacheDirectory(root, entry, items, partialReasons, ref examined, token);
                        continue;
                    }
                    if (name.Equals("AC", StringComparison.OrdinalIgnoreCase))
                    {
                        AssessAcFolder(root, entry, items, partialReasons, ref examined, token);
                        continue;
                    }
                    items.Add(new StoreLeftoverItem(entry, name, "Uncertain package data",
                        "Not a recognized package cache/temp location; it was preserved and not auto-quarantined.",
                        0, StoreLeftoverClassification.NeedsReview));
                }
                catch (Exception ex) when (IsItemError(ex))
                {
                    partialReasons.Add("Could not inspect package data entry " + entry + ": " + RemovalEngine.Reason(ex));
                }
            }
        }

        bool partial = partialReasons.Count > 0;
        int confirmed = items.Count(item => item.Classification == StoreLeftoverClassification.ConfirmedCache);
        int preserved = items.Count(item => item.Classification == StoreLeftoverClassification.Protected);
        int uncertain = items.Count(item => item.Classification == StoreLeftoverClassification.NeedsReview);
        string reasonSummary = partial
            ? "Targeted package data assessment was partial: " + string.Join(" | ", partialReasons.Take(3))
            : "Targeted package data assessment finished for the exact package-family folder; confirmed cache/temp files: " +
              confirmed + ", preserved personal items: " + preserved + ", preserved uncertain items: " + uncertain + ".";
        string rootList = string.Join(" | ", dataRoots);
        string technical = "Families: " + string.Join(", ", families) + " | Data roots: " + rootList +
            " | examined " + examined + ", confirmed " + confirmed + ", protected " + preserved + ", uncertain " + uncertain +
            (partial ? " | partial: " + string.Join(" | ", partialReasons.Take(6)) : "");
        var outcome = new StoreStageOutcome(
            partial ? RemovalStageState.Partial : RemovalStageState.Completed,
            reasonSummary,
            new RemovalStageExplanation(
                new LocalizedStageText(
                    partial
                        ? "Part of the exact package-family data could not be read, so only accessible confirmed cache/temp files can be considered."
                        : "The targeted check inspects only the current user's exact package-family data folder for safely quarantinable cache/temp files.",
                    partial
                        ? "تعذرت قراءة جزء من بيانات عائلة الحزمة المطابقة؛ لذلك لا يمكن اعتبار إلا ملفات الذاكرة المؤقتة المؤكدة والمتاحة."
                        : "الفحص الموجّه يعاين فقط مجلد بيانات عائلة الحزمة المطابق للمستخدم الحالي بحثًا عن ملفات ذاكرة مؤقتة يمكن حجرها بأمان."),
                new LocalizedStageText(
                    "Exact package-family roots checked: " + rootList +
                    ". LocalState, RoamingState, Settings, personal-looking, read-only and unknown package data were preserved. Confirmed cache/temp files: " + confirmed + ".",
                    "جذور عائلة الحزمة المطابقة المفحوصة: " + rootList +
                    ". احتُفظ بـ LocalState وRoamingState وSettings والبيانات الشخصية والملفات المقروءة فقط وغير المعروفة. ملفات الذاكرة المؤقتة المؤكدة: " + confirmed + "."),
                new LocalizedStageText(
                    "Other Windows user profiles, shared vendor folders, files outside Packages\\<family>, and unreadable locations were not inspected or changed. Unreadable locations remain unchecked; protected and uncertain data is never deleted automatically.",
                    "لم تُفحص أو تُعدّل ملفات تعريف مستخدمي Windows الآخرين ومجلدات الجهات المشتركة والملفات خارج Packages\\<family> والمواقع غير المقروءة. المواقع غير المقروءة تبقى غير مفحوصة؛ ولا تُحذف البيانات المحمية أو غير المؤكدة تلقائيًا."),
                new LocalizedStageText(technical, technical)),
            Examined: examined,
            Found: items.Count,
            Processed: 0,
            Errors: 0,
            Warnings: preserved + uncertain);
        return (dataRoots, items, partialReasons, examined, outcome);
    }

    private void AssessAcFolder(string dataRoot, string acFolder, List<StoreLeftoverItem> items,
        List<string> partialReasons, ref long examined, CancellationToken token)
    {
        string[] entries;
        try { entries = Directory.EnumerateFileSystemEntries(acFolder).ToArray(); }
        catch (Exception ex) when (IsItemError(ex))
        {
            partialReasons.Add("Could not read AC package data folder " + acFolder + ": " + RemovalEngine.Reason(ex));
            return;
        }
        foreach (string entry in entries)
        {
            token.ThrowIfCancellationRequested();
            examined++;
            try
            {
                var attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                {
                    items.Add(new StoreLeftoverItem(entry, Path.GetRelativePath(dataRoot, entry), "Package data",
                        "Reparse point skipped; its target was not inspected or changed.", 0,
                        StoreLeftoverClassification.NeedsReview));
                    continue;
                }
                bool isDirectory = (attributes & FileAttributes.Directory) != 0;
                string name = Path.GetFileName(entry);
                if (isDirectory && AcCacheFolders.Contains(name, StringComparer.OrdinalIgnoreCase))
                {
                    TraverseCacheDirectory(dataRoot, entry, items, partialReasons, ref examined, token);
                    continue;
                }
                items.Add(new StoreLeftoverItem(entry, Path.GetRelativePath(dataRoot, entry), "Uncertain package data",
                    isDirectory && name.Equals("INetCookies", StringComparison.OrdinalIgnoreCase)
                        ? "WebView cookie state can contain account or personal data; it was preserved and not auto-quarantined."
                        : "Not a recognized cache/temp AC location; it was preserved and not auto-quarantined.",
                    isDirectory ? 0 : TryLength(entry), StoreLeftoverClassification.NeedsReview));
            }
            catch (Exception ex) when (IsItemError(ex))
            {
                partialReasons.Add("Could not inspect AC package data entry " + entry + ": " + RemovalEngine.Reason(ex));
            }
        }
    }

    private void TraverseCacheDirectory(string dataRoot, string cacheRoot, List<StoreLeftoverItem> items,
        List<string> partialReasons, ref long examined, CancellationToken token)
    {
        var pending = new Stack<string>();
        pending.Push(cacheRoot);
        while (pending.TryPop(out string? directory))
        {
            token.ThrowIfCancellationRequested();
            string[] entries;
            try { entries = Directory.EnumerateFileSystemEntries(directory).ToArray(); }
            catch (Exception ex) when (IsItemError(ex))
            {
                partialReasons.Add("Could not read package cache folder " + directory + ": " + RemovalEngine.Reason(ex));
                continue;
            }
            foreach (string entry in entries)
            {
                token.ThrowIfCancellationRequested();
                examined++;
                try
                {
                    var attributes = File.GetAttributes(entry);
                    if ((attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        items.Add(new StoreLeftoverItem(entry, Path.GetRelativePath(dataRoot, entry), "Package data",
                            "Reparse point skipped; its target was not inspected or changed.", 0,
                            StoreLeftoverClassification.NeedsReview));
                        continue;
                    }
                    bool isDirectory = (attributes & FileAttributes.Directory) != 0;
                    if (IsPersonalCachePath(entry, cacheRoot))
                    {
                        items.Add(new StoreLeftoverItem(entry, Path.GetRelativePath(dataRoot, entry), "Personal data",
                            isDirectory
                                ? "Personal/settings-looking folder inside package cache was preserved without traversal."
                                : "Personal/settings-looking file inside package cache was preserved.",
                            isDirectory ? 0 : TryLength(entry), StoreLeftoverClassification.Protected));
                        continue;
                    }
                    if (isDirectory)
                    {
                        pending.Push(entry);
                        continue;
                    }
                    if ((attributes & (FileAttributes.ReadOnly | FileAttributes.System)) != 0)
                    {
                        items.Add(new StoreLeftoverItem(entry, Path.GetRelativePath(dataRoot, entry), "Package data",
                            "Read-only or system cache file was preserved rather than quarantined.",
                            TryLength(entry), StoreLeftoverClassification.NeedsReview));
                        continue;
                    }
                    items.Add(new StoreLeftoverItem(entry, Path.GetRelativePath(dataRoot, entry), "Package cache/temp",
                        "Regular cache/temp file inside the exact package-family cache directory; verified path and no personal marker; restorable quarantine only.",
                        TryLength(entry), StoreLeftoverClassification.ConfirmedCache));
                }
                catch (Exception ex) when (IsItemError(ex))
                {
                    partialReasons.Add("Could not inspect package cache entry " + entry + ": " + RemovalEngine.Reason(ex));
                }
            }
        }
    }

    private static bool IsPersonalCachePath(string path, string cacheRoot)
    {
        if (RemovalDataPolicy.Preserve(path, cacheRoot)) return true;
        string stem = Path.GetFileNameWithoutExtension(path);
        if (string.IsNullOrWhiteSpace(stem)) return false;
        foreach (string tokenPart in stem.Split(new[] { '-', '_', '.', ' ' }, StringSplitOptions.RemoveEmptyEntries))
            if (PersonalStemTokens.Contains(tokenPart)) return true;
        return false;
    }

    private static StoreStageOutcome AssessRegistration(InstalledProgram live)
    {
        var members = live.StorePackages.Count > 0
            ? live.StorePackages
            : new[] { new StorePackageMember(live.PackageFullName, live.Location) };
        var checkedNames = new List<string>();
        bool anyPresent = false, anyUnsafe = false;
        foreach (var member in members)
        {
            if (!StorePackageService.IsSafePackageFullName(member.FullName))
            {
                anyUnsafe = true;
                continue;
            }
            if (!checkedNames.Contains(member.FullName, StringComparer.OrdinalIgnoreCase))
            {
                checkedNames.Add(member.FullName);
                if (StorePackageService.IsPackageRegistered(member.FullName)) anyPresent = true;
            }
        }
        string technical = checkedNames.Count == 0
            ? "No safe package full name was available for an exact registration check."
            : "Exact package repository key(s) checked read-only: " +
              string.Join(" | ", checkedNames.Select(name => StorePackageService.RepositoryPath + "\\" + name));
        if (anyUnsafe || checkedNames.Count == 0 || anyPresent)
        {
            return new StoreStageOutcome(
                RemovalStageState.NotCompleted,
                "One or more exact package registrations are still present, unsafe, or could not be verified absent; no registry key was changed.",
                new RemovalStageExplanation(
                    new LocalizedStageText("The exact package registration could not be verified absent, so no Registry cleanup conclusion was drawn.",
                        "تعذر التحقق من غياب تسجيل الحزمة المطابق؛ لذلك لم يُستنتج أي حكم حول تنظيف الريجستري."),
                    new LocalizedStageText("The exact package repository registration key(s) were checked read-only with unknown results treated as present.",
                        "فُحصت مفاتيح تسجيل مستودع الحزمة المطابقة للقراءة فقط مع اعتبار النتائج غير المعروفة كأنها موجودة."),
                    new LocalizedStageText("No registry key was modified or deleted; application-specific settings keys, shared associations, package-virtualized state and other user hives were not scanned.",
                        "لم يُعدّل أو يُحذف أي مفتاح ريجستري؛ ولم تُفحص مفاتيح إعدادات التطبيق والارتباطات المشتركة وحالة الحزمة الافتراضية وخلايا المستخدمين الآخرين."),
                    new LocalizedStageText(technical, technical)),
                checkedNames.Count, anyPresent ? 1 : 0, 0, anyPresent ? 1 : 0, anyUnsafe ? 1 : 0);
        }
        return new StoreStageOutcome(
            RemovalStageState.NotRequired,
            "No broad registry cleanup was performed; the exact package registration was verified absent. Application-specific settings keys outside the package repository were not searched or changed.",
            new RemovalStageExplanation(
                new LocalizedStageText("Store packages are unregistered through Windows package management; broad Registry cleanup is intentionally not performed.",
                    "تُلغى حزم Microsoft Store عبر إدارة حزم Windows؛ ولذلك لا يُنفذ تنظيف واسع للريجستري عمدًا."),
                new LocalizedStageText("The exact package repository registration key(s) were checked read-only and confirmed absent: " + string.Join(", ", checkedNames) + ".",
                    "فُحصت مفاتيح تسجيل مستودع الحزمة المطابقة للقراءة فقط وتأكد غيابها: " + string.Join(", ", checkedNames) + "."),
                new LocalizedStageText("Application-specific HKCU/HKLM settings keys, shared file associations, package-virtualized registry state and other user hives were not scanned or changed. Unchecked settings keys must not be assumed gone.",
                    "لم تُفحص أو تُعدّل مفاتيح إعدادات HKCU/HKLM الخاصة بالتطبيق وارتباطات الملفات المشتركة وحالة الريجستري الافتراضية للحزمة وخلايا المستخدمين الآخرين. لا يُفترض أن مفاتيح الإعدادات غير المفحوصة قد اختفت."),
                new LocalizedStageText(technical + " | No broad Software key enumeration, no registry deletion.", technical + " | لا تعداد واسع لمفاتيح Software ولا حذف للريجستري.")),
            Examined: checkedNames.Count,
            Found: 0,
            Processed: checkedNames.Count);
    }

    public static StoreStageOutcome ServicesOutcome() => new(
        RemovalStageState.Unsupported,
        "Service and scheduled-task leftover scanning is not supported in this build.",
        new RemovalStageExplanation(
            new LocalizedStageText("This build has no supported scanner for services or scheduled tasks associated with a Store package.",
                "لا يحتوي هذا الإصدار على فاحص مدعوم للخدمات أو المهام المجدولة المرتبطة بحزمة Store."),
            new LocalizedStageText("No service or scheduled-task check was performed for this package.",
                "لم يُنفذ أي فحص للخدمات أو المهام المجدولة لهذه الحزمة."),
            new LocalizedStageText("Services, scheduled tasks or background tasks that may remain are unchecked and were not modified or removed.",
                "الخدمات أو المهام المجدولة أو مهام الخلفية التي قد تبقى غير مفحوصة ولم تُعدّل أو تُزل."),
            new LocalizedStageText("No service/task cleanup capability is implemented in this build.",
                "لا توجد إمكانية تنظيف للخدمات أو المهام في هذا الإصدار.")));

    private bool IsStillVerifiedCacheItem(StoreLeftoverItem item, StoreLeftoverScan scan, out string rejection)
    {
        rejection = "";
        if (item.Classification != StoreLeftoverClassification.ConfirmedCache)
        {
            rejection = "classification changed";
            return false;
        }
        string full;
        try { full = Path.GetFullPath(item.Path); }
        catch (Exception ex) when (IsItemError(ex)) { rejection = "invalid path"; return false; }
        foreach (string dataRoot in scan.DataRoots)
        {
            string prefix = Path.TrimEndingDirectorySeparator(dataRoot) + Path.DirectorySeparatorChar;
            if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            string relative = full[prefix.Length..];
            string[] segments = relative.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
                StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length < 2) { rejection = "not inside a cache folder"; return false; }
            string cacheRoot;
            if (segments[0].Equals("TempState", StringComparison.OrdinalIgnoreCase) ||
                segments[0].Equals("LocalCache", StringComparison.OrdinalIgnoreCase))
            {
                cacheRoot = Path.Combine(dataRoot, segments[0]);
            }
            else if (segments.Length >= 3 &&
                     segments[0].Equals("AC", StringComparison.OrdinalIgnoreCase) &&
                     (segments[1].Equals("Temp", StringComparison.OrdinalIgnoreCase) ||
                      segments[1].Equals("INetCache", StringComparison.OrdinalIgnoreCase)))
            {
                cacheRoot = Path.Combine(dataRoot, segments[0], segments[1]);
            }
            else
            {
                rejection = "not a confirmed cache/temp location";
                return false;
            }
            if (IsPersonalCachePath(full, cacheRoot))
            {
                rejection = "personal-looking file";
                return false;
            }
            return true;
        }
        rejection = "outside exact package-family data roots";
        return false;
    }

    private static (bool Exists, FileAttributes Attributes, string? Error) InspectPath(string path)
    {
        try
        {
            return (true, File.GetAttributes(path), null);
        }
        catch (FileNotFoundException) { return (false, default, null); }
        catch (DirectoryNotFoundException) { return (false, default, null); }
        catch (Exception ex) when (IsItemError(ex))
        {
            return (false, default, RemovalEngine.Reason(ex));
        }
    }

    private static long TryLength(string path)
    {
        try { return new FileInfo(path).Length; }
        catch (Exception ex) when (IsItemError(ex)) { return 0; }
    }

    private static bool IsItemError(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or SecurityException or ArgumentException or
            NotSupportedException or PathTooLongException;
}
