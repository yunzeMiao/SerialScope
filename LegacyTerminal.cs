using System;
using System.Net.Sockets;
using System.Collections.Generic;
using System.Text;
using System.IO;
using System.Threading;

namespace SerialScope
{
    // A streaming TELNET parser. TCP can split IAC sequences and sub-negotiations at any byte.
    internal sealed class TelnetCodec {
        const byte IAC=255,DO=253,DONT=254,WILL=251,WONT=252,SB=250,SE=240;
        byte negotiation;int state;
        bool sizeEnabled;
        readonly List<byte> sub=new List<byte>();
        public int Columns=100,Rows=32;
        readonly Action<byte[]> reply;
        public TelnetCodec(Action<byte[]> output){reply=output;}
        public static byte[] Data(byte[] b){
            if(Array.IndexOf(b,IAC)<0)return b;
            var list=new List<byte>();foreach(byte x in b){list.Add(x);if(x==IAC)list.Add(x);}return list.ToArray();
        }
        public void Resize(int cols,int rows){
            Columns=cols;Rows=rows;
            if(!sizeEnabled)return;
            var packet=new List<byte>{IAC,SB,31};
            packet.AddRange(Data(new byte[]{(byte)(cols>>8),(byte)cols,(byte)(rows>>8),(byte)rows}));
            packet.Add(IAC);packet.Add(SE);reply(packet.ToArray());
        }
        void Option(byte option){
            bool allow;
            switch(negotiation){
                case DO:
                    allow=option==0 || option==3 || option==24 || option==31;
                    reply(new byte[]{IAC,allow?WILL:WONT,option});
                    if(option==31){sizeEnabled=true;Resize(Columns,Rows);}break;
                case WILL:
                    allow=option==1 || option==3 || option==0;
                    reply(new byte[]{IAC,allow?DO:DONT,option});break;
                case DONT: if(option==31)sizeEnabled=false;break;
            }
        }
        public int Parse(byte[] bytes,int n){
            int write=0;
            for(int i=0;i<n;i++){
                byte b=bytes[i];
                switch(state){
                case 0: if(b==IAC)state=1;else bytes[write++]=b;break;
                case 1:
                    if(b==IAC){bytes[write++]=b;state=0;}
                    else if(b==SB){sub.Clear();state=3;}
                    else if(b>=WILL && b<=DONT){negotiation=b;state=2;}
                    else state=0;
                    break;
                case 2: Option(b);state=0;break;
                case 3: if(b==IAC)state=4;else if(sub.Count<512)sub.Add(b);break;
                case 4:
                    if(b==SE){
                        if(sub.Count==2 && sub[0]==24 && sub[1]==1)
                            reply(new byte[]{IAC,SB,24,0,88,84,69,82,77,IAC,SE});
                        state=0;
                    }else state=3;
                    break;
                }
            }
            return write;
        }
    }
    internal sealed class LegacyTerminal {
        readonly object writing=new object();
        readonly Endpoint spec;
        readonly TelnetCodec codec;
        volatile TcpClient socket;
        NetworkStream stream;
        volatile bool cancelled;
        public LegacyTerminal(Endpoint e){spec=e;if(e.Kind=="Telnet")codec=new TelnetCodec(Packet);}
        void Packet(byte[] bytes){lock(writing)stream.Write(bytes,0,bytes.Length);}
        public void Write(byte[] bytes){Packet(codec==null?bytes:TelnetCodec.Data(bytes));}
        public void Resize(int cols,int rows){if(codec!=null && stream!=null)lock(codec)codec.Resize(cols,rows);}
        public void Stop(){cancelled=true;var client=socket;if(client!=null)client.Close();}
        public int Run(int cols,int rows,Action ready,Action<byte[],int> receive){
            using(var client=new TcpClient(AddressFamily.InterNetworkV6)){
                socket=client;if(cancelled)return 0;
                client.Client.DualMode=true;client.NoDelay=true;client.SendTimeout=5000;
                var op=client.BeginConnect(spec.Host,spec.Port==0?Endpoint.DefaultPort(spec.Kind):spec.Port,null,null);
                using(var wait=op.AsyncWaitHandle)if(!wait.WaitOne(15000))throw new IOException("连接超时。");
                client.EndConnect(op);
                using(stream=client.GetStream()){
                    if(codec==null){
                        Packet(Encoding.UTF8.GetBytes("\0"+spec.User+"\0"+spec.User+"\0xterm/38400\0"));
                        stream.ReadTimeout=15000;
                        int first=stream.ReadByte();if(first!=0)throw new IOException("Rlogin 服务器未接受会话。");
                        stream.ReadTimeout=Timeout.Infinite;
                    }else Resize(cols,rows);
                    ready();
                    int n;byte[] data=new byte[32768];
                    while(!cancelled && (n=stream.Read(data,0,data.Length))!=0){
                        if(codec!=null)lock(codec)n=codec.Parse(data,n);
                        if(n>0)receive(data,n);
                    }
                }
            }
            return 0;
        }
    }
}
