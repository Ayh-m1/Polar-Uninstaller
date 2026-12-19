using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PolarUninstallerWpf.Services;
namespace PolarUninstallerWpf;
public sealed record LeftoverChoice(string Kind,string Path,string Size,string Reason,Func<Task<IReadOnlyList<string>>> Remove,bool SelectedByDefault=false)
{
    /// <summary>Protected items are listed for transparency but can never be
    /// selected. Legacy callers keep the selectable default.</summary>
    public bool Selectable { get; init; } = true;
    /// <summary>Classification shown above the path, e.g. Confirmed / Needs review / Protected.</summary>
    public string? State { get; init; }
}
public sealed class LeftoverReviewWindow:Window
{
    private readonly List<(CheckBox Check,LeftoverChoice Choice)> choices=new();
    public IReadOnlyList<LeftoverChoice> Selected=>choices.Where(c=>c.Choice.Selectable&&c.Check.IsChecked==true).Select(c=>c.Choice).ToArray();
    public LeftoverReviewWindow(bool arabic,IReadOnlyList<LeftoverChoice> items,bool shortcutsOnly=false,bool deepCleanup=false,string? summary=null)
    {
        string L(string en,string ar)=> BidiText.Localize(arabic,en,ar);
        Title=shortcutsOnly ? L("Review broken shortcuts","مراجعة الاختصارات المعطلة")
            : deepCleanup ? L("Review uninstall leftovers","مراجعة بقايا إلغاء التثبيت")
            : L("Review application leftovers","مراجعة بقايا البرنامج");
        Width=760;Height=deepCleanup ? 600 : 520;MinWidth=500;MinHeight=340;WindowStartupLocation=WindowStartupLocation.CenterOwner;
        FlowDirection=arabic?FlowDirection.RightToLeft:FlowDirection.LeftToRight;
        SetResourceReference(BackgroundProperty,"ChromeBackground");SetResourceReference(ForegroundProperty,"ChromeText");SetResourceReference(FontFamilyProperty,"InterfaceFont");
        var root=new DockPanel{Margin=new Thickness(20)};Content=root;
        var title=new TextBlock{Text=Title,FontSize=22,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,0,0,10),TextWrapping=TextWrapping.Wrap};DockPanel.SetDock(title,Dock.Top);root.Children.Add(title);
        if(!string.IsNullOrWhiteSpace(summary))
        {
            var info=new TextBlock{Text=summary,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,12),FontSize=12.5};
            info.SetResourceReference(TextBlock.ForegroundProperty,"HomeDimBrush");
            DockPanel.SetDock(info,Dock.Top);root.Children.Add(info);
        }
        var actions=new WrapPanel{Margin=new Thickness(0,12,0,0)};DockPanel.SetDock(actions,Dock.Bottom);root.Children.Add(actions);
        void Action(string text,Action click){var button=new Button{Content=text,Style=(Style)Application.Current.Resources["ChromeButton"],Margin=new Thickness(0,0,8,0)};button.Click+=(_,_)=>click();actions.Children.Add(button);}
        // Select All only affects selectable items; protected items stay unchecked.
        Action(L("Select All","تحديد الكل"),()=>{foreach(var item in choices)if(item.Choice.Selectable)item.Check.IsChecked=true;});
        Action(L("Deselect All","إلغاء التحديد"),()=>{foreach(var item in choices)item.Check.IsChecked=false;});
        string? approvedSelection=null;
        var remove=new Button{Content=L("Remove Selected","حذف المحدد"),Style=(Style)Application.Current.Resources["ChromeButton"],Margin=new Thickness(0,0,8,0)};
        remove.Click+=(_,_)=>
        {
            if(Selected.Count==0)return;
            string identity=string.Join("\n",Selected.Select(x=>x.Kind+":"+x.Path));
            if(identity==approvedSelection){DialogResult=true;return;}
            approvedSelection=identity;
            remove.Content=L($"Confirm removal ({Selected.Count})",$"تأكيد الحذف ({Selected.Count})");
            int personal=Selected.Count(x=>x.Kind is "Personal data" or "بيانات شخصية");
            title.Text=shortcutsOnly ? L("The selected shortcuts will be permanently deleted.","ستُحذف الاختصارات المحددة نهائيًا.")
                : deepCleanup ? (personal>0
                    ? L($"Confirm permanent removal of {Selected.Count} selected leftover(s), including {personal} personal data item(s)? Registry entries are backed up first; selected personal data will be permanently deleted.",
                        $"تأكيد الحذف النهائي للبقايا المحددة ({Selected.Count})، ومنها {personal} من البيانات الشخصية؟ تُنسخ إدخالات الريجستري احتياطيًا أولًا، وستُحذف البيانات الشخصية المحددة نهائيًا.")
                    : L($"Confirm permanent removal of {Selected.Count} selected leftover(s)? Registry entries are backed up first.",
                        $"تأكيد الحذف النهائي للبقايا المحددة ({Selected.Count})؟ تُنسخ إدخالات الريجستري احتياطيًا أولًا."))
                : L("Confirm selected cleanup; Registry entries will be backed up.","أكّد تنظيف المحدد؛ ستُنسخ إدخالات الريجستري احتياطيًا.");
            title.FontSize=16;
        };
        actions.Children.Add(remove);
        Action(L("Skip Cleanup","تخطي التنظيف"),()=>DialogResult=false);
        var panel=new StackPanel();root.Children.Add(new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        string? category=null;
        if(items.Count==0)panel.Children.Add(new TextBlock{Text=L("No verified leftovers were found.","لم يُعثر على بقايا متحقق منها."),TextWrapping=TextWrapping.Wrap});
        foreach(var item in items.OrderBy(i=>i.Kind))
        {
            if(category!=item.Kind){category=item.Kind;panel.Children.Add(new TextBlock{Text=category,FontWeight=FontWeights.SemiBold,FontSize=16,Margin=new Thickness(0,12,0,6)});}
            string state=item.State ?? (item.Selectable?"":L("Protected — kept, cannot be selected","محمي — يُحفظ ولا يمكن تحديده"));
            string text=state.Length>0
                ?$"{item.Kind} · {item.Size}\n{item.Path}\n{state}\n{item.Reason}"
                :$"{item.Kind} · {item.Size}\n{item.Path}\n{item.Reason}";
            var check=new CheckBox{Style=(Style)Application.Current.Resources["CleanerCheckBox"],IsEnabled=item.Selectable,IsChecked=item.Selectable&&item.SelectedByDefault,Content=new TextBlock{Text=text,TextWrapping=TextWrapping.Wrap,MaxWidth=620}};
            var border=new Border{Child=check,CornerRadius=new CornerRadius(10),Padding=new Thickness(12),Margin=new Thickness(0,3,0,3),Opacity=item.Selectable?1.0:0.78};border.SetResourceReference(Border.BackgroundProperty,"DialogSurfaceBrush");panel.Children.Add(border);choices.Add((check,item));
        }
        SourceInitialized+=(_,_)=>NativeTitleBarService.Apply(this,((SolidColorBrush)Application.Current.Resources["ChromeBackground"]).Color,((SolidColorBrush)Application.Current.Resources["ChromeText"]).Color);
    }
}
