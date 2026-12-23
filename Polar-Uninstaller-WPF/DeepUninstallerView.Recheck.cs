using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using PolarUninstallerWpf.Services;

namespace PolarUninstallerWpf;

public partial class DeepUninstallerView
{
    private sealed record RemovalRecheckContext(
        InstalledProgram Program,
        UninstallSnapshot? Snapshot,
        bool StoreRoute,
        IReadOnlyList<RemovalStageSnapshot> Baseline,
        BatchItemOutcome Outcome,
        string? Detail,
        bool RemovalVerified,
        DeepLeftoverResult? Leftover,
        UninstallReport? Report,
        string? VerificationDetail,
        string? VerificationDetailEnglish,
        string? VerificationDetailArabic,
        int QuarantinedItems);

    private sealed record DirectRecheckRetry(
        bool Attempted,
        bool Gone,
        string? BlockerEn,
        string? BlockerAr,
        IReadOnlyList<InstalledProgram>? Inventory);

    private readonly Dictionary<string,RemovalRecheckContext> recheckContexts=new(StringComparer.OrdinalIgnoreCase);

    private static readonly RemovalStage[] RecheckComputedStages=
    {
        RemovalStage.ProgramFiles,RemovalStage.AppDataProgramData,RemovalStage.Registry,
        RemovalStage.ServicesAndTasks,RemovalStage.QuarantineOrDelete,RemovalStage.Verification,
        RemovalStage.Completed
    };

    private bool CanRecheckProgram(string programName)
    {
        if(!recheckContexts.TryGetValue(programName,out var context))return false;
        if(context.Snapshot==null&&!context.StoreRoute)return false;
        return !busy&&!batchActive&&monitorCancellation==null;
    }

