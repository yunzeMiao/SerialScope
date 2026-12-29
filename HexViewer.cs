using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace SerialScope {
    internal sealed partial class ConsoleWindow {
        sealed class HexLine {
            public long Position;
            public byte[] Data;
            public override string ToString(){
                var line=new StringBuilder(Position.ToString("X12")+"   ");
                for(int i=0;i<16;i++){
                    if(i==8)line.Append(" ");
                    line.Append(i<Data.Length?Data[i].ToString("X2")+" ":"   ");
                }
                line.Append("  ");
                foreach(byte b in Data)line.Append(b>=32 && b<127?(char)b:'.');
                return line.ToString();
            }
        }
        static bool ParseOffset(string raw,out long pos){
            string x=raw.Trim();
            if(x.StartsWith("0x",StringComparison.OrdinalIgnoreCase))
                return long.TryParse(x.Substring(2),NumberStyles.AllowHexSpecifier,CultureInfo.InvariantCulture,out pos) && pos>=0;
            return long.TryParse(x,NumberStyles.None,CultureInfo.InvariantCulture,out pos) && pos>=0;
        }
        void HexViewer(){
            var active=tab;
            var d=new ToolDialog(this,"十六进制查看器","查看串口原始接收字节或本地文件。刷新快照不会暂停接收，也不会修改原文件。",854,815);
            var source=Row(d.Body);
            var filename=Info(d.Body,"");
            var pos=Columns(d.Body,0.68);
            var offset=Field(pos[0],"偏移量（十进制或 0x 开头）","0",22);
            var pattern=Field(pos[1],"搜索字节（HEX，例如 7E 01）","",4096);
            var actions=Row(d.Body);
            var list=ResultList(d,336);list.FontFamily=new FontFamily("Consolas");list.FontSize=14;
            list.SelectionMode=SelectionMode.Extended;
            var status=Info(d.Body,"");
            var note=Info(d.Body,"选中一行或多行可复制完整字节。串口快照保留最近 128 KiB。");
            byte[] snapshot=new byte[0];string path=null;
            long origin=0,length=0,page=0,hit=-1;
            const int block=4096;
            CancellationTokenSource scan=null;
            Func<Stream> open=delegate{
                if(path!=null)return new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
                return new MemoryStream(snapshot,false);
            };
            Action<long> show=delegate(long target){
                try{
                    if(scan!=null)return;
                    if(target<origin || (length==0?target>origin:target-origin>=length))throw new FormatException("偏移量超出可查看范围。");
                    page=(target-origin)/block*block;
                    var items=new List<HexLine>();
                    using(var f=open()){
                        f.Position=page;
                        int amount=(int)Math.Min(block,length-page);
                        var buffer=new byte[amount];int n=0;
                        while(n<amount){
                            int k=f.Read(buffer,n,amount-n);
                            if(k==0)throw new IOException("文件内容已改变，请重新打开。");n+=k;
                        }
                        for(int i=0;i<n;i+=16){
                            var data=new byte[Math.Min(16,n-i)];Buffer.BlockCopy(buffer,i,data,0,data.Length);
                            items.Add(new HexLine{Position=page+origin+i,Data=data});
                        }
                    }
                    list.ItemsSource=items;
                    if(items.Count>0){
                        list.SelectedIndex=(int)((target-page-origin)/16);list.ScrollIntoView(list.SelectedItem);
                    }
                    offset.Text="0x"+target.ToString("X");
                    status.Text=length==0?"暂无数据":Size(length)+"    ·    0x"+origin.ToString("X")+" – 0x"+(origin+length-1).ToString("X")+
                        "    ·    第 "+(page/block+1)+" / "+((length-1)/block+1)+" 页    ·    行内偏移 +"+((target-origin)%16);
                    d.Problem("");
                }catch(Exception ex){d.Problem(ex.Message);}
            };
            Action refresh=delegate{
                if(active.preview==null || scan!=null)return;
                path=null;snapshot=active.preview.Copy(out origin);length=snapshot.LongLength;hit=-1;
                filename.Text=active.Caption()+"    ·    接收快照    "+DateTime.Now.ToString("HH:mm:ss.fff");
                show(origin+Math.Max(0,length-1));
            };
            Action<string> read=delegate(string file){
                if(scan!=null)return;
                try{
                    long n=new FileInfo(file).Length;
                    using(File.Open(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete)){}
                    length=n;origin=0;path=file;hit=-1;filename.Text=path;show(0);
                }catch(Exception ex){d.Problem(ex.Message);}
            };
            var reload=ToolButton("刷新串口快照",refresh);source.Children.Add(reload);reload.IsEnabled=active.preview!=null;
            source.Children.Add(ToolButton("打开文件…",delegate{
                if(scan!=null)return;
                var file=new Microsoft.Win32.OpenFileDialog{Title="选择要查看的文件",CheckFileExists=true};
                if(file.ShowDialog(d.Dialog)==true)read(file.FileName);
            }));
            actions.Children.Add(ToolButton("上一页",()=>{hit=-1;show(origin+Math.Max(0,page-block));}));
            actions.Children.Add(ToolButton("下一页",()=>{hit=-1;show(origin+(page+block<length?page+block:page));}));
            actions.Children.Add(ToolButton("跳转",delegate{
                long value;if(!ParseOffset(offset.Text,out value)){d.Problem("偏移量不是有效的数字。");return;}
                hit=-1;show(value);
            }));
            var next=ToolButton("查找下一个",null);actions.Children.Add(next);
            pattern.TextChanged+=delegate{hit=-1;};
            next.Click+=async delegate{
                if(scan!=null){scan.Cancel();return;}
                try{
                    byte[] needle=DecodeHex(pattern.Text);
                    long begin=hit<0?0:hit+1;
                    var cancel=new CancellationTokenSource();scan=cancel;
                    pattern.IsEnabled=false;offset.IsEnabled=false;next.Content="取消搜索";
                    note.Text="正在查找…";
                    long result;
                    try{
                        using(var stream=open()){
                            result=await Task.Run(delegate{
                                long found=BytePreview.Find(stream,needle,begin,length,cancel.Token);
                                if(found<0 && begin>0)found=BytePreview.Find(stream,needle,0,Math.Min(length,begin+needle.Length-1),cancel.Token);
                                return found;
                            });
                        }
                    }finally{
                        scan=null;pattern.IsEnabled=true;offset.IsEnabled=true;next.Content="查找下一个";cancel.Dispose();
                    }
                    if(!d.Dialog.IsVisible)return;
                    hit=result;
                    if(result<0){note.Text="没有找到匹配的字节。";return;}
                    show(origin+result);
                    note.Text="匹配位置   0x"+(origin+result).ToString("X")+"    ·    "+needle.Length+" 字节"+(result<begin?"    ·    已从头继续":"");
                }catch(OperationCanceledException){note.Text="已取消搜索。";}
                catch(Exception ex){note.Text="搜索未完成。";d.Problem(ex.Message);}
            };
            Action copy=delegate{
                try{
                    var bytes=list.SelectedItems.Cast<HexLine>().OrderBy(x=>x.Position).SelectMany(x=>x.Data).ToArray();
                    if(bytes.Length==0)return;
                    Clipboard.SetText(BitConverter.ToString(bytes).Replace('-',' '));note.Text="已复制 "+bytes.Length+" 字节。";
                }catch(Exception ex){d.Problem(ex.Message);}
            };
            d.Act("复制所选 HEX",copy);d.Act("关闭",()=>d.Dialog.Close(),true);
            d.Dialog.Closed+=delegate{if(scan!=null)scan.Cancel();};
            if(active.preview!=null)refresh();
            else if(active.offline!=null)read(active.offline.Path);
            else filename.Text="点击「打开文件」查看本地文件的原始字节。";
            d.Display(pattern);
        }
    }
}
