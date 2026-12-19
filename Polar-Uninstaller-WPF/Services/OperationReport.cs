using System.Text.RegularExpressions;

namespace PolarUninstallerWpf.Services;

/// <summary>Lifecycle status of one program inside the Deep Uninstall process window.</summary>
public enum OperationProgramStatus { Queued, Running, Completed, CompletedWithNotes, Failed, Cancelled, Skipped }

/// <summary>Status of one visible stage or internal check.</summary>
public enum OperationCheckStatus { Pending, Running, Done, NotRequired, Unsupported, Partial, Failed }

/// <summary>Overall status of the operation window.</summary>
public enum OperationOverallStatus { Running, Completed, CompletedWithNotes, Failed, Cancelled }

public sealed record OperationChip(string Text, OperationTone Tone, string Icon, bool Live = false);

public sealed record OperationNote(string Text, OperationTone Tone);

public sealed record StageNumbers(long Examined, long Found, long Processed, long Errors, long Warnings)
{
    public static StageNumbers Empty { get; } = new(0, 0, 0, 0, 0);
    public bool HasAny => Examined != 0 || Found != 0 || Processed != 0 || Errors != 0 || Warnings != 0;
}

public sealed record OperationEvidence(
    string Reason,
    string Verified,
    string NotExamined,
    string Details,
    IReadOnlyList<string> CodeLines,
    string RawLog)
{
    public static OperationEvidence Empty { get; } = new("", "", "", "", Array.Empty<string>(), "");
    public bool HasReason => Reason.Length > 0;
    public bool HasVerified => Verified.Length > 0;
    public bool HasNotExamined => NotExamined.Length > 0;
    public bool HasDetails => Details.Length > 0 || CodeLines.Count > 0;
    public bool HasRawLog => RawLog.Length > 0;
}

public sealed record OperationCheckView(
    RemovalStage Stage,
    string Id,
    string Title,
    OperationCheckStatus Status,
    string StatusLabel,
    string Summary,
    OperationEvidence Evidence,
    StageNumbers Numbers,
    bool Expandable)
{
    public OperationTone Tone => OperationStatusInfo.Tone(Status);
}

public sealed record OperationStageView(
    RemovalSummaryStage Stage,
    string Id,
    string Title,
    string ShortTitle,
    OperationCheckStatus Status,
    string StatusLabel,
    string Outcome,
    string Purpose,
    IReadOnlyList<OperationNote> Notes,
    IReadOnlyList<OperationCheckView> Checks,
    StageNumbers Numbers,
    string? CodeLabel,
    string? CodeValue,
    bool NeedsAttention)
{
    public OperationTone Tone => OperationStatusInfo.Tone(Status);
    public bool IsPending => Status == OperationCheckStatus.Pending;
    public bool IsRunning => Status == OperationCheckStatus.Running;
    public bool Expandable => Status != OperationCheckStatus.Pending;
}

public sealed record OperationLedger(
    bool Removed,
    OperationTone RemovedTone,
    string RemovedLabel,
    string RemovedHeading,
    string RemovedBody,
    string RemovedStat1Label,
    string RemovedStat1Value,
    string RemovedStat2Label,
    string RemovedStat2Value,
    string PreservedLabel,
    string PreservedHeading,
    string PreservedBody,
    string QuarantinedLabel,
    int Quarantined,
    string ProtectedLabel,
    int ProtectedSkipped,
    string UncertainLabel,
    int UncertainPreserved,
    bool ShowNotCheckedCard,
    string NotCheckedLabel,
    string NotCheckedHeading,
    string NotCheckedBody,
    IReadOnlyList<string> NotCheckedItems,
    string NotCheckedStatLabel,
    string NotCheckedStatValue,
    bool ShowCoverage,
    string CoverageLabel,
    string CoverageHeading,
    string CoverageBody,
    IReadOnlyList<string> CoverageItems,
    IReadOnlyList<RemovalStage> CoverageTargets,
    int NotExecutedCount);

public sealed record OperationProgramView(
    int Index,
    string Name,
    InstalledProgram? Info,
    string PublisherText,
    string MetaText,
    string? PackageId,
    OperationProgramStatus Status,
    string StatusLabel,
    string Headline,
    string Summary,
    OperationTone Tone,
    IReadOnlyList<OperationChip> Chips,
    string? CurrentStep,
    IReadOnlyList<OperationStageView> Stages,
    int DoneStages,
    int TotalStages,
    string StageBarTitle,
    string StageBarNote,
    OperationLedger Ledger,
    string OutcomeShort,
    string VerificationText,
    bool IsRunning,
    bool IsFinished);

public sealed record PermanentLimitation(
    string StageMessage,
    string TitleEnglish,
    string TitleArabic,
    string DetailEnglish,
    string DetailArabic);

/// <summary>Live state accumulated for one program while the engine reports real snapshots.</summary>
public sealed class OperationProgramState
{
    public string Name { get; }
    public InstalledProgram? Info { get; set; }
    public Dictionary<RemovalStage, RemovalStageSnapshot> Snapshots { get; } = new();
    public Dictionary<RemovalStage, int> Sequence { get; } = new();
    public BatchItemOutcome? Outcome { get; set; }
    public string? Detail { get; set; }
    public RemovalFinalSummary? Result { get; set; }
    public bool Started { get; set; }

    public OperationProgramState(string name, InstalledProgram? info = null)
    {
        Name = name;
        Info = info;
    }
}

public static class OperationStatusInfo
{
    public static OperationTone Tone(OperationCheckStatus status) => status switch
    {
        OperationCheckStatus.Done => OperationTone.Success,
        OperationCheckStatus.Running => OperationTone.Info,
        OperationCheckStatus.Unsupported => OperationTone.Neutral,
        OperationCheckStatus.Partial => OperationTone.Warning,
        OperationCheckStatus.Failed => OperationTone.Danger,
        _ => OperationTone.Neutral
    };

    public static OperationTone ProgramTone(OperationProgramStatus status) => status switch
    {
        OperationProgramStatus.Completed => OperationTone.Success,
        OperationProgramStatus.CompletedWithNotes => OperationTone.Warning,
        OperationProgramStatus.Failed => OperationTone.Danger,
        OperationProgramStatus.Cancelled => OperationTone.Warning,
        OperationProgramStatus.Running => OperationTone.Info,
        _ => OperationTone.Neutral
    };

    public static OperationCheckStatus FromStageState(RemovalStageState state) => state switch
    {
        RemovalStageState.Running => OperationCheckStatus.Running,
        RemovalStageState.Completed => OperationCheckStatus.Done,
        RemovalStageState.NotRequired or RemovalStageState.Skipped or RemovalStageState.SkippedSafely => OperationCheckStatus.NotRequired,
        RemovalStageState.Unsupported => OperationCheckStatus.Unsupported,
        RemovalStageState.Incomplete or RemovalStageState.Partial or RemovalStageState.NotCompleted => OperationCheckStatus.Partial,
        RemovalStageState.Failed => OperationCheckStatus.Failed,
        _ => OperationCheckStatus.Pending
    };

    public static string CheckStatusLabel(OperationCheckStatus status, bool arabic) => status switch
    {
        OperationCheckStatus.Done => arabic ? "اكتمل" : "Done",
        OperationCheckStatus.Running => arabic ? "جارٍ" : "In progress",
        OperationCheckStatus.NotRequired => arabic ? "غير مطلوب" : "Not required",
        OperationCheckStatus.Unsupported => arabic ? "غير مدعوم" : "Not supported",
        OperationCheckStatus.Partial => arabic ? "غير مكتمل" : "Incomplete",
        OperationCheckStatus.Failed => arabic ? "فشل" : "Failed",
        _ => arabic ? "بانتظار الدور" : "Waiting"
    };

