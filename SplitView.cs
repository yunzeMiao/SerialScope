using System;
using System.Linq;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Data;

namespace SerialScope {
    internal sealed partial class ConsoleWindow {
        sealed class Tile {
            public SerialTab Session;
            public Border Root;
            public Button Switch;
            public TextBlock State;
            public ListBox Log;
            public ObservableCollection<LogRow> Rows=new ObservableCollection<LogRow>();
            public LogRow Tail;
            public CheckBox Follow;
            public History Source;
            public List<LogRow> Snapshot;
        }
        readonly List<Tile> tiles=new List<Tile>();
        string tileSignature="";
        int layout;
        SerialTab preferred;
        GridLength workspaceWidth;
        bool commandsHidden;
        void TileMenu(){
            var m=Popup(Get<Button>("Tiling"));int index=0;
            foreach(string label in new[]{"单会话","左右对照","上下对照","四窗对照"}){
                int n=index++;
                var item=ActionItem(label,()=>ChooseLayout(n),"","",n==0 || tabs.Count>1);
                item.IsChecked=layout==n;m.Items.Add(item);
            }
            if(tabs.Count==1)m.Items.Add(new MenuItem{Header="请先打开其他会话",IsEnabled=false});
            else{
                AddLine(m);
                var other=ActionItem("指定对照会话",null);
                foreach(var s in tabs.Where(x=>x!=tab)){
                    var t=s;var choice=new MenuItem{Header=new TextBlock{Text=t.Caption()},IsChecked=t==preferred};
                    choice.Click+=delegate{preferred=t;ChooseLayout(layout==0?1:layout);};other.Items.Add(choice);
                }
                m.Items.Add(other);
            }
            AddLine(m);
            m.Items.Add(ActionItem("会话工作区…",WorkspaceSets,"\uE8B7","Ctrl+Shift+O"));
            m.Items.Add(ActionItem(commandsHidden?"显示快速命令":"收起快速命令",()=>HideCommands(!commandsHidden),"","",!focusMode));
            MenuOpen(m);
        }
        void HideCommands(bool hide){
            if(commandsHidden==hide)return;
            var col=Get<ColumnDefinition>("CmdColumn");
            if(hide){
                workspaceWidth=focusMode?previousWidth:col.Width;col.MinWidth=0;col.Width=new GridLength(0);
                if(focusMode)previousWidth=new GridLength(0);
            }else if(focusMode)previousWidth=workspaceWidth;
            else {col.MinWidth=230;col.Width=workspaceWidth;}
            commandsHidden=hide;Get<GridSplitter>("CmdDivider").Visibility=Show(!hide && !focusMode);
        }
        void ChooseLayout(int n){
            layout=n;
            if(n==0){preferred=null;HideCommands(false);}
            else if(n==1 || n==3)HideCommands(true);
            RebuildTiles();
        }
        string LayoutKey(){
            return layout+"|"+tab.number+"|"+(preferred==null?0:preferred.number)+"|"+string.Join(",",tabs.Select(s=>s.number.ToString()));
        }
        void RefreshLayoutIfChanged(){if(LayoutKey()!=tileSignature)RebuildTiles(true);}
        void RebuildTiles(bool reuse=false){
            var stage=Get<Grid>("StageGrid");
            if(stage==null)return;
            var previous=tiles.ToArray();
            tiles.Clear();
            if(tabs.Count<=1 && layout!=0){layout=0;HideCommands(false);}
            if(preferred!=null && !tabs.Contains(preferred))preferred=null;
            if(preferred==tab)preferred=null;
            tileSignature=LayoutKey();
            var others=tabs.Where(s=>s!=tab).OrderByDescending(s=>s==preferred).ThenByDescending(s=>restoredOrder.Contains(s)).ThenByDescending(s=>s.Running).Take(layout==3?3:1).ToArray();
            bool twoCols=layout==1 || layout==3;
            bool twoRows=layout==2 || (layout==3 && others.Length>1);
            stage.ColumnDefinitions[1].Width=twoCols?new GridLength(1,GridUnitType.Star):new GridLength(0);
            stage.RowDefinitions[1].Height=twoRows?new GridLength(1,GridUnitType.Star):new GridLength(0);
            Get<Button>("Tiling").Background=layout==0?Brush("Transparent"):Tone("Chip");
            Get<TextBlock>("TileTitle").Text=layout==0?"分屏":layout==3?"四窗":layout==1?"左右":"上下";
            foreach(var old in previous)
                if(!reuse || layout==0 || !others.Contains(old.Session))stage.Children.Remove(old.Root);
            if(layout==0)return;
            for(int i=0;i<others.Length;i++){
                var s=others[i];
                int col=twoCols && i!=1?1:0,row=layout==2 || i>=1?1:0;
                // Keep a comparison pane's scroll and selection when switching unrelated tabs.
                var retained=reuse?previous.FirstOrDefault(x=>x.Session==s):null;
                if(retained!=null){
                    Grid.SetRow(retained.Root,row);Grid.SetColumn(retained.Root,col);
                    Grid.SetColumnSpan(retained.Root,i==1 && layout==3 && others.Length==2?2:1);
                    retained.Root.BorderThickness=new Thickness(col*2,row*2,0,0);
                    tiles.Add(retained);continue;
                }
                var t=new Tile{Session=s};
                var panel=new DockPanel{Background=Tone("Paper")};
                t.Root=new Border{Child=panel,BorderThickness=new Thickness(col*2,row*2,0,0),BorderBrush=Tone("Edge")};
                Grid.SetColumn(t.Root,col);Grid.SetRow(t.Root,row);
                if(i==1 && layout==3 && others.Length==2)Grid.SetColumnSpan(t.Root,2);
                var header=new DockPanel{Height=34,Background=Tone("Bar")};
                var button=new Button{Content="切换",Padding=new Thickness(9,1,9,1),Margin=new Thickness(4,2,7,2),FontSize=12,Foreground=Tone("Accent"),ToolTip="把此会话切到主窗，底部命令只发往主窗"};
                button.Click+=delegate{preferred=tab;SelectTab(s);};
                DockPanel.SetDock(button,Dock.Right);header.Children.Add(button);t.Switch=button;
                t.Follow=new CheckBox{Content="跟随",FontSize=12,IsChecked=true,Margin=new Thickness(9,0,3,0)};
                DockPanel.SetDock(t.Follow,Dock.Right);header.Children.Add(t.Follow);
                t.State=new TextBlock{TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(11,0,0,0),FontSize=12,Cursor=Cursors.Hand};
                t.State.MouseLeftButtonUp+=delegate{preferred=tab;SelectTab(s);};
                header.Children.Add(t.State);DockPanel.SetDock(header,Dock.Top);panel.Children.Add(header);
                var f=new FrameworkElementFactory(typeof(Entry));
                f.SetValue(Entry.StyleInfoProperty,new DisplaySettings{Query="",Timestamp=true,Wrap=false,Rules=rules,Compact=true});
                t.Log=new ListBox{BorderThickness=new Thickness(0),Background=Tone("Paper"),Margin=new Thickness(0,5,0,3),ItemsSource=t.Rows,
                    FontFamily=Log.FontFamily,FontSize=Math.Max(11,Math.Min(14,s.font-1)),SelectionMode=SelectionMode.Extended,
                    ItemTemplate=new DataTemplate{VisualTree=f},ItemContainerStyle=Log.ItemContainerStyle};
                t.Log.PreviewMouseWheel+=(sender,args)=>{if(args.Delta>0)t.Follow.IsChecked=false;};
                t.Log.PreviewKeyDown+=(sender,args)=>{
                    if(args.Key==Key.C && Keyboard.Modifiers==ModifierKeys.Control && t.Log.SelectedItems.Count>0){
                        try{Clipboard.SetText(string.Join(Environment.NewLine,t.Log.SelectedItems.Cast<LogRow>().OrderBy(x=>x.Number).Select(x=>x.ToText(true))));}
                        catch(Exception ex){Alert(ex.Message);}args.Handled=true;
                    }
                };
                ScrollViewer.SetCanContentScroll(t.Log,true);
                ScrollViewer.SetVerticalScrollBarVisibility(t.Log,ScrollBarVisibility.Auto);
                ScrollViewer.SetHorizontalScrollBarVisibility(t.Log,ScrollBarVisibility.Auto);
                VirtualizingPanel.SetVirtualizationMode(t.Log,VirtualizationMode.Recycling);
                panel.Children.Add(t.Log);stage.Children.Add(t.Root);tiles.Add(t);
            }
            SizeTiles();PaintTiles();
        }
        void SizeTiles(){
            var stage=Get<Grid>("StageGrid");if(stage==null)return;
            bool narrow=stage.ActualWidth<835;
            Get<TextBlock>("PauseText").Visibility=Show(!narrow);
            Get<TextBlock>("ComposeText").Visibility=Show(!narrow);
            Get<TextBlock>("Status").MaxWidth=narrow?94:201;
            Get<Button>("SaveCmd").Padding=new Thickness(narrow?6:10,2,narrow?6:10,2);
        }
        void PaintTiles(){
            foreach(var tile in tiles){
                var s=tile.Session;
                string label=s.Caption()+"    ·    "+(s.snapshot!=null?"已暂停":s.status);
                if(tile.State.Text!=label){tile.State.Text=label;tile.State.ToolTip=label+"   ·   对照窗仅显示最近的文本";}
                tile.State.Foreground=Tone(s.problem?"Danger":s.unread?"Warn":s.Running?"Accent":"Muted");
                var data=tile.Rows;
                var src=s.snapshot??s.all;
                LogRow tail=s.snapshot==null?s.tail:null;
                if(tile.Source!=s.all || tile.Snapshot!=s.snapshot){
                    data.Clear();tile.Tail=null;tile.Source=s.all;tile.Snapshot=s.snapshot;
                }
                bool changed=false;
                if(tile.Tail!=null && data.Count>0 && data[data.Count-1]==tile.Tail){
                    if(tile.Tail==tail)continue;
                    data.RemoveAt(data.Count-1);changed=true;
                }
                if(src.Count==0 && data.Count>0)data.Clear();
                int start=src.Count;
                long latest=data.Count==0?-1:data[data.Count-1].Number;
                while(start>0 && src.Count-start<300 && src[start-1].Number>latest)start--;
                if(src.Count-start>80 || data.Count>490){
                    start=Math.Max(0,src.Count-260);
                    var fresh=new List<LogRow>(src.Count-start+1);
                    for(int k=start;k<src.Count;k++)fresh.Add(src[k]);
                    tile.Rows=data=new ObservableCollection<LogRow>(fresh);
                    tile.Log.ItemsSource=data;
                    start=src.Count;changed=true;
                }
                for(int i=start;i<src.Count;i++){data.Add(src[i]);changed=true;}
                if(tail!=null){data.Add(tail);changed=true;}
                tile.Tail=tail;
                if(changed && data.Count>0 && tile.Follow.IsChecked==true)tile.Log.ScrollIntoView(data[data.Count-1]);
            }
        }
    }
}
