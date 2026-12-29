using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Text.RegularExpressions;

namespace SerialScope
{
    // Separate plain-text transcript and VT streams. Never persist the keystroke stream.
    internal sealed class EscapeFilter {
        int mode;
        public string Text(string s){
            var result=new StringBuilder(s.Length);
            foreach(char c in s){
                if(mode==0){
                    if(c=='\u001b')mode=1;
                    else if(c=='\r'||c=='\n'||c=='\t'||c>=' ')result.Append(c);
                }else if(mode==1){
                    if(c=='[')mode=2;
                    else if(c==']'||c=='P'||c=='_'||c=='^'||c=='X')mode=3;
                    else if(c=='('||c==')'||c=='*'||c=='+')mode=5;
                    else mode=0;
                }else if(mode==2){
                    if(c>='@' && c<='~')mode=0;
                }else if(mode==3){
                    if(c=='\a')mode=0;else if(c=='\u001b')mode=4;
                }else if(mode==4)mode=c=='\\'?0:3;
                else mode=0;
            }
            return result.ToString();
        }
    }

    // Windows ConPTY sends full-screen repaint frames on viewport changes. Preserve the VT
    // stream, but don't append a second copy of matching scrollback to the text transcript.
    internal sealed class TranscriptDelta {
        readonly Queue<string> recent=new Queue<string>();
        public void Remember(string s){
            if(recent.Count==360)recent.Dequeue();recent.Enqueue(s.TrimEnd());
        }
        static readonly Regex reposition=new Regex(@"\x1b\[[0-9]+;[0-9]+H",RegexOptions.Compiled);
        public string Apply(string vt,string text,string prompt){
            if(text.Length==0 || vt.IndexOf('\x1b')<0)return text;
            bool home=vt.Contains("\x1b[H") || vt.Contains("\x1b[1;1H");
            if(home && (vt.Contains("\x1b[K") || vt.Contains("\x1b[0K")) && !vt.Contains("\x1b[2J")){
                var frame=text.Replace("\r\n","\n").Replace('\r','\n').TrimEnd('\n').Split('\n');
                var previous=recent.ToArray();
                int max=Math.Min(previous.Length,frame.Length);
                int overlap=0;
                for(int len=max;len>0;len--){
                    bool equal=true,content=false;
                    for(int j=0;j<len;j++){
                        string line=previous[previous.Length-len+j];
                        if(line!=frame[j].TrimEnd()){equal=false;break;}
                        if(line.Length>0)content=true;
                    }
                    if(equal && content){overlap=len;break;}
                }
                // Reflow may have changed wrapping at the top; use an unchanged pair at the end.
                if(overlap==0 && previous.Length>=2){
                    for(int i=frame.Length-1;i>0;i--){
                        if(frame[i].TrimEnd()==previous[previous.Length-1] && frame[i-1].TrimEnd()==previous[previous.Length-2] &&
                           previous[previous.Length-1].Length>0){overlap=i+1;break;}
                    }
                }
                if(overlap==frame.Length)return "";
                if(overlap>0 || previous.Length==0){
                    string rest=string.Join("\r\n",frame,overlap,frame.Length-overlap);
                    if(prompt.Length==0)return rest;
                    if(rest.StartsWith(prompt,StringComparison.Ordinal))return rest.Substring(prompt.Length);
                    if(rest.TrimEnd()==prompt.TrimEnd())return "";
                    return rest;
                }
            }
            if(!home && prompt.Length>0 && reposition.IsMatch(vt)){
                int max=Math.Min(512,Math.Min(prompt.Length,text.Length));
                for(int n=max;n>0;n--)if(string.CompareOrdinal(prompt,prompt.Length-n,text,0,n)==0)
                    return text.Substring(n);
            }
            return text;
        }
    }
    internal sealed class TerminalUpdate {
        public string Text,Error,LogError,Path;
        public bool Ready,Done,Recording,Skipped;
        public int Exit;
        public long Bytes,Sent;
        public History Rows;
        public LogRow Tail;
    }

