using System;
using System.Windows;
using System.Windows.Controls;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Text;
using System.Diagnostics;

namespace SerialScope {
    // A bounded, linear sequence of explicit terminal operations. Parsing never sends anything.
    internal sealed class SequenceStep {
        public string Operation,Value,Suffix;
        public int Line,Milliseconds;
        public TextPattern Pattern;
        public byte[] Data;
        internal static readonly string[] Eols={"CRLF","LF","CR","NONE","CRLF2","CRLF3"};
        public override string ToString(){
            if(Operation=="SEND")return "发送    ["+Eols[Array.IndexOf(Library.endings,Suffix)]+"]    "+Value;
            if(Operation=="HEX")return "HEX    "+Data.Length+" B    "+Value;
            if(Operation=="DELAY")return "延时    "+Milliseconds+" ms";
            return (Operation=="WAIT"?"等待文本":"等待正则")+"    "+Milliseconds+" ms    "+Value;
        }
        public static List<SequenceStep> Parse(string input,string argument,string suffix,bool serial,int mode){
            if(input.Length>262144 || argument.Length>2048 || argument.Any(char.IsControl))throw new FormatException("脚本或参数过长，参数必须为单行。");
            var steps=new List<SequenceStep>();int line=0;
            foreach(string row in input.Replace("\r\n","\n").Replace('\r','\n').Split('\n')){
                line++;
                var s=row.TrimStart();
                if(s.Length==0 || s[0]=='#')continue;
                if(steps.Count>=2000)throw new FormatException("脚本最多 2000 步。");
                try{
                    int p=s.IndexOf(' ');
                    string op=(p<0?s:s.Substring(0,p)).ToUpperInvariant();
                    string value=p<0?"":s.Substring(p+1).Replace("\u0024{1}",argument);
                    if(s.Contains("\u0024{1}") && argument=="")throw new FormatException("此行引用参数，请先填写参数值。");
                    if(value.Length>8192 || value.Any(char.IsControl))throw new FormatException("每行最多 8192 个可打印字符。");
                    if(op=="EOL"){
                        int n=Array.IndexOf(Eols,value.Trim().ToUpperInvariant());
                        if(n<0)throw new FormatException("支持 CRLF、LF、CR、NONE、CRLF2、CRLF3。");
                        suffix=Library.endings[n];continue;
                    }
                    var step=new SequenceStep{Line=line,Operation=op,Value=value,Suffix=suffix};
                    if(op=="WAIT" || op=="EXPECT" || op=="DELAY"){
                        int j=value.IndexOf(' ');
                        int ms;
                        if(!int.TryParse(op=="DELAY" || j<0?value:value.Substring(0,j),out ms) || ms<1 || ms>600000)
                            throw new FormatException("等待时间应为 1 至 600000 毫秒。");
                        step.Milliseconds=ms;
                        if(op!="DELAY"){
                            if(j<0 || j==value.Length-1)throw new FormatException("请指定要等待的返回内容。");
                            step.Value=value.Substring(j+1);
                            step.Pattern=new TextPattern(step.Value,op=="EXPECT",true);
                            if(step.Pattern.Error!=null)throw new FormatException(step.Pattern.Error);
                        }
                    }else if(op=="SEND"){
                        if(value.Length+suffix.Length==0)throw new FormatException("发送内容为空。");
                        if(serial)Library.Encode(value,suffix,mode);
                    }else if(op=="HEX"){
                        if(!serial)throw new FormatException("HEX 仅限串口。");
                        step.Data=ConsoleWindow.DecodeHex(value);step.Value=BitConverter.ToString(step.Data).Replace('-',' ');
                    }else throw new FormatException("未知步骤。仅支持 SEND、WAIT、EXPECT、DELAY、EOL、HEX。");
                    steps.Add(step);
                }catch(Exception ex){throw new FormatException("第 "+line+" 行    "+ex.Message);}
            }
            if(steps.Count==0)throw new FormatException("请输入至少一个执行步骤。");
            return steps;
        }
    }
    internal sealed partial class ConsoleWindow {
        readonly List<string> recordedSteps=new List<string>();
        string scriptDraft="";
        static bool SequenceTarget(SerialTab s){
            if(!s.CanSend)return false;
            return !s.Remote || s.profile.Target.IsLocal || new[]{"SSH","Telnet","Rlogin"}.Contains(s.profile.Target.Kind);
        }
        void SequenceDialog(){
            if(batchStop!=null){ComposeDialog();return;}
            var target=tab;
            var d=new ToolDialog(this,"调试脚本","目标    "+target.Caption()+"    ·    逐步运行，等待超时或连接变化时停止。不会在登录或打开文件时自动执行。",752,880);
            var buttons=Row(d.Body);
            var text=Area(d.Body,"步骤（每行一条，# 开头为注释）",scriptDraft,262144,228);
            var props=Columns(d.Body,2.1);
            var arg=Field(props[0],"参数 \u0024{1}（可选，仅本次使用）","",2048);
            var eol=Pick(props[1],"默认行结束符",ending.SelectedIndex,Library.labels);
            Info(d.Body,"SEND 内容    ·    WAIT 毫秒 文本    ·    EXPECT 毫秒 正则    ·    DELAY 毫秒\nEOL CRLF / LF / CR / NONE / CRLF2 / CRLF3    ·    HEX 7E 00 FF（仅串口）");
            Info(d.Body,"等待只匹配新的接收内容，区分大小写。请先登录，避免在脚本和参数中输入口令。用底部「停止」中止任务。");
            buttons.Children.Add(ToolButton("打开…",delegate{
                var file=new Microsoft.Win32.OpenFileDialog{Title="打开调试脚本",Filter="脚本或文本|*.ssflow;*.txt"};
                if(file.ShowDialog(d.Dialog)!=true)return;
                try{
                    if(new FileInfo(file.FileName).Length>262144)throw new InvalidDataException("仅支持 256 KiB 以内的 UTF-8 文本。");
                    text.Text=File.ReadAllText(file.FileName,new UTF8Encoding(false,true));d.Problem("");
                }catch(Exception ex){d.Problem(ex.Message);}
            }));
            buttons.Children.Add(ToolButton("另存为…",delegate{
                var file=new Microsoft.Win32.SaveFileDialog{Filter="SerialScope 调试脚本|*.ssflow|文本|*.txt",FileName="sequence.ssflow",OverwritePrompt=true};
                if(file.ShowDialog(d.Dialog)==true)try{File.WriteAllText(file.FileName,text.Text,new UTF8Encoding(false));}catch(Exception ex){d.Problem(ex.Message);}
            }));
            buttons.Children.Add(ToolButton("追加示例",delegate{
                text.AppendText((text.Text==""?"":"\r\n")+"# 仅等待模拟会话中的传感器日志，不发送任何内容\r\nWAIT 8000 SENSOR\r\nDELAY 100\r\nEXPECT 8000 BUS|POWER\r\n");
            }));
            var recorded=ToolButton("追加录制步骤",delegate{text.AppendText((text.Text==""?"":"\r\n")+string.Join("\r\n",recordedSteps));});
            recorded.IsEnabled=recordedSteps.Count>0;buttons.Children.Add(recorded);
            List<SequenceStep> result=null;
            d.Buttons("检查与预览",delegate{
                try{
                    result=SequenceStep.Parse(text.Text,arg.Text,Library.endings[eol.SelectedIndex],!target.Remote,target.profile.Mode);
                    int count=result.Count(x=>x.Operation=="SEND" || x.Operation=="HEX");
                    var preview=new ToolDialog(this,"确认调试步骤",target.Caption()+"    ·    "+result.Count+" 步    ·    将发送 "+count+" 条。运行前请逐条核对目标和内容。",694,742,d.Dialog);
                    var all=Area(preview.Body,"",string.Join("\r\n",result.Select(step=>step.Line.ToString().PadLeft(4)+"    "+step)),int.MaxValue,315);
                    all.IsReadOnly=true;
                    if(result.Any(x=>x.Operation=="HEX" || x.Operation=="SEND" && Danger.IsMatch(x.Value)))
                        Info(preview.Body,"含原始字节或可能更改设备状态的指令，确认设备允许执行后再运行。","Danger");
                    if(!SequenceTarget(target))Info(preview.Body,"请先连接串口、SSH 或本地命令行，也可以使用模拟会话。");
                    preview.Buttons(target.demoMode?"模拟运行":"确认运行",preview.Finish);
                    preview.Primary.IsEnabled=SequenceTarget(target);
                    if(preview.Display() && SequenceTarget(target))d.Finish();
                }catch(Exception ex){d.Problem(ex.Message);}
            });
            bool launch=d.Display(text);scriptDraft=text.Text;
            if(launch && target==tab && SequenceTarget(target))RunSequence(target,result);
        }
        static bool SequenceMatch(SerialTab dest,TextPattern pat,ref long cursor,ref string tail){
            if(dest.all.Count>0 && dest.all[0].Number>cursor+1)throw new IOException("接收缓存已滚动，未能完整检查返回值。");
            int first=dest.all.Count;
            while(first>0 && dest.all[first-1].Number>cursor)first--;
            for(int i=first;i<dest.all.Count;i++){
                var item=dest.all[i];cursor=item.Number;
                if(item.IsTransmission)continue;
                string message=item.Message;
                if(tail.Length>0 && message.StartsWith(tail,StringComparison.Ordinal))message=message.Substring(tail.Length);
                tail="";
                if(pat.IsMatch(message))return true;
            }
            if(dest.tail!=null){
                string message=dest.tail.Message;
                string novel=tail.Length>0 && message.StartsWith(tail,StringComparison.Ordinal)?message.Substring(tail.Length):message;
                if(novel.Length!=0 && pat.IsMatch(novel)){tail=message;return true;}
            }
            if(pat.Error!=null)throw new IOException(pat.Error);
            return false;
        }
        async void RunSequence(SerialTab dest,List<SequenceStep> steps){
            if(batchStop!=null || !SequenceTarget(dest))return;
            object id=(object)dest.receiver??dest.channel;
            int failures=dest.writeFailures;
            var cancel=batchStop=new CancellationTokenSource();var token=cancel.Token;
            Action check=delegate{
                token.ThrowIfCancellationRequested();
                if(failures!=dest.writeFailures)throw new IOException("目标串口写入未完成。");
                if(!tabs.Contains(dest) || !SequenceTarget(dest) || ((object)dest.receiver??dest.channel)!=id)
                    throw new IOException("目标连接已改变。");
            };
            int index=0;
            long cursor=dest.totalLines;string tail=dest.tail==null?"":dest.tail.Message;
            ShowBatch(true);string outcome="";
            try{
                foreach(var step in steps){
                    check();index++;
                    progressNote="脚本    "+dest.Caption()+"    "+index+" / "+steps.Count+"    "+step.Operation;UpdateStats();
                    if(step.Operation=="DELAY")await Task.Delay(step.Milliseconds,token);
                    else if(step.Pattern!=null){
                        var watch=Stopwatch.StartNew();
                        while(true){
                            check();
                            if(SequenceMatch(dest,step.Pattern,ref cursor,ref tail))break;
                            if(watch.ElapsedMilliseconds>=step.Milliseconds)throw new TimeoutException("第 "+step.Line+" 行等待超时。");
                            await Task.Delay(45,token);
                        }
                    }else{
                        for(int n=0;;n++){
                            check();cursor=dest.totalLines;tail=dest.tail==null?"":dest.tail.Message;
                            if(step.Data==null?BatchSend(dest,step.Value,step.Suffix):dest.receiver.QueueSend(step.Data,"HEX "+step.Value))break;
                            if(n>=100)throw new IOException("发送队列繁忙。");
                            await Task.Delay(25,token);
                        }
                        if(dest.receiver!=null){
                            var watch=Stopwatch.StartNew();
                            while(dest.receiver!=null && dest.receiver.WritePendingOrFailed){
                                check();
                                if(watch.ElapsedMilliseconds>=5000)throw new TimeoutException("串口写入等待超时。");
                                await Task.Delay(25,token);
                            }
                        }else await Task.Delay(60,token);
                    }
                }
                check();outcome="脚本已完成    "+dest.Caption()+"    共 "+steps.Count+" 步";
            }catch(OperationCanceledException){outcome="已停止脚本    "+dest.Caption();}
            catch(Exception ex){outcome="脚本中止    "+dest.Caption()+"    "+ex.Message;}
            finally{
                cancel.Dispose();batchStop=null;progressNote=outcome;
                if(!exiting){ShowBatch(false);UpdateStats();DismissProgress(progressNote);}
            }
        }
    }
}
