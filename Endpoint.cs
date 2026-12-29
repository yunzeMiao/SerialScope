using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Collections.Generic;
using System.Runtime.Serialization;

namespace SerialScope
{
    // Persistent connection descriptions never include passwords or a shell command.
    public sealed class Endpoint {
        public string Kind="SSH",Host="",User="",Identity="",Jump="",Forward="",Group="";
        public int Port,KeepAlive=30,Family;
        public string KnownHosts="",Certificate="";
        public bool Compression,Verbose,X11;
        public string Caption(){
            if(IsLocal)return Kind;
            return (User.Length>0?User+"@":"")+Address(Host)+(Port!=0 && Port!=DefaultPort(Kind)?":"+Port:"");
        }
        [IgnoreDataMember] public bool IsLocal {get{return Kind=="CMD"||Kind=="PowerShell"||Kind=="WSL";}}
        [IgnoreDataMember] public bool IsSecureShell {get{return Kind=="SSH"||Kind=="SFTP"||Kind=="SCP"||Kind=="隧道";}}
        [IgnoreDataMember] public bool Plain {get{return Kind=="Telnet"||Kind=="Rlogin"||Kind=="FTP";}}
        public Endpoint Copy(){return (Endpoint)MemberwiseClone();}
        public static int DefaultPort(string kind){
            switch(kind){case "Telnet":return 23;case "Rlogin":return 513;case "FTP":return 21;case "RDP":return 3389;default:return 22;}
        }
        public static string Address(string host){return host.Contains(":")?"["+host+"]":host;}
        public static bool SafeHost(string s){
            IPAddress ip;
            return !string.IsNullOrWhiteSpace(s) && s.Length<=253 &&
                (Regex.IsMatch(s,@"\A[a-zA-Z0-9_][a-zA-Z0-9_.-]*\z") ||
                (Regex.IsMatch(s,@"\A[0-9A-Fa-f:.]+(?:%[0-9]+)?\z") && IPAddress.TryParse(s,out ip)));
        }
        public static bool SafeUser(string s){
            return s!=null && (s=="" || Regex.IsMatch(s,@"\A[a-zA-Z0-9_.][a-zA-Z0-9_.\\@-]{0,100}\z"));
        }
        public static Endpoint ParseAddress(string source,string kind){
            string s=source.Trim();
            int url=s.IndexOf("://",StringComparison.Ordinal);
            if(url>=0){
                string scheme=s.Substring(0,url).ToLowerInvariant();
                switch(scheme){
                    case "ssh":kind="SSH";break;
                    case "sftp":kind="SFTP";break;
                    case "telnet":kind="Telnet";break;
                    case "ftp":kind="FTP";break;
                    case "rlogin":kind="Rlogin";break;
                    case "rdp":kind="RDP";break;
                    default:throw new FormatException("不支持该协议。");
                }
                s=s.Substring(url+3).TrimEnd('/');
            }
            var p=new Endpoint{Kind=kind};
            int at=s.LastIndexOf('@');
            if(at>=0){p.User=s.Substring(0,at);s=s.Substring(at+1);}
            if(!SafeUser(p.User))throw new FormatException("请填写有效用户名。不要在地址中包含密码。");
            string port=null;
            if(s.StartsWith("[")){
                int end=s.IndexOf(']');
                if(end<2 || (s.Length>end+1 && s[end+1]!=':'))throw new FormatException("IPv6 地址格式有误。");
                p.Host=s.Substring(1,end-1);
                if(s.Length>end+1)port=s.Substring(end+2);
            }else{
                int split=s.IndexOf(':');
                if(split>=0 && s.LastIndexOf(':')==split){p.Host=s.Substring(0,split);port=s.Substring(split+1);}
                else p.Host=s;
            }
            if(!SafeHost(p.Host))throw new FormatException("请输入主机名、IP 或已配置的 OpenSSH 别名。");
            if(port!=null && (!Regex.IsMatch(port,@"\A[0-9]{1,5}\z") || !int.TryParse(port,out p.Port) || p.Port<1 || p.Port>65535))
                throw new FormatException("端口范围为 1 至 65535。");
            return p;
        }
        internal List<string> Rules(){
            var result=new List<string>();
            foreach(string line in Forward.Split(new[]{'\n','\r',';'},StringSplitOptions.RemoveEmptyEntries)){
                if(line.Trim()=="")continue;
                var parts=Regex.Split(line.Trim(),@"\s+");
                string kind=parts[0].ToUpperInvariant();
                int a,b;
                bool dynamic=kind=="D";
                if(!(dynamic || kind=="L" || kind=="R") || parts.Length!=(dynamic?2:4) ||
                    !int.TryParse(parts[1],out a) || a<1 || a>65535 ||
                    (!dynamic && (!SafeHost(parts[2]) || !int.TryParse(parts[3],out b) || b<1 || b>65535)))
                    throw new FormatException("请按「L 或 R  监听端口  目标主机  目标端口」或「D  本地端口」填写。");
                result.Add("-"+kind);
                result.Add("127.0.0.1:"+a+(dynamic?"":":"+Address(parts[2])+":"+int.Parse(parts[3])));
            }
            return result;
        }
        public void Validate(bool checkFiles){
            if(!new[]{"SSH","SFTP","SCP","隧道","CMD","PowerShell","WSL","Telnet","Rlogin","FTP","RDP"}.Contains(Kind))throw new FormatException("不支持的连接类型。");
            if(new[]{Host,User,Identity,Jump,Forward,Group}.Any(x=>x==null) || Group.Length>60 || Group.Any(char.IsControl))
                throw new FormatException("无效会话参数。");
            if(!IsLocal && (!SafeHost(Host) || !SafeUser(User)))throw new FormatException("主机名或用户名有误。");
            if(Port<0 || Port>65535 || KeepAlive<0 || KeepAlive>86400 || Family<0 || Family>2)throw new FormatException("端口或保活参数不正确。");
            if(Kind=="Rlogin" && User.Length==0)throw new FormatException("请指定 Rlogin 用户名。");
            if(IsSecureShell){
                if(Identity!=""){
                    if(Identity.Length>480 || Identity.Any(char.IsControl) || Identity.IndexOfAny(Path.GetInvalidPathChars())>=0 ||
                       !Regex.IsMatch(Identity,@"\A[A-Za-z]:[\\/]"))
                        throw new FormatException("请指定本机上的私钥文件。");
                    if(checkFiles && !File.Exists(Identity))throw new FileNotFoundException("找不到指定的私钥文件。");
                }
                if(!string.IsNullOrEmpty(Certificate)){
                    if(Certificate.Length>480 || Certificate.Any(char.IsControl) || Certificate.IndexOfAny(Path.GetInvalidPathChars())>=0 ||
                       !Regex.IsMatch(Certificate,@"\A[A-Za-z]:[\\/]") || Certificate.IndexOfAny(new[]{'%',(char)34})>=0 || Path.GetFileName(Certificate).Length==0)
                        throw new FormatException("请指定本机 OpenSSH 用户证书文件。");
                    if(checkFiles && !File.Exists(Certificate))throw new FileNotFoundException("用户证书文件不存在。");
                }
                if(!string.IsNullOrEmpty(KnownHosts)){
                    if(KnownHosts.Length>480 || KnownHosts.Any(char.IsControl) || KnownHosts.IndexOfAny(Path.GetInvalidPathChars())>=0 ||
                       !Regex.IsMatch(KnownHosts,@"\A[A-Za-z]:[\\/]") || KnownHosts.IndexOfAny(new[]{'%',(char)34})>=0 ||
                       Path.GetFileName(KnownHosts).Length==0)
                        throw new FormatException("请指定本机的 known_hosts 文件。");
                    if(checkFiles && !File.Exists(KnownHosts))throw new FileNotFoundException("指定的 known_hosts 文件不存在。");
                }
                if(Jump.Length>1024 || Forward.Length>4096)throw new FormatException("跳板或转发配置过长。");
                if(Jump!="")foreach(string jump in Jump.Split(',')){
                    if(jump.Trim()!=jump || jump.Contains("/") || jump.StartsWith("-") || jump.Contains("\\") || jump.Any(char.IsControl) ||
                       jump.Contains("%") || jump.Count(c=>c=='@')>1 || jump.StartsWith("@") || jump=="none")
                        throw new FormatException("跳板机请填写 [用户@]主机[:端口]，多台用英文逗号连接。");
                    ParseAddress(jump,"SSH");
                }
                var rules=Rules();
                if(Kind=="隧道" && rules.Count==0)throw new FormatException("请填写至少一条端口转发规则。");
            }
        }
    }

