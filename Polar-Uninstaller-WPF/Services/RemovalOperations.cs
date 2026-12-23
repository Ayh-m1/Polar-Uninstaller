namespace PolarUninstallerWpf.Services;

/// <summary>Stages reported by the real removal engine. Only executed stages are
/// reported as completed; unsupported stages are reported explicitly.</summary>
public enum RemovalStage
{
    Analyzing,
    OfficialUninstaller,
    DirectRemoval,
    ProgramFiles,
    AppDataProgramData,
    Registry,
    ServicesAndTasks,
    Verification,
    QuarantineOrDelete,
    Completed
}

public enum RemovalStageState
{
    Pending,
    Running,
    Completed,
    Incomplete,
    Failed,
    Skipped,
    Unsupported,
    SkippedSafely,
    NotRequired,
    NotCompleted,
    Partial
}

/// <summary>One user-facing explanation in both supported interface languages.</summary>
public sealed record LocalizedStageText(string English, string Arabic)
{
    public LocalizedStageText(string text) : this(text, text) { }
    public string For(bool arabic) => arabic && !string.IsNullOrWhiteSpace(Arabic) ? Arabic : English;
}

/// <summary>
/// Structured explanation attached to every non-completed terminal stage so a
/// skipped or partial row can never hide why it was skipped, what was actually
/// verified, and what remains unchecked. Technical is optional and expandable.
/// </summary>
public sealed record RemovalStageExplanation(
    LocalizedStageText Why,
    LocalizedStageText Verified,
    LocalizedStageText Unchecked,
    LocalizedStageText? Technical = null);

public static class RemovalStageStateInfo
{
    public static bool IsTerminal(RemovalStageState state) => state is
        RemovalStageState.Completed or RemovalStageState.Incomplete or RemovalStageState.Failed or
        RemovalStageState.Skipped or RemovalStageState.Unsupported or RemovalStageState.SkippedSafely or
        RemovalStageState.NotRequired or RemovalStageState.NotCompleted or RemovalStageState.Partial;

    public static bool NeedsExplanation(RemovalStageState state) => state is
        RemovalStageState.Incomplete or RemovalStageState.Failed or RemovalStageState.Skipped or
        RemovalStageState.Unsupported or RemovalStageState.SkippedSafely or RemovalStageState.NotRequired or
        RemovalStageState.NotCompleted or RemovalStageState.Partial;

    public static RemovalStageExplanation FallbackExplanation(RemovalStageState state, string message)
    {
        string why = string.IsNullOrWhiteSpace(message) ? "This stage did not complete." : message.Trim();
        return new(
            new LocalizedStageText(why,
                "لم تكتمل هذه المرحلة كما هو مذكور في حالتها."),
            new LocalizedStageText(
                "This stage reported its actual terminal state; no broader verification is implied.",
                "أبلغت هذه المرحلة عن حالتها النهائية الفعلية فقط؛ ولا يعني ذلك أي تحقق أوسع."),
            new LocalizedStageText(
                "Anything not explicitly listed as verified in this row remains unchecked.",
                "أي عنصر لم يُذكر صراحةً على أنه متحقق في هذا الصف يبقى غير مفحوص."));
    }
}

/// <summary>Builds explicit bilingual explanations for real engine outcomes so
/// the UI never has to fall back to a generic "stage did not complete" text.</summary>
public static class RemovalStageExplanationFactory
{
    public static RemovalStageExplanation Create(string whyEn, string whyAr,
        string verifiedEn, string verifiedAr, string uncheckedEn, string uncheckedAr, string? technical = null) =>
        new(new LocalizedStageText(whyEn, whyAr),
            new LocalizedStageText(verifiedEn, verifiedAr),
            new LocalizedStageText(uncheckedEn, uncheckedAr),
            string.IsNullOrWhiteSpace(technical) ? null : new LocalizedStageText(technical!));

    public static RemovalStageExplanation Partial(string scopeEnglish, string scopeArabic,
        IEnumerable<string> reasons, string verifiedEn, string verifiedAr,
        string uncheckedEn, string uncheckedAr)
    {
        var list = reasons.Where(reason => !string.IsNullOrWhiteSpace(reason))
            .Distinct(StringComparer.Ordinal).Take(4).ToArray();
        string detail = string.Join(" | ", list);
        string whyEn = detail.Length == 0
            ? "The " + scopeEnglish + " did not finish completely."
            : "The " + scopeEnglish + " could not finish completely: " + detail;
        string whyAr = "تعذر إكمال " + scopeArabic + " بالكامل؛ راجع التفاصيل الفنية للأسباب.";
        return Create(whyEn, whyAr, verifiedEn, verifiedAr, uncheckedEn, uncheckedAr, detail);
    }
}

public sealed record RemovalStageSnapshot(
    string OperationId,
    string ProgramName,
    RemovalStage Stage,
    RemovalStageState State,
    string Message,
    long Examined,
    long Found,
    long Processed,
    long Errors,
    long Warnings,
    long ProgressCurrent = 0,
    long ProgressTotal = 0,
    RemovalStageExplanation? Explanation = null)
{
    /// <summary>True only when the real engine reported a known item total for
    /// the current stage. No timer or synthetic value ever produces progress.</summary>
    public bool HasMeasurableProgress => ProgressTotal > 0;
    public double ProgressFraction => ProgressTotal > 0
        ? Math.Clamp((double)ProgressCurrent / ProgressTotal, 0, 1)
        : 0;
}