    public static string StageStatusLabel(OperationCheckStatus status, bool arabic) => status switch
    {
        OperationCheckStatus.Done => arabic ? "اكتملت" : "Completed",
        OperationCheckStatus.Running => arabic ? "قيد التنفيذ" : "In progress",
        OperationCheckStatus.NotRequired => arabic ? "غير مطلوبة" : "Not required",
        OperationCheckStatus.Unsupported => arabic ? "غير مدعومة" : "Not supported",
        OperationCheckStatus.Partial => arabic ? "اكتملت جزئيًا" : "Partially completed",
        OperationCheckStatus.Failed => arabic ? "فشلت" : "Failed",
        _ => arabic ? "بانتظار الدور" : "Waiting"
    };

    public static string ProgramStatusLabel(OperationProgramStatus status, bool arabic) => status switch
    {
        OperationProgramStatus.Running => arabic ? "قيد التنفيذ" : "In progress",
        OperationProgramStatus.Completed => arabic ? "اكتملت العملية" : "Operation completed",
        OperationProgramStatus.CompletedWithNotes => arabic ? "اكتملت مع ملاحظات" : "Completed with notes",
        OperationProgramStatus.Failed => arabic ? "فشلت العملية" : "Operation failed",
        OperationProgramStatus.Cancelled => arabic ? "أُوقفت العملية" : "Operation stopped",
        OperationProgramStatus.Skipped => arabic ? "تم تخطي البرنامج" : "Program skipped",
        _ => arabic ? "بانتظار البدء" : "Waiting to start"
    };

    public static string ProgramOutcomeShort(OperationProgramStatus status, bool arabic) => status switch
    {
        OperationProgramStatus.Running => arabic ? "جارٍ" : "In progress",
        OperationProgramStatus.Completed => arabic ? "تمت الإزالة" : "Removed",
        OperationProgramStatus.CompletedWithNotes => arabic ? "مع ملاحظات" : "With notes",
        OperationProgramStatus.Failed => arabic ? "فشل" : "Failed",
        OperationProgramStatus.Cancelled => arabic ? "أُوقف" : "Stopped",
        OperationProgramStatus.Skipped => arabic ? "تم التخطي" : "Skipped",
        _ => arabic ? "بالانتظار" : "Waiting"
    };

    /// <summary>Geometry key consumed by the window for status icons.</summary>
    public static string IconKey(OperationCheckStatus status) => status switch
    {
        OperationCheckStatus.Done => "check",
        OperationCheckStatus.Running => "spinner",
        OperationCheckStatus.Failed => "x",
        OperationCheckStatus.Unsupported => "minus",
        OperationCheckStatus.Partial => "alert",
        OperationCheckStatus.NotRequired => "minus",
        _ => "pending"
    };
}

/// <summary>
/// Builds every piece of text and structure shown in the Deep Uninstall
/// process window from real engine snapshots and final summaries. Nothing in
/// this class invents progress, check results or verification.
/// </summary>
public static class OperationViewBuilder
{
    /// <summary>
    /// Permanent build limitations. They are listed once as quiet coverage
    /// notes (with a jump link to the matching check) instead of warnings or
    /// a "not checked" card whenever they are the only unchecked scope.
    /// </summary>
    public static readonly IReadOnlyList<PermanentLimitation> PERMANENT_LIMITATIONS = new[]
    {
        new PermanentLimitation(
            "Service and scheduled-task leftover scanning is not supported in this build.",
            "Services & scheduled tasks",
            "الخدمات والمهام المجدولة",
            "this build has no scanner for them",
            "هذا الإصدار لا يملك فاحصًا لها")
    };

    private static readonly Regex CancelWords = new(
        @"(?i)\bcancel(?:led|ed|ing|lation)?\b|أُلغ|ألغيت|ألغى|إلغاء العملية|إلغاء الدفعة|أُوقف|أوقفت|إيقاف العملية|توقفت العملية",
        RegexOptions.Compiled);

    private static string L(bool arabic, string english, string arabicText) => arabic ? arabicText : english;

    public static string Isolated(string value, bool arabic) => arabic ? BidiText.IsolateLatin(value) : value;

    private static string Number(long value) => DisplayFormat.Isolate(DisplayFormat.Number(value));
    // A ratio is one directional run: isolating each digit separately lets the
    // slash resolve right-to-left and flips "1/4" into "4/1" in Arabic.
    private static string Ratio(long numerator, long denominator, bool arabic)
    {
        string value = DisplayFormat.Number(numerator) + "/" + DisplayFormat.Number(denominator);
        return arabic ? DisplayFormat.Isolate(value) : value;
    }
    private static string Num(long value, bool arabic) => arabic ? Number(value) : DisplayFormat.Number(value);

    public static bool LooksCancelled(string? text) => !string.IsNullOrWhiteSpace(text) && CancelWords.IsMatch(text);

    public static bool IsPermanentLimitation(RemovalStageSnapshot snapshot) =>
        snapshot.Stage == RemovalStage.ServicesAndTasks && snapshot.State == RemovalStageState.Unsupported;

    public static bool IsPermanentLimitationMessage(string? message)
    {
        if (string.IsNullOrWhiteSpace(message)) return false;
        foreach (var limitation in PERMANENT_LIMITATIONS)
            if (message.Contains(limitation.StageMessage, StringComparison.OrdinalIgnoreCase))
                return true;
        return message.Contains("services and scheduled tasks are not supported", StringComparison.OrdinalIgnoreCase);
    }

    public static string PermanentNotice(PermanentLimitation limitation, bool arabic) => arabic
        ? $"لم يُفحص: {limitation.TitleArabic} - {limitation.DetailArabic}"
        : $"Not checked: {limitation.TitleEnglish} - {limitation.DetailEnglish}";

    public static string VerificationFor(RemovalFinalSummary? result, bool arabic)
    {
        if (result == null) return "";
        string? localized = arabic ? result.VerificationArabic : result.VerificationEnglish;
        if (!string.IsNullOrWhiteSpace(localized)) return localized!;
        return result.Verification ?? "";
    }

