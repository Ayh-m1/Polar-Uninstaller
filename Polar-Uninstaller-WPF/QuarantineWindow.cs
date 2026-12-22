using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PolarUninstallerWpf.Services;

namespace PolarUninstallerWpf;

/// <summary>
/// Lists items safely moved to Polar Quarantine. Restore is offered only for
/// entries that carry a verified stored copy and original path; Registry
/// entries are backup-only and never appear as file-restorable.
/// </summary>
public sealed class QuarantineWindow : Window
{
    private readonly bool arabic;
    private readonly QuarantineService service;
    private readonly StackPanel panel = new();
    private readonly TextBlock status;
    private readonly TextBlock heading;
    private readonly TextBlock summary;
    private readonly Button openFolderButton;
    private readonly Button emptyButton;
    public bool RestoredAny { get; private set; }

    public QuarantineWindow(bool arabic, QuarantineService? service = null)
    {
        this.arabic = arabic;
        this.service = service ?? new QuarantineService();
        string L(string en, string ar) => BidiText.Localize(arabic, en, ar);
        Title = L("Polar Quarantine", "حجر Polar");
        Width = 820; Height = 620; MinWidth = 540; MinHeight = 400;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FlowDirection = arabic ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        SetResourceReference(BackgroundProperty, "ChromeBackground");
        SetResourceReference(ForegroundProperty, "ChromeText");
        SetResourceReference(FontFamilyProperty, "InterfaceFont");

        var root = new DockPanel { Margin = new Thickness(20) };
        Content = root;
        heading = new TextBlock { Text = Title, FontSize = 22, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6), TextWrapping = TextWrapping.Wrap };
        DockPanel.SetDock(heading, Dock.Top); root.Children.Add(heading);
        summary = new TextBlock { Text = "", FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) };
        DockPanel.SetDock(summary, Dock.Top); root.Children.Add(summary);
        var hint = new TextBlock
        {
            Text = L("Quarantined items were moved, not permanently deleted. Restore puts an item back in its original path only when that path is free. Registry entries remain Registry backups and are not restored from here.",
                "نُقلت العناصر المحجورة ولم تُحذف نهائيًا. تُعيد الاستعادة العنصر إلى مساره الأصلي فقط إذا كان المسار متاحًا. إدخالات الريجستري تبقى نسخًا احتياطية ولا تُستعاد من هنا."),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10)
        };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "HomeDimBrush");
        DockPanel.SetDock(hint, Dock.Top); root.Children.Add(hint);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        DockPanel.SetDock(actions, Dock.Bottom); root.Children.Add(actions);
        var refresh = new Button { Content = L("Refresh", "تحديث"), Style = (Style)Application.Current.Resources["ChromeButton"], Margin = new Thickness(0, 0, 8, 0) };
        refresh.Click += (_, _) => Load();
        actions.Children.Add(refresh);
        openFolderButton = new Button { Content = L("Open folder", "فتح المجلد"), Style = (Style)Application.Current.Resources["ChromeButton"], Margin = new Thickness(0, 0, 8, 0) };
        openFolderButton.Click += (_, _) => OpenQuarantineFolder();
        actions.Children.Add(openFolderButton);
        emptyButton = new Button { Content = L("Empty quarantine", "إفراغ الحجر"), Style = (Style)Application.Current.Resources["ChromeButton"], Margin = new Thickness(0, 0, 8, 0) };
        emptyButton.Click += async (_, _) => await EmptyQuarantineAsync();
        actions.Children.Add(emptyButton);
        var close = new Button { Content = L("Close", "إغلاق"), Style = (Style)Application.Current.Resources["ChromeButton"], Margin = new Thickness(0, 0, 8, 0) };
        close.Click += (_, _) => Close();
        actions.Children.Add(close);
        status = new TextBlock { Text = "", TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        status.SetResourceReference(TextBlock.ForegroundProperty, "HomeDimBrush");
        actions.Children.Add(status);

        root.Children.Add(new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        Load();
        SourceInitialized += (_, _) =>
        {
            try
            {
                NativeTitleBarService.Apply(this,
                    ((SolidColorBrush)Application.Current.Resources["ChromeBackground"]).Color,
                    ((SolidColorBrush)Application.Current.Resources["ChromeText"]).Color);
            }
            catch (Exception ex) when (ex is InvalidOperationException or InvalidCastException) { }
        };
    }

    private string SummaryText(int count, long bytes) => arabic
        ? $"العناصر المحجورة: {DisplayFormat.Isolate(DisplayFormat.Number(count))}  ·  الحجم الإجمالي: {DisplayFormat.Size(bytes, true)}"
        : $"Items: {DisplayFormat.Number(count)}  ·  Total size: {DisplayFormat.Size(bytes, false)}";

    private void Load()
    {
        panel.Children.Clear();
        IReadOnlyList<QuarantineEntry> entries;
        try { entries = service.List(); }
        catch (Exception ex) when (RemovalEngine.IsItemError(ex) || ex is System.Text.Json.JsonException)
        {
            summary.Text = arabic ? "العناصر: غير متاحة" : "Items: unavailable";
            emptyButton.IsEnabled = false;
            status.Text = arabic ? "تعذر قراءة فهرس الحجر: " + ex.Message : "Quarantine index could not be read: " + ex.Message;
            return;
        }
        summary.Text = SummaryText(entries.Count, entries.Sum(entry => Math.Max(0, entry.Bytes)));
        emptyButton.IsEnabled = entries.Count > 0;
        if (entries.Count == 0)
        {
            panel.Children.Add(new TextBlock
            {
                Text = arabic ? "لا توجد عناصر محجورة." : "No quarantined items.",
                TextWrapping = TextWrapping.Wrap
            });
            status.Text = "";
            return;
        }
        foreach (var entry in entries.OrderByDescending(item => item.QuarantinedAt))
            panel.Children.Add(BuildRow(entry));
        status.Text = "";
    }

    private void OpenQuarantineFolder()
    {
        try
        {
            Directory.CreateDirectory(service.Root);
            var start = new ProcessStartInfo("explorer.exe") { UseShellExecute = true };
            start.ArgumentList.Add(service.Root);
            Process.Start(start)?.Dispose();
        }
        catch (Exception ex) when (RemovalEngine.IsItemError(ex) || ex is Win32Exception)
        {
            status.Text = (arabic ? "تعذر فتح مجلد الحجر: " : "Could not open the quarantine folder: ") + RemovalEngine.Reason(ex);
        }
    }

    private async Task EmptyQuarantineAsync()
    {
        IReadOnlyList<QuarantineEntry> entries;
        try { entries = service.List(); }
        catch (Exception ex) when (RemovalEngine.IsItemError(ex) || ex is System.Text.Json.JsonException)
        {
            status.Text = (arabic ? "تعذر قراءة فهرس الحجر: " : "Quarantine index could not be read: ") + ex.Message;
            return;
        }
        if (entries.Count == 0)
        {
            status.Text = arabic ? "الحجر فارغ بالفعل." : "Quarantine is already empty.";
            return;
        }
        var confirm = MessageBox.Show(this,
            arabic
                ? "هل تريد حذف جميع العناصر المحجورة نهائيًا؟ لا يمكن التراجع عن هذا الإجراء."
                : "Permanently delete all quarantined items? This cannot be undone.",
            arabic ? "إفراغ الحجر" : "Empty Quarantine",
            MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel,
            arabic ? MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign : 0);
        if (confirm != MessageBoxResult.OK) return;

        string message;
        emptyButton.IsEnabled = false;
        openFolderButton.IsEnabled = false;
        try
        {
            var result = await service.EmptyAsync();
            message = result.Success
                ? (arabic
                    ? "تم إفراغ الحجر · حُذف نهائيًا: " + DisplayFormat.Size(result.Bytes, true)
                    : "Quarantine emptied · Permanently deleted: " + DisplayFormat.Size(result.Bytes, false))
                : (arabic ? "تعذر إفراغ الحجر: " + result.Message : "Could not empty quarantine: " + result.Message);
        }
        catch (Exception ex) when (RemovalEngine.IsItemError(ex) || ex is Win32Exception)
        {
            message = (arabic ? "تعذر إفراغ الحجر: " : "Could not empty quarantine: ") + RemovalEngine.Reason(ex);
        }
        finally
        {
            openFolderButton.IsEnabled = true;
        }
        Load();
        status.Text = message;
    }

    private Border BuildRow(QuarantineEntry entry)
    {
        bool stored = entry.IsDirectory ? Directory.Exists(entry.StoredPath) : File.Exists(entry.StoredPath);
        bool restorable = entry.Restorable && stored;
        string state = !entry.Restorable
            ? (arabic ? "نسخة احتياطية فقط — غير قابلة للاستعادة من الحجر" : "Backup only — not restorable from quarantine")
            : stored
                ? (arabic ? "قابل للاستعادة" : "Restorable")
                : (arabic ? "النسخة المحجورة مفقودة — غير قابل للاستعادة" : "Quarantined copy is missing — not restorable");
        string when = entry.QuarantinedAt.ToString("yyyy-MM-dd HH:mm");
        string header = $"{entry.Category} · {entry.ProgramName} · {DisplayFormat.Size(entry.Bytes, arabic)} · {when}";
        string text = $"{header}\n{entry.OriginalPath}\n{state}\n{entry.Reason}";
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 690 });
        if (restorable)
        {
            var restore = new Button
            {
                Content = arabic ? "استعادة" : "Restore",
                Style = (Style)Application.Current.Resources["ChromeButton"],
                Margin = new Thickness(0, 8, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Left
            };
            restore.Click += async (_, _) =>
            {
                restore.IsEnabled = false;
                var result = await service.RestoreAsync(entry.Id);
                status.Text = result.Success
                    ? (arabic ? "استُعيد: " + entry.OriginalPath : "Restored: " + entry.OriginalPath)
                    : (arabic ? "تعذرت الاستعادة: " + result.Message : "Restore failed: " + result.Message);
                if (result.Success) RestoredAny = true;
                Load();
            };
            stack.Children.Add(restore);
        }
        var border = new Border { Child = stack, CornerRadius = new CornerRadius(10), Padding = new Thickness(12), Margin = new Thickness(0, 3, 0, 3) };
        border.SetResourceReference(Border.BackgroundProperty, "DialogSurfaceBrush");
        return border;
    }
}