/// <summary>Final result of one program removal, built from reporter snapshots
/// and the actual cleanup/verification results.</summary>
public sealed record RemovalFinalSummary(
    BatchItemOutcome Outcome,
    bool RemovalVerified,
    int CompletedStages,
    int TotalStages,
    int QuarantinedItems,
    int ProtectedSkipped,
    int NeedsReviewPreserved,
    int Warnings,
    int Errors,
    IReadOnlyList<string> IncompleteScans,
    string Verification,
    string? VerificationEnglish = null,
    string? VerificationArabic = null);

/// <summary>Refreshed result of a user-requested re-run of the unfinished
/// checks for one finished program in the live operation window.</summary>
public sealed record OperationRecheckUpdate(
    string ProgramName,
    IReadOnlyList<RemovalStageSnapshot> Snapshots,
    BatchItemOutcome Outcome,
    string? Detail,
    RemovalFinalSummary Summary);

/// <summary>The ordered checklist shown by the live removal window. It matches
/// the real engine stages; a row is checked only after the engine reports the
/// matching stage as Completed.</summary>
public static class RemovalStages
{
    public static readonly IReadOnlyList<RemovalStage> Checklist = new[]
    {
        RemovalStage.Analyzing,
        RemovalStage.OfficialUninstaller,
        RemovalStage.DirectRemoval,
        RemovalStage.ProgramFiles,
        RemovalStage.AppDataProgramData,
        RemovalStage.Registry,
        RemovalStage.ServicesAndTasks,
        RemovalStage.Verification,
        RemovalStage.QuarantineOrDelete,
        RemovalStage.Completed
    };
}

/// <summary>Thread-safe accumulator for live engine events. Every value comes
/// from an engine method that actually performed the work it reports.</summary>
public sealed class RemovalOperationReporter
{
    private readonly object gate = new();
    private readonly Dictionary<RemovalStage, StageCounters> stages = new();
    private readonly Dictionary<RemovalStage, DeferredTerminal> deferred = new();

    private sealed class StageCounters
    {
        public long Examined, Found, Processed, Errors, Warnings;
        public long ProgressCurrent, ProgressTotal;
        public RemovalStageState State;
        public string Message = "";
        public RemovalStageExplanation? Explanation;
    }

    private sealed record DeferredTerminal(
        RemovalStageState State, string Message,
        long Examined, long Found, long Processed, long Errors, long Warnings,
        long ProgressCurrent, long ProgressTotal, RemovalStageExplanation? Explanation = null);

    public string OperationId { get; } = Guid.NewGuid().ToString("N");
    public string ProgramName { get; }

    public RemovalOperationReporter(string programName) => ProgramName = programName;

    /// <summary>Raised after each update. Handlers run on the reporting thread.</summary>
    public event Action<RemovalStageSnapshot>? Updated;

    /// <summary>Reports a real engine state change. Counters are additive deltas
    /// for the stage; progress is the latest measured item position for a stage
    /// whose total is known. Passing progressTotal: 0 means the stage has no
    /// measurable percentage and must be displayed as indeterminate.</summary>
    public void Report(RemovalStage stage, RemovalStageState state, string message,
        long examined = 0, long found = 0, long processed = 0, long errors = 0, long warnings = 0,
        long progressCurrent = -1, long progressTotal = 0, RemovalStageExplanation? explanation = null)
    {
        RemovalStageSnapshot snapshot;
        string text = message ?? "";
        if (RemovalStageStateInfo.NeedsExplanation(state) && explanation == null)
            explanation = RemovalStageStateInfo.FallbackExplanation(state, text);
        lock (gate)
        {
            if (!stages.TryGetValue(stage, out var counters)) stages[stage] = counters = new();
            counters.Examined += Math.Max(0, examined);
            counters.Found += Math.Max(0, found);
            counters.Processed += Math.Max(0, processed);
            counters.Errors += Math.Max(0, errors);
            counters.Warnings += Math.Max(0, warnings);
            if (state == RemovalStageState.Running && progressTotal <= 0)
            {
                // A new running phase with no measured total is indeterminate;
                // stale progress from an earlier phase must never be shown as
                // if it belonged to this phase.
                counters.ProgressCurrent = 0;
                counters.ProgressTotal = 0;
            }
            else
            {
                if (progressTotal > 0) counters.ProgressTotal = progressTotal;
                if (progressCurrent >= 0)
                    counters.ProgressCurrent = counters.ProgressTotal > 0
                        ? Math.Clamp(progressCurrent, 0, counters.ProgressTotal)
                        : Math.Max(0, progressCurrent);
                else if (state == RemovalStageState.Completed && counters.ProgressTotal > 0)
                    counters.ProgressCurrent = counters.ProgressTotal;
            }
            counters.State = state;
            counters.Message = text;
            counters.Explanation = explanation;
            snapshot = new(OperationId, ProgramName, stage, state, counters.Message,
                counters.Examined, counters.Found, counters.Processed, counters.Errors, counters.Warnings,
                counters.ProgressCurrent, counters.ProgressTotal, counters.Explanation);
        }
        Updated?.Invoke(snapshot);
    }

    public RemovalStageSnapshot? Snapshot(RemovalStage stage)
    {
        lock (gate)
        {
            if (!stages.TryGetValue(stage, out var counters)) return null;
            return new(OperationId, ProgramName, stage, counters.State, counters.Message,
                counters.Examined, counters.Found, counters.Processed, counters.Errors, counters.Warnings,
                counters.ProgressCurrent, counters.ProgressTotal, counters.Explanation);
        }
    }

