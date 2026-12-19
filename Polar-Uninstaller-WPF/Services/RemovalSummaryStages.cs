namespace PolarUninstallerWpf.Services;

/// <summary>The four user-facing stages shown in the live operation window.</summary>
public enum RemovalSummaryStage
{
    AnalyzeProgram,
    RemoveProgram,
    ScanAndCleanLeftovers,
    VerifyRemoval
}

/// <summary>
/// A computed view of one high-level live stage derived from the real
/// internal RemovalStage snapshots. It contains localized user-facing text,
/// concise warnings and the hidden technical details for the expandable
/// section; no progress or completion is invented here.
/// </summary>
public sealed record RemovalVisibleStageView(
    RemovalSummaryStage Stage,
    RemovalStageState State,
    string Glyph,
    string Title,
    string Description,
    string StatusLabel,
    string Message,
    string Counts,
    string Technical,
    bool HasWarning,
    bool HasTechnical,
    IReadOnlyList<RemovalStageSnapshot> InternalSnapshots,
    RemovalStageExplanation? PrimaryExplanation = null)
{
    public bool IsActive => State == RemovalStageState.Running;
    public bool IsComplete => State == RemovalStageState.Completed;
}

/// <summary>
/// Maps every internal RemovalStage to exactly one of the four visible live
/// stages while leaving the internal engine checklist and diagnostics intact.
/// </summary>
public static class RemovalSummaryStages
{
    public static IReadOnlyList<RemovalSummaryStage> All { get; } = new[]
    {
        RemovalSummaryStage.AnalyzeProgram,
        RemovalSummaryStage.RemoveProgram,
        RemovalSummaryStage.ScanAndCleanLeftovers,
        RemovalSummaryStage.VerifyRemoval
    };

    public static IReadOnlyList<RemovalStage> InternalStages(RemovalSummaryStage stage) => stage switch
    {
        RemovalSummaryStage.AnalyzeProgram => new[] { RemovalStage.Analyzing },
        RemovalSummaryStage.RemoveProgram => new[] { RemovalStage.OfficialUninstaller, RemovalStage.DirectRemoval },
        RemovalSummaryStage.ScanAndCleanLeftovers => new[]
        {
            RemovalStage.ProgramFiles, RemovalStage.AppDataProgramData, RemovalStage.Registry,
            RemovalStage.ServicesAndTasks, RemovalStage.QuarantineOrDelete
        },
        _ => new[] { RemovalStage.Verification, RemovalStage.Completed }
    };

    public static RemovalSummaryStage StageFor(RemovalStage stage) => stage switch
    {
        RemovalStage.Analyzing => RemovalSummaryStage.AnalyzeProgram,
        RemovalStage.OfficialUninstaller or RemovalStage.DirectRemoval => RemovalSummaryStage.RemoveProgram,
        RemovalStage.Verification or RemovalStage.Completed => RemovalSummaryStage.VerifyRemoval,
        _ => RemovalSummaryStage.ScanAndCleanLeftovers
    };

    public static string Title(RemovalSummaryStage stage, bool arabic) => stage switch
    {
        RemovalSummaryStage.AnalyzeProgram => arabic ? "تحليل البرنامج" : "Analyze Program",
        RemovalSummaryStage.RemoveProgram => arabic ? "إزالة البرنامج" : "Remove Program",
        RemovalSummaryStage.ScanAndCleanLeftovers => arabic ? "فحص وتنظيف المخلفات" : "Scan & Clean Leftovers",
        _ => arabic ? "التحقق من الإزالة" : "Verify Removal"
    };

    public static string Description(RemovalSummaryStage stage, bool arabic) => stage switch
    {
        RemovalSummaryStage.AnalyzeProgram => arabic
            ? "تحديد التطبيق وطريقة إزالته وبيانات تثبيته وملكيته."
            : "Identifying the app, its removal method and installation details.",
        RemovalSummaryStage.RemoveProgram => arabic
            ? "تشغيل أداة الإزالة الرسمية أو الإزالة المباشرة المتحقق منها عند الاقتضاء."
            : "Running the official uninstaller or verified direct removal when applicable.",
        RemovalSummaryStage.ScanAndCleanLeftovers => arabic
            ? "فحص مخلفات البرنامج والتطبيق ثم حجر العناصر الآمنة المؤكدة."
            : "Checking program and app leftovers, then quarantining confirmed safe items.",
        _ => arabic
            ? "تأكيد النتيجة والإبلاغ عما تم التحقق منه أو بقي غير مفحوص."
            : "Confirming the result and reporting what was verified or remains unchecked."
    };

