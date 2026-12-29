using System;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Collections.Generic;

namespace SerialScope {
    internal sealed partial class ConsoleWindow {
        static bool UnexpectedInput(char c){
            return (char.IsControl(c) && c!='\t' && c!='\n' && c!='\r') ||
                c=='\u2028' || c=='\u2029' || (c>='\u202A' && c<='\u202E') || (c>='\u2066' && c<='\u2069');
        }
        static string PasteText(string original,int how){
            if(how==1)return original;
            if(how==2)return Regex.Replace(original.TrimEnd('\r','\n'),@"(?:\r\n?|\n)+"," ");
            return original.TrimEnd('\r','\n');
        }
        void PastePreview(SerialTab s,string text){
            if(s!=tab || !s.CanSend || s.surface==null || !s.vt)return;
            var link=s.channel;var rx=s.receiver;var screen=s.surface;
            if(text.Length>262144){Alert("粘贴文本过长，请用撰写窗分批发送。");return;}
            if(text.Any(UnexpectedInput)){
                Alert("文本包含不可见控制字符或方向控制符。请在文本编辑器中清理后粘贴。");return;
            }
            if(text.IndexOfAny(new[]{'\r','\n'})>=0){
                var d=new ToolDialog(this,"检查多行粘贴","目标    "+s.Caption()+"\n中间的换行也可能让终端立即执行命令。请先核对下面的内容。",660,720);
                var how=Pick(d.Body,"粘贴方式",0,"移除末尾换行","保留所有换行","把多行合成一行");
                var area=Area(d.Body,"可编辑的内容",text,262144,203);
                var summary=Info(d.Body,"","Accent");
                Func<string> value=()=>PasteText(area.Text,how.SelectedIndex);
                Action update=delegate{
                    string v=value();
                    int n=Regex.Matches(v,@"\r\n?|\n").Count;
                    summary.Foreground=Tone(n>0?"Warn":"Accent");
                    summary.Text=v.Length+" 个字符    ·    "+n+" 个换行"+(n>0?"    ·    粘贴时可能执行":"");
                };
                area.TextChanged+=delegate{update();};how.SelectionChanged+=delegate{update();};update();
                d.Buttons("粘贴到终端",delegate{
                    var content=value();
                    if(content.Length==0 || content.Any(UnexpectedInput)){d.Problem("内容为空或含控制字符。");return;}
                    text=content;d.Finish();
                });
                if(!d.Display())return;
            }
            if(s==tab && s.CanSend && s.surface==screen && s.channel==link && s.receiver==rx && s.vt)screen.Post("paste",text);
        }
        static string RemoteClipboardText(string encoded){
            // Only a bounded inbound UTF-8 text is accepted. There is no remote read operation.
            if(string.IsNullOrEmpty(encoded) || encoded.Length>43692 || encoded=="?")return null;
            try{
                var bytes=Convert.FromBase64String(encoded);
                if(bytes.Length==0 || bytes.Length>32768)return null;
                string text=new UTF8Encoding(false,true).GetString(bytes);
                return text.Any(UnexpectedInput)?null:text;
            }catch(FormatException){return null;}catch(DecoderFallbackException){return null;}
        }
        const string clipNotice="收到终端复制请求，右键可预览。";
        void OfferClipboard(SerialTab s,string encoded){
            if(!preferences.ReviewOsc || !s.CanSend || s.clipOffer!=null || s!=tab || !s.vt)return;
            var text=RemoteClipboardText(encoded);
            if(text==null)return;
            s.clipOffer=text;s.terminalMessage=clipNotice;UpdateStats();
        }
        static void DiscardClipboard(SerialTab s){
            s.clipOffer=null;
            if(s.terminalMessage==clipNotice)s.terminalMessage="";
        }
        void ReviewClipboard(SerialTab s){
            if(!preferences.ReviewOsc || s.clipOffer==null || s!=tab)return;
            string text=s.clipOffer;DiscardClipboard(s);UpdateStats();
            var d=new ToolDialog(this,"终端请求复制内容","来源    "+s.Caption()+"\n确认后才会替换 Windows 剪贴板。关闭窗口可丢弃这条请求。",612,560);
            var area=Area(d.Body,"预览    ·    "+text.Length+" 个字符",text,32768,216);area.IsReadOnly=true;
            d.Buttons("复制到剪贴板",delegate{
                try{Clipboard.SetText(text);d.Finish();}catch(Exception ex){d.Problem(ex.Message);}
            });
            d.Display();
        }

        static readonly string[] bindingNames=Enumerable.Range(1,9).Select(x=>"Alt+"+x)
            .Concat(Enumerable.Range(1,9).Select(x=>"Ctrl+Alt+"+x))
            .Concat(new[]{"F2","F4","F7","F8","F9","F10","F12","Shift+F2","Shift+F4","Shift+F7","Shift+F8","Shift+F9","Shift+F10","Shift+F12"}).ToArray();
        static bool ValidKeys(string[] keys){
            return keys!=null && keys.Length==9 && keys.Distinct().Count()==9 && keys.All(x=>bindingNames.Contains(x));
        }
        int MappedKey(Key key,ModifierKeys mods){
            string name=null;
            if(key>=Key.D1 && key<=Key.D9 && (mods==ModifierKeys.Alt || mods==(ModifierKeys.Control|ModifierKeys.Alt)))
                name=(mods==ModifierKeys.Alt?"Alt+":"Ctrl+Alt+")+(1+(int)key-(int)Key.D1);
            else if(key>=Key.F1 && key<=Key.F12 && (mods==ModifierKeys.None || mods==ModifierKeys.Shift))
                name=(mods==ModifierKeys.Shift?"Shift+":"")+key;
            return name==null?-1:Array.IndexOf(preferences.Keys,name);
        }
        string[] TerminalBindings(){
            return preferences.Keys.Select((name,i)=>string.IsNullOrEmpty(preferences.Shortcuts[i])?"":name).ToArray();
        }
    }
}
