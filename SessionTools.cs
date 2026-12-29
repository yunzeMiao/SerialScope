using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Runtime.Serialization.Json;

namespace SerialScope {
    internal sealed partial class ConsoleWindow {
        static bool ProfileMatches(SessionProfile p,string label,string text){
            return (label+" "+p.Port+" "+p.Baud+" "+p.Category+" "+(p.Target==null?"串口":p.Target.Kind+" "+p.Target.Caption()))
                .IndexOf(text,StringComparison.OrdinalIgnoreCase)>=0;
        }
        void SessionActions(ContextMenu menu,SessionProfile p,SerialTab s){
            if(s!=null){
                if(s.Remote && p.Target.Kind!="RDP")menu.Items.Add(ActionItem("终端日志设置…",delegate{
                    SelectTab(s);if(tab==s)TerminalLogSettings(false);
                }));
                if(s.offline==null && !s.demoMode){
                    menu.Items.Add(ActionItem(s.Running?"断开连接":"连接",()=>ConnectTab(s),"","",!s.closing && !s.stopping));
                    if(s.Running && (!s.Remote || p.Target.Kind!="SCP"))menu.Items.Add(ActionItem("重新连接",delegate{
                        if(!Confirm("结束并重新打开「"+s.Caption()+"」吗？"))return;
                        s.reconnect=true;StopSession(s);
                    },"","",!s.waiting && !s.stopping && !s.unsaved));
                    if(s.Remote)menu.Items.Add(ActionItem(s.Running?"复制连接属性…":"编辑连接属性…",()=>EditEndpoint(s)));
                    if(!s.Remote || p.Target.Kind!="SCP")menu.Items.Add(ActionItem("复制为新标签",delegate{
                        if(!CanChangeTab())return;
                        var copy=p.Copy();copy.Name=p.Label()+" 副本";if(copy.Name.Length>64)copy.Name=copy.Name.Substring(0,64);copy.Favorite=false;
                        var next=TabFor(copy);tabs.Add(next);SelectTab(next);
                    }));
                }
                if(s!=tab)menu.Items.Add(ActionItem("放到对照窗",delegate{preferred=s;ChooseLayout(layout==0?1:layout);}));
                AddLine(menu);
            }
            var stored=s==null?p:s.savedAs;
            if(stored!=null && saved.Contains(stored)){
                menu.Items.Add(ActionItem(stored.Favorite?"取消收藏":"收藏此会话",delegate{
                    stored.Favorite=!stored.Favorite;
                    if(!WriteProfiles(stored))stored.Favorite=!stored.Favorite;
                    if(s!=null)s.profile.Favorite=stored.Favorite;RenderSessions();
                }));
                menu.Items.Add(ActionItem("更改分组",()=>AssignGroup(new[]{stored})));
                menu.Items.Add(ActionItem("修改会话属性…",()=>BatchProperties(new[]{stored},window)));
            }
        }
        void ReopenWhenStopped(SerialTab s){
            if(!s.reconnect)return;
            s.reconnect=false;
            if(exiting || s.closing || s.problem || s.unsaved || !tabs.Contains(s))return;
            window.Dispatcher.BeginInvoke(new Action(delegate{
                if(exiting || s.Running || !tabs.Contains(s) || s.closing)return;
                SelectTab(s);if(tab==s)ConnectTab(s);
            }));
        }
        void WireTabDrag(Border item,SerialTab s){
            Point start=new Point();bool armed=false;
            item.AllowDrop=true;
            item.PreviewMouseLeftButtonDown+=delegate(object sender,MouseButtonEventArgs e){armed=true;start=e.GetPosition(window);};
            item.MouseLeave+=delegate{if(Mouse.LeftButton!=MouseButtonState.Pressed)armed=false;};
            item.MouseMove+=delegate(object sender,MouseEventArgs e){
                if(e.LeftButton!=MouseButtonState.Pressed){armed=false;return;}
                if(!armed || Math.Abs(e.GetPosition(window).X-start.X)<SystemParameters.MinimumHorizontalDragDistance+4)return;
                armed=false;DragDrop.DoDragDrop(item,new DataObject("SerialScope.Tab",s),DragDropEffects.Move);
            };
            item.DragOver+=delegate(object sender,DragEventArgs e){
                if(e.Data.GetDataPresent("SerialScope.Tab")){e.Effects=DragDropEffects.Move;e.Handled=true;}
            };
            item.Drop+=delegate(object sender,DragEventArgs e){
                if(!e.Data.GetDataPresent("SerialScope.Tab"))return;
                var prev=e.Data.GetData("SerialScope.Tab") as SerialTab;
                e.Handled=true;
                if(prev==null || prev==s || !tabs.Contains(prev) || !tabs.Contains(s))return;
                int index=tabs.IndexOf(s);tabs.Remove(prev);tabs.Insert(index,prev);RenderSessions();
            };
            item.MouseDown+=delegate(object sender,MouseButtonEventArgs e){if(e.ChangedButton==MouseButton.Middle){e.Handled=true;CloseTab(s);}};
        }
        void AssignGroup(IEnumerable<SessionProfile> list,Window parent=null){
            var items=list.ToArray();if(items.Length==0)return;
            var d=new ToolDialog(this,"移动到分组","留空时会话归入默认分组。",430,420,parent);
            var box=Field(d.Body,"分组名称",items.First().Category??"",60);
            d.Buttons("保存",d.Finish);d.Primary.IsDefault=true;if(!d.Display(box))return;
            string name=box.Text.Trim();
            foreach(var item in items){
                item.Category=name;if(item.Target!=null)item.Target.Group=name;
                foreach(var s in tabs.Where(t=>t.savedAs==item)){s.profile.Category=name;if(s.Remote)s.profile.Target.Group=name;}
            }
            WriteProfiles(items);RenderSessions();
        }
        void ManageProfiles(){
            var d=new ToolDialog(this,"会话管理","按名称、主机、端口或分组查找。用 Ctrl 或 Shift 多选后批量修改属性、归组或打开标签。",710);
            var search=Field(d.Body,"筛选会话","",128);
            var list=ResultList(d,280);list.SelectionMode=SelectionMode.Extended;list.FontFamily=window.FontFamily;
            var status=Info(d.Body,"");
            Action refresh=delegate{
                list.Items.Clear();
                foreach(var session in saved.OrderByDescending(p=>p.Favorite).ThenBy(p=>p.Category).ThenBy(p=>p.Label())){
                    if(!ProfileMatches(session,session.Label(),search.Text))continue;
                    var name=(session.Favorite?"★   ":"")+(string.IsNullOrEmpty(session.Category)?"默认":session.Category)+"   /   "+session.Label()+"    ·    "+
                        (session.Target==null?session.Port+"  "+session.Baud:session.Target.Kind+"   "+session.Target.Caption());
                    list.Items.Add(new ListBoxItem{Content=name,Tag=session,Foreground=Tone("Text")});
                }
                status.Text="已保存 "+saved.Count+" 个会话。备份含主机、用户名和路径，请妥善保管。";
            };
            search.TextChanged+=delegate{refresh();};refresh();
            Func<SessionProfile[]> chosen=()=>list.SelectedItems.Cast<ListBoxItem>().Select(x=>(SessionProfile)x.Tag).ToArray();
            var options=new WrapPanel{Margin=new Thickness(0,8,0,0)};d.Body.Children.Add(options);
            options.Children.Add(ToolButton("导入备份…",delegate{ImportProfiles(d);refresh();}));
            options.Children.Add(ToolButton("导入 Xshell…",delegate{ImportXsh(d.Dialog);refresh();}));
            options.Children.Add(ToolButton("导出全部…",delegate{ExportProfiles(d);}));
            options.Children.Add(ToolButton("修改属性…",delegate{BatchProperties(chosen(),d.Dialog);refresh();}));
            options.Children.Add(ToolButton("分组…",delegate{AssignGroup(chosen(),d.Dialog);refresh();}));
            options.Children.Add(ToolButton("切换收藏",delegate{
                var changed=chosen();foreach(var p in changed){p.Favorite=!p.Favorite;foreach(var t in tabs.Where(x=>x.savedAs==p))t.profile.Favorite=p.Favorite;}
                WriteProfiles(changed);RenderSessions();refresh();
            }));
            options.Children.Add(ToolButton("移除…",delegate{
                var selectedProfiles=chosen();if(selectedProfiles.Length==0)return;
                if(MessageBox.Show(d.Dialog,"移除 "+selectedProfiles.Length+" 个保存的配置？打开的标签和日志文件不会删除。","移除会话",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
                foreach(var p in selectedProfiles){saved.Remove(p);foreach(var t in tabs.Where(x=>x.savedAs==p))t.savedAs=null;}
                WriteProfiles(selectedProfiles);RenderSessions();refresh();
            }));
            list.MouseDoubleClick+=delegate{if(list.SelectedItem!=null)d.Finish();};
            d.Buttons("打开选中标签",delegate{if(list.SelectedItem!=null)d.Finish();else d.Problem("请先选择会话。");});
            if(d.Display(search))foreach(var profile in chosen())OpenProfile(profile);
        }
        void ExportProfiles(ToolDialog d){
            var file=new Microsoft.Win32.SaveFileDialog{Title="导出会话",Filter="会话备份|*.json",FileName="SerialScope-Sessions-"+DateTime.Now.ToString("yyyyMMdd")+".json"};
            if(file.ShowDialog(d.Dialog)!=true)return;
            try{
                var serializer=new DataContractJsonSerializer(typeof(List<SessionProfile>));
                using(var f=new FileStream(file.FileName,FileMode.Create,FileAccess.Write))serializer.WriteObject(f,saved);
                d.Problem("");
            }catch(Exception ex){d.Problem(ex.Message);}
        }
        void ImportProfiles(ToolDialog d){
            var dialog=new Microsoft.Win32.OpenFileDialog{Title="选择 SerialScope 会话备份",Filter="会话备份|*.json"};
            if(dialog.ShowDialog(d.Dialog)!=true)return;
            try{
                List<SessionProfile> list;
                using(var f=File.OpenRead(dialog.FileName)){
                    if(f.Length>4194304)throw new InvalidDataException("备份超过 4 MiB。");
                    list=(List<SessionProfile>)new DataContractJsonSerializer(typeof(List<SessionProfile>)).ReadObject(f);
                }
                if(list==null || list.Count>1000 || list.Any(p=>p==null || !p.Valid()))throw new InvalidDataException("会话配置不完整或数量过多。");
                if(MessageBox.Show(d.Dialog,"导入 "+list.Count+" 份会话配置？同名且连接相同的条目会跳过。为避免引用其他电脑的设置，将改用当前日志目录并清空密钥路径、指纹库、跳板和转发，关闭 DTR 和 RTS。独立转发任务将跳过。","导入会话",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
                var added=new List<SessionProfile>();
                foreach(var p in list){
                    p.Folder=folder;p.Dtr=p.Rts=false;
                    if(p.Target!=null){p.Save=false;p.SaveTx=false;p.Target.KnownHosts="";p.Target.Identity="";p.Target.Certificate="";p.Target.Jump="";p.Target.Forward="";p.Target.Verbose=false;p.Target.X11=false;}
                    if(p.Target!=null && p.Target.Kind=="隧道")continue;
                    if(!saved.Any(x=>x.Label()==p.Label() && (x.Target==null?x.Port+x.Baud:x.Target.Kind+x.Target.Caption())==
                        (p.Target==null?p.Port+p.Baud:p.Target.Kind+p.Target.Caption()))){saved.Add(p);added.Add(p);}
                }
                if(WriteProfiles(added.ToArray()))d.Problem(added.Count==0?"没有新会话。":"已导入 "+added.Count+" 个新会话。");RenderSessions();
            }catch(Exception ex){d.Problem(ex.Message);}
        }
    }
}
