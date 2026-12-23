using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using PolarUninstallerWpf.Services;

namespace PolarUninstallerWpf;

public partial class DeepUninstallerView : UserControl
{
    private bool arabic;
    private readonly LocalizedPresentation language = new();
    private bool batchActive;
    private CancellationTokenSource? batchCancellation;
    private Task? monitorTask;
    private BatchItemOutcome operationOutcome=BatchItemOutcome.Failed;
    private readonly ActivityLogService activity;
    private readonly ApplicationInventoryService inventory;
    private readonly SettingsService settingsService;
    private CancellationTokenSource cancellation = new();
    private CancellationTokenSource sizeCancellation = new();
    private string deepSort = "name";
    private ICollectionView? view;
    private bool busy;
    public bool IsOperationActive => busy||batchActive;
    private static readonly SemaphoreSlim Operation = new(1, 1);
    private CancellationTokenSource? directCancellation;
    private CancellationTokenSource? monitorCancellation;
    private bool removalCancelObserved;
    private Task? officialProcessExit;
    private readonly Button cancelRemoval = new();
    private readonly Button advancedDeepRemoval = new();
    private ProgramCard? advancedCard;
    private RemovalPlan? advancedPlan;
    private RemovalPlan? officialPlan;
    private HashSet<string>? advancedScope;
    private bool refreshingInventory;private int scanGeneration;
    private UninstallReport? lastDirectReport;
    private UninstallHistoryService history = new();
    private OperationLiveWindow? liveWindow;
    private Action<RemovalStageSnapshot>? stageSink;
    private RemovalOperationReporter? officialReporter;
    private RemovalOperationReporter? activeReporter;
    private DeepLeftoverResult? lastLeftoverResult;
    private StoreLeftoverScan? lastStoreLeftoverScan;
    private UninstallReport? lastUninstallReport;
    private UninstallSnapshot? lastRemovalSnapshot;
    private bool lastRemovalVerified;
    private bool lastRouteStore;
    private int lastQuarantinedItems;
    private string? lastVerificationDetail;
    private string? lastVerificationDetailEnglish;
    private string? lastVerificationDetailArabic;
    private QuarantineService quarantine = new();
    private string L(string en, string ar) => BidiText.Localize(arabic,en,ar);
    private void SetVerificationDetail(string? english, string? arabicText)
    {
        lastVerificationDetailEnglish = english;
        lastVerificationDetailArabic = arabicText;
        lastVerificationDetail = arabic ? (arabicText ?? english) : (english ?? arabicText);
    }
    private void SetVerificationDetailL(string english, string arabicText) => SetVerificationDetail(english, arabicText);
    private void SetVerificationDetail(UninstallReport report) =>
        SetVerificationDetail(report.Summary(false), report.Summary(true));

    public DeepUninstallerView(bool arabic, ActivityLogService activity, ApplicationInventoryService inventory, SettingsService? settingsService=null)
    {
        this.arabic = arabic; this.activity = activity; this.inventory = inventory;
        this.settingsService=settingsService??new SettingsService();
        InitializeComponent();UiPerformanceProbe.Attach(this);
        language.Refresh(arabic);
        FlowDirection = arabic ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        deepSort = this.settingsService.Load().DeepUninstallerSort ?? "name";
        ConfigureSortSelector();
        InitializeSelectionControls();
        language.Set(Heading,TextBlock.TextProperty, lang => BidiText.Localize(lang,"Deep Uninstaller", "الإزالة العميقة")); language.Set(RefreshButton,ContentControl.ContentProperty, lang => BidiText.Localize(lang,"Refresh", "تحديث"));
        language.Set(Search,ToolTipProperty, lang => BidiText.Localize(lang,"Search installed applications", "البحث في البرامج المثبتة"));
        language.Set(Games,ContentControl.ContentProperty, lang => BidiText.Localize(lang,"Games Uninstall", "إزالة الألعاب")); language.Set(Deep,ContentControl.ContentProperty, lang => BidiText.Localize(lang,"Deep Uninstall", "الإزالة العميقة"));
        language.Set(SteamDb,ContentControl.ContentProperty, lang => BidiText.Localize(lang,"Open in SteamDB", "فتح في SteamDB"));
        Deep.Click += DeepClick;
        cancelRemoval.Style=(Style)Application.Current.Resources["ChromeButton"];SetRemovalControl(false);
        cancelRemoval.Click+=(_,_)=>{if(batchActive){batchCancellation?.Cancel();SetRemovalControl(true);return;}if(monitorCancellation!=null)CancelMonitoring();directCancellation?.Cancel();};
        DockPanel.SetDock(cancelRemoval,Dock.Right);((DockPanel)Deep.Parent).Children.Insert(0,cancelRemoval);
language.Set(advancedDeepRemoval,ContentControl.ContentProperty, lang => BidiText.Localize(lang,"Advanced Deep Removal","الإزالة العميقة المتقدمة"));advancedDeepRemoval.Style=Deep.Style;advancedDeepRemoval.Margin=new Thickness(0,0,8,0);advancedDeepRemoval.Visibility=Visibility.Collapsed;
advancedDeepRemoval.Click+=async(_,_)=>await RunRemovalActionAsync(AdvancedDeepRemovalAsync);
DockPanel.SetDock(advancedDeepRemoval,Dock.Right);((DockPanel)Deep.Parent).Children.Insert(0,advancedDeepRemoval);
        var quarantineButton=new Button{Style=(Style)Application.Current.Resources["ChromeButton"],Height=38,MinWidth=92,Margin=new Thickness(8,0,0,0),Background=Brushes.Transparent,BorderBrush=Brushes.Transparent};
        language.Set(quarantineButton,ContentControl.ContentProperty,lang=>BidiText.Localize(lang,"Quarantine","الحجر"));
        quarantineButton.ToolTip=L("Open Polar Quarantine and restore a quarantined item","فتح حجر Polar واستعادة عنصر محجور");
        quarantineButton.Click+=(_,_)=>OpenQuarantine();
        DockPanel.SetDock(quarantineButton,Dock.Right);((DockPanel)SortSelector.Parent).Children.Insert(1,quarantineButton);
        Loaded += async (_, _) => {ResetLifetime();await Refresh();};
        Unloaded += (_, _) => { cancellation.Cancel(); sizeCancellation.Cancel(); monitorCancellation?.Cancel(); directCancellation?.Cancel(); };
    }
    public void SetLanguage(bool value)
    {
        arabic=value;
        FlowDirection=value?FlowDirection.RightToLeft:FlowDirection.LeftToRight;
        liveWindow?.SetLanguage(value);
        language.Refresh(value);
        ConfigureSortSelector();
        if(kindSelector!=null)
        {
            // Replace the display labels without changing the selected filter.
            int selected = kindFilter switch { "programs" => 1, "games" => 2, _ => 0 };
            updatingKindLanguage = true;
            try
            {
                kindSelector.Items.Clear();
                foreach (string label in new[]{ L("All","الكل"), L("Programs","البرامج"), L("Games","الألعاب") })
                    kindSelector.Items.Add(label);
                kindSelector.SelectedIndex = selected;
                kindSelector.ToolTip = L("Filter applications","تصفية البرامج");
            }
            finally { updatingKindLanguage = false; }
        }
        if (List.ItemsSource is not IEnumerable<ProgramCard> cards) return;
        foreach (var card in cards) card.SetLanguage(value);

    }

    private bool updatingKindLanguage;
    private void SetStatus(string en,string ar) => SetStatus(lang=>BidiText.Localize(lang,en,ar));

    private void SetStatus(Func<bool,string> text)
    {
        var progress=batchProgress;
        language.Set(Status,TextBlock.TextProperty,lang=>
        {
            string message=text(lang);
            if(progress is not {} item) return message;
            string prefix=BrowserText.Get("DeepBatchProgress",lang,item.Index,item.Total,item.Name);
            if(item.Shared) prefix+=" "+BrowserText.Get("DeepSharedWarning",lang);
            return message.Length==0 ? prefix : prefix+" · "+message;
        });
    }
    private void ResetLifetime(){if(cancellation.IsCancellationRequested){cancellation.Dispose();cancellation=new();scanGeneration++;refreshingInventory=false;}}
    private async void RefreshClick(object sender, RoutedEventArgs e) => await Refresh();
    private bool FilterCard(object value) => value is ProgramCard card && (kindFilter=="all"||kindFilter=="games"&&IsGame(card.Program)||kindFilter=="programs"&&!IsGame(card.Program)) && (card.Name.Contains(Search.Text, StringComparison.CurrentCultureIgnoreCase) || card.Details.Contains(Search.Text, StringComparison.CurrentCultureIgnoreCase));
    private async Task Refresh()
    {
        if(refreshingInventory||busy||batchActive)return;
        refreshingInventory = true;int request=++scanGeneration;var scanToken=cancellation.Token;
        sizeCancellation.Cancel();
        sizeCancellation = new CancellationTokenSource();
        RefreshButton.IsEnabled = false; SetStatus("Scanning…","جارٍ الفحص…"); activity.Write("INFO",L("Application and launcher scan started.","بدأ فحص البرامج والألعاب."));
        try
        {
            var previous = await Task.Run(()=>InventorySnapshotService.Load(),scanToken);
            var snapshot = await inventory.RefreshAsync(scanToken);
            if (scanToken.IsCancellationRequested || request!=scanGeneration || !inventory.IsCurrent(snapshot)) return;

            // Only compare inventories when the new scan is complete enough to
            // be trusted. A failed registry/launcher read must never look like a
            // mass uninstallation.
            if (snapshot.IsComplete && previous.Count > 0)
                await ProcessExternalRemovalsAsync(previous, snapshot.Programs);
            else if (previous.Count > 0)
                activity.Write("WARNING", "Application scan was incomplete; external removals were not evaluated.");

            if(scanToken.IsCancellationRequested||request!=scanGeneration)return;
            var selected = List.SelectedItems.Cast<ProgramCard>().Select(c=>c.Program).ToArray();
            // One INFO summary per scan plus one line per failed icon; lazy rows are
            // counted as pending, never as a permanent failure.
            IconDiagnostics.Begin(snapshot.Programs, activity);
            var result = snapshot.Programs.Select(item => new ProgramCard(item, arabic)).ToList();
            List.ItemsSource = result; view = CollectionViewSource.GetDefaultView(result);
            view.Filter = FilterCard;
            ApplyDeepSort(result);
            // Asynchronously measure sizes for items without a reported size.
            sizeCancellation.Cancel();
            sizeCancellation = new CancellationTokenSource();
            var sizeToken = sizeCancellation.Token;
            foreach (var card in result)
            {
                if (card.Program.SizeKb.HasValue && card.Program.SizeKb.Value > 0) continue;
                string key = ApplicationSizeService.NormalizeKey(card.Program.Location);
                if (key.Length == 0) continue;
                if (ApplicationSizeService.TryGetCached(card.Program.Location, out long? cached))
                {
                    card.UpdateSize(cached.HasValue ? cached.Value / 1024 : null);
                    continue;
                }
                card.SetCalculating();
                var capturedCard = card;
                var capturedLocation = card.Program.Location;
                _ = Task.Run(async () =>
                {
                    long? measured = null;
                    try { if(Directory.Exists(capturedLocation))measured = await ApplicationSizeService.MeasureAsync(capturedLocation, sizeToken); }
                    catch (OperationCanceledException) { return; }
                    if (sizeToken.IsCancellationRequested) return;
                    if(Dispatcher.HasShutdownStarted)return;
                    await Dispatcher.InvokeAsync(() =>
                    {
                        if (sizeToken.IsCancellationRequested) return;
                        capturedCard.UpdateSize(measured.HasValue ? measured.Value / 1024 : null);
                    });
                }, sizeToken);
            }
            applyingSelection=true;
            try
            {
                foreach(var card in List.Items.OfType<ProgramCard>())
                    if(selected.Any(p=>SameSelection(p,card.Program)))List.SelectedItems.Add(card);
            }
            finally { applyingSelection=false; }
            // The count is the authoritative unfiltered inventory total. The
            // search box only filters the visible collection view below.
            language.Set(CountText,TextBlock.TextProperty,lang=>snapshot.IsComplete ? BidiText.Localize(lang,$"{snapshot.Count} items",$"العناصر: {snapshot.Count}") : "—");
            if (snapshot.IsComplete) ShowSelectionStatus();
            else SetStatus("Scan incomplete; showing partial results.", "الفحص غير مكتمل؛ تُعرض نتائج جزئية.");
            activity.Write(snapshot.IsComplete ? "INFO" : "WARNING",L($"Application scan completed: {snapshot.Count} entries.","اكتمل فحص البرامج. العناصر: "+DisplayFormat.Isolate(DisplayFormat.Number(snapshot.Count))));

            // Preserve the previous snapshot when this scan was incomplete so the
            // next successful scan can still evaluate removals correctly.
            if (snapshot.IsComplete) await Task.Run(()=>InventorySnapshotService.Save(null,snapshot.Programs));
        }
        catch (OperationCanceledException) { activity.Write("INFO", "Application scan cancelled."); }
        catch (Exception ex) { SetStatus("Could not load applications. Refresh and check access permissions.","تعذر تحميل البرامج. حدّث القائمة وتحقق من صلاحيات الوصول."); activity.Write("ERROR",Status.Text);CrashDiagnostics.Record("Inventory refresh",ex); }
        finally { if(request==scanGeneration){refreshingInventory=false; UpdateActions();} }
    }

