using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace SerialScope {
    internal sealed partial class ConsoleWindow {
        void KeyManager(){
            var d=new ToolDialog(this,"OpenSSH 密钥和主机指纹","调用本机 OpenSSH 工具。新密钥口令直接在下方终端输入，输入时不显示字符。",776,850);
            var ops=Pick(d.Body,"操作",0,"查看公钥指纹","查找已知主机","新建 Ed25519 密钥对","新建 RSA 3072 密钥对","列出 ssh-agent 中的密钥","将私钥加载到 ssh-agent","新建 ECDSA P-384 密钥对","查看 OpenSSH 用户证书");
            var paths=new StackPanel();d.Body.Children.Add(paths);
            var file=FileBox(paths,"密钥文件 / 新密钥保存位置","",b=>{
                if(ops.SelectedIndex==2 || ops.SelectedIndex==3 || ops.SelectedIndex==6)SavePicker(d.Dialog,b,"为新密钥选择空闲名称");
                else OpenPicker(d.Dialog,b,"选择本机密钥文件");
            });
            var hosts=new StackPanel();d.Body.Children.Add(hosts);
            var host=Field(hosts,"服务器（主机名或 主机:端口）","",310);
            hosts.Visibility=Visibility.Collapsed;
            ops.SelectionChanged+=delegate{
                paths.Visibility=Show(ops.SelectedIndex!=4 && ops.SelectedIndex!=1);
                hosts.Visibility=Show(ops.SelectedIndex==1);
                file.Clear();d.Problem("");
            };
            var box=new Grid{Height=246,Background=Tone("Paper"),Margin=new Thickness(0,14,0,0)};
            var hint=new TextBlock{Text="执行结果将显示在这里",HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,Foreground=Tone("Hint")};
            box.Children.Add(hint);d.Body.Children.Add(box);
            var status=Info(d.Body,"私钥只在本机使用。请仅把 .pub 公钥提供给服务器管理员。");
            TerminalSurface surface=null;TerminalChannel process=null;
            var tick=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(80)};
            bool closed=false;
            var exit=d.Act("关闭",()=>d.Dialog.Close());
            var start=d.Act("执行",null,true);
            tick.Tick+=delegate{
                if(process==null || surface==null)return;
                var b=process.Take();surface.Write(b.Text);
                if(!b.Done)return;
                tick.Stop();process=null;
                start.IsEnabled=ops.IsEnabled=paths.IsEnabled=hosts.IsEnabled=true;exit.Content="关闭";
                status.Text=b.Error??(b.Exit==0?"已完成。":"程序返回 "+b.Exit+"，请查看终端输出或检查系统服务。");
                surface.Post("active","0");
            };
            start.Click+=async delegate{
                try{
                    int n=ops.SelectedIndex;string path=file.Text.Trim();
                    var plan=new CommandPlan{File=Path.Combine(Environment.SystemDirectory,"OpenSSH",(n==4 || n==5)?"ssh-add.exe":"ssh-keygen.exe")};
                    if(!File.Exists(plan.File))throw new FileNotFoundException("没有安装 Windows OpenSSH 客户端。");
                    if(n==0 || n==5 || n==7){
                        if(!File.Exists(path))throw new IOException("请选择已有密钥文件。");
                        if(n==0 || n==7)plan.Args.AddRange(new[]{n==7?"-L":"-l","-f",Path.GetFullPath(path)});
                        else plan.Args.Add(Path.GetFullPath(path));
                    }else if(n==1){
                        var address=Endpoint.ParseAddress(host.Text,"SSH");
                        plan.Args.AddRange(new[]{"-F",address.Port>0 && address.Port!=22?"["+address.Host+"]:"+address.Port:address.Host,"-l"});
                    }else if(n==4)plan.Args.Add("-l");
                    else{
                        if(string.IsNullOrWhiteSpace(path) || !System.Text.RegularExpressions.Regex.IsMatch(path,@"\A[A-Za-z]:[\\/]") ||
                          !Directory.Exists(Path.GetDirectoryName(path)) || File.Exists(path) || File.Exists(path+".pub") || Directory.Exists(path))
                            throw new IOException("请指定未使用的本机文件名，程序不会覆盖旧密钥。");
                        plan.Args.AddRange(n==2?new[]{"-t","ed25519"}:n==6?new[]{"-t","ecdsa","-b","384"}:new[]{"-t","rsa","-b","3072"});
                        plan.Args.AddRange(new[]{"-f",path});
                    }
                    d.Problem("");start.IsEnabled=ops.IsEnabled=paths.IsEnabled=hosts.IsEnabled=false;
                    exit.Content="结束并关闭";
                    if(surface==null){
                        surface=new TerminalSurface(home,dark);
                        box.Children.Add(surface.Browser);
                        surface.Event=(kind,data)=>{
                            if(kind=="data" && process!=null)process.Send(data);
                            if(kind=="resize" && process!=null){
                                var values=data.Split(',');int w,h;
                                if(values.Length==2 && int.TryParse(values[0],out w) && int.TryParse(values[1],out h))process.Resize(w,h);
                            }
                        };
                        await surface.Load();
                        if(closed)return;
                    }
                    hint.Visibility=Visibility.Collapsed;
                    surface.Reset();surface.Post("active","1");
                    surface.Json("theme",new{night=dark,font=14,blink=true,cursor="bar",lines=1.1,family=preferences.Family,buffer=1000,cols=0});
                    process=new TerminalChannel(new Endpoint{Kind="CMD"},plan);
                    process.Start();tick.Start();surface.Activate();
                    status.Text="运行中。请按照提示操作。";
                }catch(Exception ex){
                    d.Problem(ex.Message);
                    start.IsEnabled=ops.IsEnabled=paths.IsEnabled=hosts.IsEnabled=true;exit.Content="关闭";
                }
            };
            d.Dialog.Closed+=delegate{closed=true;tick.Stop();if(process!=null)process.Stop();if(surface!=null)surface.Dispose();};
            d.Display();
        }
    }
}