    public static string Glyph(RemovalStageState state) => state switch
    {
        RemovalStageState.Running => "●",
        RemovalStageState.Completed => "✓",
        RemovalStageState.Incomplete or RemovalStageState.Partial => "!",
        RemovalStageState.Failed => "✕",
        RemovalStageState.Skipped => "–",
        RemovalStageState.SkippedSafely => "◇",
        RemovalStageState.NotRequired => "∅",
        RemovalStageState.NotCompleted => "◌",
        RemovalStageState.Unsupported => "⊘",
        _ => "○"
    };

    public static string OutcomeLabel(BatchItemOutcome outcome, bool arabic) => outcome switch
    {
        BatchItemOutcome.Succeeded => arabic ? "نجحت" : "Succeeded",
        BatchItemOutcome.Manual => arabic ? "اكتملت جزئياً — يلزم إجراء يدوي" : "Partially completed — manual action needed",
        BatchItemOutcome.Skipped => arabic ? "تم تخطي البرنامج" : "Skipped",
        _ => arabic ? "فشلت" : "Failed"
    };

    public static RemovalStageState AggregateState(RemovalSummaryStage stage,
        IReadOnlyDictionary<RemovalStage, RemovalStageSnapshot> snapshots)
    {
        var internals = InternalStages(stage);
        IReadOnlyList<RemovalStage> required = internals;
        if (stage == RemovalSummaryStage.RemoveProgram)
        {
            // The two removal methods are alternative routes. Only a route
            // that actually reported work is required; an unreported sibling
            // must never keep a completed remover stage spinning forever.
            var used = internals.Where(name => snapshots.TryGetValue(name, out var snap) &&
                snap.State is not (RemovalStageState.Pending or RemovalStageState.Skipped)).ToArray();
            if (used.Length == 1) required = used;
        }
        var reported = required.Where(snapshots.ContainsKey).Select(name => snapshots[name]).ToArray();
        if (reported.Length == 0) return RemovalStageState.Pending;
        if (reported.Any(s => s.State == RemovalStageState.Failed)) return RemovalStageState.Failed;
        if (reported.Any(s => s.State == RemovalStageState.Running)) return RemovalStageState.Running;
        if (reported.Any(s => s.State == RemovalStageState.Pending))
            return reported.Length < required.Count ? RemovalStageState.Pending : RemovalStageState.Running;
        if (reported.Length < required.Count) return RemovalStageState.Running;
        if (!reported.All(s => RemovalStageStateInfo.IsTerminal(s.State))) return RemovalStageState.Running;
        if (reported.Any(s => s.State is RemovalStageState.Incomplete or RemovalStageState.Partial
                or RemovalStageState.NotCompleted))
            return RemovalStageState.Partial;
        bool hasCompleted = reported.Any(s => s.State == RemovalStageState.Completed);
        bool hasUnsupported = reported.Any(s => s.State == RemovalStageState.Unsupported);
        bool hasSkipped = reported.Any(s => s.State == RemovalStageState.Skipped);
        bool hasSafelySkipped = reported.Any(s => s.State == RemovalStageState.SkippedSafely);
        bool hasNotRequired = reported.Any(s => s.State == RemovalStageState.NotRequired);
        if (hasUnsupported)
        {
            // Unsupported work is terminal and explained, but it is not a
            // completed scope and must never get success styling.
            if (hasCompleted) return RemovalStageState.Partial;
            if (reported.All(s => s.State == RemovalStageState.Unsupported)) return RemovalStageState.Unsupported;
            if (hasSafelySkipped) return RemovalStageState.SkippedSafely;
            if (hasSkipped) return RemovalStageState.Skipped;
            if (hasNotRequired) return RemovalStageState.NotRequired;
            return RemovalStageState.Unsupported;
        }
        if (hasCompleted) return RemovalStageState.Completed;
        if (reported.All(s => s.State == RemovalStageState.NotRequired)) return RemovalStageState.NotRequired;
        if (hasSafelySkipped && !hasSkipped) return RemovalStageState.SkippedSafely;
        if (hasSkipped) return RemovalStageState.Skipped;
        if (hasNotRequired) return RemovalStageState.NotRequired;
        return RemovalStageState.Skipped;
    }