    /// <summary>
    /// Confirms external removals using persisted absence state. A removal is
    /// recorded only once, and only after it has been verified either by a
    /// missing installation folder or by a second successful scan.
    /// </summary>
    private async Task ProcessExternalRemovalsAsync(IReadOnlyList<InstalledProgram> previous, IReadOnlyList<InstalledProgram> current)
    {
        var pending = InventorySnapshotService.LoadPending()
            .GroupBy(entry => ExternalRemovalDetector.IdentityKey(entry.Program), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
        var handled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var recentHistory = (await history.LoadAsync())
            .Where(entry => (DateTimeOffset.Now - entry.RemovedAt).TotalHours <= 24)
            .ToArray();

        foreach (var item in previous)
        {
            if (current.Any(candidate => ExternalRemovalDetector.StillPresent(item, candidate))) continue;
            string key = ExternalRemovalDetector.IdentityKey(item);
            handled.Add(key);
            if (recentHistory.Any(entry => UninstallHistoryService.Matches(entry, item)))
            {
                pending.Remove(key);
                continue;
            }
            pending.TryGetValue(key, out var existing);
            int prior = existing?.AbsenceCount ?? 0;
            var decision = ExternalRemovalDetector.Evaluate(item, current, prior);
            if (decision == ExternalRemovalDecision.Confirmed)
            {
                pending.Remove(key);
                await RecordExternalRemovalAsync(item);
            }
            else if (decision == ExternalRemovalDecision.Pending)
            {
                pending[key] = new PendingRemoval(item, existing?.FirstSeen ?? DateTimeOffset.Now, prior + 1);
            }
            else
            {
                pending.Remove(key);
            }
        }

        // Pending entries are no longer in the snapshot (it is replaced after
        // every successful scan), so they must be evaluated independently.
        foreach (string key in pending.Keys.ToArray())
        {
            if (handled.Contains(key)) continue;
            var entry = pending[key];
            if (current.Any(candidate => ExternalRemovalDetector.StillPresent(entry.Program, candidate)))
            {
                pending.Remove(key);
                continue;
            }
            int prior = entry.AbsenceCount;
            var decision = ExternalRemovalDetector.Evaluate(entry.Program, current, prior);
            if (decision == ExternalRemovalDecision.Confirmed)
            {
                pending.Remove(key);
                await RecordExternalRemovalAsync(entry.Program);
            }
            else if (decision == ExternalRemovalDecision.Pending)
            {
                pending[key] = entry with { AbsenceCount = prior + 1 };
            }
            else
            {
                pending.Remove(key);
            }
        }

        InventorySnapshotService.SavePending(null, pending.Values);
    }

    private async Task RecordExternalRemovalAsync(InstalledProgram item)
    {
        var external = item with { Source = "External" };
        var capture = await history.CaptureAsync(external);
        if (await history.RecordAsync(capture))
            activity.Write("INFO", "Recorded external removal: " + item.Name);
    }
    private void SearchChanged(object sender, TextChangedEventArgs e) => RefreshFilter();

    private void ConfigureSortSelector()
    {
        updatingSortLanguage=true;
        SortSelector.Items.Clear();
        SortSelector.Items.Add(L("Name (A–Z)", "الاسم (أ–ي)"));
        SortSelector.Items.Add(L("Largest First", "الأكبر حجمًا أولًا"));
        SortSelector.Items.Add(L("Smallest First", "الأصغر حجمًا أولًا"));
        SortSelector.SelectedIndex = deepSort switch { "sizeDesc" => 1, "sizeAsc" => 2, _ => 0 };
        updatingSortLanguage=false;
    }

    private bool updatingSortLanguage;
    private void SortChanged(object sender, SelectionChangedEventArgs e)
    {
        if (updatingSortLanguage || SortSelector.SelectedIndex < 0) return;
        deepSort = SortSelector.SelectedIndex switch { 1 => "sizeDesc", 2 => "sizeAsc", _ => "name" };
        try
        {
            var current = settingsService.Load();
            settingsService.Save(current with{DeepUninstallerSort=deepSort});
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        if (List.ItemsSource is IEnumerable<ProgramCard> cards) ApplyDeepSort(cards.ToList());
    }

    private void ApplyDeepSort(List<ProgramCard> cards)
    {
        gestureRevision++;
        cards.Sort((a, b) =>
        {
            if (deepSort == "sizeDesc" || deepSort == "sizeAsc")
            {
                bool aKnown = a.MeasuredSizeKb.HasValue;
                bool bKnown = b.MeasuredSizeKb.HasValue;
                if (!aKnown && !bKnown) return string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase);
                if (!aKnown) return 1;
                if (!bKnown) return -1;
                int result = a.MeasuredSizeKb!.Value.CompareTo(b.MeasuredSizeKb!.Value);
                if (deepSort == "sizeDesc") result = -result;
                return result != 0 ? result : string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase);
            }
            return string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase);
        });
        var selected=List.SelectedItems.Cast<ProgramCard>().Select(c=>c.Program).ToArray();
        applyingSelection=true;
        try
        {
            List.ItemsSource = cards;
            view = CollectionViewSource.GetDefaultView(cards);
            view.Filter = FilterCard;
            foreach(var card in List.Items.OfType<ProgramCard>())
                if(selected.Any(p=>SameSelection(p,card.Program)))List.SelectedItems.Add(card);
            if(selectionAnchor is not null&&!view.Contains(selectionAnchor))selectionAnchor=null;
        }
        finally { applyingSelection=false; }
        SelectionChanged(List,null!);
    }

    private bool IsGame(InstalledProgram program) =>
        GameClassificationService.IsGame(program);
    private bool IsVerifiedSteamGame(InstalledProgram program)
    {
        if (!program.Identifier.StartsWith("steam:", StringComparison.OrdinalIgnoreCase)) return false;
        string appId = program.Identifier["steam:".Length..];
        return appId.Length > 0 && appId.All(char.IsAsciiDigit) && appId != "0";
    }

    private long selectionRevision;
    private SmartUninstallDecision? selectionDecision;
    private async void SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (applyingSelection || (e is not null && RejectIncompatibleSelection(e))) return;
        long revision=++selectionRevision;
        var card=List.SelectedItem as ProgramCard;
        bool advancedRelevant=advancedCard!=null&&advancedPlan!=null&&
            (card==null||UninstallVerificationService.Matches(card.Program,advancedCard.Program));
        advancedDeepRemoval.Visibility=advancedRelevant?Visibility.Visible:Visibility.Collapsed;
        advancedDeepRemoval.IsEnabled=advancedRelevant&&!busy&&monitorCancellation==null;
        
        Games.IsEnabled=Deep.IsEnabled=false;
        ToolTipService.SetShowOnDisabled(Games,true);ToolTipService.SetShowOnDisabled(Deep,true);
        SelectedDetails.Text="";SteamDb.Visibility=Visibility.Collapsed;selectionDecision=null;
        if(List.SelectedItems.Count==1)
            language.Set(SelectedDetails,TextBlock.TextProperty,lang=>BidiText.Localize(lang,"Selected: ","المحدد: ")+DisplayFormat.Isolate("1"));
        else language.Set(SelectedDetails,TextBlock.TextProperty,_=>"");
        if(e is not null&&!SelectionLocked) ShowSelectionStatus();
        if(card==null||busy||batchActive||refreshingInventory||monitorCancellation!=null)return;
        if(List.SelectedItems.Count>1){await EvaluateBatchActionsAsync(revision);return;}
        var records=(List.ItemsSource as IEnumerable<ProgramCard>??Array.Empty<ProgramCard>()).Select(c=>c.Program).ToArray();
        try
        {
            var decision=await Task.Run(()=>SmartUninstallSelectionService.Evaluate(card.Program,records),cancellation.Token);
            if(revision!=selectionRevision||busy||batchActive||refreshingInventory||cancellation.IsCancellationRequested||!ReferenceEquals(List.SelectedItem,card))return;
            selectionDecision=decision;
            Games.IsEnabled=decision.GamesEnabled&&!advancedRelevant;
            Deep.IsEnabled=decision.DeepEnabled&&!advancedRelevant;

            Games.ToolTip=decision.Tooltip(UninstallMethod.Games,arabic);
            Deep.ToolTip=decision.Tooltip(UninstallMethod.Deep,arabic);

            if(e is not null)SetStatus(decision.Explanation);
            if(IsVerifiedSteamGame(card.Program))
            {
                language.Set(SelectedDetails,TextBlock.TextProperty,lang=>BidiText.Localize(lang,"Steam App ID: ","معرف Steam App ID: ")+DisplayFormat.Isolate(card.Program.Identifier[6..]));SteamDb.Visibility=Visibility.Visible;
            }
        }
        catch(OperationCanceledException){ }
        catch(Exception ex)
        {
            if(revision!=selectionRevision)return;
            SetStatus("Removal capabilities could not be verified. Refresh the inventory.","تعذر التحقق من طرق الإزالة. حدّث قائمة البرامج.");
            activity.Write("WARNING","Smart uninstall selection failed: "+ex.GetType().Name);
            CrashDiagnostics.Record("Removal selection",ex);
        }
    }
    private async void DeepClick(object sender,RoutedEventArgs e)
    {
        if(!Deep.IsEnabled)return;
        await UninstallSelectionAsync(true);
    }
    private async Task AdvancedDeepRemovalAsync()
    {
        if(busy||monitorCancellation!=null||advancedCard is null||advancedPlan is null)return;
        if(!Operation.Wait(0))
        {SetStatus("Another removal or its official uninstaller is still running. Close or finish it before recovery.","ما زالت إزالة أخرى أو مزيلها الرسمي قيد التشغيل. أكملها أو أغلقها قبل الاستعادة.");activity.Write("INFO",Status.Text);return;}
        if(List.SelectedItem is ProgramCard selected&&!UninstallVerificationService.Matches(selected.Program,advancedCard.Program))
        {Operation.Release();return;}
        await RunDirectPassAsync(advancedCard, advancedPlan);
    }

    private async Task RunDirectPassAsync(ProgramCard card,RemovalPlan? retry,RemovalPlan? preparedPlan=null,IReadOnlyList<InstalledProgram>? preparedInventory=null,bool failedOfficialFallback=false,RemovalOperationReporter? reporter=null)
    {
        busy=true; UpdateActions();
        removalCancelObserved=false;
        using var cts=CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token);directCancellation=cts;
        SetRemovalControl(true);
        recheckContexts.Remove(card.Name);
        EnsureLiveWindow(card.Name);
        reporter??=CreateReporter(card.Name);
        activeReporter=reporter;
        lastLeftoverResult=null;lastUninstallReport=null;lastQuarantinedItems=0;SetVerificationDetail(null,null);
        lastRemovalSnapshot=null;lastRemovalVerified=false;lastRouteStore=false;
        operationOutcome=BatchItemOutcome.Failed;
        RemovalPlan? plan=retry??preparedPlan;
        try
        {
            var current=preparedInventory??await ReadRemovalInventoryAsync(cts.Token);
            var analyzing=reporter.Snapshot(RemovalStage.Analyzing);
            if(analyzing?.State != RemovalStageState.Completed)
                reporter.Report(RemovalStage.Analyzing,RemovalStageState.Running,"Checking removal capabilities and preparing the verified plan");
            if(retry==null)
            {
                var decision=await Task.Run(()=>SmartUninstallSelectionService.Evaluate(card.Program,current),cts.Token);
                if(!decision.DeepEnabled||(decision.UsesOfficialUninstaller&&!failedOfficialFallback))
                {
                    reporter.Report(RemovalStage.Analyzing,RemovalStageState.Failed,decision.Explanation(arabic));
                    SetStatus(decision.Explanation);return;
                }
            }
            var engine=new RemovalEngine();
            if(plan==null)
            {
                // Planning is read-only. Capture every identity before the first deletion.
                SetStatus("Preparing verified removal plan…","جارٍ تجهيز خطة الإزالة المتحقق منها…");
                var snapshot=await new SharedLeftoverScanner().CaptureAsync(card.Program,cts.Token,includePersonalData:true);
                plan=await engine.PlanAsync(snapshot,current,true,cts.Token);

            }
            reporter.Report(RemovalStage.Analyzing,RemovalStageState.Completed,"Removal plan prepared",examined:plan.Files.Count,found:plan.Files.Count+plan.Directories.Count);
            reporter.Report(RemovalStage.OfficialUninstaller,RemovalStageState.Skipped,"Direct removal route; the official uninstaller is not used");
            HashSet<string>? authorizedCleanup=null;
            if(retry!=null)
            {
                authorizedCleanup=new HashSet<string>(advancedScope??new(),StringComparer.OrdinalIgnoreCase);
                var latest=await engine.InspectAsync(plan,current,cts.Token);
                var added=latest.Where(c=>!authorizedCleanup.Contains(c.Category+"|"+c.Path)).ToArray();
                if(added.Length>0)
                {
                    string message=L("New verified cleanup targets were discovered outside the previous cleanup scope:\n\n","اكتُشفت عناصر تنظيف متحقق منها خارج النطاق السابق:\n\n")+
                        string.Join("\n",added.Select(c=>c.Category+": "+c.Path))+L("\n\nAuthorize these additional targets?","\n\nالسماح بتنظيف هذه العناصر الإضافية؟");
                    if(MessageBox.Show(Window.GetWindow(this),message,"Polar Uninstaller",MessageBoxButton.YesNo,MessageBoxImage.Warning)!=MessageBoxResult.Yes)return;
                    authorizedCleanup.UnionWith(added.Select(c=>c.Category+"|"+c.Path));
                }
            }
            var capture=await history.CaptureAsync(card.Program,token:cts.Token,knownSizeBytes:KnownHistorySize(card));
            if(retry!=null&&plan.Root!=null)
            {
                var running=await Task.Run(()=>DirectRemovalService.RunningProcesses(plan.Root),cts.Token);
                if(running.Count>0)
                {
                    string message=L("These application-owned processes may lock the remaining files:\n","قد تمنع عمليات البرنامج التالية حذف الملفات المتبقية:\n")+
                        string.Join("\n",running)+L("\n\nClose these specific processes?","\n\nإغلاق هذه العمليات المحددة؟");
                    if(MessageBox.Show(Window.GetWindow(this),message,"Polar Uninstaller",MessageBoxButton.YesNo,MessageBoxImage.Warning)==MessageBoxResult.Yes)
                        foreach(string entry in running)
                        {
                            int start=entry.LastIndexOf('(');
                            if(start<0||!int.TryParse(entry[(start+1)..].TrimEnd(')'),out int pid))continue;
                            try
                            {
                                using var process=Process.GetProcessById(pid);
                                // Re-check the live image path; a stale PID/name is not authority.
                                string? image=process.MainModule?.FileName;
                                if(image!=null&&image.StartsWith(plan.Root.TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase))
                                {process.Kill();await process.WaitForExitAsync(cts.Token);}
                            }
                            catch(Exception ex)when(ex is Win32Exception or InvalidOperationException or ArgumentException)
                            {activity.Write("WARNING",L("Could not close an application process: ","تعذر إغلاق إحدى عمليات البرنامج: ")+entry);}
                        }
                }
            }
            SetRemovalControl(true);
            SetStatus("Removing verified resources…","جارٍ إزالة الموارد المتحقق منها…");
            activity.Write("INFO",L("Removal plan: ","خطة الإزالة: ")+card.Name+" · "+card.Program.Publisher+" · "+(plan.Root??card.Program.Location));
            var progress=new Progress<string>(n=>SetStatus(lang => BidiText.Localize(lang,"Removed files: ","الملفات المحذوفة: ") + DisplayFormat.Directional(n,lang)));
            var pass=await engine.ExecuteAsync(plan,current,progress,cts.Token,authorizedCleanup,reporter:reporter,deferVerificationTerminal:true);
            await Task.Run(()=>
            {
                foreach(var message in pass.Cleanup.Messages)
                    activity.Write(message.StartsWith("Removed",StringComparison.Ordinal)?"INFO":"WARNING",LocalizeRemovalMessage(message));
            });
            await FinishDirectPassAsync(card,pass,capture,cts.Token,reporter);
        }
        catch(OperationCanceledException)
        {
            removalCancelObserved=true;
            operationOutcome=BatchItemOutcome.Manual;
            SetStatus("Removal cancelled. Completed deletions cannot be undone.","أُلغيت الإزالة. لا يمكن التراجع عن العناصر المحذوفة.");
            activity.Write("WARNING",Status.Text);
            if(plan!=null)await RetainEligibleContextAsync(card,plan);
        }
        catch(Exception ex)when(RemovalEngine.IsItemError(ex)||ex is Win32Exception)
        {
            operationOutcome=BatchItemOutcome.Failed;
            SetStatus("Removal could not be completed. Review the Activity Log.","تعذر إكمال الإزالة. راجع سجل النشاط.");
            activity.Write("ERROR",LocalizeRemovalMessage(RemovalEngine.Reason(ex)));
            if(plan!=null)await RetainEligibleContextAsync(card,plan);
        }
        finally
        {
            directCancellation=null;SetRemovalControl(false);busy=false;Operation.Release();
            UpdateActions();
            if(!batchActive){FinishLiveProgram(card,operationOutcome);FinishLiveWindow();}
        }
    }

    private async Task<IReadOnlyList<InstalledProgram>> ReadRemovalInventoryAsync(CancellationToken token)
    {
        var windows = new WindowsInventoryService().GetInstalledAsync(token);
        var games = new LauncherInventoryService().GetInstalledAsync(token);
        var store = StorePackageService.GetInstalledAsync(token);
        await Task.WhenAll(windows, games, store);
        return await Task.Run(() => InventoryMerger.Merge(windows.Result.Concat(games.Result).Concat(store.Result), token), token);
    }

    private async Task RetainEligibleContextAsync(ProgramCard card,RemovalPlan plan)
    {
        try
        {
            var current=await ReadRemovalInventoryAsync(CancellationToken.None);
            var candidates=await new RemovalEngine().InspectAsync(plan,current,CancellationToken.None);
            SetAdvancedContext(card,plan,candidates.Count>0,candidates);
        }
        catch(Exception ex)when(RemovalEngine.IsItemError(ex))
        {activity.Write("WARNING",L("Remaining targets could not be verified; no advanced cleanup was enabled.","تعذر التحقق من العناصر المتبقية؛ لم تُفعّل الإزالة المتقدمة."));}
    }

    private void SetAdvancedContext(ProgramCard card,RemovalPlan plan,bool eligible,IReadOnlyList<LeftoverCandidate>? candidates=null)
    {
        advancedCard=eligible?card:null;advancedPlan=eligible?plan:null;
        advancedScope=eligible?(candidates??Array.Empty<LeftoverCandidate>()).Select(c=>c.Category+"|"+c.Path).ToHashSet(StringComparer.OrdinalIgnoreCase):null;
        if(eligible&&advancedScope!=null)advancedScope.UnionWith(plan.Directories.Select(path=>"Folder|"+path));
        if(eligible&&advancedScope!=null)advancedScope.UnionWith(plan.Files.Select(file=>"File|"+file.Path));
        advancedDeepRemoval.ToolTip=eligible?card.Name:null;
        UpdateActions();
    }

    private static void MarkVerificationComplete(RemovalOperationReporter? reporter,string message)
    {
        if(reporter==null)return;
        reporter.DiscardDeferredTerminal(RemovalStage.Verification);
        reporter.Report(RemovalStage.Verification,RemovalStageState.Completed,message,examined:1,processed:1);
    }

    private async Task FinishDirectPassAsync(ProgramCard card,RemovalPass pass,UninstallHistoryCapture? capture,CancellationToken token,RemovalOperationReporter? reporter=null)
    {
        var current=await ReadRemovalInventoryAsync(token);
        var verification=UninstallVerificationService.Assess(card.Program,current);
        bool executable=UninstallVerificationService.AnyExecutablePresent(pass.Plan.Snapshot.Executables);
        var probe=await Task.Run(()=>UninstallMonitorService.Probe(card.Program,pass.Plan.Snapshot),token);
        lastRemovalSnapshot=pass.Plan.Snapshot;lastRouteStore=false;
        const string directDetail="Unified verified direct removal";
        bool gone=!verification.Incomplete&&probe.Confirmed&&!executable;
        if(!gone&&!verification.Incomplete&&!executable&&!verification.Registered&&
            !probe.LauncherRecordPresent&&!probe.MainExecutablePresent&&!probe.AwaitingSteamPayload&&!probe.SteamPayloadTimedOut)
        {
            // The uninstall registration and executable are gone; a non-empty
            // folder is leftover content for the verified leftover scan below,
            // not evidence that the application is still installed.
            gone=true;
        }
        var reportProbe=gone&&!probe.Confirmed?probe with{Confirmed=true}:probe;
        var report=UninstallReportService.FromProbe(card.Program,reportProbe,pass.Cleanup,
            directDetail,verification.Incomplete);
        lastDirectReport=report;lastUninstallReport=report;SetVerificationDetail(report);
        lastQuarantinedItems=pass.Cleanup.Quarantined;
        WriteReport(report);
        // The final inventory was already read above. Preserve the current
        // rows/context; RemoveCard publishes a verified removal and refreshes
        // the shared inventory without rebuilding this page a second time.
        lastRemovalVerified=gone;
        if(gone)
        {
            operationOutcome=BatchItemOutcome.Succeeded;
            RemoveCard(card,pass.Plan.Snapshot.Executables);
            if(capture!=null)await RecordHistoryAsync(card,capture);
        }
        else
            reporter?.DeferTerminal(RemovalStage.Verification,RemovalStageState.Incomplete,
                "Removal verification did not confirm the program is completely gone",
                explanation: RemovalStageExplanationFactory.Create(
                    verification.Incomplete
                        ? "The installation state could not be read completely, so removal could not be verified."
                        : "The uninstall registration, installation folder or executable still indicates that the application remains.",
                    verification.Incomplete
                        ? "تعذرت قراءة حالة التثبيت بالكامل؛ لذلك لم يمكن التحقق من الإزالة."
                        : "ما زال تسجيل إلغاء التثبيت أو مجلد التثبيت أو الملف التنفيذي يشير إلى بقاء التطبيق.",
                    $"{pass.Cleanup.Removed} verified item(s) were handled; preserved personal data was not deleted.",
                    $"عُولج {pass.Cleanup.Removed} من العناصر المتحقق منها؛ ولم تُحذف البيانات الشخصية المحفوظة.",
                    "Removal is not confirmed; review the remaining program state and re-run the checks.",
                    "لم تتأكد الإزالة؛ راجع حالة البرنامج المتبقية ثم أعد تشغيل الفحوص.",
                    LocalizeProbe(probe,false)));
        var remaining=await new RemovalEngine().InspectAsync(pass.Plan,current,token);
        SetAdvancedContext(card,pass.Plan,remaining.Count>0,remaining);
        DeepLeftoverResult? review=null;
        if(gone) review=await CleanVerifiedLeftoversAsync(pass.Plan.Snapshot,current,token,reporter);
        lastLeftoverResult=review;
        if(review!=null)lastQuarantinedItems+=review.Quarantined;
        SetReviewedStatus(report,review);
    }

    private async Task<DeepLeftoverResult?> CleanVerifiedLeftoversAsync(UninstallSnapshot snapshot,
        IReadOnlyList<InstalledProgram> inventory,CancellationToken token,RemovalOperationReporter? reporter=null,
        bool reportVerification=true)
    {
        // Single and batch use this exact same engine path, scan depth,
        // classification and apply logic. There is no batch shortcut.
        // Leftover checks always run to full completion; only the user's own
        // cancellation stops them. Both phases run entirely off the UI thread.
        try
        {
            SetStatus("Scanning verified leftovers…","جارٍ فحص البقايا المتحقق منها…");
            var service=new DeepLeftoverService(quarantine:quarantine);
            DeepLeftoverScan scan;
            try { scan=await Task.Run(()=>service.ScanWithReportAsync(snapshot,inventory,removalVerified:true,token,reporter),token); }
            catch(OperationCanceledException) when(!token.IsCancellationRequested)
            {
                throw;
            }
            var candidates=scan.Candidates;
            if(scan.IsPartial)
            {
                string reasons=string.Join(" | ",scan.PartialReasons.Take(5));
                activity.WriteBilingual("WARNING",
                    $"Deep leftover scan is PARTIAL ({scan.PartialReasons.Count} reason(s)); results are incomplete: {reasons}",
                    $"فحص البقايا العميق جزئي ({DisplayFormat.Isolate(DisplayFormat.Number(scan.PartialReasons.Count))} سبب)؛ النتائج غير مكتملة: {reasons}");
                if(reportVerification)
                    reporter?.DeferTerminal(RemovalStage.Verification,RemovalStageState.Incomplete,
                        "Removal verified, but the deep leftover scan was partial: "+string.Join(" | ",scan.PartialReasons.Take(3)),
                        explanation: RemovalStageExplanationFactory.Partial("deep leftover scan", "فحص البقايا العميق", scan.PartialReasons,
                            "The program removal was verified gone; readable leftover locations were classified and safe items were handled.",
                            "تم التحقق من زوال البرنامج؛ وصُنّفت مواقع البقايا القابلة للقراءة وعُولجت العناصر الآمنة.",
                            "Unreadable leftovers and entries beyond the scan limits remain unchecked; re-run the checks after resolving the reported cause.",
                            "البقايا غير المقروءة والعناصر التي تجاوزت حدود الفحص تبقى غير مفحوصة؛ أعد تشغيل الفحوص بعد معالجة السبب المذكور."));
            }
            if(candidates.Count==0)
            {
                reporter?.DeferTerminal(RemovalStage.QuarantineOrDelete,RemovalStageState.Skipped,
                    scan.IsPartial?"Deep scan was partial; no confirmed leftover was available for quarantine":"No verified leftover was found for quarantine",
                    explanation: scan.IsPartial
                        ? RemovalStageExplanationFactory.Create(
                            "The deep scan was partial and found no confirmed leftover to quarantine.",
                            "كان الفحص العميق جزئيًا ولم يجد بقايا مؤكدة لحجرها.",
                            "No leftover was quarantined or modified by this step.",
                            "لم يُحجر أي leftover أو يُعدّل في هذه الخطوة.",
                            "Unchecked locations remain unverified; re-run the checks to finish the partial scan.",
                            "المواقع غير المفحوصة تبقى غير متحقق منها؛ أعد تشغيل الفحوص لإكمال الفحص الجزئي.")
                        : RemovalStageExplanationFactory.Create(
                            "No verified leftover remained to quarantine.",
                            "لم تبقَ بقايا متحقق منها لحجرها.",
                            "The verified removal left no confirmed routine leftover requiring quarantine.",
                            "لم تُخلّف الإزالة المتحقق منها أي بقايا روتينية مؤكدة تحتاج إلى حجر.",
                            "Nothing needed quarantine from this scope; protected and uncertain data is never removed automatically.",
                            "لا شيء يحتاج إلى حجر في هذا النطاق؛ البيانات المحمية وغير المؤكدة لا تُحذف تلقائيًا."));
                return null;
            }
            token.ThrowIfCancellationRequested();
            var confirmed=candidates.Where(c=>c.Classification==DeepLeftoverClass.Confirmed&&c.Selectable).ToList();
            var needsReview=candidates.Where(c=>c.Classification==DeepLeftoverClass.NeedsReview).ToList();
            var protectedItems=candidates.Where(c=>c.Classification==DeepLeftoverClass.Protected).ToList();
            // Automatic execution: only verified Confirmed leftovers are
            // processed. Ambiguous/NeedsReview and Protected items are always
            // preserved without a leftover-review dialog or manual selection.
            var selected=new List<DeepLeftoverCandidate>(confirmed);
            var unapproved=needsReview;
            if(protectedItems.Count>0)
            {
                string sample=string.Join(" | ",protectedItems.Take(5).Select(item=>item.Category+": "+item.Path));
                activity.WriteBilingual("INFO",
                    $"Protected leftovers kept ({protectedItems.Count}): {sample}"+(protectedItems.Count>5?" …":""),
                    $"احتُفظ بالبقايا المحمية ({DisplayFormat.Isolate(DisplayFormat.Number(protectedItems.Count))}): {sample}"+(protectedItems.Count>5?" …":""));
            }
            if(unapproved.Count>0)
            {
                string sample=string.Join(" | ",unapproved.Take(5).Select(item=>item.Category+": "+item.Path));
                activity.WriteBilingual("WARNING",
                    $"Leftovers needing explicit review were preserved ({unapproved.Count}): {sample}"+(unapproved.Count>5?" …":""),
                    $"احتُفظ ببقايا تحتاج إلى مراجعة صريحة ({DisplayFormat.Isolate(DisplayFormat.Number(unapproved.Count))}): {sample}"+(unapproved.Count>5?" …":""));
            }
            if(selected.Count==0)
            {
                bool onlyProtected=protectedItems.Count>0&&unapproved.Count==0;
                activity.WriteBilingual("INFO",
                    onlyProtected?$"Only protected leftovers remain ({protectedItems.Count}); they were preserved."
                        :$"No confirmed leftover remained for automatic processing; {unapproved.Count} uncertain item(s) and {protectedItems.Count} protected item(s) were preserved.",
                    onlyProtected?$"لم تبقَ إلا بقايا محمية ({DisplayFormat.Isolate(DisplayFormat.Number(protectedItems.Count))})؛ تم الاحتفاظ بها."
                        :$"لم تبقَ بقايا مؤكدة للمعالجة التلقائية؛ حُفظ {DisplayFormat.Isolate(DisplayFormat.Number(unapproved.Count))} عنصر غير مؤكد و{DisplayFormat.Isolate(DisplayFormat.Number(protectedItems.Count))} عنصر محمي.");
                reporter?.DeferTerminal(RemovalStage.QuarantineOrDelete,RemovalStageState.Skipped,"No confirmed leftover was available; uncertain and protected items were preserved",
                    explanation: RemovalStageExplanationFactory.Create(
                        "No automatically removable leftover remained; uncertain and protected items were preserved.",
                        "لم تبقَ بقايا قابلة للإزالة التلقائية؛ حُفظت العناصر غير المؤكدة والمحمية.",
                        "All confirmed safe leftovers that were found were processed; uncertain and protected data was kept intact.",
                        "عُولجت كل البقايا الآمنة المؤكدة التي وُجدت؛ وحُفظت البيانات غير المؤكدة والمحمية سليمة.",
                        "Preserved uncertain items remain for explicit review in Quarantine; nothing uncertain was deleted.",
                        "تبقى العناصر غير المؤكدة المحفوظة للمراجعة الصريحة في الحجر؛ لم يُحذف أي عنصر غير مؤكد."));
                var keptPaths=unapproved.Select(c=>c.Path).Concat(protectedItems.Select(c=>c.Path)).ToArray();
                return new DeepLeftoverResult(0,keptPaths.Length,0,0,
                    Array.Empty<string>(),keptPaths,Array.Empty<string>(),keptPaths,Array.Empty<string>())
                {
                    ProtectedExcluded=protectedItems.Count,ProtectedPaths=protectedItems.Select(c=>c.Path).ToArray(),
                    NeedsReview=unapproved.Count,Partial=scan.IsPartial,PartialReasons=scan.PartialReasons
                };
            }
            var progress=new Progress<string>(path=>SetStatus(lang=>
                BidiText.Localize(lang,"Quarantining verified leftovers… ","جارٍ عزل البقايا المتحقق منها… ")+DisplayFormat.Directional(path,lang)));
            DeepLeftoverResult result;
            result=await Task.Run(()=>service.ApplyAsync(selected,progress,token,reporter,scan.IsPartial,scan.PartialReasons,deferTerminal:true),token);
            result=result with
            {
                ProtectedExcluded=protectedItems.Count,
                ProtectedPaths=protectedItems.Select(c=>c.Path).ToArray(),
                NeedsReview=unapproved.Count,
                Partial=scan.IsPartial,
                PartialReasons=scan.PartialReasons
            };
            foreach(string message in result.Messages)activity.Write(result.Failed>0?"WARNING":"INFO",LocalizeRemovalMessage(message));
            if(result.Failed>0&&reportVerification)
                reporter?.DeferTerminal(RemovalStage.Verification,RemovalStageState.Incomplete,
                    $"Removal verified, but {result.Failed} leftover item(s) could not be cleaned",
                    explanation: RemovalStageExplanationFactory.Create(
                        $"The removal was verified, but {result.Failed} verified leftover item(s) could not be cleaned and remain in place.",
                        $"تم التحقق من الإزالة، لكن تعذر تنظيف {result.Failed} من عناصر البقايا المتحقق منها وبقيت في مكانها.",
                        "The program removal itself was verified; every readable location was assessed and safe leftovers were handled.",
                        "تم التحقق من إزالة البرنامج نفسه؛ وقُيّم كل موقع قابل للقراءة وعُولجت البقايا الآمنة.",
                        "The failed leftover items remain in place and are still unchecked cleanup; resolve the cause (for example close the locking process) and re-run the checks.",
                        "عناصر البقايا التي تعذر تنظيفها بقيت في مكانها وما زالت تنظيفًا غير مكتمل؛ عالج السبب (مثل إغلاق العملية التي تقفلها) ثم أعد تشغيل الفحوص.",
                        string.Join(" | ", result.FailedPaths.Take(4))));
            string severity=result.Failed>0||unapproved.Count>0||scan.IsPartial?"WARNING":"INFO";
            activity.WriteBilingual(severity,
                $"Post-uninstall leftover cleanup: processed {result.Removed} (quarantined {result.Quarantined}, empty folders removed {result.Removed-result.Quarantined}), skipped {result.Skipped}, failed {result.Failed}, protected kept {result.ProtectedExcluded}, needs review {result.NeedsReview}, moved {DisplayFormat.Size(result.ReclaimedBytes,false)}, deep scan {(scan.IsPartial?"PARTIAL":"complete")}.",
                $"تنظيف بقايا ما بعد الإزالة: عُولج {DisplayFormat.Isolate(DisplayFormat.Number(result.Removed))} (حُجر {DisplayFormat.Isolate(DisplayFormat.Number(result.Quarantined))}، وحُذفت المجلدات الفارغة {DisplayFormat.Isolate(DisplayFormat.Number(result.Removed-result.Quarantined))})، وتُجاوز {DisplayFormat.Isolate(DisplayFormat.Number(result.Skipped))}، وفشل {DisplayFormat.Isolate(DisplayFormat.Number(result.Failed))}، واحتُفظ بـ{DisplayFormat.Isolate(DisplayFormat.Number(result.ProtectedExcluded))} محمي، ويحتاج {DisplayFormat.Isolate(DisplayFormat.Number(result.NeedsReview))} إلى مراجعة، ونُقل {DisplayFormat.Size(result.ReclaimedBytes,true)}، والفحص العميق {(scan.IsPartial?"جزئي":"مكتمل")}.");
            return result;
        }
        catch(OperationCanceledException)
        {
            reporter?.DeferTerminal(RemovalStage.QuarantineOrDelete,RemovalStageState.Incomplete,"Post-uninstall leftover cleanup was cancelled",
                explanation: RemovalStageExplanationFactory.Create(
                    "The post-uninstall leftover check was cancelled before it finished.",
                    "أُلغي فحص بقايا ما بعد الإزالة قبل أن يكتمل.",
                    "The program removal was already completed before cancellation.",
                    "كانت إزالة البرنامج قد اكتملت قبل الإلغاء.",
                    "Any remaining leftover check was not finished; re-run the checks if you want them completed.",
                    "أي فحص متبقٍ للبقايا لم يكتمل؛ أعد تشغيل الفحوص إذا أردت إكمالها."));
            if(reportVerification)
                reporter?.DeferTerminal(RemovalStage.Verification,RemovalStageState.Incomplete,"Removal verified; leftover cleanup was cancelled",
                    explanation: RemovalStageExplanationFactory.Create(
                        "The removal was verified, but the leftover check was cancelled before completion.",
                        "تم التحقق من الإزالة، لكن فحص البقايا أُلغي قبل اكتماله.",
                        "The removal itself was verified before cancellation.",
                        "تم التحقق من الإزالة نفسها قبل الإلغاء.",
                        "Leftover verification did not finish; re-run the checks to complete it.",
                        "لم يكتمل التحقق من البقايا؛ أعد تشغيل الفحوص لإكماله."));
            activity.Write("WARNING",L("Post-uninstall leftover cleanup was cancelled.","أُلغي تنظيف بقايا ما بعد الإزالة."));
            return null;
        }
        catch(Exception ex) when(RemovalEngine.IsItemError(ex)||ex is System.ComponentModel.Win32Exception)
        {
            reporter?.DeferTerminal(RemovalStage.QuarantineOrDelete,RemovalStageState.Failed,"Leftover cleanup stopped: "+ex.GetType().Name,
                explanation: RemovalStageExplanationFactory.Create(
                    "Leftover cleanup stopped unexpectedly: " + ex.GetType().Name,
                    "توقف تنظيف البقايا بشكل غير متوقع: " + ex.GetType().Name,
                    "No further cleanup item was processed after the failure; earlier results remain valid.",
                    "لم تُعالج أي عنصر تنظيف آخر بعد الفشل؛ تبقى النتائج السابقة صالحة.",
                    "The unfinished leftover cleanup remains unchecked; re-run the checks to try again.",
                    "تنظيف البقايا غير المكتمل يبقى غير مفحوص؛ أعد تشغيل الفحوص للمحاولة مرة أخرى.",
                    ex.GetType().Name));
            if(reportVerification)
                reporter?.DeferTerminal(RemovalStage.Verification,RemovalStageState.Incomplete,"Removal verified; leftover cleanup stopped: "+ex.GetType().Name,
                    explanation: RemovalStageExplanationFactory.Create(
                        "The removal was verified, but the leftover cleanup stopped: " + ex.GetType().Name,
                        "تم التحقق من الإزالة، لكن تنظيف البقايا توقف: " + ex.GetType().Name,
                        "The removal itself was verified before the cleanup stopped.",
                        "تم التحقق من الإزالة نفسها قبل توقف التنظيف.",
                        "Leftover verification did not finish; re-run the checks to try again.",
                        "لم يكتمل التحقق من البقايا؛ أعد تشغيل الفحوص للمحاولة مرة أخرى."));
            activity.Write("WARNING",L("Post-uninstall leftover cleanup could not finish: ","تعذر إكمال تنظيف بقايا ما بعد الإزالة: ")+ex.GetType().Name);
            CrashDiagnostics.Record("Post-uninstall leftover cleanup",ex);
            return null;
        }
    }

    private void SetReviewedStatus(UninstallReport report,DeepLeftoverResult? review)
    {
        SetStatus(lang =>
        {
            string baseline=report.Summary(lang);
            if(review==null)return baseline;
            string failed=review.Failed>0
                ? BidiText.Localize(lang,$" · failed {review.Failed}",$" · فشل {DisplayFormat.Isolate(DisplayFormat.Number(review.Failed))}")
                : "";
            string reviewText=BidiText.Localize(lang,
                $"Leftover cleanup: processed {review.Removed} · quarantined {review.Quarantined} · moved {DisplayFormat.Size(review.ReclaimedBytes,lang)}",
                $"تنظيف البقايا: عُولج {DisplayFormat.Isolate(DisplayFormat.Number(review.Removed))} · حُجر {DisplayFormat.Isolate(DisplayFormat.Number(review.Quarantined))} · نُقل {DisplayFormat.Size(review.ReclaimedBytes,lang)}");
            string pending=review.NeedsReview>0
                ? BidiText.Localize(lang,$" · needs review {review.NeedsReview}",$" · يحتاج مراجعة {DisplayFormat.Isolate(DisplayFormat.Number(review.NeedsReview))}")
                : "";
            string kept=review.ProtectedExcluded>0
                ? BidiText.Localize(lang,$" · protected kept {review.ProtectedExcluded}",$" · محمي محفوظ {DisplayFormat.Isolate(DisplayFormat.Number(review.ProtectedExcluded))}")
                : "";
            string partial=review.Partial?BidiText.Localize(lang," · deep scan partial"," · الفحص العميق جزئي"):"";
            return baseline+" · "+reviewText+failed+pending+kept+partial;
        });
    }

    private string LocalizeRemovalMessage(string message)=>!arabic?message:
        "تفاصيل الإزالة: "+message.Replace("Quarantined file:","نُقل الملف إلى الحجر:").Replace("Quarantined folder:","نُقل المجلد إلى الحجر:")
        .Replace("Quarantined routine file:","نُقل ملف السجل/المؤقت المتحقق منه إلى الحجر:")
        .Replace("Quarantined owned data folder:","نُقل مجلد بيانات البرنامج إلى الحجر:")
        .Replace("Removed file:","حُذف الملف:").Replace("Removed folder:","حُذف المجلد:")
        .Replace("Removed shortcut permanently:","حُذف الاختصار المتحقق منه نهائيًا:")
        .Replace("Removed empty folder:","حُذف مجلد فارغ:").Replace("Removed remaining file:","حُذف ملف متبقٍ:")
        .Replace("Removed Registry key","حُذف مفتاح الريجستري").Replace("Removed owned data folder:","حُذف مجلد بيانات البرنامج:")
        .Replace("Removed exact registration","حُذف تسجيل إلغاء التثبيت المطابق")
        .Replace("Skipped changed file:","تُرك ملف تغيّر بعد الفحص:").Replace("Skipped non-empty folder:","تُرك مجلد غير فارغ:")
        .Replace("Failed file:","تعذر حذف الملف:").Replace("Retained folder:","احتُفظ بالمجلد:")
        .Replace("access denied; administrator permission may be required","الوصول مرفوض؛ قد تلزم صلاحيات المسؤول")
        .Replace("locked by a process","الملف مقفل بواسطة عملية");

    private void UpdateActions()
    {
        SelectionChanged(this,null!);
        List.IsEnabled=!busy&&!batchActive;RefreshButton.IsEnabled=!busy&&!batchActive&&!refreshingInventory;
        Search.IsEnabled=SortSelector.IsEnabled=!busy&&!batchActive;
        if(kindSelector!=null)kindSelector.IsEnabled=!busy&&!batchActive;
    }

    private void SteamDbClick(object sender, RoutedEventArgs e)
    {
        if (List.SelectedItem is not ProgramCard card) return;
        string? url = SteamMetadataService.SteamDbUrl(card.Program);
        if (string.IsNullOrWhiteSpace(url)) return;
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException) { }
    }

    private async void GamesClick(object sender, RoutedEventArgs e)
        => await UninstallSelectionAsync(false);

    // --- Automatic uninstall completion monitoring -------------------------
    // The Verify / Rescan button has been removed. Completion is detected in
    // the background by launcher-specific manifests, registry records and
    // installation folders. Opening a launcher never counts as success.
    private void StartMonitoring(ProgramCard card, UninstallSnapshot? snapshot, UninstallHistoryCapture? historyCapture, bool ownsOperation=false)
    {
        if(!ownsOperation&&!Operation.Wait(0)){SetStatus("Another removal is running; monitoring was not started.","توجد إزالة أخرى جارية؛ لم تبدأ المراقبة.");return;}
        var cts = new CancellationTokenSource();
        monitorCancellation = cts;
        busy=true;UpdateActions();
        SetRemovalControl(true,monitoring:true);
        monitorTask = MonitorRemovalAsync(card, snapshot, historyCapture, cts);
    }

    private void StopMonitoring()
    {
        var cts = monitorCancellation;
        cts?.Cancel();
        SetRemovalControl(false);
    }

    private void CancelMonitoring()
    {
        if (monitorCancellation == null) return;
        monitorCancellation.Cancel();
        SetRemovalControl(false);
        SetStatus("Monitoring stopped. The application remains listed; its uninstaller may still be running.","توقفت المراقبة. يبقى البرنامج في القائمة، وقد يظل مزيله قيد التشغيل.");
        activity.Write("INFO", "Removal monitoring cancelled by the user.");
    }

    private async Task MonitorRemovalAsync(ProgramCard card, UninstallSnapshot? snapshot, UninstallHistoryCapture? historyCapture, CancellationTokenSource cts)
    {
        var token = cts.Token;
        try
        {
            SetStatus("Waiting for the official uninstaller to finish…","بانتظار انتهاء مزيل التثبيت الرسمي…");
            activity.Write("INFO", "Automatic removal monitoring started: " + card.Program.Name);
            bool isGame = IsGame(card.Program);
            var progress = new Progress<RemovalProbe>(probe =>
            {
                if (token.IsCancellationRequested || !ReferenceEquals(monitorCancellation, cts)) return;
                if (isGame && !probe.LauncherRecordPresent && probe.InstallationFolderPresent)
                    SetStatus("The installation record is gone. Verifying the remaining game files…",
                        "أُزيل سجل التثبيت. جارٍ التحقق من ملفات اللعبة المتبقية…");
                else SetStatus(lang => BidiText.Localize(lang,"Checking removal progress… ", "جارٍ التحقق من تقدم الإزالة… ") + LocalizeProbe(probe,lang));
            });
            var result = await UninstallMonitorService.MonitorAsync(
                () => UninstallMonitorService.Probe(card.Program, snapshot), officialProcessExit, isGame, progress, token);
            token.ThrowIfCancellationRequested();
            await CompleteRemovalAsync(card, result, historyCapture, snapshot, token);
        }
        catch (OperationCanceledException)
        {
            if(operationOutcome==BatchItemOutcome.Failed)operationOutcome=BatchItemOutcome.Manual;
            if(officialReporter!=null){officialReporter.Report(RemovalStage.OfficialUninstaller,RemovalStageState.Incomplete,"Monitoring was cancelled before removal could be verified",
                explanation: RemovalStageExplanationFactory.Create(
                    "Removal monitoring was cancelled before the removal could be verified.",
                    "أُلغيت مراقبة الإزالة قبل التحقق من الإزالة.",
                    "The official uninstaller may already have changed some files; no success was assumed.",
                    "قد يكون مزيل التثبيت الرسمي غيّر بعض الملفات بالفعل؛ ولم يُفترض النجاح.",
                    "The removal state remains unverified; refresh the list and check the program before retrying.",
                    "تبقى حالة الإزالة غير متحقق منها؛ حدّث القائمة وافحص البرنامج قبل إعادة المحاولة."));officialReporter=null;}
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException or InvalidOperationException or Win32Exception)
        {
            operationOutcome=BatchItemOutcome.Failed;
            if(officialReporter!=null){officialReporter.Report(RemovalStage.OfficialUninstaller,RemovalStageState.Failed,"Monitoring stopped: "+ex.GetType().Name,
                explanation: RemovalStageExplanationFactory.Create(
                    "Removal monitoring stopped unexpectedly: " + ex.GetType().Name,
                    "توقفت مراقبة الإزالة بشكل غير متوقع: " + ex.GetType().Name,
                    "The official uninstaller was started; its actual result was not verified.",
                    "بدأ مزيل التثبيت الرسمي؛ لكن نتيجته الفعلية لم يتم التحقق منها.",
                    "The program state remains unverified; refresh the list after its uninstaller closes and review the Activity Log.",
                    "تبقى حالة البرنامج غير متحقق منها؛ حدّث القائمة بعد إغلاق مزيل التثبيت وراجع سجل النشاط.",
                    ex.GetType().Name));officialReporter=null;}
            SetStatus("Unable to confirm removal. The application remains listed. Refresh after its uninstaller closes.","تعذر تأكيد الإزالة. يبقى البرنامج في القائمة. حدّثها بعد إغلاق مزيله.");
            activity.Write("WARNING",Status.Text);CrashDiagnostics.Record("Removal monitoring",ex);
        }
        finally
        {
            cts.Dispose();
            if (ReferenceEquals(monitorCancellation, cts))
            {
                monitorCancellation = null;
                SetRemovalControl(false);
                busy=false;ReleaseRemovalOperation();UpdateActions();
                officialReporter=null;
                if(!batchActive){FinishLiveProgram(card,operationOutcome);FinishLiveWindow();}
            }
        }
    }

    private string LocalizeProbe(RemovalProbe probe, bool? languageOverride=null) => !(languageOverride ?? arabic)
        ? probe.Detail
        : probe.Detail.StartsWith("Probe error:",StringComparison.Ordinal)
            ? "تعذر قراءة بيانات التثبيت؛ لم يمكن تأكيد الإزالة."
        : probe.Detail=="The launched official uninstaller process is still running."
            ? "ما زال مزيل التثبيت الرسمي الذي بدأه Polar قيد التشغيل."
            : probe.SteamPayloadTimedOut
                ? "أزال Steam سجل التثبيت، لكن تعذر التأكد من زوال ملفات اللعبة. راجع المجلد المتبقي أو حدّث القائمة بعد انتهاء Steam."
            : probe.RetainedSteamAssets
                ? "أُزيل سجل التثبيت وملفات اللعبة الأساسية من Steam. احتُفظ بالملفات الإضافية المتبقية."
        : probe.LauncherRecordPresent
            ? "ما زال سجل التثبيت المحدد موجودًا."
            : probe.InstallationFolderPresent
                ? "أُزيل سجل التثبيت، وما زالت بعض ملفات البرنامج موجودة."
                : "ما زال التحقق جاريًا.";

    /// <summary>
    /// Finalizes a monitored official removal: verified leftovers are detected,
    /// the four-state report is written to the Activity Log, and the list is
    /// updated only when the application itself is gone.
    /// </summary>
    private async Task CompleteRemovalAsync(ProgramCard card,RemovalProbe probe,UninstallHistoryCapture? historyCapture,UninstallSnapshot? original,CancellationToken token)
    {
        if(original==null)
        {
            SetStatus("Removal verification is incomplete: no original identity was captured.","التحقق غير مكتمل: لم تُحفظ هوية التثبيت الأصلية.");activity.Write("WARNING",Status.Text);return;
        }
        var reporter=officialReporter??activeReporter??CreateReporter(card.Name);
        activeReporter=reporter;
        officialReporter=null;
        lastRemovalSnapshot=original;lastRemovalVerified=false;lastRouteStore=false;
        RemovalPlan? plan=officialPlan;
        try
        {
            if (probe.SteamPayloadTimedOut)
            {
                operationOutcome = BatchItemOutcome.Manual;
                var pending = UninstallReportService.FromProbe(card.Program, probe, null, probe.Detail);
                lastUninstallReport=pending;SetVerificationDetail(pending);
                WriteReport(pending);
                reporter.Report(RemovalStage.OfficialUninstaller,RemovalStageState.Incomplete,"Steam payload verification timed out",
                    explanation: RemovalStageExplanationFactory.Create(
                        "Steam removed the installation record, but the game payload could not be verified gone before the timeout.",
                        "أزال Steam سجل التثبيت، لكن تعذر التحقق من زوال ملفات اللعبة قبل انتهاء المهلة.",
                        "Steam confirmed the installation record was removed; no success was assumed for the remaining game files.",
                        "أكد Steam إزالة سجل التثبيت؛ ولم يُفترض نجاح إزالة ملفات اللعبة المتبقية.",
                        "The remaining game payload is unverified; review the folder or refresh after Steam finishes.",
                        "تبقى ملفات اللعبة المتبقية غير متحقق منها؛ راجع المجلد أو حدّث القائمة بعد انتهاء Steam."));
                reporter.Report(RemovalStage.DirectRemoval,RemovalStageState.Skipped,"No direct-removal plan was executed after the official timeout",
                    explanation: RemovalStageExplanationFactory.Create(
                        "No direct-removal plan was executed because Steam payload verification timed out.",
                        "لم تُنفَّذ خطة حذف مباشر لأن التحقق من ملفات Steam انتهت مهلته.",
                        "No direct file deletion was attempted.",
                        "لم تُجرَ أي محاولة حذف مباشر للملفات.",
                        "The remaining game files were left untouched for Steam to finish; they remain unchecked by Polar.",
                        "تُركت ملفات اللعبة المتبقية دون تغيير حتى ينتهي Steam؛ وتبقى غير مفحوصة بواسطة Polar."));
                ReportSkippedScanStages(reporter,
                    "Official removal verification timed out; no separate leftover scan was started");
                reporter.Report(RemovalStage.Verification,RemovalStageState.Incomplete,"Steam payload verification timed out before removal could be fully verified",
                    explanation: RemovalStageExplanationFactory.Create(
                        "Steam payload verification timed out before the removal could be fully verified.",
                        "انتهت مهلة التحقق من ملفات Steam قبل أن يمكن التحقق الكامل من الإزالة.",
                        "The Steam installation record was removed.",
                        "أُزيل سجل تثبيت Steam.",
                        "Removal is not confirmed; review the remaining game folder and refresh after Steam finishes.",
                        "لم تتأكد الإزالة؛ راجع مجلد اللعبة المتبقي وحدّث القائمة بعد انتهاء Steam."));
                reporter.Report(RemovalStage.QuarantineOrDelete,RemovalStageState.Skipped,"Steam payload verification timed out before leftover cleanup",
                    explanation: RemovalStageExplanationFactory.Create(
                        "Leftover cleanup did not start because Steam payload verification timed out.",
                        "لم يبدأ تنظيف البقايا لأن التحقق من ملفات Steam انتهت مهلته.",
                        "No leftover was scanned, quarantined or deleted by this pass.",
                        "لم تُفحص أو تُحجر أو تُحذف أي بقايا في هذه الجولة.",
                        "Remaining game files were left for Steam to finish; they remain unchecked by Polar.",
                        "تُركت ملفات اللعبة المتبقية حتى ينتهي Steam؛ وتبقى غير مفحوصة بواسطة Polar."));
                SetStatus(lang => pending.Summary(lang) + " · " + LocalizeProbe(probe, lang));
                return;
            }
            SetStatus("Verifying removal…","جارٍ التحقق من الإزالة…");
            var current=await ReadRemovalInventoryAsync(token);
            if(probe.Confirmed)probe=await Task.Run(()=>UninstallMonitorService.Probe(card.Program,original),token);
            string originalRoot=InventoryMerger.NormalizePath(original.Program.Location);
            if(current.Any(p=>UninstallVerificationService.Matches(p,original.Program)&&InventoryMerger.NormalizePath(p.Location).Length>0&&
                !LeftoverService.EqualPath(p.Location,originalRoot)&&Directory.Exists(p.Location)))
                probe=probe with{Confirmed=false,RetainedSteamAssets=false,Detail="A matching installation now exists at a different live location; refresh before cleanup."};
            if(probe.RetainedSteamAssets)
            {
                var retained=UninstallReportService.FromProbe(card.Program,probe,null,probe.Detail);
                WriteReport(retained);
                reporter.Report(RemovalStage.OfficialUninstaller,RemovalStageState.Completed,"Official removal verified; retained Steam assets are preserved",examined:1,found:1,processed:1);
                reporter.Report(RemovalStage.DirectRemoval,RemovalStageState.Skipped,"Retained Steam assets were preserved; no direct-removal plan was executed",
                    explanation: RemovalStageExplanationFactory.Create(
                        "No direct-removal plan was executed because the official removal was verified and the remaining game assets are intentionally preserved.",
                        "لم تُنفَّذ خطة حذف مباشر لأن الإزالة الرسمية تم التحقق منها والملفات الإضافية المتبقية محفوظة عن قصد.",
                        "The official uninstaller removed the installation and Steam confirmed it gone.",
                        "أزال مزيل التثبيت الرسمي التثبيت وأكد Steam زواله.",
                        "Retained optional game assets were preserved on purpose and are not an incomplete check.",
                        "احتُفظ بالملفات الإضافية الاختيارية للعبة عن قصد وليست فحصًا غير مكتمل."));
                ReportSkippedScanStages(reporter,
                    "Official removal verified; retained Steam assets need no separate leftover scan");
                reporter.Report(RemovalStage.Verification,RemovalStageState.Completed,"Retained Steam assets verified and preserved",examined:1,processed:1);
                reporter.Report(RemovalStage.QuarantineOrDelete,RemovalStageState.Skipped,"Retained game assets were preserved; no leftover cleanup was required",
                    explanation: RemovalStageExplanationFactory.Create(
                        "No leftover cleanup was required because the only remaining items are retained Steam game assets preserved on purpose.",
                        "لم يكن تنظيف البقايا مطلوبًا لأن العناصر المتبقية الوحيدة هي ملفات لعبة Steam محفوظة عن قصد.",
                        "All routine program data and registrations were removed or were not part of this game's install.",
                        "أُزيلت جميع بيانات البرنامج الروتينية وتسجيلاتها أو لم تكن جزءًا من تثبيت هذه اللعبة.",
                        "The preserved game assets remain on disk on purpose and are not an incomplete check.",
                        "تبقى ملفات اللعبة المحفوظة على القرص عن قصد وليست فحصًا غير مكتمل."));
                operationOutcome=BatchItemOutcome.Succeeded;
                lastRemovalVerified=true;
                lastUninstallReport=retained;SetVerificationDetail(retained);
                RemoveCard(card,original.Executables);
                if(historyCapture!=null)await RecordHistoryAsync(card,historyCapture);
                SetStatus(lang=>retained.Summary(lang)+" · "+LocalizeProbe(probe,lang));
                return;
            }
            plan??=await new RemovalEngine().PlanAsync(original,current,false,token);
            if(!probe.Confirmed)
            {
                operationOutcome=BatchItemOutcome.Manual;
                var incomplete=UninstallReportService.FromProbe(card.Program,probe,null,probe.Detail,true);
                lastUninstallReport=incomplete;SetVerificationDetail(incomplete);
                WriteReport(incomplete);
                // Recovery is read-only until the explicit Advanced action. A
                // managed/game root that cannot pass direct validation stays blocked.
                if(plan.Root!=null)await RetainEligibleContextAsync(card,plan);
                reporter.Report(RemovalStage.OfficialUninstaller,RemovalStageState.Incomplete,"Official removal was not verified",warnings:1,
                    explanation: RemovalStageExplanationFactory.Create(
                        "The official uninstaller finished, but removal could not be verified from the installation state.",
                        "انتهى مزيل التثبيت الرسمي، لكن تعذر التحقق من الإزالة من حالة التثبيت.",
                        "The uninstaller process was monitored to completion.",
                        "تمت مراقبة عملية مزيل التثبيت حتى انتهائها.",
                        "Removal is not confirmed; review the remaining registration or files and retry after resolving the cause.",
                        "لم تتأكد الإزالة؛ راجع التسجيل أو الملفات المتبقية وأعد المحاولة بعد معالجة السبب.",
                        probe.Detail));
                reporter.Report(RemovalStage.DirectRemoval,RemovalStageState.Skipped,"Official removal was not verified; no direct-removal cleanup was started",
                    explanation: RemovalStageExplanationFactory.Create(
                        "No direct-removal cleanup was started because the official removal was not verified.",
                        "لم يبدأ الحذف المباشر لأن الإزالة الرسمية لم يتم التحقق منها.",
                        "The recovery scope is read-only until the explicit Advanced action is chosen.",
                        "نطاق الاستعادة للقراءة فقط حتى يُختار إجراء الاستعادة المتقدم صراحةً.",
                        "No program file was directly removed by this route.",
                        "لم يُحذف أي ملف برنامج مباشرةً في هذا المسار."));
                ReportSkippedScanStages(reporter,
                    "Official removal was not verified; no separate leftover scan was started");
                reporter.Report(RemovalStage.Verification,RemovalStageState.Incomplete,"Official removal verification was incomplete",
                    explanation: RemovalStageExplanationFactory.Create(
                        "Removal verification remained incomplete because the official uninstaller did not leave a confirmed removed state.",
                        "بقي التحقق من الإزالة غير مكتمل لأن مزيل التثبيت الرسمي لم يترك حالة إزالة مؤكدة.",
                        "The official uninstaller ran and its resulting installation state was checked.",
                        "شُغّل مزيل التثبيت الرسمي وفُحصت حالة التثبيت الناتجة عنه.",
                        "The program may still be installed; review the details and retry removal if it remains listed.",
                        "قد يظل البرنامج مثبتًا؛ راجع التفاصيل وأعد محاولة الإزالة إذا بقي في القائمة."));
                reporter.Report(RemovalStage.QuarantineOrDelete,RemovalStageState.Skipped,"Official removal verification was incomplete; leftover cleanup was not started",
                    explanation: RemovalStageExplanationFactory.Create(
                        "Leftover cleanup was not started because the official removal was not verified.",
                        "لم يبدأ تنظيف البقايا لأن الإزالة الرسمية لم يتم التحقق منها.",
                        "No leftover was scanned, quarantined or deleted by this route.",
                        "لم تُفحص أو تُحجر أو تُحذف أي بقايا في هذا المسار.",
                        "Routine leftovers may still exist; they remain untouched until removal is verified or recovery is explicitly chosen.",
                        "قد توجد بقايا روتينية؛ وتبقى دون تغيير حتى يتم التحقق من الإزالة أو تُختار الاستعادة صراحةً."));
                SetStatus(lang=>incomplete.Summary(lang)+" · "+LocalizeProbe(probe,lang));return;
            }
            SetStatus("Scanning eligible leftovers…","جارٍ فحص البقايا المؤهلة…");
            activity.Write("INFO",L("Verified main removal; starting authorized leftover cleanup: ","تأكدت إزالة البرنامج الأساسي؛ يبدأ تنظيف البقايا المصرح به: ")+card.Name);
            var progress=new Progress<string>(count=>SetStatus(lang => BidiText.Localize(lang,"Cleaning verified leftovers… ","جارٍ تنظيف البقايا المتحقق منها… ") + DisplayFormat.Directional(count,lang)));
            SetStatus("Cleaning verified leftovers…","جارٍ تنظيف البقايا المتحقق منها…");
            reporter.Report(RemovalStage.OfficialUninstaller,RemovalStageState.Completed,"Official removal verified: main executable removed",examined:1,found:1,processed:1);
            var pass=await new RemovalEngine().ExecuteAsync(plan,current,progress,token,removalVerified:true,reporter:reporter,deferVerificationTerminal:true);
            lastQuarantinedItems=pass.Cleanup.Quarantined;
            foreach(var message in pass.Cleanup.Messages)activity.Write(message.StartsWith("Removed",StringComparison.Ordinal)?"INFO":"WARNING",LocalizeRemovalMessage(message));
            SetStatus("Final verification…","جارٍ التحقق النهائي…");
            var finalProbe=await Task.Run(()=>UninstallMonitorService.Probe(card.Program,original),token);
            var report=UninstallReportService.FromProbe(card.Program,finalProbe,pass.Cleanup,finalProbe.Detail);
            lastUninstallReport=report;SetVerificationDetail(report);
            WriteReport(report);
            bool finalGone=finalProbe.Confirmed&&!finalProbe.MainExecutablePresent;
            lastRemovalVerified=finalGone;
            if(!finalGone)
                reporter.DeferTerminal(RemovalStage.Verification,RemovalStageState.Incomplete,
                    "Final verification did not confirm the program is completely gone",
                    explanation: RemovalStageExplanationFactory.Create(
                        finalProbe.MainExecutablePresent
                            ? "The captured main executable is still present after cleanup."
                            : "The final probe did not confirm that the installation is completely gone.",
                        finalProbe.MainExecutablePresent
                            ? "ما زال الملف التنفيذي الرئيسي الملتقط موجودًا بعد التنظيف."
                            : "لم يؤكد الفحص النهائي أن التثبيت قد زال بالكامل.",
                        $"{pass.Cleanup.Removed} verified item(s) were handled by this pass; preserved personal data was not deleted.",
                        $"عُولج {pass.Cleanup.Removed} من العناصر المتحقق منها في هذه الجولة؛ ولم تُحذف البيانات الشخصية المحفوظة.",
                        "Removal is not confirmed; review the remaining program state and re-run the checks.",
                        "لم تتأكد الإزالة؛ راجع حالة البرنامج المتبقية ثم أعد تشغيل الفحوص.",
                        finalProbe.Detail));
            if(finalGone)
            {
                operationOutcome=BatchItemOutcome.Succeeded;
                RemoveCard(card,original.Executables);if(historyCapture!=null)await RecordHistoryAsync(card,historyCapture);
            }
            // Changed/uncertain data is reported, but is not by itself authority
            // to offer a destructive retry. Locked verified targets remain eligible.
            bool recovery=pass.Remaining.Count>0||pass.Cleanup.FailedPaths.Count>0;
            SetAdvancedContext(card,plan,recovery,pass.Remaining);
            if(recovery)advancedDeepRemoval.ToolTip=L("Eligible resources remain after cleanup. Retry only the preserved verified scope: ","بقيت موارد مؤهلة بعد التنظيف. أعد المحاولة ضمن النطاق المتحقق منه المحفوظ: ")+card.Name;
            DeepLeftoverResult? review=null;
            if(finalProbe.Confirmed&&!finalProbe.MainExecutablePresent)
                review=await CleanVerifiedLeftoversAsync(original,current,token,reporter);
            lastLeftoverResult=review;
            if(review!=null)lastQuarantinedItems+=review.Quarantined;
            SetReviewedStatus(report,review);
        }
        catch(OperationCanceledException)
        {
            operationOutcome=BatchItemOutcome.Manual;
            if(plan!=null)await RetainEligibleContextAsync(card,plan);
            SetStatus("Cleanup cancelled. Completed deletions cannot be undone; personal data is preserved.","أُلغي التنظيف. لا يمكن التراجع عن المحذوف؛ البيانات الشخصية محفوظة.");activity.Write("WARNING",Status.Text);
        }
        catch(Exception ex)when(RemovalEngine.IsItemError(ex)||ex is Win32Exception)
        {
            if(plan!=null)await RetainEligibleContextAsync(card,plan);
            SetStatus("Removal or cleanup verification is incomplete. Review the Activity Log; eligible recovery remains available.","التحقق من الإزالة أو التنظيف غير مكتمل. راجع سجل النشاط؛ تبقى الاستعادة المؤهلة متاحة.");activity.Write("WARNING",Status.Text+" · "+ex.GetType().Name);
        }
        finally{officialPlan=null;}
    }
    private void RemoveCard(ProgramCard card,IReadOnlyList<string>? capturedExecutables=null,InstalledProgram? matchedIdentity=null)
    {
        if (List.ItemsSource is IEnumerable<ProgramCard> source)
        {
            var remaining = source.Where(x => !ReferenceEquals(x, card)).ToList();
            List.ItemsSource = remaining;
            view = CollectionViewSource.GetDefaultView(remaining);
            view.Filter = FilterCard;
            view.Refresh();
            CountText.Text = L($"{remaining.Count} items", $"{remaining.Count} عنصر");
        }
        // Publish the verified removal to the shared inventory immediately so
        // the Home count reflects it, then confirm with a fresh authoritative scan.
        inventory.NotifyRemoved(matchedIdentity ?? card.Program,capturedExecutables);
        _ = RefreshSharedInventoryAsync();
    }

    /// <summary>The size Deep Uninstaller already measured for this card, in bytes.</summary>
    private static long? KnownHistorySize(ProgramCard card) =>
        card.MeasuredSizeKb is long kb && kb > 0 && kb <= long.MaxValue / 1024 ? kb * 1024 : null;

    private async Task RecordHistoryAsync(ProgramCard card, UninstallHistoryCapture capture)
    {
        try
        {
            if (await history.RecordAsync(capture))
            {
                activity.Write("INFO", "Added to recent uninstalls: " + card.Name);
                // Drop the verified removal from the persisted inventory snapshot
                // so the next scan cannot report the same product again as a new
                // external removal.
                RemoveFromSnapshot(card.Program);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException)
        {
            activity.Write("WARNING", "Recent uninstall history could not be updated.");
        }
    }

    /// <summary>Removes an already-recorded product from the persisted snapshot.</summary>
    private static void RemoveFromSnapshot(InstalledProgram program)
    {
        var snapshot = InventorySnapshotService.Load();
        if (snapshot.Count == 0) return;
        var remaining = snapshot
            .Where(entry => !ExternalRemovalDetector.StillPresent(entry, program))
            .ToArray();
        if (remaining.Length != snapshot.Count) InventorySnapshotService.Save(null, remaining);
    }

    private async Task RemoveStorePackageAsync(ProgramCard card,IReadOnlyList<InstalledProgram> current,CancellationToken token)
    {
        lastRemovalSnapshot=null;lastRemovalVerified=false;lastRouteStore=true;
        var live=current.FirstOrDefault(item=>StorePackageService.IsStorePackage(item)&&
            string.Equals(item.Identifier,card.Program.Identifier,StringComparison.OrdinalIgnoreCase));
        try
        {
            if(live!=null)
            {
                var running=await Task.Run(()=>StorePackageService.FindRunningProcesses(live),token);
                if(running.Count>0)
                {
                    SetStatus("Closing the running app automatically…","جارٍ إغلاق التطبيق قيد التشغيل تلقائيًا…");
                    var closed=await StorePackageService.CloseRunningProcessesAsync(live,running,token);
                    foreach(string note in closed)
                        activity.Write(note.StartsWith("Closed ",StringComparison.Ordinal)?"INFO":"WARNING",note);
                }
            }
            SetStatus("Removing the verified Microsoft Store package…","جارٍ إزالة حزمة Microsoft Store المتحقق منها…");
            RemovalRouteReports.StoreStarted(activeReporter);
            var capture=await history.CaptureAsync(card.Program,token:token,knownSizeBytes:KnownHistorySize(card));
            var progress=new Progress<string>(name=>SetStatus(lang=>
                BidiText.Localize(lang,"Removing Microsoft Store package: ","جارٍ إزالة حزمة Microsoft Store: ")+DisplayFormat.Directional(name,lang)));
            var result=await StorePackageService.RemoveAsync(card.Program,current,progress,token);
            foreach(string message in result.Messages)
                activity.Write(result.Removed?"INFO":"WARNING",message);
            if(!result.Removed)
            {
                operationOutcome=BatchItemOutcome.Manual;
                SetVerificationDetailL("Microsoft Store package removal is incomplete; verification did not confirm removal.","إزالة حزمة Microsoft Store غير مكتملة؛ لم يؤكد التحقق الإزالة.");
                RemovalRouteReports.StoreFinished(activeReporter, operationOutcome, lastVerificationDetail);
                SetStatus("The Microsoft Store package was not removed. Close the app, refresh, then retry. Review the Activity Log.","لم تُزَل حزمة Microsoft Store. أغلق التطبيق ثم حدّث القائمة وأعد المحاولة. راجع سجل النشاط.");
                activity.Write("WARNING",L("Microsoft Store removal did not complete: ","لم تكتمل إزالة حزمة Microsoft Store: ")+card.Name);
                return;
            }
            operationOutcome=BatchItemOutcome.Succeeded;
            lastRemovalVerified=true;
            var program = live ?? card.Program;
            SetStatus("Microsoft Store package removed; checking only its exact current-user package data…","أُزيلت حزمة Microsoft Store؛ جارٍ فحص بيانات الحزمة المطابقة للمستخدم الحالي فقط…");
            var storeService=new StoreLeftoverService();
            StoreLeftoverScan? scan=null;
            StoreLeftoverResult? leftovers=null;
            try
            {
                scan=await storeService.ScanAsync(program,true,token);
                token.ThrowIfCancellationRequested();
                var cleanupProgress=new Progress<string>(path=>SetStatus(lang=>
                    BidiText.Localize(lang,"Quarantining verified Store cache/temp file: ","جارٍ حجر ملف ذاكرة مؤقتة متحقق منه لحزمة Store: ")+
                    DisplayFormat.Directional(Path.GetFileName(path),lang)));
                leftovers=await storeService.QuarantineConfirmedAsync(program,scan,token,cleanupProgress);
                foreach(string note in leftovers.Messages)
                    activity.Write(leftovers.Failed>0?"WARNING":"INFO",note);
                lastStoreLeftoverScan=scan;
                lastQuarantinedItems=leftovers.Quarantined;
            }
            catch(OperationCanceledException)
            {
                var interrupted=scan??StoreLeftoverService.NotAssessed(program,
                    "Leftover assessment was cancelled after the package registration was verified absent.");
                lastStoreLeftoverScan=interrupted;
                lastQuarantinedItems=0;
                SetVerificationDetailL(
                    "Microsoft Store package removed and verified gone; targeted leftover assessment was cancelled, so leftovers remain unchecked.",
                    "أُزيلت حزمة Microsoft Store وتأكد زوالها؛ أُلغي التقييم الموجّه للبقايا، لذلك تبقى البقايا غير مفحوصة.");
                RemovalRouteReports.StoreFinished(activeReporter,BatchItemOutcome.Succeeded,lastVerificationDetail,interrupted,null);
                operationOutcome=BatchItemOutcome.Manual;
                RemoveCard(card,null,live);
                await RecordHistoryAsync(card,capture);
                SetStatus("Microsoft Store package removed; leftover assessment was cancelled. Leftovers were not fully checked.","أُزيلت حزمة Microsoft Store؛ أُلغي تقييم البقايا. لم تُفحص البقايا بالكامل.");
                activity.Write("WARNING",Status.Text);
                return;
            }
            bool leftoverScopeComplete=(scan.ProgramFiles.State is RemovalStageState.Completed or RemovalStageState.NotRequired or RemovalStageState.SkippedSafely) &&
                (scan.AppData.State is RemovalStageState.Completed or RemovalStageState.NotRequired or RemovalStageState.SkippedSafely) &&
                (scan.Registry.State is RemovalStageState.Completed or RemovalStageState.NotRequired or RemovalStageState.SkippedSafely) &&
                (leftovers.Quarantine.State is RemovalStageState.Completed or RemovalStageState.NotRequired) &&
                leftovers.Failed==0;
            operationOutcome=leftoverScopeComplete?BatchItemOutcome.Succeeded:BatchItemOutcome.Manual;
            SetVerificationDetailL(
                leftoverScopeComplete
                    ? "Microsoft Store package removed and verified gone; targeted leftover assessment finished within its reported scope and preserved personal data."
                    : "Microsoft Store package removed and verified gone, but the targeted leftover assessment was partial or incomplete; review the reported unchecked scope.",
                leftoverScopeComplete
                    ? "أُزيلت حزمة Microsoft Store وتأكد زوالها؛ اكتمل التقييم الموجّه للبقايا ضمن نطاقه المذكور مع حفظ البيانات الشخصية."
                    : "أُزيلت حزمة Microsoft Store وتأكد زوالها، لكن التقييم الموجّه للبقايا كان جزئيًا أو غير مكتمل؛ راجع النطاق غير المفحوص المذكور.");
            RemovalRouteReports.StoreFinished(activeReporter,operationOutcome,lastVerificationDetail,scan,leftovers);
            RemoveCard(card,null,live);
            await RecordHistoryAsync(card,capture);
            if(leftoverScopeComplete)
                SetStatus(lang=>BidiText.Localize(lang,
                    "Microsoft Store package removed and verified gone. Targeted package leftovers were checked; verified cache/temp items quarantined: ",
                    "أُزيلت حزمة Microsoft Store وتأكد زوالها. فُحصت البقايا المطابقة للحزمة؛ عناصر الذاكرة المؤقتة المحجورة والمتحقق منها: ")+DisplayFormat.Number(leftovers.Quarantined)+
                    BidiText.Localize(lang,". Personal data was preserved."," . حُفظت البيانات الشخصية."));
            else
                SetStatus("Microsoft Store package removed and verified gone, but some package leftovers were partial, unreadable or not completed. Review the live window and Activity Log.","أُزيلت حزمة Microsoft Store وتأكد زوالها، لكن بعض بقايا الحزمة كانت جزئية أو غير مقروءة أو غير مكتملة. راجع نافذة العملية وسجل النشاط.");
            activity.Write(operationOutcome==BatchItemOutcome.Succeeded?"INFO":"WARNING",
                L("Microsoft Store package removed: ","أُزيلت حزمة Microsoft Store: ")+card.Name+
                L(" · quarantined cache/temp files: "," · ملفات الذاكرة المؤقتة المحجورة: ")+DisplayFormat.Isolate(DisplayFormat.Number(leftovers.Quarantined)));
        }
        catch(OperationCanceledException)
        {
            operationOutcome=BatchItemOutcome.Manual;
            SetVerificationDetailL("Microsoft Store removal was cancelled. Refresh before retrying.","أُلغيت إزالة حزمة Microsoft Store. حدّث القائمة قبل إعادة المحاولة.");
            RemovalRouteReports.StoreFinished(activeReporter, operationOutcome, lastVerificationDetail);
            SetStatus("Microsoft Store removal cancelled. Refresh before retrying.","أُلغيت إزالة حزمة Microsoft Store. حدّث القائمة قبل إعادة المحاولة.");
            activity.Write("WARNING",Status.Text);
        }
        catch(Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            operationOutcome=BatchItemOutcome.Failed;
            SetVerificationDetailL("Microsoft Store removal stopped before verification.","توقفت إزالة حزمة Microsoft Store قبل التحقق.");
            RemovalRouteReports.StoreFinished(activeReporter, operationOutcome, lastVerificationDetail);
            SetStatus("Microsoft Store removal stopped. Review the Activity Log, refresh, then retry.","توقفت إزالة حزمة Microsoft Store. راجع سجل النشاط وحدّث القائمة ثم أعد المحاولة.");
            activity.Write("WARNING",Status.Text+" · "+ex.GetType().Name);
            CrashDiagnostics.Record("Microsoft Store removal",ex);
        }
    }

    private static void ReportSkippedScanStages(RemovalOperationReporter? reporter, string reason) =>
        RemovalRouteReports.ReportSkippedScanStages(reporter, reason);

    private static void ReportBrokenRegistrationSkippedScanStages(RemovalOperationReporter? reporter)
    {
        var explanation = RemovalStageExplanationFactory.Create(
            "Broken uninstall registration cleanup removes only the backed-up registration and does not scan program files or AppData.",
            "تنظيف تسجيل إلغاء التثبيت المعطل يزيل التسجيل المنسوخ احتياطيًا فقط ولا يفحص ملفات البرنامج أو AppData.",
            "The broken uninstall registration was handled as its own route; no program file, AppData or separate Registry leftover was checked.",
            "عُولج تسجيل إلغاء التثبيت المعطل كمسار مستقل؛ ولم يُفحص أي ملف برنامج أو AppData أو بقايا Registry منفصلة.",
            "These scopes do not apply to the broken-registration route and are not claimed as checked.",
            "لا تنطبق هذه النطاقات على مسار التسجيل المعطل ولا يُدَّعى فحصها.",
            "Broken registration route");
        reporter?.Report(RemovalStage.ProgramFiles,RemovalStageState.Skipped,
            "Broken uninstall registration cleanup deleted no files and did not scan program files", explanation: explanation);
        reporter?.Report(RemovalStage.AppDataProgramData,RemovalStageState.Skipped,
            "Broken uninstall registration cleanup did not scan AppData or ProgramData", explanation: explanation);
        reporter?.Report(RemovalStage.Registry,RemovalStageState.Skipped,
            "Broken registration removal is reported by the direct-removal stage; no separate leftover Registry scan ran", explanation: explanation);
        reporter?.Report(RemovalStage.ServicesAndTasks,RemovalStageState.Unsupported,
            "Service and scheduled-task leftover scanning is not supported in this build.",
            explanation: RemovalStageExplanationFactory.Create(
                "This build has no service or scheduled-task scanner.",
                "هذا الإصدار لا يملك فاحصًا للخدمات أو المهام المجدولة.",
                "No service or scheduled-task cleanup was attempted or claimed.",
                "لم تُجرَ أو يُدَّعَ أي تنظيف للخدمات أو المهام المجدولة.",
                "Services and scheduled tasks remain unchecked by Polar in this build.",
                "تبقى الخدمات والمهام المجدولة غير مفحوصة بواسطة Polar في هذا الإصدار."));
    }

    private static void ReportBrokenRegistrationCleanupSkipped(RemovalOperationReporter? reporter) =>
        reporter?.Report(RemovalStage.QuarantineOrDelete,RemovalStageState.Skipped,
            "Broken uninstall registration cleanup deleted no files and required no quarantine",
            explanation: RemovalStageExplanationFactory.Create(
                "Broken uninstall registration cleanup deleted no files, so no leftover needed quarantine or deletion.",
                "لم يحذف تنظيف تسجيل إلغاء التثبيت المعطل أي ملفات؛ لذلك لم تحتج أي بقايا إلى حجر أو حذف.",
                "Only the uninstall registration key was backed up and removed.",
                "لم يُنسخ احتياطيًا ويُزل إلا مفتاح تسجيل إلغاء التثبيت.",
                "No program files, AppData or settings keys were part of this route.",
                "لم تكن ملفات البرنامج أو AppData أو مفاتيح الإعدادات جزءًا من هذا المسار."));

    private async Task CleanBrokenRegistrationAsync(ProgramCard card,CancellationToken token)
    {
        SetStatus("Backing up and removing the broken uninstall registration…","جارٍ نسخ تسجيل إلغاء التثبيت المعطل احتياطيًا وإزالته…");
        activeReporter?.Report(RemovalStage.DirectRemoval,RemovalStageState.Running,"Backing up and removing the broken uninstall registration");
        lastRemovalSnapshot=null;lastRemovalVerified=false;lastRouteStore=false;
        var result=await Task.Run(()=>BrokenRegistrationService.CleanAsync(card.Program,token:token),token);
        foreach(string message in result.Messages)
            activity.Write(result.Failed>0?"WARNING":"INFO",LocalizeRemovalMessage(message));
        if(result.RegistrationGone)
        {
            operationOutcome=BatchItemOutcome.Succeeded;
            SetVerificationDetailL("The broken uninstall registration was backed up and removed; no files were deleted.","أُزيل تسجيل إلغاء التثبيت المعطل بعد نسخه احتياطيًا؛ لم تُحذف أي ملفات.");
            activeReporter?.Report(RemovalStage.DirectRemoval,RemovalStageState.Completed,"Broken uninstall registration removed",examined:1,found:1,processed:1);
            ReportBrokenRegistrationSkippedScanStages(activeReporter);
            activeReporter?.Report(RemovalStage.Verification,RemovalStageState.Completed,"Broken uninstall registration cleanup verified",examined:1,processed:1);
            ReportBrokenRegistrationCleanupSkipped(activeReporter);
            RemoveCard(card);
            SetStatus("The broken uninstall registration was backed up and removed. No files were deleted.","أُزيل تسجيل إلغاء التثبيت المعطل بعد نسخه احتياطيًا. لم تُحذف أي ملفات.");
            activity.Write("INFO",L("Broken uninstall registration cleaned: ","نُظّف تسجيل إلغاء التثبيت المعطل: ")+card.Name);
        }
        else
        {
            operationOutcome=BatchItemOutcome.Manual;
            SetVerificationDetailL("The broken uninstall registration could not be removed.","تعذر إزالة تسجيل إلغاء التثبيت المعطل.");
            activeReporter?.Report(RemovalStage.DirectRemoval,RemovalStageState.Incomplete,lastVerificationDetail,examined:1,errors:1);
            ReportBrokenRegistrationSkippedScanStages(activeReporter);
            activeReporter?.Report(RemovalStage.Verification,RemovalStageState.Incomplete,lastVerificationDetail,examined:1,errors:1);
            ReportBrokenRegistrationCleanupSkipped(activeReporter);
            SetStatus("The broken uninstall registration could not be removed. Review the Activity Log.","تعذر إزالة تسجيل إلغاء التثبيت المعطل. راجع سجل النشاط.");
        }
    }

    private async Task Uninstall(bool deep,ProgramCard? requested=null)
    {
        var card=requested??List.SelectedItem as ProgramCard;
        if(busy||monitorCancellation!=null||card==null)return;
        if(!Operation.Wait(0)){SetStatus("An uninstall operation is already running.","توجد عملية إزالة جارية بالفعل.");return;}
        using var preparation=CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token);
        var token=preparation.Token;directCancellation=preparation;SetRemovalControl(true);
        operationOutcome=BatchItemOutcome.Failed;monitorTask=null;
        bool transferred=false,launchSucceeded=false;UninstallSnapshot? preparedSnapshot=null;busy=true;UpdateActions();
        lastLeftoverResult=null;lastStoreLeftoverScan=null;lastUninstallReport=null;lastQuarantinedItems=0;SetVerificationDetail(null,null);
        lastRemovalSnapshot=null;lastRemovalVerified=false;lastRouteStore=false;
        recheckContexts.Remove(card.Name);
        EnsureLiveWindow(card.Name);
        var reporter=CreateReporter(card.Name);activeReporter=reporter;
        if(!batchActive)liveWindow?.StartProgram(card.Name,1,1);
        activity.Write("INFO",L("Starting removal: ","بدء الإزالة: ")+DisplayFormat.Isolate(card.Name));
        reporter.Report(RemovalStage.Analyzing,RemovalStageState.Running,"Verifying uninstall capabilities and preparing the removal scope");
        try
        {
            SetStatus("Verifying uninstall capabilities…","جارٍ التحقق من طريقة الإزالة…");
            var current=await ReadRemovalInventoryAsync(token);
            var decision=await Task.Run(()=>SmartUninstallSelectionService.Evaluate(card.Program,current),token);
            if(decision.Method is not (UninstallMethod.Deep or UninstallMethod.Games))
            {operationOutcome=BatchItemOutcome.Manual;SetVerificationDetail(decision.Explanation(false),decision.Explanation(true));reporter.Report(RemovalStage.Analyzing,RemovalStageState.Failed,decision.Explanation(arabic));SetStatus(decision.Explanation);activity.Write("WARNING",Status.Text);return;}
            if(decision.GamesEnabled&&!current.Any(p=>UninstallVerificationService.Matches(p,card.Program)&&LeftoverService.EqualPath(p.Location,card.Program.Location)))
            {operationOutcome=BatchItemOutcome.Manual;SetVerificationDetailL("Game installation evidence changed; removal was not started.","تغيّرت بيانات تثبيت اللعبة؛ لم تبدأ الإزالة.");reporter.Report(RemovalStage.Analyzing,RemovalStageState.Failed,lastVerificationDetail);SetStatus("Game installation evidence changed. Refresh before removing it.","تغيّرت بيانات تثبيت اللعبة. حدّث القائمة قبل إزالتها.");return;}
            if(decision.UsesOfficialUninstaller&&!current.Any(p=>UninstallVerificationService.Matches(p,card.Program)&&string.Equals(p.Uninstall,card.Program.Uninstall,StringComparison.OrdinalIgnoreCase)))
            {operationOutcome=BatchItemOutcome.Manual;SetVerificationDetailL("The installation registration changed; removal was not started.","تغيّر سجل التثبيت؛ لم تبدأ الإزالة.");reporter.Report(RemovalStage.Analyzing,RemovalStageState.Failed,lastVerificationDetail);SetStatus("The installation registration changed. Refresh before removing it.","تغيّر سجل التثبيت. حدّث القائمة قبل الإزالة.");return;}
            if(deep!=decision.DeepEnabled){operationOutcome=BatchItemOutcome.Manual;SetVerificationDetail(decision.Explanation(false),decision.Explanation(true));reporter.Report(RemovalStage.Analyzing,RemovalStageState.Failed,decision.Explanation(arabic));SetStatus(decision.Explanation);return;}
            if(StorePackageService.IsStorePackage(card.Program))
            {
                reporter.Report(RemovalStage.Analyzing,RemovalStageState.Completed,
                    "Microsoft Store package route verified and prepared",examined:1,found:1);
                reporter.Report(RemovalStage.OfficialUninstaller,RemovalStageState.Skipped,
                    "Microsoft Store package removal route; the official uninstaller is not used");
                await RemoveStorePackageAsync(card,current,token);
                return;
            }
            if(deep&&!decision.GamesEnabled&&await Task.Run(()=>BrokenRegistrationService.IsBroken(card.Program,token),token))
            {
                reporter.Report(RemovalStage.Analyzing,RemovalStageState.Completed,
                    "Broken uninstall registration cleanup route verified",examined:1,found:1);
                reporter.Report(RemovalStage.OfficialUninstaller,RemovalStageState.Skipped,
                    "Broken uninstall registration cleanup route; the official uninstaller is not used");
                await CleanBrokenRegistrationAsync(card,token);
                return;
            }
            var route=decision.GameRoute;
            SetStatus("Preparing removal and authorized cleanup scope…","جارٍ تجهيز الإزالة ونطاق التنظيف المصرح به…");
            if(route?.CloseLauncher==true&&LauncherRemovalCoordinator.Supports(card.Program))
            {
                using var closeCancellation=CancellationTokenSource.CreateLinkedTokenSource(token);
                directCancellation=closeCancellation;SetRemovalControl(true);
                string launcherName=LauncherRemovalCoordinator.Profile(card.Program)!.Name;
                try
                {
                    SetStatus(lang => BidiText.Localize(lang,"Closing launcher: ","جارٍ إغلاق اللانشر: ") + DisplayFormat.Directional(launcherName,lang));
                    if(!await EpicLauncherCloseService.CloseAuthorizedAsync(
                        force=>LauncherRemovalCoordinator.CloseAsync(card.Program,force,closeCancellation.Token),
                        ()=>{SetStatus("Ending verified launcher processes; continuing automatically…","جارٍ إنهاء عمليات اللانشر المتحقق منها ثم المتابعة تلقائيًا…");activity.Write("INFO",L("Using the original removal authorization to close verified launcher processes: ","تُستخدم موافقة الإزالة الأصلية لإغلاق عمليات اللانشر المتحقق منها: ")+launcherName);},closeCancellation.Token))
                        throw new IOException("Launcher shutdown could not be verified. No uninstaller was started. Close the launcher from its tray icon and retry; no files were removed.");
                    closeCancellation.Token.ThrowIfCancellationRequested();
                    activity.Write("INFO",L("Launcher closed; continuing the same authorized game removal: ","أُغلق اللانشر؛ تُستكمل إزالة اللعبة المصرح بها نفسها: ")+launcherName);
                    SetStatus("Launcher closed. Preparing this game's uninstaller…","أُغلق اللانشر. جارٍ تجهيز مزيل هذه اللعبة…");
                }
                finally{directCancellation=preparation;SetRemovalControl(true);}
            }
            if(route?.DirectEpic==true)
            {
                using var epicCancellation=CancellationTokenSource.CreateLinkedTokenSource(token);
                directCancellation=epicCancellation;SetRemovalControl(true);
                try
                {
                    SetStatus("Closing Epic Games Launcher…","جارٍ إغلاق Epic Games Launcher…");
                    if(!await EpicLauncherCloseService.CloseAuthorizedAsync(
                        force=>EpicLauncherCloseService.CloseAsync(card.Program,force,epicCancellation.Token),
                        ()=>{SetStatus("Ending verified Epic processes; continuing automatically…","جارٍ إنهاء عمليات Epic المتحقق منها ثم المتابعة تلقائيًا…");activity.Write("INFO",L("Using the original removal authorization to close verified Epic processes.","تُستخدم موافقة الإزالة الأصلية لإغلاق عمليات Epic المتحقق منها."));},epicCancellation.Token))
                        throw new IOException("Epic shutdown could not be verified after checking replacement processes. No removal was started. Close Epic from its tray icon and retry; no files were removed.");
                    epicCancellation.Token.ThrowIfCancellationRequested();
                    SetStatus("Epic closed. Continuing removal automatically…","أُغلق Epic. تُستكمل الإزالة تلقائيًا…");
                    activity.Write("INFO",L("Verified Epic shutdown; continuing the same authorized removal operation.","تأكد إغلاق Epic؛ تُستكمل عملية الإزالة المصرح بها نفسها."));
                    var service=new EpicGameRemovalService();
                    var plan=await service.PrepareAsync(card.Program,current,epicCancellation.Token);
                    reporter.Report(RemovalStage.Analyzing,RemovalStageState.Completed,"Epic removal plan prepared",examined:1,found:1);
                    reporter.Report(RemovalStage.OfficialUninstaller,RemovalStageState.Skipped,"Epic direct removal route; the official uninstaller is not used");
                    reporter.Report(RemovalStage.DirectRemoval,RemovalStageState.Running,"Removing verified Epic game files");
                    var progress=new Progress<string>(message=>SetStatus(lang => BidiText.Localize(lang,"Epic direct removal: ","إزالة Epic المباشرة: ") + DisplayFormat.Directional(message,lang)));
                    activity.Write("INFO",L("Epic direct removal authorized; preserving saves and files outside the installed build: ","تم تفويض إزالة Epic المباشرة مع حفظ بيانات الحفظ والملفات خارج قائمة التثبيت: ")+card.Name);
                    var epicCapture=await history.CaptureAsync(card.Program,token:epicCancellation.Token,knownSizeBytes:KnownHistorySize(card));
                    var result=await service.RemoveAsync(plan,current,progress,epicCancellation.Token);
                    foreach(var message in result.Messages)activity.Write(result.Confirmed?"INFO":"WARNING",message);
                    activity.Write("INFO",L("Epic metadata backup: ","نسخة بيانات Epic الاحتياطية: ")+result.Backup);
                    reporter.Report(RemovalStage.DirectRemoval,result.Confirmed?RemovalStageState.Completed:RemovalStageState.Incomplete,
                        $"Epic removal processed {result.Removed} file(s)",examined:result.Removed,found:result.Removed,processed:result.Removed,errors:result.Confirmed?0:1,
                        explanation:result.Confirmed?null:RemovalStageExplanationFactory.Create(
                            "Epic direct removal did not verify that every planned game file was removed.",
                            "لم تتحقق إزالة Epic المباشرة من إزالة كل ملفات اللعبة المخططة.",
                            $"Epic removal processed {result.Removed} file(s) from the verified install plan.",
                            $"عالجت إزالة Epic {result.Removed} من الملفات ضمن خطة التثبيت المتحقق منها.",
                            "Some planned game files may remain; review the Activity Log and retry after resolving the cause.",
                            "قد تبقى بعض ملفات اللعبة المخططة؛ راجع سجل النشاط وأعد المحاولة بعد معالجة السبب."));
                    ReportSkippedScanStages(reporter,
                        "Epic direct removal route does not run a separate leftover scan");
                    reporter.Report(RemovalStage.Verification,result.Confirmed?RemovalStageState.Completed:RemovalStageState.Incomplete,
                        result.Confirmed?"Epic removal verified":"Epic removal verification incomplete",examined:1,processed:result.Confirmed?1:0,errors:result.Confirmed?0:1,
                        explanation:result.Confirmed?null:RemovalStageExplanationFactory.Create(
                            "Epic removal verification did not confirm that the game was completely removed.",
                            "لم يؤكد التحقق من إزالة Epic أن اللعبة قد أزيلت بالكامل.",
                            $"The Epic removal pass processed {result.Removed} file(s) and preserved save data.",
                            $"عالجت جولة إزالة Epic {result.Removed} من الملفات وحفظت بيانات الحفظ.",
                            "Removal is not confirmed; review the remaining game state and retry after resolving the cause.",
                            "لم تتأكد الإزالة؛ راجع حالة اللعبة المتبقية وأعد المحاولة بعد معالجة السبب."));
                    reporter.Report(RemovalStage.QuarantineOrDelete,RemovalStageState.Skipped,
                        result.Confirmed
                            ? "Epic direct removal verified its file plan; no separate leftover quarantine was required"
                            : "Epic removal was not verified; no leftover quarantine was started",
                        explanation:result.Confirmed
                            ? RemovalStageExplanationFactory.Create(
                                "No separate leftover quarantine was required because the Epic direct removal verified its complete file plan.",
                                "لم يكن حجر البقايا المنفصل مطلوبًا لأن إزالة Epic المباشرة تحققت من خطة ملفاتها كاملة.",
                                "The planned game files were handled and save data was preserved.",
                                "عُولجت ملفات اللعبة المخططة وحُفظت بيانات الحفظ.",
                                "No routine leftover from this scope needed quarantine.",
                                "لم تحتج أي بقايا روتينية من هذا النطاق إلى حجر.")
                            : RemovalStageExplanationFactory.Create(
                                "No leftover quarantine was started because Epic removal was not verified.",
                                "لم يبدأ حجر البقايا لأن إزالة Epic لم يتم التحقق منها.",
                                "Save data was preserved; only the planned game file removal was attempted.",
                                "حُفظت بيانات الحفظ؛ ولم تُجرَ سوى محاولة إزالة ملفات اللعبة المخططة.",
                                "Routine leftovers were not scanned or quarantined and remain unchecked.",
                                "لم تُفحص البقايا الروتينية أو تُحجر وتبقى غير مفحوصة."));
                    if(result.Confirmed)
                    {
                        operationOutcome=BatchItemOutcome.Succeeded;
                        SetVerificationDetailL("Epic removal verified; save data was preserved.","تم التحقق من إزالة Epic؛ حُفظت بيانات الحفظ.");
                        RemoveCard(card);await RecordHistoryAsync(card,epicCapture);
                        SetStatus(lang => BidiText.Localize(lang,"Epic game files and local installation records verified as removed. Files deleted: ","تأكد حذف ملفات لعبة Epic وسجلات تثبيتها المحلية. الملفات المحذوفة: ")+DisplayFormat.Directional(DisplayFormat.Number(result.Removed),lang)+BidiText.Localize(lang,". Reopen Epic to confirm its Library view; save data was preserved.",". أعد فتح Epic للتحقق من مكتبته؛ حُفظت بيانات الحفظ."));
                    }
                    else
                    {
                        operationOutcome=BatchItemOutcome.Manual;
                        SetVerificationDetailL("Epic removal verification is incomplete.","التحقق من إزالة Epic غير مكتمل.");
                        SetStatus("Epic removal is incomplete. Review Activity Log; no success was assumed.","إزالة Epic غير مكتملة. راجع سجل النشاط؛ لم يُفترض النجاح.");
                    }
                }
                catch(OperationCanceledException)
                {operationOutcome=BatchItemOutcome.Manual;SetVerificationDetailL("Epic removal was cancelled.","أُلغيت إزالة Epic.");SetStatus("Epic removal cancelled. Completed file deletions cannot be undone; refresh before retrying.","أُلغيت إزالة Epic. لا يمكن التراجع عن الملفات المحذوفة؛ حدّث القائمة قبل إعادة المحاولة.");activity.Write("WARNING",Status.Text);}
                catch(Exception error)when(LauncherMetadataDiscovery.ReadFailure(error)||error is Win32Exception)
                {operationOutcome=BatchItemOutcome.Failed;SetVerificationDetailL("Epic removal stopped before verification.","توقفت إزالة Epic قبل التحقق.");SetStatus("Epic removal stopped. Close Epic and the game, check permissions, then refresh before retrying.","توقفت إزالة Epic. أغلق Epic واللعبة، وتحقق من الصلاحيات، ثم حدّث القائمة قبل إعادة المحاولة.");CrashDiagnostics.Record("Epic removal",error);activity.Write("WARNING",Status.Text);}
                finally{directCancellation=preparation;SetRemovalControl(true);}
                return;
            }
            var captureTask = history.CaptureAsync(card.Program, token: token, knownSizeBytes: KnownHistorySize(card));
            var snapshotTask = new SharedLeftoverScanner().CaptureAsync(card.Program, token, includePersonalData:true);
            await Task.WhenAll(captureTask, snapshotTask);
            token.ThrowIfCancellationRequested();
            var capture = await captureTask;
            var snapshot = await snapshotTask;
            preparedSnapshot = snapshot;
            officialPlan=await new RemovalEngine().PlanAsync(snapshot,current,deep&&!decision.UsesOfficialUninstaller,token);
            advancedCard=null;advancedPlan=null;
            if(deep&&!decision.UsesOfficialUninstaller)
            {
                var prepared=officialPlan;officialPlan=null;transferred=true;
                await RunDirectPassAsync(card,null,prepared,current,reporter:activeReporter);return;
            }
            string target;IReadOnlyList<string> arguments;
            // Revalidate immediately before launch, not just when the row was selected.
            decision=await Task.Run(()=>SmartUninstallSelectionService.Evaluate(card.Program,current),token);
            if(decision.GamesEnabled&&decision.GameRoute!=null)
            {route=decision.GameRoute;target=route.Target;arguments=route.Arguments;}
            else if(decision.UsesOfficialUninstaller&&TryParseUninstaller(card.Program.Uninstall,out var exe,out var args))
            {target=exe;arguments=args;}
            else throw new IOException("The verified uninstall route is no longer available.");
            var start=new ProcessStartInfo(target){UseShellExecute=true};foreach(var argument in arguments)start.ArgumentList.Add(argument);
            var launchedUtc=DateTime.UtcNow;
            var process=Process.Start(start);
            if(process==null&&Path.IsPathFullyQualified(target))throw new IOException("The uninstaller process could not be started.");
            launchSucceeded=true;
            bool trackExit=route?.TrackProcess==true||decision.UsesOfficialUninstaller||(route?.ManualInteraction==false&&Path.IsPathFullyQualified(target)&&
                (Path.GetFileName(target).Contains("unins",StringComparison.OrdinalIgnoreCase)||Path.GetFileName(target).Equals("msiexec.exe",StringComparison.OrdinalIgnoreCase)));
            if(trackExit&&process!=null)officialProcessExit=Task.Run(()=>UninstallProcessTracker.WaitAsync(process,launchedUtc));
            else{process?.Dispose();officialProcessExit=null;}
            SetStatus(lang=>route?.ManualInteraction==true?BidiText.Localize(lang,"Manual action is required inside the launcher; Polar is monitoring only.","يلزم إكمال الإزالة داخل اللانشر؛ يراقب Polar النتيجة فقط."):BidiText.Localize(lang,"Official removal started. Verifying the installation state…","بدأت الإزالة الرسمية. جارٍ التحقق من حالة التثبيت…"));
            activity.Write("INFO",L("Uninstall workflow: ","مسار الإزالة: ")+card.Name+" · "+decision.Method+(route?.ManualInteraction==true?" · manual launcher interaction required":""));
            EnsureLiveWindow(card.Name);
            officialReporter=activeReporter??CreateReporter(card.Name);
            activeReporter=officialReporter;
            // Initial assessment is finished before the official uninstaller
            // opens; it must never stay Running behind a later stage.
            officialReporter.Report(RemovalStage.Analyzing,RemovalStageState.Completed,
                "Uninstall route verified and removal plan prepared",examined:1,found:1);
            officialReporter.Report(RemovalStage.OfficialUninstaller,RemovalStageState.Running,"Official uninstaller started; monitoring the installation state");
            StartMonitoring(card,snapshot,capture,true);transferred=true;
        }
        catch(OperationCanceledException){operationOutcome=BatchItemOutcome.Manual;SetStatus("Uninstall preparation cancelled.","أُلغي تجهيز الإزالة.");}
        catch(Exception ex)when(LauncherMetadataDiscovery.ReadFailure(ex)||ex is Win32Exception)
                {
            if(ex is Win32Exception{NativeErrorCode:1223})
            {SetStatus("Windows authorization was cancelled. No automatic cleanup was performed.","أُلغي تفويض Windows. لم يُنفذ تنظيف تلقائي.");activity.Write("INFO",Status.Text);return;}
            // Only a missing/invalid executable can enter automatic direct
            // fallback. UAC cancellation, access denial and partial execution
            // are not authorization to delete the installation instead.
            bool missingOrInvalid=ex is FileNotFoundException or DirectoryNotFoundException||ex is Win32Exception{NativeErrorCode:2 or 3 or 193};
            if(deep&&!launchSucceeded&&preparedSnapshot!=null&&missingOrInvalid)
            {
                try
                {
                    var fresh=await ReadRemovalInventoryAsync(token);
                    DirectRemovalService.Validate(card.Program,fresh);
                    var fallback=await new RemovalEngine().PlanAsync(preparedSnapshot,fresh,true,token);
                    activity.Write("WARNING",L("The official executable is unavailable; using the authorized validated direct fallback.","المزيل الرسمي غير متاح؛ تُستخدم الإزالة المباشرة المتحقق منها ضمن التفويض."));
                    officialPlan=null;officialReporter=null;transferred=true;await RunDirectPassAsync(card,null,fallback,fresh,true,activeReporter);return;
                }
                catch(Exception fallbackError)when(LauncherMetadataDiscovery.ReadFailure(fallbackError))
                {activity.Write("WARNING",L("Safe direct fallback is unavailable.","الإزالة المباشرة الآمنة غير متاحة.")+" · "+fallbackError.GetType().Name);}
            }
            if(officialPlan?.Root!=null&&!launchSucceeded)await RetainEligibleContextAsync(card,officialPlan);
            SetStatus("The uninstall workflow could not be started; no success was assumed.","تعذر بدء الإزالة؛ لم يُفترض نجاحها.");activity.Write("WARNING",Status.Text+" · "+ex.GetType().Name);
        }
        finally
        {
            directCancellation=null;
            if(!transferred)
            {
                officialReporter=null;
                busy=false;officialPlan=null;SetRemovalControl(false);ReleaseRemovalOperation();UpdateActions();
                if(!batchActive){FinishLiveProgram(card,operationOutcome);FinishLiveWindow();}
            }
            activity.Write(transferred||operationOutcome==BatchItemOutcome.Succeeded?"INFO":"WARNING",L("Removal dispatch finished: ","انتهى بدء الإزالة: ")+DisplayFormat.Isolate(card.Name));
        }
    }
    private void ReleaseRemovalOperation()
    {
        var pending=officialProcessExit;officialProcessExit=null;
        // Cancelling UI monitoring or navigating away must not permit a second
        // removal while our registered uninstaller is still changing files.
        if(pending is {IsCompleted:false})
            _=pending.ContinueWith(_=>Operation.Release(),CancellationToken.None,TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
        else Operation.Release();
    }
    private static async Task WaitForOfficialExitAsync(Process process)
    {
        using(process)await process.WaitForExitAsync();
    }
    private static bool TryParseUninstaller(string raw,out string executable,out string[] arguments) => UninstallCommandService.TryParse(raw,out executable,out arguments);
    private async void CardLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is Border { DataContext: ProgramCard card } && !card.IconRequested)
        {
            card.IconRequested = true;
            try
            {
                var icon=await ApplicationIconResolver.ResolveAsync(card.Program);
                if(icon!=null)card.SetIcon(icon);
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException
                or InvalidOperationException or FormatException or COMException)
            { CrashDiagnostics.Record("Application icon",ex); }
        }
    }
}

