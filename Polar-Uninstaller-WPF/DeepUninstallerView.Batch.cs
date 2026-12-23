using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PolarUninstallerWpf.Services;

namespace PolarUninstallerWpf;

public partial class DeepUninstallerView
{
    private async Task RunRemovalActionAsync(Func<Task> action)
    {
        try{await action();}
        catch(OperationCanceledException){ }
        catch(Exception error){CrashDiagnostics.Record("Removal action",error);SetStatus(lang => BidiText.Localize(lang,"The action could not finish. Refresh and review Activity Log.","تعذر إكمال الإجراء. حدّث القائمة وراجع سجل النشاط."));activity.Write("ERROR",Status.Text);}
    }
    private async Task RefreshSharedInventoryAsync()
    {
        try{await inventory.RefreshAsync();}
        catch(Exception error){CrashDiagnostics.Record("Post-removal inventory",error);activity.Write("WARNING",L("Removal was verified, but the inventory refresh failed. Refresh the list.","تأكدت الإزالة، لكن تعذر تحديث القائمة. حدّثها يدويًا."));}
    }
    private void WriteReport(UninstallReport report)
    {
        var english=report.LogLines(false);var translation=report.LogLines(true);
        for(int i=0;i<english.Count;i++)
            activity.WriteBilingual(report.Severity,english[i],i<translation.Count?translation[i]:english[i]);
    }

    // --- Live operation visibility (real engine events only) ---------------

    private RemovalOperationReporter CreateReporter(string programName)
    {
        var reporter=new RemovalOperationReporter(programName);
        var logged=new Dictionary<RemovalStage,RemovalStageState>();
        reporter.Updated+=snapshot=>
        {
            stageSink?.Invoke(snapshot);
            // Live-window snapshots may arrive for every processed item. Only
            // the first Running report of a stage and real terminal state
            // changes are written to the Activity Log so progress updates never
            // flood it.
            bool log;
            lock(logged)
            {
                if(snapshot.State==RemovalStageState.Running)
                {
                    log=!logged.ContainsKey(snapshot.Stage);
                    if(log)logged[snapshot.Stage]=snapshot.State;
                }
                else
                {
                    log=!logged.TryGetValue(snapshot.Stage,out var previous)||previous!=snapshot.State;
                    logged[snapshot.Stage]=snapshot.State;
                }
            }
            if(Dispatcher.HasShutdownStarted||Dispatcher.HasShutdownFinished)return;
            _=Dispatcher.InvokeAsync(() =>
            {
                string line=RemovalStageText.Line(snapshot,arabic);
                if(log)
                {
                    string severity=snapshot.State is RemovalStageState.Failed or RemovalStageState.Incomplete or RemovalStageState.Unsupported?"WARNING":"INFO";
                    activity.Write(severity,line);
                }
                if(snapshot.State==RemovalStageState.Running)SetStatus(_=>line);
            });
        };
        return reporter;
    }

    private bool CanCancelLiveOperation() => monitorCancellation == null &&
        (batchActive ? batchCancellation is { IsCancellationRequested: false }
                     : directCancellation is { IsCancellationRequested: false });

    private void RequestCancelLiveOperation()
    {
        if(batchActive){batchCancellation?.Cancel();SetRemovalControl(true);return;}
        directCancellation?.Cancel();
    }

    private void EnsureLiveWindow(string programName)
    {
        if(liveWindow!=null||batchActive)return;
        var owner=Window.GetWindow(this);
        if(owner==null)return;
        try
        {
            var liveInfo=(List.ItemsSource as IEnumerable<ProgramCard>)?
                .FirstOrDefault(card=>string.Equals(card.Name,programName,StringComparison.OrdinalIgnoreCase))?.Program;
            var window=new OperationLiveWindow(arabic,
                arabic?"عملية الإزالة — "+programName:"Removal operation — "+programName,
                new[]{programName},owner,
                englishTitle:"Removal operation — "+programName,
                arabicTitle:"عملية الإزالة — "+programName,
                installedPrograms:liveInfo==null?null:new[]{liveInfo},
                canCancel:CanCancelLiveOperation,cancelRequested:RequestCancelLiveOperation,
                recheckChecks:RecheckProgramChecksAsync,canRecheck:CanRecheckProgram);
            liveWindow=window;stageSink=snapshot=>window.Update(snapshot);
            window.Show();
        }
        catch(Exception ex) when(ex is InvalidOperationException or IOException or Win32Exception)
        {
            liveWindow=null;stageSink=null;CrashDiagnostics.Record("Live operation window",ex);
        }
    }

