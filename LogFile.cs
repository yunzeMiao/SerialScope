using System;
using System.IO;
using System.Collections.Generic;
using System.Threading;

namespace SerialScope
{
    // Index page boundaries only. A saved .log file can be browsed without loading it all into the UI.
    internal sealed class LogFile
    {
        readonly List<long> starts=new List<long>{0};
        readonly List<long> lines=new List<long>{0};
        public readonly string Path;
        public readonly long Size;
        public readonly int Mode;
        public int PageCount { get {return starts.Count;} }
        const int PageLines=20000;
        const int PageBytes=3*1024*1024;
        FileStream Open(){
            return new FileStream(Path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete,65536,FileOptions.SequentialScan);
        }
        public LogFile(string path,int requested, CancellationToken cancel) {
            Path=path;
            using(var f=Open()){
                Size=f.Length; Mode=requested;
                byte[] b=new byte[65536];
                int n=f.Read(b,0,32);
                // Reopen our timestamped text logs as UTF-8 even when the capture used HEX display.
                bool stamped=n>=26 && b[0]=='[' && b[5]=='-' && b[11]==' ' && b[24]==']' && b[25]==' ';
                if(requested!=3 || (stamped && System.IO.Path.GetExtension(path).Equals(".log",StringComparison.OrdinalIgnoreCase))) {
                    if(n>=2 && b[0]==255 && b[1]==254) Mode=4;
                    else if(n>=2 && b[0]==254 && b[1]==255)Mode=5;
                    else if(n>=3 && b[0]==239 && b[1]==187 && b[2]==191)Mode=0;
                    else if(stamped)Mode=0;
                }
                if(Mode==3) {
                    for(long i=PageLines*16;i<Size;i+=PageLines*16) {
                        cancel.ThrowIfCancellationRequested();
                        starts.Add(i);lines.Add(i/16);
                    }
                    return;
                }
                f.Position=0;
                long pos=0, total=0, pageStart=0, prevLine=0;
                bool cr=false;
                int step=Mode==4||Mode==5?2:1;
                while(pos<Size) {
                    cancel.ThrowIfCancellationRequested();
                    int want=(int)Math.Min(b.Length,Size-pos);
                    ReadExactly(f,b,want);
                    for(int i=0;i+step<=want;i+=step) {
                        int ch=step==1?b[i]:Mode==4?b[i]+(b[i+1]<<8):b[i+1]+(b[i]<<8);
                        long cur=pos+i;
                        bool pair=cr && ch==10;
                        if(!pair && (total-prevLine>=PageLines || (cur-pageStart>=PageBytes && (cr || (i>0 && step==1 && b[i-1]==10))) || cur-pageStart>=PageBytes*2)) {
                            starts.Add(cur);lines.Add(total);
                            pageStart=cur;prevLine=total;
                        }
                        cr=(ch==13);
                        if(cr || (ch==10 && !pair))total++;
                    }
                    pos+=want;
                }
            }
        }
        static void ReadExactly(Stream f,byte[] b,int n) {
            int i=0;
            while(i<n) {
                int got=f.Read(b,i,n-i);
                if(got==0)throw new IOException("日志文件已更改，请重新打开。");
                i+=got;
            }
        }
        public History ReadPage(int page,CancellationToken cancel) {
            var rows=new History();
            using(var f=Open()){
                if(f.Length<Size)throw new IOException("日志文件已更改，请重新打开。");
                f.Position=starts[page];
                long end=page+1<PageCount?starts[page+1]:Size;
                var parser=new LineDecoder(Mode,true,delegate(LogRow r){rows.Append(r);},lines[page],starts[page]);
                var buf=new byte[32768];
                while(f.Position<end) {
                    cancel.ThrowIfCancellationRequested();
                    int n=(int)Math.Min(buf.Length,end-f.Position);
                    ReadExactly(f,buf,n);parser.Push(buf,n,DateTime.MinValue);
                }
                parser.Finish(DateTime.MinValue);
            }
            return rows;
        }
    }
}