    public static OperationProgramView Build(OperationProgramState state, int index, bool arabic)
    {
        var stages = RemovalSummaryStages.All.Select(stage => BuildStage(state, stage, arabic)).ToList();
        var outcome = state.Outcome;
        var result = state.Result;
        bool started = state.Started || outcome != null;
        var incomplete = AnalyzeIncomplete(state, stages, result, arabic);

        OperationProgramStatus status;
        if (outcome == null)
            status = started ? OperationProgramStatus.Running : OperationProgramStatus.Queued;
        else if (outcome == BatchItemOutcome.Failed)
            status = OperationProgramStatus.Failed;
        else if (LooksCancelled(state.Detail) || LooksCancelled(VerificationFor(result, false)) ||
                 LooksCancelled(VerificationFor(result, true)) || SnapshotsLookCancelled(state))
            status = OperationProgramStatus.Cancelled;
        else if (outcome == BatchItemOutcome.Skipped)
            status = OperationProgramStatus.Skipped;
        else if (outcome == BatchItemOutcome.Manual)
            status = OperationProgramStatus.CompletedWithNotes;
        else
            status = result != null && (result.Warnings > 0 || result.Errors > 0 || !result.RemovalVerified ||
                                        incomplete.NonPermanentCount > 0)
                ? OperationProgramStatus.CompletedWithNotes
                : OperationProgramStatus.Completed;

        bool running = status == OperationProgramStatus.Running;
        bool finished = outcome != null;
        string headline = status switch
        {
            OperationProgramStatus.Running => L(arabic,
                "Removing the program and verifying the result",
                "جارٍ إزالة البرنامج والتحقق من النتيجة"),
            OperationProgramStatus.Completed => L(arabic,
                "Removed successfully",
                "تمت الإزالة بنجاح"),
            OperationProgramStatus.CompletedWithNotes => L(arabic,
                "The program was removed, with notes to review",
                "تمت إزالة البرنامج مع ملاحظات تستحق المراجعة"),
            OperationProgramStatus.Failed => L(arabic,
                "The program removal did not complete",
                "لم تكتمل إزالة البرنامج"),
            OperationProgramStatus.Cancelled => L(arabic,
                "The operation was stopped before completion",
                "أُوقفت العملية قبل اكتمالها"),
            OperationProgramStatus.Skipped => L(arabic,
                "Removal was not performed for this program",
                "لم تُنفَّذ إزالة لهذا البرنامج"),
            _ => L(arabic,
                "The program will be checked and removed shortly",
                "سيبدأ فحص البرنامج وإزالته قريبًا")
        };

        string summary = status switch
        {
            OperationProgramStatus.Running => L(arabic,
                "Here is what the tool is doing step by step, and what has actually been verified so far.",
                "نعرض هنا ما يفعله البرنامج خطوة بخطوة، وما تم التحقق منه فعليًا حتى الآن."),
            OperationProgramStatus.Completed => L(arabic,
                "The program was removed and verified gone. Checks that do not apply to this removal route or are not supported in this build are listed under Coverage for reference and do not change the result.",
                "تمت إزالة البرنامج والتحقق من زواله. الفحوص التي لا تنطبق على طريقة الإزالة هذه أو غير المدعومة في هذا الإصدار مدرجة في قسم التغطية للاطلاع ولا تغيّر النتيجة."),
            OperationProgramStatus.CompletedWithNotes => L(arabic,
                "The program was removed, but warnings were recorded or a required check did not finish. The details below show what was verified and what still needs attention.",
                "أُزيل البرنامج، لكن سُجلت تحذيرات أو لم يكتمل فحص مطلوب. التفاصيل أدناه توضح ما تم التحقق منه وما ما زال يحتاج إلى مراجعة."),
            OperationProgramStatus.Failed => L(arabic,
                "The operation stopped before removal could be verified. Review the open stage below for the reason and what was verified before stopping, then try again.",
                "توقفت العملية قبل التحقق من الإزالة. راجع المرحلة المفتوحة أدناه لمعرفة السبب وما تم التحقق منه قبل التوقف، ثم أعد المحاولة."),
            OperationProgramStatus.Cancelled => L(arabic,
                "The operation was stopped at your request. What ran before the stop is shown in the stages below, and anything not run is not shown as completed.",
                "أُوقفت العملية بناءً على طلبك. ما نُفِّذ قبل الإيقاف موضح في المراحل أدناه، وما لم يُنفَّذ لا يظهر كمكتمل."),
            OperationProgramStatus.Skipped => L(arabic,
                "The tool skipped this item under the selection policy; no files were deleted and nothing was changed.",
                "تخطّى البرنامج هذا العنصر وفق سياسة الاختيار؛ لم تُحذف ملفات ولم يُغيَّر شيء."),
            _ => L(arabic,
                "The engine has not reported any step yet.",
                "لم يرسل المحرك أي خطوة بعد.")
        };

        // Active step while running.
        string? currentStep = null;
        if (running)
        {
            var runningCheck = stages.SelectMany(stage => stage.Checks)
                .FirstOrDefault(check => check.Status == OperationCheckStatus.Running);
            if (runningCheck != null) currentStep = runningCheck.Title;
            else
            {
                var runningStage = stages.FirstOrDefault(stage => stage.IsRunning);
                if (runningStage != null) currentStep = runningStage.Title;
            }
        }

        // Chips: truthful caveats only.
        var chips = new List<OperationChip>();
        if (running)
            chips.Add(new OperationChip(
                L(arabic, "Now: " + (currentStep ?? "waiting for the first engine event"),
                    "الآن: " + (currentStep ?? "بانتظار أول حدث من المحرك")),
                OperationTone.Info, "live", Live: true));
        // Only genuinely incomplete required checks appear in the summary.
        // Not-required and unsupported checks are quiet coverage notes that
        // never turn a verified removal into a warning or a failure.
        int notExecutedChip = incomplete.NonPermanentCount;
        if (result != null)
        {
            int errors = Math.Max(0, result.Errors);
            int warnings = Math.Max(0, result.Warnings);
            string errorCount = Num(errors, arabic);
            string warningCount = Num(warnings, arabic);
            chips.Add(errors == 0
                ? new OperationChip(L(arabic, "No errors", "بلا أخطاء"), OperationTone.Success, "check")
                : new OperationChip(L(arabic,
                    errors == 1 ? "1 error" : $"{errorCount} errors",
                    $"{errorCount} أخطاء"), OperationTone.Danger, "x"));
            chips.Add(warnings == 0
                ? new OperationChip(L(arabic, "No warnings", "بلا تحذيرات"), OperationTone.Success, "check")
                : new OperationChip(L(arabic,
                    warnings == 1 ? "1 warning" : $"{warningCount} warnings",
                    $"{warningCount} تحذيرات"), OperationTone.Warning, "alert"));
        }
        if (notExecutedChip > 0)
        {
            string notExecutedText = Num(notExecutedChip, arabic);
            chips.Add(new OperationChip(
                L(arabic,
                    notExecutedChip == 1 ? "1 required check did not finish" : $"{notExecutedText} required checks did not finish",
                    notExecutedChip == 1 ? "فحص مطلوب واحد لم يكتمل" : $"{notExecutedText} فحوص مطلوبة لم تكتمل"),
                OperationTone.Warning, "alert"));
        }

        int rawDoneStages = stages.Count(stage => stage.Status == OperationCheckStatus.Done);
        int rawTotalStages = stages.Count;
        var (doneStages, totalStages) = ClampStageCounter(rawDoneStages, rawTotalStages);
        string stageBarTitle = arabic
            ? $"{Number(doneStages)} من {Number(totalStages)} مراحل اكتملت"
            : $"{doneStages} of {totalStages} stages completed";
        string stageBarNote = BuildStageBarNote(stages, arabic);

        var ledger = BuildLedger(state, stages, incomplete, status, result, doneStages, totalStages, arabic);

        string detail = state.Detail ?? "";
        string publisher = state.Info?.Publisher ?? "";
        string meta = BuildMeta(state.Info, arabic);
        string? packageId = null;
        if (state.Info != null && StorePackageService.IsStorePackage(state.Info))
        {
            string family = StorePackageService.FamilyOf(state.Info);
            packageId = !string.IsNullOrWhiteSpace(family) ? family : state.Info.Identifier;
        }

        return new OperationProgramView(
            index, state.Name, state.Info, publisher, meta, packageId,
            status, OperationStatusInfo.ProgramStatusLabel(status, arabic),
            headline, summary, OperationStatusInfo.ProgramTone(status),
            chips, currentStep, stages, doneStages, totalStages,
            stageBarTitle, stageBarNote, ledger,
            OperationStatusInfo.ProgramOutcomeShort(status, arabic),
            VerificationFor(result, arabic), running, finished);
    }

    private static bool SnapshotsLookCancelled(OperationProgramState state)
    {
        foreach (var snapshot in state.Snapshots.Values)
        {
            if (LooksCancelled(snapshot.Message) && snapshot.Stage == RemovalStage.Completed) return true;
        }
        return false;
    }

