using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.Serialization.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using System.Text.RegularExpressions;

namespace SerialScope
{
    // Only connection preferences belong on disk. Logs, history and drafts stay in the live session.
    public sealed class SessionProfile {
        public string Name="",Port="",Baud="115200",Folder;
        public int Bits,Parity,Stop,Flow,Mode;
        public bool Save=true,SaveTx=true,Raw,Dtr,Rts;
        public Endpoint Target;
        public string Category="";
        public bool Favorite,AskPort;
        public int Badge;
        public SessionProfile Copy(){var copy=(SessionProfile)MemberwiseClone();if(Target!=null)copy.Target=Target.Copy();return copy;}
        public bool Valid(){
            if(Badge<0 || Badge>8 || (Category??"").Length>60 || (Category??"").Any(char.IsControl))return false;
            if(Target!=null){
                try{Target.Validate(false);}catch(Exception){return false;}
                return Target.Kind!="SCP" && (Name??"").Length<=64 && !(Name??"").Any(char.IsControl)
                    && Mode>=0 && Mode<=3 && Folder!=null && Folder.IndexOfAny(Path.GetInvalidPathChars())<0 && Path.IsPathRooted(Folder);
            }
            int baud;
            return Port!=null && Regex.IsMatch(Port,@"^COM[0-9]{1,6}$",RegexOptions.IgnoreCase)
                && int.TryParse(Baud,out baud) && baud>0 && Bits>=0 && Bits<=3 && Parity>=0 && Parity<=4
                && Stop>=0 && Stop<=2 && Flow>=0 && Flow<=2 && Mode>=0 && Mode<=3
                && (Name??"").Length<=64 && !(Name??"").Any(char.IsControl) && !string.IsNullOrEmpty(Folder)
                && Folder.IndexOfAny(Path.GetInvalidPathChars())<0 && Path.IsPathRooted(Folder);
        }
        public string Label(){
            if(!string.IsNullOrWhiteSpace(Name))return Name;
            if(Target!=null)return Target.Caption();
            return string.IsNullOrEmpty(Port)?"":Port+"_"+Baud;
        }
    }

    internal sealed class SerialTab
    {
        public SessionProfile profile,savedAs;
        public int number;
        public Receiver receiver;
        public BytePreview preview;
        public TerminalChannel channel;
        public TerminalSurface surface;
        public bool vt,initializing;
        public string clipOffer;
        public int generation,vtColumns=100,vtRows=30;
        public bool Remote{get{return profile.Target!=null;}}
        public bool Running{get{return receiver!=null||channel!=null||initializing;}}
        public bool CanSend{get{return !stopping && !closing && !waiting && ((receiver!=null && !receiver.Transferring) || (channel!=null && channel.Connected));}}
        public string terminalMessage="",vtHits="";
        public long txBytes;
        public long sftpMarker=-1;
        public bool reconnect,unread,matchCase,wholeWord,regex;
        public int navigateRow=-1;
        public string alertText="";
        public DateTime lastSignal;
        public List<Mark> bookmarks=new List<Mark>();
        public Options active;
        public bool demoMode,waiting,stopping,unsaved,closing,problem;
        public History all=new History();
        public LogRow tail;
        public List<LogRow> snapshot;
        public long lastRateMs,lastBytes,pausedAt,totalLines;
        public int serialErrors,page,writeFailures;
        public LogFile offline;
        public readonly Stopwatch uptime=new Stopwatch();
        public string capturePath;
        public List<CommandNode> history=new List<CommandNode>();
        public int cursor;
        public CommandNode draft;
        public string input="",search="",status="未连接",source="串口日志",bytes="0 B",rate="0 B/s",disk="待接收",elapsed="00:00:00";
        public bool only,wrap=true,showTime=true,follow=true;
        public int ending,statusKind;
        public double font=15,scroll,hscroll;
        public string Caption(){
            if(offline!=null)return Path.GetFileName(offline.Path);
            if(demoMode && !waiting)return "模拟会话 "+number;
            string label=profile.Label();
            return label.Length==0?"会话 "+number:label;
        }
        public void ClearData(){
            clipOffer=null;
            all=new History();snapshot=null;offline=null;tail=null;totalLines=0;serialErrors=0;preview=null;
            page=0;capturePath=null;problem=unsaved=demoMode=only=false;search="";source="串口日志";
            bytes="0 B";rate="0 B/s";disk="待接收";elapsed="00:00:00";status="未连接";statusKind=0;
            scroll=hscroll=0;bookmarks.Clear();terminalMessage="";txBytes=0;unread=false;sftpMarker=-1;alertText="";
        }
    }