    internal sealed class TransferSpec {
        public string Local,Remote;
        public bool Upload;
        internal static string QuotedPath(string path){
            if(string.IsNullOrWhiteSpace(path) || path.Any(char.IsControl) || path.IndexOfAny(new[]{'"','*','?','[',']'})>=0)
                throw new ArgumentException("请选择单个路径，不允许通配符、引号或控制字符。");
            return "\""+path.Replace('\\','/')+"\"";
        }
    }
    internal sealed class CommandPlan {
        public string File;
        public readonly List<string> Args=new List<string>();
        public static string Quote(string s){
            if(s.Length!=0 && !s.Any(x=>x=='"'||char.IsWhiteSpace(x)))return s;
            var result=new StringBuilder("\"");int n=0;
            foreach(char c in s){
                if(c=='\\'){n++;continue;}
                if(c=='"')result.Append('\\',2*n+1);else result.Append('\\',n);
                n=0;result.Append(c);
            }
            return result.Append('\\',2*n).Append('"').ToString();
        }
        public string CommandLine(){return Quote(File)+(Args.Count==0?"":" "+string.Join(" ",Args.Select(Quote)));}
        public static CommandPlan Make(Endpoint e,TransferSpec transfer=null){
            e.Validate(true);
            var plan=new CommandPlan();
            var a=plan.Args;
            string exe;
            switch(e.Kind){
                case "CMD":exe="cmd.exe";a.Add("/d");break;
                case "PowerShell":exe=@"WindowsPowerShell\v1.0\powershell.exe";a.AddRange(new[]{"-NoLogo","-NoProfile"});break;
                case "WSL":exe="wsl.exe";break;
                case "RDP":exe="mstsc.exe";a.Add("/v:"+Endpoint.Address(e.Host)+(e.Port>0?":"+e.Port:""));break;
                case "FTP":
                    exe="ftp.exe";a.Add("-n");break;
                default:
                    if(!e.IsSecureShell)throw new InvalidOperationException("该协议不使用本地进程。");
                    bool shell=e.Kind=="SSH" || e.Kind=="隧道";
                    exe=@"OpenSSH\"+(shell?"ssh.exe":e.Kind=="SFTP"?"sftp.exe":"scp.exe");
                    if(e.Family>0)a.Add(e.Family==1?"-4":"-6");
                    if(e.Port>0)a.AddRange(new[]{shell?"-p":"-P",e.Port.ToString()});
                    if(e.Compression)a.Add("-C");
                    if(e.Verbose)a.Add("-v");
                    a.AddRange(new[]{"-o","StrictHostKeyChecking=ask","-o","ConnectTimeout=15","-o","ServerAliveInterval="+e.KeepAlive,"-o","ServerAliveCountMax=3"});
                    if(!string.IsNullOrEmpty(e.KnownHosts)){
                        string path=e.KnownHosts.Replace('\\','/');
                        a.AddRange(new[]{"-o","UserKnownHostsFile=\""+path+"\""});
                    }
                    if(!string.IsNullOrEmpty(e.Certificate))a.AddRange(new[]{"-o","CertificateFile=\""+e.Certificate.Replace('\\','/')+"\""});
                    if(e.Identity.Length!=0)a.AddRange(new[]{"-i",e.Identity,"-o","IdentitiesOnly=yes"});
                    if(e.Jump.Length!=0)a.AddRange(new[]{"-J",e.Jump});
                    if(e.User.Length!=0)a.AddRange(new[]{"-o","User="+e.User});
                    if(shell){
                        if(e.X11 && e.Kind=="SSH")a.AddRange(new[]{"-X","-o","ForwardX11Trusted=no"});
                        a.Add(e.Kind=="SSH"?"-tt":"-N");
                        var rules=e.Rules();
                        if(rules.Count!=0){a.AddRange(new[]{"-o","ExitOnForwardFailure=yes"});a.AddRange(rules);}
                        a.Add(e.Host);
                    }else if(e.Kind=="SFTP")a.Add(Endpoint.Address(e.Host));
                    else{
                        if(transfer==null || string.IsNullOrWhiteSpace(transfer.Local) || !Path.IsPathRooted(transfer.Local) ||
                            string.IsNullOrWhiteSpace(transfer.Remote) || transfer.Remote[0]=='-' ||
                            transfer.Remote.Any(char.IsControl) || transfer.Remote.IndexOfAny(new[]{'*','?','[',']','"','\u0027',';','&','|','\u0060','$','<','>','\\'})>=0)
                            throw new FormatException("请填写单个文件的本地路径和远端路径。");
                        var target=Endpoint.Address(e.Host)+":"+transfer.Remote;
                        a.Add(transfer.Upload?transfer.Local:target);a.Add(transfer.Upload?target:transfer.Local);
                    }
                    break;
            }
            plan.File=Path.Combine(Environment.SystemDirectory,exe);
            if(!System.IO.File.Exists(plan.File))throw new FileNotFoundException("系统组件不可用，请检查 Windows 可选功能或 OpenSSH 客户端。\n"+plan.File);
            return plan;
        }
    }
}