    private void FinishLiveProgram(ProgramCard card,BatchItemOutcome outcome,string? detail=null)
    {
        // Close the real operation lifecycle before building the summary or
        // finishing the live window. This guarantees that no stage can remain
        // Running and every stage has an explicit terminal state with a reason.
        activeReporter?.FinalizeLifecycle(outcome,detail);
        var window=liveWindow;
        if(window==null)return;
        var summary=BuildFinalSummary(activeReporter,outcome,detail,lastLeftoverResult,
            lastUninstallReport,lastQuarantinedItems,lastVerificationDetail,
            lastVerificationDetailEnglish,lastVerificationDetailArabic,lastStoreLeftoverScan);
        string? liveDetail=detail;
        if(string.IsNullOrEmpty(liveDetail)&&(removalCancelObserved||batchCancellation?.IsCancellationRequested==true))
            liveDetail=arabic?"أُلغيت العملية بناءً على طلب المستخدم.":"Operation cancelled at the user's request.";
        if(window!=null)window.FinishProgram(card.Name,outcome,liveDetail,summary);
        // Retain the real context so the user can ask the live window to
        // re-run checks that ended incomplete without redoing the removal.
        var baseline=activeReporter?.Snapshots()??Array.Empty<RemovalStageSnapshot>();
        if(outcome!=BatchItemOutcome.Skipped&&baseline.Count>0)
            recheckContexts[card.Name]=new RemovalRecheckContext(card.Program,lastRemovalSnapshot,lastRouteStore,
                baseline,outcome,liveDetail,lastRemovalVerified,lastLeftoverResult,lastUninstallReport,
                lastVerificationDetail,lastVerificationDetailEnglish,lastVerificationDetailArabic,lastQuarantinedItems);
        removalCancelObserved=false;
    }

