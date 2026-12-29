using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Controls;
using System.Windows.Input;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace SerialScope {
    internal sealed partial class ConsoleWindow {
        void NewMenu(Button anchor){
            var m=Popup(anchor);
            m.Items.Add(ActionItem("串口会话",NewSession,"\uE950","Ctrl+Alt+T"));
            m.Items.Add(ActionItem("SSH 连接",()=>ConnectionDialog(new Endpoint()),"\uE756","Ctrl+Shift+S"));
            m.Items.Add(ActionItem("SFTP 文件传输",()=>ConnectionDialog(new Endpoint{Kind="SFTP"}),"\uE8B7"));
            m.Items.Add(ActionItem("SCP 复制文件",()=>ConnectionDialog(new Endpoint{Kind="SCP"}),"\uE8A5"));
            AddLine(m);
            foreach(string label in new[]{"PowerShell","CMD","WSL"}){
                string kind=label;
                m.Items.Add(ActionItem(kind+"   本地终端",()=>NewEndpoint(new Endpoint{Kind=kind},"",false,true),"\uE756"));
            }
            AddLine(m);
            m.Items.Add(ActionItem("远程桌面   RDP",()=>ConnectionDialog(new Endpoint{Kind="RDP"}),"\uE7F4"));
            m.Items.Add(ActionItem("SSH 端口转发",()=>ConnectionDialog(new Endpoint{Kind="隧道"}),"\uE8CE"));
            var plain=ActionItem("其他协议",null,"\uE774");
            foreach(string kind in new[]{"Telnet","FTP","Rlogin"}){
                var k=kind;plain.Items.Add(ActionItem(k+"  ·  明文",()=>ConnectionDialog(new Endpoint{Kind=k})));
            }
            m.Items.Add(plain);
            MenuOpen(m);
        }
        void EditEndpoint(SerialTab s){
            if(!s.Remote)return;
            if(s.profile.Target.IsLocal){TerminalSettings();return;}
            if(s.profile.Target.Kind=="SCP"){ConnectionDialog(s.profile.Target.Copy());return;}
            ConnectionDialog(s.profile.Target.Copy(),s.Running?null:s,s.profile.Name,s.Running);
        }
        void ConnectionDialog(Endpoint initial,SerialTab editing=null,string previousName="",bool duplicate=false){
            if(!CanChangeTab())return;
            bool secure=initial.IsSecureShell;
            bool rdp=initial.Kind=="RDP";
            bool scp=initial.Kind=="SCP";
            bool tunnel=initial.Kind=="隧道";
            string heading=(editing!=null?"编辑 ":duplicate?"复制为新连接  ·  ":"新建 ")+initial.Kind;
            var d=new ToolDialog(this,heading,duplicate?"当前连接保持运行。修改参数后会另开一个标签。":
                secure?"在终端内核对主机指纹并登录。会话只保存连接参数，不保存密码或私钥内容。":
                rdp?"使用 Windows 远程桌面客户端打开独立窗口，在系统窗口中输入凭据。":
                "传统明文协议。请仅连接受信任网络中的设备。",560);
            var p=d.Body;
            var addressRow=Columns(p,3.25);
            var address=Field(addressRow[0],secure?"主机 / OpenSSH 别名 / 用户@主机":"主机名或 IP 地址",initial.Host,350);
            var port=Field(addressRow[1],"端口",initial.Port==0?"":initial.Port.ToString(),5);
            var hint=Info(p,secure?"端口留空时沿用本机 OpenSSH 配置，通常为 22。也可直接粘贴 ssh://用户@主机:端口。":"默认端口 "+Endpoint.DefaultPort(initial.Kind));
            if(secure){
                var suggestions=KnownAliases();
                if(suggestions.Count>0){
                    var aliases=ToolButton("从 OpenSSH 配置选择主机…",null);
                    aliases.Margin=new Thickness(0,4,0,0);aliases.HorizontalAlignment=HorizontalAlignment.Left;
                    aliases.Click+=delegate{
                        var m=Popup(aliases);m.MaxHeight=310;
                        foreach(var host in suggestions){
                            string name=host;var item=new MenuItem{Header=new TextBlock{Text=name}};
                            item.Click+=delegate{address.Text=name;};m.Items.Add(item);
                        }
                        MenuOpen(m);
                    };
                    p.Children.Add(aliases);
                }
            }
            TextBox user=null,identity=null,certificate=null,jump=null,alive=null,forward=null,known=null;
            ComboBox family=null;
            CheckBox compress=null,verbose=null,x11=null;
            if(secure || initial.Kind=="Rlogin")user=Field(p,secure?"用户名（可留空）":"用户名",initial.User,101);
            if(secure){
                identity=FileBox(p,"私钥文件（可选）",initial.Identity,b=>OpenPicker(d.Dialog,b,"选择本机 OpenSSH 私钥"));
                var more=new StackPanel();
                var buttons=Row(p);
                var advanced=ToolButton("高级选项    ▾",null);buttons.Children.Add(advanced);
                var login=ToolButton("登录模板    ▾",null);buttons.Children.Add(login);
                login.Click+=delegate{LoginPicker(d,login,user,identity,certificate,more);};
                p.Children.Add(more);
                more.Visibility=Show(tunnel || !string.IsNullOrEmpty(initial.Certificate) || initial.Jump!="" || initial.Forward!="" || initial.Verbose || initial.X11 || initial.Compression || initial.Family!=0 || initial.KeepAlive!=30 || !string.IsNullOrEmpty(initial.KnownHosts));
                advanced.Click+=delegate{more.Visibility=Show(more.Visibility!=Visibility.Visible);};
                certificate=FileBox(more,"OpenSSH 用户证书（可选，通常以 -cert.pub 结尾）",initial.Certificate,b=>OpenPicker(d.Dialog,b,"选择用户证书"));
                jump=Field(more,"跳板机（[用户@]主机[:端口]，多台用英文逗号分隔）",initial.Jump,1024);
                known=FileBox(more,"主机指纹库 known_hosts（留空用系统配置）",initial.KnownHosts,b=>OpenPicker(d.Dialog,b,"选择可信主机指纹文件"));
                var cols=Columns(more);
                alive=Field(cols[0],"保活间隔（秒，0 关闭）",initial.KeepAlive.ToString(),5);
                family=Pick(cols[1],"IP 协议",initial.Family,"自动","仅 IPv4","仅 IPv6");
                var flags=Row(more);
                compress=Flag(flags,"压缩传输",initial.Compression);verbose=Flag(flags,"显示连接诊断",initial.Verbose);
                if(initial.Kind=="SSH"){
                    x11=Flag(more,"请求 X11 转发（需要本机 X Server 和 DISPLAY）",initial.X11);
                }
                if(tunnel || initial.Kind=="SSH"){
                    forward=Area(more,"端口转发（每行一条，仅监听回环地址）",initial.Forward,4096,68);
                    Info(more,"L 本地端口 目标主机 目标端口　·　R 远端口 目标主机 目标端口\nD 本地端口（动态转发）。只为已授权的服务开启转发。");
                }
            }
            var personal=Columns(p,1.4);
            var title=Field(personal[0],"会话名称（可选）",previousName,64);
            var category=Field(personal[1],"分组（可选）",initial.Group,60);
            var keep=Flag(p,"保存到左侧会话管理",editing!=null?editing.savedAs!=null:!scp);
            if(scp){keep.Visibility=Visibility.Collapsed;category.IsEnabled=false;}
            Endpoint result=null;
            bool connect=false;
            Action<bool> submit=delegate(bool start){
                try{
                    var value=Endpoint.ParseAddress(address.Text,initial.Kind);
                    if(value.Kind!=initial.Kind)throw new FormatException("协议与窗口不符，请从「新建会话」选择对应协议。");
                    if(value.Port==0 && !string.IsNullOrWhiteSpace(port.Text))value.Port=Number(port.Text,"端口",1,65535);
                    if(user!=null && value.User.Length==0)value.User=user.Text.Trim();
                    if(user==null)value.User="";
                    if(secure){
                        value.Certificate=certificate.Text.Trim();value.KnownHosts=known.Text.Trim();value.Identity=identity.Text.Trim();value.Jump=jump.Text.Trim();value.KeepAlive=Number(alive.Text,"保活秒数",0,86400);
                        value.Family=family.SelectedIndex;value.Compression=compress.IsChecked==true;value.Verbose=verbose.IsChecked==true;
                        value.X11=x11!=null && x11.IsChecked==true;
                        if(forward!=null)value.Forward=forward.Text.Trim();
                    }
                    value.Group=category.Text.Trim();
                    value.Validate(start);result=value;connect=start;d.Finish();
                }catch(Exception ex){d.Problem(ex.Message);}
            };
            d.Act("取消",()=>d.Dialog.Close());
            if(!scp)d.Act("只保存",()=>submit(false));
            d.Act(scp?"选择文件":rdp?"打开远程桌面":"连接",()=>submit(true),true).IsDefault=true;
            if(!d.Display(address))return;
            if( editing!=null && !editing.Running && tabs.Contains(editing)){
                editing.profile.Target=result;editing.profile.Name=title.Text.Trim();editing.profile.Category=result.Group;
                if(!connect || keep.IsChecked==true)SaveProfile(editing,false);
                if(editing==tab){UpdateEnabled();RenderSessions();}
                if(connect)LaunchTerminal(editing);
            }else if(scp){
                CopyFileDialog(null,result);
            }else NewEndpoint(result,title.Text.Trim(),!connect || keep.IsChecked==true,connect);
        }
        List<string> KnownAliases(){
            var items=new List<string>();
            try{
                string config=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".ssh","config");
                if(!File.Exists(config) || new FileInfo(config).Length>2097152)return items;
                foreach(var line in File.ReadLines(config)){
                    var match=Regex.Match(line,@"^\s*Host\s+([^#]+)",RegexOptions.IgnoreCase);
                    if(!match.Success)continue;
                    foreach(string host in Regex.Split(match.Groups[1].Value,@"\s+"))
                        if(Endpoint.SafeHost(host) && !items.Contains(host) && items.Count<300)items.Add(host);
                }
            }catch(IOException){}catch(UnauthorizedAccessException){}
            return items;
        }
        void CopyFileDialog(SerialTab session,Endpoint initial=null){
            var e=(initial??session.profile.Target).Copy();e.Kind="SCP";e.Forward="";
            var t=TransferDialog(e,"SCP",true);
            if(t==null)return;
            NewEndpoint(e,"SCP  ·  "+Path.GetFileName(t.Local),false,true,t);
        }
        TransferSpec TransferDialog(Endpoint e,string kind,bool upload){
            var d=new ToolDialog(this,kind+" 文件传输",e.Caption()+"    ·    请选择单个文件，远端同名文件可能被覆盖。");
            var direction=Pick(d.Body,"传输方向",upload?0:1,"上传到远端","从远端下载");
            var file=FileBox(d.Body,"本地文件","",b=>{
                if(direction.SelectedIndex==0)OpenPicker(d.Dialog,b,"选择上传的文件");
                else SavePicker(d.Dialog,b,"保存下载文件");
            });
            var remote=Field(d.Body,"远端路径（含文件名）","",480);
            Info(d.Body,kind=="SFTP"?"请确认终端当前位于 sftp> 提示符。传输进度会在终端中显示。":"使用系统 scp 在独立标签内传输。首次连接时请在新终端中完成验证。");
            TransferSpec result=null;
            d.Buttons("开始传输",delegate{
                try{
                    var item=new TransferSpec{Upload=direction.SelectedIndex==0,Local=file.Text.Trim(),Remote=remote.Text.Trim()};
                    if(item.Local=="" || !Path.IsPathRooted(item.Local) || Directory.Exists(item.Local) || !Directory.Exists(Path.GetDirectoryName(item.Local)))
                        throw new FormatException("请输入有效的本地文件路径。");
                    if(item.Upload && !File.Exists(item.Local))throw new IOException("未找到上传文件。");
                    if(item.Remote.Length==0 || item.Remote[0]=='-')throw new FormatException("请填写远端文件路径。");
                    TransferSpec.QuotedPath(item.Local);TransferSpec.QuotedPath(item.Remote);
                    if(kind=="SCP")CommandPlan.Make(e,item);
                    if((item.Upload || File.Exists(item.Local)) && MessageBox.Show(d.Dialog,
                      "目标文件可能被覆盖，确认继续吗？\n"+(item.Upload?item.Remote:item.Local),"文件传输",
                      MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
                    result=item;d.Finish();
                }catch(Exception ex){d.Problem(ex.Message);}
            });
            return d.Display(file)?result:null;
        }
        void FileMenu(){
            var s=tab;var target=s.profile.Target;
            if(target==null){SerialFile();return;}
            var m=Popup(Get<Button>("FileActions"));
            if(target.Kind=="SSH"){
                m.Items.Add(ActionItem("打开 SFTP 文件会话",delegate{
                    var clone=target.Copy();clone.Kind="SFTP";clone.Forward="";NewEndpoint(clone,"SFTP  ·  "+target.Host,false,true);
                },"\uE8B7"));
                m.Items.Add(ActionItem("SCP 上传 / 下载…",()=>CopyFileDialog(s)));
                m.Items.Add(ActionItem("SSH 端口转发…",TunnelPanel));
            }else if(target.Kind=="SFTP"){
                m.Items.Add(ActionItem("浏览远端文件…",()=>BrowseSftp(s),"\uE8B7","",s.CanSend));
                AddLine(m);
                foreach(bool sendFile in new[]{true,false}){
                    bool up=sendFile;
                    m.Items.Add(ActionItem(up?"上传文件…":"下载文件…",delegate{
                        var t=TransferDialog(target,"SFTP",up);
                        if(t==null)return;
                        string f=TransferSpec.QuotedPath(t.Local),r=TransferSpec.QuotedPath(t.Remote);
                        SftpCommand(s,t.Upload?"put "+f+" "+r:"get "+r+" "+f);
                    },"","",s.CanSend));
                }
                AddLine(m);
                foreach(string action in new[]{"远端目录  ·  ls -la","当前路径  ·  pwd","上级目录  ·  cd ..","本地目录  ·  lpwd","帮助  ·  help"}){
                    string cmd=action.Substring(action.IndexOf('·')+1).Trim();
                    m.Items.Add(ActionItem(action,()=>SftpCommand(s,cmd),"","",s.CanSend));
                }
            }
            MenuOpen(m);
        }
        void SftpCommand(SerialTab s,string command){
            if(tab!=s || !s.CanSend || s.channel==null || s.profile.Target.Kind!="SFTP")return;
            if(!HasSftpPrompt(s)){
                Alert("请先完成登录，等终端回到空的 sftp> 提示符。");return;
            }
            if(!s.channel.Send(command+"\r"))Alert("命令未发送。");
            else{s.sftpMarker=s.totalLines;ActivateTerminal(s);}
        }
    }
}
