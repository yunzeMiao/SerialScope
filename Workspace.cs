using System;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace SerialScope {
    public sealed class WorkspaceOptions {
        public bool Blink=true,Bell=false,Notify=false,DesktopClipboard=false;
        public string Cjk="Microsoft YaHei UI";
        public TerminalLook DarkColors,LightColors;
        public string Family="Consolas", Cursor="block";
        public int Buffer=30000,Columns=0;
        public double LineHeight=1.12;
        public bool ReviewOsc=false;
        public int Inset=0;
        public string Delimiters="";
        public string[] Keys=Enumerable.Range(1,9).Select(x=>"Alt+"+x).ToArray();
        public string[] Shortcuts=new string[9];
        public string[] Aliases=new string[9];
        public List<LoginTemplate> Logins=new List<LoginTemplate>();
        public List<RuleSpec> Highlights=new List<RuleSpec>();
    }
    internal sealed partial class ConsoleWindow {
        WorkspaceOptions preferences=new WorkspaceOptions();
        string toolsPath;
        bool focusMode;
        WindowState priorState;
        GridLength previousWidth;
        readonly List<HighlightRule> rules=new List<HighlightRule>();
        static readonly string[] fontChoices={"Consolas","Cascadia Mono","Cascadia Code","Courier New","Lucida Console","Microsoft YaHei UI"};
        static readonly string[] cursors={"block","bar","underline"};
        void LoadTools(){
            toolsPath=Path.Combine(home,"workbench.json");
            try{
                if(File.Exists(toolsPath) && new FileInfo(toolsPath).Length<1048576){
                    var p=new JavaScriptSerializer().Deserialize<WorkspaceOptions>(File.ReadAllText(toolsPath,Encoding.UTF8));
                    if(p!=null && fontChoices.Contains(p.Family) && cursors.Contains(p.Cursor) && p.Buffer>=1000 && p.Buffer<=100000 &&
                       p.Columns>=0 && p.Columns<=400 && p.LineHeight>=1 && p.LineHeight<=2 && p.Aliases!=null && p.Aliases.Length==9 &&
                       p.Shortcuts!=null && p.Shortcuts.Length==9 && p.Highlights!=null && p.Highlights.Count<=50)preferences=p;
                }
                if(!ValidKeys(preferences.Keys))preferences.Keys=bindingNames.Take(9).ToArray();
                if(preferences.Inset<0 || preferences.Inset>48)preferences.Inset=0;
                if(preferences.Delimiters==null || preferences.Delimiters.Length>100 || preferences.Delimiters.Any(char.IsControl))preferences.Delimiters="";
                if(!cjkFonts.Contains(preferences.Cjk))preferences.Cjk=cjkFonts[0];
                if(preferences.Logins==null || preferences.Logins.Count>80)preferences.Logins=new List<LoginTemplate>();
                preferences.Logins.RemoveAll(x=>{try{x.Validate();return false;}catch{return true;}});
                foreach(var definition in preferences.Highlights)if(definition!=null && !string.IsNullOrEmpty(definition.Text))rules.Add(new HighlightRule(definition));
            }catch(Exception){preferences=new WorkspaceOptions();rules.Clear();}
            Log.FontFamily=new FontFamily(preferences.Family+", "+preferences.Cjk);
        }
        void SaveTools(){
            try{
                Directory.CreateDirectory(home);
                string tmp=toolsPath+"."+Guid.NewGuid().ToString("N")+".tmp";
                File.WriteAllText(tmp,new JavaScriptSerializer().Serialize(preferences),new UTF8Encoding(false));
                if(File.Exists(toolsPath))File.Replace(tmp,toolsPath,null);else File.Move(tmp,toolsPath);
            }catch(Exception ex){Alert("偏好设置保存失败。\n"+ex.Message);}
        }
        void SetupTools(){
            Get<Button>("SSH").Click+=delegate{ConnectionDialog(new Endpoint());};
            Get<Button>("Peer").Click+=delegate{EditEndpoint(tab);};
            Get<Button>("FileActions").Click+=delegate{FileMenu();};
            Get<Button>("Record").Click+=delegate{TerminalRecord();};
            Get<Button>("SwitchVT").Click+=delegate{ToggleTerminal();};
            Get<Button>("Tools").Click+=delegate{ToolsMenu();};
            Get<Button>("FindMore").Click+=delegate{FindMenu();};
            Get<Button>("Tiling").Click+=delegate{TileMenu();};
            Get<Button>("ExpandView").Click+=delegate{ToggleFocus();};
            Get<Button>("Compose").Click+=delegate{ComposeDialog();};
            Get<Grid>("StageGrid").SizeChanged+=delegate{SizeTiles();};
            Log.PreviewMouseDoubleClick+=delegate(object sender,MouseButtonEventArgs e){
                if((Keyboard.Modifiers & ModifierKeys.Control)!=0 && Log.SelectedItem!=null){Bookmark();e.Handled=true;}
            };
            window.Activated+=delegate{if(tray!=null)tray.Visible=false;};
        }
        void ShutdownTools(){
            if(tray!=null){tray.Visible=false;tray.Dispose();tray=null;}
            if(batchStop!=null)batchStop.Cancel();
        }
        void ToolsMenu(){
            var m=Popup(Get<Button>("Tools"));m.MaxHeight=SystemParameters.WorkArea.Height-100;
            m.Items.Add(ActionItem("快速打开…",QuickOpen,"\uE721","Ctrl+Shift+P"));
            m.Items.Add(ActionItem("快速连接 SSH",()=>ConnectionDialog(new Endpoint()),"\uE756","Ctrl+Shift+S"));
            m.Items.Add(ActionItem("SSH 端口转发…",TunnelPanel,"\uE8CE"));
            m.Items.Add(ActionItem("密钥与主机指纹",KeyManager,"\uE8D7"));
            m.Items.Add(ActionItem("会话管理与备份",ManageProfiles,"\uE8B7"));
            m.Items.Add(ActionItem("会话工作区…",WorkspaceSets,"\uE8B7","Ctrl+Shift+O"));
            m.Items.Add(ActionItem("分屏对照",TileMenu,"\uE8A1"));
            m.Items.Add(ActionItem(focusMode?"退出专注模式":"专注模式",ToggleFocus,"\uE740","F11"));
            AddLine(m);
            m.Items.Add(ActionItem("撰写与同步发送",ComposeDialog,"\uE70F","Ctrl+Shift+Enter"));
            m.Items.Add(ActionItem(batchStop==null?"调试脚本…":"停止发送任务",SequenceDialog,"\uE756"));
            m.Items.Add(ActionItem("指令录制与回放",RecordingMenu,"\uE7C8"));
            m.Items.Add(ActionItem("快捷键与别名",BindingsDialog,"\uE765"));
            var uart=ActionItem("串口与原始数据",null,"\uE950");
            uart.Items.Add(ActionItem(tab.receiver!=null && tab.receiver.Transferring?"停止串口传输":"串口文件传输…",SerialFile,"\uE8B7","",!tab.Remote));
            uart.Items.Add(ActionItem("十六进制查看器",HexViewer,"\uE9D9"));
            uart.Items.Add(ActionItem("发送十六进制数据",SendHex,"\uE945","",!tab.Remote));
            m.Items.Add(uart);
            m.Items.Add(ActionItem("发送控制字符",SpecialMenu,"\uE756","",tab.CanSend));
            AddLine(m);
            m.Items.Add(ActionItem("关键词高亮与提醒",RulesDialog,"\uE7F4"));
            var logs=ActionItem("日志工具",null,"\uE8A5");
            logs.Items.Add(ActionItem("书签列表",Bookmarks,"\uE8A4","Ctrl+Shift+B"));
            logs.Items.Add(ActionItem("跨页搜索日志",SearchAll,"\uE721","Ctrl+Shift+F",tab.offline!=null));
            if(tab.Remote && tab.profile.Target.Kind!="RDP")logs.Items.Add(ActionItem("终端日志设置…",()=>TerminalLogSettings(false),"\uE8A5"));
            logs.Items.Add(ActionItem("打开日志目录",Reveal,"\uE838"));
            logs.Items.Add(ActionItem("在编辑器中打开副本…",EditorCopy,"\uE70F","",visible.Count>0&&!exporting&&!busy));
            logs.Items.Add(ActionItem("打印当前视图…",PrintView,"\uE749","",visible.Count>0));
            m.Items.Add(logs);
            AddLine(m);
            m.Items.Add(ActionItem("终端外观与响铃",TerminalSettings,"\uE790"));
            m.Items.Add(ActionItem("锁定 Windows",LockDesktop,"\uE72E"));
            m.Items.Add(ActionItem("运行环境检查",EnvironmentCheck,"\uE9D9"));
            m.Items.Add(ActionItem("使用说明",OpenReadme,"\uE897","F1"));
            MenuOpen(m);
        }
        void OpenReadme(){
            string path=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"使用说明.txt");
            if(!File.Exists(path)){ShowHelp();return;}
            try{Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"notepad.exe"),CommandPlan.Quote(path)){UseShellExecute=false});}
            catch(Exception){ShowHelp();}
        }
        [DllImport("user32.dll",SetLastError=true)]static extern bool LockWorkStation();
        void LockDesktop(){
            if(Confirm("锁定 Windows 桌面？登录 Windows 后可继续。后台连接将保持运行。") && !LockWorkStation())Alert("无法锁定当前桌面。");
        }
        bool WorkspaceKey(KeyEventArgs e){
            Key key=e.Key==Key.System?e.SystemKey:e.Key;
            bool mod=Keyboard.Modifiers==(ModifierKeys.Control|ModifierKeys.Shift);
            if(key==Key.F11 || (key==Key.Enter && Keyboard.Modifiers==ModifierKeys.Alt)){if(!e.IsRepeat)ToggleFocus();}
            else if(key==Key.Escape && focusMode && !Search.IsKeyboardFocusWithin && !input.IsKeyboardFocusWithin)ToggleFocus();
            else if(key==Key.T && Keyboard.Modifiers==(ModifierKeys.Control|ModifierKeys.Alt)){if(!e.IsRepeat)NewSession();}
            else if(key==Key.P && mod){if(!e.IsRepeat)QuickOpen();}
            else if(key==Key.O && mod){if(!e.IsRepeat)WorkspaceSets();}
            else if(key==Key.S && mod){if(!e.IsRepeat)ConnectionDialog(new Endpoint());}
            else if(key==Key.Enter && mod){if(!e.IsRepeat)ComposeDialog();}
            else if(key==Key.B && mod)Bookmarks();
            else if(key==Key.B && Keyboard.Modifiers==ModifierKeys.Control)Bookmark();
            else if(key==Key.F && mod && tab.offline!=null)SearchAll();
            else if(key==Key.F && mod){Search.Focus();Search.SelectAll();}
            else if(key==Key.R && mod && !tab.Running){if(!e.IsRepeat)ConnectTab(tab);}
            else{
                int index=MappedKey(key,Keyboard.Modifiers);
                if(index<0 || string.IsNullOrEmpty(preferences.Shortcuts[index]))return false;
                if(!e.IsRepeat)InvokeBinding(index);
            }
            return true;
        }
        void ToggleFocus(){
            var col=Get<ColumnDefinition>("CmdColumn");
            focusMode=!focusMode;
            if(focusMode){
                previousWidth=col.Width;priorState=window.WindowState;
                col.MinWidth=0;col.Width=new GridLength(0);window.WindowState=WindowState.Maximized;
            }else{
                col.MinWidth=commandsHidden?0:230;col.Width=previousWidth;window.WindowState=priorState;
            }
            Get<GridSplitter>("CmdDivider").Visibility=Show(!commandsHidden && !focusMode);
            Get<Button>("ExpandView").Content=focusMode?"\uE73F":"\uE740";
            Get<Button>("SessionToggle").IsEnabled=!focusMode;
            ResizeWorkspace();
        }
        void TerminalSettings(){
            var d=new ToolDialog(this,"终端外观与响铃","字体应用于日志和终端，光标、行距和回滚行数仅影响交互终端。");
            var a=Columns(d.Body,2.0);
            var font=Pick(a[0],"英文字体",Math.Max(0,Array.IndexOf(fontChoices,preferences.Family)),fontChoices);
            var size=Field(a[1],"当前字号",((int)Log.FontSize).ToString(),2);
            var language=Columns(d.Body,2.0);
            var cjk=Pick(language[0],"中文字体",Math.Max(0,Array.IndexOf(cjkFonts,preferences.Cjk)),cjkFonts);
            Label(language[1],"当前模式");
            var palette=ToolButton("终端配色…",()=>ColorSettings(d.Dialog));language[1].Children.Add(palette);
            var b=Columns(d.Body);
            var cursor=Pick(b[0],"光标",Array.IndexOf(cursors,preferences.Cursor),"方块","竖线","下划线");
            var height=Pick(b[1],"行距",preferences.LineHeight<=1.04?0:preferences.LineHeight<1.23?1:2,"紧凑","标准","宽松");
            var c=Columns(d.Body);
            var rows=Field(c[0],"回滚行数",preferences.Buffer.ToString(),6);
            var cols=Field(c[1],"固定列数（0 自动）",preferences.Columns.ToString(),3);
            var pad=Columns(d.Body,1.45);
            var split=Field(pad[0],"双击选词分隔符（空为默认）",preferences.Delimiters,100);
            var inset=Field(pad[1],"附加边距 0–48 px",preferences.Inset.ToString(),2);
            var blink=Flag(d.Body,"光标闪烁",preferences.Blink);
            var osc=Flag(d.Body,"接收 OSC 52 复制请求，右键预览并手动确认",preferences.ReviewOsc);
            var keyboard=Flag(d.Body,"有选区时 Ctrl+C 复制，Ctrl+V 粘贴（默认 Ctrl+Shift+C / V）",preferences.DesktopClipboard);
            var sound=Flag(d.Body,"收到终端响铃或关键词提醒时播放系统提示音",preferences.Bell);
            var notify=Flag(d.Body,"窗口在后台时显示系统通知（仅显示会话名）",preferences.Notify);
            d.Buttons("应用",delegate{
                try{
                    var fs=Number(size.Text,"字号",11,28);var limit=Number(rows.Text,"回滚行数",1000,100000);
                    var max=Number(cols.Text,"最大列数",0,400);if(max!=0 && max<40)throw new FormatException("固定列数请设为 0 或 40 至 400。");
                    int padding=Number(inset.Text,"边距",0,48);
                    if(split.Text.Any(char.IsControl))throw new FormatException("分隔符不能包含控制字符。");
                    preferences.Inset=padding;preferences.Delimiters=split.Text;preferences.ReviewOsc=osc.IsChecked==true;
                    if(!preferences.ReviewOsc)foreach(var target in tabs)DiscardClipboard(target);
                    preferences.Cjk=cjk.Text;preferences.DesktopClipboard=keyboard.IsChecked==true;
                    preferences.Family=font.Text;preferences.LineHeight=new[]{1.0,1.12,1.32}[height.SelectedIndex];
                    preferences.Cursor=cursors[cursor.SelectedIndex];preferences.Blink=blink.IsChecked==true;
                    preferences.Bell=sound.IsChecked==true;preferences.Notify=notify.IsChecked==true;preferences.Buffer=limit;preferences.Columns=max;
                    tab.font=Log.FontSize=fs;Log.FontFamily=new FontFamily(preferences.Family+", "+preferences.Cjk);
                    foreach(var x in tabs)ApplyTerminalTheme(x);
                    SetAppearance();SaveTools();RebuildTiles();d.Finish();
                }catch(Exception e){d.Problem(e.Message);}
            });
            d.Display();
        }
        void SpecialMenu(){
            var anchor=Get<Button>("Tools");var m=Popup(anchor);var s=tab;
            foreach(var item in new[]{"Ctrl+C   中断","Ctrl+D   EOF","Ctrl+Z   挂起","Ctrl+L   刷新","Ctrl+A   行首","Ctrl+E   行尾","Ctrl+U   删除行","Tab","Esc","Backspace","Enter"}){
                string key=item;
                m.Items.Add(ActionItem(key,delegate{
                    if(!s.CanSend || s!=tab)return;
                    char c=key=="Tab"?'\t':key=="Esc"?'\u001b':key=="Backspace"?'\u007f':key=="Enter"?'\r':(char)(key[5]-'A'+1);
                    if(!(s.Remote?s.channel.Send(c.ToString()):s.receiver.QueueRaw(new[]{(byte)c})))Alert("未能写入控制字符。");
                }));
            }
            MenuOpen(m);
        }
        void PrintView(){
            if(visible.Count==0)return;
            var rows=Log.SelectedItems.Count>0?Log.SelectedItems.Cast<LogRow>().OrderBy(r=>r.Number).ToList():visible.ToList();
            if(rows.Count>2500){Alert("一次最多打印 2500 行，请先筛选或选中需要的范围。");return;}
            var print=new PrintDialog();if(print.ShowDialog()!=true)return;
            try{
                var doc=new System.Windows.Documents.FlowDocument{FontFamily=Log.FontFamily,FontSize=11,PagePadding=new Thickness(44),PageWidth=print.PrintableAreaWidth,PageHeight=print.PrintableAreaHeight,ColumnWidth=print.PrintableAreaWidth};
                foreach(var row in rows)doc.Blocks.Add(new System.Windows.Documents.Paragraph(new System.Windows.Documents.Run(row.ToText(ShowTime.IsChecked==true))){Margin=new Thickness(0,0,0,1)});
                print.PrintDocument(((System.Windows.Documents.IDocumentPaginatorSource)doc).DocumentPaginator,"SerialScope   "+tab.Caption());
            }catch(Exception ex){Alert(ex.Message);}
        }
    }
}
