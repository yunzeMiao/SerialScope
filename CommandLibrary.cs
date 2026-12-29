using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Runtime.Serialization.Json;
using System.Text.RegularExpressions;

namespace SerialScope
{
    // A group has a Children list and no Text. A command has Text and an explicit line ending.
    public sealed class CommandNode
    {
        public string Name, Text, Note, Ending;
        public bool Expanded;
        public List<CommandNode> Children;
        public static CommandNode Group(string title){
            return new CommandNode{Name=title,Children=new List<CommandNode>(),Expanded=true};
        }
        public int CountCommands(){return Children==null?1:Children.Sum(c=>c.CountCommands());}
        public int CountGroups(){return Children==null?0:1+Children.Sum(c=>c.CountGroups());}
        public CommandNode Copy(){
            var copy=(CommandNode)MemberwiseClone();
            if(Children!=null)copy.Children=Children.Select(c=>c.Copy()).ToList();
            return copy;
        }
        public CommandNode ParentOf(CommandNode node){
            if(Children==null)return null;
            if(Children.Contains(node))return this;
            foreach(var n in Children){var p=n.ParentOf(node);if(p!=null)return p;}
            return null;
        }
    }

    internal static class Library
    {
        public static readonly string[] endings={"\r\n","\n","\r","","\r\n\r\n","\r\n\r\n\r\n"};
        public static readonly string[] labels={"CRLF","LF","CR","无换行","CRLF ×2","CRLF ×3"};
        public static CommandNode NewRoot(){return CommandNode.Group("所有命令");}
        static void Validate(CommandNode n,int depth,ref int total) {
            if(n==null || ++total>5000 || depth>20 || string.IsNullOrWhiteSpace(n.Name) || n.Name.Length>512 || n.Name.Any(char.IsControl) || (n.Note??"").Length>4096)
                throw new InvalidDataException("命令名称、层级或数量超出支持范围。");
            if(n.Children!=null) {
                if(n.Text!=null)throw new InvalidDataException("分组内容无效。");
                foreach(var part in n.Children)Validate(part,depth+1,ref total);
            } else if(depth==0 || !endings.Contains(n.Ending) || string.IsNullOrEmpty(n.Text) || n.Text.Length>8192 || n.Text.Any(char.IsControl))
                throw new InvalidDataException("仅支持单行文本指令和指定的行结束符，请检查命令库。");
        }
        public static void Write(string path,CommandNode root) {
            int total=0;Validate(root,0,ref total);
            string tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try {
                using(var f=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                    new DataContractJsonSerializer(typeof(CommandNode)).WriteObject(f,root);
                    if(f.Length>8388608)throw new InvalidDataException("命令库超过 8 MiB。");
                }
                if(File.Exists(path))File.Replace(tmp,path,null);
                else File.Move(tmp,path);
            } finally {if(File.Exists(tmp))File.Delete(tmp);}
        }
        public static CommandNode Read(string path){
            if(new FileInfo(path).Length>8388608)throw new InvalidDataException("命令库文件过大。");
            CommandNode root;
            using(var f=File.OpenRead(path)){
                if(Path.GetExtension(path).Equals(".qblx",StringComparison.OrdinalIgnoreCase))root=FromQblx(f);
                else root=(CommandNode)new DataContractJsonSerializer(typeof(CommandNode)).ReadObject(f);
            }
            int total=0;Validate(root,0,ref total);
            return root;
        }
        static string Lookup(Dictionary<string,string> data,string key){
            string s; return data.TryGetValue(key,out s)?s:"";
        }
        // Parse only commands.qbl directly from the archive. Never extract files or run actions.
        static CommandNode FromQblx(Stream input) {
            var root=NewRoot(); long bytes=0;int total=0,records=0;
            using(var zip=new ZipArchive(input,ZipArchiveMode.Read,true,Encoding.GetEncoding(936))){
                if(zip.Entries.Count>4000)throw new InvalidDataException("压缩包目录过多。");
                foreach(var item in zip.Entries) {
                    string[] parts=item.FullName.Replace('\\','/').Trim('/').Split('/');
                    if(!parts.Last().Equals("commands.qbl",StringComparison.OrdinalIgnoreCase))continue;
                    if(parts.Length>20 || item.Length>2097152 || (bytes+=item.Length)>8388608)throw new InvalidDataException("命令库超限。");
                    CommandNode group=root;
                    for(int i=0;i<parts.Length-1;i++){
                        string name=parts[i];
                        var found=group.Children.FirstOrDefault(g=>g.Children!=null && g.Name==name);
                        if(found==null){found=CommandNode.Group(name);group.Children.Add(found);}
                        group=found;
                    }
                    var values=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
                    using(var stream=item.Open()) {
                        byte[] buf=new byte[(int)item.Length];int sofar=0;
                        while(sofar<buf.Length){
                            int n=stream.Read(buf,sofar,buf.Length-sofar);
                            if(n==0)throw new InvalidDataException("命令文件不完整。");
                            sofar+=n;
                        }
                        string text=Encoding.Unicode.GetString(buf);
                        foreach(string line in text.Split('\n')){
                            int eq=line.IndexOf('=');
                            if(eq>0)values[line.Substring(0,eq)]=line.Substring(eq+1).TrimEnd('\r');
                        }
                    }
                    int count;
                    if(!int.TryParse(Lookup(values,"Count"),out count)||count<0||(total+=count)>5000)throw new InvalidDataException("快速命令计数无效。");
                    group.Expanded=Lookup(values,"Expanded")!="0";
                    records++;
                    for(int i=0;i<count;i++){
                        string prefix="Button_"+i+"_";
                        if(Lookup(values,prefix+"Type")!="1" || Lookup(values,prefix+"Dest")!="0")
                            throw new InvalidDataException("目前只支持发送到当前会话的文本指令。");
                        string action=Lookup(values,prefix+"Action");
                        Match end=Regex.Match(action,@"(?:\\{1,2}[rn])+$");
                        string tail=end.Value.Replace(@"\\",@"\").Replace(@"\r","\r").Replace(@"\n","\n");
                        string body=action.Substring(0,action.Length-end.Length);
                        if(body.Contains(@"\r")||body.Contains(@"\n")) throw new InvalidDataException("不导入多行或脚本指令。");
                        group.Children.Add(new CommandNode {
                            Name=Lookup(values,prefix+"Name"),Text=body,Ending=tail,
                            Note=Lookup(values,prefix+"Desc").Replace(@"\r\n","\n").TrimEnd('\r','\n')
                        });
                    }
                }
            }
            if(records==0)throw new InvalidDataException("没有找到 commands.qbl。");
            return root;
        }
        public static int Merge(CommandNode target,CommandNode source) {
            int added=0;
            foreach(var n in source.Children){
                if(n.Children==null){
                    if(target.Children.Any(q=>q.Children==null && q.Name==n.Name && q.Text==n.Text && q.Ending==n.Ending && q.Note==n.Note))continue;
                    target.Children.Add(n);added++;
                }else{
                    var same=target.Children.FirstOrDefault(g=>g.Children!=null && g.Name==n.Name);
                    if(same==null) {target.Children.Add(n);added+=n.CountCommands();}
                    else added+=Merge(same,n);
                }
            }
            return added;
        }
        public static byte[] Encode(string command,string suffix,int mode){
            if(command==null || command.Length>8192 || command.Any(char.IsControl) || !endings.Contains(suffix))throw new InvalidDataException("请检查指令或换行符。");
            Encoding enc=(Encoding)LineDecoder.GetEncoding(mode).Clone();
            enc.EncoderFallback=EncoderFallback.ExceptionFallback;
            return enc.GetBytes(command+suffix);
        }
    }
}
