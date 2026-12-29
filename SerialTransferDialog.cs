using System;
using System.IO;
using System.IO.Ports;
using System.Linq;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;

namespace SerialScope {
    internal sealed partial class ConsoleWindow {
        void SerialFile(){
            var s=tab;
            var receiver=s.receiver;
            if(s.Remote)return;
            if(receiver!=null && receiver.Transferring){
                if(Confirm("取消 "+s.active.Port+" 的文件传输？未完成的接收文件会被丢弃。"))receiver.AbortTransfer();
                return;
            }
            bool ready=receiver!=null && s.CanSend && !s.demoMode && s.active.Bits==8 &&
                s.active.Flow!=Handshake.XOnXOff && s.active.Flow!=Handshake.RequestToSendXOnXOff;
            var d=new ToolDialog(this,"串口文件传输",ready?s.active.Port+"    ·    "+s.active.Baud+" baud    ·    请先在设备端启动对应的接收或发送程序。":
                "需要已连接的真实串口，请设为 8 数据位并关闭软件流控。",566);
            var parts=Columns(d.Body);
            var direction=Pick(parts[0],"方向",0,"发送到设备","接收到电脑");
            var protocol=Pick(parts[1],"传输协议",2,"XMODEM  ·  128 B","XMODEM-1K","YMODEM  ·  单文件","ZMODEM  ·  单文件");
            var path=FileBox(d.Body,"本地文件","",delegate(TextBox box){
                if(direction.SelectedIndex==0)OpenPicker(d.Dialog,box,"选择要发送的文件");
                else SavePicker(d.Dialog,box,"另存为新文件");
            });
            var options=new StackPanel();d.Body.Children.Add(options);
            var length=Field(options,"预期字节数（可选）","",19);
            var checksum=Flag(options,"使用旧式校验和（默认 CRC-16）",false);
            Info(options,"XMODEM 不包含文件长度。留空将保留最后一个数据块的填充字节。");
            var note=Info(d.Body,"");
            Action refresh=delegate{
                bool sendFile=direction.SelectedIndex==0;
                options.Visibility=Show(!sendFile && protocol.SelectedIndex<2);
                note.Text=sendFile?"请确认设备已准备好接收。若是升级程序，请先核对型号及文件版本。":
                    "请指定新文件名。完整接收后才会保存，不覆盖已有文件。";
            };
            direction.SelectionChanged+=delegate{path.Clear();refresh();};
            protocol.SelectionChanged+=delegate{refresh();};refresh();
            Info(d.Body,"传输期间当前会话暂停指令输入，其他会话照常接收。二进制内容不写入文本日志，原始接收文件仍会记录。可点工具栏「停止传输」取消。");
            d.Buttons("开始传输",delegate{
                try{
                    if(string.IsNullOrWhiteSpace(path.Text))throw new FormatException("请选择本地文件。");
                    var request=new SerialTransfer{Mode=protocol.SelectedIndex,Upload=direction.SelectedIndex==0,
                        Path=Path.GetFullPath(path.Text.Trim()),Checksum=checksum.IsChecked==true};
                    string detail;
                    if(request.Upload){
                        if(!File.Exists(request.Path))throw new FileNotFoundException("没有找到要发送的文件。");
                        detail="发送到 "+s.active.Port+"    ·    "+Size(new FileInfo(request.Path).Length);
                    }else{
                        if(File.Exists(request.Path) || Directory.Exists(request.Path))throw new IOException("路径已存在，请使用新文件名。");
                        if(!Directory.Exists(Path.GetDirectoryName(request.Path)))throw new IOException("目标文件夹不存在。");
                        if(request.Mode<2 && length.Text.Trim()!=""){
                            long n;
                            if(!long.TryParse(length.Text.Trim(),NumberStyles.None,CultureInfo.InvariantCulture,out n))
                                throw new FormatException("预期字节数应为非负整数。");
                            request.Expected=n;
                        }
                        detail="从 "+s.active.Port+" 接收";
                    }
                    if(MessageBox.Show(d.Dialog,detail+"\n"+request.Path+"\n\n开始 "+protocol.Text+" 传输？","确认文件传输",
                        MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
                    if(!ready || s!=tab || s.receiver!=receiver || !s.CanSend || !receiver.Transfer(request))
                        throw new InvalidOperationException("端口已断开、繁忙或正在发送其他内容。");
                    s.terminalMessage=request.Status;UpdateStats();UpdateEnabled();d.Finish();
                }catch(Exception ex){d.Problem(ex.Message);}
            });
            d.Primary.IsEnabled=ready;d.Display(direction);
        }
        internal static byte[] DecodeHex(string text){
            if(string.IsNullOrWhiteSpace(text))throw new FormatException("请输入要发送的字节。");
            if(text.Length>32768)throw new FormatException("输入过长。");
            var parts=Regex.Split(text.Trim(),@"[\s,，]+");
            var bytes=new System.Collections.Generic.List<byte>();
            foreach(string item in parts){
                string value=item.StartsWith("0x",StringComparison.OrdinalIgnoreCase)?item.Substring(2):item;
                if(value.Length==0 || value.Length%2!=0 || !Regex.IsMatch(value,@"\A[0-9a-fA-F]+\z"))
                    throw new FormatException("每个字节需要两位十六进制数，如 7E 01 0D 0A。");
                for(int i=0;i<value.Length;i+=2)bytes.Add(byte.Parse(value.Substring(i,2),NumberStyles.HexNumber,CultureInfo.InvariantCulture));
                if(bytes.Count>4096)throw new FormatException("一次最多 4096 字节。");
            }
            return bytes.ToArray();
        }
        void SendHex(){
            var s=tab;var receiver=s.receiver;
            bool ready=!s.Remote && s.CanSend && receiver!=null;
            var d=new ToolDialog(this,"发送十六进制数据",ready?s.Caption()+"    ·    按字节发送，不自动附加行结束符。":"请先打开一个串口或模拟会话。",532);
            var text=Area(d.Body,"HEX 字节（例如 7E 01 00 FF 0D 0A）","",32768,139);
            var status=Info(d.Body,"支持连续字节、0x 前缀、空格、逗号和换行。");
            text.TextChanged+=delegate{
                try{var data=DecodeHex(text.Text);status.Text=data.Length+" 字节    "+BitConverter.ToString(data.Take(24).ToArray()).Replace('-',' ')+(data.Length>24?" …":"");}
                catch(Exception ex){status.Text=ex.Message;}
            };
            Info(d.Body,"发送成功后，在文本日志中显示 [TX] HEX 和实际字节。当前会话的「保存发送指令」设置同样适用。");
            d.Buttons(s.demoMode?"模拟发送":"确认发送",delegate{
                try{
                    var data=DecodeHex(text.Text);
                    if(!ready || s!=tab || receiver!=s.receiver || !s.CanSend || !receiver.QueueSend(data,"HEX "+BitConverter.ToString(data).Replace('-',' ')))
                        throw new InvalidOperationException("端口已断开或正在发送，请稍后再试。");
                    d.Finish();
                }catch(Exception ex){d.Problem(ex.Message);}
            });
            d.Primary.IsEnabled=ready;d.Display(text);
        }
    }
}
