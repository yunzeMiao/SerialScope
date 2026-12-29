using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Collections.Generic;

namespace SerialScope {
    internal sealed partial class ConsoleWindow {
        static readonly string[] badgeNames={"跟随协议","电脑","服务器","开发板","移动设备","无线","文件夹","测试","重要"};
        static readonly string[] badges={"","\uE7F4","\uE968","\uE950","\uE8EA","\uE701","\uE8B7","\uE9D9","\uE946"};
        static string ProfileGlyph(SessionProfile p){
            if(p.Badge>0 && p.Badge<badges.Length)return badges[p.Badge];
            if(p.Target==null)return "";
            switch(p.Target.Kind){
                case "FTP":case "SFTP":case "SCP":return "\uE8B7";
                case "RDP":case "CMD":case "PowerShell":case "WSL":return "\uE7F4";
                default:return "\uE756";
            }
        }
        static TextBlock BadgeBlock(SessionProfile p,bool chosen,bool small){
            return new TextBlock{Text=ProfileGlyph(p),FontFamily=new FontFamily("Segoe MDL2 Assets"),FontSize=small?13:15,
                Foreground=Tone(chosen?"Accent":"Muted"),Margin=small?new Thickness(0,0,6,0):new Thickness(3,0,10,0),VerticalAlignment=VerticalAlignment.Center};
        }
        bool PromptPort(){
            string previous=Ports.SelectedIndex>0?Ports.SelectedItem as string:"";
            var d=new ToolDialog(this,"选择本次串口","确认板子对应的端口后再连接。已占用的端口会标记为使用中。",460);
            Label(d.Body,"可用串口");var choice=new ComboBox{SelectedValuePath="Tag"};d.Body.Children.Add(choice);
            var info=Info(d.Body,"");
            Action refresh=delegate{
                string keep=choice.SelectedValue as string??previous;
                var ports=DetectedPorts();
                choice.Items.Clear();
                foreach(string port in ports){
                    bool taken=tabs.Any(x=>x!=tab && x.receiver!=null && x.active!=null && x.active.Port==port);
                    choice.Items.Add(new ComboBoxItem{Content=port+(taken?"    ·    使用中":""),Tag=port,IsEnabled=!taken});
                }
                choice.SelectedItem=choice.Items.Cast<ComboBoxItem>().FirstOrDefault(x=>x.IsEnabled && (string)x.Tag==keep)
                    ?? choice.Items.Cast<ComboBoxItem>().FirstOrDefault(x=>x.IsEnabled);
                info.Text=choice.SelectedIndex<0?"没有可选串口，接好设备后请刷新。":"波特率 "+Baud.Text+"    ·    成功连接后记住本次端口";
                d.Primary.IsEnabled=choice.SelectedIndex>=0;
            };
            d.Act("刷新",refresh);
            d.Buttons("使用此串口",delegate{if(choice.SelectedIndex>=0)d.Finish();});
            refresh();if(!d.Display(choice))return false;
            var selected=choice.SelectedValue as string;
            RefreshPorts();
            if(string.IsNullOrEmpty(selected) || !Ports.Items.Contains(selected)){Alert("串口已拔出，请重新选择。");return false;}
            Ports.SelectedItem=selected;
            return true;
        }
        // Patch only explicitly chosen fields. No keys, hosts, control lines or forwarding rules.
        sealed class ProfileChanges {
            public int Badge=-1,Save,SaveTx,Raw,Ask,Zip,Mode=-1,Keep=-1;
            public string Baud="";
            static bool Set(bool before,int action){return action==0?before:action==1;}
            public void Apply(SessionProfile p){
                if(Badge>=0)p.Badge=Badge;
                if(p.Target==null || p.Target.Kind!="RDP"){
                    p.Save=Set(p.Save,Save);
                    p.SaveTx=Set(p.SaveTx,SaveTx);
                }
                if(p.Target==null){
                    p.Raw=Set(p.Raw,Raw);
                    p.AskPort=Set(p.AskPort,Ask);
                    if(Mode>=0)p.Mode=Mode;
                    if(Baud!="")p.Baud=Baud;
                }else if(p.Target.IsSecureShell){
                    p.Target.Compression=Set(p.Target.Compression,Zip);
                    if(Keep>=0)p.Target.KeepAlive=Keep;
                }
            }
        }
        bool ApplyProfileChanges(SessionProfile[] src,ProfileChanges patch){
            if(src.Length==0 || src.Any(x=>!saved.Contains(x)))return false;
            CaptureProfile();
            var updates=src.Distinct().ToDictionary(x=>x,x=>x.Copy());
            foreach(var p in updates.Values){patch.Apply(p);if(!p.Valid())throw new FormatException("会话参数有误，请检查输入。");}
            foreach(var pair in updates)saved[saved.IndexOf(pair.Key)]=pair.Value;
            if(!WriteProfiles(src)){
                foreach(var pair in updates)saved[saved.IndexOf(pair.Value)]=pair.Key;
                if(src.Any(x=>x.Target==null) && src.Any(x=>x.Target!=null))WriteProfileFile(profilePath,false);
                return false;
            }
            foreach(var t in tabs.Where(t=>t.savedAs!=null && updates.ContainsKey(t.savedAs))){
                t.savedAs=updates[t.savedAs];
                if(t.Running || t.offline!=null){t.profile.Badge=t.savedAs.Badge;continue;}
                patch.Apply(t.profile);if(t==tab)ApplyProfile(t.profile);
            }
            RenderSessions();return true;
        }
        static ComboBox ChoiceFlag(Panel p,string label){return Pick(p,label,0,"保持不变","开启","关闭");}
        void BatchProperties(SessionProfile[] src,Window owner){
            if(src.Length==0){MessageBox.Show(owner,"请先选择一项或多项会话。","会话属性");return;}
            var d=new ToolDialog(this,"修改会话属性","已选 "+src.Length+" 个保存的会话。运行中的连接保持原参数，关闭标签再从列表打开后生效。",575,800,owner);
            Info(d.Body,string.Join("    ·    ",src.Take(4).Select(p=>p.Label()))+(src.Length>4?"    …":""),"Accent");
            var cfg=new ProfileChanges();
            var icon=Pick(d.Body,"会话图标",0,new[]{"保持不变"}.Concat(badgeNames).ToArray());
            ComboBox auto=null,record=null,ask=null,raw=null,mode=null,zip=null;
            TextBox speed=null,keep=null;
            if(src.Any(p=>p.Target==null || p.Target.Kind!="RDP")){
                var log=Columns(d.Body);
                auto=ChoiceFlag(log[0],"连接时记录日志");record=ChoiceFlag(log[1],"记录发送指令 [TX]");
                Info(d.Body,"开启记录后，终端输出可能包含敏感信息。");
            }
            if(src.Any(p=>p.Target==null)){
                Section(d.Body,"串口");
                var a=Columns(d.Body);
                speed=Field(a[0],"波特率（留空不改）","",9);
                mode=Pick(a[1],"接收格式",0,"保持不变","UTF-8","GB18030","Latin-1","HEX");
                var b=Columns(d.Body);ask=ChoiceFlag(b[0],"每次连接时选择 COM 口");raw=ChoiceFlag(b[1],"保存原始接收字节");
            }
            if(src.Any(p=>p.Target!=null && p.Target.IsSecureShell)){
                Section(d.Body,"SSH、SFTP 和隧道");
                var c=Columns(d.Body);
                keep=Field(c[0],"保活秒数（留空不改，0 关闭）","",5);
                zip=ChoiceFlag(c[1],"压缩");
            }
            d.Buttons("保存修改",delegate{
                try{
                    cfg.Badge=icon.SelectedIndex-1;
                    if(auto!=null){cfg.Save=auto.SelectedIndex;cfg.SaveTx=record.SelectedIndex;}
                    if(speed!=null){
                        cfg.Baud=string.IsNullOrWhiteSpace(speed.Text)?"":Number(speed.Text,"波特率",1,999999999).ToString();
                        cfg.Mode=mode.SelectedIndex-1;cfg.Ask=ask.SelectedIndex;cfg.Raw=raw.SelectedIndex;
                    }
                    if(keep!=null){
                        cfg.Keep=string.IsNullOrWhiteSpace(keep.Text)?-1:Number(keep.Text,"保活",0,86400);cfg.Zip=zip.SelectedIndex;
                    }
                    if(ApplyProfileChanges(src,cfg))d.Finish();else d.Problem("写入失败，请检查会话目录。");
                }catch(Exception ex){d.Problem(ex.Message);}
            });
            d.Display();
        }
    }
}
