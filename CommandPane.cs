using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Linq;
using System.IO;
using System.Text.RegularExpressions;

namespace SerialScope
{
    internal sealed partial class ConsoleWindow
    {
        CommandNode root,selected;
        TreeView tree;
        readonly DispatcherTimer singleClickTimer=new DispatcherTimer(DispatcherPriority.Background);
        TreeViewItem pendingClick,pressedItem;
        bool doublePressed;
        TextBox input,cmdFilter;
        Button send;
        ComboBox ending;
        string commandPath;
        static readonly Regex Danger=new Regex(@"(?:^|[\s;&|/])(rm|remove|erase|(?:force)?format|factory_reset|reset|reboot|shutdown|poweroff|mkfs(?:\.\w+)?|dd|flash_erase|wipe|rmdir|del|umount|mount|(?:[a-z0-9]+_)?set_addr)\b",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        T Get<T>(string name) where T:class {return (T)window.FindName(name);}
        void SetConfig(bool on){
            if(on){if(focusMode)ToggleFocus();HideCommands(false);}
            Get<Border>("ConfigPanel").Visibility=Show(on);
            Get<Border>("CommandsPanel").Visibility=Show(!on);
            Get<Button>("Settings").Background=on?Tone("Chip"):Brush("Transparent");
        }
        void SetupCommands(){
            commandPath=Path.Combine(home,"commands.json");
            root=Library.NewRoot();
            // A clean profile stays empty until the user saves or imports a command.
            try{
                if(File.Exists(commandPath))root=Library.Read(commandPath);
            }catch(Exception e){
                string msg=e.Message;
                window.Loaded+=delegate{Alert("无法读取或保存命令库。\n"+msg+"\n请检查本地文件与写入权限。");};
                if(File.Exists(commandPath))commandPath=Path.Combine(home,"recovered-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+".json");
            }
            input=Get<TextBox>("Input");cmdFilter=Get<TextBox>("CmdFilter");send=Get<Button>("Send");
            tree=Get<TreeView>("Tree");ending=Get<ComboBox>("Ending");
            singleClickTimer.Interval=TimeSpan.FromMilliseconds(System.Windows.Forms.SystemInformation.DoubleClickTime);
            singleClickTimer.Tick+=delegate{CommitSingleClick();};
            window.PreviewMouseDown+=CommandMouseDown;
            window.PreviewMouseUp+=CommandMouseUp;
            window.Deactivated+=delegate{CancelCommandClick();};
            window.Closed+=delegate{CancelCommandClick();};
            window.PreviewKeyDown+=delegate(object sender,KeyEventArgs e){
                if(pendingClick==null)return;
                if(e.Key==Key.Escape || e.Key==Key.Delete || e.Key==Key.F2 || e.Key==Key.Apps || e.Key==Key.F10 ||
                   (Keyboard.Modifiers&ModifierKeys.Control)!=0){CancelCommandClick();return;}
                bool filled=CommitSingleClick();
                if(filled && e.Key==Key.Enter){e.Handled=true;if(!e.IsRepeat)SendCommand();}
            };
            Choices(ending,0,Library.labels);
            Get<Button>("HistoryMenu").Click+=delegate{HistoryMenu();};
            Get<Button>("Settings").Click+=delegate{if(tab.Remote){EditEndpoint(tab);return;}SetConfig(Get<Border>("ConfigPanel").Visibility!=Visibility.Visible);};
            Get<Button>("ShowCommands").Click+=delegate{SetConfig(false);};
            Get<Button>("AddCmd").Click+=delegate{EditNode(false,false,false);};
            Get<Button>("AddGroup").Click+=delegate{EditNode(true,false,false);};
            Get<Button>("SaveCmd").Click+=delegate{EditNode(false,false,true);};
            SetupCommandMenu();
            Get<Button>("ImportCmd").Click+=delegate{Import();};
            Get<Button>("BackupCmd").Click+=delegate{Backup();};
            Get<Button>("CancelFilter").Click+=delegate{cmdFilter.Clear();cmdFilter.Focus();};
            tree.PreviewKeyDown+=delegate(object s,KeyEventArgs e){
                if(e.Key==Key.F2 && selected!=null && selected!=root){EditNode(selected.Children!=null,true,false);e.Handled=true;}
                if(e.Key==Key.Delete){DeleteNode();e.Handled=true;}
                if(e.Key==Key.Enter && selected!=null && selected.Children==null){Fill(selected);e.Handled=true;}
            };
            tree.SelectedItemChanged+=delegate(object s,RoutedPropertyChangedEventArgs<object> e){
                var it=e.NewValue as TreeViewItem;
                selected=it==null?null:it.Tag as CommandNode;
            };
            cmdFilter.TextChanged+=delegate{RenderTree(null);};
            cmdFilter.KeyDown+=delegate(object sender,KeyEventArgs e){if(e.Key==Key.Escape)cmdFilter.Clear();};
            input.TextChanged+=delegate{Get<TextBlock>("InputHint").Visibility=Show(input.Text.Length==0);};
            DataObject.AddPastingHandler(input,delegate(object sender,DataObjectPastingEventArgs e){
                string text=e.DataObject.GetData(DataFormats.UnicodeText) as string;
                if(text==null || text.Any(char.IsControl) || text.Length+input.Text.Length-input.SelectionLength>input.MaxLength){
                    e.CancelCommand();Alert("命令窗只接受单行指令，最多 8192 个字符。请通过右侧下拉框设置换行符。");
                }
            });
            input.PreviewKeyDown+=delegate(object s,KeyEventArgs e){
                if(e.Key==Key.Space && Keyboard.Modifiers==ModifierKeys.Control){
                    int id=Array.FindIndex(preferences.Aliases,a=>!string.IsNullOrEmpty(a) && string.Equals(a,input.Text.Trim(),StringComparison.OrdinalIgnoreCase));
                    if(id>=0)InvokeBinding(id);
                    e.Handled=true;return;
                }
                if(e.Key==Key.Enter){e.Handled=true;if(!e.IsRepeat)SendCommand();}
                else if(e.Key==Key.Up || e.Key==Key.Down){e.Handled=true;BrowseHistory(e.Key==Key.Up?-1:1);}
                else if(e.Key==Key.Escape){input.Clear();tab.cursor=tab.history.Count;e.Handled=true;}
            };
            send.Click+=delegate{SendCommand();};
            RenderTree(null);
        }
        static TreeViewItem ItemAt(object source){
            var obj=source as DependencyObject;
            while(obj!=null){
                var item=obj as TreeViewItem;
                if(item!=null){
                    var node=item.Tag as CommandNode;
                    return node!=null ? item : null;
                }
                obj=obj is Visual ? VisualTreeHelper.GetParent(obj) : LogicalTreeHelper.GetParent(obj);
            }
            return null;
        }
        void CancelCommandClick(){
            singleClickTimer.Stop();
            pendingClick=pressedItem=null;doublePressed=false;
        }
        bool CommitSingleClick(){
            var item=pendingClick;
            CancelCommandClick();
            if(item==null || item!=tree.SelectedItem || !item.IsVisible)return false;
            Fill((CommandNode)item.Tag);
            return true;
        }
        void CommandMouseDown(object sender,MouseButtonEventArgs e){
            var item=ItemAt(e.OriginalSource);
            if(e.ChangedButton==MouseButton.Right){
                CancelCommandClick();
                if(item!=null){item.IsSelected=true;item.Focus();}
                return;
            }
            if(item==null || ((CommandNode)item.Tag).Children!=null || e.ChangedButton!=MouseButton.Left){
                // A quick click on Send must use the just-selected command, not a previous draft.
                if(pendingClick!=null)CommitSingleClick();
                else if(pressedItem!=null)CancelCommandClick();
                return;
            }
            bool twice=e.ClickCount==2 && pendingClick==item;
            CancelCommandClick();
            if(e.ClickCount>2)return;
            pressedItem=item;
            doublePressed=twice;
        }
        void CommandMouseUp(object sender,MouseButtonEventArgs e){
            if(pressedItem==null || e.ChangedButton!=MouseButton.Left)return;
            var item=pressedItem;
            bool twice=doublePressed;
            CancelCommandClick();
            if(item!=tree.SelectedItem || item!=ItemAt(e.OriginalSource))return;
            e.Handled=true;
            if(twice){
                SendCommand((CommandNode)item.Tag);
                return;
            }
            // Wait out Windows' double-click interval without ever changing the draft on the first click.
            pendingClick=item;
            singleClickTimer.Start();
        }
        void Fill(CommandNode node){
            input.Text=node.Text;ending.SelectedIndex=Array.IndexOf(Library.endings,node.Ending);
            input.CaretIndex=input.Text.Length;
            tab.cursor=tab.history.Count;
            input.Focus();
        }
        void BrowseHistory(int delta){
            if(tab.history.Count==0)return;
            if(tab.cursor>=tab.history.Count)tab.draft=new CommandNode{Text=input.Text,Ending=Library.endings[ending.SelectedIndex]};
            int pos=Math.Max(0,Math.Min(tab.history.Count,tab.cursor+delta));
            Fill(pos<tab.history.Count?tab.history[pos]:tab.draft);tab.cursor=pos;
        }
        void HistoryMenu(){
            var menu=new ContextMenu{MaxHeight=330,MinWidth=230,PlacementTarget=input,Placement=System.Windows.Controls.Primitives.PlacementMode.Top};
            if(tab.history.Count==0)menu.Items.Add(new MenuItem{Header="当前没有发送历史",IsEnabled=false});
            else {
                foreach(var cmd in tab.history.AsEnumerable().Reverse()){
                    CommandNode item=cmd;
                    string text=cmd.Text+"    ["+Library.labels[Array.IndexOf(Library.endings,cmd.Ending)]+"]";
                    var pick=new MenuItem{Header=new TextBlock{Text=text,MaxWidth=520,TextTrimming=TextTrimming.CharacterEllipsis},ToolTip=text};
                    pick.Click+=delegate{Fill(item);};
                    menu.Items.Add(pick);
                }
                menu.Items.Add(new Separator());
                var clear=new MenuItem{Header="清除发送历史"};
                clear.Click+=delegate{tab.cursor=0;tab.history.Clear();tab.draft=null;};
                menu.Items.Add(clear);
            }
            menu.IsOpen=true;
        }
        void SendCommand(CommandNode quick=null){
            if(tab.Remote){SendTerminalCommand(quick);return;}
            if(!send.IsEnabled || tab.receiver==null || exiting || tab.closing){Alert("请先打开串口，或使用模拟模式预览。");return;}
            var session=tab.receiver;
            string body=quick==null?input.Text:quick.Text;
            string suffix=quick==null?Library.endings[ending.SelectedIndex]:quick.Ending;
            if(body.Length==0 && suffix.Length==0)return;
            if(!tab.demoMode && (Danger.IsMatch(body)||suffix.Length>2) &&
               !Confirm("这条指令可能更改设备状态或包含多次换行。\n\n"+tab.active.Port+"   ·   "+Library.labels[Array.IndexOf(Library.endings,suffix)]+"\n"+body+"\n\n确定发送？"))return;
            if(tab.receiver!=session||tab.stopping)return;
            try{
                byte[] bytes=Library.Encode(body,suffix,tab.active.Mode);
                string display=body.Length>0?body:"〈"+Library.labels[Array.IndexOf(Library.endings,suffix)]+"〉";
                if(!session.QueueSend(bytes,display)){Alert("上一条指令尚未处理完，请稍后再发。");return;}
                if(body.Length!=0){
                    RememberSent(tab,body,suffix);
                    if(tab.history.Count==0 || tab.history.Last().Text!=body || tab.history.Last().Ending!=suffix)
                        tab.history.Add(new CommandNode{Text=body,Ending=suffix});
                    if(tab.history.Count>200)tab.history.RemoveAt(0);
                }
                tab.cursor=tab.history.Count;
                if(quick==null){input.Clear();input.Focus();}
            }catch(Exception e){Alert(e.Message);}
        }
        void RenderTree(CommandNode focus){
            CancelCommandClick();
            if(moving && root.ParentOf(clipboardNode)==null)ClearCommandClipboard();
            string q=cmdFilter.Text.Trim();
            Get<TextBlock>("CmdHint").Visibility=Show(cmdFilter.Text.Length==0);
            Get<Button>("CancelFilter").Visibility=Show(cmdFilter.Text.Length!=0);
            Get<TextBlock>("CmdCount").Text=root.CountCommands().ToString();
            tree.Items.Clear();
            selected=null;
            var item=BuildItem(root,q,focus);
            // The root sees header requests before the TreeView's internal ScrollViewer.
            item.RequestBringIntoView+=RevealCommandRow;
            tree.Items.Add(item);
        }
        void RevealCommandRow(object sender,RequestBringIntoViewEventArgs e){
            var header=e.TargetObject as ContentPresenter;
            if(header==null || header.Name!="PART_Header" || !e.TargetRect.IsEmpty)return;
            var item=header.TemplatedParent as TreeViewItem;
            var viewport=Descendant<ScrollContentPresenter>(tree);
            if(item==null || viewport==null || viewport.ActualWidth<2)return;
            // Stretched headers can be wider than the pane. Keep the horizontal
            // scroll position chosen by the user, even for long or nested entries.
            var row=item.Template.FindName("Row",item) as FrameworkElement ?? header;
            var origin=row.TranslatePoint(new Point(),viewport);
            e.Handled=true;
            if(origin.Y<0 || origin.Y+row.ActualHeight>viewport.ActualHeight){
                // Reveal the row vertically using a strip already inside the viewport.
                double x=viewport.ActualWidth/2-origin.X;
                row.BringIntoView(new Rect(x,0,1,row.ActualHeight));
            }
        }
        TreeViewItem BuildItem(CommandNode n,string q,CommandNode focus){
            bool group=n.Children!=null;
            bool hit=q.Length==0 || (n.Name+"\n"+n.Text+"\n"+n.Note).IndexOf(q,StringComparison.OrdinalIgnoreCase)>=0;
            if(!group&&!hit)return null;
            var t=new TreeViewItem{Tag=n};
            if(moving && clipboardNode==n){cutView=t;t.Opacity=0.52;}
            var head=new StackPanel{Orientation=Orientation.Horizontal};
            var title=new TextBlock{Text=n.Name,FontWeight=group?FontWeights.SemiBold:FontWeights.Normal,VerticalAlignment=VerticalAlignment.Center};
            if(group){
                var folderIcon=new System.Windows.Shapes.Path{Data=Geometry.Parse("M1,12 L1,1 L6,1 L8,3 L15,3 L15,12 Z M1,5 H15"),
                    StrokeThickness=1.35,StrokeLineJoin=PenLineJoin.Round,
                    Margin=new Thickness(0,1,8,0),VerticalAlignment=VerticalAlignment.Center};
                folderIcon.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty,"Accent");
                folderIcon.SetResourceReference(System.Windows.Shapes.Shape.FillProperty,"FolderFill");head.Children.Add(folderIcon);
                head.Children.Add(title);
                foreach(var child in n.Children) {
                    var node=BuildItem(child,hit?"":q,focus);
                    if(node!=null)t.Items.Add(node);
                }
                if(!hit && t.Items.Count==0 && n!=root)return null;
                t.IsExpanded=cmdFilter.Text.Length>0 || n.Expanded || n==root;
                t.Expanded+=delegate(object s,RoutedEventArgs e){if(e.OriginalSource==t && cmdFilter.Text.Length==0)n.Expanded=true;};
                t.Collapsed+=delegate(object s,RoutedEventArgs e){if(e.OriginalSource==t && cmdFilter.Text.Length==0)n.Expanded=false;};
            }else{
                var mark=new System.Windows.Shapes.Path{Data=Geometry.Parse("M1 2 L5 6 L1 10 M7 10 H13"),StrokeLineJoin=PenLineJoin.Round,StrokeThickness=1.4,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,9,0)};
                mark.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty,"Hint");head.Children.Add(mark);
                head.Children.Add(title);
                t.ToolTip=new TextBlock{Text=n.Text+"   ["+Library.labels[Array.IndexOf(Library.endings,n.Ending)]+"]"+(string.IsNullOrEmpty(n.Note)?"":"\n"+n.Note)+"\n单击填入命令窗，双击直接发送",MaxWidth=500,TextWrapping=TextWrapping.Wrap};
            }
            t.Header=head;
            if(n==focus) {
                t.Loaded+=delegate{if(tree.Items.Count>0 && selected==null){t.IsSelected=true;t.BringIntoView();}};
            }
            return t;
        }
        bool Persist(){
            try{
                Directory.CreateDirectory(home);
                Library.Write(commandPath,root);return true;
            }catch(Exception ex){Alert("命令库未能保存，请先用「备份」另存。\n"+ex.Message);return false;}
        }
        void DeleteNode(){
            CommandNode n=selected;
            if(n==null || n==root || !Confirm(n.Children!=null?"确定删除分组「"+n.Name+"」及其中的 "+n.CountCommands()+" 条命令？":"确定删除命令「"+n.Name+"」？"))return;
            var parent=root.ParentOf(n);
            int idx=parent.Children.IndexOf(n);parent.Children.RemoveAt(idx);
            if(!Persist())parent.Children.Insert(idx,n);
            RenderTree(parent);
        }
        void Backup(){
            var d=new Microsoft.Win32.SaveFileDialog{Title="备份全部命令，文件包含明文内容",FileName="commands_"+DateTime.Now.ToString("yyyyMMdd_HHmmss")+".json",Filter="命令库|*.json"};
            if(d.ShowDialog(window)!=true)return;
            try{Library.Write(d.FileName,root);}catch(Exception e){Alert(e.Message);}
        }
        void Import(){
            var d=new Microsoft.Win32.OpenFileDialog{Title="合并快速命令，不执行任何指令",Filter="命令库|*.qblx;*.json"};
            if(d.ShowDialog(window)!=true)return;
            ImportCommands(d.FileName);
        }
        void ImportCommands(string source){
            try{
                var other=Library.Read(source);
                if(!Confirm("文件有 "+(other.CountGroups()-1)+" 个分组和 "+other.CountCommands()+" 条命令。合并到当前命令库吗？\n同路径、同内容的重复项将跳过。"))return;
                var tmp=root.Copy();
                int count=Library.Merge(tmp,other);
                var before=root;root=tmp;
                if(!Persist()){root=before;return;}
                cmdFilter.Clear();RenderTree(null);Alert("已新增 "+count+" 条命令。");
            }catch(Exception e){Alert("导入失败，原文件未更改。\n"+e.Message);}
        }