    /// <summary>Consistent copy of every stage snapshot reported so far.</summary>
    public IReadOnlyList<RemovalStageSnapshot> Snapshots()
    {
        lock (gate)
        {
            return stages.Select(pair => new RemovalStageSnapshot(OperationId, ProgramName,
                pair.Key, pair.Value.State, pair.Value.Message,
                pair.Value.Examined, pair.Value.Found, pair.Value.Processed,
                pair.Value.Errors, pair.Value.Warnings,
                pair.Value.ProgressCurrent, pair.Value.ProgressTotal, pair.Value.Explanation)).ToArray();
        }
    }

    /// <summary>True once the terminal Completed stage has reached a terminal state.</summary>
    public bool IsFinalized => Snapshot(RemovalStage.Completed) is { State: var state } &&
        RemovalStageStateInfo.IsTerminal(state);

    private static int TerminalRank(RemovalStageState state) => state switch
    {
        RemovalStageState.Failed => 7,
        RemovalStageState.Partial or RemovalStageState.Incomplete => 6,
        RemovalStageState.NotCompleted => 5,
        RemovalStageState.Completed => 4,
        RemovalStageState.SkippedSafely or RemovalStageState.Skipped => 3,
        RemovalStageState.NotRequired => 2,
        RemovalStageState.Unsupported => 1,
        _ => 0
    };

    /// <summary>Records a real terminal result for a later checklist stage while
    /// an earlier required stage is still Running. The work really finished,
    /// but publishing the later checkmark/terminal state before the earlier
    /// stage settles would make the checklist lie about the dependency order.
    /// The result is merged across consecutive cleanup phases and published by
    /// FlushDeferredTerminal once the earlier stages are terminal (or at
    /// finalization). Counters are accumulated, never discarded.</summary>
    public void DeferTerminal(RemovalStage stage, RemovalStageState state, string message,
        long examined = 0, long found = 0, long processed = 0, long errors = 0, long warnings = 0,
        long progressCurrent = -1, long progressTotal = 0, RemovalStageExplanation? explanation = null)
    {
        string text = message ?? "";
        if (RemovalStageStateInfo.NeedsExplanation(state) && explanation == null)
            explanation = RemovalStageStateInfo.FallbackExplanation(state, text);
        lock (gate)
        {
            long pc = Math.Max(0, progressCurrent), pt = Math.Max(0, progressTotal);
            if (deferred.TryGetValue(stage, out var previous))
            {
                int newRank = TerminalRank(state), previousRank = TerminalRank(previous.State);
                string mergedMessage;
                if (text.Length == 0) mergedMessage = previous.Message;
                else if (previous.Message.Length == 0 || text == previous.Message) mergedMessage = text;
                else if (newRank > previousRank) mergedMessage = text;
                else if (previousRank > newRank) mergedMessage = previous.Message;
                else mergedMessage = previous.Message + " · " + text;
                var mergedExplanation = newRank >= previousRank
                    ? explanation ?? previous.Explanation
                    : previous.Explanation ?? explanation;
                long mergedCurrent, mergedTotal;
                if (pt > 0 && previous.ProgressTotal > 0)
                {
                    // Two real sequential cleanup phases of the same stage:
                    // keep counting from the earlier phase, never reset it.
                    mergedTotal = previous.ProgressTotal + pt;
                    mergedCurrent = previous.ProgressCurrent +
                        (pc >= 0 ? Math.Clamp(pc, 0, pt) : 0);
                }
                else if (pt > 0)
                {
                    mergedTotal = pt;
                    mergedCurrent = pc >= 0 ? Math.Clamp(pc, 0, pt) : previous.ProgressCurrent;
                }
                else
                {
                    mergedTotal = previous.ProgressTotal;
                    mergedCurrent = previous.ProgressCurrent;
                }
                deferred[stage] = new DeferredTerminal(
                    newRank > previousRank ? state : previous.State,
                    mergedMessage,
                    previous.Examined + Math.Max(0, examined), previous.Found + Math.Max(0, found),
                    previous.Processed + Math.Max(0, processed), previous.Errors + Math.Max(0, errors),
                    previous.Warnings + Math.Max(0, warnings), mergedCurrent, mergedTotal, mergedExplanation);
            }
            else
            {
                deferred[stage] = new DeferredTerminal(state, text,
                    Math.Max(0, examined), Math.Max(0, found), Math.Max(0, processed),
                    Math.Max(0, errors), Math.Max(0, warnings), pc, pt, explanation);
            }
        }
    }

    /// <summary>Drops a staged terminal result for a stage when a later real
    /// engine phase produced a more accurate outcome for that same stage.</summary>
    public void DiscardDeferredTerminal(RemovalStage stage)
    {
        lock (gate) deferred.Remove(stage);
    }

    /// <summary>Publishes a previously deferred real terminal stage result.
    /// Safe to call repeatedly; a stage without a deferred result is ignored.</summary>
    public void FlushDeferredTerminal(RemovalStage stage)
    {
        DeferredTerminal? pending;
        lock (gate)
        {
            if (!deferred.Remove(stage, out var value)) return;
            pending = value;
        }
        Report(stage, pending.State, pending.Message,
            examined: pending.Examined, found: pending.Found, processed: pending.Processed,
            errors: pending.Errors, warnings: pending.Warnings,
            progressCurrent: pending.ProgressTotal > 0 ? pending.ProgressCurrent : -1,
            progressTotal: pending.ProgressTotal, explanation: pending.Explanation);
    }

