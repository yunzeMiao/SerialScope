// Compiled only by check.ps1. Test the real WPF event handlers with a simulated tab.receiver.
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace SerialScope
{
    internal sealed partial class ConsoleWindow
    {
        static void WaitForUI(int ms){
            var frame=new DispatcherFrame();
            var delay=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(ms)};
            delay.Tick+=delegate{delay.Stop();frame.Continue=false;};
            delay.Start();
            Dispatcher.PushFrame(frame);
        }
        static void CheckClick(bool success,string description){
            if(!success)throw new Exception(description);
            Console.WriteLine("OK "+description);
        }
        static void MouseEvent(UIElement target,RoutedEvent type,int count){
            var args=new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.Left){RoutedEvent=type};
            typeof(MouseButtonEventArgs).GetProperty("ClickCount").SetValue(args,count,null);
            target.RaiseEvent(args);
        }
        static void ClickOn(TreeViewItem item,int count){
            var head=(StackPanel)item.Header;
            var target=head.Children[head.Children.Count-1];
            MouseEvent(target,Mouse.PreviewMouseDownEvent,count);
            item.IsSelected=true;
            MouseEvent(target,Mouse.PreviewMouseUpEvent,1);
        }
        static void ClickGroupHeader(TreeViewItem item,int count){
            // Include the bubbling event: WPF itself focuses and expands the item.
            var target=((StackPanel)item.Header).Children[1];
            MouseEvent(target,Mouse.PreviewMouseDownEvent,count);
            MouseEvent(target,Mouse.MouseDownEvent,count);
            MouseEvent(target,Mouse.PreviewMouseUpEvent,count);
            MouseEvent(target,Mouse.MouseUpEvent,count);
        }
        void CommandScrollChecks(){
            var original=root;
            var col=Get<ColumnDefinition>("CmdColumn");
            var width=col.Width;
            var scroll=Descendant<ScrollViewer>(tree);
            int horizontalChanges=0;
            ScrollChangedEventHandler watch=delegate(object sender,ScrollChangedEventArgs args){
                if(Math.Abs(args.HorizontalChange)>0.001)horizontalChanges++;
            };
            try{
                col.Width=new GridLength(300);
                root=CommandNode.Group("All");
                var board=CommandNode.Group("Example");
                var folder=CommandNode.Group("Group A");folder.Expanded=false;
                folder.Children.Add(new CommandNode{Name="Short",Text="ping",Ending="\r\n"});
                var adjacent=CommandNode.Group("Group B");
                for(int i=0;i<45;i++)
                    adjacent.Children.Add(new CommandNode{Name=i==0?new string('W',100):"Entry "+i,Text="read",Ending="\r\n"});
                root.Children.Add(board);board.Children.Add(folder);board.Children.Add(adjacent);
                RenderTree(null);WaitForUI(100);
                var parent=(TreeViewItem)((TreeViewItem)tree.Items[0]).Items[0];
                var groupItem=(TreeViewItem)parent.Items[0];
                var entries=(TreeViewItem)parent.Items[1];
                var last=(TreeViewItem)entries.Items[entries.Items.Count-1];
                scroll.ScrollToHome();WaitForUI(60);
                CheckClick(scroll.ScrollableWidth>100 && scroll.ScrollableHeight>0 && !groupItem.IsExpanded,"oversized nested command tree");
                scroll.ScrollChanged+=watch;
                ClickGroupHeader(groupItem,1);WaitForUI(50);
                CheckClick(groupItem.IsSelected && !groupItem.IsExpanded && scroll.HorizontalOffset==0 && horizontalChanges==0,"folder focus keeps left edge visible");
                ClickGroupHeader(groupItem,2);WaitForUI(80);
                CheckClick(groupItem.IsExpanded && folder.Expanded && scroll.HorizontalOffset==0 && horizontalChanges==0,"folder double click expands without horizontal movement");
                scroll.ScrollToHorizontalOffset(37);WaitForUI(70);
                var offset=scroll.HorizontalOffset;horizontalChanges=0;
                RightClick(entries);WaitForUI(50);
                ClickGroupHeader(groupItem,1);ClickGroupHeader(groupItem,2);WaitForUI(80);
                CheckClick(offset>0 && !groupItem.IsExpanded && !folder.Expanded && scroll.HorizontalOffset==offset && horizontalChanges==0,"right click and collapse retain a manual horizontal offset");
                last.Focus();last.BringIntoView();WaitForUI(80);
                double bottom=scroll.VerticalOffset;
                CheckClick(bottom>0 && scroll.HorizontalOffset==offset && horizontalChanges==0,"offscreen command scrolls down only");
                groupItem.Focus();groupItem.BringIntoView();WaitForUI(80);
                CheckClick(scroll.VerticalOffset<bottom && scroll.HorizontalOffset==offset && horizontalChanges==0,"returning to a group scrolls up only");
                scroll.ScrollToLeftEnd();WaitForUI(70);
                CheckClick(scroll.HorizontalOffset==0 && horizontalChanges>0,"manual horizontal scrolling still works");
            }finally{
                scroll.ScrollChanged-=watch;
                root=original;col.Width=width;RenderTree(null);WaitForUI(100);
            }
        }
        ContextMenu RightClick(TreeViewItem item){
            var head=(StackPanel)item.Header;
            var target=head.Children[head.Children.Count-1];
            target.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.Right){RoutedEvent=Mouse.PreviewMouseDownEvent});
            var args=(ContextMenuEventArgs)Activator.CreateInstance(typeof(ContextMenuEventArgs),BindingFlags.NonPublic|BindingFlags.Instance,
                null,new object[]{target,true,10.0,10.0},null);
            target.RaiseEvent(args);
            CheckClick(!args.Handled && selected==item.Tag && tree.ContextMenu.Items.Count>0,"right click selects the intended item");
            return tree.ContextMenu;
        }
        static MenuItem Option(ItemsControl menu,string prefix){
            return menu.Items.OfType<MenuItem>().Single(x=>x.Header.ToString().StartsWith(prefix+"("));
        }
        static void InvokeItem(MenuItem opt){
            if(!opt.IsEnabled)throw new Exception("Disabled menu action: "+opt.Header);
            opt.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        }
        void ClickTests(){
            window.ShowInTaskbar=false;
            window.ShowActivated=false;
            window.WindowStartupLocation=WindowStartupLocation.Manual;
            window.Left=-17000;window.Top=-17000;
            window.Show();WaitForUI(120);
            CheckClick(NamePattern=="{COM}_yyyyMMdd_HHmmss" && patternList.SelectedIndex==0 && dark,"new defaults keep port and use dark theme");
            CommandScrollChecks();
            Start(true);WaitForUI(750);
            CheckClick(tab.demoMode && send.IsEnabled,"simulation only");
            var group=(TreeViewItem)tree.Items[0];
            var a=(TreeViewItem)group.Items[0];
            var b=(TreeViewItem)group.Items[1];
            var settle=(int)singleClickTimer.Interval.TotalMilliseconds+250;
            ClickOn(a,1);WaitForUI(settle);
            CheckClick(input.Text=="read" && ending.SelectedIndex==0 && tab.receiver.Take().TxBytes==0,"single click fills without sending");
            input.Text="unsent";ending.SelectedIndex=1;
            int edits=0;
            input.TextChanged+=delegate{edits++;};
            ending.SelectionChanged+=delegate{edits++;};
            ClickOn(a,1);WaitForUI(30);ClickOn(a,2);
            WaitForUI(settle);
            CheckClick(edits==0 && input.Text=="unsent" && ending.SelectedIndex==1,"draft and ending never change");
            CheckClick(tab.receiver.Take().TxBytes==6 && tab.history.Count==1 && tab.history[0].Text=="read" && tab.history[0].Ending=="\r\n","double click sends saved command once with CRLF");
            CheckClick(visible.Count(r=>r.IsTransmission)==1 && visible.Single(r=>r.IsTransmission).Message=="[TX]  read","exactly one TX line with the actual command");
            ClickOn(b,1);ClickOn(b,2);ClickOn(b,3);WaitForUI(settle);
            CheckClick(tab.receiver.Take().TxBytes==10 && edits==0 && tab.history.Count==2 && tab.history[1].Ending=="","no terminator and no extra action on third click");
            ClickOn(group,1);ClickOn(group,2);WaitForUI(100);
            CheckClick(tab.receiver.Take().TxBytes==10 && edits==0,"group double click never sends");
            ClickOn(a,1);ClickOn(b,2);WaitForUI(settle);
            CheckClick(tab.receiver.Take().TxBytes==10 && input.Text=="ping" && ending.SelectedIndex==3,"two different items never count as a double click");
            input.Text="old draft";
            ClickOn(a,1);
            MouseEvent(send,Mouse.PreviewMouseDownEvent,1);
            send.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitForUI(settle);
            CheckClick(tab.receiver.Take().TxBytes==16 && input.Text=="" && tab.history[2].Text=="read","fast single click followed by Send uses selected text");
            CheckClick(visible.Count(r=>r.IsTransmission)==3,"manual send also logged once");
            input.Text="preserve me";ending.SelectedIndex=2;
            ClickOn(a,1);
            var menu=RightClick(b);
            WaitForUI(settle);
            CheckClick(input.Text=="preserve me" && ending.SelectedIndex==2 && tab.receiver.Take().TxBytes==16,"right click cancels pending fill, no send");
            CheckClick(Option(menu,"编辑").IsEnabled && Option(menu,"删除").IsEnabled && !Option(menu,"粘贴").IsEnabled,"edit/delete enabled for commands");
            TogglePause();
            int countBefore=visible.Count;
            InvokeItem((MenuItem)Option(menu,"执行").Items[0]);WaitForUI(settle);
            CheckClick(visible.Count==countBefore && tab.all.Count(r=>r.IsTransmission)==4,"TX received while display paused");
            TogglePause();
            CheckClick(visible.Count(r=>r.Message=="[TX]  ping")==2 && input.Text=="preserve me","resumed TX from menu");
            Search.Text="[TX]";Only.IsChecked=true;ApplySearch();
            CheckClick(visible.Count==4 && visible.All(x=>x.IsTransmission) && visible[0].ToText(true).Contains("] [TX]  read"),"TX filter and exported text");
            Search.Clear();Only.IsChecked=false;ApplySearch();
            CheckClick(tab.all.Select(r=>r.Number).Distinct().Count()==tab.all.Count && tab.all.Last().Number==tab.totalLines,"RX and TX share a unique sequence");
            InvokeItem(Option(RightClick(b),"复制"));
            var rootMenu=RightClick(group);
            CheckClick(!Option(rootMenu,"删除").IsEnabled && !Option(rootMenu,"编辑").IsEnabled,"root command group protected");
            InvokeItem(Option(rootMenu,"粘贴"));WaitForUI(130);
            CheckClick(root.CountCommands()==3 && root.Children.Last().Text=="ping" && root.Children.Last().Ending=="","pasted copy preserves text and ending");
            group=(TreeViewItem)tree.Items[0];
            InvokeItem(Option(RightClick((TreeViewItem)group.Items[0]),"剪切"));
            CheckClick(root.CountCommands()==3,"cut is not destructive");
            InvokeItem(Option(RightClick((TreeViewItem)group.Items[1]),"粘贴"));WaitForUI(120);
            RefreshTree();
            CheckClick(root.CountCommands()==3 && root.Children[1].Text=="read" && root.Children[0].Text=="ping","cut/paste persists on refresh");
            MultiSessionChecks();
            FeatureTests();
            AppearanceTests();
            Stop();WaitForUI(500);window.Close();
        }
        void AppearanceTests(){
            input.Text="keep this draft";
            Search.Text="[TX]";Only.IsChecked=true;ApplySearch();
            var active=tab.receiver;
            var before=tab.totalLines;
            var lastBrush=window.Foreground;
            Get<Button>("Day").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));WaitForUI(550);
            CheckClick(!dark && window.Foreground!=lastBrush && tab.receiver==active && tab.totalLines>before && visible.All(x=>x.IsTransmission) && input.Text=="keep this draft","day mode retains active receiver, filter, TX and draft");
            Get<Button>("Night").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));WaitForUI(180);
            CheckClick(dark && tab.receiver==active && Search.Text=="[TX]","return to dark without switching session");
            SetConfig(true);patternList.SelectedIndex=3;
            customName.Text="old/other";
            CheckClick(!RefreshNamePreview() && !RequireName(),"invalid format blocked in editor");
            customName.Text="板卡_{COM}_{baud}_yyyyMMdd_HHmmss";
            CheckClick(RefreshNamePreview() && Get<TextBlock>("NamePreview").Text.Contains("板卡_COM") && tab.active.NamePattern==LogNaming.Default,"custom preview, active capture unchanged");
            ChangeTheme(false);
            var reopened=new ConsoleWindow(home);
            CheckClick(!reopened.dark && reopened.NamePattern==customName.Text && reopened.patternList.SelectedIndex==3,"theme and custom name persisted");
            reopened.patternList.SelectedIndex=0;
            CheckClick(reopened.NamePattern==LogNaming.Default,"restoring default format");
            reopened.patternList.SelectedIndex=3;
            CheckClick(reopened.NamePattern==customName.Text,"custom name remembered after changing preset");
            reopened.Window.Close();
        }
        void MultiSessionChecks(){
            var first=tab;
            input.Text="first draft";ending.SelectedIndex=3;
            Search.Text="ping";Only.IsChecked=true;ApplySearch();TogglePause();
            int frozen=visible.Count;long before=first.totalLines;
            NewSession();var second=tab;
            CheckClick(first!=second && input.Text=="" && Search.Text=="" && !send.IsEnabled,"new tab independent of previous draft and filter");
            Baud.Text="921600";Mode.SelectedIndex=1;
            Start(true);WaitForUI(500);
            CheckClick(tab.receiver!=null && tab.receiver!=first.receiver && tab.demoMode && tab.active.Baud==921600,"two serial workers");
            input.Text="second only";SendCommand();WaitForUI(700);
            input.Text="second draft";ending.SelectedIndex=2;
            CheckClick(tab.all.Any(r=>r.Message=="[TX]  second only") && !first.all.Any(r=>r.Message.Contains("second only")),"send routed to selected worker only");
            NewSession();var third=tab;
            Start(true);WaitForUI(650);
            CheckClick(first.totalLines>before && second.totalLines>1 && third.totalLines>1 && tabs.Count==3,"three live sessions continued in parallel");
            SelectTab(first);WaitForUI(160);
            CheckClick(tab==first && input.Text=="first draft" && ending.SelectedIndex==3 && Search.Text=="ping" && Only.IsChecked==true && tab.snapshot!=null && visible.Count==frozen,"per-tab search, pause, draft and suffix restored");
            TogglePause();SelectTab(second);WaitForUI(100);
            CheckClick(input.Text=="second draft" && ending.SelectedIndex==2 && Baud.Text=="921600" && Mode.SelectedIndex==1 && tab.history.Count==1,"second draft, baud, mode and history restored");
            CloseTab(third);WaitForUI(600);
            CheckClick(tabs.Count==2 && tab==second && first.receiver!=null && second.receiver!=null && third.receiver==null,"closing a background tab leaves others live");
            CloseTab(second);WaitForUI(650);
            CheckClick(tabs.Count==1 && tab==first && first.receiver!=null,"closing active tab returns to remaining tab");
            NewSession();var profileTab=tab;
            var p=profileTab.profile;p.Port="COM999";p.Baud="2000000";p.Name="test fixture";p.SaveTx=false;
            ApplyProfile(p);
            CheckClick(SaveProfile(tab,false) && File.Exists(profilePath),"save session profile without opening hardware");
            CloseTab(profileTab);saved.Clear();ReadProfiles();var savedProfile=saved.Single();
            OpenProfile(savedProfile);
            CheckClick(tab.receiver==null && Ports.Text=="COM999" && Baud.Text=="2000000" && SaveTx.IsChecked==false && tab.Caption()=="test fixture","reopened session preserves settings without auto-connect");
            CloseTab(tab);WaitForUI(150);
            CheckClick(tab==first && tab.receiver!=null,"original session still running");
        }
        [STAThread] static int Main(string[] args){
            try {
                var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
                System.Threading.SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
                AppDomain.CurrentDomain.UnhandledException+=delegate(object sender,UnhandledExceptionEventArgs detail){
                    var problem=detail.ExceptionObject as Exception;
                    if(problem!=null){Console.Error.WriteLine(problem.GetType().FullName);Console.Error.WriteLine(problem.Message);Console.Error.WriteLine(problem.StackTrace);}
                };
                string dir=Path.Combine(args[0],Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(dir);
                var pristine=new ConsoleWindow(Path.Combine(dir,"empty"));
                CheckClick(pristine.root.CountCommands()==0 && pristine.saved.Count==0,"new profile has no preloaded commands or saved sessions");
                CheckClick(pristine.tabs.Count==1 && !pristine.tab.Running && string.IsNullOrEmpty(pristine.input.Text),"empty startup is idle");
                pristine.window.Close();
                var library=Library.NewRoot();
                library.Children.Add(new CommandNode{Name="Read test",Text="read",Ending="\r\n"});
                library.Children.Add(new CommandNode{Name="Ping test",Text="ping",Ending=""});
                Library.Write(Path.Combine(dir,"commands.json"),library);
                new ConsoleWindow(dir).ClickTests();
                app.Shutdown();return 0;
            }catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        }
    }
}
