using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Ports;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace SerialScope
{
    internal class Options
    {
        public string Port, Folder;
        public string NamePattern=LogNaming.Default;
        public bool Dtr=false,Rts=false;
        public int Baud, Bits, Mode;
        public StopBits Stop;
        public Parity Check;
        public Handshake Flow;
        public bool Save, Raw;
        public bool SaveTx=true;
    }

    public sealed class LogRow
    {
        internal const string TxPrefix="[TX]  ", RxEscape="[RX]  ";
        public long Number {get; internal set;}
        public bool IsTransmission {get; private set;}
        public string Stamp {get; private set;}
        public string Message {get; private set;}
        public int Level {get; private set;}
        public DateTime When {get; private set;}
        static readonly Regex error = new Regex(@"\b(ERROR|ERR|FATAL|FAIL(?:ED|URE)?|PANIC|EXCEPTION|CRITICAL)\b|\[E\]|错误|失败|异常", RegexOptions.IgnoreCase|RegexOptions.CultureInvariant|RegexOptions.Compiled);
        static readonly Regex warning = new Regex(@"\b(WARN(?:ING)?|TIMEOUT)\b|\[W\]|警告|超时", RegexOptions.IgnoreCase|RegexOptions.CultureInvariant|RegexOptions.Compiled);
        public LogRow(long n, DateTime t, string s, bool transmitted=false) {
            Number=n; When=t; Stamp=t==DateTime.MinValue ? "" : t.ToString("HH:mm:ss.fff",CultureInfo.InvariantCulture);
            IsTransmission=transmitted;
            Message=transmitted?TxPrefix+s:s;
            Level=transmitted?0:error.IsMatch(s)?2:warning.IsMatch(s)?1:0;
        }
        internal static bool Reserved(string s){
            return s.StartsWith(TxPrefix,StringComparison.Ordinal) || s.StartsWith(RxEscape,StringComparison.Ordinal);
        }
        internal string FileText(){
            // Escape device messages which would otherwise be mistaken for a local TX event.
            if(!IsTransmission && Reserved(Message))
                return "["+When.ToString("yyyy-MM-dd HH:mm:ss.fff",CultureInfo.InvariantCulture)+"] "+RxEscape+Message;
            return ToText(true);
        }
        public string ToText(bool stamp) {
            return stamp && Stamp.Length>0 ? "["+When.ToString("yyyy-MM-dd HH:mm:ss.fff",CultureInfo.InvariantCulture)+"] "+Message : Message;
        }
    }

    // The decoder survives arbitrary read boundaries, including CRLF and split multibyte characters.
    internal sealed class LineDecoder
    {
        const int MaxLine = 8192;
        const string StampFormat = "[yyyy-MM-dd HH:mm:ss.fff] ";
        readonly Decoder decoder;
        readonly char[] buffer = new char[16384];
        readonly StringBuilder line = new StringBuilder();
        readonly byte[] hex = new byte[16];
        readonly bool file;
        readonly Action<LogRow> deliver;
        int used;
        long count, offset;
        bool prevCR, atStart=true, wrapped;
        DateTime started;
        static readonly Regex ansi = new Regex(@"\x1B\[[0-?]*[ -/]*[@-~]",RegexOptions.Compiled);
        public LineDecoder(int mode, bool fromFile, Action<LogRow> action, long before=0, long position=0) {
            file=fromFile; deliver=action; count=before;offset=position;atStart=position==0;
            if(mode!=3) decoder=GetEncoding(mode).GetDecoder();
        }
        public static Encoding GetEncoding(int mode) {
            if(mode==1) return Encoding.GetEncoding(54936);
            if(mode==2) return Encoding.GetEncoding(28591);
            if(mode==4) return Encoding.Unicode;
            if(mode==5) return Encoding.BigEndianUnicode;
            return new UTF8Encoding(false,false);
        }
        string Display() {
            if(decoder==null) {
                StringBuilder b=new StringBuilder(offset.ToString("X8")+"   ");
                for(int i=0;i<16;i++) {
                    if(i==8)b.Append(' ');
                    b.Append(i<used?hex[i].ToString("X2")+" ":"   ");
                }
                b.Append("  |");
                for(int i=0;i<used;i++) b.Append(hex[i]>=32 && hex[i]<127?(char)hex[i]:'.');
                return b.Append('|').ToString();
            }
            string s=line.ToString();
            if(s.IndexOf('\x1B')>=0) s=ansi.Replace(s,"").Replace('\x1B','␛');
            return s;
        }
        LogRow MakeRow() {
            string s=Display();
            DateTime t=file?DateTime.MinValue:started;
            DateTime parsed;
            if(file && s.Length>=StampFormat.Length && s[0]=='[' &&
                DateTime.TryParseExact(s.Substring(0,StampFormat.Length),StampFormat,CultureInfo.InvariantCulture,DateTimeStyles.None,out parsed)){
                t=parsed; s=s.Substring(StampFormat.Length);
                if(s.StartsWith(LogRow.TxPrefix,StringComparison.Ordinal))
                    return new LogRow(count+1,t,s.Substring(LogRow.TxPrefix.Length),true);
                if(s.StartsWith(LogRow.RxEscape,StringComparison.Ordinal) && LogRow.Reserved(s.Substring(LogRow.RxEscape.Length)))
                    s=s.Substring(LogRow.RxEscape.Length);
            }
            return new LogRow(count+1,t,s);
        }
        public LogRow Pending { get { return line.Length>0 || used>0 ? MakeRow() : null; } }
        void Emit(DateTime now) {
            if(used==0 && line.Length==0) started=now;
            var r=MakeRow();
            count++; offset+=used; used=0; line.Clear();
            deliver(r);
        }
        void Characters(int length,DateTime now) {
            for(int i=0;i<length;i++){
                char c=buffer[i];
                if(atStart) {atStart=false; if(c=='\uFEFF')continue;}
                if(c=='\n' && prevCR) {prevCR=false;continue;}
                prevCR=(c=='\r');
                if(c=='\n'||c=='\r'){
                    if(!wrapped)Emit(now);
                    wrapped=false;
                } else {
                    wrapped=false;
                    if(line.Length==0)started=now;
                    line.Append(c<' ' && c!='\t' && c!='\x1B' ? (char)(0x2400+c) : c);
                    // A saved full-length command also has a timestamp and direction prefix.
                    if(line.Length>=(file?MaxLine+64:MaxLine) && !char.IsHighSurrogate(c)) { Emit(now); wrapped=true; }
                }
            }
        }
        public void Push(byte[] bytes,int length,DateTime now) {
            if(decoder==null){
                for(int i=0;i<length;i++){
                    if(used==0)started=now;
                    hex[used++]=bytes[i];
                    if(used==16)Emit(now);
                }
                return;
            }
            int pos=0;
            while(pos<length) {
                int read,written; bool done;
                decoder.Convert(bytes,pos,length-pos,buffer,0,buffer.Length,false,out read,out written,out done);
                Characters(written,now); pos+=read;
            }
        }
        public void Transmitted(string text, DateTime now) {
            // Finish a visible device prompt before the local TX line. Do not reset the byte decoder.
            if(line.Length>0 || used>0){Emit(now);wrapped=true;}
            deliver(new LogRow(++count,now,text,true));
        }
        public void Finish(DateTime now) {
            if(decoder!=null) Characters(decoder.GetChars(new byte[0],0,0,buffer,0,true),now);
            if(used>0||line.Length>0)Emit(now);
        }
    }

    // Bound the live view independently of the append-only log files.
    internal sealed class History : List<LogRow>
    {
        public const int MaxRows=50000, MaxChars=8000000;
        long chars;
        public bool Append(LogRow r) {
            Add(r); chars+=r.Message.Length;
            if(Count<=MaxRows && chars<=MaxChars)return false;
            int n=0;
            while(n<Count && (Count-n>MaxRows-2500 || chars>MaxChars-400000))chars-=this[n++].Message.Length;
            RemoveRange(0,n); return true;
        }
    }

    internal sealed class CaptureWriter : IDisposable
    {
        public string LogPath {get;private set;}
        public readonly string RawPath;
        readonly string stem;
        StreamWriter log;
        readonly long segmentBytes;
        int segment;
        long textSize;
        static readonly Encoding utf8=new UTF8Encoding(false);
        // Let the filesystem reserve each name atomically, including across concurrent sessions.
        static FileStream Reserve(string path){
            try{return new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.Read,32768);}
            catch(IOException e){
                int code=e.HResult & 0xffff;
                if(code==80 || code==183 || File.Exists(path) || Directory.Exists(path))return null;
                throw;
            }
        }
        void NewSegment() {
            string path;
            FileStream stream;
            do {
                path=LogNaming.Part(stem,checked(++segment));
                stream=Reserve(path);
            }while(stream==null);
            var writer=new StreamWriter(stream,utf8,32768);
            try { if(log!=null)log.Dispose(); }
            catch{ writer.Dispose(); throw; }
            log=writer; LogPath=path; textSize=0;
        }
        readonly FileStream raw;
        readonly LineDecoder parser;
        long lastFlush;
        bool closed;
        public CaptureWriter(Options o, Action<LogRow> output, long split=32L*1024*1024,DateTime? startTime=null) {
            segmentBytes=split;
            if(o.Save) {
                Directory.CreateDirectory(o.Folder);
                string baseName=Path.Combine(o.Folder,LogNaming.Format(o.NamePattern,startTime??DateTime.Now,o.Port,o.Baud));
                for(int index=1;;index=checked(index+1)){
                    stem=LogNaming.Candidate(baseName,index);
                    string binary=stem+".bin";
                    if(File.Exists(binary) || Directory.Exists(binary) || File.Exists(LogNaming.Part(stem,2)))continue;
                    string path=LogNaming.Part(stem,1);
                    var stream=Reserve(path);
                    if(stream==null)continue;
                    try {
                        if(o.Raw){
                            raw=Reserve(binary);
                            if(raw==null)continue;
                            RawPath=binary;
                        }
                        log=new StreamWriter(stream,utf8,32768);
                        LogPath=path;segment=1;
                        break;
                    }finally{
                        if(log==null){
                            stream.Dispose();
                            if(raw!=null)raw.Dispose();
                            File.Delete(path);
                        }
                    }
                }
            }
            parser=new LineDecoder(o.Mode,false,delegate(LogRow r) {
                try {
                    if(log!=null && (!r.IsTransmission || o.SaveTx)) {
                        if(textSize>=segmentBytes)NewSegment();
                        string outputLine=r.FileText();
                        log.WriteLine(outputLine);
                        textSize+=utf8.GetByteCount(outputLine)+2;
                        if(r.IsTransmission)log.Flush();
                    }
                } finally {output(r);}
            });
        }
        public void BinaryReceive(byte[] bytes,int start,int count){
            if(raw!=null)raw.Write(bytes,start,count);
        }
        public void Transmitted(string text,DateTime time){
            parser.Transmitted(text,time);
        }
        public void Push(byte[] b,int n,DateTime t) {
            if(raw!=null)raw.Write(b,0,n);
            parser.Push(b,n,t);
        }
        public LogRow Pending {get {return parser.Pending;}}
        public void FlushIfDue(long ticks) {
            if(ticks-lastFlush>=500) {
                if(raw!=null)raw.Flush();
                if(log!=null)log.Flush();
                lastFlush=ticks;
            }
        }
        public void Dispose() {
            if(closed)return;
            closed=true;
            try{parser.Finish(DateTime.Now);}
            finally {
                try {if(log!=null)log.Dispose();}
                finally {if(raw!=null)raw.Dispose();}
            }
        }
    }

    internal sealed class Batch
    {
        public History Rows = new History();
        public LogRow Tail;
        public long Bytes, Total;
        public string Status, Path, Error, Terminal;
        public bool Done;
        public int SerialErrors;
        public string LastSerialError;
        public long TxBytes;
        public string TxError,FileStatus,FileResult;
    }

    internal sealed class Receiver
    {
        readonly Options config;
        readonly bool demo;
        readonly object gate=new object();
        readonly Batch box=new Batch();
        public readonly BytePreview Preview=new BytePreview();
        volatile bool stop;
        SerialTransfer transaction;
        public bool Transferring{get{lock(gate)return transaction!=null;}}
        public bool WritePendingOrFailed{get{lock(gate)return pendingWrite!=null || box.TxError!=null;}}
        public bool Transfer(SerialTransfer job){
            lock(gate){
                if(demo || stop || box.Done || box.Status==null || transaction!=null || pendingWrite!=null || direct.Length!=0)return false;
                transaction=job;return true;
            }
        }
        public void AbortTransfer(){lock(gate)if(transaction!=null)transaction.Cancel=true;}
        sealed class Outgoing {
            public byte[] Bytes;
            public string Text;
        }
        Outgoing pendingWrite;
        public volatile bool TerminalEnabled=false;
        readonly StringBuilder terminal=new StringBuilder();
        MemoryStream direct=new MemoryStream();
        internal bool QueueRaw(byte[] bytes){
            lock(gate){
                if(stop || box.Done || box.Status==null || transaction!=null || direct.Length+bytes.Length>1048576)return false;
                direct.Write(bytes,0,bytes.Length);return true;
            }
        }
        void FlushRaw(Action<byte[]> write){
            byte[] data;
            lock(gate){
                if(direct.Length==0)return;
                data=direct.ToArray();direct.SetLength(0);direct.Position=0;
            }
            try{write(data);lock(gate)box.TxBytes+=data.Length;}
            catch(Exception ex){lock(gate)box.TxError=ex.Message;}
        }
        public bool QueueSend(byte[] data,string text){
            lock(gate){
                if(stop || box.Done || box.Status==null || transaction!=null || pendingWrite!=null)return false;
                pendingWrite=new Outgoing{Bytes=data,Text=text};return true;
            }
        }
        // Serial writes and the text log share one worker. A logging error must not imply a failed send.
        internal void WritePending(Action<byte[]> write,CaptureWriter sink){
            Outgoing message;
            lock(gate){message=pendingWrite;}
            if(message==null)return;
            try {
                try {write(message.Bytes);}
                catch(Exception ex){lock(gate){box.TxError=ex.Message;}return;}
                var when=DateTime.Now;
                lock(gate){box.TxBytes+=message.Bytes.Length;}
                try {
                    sink.Transmitted(message.Text,when);
                    lock(gate){box.Path=sink.LogPath;}
                }catch(Exception ex){
                    throw new IOException("指令已写入串口，但保存日志失败。"+ex.Message,ex);
                }
            }finally{lock(gate){pendingWrite=null;}}
        }
        public Receiver(Options o,bool simulate){config=o; demo=simulate;}
        public void Start(){
            var thread=new Thread(Run);
            thread.Name="SerialScope receiver"; thread.IsBackground=true; thread.Start();
        }
        public void Stop(){ stop=true;AbortTransfer(); }
        public Batch Take() {
            lock(gate) {
                Batch b=new Batch{Rows=box.Rows,Tail=box.Tail,Bytes=box.Bytes,Total=box.Total,Status=box.Status,Path=box.Path,Error=box.Error,
                    Done=box.Done,SerialErrors=box.SerialErrors,LastSerialError=box.LastSerialError};
                b.FileStatus=transaction==null?null:transaction.Status;b.FileResult=box.FileResult;box.FileResult=null;
                b.Terminal=terminal.ToString();terminal.Clear();b.TxBytes=box.TxBytes; b.TxError=box.TxError;box.TxError=null;
                box.Rows=new History(); return b;
            }
        }
        internal void Received(LogRow r){
            lock(gate) { r.Number=++box.Total;box.Rows.Append(r);box.Tail=null; }
        }
        static readonly string[] sample={
            "[INFO]  BOOT    启动自检通过    firmware 2.4.1",
            "[INFO]  UART    115200 baud, 8N1   RX ready",
            "[DEBUG] SENSOR  温度 26.4 °C   湿度 48.2 %",
            "[INFO]  POWER   VIN=12.08V   IOUT=0.28A",
            "[INFO]  BUS     frame received   id=0x1A   len=32",
            "[WARN]  SENSOR  响应延迟 128 ms，正在重试",
            "[INFO]  SENSOR  数据读取成功   retry=1",
            "[DEBUG] PWM     duty=35%   speed=1420 rpm",
            "[INFO]  BUS     CRC OK    7E 00 1A 03 10 01 8A",
            "[ERROR] FLASH   写入失败   status=0x04",
            "[INFO]  FLASH   重新初始化完成",
            "[INFO]  SYSTEM  心跳正常    queue=0"
        };
        void Run() {
            SerialPort port=null;
            CaptureWriter sink=null;
            try {
                if(!demo){
                    port=new SerialPort(config.Port,config.Baud,config.Check,config.Bits,config.Stop);
                    port.ReadBufferSize=65536;
                    port.ReadTimeout=50;
                    port.WriteTimeout=1000;
                    port.Handshake=config.Flow;
                    port.DtrEnable=config.Dtr;
                    if(config.Flow!=Handshake.RequestToSend && config.Flow!=Handshake.RequestToSendXOnXOff)port.RtsEnable=config.Rts;
                    port.ErrorReceived+=delegate(object sender,SerialErrorReceivedEventArgs e){
                        lock(gate){box.SerialErrors++;box.LastSerialError=e.EventType.ToString();}
                    };
                    port.Open();
                }
                sink=new CaptureWriter(config,Received);
                lock(gate){box.Status=demo?"模拟接收":config.Port;box.Path=sink.LogPath;}
                byte[] buffer=new byte[16384];
                int index=0; long total=0, lastUpdate=-100;
                var vtDecoder=LineDecoder.GetEncoding(config.Mode).GetDecoder();
                var chars=new char[32770];
                var time=System.Diagnostics.Stopwatch.StartNew();
                Action<byte[]> write=delegate(byte[] bytes){if(!demo)port.Write(bytes,0,bytes.Length);};
                bool changed=false;
                while(!stop){
                    SerialTransfer transfer;lock(gate)transfer=transaction;
                    if(transfer!=null && !demo){
                        string result;
                        try{
                            int oldTimeout=port.WriteTimeout;
                            try{
                                port.WriteTimeout=Math.Max(2500,(int)Math.Min(60000,15000000L/Math.Max(1,config.Baud)));
                                var modem=new XyModem(transfer,delegate(byte[] buf,int offset,int length){
                                    int count;
                                    try{count=port.Read(buf,offset,length);}catch(TimeoutException){return 0;}
                                    Preview.Append(buf,offset,count);sink.BinaryReceive(buf,offset,count);total+=count;lock(gate)box.Bytes=total;
                                    return count;
                                },delegate(byte[] buf){write(buf);lock(gate)box.TxBytes+=buf.Length;});
                                modem.Run();result="文件传输完成   "+Path.GetFileName(transfer.Path);
                            }finally{port.WriteTimeout=oldTimeout;}
                        }catch(Exception ex){result="传输未完成   "+ex.Message;}
                        lock(gate){transaction=null;box.FileResult=result;}
                        continue;
                    }
                    FlushRaw(write);WritePending(write,sink);
                    int n=0;
                    if(demo){
                        string s=sample[index%sample.Length]+"\r\n";
                        buffer=LineDecoder.GetEncoding(config.Mode).GetBytes(s);
                        n=buffer.Length;
                        index++;
                    } else {
                        if(!port.IsOpen)throw new IOException("串口已断开，请检查连接。");
                        try{n=port.Read(buffer,0,buffer.Length);}catch(TimeoutException){}
                    }
                    if(n>0) {
                        if(TerminalEnabled){
                            int nch=vtDecoder.GetChars(buffer,0,n,chars,0);
                            lock(gate){
                                if(terminal.Length>2097152){terminal.Clear();terminal.Append("\r\n[终端显示缓冲已满]\r\n");}
                                terminal.Append(chars,0,nch);
                            }
                        }
                        Preview.Append(buffer,0,n);total+=n; sink.Push(buffer,n,DateTime.Now); changed=true;
                    }
                    long ms=time.ElapsedMilliseconds;
                    if(changed && ms-lastUpdate>=80){
                        var tail=sink.Pending;
                        lock(gate){
                            if(tail!=null)tail.Number=box.Total+1;
                            box.Tail=tail;box.Bytes=total;box.Path=sink.LogPath;
                        }
                        changed=false; lastUpdate=ms;
                    }
                    sink.FlushIfDue(ms);
                    if(demo)Thread.Sleep(index<13?45:280);
                }
                lock(gate){box.Bytes=total;}
            } catch(Exception e) { lock(gate){box.Error=e.Message;} }
            finally {
                try { if(sink!=null)sink.Dispose(); }
                catch(Exception e){lock(gate){box.Error="保存日志失败："+e.Message;}}
                try { if(port!=null)port.Dispose(); }
                catch(Exception e){lock(gate){if(box.Error==null)box.Error=e.Message;}}
                lock(gate){
                    if(transaction!=null){box.FileResult="传输已中止";transaction=null;}
                    if(pendingWrite!=null || direct.Length>0)box.TxError="关闭或断开时仍有输入未发送。";
                    if(sink!=null)box.Path=sink.LogPath;box.Tail=null;box.Done=true;
                }
            }
        }
    }
}
