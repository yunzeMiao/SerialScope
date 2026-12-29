using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Threading;
using SerialScope;

// A short-read duplex link for exercising both sides without touching real hardware.
internal static class XyChecks {
    sealed class Pipe {
        readonly BlockingCollection<byte> queue=new BlockingCollection<byte>();
        public int Read(byte[] data,int pos,int n){
            byte first;
            if(!queue.TryTake(out first,25))return 0;
            data[pos]=first;
            int size=1;
            while(size<Math.Min(n,37) && queue.TryTake(out data[pos+size]))size++;
            return size;
        }
        public void Send(byte[] data){foreach(byte b in data)queue.Add(b);}
    }
    static void Pair(string folder,int mode,int count,bool bad,bool sum,bool padding,Action<bool,string> verify){
        var send=new SerialTransfer{Mode=mode,Path=Path.Combine(folder,"sender.bin"),Upload=true};
        var receive=new SerialTransfer{Mode=mode,Path=Path.Combine(folder,"receiver.bin"),Checksum=sum};
        if(!padding && mode!=2)receive.Expected=count;
        var source=new byte[count];new Random(1567).NextBytes(source);
        if(source.Length>2)source[source.Length-1]=26;
        File.WriteAllBytes(send.Path,source);
        var down=new Pipe();var up=new Pipe();
        bool changed=false,retried=false;
        var sender=new XyModem(send,up.Read,delegate(byte[] data){
            if(bad && data.Length>=128 && (mode==3 || data[1]==1)){
                if(!changed){changed=true;var corrupt=(byte[])data.Clone();corrupt[5]^=4;down.Send(corrupt);return;}
                retried=true;
            }
            down.Send(data);
        });
        var receiver=new XyModem(receive,down.Read,up.Send);
        Exception error1=null,error2=null;
        var a=new Thread(new ThreadStart(delegate{try{sender.Run();}catch(Exception e){error1=e;}})){IsBackground=true};
        var b=new Thread(new ThreadStart(delegate{try{receiver.Run();}catch(Exception e){error2=e;}})){IsBackground=true};
        a.Start();b.Start();
        if(!a.Join(12000) || !b.Join(12000)){
            send.Cancel=receive.Cancel=true;a.Join(1000);b.Join(1000);
            throw new Exception("Duplex transfer timed out.");
        }
        if(error1!=null)throw error1;if(error2!=null)throw error2;
        var result=File.ReadAllBytes(receive.Path);
        var expected=padding?source.Concat(Enumerable.Repeat((byte)26,(128-count%128)%128)).ToArray():source;
        verify(result.SequenceEqual(expected) && (!bad || changed && retried),"mode "+mode+" duplex "+count+" B"+
            (bad?" retry on corrupted block":"")+(sum?" checksum":" CRC")+(padding?" preserve padding":""));
        File.Delete(receive.Path);
    }
    internal static void Run(string root,Action<bool,string> verify){
        var folder=Path.Combine(root,"xy-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
        byte[] packet=XyModem.Packet(1,System.Text.Encoding.ASCII.GetBytes("123456789"),true);
        verify(packet[packet.Length-2]==0x31 && packet.Last()==0xc3,"XMODEM CRC-16 reference value");
        Pair(folder,0,33013,true,false,false,verify);
        Pair(folder,0,71,false,true,true,verify);
        Pair(folder,1,4119,true,false,false,verify);
        Pair(folder,2,1536,true,false,false,verify);
        Pair(folder,2,0,false,false,false,verify);
        var init=ZModem.HexFrame(1,0x23000000);
        verify(System.Text.Encoding.ASCII.GetString(init,4,14)=="0100000023be50","standard ZMODEM initialization frame");
        Pair(folder,3,20731,false,false,false,verify);
        Pair(folder,3,0,false,false,false,verify);
        Pair(folder,3,32341,true,false,false,verify);
        var job=new SerialTransfer{Mode=2,Path=Path.Combine(folder,"cancel.bin")};
        bool abort=false,notified=false;
        try{new XyModem(job,delegate{job.Cancel=true;return 0;},delegate(byte[] b){notified=b.Length>1 && b[0]==24;}).Run();}
        catch(OperationCanceledException){abort=true;}
        verify(abort && notified && !File.Exists(job.Path) && Directory.GetFiles(folder,"*.part").Length==0,"cancel removes partial and signals peer");
        job.Cancel=false;File.WriteAllText(job.Path,"original");abort=false;
        try{new XyModem(job,delegate{throw new Exception("must not read");},delegate{}).Run();}catch(IOException){abort=true;}
        verify(abort && File.ReadAllText(job.Path)=="original","never overwrite an existing download");
        var broken=new Pipe();broken.Send(new byte[]{24,24});
        job.Path=Path.Combine(folder,"remote-cancel.bin");abort=false;
        try{new XyModem(job,broken.Read,delegate{}).Run();}catch(IOException){abort=true;}
        verify(abort && !File.Exists(job.Path),"peer cancellation discards data");
        var shortFile=new SerialTransfer{Mode=0,Path=Path.Combine(folder,"early.bin"),Expected=129};
        broken.Send(XyModem.Packet(1,new byte[128],true));broken.Send(new byte[]{4});abort=false;
        try{new XyModem(shortFile,broken.Read,delegate{}).Run();}catch(InvalidDataException){abort=true;}
        verify(abort && !File.Exists(shortFile.Path),"early EOT cannot complete an incomplete download");
    }
}