    internal sealed partial class ConsoleWindow
    {
        SerialTab tab=new SerialTab{number=1,profile=new SessionProfile()};
        readonly List<SerialTab> tabs=new List<SerialTab>();
        readonly List<SessionProfile> saved=new List<SessionProfile>();
        int nextTab=1;
        string profilePath,terminalPath;
        bool bindingSession,sessionPaneHidden,polling;
        StackPanel tabBar,sessionList;
        TextBox sessionSearch;
        ScrollViewer tabScroll;
        static string PortId(string s){return string.IsNullOrEmpty(s)?"":s.Trim().ToUpperInvariant();}
        void ReadProfiles(){
            ReadProfileFile(ref profilePath,false);
            ReadProfileFile(ref terminalPath,true);
        }
        void ReadProfileFile(ref string path,bool remote){
            if(!File.Exists(path))return;
            try{
                using(var file=File.OpenRead(path)){
                    if(file.Length>4194304)throw new InvalidDataException("会话文件过大。");
                    var list=(List<SessionProfile>)new DataContractJsonSerializer(typeof(List<SessionProfile>)).ReadObject(file);
                    if(list==null || list.Any(p=>p==null || !p.Valid() || (p.Target!=null)!=remote))throw new InvalidDataException("会话参数无效。");
                    saved.AddRange(list);
                }
            }catch(Exception e){
                path=Path.Combine(home,(remote?"terminals":"sessions")+"-recovered-"+DateTime.Now.ToString("yyyyMMddHHmmss")+".json");
                var msg=e.Message;window.Loaded+=delegate{Alert("读取会话失败，已保留原文件。\n"+msg);};
            }
        }
        bool WriteProfiles(params SessionProfile[] changed){
            bool serial=changed.Any(p=>p.Target==null);
            bool remote=changed.Any(p=>p.Target!=null);
            return (!serial || WriteProfileFile(profilePath,false)) && (!remote || WriteProfileFile(terminalPath,true));
        }
        bool WriteProfileFile(string path,bool remote){
            string tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try{
                Directory.CreateDirectory(home);
                using(var file=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                    new DataContractJsonSerializer(typeof(List<SessionProfile>)).WriteObject(file,saved.Where(p=>p.Valid() && (p.Target!=null)==remote).ToList());
                if(File.Exists(path))File.Replace(tmp,path,null);else File.Move(tmp,path);
                return true;
            }catch(Exception e){Alert("会话参数保存失败。\n"+e.Message);return false;}
            finally{try{if(File.Exists(tmp))File.Delete(tmp);}catch(IOException){}}
        }
        void CaptureProfile(){
            if(bindingSession || tab.Running || tab.Remote || tab.offline!=null || tab.demoMode)return;
            var p=tab.profile;
            p.Port=Ports.SelectedIndex>0?PortId(Ports.SelectedItem as string):"";
            p.Baud=Baud.Text.Trim();p.Bits=Bits.SelectedIndex;p.Stop=StopBits.SelectedIndex;
            p.Parity=Parity.SelectedIndex;p.Flow=Flow.SelectedIndex;p.Mode=Mode.SelectedIndex;
            p.Save=Save.IsChecked==true;p.SaveTx=SaveTx.IsChecked==true;p.Raw=Raw.IsChecked==true;p.Folder=folder;p.Dtr=Get<CheckBox>("Dtr").IsChecked==true;p.Rts=Get<CheckBox>("Rts").IsChecked==true;
        }
        void SaveCurrentView(){
            CaptureProfile();
            tab.input=input.Text;tab.ending=ending.SelectedIndex;
            tab.search=Search.Text;tab.only=Only.IsChecked==true;tab.follow=Follow.IsChecked==true;
            tab.wrap=Wrap.IsChecked==true;tab.showTime=ShowTime.IsChecked==true;tab.font=Log.FontSize;
            tab.scroll=scroller==null?0:scroller.VerticalOffset;tab.hscroll=scroller==null?0:scroller.HorizontalOffset;
            tab.source=SourceTitle.Text;tab.bytes=Bytes.Text;tab.rate=Rate.Text;tab.disk=Disk.Text;tab.elapsed=Elapsed.Text;
        }
        void ApplyProfile(SessionProfile p){
            bindingSession=true;
            try{
                if(p.Target!=null){SetFolder(p.Folder);return;}
                lastPort=p.Port;
                Ports.SelectedIndex=0;RefreshPorts();
                if(!string.IsNullOrEmpty(p.Port) && Ports.SelectedIndex<=0){
                    var items=Ports.Items.Cast<string>().ToList();
                    items[0]="请选择串口";items.Add(p.Port);Ports.ItemsSource=items;Ports.SelectedIndex=items.Count-1;
                }
                Baud.Text=p.Baud;Bits.SelectedIndex=p.Bits;StopBits.SelectedIndex=p.Stop;
                Parity.SelectedIndex=p.Parity;Flow.SelectedIndex=p.Flow;Mode.SelectedIndex=p.Mode;
                Save.IsChecked=p.Save;SaveTx.IsChecked=p.SaveTx;Raw.IsChecked=p.Raw;
                Get<CheckBox>("Dtr").IsChecked=p.Dtr;Get<CheckBox>("Rts").IsChecked=p.Rts;
                SetFolder(p.Folder);
            }finally{bindingSession=false;}
        }
        void RestoreCurrentView(){
            ApplyProfile(tab.profile);
            input.Text=tab.input;input.CaretIndex=input.Text.Length;ending.SelectedIndex=tab.ending;
            Search.Text=tab.search;typing.Stop();Only.IsChecked=tab.only;Follow.IsChecked=tab.follow;
            Wrap.IsChecked=tab.wrap;ShowTime.IsChecked=tab.showTime;Log.FontSize=tab.font;
            oldTail=null;query=tab.search;filter=tab.only && query.Length>0;
            PreparePattern();SetAppearance();Rebuild();RenderStatus(tab);
            Format.Text=tab.Remote?tab.profile.Target.Kind:modeNames[tab.offline!=null?tab.offline.Mode:tab.profile.Mode];
            UpdateEnabled();UpdateStats();SetConfig(false);
            var target=tab;
            window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(delegate{
                if(target!=tab || scroller==null)return;
                if(tab.follow)ScrollEnd();else scroller.ScrollToVerticalOffset(tab.scroll);
                scroller.ScrollToHorizontalOffset(tab.hscroll);
            }));
        }
        void SetupSessions(){
            tabBar=Get<StackPanel>("SessionTabs");sessionList=Get<StackPanel>("SessionsList");
            sessionSearch=Get<TextBox>("SessionsSearch");tabScroll=Get<ScrollViewer>("TabScroll");
            profilePath=Path.Combine(home,"sessions.json");terminalPath=Path.Combine(home,"terminals.json");ReadProfiles();
            tabs.Add(tab);SaveCurrentView();
            var prior=saved.FirstOrDefault(p=>p.Target==null && p.Port==tab.profile.Port && p.Baud==tab.profile.Baud);
            if(prior!=null){tab.savedAs=prior;tab.profile=prior.Copy();ApplyProfile(tab.profile);}
            foreach(string id in new[]{"NewSession","AddSession","NewTab"})
                Get<Button>(id).Click+=delegate{NewMenu(Get<Button>(id));};
            Get<Button>("SaveSession").Click+=delegate{SaveProfile(tab,true);};
            Get<Button>("ClearSessionsSearch").Click+=delegate{sessionSearch.Clear();sessionSearch.Focus();};
            Get<Button>("SessionToggle").Click+=delegate{sessionPaneHidden=!sessionPaneHidden;ResizeWorkspace();};
            window.SizeChanged+=delegate{ResizeWorkspace();};ResizeWorkspace();
            Get<Button>("TabMenu").Click+=delegate{
                var menu=new ContextMenu{PlacementTarget=Get<Button>("TabMenu"),Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom};
                menu.Items.Add(ActionItem("快速打开…",QuickOpen,"\uE721","Ctrl+Shift+P"));
                menu.Items.Add(ActionItem("会话工作区…",WorkspaceSets,"\uE8B7","Ctrl+Shift+O"));AddLine(menu);
                foreach(var item in tabs){
                    var dest=item;
                    var choice=new MenuItem{Header=new TextBlock{Text=item.Caption()},IsChecked=tab==item};
                    choice.Click+=delegate{SelectTab(dest);};menu.Items.Add(choice);
                }
                menu.IsOpen=true;
            };
            sessionSearch.TextChanged+=delegate{RenderSessions();};
            tabScroll.PreviewMouseWheel+=delegate(object sender,MouseWheelEventArgs e){
                tabScroll.ScrollToHorizontalOffset(tabScroll.HorizontalOffset-e.Delta);e.Handled=true;
            };
            Ports.SelectionChanged+=delegate{if(!bindingSession && Ports.SelectedIndex>0 && tab.receiver==null){CaptureProfile();RenderSessions();}};
            Baud.AddHandler(TextBox.TextChangedEvent,new TextChangedEventHandler(delegate{
                if(!bindingSession && tab.receiver==null){CaptureProfile();RenderSessions();}
            }));
            window.PreviewKeyDown+=delegate(object sender,KeyEventArgs e){
                if((Keyboard.Modifiers&ModifierKeys.Control)==0 || exiting)return;
                if(e.Key==Key.T){if(!e.IsRepeat)NewMenu(Get<Button>("NewSession"));e.Handled=true;}
                else if(e.Key==Key.W){if(!e.IsRepeat)CloseTab(tab);e.Handled=true;}
                else if(e.Key==Key.Tab){int dir=(Keyboard.Modifiers&ModifierKeys.Shift)==0?1:-1;SelectTab(tabs[(tabs.IndexOf(tab)+dir+tabs.Count)%tabs.Count]);e.Handled=true;}
            };
            SetupTools();RenderSessions();
        }
        void ResizeWorkspace(){
            double w=window.ActualWidth>0?window.ActualWidth:window.Width;
            Get<TextBlock>("ProductName").Visibility=Show(w>=1240);
            Get<Button>("SSH").Visibility=Show(w>=1100);
            Get<TextBlock>("DayText").Visibility=Get<TextBlock>("NightText").Visibility=Show(w>=1440);
            Get<TextBlock>("OpenText").Visibility=Get<TextBlock>("ExportText").Visibility=Show(w>=1360);
            Get<TextBlock>("ToolsTitle").Visibility=Get<TextBlock>("SettingsText").Visibility=Show(w>=1150);
            Get<TextBlock>("ComposeText").Visibility=Show(w>=1190 || batchStop!=null);
            Get<Button>("Peer").Width=w<1120?196:228;
            Get<TextBlock>("PauseText").Visibility=Show(w>=1160);
            Get<TextBlock>("Status").MaxWidth=w<1160?95:w<1270?139:205;
            Ports.Width=w<1120?111:127;
            var pane=Get<Border>("SessionPane");
            pane.Width=w<1040?150:w<1100?162:w<1240?181:204;
            pane.Visibility=Show(!focusMode && !sessionPaneHidden && w>=1016);
        }
        bool CanChangeTab(){
            if(exiting)return false;
            if(busy){Alert("正在读取文件，按 Esc 可取消读取。");return false;}
            return true;
        }
        void NewSession(){
            if(!CanChangeTab())return;
            SaveCurrentView();
            var basis=tab.Remote?tabs.FirstOrDefault(x=>!x.Remote):tab;
            var p=basis==null?new SessionProfile{Folder=folder}:basis.profile.Copy();
            p.Name="";p.Port="";p.Favorite=false;p.Category="";p.Dtr=p.Rts=p.AskPort=false;p.Badge=0;
            int nextBaudCheck;
            if(!int.TryParse(p.Baud,out nextBaudCheck) || nextBaudCheck<1)p.Baud="115200";
            var next=new SerialTab{profile=p,number=++nextTab,wrap=tab.wrap,font=tab.font,showTime=tab.showTime};
            tabs.Add(next);sessionSearch.Clear();SelectTab(next);
            Ports.Focus();
        }
        void OpenProfile(SessionProfile p){
            if(!CanChangeTab())return;
            var next=tabs.FirstOrDefault(x=>x.savedAs==p);
            if(next==null){
                next=TabFor(p.Copy());next.savedAs=p;
                tabs.Add(next);
            }
            SelectTab(next);
        }
        void SelectTab(SerialTab next){
            if(next==tab || !tabs.Contains(next) || !CanChangeTab())return;
            DiscardClipboard(tab);CancelCommandClick();typing.Stop();SaveCurrentView();
            tab=next;tab.unread=false;tab.alertText="";RestoreCurrentView();RenderSessions();ActivateTerminal(tab);
        }
        bool SaveProfile(SerialTab s,bool ask){
            if(s==tab)CaptureProfile();
            if(s.offline!=null || s.demoMode || !s.profile.Valid()){
                if(ask)Alert(s.Remote?"此任务无法保存为会话。":"请先选择串口并填写有效波特率，再保存会话。");
                return false;
            }
            if(ask && !RenameProfile(s.profile))return false;
            // Commit a snapshot, so partially typed settings never corrupt an existing profile.
            var prior=s.savedAs;
            int index=prior==null?-1:saved.IndexOf(prior);
            var stored=s.profile.Copy();
            if(index>=0)saved[index]=stored;else saved.Add(stored);
            bool ok=WriteProfiles(stored);
            if(ok)s.savedAs=stored;
            else if(index>=0)saved[index]=prior;else saved.Remove(stored);
            RenderSessions();return ok;
        }
        bool RenameProfile(SessionProfile p){
            var dlg=new Window{Owner=window,Title="会话名称",WindowStartupLocation=WindowStartupLocation.CenterOwner,
                Width=380,SizeToContent=SizeToContent.Height,ResizeMode=ResizeMode.NoResize,ShowInTaskbar=false,FontFamily=window.FontFamily,FontSize=13};
            dlg.Background=Tone("Panel");dlg.Foreground=Tone("Ink");
            var panel=new StackPanel{Margin=new Thickness(20,7,20,18)};
            var name=Field(panel,"名称（留空时使用连接信息）",p.Name??"",64);
            var badge=Pick(panel,"会话图标",p.Badge,badgeNames);
            var ask=p.Target==null?Flag(panel,"每次连接时选择 COM 口",p.AskPort):null;
            var save=new Button{Style=(Style)window.FindResource(typeof(Button)),Content="保存",IsDefault=true,Background=Brush("#008A80"),Foreground=Brush("White"),Margin=new Thickness(0,16,0,0),HorizontalAlignment=HorizontalAlignment.Right,Width=82,Height=34};
            save.Click+=delegate{dlg.DialogResult=true;};
            panel.Children.Add(save);dlg.Content=panel;
            dlg.Loaded+=delegate{name.Focus();name.SelectAll();};
            dlg.PreviewKeyDown+=delegate(object sender,KeyEventArgs e){if(e.Key==Key.Escape)dlg.Close();};
            if(dlg.ShowDialog()!=true)return false;
            p.Name=name.Text.Trim();p.Badge=badge.SelectedIndex;if(ask!=null)p.AskPort=ask.IsChecked==true;return true;
        }