    private static string BuildStageBarNote(IReadOnlyList<OperationStageView> stages, bool arabic)
    {
        var parts = new List<string>();
        void AddStatus(OperationCheckStatus status, string arabicOne, string arabicMany, string englishOne, string englishMany)
        {
            int count = stages.Count(stage => stage.Status == status);
            if (count <= 0) return;
            parts.Add(arabic
                ? $"{Number(count)} {(count == 1 ? arabicOne : arabicMany)}"
                : $"{count} {(count == 1 ? englishOne : englishMany)}");
        }
        AddStatus(OperationCheckStatus.Partial, "مرحلة جزئية", "مراحل جزئية", "stage partial", "stages partial");
        AddStatus(OperationCheckStatus.Failed, "مرحلة فاشلة", "مراحل فاشلة", "stage failed", "stages failed");
        AddStatus(OperationCheckStatus.Unsupported, "مرحلة غير مدعومة", "مراحل غير مدعومة", "stage not supported", "stages not supported");
        AddStatus(OperationCheckStatus.NotRequired, "مرحلة غير مطلوبة", "مراحل غير مطلوبة", "stage not required", "stages not required");
        AddStatus(OperationCheckStatus.Running, "مرحلة قيد التنفيذ", "مراحل قيد التنفيذ", "stage in progress", "stages in progress");
        AddStatus(OperationCheckStatus.Pending, "مرحلة بانتظار الدور", "مراحل بانتظار الدور", "stage waiting", "stages waiting");
        return string.Join(" · ", parts);
    }

    private static string BuildMeta(InstalledProgram? info, bool arabic)
    {
        if (info == null) return "";
        var parts = new List<string>();
        if (info.SizeKb is > 0)
            parts.Add(DisplayFormat.BinarySize(info.SizeKb.Value * 1024, arabic, compact: true));
        string type = InstallType(info, arabic);
        if (type.Length > 0) parts.Add(Isolated(type, arabic));
        return string.Join(" · ", parts);
    }

    public static string InstallType(InstalledProgram info, bool arabic)
    {
        if (StorePackageService.IsStorePackage(info))
            return L(arabic, "Microsoft Store package", "حزمة Microsoft Store");
        string source = info.Source ?? "";
        if (source.Contains("Steam", StringComparison.OrdinalIgnoreCase))
            return L(arabic, "Steam game", "لعبة Steam");
        if (source.Contains("Epic", StringComparison.OrdinalIgnoreCase))
            return L(arabic, "Epic Games game", "لعبة Epic Games");
        if (source.Contains("EA", StringComparison.OrdinalIgnoreCase))
            return L(arabic, "EA game", "لعبة EA");
        return L(arabic, "Desktop program", "برنامج سطح مكتب");
    }

    private sealed record IncompleteAnalysis(
        List<string> NonPermanentItems,
        List<string> CoverageItems,
        List<RemovalStage> CoverageTargets,
        int NonPermanentCount);

    private static IncompleteAnalysis AnalyzeIncomplete(OperationProgramState state,
        IReadOnlyList<OperationStageView> stages, RemovalFinalSummary? result, bool arabic)
    {
        var items = new List<string>();
        var coverage = new List<string>();
        var targets = new List<RemovalStage>();
        int nonPermanent = 0;

        void AddCoverage(string line, RemovalStage stage)
        {
            if (!string.IsNullOrWhiteSpace(line) && !coverage.Exists(item => string.Equals(item, line, StringComparison.Ordinal)))
                coverage.Add(line);
            if (!targets.Contains(stage)) targets.Add(stage);
        }
        void AddPermanentCoverage(RemovalStage stage)
        {
            var limitation = PERMANENT_LIMITATIONS[0];
            AddCoverage(arabic
                ? $"{limitation.TitleArabic}: {limitation.DetailArabic}"
                : $"{limitation.TitleEnglish}: {limitation.DetailEnglish}", stage);
        }

        var allChecks = stages.SelectMany(stage => stage.Checks).ToList();
        foreach (var check in allChecks)
        {
            if (check.Stage == RemovalStage.Completed) continue;
            if (check.Status is OperationCheckStatus.Unsupported or OperationCheckStatus.NotRequired)
            {
                // Checks that do not apply to this route or are not supported by
                // this build are coverage information, not warnings or failures.
                string detail, title = check.Title;
                if (check.Status == OperationCheckStatus.Unsupported && check.Stage == RemovalStage.ServicesAndTasks)
                {
                    var limitation = PERMANENT_LIMITATIONS[0];
                    title = L(arabic, limitation.TitleEnglish, limitation.TitleArabic);
                    detail = L(arabic, limitation.DetailEnglish, limitation.DetailArabic);
                }
                else
                    detail = string.IsNullOrWhiteSpace(check.Summary)
                        ? (check.Status == OperationCheckStatus.Unsupported
                            ? L(arabic, "not supported in this build", "غير مدعوم في هذا الإصدار")
                            : L(arabic, "not required for this removal route", "غير مطلوب لطريقة الإزالة هذه"))
                        : check.Summary;
                AddCoverage($"{title}: {detail}", check.Stage);
                continue;
            }
            if (check.Status is OperationCheckStatus.Partial or OperationCheckStatus.Failed)
            {
                nonPermanent++;
                string line = check.Summary.Length > 0 ? $"{check.Title}: {check.Summary}" : check.Title;
                if (!items.Exists(item => string.Equals(item, line, StringComparison.Ordinal))) items.Add(line);
            }
        }

        if (result != null)
        {
            state.Snapshots.TryGetValue(RemovalStage.Completed, out var completedSnapshot);
            foreach (string raw in result.IncompleteScans)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                string text = raw.Trim();
                if (IsPermanentLimitationMessage(text))
                {
                    AddPermanentCoverage(RemovalStage.ServicesAndTasks);
                    continue;
                }
                if (completedSnapshot != null && string.Equals(completedSnapshot.Message, text, StringComparison.Ordinal))
                    continue;
                if (LooksCancelled(text)) continue;
                bool accounted = allChecks.Any(check => check.Stage != RemovalStage.Completed &&
                    state.Snapshots.TryGetValue(check.Stage, out var snapshot) &&
                    string.Equals(snapshot.Message, text, StringComparison.Ordinal));
                if (accounted) continue;
                var source = state.Snapshots.Values.FirstOrDefault(snapshot =>
                    string.Equals(snapshot.Message, text, StringComparison.Ordinal));
                if (source != null && source.State is RemovalStageState.NotRequired or RemovalStageState.Skipped
                        or RemovalStageState.SkippedSafely or RemovalStageState.Unsupported)
                {
                    string why = ExplanationText(source.Explanation?.Why, arabic);
                    if (string.IsNullOrWhiteSpace(why) || (arabic && !ContainsArabic(why)))
                        why = source.State == RemovalStageState.Unsupported
                            ? L(arabic, "not supported in this build", "غير مدعوم في هذا الإصدار")
                            : L(arabic, "not required for this removal route", "غير مطلوب لطريقة الإزالة هذه");
                    AddCoverage($"{RemovalStageText.Title(source.Stage, arabic)}: {why}", source.Stage);
                    continue;
                }
                nonPermanent++;
                if (!items.Exists(item => string.Equals(item, text, StringComparison.Ordinal))) items.Add(text);
            }
        }

