using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace SerialScope {
    // Whitelist only basic connection fields. Passwords, scripts, commands, local paths and
    // forwarded ports are never copied from foreign session files.
    internal static class SessionFile {
        static string First(Dictionary<string,string> values,params string[] keys){
            foreach(var key in keys){string value;if(values.TryGetValue(key,out value) && value.Length>0)return value;}
            return "";
        }
        public static SessionProfile Read(string path,string folder){
            var values=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            using(var f=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read)){
                if(f.Length>1048576)throw new FormatException("文件超过 1 MiB");
                var pre=new byte[4];int n=f.Read(pre,0,4);f.Position=0;
                Encoding enc=n==4 && pre[1]==0 && pre[3]==0?Encoding.Unicode:Encoding.UTF8;
                using(var r=new StreamReader(f,enc,true)){
                    string line,section="";
                    while((line=r.ReadLine())!=null){
                        line=line.Trim();if(line.Length==0 || line[0]==';' || line[0]=='#')continue;
                        if(line.StartsWith("[") && line.EndsWith("]")){
                            section=line.Trim('[',']',' ').ToUpperInvariant();continue;
                        }
                        int i=line.IndexOf('=');
                        if(i<1)continue;
                        string key=line.Substring(0,i).Trim().Replace(" ","").Replace("_","").ToUpperInvariant();
                        bool serial=section=="CONNECTION:SERIAL" || section=="SERIAL";
                        if(section=="CONNECTION" && (key=="PROTOCOL" || key=="HOST" || key=="PORT" || key=="USERNAME") ||
                           (section=="CONNECTION:AUTHENTICATION" || section=="AUTHENTICATION") && key=="USERNAME" ||
                           serial && (key=="PORT" || key=="PORTNAME" || key=="SERIALPORT" || key=="BAUDRATE" || key=="BAUD" || key=="SPEED"))
                            values[(serial?"SERIAL.":"")+key]=line.Substring(i+1).Trim().Trim('"');
                    }
                }
            }
            string name=Path.GetFileNameWithoutExtension(path);
            if(name.Length>64)name=name.Substring(0,64);
            var profile=new SessionProfile{Name=name,Folder=folder,Category="Xshell"};
            string kind=First(values,"PROTOCOL").ToUpperInvariant();
            if(kind=="SERIAL"){
                profile.Port=First(values,"SERIAL.PORTNAME","SERIAL.SERIALPORT","SERIAL.PORT","HOST","PORT").ToUpperInvariant();
                if(Regex.IsMatch(profile.Port,@"^[0-9]{1,6}$"))profile.Port="COM"+profile.Port;
                profile.Baud=First(values,"SERIAL.BAUDRATE","SERIAL.BAUD","SERIAL.SPEED");
                if(!profile.Valid())throw new FormatException("未识别 COM 端口或波特率");
            }else{
                if(kind=="TELNET")kind="Telnet";else if(kind=="RLOGIN")kind="Rlogin";else if(kind=="SSH2")kind="SSH";
                if(!new[]{"SSH","SFTP","RDP","Telnet","Rlogin","FTP"}.Contains(kind))throw new FormatException("无法识别协议");
                var endpoint=new Endpoint{Kind=kind,Host=First(values,"HOST"),Group="Xshell"};
                if(endpoint.Host.StartsWith("[") && endpoint.Host.EndsWith("]"))endpoint.Host=endpoint.Host.Substring(1,endpoint.Host.Length-2);
                if(endpoint.IsSecureShell || kind=="Rlogin")endpoint.User=First(values,"USERNAME");
                string port=First(values,"PORT");
                if(port!="" && (!int.TryParse(port,out endpoint.Port) || endpoint.Port<1 || endpoint.Port>65535))throw new FormatException("端口无效");
                endpoint.Validate(false);
                profile.Target=endpoint;profile.Save=false;profile.SaveTx=false;
            }
            if(!profile.Valid())throw new FormatException("会话参数无效");
            return profile;
        }
    }

    internal sealed partial class ConsoleWindow {
        void ImportXsh(Window parent,string[] paths=null){
            if(paths==null){
                var file=new Microsoft.Win32.OpenFileDialog{Title="选择一个或多个 Xshell 会话文件",Multiselect=true,Filter="Xshell 会话|*.xsh"};
                if(file.ShowDialog(parent)!=true)return;
                paths=file.FileNames;
            }
            var d=new ToolDialog(this,"导入 Xshell 会话","导入选中的常见连接参数。忽略密码、脚本、私钥路径和转发设置。串口仅迁移端口和波特率，其余按 8N1、无流控准备，请连接前核对。",720,806,parent);
            var group=Field(d.Body,"会话分组","Xshell",60);
            var list=ResultList(d,256);list.FontFamily=window.FontFamily;list.SelectionMode=SelectionMode.Extended;
            var profiles=new List<SessionProfile>();
            int ignored=0;
            foreach(string source in paths.Take(500)){
                try{
                    var p=SessionFile.Read(source,folder);
                    if(saved.Concat(profiles).Any(x=>x.Label()==p.Label() &&
                        (p.Target==null?x.Target==null && x.Port==p.Port && x.Baud==p.Baud:
                            x.Target!=null && x.Target.Kind==p.Target.Kind && x.Target.Caption()==p.Target.Caption()))){
                        ignored++;continue;
                    }
                    profiles.Add(p);
                    var row=new ListBoxItem{Tag=p,Foreground=Tone("Text"),
                        Content=p.Label()+"     ·     "+(p.Target==null?p.Port+"   "+p.Baud+"   8N1":p.Target.Kind+"    "+p.Target.Caption())};
                    list.Items.Add(row);
                }catch(Exception ex){
                    var msg=ex is FormatException?ex.Message:"无法读取文件";
                    list.Items.Add(new ListBoxItem{Content=Path.GetFileName(source)+"    ·    "+msg,IsEnabled=false,Foreground=Tone("Hint")});
                }
            }
            foreach(ListBoxItem row in list.Items)if(row.IsEnabled)row.IsSelected=true;
            Info(d.Body,"可导入 "+profiles.Count+" 个，跳过重复项 "+ignored+" 个。按 Ctrl 或 Shift 多选，确认后只保存配置。"+(paths.Length>500?"本次只读取前 500 个文件。":""));
            d.Buttons("导入所选",delegate{
                var chosen=list.SelectedItems.Cast<ListBoxItem>().Select(x=>x.Tag as SessionProfile).Where(x=>x!=null).ToArray();
                if(chosen.Length==0){d.Problem("请选择要导入的会话。");return;}
                foreach(var p in chosen){
                    p.Category=group.Text.Trim();if(p.Target!=null)p.Target.Group=p.Category;
                }
                if(chosen.Any(x=>!x.Valid())){d.Problem("分组或连接参数无效。");return;}
                saved.AddRange(chosen);
                if(!WriteProfiles(chosen)){saved.RemoveAll(x=>chosen.Contains(x));return;}
                RenderSessions();d.Finish();
            });
            d.Primary.IsEnabled=profiles.Count>0;d.Display(list);
        }
        public void StartupArguments(string[] args){
            if(args==null || args.Length==0)return;
            window.Loaded+=delegate{window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(delegate{
                if(exiting)return;
                try{
                    if(args.Length==2 && args[0]=="--workspace"){
                        var value=ReadSets().FirstOrDefault(x=>x.Name.Equals(args[1],StringComparison.OrdinalIgnoreCase));
                        if(value==null)throw new FormatException("找不到指定的工作区。");
                        RestoreSet(value);return;
                    }
                    if(args.Length==2 && args[0]=="--session"){
                        var profiles=saved.Where(x=>x.Label().Equals(args[1],StringComparison.OrdinalIgnoreCase)).ToArray();
                        if(profiles.Length!=1)throw new FormatException("找不到唯一的同名会话，请在会话管理中选择。");
                        OpenProfile(profiles[0]);return;
                    }
                    if(args.Length==1 && args[0].Contains("://")){
                        ConnectionDialog(Endpoint.ParseAddress(args[0],"SSH"));return;
                    }
                    if(args.Length==1 && File.Exists(args[0])){OpenPath(Path.GetFullPath(args[0]));return;}
                    throw new FormatException("可传入本地日志、.xsh、.qblx、SSH 地址，或使用 --session 和 --workspace 打开指定配置。");
                }catch(Exception ex){Alert(ex.Message);}
            }));};
        }
    }
}
