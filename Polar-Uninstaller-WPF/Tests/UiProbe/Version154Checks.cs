using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Shapes;
using PolarUninstallerWpf;
using PolarUninstallerWpf.Services;
using Path=System.IO.Path;

internal static partial class Parts146Checks
{
    internal static int RunVersion154()
    {
        Setup("Version154");
        string cache=Directory.CreateDirectory(Path.Combine(root,"cache")).FullName;
        string folder=Directory.CreateDirectory(Path.Combine(root,"scan","nested")).Parent!.FullName;
        string hidden=Path.Combine(folder,"nested","hidden.bin");
        File.WriteAllBytes(hidden,new byte[4096]);
        File.SetAttributes(hidden,FileAttributes.Hidden);
        string drive=Path.GetPathRoot(folder)!;
        var older=new StorageSnapshot([],[],0,false) { Root=drive,IsDriveRoot=true,CompletedAt=DateTimeOffset.UtcNow.AddHours(-1) };
        File.WriteAllText(Path.Combine(cache,"old-drive.json"),JsonSerializer.Serialize(older));
        DashboardStorageService.UseCacheDirectory(cache);
        var scan=new DashboardStorageService().ScanAsync(folder,default);
        Wait(scan);
        DashboardStorageService.UseCacheDirectory(cache);
        Wait(DashboardStorageService.LoadCacheAsync());
        var latest=DashboardStorageService.LastSnapshot;
        Check(latest is { FilesScanned:1,TotalBytes:4096,FoldersScanned:2 }&&latest.Root==folder&&
            latest.CompletedAt==scan.Result.CompletedAt&&latest.LargestFolders.Count==1,
            "Last folder scan restores its path, ranked rows, counts, sizes and timestamp from disk");
        Check(DashboardStorageService.TryGetCached(drive)?.IsDriveRoot==true,"Older drive cache remains available without taking priority");
        var log=new ActivityLogService(app.Dispatcher);
        var dashboard=new DashboardView(false,log);
        Invoke(dashboard,"ShowDrive",new DriveSummary(drive,100,50));
        Invoke(dashboard,"RestoreLastScan");
        Invoke(dashboard,"ShowDrive",new DriveSummary(drive,100,49));
        Check(Equals(Field(dashboard,"scanRoot"),folder)&&Field(dashboard,"displayedSnapshot") is StorageSnapshot,
            "Updating the drive display leaves the restored scan intact");
        Invoke(dashboard,"RestoreAfterInterruptedScan",true);
        Check(Equals(Field(dashboard,"scanRoot"),folder)&&((SelectableText)dashboard.FindName("ScanStatus")).Text.Contains("Scan cancelled"),
            "Cancelling a newer scan keeps the last completed result");

        var measured=FolderSizeService.GetAsync(folder,default);
        Wait(measured);
        Check(measured.Result.Bytes==4096&&!measured.Result.Unavailable,"Folder sizing includes files marked hidden");
        string profile=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string appData=Path.Combine(profile,"AppData");
        var protectedPaths=new[]{"Local","LocalLow","Roaming"}.Select(leaf=>Path.Combine(appData,leaf,"Polar154-ReadOnly")).Append(appData);
        Check(protectedPaths.All(path=>BrowserOperationsService.IsProfileDataPath(path)&&IsDeletionBlocked(path))&&
            IsDeletionBlocked(Path.Combine(profile,"Local Settings"))&&!BrowserOperationsService.IsProfileDataPath(folder),
            "Manual deletion guard covers AppData, its three data trees, and the legacy alias without blocking unrelated paths");
        var explorer=typeof(BrowserOperationsService).GetMethod("ExplorerStart",BindingFlags.NonPublic|BindingFlags.Static)!;
        var start=(System.Diagnostics.ProcessStartInfo)explorer.Invoke(null,new object[]{appData,true})!;
        Check(start.FileName=="explorer.exe"&&start.ArgumentList.Single()==appData,"Open Folder passes the directory to Windows Explorer");
        var reveal=(System.Diagnostics.ProcessStartInfo)explorer.Invoke(null,new object[]{hidden,false})!;
        Check(reveal.FileName=="explorer.exe"&&reveal.Arguments==$"/select,\"{hidden}\"","Open File asks Explorer to select the exact file");

        var filesPage=new FileBrowserView(false,folder,log,settings:new SettingsService(Path.Combine(root,"explorer-settings")));
        var files=(ListView)filesPage.FindName("Files");
        var actions=(Grid)filesPage.FindName("Actions");
        Button ExplorerButton()=>(Button)Field(filesPage,"openInExplorerAction")!;
        var protectedFolder=new BrowserEntry("AppData",appData,true,null);
        var protectedFile=new BrowserEntry("fixture",Path.Combine(appData,"Polar154 ReadOnly.bin"),false,1);
        files.ItemsSource=new[]{protectedFolder,protectedFile};
        Check(ExplorerButton().Visibility==Visibility.Collapsed&&actions.Children.OfType<Button>().Count()==3,
            "The bottom bar has one replacement Explorer command, hidden without selection");
        files.SelectedItem=protectedFolder;
        Check(ExplorerButton().Visibility==Visibility.Visible&&Equals(ExplorerButton().Content,"Open Folder")&&
            !((Button)Field(filesPage,"recycleAction")!).IsEnabled&&!((Button)Field(filesPage,"permanentAction")!).IsEnabled,
            "One protected folder offers Open Folder and both deletion actions stay disabled");
        files.SelectedItems.Add(protectedFile);
        Check(ExplorerButton().Visibility==Visibility.Collapsed,"The Explorer command is hidden for multiple selections");
        files.SelectedItems.Remove(protectedFolder);
        Check(ExplorerButton().Visibility==Visibility.Visible&&Equals(ExplorerButton().Content,"Open File"),
            "One file offers Open File");
        filesPage.SetLanguage(true);
        Check(Equals(ExplorerButton().Content,"افتح الملف"),"The selected file command switches to Arabic immediately");
        files.SelectedItem=protectedFolder;
        Check(Equals(ExplorerButton().Content,"افتح المجلد"),"The selected folder command uses its Arabic label");
        string temporary=Directory.CreateTempSubdirectory("polar154-browser-").FullName;
        string child=Path.Combine(temporary,"fixture.bin");
        try
        {
            File.WriteAllBytes(child,[1]);
            var materialized=new BrowserEntry("fixture folder",temporary,true,null);
            Wait((Task)Invoke(filesPage,"OpenEntryAsync",materialized)!);
            Check(((TextBox)filesPage.FindName("Address")).Text==temporary&&
                files.Items.OfType<BrowserEntry>().Any(row=>row.FullPath==child),
                "Opening a folder row inside the user temp tree navigates inside Polar");
        }
        finally
        {
            File.Delete(child);
            Directory.Delete(temporary);
        }

        string notes="## ما الجديد في v1.0.154\n- إصلاح حفظ الفحص\n\n## What is new in v1.0.154\n- Restore recent scan\n## Downloads\n- Portable";
        var release=new WpfRelease("1.0.155","Arbitrary external title",notes,null,"",[]);
        var update=new UpdateCenterWindow(false,new UpdateResult(UpdateState.Available,release));
        string Notes()
        {
            var document=((FlowDocumentScrollViewer)update.FindName("NotesViewer")).Document;
            return new TextRange(document.ContentStart,document.ContentEnd).Text;
        }
        Check(Notes().Contains("Restore recent scan")&&!Notes().Contains("إصلاح"),"English update window shows only English release notes");
        update.SetLanguage(true);
        Check(Notes().Contains("إصلاح حفظ الفحص")&&!Notes().Contains("Restore recent scan")&&
            ((TextBlock)update.FindName("WhatsNewHeading")).Text=="ما الجديد"&&update.FlowDirection==FlowDirection.RightToLeft,
            "Arabic update window switches to Arabic notes, heading and reading direction");
        update.ShowResult(new UpdateResult(UpdateState.Available,release with{Notes="## What's New\n- English only"}));
        Check(Notes().Contains("غير متاحة بالعربية")&&!Notes().Contains("English only"),
            "Unavailable translations use a localized message");
        var picker=(ComboBox)main.FindName("ThemePicker");
        var themeGrid=(Grid)update.FindName("UpdateThemeBackground");
        foreach(string theme in ThemeCatalog.All.Keys)
        {
            picker.SelectedItem=theme;
            Check(themeGrid.Children.OfType<Rectangle>().Select(rectangle=>rectangle.Fill).SequenceEqual(
                new[]{"WindowThemeBase","WindowThemeCenter","WindowThemeTop","WindowThemeBottom"}.Select(key=>app.Resources[key])),
                theme+": update window uses the live theme background and gradient brushes");
        }
        string? openedSupportUrl = null;
        var support = new SupportWindow(true, url => openedSupportUrl = url);
        var supportBackground = (Grid)support.FindName("SupportThemeBackground");
        Check(support.ResizeMode == ResizeMode.CanResize && support.WindowStartupLocation == WindowStartupLocation.CenterOwner &&
            support.FlowDirection == FlowDirection.RightToLeft &&
            supportBackground.Children.OfType<Rectangle>().Select(rectangle => rectangle.Fill).SequenceEqual(
                new[] { "WindowThemeBase", "WindowThemeCenter", "WindowThemeTop", "WindowThemeBottom" }.Select(key => app.Resources[key])),
            "Support window is resizable, centered on the owner and uses the live theme background");
        var supportButton = (Button)support.FindName("SupportButton");
        var closeButton = (Button)support.FindName("CloseButton");
        Check(Equals(((TextBlock)support.FindName("MessageLine1")).Text, "البرنامج مجاني بالكامل.") &&
            Equals(((TextBlock)support.FindName("MessageLine2")).Text, "إذا حبيت تدعم المطوّر، اضغط على الزر واكتب الاسم التالي.") &&
            Equals(supportButton.Content, "افتح صفحة الدعم") && Equals(closeButton.Content, "ربما لاحقًا") &&
            support.FindName("SupportHeart") is System.Windows.Shapes.Path { Fill: not null },
            "Arabic support window shows the short sentences, heart, open-page button and later button");
        Check(Equals(((TextBlock)support.FindName("NameAyhm")).Text, "Ayhm") &&
            ((TextBlock)support.FindName("NameAyhm")).FlowDirection == FlowDirection.LeftToRight &&
            Equals(((TextBlock)support.FindName("NameMoon")).Text, "moon_ayhm") &&
            ((TextBlock)support.FindName("NameMoon")).FlowDirection == FlowDirection.LeftToRight &&
            Equals(((TextBlock)support.FindName("NameAiham")).Text, "أيهم") &&
            new[] { "CopyAyhm", "CopyMoon", "CopyAiham" }.Select(name => ((Button)support.FindName(name)).Tag as string).SequenceEqual(SupportWindow.SupporterNames),
            "Each supporter name is a separate chip with its own copy button and Latin names stay left-to-right");
        var copyAyhm = (Button)support.FindName("CopyAyhm");
        var copyAyhmGlyph = (TextBlock)copyAyhm.Content;
        bool clipboardAvailable = true;
        try { Clipboard.SetText("probe"); }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or System.Runtime.InteropServices.ExternalException) { clipboardAvailable = false; }
        copyAyhm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (clipboardAvailable)
            Check(copyAyhmGlyph.Text == "\uE73E" && Clipboard.GetText() == "Ayhm",
                "Copy button copies the exact name and changes its icon to a check mark");
        supportButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(SupportWindow.SupportUrl == "https://polarwolves.com/supportus/p1682342912" && openedSupportUrl == SupportWindow.SupportUrl,
            "The support button opens the current support website");
        var supportEn = new SupportWindow(false, _ => { });
        Check(supportEn.FlowDirection == FlowDirection.LeftToRight &&
            Equals(((TextBlock)supportEn.FindName("MessageLine1")).Text, "Polar Uninstaller is completely free.") &&
            Equals(((TextBlock)supportEn.FindName("MessageLine2")).Text, "If you'd like to support the developer, press the button and type the name below.") &&
            Equals(((Button)supportEn.FindName("SupportButton")).Content, "Open Support Page") &&
            Equals(((Button)supportEn.FindName("CloseButton")).Content, "Maybe Later"),
            "English support window shows the short sentences and English buttons");
        var supportContent = (FrameworkElement)support.Content;
        supportContent.Measure(new Size(support.Width, double.PositiveInfinity));
        var supportEnContent = (FrameworkElement)supportEn.Content;
        supportEnContent.Measure(new Size(supportEn.Width, double.PositiveInfinity));
        Check(supportContent.DesiredSize.Height <= support.Height - 32 &&
            supportEnContent.DesiredSize.Height <= supportEn.Height - 32,
            "Support window height fits its content in both languages without extra empty space");
        Check(AppInfo.Version=="1.0.158"&&ReleaseNotesService.LoadCurrent(false)?.Entries.Count==14&&
            ReleaseNotesService.LoadCurrent(true)?.Entries.Count==14,"What's New includes the fourteen v1.0.158 changes in both languages");
        return Finish("Version154");

        static bool IsDeletionBlocked(string path)
        {
            try{BrowserOperationsService.ValidateDeletion(path);return false;}
            catch(DeletionProtectionException){return true;}
        }
    }
}
