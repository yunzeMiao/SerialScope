using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Text.RegularExpressions;

namespace SerialScope {
    internal sealed partial class ConsoleWindow {
        // Whitelisted local commands only prepare a connection form. No shell evaluation.
        static Endpoint QuickAddress(string text){
            string[] tokens=Regex.Split(text.Trim(),@"\s+");
            if(tokens.Length==1){
                if(text.Contains("://") || text.Contains("@") || text.Contains(":"))return Endpoint.ParseAddress(text,"SSH");
                return null;
            }
            string protocol=new[]{"SSH","SFTP","SCP","FTP","Telnet","Rlogin","RDP"}
                .FirstOrDefault(x=>x.Equals(tokens[0],StringComparison.OrdinalIgnoreCase));
            if(protocol==null)return null;
            int family=0,port=0,pos=1;
            while(pos<tokens.Length && tokens[pos].StartsWith("-")){
                var option=tokens[pos++];
                if(option=="-4" || option=="-6"){
                    if(family!=0)return null;family=option=="-4"?1:2;
                }else if((option=="-p" || option=="-P") && port==0 && pos<tokens.Length){
                    if(!Regex.IsMatch(tokens[pos],@"^[1-9][0-9]{0,4}$") || !int.TryParse(tokens[pos++],out port) || port>65535)return null;
                }else return null;
            }
            if(pos>=tokens.Length || tokens[pos].Contains("://"))return null;
            var e=Endpoint.ParseAddress(tokens[pos++],protocol);
            if(family!=0 && !e.IsSecureShell)return null;
            if(pos<tokens.Length){
                if(port!=0 || !Regex.IsMatch(tokens[pos],@"^[1-9][0-9]{0,4}$") || !int.TryParse(tokens[pos++],out port) || port>65535)return null;
            }
            if(pos!=tokens.Length || (port!=0 && e.Port!=0))return null;
            if(port!=0)e.Port=port;e.Family=family;
            return e;
        }
        void QuickOpen(){
            if(!CanChangeTab())return;
            var d=new ToolDialog(this,"快速打开","搜索会话、命令或工具。也可输入 ssh 用户@主机、sftp 主机、open 会话名 或 COM3 921600。",748,760);
            var search=Field(d.Body,"搜索或输入地址","",370);
            var list=ResultList(d,348);list.FontFamily=window.FontFamily;
            var status=Info(d.Body,"");
            var choices=new List<Tuple<string,string,string,Action>>();
            Action<string,string,string,Action> add=(category,title,detail,run)=>choices.Add(Tuple.Create(category,title,detail,run));
            foreach(var item in tabs){
                var t=item;
                add("标签",t.Caption(),t.status+"    "+(t.Remote?t.profile.Target.Kind:t.offline==null?t.profile.Port:"本地文件"),()=>SelectTab(t));
            }
            foreach(var item in saved.OrderByDescending(x=>x.Favorite).ThenBy(x=>x.Category).ThenBy(x=>x.Label())){
                var p=item;
                if(!tabs.Any(t=>t.savedAs==item))add("会话",p.Label(),(p.Category??"")+"    "+(p.Target==null?p.Port+"   "+p.Baud:p.Target.Kind+"   "+p.Target.Caption()),()=>OpenProfile(p));
            }
            add("连接","新建 SSH 连接","Ctrl+Shift+S",()=>ConnectionDialog(new Endpoint()));
            add("连接","新建串口会话","Ctrl+Alt+T",NewSession);
            add("连接","新建 SFTP 文件会话","",()=>ConnectionDialog(new Endpoint{Kind="SFTP"}));
            foreach(string protocol in new[]{"SCP","RDP","Telnet","Rlogin","FTP"}){
                string id=protocol;add("连接","新建 "+id+" 会话",id=="SCP"?"复制文件":id=="RDP"?"Windows 远程桌面":"明文连接",()=>ConnectionDialog(new Endpoint{Kind=id}));
            }
            foreach(string kind in new[]{"PowerShell","CMD","WSL"}){
                string name=kind;add("本机",name,"新建本地终端标签",()=>NewEndpoint(new Endpoint{Kind=name},"",false,true));
            }
            add("工具","会话工作区","Ctrl+Shift+O",WorkspaceSets);
            add("工具","会话管理与备份","导入 Xshell 连接配置",ManageProfiles);
            add("工具","调试脚本","等待设备回复后继续",SequenceDialog);
            add("工具","撰写与同步发送","Ctrl+Shift+Enter",ComposeDialog);
            add("工具","高亮与提醒","关键词和正则表达式",RulesDialog);
            add("工具","终端外观与响铃","字体、配色、行距",TerminalSettings);
            add("工具","十六进制查看器","HEX",HexViewer);
            add("工具","SSH 端口转发","创建独立转发标签",TunnelPanel);
            add("工具","密钥与主机指纹","OpenSSH",KeyManager);
            add("工具","打开日志","Ctrl+O",ChooseLog);
            add("工具","打开日志目录","",Reveal);
            add("工具","运行环境检查","查看本机组件和端口",EnvironmentCheck);
            if(visible.Count>0)add("工具","在编辑器中打开副本","当前视图",EditorCopy);
            if(!tab.Remote){
                add("工具","发送十六进制数据","HEX 字节",SendHex);
                add("工具","串口文件传输","XMODEM YMODEM ZMODEM",SerialFile);
            }
            foreach(var item in CommandPaths(root,"")){
                var cmd=item.Item2;
                add("填入",item.Item1,cmd.Text,()=>Fill(cmd));
            }
            Action show=delegate{
                string queryText=search.Text.Trim();
                bool openOnly=queryText.StartsWith("open ",StringComparison.OrdinalIgnoreCase);
                if(openOnly)queryText=queryText.Substring(5).Trim();
                list.Items.Clear();
                int total=0;
                Action<string,string,string,Action> append=delegate(string category,string name,string desc,Action action){
                    total++;if(total>180)return;
                    var row=new Grid{Height=34,Width=Math.Max(280,d.Dialog.Width-112)};
                    row.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(58)});
                    row.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1.2,GridUnitType.Star)});
                    row.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
                    var parts=new[]{category,name,desc};
                    for(int i=0;i<parts.Length;i++){
                        var label=new TextBlock{Text=parts[i],VerticalAlignment=VerticalAlignment.Center,Foreground=Tone(i==0?"Accent":i==1?"Ink":"Muted"),
                            FontSize=i==1?14:12,TextTrimming=TextTrimming.CharacterEllipsis,Margin=new Thickness(9,0,2,0)};
                        Grid.SetColumn(label,i);row.Children.Add(label);
                    }
                    list.Items.Add(new ListBoxItem{Content=row,Tag=action,ToolTip=name+"\n"+desc});
                };
                if(queryText!="" && !openOnly){
                    var port=Regex.Match(queryText,@"^(?:serial\s+)?(COM[0-9]{1,6})(?:\s+([0-9]{1,8}))?$",RegexOptions.IgnoreCase);
                    if(port.Success){
                        string com=port.Groups[1].Value.ToUpperInvariant(),baud=port.Groups[2].Success?port.Groups[2].Value:"115200";
                        int value;
                        if(int.TryParse(baud,out value) && value>0)append("串口",com+"   "+baud,"只填入参数",delegate{
                            var p=new SessionProfile{Port=com,Baud=baud,Folder=folder};
                            var s=TabFor(p);tabs.Add(s);SelectTab(s);
                        });
                    }else{
                        try{
                            var target=QuickAddress(queryText);
                            if(target!=null)append("连接",target.Kind+"   "+target.Caption(),"打开配置窗口",()=>ConnectionDialog(target));
                        }catch(FormatException){}
                    }
                }
                foreach(var pair in choices){
                    if(openOnly && pair.Item1!="会话" && pair.Item1!="标签")continue;
                    if(queryText!="" && (pair.Item1+" "+pair.Item2+" "+pair.Item3).IndexOf(queryText,StringComparison.OrdinalIgnoreCase)<0)continue;
                    append(pair.Item1,pair.Item2,pair.Item3,pair.Item4);
                }
                if(list.Items.Count>0){list.SelectedIndex=0;list.ScrollIntoView(list.SelectedItem);}
                status.Text=total==0?"没有匹配项。":(total>180?"列出前 180 条。":total+" 个结果。")+"↑ ↓ 选择，Enter 打开。快捷命令只填入命令窗。";
            };
            search.TextChanged+=delegate{show();};show();
            search.PreviewKeyDown+=delegate(object sender,KeyEventArgs e){
                if(e.Key!=Key.Up && e.Key!=Key.Down || list.Items.Count==0)return;
                list.SelectedIndex=(list.SelectedIndex+(e.Key==Key.Up?-1:1)+list.Items.Count)%list.Items.Count;list.ScrollIntoView(list.SelectedItem);e.Handled=true;
            };
            list.MouseDoubleClick+=delegate{if(list.SelectedItem!=null)d.Finish();};
            d.Buttons("打开",delegate{if(list.SelectedItem!=null)d.Finish();});d.Primary.IsDefault=true;
            if(d.Display(search) && list.SelectedItem!=null)((Action)((ListBoxItem)list.SelectedItem).Tag)();
        }
    }
}