    /// <summary>Closes the operation lifecycle exactly once at the real end of an
    /// operation. Stages that never reported a state become explicit Skipped or
    /// Unsupported rows with a reason; stages still marked Running become
    /// Incomplete/Failed (never a fake completion); deferred real results are
    /// published in checklist order; and the terminal Completed stage is
    /// emitted last, after every earlier stage is terminal. Safe to call more
    /// than once for a finalized lifecycle.</summary>
    public void FinalizeLifecycle(BatchItemOutcome outcome, string? detail = null)
    {
        var pendingActions = new List<(RemovalStage Stage, RemovalStageState State, string Message, DeferredTerminal? Deferred)>();
        lock (gate)
        {
            foreach (RemovalStage stage in RemovalStages.Checklist)
            {
                if (stage == RemovalStage.Completed) continue;
                bool hasDeferred = deferred.TryGetValue(stage, out var pending);
                if (hasDeferred)
                {
                    pendingActions.Add((stage, pending!.State, pending.Message, pending));
                    continue;
                }
                stages.TryGetValue(stage, out var counters);
                if (counters == null || counters.State is RemovalStageState.Pending)
                {
                    if (stage == RemovalStage.ServicesAndTasks)
                        pendingActions.Add((stage, RemovalStageState.Unsupported,
                            "Service and scheduled-task leftover scanning is not supported in this build.", null));
                    else
                        pendingActions.Add((stage, RemovalStageState.Skipped, MissingStageReason(stage), null));
                }
                else if (counters.State == RemovalStageState.Running)
                {
                    var state = outcome switch
                    {
                        BatchItemOutcome.Failed => RemovalStageState.Failed,
                        BatchItemOutcome.Skipped => RemovalStageState.Skipped,
                        _ => RemovalStageState.Incomplete
                    };
                    string message = string.IsNullOrWhiteSpace(detail)
                        ? "Operation ended before this stage reported completion"
                        : "Operation ended before this stage reported completion: " + detail!.Trim();
                    pendingActions.Add((stage, state, message, null));
                }
            }
        }

        bool changed = pendingActions.Count > 0;
        foreach (var action in pendingActions)
        {
            if (action.Deferred != null)
            {
                DeferredTerminal? pending;
                lock (gate)
                {
                    if (!deferred.Remove(action.Stage, out var value)) continue;
                    pending = value;
                }
                Report(action.Stage, pending.State, pending.Message,
                    examined: pending.Examined, found: pending.Found, processed: pending.Processed,
                    errors: pending.Errors, warnings: pending.Warnings,
                    progressCurrent: pending.ProgressTotal > 0 ? pending.ProgressCurrent : -1,
                    progressTotal: pending.ProgressTotal, explanation: pending.Explanation);
            }
            else
            {
                string whyArabic = action.State switch
                {
                    RemovalStageState.Failed => "توقفت العملية قبل أن تُكمل هذه المرحلة.",
                    RemovalStageState.Skipped => "لم تتطلب هذه العملية تشغيل هذه المرحلة.",
                    _ => "انتهت العملية قبل أن تُبلغ هذه المرحلة عن اكتمالها."
                };
                var explanation = RemovalStageExplanationFactory.Create(
                    action.Message, whyArabic,
                    "Only work actually reported by the engine was counted; nothing was assumed.",
                    "لم يُحتسب إلا العمل الذي أبلغ عنه المحرك فعليًا؛ ولم يُفترض شيء.",
                    "Anything not explicitly shown as completed or not required remains unchecked.",
                    "أي نطاق لم يظهر صراحةً كمكتمل أو غير مطلوب يبقى غير مفحوص.",
                    action.Message);
                Report(action.Stage, action.State, action.Message, explanation: explanation);
            }
        }

        var settled = Snapshots();
        bool anyFailed = outcome == BatchItemOutcome.Failed ||
            settled.Any(snapshot => snapshot.Stage != RemovalStage.Completed && snapshot.State == RemovalStageState.Failed);
        bool anyIncomplete = outcome == BatchItemOutcome.Manual ||
            settled.Any(snapshot => snapshot.Stage != RemovalStage.Completed &&
                snapshot.State is RemovalStageState.Incomplete or RemovalStageState.Partial or RemovalStageState.NotCompleted);
        var finalState = outcome switch
        {
            BatchItemOutcome.Skipped => RemovalStageState.Skipped,
            BatchItemOutcome.Failed => RemovalStageState.Failed,
            BatchItemOutcome.Manual => RemovalStageState.Incomplete,
            _ => anyFailed ? RemovalStageState.Failed : anyIncomplete ? RemovalStageState.Incomplete : RemovalStageState.Completed
        };
        string finalMessage = !string.IsNullOrWhiteSpace(detail)
            ? detail!.Trim()
            : finalState switch
            {
                RemovalStageState.Completed => "Removal operation completed and all required stages finished",
                RemovalStageState.Incomplete => "Removal operation finished with partial, incomplete or manual stages",
                RemovalStageState.Failed => "Removal operation failed or did not start",
                RemovalStageState.Skipped => "Removal operation was skipped",
                _ => "Removal operation finished"
            };
        if (finalState != RemovalStageState.Completed)
        {
            RemovalStageExplanation finalExplanation = new(
                new LocalizedStageText(
                    finalState == RemovalStageState.Failed
                        ? "The operation did not complete successfully."
                        : finalState == RemovalStageState.Skipped
                            ? "The operation was skipped before it ran."
                            : "The operation finished with incomplete, partial or manual stages.",
                    finalState == RemovalStageState.Failed
                        ? "لم تكتمل العملية بنجاح."
                        : finalState == RemovalStageState.Skipped
                            ? "تم تخطي العملية قبل تشغيلها."
                            : "انتهت العملية مع مراحل غير مكتملة أو جزئية أو تحتاج إجراءً يدويًا."),
                new LocalizedStageText(
                    "Only the stage states shown in this checklist were actually verified.",
                    "لم يُتحقق فعليًا إلا من حالات المراحل الظاهرة في هذه القائمة."),
                new LocalizedStageText(
                    "Any scope not explicitly marked Completed or Not required remains unchecked; do not assume all leftovers are gone.",
                    "أي نطاق لم يُعلَّم صراحةً كمكتمل أو غير مطلوب يبقى غير مفحوص؛ لا تفترض أن جميع البقايا اختفت."));
            var completed = Snapshot(RemovalStage.Completed);
            if (changed || completed == null || completed.State != finalState ||
                !string.Equals(completed.Message, finalMessage, StringComparison.Ordinal))
                Report(RemovalStage.Completed, finalState, finalMessage, explanation: finalExplanation);
            return;
        }
        var completedFinal = Snapshot(RemovalStage.Completed);
        if (changed || completedFinal == null || completedFinal.State != finalState ||
            !string.Equals(completedFinal.Message, finalMessage, StringComparison.Ordinal))
            Report(RemovalStage.Completed, finalState, finalMessage);
    }