public sealed class ProgramCard : INotifyPropertyChanged
{
    private bool arabic;
    private bool calculating;
    private readonly string unknown;
    public InstalledProgram Program { get; }
    public string Name => string.IsNullOrWhiteSpace(Program.Name)?unknown:Program.Name.Trim();
    public long? MeasuredSizeKb {get;private set;}
    public string FallbackGlyph => string.IsNullOrWhiteSpace(Program.Identifier)?"▣":"♧";
    private string details = "";
    public string Details { get => details; private set { if (details == value) return; details = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Details))); } }
    public string Location { get; }
    public string Version { get; }
    public string Publisher { get; }
    private string size = "";
    public string Size { get => size; private set { if (size == value) return; size = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Size))); } }
    public bool IconRequested { get; set; }
    public ImageSource? Icon { get; private set; }
    public Brush Border { get; private set; } = (Brush)Application.Current.Resources["HomeBorderBrush"];
    public event PropertyChangedEventHandler? PropertyChanged;
    public ProgramCard(InstalledProgram program, bool arabic)
    {
        this.arabic = arabic;
        Program = program; unknown = "—";
        long? reportedSize = program.SizeKb is long s && s > 0 && s<=long.MaxValue/1024 ? s : null;
        MeasuredSizeKb=reportedSize;
        Version = string.IsNullOrWhiteSpace(program.Version) ? unknown : program.Version;
        Publisher = string.IsNullOrWhiteSpace(program.Publisher) ? unknown : program.Publisher;
        Size = reportedSize is long rs ? DisplayFormat.Size(rs * 1024L, arabic) : unknown;
        Details = $"{(string.IsNullOrWhiteSpace(program.Publisher) ? unknown : program.Publisher)}  ·  {(string.IsNullOrWhiteSpace(program.Version) ? unknown : program.Version)}  ·  {Size}  ·  {program.Source}";
        Location = string.IsNullOrWhiteSpace(program.Location) ? unknown : program.Location;
    }
    public void UpdateSize(long? sizeKb)
    {
        long? reported = sizeKb is long s && s > 0 && s<=long.MaxValue/1024 ? s : null;
        calculating=false;
        MeasuredSizeKb=reported;
        Size = reported is long rs ? DisplayFormat.Size(rs * 1024L, arabic) : unknown;
        Details = $"{(string.IsNullOrWhiteSpace(Program.Publisher) ? unknown : Program.Publisher)}  ·  {(string.IsNullOrWhiteSpace(Program.Version) ? unknown : Program.Version)}  ·  {Size}  ·  {Program.Source}";
    }
    public void SetCalculating()
    {
        calculating=true;
        Size = arabic ? "جارٍ الحساب…" : "Calculating…";
    }
    public void SetLanguage(bool value)
    {
        arabic=value;
        if(calculating) SetCalculating();
        else UpdateSize(MeasuredSizeKb);
    }
    public void SetIcon(ProgramIcon icon)
    {
        Icon = icon.Image;
        if (icon.Accent is Color color)
        {
            var theme = ((SolidColorBrush)Application.Current.Resources["HomeBorderBrush"]).Color;
            Border = new SolidColorBrush(Color.FromRgb((byte)((theme.R * 3 + color.R) / 4), (byte)((theme.G * 3 + color.G) / 4), (byte)((theme.B * 3 + color.B) / 4)));
        }
        PropertyChanged?.Invoke(this, new(nameof(Icon))); PropertyChanged?.Invoke(this, new(nameof(Border)));
    }
}
