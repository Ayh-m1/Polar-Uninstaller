using System.IO;

namespace PolarUninstallerWpf.Services;

public sealed record PlannedFile(string Path, long Bytes, DateTime Written);
public sealed record RemovalPlan(UninstallSnapshot Snapshot, string? Root,
    IReadOnlyList<PlannedFile> Files, IReadOnlyList<string> Directories, IReadOnlyList<string> Notes);
public sealed record RemovalPass(RemovalPlan Plan, LeftoverCleanupResult Cleanup,
    IReadOnlyList<LeftoverCandidate> Remaining);

/// <summary>
/// One engine for direct removal and its explicit second-stage retry. Identity
/// is captured BEFORE uninstall, not reconstructed from a stale inventory row.
/// Official completion calls InspectAsync only; it never executes this plan.
/// </summary>
public sealed class RemovalEngine
{
    private readonly SharedLeftoverScanner scanner;
    private readonly QuarantineService quarantine;
    public RemovalEngine(SharedLeftoverScanner? scanner=null,QuarantineService? quarantine=null)
    {
        this.quarantine=quarantine??new QuarantineService();
        this.scanner=scanner??new SharedLeftoverScanner(quarantine:this.quarantine);
    }

    public async Task<RemovalPlan> PlanAsync(UninstallSnapshot snapshot,
        IReadOnlyList<InstalledProgram> inventory, bool direct, CancellationToken token)
    {
        string? root=null;
        if(direct) root=DirectRemovalService.Validate(snapshot.Program,inventory);
        else
        {
            // Never weaken the policy for MSI, games, shared/system components
            // simply because their official uninstaller has already run.
            try { root=DirectRemovalService.Validate(snapshot.Program,inventory); }
            catch(IOException) { }
        }
        var files=new List<PlannedFile>();var directories=new List<string>();var notes=new List<string>();
        if(root!=null) await Task.Run(()=>
        {
            var pending=new Stack<string>();if(Directory.Exists(root))pending.Push(root);
            while(pending.TryPop(out var path))
            {
                token.ThrowIfCancellationRequested();
                if(RemovalDataPolicy.Preserve(path,root))continue;
                try
                {
                    EnsurePath(path,root);
                    directories.Add(path);
                    foreach(var entry in new DirectoryInfo(path).EnumerateFileSystemInfos())
                    {
                        token.ThrowIfCancellationRequested();
                        try
                        {
                            EnsurePath(entry.FullName,root);
                            if(entry is DirectoryInfo child)pending.Push(child.FullName);
                            else if(entry is FileInfo file&&!RemovalDataPolicy.Preserve(file.FullName,root))files.Add(new(file.FullName,file.Length,file.LastWriteTimeUtc));
                        }
                        catch(Exception ex) when(IsItemError(ex)){notes.Add("Skipped: "+entry.FullName+" ("+Reason(ex)+")");}
                    }
                }
                catch(Exception ex) when(IsItemError(ex)){notes.Add("Skipped folder: "+path+" ("+Reason(ex)+")");}
            }
        },token);
        return new(snapshot,root,files,directories,notes);
    }

    public Task<IReadOnlyList<LeftoverCandidate>> InspectAsync(RemovalPlan plan,
        IReadOnlyList<InstalledProgram> inventory, CancellationToken token)=>
        Task.Run(()=>InspectCoreAsync(plan,inventory,token),token);