    private static string MissingStageReason(RemovalStage stage) => stage switch
    {
        RemovalStage.Analyzing => "Skipped: removal preparation was not required by the executed route",
        RemovalStage.OfficialUninstaller => "Skipped: the official uninstaller was not used by this removal route",
        RemovalStage.DirectRemoval => "Skipped: no direct-removal plan was executed",
        RemovalStage.ProgramFiles => "Skipped: no separate program-file scan was required by this route",
        RemovalStage.AppDataProgramData => "Skipped: no separate AppData/ProgramData scan was required by this route",
        RemovalStage.Registry => "Skipped: no separate Registry scan was required by this route",
        RemovalStage.Verification => "Skipped: verification was not reported by this route",
        RemovalStage.QuarantineOrDelete => "Skipped: no leftover quarantine or deletion was required",
        _ => "Skipped: stage was not required by this operation"
    };
}

public static class RemovalStageText
{
    public static string Title(RemovalStage stage, bool arabic) => stage switch
    {
        RemovalStage.Analyzing => arabic ? "تحليل البرنامج" : "Analyzing the program",
        RemovalStage.OfficialUninstaller => arabic ? "تشغيل أداة الإزالة الرسمية" : "Running the official uninstaller",
        RemovalStage.DirectRemoval => arabic ? "تنفيذ الحذف المباشر" : "Executing direct removal",
        RemovalStage.ProgramFiles => arabic ? "فحص ملفات البرنامج ومجلداته" : "Scanning program files and folders",
        RemovalStage.AppDataProgramData => arabic ? "فحص AppData وProgramData" : "Scanning AppData and ProgramData",
        RemovalStage.Registry => arabic ? "فحص Registry" : "Scanning the Registry",
        RemovalStage.ServicesAndTasks => arabic ? "فحص الخدمات والمهام المجدولة" : "Scanning services and scheduled tasks",
        RemovalStage.Verification => arabic ? "التحقق من بقاء الملفات والمخلفات" : "Verifying remaining files and leftovers",
        RemovalStage.QuarantineOrDelete => arabic ? "عزل العناصر الآمنة أو حذفها" : "Quarantining or deleting items",
        _ => arabic ? "إكمال العملية وعرض النتيجة" : "Completing the operation and reporting the result"
    };

    public static string State(RemovalStageState state, bool arabic) => state switch
    {
        RemovalStageState.Pending => arabic ? "بالانتظار" : "Pending",
        RemovalStageState.Running => arabic ? "قيد التنفيذ" : "Running",
        RemovalStageState.Completed => arabic ? "اكتملت" : "Completed",
        RemovalStageState.Incomplete or RemovalStageState.Partial => arabic ? "جزئية" : "Partial",
        RemovalStageState.Failed => arabic ? "فشلت" : "Failed",
        RemovalStageState.Skipped => arabic ? "تم تخطيها" : "Skipped",
        RemovalStageState.SkippedSafely => arabic ? "تم التخطي بأمان" : "Skipped safely",
        RemovalStageState.NotRequired => arabic ? "غير مطلوبة" : "Not required",
        RemovalStageState.NotCompleted => arabic ? "لم تكتمل" : "Not completed",
        RemovalStageState.Unsupported => arabic ? "غير مدعومة" : "Not supported",
        _ => arabic ? "غير مدعومة" : "Not supported"
    };

    public static string Counts(RemovalStageSnapshot snapshot, bool arabic)
    {
        bool counts = snapshot.Examined != 0 || snapshot.Found != 0 || snapshot.Processed != 0 ||
            snapshot.Errors != 0 || snapshot.Warnings != 0;
        bool progress = snapshot.ProgressTotal > 0;
        if (!counts && !progress) return "";
        string N(long value) => DisplayFormat.Isolate(DisplayFormat.Number(value));
        string text = arabic
            ? $"فُحص {N(snapshot.Examined)} · وُجد {N(snapshot.Found)} · عُولج {N(snapshot.Processed)} · أخطاء {N(snapshot.Errors)} · تحذيرات {N(snapshot.Warnings)}"
            : $"examined {N(snapshot.Examined)} · found {N(snapshot.Found)} · processed {N(snapshot.Processed)} · errors {N(snapshot.Errors)} · warnings {N(snapshot.Warnings)}";
        if (progress)
            text += arabic
                ? $" · التقدم {N(snapshot.ProgressCurrent)}/{N(snapshot.ProgressTotal)}"
                : $" · progress {N(snapshot.ProgressCurrent)}/{N(snapshot.ProgressTotal)}";
        return text;
    }

