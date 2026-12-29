using System;
using System.IO;
using System.Text;
using System.Globalization;
using System.Collections.Generic;
using System.Diagnostics;

namespace SerialScope {
    // Standard, single-file, binary ZMODEM for 8-bit serial sessions. The peer can request
    // retransmission, but cannot choose the local path or run commands.
    internal sealed class ZModem {
        const byte Pad=42,Esc=24,Hex=66,Bin=65,Bin32=67;
        const byte Request=0,Ready=1,Settings=2,Ack=3,Offer=4,Skip=5,Nak=6,Abort=7,Fin=8,Position=9,Data=10,Eof=11,Error=12,Cancel=16,Command=18;
        const byte End=104,More=105,CheckPoint=106,WaitAck=107;
        const int RetryLimit=10;
        const uint Caps=0x63000000; // full duplex, overlapped I/O, receive CRC32, escape controls
        readonly SerialTransfer job;
        readonly Func<byte[],int,int,int> read;
        readonly Action<byte[]> write;
        readonly byte[] cache=new byte[4096];
        readonly Stopwatch clock=Stopwatch.StartNew();
        int cached,index,abortCount;
        bool prefetch;
        long deadline;
        struct Frame {
            public byte Type;
            public uint Value;
            public bool Wide;
        }
        public ZModem(SerialTransfer request,Func<byte[],int,int,int> input,Action<byte[]> output){
            job=request;read=input;write=output;
        }
        void Check(){
            if(job.Cancel)throw new OperationCanceledException("用户已取消。");
        }
        static ushort Crc16(ushort crc,byte b){
            int x=crc^(b<<8);
            for(int i=0;i<8;i++)x=((x&0x8000)!=0?(x<<1)^0x1021:x<<1)&65535;
            return (ushort)x;
        }
        static uint Crc32(uint crc,byte b){
            crc^=b;
            for(int i=0;i<8;i++)crc=(crc&1)==1?(crc>>1)^0xedb88320u:crc>>1;
            return crc;
        }
        static byte[] Trailer(byte[] data,bool wide){
            if(wide){
                uint c=0xffffffff;
                foreach(var b in data)c=Crc32(c,b);
                c=~c;
                return new[]{(byte)c,(byte)(c>>8),(byte)(c>>16),(byte)(c>>24)};
            }
            ushort sum=0;foreach(var b in data)sum=Crc16(sum,b);
            return new[]{(byte)(sum>>8),(byte)sum};
        }
        static void Escape(List<byte> dest,byte b){
            if((b&0x60)==0){dest.Add(Esc);dest.Add((byte)(b^64));}
            else dest.Add(b);
        }
        static byte[] Code(byte type,uint value){
            return new[]{type,(byte)value,(byte)(value>>8),(byte)(value>>16),(byte)(value>>24)};
        }
        internal static byte[] HexFrame(byte type,uint value){
            var msg=new List<byte>{Pad,Pad,Esc,Hex};
            byte[] body=Code(type,value);
            foreach(var chunk in new[]{body,Trailer(body,false)})
                foreach(var b in chunk)msg.AddRange(Encoding.ASCII.GetBytes(b.ToString("x2",CultureInfo.InvariantCulture)));
            msg.Add(13);msg.Add(138);
            if(type!=Fin && type!=Ack)msg.Add(17);
            return msg.ToArray();
        }
        void Send(byte type,uint value=0){
            Check();write(HexFrame(type,value));
        }
        void Binary(byte type,uint value,bool wide=false){
            Check();
            var msg=new List<byte>{Pad,Esc,wide?Bin32:Bin};
            var body=Code(type,value);
            foreach(var chunk in new[]{body,Trailer(body,wide)})foreach(byte b in chunk)Escape(msg,b);
            write(msg.ToArray());
        }
        void Packet(byte[] payload,int count,byte end,bool wide=false){
            Check();
            var part=new byte[count+1];Buffer.BlockCopy(payload,0,part,0,count);part[count]=end;
            var msg=new List<byte>(count+12);
            for(int i=0;i<count;i++)Escape(msg,part[i]);
            msg.Add(Esc);msg.Add(end);
            foreach(byte b in Trailer(part,wide))Escape(msg,b);
            if(end==WaitAck)msg.Add(17);
            write(msg.ToArray());
        }
        int ReadByte(){
            while(true){
                Check();
                if(index==cached){
                    if(clock.ElapsedMilliseconds>=deadline)throw new TimeoutException("ZMODEM 等待对端超时。");
                    cached=read(cache,0,prefetch?cache.Length:1);index=0;
                    if(cached==0)continue;
                }
                byte b=cache[index++];
                if(b==Esc){if(++abortCount>=5)throw new IOException("对端取消传输。");}
                else abortCount=0;
                if(b==17 || b==19 || b==145 || b==147)continue;
                return b;
            }
        }
        int ReadEscaped(bool marker){
            int b=ReadByte();if(b!=Esc)return b;
            b=ReadByte();
            while(b==Esc)b=ReadByte();
            if(marker && b>=End && b<=WaitAck)return 256+b;
            if(b==108)return 127;
            if(b==109)return 255;
            if((b&0x60)!=0x40)throw new InvalidDataException("无效的 ZMODEM 转义。");
            return b^64;
        }
        int Nibble(){
            int x=ReadByte()&127;
            if(x>='0' && x<='9')return x-'0';
            x|=32;if(x>='a' && x<='f')return x-'a'+10;
            throw new InvalidDataException("无效的 ZMODEM 帧头。");
        }
        byte Decode(bool hex){
            return hex?(byte)((Nibble()<<4)|Nibble()):(byte)ReadEscaped(false);
        }
        void Verify(byte[] bytes,bool wide,bool hex){
            bool good=true;
            foreach(byte expected in Trailer(bytes,wide))if(Decode(hex)!=expected)good=false;
            if(!good)throw new InvalidDataException("ZMODEM 数据校验失败。");
        }
        Frame Header(int ms=5500){
            deadline=clock.ElapsedMilliseconds+ms;
            while(true){
                if(clock.ElapsedMilliseconds>deadline)throw new TimeoutException("等待 ZMODEM 帧超时。");
                if((ReadByte()&127)!=Pad)continue;
                int c;
                do{c=ReadByte()&127;}while(c==Pad);
                if(c!=Esc)continue;
                int flag=ReadByte()&127;
                if(flag!=Hex && flag!=Bin && flag!=Bin32)continue;
                bool hex=flag==Hex,wide=flag==Bin32;
                byte[] bytes=new byte[5];
                for(int j=0;j<5;j++)bytes[j]=Decode(hex);
                Verify(bytes,wide,hex);
                if(hex){
                    int ending=ReadByte()&127;
                    if(ending==13)ending=ReadByte()&127;
                    if(ending!=10)throw new InvalidDataException("帧头结束符无效。");
                }
                if(bytes[0]==Abort || bytes[0]==Cancel || bytes[0]==Error)throw new IOException("对端中止传输。");
                if(bytes[0]==Command)throw new IOException("不接受远端执行请求。");
                return new Frame{Type=bytes[0],Value=(uint)(bytes[1]|bytes[2]<<8|bytes[3]<<16|bytes[4]<<24),Wide=wide};
            }
        }
        byte[] Subpacket(bool wide,out byte end){
            var part=new List<byte>(1025);
            prefetch=true;
            try{
                deadline=clock.ElapsedMilliseconds+5000;
                while(part.Count<=8192){
                    int x=ReadEscaped(true);part.Add((byte)x);
                    if(x>255){
                        var data=part.ToArray();Verify(data,wide,false);
                        end=(byte)x;Array.Resize(ref data,data.Length-1);return data;
                    }
                    if((part.Count&31)==0)deadline=clock.ElapsedMilliseconds+5000;
                }
            }finally{prefetch=false;}
            throw new InvalidDataException("数据块超过 8192 字节。");
        }
        byte[] ControlPacket(Frame frame){
            byte end;var body=Subpacket(frame.Wide,out end);
            if(end!=WaitAck && end!=End)throw new InvalidDataException("控制帧未完整结束。");
            return body;
        }
        void Progress(long pos,long length){
            job.Status="ZMODEM    "+(job.Upload?"已发送 ":"已接收 ")+pos.ToString("N0")+" B"+(length>0?"    "+(pos*100.0/length).ToString("F1")+"%":"");
        }
        static long FileSize(byte[] header){
            int n=Array.IndexOf(header,(byte)0);
            if(n<=0 || n>=header.Length-1)throw new InvalidDataException("未收到文件元数据。");
            int j=n+1;while(j<header.Length && header[j]>='0' && header[j]<='9')j++;
            uint size;
            if(j==n+1 || !uint.TryParse(Encoding.ASCII.GetString(header,n+1,j-n-1),out size))throw new InvalidDataException("文件长度无效或超出 4 GiB。");
            return size;
        }
        void Receive(Stream f){
            bool offered=false,complete=false;
            long length=0;
            int failures=0;
            Send(Ready,Caps);
            while(failures<RetryLimit){
                try{
                    Frame h=Header();
                    byte marker;
                    switch(h.Type){
                        case Request:Send(Ready,Caps);failures++;break;
                        case Settings:ControlPacket(h);Send(Ack,1);failures++;break;
                        case Offer:
                            var meta=ControlPacket(h);
                            if(complete){Send(Skip);failures++;break;}
                            long expected=FileSize(meta);
                            if(offered && expected!=length)throw new IOException("不允许传输中更换文件。");
                            if(offered)failures++;else failures=0;
                            length=expected;offered=true;Send(Position,(uint)f.Position);break;
                        case Data:
                            if(!offered || complete || h.Value!=f.Position)throw new InvalidDataException("传输位置不一致。");
                            do{
                                var block=Subpacket(h.Wide,out marker);
                                if(f.Position+block.Length>length)throw new IOException("数据超出声明的文件长度。");
                                f.Write(block,0,block.Length);
                                if(block.Length>0)failures=0;else failures++;
                                if(failures>=RetryLimit)throw new IOException("连续空数据块过多。");
                                Progress(f.Position,length);
                                if(marker==CheckPoint || marker==WaitAck)Send(Ack,(uint)f.Position);
                            }while(marker==More || marker==CheckPoint);
                            break;
                        case Eof:
                            if(!offered || h.Value!=f.Position || f.Position!=length)throw new InvalidDataException("文件尚未完整接收。");
                            f.Flush();complete=true;Send(Ready,Caps);failures++;break;
                        case Fin:
                            if(!complete)throw new IOException("未收到完整文件。");
                            Send(Fin);
                            deadline=clock.ElapsedMilliseconds+2500;
                            try{
                                int seen=0;
                                for(int i=0;i<32 && seen<2;i++)seen=ReadByte()=='O'?seen+1:0;
                            }catch(TimeoutException){}
                            return;
                        default:Send(Nak);failures++;break;
                    }
                }catch(TimeoutException){failures++;Send(offered && !complete?Position:Ready,offered && !complete?(uint)f.Position:Caps);}
                catch(InvalidDataException){failures++;if(offered && !complete)Send(Position,(uint)f.Position);else Send(Nak);}
            }
            throw new IOException("ZMODEM 连续重试失败。");
        }
        void SendFile(Stream f){
            if(f.Length>uint.MaxValue)throw new IOException("ZMODEM 单文件须小于 4 GiB。");
            string name=Path.GetFileName(job.Path);
            var meta=Encoding.UTF8.GetBytes(name+"\0"+f.Length.ToString(CultureInfo.InvariantCulture)+" 0 0 0 1 "+f.Length.ToString(CultureInfo.InvariantCulture)+"\0");
            if(meta.Length>1024)throw new IOException("文件名过长。");
            Frame init=new Frame();bool connected=false;
            for(int attempt=0;attempt<RetryLimit;attempt++){
                Send(Request);
                try{init=Header(4300);if(init.Type==Ready){connected=true;break;}}
                catch(TimeoutException){}catch(InvalidDataException){}
            }
            if(!connected)throw new IOException("等待 ZMODEM 接收方超时。");
            int buffer=(int)(init.Value&65535);
            bool fullDuplex=(init.Value&0x01000000)!=0;
            bool wide=(init.Value&0x20000000)!=0;
            bool accepted=false;
            for(int attempt=0;attempt<RetryLimit;attempt++){
                Binary(Offer,0x01000000,wide);Packet(meta,meta.Length,WaitAck,wide);
                try{
                    Frame reply=Header();
                    for(int i=0;i<3 && reply.Type==Ready;i++)reply=Header();
                    if(reply.Type==Skip)throw new IOException("接收方跳过了文件。");
                    if(reply.Type==Position && reply.Value==0){accepted=true;break;}
                }catch(TimeoutException){}catch(InvalidDataException){}
            }
            if(!accepted)throw new IOException("对端未接受本次完整文件传输。");
            byte[] data=new byte[buffer>0?Math.Min(buffer,1024):1024];
            int retries=0;long confirmed=0;
            bool end=false;
            while(retries<RetryLimit && !end){
                try{
                    Binary(Data,(uint)f.Position,wide);
                    int since=0;
                    do{
                        int n=f.Read(data,0,data.Length);since+=n;
                        bool last=f.Position==f.Length;
                        byte flag=last?End:buffer>0 || !fullDuplex?WaitAck:since>=8192?CheckPoint:More;
                        Packet(data,n,flag,wide);Progress(f.Position,f.Length);
                        if(last)break;
                        if(flag==More)continue;
                        Frame reply=Header(9000);
                        if(reply.Type==Position){
                            if(reply.Value>f.Position)throw new IOException("对端重发请求越界。");
                            f.Position=confirmed=reply.Value;retries++;break;
                        }
                        if(reply.Type!=Ack)throw new InvalidDataException("未收到数据确认。");
                        confirmed=f.Position;since=0;retries=0;
                        if(flag==WaitAck)Binary(Data,(uint)f.Position,wide);
                    }while(f.Position<f.Length);
                    if(f.Position!=f.Length)continue;
                    Send(Eof,(uint)f.Length);
                    Frame result=Header(9000);
                    if(result.Type==Ready){end=true;break;}
                    if(result.Type==Position && result.Value<=f.Length){f.Position=confirmed=result.Value;retries++;continue;}
                    throw new InvalidDataException("文件结尾未被确认。");
                }catch(TimeoutException){f.Position=confirmed;retries++;}
                catch(InvalidDataException){f.Position=confirmed;retries++;}
            }
            if(!end)throw new IOException("对端未确认收到完整文件。");
            for(int i=0;i<5;i++){
                Send(Fin);
                try{if(Header(3200).Type==Fin){write(new byte[]{79,79});return;}}
                catch(TimeoutException){}catch(InvalidDataException){}
            }
            throw new IOException("文件已发送，但结束握手未完成。");
        }
        public void Run(){
            job.Status="等待 ZMODEM 握手…";
            try{
                if(job.Upload){
                    using(var source=File.Open(job.Path,FileMode.Open,FileAccess.Read,FileShare.Read))SendFile(source);
                }else{
                    if(File.Exists(job.Path))throw new IOException("本地文件已存在。");
                    string partial=job.Path+"."+Guid.NewGuid().ToString("N")+".part";
                    try{
                        using(var dest=File.Open(partial,FileMode.CreateNew,FileAccess.Write,FileShare.None))Receive(dest);
                        File.Move(partial,job.Path);
                    }finally{if(File.Exists(partial))File.Delete(partial);}
                }
            }catch{
                try{write(new byte[]{24,24,24,24,24,24,24,24,8,8,8,8,8,8,8,8});}catch{}
                throw;
            }
        }
    }
}
