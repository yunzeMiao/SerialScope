using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace SerialScope {
    internal sealed partial class ConsoleWindow {
        SerialTab TabFor(SessionProfile p){
            bool remote=p.Target!=null;
            if(string.IsNullOrEmpty(p.Folder))p.Folder=folder;
            return new SerialTab{profile=p,number=++nextTab,font=Log.FontSize,showTime=ShowTime.IsChecked==true,
                wrap=Wrap.IsChecked==true,ending=remote?2:0,source=remote?p.Target.Kind+" 终端":"串口日志",
                disk=remote?"未记录":"待接收",status=remote?"未启动":"未连接"};
        }
        SerialTab NewEndpoint(Endpoint endpoint,string name,bool save,bool connect,TransferSpec transfer=null){
            if(!CanChangeTab())return null;
            var p=new SessionProfile{Target=endpoint.Copy(),Folder=folder,Save=false,SaveTx=false,Name=name??"",Category=endpoint.Group};
            var s=TabFor(p);
            tabs.Add(s);sessionSearch.Clear();SelectTab(s);
            if(save && endpoint.Kind!="SCP")SaveProfile(s,false);
            if(connect)LaunchTerminal(s,transfer);
            return s;
        }
        void ConnectTab(SerialTab s){
            if(!CanChangeTab() || s.closing)return;
            if(s.Running){StopSession(s);return;}
            if(s!=tab)SelectTab(s);
            if(s.Remote)LaunchTerminal(s);else Start(false);
        }
        void ActivateTerminal(SerialTab s){
            window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(delegate{
                if(s==tab && s.surface!=null && s.vt)s.surface.Activate();
            }));
        }
        void DisposeSurface(SerialTab s){
            s.generation++;
            if(s.surface!=null){
                var old=s.surface;s.surface=null;
                Get<Grid>("TermHost").Children.Remove(old.Browser);old.Dispose();
            }
        }
        async Task EnsureSurface(SerialTab s){
            if(s.surface==null){
                var current=new TerminalSurface(home,dark);
                s.surface=current;
                current.Event=(kind,data)=>TerminalEvent(s,kind,data);
                Get<Grid>("TermHost").Children.Add(current.Browser);
            }
            if(s==tab)TerminalControls();
            await s.surface.Load();
            if(s.surface==null || s.surface.Disposed)return;
            ApplyTerminalTheme(s);ActivateTerminal(s);
        }
        void ApplyTerminalTheme(SerialTab s){
            if(s.surface==null || !s.surface.Ready)return;
            s.surface.Json("theme",new{night=dark,font=(int)(s==tab?Log.FontSize:s.font),blink=preferences.Blink,
                cursor=preferences.Cursor,lines=preferences.LineHeight,family=preferences.Family,cjk=preferences.Cjk,clip=preferences.DesktopClipboard,osc=preferences.ReviewOsc,bindings=TerminalBindings(),words=preferences.Delimiters,inset=preferences.Inset,palette=ActiveLook(),buffer=preferences.Buffer,cols=preferences.Columns});
        }
        async void LaunchTerminal(SerialTab s,TransferSpec transfer=null){
            if(s.Running || exiting || !tabs.Contains(s) || !s.Remote)return;
            var e=s.profile.Target;
            if(e.Kind=="SCP" && transfer==null){CopyFileDialog(s);return;}
            if(e.Plain && !Confirm(e.Kind+" 为明文协议，用户名、口令和内容可能被读取。仅在受信任的环境中使用。\n连接 "+e.Caption()+" 吗？"))return;
            if(e.Kind=="RDP"){
                try{
                    var rdp=CommandPlan.Make(e);
                    Process.Start(new ProcessStartInfo(rdp.File,rdp.Args[0]){UseShellExecute=false});
                    s.status="外部窗口";s.terminalMessage="已交给 Windows 远程桌面，凭据在系统窗口中输入。";
                    if(tab==s){RenderStatus(s);UpdateStats();}
                }catch(Exception ex){Alert(ex.Message);}
                return;
            }
            int version=++s.generation;
            s.initializing=true;s.waiting=true;s.stopping=false;s.problem=false;s.vt=true;
            s.terminalMessage="正在准备终端…";s.status="准备中";s.statusKind=2;
            if(s==tab){UpdateEnabled();UpdateStats();RenderStatus(s);}
            RenderSessions();
            try{
                var session=e.Copy();
                CommandPlan plan=session.Kind=="Telnet"||session.Kind=="Rlogin"?null:CommandPlan.Make(session,transfer);
                await EnsureSurface(s);
                if(s.generation!=version || !tabs.Contains(s) || exiting || s.stopping || s.surface==null)return;
                s.surface.Reset();s.surface.Post("active","1");
                s.ClearData();s.history.Clear();s.cursor=0;s.draft=null;
                s.source=e.Kind=="隧道"?"SSH 转发":e.Kind+" 终端";s.status="启动中";s.statusKind=2;
                s.disk="未记录";s.follow=true;s.vtHits="";
                s.terminalMessage=e.Kind=="SSH" || e.Kind=="SFTP"?"请在终端核对主机指纹并登录。密码请直接在终端提示处输入。":
                    e.Kind=="FTP"?"FTP 明文连接。请在提示符输入 user 和用户名。":
                    e.Kind=="隧道"?"独立转发进程，登录完成后终端可以保持空白。断开将停止本次转发。":"";
                s.channel=new TerminalChannel(session,plan,s.profile.Mode);
                s.channel.Resize(s.vtColumns,s.vtRows);
                if(s.profile.Save)s.channel.AutoRecord(s.profile.Folder,s.profile.SaveTx);
                s.initializing=false;
                if(s==tab){
                    Search.Clear();typing.Stop();Only.IsChecked=false;Follow.IsChecked=true;
                    query="";filter=false;SetAppearance();Rebuild();RenderStatus(s);UpdateEnabled();UpdateStats();
                }
                s.channel.Start();timer.Start();ActivateTerminal(s);
            }catch(Exception ex){
                if(s.generation!=version || !tabs.Contains(s))return;
                s.initializing=s.waiting=s.stopping=false;s.channel=null;s.problem=true;s.status="启动失败";s.statusKind=3;
                s.terminalMessage=ex.GetBaseException().Message;s.vt=false;DisposeSurface(s);
                if(tab==s){UpdateEnabled();UpdateStats();RenderStatus(s);}
                RenderSessions();
                if(!exiting)Alert("无法启动 "+e.Kind+"。\n"+s.terminalMessage+"\n请检查系统组件和 Microsoft Edge WebView2 运行时。");
            }
        }
        void StopTerminal(SerialTab s){
            if(s.initializing){
                s.initializing=s.waiting=s.stopping=false;s.vt=false;
                s.terminalMessage="";s.status="已取消";s.statusKind=0;
                DisposeSurface(s);
                if(s.closing && !exiting)FinishClose(s);
                else if(s==tab){RenderStatus(s);UpdateEnabled();UpdateStats();}
                RenderSessions();return;
            }
            if(s.channel==null || s.stopping)return;
            s.stopping=true;s.status="正在断开";s.statusKind=2;
            s.channel.Stop();if(s.surface!=null)s.surface.Post("active","0");
            if(s==tab){UpdateEnabled();RenderStatus(s);}RenderSessions();
        }
        void PollTerminal(SerialTab s){
            var channel=s.channel;var b=channel.Take();var target=s.profile.Target;
            bool redraw=false;
            if(s.waiting && b.Ready){
                s.waiting=false;s.statusKind=1;
                s.status=target.IsLocal?"运行中":target.Kind=="SCP"?"传输进程":target.Kind=="隧道"?"转发进程":"终端就绪";
                s.lastRateMs=s.lastBytes=0;redraw=true;
            }
            if(s.surface!=null && b.Text.Length!=0)s.surface.Write(b.Text);
            if(b.Skipped)s.terminalMessage="显示缓存已满，部分终端画面跳过。";
            if(target.Kind=="SFTP" && b.Text.Contains("sftp>"))s.terminalMessage="SFTP 已就绪。使用「传输」浏览目录或选择上传、下载。";
            if(target.Kind=="SSH" && s.totalLines>10 && s.terminalMessage.StartsWith("请在终端"))s.terminalMessage="";
            if(b.Rows.Count>0)s.totalLines=b.Rows[b.Rows.Count-1].Number;
            if(s==tab){
                if(b.Rows.Count>0 || (b.Tail==null)!=(s.tail==null) || (b.Tail!=null && b.Tail.Message!=s.tail.Message))
                    Append(new Batch{Rows=b.Rows,Tail=b.Tail});
            }else{
                foreach(var row in b.Rows)s.all.Append(row);
                s.tail=b.Tail;
            }
            CheckRules(s,b.Rows);
            long ms=channel.Uptime.ElapsedMilliseconds;
            if(ms-s.lastRateMs>=1000){
                s.rate=Size((b.Bytes-s.lastBytes)*1000/Math.Max(1,ms-s.lastRateMs))+"/s";
                s.lastRateMs=ms;s.lastBytes=b.Bytes;
            }
            s.elapsed=((int)channel.Uptime.Elapsed.TotalHours).ToString("D2")+channel.Uptime.Elapsed.ToString(@"\:mm\:ss");
            s.bytes=Size(b.Bytes);s.txBytes=b.Sent;s.capturePath=b.Path;
            s.disk=(b.Recording?"记录中":b.Path==null?"未记录":"已保存")+"   TX "+Size(b.Sent);
            if(b.Done){
                DiscardClipboard(s);
                bool stopped=s.stopping;
                s.problem=!stopped && (b.Exit!=0 || b.Error!=null);
                s.waiting=s.stopping=false;s.channel=null;redraw=true;
                s.status=s.problem?"连接结束 ("+b.Exit+")":stopped?"已断开":target.Kind=="SCP"?"传输完成":"已退出";s.statusKind=s.problem?3:0;
                s.terminalMessage=b.Error??(s.problem?"终端返回非零退出码，请查看上方输出。":target.Kind=="SCP"&&!stopped?"文件传输完成。":"终端已结束，可重新连接。");
                if(s.snapshot!=null){s.snapshot=null;if(s==tab)Rebuild();}
                if(s.surface!=null){s.surface.Paused=false;s.surface.Pump();s.surface.Post("active","0");}
                s.rate="0 B/s";
            }
            if(b.LogError!=null){s.terminalMessage="日志写入异常。"+b.LogError;redraw=true;}
            if(s==tab){RenderStatus(s);if(redraw)UpdateEnabled();UpdateStats();}
            if(redraw)RenderSessions();
            if(b.Done && s.closing && !exiting)FinishClose(s);
            else if(b.Done)ReopenWhenStopped(s);
        }
        void TerminalControls(){
            bool net=tab.Remote,vt=tab.vt;
            var e=tab.profile.Target;
            Ports.Visibility=Baud.Visibility=Show(!net);
            var peer=Get<Button>("Peer");peer.Visibility=Show(net);
            if(net){
                Get<TextBlock>("Protocol").Text=e.Kind;
                Get<TextBlock>("PeerText").Text=e.IsLocal?"本机":e.Caption();
                peer.ToolTip=e.Caption()+"   ·   连接属性";
                ConnectText.Text=tab.stopping?"断开中":tab.Running?(e.IsLocal?"结束":"断开"):(e.IsLocal?"启动":e.Kind=="SCP"?"选择文件":"连接");
                send.ToolTip="发送至当前终端。输入密码时请直接在上方终端操作。";
                Get<TextBlock>("InputHint").Text="输入命令，回车发送";
                Format.Text=e.Kind;
            }else Get<TextBlock>("InputHint").Text="输入指令，回车发送   ·   ↑ ↓ 历史";
            Get<Button>("Settings").ToolTip=net?"会话属性":"串口参数及日志保存设置";
            Get<Grid>("TermHost").Visibility=Show(vt);
            Log.Visibility=Show(!vt);
            if(vt)Empty.Visibility=Visibility.Collapsed;
            foreach(var s in tabs)if(s.surface!=null)s.surface.Browser.Visibility=Show(s==tab && vt);
            var mode=Get<Button>("SwitchVT");
            mode.Visibility=Show(tab.offline==null && (!net || tab.surface!=null) && (net || tab.Running || tab.surface!=null));
            mode.Content=vt?"文本日志":"交互终端";mode.IsEnabled=!tab.initializing && !tab.waiting;
            var record=Get<Button>("Record");record.Visibility=Show(net && tab.Running);
            record.IsEnabled=tab.CanSend;record.Content=tab.channel!=null && tab.channel.Recording?"停止记录":"记录";
            record.Foreground=Tone(tab.channel!=null && tab.channel.Recording?"Danger":"Text");
            Get<Button>("FileActions").Visibility=Show((net && e.IsSecureShell && (e.Kind=="SFTP"||e.Kind=="SSH")) || (!net && tab.receiver!=null && !tab.demoMode && !tab.waiting));
            Get<Button>("FileActions").Content=tab.receiver!=null && tab.receiver.Transferring?"停止传输":"传输";
            Only.Visibility=ShowTime.Visibility=Wrap.Visibility=Follow.Visibility=Show(!vt);
            SearchHint.Text=vt?"查找终端   Ctrl+Shift+F":"查找日志   Ctrl+F";
            if(net && !vt && tab.all.Count==0 && !tab.Running){
                EmptyTitle.Text=e.Kind+"   "+e.Caption();EmptyHint.Text="点上方连接或启动按钮，进入交互终端。";
            }
        }
        void VtFind(int direction){
            query=Search.Text;
            if(tab.surface!=null)tab.surface.Json("find",new{text=query,dir=direction,sensitive=tab.matchCase,whole=tab.wholeWord});
            UpdateHits();
        }
        async void ToggleTerminal(){
            var s=tab;
            if(s.initializing || s.offline!=null || s.waiting)return;
            if(!s.vt && s.surface==null && !s.Remote){
                if(s.receiver==null)return;
                if(s.active.Mode==3){Alert("HEX 模式显示原始字节。使用交互终端请先选择文本接收格式。");return;}
                
                try{
                    s.vt=true;
                    await EnsureSurface(s);
                    if(s.surface==null || s.receiver==null){s.vt=false;if(s==tab)UpdateEnabled();return;}
                    s.surface.Write(string.Join("\r\n",s.all.Skip(Math.Max(0,s.all.Count-150)).Select(x=>x.Message))+(s.all.Count==0?"":"\r\n")+(s.tail==null?"":s.tail.Message));
                    s.surface.Post("active","1");s.receiver.TerminalEnabled=true;
                }catch(Exception ex){s.vt=false;DisposeSurface(s);Alert("无法打开交互终端。\n"+ex.GetBaseException().Message);}
            }else s.vt=!s.vt;
            if(s!=tab)return;
            if(s.surface!=null){s.surface.Paused=s.snapshot!=null;s.surface.Pump();}
            typing.Stop();filter=false;Only.IsChecked=false;
            query=Search.Text;PreparePattern();
            s.source=s.vt?(s.Remote?s.profile.Target.Kind:"串口")+" 终端":s.Remote?"文本日志":"串口日志";
            SetAppearance();Rebuild();RenderStatus(s);UpdateEnabled();UpdateStats();
            if(query.Length!=0){if(s.vt)VtFind(1);else Find(1);}
            ActivateTerminal(s);
        }
        void TerminalRecord(){
            var c=tab.channel;if(c==null || !c.Connected)return;
            if(c.Recording){c.EndRecord();UpdateEnabled();}
            else TerminalLogSettings(true);
        }
        void TerminalLogSettings(bool start){
            var dest=tab;var channel=dest.channel;
            if(!dest.Remote || dest.profile.Target.Kind=="RDP")return;
            var p=dest.profile;
            var d=new ToolDialog(this,start?"开始记录终端":"终端日志设置",dest.Caption()+"    ·    记录终端文本输出。服务器回显和输出可能包含敏感信息。",565,690);
            var path=FileBox(d.Body,"日志目录",p.Folder,box=>{
                using(var picker=new System.Windows.Forms.FolderBrowserDialog()){
                    picker.Description="选择终端日志目录";picker.SelectedPath=box.Text;
                    if(picker.ShowDialog(new Owner(d.Dialog))==System.Windows.Forms.DialogResult.OK)box.Text=picker.SelectedPath;
                }
            });
            var saveTx=Flag(d.Body,"同时写入命令窗、快捷命令及脚本发送的 [TX] 行",p.SaveTx);
            var auto=Flag(d.Body,"下次连接此会话时自动记录（含登录阶段的输出）",p.Save);
            if(p.Target.Kind=="SCP")auto.Visibility=Visibility.Collapsed;
            Info(d.Body,"直接在交互终端中敲入的按键不会单独记录。请仅在终端的登录提示处输入密码。记录文件使用 UTF-8，按协议、主机和时间命名。");
            if(channel!=null && channel.Recording)Info(d.Body,"当前文件继续使用原设置。修改的目录和 [TX] 选项在下一次记录时生效。","Warn");
            var remember=Flag(d.Body,"同时更新左侧已保存的会话配置",false);
            remember.Visibility=Show(dest.savedAs!=null);
            d.Buttons(start?"开始记录":"应用",delegate{
                try{
                    var folderPath=path.Text.Trim();
                    if(!Path.IsPathRooted(folderPath) || folderPath.IndexOfAny(Path.GetInvalidPathChars())>=0)throw new IOException("请提供完整的日志目录路径。");
                    folderPath=Path.GetFullPath(folderPath);
                    if(start){
                        if(channel!=dest.channel || !channel.Connected)throw new IOException("终端已断开。");
                        dest.capturePath=channel.BeginRecord(folderPath,saveTx.IsChecked==true);
                    }
                    p.Folder=folderPath;p.Save=auto.IsChecked==true;p.SaveTx=saveTx.IsChecked==true;
                    if(dest==tab)SetFolder(p.Folder);
                    if(remember.IsChecked==true && dest.savedAs!=null)SaveProfile(dest,false);
                    d.Finish();
                }catch(Exception ex){d.Problem(ex.Message);}
            });
            d.Display();UpdateEnabled();
        }
        void TerminalEvent(SerialTab s,string kind,string data){
            if(!tabs.Contains(s) || s.surface==null || exiting)return;
            if(kind=="resize"){
                int w,h;string[] wh=data.Split(',');
                if(wh.Length==2 && int.TryParse(wh[0],out w) && int.TryParse(wh[1],out h) && w>=2 && h>=2 && w<=600 && h<=300){
                    s.vtColumns=w;s.vtRows=h;
                    if(s.channel!=null)s.channel.Resize(w,h);
                }
                return;
            }
            if(kind=="bell"){Signal(s,"终端响铃");return;}
            if(kind=="failure"){
                s.terminalMessage="终端显示中断，已切换至文本日志。";
                if(s.initializing){s.initializing=s.waiting=false;s.problem=true;s.status="终端启动失败";s.statusKind=3;}
                s.vt=false;DisposeSurface(s);if(s==tab){RenderStatus(s);UpdateEnabled();UpdateStats();}RenderSessions();return;
            }
            if(s!=tab || !s.vt)return;
            if(kind=="osc"){OfferClipboard(s,data);return;}
            if(kind=="binding"){
                int index;if(int.TryParse(data,out index) && index>=0 && index<9 && !string.IsNullOrEmpty(preferences.Shortcuts[index]))InvokeBinding(index);
                return;
            }
            if(kind=="hits"){s.vtHits=data;UpdateHits();return;}
            if(kind=="key"){
                switch(data){
                    case "quick":QuickOpen();break;
                    case "ssh":ConnectionDialog(new Endpoint());break;
                    case "workspace":WorkspaceSets();break;
                    case "compose":ComposeDialog();break;
                    case "find":Search.Focus();Search.SelectAll();break;
                    case "findprev":Find(-1);break;case "findnext":Find(1);break;
                    case "full":ToggleFocus();break;
                    case "plus":Font(1);break;case "minus":Font(-1);break;
                    case "new":NewMenu(Get<Button>("NewSession"));break;
                    case "close":CloseTab(s);break;
                    case "next":case "prev":SelectTab(tabs[(tabs.IndexOf(s)+(data=="prev"?-1:1)+tabs.Count)%tabs.Count]);break;
                }
                return;
            }
            try{
                if(kind=="menu"){TerminalMenu(s);return;}
                if(kind=="copy"){if(data.Length>0)Clipboard.SetText(data);return;}
                if(!s.CanSend)return;
                if(kind=="paste"){
                    PastePreview(s,Clipboard.GetText());
                }else if(kind=="data" || kind=="binary"){
                    if(s.channel!=null){
                        if(!s.channel.Send(kind=="binary"?Encoding.GetEncoding(28591).GetString(Convert.FromBase64String(data)):data))
                            s.terminalMessage="输入积压，未发送本次输入。";
                    }else if(s.receiver!=null){
                        byte[] b=kind=="binary"?Convert.FromBase64String(data):LineDecoder.GetEncoding(s.active.Mode).GetBytes(data);
                        if(!s.receiver.QueueRaw(b))s.terminalMessage="输入积压，未发送本次输入。";
                    }
                }
            }catch(Exception ex){Alert(ex.Message);}
        }
        void TerminalMenu(SerialTab s){
            var m=new ContextMenu();
            m.Items.Add(ActionItem("复制所选内容",()=>s.surface.Post("copy"),"","Ctrl+Shift+C"));
            m.Items.Add(ActionItem("粘贴",()=>TerminalEvent(s,"paste",""),"","Ctrl+Shift+V",s.CanSend));
            if(s.clipOffer!=null && preferences.ReviewOsc){
                m.Items.Add(ActionItem("预览终端复制请求…",()=>ReviewClipboard(s)));
                m.Items.Add(ActionItem("丢弃复制请求",()=>{DiscardClipboard(s);UpdateStats();}));
            }
            m.Items.Add(ActionItem("全选终端内容",()=>s.surface.Post("select")));
            m.Items.Add(ActionItem("查找",()=>{Search.Focus();Search.SelectAll();},"","Ctrl+Shift+F"));
            m.Items.Add(new Separator());m.Items.Add(ActionItem("切换至文本日志",ToggleTerminal));
            m.Items.Add(ActionItem("清屏",ClearView));
            m.IsOpen=true;
        }
        static string RemoteEnding(string ending){
            if(ending=="")return "";
            return ending.Replace("\r\n","\r").Replace('\n','\r');
        }
        void SendTerminalCommand(CommandNode quick){
            var s=tab;
            if(!s.CanSend || s.channel==null || exiting){Alert("请先启动终端。");return;}
            string text=quick==null?input.Text:quick.Text;
            string suffix=quick==null?Library.endings[ending.SelectedIndex]:quick.Ending;
            if(text=="" && suffix=="")return;
            if((Danger.IsMatch(text) || suffix.Length>2) && !Confirm("这条指令可能改变设备状态或执行多次回车。\n"+s.Caption()+"\n"+text+"\n确定发送吗？"))return;
            if(s!=tab || !s.CanSend)return;
            if(!s.channel.Send(text+RemoteEnding(suffix),text.Length>0?text:"〈换行〉")){Alert("输入积压，请稍后重试。");return;}
            if(text.Length>0){
                if(s.history.Count==0 || s.history.Last().Text!=text || s.history.Last().Ending!=suffix)
                    s.history.Add(new CommandNode{Text=text,Ending=suffix});
                if(s.history.Count>200)s.history.RemoveAt(0);
                s.cursor=s.history.Count;s.draft=null;RememberSent(s,text,suffix);
            }
            if(quick==null){input.Clear();input.Focus();}
        }
    }
}
