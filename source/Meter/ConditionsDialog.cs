using System.Windows;
using System.Windows.Controls;
using Meseta.Measurement;
namespace MesetaOverlayProbe;
internal sealed class ConditionsDialog:Window
{
    public SessionConditions? Result {get;private set;}
    readonly ComboBox field=new(){IsEditable=true},rank=new(){IsEditable=true};
    readonly TextBox meseta=new(),rare=new(),notes=new(),tags=new();
    internal Button? MoreTags {get;private set;}
    internal FrameworkElement? ExpandedTags {get;private set;}
    readonly Preferences config;
    internal ConditionsDialog(Window owner,Preferences config,SessionConditions initial,SessionConditions? previous,bool start){
        ProductUi.Theme(this);this.config=config;Owner=owner;Title="計測条件";Width=520;SizeToContent=SizeToContent.Height;WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var panel=new StackPanel{Margin=new Thickness(24)};Content=new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        var head=new DockPanel();panel.Children.Add(head);
        var recall=new Button{Content="↶　前回条件を呼出",IsEnabled=previous!=null,ToolTip="前回の計測条件を入力します。"};
        recall.SetResourceReference(FrameworkElement.StyleProperty,"InlineRestoreButton");
        DockPanel.SetDock(recall,Dock.Right);head.Children.Add(recall);head.Children.Add(new TextBlock{Text="計測条件",Foreground=new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(229,237,245)),FontSize=18,FontWeight=FontWeights.SemiBold});panel.Children.Add(new TextBlock{Foreground=new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(130,148,168)),Text="新しく入力した条件は、次回から選択できます。",Margin=new Thickness(0,6,0,14)});
        field.ItemsSource=config.Fields.Keys.ToArray();
        field.Tag=rank.Tag="選択または入力";
        void Ranks(){string f=field.SelectedItem as string??field.Text;rank.ItemsSource=config.Fields.GetValueOrDefault(f)??[];}
        field.SelectionChanged+=(_,_)=>Ranks();field.LostKeyboardFocus+=(_,_)=>Ranks();
        var two=new System.Windows.Controls.Primitives.UniformGrid{Columns=2};panel.Children.Add(two);
        void Field(Panel host,string label,Control input,bool percent=false){var col=new StackPanel{Margin=new Thickness(3)};host.Children.Add(col);var caption=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,5,0,4)};col.Children.Add(caption);if(percent)caption.Children.Add(ProductUi.Icon(label=="獲得N-メセタ"?"meseta_boost":"rare_boost",18));caption.Children.Add(new TextBlock{Text=label,Margin=new Thickness(4,0,0,0),Foreground=ProductUi.LabelBrush});
            var row=new DockPanel();col.Children.Add(row);if(percent){row.Children.Add(new TextBlock{Text="+ "});var suffix=new TextBlock{Text=" %"};DockPanel.SetDock(suffix,Dock.Right);row.Children.Add(suffix);}row.Children.Add(input);}
        Field(two,"エリア",field);Field(two,"ランク",rank);Field(two,"獲得N-メセタ",meseta,true);Field(two,"レアドロップ倍率",rare,true);
        notes.AcceptsReturn=true;notes.TextWrapping=TextWrapping.Wrap;notes.Height=64;Field(panel,"備考",notes);
        var chips=new StackPanel{Orientation=Orientation.Horizontal,Height=30};var tagValues=new List<string>();panel.Children.Add(new TextBlock{Text="タグ"});
        var overflow=new System.Windows.Controls.Primitives.Popup{StaysOpen=false,Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom};
        FrameworkElement Chip(string tag){
            var chip=new DockPanel{MaxWidth=79,Margin=new Thickness(2),ToolTip=tag};
            var remove=new Button{Content="×",Width=20,Padding=new Thickness(0),ToolTip="タグを削除"};
            DockPanel.SetDock(remove,Dock.Right);chip.Children.Add(remove);
            chip.Children.Add(new TextBlock{Text=tag,TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center});
            remove.Click+=(_,_)=>{overflow.IsOpen=false;tagValues.Remove(tag);Paint();};return chip;
        }
        void Paint(){
            MoreTags=null;ExpandedTags=null;chips.Children.Clear();foreach(var tag in tagValues.Take(3))chips.Children.Add(Chip(tag));
            if(tagValues.Count<=3)return;
            var more=MoreTags=new Button{Content="+"+(tagValues.Count-3)};chips.Children.Add(more);more.Click+=(_,_)=>{
                var all=new WrapPanel{Width=320,Background=new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(37,43,51))};
                foreach(var tag in tagValues)all.Children.Add(Chip(tag));
                overflow.Child=ExpandedTags=new ScrollViewer{Content=all,MaxHeight=180,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};overflow.PlacementTarget=more;overflow.IsOpen=true;
            };
        }
        void Append(){foreach(var tag in tags.Text.Split(new[]{' ',',','、','　'},StringSplitOptions.RemoveEmptyEntries))if(!tagValues.Contains(tag))tagValues.Add(tag);tags.Clear();Paint();}
        var entry=new DockPanel();entry.Margin=new Thickness(0,4,0,12);panel.Children.Add(entry);entry.Children.Add(chips);tags.MinWidth=78;var add=new Button{Content="＋"};DockPanel.SetDock(add,Dock.Right);entry.Children.Add(add);entry.Children.Add(tags);add.Click+=(_,_)=>Append();
        tags.KeyDown+=(_,e)=>{if(e.Key==System.Windows.Input.Key.Enter){Append();e.Handled=true;}};
        SessionConditions displayed=initial;
        void Fill(SessionConditions c){displayed=c;field.Text=c.Field;Ranks();rank.Text=c.Rank?.ToString()??"";meseta.Text=c.Meseta?.ToString()??"";rare.Text=c.Rare?.ToString()??"";notes.Text=c.Notes;tagValues.Clear();tags.Text=c.Tags;Append();}
        Fill(initial);var actions=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,12,0,0)};panel.Children.Add(actions);
        Button Button(string text,Action f){var b=new Button{Content=text,Padding=new Thickness(7,4,7,4),Margin=new Thickness(2)};actions.Children.Add(b);b.Click+=(_,_)=>f();return b;}
        recall.Click+=(_,_)=>{if(previous!=null)Fill(previous);};
        Button("キャンセル",()=>DialogResult=false).IsCancel=true;
        Button(start?"計測開始":"OK",()=>{try{
            decimal? Boost(string t,decimal? original)=>t==original?.ToString()?original:string.IsNullOrWhiteSpace(t)?null:decimal.TryParse(t,out var n)&&n>=0&&decimal.Truncate(n)==n?n:throw new FormatException("倍率には0以上の整数を入力してください。");
            string f=field.Text.Trim();int? r=null;
            if(!string.IsNullOrWhiteSpace(rank.Text)){if(!int.TryParse(rank.Text,out int n)||n<1||f.Length==0)throw new FormatException("ランクはフィールドを選んで正の整数を入力してください。");r=n;}
            Append();Result=new(f,r,Boost(meseta.Text,displayed.Meseta),Boost(rare.Text,displayed.Rare),notes.Text,string.Join(" ",tagValues));
            if(f.Length>0){var choices=config.Fields.GetValueOrDefault(f)??[];config.Fields[f]=r.HasValue?choices.Append(r.Value).Distinct().Order().ToArray():choices;}
            DialogResult=true;
        }catch(FormatException e){Dialogs.Show(this,e.Message);}}).IsDefault=true;
    }
}