    private RemovalFinalSummary BuildFinalSummary(RemovalOperationReporter? reporter,BatchItemOutcome outcome,
        string? detail,DeepLeftoverResult? leftover,UninstallReport? report,int quarantined,string? verificationDetail,
        string? verificationDetailEnglish,string? verificationDetailArabic,StoreLeftoverScan? storeScan=null)
    {
        var snapshots=reporter?.Snapshots()??Array.Empty<RemovalStageSnapshot>();
        int totalStages=RemovalStages.Checklist.Count;
        int completedStages=RemovalStages.Checklist.Count(stage=>
            snapshots.Any(snapshot=>snapshot.Stage==stage&&snapshot.State==RemovalStageState.Completed));
        long snapshotWarnings=snapshots.Sum(snapshot=>snapshot.Warnings);
        long snapshotErrors=snapshots.Sum(snapshot=>snapshot.Errors);
        int warnings=(int)Math.Min(int.MaxValue,Math.Max(snapshotWarnings,
            (long)(leftover?.Skipped??0)+(leftover?.ProtectedExcluded??0)));
        int errors=(int)Math.Min(int.MaxValue,Math.Max(snapshotErrors,(long)(leftover?.Failed??0)));
        var incomplete=new List<string>();
        void AddIncomplete(string? value)
        {
            if(string.IsNullOrWhiteSpace(value))return;
            string text=value!.Trim();
            if(!incomplete.Contains(text,StringComparer.OrdinalIgnoreCase))incomplete.Add(text);
        }
        if(leftover?.Partial==true)
            foreach(string reason in leftover.PartialReasons)AddIncomplete(reason);
        if(storeScan?.Partial==true)
            foreach(string reason in storeScan.PartialReasons)AddIncomplete(reason);
        foreach(var snapshot in snapshots.Where(snapshot=>snapshot.State is RemovalStageState.Incomplete
                     or RemovalStageState.Failed or RemovalStageState.Unsupported
                     or RemovalStageState.Partial or RemovalStageState.NotCompleted))
            AddIncomplete(snapshot.Message);
        // A report-level incomplete/failed outcome only adds its own detail
        // when no stage snapshot already explains what did not finish; the
        // stage explanations are specific and must not be duplicated by a
        // generic report label.
        bool anyStageIncomplete=snapshots.Any(snapshot=>snapshot.Stage!=RemovalStage.Completed&&
            snapshot.State is RemovalStageState.Incomplete or RemovalStageState.Failed
                or RemovalStageState.Partial or RemovalStageState.NotCompleted);
        if(!anyStageIncomplete&&report?.Outcome is UninstallOutcome.VerificationIncomplete or UninstallOutcome.UninstallFailed)
            AddIncomplete(report.Detail);
        if(outcome is BatchItemOutcome.Manual or BatchItemOutcome.Failed)AddIncomplete(detail);
        bool verified=outcome==BatchItemOutcome.Succeeded&&
            report?.Outcome is not (UninstallOutcome.VerificationIncomplete or UninstallOutcome.UninstallFailed);
        string VerificationLine(bool lang)
        {
            if(outcome==BatchItemOutcome.Skipped)
                return BidiText.Localize(lang,"Not verified — skipped","لم يتم التحقق — تم تخطي البرنامج")+
                       (string.IsNullOrWhiteSpace(detail)?"":" · "+detail);
            string? recorded=lang?verificationDetailArabic:verificationDetailEnglish;
            if(!string.IsNullOrWhiteSpace(recorded))return recorded!;
            if(report!=null)return report.Summary(lang);
            return outcome==BatchItemOutcome.Succeeded?BidiText.Localize(lang,"Removal completed","اكتملت الإزالة")
                : outcome==BatchItemOutcome.Manual?BidiText.Localize(lang,"Verification incomplete; manual action may be required","التحقق غير مكتمل؛ قد يلزم إجراء يدوي")
                : BidiText.Localize(lang,"Verification failed","فشل التحقق");
        }
        string verification=VerificationLine(arabic);
        string verificationEnglish=VerificationLine(false);
        string verificationArabic=VerificationLine(true);
        return new RemovalFinalSummary(outcome,verified,completedStages,totalStages,
            Math.Max(0,quarantined),leftover?.ProtectedExcluded??storeScan?.ProtectedPreserved??0,
            leftover?.NeedsReview??storeScan?.UncertainPreserved??0,
            warnings,errors,incomplete,verification,verificationEnglish,verificationArabic);
    }

    private void FinishLiveWindow(string? summary=null,string? alternateSummary=null)
    {
        var window=liveWindow;
        liveWindow=null;stageSink=null;
        if(window==null)return;
        string text=(summary??Status.Text).Trim();
        if(text.Length==0)text=arabic?"انتهت العملية.":"Operation finished.";
        window.FinishBatch(text,alternateSummary);
    }

    private void OpenQuarantine()
    {
        var owner=Window.GetWindow(this);
        var window=new QuarantineWindow(arabic,quarantine);
        if(owner!=null)window.Owner=owner;
        window.ShowDialog();
        if(window.RestoredAny)
        {
            activity.WriteBilingual("INFO","Restored one or more items from Polar Quarantine.","استُعيد عنصر أو أكثر من حجر Polar.");
            SetStatus("Restored quarantined item(s). Refresh the folder view if needed.","استُعيدت العناصر المحجورة. حدّث عرض المجلد إذا لزم.");
        }
    }

