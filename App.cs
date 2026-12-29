using System;
using System.Linq;
using System.Text;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.IO.Ports;
using System.Threading;
using System.Threading.Tasks;
using System.ComponentModel;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using System.Text.RegularExpressions;
using WinForms=System.Windows.Forms;

[assembly:AssemblyTitle("SerialScope 串口与远程终端")]
[assembly:AssemblyDescription("Windows 串口、SSH 终端与日志工具")]
[assembly:AssemblyProduct("SerialScope")]
[assembly:AssemblyVersion("2.0.1.0")]

namespace SerialScope
{
    internal static class Program
    {
        [STAThread] static void Main(string[] args) {
            try {
                var application=new Application();
                var ui=new ConsoleWindow(null);
                ui.StartupArguments(args);
                application.Run(ui.Window);
            } catch(Exception e){
                MessageBox.Show(e.GetBaseException().Message,"SerialScope 启动错误",MessageBoxButton.OK,MessageBoxImage.Error);
            }
        }
    }

    internal sealed partial class ConsoleWindow
    {
        readonly Window window;
        public Window Window {get{return window;}}
        readonly Border Frame,StatusBadge,NoticeBar;
        readonly Button OpenFile,Export,Help,Minimize,Maximize,Exit,Refresh,Connect,ChooseFolder,ShowFolder,Pause,Clear,Smaller,Larger,Prev,Next,PageBack,PageNext,Demo;
        readonly CheckBox Save,SaveTx,Raw,Only,ShowTime,Wrap,Follow;
        readonly ComboBox Ports,Baud,Bits,Parity,StopBits,Flow,Mode;
        readonly System.Windows.Shapes.Ellipse StatusDot;
        readonly ListBox Log;
        readonly StackPanel Parameters,FileOptions,Pager,Empty;
        readonly TextBlock ConnectText,Folder,PauseIcon,PauseText,SourceTitle,Status,Hits,SearchHint,Pages,Notice,EmptyTitle,EmptyHint,Format,Elapsed,Bytes,Rate,Count,Disk;
        readonly TextBox Search;
        readonly string home;
        readonly string[] modeNames={"UTF-8","GB18030","Latin-1","HEX","UTF-16 LE","UTF-16 BE"};
        string folder,query="";
        LogRow oldTail;
        ObservableCollection<LogRow> visible=new ObservableCollection<LogRow>();
        readonly List<int> matches=new List<int>();
        readonly DispatcherTimer timer=new DispatcherTimer(DispatcherPriority.Background);
        readonly DispatcherTimer typing=new DispatcherTimer();
        bool exiting,filter,busy,exporting;
        CancellationTokenSource loading;
        string lastPort;
        ScrollViewer scroller;
        static Brush Brush(string hex){return (Brush)new BrushConverter().ConvertFromString(hex);}
        static Visibility Show(bool b){ return b?Visibility.Visible:Visibility.Collapsed;}
        static void Choices(ComboBox box,int index,params string[] values){box.ItemsSource=values;box.SelectedIndex=index;}
        static T Descendant<T>(DependencyObject parent) where T:DependencyObject {
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++){
                DependencyObject node=VisualTreeHelper.GetChild(parent,i);
                if(node is T)return (T)node;
                T found=Descendant<T>(node);if(found!=null)return found;
            }
            return null;
        }
        internal ConsoleWindow(string appHome){
            home=appHome??Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"SerialScope.Standard");
            using(var s=Assembly.GetExecutingAssembly().GetManifestResourceStream("Main.xaml"))
                window=(Window)XamlReader.Load(s);
            Frame=(Border)window.FindName("Frame");
            StatusBadge=(Border)window.FindName("StatusBadge");
            NoticeBar=(Border)window.FindName("NoticeBar");
            OpenFile=(Button)window.FindName("OpenFile");
            Export=(Button)window.FindName("Export");
            Help=(Button)window.FindName("Help");
            Minimize=(Button)window.FindName("Minimize");
            Maximize=(Button)window.FindName("Maximize");
            Exit=(Button)window.FindName("Exit");
            Refresh=(Button)window.FindName("Refresh");
            Connect=(Button)window.FindName("Connect");
            ChooseFolder=(Button)window.FindName("ChooseFolder");
            ShowFolder=(Button)window.FindName("ShowFolder");
            Pause=(Button)window.FindName("Pause");
            Clear=(Button)window.FindName("Clear");
            Smaller=(Button)window.FindName("Smaller");
            Larger=(Button)window.FindName("Larger");
            Prev=(Button)window.FindName("Prev");
            Next=(Button)window.FindName("Next");
            PageBack=(Button)window.FindName("PageBack");
            PageNext=(Button)window.FindName("PageNext");
            Demo=(Button)window.FindName("Demo");
            Save=(CheckBox)window.FindName("Save");
            SaveTx=(CheckBox)window.FindName("SaveTx");
            Raw=(CheckBox)window.FindName("Raw");
            Only=(CheckBox)window.FindName("Only");
            ShowTime=(CheckBox)window.FindName("ShowTime");
            Wrap=(CheckBox)window.FindName("Wrap");
            Follow=(CheckBox)window.FindName("Follow");
            Ports=(ComboBox)window.FindName("Ports");
            Baud=(ComboBox)window.FindName("Baud");
            Bits=(ComboBox)window.FindName("Bits");
            Parity=(ComboBox)window.FindName("Parity");
            StopBits=(ComboBox)window.FindName("StopBits");
            Flow=(ComboBox)window.FindName("Flow");
            Mode=(ComboBox)window.FindName("Mode");
            StatusDot=(System.Windows.Shapes.Ellipse)window.FindName("StatusDot");
            Log=(ListBox)window.FindName("Log");
            Parameters=(StackPanel)window.FindName("Parameters");
            FileOptions=(StackPanel)window.FindName("FileOptions");
            Pager=(StackPanel)window.FindName("Pager");
            Empty=(StackPanel)window.FindName("Empty");
            ConnectText=(TextBlock)window.FindName("ConnectText");
            Folder=(TextBlock)window.FindName("Folder");
            PauseIcon=(TextBlock)window.FindName("PauseIcon");
            PauseText=(TextBlock)window.FindName("PauseText");
            SourceTitle=(TextBlock)window.FindName("SourceTitle");
            Status=(TextBlock)window.FindName("Status");
            Hits=(TextBlock)window.FindName("Hits");
            SearchHint=(TextBlock)window.FindName("SearchHint");
            Pages=(TextBlock)window.FindName("Pages");
            Notice=(TextBlock)window.FindName("Notice");
            EmptyTitle=(TextBlock)window.FindName("EmptyTitle");
            EmptyHint=(TextBlock)window.FindName("EmptyHint");
            Format=(TextBlock)window.FindName("Format");
            Elapsed=(TextBlock)window.FindName("Elapsed");
            Bytes=(TextBlock)window.FindName("Bytes");
            Rate=(TextBlock)window.FindName("Rate");
            Count=(TextBlock)window.FindName("Count");
            Disk=(TextBlock)window.FindName("Disk");
            Search=(TextBox)window.FindName("Search");
            window.Width=Math.Min(window.Width,SystemParameters.WorkArea.Width-16);
            window.Height=Math.Min(window.Height,SystemParameters.WorkArea.Height-16);
            window.MinHeight=Math.Min(window.MinHeight,SystemParameters.WorkArea.Height-8);
            window.MinWidth=Math.Min(window.MinWidth,SystemParameters.WorkArea.Width-8);
            Choices(Baud,7,"1200","2400","4800","9600","19200","38400","57600","115200","230400","460800","500000","921600","1000000","1500000","2000000","3000000");
            Choices(Bits,0,"8","7","6","5");
            Choices(StopBits,0,"1","1.5","2");
            Choices(Parity,0,"无","奇校验","偶校验","标记","空格");
            Choices(Flow,0,"无","RTS/CTS","XON/XOFF");
            Choices(Mode,0,"UTF-8","GB18030 / GBK","Latin-1 / ASCII","HEX · 十六进制");
            Flow.SelectionChanged+=delegate{Get<CheckBox>("Rts").IsEnabled=Flow.SelectedIndex!=1;};
            SetFolder(Path.Combine(home,"Logs"));
            RestoreSettings();
            SetupAppearance();
            LoadTools();
            SetupCommands();
            WireAbout();
            RefreshPorts();
            SetAppearance();
            Log.ItemsSource=visible;
            window.Loaded+=delegate{
                scroller=Descendant<ScrollViewer>(Log);
                if(scroller!=null)scroller.ScrollChanged+=ScrollChanged;
            };
            Minimize.Click+=delegate{window.WindowState=WindowState.Minimized;};
            Maximize.Click+=delegate{window.WindowState=window.WindowState==WindowState.Maximized?WindowState.Normal:WindowState.Maximized;};
            Exit.Click+=delegate{window.Close();};
            window.StateChanged+=delegate{
                bool max=window.WindowState==WindowState.Maximized;
                Maximize.Content=max?"\uE923":"\uE922";
                Frame.Margin=max?new Thickness(SystemParameters.WindowResizeBorderThickness.Left+4):new Thickness(0);
            };
            window.Closing+=Closing;
            window.Closed+=delegate{timer.Stop();typing.Stop();foreach(var item in tabs)DisposeSurface(item);};
            Help.Click+=delegate{OpenReadme();};
            Refresh.Click+=delegate{RefreshPorts();};
            Ports.DropDownOpened+=delegate{RefreshPorts();};
            Demo.Click+=delegate{Start(true);};
            Connect.Click+=delegate{ConnectTab(tab);};
            Clear.Click+=delegate{ClearView();};
            Pause.Click+=delegate{TogglePause();};
            ChooseFolder.Click+=delegate{ChangeFolder();};
            ShowFolder.Click+=delegate{Reveal();};
            Save.Click+=delegate{UpdateEnabled();};
            Mode.SelectionChanged+=delegate{if(tab.receiver==null && tab.offline==null && visible.Count==0)Format.Text=modeNames[Mode.SelectedIndex];};
            OpenFile.Click+=delegate{ChooseLog();};
            Export.Click+=delegate{SaveView();};
            PageBack.Click+=delegate{if(tab.offline!=null && tab.page>0)ReadLog(tab.offline.Path,tab.page-1);};
            PageNext.Click+=delegate{if(tab.offline!=null && tab.page+1<tab.offline.PageCount)ReadLog(tab.offline.Path,tab.page+1);};
            Search.TextChanged+=delegate{
                SearchHint.Visibility=Show(Search.Text.Length==0);
                typing.Stop();typing.Start();
            };
            Search.PreviewKeyDown+=delegate(object sender,KeyEventArgs e){
                if(e.Key==Key.Enter){Find(Keyboard.Modifiers==ModifierKeys.Shift?-1:1);e.Handled=true;}
                if(e.Key==Key.Escape){Search.Clear();ApplySearch();if(tab.vt)ActivateTerminal(tab);else Log.Focus();e.Handled=true;}
            };
            typing.Interval=TimeSpan.FromMilliseconds(180);
            typing.Tick+=delegate{ApplySearch();};
            Only.Click+=delegate{ApplySearch();};
            Prev.Click+=delegate{Find(-1);};
            Next.Click+=delegate{Find(1);};
            ShowTime.Click+=delegate{SetAppearance();};
            Wrap.Click+=delegate{SetAppearance();};
            Follow.Checked+=delegate{ScrollEnd();if(tab.vt && tab.surface!=null)tab.surface.Post("end");};
            Log.PreviewMouseWheel+=delegate(object s,MouseWheelEventArgs e){
                if((Keyboard.Modifiers & ModifierKeys.Control)!=0) {Font(e.Delta>0?1:-1);e.Handled=true;}
                else if(e.Delta>0 && visible.Count>0)Follow.IsChecked=false;
            };
            Log.SelectionChanged+=delegate{UpdateHits();};
            var menu=new ContextMenu();
            LogMenu(menu);
            var copy=new MenuItem{Header="复制所选行",InputGestureText="Ctrl+C"};
            copy.Click+=delegate{CopyRows();};menu.Items.Add(copy);
            var select=new MenuItem{Header="全选当前视图",InputGestureText="Ctrl+A"};
            select.Click+=delegate{Log.SelectAll();};menu.Items.Add(select);
            Log.ContextMenu=menu;
            Smaller.Click+=delegate{Font(-1);};
            Larger.Click+=delegate{Font(1);};
            window.PreviewKeyDown+=KeyPress;
            window.AllowDrop=true;
            window.PreviewDragOver+=delegate(object s, DragEventArgs e){
                if(e.Data.GetDataPresent("SerialScope.Tab"))return;
                e.Effects=OpenFile.IsEnabled && e.Data.GetDataPresent(DataFormats.FileDrop)?DragDropEffects.Copy:DragDropEffects.None;e.Handled=true;
            };
            window.Drop+=delegate(object s, DragEventArgs e){
                if(e.Data.GetDataPresent("SerialScope.Tab"))return;
                var files=e.Data.GetData(DataFormats.FileDrop) as string[];
                if(files!=null && files.Length!=0 && OpenFile.IsEnabled){
                    if(files.All(f=>string.Equals(Path.GetExtension(f),".xsh",StringComparison.OrdinalIgnoreCase)))ImportXsh(window,files);
                    else OpenPath(files[0]);
                }
            };
            timer.Interval=TimeSpan.FromMilliseconds(120);timer.Tick+=delegate{Tick();};
            SetupSessions();
            Format.Text=modeNames[Mode.SelectedIndex];
            UpdateEnabled();UpdateStats();
        }
        void Font(int direction){
            Log.FontSize=Math.Min(28,Math.Max(11,Log.FontSize+direction));
            SetAppearance();tab.font=Log.FontSize;ApplyTerminalTheme(tab);
        }
        void SetAppearance(){
            var data=new DisplaySettings{Query=query,Pattern=findPattern,Rules=rules,Timestamp=ShowTime.IsChecked==true,Wrap=Wrap.IsChecked==true};
            ScrollViewer.SetHorizontalScrollBarVisibility(Log,data.Wrap?ScrollBarVisibility.Disabled:ScrollBarVisibility.Auto);
            var factory=new FrameworkElementFactory(typeof(Entry));
            factory.SetValue(Entry.StyleInfoProperty,data);
            Log.ItemTemplate=new DataTemplate{VisualTree=factory};
        }
        void KeyPress(object sender,KeyEventArgs e){
            if(WorkspaceKey(e)){e.Handled=true;return;}
            bool ctrl=(Keyboard.Modifiers&ModifierKeys.Control)!=0;
            if(ctrl && e.Key==Key.F){Search.Focus();Search.SelectAll();}
            else if(ctrl && e.Key==Key.O && OpenFile.IsEnabled)ChooseLog();
            else if(ctrl && e.Key==Key.S && Export.IsEnabled)SaveView();
            else if(ctrl && e.Key==Key.L && Clear.IsEnabled)ClearView();
            else if(ctrl && e.Key==Key.C && Log.IsKeyboardFocusWithin)CopyRows();
            else if(e.Key==Key.End && !Search.IsKeyboardFocusWithin && !Baud.IsKeyboardFocusWithin && !input.IsKeyboardFocusWithin && !cmdFilter.IsKeyboardFocusWithin && !customName.IsKeyboardFocusWithin){Follow.IsChecked=true;ScrollEnd();}
            else if(e.Key==Key.F1)OpenReadme();
            else if(e.Key==Key.F3)Find((Keyboard.Modifiers&ModifierKeys.Shift)!=0?-1:1);
            else if(e.Key==Key.F5 && Parameters.IsEnabled)RefreshPorts();
            else if(e.Key==Key.F6 && Pause.IsEnabled)TogglePause();
            else if(e.Key==Key.Escape && busy && loading!=null)loading.Cancel();
            else return;
            e.Handled=true;
        }
        void Alert(string s){MessageBox.Show(window,s,"SerialScope",MessageBoxButton.OK,MessageBoxImage.Information);}
        bool Confirm(string s){return MessageBox.Show(window,s,"SerialScope",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes;}
        bool ConfirmReplace(){return !tab.unsaved || Confirm("当前接收的数据没有自动保存。继续将清空当前视图，是否继续？");}
        void ShowHelp(){
            Alert("SerialScope  2.0.1   ·   串口与远程终端\n\nCtrl+T 新建会话，Ctrl+Tab 切换，Ctrl+W 关闭。Ctrl+Shift+S 快速连接 SSH。终端内使用 Ctrl+Shift+C / V 复制和粘贴，Ctrl+Shift+F 查找。SSH 密码请在终端提示处输入。F11 切换专注模式，工具菜单可撰写、分屏、配置高亮或备份会话。\n\n选择 COM 端口及波特率后点「打开串口」。多个会话独立接收并保存，发送只到当前会话。单击左侧指令填入命令窗，按回车或点发送。双击指令按保存的行结束符直接发送一次，保留命令窗草稿。右键命令或分组可编辑、删除、复制或移动。↑ ↓ 浏览发送历史。「设置」可修改串口参数。若端口被占用，请先关闭占用它的程序。\n\n青绿色 [TX] 行标记发出的指令。默认将收发内容一起记录到 .log。可在设置中关闭发送指令记录。\n\n右上角可切换浅色和深色。「设置」里可自定义日志文件名，默认如 COM3_20250102_090807.log。自动保存按行写入 UTF-8 日志，记录电脑本地时间，约 32 MiB 分段。需要保留原始字节时，另外勾选 .bin。关闭串口时会写出最后一行。模拟模式不写日志文件，不接触设备。\n\nF6 暂停显示，后台继续接收。向上滚动停止跟随，按 End 返回末尾。Ctrl+F 查找，F3 / Shift+F3 前后跳转。Ctrl+滚轮缩放，Ctrl+C 复制所选行。\n\nCtrl+O 打开文件，也可拖入。接收中会另开标签。接收格式同样用于读取文件。Ctrl+S 导出当前视图，受筛选、分页和显示缓存限制。Ctrl+L 清屏，不删除磁盘文件。");
        }
        void SetFolder(string path){
            folder=path;
            Folder.Text=path.Length<=26?path:"…"+path.Substring(path.Length-24);
            Folder.ToolTip=path;ShowFolder.ToolTip=path;
        }
        void ChangeFolder(){
            using(var dlg=new WinForms.FolderBrowserDialog()){
                dlg.Description="选择串口日志的保存目录";
                dlg.SelectedPath=Directory.Exists(folder)?folder:Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                if(dlg.ShowDialog(new Owner(window))==WinForms.DialogResult.OK) SetFolder(dlg.SelectedPath);
            }
        }
        sealed class Owner: WinForms.IWin32Window {
            public IntPtr Handle {get;private set;}
            public Owner(Window w){Handle=new System.Windows.Interop.WindowInteropHelper(w).Handle;}
        }
        void Reveal(){
            try {
                Directory.CreateDirectory(folder);
                Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe"),"\""+folder+"\""){UseShellExecute=false});
            } catch(Exception ex){Alert(ex.Message);}
        }
        void RestoreSettings(){
            try{
                string[] v=File.ReadAllLines(Path.Combine(home,"settings.txt"),Encoding.UTF8);
                if(v.Length<14)return;
                lastPort=v[0];
                int value;
                if(int.TryParse(v[1],out value)&&value>0)Baud.Text=value.ToString();
                ComboBox[] fields={Bits,Parity,StopBits,Flow,Mode};
                for(int i=0;i<fields.Length;i++)
                    if(int.TryParse(v[2+i],out value)&&value>=0 && value<fields[i].Items.Count)fields[i].SelectedIndex=value;
                Save.IsChecked=v[7]=="1";Raw.IsChecked=v[8]=="1";
                SaveTx.IsChecked=v.Length<15 || v[14]!="0";
                Get<CheckBox>("Dtr").IsChecked=v.Length>15 && v[15]=="1";Get<CheckBox>("Rts").IsChecked=v.Length>16 && v[16]=="1";
                if(v[9].Length>2 && v[9][1]==':' && v[9][2]=='\\' && v[9].IndexOfAny(Path.GetInvalidPathChars())<0)SetFolder(Path.GetFullPath(v[9]));
                ShowTime.IsChecked=v[10]=="1";Wrap.IsChecked=v[11]=="1";
                if(int.TryParse(v[12],out value)&&value>=11 && value<=28)Log.FontSize=value;
            } catch(Exception){}
        }
        void SaveSettings(){
            try{
                Directory.CreateDirectory(home);
                File.WriteAllLines(Path.Combine(home,"settings.txt"),new[]{
                    Ports.SelectedIndex>0?Ports.Text:"",Baud.Text.Trim(),Bits.SelectedIndex.ToString(),Parity.SelectedIndex.ToString(),StopBits.SelectedIndex.ToString(),Flow.SelectedIndex.ToString(),Mode.SelectedIndex.ToString(),
                    Save.IsChecked==true?"1":"0",Raw.IsChecked==true?"1":"0",folder,ShowTime.IsChecked==true?"1":"0",Wrap.IsChecked==true?"1":"0",((int)Log.FontSize).ToString(),"1",SaveTx.IsChecked==true?"1":"0",Get<CheckBox>("Dtr").IsChecked==true?"1":"0",Get<CheckBox>("Rts").IsChecked==true?"1":"0"
                },new UTF8Encoding(false));
            } catch(Exception){}
        }
        static string[] DetectedPorts(){
            try {
                return SerialPort.GetPortNames().Where(x=>System.Text.RegularExpressions.Regex.IsMatch(x,@"^COM[0-9]{1,6}$",System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                    .Distinct().OrderBy(x=>int.Parse(x.Substring(3))).ToArray();
            } catch {return new string[0];}
        }
        void RefreshPorts(){
            string previous=Ports.SelectedIndex>0?Ports.SelectedItem as string:lastPort;
            var names=DetectedPorts();
            string[] items=new[]{names.Length>0?"请选择串口":"未发现串口"}.Concat(names).ToArray();
            if(previous!=null && tab.profile!=null && tab.profile.Port==previous && !string.IsNullOrEmpty(previous) && !items.Contains(previous)){
                items[0]="请选择串口";
                items=items.Concat(new[]{previous}).ToArray();
            }
            bool prevBinding=bindingSession;bindingSession=true;
            Ports.ItemsSource=items;Ports.SelectedIndex=Math.Max(0,Array.IndexOf(items,previous));
            bindingSession=prevBinding;
        }

        void SetStatus(string label,int state) {
            tab.status=label;tab.statusKind=state;
            Status.Text=label;
            StatusBadge.Background=Tone(state==1?"Chip":state==2?"WarnBg":state==3?"DangerBg":"Track");
            StatusDot.Fill=Status.Foreground=Tone(state==1?"Accent":state==2?"Warn":state==3?"Danger":"Muted");
        }
        static string Size(long n) {
            if(n<1024)return n+" B";
            if(n<1048576)return (n/1024.0).ToString("0.0")+" KiB";
            if(n<1073741824)return (n/1048576.0).ToString("0.0")+" MiB";
            return (n/1073741824.0).ToString("0.00")+" GiB";
        }
        void UpdateEnabled(){
            bool live=tab.Running;
            Parameters.IsEnabled=Ports.IsEnabled=Baud.IsEnabled=FileOptions.IsEnabled=!live&&!busy&&!tab.Remote;
            OpenFile.IsEnabled=!busy;
            Raw.IsEnabled=SaveTx.IsEnabled=Save.IsChecked==true;
            Connect.IsEnabled=!busy&&!tab.stopping&&!exiting;
            ConnectText.Text=tab.stopping?"正在关闭":tab.waiting?"正在打开":live?(tab.demoMode?"停止模拟":"关闭串口"):"打开串口";
            Connect.Background=Tone(live?"Stop":"Strong");
            Connect.Foreground=live?Brush("White"):Tone("OnStrong");
            send.IsEnabled=tab.CanSend;
            Get<TextBlock>("SendTitle").Text=live&&tab.demoMode?"模拟发送":"发送";
            send.ToolTip=live&&tab.demoMode?"仅模拟发送，不接触设备":"发送到当前串口  Enter";
            Pause.IsEnabled=live&&!tab.waiting&&!tab.stopping;
            PauseIcon.Text=tab.snapshot!=null?"\uE768":"\uE769";
            PauseText.Text=tab.snapshot!=null?"恢复显示":"暂停显示";
            Demo.Visibility=Show(!tab.Remote&&!live&&!busy&&tab.offline==null&&tab.all.Count==0);
            Demo.IsEnabled=!busy && !live;
            PageBack.IsEnabled=!busy && tab.page>0;
            PageNext.IsEnabled=!busy && tab.offline!=null && tab.page+1<tab.offline.PageCount;
            TerminalControls();
        }
        void UpdateStats(){
            bool live=tab.receiver!=null;
            Count.Text=tab.offline==null?tab.totalLines.ToString("N0")+" 行":visible.Count.ToString("N0")+" 行";
            Clear.IsEnabled=!busy&&(tab.all.Count!=0||tab.offline!=null||tab.snapshot!=null||tab.tail!=null);
            Export.IsEnabled=!busy&&!exporting&&visible.Count!=0;
            Empty.Visibility=Show(!tab.vt && visible.Count==0);
            if(visible.Count==0 && tab.Remote && !tab.Running){EmptyTitle.Text=tab.profile.Target.Kind+"  ·  "+tab.profile.Target.Caption();EmptyHint.Text="点击上方连接或启动按钮。";}
            else if(visible.Count==0){
                bool missed=filter && (tab.all.Count>0 || tab.snapshot!=null);
                EmptyTitle.Text=busy?"正在读取日志":missed?"没有匹配的行":tab.offline!=null?"文件内容为空":tab.snapshot!=null?"已暂停显示":live?"正在等待设备输出":"等待串口数据";
                EmptyHint.Text=busy?"按 Esc 取消":missed?"试试其他关键词，或取消「仅匹配」":tab.offline!=null?"打开其他文件，或点击清屏返回":tab.snapshot!=null?"按 F6 恢复显示":live?"请检查设备输出、接线和波特率":"在上方选择串口和波特率，点击「打开串口」开始接收";
            }
            bool trimmed=tab.all.Count>0 && tab.all[0].Number>1 && tab.offline==null;
            var notices=new List<string>();
            if(busy)notices.Add("读取文件中，按 Esc 取消");
            if(tab.terminalMessage.Length>0)notices.Add(tab.terminalMessage);
            if(tab.alertText!="")notices.Add(tab.alertText);
            if(progressNote!="")notices.Add(progressNote);
            if(captureCommands==tab)notices.Add("正在录制命令窗指令   "+recording.Count+" 条");
            if(tab.demoMode)notices.Add("模拟数据 · 不连接设备，不写日志文件");
            if(tab.offline!=null)notices.Add(Path.GetFileName(tab.offline.Path)+"  ·  Ctrl+Shift+F 搜索全文，导出仅限本页");
            if(tab.serialErrors>0)notices.Add("串口异常 "+tab.serialErrors+" 次，可能有数据丢失");
            if(tab.snapshot!=null)notices.Add("已暂停显示，后台新增 "+Math.Max(0,tab.totalLines-tab.pausedAt).ToString("N0")+" 行");
            if(trimmed)notices.Add("仅显示最近 "+tab.all.Count.ToString("N0")+" 行");
            if(live && !tab.Remote && !tab.demoMode && !tab.active.Save)notices.Add("自动保存已关闭");
            bool paging=tab.offline!=null && tab.offline.PageCount>1;
            Pager.Visibility=Show(paging);
            if(paging)Pages.Text=(tab.page+1)+" / "+tab.offline.PageCount;
            Notice.Text=string.Join("    ·    ",notices);Notice.ToolTip=Notice.Text;
            NoticeBar.Visibility=Show(notices.Count!=0);
            UpdateHits();
        }
        void Start(bool simulate){
            if(tab.Remote||tab.Running||busy||exiting)return;
            int baud;
            if(!simulate && tab.profile.AskPort && !PromptPort())return;
            if(!simulate && Ports.SelectedIndex<=0){
                Ports.Focus();Ports.IsDropDownOpen=true;return;
            }
            if(!int.TryParse(Baud.Text.Trim(),out baud)||baud<1){
                if(!simulate){Alert("请输入有效波特率。");return;}
                baud=115200;
            }
            if(!simulate && Save.IsChecked==true && !RequireName())return;
            if(!ConfirmReplace())return;
            CaptureProfile();
            tab.active=new Options{
                Dtr=Get<CheckBox>("Dtr").IsChecked==true,Rts=Get<CheckBox>("Rts").IsChecked==true,
                Baud=baud,NamePattern=NamePattern,Port=simulate?"DEMO":Ports.SelectedItem.ToString(),Folder=folder,
                Bits=int.Parse(Bits.Text),Check=(System.IO.Ports.Parity)Parity.SelectedIndex,
                Stop=new[]{System.IO.Ports.StopBits.One,System.IO.Ports.StopBits.OnePointFive,System.IO.Ports.StopBits.Two}[StopBits.SelectedIndex],
                Flow=new[]{Handshake.None,Handshake.RequestToSend,Handshake.XOnXOff}[Flow.SelectedIndex],
                Mode=Mode.SelectedIndex,Save=!simulate&&Save.IsChecked==true,Raw=!simulate&&Raw.IsChecked==true,SaveTx=SaveTx.IsChecked==true
            };
            if(!simulate){
                var other=tabs.FirstOrDefault(x=>x!=tab && x.receiver!=null && x.active.Port==tab.active.Port);
                if(other!=null){
                    if(Confirm(tab.active.Port+" 已在「"+other.Caption()+"」中打开。切换到该会话吗？"))SelectTab(other);
                    return;
                }
                tab.demoMode=false;tab.offline=null;
                CaptureProfile();lastPort=tab.active.Port;SaveSettings();SavePreferences();
            }
            tab.problem=false;
            tab.receiver=new Receiver(tab.active,simulate);tab.waiting=true;tab.stopping=false;
            if(tab.surface!=null){tab.surface.Reset();tab.surface.Post("active","1");tab.receiver.TerminalEnabled=tab.vt;}
            ConnectText.Text="正在打开";
            SetStatus("正在打开",0);UpdateEnabled();
            tab.receiver.Start();timer.Start();RenderSessions();
        }
        void Stop(){ StopSession(tab); }
        void Reset(){
            tab.ClearData();oldTail=null;
            query="";findPattern=null;Search.Clear();typing.Stop();Only.IsChecked=false;filter=false;
            SetAppearance();
            visible.Clear();matches.Clear();
            SourceTitle.Text="串口日志";SetStatus("未连接",0);
            Bytes.Text="0 B";Rate.Text="0 B/s";Disk.Text="待接收";Disk.ToolTip=null;Elapsed.Text="00:00:00";
            Format.Text=modeNames[Mode.SelectedIndex];tab.unsaved=false;
        }
        void ClearView(){
            if(busy||!ConfirmReplace())return;
            if(tab.surface!=null)tab.surface.Post("clear");
            if(tab.preview!=null)tab.preview.Clear();
            if(!tab.Running && !tab.Remote){Reset();RenderSessions();}
            else{
                tab.all=new History();tab.tail=null;oldTail=null;tab.unsaved=false;
                if(tab.snapshot!=null){tab.snapshot.Clear();tab.pausedAt=tab.totalLines;}
                Rebuild();
            }
            UpdateEnabled();UpdateStats();
        }
        void TogglePause(){
            if(!tab.Running || tab.waiting)return;
            if(tab.vt && tab.surface!=null){tab.surface.Paused=tab.snapshot==null;tab.surface.Pump();}
            if(tab.snapshot==null){
                tab.snapshot=new List<LogRow>(tab.all);if(tab.tail!=null)tab.snapshot.Add(tab.tail);
                tab.pausedAt=tab.totalLines;
            }else{tab.snapshot=null;Rebuild();}
            UpdateEnabled();UpdateStats();
        }
        bool Hit(LogRow row){return findPattern!=null && findPattern.IsMatch(row.Message);}
        void AddVisible(LogRow r,ICollection<LogRow> list){
            bool hit=Hit(r);
            if(hit)matches.Add(list.Count);
            if(hit||!filter)list.Add(r);
        }
        void Append(Batch b){
            bool replace=b.Rows.Count>300;
            foreach(var r in b.Rows)replace=tab.all.Append(r)||replace;
            tab.tail=b.Tail;
            if(tab.snapshot!=null)return;
            if(replace){Rebuild();return;}
            if(oldTail!=null && visible.Count>0 && visible[visible.Count-1]==oldTail){
                if(matches.Count>0 && matches[matches.Count-1]==visible.Count-1)matches.RemoveAt(matches.Count-1);
                visible.RemoveAt(visible.Count-1);
            }
            foreach(var r in b.Rows)AddVisible(r,visible);
            if(tab.tail!=null)AddVisible(tab.tail,visible);
            oldTail=tab.tail;
            if(Follow.IsChecked==true)ScrollEnd();
        }
        void Rebuild(){
            var items=new List<LogRow>();matches.Clear();
            foreach(var r in tab.snapshot??tab.all)AddVisible(r,items);
            if(tab.snapshot==null && tab.tail!=null)AddVisible(tab.tail,items);
            oldTail=tab.tail;
            visible=new ObservableCollection<LogRow>(items);
            Log.ItemsSource=visible;
            if(Follow.IsChecked==true)ScrollEnd();
            UpdateStats();
        }
        void ApplySearch(){
            typing.Stop();
            if(tab.vt){VtFind(1);return;}
            query=Search.Text;PreparePattern();filter=Only.IsChecked==true && query.Length>0 && findPattern!=null;
            SetAppearance();Rebuild();
        }
        void UpdateHits(){
            if(tab.vt){Hits.Text=Search.Text.Length==0?"":tab.vtHits;Prev.IsEnabled=Next.IsEnabled=Search.Text.Length>0;return;}
            if(findPattern!=null && findPattern.Error!=null){Hits.Text="表达式有误";Hits.ToolTip=findPattern.Error;Prev.IsEnabled=Next.IsEnabled=false;return;}
            Hits.ToolTip=null;
            int x=matches.BinarySearch(Log.SelectedIndex);
            Hits.Text=query.Length==0?"":(x>=0?(x+1)+"/":"")+matches.Count+" 行";
            Prev.IsEnabled=Next.IsEnabled=matches.Count!=0;
        }
        void Find(int direction){
            if(tab.vt){typing.Stop();VtFind(direction);return;}
            if(typing.IsEnabled)ApplySearch();
            if(matches.Count==0)return;
            int start=Log.SelectedIndex;
            int i=matches.BinarySearch(start);
            if(i<0)i=direction>0?~i:~i-1;
            else i+=direction;
            if(start<0)i=direction>0?0:matches.Count-1;
            Follow.IsChecked=false;
            Log.SelectedIndex=matches[(i+matches.Count)%matches.Count];Log.ScrollIntoView(Log.SelectedItem);
            UpdateHits();
        }
        void ScrollEnd(){if(scroller!=null)scroller.ScrollToEnd();}
        void ScrollChanged(object sender,ScrollChangedEventArgs e){
            if(e.ExtentHeightChange==0 && e.ViewportHeightChange==0 && e.VerticalChange<0 && e.VerticalOffset+e.ViewportHeight<e.ExtentHeight-2)
                Follow.IsChecked=false;
        }
        void CopyRows(){
            if(Log.SelectedItems.Count==0)return;
            bool stamp=ShowTime.IsChecked==true;
            try {Clipboard.SetText(string.Join(Environment.NewLine,Log.SelectedItems.Cast<LogRow>().OrderBy(r=>r.Number).Select(r=>r.ToText(stamp))));}
            catch(Exception e){Alert(e.Message);}
        }

        void ChooseLog(){
            var dlg=new Microsoft.Win32.OpenFileDialog{Title="打开日志（按当前接收格式解析）",Filter="日志及数据|*.log;*.txt;*.bin;*.csv|全部文件|*.*"};
            if(dlg.ShowDialog(window)==true)OpenPath(dlg.FileName);
        }
        void OpenPath(string path){
            if(!CanChangeTab())return;
            if(string.Equals(Path.GetExtension(path),".xsh",StringComparison.OrdinalIgnoreCase)){ImportXsh(window,new[]{path});return;}
            if(string.Equals(Path.GetExtension(path),".qblx",StringComparison.OrdinalIgnoreCase)){ImportCommands(path);return;}
            if(tab.Remote || tab.Running || tab.vt || tab.all.Count>0 || tab.unsaved || tab.offline!=null)NewSession();
            if(!tab.Remote && !tab.Running && !tab.unsaved)ReadLog(path,-1);
        }
        async void ReadLog(string path,int requested){
            if(busy||tab.Running)return;
            loading=new CancellationTokenSource();
            var token=loading.Token;busy=true;UpdateEnabled();UpdateStats();
            int mode=Mode.SelectedIndex;
            int index=Math.Max(requested,0);
            try{
                var file=requested<0?await Task.Run(()=>new LogFile(path,mode,token)):tab.offline;
                var items=await Task.Run(()=>file.ReadPage(index,token));
                if(exiting)return;
                if(requested<0)Reset();
                tab.page=index;tab.offline=file;
                tab.all=items;tab.tail=null;Follow.IsChecked=false;
                Format.Text=modeNames[file.Mode];
                SourceTitle.Text="本地日志";SetStatus("文件浏览",1);
                Bytes.Text=Size(file.Size);Disk.Text="只读";
                Rebuild();RenderSessions();
                if(scroller!=null)scroller.ScrollToTop();
                if(requested>=0 && tab.navigateRow>=0){JumpToRow(tab.navigateRow);tab.navigateRow=-1;}
            }catch(OperationCanceledException){}
            catch(Exception ex){Alert("读取失败\n"+ex.Message);}
            finally{loading.Dispose();loading=null;busy=false;UpdateEnabled();UpdateStats();}
        }
        async void SaveView(){
            if(!Export.IsEnabled)return;
            if(!tab.Remote && !RequireName())return;
            string suggested=tab.Remote || tab.offline!=null || Ports.SelectedIndex<=0 || tab.demoMode ?
                "View_"+DateTime.Now.ToString("yyyyMMdd_HHmmss")+".log" : ExampleName(NamePattern);
            var dlg=new Microsoft.Win32.SaveFileDialog{Title="仅导出当前视图（含筛选条件）",FileName=suggested,Filter="日志|*.log|文本|*.txt"};
            if(dlg.ShowDialog(window)!=true)return;
            string path=dlg.FileName;
            if(tabs.Any(x=>string.Equals(path,x.capturePath,StringComparison.OrdinalIgnoreCase) || (x.offline!=null && path.Equals(x.offline.Path,StringComparison.OrdinalIgnoreCase)))){
                Alert("请选择其他文件名，避免覆盖源日志。");return;
            }
            var copy=visible.ToArray();bool time=ShowTime.IsChecked==true;
            exporting=true;UpdateStats();
            try{
                await Task.Run(delegate{
                    using(var writer=new StreamWriter(path,false,new UTF8Encoding(true)))foreach(var row in copy)writer.WriteLine(time && row.Stamp.Length>0?row.FileText():row.Message);
                });
                if(!exiting)Alert("已导出 "+copy.Length.ToString("N0")+" 行到\n"+path);
            }catch(Exception ex){Alert("导出失败\n"+ex.Message);}
            finally{exporting=false;UpdateStats();if(exiting && !tabs.Any(x=>x.Running))window.Close();}
        }
    }
}