        string Dot(SerialTab s){
            return s==null?"Dot":s.problem?"Danger":s.closing || s.waiting || s.stopping?"Warn":s.unread?"Warn":s.Running?"Light":"Dot";
        }
        string Tip(SessionProfile p,SerialTab s){
            string desc=s!=null && s.offline!=null?s.offline.Path:p.Target!=null?p.Target.Kind+"   "+p.Target.Caption():string.IsNullOrWhiteSpace(p.Port)?"尚未指定串口":p.Port+"  ·  "+p.Baud;
            return desc+(s!=null && s.alertText!=""?"\n"+s.alertText:"")+(s==null?"\n点击打开会话":"\n"+s.status)+(s!=null && s.capturePath!=null?"\n"+s.capturePath:"");
        }
        void AttachSessionMenu(Border item,SessionProfile p,SerialTab s){
            // Instantiating every submenu on each redraw is costly with many tabs.
            item.ContextMenu=new ContextMenu();
            item.ContextMenuOpening+=delegate{
                var menu=item.ContextMenu;
                menu.Items.Clear();
                PopulateSessionMenu(menu,p,s);
            };
        }
        void PopulateSessionMenu(ContextMenu menu,SessionProfile p,SerialTab s){
            SessionActions(menu,p,s);
            if(s!=null){
                menu.Items.Add(ActionItem("保存会话",delegate{SaveProfile(s,true);},"","",!s.demoMode&&s.offline==null&&(!s.Remote||s.profile.Target.Kind!="SCP")));
                menu.Items.Add(ActionItem("关闭标签",delegate{CloseTab(s);},"","Ctrl+W",!s.closing));
            }else{
                menu.Items.Add(ActionItem("打开会话",delegate{OpenProfile(p);}));
                menu.Items.Add(ActionItem("重命名",delegate{if(RenameProfile(p)){WriteProfiles(p);RenderSessions();}}));
            }
            var stored=s==null?p:s.savedAs;
            if(stored!=null && saved.Contains(stored)){
                menu.Items.Add(new Separator());
                menu.Items.Add(ActionItem("移除保存的配置",delegate{
                    if(!Confirm("移除「"+stored.Label()+"」的会话配置？已保存的日志文件不受影响。"))return;
                    int i=saved.IndexOf(stored);if(i<0)return;
                    saved.RemoveAt(i);
                    if(!WriteProfiles(stored))saved.Insert(i,stored);
                    else if(s!=null)s.savedAs=null;
                    RenderSessions();
                }));
            }
        }
        void AddSessionRow(SessionProfile p,SerialTab s){
            string name=s==null?p.Label():s.Caption();
            bool chosen=s==tab;
            var holder=new DockPanel{LastChildFill=true};
            var light=new System.Windows.Shapes.Ellipse{Fill=Tone(Dot(s)),Width=7,Height=7,Margin=new Thickness(1,0,9,0)};
            DockPanel.SetDock(light,Dock.Right);light.Margin=new Thickness(5,0,9,0);holder.Children.Add(light);
            var icon=new System.Windows.Shapes.Path{Data=Geometry.Parse("M1 1 H15 Q16 1 16 2 L14.5 10 Q14.3 11 13 11 H3 Q1.5 11 1.5 10 L0 2 Q0 1 1 1 Z M3 4 H4 M6 4 H7 M9 4 H10 M12 4 H13 M4.5 7.5 H5.5 M7.5 7.5 H8.5 M10.5 7.5 H11.5"),
                Stroke=Tone(chosen?"Accent":"Muted"),StrokeThickness=1.35,StrokeLineJoin=PenLineJoin.Round,Margin=new Thickness(3,0,10,0),VerticalAlignment=VerticalAlignment.Center};
            if(p.Target==null && p.Badge==0)holder.Children.Add(icon);
            else holder.Children.Add(BadgeBlock(p,chosen,false));
            if(p.Favorite)holder.Children.Add(new TextBlock{Text="★",FontSize=12,Foreground=Tone("Warn"),VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,4,0)});
            var text=new TextBlock{Text=name,VerticalAlignment=VerticalAlignment.Center,TextTrimming=TextTrimming.CharacterEllipsis,FontWeight=chosen?FontWeights.SemiBold:FontWeights.Normal,Foreground=Tone(chosen?"Accent":"Text")};
            holder.Children.Add(text);
            var item=new Border{Background=chosen?Tone("Chip"):Brush("Transparent"),CornerRadius=new CornerRadius(5),Padding=new Thickness(8,0,4,0),
                Height=36,Margin=new Thickness(0,1,2,1),Cursor=Cursors.Hand,Child=holder,ToolTip=Tip(p,s),Tag=p};
            item.MouseEnter+=delegate{if(!chosen)item.Background=Tone("Hover");};
            item.MouseLeave+=delegate{if(!chosen)item.Background=Brush("Transparent");};
            item.MouseLeftButtonUp+=delegate(object sender,MouseButtonEventArgs e){
                e.Handled=true;
                if(s==null)OpenProfile(p);else SelectTab(s);
            };
            AttachSessionMenu(item,p,s);
            sessionList.Children.Add(item);
        }
        void RenderSessions(){
            if(tabBar==null)return;
            var filterText=sessionSearch.Text.Trim();
            Get<TextBlock>("SessionsHint").Visibility=Show(filterText.Length==0);
            Get<Button>("ClearSessionsSearch").Visibility=Show(filterText.Length!=0);
            sessionList.Children.Clear();tabBar.Children.Clear();
            int listed=tabs.Count;
            double left=0,right=0;
            foreach(var s in tabs){
                var target=s;
                var p=s.profile;
                string name=s.Caption();
                if(ProfileMatches(p,name,filterText))AddSessionRow(p,s);
                bool chosen=s==tab;
                var strip=new DockPanel();
                var close=new Button{Style=(Style)window.FindResource("Dark"),Content="×",Padding=new Thickness(3,0,3,0),Width=25,
                    FontSize=16,MinHeight=22,Height=25,ToolTip="关闭此标签",IsEnabled=!s.closing,VerticalAlignment=VerticalAlignment.Center};
                close.Click+=delegate{CloseTab(target);};
                DockPanel.SetDock(close,Dock.Right);strip.Children.Add(close);
                strip.Children.Add(new System.Windows.Shapes.Ellipse{Width=7,Height=7,Fill=Tone(Dot(s)),Margin=new Thickness(10,0,8,0)});
                if(p.Badge>0)strip.Children.Add(BadgeBlock(p,chosen,true));
                strip.Children.Add(new TextBlock{Text=name,Margin=new Thickness(0,0,5,0),VerticalAlignment=VerticalAlignment.Center,
                    TextTrimming=TextTrimming.CharacterEllipsis,Foreground=Tone(chosen?"Ink":"Muted"),FontSize=13,FontWeight=chosen?FontWeights.SemiBold:FontWeights.Normal});
                var item=new Border{Child=strip,Background=chosen?Tone("Panel"):Brush("Transparent"),Width=152,Cursor=Cursors.Hand,ToolTip=Tip(p,s),
                    BorderBrush=chosen?Tone("Strong"):Brush("Transparent"),BorderThickness=new Thickness(0,0,0,2),CornerRadius=new CornerRadius(6,6,0,0),Margin=new Thickness(0,4,1,0),Tag=s};
                item.MouseEnter+=delegate{if(!chosen)item.Background=Tone("Hover");};
                item.MouseLeave+=delegate{if(!chosen)item.Background=Brush("Transparent");};
                item.MouseLeftButtonUp+=delegate(object sender,MouseButtonEventArgs e){e.Handled=true;SelectTab(target);};
                AttachSessionMenu(item,p,s);
                if(chosen){left=tabBar.Children.Count*153;right=left+152;}
                WireTabDrag(item,s);tabBar.Children.Add(item);
            }
            string currentGroup=null;
            if(saved.Any(p=>!tabs.Any(t=>t.savedAs==p)) && sessionList.Children.Count>0)sessionList.Children.Add(new Border{Height=1,Margin=new Thickness(7,7,7,5),Background=Tone("Line")});
            foreach(var p in saved.OrderByDescending(p=>p.Favorite).ThenBy(p=>p.Category??"").ThenBy(p=>p.Label())){
                if(tabs.Any(s=>s.savedAs==p))continue;
                listed++;
                if(!ProfileMatches(p,p.Label(),filterText))continue;
                string category=p.Favorite?"收藏":string.IsNullOrEmpty(p.Category)?"已保存":p.Category;
                if(currentGroup!=category){sessionList.Children.Add(new TextBlock{Text=category,TextTrimming=TextTrimming.CharacterEllipsis,FontSize=12,Foreground=Tone("Hint"),Margin=new Thickness(11,9,4,5)});currentGroup=category;}
                AddSessionRow(p,null);
            }
            Get<TextBlock>("SessionCount").Text=listed.ToString();
            Get<TextBlock>("LiveCount").Text="接收中 "+tabs.Count(s=>s.Running && !s.waiting&&!s.stopping);
            Get<Button>("SaveSession").IsEnabled=!tab.demoMode && tab.offline==null && (!tab.Remote || tab.profile.Target.Kind!="SCP");
            RefreshLayoutIfChanged();
            if(sessionList.Children.Count==0)sessionList.Children.Add(new TextBlock{Text="未找到会话",Margin=new Thickness(11,12,0,0),Foreground=Tone("Muted")});
            window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(delegate{
                if(left<tabScroll.HorizontalOffset)tabScroll.ScrollToHorizontalOffset(left);
                else if(right>tabScroll.HorizontalOffset+tabScroll.ViewportWidth)tabScroll.ScrollToHorizontalOffset(Math.Max(0,right-tabScroll.ViewportWidth));
            }));
        }
        void CloseTab(SerialTab s){
            if(!CanChangeTab() || s.closing || !tabs.Contains(s))return;
            if(s==tab)SaveCurrentView();
            if(s.unsaved || (s.Running && !s.demoMode)){
                string msg=s.unsaved?"该会话有未保存的数据。关闭后将丢失这些内容。":"关闭标签将断开当前连接或结束终端并完成日志写入。";
                if(!Confirm("关闭「"+s.Caption()+"」？\n"+msg))return;
            }
            s.closing=true;
            if(s.Running){StopSession(s);return;}
            FinishClose(s);
        }
        void FinishClose(SerialTab s){
            int pos=tabs.IndexOf(s);if(pos<0)return;
            if(captureCommands==s)captureCommands=null;
            DisposeSurface(s);restoredOrder.Remove(s);tabs.RemoveAt(pos);
            if(tabs.Count==0){
                var p=s.Remote?new SessionProfile{Folder=folder}:s.profile.Copy();p.Port="";p.Name="";p.Category="";p.Favorite=false;p.Dtr=p.Rts=false;
                tabs.Add(new SerialTab{profile=p,number=++nextTab,font=s.font,wrap=s.wrap,showTime=s.showTime});
            }
            if(tab==s){
                CancelCommandClick();typing.Stop();
                tab=tabs[Math.Min(pos,tabs.Count-1)];tab.unread=false;RestoreCurrentView();ActivateTerminal(tab);
            }
            RenderSessions();
        }
        void RenderStatus(SerialTab s){
            if(tab!=s)return;
            SetStatus(s.status,s.statusKind);SourceTitle.Text=s.source;
            Bytes.Text=s.bytes;Rate.Text=s.rate;Disk.Text=s.disk;Disk.ToolTip=s.capturePath;Elapsed.Text=s.elapsed;
        }
        void StopSession(SerialTab s){
            if(s.Remote){StopTerminal(s);return;}
            if(s.receiver==null || s.stopping)return;
            s.stopping=true;s.receiver.Stop();s.status="正在关闭";s.statusKind=2;
            if(s==tab){RenderStatus(s);UpdateEnabled();}
            RenderSessions();
        }
        void PollSession(SerialTab s){
            var b=s.receiver.Take();
            if(!string.IsNullOrEmpty(b.Terminal) && s.surface!=null)s.surface.Write(b.Terminal);
            bool redraw=false;
            if(b.FileStatus!=null || b.FileResult!=null){
                s.terminalMessage=b.FileStatus??b.FileResult;
                if(b.FileResult!=null)redraw=true;
            }
            if(s.waiting && b.Status!=null){
                if(s==tab)Reset();else s.ClearData();
                s.preview=s.receiver.Preview;
                s.demoMode=s.active.Port=="DEMO";
                s.waiting=false;
                s.status=s.demoMode?"模拟接收":s.active.Port+"  ·  "+s.active.Baud;s.statusKind=1;s.follow=true;
                s.uptime.Restart();s.lastRateMs=s.lastBytes=0;
                if(s==tab){
                    Format.Text=modeNames[s.active.Mode];Follow.IsChecked=true;
                    SetConfig(false);UpdateEnabled();
                }
                if(!s.demoMode)SaveProfile(s,false);
                redraw=true;
            }
            if(!s.waiting){
                s.capturePath=b.Path;
                s.disk=s.demoMode?"模拟":b.Path==null?"未写入文件":s.active.SaveTx?"收发记录中":"仅记录接收";
                if(b.TxBytes>0)s.disk+="   TX "+Size(b.TxBytes);
                s.serialErrors=b.SerialErrors;
                if(s.serialErrors>0)s.disk="串口异常 "+b.LastSerialError;
                long ms=s.uptime.ElapsedMilliseconds;
                if(ms-s.lastRateMs>=1000){
                    s.rate=Size((b.Bytes-s.lastBytes)*1000/Math.Max(1,ms-s.lastRateMs))+"/s";
                    s.lastRateMs=ms;s.lastBytes=b.Bytes;
                }
                s.totalLines=b.Total;s.txBytes=b.TxBytes;
                CheckRules(s,b.Rows);
                if(!s.demoMode && !s.active.Save && (b.Bytes>0||b.TxBytes>0))s.unsaved=true;
                s.bytes=Size(b.Bytes);
                s.elapsed=((int)s.uptime.Elapsed.TotalHours).ToString("D2")+s.uptime.Elapsed.ToString(@"\:mm\:ss");
                if(s==tab){
                    if(b.Rows.Count>0 || b.Tail!=s.tail)Append(b);
                }else{
                    foreach(var row in b.Rows)s.all.Append(row);
                    s.tail=b.Tail;
                }
            }
            if(b.Done){
                s.receiver=null;s.stopping=false;if(s.surface!=null)s.surface.Post("active","0");s.problem=b.Error!=null;
                if(!s.waiting){
                    s.uptime.Stop();s.rate="0 B/s";
                    if(s.snapshot!=null){s.snapshot=null;if(tab==s)Rebuild();}
                    s.disk=s.problem?"记录中断":s.demoMode?"模拟结束":s.capturePath==null?"未写入文件":"已保存";
                }
                s.waiting=false;
                s.status=s.problem?"连接异常":"已停止";s.statusKind=s.problem?3:0;
                redraw=true;
            }
            if(s==tab){
                RenderStatus(s);
                if(redraw)UpdateEnabled();
                UpdateStats();
            }
            if(redraw)RenderSessions();
            if(b.TxError!=null)s.writeFailures++;
            if(b.TxError!=null)Alert(s.Caption()+" 发送未完成，请核对设备状态。\n"+b.TxError);
            if(b.Error!=null && b.Done)Alert(s.Caption()+" 串口或日志文件操作未完成。\n"+b.Error+"\n请检查端口占用、参数和目录权限。");
            if(b.Done && s.closing && !exiting)FinishClose(s);
            else if(b.Done)ReopenWhenStopped(s);
        }
        void Tick(){
            if(polling)return;
            polling=true;
            try{
                foreach(var s in tabs.ToArray()){
                    if(s.channel!=null)PollTerminal(s);else if(s.receiver!=null)PollSession(s);
                }
                PaintTiles();
                if(!tabs.Any(x=>x.Running)){
                    timer.Stop();
                    if(exiting && !exporting)window.Close();
                }
            }finally{polling=false;}
        }
        void Closing(object sender,CancelEventArgs e){
            if(!exiting){
                var open=tabs.Where(x=>x.Running && !x.demoMode).Count();
                var dirty=tabs.Count(x=>x.unsaved);
                if((open>0 || dirty>0) && !Confirm("退出将停止 "+open+" 个串口或终端。"+(dirty>0?"\n有 "+dirty+" 个会话含未保存数据。":"")+"\n确定退出所有会话吗？")){e.Cancel=true;return;}
                SaveCurrentView();if(!tab.Remote)SaveSettings();SavePreferences();ShutdownTools();
                exiting=true;
                if(loading!=null)loading.Cancel();
            }
            if(tabs.Any(x=>x.Running) || exporting){
                foreach(var s in tabs.ToArray())StopSession(s);
                e.Cancel=exporting || tabs.Any(x=>x.Running);
                if(e.Cancel && tabs.Any(x=>x.Running))timer.Start();
            }
        }
    }
}