    private async Task<IReadOnlyList<LeftoverCandidate>> InspectCoreAsync(RemovalPlan plan,
        IReadOnlyList<InstalledProgram> inventory, CancellationToken token)
    {
        var result=(await scanner.ScanAsync(plan.Snapshot,inventory,null,token)).ToList();
        if(plan.Root!=null)
        {
            // Revalidate against the CURRENT inventory. Do not delete a new
            // application that reused the original directory.
            try
            {
                var root=DirectRemovalService.Validate(plan.Snapshot.Program,inventory);
                foreach(var file in plan.Files)
                {
                    token.ThrowIfCancellationRequested();
                    if(RemovalDataPolicy.Preserve(file.Path,root))continue;
                    try
                    {
                        EnsurePath(file.Path,root);
                        var info=new FileInfo(file.Path);
                        if(info.Exists&&info.Length==file.Bytes&&info.LastWriteTimeUtc==file.Written)
                            result.Add(new("File",file.Path,file.Bytes,"Captured verified installation file",()=>throw new InvalidOperationException("Execute the removal plan, not an inspection candidate."),()=>File.Exists(file.Path)));
                    }
                    catch(Exception ex)when(IsItemError(ex)){ }
                }
                foreach(var directory in plan.Directories.Where(Directory.Exists))
                {
                    if(RemovalDataPolicy.Preserve(directory,root))continue;
                    try
                    {
                        EnsurePath(directory,root);
                        if(!Directory.EnumerateFileSystemEntries(directory).Any())result.Add(new("Folder",directory,0,"Empty captured installation folder",()=>throw new InvalidOperationException("Execute the removal plan."),()=>Directory.Exists(directory)));
                    }
                    catch(Exception ex)when(IsItemError(ex)){ }
                }
            }
            catch(Exception ex)when(IsItemError(ex)){ }
        }
        return result.DistinctBy(c=>c.Category+"|"+c.Path,StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public async Task<RemovalPass> ExecuteAsync(RemovalPlan plan,IReadOnlyList<InstalledProgram> inventory,
        IProgress<string>? progress,CancellationToken token,IReadOnlySet<string>? authorizedCleanup=null,bool removalVerified=false,
        RemovalOperationReporter? reporter=null,bool deferVerificationTerminal=false)
    {
        var removedPaths=new List<string>();var failedPaths=new List<string>();var skippedPaths=new List<string>();
        var messages=new List<string>(plan.Notes);long bytes=0;int files=0,folders=0;
        var directRunning = RemovalStageExplanationFactory.Create(
            "No direct-removal plan applies; this route uses the official uninstaller instead.",
            "لا تنطبق خطة حذف مباشر؛ يستخدم هذا المسار مزيل التثبيت الرسمي بدلًا من ذلك.",
            "The official uninstaller/removal route is responsible for removing the program.",
            "مسار مزيل التثبيت الرسمي/الإزالة هو المسؤول عن إزالة البرنامج.",
            "No direct file deletion was performed by this stage.",
            "لم يُنفَّذ أي حذف مباشر للملفات في هذه المرحلة.");
        reporter?.Report(RemovalStage.DirectRemoval,plan.Root!=null?RemovalStageState.Running:RemovalStageState.Skipped,
            plan.Root!=null?"Executing the verified direct-removal plan":"No direct-removal plan applies; official removal is used",
            explanation:plan.Root!=null?null:directRunning);
        if(plan.Root!=null)
        {
            var root=DirectRemovalService.Validate(plan.Snapshot.Program,inventory);
            await Task.Run(async()=>
            {
                var changes=new List<FileChange>();
                try
                {
                var clock=System.Diagnostics.Stopwatch.StartNew();
                int handled=0,fileFailures=0,fileSkipped=0,reportedProcessed=0,reportedErrors=0,reportedWarnings=0;
                int progressStep=Math.Max(1,plan.Files.Count/100);
                void ReportFileProgress()
                {
                    if(reporter==null)return;
                    int newProcessed=files-reportedProcessed,newErrors=fileFailures-reportedErrors,newWarnings=fileSkipped-reportedWarnings;
                    reporter.Report(RemovalStage.ProgramFiles,RemovalStageState.Running,
                        $"Processing verified file {handled} of {plan.Files.Count}",
                        processed:Math.Max(0,newProcessed),errors:Math.Max(0,newErrors),warnings:Math.Max(0,newWarnings),
                        progressCurrent:handled,progressTotal:plan.Files.Count);
                    reportedProcessed=files;reportedErrors=fileFailures;reportedWarnings=fileSkipped;
                }
                reporter?.Report(RemovalStage.ProgramFiles,RemovalStageState.Running,
                    $"Processing {plan.Files.Count} verified file(s) inside the installation folder",
                    progressCurrent:0,progressTotal:plan.Files.Count);
                foreach(var file in plan.Files)
                {
                    token.ThrowIfCancellationRequested();
                    handled++;
                    if(RemovalDataPolicy.Preserve(file.Path,root))
                    {
                        skippedPaths.Add(file.Path);fileSkipped++;messages.Add("Preserved personal/settings data outside routine removal scope: "+file.Path);
                        if(handled==plan.Files.Count||handled%progressStep==0)ReportFileProgress();
                        continue;
                    }
                    try
                    {
                        EnsurePath(file.Path,root);
                        var info=new FileInfo(file.Path);
                        if(!info.Exists)
                        {
                            if(handled==plan.Files.Count||handled%progressStep==0)ReportFileProgress();
                            continue;
                        }
                        if(info.Length!=file.Bytes||info.LastWriteTimeUtc!=file.Written)
                        {
                            skippedPaths.Add(file.Path);fileSkipped++;messages.Add("Skipped changed file: "+file.Path);
                            if(handled==plan.Files.Count||handled%progressStep==0)ReportFileProgress();
                            continue;
                        }
                        // Verified files are moved to restorable quarantine, never
                        // permanently deleted. Read-only, locked or failed moves
                        // keep the file in place and report the real reason.
                        var moved=await quarantine.QuarantineFileAsync(file.Path,"File",plan.Snapshot.Program.Name,
                            "Verified installation file from the removal plan",reporter?.OperationId,token);
                        if(!moved.Success)
                        {
                            failedPaths.Add(file.Path);fileFailures++;messages.Add("Failed file: "+file.Path+" ("+moved.Message+")");
                            if(handled==plan.Files.Count||handled%progressStep==0)ReportFileProgress();
                            continue;
                        }
                        if(File.Exists(file.Path))throw new IOException("File remains after quarantine.");
                        changes.Add(new(file.Path,true,file.Bytes));files++;bytes+=file.Bytes;removedPaths.Add(file.Path);
                        messages.Add("Quarantined file: "+file.Path+" (restorable, id "+(moved.Entry?.Id??"?")+")");
                    }
                    catch(Exception ex) when(IsItemError(ex)){failedPaths.Add(file.Path);fileFailures++;messages.Add("Failed file: "+file.Path+" ("+Reason(ex)+")");}
                    if(clock.ElapsedMilliseconds>150){progress?.Report(files.ToString("N0"));clock.Restart();}
                    if(handled==plan.Files.Count||handled%progressStep==0)ReportFileProgress();
                }
                // Flush the remaining real counter deltas before the terminal
                // state; the terminal report adds only examined/found so no
                // counter is ever counted twice.
                if(handled>0)ReportFileProgress();
                // Program Files is later than DirectRemoval in the checklist,
                // so DirectRemoval settles first and Program Files then settles
                // without any later checkmark appearing while it is Running.
                int fileFailed=failedPaths.Count;
                var programState=fileFailed>0?RemovalStageState.Incomplete:RemovalStageState.Completed;
                string programMessage=$"Quarantined {files} file(s), retained or failed {fileFailed}, skipped {skippedPaths.Count}";
                var programExplanation=programState==RemovalStageState.Incomplete
                    ? RemovalStageExplanationFactory.Create(
                        $"{fileFailed} verification-approved file(s) inside the installation folder could not be quarantined and remain in place.",
                        $"تعذر حجر {fileFailed} من ملفات التثبيت المعتمدة والتحقق منها وبقيت في مكانها.",
                        $"Quarantined {files} file(s) whose identity was verified before the move; {skippedPaths.Count} preserved or changed item(s) were kept on purpose.",
                        $"حُجر {files} ملفًا بعد التحقق من هويته قبل النقل؛ واحتُفظ بـ{skippedPaths.Count} عنصرًا محفوظًا أو متغيرًا عن قصد.",
                        "The retained files remain unclean; resolve the lock or permission cause and re-run the checks.",
                        "الملفات الباقية ما زالت دون تنظيف؛ عالج سبب القفل أو الصلاحيات ثم أعد تشغيل الفحوص.")
                    : null;
                foreach(var directory in plan.Directories.OrderByDescending(d=>d.Length))
                {
                    token.ThrowIfCancellationRequested();
                    if(RemovalDataPolicy.Preserve(directory,root))continue;
                    try
                    {
                        EnsurePath(directory,root);
                        if(!Directory.Exists(directory))continue;
                        // Retained personal data or uncertain new content does not
                        // authorize recursive folder deletion or a false cleanup failure.
                        if(Directory.EnumerateFileSystemEntries(directory).Any())continue;
                        Directory.Delete(directory,false);changes.Add(new(directory,true,0,true));folders++;removedPaths.Add(directory);messages.Add("Removed folder: "+directory);
                    }
                    catch(Exception ex) when(IsItemError(ex)){failedPaths.Add(directory);messages.Add("Retained folder: "+directory+" ("+Reason(ex)+")");}
                }
                // DirectRemoval is earlier in the checklist, so it settles
                // before ProgramFiles; no later checkmark appears while an
                // earlier required stage is still Running.
                var directState=failedPaths.Count>0?RemovalStageState.Incomplete:RemovalStageState.Completed;
                var directExplanation=directState==RemovalStageState.Incomplete
                    ? RemovalStageExplanationFactory.Create(
                        $"{failedPaths.Count} planned or directory item(s) could not be removed or retained safely during direct removal.",
                        $"تعذرت إزالة أو معالجة {failedPaths.Count} من العناصر المخططة أو المجلدات بأمان أثناء الحذف المباشر.",
                        $"{removedPaths.Count} planned item(s) were handled and verified; {skippedPaths.Count} preserved or changed item(s) were kept on purpose.",
                        $"عُولج وتُحقق من {removedPaths.Count} من العناصر المخططة؛ واحتُفظ بـ{skippedPaths.Count} عنصرًا محفوظًا أو متغيرًا عن قصد.",
                        "The listed failed items remain in place and require attention; resolve the cause and re-run the checks.",
                        "العناصر الفاشلة المذكورة بقيت في مكانها وتحتاج إلى معالجة؛ عالج السبب ثم أعد تشغيل الفحوص.",
                        string.Join(" | ", failedPaths.Take(4)))
                    : null;
                reporter?.Report(RemovalStage.DirectRemoval,
                    directState,
                    $"Direct removal plan finished: {removedPaths.Count} item(s) handled, {failedPaths.Count} retained or failed, {skippedPaths.Count + plan.Notes.Count} skipped",
                    processed: removedPaths.Count, errors: failedPaths.Count, warnings: skippedPaths.Count + plan.Notes.Count,
                    explanation: directExplanation);
                reporter?.Report(RemovalStage.ProgramFiles, programState, programMessage,
                    examined: plan.Files.Count, found: files + fileFailed,
                    progressCurrent: handled, progressTotal: plan.Files.Count,
                    explanation: programExplanation);
                }finally{await FileChangeHub.PublishAsync(changes).ConfigureAwait(false);}
            },token);
        }
        // Use the ORIGINAL registry/shortcut capture, even after files and the
        // uninstall registration disappeared. Each remover revalidates its target.
        var cleanup=await Task.Run(()=>scanner.CleanupAsync(plan.Snapshot,inventory,null,token,authorizedCleanup,removalVerified,reporter,deferTerminal:true),token);
        reporter?.Report(RemovalStage.Verification,RemovalStageState.Running,"Verifying that no selected file, folder or registration remains");
        var remaining=await InspectAsync(plan,inventory,token);
        bool Retained(string path)
        {
            try{File.GetAttributes(path);return true;}
            catch(FileNotFoundException){return false;}catch(DirectoryNotFoundException){return false;}
            catch(Exception ex)when(IsItemError(ex)){return true;}
        }
        failedPaths=failedPaths.Where(Retained).ToList();
        skippedPaths=skippedPaths.Where(Retained).ToList();
        var remainingPaths=remaining.Select(c=>c.Path).Concat(failedPaths).Concat(skippedPaths)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var total=cleanup with
        {
            Removed=cleanup.Removed+files+folders, FilesRemoved=cleanup.FilesRemoved+files,
            FoldersRemoved=cleanup.FoldersRemoved+folders, Failed=cleanup.Failed+failedPaths.Count,
            Skipped=cleanup.Skipped+skippedPaths.Count+plan.Notes.Count,ReclaimedBytes=cleanup.ReclaimedBytes+bytes,
            RemovedPaths=cleanup.RemovedPaths.Concat(removedPaths).ToArray(),
            FailedPaths=cleanup.FailedPaths.Concat(failedPaths).ToArray(),SkippedPaths=cleanup.SkippedPaths.Concat(skippedPaths).ToArray(),
            RemainingPaths=cleanup.RemainingPaths.Concat(remainingPaths).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
            Messages=messages.Concat(cleanup.Messages).ToArray()
        };
        var verificationState=remaining.Count>0||total.Failed>0?RemovalStageState.Incomplete:RemovalStageState.Completed;
        string verificationMessage=remaining.Count>0?$"{remaining.Count} item(s) still remain after the pass":"No planned item remains";
        long vExamined=plan.Files.Count+plan.Directories.Count,vFound=remaining.Count,
            vProcessed=removedPaths.Count,vErrors=total.Failed,vWarnings=total.Skipped;
        var verificationExplanation=verificationState==RemovalStageState.Incomplete
            ? RemovalStageExplanationFactory.Create(
                remaining.Count>0
                    ? $"{remaining.Count} item(s) could still be found after the removal pass."
                    : $"{total.Failed} item(s) failed during removal or cleanup.",
                remaining.Count>0
                    ? $"ما زال {remaining.Count} عنصرًا يمكن العثور عليه بعد جولة الإزالة."
                    : $"فشل {total.Failed} عنصرًا أثناء الإزالة أو التنظيف.",
                $"{removedPaths.Count} planned item(s) were handled; {total.Skipped} preserved or skipped item(s) were kept on purpose and are not counted as failures.",
                $"عُولج {removedPaths.Count} من العناصر المخططة؛ واحتُفظ بـ{total.Skipped} عنصرًا محفوظًا أو متجاوزًا عن قصد ولا تُحتسب كأخطاء.",
                "The remaining items were not assumed gone; review the reported failures and re-run the checks after resolving the cause.",
                "لم يُفترض اختفاء العناصر المتبقية؛ راجع الأخطاء المذكورة وأعد تشغيل الفحوص بعد معالجة السبب.",
                string.Join(" | ", remaining.Select(c=>c.Path).Concat(failedPaths).Take(4)))
            : null;
        if (deferVerificationTerminal)
            reporter?.DeferTerminal(RemovalStage.Verification, verificationState, verificationMessage,
                examined:vExamined,found:vFound,processed:vProcessed,errors:vErrors,warnings:vWarnings,
                explanation:verificationExplanation);
        else
        {
            reporter?.Report(RemovalStage.Verification,verificationState,verificationMessage,
                examined:vExamined,found:vFound,processed:vProcessed,errors:vErrors,warnings:vWarnings,
                explanation:verificationExplanation);
            reporter?.FlushDeferredTerminal(RemovalStage.QuarantineOrDelete);
        }
        total=total with { Quarantined=cleanup.Quarantined+files };
        return new(plan,total,remaining);
    }

    internal static void EnsurePath(string path,string root)
    {
        DirectRemovalService.ValidateRoot(root);
        string full=Path.GetFullPath(path), parent=Path.GetFullPath(root).TrimEnd('\\');
        if(!full.Equals(parent,StringComparison.OrdinalIgnoreCase)&&!full.StartsWith(parent+"\\",StringComparison.OrdinalIgnoreCase))
            throw new IOException("Target is outside the verified installation.");
        for(string? p=full;p!=null;p=Path.GetDirectoryName(p))
        {
            // File.Exists hides access-denied: GetAttributes does not.
            try{if((File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0)throw new IOException("Symbolic link or junction retained.");}
            catch(FileNotFoundException){ }catch(DirectoryNotFoundException){ }
            if(p.Equals(parent,StringComparison.OrdinalIgnoreCase))break;
        }
    }
    internal static bool IsItemError(Exception ex)=>ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException or InvalidOperationException;
    internal static string Reason(Exception ex)=>ex is UnauthorizedAccessException or System.Security.SecurityException?"access denied; administrator permission may be required":ex is IOException&&((ex.HResult&0xffff)==32||(ex.HResult&0xffff)==33)?"locked by a process":ex is FileNotFoundException or DirectoryNotFoundException?"already absent":ex.Message;
}
