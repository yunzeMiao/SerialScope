using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Collections.Generic;
using System.Threading;
using SerialScope;

// Standalone regression checks. Uses only generated data and files under the supplied test directory.
internal static class Checks
{
    static void Verify(bool b,string name) {
        if(!b)throw new Exception(name);
        Console.WriteLine("OK "+name);
    }
    static DateTime moment=new DateTime(2026,5,20,12,34,56,789);
    static List<LogRow> Decode(int mode,byte[] bytes){
        var rows=new List<LogRow>();var d=new LineDecoder(mode,false,rows.Add);
        foreach(byte b in bytes)d.Push(new[]{b},1,moment);
        d.Finish(moment);return rows;
    }
    static void Naming(string parent){
        var dir=Path.Combine(parent,"naming");
        var now=new DateTime(2025,1,2,9,8,7,456);
        const string first="COM3_20250102_090807";
        var o=new Options{Port="COM3",Folder=dir,Save=true,Raw=true,Baud=921600};
        using(var w=new CaptureWriter(o,delegate{},1,now)){
            Verify(Path.GetFileName(w.LogPath)==first+".log" && Path.GetFileName(w.RawPath)==first+".bin","COM + date + seconds only, raw matches");
            w.Transmitted("one",now);
            w.Transmitted("two",now);
            Verify(Path.GetFileName(w.LogPath)==first+"_part002.log","only subsequent segments carry a part number");
        }
        using(var next=new CaptureWriter(o,delegate{},1024,now)){
            Verify(Path.GetFileName(next.LogPath)==first+"_02.log" && Path.GetFileName(next.RawPath)==first+"_02.bin" &&
                   File.ReadAllText(Path.Combine(dir,first+".log")).Contains("one"),"same second reconnect never overwrites prior data");
        }
        o.Port="COM4";
        using(var next=new CaptureWriter(o,delegate{},1024,now))
            Verify(Path.GetFileName(next.LogPath)=="COM4_20250102_090807.log","distinct port same time no suffix");
        o.NamePattern="测试_{COM}_{baud}_yyyy-MM-dd_HH-mm-ss_fff.log";
        using(var custom=new CaptureWriter(o,delegate{},1024,now))
            Verify(Path.GetFileName(custom.LogPath)=="测试_COM4_921600_2025-01-02_09-08-07_456.log","custom text, port, baud, date, optional ms, extension once");
        o.NamePattern="yyyyMMdd_HHmmss";
        File.WriteAllText(Path.Combine(dir,"20250102_090807.bin"),"prior");
        using(var next=new CaptureWriter(o,delegate{},1024,now)){
            Verify(Path.GetFileName(next.LogPath)=="20250102_090807_02.log" && File.ReadAllText(Path.Combine(dir,"20250102_090807.bin"))=="prior","raw-only collision handled");
        }
        o.NamePattern="repeat";
        string[] paths=new string[10];
        System.Threading.Tasks.Parallel.For(0,paths.Length,i=>{
            using(var writer=new CaptureWriter(o,delegate{},1024,now)){
                paths[i]=writer.LogPath;
                writer.Transmitted("value="+i,now);
            }
        });
        Verify(paths.Distinct().Count()==paths.Length && paths.Select((p,i)=>File.ReadAllText(p).Contains("value="+i)).All(v=>v),"10 concurrent same-name writers keep separate files");
        foreach(string pattern in new[]{"../old","a:b","COM3","CON.txt","nul",".log","...","{unknown}","{COM", "bad\ninput", "A*"}){
            bool invalid=false;
            try{LogNaming.Format(pattern,now,"COM3",115200);}catch(FormatException){invalid=true;}
            if(!invalid)throw new Exception("invalid pattern accepted "+pattern);
        }
        Verify(true,"invalid, reserved and traversal names rejected");
    }
    static void Main(string[] args) {
        string folder=Path.Combine(args[0],Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        Naming(folder);
        foreach(int mode in new[]{0,1}) {
            string input="中文日志😄\r\nWARN 测试\n\rERROR 异常\r最后一行";
            var rows=Decode(mode,LineDecoder.GetEncoding(mode).GetBytes(input));
            Verify(rows.Count==5 && rows[0].Message=="中文日志😄" && rows[1].Level==1 && rows[2].Message=="" && rows[3].Level==2 && rows[4].Message=="最后一行","bytewise decode, CRLF/LF/CR, tail, mode "+mode);
        }
        Verify(Decode(0,Encoding.UTF8.GetBytes("\x1B[1;32mhello\x1B[0m\r\n"))[0].Message=="hello","ANSI CSI");
        Verify(Decode(3,new byte[36]).Count==3,"HEX tail");
        var options=new Options{Port="SIM",Folder=folder,Save=true,Raw=true,Mode=0,Baud=115200,Bits=8,Flow=System.IO.Ports.Handshake.None,Check=System.IO.Ports.Parity.None,Stop=System.IO.Ports.StopBits.One};
        var received=new List<LogRow>();
        var writer=new CaptureWriter(options,received.Add,1024);
        var sample=Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("系统启动\r\n[ERR] device test\n",300))+"末尾");
        using(writer){
            for(int i=0;i<sample.Length;i+=13){
                byte[] part=sample.Skip(i).Take(13).ToArray();writer.Push(part,part.Length,moment);
                writer.FlushIfDue(i);
            }
            Verify(writer.Pending.Message=="末尾","live preview of unfinished line");
        }
        Verify(File.ReadAllBytes(writer.RawPath).SequenceEqual(sample),"raw byte equality");
        var logs=Directory.GetFiles(folder,"*.log").OrderBy(s=>s,StringComparer.Ordinal).ToArray();
        var roundtrip=logs.SelectMany(path=>new LogFile(path,0,CancellationToken.None).ReadPage(0,CancellationToken.None)).ToList();
        Verify(logs.Length>1 && received.Count==601 && received.Select(r=>r.ToText(true)).SequenceEqual(roundtrip.Select(r=>r.ToText(true))) && roundtrip[0].Stamp=="12:34:56.789","rotation with time and reopen, no missing lines");
        var root=Library.NewRoot();var group=CommandNode.Group("设备");
        root.Children.Add(group);
        foreach(string s in Library.endings){
            var cmd=new CommandNode{Name="读数据",Text="read",Ending=s,Note="a=b"};
            group.Children.Add(cmd);
            if(!Encoding.UTF8.GetBytes(cmd.Text+s).SequenceEqual(Library.Encode(cmd.Text,s,0)))throw new Exception("encoded suffix");
        }
        string path1=Path.Combine(folder,"commands.json");
        Library.Write(path1,root);
        Library.Write(path1,root);
        var back=Library.Read(path1);
        Verify(back.CountCommands()==6 && Library.Merge(back,root)==0,"save, reopen, merge, all endings");
        bool blocked=false;
        try {Library.Encode("a\nb","",0);}catch(InvalidDataException){blocked=true;}
        Verify(blocked,"block embedded newlines");
        // Run the write path without opening a port or starting a background worker.
        var tx=new Receiver(options,true);
        var state=(Batch)typeof(Receiver).GetField("box",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).GetValue(tx);
        state.Status="SIM";
        var bytes=Encoding.UTF8.GetBytes("error\r\n");
        var txLog=new CaptureWriter(options,tx.Received);
        Verify(tx.QueueSend(bytes,"error") && !tx.QueueSend(bytes,"error"),"reject a second pending send");
        tx.WritePending(delegate(byte[] b){throw new IOException("synthetic failure");},txLog);
        var failed=tx.Take();
        Verify(failed.TxError!=null && failed.Rows.Count==0 && failed.TxBytes==0,"write failure has no success row");
        tx.QueueSend(bytes,"error");tx.WritePending(delegate(byte[] b){},txLog);
        var sent=tx.Take();
        Verify(sent.Rows.Count==1 && sent.Rows[0].IsTransmission && sent.Rows[0].Level==0 && sent.TxBytes==bytes.Length,"TX takes priority over ERROR highlighting");
        var justSent=new LogFile(txLog.LogPath,0,CancellationToken.None).ReadPage(0,CancellationToken.None);
        Verify(justSent.Count==1 && justSent[0].IsTransmission && justSent[0].Message=="[TX]  error","TX is readable before closing and failed attempts are excluded");
        var rxA=Encoding.UTF8.GetBytes("OK\r\nboard> ");
        var rxB=Encoding.UTF8.GetBytes("\r\n[TX]  device message\r\n完成\r\n");
        txLog.Push(rxA,rxA.Length,DateTime.Now);
        tx.QueueSend(Encoding.UTF8.GetBytes("状态\r\n"),"状态");tx.WritePending(delegate(byte[] b){},txLog);
        txLog.Push(rxB,rxB.Length,DateTime.Now);txLog.Dispose();
        var mixed=new LogFile(txLog.LogPath,3,CancellationToken.None).ReadPage(0,CancellationToken.None);
        Verify(mixed.Select(x=>x.Message).SequenceEqual(new[]{"[TX]  error","OK","board> ","[TX]  状态","[TX]  device message","完成"}) && mixed.Count(x=>x.IsTransmission)==2 && mixed[3].IsTransmission && !mixed[4].IsTransmission,"TX, RX, prompt, escaped device prefix and UTF-8 replay");
        Verify(File.ReadAllBytes(txLog.RawPath).SequenceEqual(rxA.Concat(rxB)),"binary file includes only received bytes");
        options.SaveTx=false;
        var rowsOnly=new List<LogRow>();
        var onlyRx=new CaptureWriter(options,rowsOnly.Add);
        onlyRx.Transmitted("not persisted",moment);onlyRx.Push(rxB,rxB.Length,moment);onlyRx.Dispose();
        Verify(rowsOnly.First().IsTransmission && !File.ReadAllText(onlyRx.LogPath).Contains("not persisted"),"opt-out prevents automatic TX persistence");
        options.SaveTx=true;
        var rotated=new CaptureWriter(options,delegate{},20);
        string firstPath=rotated.LogPath;
        rotated.Transmitted("first",moment);rotated.Transmitted(new string('x',8192),moment);rotated.Dispose();
        var longTx=new LogFile(rotated.LogPath,0,CancellationToken.None).ReadPage(0,CancellationToken.None);
        Verify(rotated.LogPath!=firstPath && longTx.Count==1 && longTx[0].IsTransmission && longTx[0].Message.Length==8198,"rotation and full-length TX round trip");
        Verify(!new LogRow(1,moment,"[TX]  error").IsTransmission,"incoming text cannot impersonate a sent row");
        // The demo backend exercises two simultaneous log files without opening any COM device.
        var a=new Receiver(new Options{Port="mock_A",Folder=folder,Save=true,Mode=0},true);
        var bPort=new Receiver(new Options{Port="mock_B",Folder=folder,Save=true,Mode=1},true);
        a.Start();bPort.Start();
        try{
            Verify(SpinWait.SpinUntil(()=>a.Take().Status!=null && bPort.Take().Status!=null,4000),"two simulated ports live");
            Verify(a.QueueSend(Encoding.UTF8.GetBytes("cmdA\r\n"),"cmdA") &&
              bPort.QueueSend(Encoding.GetEncoding(54936).GetBytes("指令乙\r\n"),"指令乙"),"queue two distinct commands");
            Verify(SpinWait.SpinUntil(()=>a.Take().TxBytes>0 && bPort.Take().TxBytes>0,4000),"both ports completed writes");
        }finally{a.Stop();bPort.Stop();}
        Verify(SpinWait.SpinUntil(()=>a.Take().Done && bPort.Take().Done,4000),"both log files drained");
        string pathA=a.Take().Path,pathB=bPort.Take().Path;
        var recordsA=new LogFile(pathA,0,CancellationToken.None).ReadPage(0,CancellationToken.None);
        var recordsB=new LogFile(pathB,1,CancellationToken.None).ReadPage(0,CancellationToken.None);
        Verify(pathA!=pathB && recordsA.Single(r=>r.IsTransmission).Message=="[TX]  cmdA"
          && recordsB.Single(r=>r.IsTransmission).Message=="[TX]  指令乙"
          && recordsA.Any(r=>!r.IsTransmission) && recordsB.Any(r=>!r.IsTransmission),"separate files contain only their own commands and responses");
        var large=new History();
        for(int i=1;i<=100000;i++)large.Append(new LogRow(i,moment,"sample"));
        Verify(large.Count<=50000 && large.Last().Number==100000,"100000 rows, bounded history");
        var txt=Path.Combine(folder,"page.txt");
        foreach(Encoding e in new Encoding[]{Encoding.UTF8,Encoding.Unicode,Encoding.BigEndianUnicode}){
            File.WriteAllLines(txt,Enumerable.Range(1,40001).Select(x=>"中文 "+x),e);
            var pages=new LogFile(txt,0,CancellationToken.None);
            Verify(pages.PageCount==3 && pages.ReadPage(1,CancellationToken.None)[0].Message=="中文 20001" && pages.ReadPage(2,CancellationToken.None)[0].Message=="中文 40001","paging "+e.WebName);
        }
        XyChecks.Run(folder,Verify);
        Console.WriteLine("All checks passed.");
    }
}