    private string kindFilter="all";
    private ComboBox? kindSelector;
    private (int Index,int Total,string Name,bool Shared)? batchProgress;
    private static bool SameSelection(InstalledProgram a,InstalledProgram b)=>
        string.Equals(a.Name,b.Name,StringComparison.OrdinalIgnoreCase)&&
        string.Equals(a.Identifier,b.Identifier,StringComparison.OrdinalIgnoreCase)&&
        string.Equals(InventoryMerger.NormalizePath(a.Location),InventoryMerger.NormalizePath(b.Location),StringComparison.OrdinalIgnoreCase)&&
        string.Equals(a.Publisher,b.Publisher,StringComparison.OrdinalIgnoreCase);

    private void InitializeSelectionControls()
    {
        kindSelector=new ComboBox{Width=115,Height=38,Margin=new Thickness(8,0,0,0),Style=SortSelector.Style};
        foreach(string label in new[]{L("All","الكل"),L("Programs","البرامج"),L("Games","الألعاب")})kindSelector.Items.Add(label);
        kindSelector.SelectedIndex=0;kindSelector.ToolTip=L("Filter applications","تصفية البرامج");
        kindSelector.SelectionChanged+=(_,_)=>{if(updatingKindLanguage)return;kindFilter=kindSelector.SelectedIndex switch{1=>"programs",2=>"games",_=>"all"};RefreshFilter();};
        DockPanel.SetDock(kindSelector,Dock.Right);((DockPanel)SortSelector.Parent).Children.Insert(0,kindSelector);
        InitializeSelectionGestures();
    }
    private void RefreshFilter()
    {
        if (List == null || view == null) return;
        gestureRevision++;
        var selection = List.SelectedItems.Cast<ProgramCard>().ToArray();
        applyingSelection = true;
        try
        {
            view.Refresh();
            foreach (var card in selection)
                if (view.Contains(card) && !List.SelectedItems.Contains(card)) List.SelectedItems.Add(card);
            if (selectionAnchor is not null && !view.Contains(selectionAnchor)) selectionAnchor = null;
        }
        finally { applyingSelection = false; }
        RefreshSelectionActions(!SelectionLocked && selection.Length != List.SelectedItems.Count);
    }
    private async Task EvaluateBatchActionsAsync(long revision)
    {
        var selected=List.SelectedItems.Cast<ProgramCard>().ToArray();
        var records=(List.ItemsSource as IEnumerable<ProgramCard>??Array.Empty<ProgramCard>()).Select(c=>c.Program).ToArray();
        try
        {
            var decisions=await Task.Run(()=>selected.Select(c=>SmartUninstallSelectionService.Evaluate(c.Program,records)).ToArray(),cancellation.Token);
            if(revision!=selectionRevision||busy||batchActive||refreshingInventory)return;
            Deep.IsEnabled=decisions.Any(d=>d.DeepEnabled);Games.IsEnabled=decisions.Any(d=>d.GamesEnabled);
            string hint=L("Runs selected compatible items in sequence; unsupported items are skipped.","تُزال العناصر المحددة المناسبة بالتتابع، وتُتجاوز العناصر غير المدعومة.");
            Deep.ToolTip=Games.ToolTip=hint;
        }
        catch(OperationCanceledException){ }
        catch(Exception error){CrashDiagnostics.Record("Batch selection",error);SetStatus(lang => BidiText.Localize(lang,"Could not evaluate selection. Refresh the list.","تعذر التحقق من التحديد. حدّث القائمة."));}
    }
    private async Task UninstallSelectionAsync(bool deep)
    {
        if(batchActive||busy||monitorCancellation!=null)return;
        var selected=List.Items.OfType<ProgramCard>().Where(List.SelectedItems.Contains).ToArray();
        if(selected.Length==0)return;
        if(selected.Length==1){await RunRemovalActionAsync(()=>Uninstall(deep,selected[0]));return;}
        using var stop=new CancellationTokenSource();
        batchCancellation=stop;batchActive=true;SetRemovalControl(true);UpdateActions();
        bool shared=HasSharedSelection(selected);
        if(shared) activity.WriteBilingual("WARNING",BrowserText.Get("DeepSharedWarning",false),BrowserText.Get("DeepSharedWarning",true));
        try
        {
            var records=(List.ItemsSource as IEnumerable<ProgramCard>??Array.Empty<ProgramCard>()).Select(c=>c.Program).ToArray();
            // 1) One read-only pre-assessment for the unified batch review. It
            // uses the same capture, plan and data policy as single removal.
            SetStatus("Assessing selected programs and deep-removal scope…","جارٍ تقييم البرامج المحددة ونطاق الإزالة العميقة…");
            activity.WriteBilingual("INFO",
                $"Polar Batch Deep Removal: {selected.Length} selected program(s); read-only deep assessment started.",
                $"الإزالة العميقة الجماعية من Polar: {DisplayFormat.Isolate(DisplayFormat.Number(selected.Length))} برنامجًا محددًا؛ بدأ التقييم العميق للقراءة فقط.");
            var assessments=await Task.Run(async()=>
            {
                var list=new List<DeepAssessmentItem>(selected.Length);
                foreach(var card in selected)
                {
                    stop.Token.ThrowIfCancellationRequested();
                    list.Add(await BatchDeepAssessmentService.AssessAsync(card.Program,records,deep,stop.Token,arabic));
                }
                return list;
            },stop.Token);
            stop.Token.ThrowIfCancellationRequested();
            var owner=Window.GetWindow(this);
            if(owner!=null)
            {
                // One read-only initial confirmation for the whole batch. There
                // is no per-program or per-leftover checkbox in this window:
                // only verified Confirmed leftovers are processed automatically
                // during the live operation; uncertain and protected items are
                // always preserved.
                var confirmWindow=new BatchRemovalWindow(arabic,assessments,deep){Owner=owner};
                bool approved=confirmWindow.ShowDialog()==true;
                if(!approved)
                {
                    activity.WriteBilingual("INFO","Polar Batch Deep Removal was cancelled at the initial confirmation; nothing was removed.","أُلغيت الإزالة العميقة الجماعية عند التأكيد الأولي؛ لم يُحذف شيء.");
                    SetStatus("Batch removal cancelled; nothing was removed.","أُلغيت الإزالة الجماعية؛ لم يُحذف شيء.");
                    return;
                }
                activity.WriteBilingual("INFO",confirmWindow.SummaryText,confirmWindow.SummaryText);
                activity.WriteBilingual("INFO",
                    $"Batch deep removal confirmed: {selected.Length} selected program(s); verified Confirmed leftovers run automatically, while uncertain and protected items are preserved automatically.",
                    $"تم تأكيد الإزالة العميقة الجماعية: {DisplayFormat.Isolate(DisplayFormat.Number(selected.Length))} برنامجًا محددًا؛ تُعالج البقايا المؤكدة والمتحقق منها تلقائيًا، بينما تُحفظ العناصر غير المؤكدة والمحمية تلقائيًا.");
            }
            else
            {
                activity.WriteBilingual("WARNING","No interactive window is attached; batch runs automatically against verified leftovers only.","لا توجد نافذة تفاعلية مرتبطة؛ تُنفذ الدفعة تلقائيًا على البقايا المتحقق منها فقط.");
            }

            // 2) One live window reports real engine stage events per program.
            foreach(var card in selected)recheckContexts.Remove(card.Name);
            if(owner!=null)
            {
                try
                {
                    var live=new OperationLiveWindow(arabic,
                        arabic?"الإزالة العميقة الجماعية — التنفيذ المباشر":"Polar Batch Deep Removal — live operation",
                        selected.Select(c=>c.Name).ToArray(),owner,
                        englishTitle:"Polar Batch Deep Removal — live operation",
                        arabicTitle:"الإزالة العميقة الجماعية — التنفيذ المباشر",
                        installedPrograms:selected.Select(c=>c.Program).ToArray(),
                        canCancel:CanCancelLiveOperation,cancelRequested:RequestCancelLiveOperation,
                        recheckChecks:RecheckProgramChecksAsync,canRecheck:CanRecheckProgram);
                    liveWindow=live;stageSink=snapshot=>live.Update(snapshot);
                    live.Show();
                }
                catch(Exception ex) when(ex is InvalidOperationException or IOException or Win32Exception)
                { liveWindow=null;stageSink=null;CrashDiagnostics.Record("Batch live window",ex); }
            }

            // 3) Sequential automatic removal with failure isolation. Each
            // program uses the exact same verified engine; no leftover approval
            // dialog appears between programs. Confirmed leftovers are handled
            // automatically and uncertain/protected items stay untouched.
            var result=await UninstallBatchService.RunAsync(selected,async(card,token)=>
            {
                token.ThrowIfCancellationRequested();operationOutcome=BatchItemOutcome.Failed;
                try
                {
                    var decision=await Task.Run(()=>SmartUninstallSelectionService.Evaluate(card.Program,records),token);
                    if(deep?!decision.DeepEnabled:!decision.GamesEnabled)
                    {
                        operationOutcome=BatchItemOutcome.Skipped;
                        SetVerificationDetail(decision.Explanation(false),decision.Explanation(true));
                        activity.Write("INFO",L("Skipped: ","تُجاوز: ")+DisplayFormat.Isolate(card.Name)+" · "+decision.Explanation(arabic));
                        FinishLiveProgram(card,BatchItemOutcome.Skipped,decision.Explanation(arabic));
                        return BatchItemOutcome.Skipped;
                    }
                    await Uninstall(deep,card);
                    if(monitorTask is {} monitoring)await monitoring;
                    FinishLiveProgram(card,operationOutcome);
                    activity.WriteBilingual(operationOutcome==BatchItemOutcome.Succeeded?"INFO":"WARNING",
                        BrowserText.Get(BatchOutcomeKey(operationOutcome),false,card.Name),BrowserText.Get(BatchOutcomeKey(operationOutcome),true,card.Name));
                    return operationOutcome;
                }
                catch(Exception ex) when(ex is not OperationCanceledException)
                {
                    operationOutcome=BatchItemOutcome.Failed;
                    FinishLiveProgram(card,BatchItemOutcome.Failed,ex.GetType().Name);
                    throw;
                }
            },cancellation.Token,(index,total)=>
            {
                var current=selected[index-1];
                batchProgress=(index,total,current.Name,shared);
                activeReporter=null;
                lastLeftoverResult=null;lastStoreLeftoverScan=null;lastUninstallReport=null;lastQuarantinedItems=0;SetVerificationDetail(null,null);
                lastRemovalSnapshot=null;lastRemovalVerified=false;lastRouteStore=false;
                operationOutcome=BatchItemOutcome.Failed;
                liveWindow?.StartProgram(current.Name,index,total);
                SetStatus(_=>"");
            },error=>{CrashDiagnostics.Record("Batch removal",error);activity.WriteBilingual("ERROR",
                BrowserText.Get("DeepBatchFailed",false,batchProgress?.Name??""),BrowserText.Get("DeepBatchFailed",true,batchProgress?.Name??""));},stop.Token);
            batchProgress=null;
            if(result.Cancelled&&liveWindow!=null)
            {
                // Programs that never started because the batch was stopped are
                // shown as skipped/cancelled in the final per-program summary
                // instead of remaining "Pending".
                string cancelledNote=L("Batch cancelled before this program completed or started.","أُلغيت الدفعة قبل اكتمال هذا البرنامج أو بدئه.");
                foreach(var row in liveWindow.ProgramStates.Where(state=>state.Outcome==null).ToArray())
                {
                    var skippedCard=selected.FirstOrDefault(item=>string.Equals(item.Name,row.Name,StringComparison.OrdinalIgnoreCase));
                    if(skippedCard==null)continue;
                    var skippedSummary=BuildFinalSummary(null,BatchItemOutcome.Skipped,cancelledNote,null,null,0,null,null,null);
                    liveWindow.FinishProgram(skippedCard.Name,BatchItemOutcome.Skipped,cancelledNote,skippedSummary);
                }
            }
            string Summary(bool lang)=>BrowserText.Get("DeepBatchSummary",lang,result.Succeeded,result.Failed,result.Manual,result.Skipped)+
                (result.Cancelled?" "+BrowserText.Get("DeepBatchStopped",lang):"");
            SetStatus(Summary);
            activity.WriteBilingual(result.Failed>0||result.Manual>0?"WARNING":"INFO",Summary(false),Summary(true));
            FinishLiveWindow(Summary(arabic),Summary(!arabic));
        }
        catch(OperationCanceledException)
        {
            batchProgress=null;
            const string cancelEn="Batch removal was cancelled. Completed removals cannot be undone; remaining selections were not processed.";
            const string cancelAr="أُلغيت الإزالة الجماعية. لا يمكن التراجع عن عمليات الإزالة المكتملة؛ لم تُعالج العناصر المتبقية.";
            SetStatus(cancelEn,cancelAr);
            activity.Write("WARNING",Status.Text);
            FinishLiveWindow(Status.Text,arabic?cancelEn:cancelAr);
        }
        catch(Exception error)
        {
            batchProgress=null;CrashDiagnostics.Record("Removal batch",error);
            const string stoppedEn="Removal stopped. Refresh and review Activity Log.";
            const string stoppedAr="توقفت الإزالة. حدّث القائمة وراجع سجل النشاط.";
            SetStatus(stoppedEn,stoppedAr);
            activity.Write("ERROR",Status.Text);
            FinishLiveWindow(Status.Text,arabic?stoppedEn:stoppedAr);
        }
        finally
        {
            batchProgress=null;batchActive=false;batchCancellation=null;activeReporter=null;
            SetRemovalControl(false);UpdateActions();
            FinishLiveWindow();
        }
    }