    internal sealed class TerminalChannel {
        readonly object gate=new object();
        sealed class InputRecord{
            public byte[] Data;
            public string Label;
            public CaptureWriter Destination;
        }
        readonly BlockingCollection<InputRecord> outgoing=new BlockingCollection<InputRecord>(1024);
        readonly StringBuilder display=new StringBuilder();
        readonly Decoder decoder;
        readonly Encoding encoding;
        readonly LineDecoder lines;
        readonly EscapeFilter filter=new EscapeFilter();
        readonly TranscriptDelta transcript=new TranscriptDelta();
        readonly char[] scratch=new char[65540];
        readonly Endpoint spec;
        readonly CommandPlan plan;
        readonly ConPty pty;
        readonly LegacyTerminal raw;
        readonly TerminalUpdate state=new TerminalUpdate{Rows=new History()};
        volatile bool stopped,done,ready;
        volatile int cols=100,rows=30;
        int initialCols,initialRows;
        CaptureWriter record;
        string autoFolder;
        bool autoTx;
        internal void AutoRecord(string folder,bool tx){autoFolder=folder;autoTx=tx;}
        long nextFlush,queued;
        internal readonly System.Diagnostics.Stopwatch Uptime=new System.Diagnostics.Stopwatch();
        public TerminalChannel(Endpoint e,CommandPlan command,int mode=0) {
            spec=e;plan=command;
            if(e.Kind=="Telnet"||e.Kind=="Rlogin")raw=new LegacyTerminal(e);else pty=new ConPty();
            encoding=LineDecoder.GetEncoding(pty!=null?0:mode);decoder=encoding.GetDecoder();
            lines=new LineDecoder(0,false,delegate(LogRow r){state.Rows.Append(r);if(!r.IsTransmission)transcript.Remember(r.Message);});
        }
        public bool Connected{get{return ready && !done && !stopped;}}
        public bool Recording{get{lock(gate)return record!=null;}}
        // Only intentional command submissions carry a label. Interactive input is never
        // converted to a TX line (in particular during SSH password or passphrase prompts).
        public bool Send(string text,string label=null) {
            if(!Connected || text.Length>262144)return false;
            byte[] b=encoding.GetBytes(text);
            var item=new InputRecord{Data=b,Label=label};
            if(label!=null)lock(gate)item.Destination=record;
            if(Interlocked.Add(ref queued,b.Length)>2097152 || !outgoing.TryAdd(item)){
                Interlocked.Add(ref queued,-b.Length);return false;
            }
            return true;
        }
        public void Resize(int w,int h){
            cols=w;rows=h;
            if(!Connected)return;
            ThreadPool.QueueUserWorkItem(delegate{
                if(!Connected || cols!=w || rows!=h)return;
                try{if(pty!=null)pty.Resize(w,h);else raw.Resize(w,h);}catch(Exception){}
            });
        }
        public void Start(){
            new Thread(new ThreadStart(Run)){IsBackground=true,Name="SerialScope "+spec.Kind}.Start();
        }
        void OnReady(){
            if(stopped){Stop();return;}
            ready=true;Uptime.Start();
            if(cols!=initialCols || rows!=initialRows)Resize(cols,rows);
            new Thread(new ThreadStart(Write)){IsBackground=true,Name="SerialScope terminal input"}.Start();
            if(spec.Kind=="FTP")Send("open "+spec.Host+" "+(spec.Port>0?spec.Port:21)+"\r");
        }
        void Write(){
            try{
                while(!done && !stopped){
                    InputRecord input;
                    if(!outgoing.TryTake(out input,160))continue;
                    byte[] b=input.Data;
                    Interlocked.Add(ref queued,-b.Length);
                    if(done || stopped)break;
                    if(pty!=null)pty.Write(b);else raw.Write(b);
                    lock(gate){
                        state.Sent+=b.Length;
                        if(!done && input.Label!=null){
                            DateTime now=DateTime.Now;
                            lines.Transmitted(input.Label,now);
                            if(record!=null && record==input.Destination){
                                try{record.Transmitted(input.Label,now);}
                                catch(Exception ex){state.LogError=ex.Message;EndRecord();}
                            }
                        }
                    }
                }
            }catch(Exception ex){
                if(!done && !stopped){lock(gate)state.Error="终端写入未完成。"+ex.Message;Stop();}
            }
        }
        public void Stop(){
            stopped=true;
            ThreadPool.QueueUserWorkItem(delegate{
                try{if(pty!=null)pty.Stop();else raw.Stop();}catch(Exception){}
            });
        }
        void Run(){
            try{
                if(autoFolder!=null && !stopped){
                    try{lock(gate)OpenRecording(autoFolder,autoTx);}
                    catch(Exception ex){throw new IOException("自动记录未能启动。"+ex.Message);}
                }
                initialCols=cols;initialRows=rows;
                if(!stopped)state.Exit=pty!=null?pty.Run(plan,initialCols,initialRows,OnReady,Receive):raw.Run(initialCols,initialRows,OnReady,Receive);
            }catch(Exception e){
                lock(gate)if(!stopped)state.Error=e.GetBaseException().Message;
            }finally{
                lock(gate){
                    Uptime.Stop();
                    lines.Finish(DateTime.Now);EndRecord();
                    state.Ready=ready;state.Done=done=true;
                }
            }
        }
        void Receive(byte[] data,int count){
            int length=decoder.GetChars(data,0,count,scratch,0);
            if(length==0)return;
            string vt=new string(scratch,0,length);
            string clear=filter.Text(vt);
            var now=DateTime.Now;
            lock(gate){
                state.Bytes+=count;
                if(display.Length+vt.Length>4194304){
                    // A stalled window must not cause unbounded RAM growth or stop disk capture.
                    display.Clear();state.Skipped=true;
                }
                display.Append(vt);
                if(pty!=null && vt.IndexOf('\x1b')>=0){
                    var tail=lines.Pending;
                    clear=transcript.Apply(vt,clear,tail==null?"":tail.Message);
                }
                if(clear.Length==0)return;
                var text=Encoding.UTF8.GetBytes(clear);
                lines.Push(text,text.Length,now);
                if(record!=null){
                    try{record.Push(text,text.Length,now);record.FlushIfDue(Uptime.ElapsedMilliseconds);}
                    catch(Exception ex){state.LogError=ex.Message;EndRecord();}
                }
            }
        }
        string OpenRecording(string folder,bool saveTx){
            string label=spec.Kind+(spec.IsLocal?"":"_"+Regex.Replace(spec.Host,@"[^A-Za-z0-9_.-]","-"));
            label=label.Substring(0,Math.Min(64,label.Length));
            record=new CaptureWriter(new Options{Folder=folder,Save=true,SaveTx=saveTx,Port=label,NamePattern=LogNaming.Default},delegate{});
            nextFlush=0;
            return state.Path=record.LogPath;
        }
        public string BeginRecord(string folder,bool saveTx=false){
            lock(gate){
                if(!Connected || record!=null)throw new InvalidOperationException("当前终端无法启动记录。");
                return OpenRecording(folder,saveTx);
            }
        }
        public void EndRecord(){
            lock(gate){
                if(record==null)return;
                try{record.Dispose();state.Path=record.LogPath;}
                catch(Exception e){state.LogError=e.Message;}
                finally{record=null;}
            }
        }
        public TerminalUpdate Take(){
            lock(gate){
                if(record!=null && Uptime.ElapsedMilliseconds>=nextFlush){
                    try{record.FlushIfDue(Uptime.ElapsedMilliseconds);nextFlush=Uptime.ElapsedMilliseconds+500;}
                    catch(Exception e){state.LogError=e.Message;EndRecord();}
                }
                var result=new TerminalUpdate{
                    Ready=ready,Done=done,Text=display.ToString(),Bytes=state.Bytes,Sent=state.Sent,Exit=state.Exit,
                    Rows=state.Rows,Tail=done?null:lines.Pending,Recording=record!=null,Path=record==null?state.Path:record.LogPath,
                    Error=state.Error,LogError=state.LogError,Skipped=state.Skipped
                };
                state.Rows=new History();display.Clear();state.LogError=null;state.Skipped=false;
                return result;
            }
        }
    }
}