        void GroupList(CommandNode n,string prefix,List<CommandNode> nodes,List<string> labels,CommandNode exclude){
            if(n==exclude || n.Children==null)return;
            nodes.Add(n);labels.Add(prefix+n.Name);
            foreach(var item in n.Children)GroupList(item,n==root?"":prefix+n.Name+" / ",nodes,labels,exclude);
        }
        static TextBox Field(StackPanel p,string label,string text,int max){
            p.Children.Add(new TextBlock{Text=label,Margin=new Thickness(0,13,0,5),Foreground=Tone("Muted")});
            var box=new TextBox{Text=text??"",MaxLength=max,Height=34,VerticalContentAlignment=VerticalAlignment.Center,Padding=new Thickness(7,0,7,0),BorderBrush=Tone("Edge"),Background=Tone("Surface"),Foreground=Tone("Ink"),CaretBrush=Tone("Ink")};
            p.Children.Add(box);return box;
        }
        void EditNode(bool group,bool edit,bool useInput){
            CommandNode old=edit?selected:null;
            if(edit && (old==null||old==root))return;
            var prev=old!=null?root.ParentOf(old):null;
            CommandNode dest=prev??(selected==null?root:selected.Children!=null?selected:root.ParentOf(selected));
            var dlg=new Window{
                Title=edit?(group?"编辑分组":"编辑命令"):(group?"新建分组":"保存快速命令"),
                Owner=window,WindowStartupLocation=WindowStartupLocation.CenterOwner,ShowInTaskbar=false,ResizeMode=ResizeMode.NoResize,
                Width=494,SizeToContent=SizeToContent.Height,Background=Tone("Bar"),Foreground=Tone("Ink"),FontFamily=window.FontFamily,FontSize=13
            };
            var p=new StackPanel{Margin=new Thickness(21,18,21,18)};
            dlg.Content=p;
            var labels=new List<string>();var nodes=new List<CommandNode>();
            GroupList(root,"",nodes,labels,old);
            p.Children.Add(new TextBlock{Text="所属分组",Margin=new Thickness(0,0,0,5),Foreground=Tone("Muted")});
            var parent=new ComboBox{Style=(Style)window.FindResource(typeof(ComboBox)),ItemsSource=labels,SelectedIndex=Math.Max(0,nodes.IndexOf(dest))};p.Children.Add(parent);
            var name=Field(p,group?"分组名称":"显示名称（留空则使用指令）",old!=null?old.Name:"",512);
            TextBox body=null,note=null;ComboBox ends=null;
            if(!group){
                body=Field(p,"指令内容",edit?old.Text:useInput?input.Text:"",8192);
                body.FontFamily=new FontFamily("Consolas,Microsoft YaHei UI");body.FontSize=15;
                p.Children.Add(new TextBlock{Text="行结束符",Margin=new Thickness(0,13,0,5),Foreground=Tone("Muted")});
                ends=new ComboBox{Style=(Style)window.FindResource(typeof(ComboBox)),ItemsSource=Library.labels,SelectedIndex=edit?Array.IndexOf(Library.endings,old.Ending):ending.SelectedIndex};p.Children.Add(ends);
                note=Field(p,"备注（可选）",edit?old.Note:"",4096);
                note.AcceptsReturn=true;note.Height=58;note.TextWrapping=TextWrapping.Wrap;note.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;
            }
            var buttons=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,22,0,0)};
            var cancel=new Button{Content="取消",IsCancel=true,Width=82,Style=(Style)window.FindResource(typeof(Button))};
            var save=new Button{Content="保存",IsDefault=true,Background=Brush("#008A80"),Foreground=Brush("White"),Width=85,Height=34,Style=(Style)window.FindResource(typeof(Button))};
            buttons.Children.Add(cancel);buttons.Children.Add(save);p.Children.Add(buttons);
            save.Click+=delegate{
                if((group && string.IsNullOrWhiteSpace(name.Text)) || (!group && (string.IsNullOrWhiteSpace(body.Text)||body.Text.Any(char.IsControl)))){
                    MessageBox.Show(dlg,"请填写名称或单行指令。");return;
                }
                var to=nodes[parent.SelectedIndex];
                string title=string.IsNullOrWhiteSpace(name.Text)?body.Text.Substring(0,Math.Min(100,body.Text.Length)):name.Text.Trim();
                if(group && to.Children.Any(n=>n!=old && n.Children!=null && n.Name==title)){MessageBox.Show(dlg,"同一级中已有这个分组。");return;}
                var created=group?CommandNode.Group(title):new CommandNode{Name=title,Text=body.Text,Note=note.Text,Ending=Library.endings[ends.SelectedIndex]};
                if(group && edit){created.Children=old.Children;created.Expanded=old.Expanded;}
                int idx=edit?prev.Children.IndexOf(old):-1;
                if(edit)prev.Children.RemoveAt(idx);
                if(prev==to)to.Children.Insert(idx,created);
                else to.Children.Add(created);
                for(var x=to;x!=null;x=root.ParentOf(x))x.Expanded=true;
                if(!Persist()){
                    to.Children.Remove(created);if(edit)prev.Children.Insert(idx,old);return;
                }
                dlg.DialogResult=true;
                SetConfig(false);
                cmdFilter.Clear();RenderTree(created);
                if(!group)Fill(created);
            };
            dlg.Loaded+=delegate{if(!edit && !useInput && !group)body.Focus();else name.Focus();};
            dlg.ShowDialog();
        }
    }
}