    private static string BatchOutcomeKey(BatchItemOutcome outcome) => outcome switch
    {
        BatchItemOutcome.Succeeded => "DeepBatchSucceeded",
        BatchItemOutcome.Manual => "DeepBatchManual",
        _ => "DeepBatchFailed"
    };

    private bool HasSharedSelection(IEnumerable<ProgramCard> selected)
    {
        var records=(List.ItemsSource as IEnumerable<ProgramCard>??Array.Empty<ProgramCard>()).ToArray();
        return selected.Any(card =>
        {
            var program=card.Program;
            if (RiotGameService.IsProtectedComponent(program) ||
                program.Name.Equals("Adobe Creative Cloud",StringComparison.OrdinalIgnoreCase) ||
                program.Name.Equals("Apple Mobile Device Support",StringComparison.OrdinalIgnoreCase)) return true;

            string location=InventoryMerger.NormalizePath(program.Location);
            return location.Length>0&&records.Any(other=>!ReferenceEquals(card,other)&&
                string.Equals(location,InventoryMerger.NormalizePath(other.Program.Location),StringComparison.OrdinalIgnoreCase));
        });
    }

    private void SetRemovalControl(bool visible,bool monitoring=false)
    {
        cancelRemoval.Visibility = visible || batchActive ? Visibility.Visible : Visibility.Collapsed;
        cancelRemoval.IsEnabled = !batchActive || batchCancellation?.IsCancellationRequested != true;
        language.Set(cancelRemoval,ContentControl.ContentProperty,lang=>batchActive ? BrowserText.Get("DeepBatchStop",lang) :
            (monitoring ? BidiText.Localize(lang,"Cancel monitoring","إلغاء المراقبة") : BidiText.Localize(lang,"Cancel removal","إلغاء الإزالة")));
    }
}