        return new IncompleteAnalysis(items, coverage, targets, nonPermanent);
    }

    private static OperationLedger BuildLedger(OperationProgramState state, IReadOnlyList<OperationStageView> stages,
        IncompleteAnalysis incomplete, OperationProgramStatus status, RemovalFinalSummary? result,
        int doneStages, int totalStages, bool arabic)
    {
        bool removed = result is { RemovalVerified: true } && status == OperationProgramStatus.Completed;
        if (status == OperationProgramStatus.CompletedWithNotes && result is { RemovalVerified: true } && state.Outcome == BatchItemOutcome.Succeeded)
            removed = true;
        var removedTone = removed ? OperationTone.Success : status switch
        {
            OperationProgramStatus.Failed => OperationTone.Danger,
            OperationProgramStatus.Running => OperationTone.Info,
            OperationProgramStatus.Queued => OperationTone.Neutral,
            _ => OperationTone.Warning
        };
        string removedLabel = removed ? L(arabic, "Removed", "أُزيل") : L(arabic, "Removal", "الإزالة");
        string removedHeading = removed
            ? L(arabic, "Removed from this device", "أُزيل البرنامج من الجهاز")
            : status switch
            {
                OperationProgramStatus.Failed => L(arabic, "Removal could not be verified", "لم يكتمل التحقق من الإزالة"),
                OperationProgramStatus.Cancelled => L(arabic, "Stopped before verification completed", "توقفت العملية قبل اكتمال التحقق"),
                OperationProgramStatus.Skipped => L(arabic, "No removal ran for this program", "لم تُنفَّذ إزالة لهذا البرنامج"),
                OperationProgramStatus.Running or OperationProgramStatus.Queued => L(arabic, "Verification is not complete yet", "لم يكتمل التحقق بعد"),
                _ => L(arabic, "Removal finished with notes", "اكتملت الإزالة مع ملاحظات")
            };
        string removedBody = removed
            ? L(arabic,
                "The program was removed, and its registration and files were verified gone within the scope that was checked.",
                "أُزيل البرنامج وتحقق الفحص من عدم بقاء تسجيله وملفاته ضمن النطاق الذي فُحص.")
            : status switch
            {
                OperationProgramStatus.Failed => L(arabic,
                    "Review the stages below to see where the operation stopped and what was verified before that.",
                    "راجع المراحل أدناه لمعرفة أين توقفت العملية وما تم التحقق منه قبل ذلك."),
                OperationProgramStatus.Cancelled => L(arabic,
                    "What was removed before the stop is shown in the stages below; anything not run is not counted as completed.",
                    "ما أُزيل قبل التوقف موضح في المراحل أدناه؛ وما لم يُنفَّذ لا يُحتسب كمكتمل."),
                OperationProgramStatus.Skipped => L(arabic,
                    "The selection policy skipped this item; nothing was deleted or changed.",
                    "تخطّت سياسة الاختيار هذا العنصر؛ لم يُحذف أو يُغيَّر شيء."),
                OperationProgramStatus.Running or OperationProgramStatus.Queued => L(arabic,
                    "The result will appear here when the engine reports the real outcome.",
                    "ستظهر النتيجة هنا عندما يرسل المحرك النتيجة الفعلية."),
                _ => L(arabic,
                    "The program was removed; review the notes below before treating everything as finished.",
                    "أُزيل البرنامج؛ راجع الملاحظات أدناه قبل اعتبار كل شيء منتهيًا.")
            };

        int totalChecks = stages.Sum(stage => stage.Checks.Count);
        int doneChecks = stages.Sum(stage => stage.Checks.Count(check => check.Status == OperationCheckStatus.Done));
        int quarantined = Math.Max(0, result?.QuarantinedItems ?? 0);
        int protectedSkipped = Math.Max(0, result?.ProtectedSkipped ?? 0);
        int uncertain = Math.Max(0, result?.NeedsReviewPreserved ?? 0);
        bool showNotCheckedCard = incomplete.NonPermanentCount > 0;
        var notCheckedItems = showNotCheckedCard
            ? incomplete.NonPermanentItems.ToList()
            : new List<string>();
        int totalNotExecuted = incomplete.NonPermanentCount;
        bool showCoverage = incomplete.CoverageItems.Count > 0;

        return new OperationLedger(
            removed, removedTone, removedLabel, removedHeading, removedBody,
            L(arabic, "Completed stages", "المراحل المكتملة"), Ratio(doneStages, totalStages, arabic),
            L(arabic, "Sub-checks completed", "فحوص فرعية مكتملة"), Ratio(doneChecks, totalChecks, arabic),
            L(arabic, "Preserved", "حُفظ"),
            L(arabic, "Your personal data was kept", "بياناتك الشخصية محفوظة"),
            L(arabic,
                "Personal data, settings and unconfirmed items were not deleted automatically; anything restorable was kept in Quarantine.",
                "بقيت بياناتك الشخصية وإعداداتك والملفات غير المؤكدة دون حذف تلقائي، وحُفظ ما أمكن استعادته في الحجر."),
            L(arabic, "In quarantine", "في الحجر"), quarantined,
            L(arabic, "Protected & kept", "محمية ولم تُمسّ"), protectedSkipped,
            L(arabic, "Uncertain, preserved", "غير مؤكدة ومحفوظة"), uncertain,
            showNotCheckedCard,
            L(arabic, "Not checked", "لم يُفحص"),
            L(arabic, "Some required checks did not finish", "فحوص مطلوبة لم تكتمل"),
            L(arabic,
                "These required checks did not complete, so we do not assume they passed:",
                "هذه الفحوص المطلوبة لم تكتمل، لذلك لا نفترض أنها نجحت:"),
            notCheckedItems,
            L(arabic, "Incomplete checks", "فحوص غير مكتملة"), Num(totalNotExecuted, arabic),
            showCoverage,
            L(arabic, "Coverage", "التغطية"),
            L(arabic, "Not applicable to this removal", "لا تنطبق على هذه الإزالة"),
            L(arabic,
                "These checks do not apply to this removal route or are not supported in this build. They do not change the result.",
                "هذه الفحوص لا تنطبق على طريقة الإزالة هذه أو غير مدعومة في هذا الإصدار، ولا تغيّر النتيجة."),
            incomplete.CoverageItems, incomplete.CoverageTargets,
            totalNotExecuted);
    }

    private static OperationStageView BuildStage(OperationProgramState state, RemovalSummaryStage stage, bool arabic)
    {
        var internals = RemovalSummaryStages.InternalStages(stage);
        var aggregate = RemovalSummaryStages.AggregateState(stage, state.Snapshots);
        var status = OperationStatusInfo.FromStageState(aggregate);
        var checks = internals.Select(checkStage => BuildCheck(state, stage, checkStage, arabic)).ToList();

        // The services & scheduled-tasks check is a permanent build limitation
        // and stays visible as "Not supported" in its own row and in the quiet
        // Coverage section. When it is the ONLY reason the cleanup aggregate
        // is Partial, the stage itself is presented as completed so a healthy
        // run reads 4/4 with an honest note instead of looking half-finished.
        if (status == OperationCheckStatus.Partial &&
            checks.Any(check => check.Status == OperationCheckStatus.Done) &&
            checks.All(check => check.Status is OperationCheckStatus.Done or OperationCheckStatus.NotRequired ||
                (check.Status == OperationCheckStatus.Unsupported && check.Stage == RemovalStage.ServicesAndTasks)))
        {
            status = OperationCheckStatus.Done;
        }

        var reported = internals
            .Where(state.Snapshots.ContainsKey)
            .Select(checkStage => state.Snapshots[checkStage])
            .OrderBy(snapshot => state.Sequence.TryGetValue(snapshot.Stage, out var sequence) ? sequence : 0)
            .ToList();
        var numbers = reported.Count == 0
            ? StageNumbers.Empty
            : new StageNumbers(reported.Sum(s => s.Examined), reported.Sum(s => s.Found), reported.Sum(s => s.Processed),
                reported.Sum(s => s.Errors), reported.Sum(s => s.Warnings));

        var notes = new List<OperationNote>();
        foreach (var snapshot in reported)
        {
            if (IsPermanentLimitation(snapshot))
            {
                var limitation = PERMANENT_LIMITATIONS[0];
                notes.Add(new OperationNote(arabic
                    ? $"{limitation.TitleArabic}: {limitation.DetailArabic}."
                    : $"{limitation.TitleEnglish}: {limitation.DetailEnglish}.", OperationTone.Neutral));
            }
            else if (snapshot.State == RemovalStageState.Unsupported)
            {
                string why = ExplanationText(snapshot.Explanation?.Why, arabic);
                if (string.IsNullOrWhiteSpace(why)) why = L(arabic, "not supported in this build.", "غير مدعوم في هذا الإصدار.");
                notes.Add(new OperationNote($"{RemovalStageText.Title(snapshot.Stage, arabic)}: {why}", OperationTone.Neutral));
            }
            else if (snapshot.State is RemovalStageState.NotRequired or RemovalStageState.Skipped or RemovalStageState.SkippedSafely)
            {
                string why = ExplanationText(snapshot.Explanation?.Why, arabic);
                if (string.IsNullOrWhiteSpace(why) && !arabic) why = snapshot.Message;
                if (string.IsNullOrWhiteSpace(why) || (arabic && !ContainsArabic(why)))
                    why = snapshot.State == RemovalStageState.NotRequired
                        ? L(arabic, "not required for this removal route.", "غير مطلوبة لطريقة الإزالة هذه.")
                        : L(arabic, "safely skipped.", "تم تخطيها بأمان.");
                notes.Add(new OperationNote($"{RemovalStageText.Title(snapshot.Stage, arabic)}: {why}", OperationTone.Neutral));
            }
        }

        string title = RemovalSummaryStages.Title(stage, arabic);
        string shortTitle = stage switch
        {
            RemovalSummaryStage.AnalyzeProgram => L(arabic, "Analyze", "تحليل"),
            RemovalSummaryStage.RemoveProgram => L(arabic, "Remove", "إزالة"),
            RemovalSummaryStage.ScanAndCleanLeftovers => L(arabic, "Clean up", "تنظيف"),
            _ => L(arabic, "Verify", "تحقق")
        };
        string outcome = StageOutcome(state, stage, status, checks, arabic);
        string purpose = RemovalSummaryStages.Description(stage, arabic);

        string? codeLabel = null, codeValue = null;
        if (stage == RemovalSummaryStage.AnalyzeProgram && state.Info != null && StorePackageService.IsStorePackage(state.Info))
        {
            string family = StorePackageService.FamilyOf(state.Info);
            codeValue = !string.IsNullOrWhiteSpace(family) ? family : state.Info.Identifier;
            codeLabel = L(arabic, "Package ID:", "معرّف الحزمة:");
        }

        return new OperationStageView(
            stage, "stage-" + stage, title, shortTitle, status,
            OperationStatusInfo.StageStatusLabel(status, arabic), outcome, purpose,
            notes, checks, numbers, codeLabel, codeValue,
            status is OperationCheckStatus.Partial or OperationCheckStatus.Failed);
    }

    private static string StageOutcome(OperationProgramState state, RemovalSummaryStage stage,
        OperationCheckStatus status, IReadOnlyList<OperationCheckView> checks, bool arabic)
    {
        switch (status)
        {
            case OperationCheckStatus.Pending:
                return L(arabic, "Waiting for its turn", "بانتظار الدور");
            case OperationCheckStatus.Running:
            {
                var internals = RemovalSummaryStages.InternalStages(stage);
                var active = internals
                    .Where(stageSnapshotsContains(state, RemovalStageState.Running))
                    .OrderByDescending(checkStage => state.Sequence.TryGetValue(checkStage, out var sequence) ? sequence : 0)
                    .FirstOrDefault();
                string step = RemovalStageText.Title(active, arabic);
                return L(arabic, "Current step: " + step, "الخطوة الحالية: " + step);
            }
            case OperationCheckStatus.NotRequired:
                return L(arabic, "Not required for this removal route.", "غير مطلوبة لطريقة الإزالة هذه.");
            case OperationCheckStatus.Unsupported:
                return L(arabic, "Not supported in this build.", "غير مدعوم في هذا الإصدار.");
            case OperationCheckStatus.Done:
                return L(arabic, "All required steps in this stage completed.", "اكتملت جميع الخطوات المطلوبة في هذه المرحلة.");
            default:
            {
                var problem = checks.FirstOrDefault(check => check.Status is OperationCheckStatus.Failed
                    or OperationCheckStatus.Partial or OperationCheckStatus.Unsupported);
                if (problem != null)
                {
                    string summary = problem.Summary;
                    if (arabic && !ContainsArabic(summary))
                        summary = problem.Status == OperationCheckStatus.Unsupported
                            ? "غير مدعوم في هذا الإصدار."
                            : "لم تكتمل كما هو متوقع.";
                    return $"{problem.Title}: {summary}";
                }
                return status == OperationCheckStatus.Failed
                    ? L(arabic, "This stage failed — review its details.", "فشلت هذه المرحلة — راجع تفاصيلها.")
                    : L(arabic, "This stage only partially completed — review its details.", "اكتملت هذه المرحلة جزئيًا فقط — راجع تفاصيلها.");
            }
        }
    }

    private static Func<RemovalStage, bool> stageSnapshotsContains(OperationProgramState state, RemovalStageState wanted) =>
        stage => state.Snapshots.TryGetValue(stage, out var snapshot) && snapshot.State == wanted;

    private static OperationCheckView BuildCheck(OperationProgramState state, RemovalSummaryStage stage,
        RemovalStage internalStage, bool arabic)
    {
        state.Snapshots.TryGetValue(internalStage, out var snapshot);
        var status = snapshot == null ? OperationCheckStatus.Pending : OperationStatusInfo.FromStageState(snapshot.State);
        string title = RemovalStageText.Title(internalStage, arabic);
        string summary = CheckSummary(snapshot, status, arabic);
        var evidence = snapshot == null ? OperationEvidence.Empty : EvidenceBuilder.Build(snapshot, arabic);
        var numbers = snapshot == null
            ? StageNumbers.Empty
            : new StageNumbers(snapshot.Examined, snapshot.Found, snapshot.Processed, snapshot.Errors, snapshot.Warnings);
        return new OperationCheckView(internalStage, "check-" + internalStage, title, status,
            OperationStatusInfo.CheckStatusLabel(status, arabic), summary, evidence, numbers,
            snapshot != null && status != OperationCheckStatus.Pending);
    }

    private static string CheckSummary(RemovalStageSnapshot? snapshot, OperationCheckStatus status, bool arabic)
    {
        if (snapshot == null) return L(arabic, "Waiting for its turn.", "بانتظار الدور.");
        if (snapshot.Explanation != null)
        {
            string why = ExplanationText(snapshot.Explanation.Why, arabic);
            if (!string.IsNullOrWhiteSpace(why)) return FirstLine(why);
        }
        string message = snapshot.Message ?? "";
        if (message.Length > 0 && (!arabic || ContainsArabic(message))) return FirstLine(message);
        return status switch
        {
            OperationCheckStatus.Done => L(arabic, "This step completed.", "اكتملت هذه الخطوة."),
            OperationCheckStatus.Running => L(arabic, "In progress…", "جارٍ التنفيذ…"),
            OperationCheckStatus.Failed => L(arabic, "This step failed.", "فشلت هذه الخطوة."),
            OperationCheckStatus.Partial => L(arabic, "This step did not fully complete.", "لم تكتمل هذه الخطوة كليًا."),
            OperationCheckStatus.Unsupported => L(arabic, "Not supported in this build.", "غير مدعوم في هذا الإصدار."),
            OperationCheckStatus.NotRequired => L(arabic, "Not required for this route.", "غير مطلوب لهذا المسار."),
            _ => ""
        };
    }

    private static string FirstLine(string text)
    {
        foreach (string line in text.Replace("\r", "").Split('\n'))
        {
            string trimmed = line.Trim();
            if (trimmed.Length > 0) return trimmed;
        }
        return "";
    }

    private static string ExplanationText(LocalizedStageText? text, bool arabic)
    {
        if (text == null) return "";
        string value = text.For(arabic);
        if (arabic && !ContainsArabic(value) && ContainsArabic(text.Arabic)) value = text.Arabic;
        return value?.Trim() ?? "";
    }

    /// <summary>Completed stages can never exceed the distinct stage total.
    /// Both values are clamped from the computed distinct stage list so a
    /// stray duplicate or out-of-range counter (for example 10 completed of a
    /// 5-stage list) can never render as "10/5".</summary>
    public static (int Completed, int Total) ClampStageCounter(int completed, int total)
    {
        int safeTotal = Math.Max(0, total);
        int safeCompleted = Math.Clamp(completed, 0, safeTotal);
        return (safeCompleted, safeTotal);
    }

    public static bool ContainsArabic(string? text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        foreach (char c in text)
            if (c is >= '\u0600' and <= '\u06FF' or >= '\u0750' and <= '\u077F' or >= '\u08A0' and <= '\u08FF' or >= '\uFB50' and <= '\uFDFF' or >= '\uFE70' and <= '\uFEFF')
                return true;
        return false;
    }

    public static string PresentedNameDirectionNote(string? text) => text ?? "";

    /// <summary>Builds a plain-text report (including original engine log lines) for clipboard export.</summary>
    public static string BuildPlainReport(IReadOnlyList<OperationProgramView> views, OperationOverallStatus overall,
        string? batchSummary, bool arabic)
    {
        var lines = new List<string>();
        lines.Add(L(arabic, "Polar Uninstaller — removal report", "Polar Uninstaller — تقرير الإزالة"));
        lines.Add(L(arabic, "Overall status: ", "الحالة الإجمالية: ") + OverallLabel(overall, arabic));
        if (!string.IsNullOrWhiteSpace(batchSummary)) lines.Add(batchSummary!.Trim());
        lines.Add("");
        foreach (var view in views)
        {
            lines.Add("────────────────────────────────────────");
            lines.Add(view.Name);
            lines.Add(L(arabic, "Status: ", "الحالة: ") + view.StatusLabel);
            lines.Add(view.Headline);
            lines.Add(view.Summary);
            if (view.VerificationText.Length > 0)
                lines.Add(L(arabic, "Verification: ", "التحقق: ") + view.VerificationText);
            lines.Add(view.StageBarTitle + (view.StageBarNote.Length > 0 ? " · " + view.StageBarNote : ""));
            foreach (var stage in view.Stages)
            {
                lines.Add("");
                lines.Add($"■ {stage.Title} — {stage.StatusLabel}");
                lines.Add(L(arabic, "Outcome: ", "النتيجة: ") + stage.Outcome);
                lines.Add(L(arabic, "Purpose: ", "الغرض: ") + stage.Purpose);
                foreach (var note in stage.Notes) lines.Add("  • " + note.Text);
                foreach (var check in stage.Checks)
                {
                    lines.Add($"  - {check.Title} — {check.StatusLabel}: {check.Summary}");
                    var ev = check.Evidence;
                    if (ev.HasReason) lines.Add("      " + L(arabic, "Why: ", "السبب: ") + ev.Reason);
                    if (ev.HasVerified) lines.Add("      " + L(arabic, "Verified: ", "المتحقق منه: ") + ev.Verified);
                    if (ev.HasNotExamined) lines.Add("      " + L(arabic, "Not checked: ", "غير المفحوص: ") + ev.NotExamined);
                    if (ev.HasDetails) lines.Add("      " + L(arabic, "Details: ", "تفاصيل: ") + ev.Details);
                    foreach (string code in ev.CodeLines) lines.Add("      " + code);
                    if (ev.HasRawLog) lines.Add("      " + L(arabic, "Original log: ", "السجل الأصلي: ") + ev.RawLog);
                }
            }
            lines.Add("");
            var ledger = view.Ledger;
            lines.Add($"[{ledger.RemovedLabel}] {ledger.RemovedHeading}");
            lines.Add($"[{ledger.PreservedLabel}] {ledger.PreservedHeading}: " +
                $"{ledger.QuarantinedLabel} {ledger.Quarantined} · {ledger.ProtectedLabel} {ledger.ProtectedSkipped} · {ledger.UncertainLabel} {ledger.UncertainPreserved}");
            if (ledger.ShowNotCheckedCard)
                lines.Add($"[{ledger.NotCheckedLabel}] {ledger.NotCheckedHeading}: " + string.Join(" | ", ledger.NotCheckedItems));
            if (ledger.ShowCoverage)
                lines.Add($"[{ledger.CoverageLabel}] {ledger.CoverageHeading}: " + string.Join(" | ", ledger.CoverageItems));
        }
        return string.Join(Environment.NewLine, lines);
    }

    public static string OverallLabel(OperationOverallStatus status, bool arabic) => status switch
    {
        OperationOverallStatus.Completed => L(arabic, "Completed", "اكتملت"),
        OperationOverallStatus.CompletedWithNotes => L(arabic, "Completed with notes", "اكتملت مع ملاحظات"),
        OperationOverallStatus.Failed => L(arabic, "Failed", "فشلت"),
        OperationOverallStatus.Cancelled => L(arabic, "Stopped", "أُوقفت"),
        _ => L(arabic, "In progress", "قيد التنفيذ")
    };

    public static OperationOverallStatus Overall(IReadOnlyList<OperationProgramView> views, bool finished)
    {
        if (!finished || views.Any(view => view.Status == OperationProgramStatus.Running)) return OperationOverallStatus.Running;
        if (views.Count > 0 && views.All(view => view.Status is OperationProgramStatus.Cancelled or OperationProgramStatus.Skipped))
            return OperationOverallStatus.Cancelled;
        if (views.Any(view => view.Status == OperationProgramStatus.Failed)) return OperationOverallStatus.Failed;
        if (views.Any(view => view.Status == OperationProgramStatus.CompletedWithNotes)) return OperationOverallStatus.CompletedWithNotes;
        if (views.All(view => view.Status == OperationProgramStatus.Skipped)) return OperationOverallStatus.Cancelled;
        return OperationOverallStatus.Completed;
    }

    /// <summary>One-line summary displayed above the program selector for multi-program runs.</summary>
    public static string MultiProgramSummary(IReadOnlyList<OperationProgramView> views, bool finished, bool arabic)
    {
        int total = views.Count;
        string head = arabic ? $"{Number(total)} برامج:" : $"{total} programs:";
        var parts = new List<string>();
        void Add(int count, string arabicOne, string arabicMany, string englishOne, string englishMany)
        {
            if (count <= 0) return;
            parts.Add(arabic
                ? $"{Number(count)} {(count == 1 ? arabicOne : arabicMany)}"
                : $"{count} {(count == 1 ? englishOne : englishMany)}");
        }
        if (!finished)
        {
            Add(views.Count(v => v.Status == OperationProgramStatus.Completed), "اكتمل", "اكتملوا", "completed", "completed");
            Add(views.Count(v => v.Status == OperationProgramStatus.Running), "قيد التنفيذ", "قيد التنفيذ", "in progress", "in progress");
            Add(views.Count(v => v.Status == OperationProgramStatus.Queued), "بالانتظار", "بالانتظار", "waiting", "waiting");
            Add(views.Count(v => v.Status == OperationProgramStatus.CompletedWithNotes), "مع ملاحظات", "مع ملاحظات", "with notes", "with notes");
            Add(views.Count(v => v.Status == OperationProgramStatus.Failed), "فشل", "فشلوا", "failed", "failed");
        }
        else
        {
            Add(views.Count(v => v.Status == OperationProgramStatus.Completed), "نجح", "نجحوا", "succeeded", "succeeded");
            Add(views.Count(v => v.Status == OperationProgramStatus.CompletedWithNotes), "يحتاج إلى مراجعة", "تحتاج إلى مراجعة", "needs attention", "need attention");
            Add(views.Count(v => v.Status == OperationProgramStatus.Failed), "فشل", "فشلوا", "failed", "failed");
            Add(views.Count(v => v.Status == OperationProgramStatus.Cancelled), "أُوقف", "أُوقفوا", "stopped", "stopped");
            Add(views.Count(v => v.Status == OperationProgramStatus.Skipped), "تم تخطيه", "تم تخطيهم", "skipped", "skipped");
        }
        return head + " " + string.Join(arabic ? "، " : ", ", parts);
    }
}