    public static RemovalVisibleStageView BuildView(RemovalSummaryStage stage,
        IReadOnlyDictionary<RemovalStage, RemovalStageSnapshot> snapshots, bool arabic)
    {
        var internals = InternalStages(stage);
        var reported = internals.Where(snapshots.ContainsKey).Select(name => snapshots[name]).ToArray();
        var state = AggregateState(stage, snapshots);
        var warnings = reported
            .Where(snapshot => snapshot.State is RemovalStageState.Unsupported or RemovalStageState.Skipped
                or RemovalStageState.Incomplete or RemovalStageState.Partial or RemovalStageState.Failed
                or RemovalStageState.NotCompleted)
            .OrderBy(snapshot => WarningRank(snapshot.State))
            .Select(snapshot => WarningNote(snapshot, arabic))
            .Where(text => !string.IsNullOrWhiteSpace(text))
            .ToArray();
        var notes = reported
            .Where(snapshot => snapshot.State is RemovalStageState.SkippedSafely or RemovalStageState.NotRequired)
            .Select(snapshot => Note(snapshot, arabic))
            .Where(text => !string.IsNullOrWhiteSpace(text))
            .ToArray();
        var messageLines = new List<string>();
        if (state == RemovalStageState.Running)
        {
            var active = reported.LastOrDefault(snapshot => snapshot.State == RemovalStageState.Running);
            if (active != null)
            {
                string stepTitle = RemovalStageText.Title(active.Stage, arabic);
                messageLines.Add(arabic ? "الخطوة الحالية: " + stepTitle : "Current step: " + stepTitle);
            }
        }
        if (warnings.Length > 0)
        {
            messageLines.AddRange(warnings.Take(2).Select(line => "• " + line));
            if (warnings.Length > 2)
                messageLines.Add(arabic
                    ? $"• {warnings.Length - 2} تنبيهات أخرى في التفاصيل التقنية"
                    : $"• {warnings.Length - 2} more warning(s) in technical details");
        }
        if (notes.Length > 0 && messageLines.Count < 3)
            messageLines.Add("• " + notes[0] + (notes.Length > 1
                ? (arabic ? $" (+{notes.Length - 1} في التفاصيل التقنية)" : $" (+{notes.Length - 1} more in technical details)")
                : ""));
        var technical = BuildTechnical(internals, snapshots, arabic);
        var primary = reported.FirstOrDefault(snapshot => snapshot.Explanation != null)?.Explanation;
        return new RemovalVisibleStageView(
            stage,
            state,
            Glyph(state),
            Title(stage, arabic),
            Description(stage, arabic),
            RemovalStageText.State(state, arabic),
            string.Join("\n", messageLines),
            CounterLine(reported, arabic),
            technical,
            warnings.Length > 0,
            reported.Length > 0,
            reported,
            primary);
    }

    public static string CounterLine(IEnumerable<RemovalStageSnapshot> snapshots, bool arabic)
    {
        long examined = 0, found = 0, processed = 0, errors = 0, warnings = 0;
        foreach (var snapshot in snapshots)
        {
            examined += snapshot.Examined;
            found += snapshot.Found;
            processed += snapshot.Processed;
            errors += snapshot.Errors;
            warnings += snapshot.Warnings;
        }
        if (examined == 0 && found == 0 && processed == 0 && errors == 0 && warnings == 0) return "";
        static string N(long value) => DisplayFormat.Isolate(DisplayFormat.Number(value));
        return arabic
            ? $"فُحص {N(examined)} · وُجد {N(found)} · عُولج {N(processed)} · أخطاء {N(errors)} · تحذيرات {N(warnings)}"
            : $"examined {N(examined)} · found {N(found)} · processed {N(processed)} · errors {N(errors)} · warnings {N(warnings)}";
    }