    public static string Line(RemovalStageSnapshot snapshot, bool arabic)
    {
        string head = $"{Title(snapshot.Stage, arabic)} — {State(snapshot.State, arabic)}";
        string counts = Counts(snapshot, arabic);
        string tail = string.IsNullOrWhiteSpace(snapshot.Message) ? "" : " · " + snapshot.Message;
        return head + (counts.Length > 0 ? " (" + counts + ")" : "") + tail;
    }
}

/// <summary>Checklist-ordered stage reporting shared by route code and tests.
/// Each route reports only the real work it performed; skipped/unsupported
/// stages carry their explicit reason instead of being silently omitted.</summary>
public static class RemovalRouteReports
{
    public const string StoreDirectRunning = "Removing the verified Microsoft Store package";
    public const string StoreVerifiedDetail = "Microsoft Store package removed and verified gone.";
    public const string StoreManualDetail = "Microsoft Store package removal is incomplete; verification did not confirm removal.";
    public const string StoreCancelledDetail = "Microsoft Store removal was cancelled.";
    public const string StoreStoppedDetail = "Microsoft Store removal stopped before verification.";

    public static void ReportSkippedScanStages(RemovalOperationReporter? reporter, string reason)
    {
        var explanation = RemovalStageExplanationFactory.Create(
            reason,
            "لم يُشغَّل فحص بقايا البرنامج في هذا المسار؛ راجع السبب التقني المذكور.",
            "No program-file, AppData, Registry or leftover cleanup scope was checked by this route.",
            "لم يُفحص أي نطاق من ملفات البرنامج أو AppData أو Registry أو تنظيف البقايا في هذا المسار.",
            "These scopes remain unchecked by this route and are not assumed clean.",
            "تبقى هذه النطاقات غير مفحوصة في هذا المسار ولا يُفترض نظافتها.",
            reason);
        reporter?.Report(RemovalStage.ProgramFiles, RemovalStageState.Skipped, reason, explanation: explanation);
        reporter?.Report(RemovalStage.AppDataProgramData, RemovalStageState.Skipped, reason, explanation: explanation);
        reporter?.Report(RemovalStage.Registry, RemovalStageState.Skipped, reason, explanation: explanation);
        reporter?.Report(RemovalStage.ServicesAndTasks, RemovalStageState.Unsupported,
            "Service and scheduled-task leftover scanning is not supported in this build.",
            explanation: new RemovalStageExplanation(
                new LocalizedStageText("This build has no service or scheduled-task scanner.", "هذا الإصدار لا يملك فاحصًا للخدمات أو المهام المجدولة."),
                new LocalizedStageText("No service or scheduled-task cleanup was attempted or claimed.", "لم تُجرَ أو يُدَّعَ أي تنظيف للخدمات أو المهام المجدولة."),
                new LocalizedStageText("Services and scheduled tasks remain unchecked by Polar in this build.", "تبقى الخدمات والمهام المجدولة غير مفحوصة بواسطة Polar في هذا الإصدار.")));
    }

    public static void StoreStarted(RemovalOperationReporter? reporter) =>
        reporter?.Report(RemovalStage.DirectRemoval, RemovalStageState.Running, StoreDirectRunning);