/// <summary>Turns one internal engine snapshot into structured evidence for disclosure.</summary>
public static class EvidenceBuilder
{
    private static readonly Regex LabelRegex = new(
        @"(?:^|(?<=\s)|(?<=[·\n]))(السبب|المتحقق\s+منه|غير\s+المفحوص|(?:ال)?تفاصيل|Why|Verified|Not\s+checked|Details)\s*:",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex CodeRegex = new(
        @"(?:[A-Za-z]:\\|\\\\|HKEY_(?:LOCAL_MACHINE|CURRENT_USER|CLASSES_ROOT|USERS|CURRENT_CONFIG)\\|HK(?:LM|CU|CR|U|CC)\\|%[A-Za-z_][A-Za-z0-9_]*%\\)[^\s""'<>|]*[^\s""'<>|.,;:)\]]",
        RegexOptions.Compiled);

    /// <summary>Start of a technical run (drive path, UNC path, registry key or
    /// environment path). A run continues to the next technical start, so
    /// paths that contain spaces ("C:\Program Files\...") stay in one chip.</summary>
    private static readonly Regex CodeStartRegex = new(
        @"(?<![A-Za-z0-9])(?:[A-Za-z]:\\|\\\\|HKEY_(?:LOCAL_MACHINE|CURRENT_USER|CLASSES_ROOT|USERS|CURRENT_CONFIG)\\|HK(?:LM|CU|CR|U|CC)\\|%[A-Za-z_][A-Za-z0-9_]*%\\)",
        RegexOptions.Compiled);

    public static OperationEvidence Build(RemovalStageSnapshot snapshot, bool arabic)
    {
        var fields = new[] { "", "", "", "" }; // reason, verified, not examined, details

        void Assign(int field, string value)
        {
            value = value.Trim();
            if (value.Length == 0) return;
            fields[field] = fields[field].Length == 0 ? value : fields[field] + "\n" + value;
        }

        int FieldFor(string label)
        {
            string clean = Regex.Replace(label, @"\s+", " ").Trim().ToLowerInvariant();
            return clean switch
            {
                "السبب" or "why" => 0,
                "المتحقق منه" or "verified" => 1,
                "غير المفحوص" or "not checked" => 2,
                _ => 3
            };
        }

        void Absorb(string? raw, int defaultField)
        {
            if (string.IsNullOrWhiteSpace(raw)) return;
            string text = raw!.Trim();
            var matches = LabelRegex.Matches(text);
            if (matches.Count == 0)
            {
                Assign(defaultField, text);
                return;
            }
            int first = matches[0].Index;
            string lead = text[..first].Trim().TrimEnd('·', '|').Trim();
            if (lead.Length > 0) Assign(defaultField == 3 ? 3 : defaultField, lead);
            for (int i = 0; i < matches.Count; i++)
            {
                var match = matches[i];
                int start = match.Index + match.Length;
                int end = i + 1 < matches.Count ? matches[i + 1].Index : text.Length;
                string content = text[start..end].Trim();
                content = content.TrimEnd('·', '|', ';').Trim();
                if (content.Length > 0) Assign(FieldFor(match.Groups[1].Value), content);
            }
        }

        var ex = snapshot.Explanation;
        if (ex != null)
        {
            Absorb(ex.Why.For(arabic), 0);
            Absorb(ex.Verified.For(arabic), 1);
            Absorb(ex.Unchecked.For(arabic), 2);
            Absorb(ex.Technical?.For(arabic), 3);
        }

        // Engine messages can themselves carry the labeled report blocks
        // ("Why: ... Verified: ... Details: ..." or their Arabic equivalents).
        // Split those into the matching evidence columns. A plain unlabeled
        // message is shown unchanged under Details instead of being guessed at;
        // for a terminal problem without a structured explanation it is also
        // surfaced as the reason so the failure is never hidden.
        string message = (snapshot.Message ?? "").Trim();
        if (message.Length > 0)
        {
            bool alreadyStructured =
                string.Equals((ex?.Why.For(arabic) ?? "").Trim(), message, StringComparison.Ordinal) ||
                string.Equals((ex?.Verified.For(arabic) ?? "").Trim(), message, StringComparison.Ordinal) ||
                string.Equals((ex?.Unchecked.For(arabic) ?? "").Trim(), message, StringComparison.Ordinal) ||
                string.Equals((ex?.Technical?.For(arabic) ?? "").Trim(), message, StringComparison.Ordinal);
            if (!alreadyStructured)
            {
                if (LabelRegex.IsMatch(message))
                {
                    Absorb(message, 3);
                }
                else
                {
                    bool problem = snapshot.State is RemovalStageState.Failed or RemovalStageState.Partial
                        or RemovalStageState.Incomplete or RemovalStageState.NotCompleted;
                    if (ex == null && problem && fields[0].Length == 0)
                        Assign(0, message);
                    else
                        Assign(3, message);
                }
            }
        }

        string details = fields[3];
        string rawLog = RemovalStageText.Line(snapshot, false);
        var (prose, codeLines) = ExtractCode(details);
        return new OperationEvidence(fields[0], fields[1], fields[2], prose, codeLines, rawLog);
    }

    private static (string Prose, IReadOnlyList<string> Code) ExtractCode(string details)
    {
        if (string.IsNullOrWhiteSpace(details)) return ("", Array.Empty<string>());
        var starts = CodeStartRegex.Matches(details);
        if (starts.Count == 0) return (details, Array.Empty<string>());
        var codes = new List<string>();
        var prose = details;
        for (int i = 0; i < starts.Count; i++)
        {
            int start = starts[i].Index;
            int end = i + 1 < starts.Count ? starts[i + 1].Index : details.Length;
            string token = details[start..end];
            int cut = token.IndexOfAny(new[] { '\n', '\r' });
            if (cut >= 0) token = token[..cut];
            foreach (string delimiter in new[] { " — ", " · ", " | " })
            {
                int separator = token.IndexOf(delimiter, StringComparison.Ordinal);
                if (separator > 0) token = token[..separator];
            }
            token = token.Trim().TrimEnd('·', '|', ',', ';', '،', '؛', '.');
            if (token.Length > 0 && !codes.Exists(item => string.Equals(item, token, StringComparison.Ordinal))) codes.Add(token);
            prose = prose.Replace(token, " ", StringComparison.Ordinal);
        }
        prose = Regex.Replace(prose, @"[ \t]{2,}", " ");
        prose = Regex.Replace(prose, @"\s+([،,.;:])", "$1");
        prose = Regex.Replace(prose, @"([\[\(])\s+", "$1");
        prose = Regex.Replace(prose, @"\s+([\]\)])", "$1");
        prose = prose.Replace("()", "").Replace("[]", "");
        prose = Regex.Replace(prose, @"\n{3,}", "\n\n").Trim();
        return (prose, codes);
    }
}
