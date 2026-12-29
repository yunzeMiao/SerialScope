// Offline feature tests. No connections to network services or physical devices.
using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Linq;
using System.Collections.Generic;
using System.Windows.Controls;
using System.Windows;
using System.Diagnostics;

namespace SerialScope {
    internal sealed partial class ConsoleWindow {
        static void Reject(Action action,string label){
            bool rejected=false;
            try{action();}catch(FormatException){rejected=true;}catch(ArgumentException){rejected=true;}
            CheckClick(rejected,label);
        }
        static void UntilUI(Func<bool> test,string label){
            var time=Stopwatch.StartNew();
            while(!test() && time.ElapsedMilliseconds<8000)WaitForUI(50);
            CheckClick(test(),label);
        }
        static void ProtocolChecks(){
            CheckClick(PasteText("abc\r\ndef\n",0)=="abc\r\ndef" && PasteText("a\n",1)=="a\n" && PasteText("a\r\nb\r\n",2)=="a b","paste remove final newline, preserve or merge");
            CheckClick(UnexpectedInput('\u001B') && UnexpectedInput('\u202E') && !UnexpectedInput('\n'),"paste rejects hidden terminal control and bidi marks");
            CheckClick(RemoteClipboardText(Convert.ToBase64String(Encoding.UTF8.GetBytes("测试内容")))=="测试内容" && RemoteClipboardText("?")==null && RemoteClipboardText("Gw==")==null && RemoteClipboardText("////")==null && RemoteClipboardText(new string('A',43700))==null,"OSC 52 text only, no read, no control codes or oversized data");
            var keys=bindingNames.Take(9).ToArray();keys[0]="Shift+F2";
            CheckClick(ValidKeys(keys) && !ValidKeys(Enumerable.Repeat("F7",9).ToArray()),"nonconflicting custom shortcuts");
            var shortSsh=QuickAddress("ssh -6 -p 2200 engineer@[::1]");
            CheckClick(shortSsh.Port==2200 && shortSsh.Family==2 && shortSsh.User=="engineer" && shortSsh.Host=="::1" &&
                QuickAddress("sftp board 2222").Port==2222 && QuickAddress("rdp lab:3390").Kind=="RDP","local prompt SSH, SFTP and RDP shortcuts");
            CheckClick(QuickAddress("ssh -o ProxyCommand=ignored board")==null && QuickAddress("ssh host run-something")==null &&
                QuickAddress("telnet host 70000")==null && QuickAddress("ssh -4 ftp://board")==null,"local prompt does not accept arbitrary commands or invalid ports");
            var ep=Endpoint.ParseAddress("ssh://dev@[::1]:2222","SSH");
            CheckClick(ep.Host=="::1" && ep.Kind=="SSH" && ep.User=="dev" && ep.Port==2222 && ep.Caption()=="dev@[::1]:2222","IPv6 address, port and account parsing");
            CheckClick(Endpoint.ParseAddress("sftp://admin@board/","SSH").Kind=="SFTP","address protocol parsing");
            foreach(string input in new[]{"-x","bad host","dev:bad@host","board:0","host:65536","host;a","host:1:2","[::1]:0"}){
                Reject(()=>Endpoint.ParseAddress(input,"SSH"),"reject invalid address "+input);
            }
            ep.Forward="L 15000 127.0.0.1 5000\nR 25000 ::1 5000; D 31000";
            ep.Jump="bridge,dev@relay:2222";ep.Validate(false);
            CheckClick(ep.Rules().SequenceEqual(new[]{"-L","127.0.0.1:15000:127.0.0.1:5000","-R","127.0.0.1:25000:[::1]:5000","-D","127.0.0.1:31000"}),"forwarding rules bind to loopback only");
            if(File.Exists(Path.Combine(Environment.SystemDirectory,"OpenSSH","ssh.exe"))){
                var args=CommandPlan.Make(ep).Args;
                CheckClick(args.Contains("StrictHostKeyChecking=ask") && args.Contains("-tt") && args.Contains("-J") && args.Last()=="::1","OpenSSH argument construction and host check");
            }
            ep.Jump="-bad";Reject(()=>ep.Validate(false),"jump validation");
            ep.Jump="";ep.Forward="D 0";Reject(()=>ep.Validate(false),"forward port validation");
            ep.Forward="";ep.Identity=@"\\server\key";Reject(()=>ep.Validate(false),"remote key path refused");
            ep.Identity="";ep.Certificate="other\nfile";Reject(()=>ep.Validate(false),"invalid certificate path refused");
            Reject(()=>TransferSpec.QuotedPath("file\nname"),"control characters refused in transfer path");
            CheckClick(TransferSpec.QuotedPath(@"C:\temp folder\文件.bin")=="\"C:/temp folder/文件.bin\"","single quoted SFTP path");
            var msgs=new List<byte[]>();var parser=new TelnetCodec(msgs.Add);
            var payload=new List<byte>();
            foreach(byte b in new byte[]{81,255,251,1,255,253,31,255,255,255,250,24,1,255,240,82}){
                byte[] one={b};if(parser.Parse(one,1)>0)payload.Add(one[0]);
            }
            CheckClick(payload.SequenceEqual(new byte[]{81,255,82}) && msgs.Count==4 && msgs[1][2]==31 && msgs[3][2]==24,"fragmented Telnet negotiation and escaped IAC");
            CheckClick(TelnetCodec.Data(new byte[]{0,255,1}).SequenceEqual(new byte[]{0,255,255,1}),"Telnet output quoting");
            var clean=new EscapeFilter();
            CheckClick(clean.Text("a\x1b[31")+clean.Text("m红\x1b[0m\x1b]0;title")+clean.Text("\ab")=="a红b","streaming ANSI and OSC clean transcript");
            var delta=new TranscriptDelta();delta.Remember("alpha");delta.Remember("beta");
            CheckClick(delta.Apply("\x1b[H\x1b[K","alpha\r\nbeta\r\nprompt> echo","prompt> ")=="echo","ConPTY repaint omits previously captured lines");
            CheckClick(delta.Apply("beta\r\nbeta\r\n","beta\r\nbeta\r\n","")=="beta\r\nbeta\r\n","legitimate repeated output is retained");
            var f=RemoteFile.Parse("-rw-r--r--      0        0              37 Dec 29 15:35 log 01.txt");
            var g=RemoteFile.Parse("drwxrwxrwx    1 0        0               0 Dec 29 16:05 firmware");
            CheckClick(f!=null && f.Name=="log 01.txt" && f.Size=="37" && g.Directory && g.Name=="firmware","SFTP directory formats and spaced names");
            CheckClick(RemoteFile.Parse("-rw-r--r-- 1 a b 441 Jan 1 2026 ../../a")==null,"SFTP listing cannot introduce another path");
            CheckClick(SafeLocalName("device 01.log") && !SafeLocalName("../drop") && !SafeLocalName("NUL.txt") && !SafeLocalName("COM1") && !SafeLocalName("file."),"batch download refuses unsafe local names");
            CheckClick(TerminalLook.Default(false).Valid() && TerminalLook.Default(true).Valid() && !new TerminalLook{Background="#xyz"}.Valid(),"palette defaults and malformed input");
            var hex=DecodeHex("0x01 02,0304\r\nFf 00");
            CheckClick(hex.SequenceEqual(new byte[]{1,2,3,4,255,0}),"HEX byte parser and no suffix");
            Reject(()=>DecodeHex("0X22 0x3"),"invalid HEX input refused");
            var ring=new BytePreview(8);
            ring.Append(hex,0,hex.Length);ring.Append(hex,0,4);
            long pos;
            CheckClick(ring.Copy(out pos).SequenceEqual(new byte[]{3,4,255,0,1,2,3,4}) && pos==2,"serial byte snapshot wraps with absolute offsets");
            ring.Append(Enumerable.Range(10,16).Select(x=>(byte)x).ToArray(),0,16);
            CheckClick(ring.Copy(out pos).SequenceEqual(Enumerable.Range(18,8).Select(x=>(byte)x)) && pos==18,"byte snapshot bounded for oversized reads");
            ring.Clear();CheckClick(ring.Copy(out pos).Length==0 && pos==26,"cleared byte snapshot keeps absolute offset");
            var stream=new MemoryStream(new byte[70000]);stream.Position=65534;stream.Write(hex,0,hex.Length);
            CheckClick(BytePreview.Find(stream,hex,0,stream.Length,CancellationToken.None)==65534 && BytePreview.Find(stream,hex,65535,stream.Length,CancellationToken.None)==-1,"binary search across 64 KiB boundary");
            var pat=new TextPattern("ERR",false,false,true);
            CheckClick(pat.IsMatch("[err] retry") && !pat.IsMatch("Error") && !new TextPattern("ERR",false,true).IsMatch("err"),"whole-word and case options");
            CheckClick(new TextPattern("[",true,false).Error!=null,"invalid expression feedback");
        }
        void FeatureTests(){
            ProtocolChecks();
            var xsh=Path.Combine(home,"board.xsh");
            File.WriteAllText(xsh,"[CONNECTION]\r\nProtocol=SSH\r\nHost=board\r\nPort=2202\r\n[CONNECTION:AUTHENTICATION]\r\nUserName=fixture\r\nPassword=ignored-data\r\n[OTHER]\r\nCommand=ignored-data",Encoding.Unicode);
            var fixture=SessionFile.Read(xsh,home);
            CheckClick(fixture.Target.User=="fixture" && fixture.Target.Caption()=="fixture@board:2202" && !new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(fixture).Contains("ignored-data"),"XSH connection fields only, no password or startup commands");
            File.WriteAllText(xsh,"[CONNECTION]\nProtocol=SERIAL\n[CONNECTION:SERIAL]\nPortName=COM3\nBaudRate=921600\nDTR=1",Encoding.UTF8);
            var uart=SessionFile.Read(xsh,home);
            CheckClick(uart.Target==null && uart.Port=="COM3" && uart.Baud=="921600" && !uart.Dtr && !uart.Rts,"XSH serial imports only port and baud");
            var template=new LoginTemplate{Name="board",User="developer",Identity=@"C:\keys\sample",Certificate=@"C:\keys\sample-cert.pub"};
            template.Validate();var applied=new Endpoint{Host="original-host"};template.Fill(applied);
            CheckClick(applied.User=="developer" && applied.Host=="original-host" && applied.Identity==template.Identity && applied.Certificate==template.Certificate,"authentication template preserves target");
            var first=tab;string draft=input.Text;
            var sequence=SequenceStep.Parse("EOL LF\nSEND read $"+@"{1}"+"\nWAIT 7000 SENSOR\nDELAY 30\nEXPECT 7000 POWER|BOOT\nHEX 7e 01\nSEND completed","v1","\r\n",true,0);
            CheckClick(sequence[0].Value=="read v1" && sequence[0].Suffix=="\n" && sequence[4].Data[0]==126,"script argument, EOL and HEX validation");
            Reject(()=>SequenceStep.Parse("SEND one\nINVALID two","","\n",true,0),"script parser rejects unknown operation before running");
            Reject(()=>SequenceStep.Parse("HEX 01","","\r",false,0),"HEX script cannot target SSH");
            RunSequence(first,sequence);NewSession();var alternate=tab;input.Text="do not touch";
            UntilUI(()=>batchStop==null && first.all.Any(r=>r.Message=="[TX]  completed"),"script waits for RX and regex, sends to original target");
            CheckClick(first.all.Any(r=>r.Message=="[TX]  HEX 7E 01") && input.Text=="do not touch" && !alternate.Running && alternate.all.Count==0,"script target isolation while switched away");
            CloseTab(alternate);SelectTab(first);
            RunSequence(first,SequenceStep.Parse("WAIT 120 never-match-token\nSEND should-not-send","","\n",true,0));
            UntilUI(()=>batchStop==null && progressNote.Contains("超时"),"wait timeout stops sequence");
            RunSequence(first,SequenceStep.Parse("DELAY 5000\nSEND should-not-send","","\n",true,0));
            ComposeDialog();UntilUI(()=>batchStop==null && progressNote.Contains("停止"),"stop button cancels sequence");
            CheckClick(!first.all.Any(r=>r.Message.Contains("should-not-send")),"no delayed sends after stop or timeout");
            var original=File.GetLastWriteTimeUtc(profilePath);
            var ssh=NewEndpoint(Endpoint.ParseAddress("user@board:2200","SSH"),"fixture SSH",true,false);
            CheckClick(ssh.Remote && !ssh.Running && File.Exists(terminalPath) && File.GetLastWriteTimeUtc(profilePath)==original,"saving SSH leaves legacy serial profiles unchanged");
            input.Text="unsent-draft";
            var serial=saved.First(p=>p.Target==null);OpenProfile(serial);
            var port=tab;
            var bar=(Border)tabBar.Children[0];
            for(int attempt=0;attempt<2;attempt++){
                var args=(ContextMenuEventArgs)Activator.CreateInstance(typeof(ContextMenuEventArgs),System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance,
                    null,new object[]{bar,true,10.0,10.0},null);
                bar.RaiseEvent(args);
                CheckClick(bar.ContextMenu.Items.OfType<MenuItem>().Count(x=>x.Header.ToString()=="关闭标签")==1,"session menu opens without duplicate entries "+attempt);
            }
            string originalSpeed=port.profile.Baud;int originalKeep=ssh.profile.Target.KeepAlive;
            CheckClick(ApplyProfileChanges(new[]{port.savedAs,ssh.savedAs},new ProfileChanges{Keep=19,Ask=1,Baud="921600",Badge=3})
                && port.profile.Baud=="921600" && port.profile.AskPort && port.savedAs.Badge==3 && ssh.profile.Target.KeepAlive==19
                && ssh.savedAs.Target.KeepAlive==19 && !ssh.profile.AskPort && ssh.profile.Target.Host=="board" && ssh.input=="unsent-draft","bulk update by protocol leaves drafts and host untouched");
            CheckClick(ApplyProfileChanges(new[]{port.savedAs,ssh.savedAs},new ProfileChanges{Keep=originalKeep,Ask=2,Baud=originalSpeed,Badge=0})
                && !port.profile.AskPort && port.profile.Baud==originalSpeed,"restore saved profile and COM prompt");

            Get<CheckBox>("Dtr").IsChecked=true;Get<CheckBox>("Rts").IsChecked=true;
            CheckClick(SaveProfile(port,false) && port.savedAs.Dtr && port.savedAs.Rts,"DTR and RTS profile options");
            preferred=ssh;ChooseLayout(1);
            var set=SnapshotSet("混合工作区");
            WriteSets(new List<WorkspaceSet>{set});
            CheckClick(!File.ReadAllText(WorkspacePath).Contains("unsent-draft") && set.Profiles.Count==2,"workspace excludes simulation, secrets and draft text");
            var opened=ReadSets().Single();
            CloseTab(port);SelectTab(first);ChooseLayout(0);
            RestoreSet(opened);WaitForUI(150);
            CheckClick(tab.profile.Port=="COM999" && !tab.Running && layout==1 && tiles.Count==1 && tiles[0].Session==ssh && first.Running,"workspace restores split and keeps separate live session");
            RestoreSet(opened);SelectTab(ssh);
            CheckClick(tabs.Count==3 && tab==ssh && input.Text=="unsent-draft","repeat restore reuses exact matches and preserves drafts");
            ChooseLayout(0);SelectTab(first);
            foreach(var other in tabs.Where(t=>t!=first).ToArray())CloseTab(other);
            string file=Path.Combine(home,"finding.log");
            File.WriteAllLines(file,Enumerable.Range(1,42001).Select(i=>i==41567?"[ERR] sample_41567":"row "+i),Encoding.UTF8);
            OpenPath(file);UntilUI(()=>!busy && tab.offline!=null,"open log in new tab while simulation keeps running");
            var matches=SearchPages(tab.offline,new TextPattern(@"sample_\d+",true,true),CancellationToken.None);
            CheckClick(matches.Count==1 && matches[0].Page==2 && matches[0].Line.Number==41567,"scan all three pages for exact record");
            Visit(matches[0]);
            UntilUI(()=>!busy && tab.page==2 && Log.SelectedItem!=null && ((LogRow)Log.SelectedItem).Number==41567,"jump to result on page three");
            CloseTab(tab);WaitForUI(90);
            CheckClick(tab==first && first.Running && input.Text==draft,"offline search leaves receiver and draft intact");
        }
    }
}