    /// <summary>Complete Store-package route lifecycle in checklist order.
    /// Succeeded requires the targeted assessment result; package removal is
    /// never used as evidence that every leftover is gone. Manual/Failed
    /// routes report every unscanned scope as Not completed with a reason.
    /// Unsupported services remain explicitly Unsupported.</summary>
    public static void StoreFinished(RemovalOperationReporter? reporter, BatchItemOutcome outcome, string? verificationDetail = null,
        StoreLeftoverScan? scan = null, StoreLeftoverResult? leftovers = null)
    {
        if (reporter == null) return;
        string detail = string.IsNullOrWhiteSpace(verificationDetail)
            ? outcome switch
            {
                BatchItemOutcome.Succeeded => StoreVerifiedDetail,
                BatchItemOutcome.Failed => StoreStoppedDetail,
                _ => StoreManualDetail
            }
            : verificationDetail!.Trim();

        if (outcome == BatchItemOutcome.Succeeded)
        {
            reporter.Report(RemovalStage.DirectRemoval, RemovalStageState.Completed,
                "Microsoft Store package removed", examined: 1, found: 1, processed: 1);
            if (scan == null)
            {
                string missing = "Targeted Store leftover assessment was not supplied by the removal route.";
                ReportUnassessedStage(reporter, RemovalStage.ProgramFiles, "exact package payload",
                    "WindowsApps payload, shared dependencies and other profiles", missing);
                ReportUnassessedStage(reporter, RemovalStage.AppDataProgramData, "current-user package data",
                    "current-user package data, other Windows user profiles and shared vendor folders", missing);
                ReportUnassessedStage(reporter, RemovalStage.Registry, "exact package registration",
                    "exact package registration and application-specific settings keys", missing);
                ReportStage(reporter, RemovalStage.ServicesAndTasks, StoreLeftoverService.ServicesOutcome());
                var verification = new RemovalStageExplanation(
                    new LocalizedStageText("Package unregistration was verified, but the targeted leftover assessment was not reported, so leftover verification is Partial.",
                        "تم التحقق من إلغاء تسجيل الحزمة، لكن التقييم الموجّه للبقايا لم يُبلّغ؛ لذلك التحقق من البقايا جزئي."),
                    new LocalizedStageText("The exact package registration was verified absent.",
                        "تم التحقق من غياب تسجيل الحزمة المطابق."),
                    new LocalizedStageText("Package data, program payload, settings keys and other profiles were not concluded safe or gone.",
                        "لم يُستنتج أن بيانات الحزمة أو حمولة البرنامج أو مفاتيح الإعدادات أو ملفات تعريف المستخدمين الآخرين آمنة أو مختفية."));
                reporter.Report(RemovalStage.Verification, RemovalStageState.Partial,
                    detail + " Targeted leftover assessment was not reported.", examined: 1, errors: 1,
                    explanation: verification);
                var quarantine = new StoreStageOutcome(
                    RemovalStageState.NotCompleted,
                    "Quarantine did not run because no targeted assessment result was reported.",
                    new RemovalStageExplanation(
                        new LocalizedStageText("No confirmed cache/temp assessment result was available for quarantine.",
                            "لم تكن نتيجة تقييم مؤكدة لملفات الذاكرة المؤقتة متاحة للحجر."),
                        new LocalizedStageText("No file was moved, quarantined or deleted.",
                            "لم يُنقل أو يُحجر أو يُحذف أي ملف."),
                        new LocalizedStageText("All package leftovers remain unassessed.",
                            "جميع بقايا الحزمة تبقى دون تقييم.")));
                ReportStage(reporter, RemovalStage.QuarantineOrDelete, quarantine);
                return;
            }

            ReportStage(reporter, RemovalStage.ProgramFiles, scan.ProgramFiles);
            ReportStage(reporter, RemovalStage.AppDataProgramData, scan.AppData);
            ReportStage(reporter, RemovalStage.Registry, scan.Registry);
            ReportStage(reporter, RemovalStage.ServicesAndTasks, scan.Services);

            bool verificationPartial = !IsCompleteOrNotRequired(scan.ProgramFiles.State) ||
                !IsCompleteOrNotRequired(scan.AppData.State) ||
                !IsCompleteOrNotRequired(scan.Registry.State) ||
                leftovers == null || !IsCompleteOrNotRequired(leftovers.Quarantine.State) ||
                leftovers.Failed > 0;
            string verificationMessage = verificationPartial
                ? detail + " Targeted leftover assessment was partial or incomplete."
                : detail;
            var verificationExplanation = new RemovalStageExplanation(
                new LocalizedStageText(
                    verificationPartial
                        ? "The exact package registration was verified absent, but at least one targeted leftover stage was partial, not completed or failed, so verification is Partial."
                        : "The exact package registration was verified absent and the targeted leftover assessment stages finished within their stated scope.",
                    verificationPartial
                        ? "تم التحقق من غياب تسجيل الحزمة المطابق، لكن مرحلة واحدة على الأقل من تقييم البقايا كانت جزئية أو غير مكتملة أو فاشلة؛ لذلك التحقق جزئي."
                        : "تم التحقق من غياب تسجيل الحزمة المطابق، واكتملت مراحل التقييم الموجّه للبقايا ضمن نطاقها المذكور."),
                new LocalizedStageText(
                    "Verified: exact package repository registration is absent; targeted current-user package data paths and exact package folder existence were checked as reported in the stage rows.",
                    "المتحقق منه: تسجيل مستودع الحزمة المطابق غير موجود؛ وفُحصت مسارات بيانات الحزمة المطابقة للمستخدم الحالي ووجود مجلد الحزمة المطابق كما هو مذكور في صفوف المراحل."),
                new LocalizedStageText(
                    "Not claimed: all leftovers gone. Application-specific settings keys, other Windows user profiles, shared vendor folders, services/tasks and unreadable/partial locations remain unchecked or unverified.",
                    "غير المزعوم: اختفاء كل البقايا. مفاتيح إعدادات التطبيق وملفات تعريف مستخدمي Windows الآخرين ومجلدات الجهات المشتركة والخدمات والمهام والمواقع غير المقروءة أو الجزئية تبقى غير مفحوصة أو غير متحقق منها."));
            reporter.Report(RemovalStage.Verification,
                verificationPartial ? RemovalStageState.Partial : RemovalStageState.Completed,
                verificationMessage, examined: 1, processed: verificationPartial ? 0 : 1,
                errors: verificationPartial ? 1 : 0, explanation: verificationExplanation);

            StoreStageOutcome quarantineOutcome;
            if (leftovers != null)
            {
                quarantineOutcome = leftovers.Quarantine;
            }
            else
            {
                quarantineOutcome = new StoreStageOutcome(
                    RemovalStageState.NotCompleted,
                    "Quarantine outcome was not reported after the targeted package data assessment.",
                    new RemovalStageExplanation(
                        new LocalizedStageText("The route did not report whether confirmed cache/temp leftovers were quarantined.",
                            "لم يبلّغ المسار عما إذا كانت بقايا الذاكرة المؤقتة المؤكدة قد حُجرت."),
                        new LocalizedStageText("Only the read-only assessment was reported; no quarantine action is confirmed.",
                            "لم يُبلّغ إلا عن التقييم للقراءة فقط؛ ولا يوجد إجراء حجر مؤكد."),
                        new LocalizedStageText("Any confirmed cache/temp leftovers remain unhandled and must not be assumed gone.",
                            "أي بقايا ذاكرة مؤقتة مؤكدة تبقى دون معالجة ولا يجب افتراض اختفائها.")));
            }
            ReportStage(reporter, RemovalStage.QuarantineOrDelete, quarantineOutcome);
            return;
        }

        bool failed = outcome == BatchItemOutcome.Failed;
        reporter.Report(RemovalStage.DirectRemoval,
            failed ? RemovalStageState.Failed : RemovalStageState.Incomplete,
            failed ? "Microsoft Store removal stopped: " + detail : detail,
            examined: 1, errors: 1);
        var notRun = new RemovalStageExplanation(
            new LocalizedStageText(
                (failed ? "Microsoft Store removal stopped before verification" : "Microsoft Store removal did not complete") +
                ", so no targeted leftover assessment or cleanup was started.",
                failed
                    ? "توقفت إزالة حزمة Microsoft Store قبل التحقق؛ لذلك لم يبدأ أي تقييم موجّه للبقايا أو تنظيف."
                    : "لم تكتمل إزالة حزمة Microsoft Store؛ لذلك لم يبدأ أي تقييم موجّه للبقايا أو تنظيف."),
            new LocalizedStageText("No file, package data folder or registry key was inspected or changed by this stage.",
                "لم يُفحص أو يُعدّل أي ملف أو مجلد بيانات حزمة أو مفتاح ريجستري في هذه المرحلة."),
            new LocalizedStageText("Program payload, current-user package data, settings keys and leftovers remain unchecked; nothing was safely skipped or quarantined.",
                "حمولة البرنامج وبيانات الحزمة للمستخدم الحالي ومفاتيح الإعدادات والبقايا تبقى غير مفحوصة؛ لم يُتخطَّ أو يُحجر أي شيء بأمان."));
        ReportUnassessedStage(reporter, RemovalStage.ProgramFiles, "exact package payload",
            "WindowsApps payload, shared package dependencies and other profiles", detail, notRun);
        ReportUnassessedStage(reporter, RemovalStage.AppDataProgramData, "current-user package data",
            "current-user package data, other Windows user profiles and shared vendor folders", detail, notRun);
        ReportUnassessedStage(reporter, RemovalStage.Registry, "exact package registration",
            "exact package registration and application-specific settings keys", detail, notRun);
        ReportStage(reporter, RemovalStage.ServicesAndTasks, StoreLeftoverService.ServicesOutcome());
        reporter.Report(RemovalStage.Verification, RemovalStageState.Incomplete,
            failed ? "Store package verification did not complete because removal stopped" : detail,
            examined: 1, errors: 1,
            explanation: new RemovalStageExplanation(
                new LocalizedStageText(failed ? "Removal stopped before verification could finish." : "Removal did not complete, so verification is incomplete.",
                    failed ? "توقفت الإزالة قبل أن يكتمل التحقق." : "لم تكتمل الإزالة؛ لذلك التحقق غير مكتمل."),
                new LocalizedStageText("The package registration was not confirmed absent by this operation.",
                    "لم يتأكد غياب تسجيل الحزمة من خلال هذه العملية."),
                new LocalizedStageText("Package state, program payload, package data, settings keys and leftovers remain unverified.",
                    "حالة الحزمة وحمولة البرنامج وبيانات الحزمة ومفاتيح الإعدادات والبقايا تبقى غير متحقق منها.")));
        reporter.Report(RemovalStage.QuarantineOrDelete, RemovalStageState.NotCompleted,
            failed ? "Microsoft Store removal stopped before leftover cleanup could run" : "Microsoft Store removal did not complete; leftover cleanup did not run",
            explanation: new RemovalStageExplanation(
                new LocalizedStageText(failed ? "Removal stopped before any leftover cleanup." : "Leftover cleanup did not start because removal did not complete.",
                    failed ? "توقفت الإزالة قبل أي تنظيف للبقايا." : "لم يبدأ تنظيف البقايا لأن الإزالة لم تكتمل."),
                new LocalizedStageText("No file was quarantined or deleted by this operation.",
                    "لم يُحجر أو يُحذف أي ملف من خلال هذه العملية."),
                new LocalizedStageText("All leftover quarantine/deletion scope remains not completed and unchecked.",
                    "نطاق حجر/حذف البقايا كله يبقى غير مكتمل وغير مفحوص.")));
    }

