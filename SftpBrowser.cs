using System;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;

namespace SerialScope {
    internal sealed class RemoteFile {
        public string Name,Mode,Size,Date;
        public bool Directory {get{return Mode.StartsWith("d");}}
        static readonly Regex line=new Regex(@"^(?<mode>[\-dlcbps][rwxSsTt\-]{9}[+@.]?)\s+(?:\d+\s+)?\S+\s+\S+\s+(?<size>\d+)\s+(?<date>\S+\s+\d+\s+[\d:]+)\s(?<name>.+)$",RegexOptions.CultureInvariant);
        public static RemoteFile Parse(string s){
            var value=line.Match(s.TrimEnd());if(!value.Success)return null;
            string name=value.Groups["name"].Value.TrimStart();
            string mode=value.Groups["mode"].Value;
            if(mode[0]=='l' && name.Contains(" -> "))name=name.Substring(0,name.IndexOf(" -> ",StringComparison.Ordinal));
            if(name=="." || name==".." || name=="" || name.Contains("/") || name.Contains("\\") || name.Any(char.IsControl))return null;
            return new RemoteFile{Name=name,Mode=mode,Size=value.Groups["size"].Value,Date=value.Groups["date"].Value};
        }
    }
    internal sealed partial class ConsoleWindow {
        bool sftpBusy;
        static bool HasSftpPrompt(SerialTab s){
            if(!s.Remote || s.profile.Target.Kind!="SFTP" || !s.CanSend || s.channel==null)return false;
            string prompt=s.tail!=null?s.tail.Message:s.all.LastOrDefault()==null?"":s.all.Last().Message;
            if(!prompt.TrimEnd().EndsWith("sftp>",StringComparison.Ordinal))return false;
            if(s.sftpMarker>=0 && s.totalLines<=s.sftpMarker)return false;
            s.sftpMarker=-1;return true;
        }
        // File operations are quoted sftp built-ins. Neither a server response nor a file name is executed as a command.
        async Task<string[]> SftpQuery(SerialTab s,string request,CancellationToken token,int timeout=18000){
            var channel=s.channel;
            var watch=System.Diagnostics.Stopwatch.StartNew();
            while(!HasSftpPrompt(s)){
                if(s.sftpMarker<0 || watch.ElapsedMilliseconds>=timeout || channel==null || channel!=s.channel || !s.CanSend)
                    throw new IOException("请在登录或操作完成后等候空的 sftp> 提示符。");
                await Task.Delay(60,token);
            }
            token.ThrowIfCancellationRequested();
            if(request.IndexOfAny(new[]{'\r','\n','\0'})>=0 || !new[]{"pwd","ls","cd","mkdir","rename","get","put"}.Contains(request.Split(' ')[0]))
                throw new InvalidDataException("无效的 SFTP 操作。");
            var before=s.totalLines;
            if(!s.channel.Send(request+"\r"))throw new IOException("SFTP 繁忙。");
            s.sftpMarker=before;watch.Restart();
            while(watch.ElapsedMilliseconds<timeout){
                await Task.Delay(80,token);
                if(channel!=s.channel || !s.CanSend)throw new IOException("文件会话已断开。");
                if(s.totalLines<=before || !HasSftpPrompt(s))continue;
                var results=s.all.Where(r=>r.Number>before).Select(x=>x.Message).ToArray();
                foreach(var line in results){
                    if(Regex.IsMatch(line,@"^(?:Couldn't |Can't |Invalid command|(?:remote |local )?(?:readdir|fstat|stat|realpath|open|rename|mkdir|canonicalize|chdir)[ (]|File .* not found|No such file or directory|Permission denied|Failure:)",RegexOptions.IgnoreCase))
                        throw new IOException(line);
                }
                return results;
            }
            throw new TimeoutException("在规定时间内未等到提示符。请回终端查看进度。");
        }
        async Task<List<RemoteFile>> ListRemote(SerialTab s,CancellationToken token){
            var raw=await SftpQuery(s,"ls -la",token);
            return raw.Select(RemoteFile.Parse).Where(f=>f!=null).OrderByDescending(f=>f.Directory).ThenBy(f=>f.Name).ToList();
        }
        string RemotePath(string name){
            if(name.IndexOfAny(new[]{'\u001b','\r','\n','\0'})>=0)throw new FormatException("路径包含控制字符。");
            return TransferSpec.QuotedPath(name.StartsWith("-")?"./"+name:name);
        }
        internal static bool SafeLocalName(string name){
            return !string.IsNullOrWhiteSpace(name) && name.Length<=240 && name.Trim()==name && !name.EndsWith(".") &&
                name.IndexOfAny(Path.GetInvalidFileNameChars())<0 &&
                !Regex.IsMatch(name,@"^(?:CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|(?:COM|LPT)[0-9¹²³]) *(?:\.|$)",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        }
        void BrowseSftp(SerialTab s){
            if(!HasSftpPrompt(s)){Alert("请先完成 SFTP 登录并等候空的 sftp> 提示符。");return;}
            var d=new ToolDialog(this,"SFTP  文件管理",s.profile.Target.Caption()+"    ·    双击目录进入，双击文件下载。远端操作使用当前 SFTP 连接。",856,850);
            var row=new WrapPanel{Margin=new Thickness(0,8,0,0)};d.Body.Children.Add(row);var up=ToolButton("上一级",null);var refresh=ToolButton("刷新",null);
            row.Children.Add(up);row.Children.Add(refresh);
            var upload=ToolButton("上传文件…",null);row.Children.Add(upload);
            var get=ToolButton("下载所选…",null);row.Children.Add(get);
            var folderButton=ToolButton("新建目录…",null);row.Children.Add(folderButton);
            var rename=ToolButton("重命名…",null);row.Children.Add(rename);
            var path=Info(d.Body,"读取远端目录…","Accent");path.FontSize=14;
            var header=new Grid{Width=700,HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(4,8,0,0)};
            foreach(var col in new[]{340,115,135,110})header.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(col)});
            int ci=0;
            foreach(string title in new[]{"名称","大小","修改时间","权限"}){
                var cell=new TextBlock{Text=title,Foreground=Tone("Hint"),FontSize=12,Margin=new Thickness(12,0,4,0)};
                Grid.SetColumn(cell,ci++);header.Children.Add(cell);
            }
            d.Body.Children.Add(header);
            var files=ResultList(d,314);files.FontFamily=window.FontFamily;files.SelectionMode=SelectionMode.Extended;
            var status=Info(d.Body,"");
            var cancel=new CancellationTokenSource();var token=cancel.Token;
            d.Dialog.Closed+=delegate{cancel.Cancel();};
            Func<RemoteFile> selected=()=>files.SelectedItem==null?null:(RemoteFile)((ListBoxItem)files.SelectedItem).Tag;
            Func<string,string,string> prompt=delegate(string title,string val){
                var choose=new ToolDialog(this,title,"请输入当前目录下的单个名称。",456,390,d.Dialog);
                var name=Field(choose.Body,"名称",val,225);
                choose.Buttons("确定",delegate{
                    var x=name.Text.Trim();
                    try{
                        if(string.IsNullOrEmpty(x) || x=="." || x==".." || x.Contains("/") || x.Contains("\\"))throw new InvalidDataException("只允许单个名称。");
                        RemotePath(x);choose.Finish();
                    }catch(Exception ex){choose.Problem(ex.Message);}
                });
                choose.Primary.IsDefault=true;
                return choose.Display(name)?name.Text.Trim():null;
            };
            Func<string[],Task> batch=async commands=>{
                if(sftpBusy || token.IsCancellationRequested)return;
                try{
                    sftpBusy=true;row.IsEnabled=files.IsEnabled=false;d.Problem("");
                    files.Items.Clear();
                    for(int i=0;i<commands.Length;i++){
                        token.ThrowIfCancellationRequested();
                        status.Text="正在执行 "+(i+1)+" / "+commands.Length+"，关闭面板将停止后续任务。正在传输的文件可返回终端查看。";
                        await SftpQuery(s,commands[i],token,3600000);
                    }
                    status.Text="正在读取目录…";
                    string[] pwd=await SftpQuery(s,"pwd",token);
                    path.Text=pwd.FirstOrDefault(x=>x.Contains("Remote working directory:"))??s.profile.Target.Caption();
                    path.Text=path.Text.Replace("Remote working directory:","当前位置  ").Trim();
                    var found=await ListRemote(s,token);
                    files.Items.Clear();
                    foreach(var r in found){
                        var line=new Grid{Width=700,Height=29};
                        foreach(var n in new[]{340,115,135,110})line.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(n)});
                        string[] cells={(r.Directory?"▸   ":"    ")+r.Name,r.Directory?"目录":r.Size+" B",r.Date,r.Mode};
                        for(int k=0;k<4;k++){
                            var cell=new TextBlock{Text=cells[k],Foreground=Tone(k==0?(r.Directory?"Accent":"Text"):"Muted"),Margin=new Thickness(12,0,4,0),
                                VerticalAlignment=VerticalAlignment.Center,TextTrimming=TextTrimming.CharacterEllipsis,FontSize=k==0?13:12};
                            Grid.SetColumn(cell,k);line.Children.Add(cell);
                        }
                        files.Items.Add(new ListBoxItem{Content=line,Tag=r,ToolTip=r.Name});
                    }
                    status.Text=found.Count+" 项。特殊字符文件名或非标准列表请在 SFTP 终端核对。";
                }catch(OperationCanceledException){}catch(Exception ex){d.Problem(ex.Message);status.Text="请在终端中检查服务器回复。";}
                finally{sftpBusy=false;row.IsEnabled=files.IsEnabled=true;}
            };
            Func<string,Task> run=cmd=>batch(string.IsNullOrEmpty(cmd)?new string[0]:new[]{cmd});
            Func<Task> download=async delegate{
                var r=selected();if(r==null)return;
                try{
                    if(files.SelectedItems.Count>1){
                        var selectedFiles=files.SelectedItems.Cast<ListBoxItem>().Select(x=>(RemoteFile)x.Tag).ToArray();
                        if(selectedFiles.Any(x=>x.Directory || x.Mode[0]!='-' || !SafeLocalName(x.Name)))
                            throw new FormatException("批量下载只支持普通文件和有效的 Windows 文件名。");
                        string dest;
                        using(var picker=new System.Windows.Forms.FolderBrowserDialog()){
                            picker.Description="选择保存目录，已有文件将跳过";
                            if(picker.ShowDialog(new Owner(d.Dialog))!=System.Windows.Forms.DialogResult.OK)return;
                            dest=picker.SelectedPath;
                        }
                        var created=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        var cmds=new List<string>();
                        foreach(var item in selectedFiles){
                            string file=Path.Combine(dest,item.Name);
                            if(File.Exists(file) || Directory.Exists(file) || !created.Add(file))continue;
                            cmds.Add("get "+RemotePath(item.Name)+" "+TransferSpec.QuotedPath(file));
                        }
                        if(cmds.Count==0){d.Problem("目标目录已存在全部所选文件。");return;}
                        if(MessageBox.Show(d.Dialog,"下载 "+cmds.Count+" 个文件到 "+dest+"？\n跳过 "+(selectedFiles.Length-cmds.Count)+" 个同名项。","批量下载",
                            MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes)await batch(cmds.ToArray());
                        return;
                    }
                    if(r.Directory){await run("cd "+RemotePath(r.Name));return;}
                    string name=SafeLocalName(r.Name)?r.Name:"download.bin";
                    var save=new SaveFileDialog{Title="下载所选文件",FileName=name,OverwritePrompt=true};
                    if(save.ShowDialog(d.Dialog)==true)await run("get "+RemotePath(r.Name)+" "+TransferSpec.QuotedPath(save.FileName));
                }catch(Exception e){d.Problem(e.Message);}
            };
            up.Click+=async delegate{await run("cd ..");};
            refresh.Click+=async delegate{await run("");};
            files.MouseDoubleClick+=async delegate{await download();};
            get.Click+=async delegate{await download();};
            upload.Click+=async delegate{
                var pick=new OpenFileDialog{Title="上传到当前目录",CheckFileExists=true,Multiselect=true};
                if(pick.ShowDialog(d.Dialog)!=true)return;
                var names=pick.FileNames;
                string name=names.Length==1?Path.GetFileName(names[0]):names.Length+" 个文件";
                if(MessageBox.Show(d.Dialog,"上传「"+name+"」到当前目录？同名文件可能被覆盖。","上传确认",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
                try{await batch(names.Select(file=>"put "+TransferSpec.QuotedPath(file)+" "+RemotePath(Path.GetFileName(file))).ToArray());}
                catch(Exception e){d.Problem(e.Message);}
            };
            folderButton.Click+=async delegate{string name=prompt("新建目录","");if(name!=null)await run("mkdir "+RemotePath(name));};
            rename.Click+=async delegate{
                var old=selected();if(old==null)return;
                if(files.SelectedItems.Count!=1){d.Problem("重命名请只选一项。");return;}
                string name=prompt("重命名",old.Name);if(name==null||name==old.Name)return;
                if(files.Items.Cast<ListBoxItem>().Any(it=>((RemoteFile)it.Tag).Name==name)){d.Problem("同名文件或目录已存在。");return;}
                try{await run("rename "+RemotePath(old.Name)+" "+RemotePath(name));}catch(Exception e){d.Problem(e.Message);}
            };
            d.Dialog.Loaded+=async delegate{await run("");};
            d.Act("返回终端",()=>d.Dialog.Close(),true);
            d.Display();
        }
    }
}
