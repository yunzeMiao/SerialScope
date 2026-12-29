using System;
using System.Text;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Threading;
using System.Threading.Tasks;

namespace SerialScope {
    internal sealed partial class ConsoleWindow {
        CancellationTokenSource batchStop;
        readonly List<string> recording=new List<string>();
        SerialTab captureCommands;
        void RememberSent(SerialTab s,string text,string suffix){
            // Explicit opt-in recording of the command pane only. Raw terminal events are always excluded.
            if(s!=captureCommands || text.Length==0)return;
            if(recording.Count<5000){
                recording.Add(text);
                int n=Array.IndexOf(Library.endings,suffix);
                recordedSteps.Add("EOL "+SequenceStep.Eols[Math.Max(0,n)]+"\r\nSEND "+text);
            }
            if(recording.Count>=5000)captureCommands=null;
        }
        void RecordingMenu(){
            var m=Popup(Get<Button>("Tools"));
            if(captureCommands==null){
                m.Items.Add(ActionItem("开始录制本会话指令",delegate{
                    if(!Confirm("录制「"+tab.Caption()+"」中通过命令窗、快捷命令发送的明文指令？不记录终端按键。已有录制将清空。"))return;
                    recording.Clear();recordedSteps.Clear();captureCommands=tab;UpdateStats();
                },"","",tab.CanSend));
            }else{
                m.Items.Add(ActionItem("停止录制  ·  "+captureCommands.Caption(),delegate{
                    captureCommands=null;UpdateStats();
                    if(recording.Count>0)ComposeDialog(string.Join("\r\n",recording));
                }));
            }
            m.Items.Add(ActionItem("预览 / 回放录制（"+recording.Count+" 条）",()=>ComposeDialog(string.Join("\r\n",recording)),"","",recording.Count!=0));
            m.Items.Add(ActionItem("调试脚本（可追加录制步骤）",SequenceDialog));
            m.Items.Add(ActionItem("从发送历史撰写",()=>ComposeDialog(string.Join("\r\n",tab.history.Select(x=>x.Text))),"","",tab.history.Count!=0));
            m.Items.Add(ActionItem("清除录制",()=>{captureCommands=null;recording.Clear();recordedSteps.Clear();UpdateStats();},"","",recording.Count>0));
            MenuOpen(m);
        }
        void ComposeDialog(){ComposeDialog(input.Text);}
        void ComposeDialog(string initial,int initialSuffix=-1){
            if(batchStop!=null){
                batchStop.Cancel();
                return;
            }
            var d=new ToolDialog(this,"撰写与同步发送","每行一条指令。可先编辑、保存为文本，确认目标后再发送。同步仅对本次任务有效。",716,900);
            var choices=new List<Tuple<SerialTab,CheckBox>>();
            Label(d.Body,"目标会话");
            var selector=new WrapPanel();
            foreach(var s in tabs){
                if(s.Remote && (s.profile.Target.Kind=="SFTP" || s.profile.Target.Kind=="SCP" || s.profile.Target.Kind=="隧道" || s.profile.Target.Kind=="FTP"))continue;
                var check=Flag(selector,"#"+s.number+"  "+s.Caption(),s==tab && s.CanSend);
                check.ToolTip=Tip(s.profile,s);check.IsEnabled=s.CanSend;
                choices.Add(Tuple.Create(s,check));
            }
            d.Body.Children.Add(new ScrollViewer{Content=selector,MaxHeight=112,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
            var script=Area(d.Body,"指令内容",initial,1048576,194);
            var options=Columns(d.Body);
            var suffix=Pick(options[0],"每行结束符",initialSuffix<0?ending.SelectedIndex:initialSuffix,Library.labels);
            var ms=Field(options[1],"行间隔（毫秒）","250",5);
            var flags=Row(d.Body);var blank=Flag(flags,"保留空行",false);
            var tools=Row(d.Body);
            tools.Children.Add(ToolButton("打开文本文件…",delegate{
                var file=new Microsoft.Win32.OpenFileDialog{Filter="文本|*.txt;*.cmd;*.sh;*.log;*.csv|所有文件|*.*"};
                if(file.ShowDialog(d.Dialog)!=true)return;
                try{
                    if(new FileInfo(file.FileName).Length>1048576)throw new InvalidDataException("文件请限制在 1 MiB 内。");
                    var text=File.ReadAllText(file.FileName,new UTF8Encoding(false,true));
                    if(text.Contains('\0'))throw new InvalidDataException("仅支持 UTF-8 或带 BOM 的文本。");
                    script.Text=text;d.Problem("");
                }catch(Exception error){d.Problem(error.Message);}
            }));
            tools.Children.Add(ToolButton("另存为…",delegate{
                var file=new Microsoft.Win32.SaveFileDialog{FileName="commands.txt",Filter="UTF-8 文本|*.txt"};
                if(file.ShowDialog(d.Dialog)==true)try{File.WriteAllText(file.FileName,script.Text,new UTF8Encoding(false));}catch(Exception ex){d.Problem(ex.Message);}
            }));
            tools.Children.Add(ToolButton("追加最近指令",delegate{
                if(tab.history.Count>0)script.AppendText((script.Text.Length==0?"":"\r\n")+tab.history.Last().Text);
            }));
            var summary=Info(d.Body,"");summary.Text="只向勾选的会话发送。请先完成各终端登录。需要中止时点底部「停止」。";
            d.Act("取消",()=>d.Dialog.Close());
            d.Act("填入命令窗",delegate{
                string text=script.Text.TrimEnd('\r','\n');
                if(text.Length>8192 || text.Any(char.IsControl)){d.Problem("只能填入不超过 8192 个字符的单行指令。");return;}
                input.Text=text;ending.SelectedIndex=suffix.SelectedIndex;d.Dialog.Close();
            });
            List<SerialTab> targets=null;string[] values=null;int delay=0;string endingText="";
            d.Act("核对并发送",delegate{
                try{
                    targets=choices.Where(x=>x.Item2.IsChecked==true).Select(x=>x.Item1).ToList();
                    if(targets.Count==0 || targets.Any(x=>!tabs.Contains(x) || !x.CanSend))throw new InvalidDataException("请勾选已连接的目标会话。");
                    delay=Number(ms.Text,"行间隔",20,60000);endingText=Library.endings[suffix.SelectedIndex];
                    var lines=script.Text.Replace("\r\n","\n").Replace('\r','\n').Split('\n');
                    if(lines.Length>1 && lines.Last()=="")lines=lines.Take(lines.Length-1).ToArray();
                    values=lines.Where(x=>x.Length>0 || blank.IsChecked==true).ToArray();
                    if(values.Length==0 || values.Length>10000 || values.Any(x=>x.Length>8192 || x.Any(char.IsControl) || x.Length+endingText.Length==0))
                        throw new InvalidDataException("请使用 1 到 10000 行纯文本，每行最多 8192 个字符，不包含制表符或控制字符。");
                    foreach(var dest in targets)if(!dest.Remote)foreach(string text in values)Library.Encode(text,endingText,dest.active.Mode);
                    string names=string.Join("\n",targets.Select(x=>"#"+x.number+"  "+x.Caption()+"    "+(x.demoMode?"模拟":x.Remote?x.profile.Target.Caption():x.active.Port)));
                    bool danger=values.Any(x=>Danger.IsMatch(x));
                    string sample=values.Length<5?string.Join("\n",values):string.Join("\n",values.Take(3))+"\n…\n"+values.Last();
                    if(sample.Length>440)sample=sample.Substring(0,440)+"…";
                    if(MessageBox.Show(d.Dialog,(danger?"包含可能更改设备状态的命令。\n":"")+"向以下 "+targets.Count+" 个目标各发送 "+values.Length+" 行，间隔 "+delay+" ms。请确认所有终端均已登录。\n\n"+names+"\n\n"+sample+"\n\n确定发送？","确认发送目标",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)==MessageBoxResult.Yes)d.Finish();
                }catch(Exception ex){d.Problem(ex.Message);}
            },true);
            if(d.Display(script))RunBatch(targets,values,endingText,delay);
        }
        static bool BatchSend(SerialTab target,string text,string suffix){
            if(!target.CanSend)return false;
            if(target.Remote)return target.channel.Send(text+RemoteEnding(suffix),text.Length>0?text:"〈换行〉");
            return target.receiver.QueueSend(Library.Encode(text,suffix,target.active.Mode),text.Length>0?text:"〈换行〉");
        }
        string progressNote="";
        void ShowBatch(bool running){
            var label=Get<TextBlock>("ComposeText");var button=Get<Button>("Compose");
            button.Background=running?Tone("DangerBg"):Brush("Transparent");
            label.Text=running?"停止":"撰写";
            label.Visibility=Show(running || window.ActualWidth>=1190);
            button.ToolTip=running?"立即停止脚本或分行发送，已提交的指令不会撤回":"撰写多行指令、发送文本文件或同步到选定会话";
        }
        async void RunBatch(List<SerialTab> targets,string[] lines,string suffix,int delay){
            if(batchStop!=null || targets==null || targets.Count==0)return;
            var ids=targets.Select(x=>(object)x.receiver??x.channel).ToArray();
            var cancel=batchStop=new CancellationTokenSource();var token=cancel.Token;
            ShowBatch(true);
            int sent=0;
            try{
                for(int i=0;i<lines.Length;i++){
                    progressNote="分行发送 "+(i+1)+"/"+lines.Length+"  ·  "+targets.Count+" 个会话";UpdateStats();
                    for(int j=0;j<targets.Count;j++){
                        var dest=targets[j];
                        for(int retry=0;;retry++){
                            token.ThrowIfCancellationRequested();
                            if(!tabs.Contains(dest) || !dest.CanSend || ids[j]!=((object)dest.receiver??dest.channel))throw new IOException(dest.Caption()+" 的连接已改变。");
                            if(BatchSend(dest,lines[i],suffix)){sent++;break;}
                            if(retry>=80)throw new IOException(dest.Caption()+" 正忙。");
                            await Task.Delay(20,token);
                        }
                    }
                    if(i+1<lines.Length)await Task.Delay(delay,token);
                }
                progressNote="已提交 "+sent+" 条指令";
            }catch(OperationCanceledException){progressNote="已停止，已提交 "+sent+" 条";}
            catch(Exception e){progressNote="发送任务已中止。"+e.Message;}
            finally{
                cancel.Dispose();batchStop=null;ShowBatch(false);
                if(!exiting){UpdateStats();DismissProgress(progressNote);}
            }
        }
        async void DismissProgress(string value){
            await Task.Delay(4500);
            if(!exiting && batchStop==null && progressNote==value){progressNote="";UpdateStats();}
        }
        IEnumerable<Tuple<string,CommandNode>> CommandPaths(CommandNode n,string before){
            if(n.Children==null){yield return Tuple.Create(before+n.Name,n);yield break;}
            foreach(var cmd in n.Children)
                foreach(var x in CommandPaths(cmd,before+(n==root?"":n.Name+" / ")))yield return x;
        }
        void BindingsDialog(){
            var d=new ToolDialog(this,"快捷键与别名","按选中的组合键填入命令，或输入别名按 Ctrl+Space 展开。已绑定的按键由本机处理，核对后按回车发送。",754,818);
            var entries=CommandPaths(root,"").ToArray();
            var options=new List<string>{"未绑定"};options.AddRange(entries.Select(x=>x.Item1));
            var boxes=new List<ComboBox>();var names=new List<TextBox>();var keys=new List<ComboBox>();
            for(int i=0;i<9;i++){
                var cells=Columns(d.Body,0.34);
                var pair=Columns(cells[1],2.2);
                keys.Add(Pick(cells[0],"按键 "+(i+1),Array.IndexOf(bindingNames,preferences.Keys[i]),bindingNames));
                boxes.Add(Pick(pair[0],"快速命令",Math.Max(0,options.IndexOf(preferences.Shortcuts[i])),options.ToArray()));
                names.Add(Field(pair[1],"别名",preferences.Aliases[i],40));
            }
            d.Buttons("保存",delegate{
                var custom=keys.Select(x=>x.Text).ToArray();
                if(!ValidKeys(custom)){d.Problem("快捷键不能重复。");return;}
                var aliases=names.Select(x=>x.Text.Trim()).ToArray();
                var used=aliases.Where(x=>x!="").ToArray();
                if(used.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=used.Length){d.Problem("别名不能重复。");return;}
                preferences.Keys=custom;
                for(int i=0;i<9;i++){preferences.Shortcuts[i]=boxes[i].SelectedIndex==0?"":boxes[i].SelectedItem.ToString();preferences.Aliases[i]=aliases[i];}
                foreach(var t in tabs)ApplyTerminalTheme(t);
                SaveTools();d.Finish();
            });
            d.Display();
        }
        void InvokeBinding(int n){
            var path=preferences.Shortcuts[n];
            var entry=CommandPaths(root,"").FirstOrDefault(x=>x.Item1==path);
            if(entry==null){BindingsDialog();return;}
            Fill(entry.Item2);
        }
    }
}