    private static string WarningNote(RemovalStageSnapshot snapshot, bool arabic)
    {
        string title = RemovalStageText.Title(snapshot.Stage, arabic);
        if (snapshot.State == RemovalStageState.Unsupported)
        {
            string detail = snapshot.Stage == RemovalStage.ServicesAndTasks
                ? (arabic ? "الخدمات والمهام المجدولة غير مدعومة في هذا الإصدار." : "services and scheduled tasks are not supported in this build.")
                : (arabic ? "غير مدعوم في هذا الإصدار." : "not supported in this build.");
            return $"{title}: {detail}";
        }
        if (snapshot.State == RemovalStageState.Skipped)
            return arabic
                ? $"{title}: تم تخطيها لطريقة الإزالة هذه."
                : $"{title}: skipped for this removal route.";
        string why = snapshot.Explanation?.Why.For(arabic) ?? "";
        if (string.IsNullOrWhiteSpace(why)) why = arabic ? "لم تكتمل كما هو متوقع." : snapshot.Message ?? "";
        if (string.IsNullOrWhiteSpace(why)) why = arabic ? "لم تكتمل كما هو متوقع." : "did not complete as expected.";
        return $"{title} ({RemovalStageText.State(snapshot.State, arabic)}): {why}";
    }

    private static int WarningRank(RemovalStageState state) => state switch
    {
        RemovalStageState.Failed => 0,
        RemovalStageState.Partial or RemovalStageState.Incomplete or RemovalStageState.NotCompleted => 1,
        RemovalStageState.Unsupported => 2,
        _ => 3
    };

    private static string Note(RemovalStageSnapshot snapshot, bool arabic)
    {
        string title = RemovalStageText.Title(snapshot.Stage, arabic);
        string why = snapshot.Explanation?.Why.For(arabic) ?? "";
        if (string.IsNullOrWhiteSpace(why)) why = snapshot.Message ?? "";
        if (string.IsNullOrWhiteSpace(why))
            return title + (arabic ? ": تم تخطيها بأمان." : ": safely skipped.");
        return title + (arabic ? ": " : ": ") + why;
    }

    private static string BuildTechnical(IReadOnlyList<RemovalStage> internals,
        IReadOnlyDictionary<RemovalStage, RemovalStageSnapshot> snapshots, bool arabic)
    {
        var lines = new List<string>();
        foreach (var internalStage in internals)
        {
            if (!snapshots.TryGetValue(internalStage, out var snapshot))
            {
                lines.Add("• " + RemovalStageText.Title(internalStage, arabic) + " — " +
                    RemovalStageText.State(RemovalStageState.Pending, arabic));
                continue;
            }
            string head = "• " + RemovalStageText.Title(snapshot.Stage, arabic) + " — " +
                RemovalStageText.State(snapshot.State, arabic);
            string counts = RemovalStageText.Counts(snapshot, arabic);
            if (counts.Length > 0) head += " (" + counts + ")";
            lines.Add(head);
            if (!string.IsNullOrWhiteSpace(snapshot.Message)) lines.Add("  " + snapshot.Message);
            if (snapshot.Explanation == null) continue;
            lines.Add("  " + (arabic ? "السبب: " : "Why: ") + snapshot.Explanation.Why.For(arabic));
            lines.Add("  " + (arabic ? "المتحقق منه: " : "Verified: ") + snapshot.Explanation.Verified.For(arabic));
            lines.Add("  " + (arabic ? "غير المفحوص: " : "Not checked: ") + snapshot.Explanation.Unchecked.For(arabic));
            string details = snapshot.Explanation.Technical?.For(arabic) ?? "";
            if (!string.IsNullOrWhiteSpace(details))
                lines.Add("  " + (arabic ? "تفاصيل: " : "Details: ") + details);
        }
        return string.Join("\n", lines);
    }
}
