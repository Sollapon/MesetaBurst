using System.Windows;
using System.Windows.Controls;
using Meseta.Measurement;
namespace MesetaOverlayProbe;

internal sealed class IncomeWindowEditor:Window
{
    readonly Dictionary<IncomeGroup,bool> changed=new();

    readonly Dictionary<IncomeGroup,CheckBox> switches=new();
    readonly TextBlock summary=new(),excluded=new();

    Checkpoint original;
    readonly Dictionary<IncomeGroup,TextBlock> amounts=new();
    internal void Observe(Checkpoint? current){
        if(current==null||current.Id!=original.Id||current.Version<=original.Version)return;
        original=current;
        Refresh();
    }
    Checkpoint Draft(Checkpoint raw){
        var flags=new Dictionary<IncomeGroup,bool>(raw.IncomeSwitches??new());
        foreach(var item in changed)flags[item.Key]=item.Value;
        return raw with {IncomeSwitches=flags};
    }
    public IncomeWindowEditor(Checkpoint record,Controller ctl){
        ProductUi.Theme(this);original=record;Title="収入補正";Width=520;SizeToContent=SizeToContent.Height;WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var panel=new StackPanel{Margin=new Thickness(24)};Content=new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        void Text(string label)=>panel.Children.Add(new TextBlock{Text=label,Foreground=new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(130,148,168)),Margin=new Thickness(2,4,2,4)});
        panel.Children.Add(new TextBlock{Text="収入補正",Foreground=BrushText(),FontSize=18,FontWeight=FontWeights.SemiBold});Text("集計に含める収入を選択します");var head=new DockPanel{Margin=new Thickness(0,12,0,5)};panel.Children.Add(head);var reset=new Button{Content="↶　既定値に戻す"};
        reset.SetResourceReference(FrameworkElement.StyleProperty,"InlineRestoreButton");
        DockPanel.SetDock(reset,Dock.Right);head.Children.Add(reset);head.Children.Add(new TextBlock{Text="補正対象"});
        var lines=IncomeCorrections.Lines(record).Where(x=>x.Raw.Owner>=-1).ToArray();
        foreach(var (key,label) in new[]{(IncomeGroup.Trial,"トライアル報酬"),(IncomeGroup.AutoSale,"自動売却"),(IncomeGroup.Reward,"リワード報酬"),(IncomeGroup.Task,"未分類収入"),(IncomeGroup.ItemSale,"アイテム売却")}){
            var group=lines.Where(x=>key switch{IncomeGroup.Trial=>x.Raw.Route==Route.Pickup,IncomeGroup.Reward=>x.Raw.Route==Route.Reward,IncomeGroup.Task=>x.Raw.Route==Route.Unclassified,IncomeGroup.ItemSale=>x.Raw.Route is Route.PortSale or Route.NpcSale,_=>false}).ToArray();
            long? amount=key==IncomeGroup.AutoSale?IncomeCorrections.SmallResidual(record):group.Sum(x=>x.Raw.Amount);
            var row=new DockPanel{Height=42,Margin=new Thickness(8,0,8,0)};panel.Children.Add(new Border{Background=new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(43,51,60)),Margin=new Thickness(0,1,0,1),Child=row});
            bool defaultOn=key is IncomeGroup.Trial or IncomeGroup.AutoSale;
            bool? included=key==IncomeGroup.AutoSale?IncomeCorrections.SmallIncluded(record):group.Length==0?record.IncomeSwitches?.GetValueOrDefault(key,defaultOn)??defaultOn:group.All(x=>x.Edit.State!=Inclusion.Excluded)?true:group.All(x=>x.Edit.State==Inclusion.Excluded)?false:null;
            var toggle=new CheckBox{IsChecked=included,IsEnabled=amount.HasValue,ToolTip=key switch{
                IncomeGroup.Trial=>"トライアル報酬など、まとまった額の直接取得による収入です。",
                IncomeGroup.AutoSale=>"アイテムの自動売却などによる収入です。",
                IncomeGroup.Reward=>"タスク報酬やクエスト報酬など、RewardLogに記録された収入です。",
                IncomeGroup.Task=>"リアクターの自動売却など、ログに取得元が記録されない収入です。",
                _=>"NPCへのアイテム売却やアイテム換金による収入です。"
            }};switches[key]=toggle;
            ToolTipService.SetShowOnDisabled(toggle,true);DockPanel.SetDock(toggle,Dock.Right);row.Children.Add(toggle);
            var value=new TextBlock{Text=amount?.ToString("N0")??"—",FontWeight=FontWeights.Medium,Foreground=BrushText(),MinWidth=110,VerticalAlignment=VerticalAlignment.Center,TextAlignment=TextAlignment.Right,Margin=new Thickness(0,0,20,0)};
            amounts[key]=value;
            var amountBox=new Viewbox{Child=value,Width=138,StretchDirection=StretchDirection.DownOnly,HorizontalAlignment=HorizontalAlignment.Right};
            DockPanel.SetDock(amountBox,Dock.Right);row.Children.Add(amountBox);
            row.Children.Add(new TextBlock{Text=label,ToolTip=toggle.ToolTip,Foreground=ProductUi.LabelBrush,VerticalAlignment=VerticalAlignment.Center});
            value.Opacity=included==false?.55:1;toggle.Checked+=(_,_)=>value.Opacity=1;toggle.Unchecked+=(_,_)=>value.Opacity=.55;
            toggle.Click+=(_,_)=>{changed[key]=toggle.IsChecked==true;Refresh();};
        }
        Button Add(Panel target,string title,Action action){var b=new Button{Content=title,Margin=new Thickness(3)};target.Children.Add(b);b.Click+=(_,_)=>action();return b;}
        var totals=new System.Windows.Controls.Primitives.UniformGrid{Columns=2,Margin=new Thickness(0,16,0,12)};panel.Children.Add(totals);void AmountCard(string title,TextBlock amount){
            var column=new StackPanel();column.Children.Add(new TextBlock{Text=title,FontSize=12,Foreground=ProductUi.LabelBrush});
            amount.FontSize=18;amount.Foreground=amount==excluded?ProductUi.LabelBrush:BrushText();amount.FontWeight=FontWeights.SemiBold;amount.Margin=new Thickness(12,3,0,0);column.Children.Add(new Viewbox{Child=amount,HorizontalAlignment=HorizontalAlignment.Left,StretchDirection=StretchDirection.DownOnly});
            totals.Children.Add(new Border{Child=column,Background=new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(43,51,60)),Margin=new Thickness(2),Padding=new Thickness(12)});
        }
        AmountCard("算入額",summary);AmountCard("除外収入",excluded);var footer=new DockPanel();panel.Children.Add(footer);var buttons=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right};
        reset.Click+=(_,_)=>{foreach(var (key,box) in switches.Where(x=>x.Value.IsEnabled)){box.IsChecked=key is IncomeGroup.AutoSale or IncomeGroup.Trial;changed[key]=box.IsChecked.Value;}Refresh();};
        footer.Children.Add(buttons);Add(buttons,"キャンセル",()=>DialogResult=false).IsCancel=true;
        Add(buttons,"OK",()=>{ctl.EditIncome(record.Id,Draft);DialogResult=true;}).IsDefault=true;
        Refresh();
    }
    static System.Windows.Media.Brush BrushText()=>new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(229,237,245));
    void Refresh(){
        var s=Draft(original);var rows=IncomeCorrections.Lines(s).Where(x=>x.Raw.Owner>=-1).ToArray();
        long small=IncomeCorrections.SmallResidual(s)??0;
        var subject=rows.Where(x=>x.Raw.Route is Route.Pickup or Route.Reward or Route.Unclassified or Route.NpcSale or Route.PortSale).ToArray();
        foreach(var (group,value) in amounts){
            long? amount=group==IncomeGroup.AutoSale?IncomeCorrections.SmallResidual(s):subject.Where(x=>group switch{
                IncomeGroup.Trial=>x.Raw.Route==Route.Pickup, IncomeGroup.Reward=>x.Raw.Route==Route.Reward,
                IncomeGroup.Task=>x.Raw.Route==Route.Unclassified, IncomeGroup.ItemSale=>x.Raw.Route is Route.NpcSale or Route.PortSale,_=>false
            }).Sum(x=>x.Raw.Amount);
            value.Text=amount?.ToString("N0")??"—";
        }
        summary.Text=$"{subject.Sum(x=>x.Included)+(IncomeCorrections.SmallIncluded(s)?small:0):N0}";
        excluded.Text=$"{subject.Where(x=>x.Edit.State==Inclusion.Excluded).Sum(x=>x.Raw.Amount)+(IncomeCorrections.SmallIncluded(s)?0:small):N0}";
        foreach(var value in new[]{summary,excluded})value.Opacity=value.Text=="0"?.55:1;
    }
}
