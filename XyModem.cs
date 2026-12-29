using System;
using System.Threading;
using System.Globalization;
using System.IO;
using System.Text;
using System.Diagnostics;

namespace SerialScope {
    internal sealed class SerialTransfer {
        internal int Mode;  // 0 XMODEM, 1 XMODEM-1K, 2 YMODEM, 3 ZMODEM (one file)
        internal bool Upload,Checksum;
        internal string Path;
        internal volatile bool Cancel;
        internal volatile string Status="等待传输…";
        internal long Expected=-1;
    }
    // A transfer is executed on the normal serial I/O thread. The remote file name is never
    // used as a local path. A cancelled or incomplete download cannot replace an existing file.
    internal sealed class XyModem {
        const byte SOH=1,STX=2,EOT=4,ACK=6,NAK=21,CAN=24,C=67;
        const int Tries=10;
        readonly SerialTransfer request;
        readonly Func<byte[],int,int,int> read;
        readonly Action<byte[]> write;
        readonly bool y;
        bool useCrc;
        readonly byte[] single=new byte[1];
        public XyModem(SerialTransfer job,Func<byte[],int,int,int> reader,Action<byte[]> writer){
            request=job;read=reader;write=writer;
            y=job.Mode==2;useCrc=y || !job.Checksum;
        }
        static int CheckValue(byte[] buf,int pos,int count,bool crc){
            int value=0;
            for(int j=0;j<count;j++){
                if(!crc){value=(value+buf[pos+j])&255;continue;}
                value^=buf[pos+j]<<8;
                for(int k=0;k<8;k++)value=(value&32768)!=0?((value<<1)^0x1021)&65535:(value<<1)&65535;
            }
            return value;
        }
        internal static byte[] Packet(int number,byte[] data,bool crc){
            int n=data.Length;byte[] pkt=new byte[n+(crc?5:4)];
            pkt[0]=n==1024?STX:SOH;pkt[1]=(byte)number;pkt[2]=(byte)~number;
            Buffer.BlockCopy(data,0,pkt,3,n);
            int check=CheckValue(data,0,n,crc);
            if(crc)pkt[3+n]=(byte)(check>>8);pkt[pkt.Length-1]=(byte)check;
            return pkt;
        }
        void Check(){
            if(request.Cancel)throw new OperationCanceledException("用户已取消。");
        }
        int Wait(int timeout){
            var clock=Stopwatch.StartNew();
            while(clock.ElapsedMilliseconds<timeout){
                Check();if(read(single,0,1)==1)return single[0];
            }
            return -1;
        }
        int Control(int timeout,params byte[] codes){
            var clock=Stopwatch.StartNew();bool prior=false;
            while(clock.ElapsedMilliseconds<timeout){
                int b=Wait(Math.Max(1,timeout-(int)clock.ElapsedMilliseconds));
                if(b<0)return -1;
                if(prior && b==CAN)throw new IOException("对端取消传输。");
                prior=b==CAN;
                if(Array.IndexOf(codes,(byte)b)>=0)return b;
            }
            return -1;
        }
        void SendByte(byte code){Check();write(new[]{code});}
        void SendPacket(int n,byte[] data){
            var packet=Packet(n,data,useCrc);
            for(int i=0;i<Tries;i++){
                Check();write(packet);
                if(Control(4500,ACK,NAK)==ACK)return;
            }
            throw new IOException("数据块未收到确认。");
        }
        void Handshake(){
            int ready=Control(45000,C,NAK);
            if(ready<0)throw new IOException("等待接收方握手超时。");
            if(y && ready!=C)throw new IOException("YMODEM 对端需要支持 CRC。");
            useCrc=ready==C;
        }
        void Progress(long bytes,long length){
            request.Status=(request.Upload?"已发送 ":"已接收 ")+bytes.ToString("N0")+" B"+(length>0?"    "+(100.0*bytes/length).ToString("F1")+"%":"");
        }
        void Upload(){
            using(var f=new FileStream(request.Path,FileMode.Open,FileAccess.Read,FileShare.Read)){
                Handshake();
                if(y){
                    byte[] header=new byte[128];
                    byte[] name=Encoding.UTF8.GetBytes(Path.GetFileName(request.Path)+"\0"+f.Length.ToString(CultureInfo.InvariantCulture)+"\0");
                    if(name.Length>header.Length)throw new IOException("YMODEM 文件名过长。");
                    Buffer.BlockCopy(name,0,header,0,name.Length);
                    SendPacket(0,header);Handshake();
                }
                int counter=1;
                while(f.Position<f.Length){
                    int size=request.Mode==0 || f.Length-f.Position<=128?128:1024;
                    byte[] payload=new byte[size];
                    int n=f.Read(payload,0,size);if(n==0)throw new EndOfStreamException();
                    for(int i=n;i<size;i++)payload[i]=26;
                    SendPacket(counter++,payload);Progress(f.Position,f.Length);
                }
                bool end=false;
                for(int retry=0;retry<Tries;retry++){
                    SendByte(EOT);
                    if(Control(4000,NAK,ACK)==ACK){end=true;break;}
                }
                if(!end)throw new IOException("文件尾没有得到确认。");
                if(y){Handshake();SendPacket(0,new byte[128]);}
            }
        }
        byte[] ReceiveBlock(int start,out int number){
            int size=start==STX?1024:128;
            byte[] body=new byte[2+size+(useCrc?2:1)];
            number=-1;
            int offset=0;var silence=Stopwatch.StartNew();
            while(offset<body.Length){
                Check();int n=read(body,offset,body.Length-offset);
                if(n>0){offset+=n;silence.Restart();}
                else if(silence.ElapsedMilliseconds>3000)return null;
            }
            if(body[0]+body[1]!=255)return null;
            int expected=useCrc?(body[size+2]<<8)+body[size+3]:body[size+2];
            if(expected!=CheckValue(body,2,size,useCrc))return null;
            number=body[0];
            byte[] data=new byte[size];Buffer.BlockCopy(body,2,data,0,size);return data;
        }
        void Header(byte[] block){
            int end=Array.IndexOf(block,(byte)0);
            if(end<1)throw new InvalidDataException("没有收到 YMODEM 文件头。");
            int last=end+1;while(last<block.Length && block[last]>='0' && block[last]<='9')last++;
            if(last==end+1)throw new InvalidDataException("未提供 YMODEM 文件长度。");
            long len;
            if(!long.TryParse(Encoding.ASCII.GetString(block,end+1,last-end-1),out len) || len<0)throw new InvalidDataException("文件长度无效。");
            request.Expected=len;
        }
        void DownloadTo(Stream output){
            int expect=y?0:1,failed=0;
            long total=0;bool first=true,final=false,eot=false;
            SendByte(useCrc?C:NAK);
            while(failed<Tries){
                int start=Control(first?3500:6000,SOH,STX,EOT);
                if(start<0){failed++;SendByte(first && useCrc?C:NAK);continue;}
                if(start==EOT){
                    if(request.Expected>=0 && total!=request.Expected)throw new InvalidDataException("文件未传完，收到的字节数与预期长度不符。");
                    if(!y){SendByte(ACK);return;}
                    if(!eot){SendByte(NAK);eot=true;continue;}
                    SendByte(ACK);SendByte(C);expect=0;final=first=true;failed++;continue;
                }
                int number;byte[] block=ReceiveBlock(start,out number);
                if(block==null){failed++;SendByte(NAK);continue;}
                if(number!=expect){
                    if(number==((expect+255)&255) && (!first || y && expect==1 && number==0)){
                        SendByte(ACK);if(first)SendByte(C);
                    }else SendByte(NAK);
                    failed++;continue;
                }
                if(y && first && expect==0){
                    if(final){
                        if(block[0]!=0)throw new IOException("仅支持单文件 YMODEM，接收方未请求更多文件。");
                        SendByte(ACK);return;
                    }
                    Header(block);expect=1;failed=0;SendByte(ACK);SendByte(C);continue;
                }
                first=false;failed=0;
                int count=block.Length;
                if(request.Expected>=0){
                    if(request.Expected<=total)throw new InvalidDataException("发送方数据超出预期长度。");
                    count=(int)Math.Min((long)count,request.Expected-total);
                }
                output.Write(block,0,count);total+=count;expect=(expect+1)&255;
                Progress(total,request.Expected);SendByte(ACK);
            }
            throw new IOException("接收超时或连续校验失败。");
        }
        public void Run(){
            if(request.Mode==3){new ZModem(request,read,write).Run();return;}
            request.Status="等待对端握手…";
            try{
                if(request.Upload)Upload();
                else{
                    if(File.Exists(request.Path))throw new IOException("请使用未占用的文件名。");
                    string partial=request.Path+"."+Guid.NewGuid().ToString("N")+".part";
                    try{
                        using(var f=new FileStream(partial,FileMode.CreateNew,FileAccess.Write,FileShare.None))DownloadTo(f);
                        File.Move(partial,request.Path);
                    }finally{if(File.Exists(partial))File.Delete(partial);}
                }
            }catch{
                try{write(new byte[]{CAN,CAN,CAN,CAN,CAN});}catch{}
                throw;
            }
        }
    }
}