    /// <summary>Re-runs the required removal checks for one finished program in
    /// its live window. The real current state is re-confirmed first; running
    /// processes that block the checks are closed, an incomplete Store package
    /// removal or verified direct-removal pass is retried safely, and eligible
    /// leftovers are re-scanned and cleaned. Any remaining user-caused blocker
    /// is reported with an explicit action the user can take.</summary>
    private async Task<OperationRecheckUpdate?> RecheckProgramChecksAsync(string programName)
    {
        if(!CanRecheckProgram(programName)||!recheckContexts.TryGetValue(programName,out var context))return null;
        if(!Operation.Wait(0))return null;
        using var cts=CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token);
        busy=true;directCancellation=cts;SetRemovalControl(true);UpdateActions();
        try
        {
            activity.WriteBilingual("INFO","Re-running unfinished removal checks: "+programName,
                "جارٍ إعادة تشغيل فحوص الإزالة غير المكتملة: "+programName);
            var current=await ReadRemovalInventoryAsync(cts.Token);
            var reporter=new RemovalOperationReporter(context.Program.Name);
            if(context.StoreRoute)
            {
                SeedRecheckBaseline(reporter,context.Baseline,context.Outcome,includeComputed:false);
                var storeUpdate=await RecheckStoreRouteAsync(context,current,reporter,cts.Token);
                cts.Token.ThrowIfCancellationRequested();
                return storeUpdate;
            }
            if(context.Snapshot==null)return null;

            // A process inside the verified installation folder prevents both
            // the removal verification and the leftover scan from finishing.
            // Closing it is safe for a finished operation's re-check and is
            // attempted before reporting a blocker back to the user.
            var closed=await CloseRecheckProcessesAsync(context.Program,cts.Token);
            foreach(string note in closed)
                activity.Write(note.StartsWith("Closed ",StringComparison.Ordinal)?"INFO":"WARNING",note);

            // Re-confirm the removal from the real captured identity before any
            // leftover scan or cleanup is allowed to claim the program is gone.
            var assessment=await AssessRecheckStateAsync(context,current,cts.Token);
            if(!assessment.Gone)
            {
                SeedRecheckBaseline(reporter,context.Baseline,context.Outcome,includeComputed:true);
                var retry=await TryRetryDirectRemovalAsync(context,current,reporter,cts.Token);
                cts.Token.ThrowIfCancellationRequested();
                if(retry.Attempted)
                {
                    if(retry.Gone)
                    {
                        MarkRemovalStagesComplete(reporter);
                        var refreshed=retry.Inventory??current;
                        // Same unified cleanup engine and depth as the normal path.
                        var retryReview=await CleanVerifiedLeftoversAsync(context.Snapshot,refreshed,cts.Token,reporter,reportVerification:false);
                        cts.Token.ThrowIfCancellationRequested();
                        var retried=FinishRecheck(context with{RemovalVerified=true},reporter,retryReview,true,null);
                        cts.Token.ThrowIfCancellationRequested();
                        return retried;
                    }
                    var stillPresent=FinishRecheck(context with{RemovalVerified=false},reporter,null,false,
                        retry.BlockerEn??assessment.ReasonEn,retry.BlockerAr??assessment.ReasonAr);
                    cts.Token.ThrowIfCancellationRequested();
                    return stillPresent;
                }
                var notVerified=FinishRecheck(context with{RemovalVerified=false},reporter,null,false,
                    assessment.ReasonEn,assessment.ReasonAr);
                cts.Token.ThrowIfCancellationRequested();
                return notVerified;
            }
            SeedRecheckBaseline(reporter,context.Baseline,context.Outcome,includeComputed:false);
            MarkRemovalStagesComplete(reporter);
            var review=await CleanVerifiedLeftoversAsync(context.Snapshot,current,cts.Token,reporter,reportVerification:false);
            cts.Token.ThrowIfCancellationRequested();
            var finished=FinishRecheck(context with{RemovalVerified=true},reporter,review,true,null);
            cts.Token.ThrowIfCancellationRequested();
            return finished;
        }
        catch(OperationCanceledException)
        {
            activity.WriteBilingual("WARNING","Re-running the checks was cancelled.","أُلغيت إعادة تشغيل الفحوص.");
            return null;
        }
        catch(Exception ex) when(RemovalEngine.IsItemError(ex)||ex is Win32Exception)
        {
            CrashDiagnostics.Record("Re-run removal checks",ex);
            activity.WriteBilingual("WARNING","Re-running the checks could not finish: "+ex.GetType().Name,
                "تعذر إكمال إعادة تشغيل الفحوص: "+ex.GetType().Name);
            return null;
        }
        finally
        {
            directCancellation=null;busy=false;SetRemovalControl(false);UpdateActions();Operation.Release();
        }
    }

    private async Task<(bool Gone, string ReasonEn, string ReasonAr, RemovalProbe Probe)> AssessRecheckStateAsync(
        RemovalRecheckContext context,IReadOnlyList<InstalledProgram> current,CancellationToken token)
    {
        var verification=UninstallVerificationService.Assess(context.Program,current);
        bool executable=UninstallVerificationService.AnyExecutablePresent(context.Snapshot!.Executables);
        var probe=await Task.Run(()=>UninstallMonitorService.Probe(context.Program,context.Snapshot),token);
        bool gone=!verification.Incomplete&&probe.Confirmed&&!executable;
        if(!gone&&!verification.Incomplete&&!executable&&!verification.Registered&&
            !probe.LauncherRecordPresent&&!probe.MainExecutablePresent&&!probe.AwaitingSteamPayload&&!probe.SteamPayloadTimedOut)
        {
            // The registration and captured executable are gone; a remaining
            // folder is leftover content for the verified scan below.
            gone=true;
        }
        if(gone)return (true,"","",probe);
        bool gameManaged=!string.IsNullOrWhiteSpace(context.Program.Identifier)||
            LauncherRemovalCoordinator.Supports(context.Program);
        if(verification.Incomplete)
            return (false,
                "The game or application installation state could not be read completely (access denied or unreadable folder).",
                "تعذرت قراءة حالة تثبيت اللعبة أو التطبيق بالكامل (رُفض الوصول أو تعذر قراءة المجلد).",probe);
        string reason=gameManaged
            ? "The game is still registered, or its installation folder or executable still appears present."
            : "The installation or its executable still appears present.";
        string reasonAr=gameManaged
            ? "ما زالت اللعبة مسجلة، أو يبدو مجلد تثبيتها أو ملفها التنفيذي موجودًا."
            : "ما زال تسجيل التثبيت أو ملفه التنفيذي أو مجلد التثبيت يبدو موجودًا.";
        return (false,reason,reasonAr,probe);
    }

    /// <summary>Closes only processes whose live executable is inside the
    /// exact verified installation folder. Each PID is re-validated before it
    /// is closed and the process is closed gracefully before a forced stop.</summary>
    private async Task<IReadOnlyList<string>> CloseRecheckProcessesAsync(InstalledProgram program,CancellationToken token)
    {
        var messages=new List<string>();
        // Games and launcher-managed titles are never force-closed: their own
        // launcher/save operation owns the lifecycle, and the user is told to
        // close them. Store packages have their own verified close path.
        if(!string.IsNullOrWhiteSpace(program.Identifier)||program.RequiresOfficialRemoval||
            StorePackageService.IsStorePackage(program)||RiotGameService.IsProtectedComponent(program)||
            LauncherRemovalCoordinator.Supports(program))
            return messages;
        string root=InventoryMerger.NormalizePath(program.Location??"");
        if(root.Length==0)return messages;
        try{DirectRemovalService.ValidateRoot(root);}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or System.Security.SecurityException
            or ArgumentException or NotSupportedException){return messages;}
        var running=await Task.Run(()=>DirectRemovalService.RunningProcesses(root),token);
        if(running.Count==0)return messages;
        activity.WriteBilingual("INFO",
            "Re-run checks: closing running process(es) blocking the program: "+string.Join(", ",running),
            "إعادة تشغيل الفحوص: جارٍ إغلاق عمليات البرنامج التي تعيقه: "+string.Join(", ",running));
        string prefix=root.TrimEnd('\\')+"\\";
        foreach(string entry in running)
        {
            token.ThrowIfCancellationRequested();
            int start=entry.LastIndexOf('(');
            if(start<0||!int.TryParse(entry[(start+1)..].TrimEnd(')'),out int pid))continue;
            try
            {
                using var process=Process.GetProcessById(pid);
                if(process.HasExited)continue;
                // Re-check the live image path; a stale PID/name is not authority.
                string? image=process.MainModule?.FileName;
                if(image==null||!image.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))continue;
                bool closed=false;
                try
                {
                    if(process.CloseMainWindow())
                    {
                        using var wait=CancellationTokenSource.CreateLinkedTokenSource(token);
                        wait.CancelAfter(TimeSpan.FromSeconds(2));
                        try{await process.WaitForExitAsync(wait.Token);closed=process.HasExited;}
                        catch(OperationCanceledException)when(!token.IsCancellationRequested){ }
                    }
                    if(!closed&&!process.HasExited)
                    {
                        process.Kill();
                        await process.WaitForExitAsync(token);
                        closed=true;
                    }
                }
                catch(Exception ex)when(ex is Win32Exception or InvalidOperationException or NotSupportedException)
                {
                    messages.Add("Could not close running process: "+entry);
                }
                if(closed)messages.Add("Closed running process: "+entry);
            }
            catch(ArgumentException){ }
            catch(Exception ex)when(ex is Win32Exception or InvalidOperationException or NotSupportedException)
            {
                messages.Add("Could not close running process: "+entry);
            }
        }
        return messages;
    }

    /// <summary>Retries the same verified direct-removal engine when the
    /// original direct route failed or left items behind. Games, Store
    /// packages, official-uninstaller routes, Riot protected components and
    /// unapproved programs are never retried here.</summary>
    private async Task<DirectRecheckRetry> TryRetryDirectRemovalAsync(RemovalRecheckContext context,
        IReadOnlyList<InstalledProgram> current,RemovalOperationReporter reporter,CancellationToken token)
    {
        if(context.Snapshot==null)return new(false,false,null,null,null);
        var program=context.Program;
        if(string.IsNullOrWhiteSpace(program.Location)||!string.IsNullOrWhiteSpace(program.Identifier)||
            program.RequiresOfficialRemoval||StorePackageService.IsStorePackage(program)||
            RiotGameService.IsProtectedComponent(program))
            return new(false,false,null,null,null);
        var direct=context.Baseline.FirstOrDefault(snapshot=>snapshot.Stage==RemovalStage.DirectRemoval);
        var official=context.Baseline.FirstOrDefault(snapshot=>snapshot.Stage==RemovalStage.OfficialUninstaller);
        bool directRoute=official is {State:RemovalStageState.Skipped}&&
            official.Message.Contains("direct",StringComparison.OrdinalIgnoreCase);
        bool directIncomplete=direct!=null&&!RecheckStageIsComplete(direct)&&
            direct.State is RemovalStageState.Failed or RemovalStageState.Incomplete or RemovalStageState.Partial
                or RemovalStageState.NotCompleted or RemovalStageState.Running or RemovalStageState.Pending;
        if(!directRoute&&!directIncomplete)return new(false,false,null,null,null);
        try
        {
            var decision=await Task.Run(()=>SmartUninstallSelectionService.Evaluate(program,current),token);
            if(!decision.DeepEnabled||decision.UsesOfficialUninstaller||decision.GamesEnabled)
                return new(false,false,null,null,null);
            SetStatus("Retrying the verified direct removal of the remaining items…",
                "جارٍ إعادة محاولة الإزالة المباشرة المتحقق منها للعناصر المتبقية…");
            activity.WriteBilingual("INFO",
                "Re-run checks: retrying the verified direct removal plan for the remaining items.",
                "إعادة تشغيل الفحوص: جارٍ إعادة محاولة خطة الإزالة المباشرة المتحقق منها للعناصر المتبقية.");
            var engine=new RemovalEngine(new SharedLeftoverScanner(quarantine:quarantine),quarantine);
            var plan=await engine.PlanAsync(context.Snapshot,current,true,token);
            long? known=ApplicationSizeService.TryGetCached(program.Location,out long? cached)&&cached is >0?cached:null;
            var capture=await history.CaptureAsync(program,token:token,knownSizeBytes:known);
            var progress=new Progress<string>(_=>{ });
            var pass=await engine.ExecuteAsync(plan,current,progress,token,reporter:reporter,deferVerificationTerminal:true);
            reporter.DiscardDeferredTerminal(RemovalStage.Verification);
            foreach(string message in pass.Cleanup.Messages)
                activity.Write(message.StartsWith("Removed",StringComparison.Ordinal)?"INFO":"WARNING",LocalizeRemovalMessage(message));
            var refreshed=await ReadRemovalInventoryAsync(token);
            var assessment=await AssessRecheckStateAsync(context,refreshed,token);
            if(assessment.Gone)
            {
                if(await history.RecordAsync(capture))
                {
                    RemoveFromSnapshot(program);
                    activity.Write("INFO","Added to recent uninstalls: "+program.Name);
                }
                return new(true,true,null,null,refreshed);
            }
            return new(true,false,assessment.ReasonEn,assessment.ReasonAr,refreshed);
        }
        catch(OperationCanceledException){throw;}
        catch(Exception ex) when(RemovalEngine.IsItemError(ex)||ex is Win32Exception)
        {
            string reason=RemovalEngine.Reason(ex);
            activity.WriteBilingual("WARNING","Re-run checks could not retry direct removal: "+reason,
                "تعذر على إعادة تشغيل الفحوص إعادة محاولة الإزالة المباشرة: "+reason);
            return new(true,false,"Retrying the verified direct removal failed: "+reason,
                "فشلت إعادة محاولة الإزالة المباشرة المتحقق منها: "+reason,null);
        }
    }

    private static void SeedRecheckBaseline(RemovalOperationReporter reporter,IReadOnlyList<RemovalStageSnapshot> baseline,
        BatchItemOutcome outcome,bool includeComputed)
    {
        foreach(var snap in baseline)
        {
            if(snap.Stage is RemovalStage.Verification or RemovalStage.Completed)continue;
            if(!includeComputed&&RecheckComputedStages.Contains(snap.Stage))continue;
            var state=snap.State;
            string message=snap.Message;
            if(!RemovalStageStateInfo.IsTerminal(state))
            {
                if(state==RemovalStageState.Running)
                {
                    state=outcome switch
                    {
                        BatchItemOutcome.Failed=>RemovalStageState.Failed,
                        BatchItemOutcome.Skipped=>RemovalStageState.Skipped,
                        _=>RemovalStageState.Incomplete
                    };
                    if(state is RemovalStageState.Failed or RemovalStageState.Incomplete)
                        message="Operation ended before this stage reported completion";
                    else if(string.IsNullOrWhiteSpace(message))
                        message="Stage was not reported before the operation ended";
                }
                else
                {
                    state=state==RemovalStageState.Pending?RemovalStageState.Skipped:RemovalStageState.Incomplete;
                    if(string.IsNullOrWhiteSpace(message))
                        message=state==RemovalStageState.Skipped
                            ? "Stage was not reported before the operation ended"
                            : "Operation ended before this stage reported completion";
                }
            }
            reporter.Report(snap.Stage,state,message,
                examined:snap.Examined,found:snap.Found,processed:snap.Processed,
                errors:snap.Errors,warnings:snap.Warnings,
                progressCurrent:snap.ProgressTotal>0?snap.ProgressCurrent:-1,
                progressTotal:snap.ProgressTotal,explanation:snap.Explanation);
        }
    }

    /// <summary>A re-check is allowed to close earlier removal-stage failures
    /// only after the real current state confirmed the program is gone.</summary>
    private static void MarkRemovalStagesComplete(RemovalOperationReporter reporter)
    {
        foreach(var stage in new[]{RemovalStage.OfficialUninstaller,RemovalStage.DirectRemoval})
        {
            var snap=reporter.Snapshot(stage);
            if(snap==null)continue;
            if(snap.State is RemovalStageState.Completed or RemovalStageState.Skipped
                or RemovalStageState.SkippedSafely or RemovalStageState.NotRequired or RemovalStageState.Unsupported)
                continue;
            reporter.Report(stage,RemovalStageState.Completed,
                stage==RemovalStage.OfficialUninstaller
                    ? "Re-check verified that the official removal is gone"
                    : "Re-check verified that the program is gone and no planned removal target remains",
                examined:1,found:1,processed:1);
        }
    }

    private static bool RecheckStageIsComplete(RemovalStageSnapshot snapshot) =>
        snapshot.State is RemovalStageState.Completed or RemovalStageState.Skipped
            or RemovalStageState.SkippedSafely or RemovalStageState.NotRequired
        || snapshot.Stage==RemovalStage.ServicesAndTasks&&snapshot.State==RemovalStageState.Unsupported;

    /// <summary>Explains, in both interface languages, what the user must do
    /// about a genuine blocker that the app cannot resolve on its own.</summary>
    private static (string English, string Arabic) RecheckUserGuidance(IEnumerable<string> reasons,
        DeepLeftoverResult? review, string? blocker = null)
    {
        string text=string.Join(" ",new[]{blocker??""}.Concat(reasons)
            .Concat(review?.PartialReasons??Array.Empty<string>())
            .Concat(review?.FailedPaths??Array.Empty<string>())
            .Concat(review?.Messages??Array.Empty<string>())).ToLowerInvariant();
        string failedPaths=review?.FailedPaths is {Count:>0} paths
            ? " ("+string.Join(", ",paths.Take(3))+")" : "";
        if(text.Contains("microsoft store",StringComparison.Ordinal)||
           text.Contains("remove-appxpackage",StringComparison.Ordinal)||
           text.Contains("package registration",StringComparison.Ordinal)||
           text.Contains("appx",StringComparison.Ordinal)||
           (text.Contains("package",StringComparison.Ordinal)&&text.Contains("still registered",StringComparison.Ordinal)))
            return ("Close the Microsoft Store app and any related app, then remove the package from Windows Settings > Apps (or re-run the removal). If Windows still blocks removal, run Polar Uninstaller as administrator, then press Re-run checks again.",
                "أغلق تطبيق Microsoft Store وأي تطبيق مرتبط به، ثم أزل الحزمة من إعدادات Windows > التطبيقات (أو أعد محاولة الإزالة). إذا كانت Windows ما زالت تمنع الإزالة فشغّل Polar Uninstaller كمسؤول ثم اضغط إعادة تشغيل الفحوص مرة أخرى.");
        if(text.Contains("running process",StringComparison.Ordinal)||
           text.Contains("still running",StringComparison.Ordinal)||
           text.Contains("close the running",StringComparison.Ordinal)||
           text.Contains("locked by a process",StringComparison.Ordinal)||
           text.StartsWith("locked by",StringComparison.Ordinal)||
           text.Contains(" locked by",StringComparison.Ordinal)||
           text.Contains("is locked",StringComparison.Ordinal)||
           text.Contains("are locked",StringComparison.Ordinal)||
           text.Contains("was locked",StringComparison.Ordinal)||
           text.Contains("were locked",StringComparison.Ordinal)||
           text.Contains("file lock",StringComparison.Ordinal)||
           text.Contains(" lock ",StringComparison.Ordinal)||
           text.Contains("in use",StringComparison.Ordinal))
            return ("Close the application named in the report (and any related background process) from Task Manager or its tray icon, wait a moment, then press Re-run checks again.",
                "أغلق التطبيق المذكور في التقرير (وأي عملية خلفية مرتبطة به) من إدارة المهام أو من أيقونته في شريط النظام، وانتظر لحظة ثم اضغط إعادة تشغيل الفحوص مرة أخرى.");
        if(text.Contains("other windows user",StringComparison.Ordinal)||
           text.Contains("another windows user",StringComparison.Ordinal)||
           text.Contains("other user profile",StringComparison.Ordinal)||
           text.Contains("other profile",StringComparison.Ordinal))
            return ("The reported data belongs to another Windows user profile and is never removed automatically. Sign in to that Windows account to check or remove that app's data there, then press Re-run checks again.",
                "البيانات المذكورة تعود إلى ملف تعريف مستخدم Windows آخر ولا تُزال تلقائيًا أبدًا. سجّل الدخول إلى حساب Windows ذلك لفحص بيانات التطبيق هناك أو إزالتها، ثم اضغط إعادة تشغيل الفحوص.");
        if(text.Contains("another installed application",StringComparison.Ordinal)||
           text.Contains("another application",StringComparison.Ordinal)||
           text.Contains("shared",StringComparison.Ordinal)||
           text.Contains("protected",StringComparison.Ordinal))
            return ("The reported item belongs to another installed application, a shared location or a protected component and is intentionally preserved. Remove it through its own application if needed; Polar will not delete it automatically.",
                "العنصر المذكور يخص تطبيقًا آخر مثبتًا أو موقعًا مشتركًا أو مكوّنًا محميًا؛ لذلك يُحفظ عمدًا. أزله من خلال تطبيقه الخاص إذا لزم؛ فلن يحذفه Polar تلقائيًا.");
        if(text.Contains("limit",StringComparison.Ordinal)||
           (text.Contains("hash",StringComparison.Ordinal)&&text.Contains("larger",StringComparison.Ordinal)))
            return ("The scan reached this build's safety limit for a very large folder or file. Every readable item within the limit was handled; review the reported folder manually if you need the remaining items checked.",
                "وصل الفحص إلى حد الأمان في هذا الإصدار بسبب مجلد أو ملف كبير جدًا. عُولجت كل العناصر القابلة للقراءة ضمن الحد؛ راجع المجلد المذكور يدويًا إذا أردت فحص العناصر المتبقية.");
        if(text.Contains("access denied",StringComparison.Ordinal)||
           text.Contains("access is denied",StringComparison.Ordinal)||
           text.Contains("permission",StringComparison.Ordinal)||
           text.Contains("administrator",StringComparison.Ordinal)||
           text.Contains("unauthorized",StringComparison.Ordinal)||
           text.Contains("could not be read",StringComparison.Ordinal)||
           text.Contains("could not be cleaned",StringComparison.Ordinal)||
           text.Contains("failed",StringComparison.Ordinal))
            return ("Close any app using the reported files"+failedPaths+", then run Polar Uninstaller as administrator (right-click > Run as administrator) and press Re-run checks again.",
                "أغلق أي تطبيق يستخدم الملفات المذكورة"+failedPaths+"، ثم شغّل Polar Uninstaller كمسؤول (انقر بزر الماوس الأيمن > تشغيل كمسؤول) واضغط إعادة تشغيل الفحوص مرة أخرى.");
        if(text.Contains("game",StringComparison.Ordinal)||
           text.Contains("launcher",StringComparison.Ordinal))
            return ("Close the game and its launcher completely (including the tray icon), then press Re-run checks again. If the game is still listed in the launcher or Windows Settings, finish its uninstall there first.",
                "أغلق اللعبة واللانشر بالكامل (بما في ذلك أيقونته في شريط النظام)، ثم اضغط إعادة تشغيل الفحوص مرة أخرى. إذا كانت اللعبة ما زالت مدرجة في اللانشر أو إعدادات Windows فأكمل إزالتها من هناك أولًا.");
        return ("Close the program and any related processes, then press Re-run checks again. If it is still listed in Windows Settings > Apps, finish its uninstall there first; run Polar Uninstaller as administrator if access is denied.",
            "أغلق البرنامج وأي عمليات مرتبطة به، ثم اضغط إعادة تشغيل الفحوص مرة أخرى. إذا كان ما زال مدرجًا في إعدادات Windows > التطبيقات فأكمل إزالته من هناك أولًا؛ وشغّل Polar Uninstaller كمسؤول إذا رُفض الوصول.");
    }

    private OperationRecheckUpdate? FinishRecheck(RemovalRecheckContext context,RemovalOperationReporter reporter,
        DeepLeftoverResult? review,bool removalVerified,string? unconfirmedReason,string? unconfirmedReasonArabic=null)
    {
        // QuarantineOrDelete is reported as a deferred real terminal result by
        // the shared cleanup path; publish it before compiling the checklist.
        // A deferred verification from a retry pass must not overwrite the
        // freshly compiled verification result below.
        reporter.DiscardDeferredTerminal(RemovalStage.Verification);
        reporter.FlushDeferredTerminal(RemovalStage.QuarantineOrDelete);
        var snapshots=reporter.Snapshots().ToDictionary(snapshot=>snapshot.Stage);
        var required=new[]
        {
            RemovalStage.ProgramFiles,RemovalStage.AppDataProgramData,RemovalStage.Registry,
            RemovalStage.QuarantineOrDelete
        };
        var reasons=new List<string>();
        if(!removalVerified)
            reasons.Add(string.IsNullOrWhiteSpace(unconfirmedReason)
                ? "Removal is still not confirmed; the installation or its executable remains present."
                : unconfirmedReason!);
        foreach(var stage in required)
        {
            if(!snapshots.TryGetValue(stage,out var snap))
            {
                reasons.Add(RemovalStageText.Title(stage,false)+" did not report a result");
                continue;
            }
            if(!RecheckStageIsComplete(snap))
                reasons.Add(snap.Message.Length>0?snap.Message:RemovalStageText.Title(stage,false)+" did not complete");
            if(snap.Message.StartsWith("Deep leftover scan skipped",StringComparison.OrdinalIgnoreCase))
                reasons.Add(snap.Message);
        }
        foreach(var snap in snapshots.Values)
        {
            if(required.Contains(snap.Stage)||snap.Stage is RemovalStage.Completed or RemovalStage.ServicesAndTasks)continue;
            if(snap.State is RemovalStageState.Incomplete or RemovalStageState.Partial
                or RemovalStageState.Failed or RemovalStageState.NotCompleted)
                reasons.Add(snap.Message);
        }
        if(review?.Partial==true)reasons.AddRange(review.PartialReasons);
        if(review is { Failed: > 0 })
            reasons.Add($"{review.Failed} leftover item(s) could not be cleaned: {string.Join(" | ",review.FailedPaths.Take(3))}");
        reasons=reasons.Where(reason=>!string.IsNullOrWhiteSpace(reason)).Distinct(StringComparer.Ordinal).ToList();
        bool checksComplete=reasons.Count==0&&removalVerified;
        var guidance=RecheckUserGuidance(reasons,review,unconfirmedReason);
        string reasonArabic=string.IsNullOrWhiteSpace(unconfirmedReasonArabic)
            ? "لم يتم التحقق من الإزالة بعد؛ ما زال التثبيت أو ملفه التنفيذي يبدو موجودًا."
            : unconfirmedReasonArabic!;

        if(checksComplete)
            reporter.Report(RemovalStage.Verification,RemovalStageState.Completed,
                "Re-run leftover checks finished; removal remains verified",examined:1,processed:1);
        else if(removalVerified)
            reporter.Report(RemovalStage.Verification,RemovalStageState.Incomplete,
                "Re-run checks still left required checks incomplete: "+
                string.Join(" | ",reasons.Distinct(StringComparer.Ordinal).Take(3)),
                examined:1,errors:1,
                explanation:RemovalStageExplanationFactory.Partial("re-run of removal checks","إعادة تشغيل فحوص الإزالة",reasons,
                    "Everything readable was checked again and safe leftovers were handled; the removal itself remains verified.",
                    "أُعيد فحص كل ما يمكن قراءته وعُولجت البقايا الآمنة؛ وتبقى الإزالة نفسها متحققًا منها.",
                    "Still unchecked or uncleaned — what you need to do: "+guidance.English,
                    "ما زال غير مفحوص أو غير منظف — ما عليك فعله: "+guidance.Arabic));
        else
            reporter.Report(RemovalStage.Verification,RemovalStageState.Incomplete,
                "Removal was not verified; re-running checks could not confirm it",
                examined:1,errors:1,
                explanation:RemovalStageExplanationFactory.Create(
                    reasons.FirstOrDefault()??"The removal itself is still not confirmed, so leftover checks cannot confirm the program is gone.",
                    reasonArabic,
                    "The current installation state and the captured executable presence were re-checked; running processes were closed and a safe retry was attempted when applicable.",
                    "أُعيد فحص حالة التثبيت الحالية ووجود الملف التنفيذي الملتقط؛ وأُغلقت العمليات قيد التشغيل وأُعيدت المحاولة الآمنة عند الاقتضاء.",
                    "What you need to do: "+guidance.English,
                    "ما عليك فعله: "+guidance.Arabic,
                    string.IsNullOrWhiteSpace(unconfirmedReason)?null:unconfirmedReason));

        var outcome=checksComplete?BatchItemOutcome.Succeeded
            :removalVerified?BatchItemOutcome.Manual
            :context.Outcome==BatchItemOutcome.Failed?BatchItemOutcome.Failed:BatchItemOutcome.Manual;
        var report=context.Report;
        if(checksComplete&&report!=null&&report.Outcome is UninstallOutcome.VerificationIncomplete or UninstallOutcome.UninstallFailed)
            report=report with{Outcome=UninstallOutcome.SuccessfullyRemoved,RemainingPaths=Array.Empty<string>()};
        string? verificationEn=context.VerificationDetailEnglish;
        string? verificationAr=context.VerificationDetailArabic;
        if(removalVerified)
        {
            if(checksComplete)
            {
                verificationEn="Removal verified; all required checks completed within their reported scope.";
                verificationAr="تم التحقق من الإزالة؛ واكتملت جميع الفحوص المطلوبة ضمن نطاقها المذكور.";
            }
            else
            {
                verificationEn="Removal verified; some required checks still did not finish. "+guidance.English;
                verificationAr="تم التحقق من الإزالة؛ لكن بعض الفحوص المطلوبة ما زالت غير مكتملة. "+guidance.Arabic;
            }
        }
        else
        {
            verificationEn="Removal is still not confirmed after re-running the checks. "+guidance.English;
            verificationAr="لم يتم التحقق من الإزالة بعد إعادة تشغيل الفحوص. "+guidance.Arabic;
        }
        string? verificationDetail=arabic?(verificationAr??verificationEn):(verificationEn??verificationAr);
        string? liveDetail=removalVerified?null:context.Detail;
        int quarantined=context.QuarantinedItems+(review?.Quarantined??0);
        reporter.FinalizeLifecycle(outcome,liveDetail);
        var finalSnapshots=reporter.Snapshots();
        var summary=BuildFinalSummary(reporter,outcome,liveDetail,review,report,quarantined,
            verificationDetail,verificationEn,verificationAr,null);
        recheckContexts[context.Program.Name]=context with
        {
            Baseline=finalSnapshots,Outcome=outcome,Detail=liveDetail,RemovalVerified=removalVerified,
            Leftover=review??context.Leftover,Report=report,VerificationDetail=verificationDetail,
            VerificationDetailEnglish=verificationEn,VerificationDetailArabic=verificationAr,
            QuarantinedItems=quarantined
        };
        activity.WriteBilingual(checksComplete?"INFO":"WARNING",
            "Re-run checks finished for "+context.Program.Name+": "+(checksComplete?"all required checks completed.":"some required checks remain incomplete."),
            "انتهت إعادة تشغيل الفحوص لـ "+context.Program.Name+": "+(checksComplete?"اكتملت جميع الفحوص المطلوبة.":"بعض الفحوص المطلوبة ما زالت غير مكتملة."));
        return new OperationRecheckUpdate(context.Program.Name,finalSnapshots,outcome,liveDetail,summary);
    }

    private static bool StorePackageStillRegistered(InstalledProgram program,IReadOnlyList<InstalledProgram> current)
    {
        if(StorePackageService.IsStorePackage(program))
        {
            var members=program.StorePackages.Count>0
                ? program.StorePackages
                : new[]{new StorePackageMember(program.PackageFullName,program.Location)};
            foreach(var member in members)
            {
                string? root=string.IsNullOrWhiteSpace(member.Location)?null:member.Location;
                if(!string.IsNullOrWhiteSpace(member.FullName)&&StorePackageService.IsPackageRegistered(member.FullName,root))
                    return true;
            }
        }
        return current.Any(item=>StorePackageService.IsStorePackage(item)&&
            (string.Equals(item.Identifier,program.Identifier,StringComparison.OrdinalIgnoreCase)||
             string.Equals(item.Name,program.Name,StringComparison.OrdinalIgnoreCase)));
    }

    private static (bool Checked, bool Registered) CheckStorePackageRegistry(InstalledProgram program)
    {
        if(!StorePackageService.IsStorePackage(program))return (false,false);
        var members=program.StorePackages.Count>0
            ? program.StorePackages
            : new[]{new StorePackageMember(program.PackageFullName,program.Location)};
        bool checkedAny=false;
        foreach(var member in members)
        {
            if(string.IsNullOrWhiteSpace(member.FullName))continue;
            checkedAny=true;
            string? root=string.IsNullOrWhiteSpace(member.Location)?null:member.Location;
            if(StorePackageService.IsPackageRegistered(member.FullName,root))return (true,true);
        }
        return (checkedAny,false);
    }

    private async Task<OperationRecheckUpdate?> RecheckStoreRouteAsync(RemovalRecheckContext context,
        IReadOnlyList<InstalledProgram> current,RemovalOperationReporter reporter,CancellationToken token)
    {
        var program=current.FirstOrDefault(item=>StorePackageService.IsStorePackage(item)&&
            (string.Equals(item.Identifier,context.Program.Identifier,StringComparison.OrdinalIgnoreCase)||
             string.Equals(item.Name,context.Program.Name,StringComparison.OrdinalIgnoreCase)));
        bool stillRegistered=StorePackageStillRegistered(context.Program,current);
        if(stillRegistered)
        {
            // Resolve the incomplete removal first: close the exact package's
            // running app and retry Remove-AppxPackage for the current user.
            string? retryProblemEn=null,retryProblemAr=null;
            UninstallHistoryCapture? capture=null;
            bool retrySucceeded=false;
            var live=program??(StorePackageService.IsStorePackage(context.Program)?context.Program:null);
            if(live!=null)
            {
                try
                {
                    var running=await Task.Run(()=>StorePackageService.FindRunningProcesses(live),token);
                    if(running.Count>0)
                    {
                        SetStatus("Closing the running Store app to resolve the incomplete removal…",
                            "جارٍ إغلاق تطبيق Store قيد التشغيل لمعالجة الإزالة غير المكتملة…");
                        string names=string.Join(", ",running.Select(item=>item.Name).Distinct(StringComparer.OrdinalIgnoreCase));
                        activity.WriteBilingual("INFO","Re-run checks: closing running Store app process(es): "+names,
                            "إعادة تشغيل الفحوص: جارٍ إغلاق عمليات تطبيق Store قيد التشغيل: "+names);
                        var closed=await StorePackageService.CloseRunningProcessesAsync(live,running,token);
                        foreach(string note in closed)
                            activity.Write(note.StartsWith("Closed ",StringComparison.Ordinal)?"INFO":"WARNING",note);
                        var stillRunning=await Task.Run(()=>StorePackageService.FindRunningProcesses(live),token);
                        if(stillRunning.Count>0)
                        {
                            names=string.Join(", ",stillRunning.Select(item=>item.Name).Distinct(StringComparer.OrdinalIgnoreCase));
                            retryProblemEn="The running app process is still open ("+names+") and Windows cannot remove the package while it is running.";
                            retryProblemAr="ما زالت عملية التطبيق مفتوحة ("+names+") ولا تستطيع Windows إزالة الحزمة أثناء تشغيلها.";
                        }
                    }
                    if(retryProblemEn==null)
                    {
                        SetStatus("Retrying Microsoft Store package removal…","جارٍ إعادة محاولة إزالة حزمة Microsoft Store…");
                        activity.WriteBilingual("INFO","Re-run checks: retrying the exact Microsoft Store package removal for "+live.Name+".",
                            "إعادة تشغيل الفحوص: جارٍ إعادة محاولة إزالة حزمة Microsoft Store المطابقة لـ"+live.Name+".");
                        capture=await history.CaptureAsync(live,token:token);
                        RemovalRouteReports.StoreStarted(reporter);
                        var progress=new Progress<string>(name=>SetStatus(lang=>
                            BidiText.Localize(lang,"Retrying Microsoft Store package removal: ","جارٍ إعادة محاولة إزالة حزمة Microsoft Store: ")+
                            DisplayFormat.Directional(name,lang)));
                        var retry=await StorePackageService.RemoveAsync(live,current,progress,token);
                        foreach(string message in retry.Messages)
                            activity.Write(retry.Removed?"INFO":"WARNING",message);
                        if(retry.Removed)
                        {
                            retrySucceeded=true;
                            if(capture!=null&&await history.RecordAsync(capture))
                            {
                                RemoveFromSnapshot(live);
                                activity.Write("INFO","Added to recent uninstalls: "+live.Name);
                            }
                            _=RefreshSharedInventoryAsync();
                        }
                        else
                        {
                            string detail=retry.Messages.LastOrDefault()??
                                (string.IsNullOrWhiteSpace(retry.Error)?"Windows did not confirm package removal.":retry.Error);
                            retryProblemEn="Automatic package removal retry did not complete: "+detail;
                            retryProblemAr="لم تكتمل إعادة محاولة إزالة الحزمة تلقائيًا: "+detail;
                        }
                    }
                }
                catch(OperationCanceledException){throw;}
                catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or System.Security.SecurityException
                    or Win32Exception or InvalidOperationException or NotSupportedException)
                {
                    string reason=RemovalEngine.Reason(ex);
                    retryProblemEn="Automatic package removal retry could not finish: "+reason;
                    retryProblemAr="تعذر إكمال إعادة محاولة إزالة الحزمة تلقائيًا: "+reason;
                }
            }
            else
            {
                retryProblemEn="The Microsoft Store package registration is still present but its package row is not in the current inventory.";
                retryProblemAr="تسجيل حزمة Microsoft Store ما زال موجودًا لكن صف الحزمة غير موجود في القائمة الحالية.";
            }
            var registryState=live!=null?CheckStorePackageRegistry(live):(Checked:false,Registered:false);
            bool registeredNow=retrySucceeded?false
                :registryState.Checked?registryState.Registered
                :StorePackageStillRegistered(context.Program,current);
            if(registeredNow)
            {
                var storeGuidance=RecheckUserGuidance(new[]{"Microsoft Store package is still registered"},null);
                string detailEn="Microsoft Store package is still registered after closing the app and retrying its removal. "+
                    (retryProblemEn!=null?retryProblemEn+" ":"")+storeGuidance.English;
                string detailAr="حزمة Microsoft Store ما زالت مسجلة بعد إغلاق التطبيق وإعادة محاولة إزالتها. "+
                    (retryProblemAr!=null?retryProblemAr+" ":"")+storeGuidance.Arabic;
                string detail=arabic?detailAr:detailEn;
                var outcome=context.Outcome==BatchItemOutcome.Failed?BatchItemOutcome.Failed:BatchItemOutcome.Manual;
                RemovalRouteReports.StoreFinished(reporter,outcome,detail);
                reporter.Report(RemovalStage.Verification,RemovalStageState.Incomplete,
                    "Microsoft Store package is still registered; re-running checks could not confirm removal",
                    examined:1,errors:1,
                    explanation:RemovalStageExplanationFactory.Create(
                        "The Microsoft Store package is still registered after re-running the checks; removal is not confirmed."+
                            (retryProblemEn!=null?" "+retryProblemEn:""),
                        "حزمة Microsoft Store ما زالت مسجلة بعد إعادة الفحص؛ لذلك لم تتأكد الإزالة."+
                            (retryProblemAr!=null?" "+retryProblemAr:""),
                        "The exact package registration was re-checked, the app's running processes were closed when possible, and exact package removal was retried.",
                        "أُعيد فحص تسجيل الحزمة المطابق، وأُغلقت عمليات التطبيق قيد التشغيل عند الإمكان، وأُعيدت محاولة إزالة الحزمة المطابقة.",
                        "What you need to do: "+storeGuidance.English,
                        "ما عليك فعله: "+storeGuidance.Arabic,
                        detailEn));
                reporter.FinalizeLifecycle(outcome,detail);
                var finalSnapshots=reporter.Snapshots();
                var summary=BuildFinalSummary(reporter,outcome,detail,null,context.Report,context.QuarantinedItems,
                    detail,detailEn,detailAr,null);
                recheckContexts[context.Program.Name]=context with
                {
                    Baseline=finalSnapshots,Outcome=outcome,Detail=detail,RemovalVerified=false,
                    VerificationDetail=detail,VerificationDetailEnglish=detailEn,VerificationDetailArabic=detailAr
                };
                activity.WriteBilingual("WARNING",
                    "Re-run checks finished for "+context.Program.Name+": the Microsoft Store package is still registered.",
                    "انتهت إعادة تشغيل الفحوص لـ "+context.Program.Name+": حزمة Microsoft Store ما زالت مسجلة.");
                return new OperationRecheckUpdate(context.Program.Name,finalSnapshots,outcome,detail,summary);
            }
        }

        var target=program??(StorePackageService.IsStorePackage(context.Program)?context.Program:context.Program);
        var storeService=new StoreLeftoverService();
        var scan=await storeService.ScanAsync(target,true,token);
        token.ThrowIfCancellationRequested();
        var leftovers=await storeService.QuarantineConfirmedAsync(target,scan,token);
        token.ThrowIfCancellationRequested();
        foreach(string note in leftovers.Messages)
            activity.Write(leftovers.Failed>0?"WARNING":"INFO",note);
        bool leftoverScopeComplete=(scan.ProgramFiles.State is RemovalStageState.Completed or RemovalStageState.NotRequired or RemovalStageState.SkippedSafely) &&
            (scan.AppData.State is RemovalStageState.Completed or RemovalStageState.NotRequired or RemovalStageState.SkippedSafely) &&
            (scan.Registry.State is RemovalStageState.Completed or RemovalStageState.NotRequired or RemovalStageState.SkippedSafely) &&
            (leftovers.Quarantine.State is RemovalStageState.Completed or RemovalStageState.NotRequired) &&
            leftovers.Failed==0;
        bool checksComplete=leftoverScopeComplete;
        var finalOutcome=checksComplete?BatchItemOutcome.Succeeded:BatchItemOutcome.Manual;
        var leftoverGuidance=RecheckUserGuidance(scan.PartialReasons,null,
            string.Join(" ",leftovers.Messages.Concat(leftovers.FailedPaths)));
        string absentDetailEn=checksComplete
            ? "Microsoft Store package removed and verified gone; targeted leftover assessment finished within its reported scope and preserved personal data."
            : "Microsoft Store package removed and verified gone, but the targeted leftover assessment was partial or incomplete. "+leftoverGuidance.English;
        string absentDetailAr=checksComplete
            ? "أُزيلت حزمة Microsoft Store وتأكد زوالها؛ اكتمل التقييم الموجّه للبقايا ضمن نطاقه المذكور مع حفظ البيانات الشخصية."
            : "أُزيلت حزمة Microsoft Store وتأكد زوالها، لكن التقييم الموجّه للبقايا كان جزئيًا أو غير مكتمل. "+leftoverGuidance.Arabic;
        string absentDetail=arabic?absentDetailAr:absentDetailEn;
        // The package itself is verified gone, so the store lifecycle reports
        // the real targeted scan/quarantine outcomes; the overall outcome stays
        // Manual when any targeted leftover check is still partial.
        RemovalRouteReports.StoreFinished(reporter,BatchItemOutcome.Succeeded,absentDetail,scan,leftovers);
        reporter.FinalizeLifecycle(finalOutcome,absentDetail);
        int quarantined=context.QuarantinedItems+leftovers.Quarantined;
        var absentSummary=BuildFinalSummary(reporter,finalOutcome,absentDetail,null,context.Report,quarantined,absentDetail,absentDetailEn,absentDetailAr,scan);
        var absentSnapshots=reporter.Snapshots();
        recheckContexts[context.Program.Name]=context with
        {
            Baseline=absentSnapshots,Outcome=finalOutcome,Detail=absentDetail,RemovalVerified=true,Leftover=null,
            VerificationDetail=absentDetail,VerificationDetailEnglish=absentDetailEn,VerificationDetailArabic=absentDetailAr,
            QuarantinedItems=quarantined
        };
        activity.WriteBilingual(checksComplete?"INFO":"WARNING",
            "Re-run checks finished for "+context.Program.Name+": "+(checksComplete?"all required checks completed.":"some required checks remain incomplete."),
            "انتهت إعادة تشغيل الفحوص لـ "+context.Program.Name+": "+(checksComplete?"اكتملت جميع الفحوص المطلوبة.":"بعض الفحوص المطلوبة ما زالت غير مكتملة."));
        return new OperationRecheckUpdate(context.Program.Name,absentSnapshots,finalOutcome,absentDetail,absentSummary);
    }
}