    private static bool IsCompleteOrNotRequired(RemovalStageState state) => state is
        RemovalStageState.Completed or RemovalStageState.SkippedSafely or RemovalStageState.NotRequired;

    private static void ReportStage(RemovalOperationReporter reporter, RemovalStage stage, StoreStageOutcome outcome) =>
        reporter.Report(stage, outcome.State, outcome.Message,
            examined: outcome.Examined, found: outcome.Found, processed: outcome.Processed,
            errors: outcome.Errors, warnings: outcome.Warnings, explanation: outcome.Explanation);

    private static void ReportUnassessedStage(RemovalOperationReporter reporter, RemovalStage stage,
        string scope, string uncheckedScope, string detail, RemovalStageExplanation? shared = null)
    {
        string message = "Targeted " + scope + " assessment did not run: " + detail;
        var explanation = shared ?? new RemovalStageExplanation(
            new LocalizedStageText("Targeted " + scope + " assessment was not reported by the removal route: " + detail,
                "لم يبلّغ مسار الإزالة عن التقييم الموجّه لـ" + scope + ": " + detail),
            new LocalizedStageText("No verified check result was reported for this scope.",
                "لم تُبلّغ أي نتيجة فحص متحقق منها لهذا النطاق."),
            new LocalizedStageText("Unchecked scope: " + uncheckedScope + ".",
                "النطاق غير المفحوص: " + uncheckedScope + "."));
        reporter.Report(stage, RemovalStageState.NotCompleted, message, explanation: explanation);
    }
}
