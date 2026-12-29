using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Web.Script.Serialization;

namespace SerialScope {
    public sealed class TerminalLook {
        public string Background,Foreground,Cursor,Selection;
        public static TerminalLook Default(bool dark){
            if(dark)return new TerminalLook{Background="#0C1420",Foreground="#D6E2F0",Cursor="#57DFBE",Selection="#25465F"};
            return new TerminalLook{Background="#FFFFFF",Foreground="#213854",Cursor="#00796D",Selection="#BCDCEB"};
        }
        public bool Valid(){
            return new[]{Background,Foreground,Cursor,Selection}.All(x=>Regex.IsMatch(x??"",@"\A#[0-9a-fA-F]{6}\z")) &&
                !string.Equals(Background,Foreground,StringComparison.OrdinalIgnoreCase);
        }
    }
    internal sealed partial class ConsoleWindow {
        static readonly string[] cjkFonts={"Microsoft YaHei UI","Microsoft YaHei","SimSun","DengXian","SimHei","NSimSun"};
        TerminalLook ActiveLook(){
            var c=dark?preferences.DarkColors:preferences.LightColors;
            return c!=null && c.Valid()?c:TerminalLook.Default(dark);
        }
        void ColorSettings(Window parent){
            var d=new ToolDialog(this,"交互终端配色    ·    "+(dark?"深色":"浅色"),"两种模式分别保存。颜色使用 #RRGGBB，也可以点色块选择。",552,785,parent);
            var fields=new List<TextBox>();var buttons=new List<Button>();
            var preview=new Border{Padding=new Thickness(16,12,16,12),CornerRadius=new CornerRadius(7),Margin=new Thickness(0,13,0,0)};
            var console=new StackPanel();preview.Child=console;d.Body.Children.Add(preview);
            var main=Info(console,"dev@board  $  status","Text");
            var sample=Info(console,"[INFO]  串口已就绪   921600  8N1","Text");
            var cursor=Info(console,"❯  ▌","Text");
            foreach(var block in new[]{main,sample,cursor}){
                block.FontFamily=Log.FontFamily;block.FontSize=15;block.Margin=new Thickness(0,2,0,2);block.HorizontalAlignment=HorizontalAlignment.Left;
            }
            var line1=Columns(d.Body);var line2=Columns(d.Body);
            var slots=new[]{line1[0],line1[1],line2[0],line2[1]};
            string[] labels={"背景","正文","光标","所选内容背景"};
            for(int i=0;i<4;i++){
                var box=FileBox(slots[i],labels[i],"",b=>{
                    using(var choice=new System.Windows.Forms.ColorDialog{FullOpen=true}){
                        if(Regex.IsMatch(b.Text,@"\A#[0-9a-fA-F]{6}\z"))choice.Color=System.Drawing.ColorTranslator.FromHtml(b.Text);
                        if(choice.ShowDialog(new Owner(d.Dialog))==System.Windows.Forms.DialogResult.OK)
                            b.Text="#"+choice.Color.R.ToString("X2")+choice.Color.G.ToString("X2")+choice.Color.B.ToString("X2");
                    }
                });
                var pick=(Button)((DockPanel)box.Parent).Children[0];pick.Content="";pick.Width=42;pick.ToolTip="选择"+labels[i];
                fields.Add(box);buttons.Add(pick);
            }
            Func<TerminalLook> get=()=>new TerminalLook{Background=fields[0].Text.Trim(),Foreground=fields[1].Text.Trim(),Cursor=fields[2].Text.Trim(),Selection=fields[3].Text.Trim()};
            Action repaint=delegate{
                var look=get();if(!look.Valid())return;
                preview.Background=Brush(look.Background);main.Foreground=sample.Foreground=Brush(look.Foreground);
                cursor.Foreground=Brush(look.Cursor);sample.Background=Brush(look.Selection);
                for(int i=0;i<4;i++)buttons[i].Background=Brush(fields[i].Text.Trim());
            };
            foreach(var item in fields)item.TextChanged+=delegate{repaint();};
            Action<TerminalLook> load=delegate(TerminalLook c){
                if(c==null || !c.Valid())throw new FormatException("颜色格式无效，或正文和背景相同。");
                fields[0].Text=c.Background;fields[1].Text=c.Foreground;fields[2].Text=c.Cursor;fields[3].Text=c.Selection;repaint();
            };
            load(ActiveLook());
            var bar=Row(d.Body);
            bar.Children.Add(ToolButton("恢复默认",()=>load(TerminalLook.Default(dark))));
            bar.Children.Add(ToolButton("导入配色…",delegate{
                var file=new Microsoft.Win32.OpenFileDialog{Filter="配色方案|*.json"};
                if(file.ShowDialog(d.Dialog)!=true)return;
                try{
                    if(new FileInfo(file.FileName).Length>8192)throw new IOException("配色文件过大。");
                    load(new JavaScriptSerializer().Deserialize<TerminalLook>(File.ReadAllText(file.FileName,Encoding.UTF8)));d.Problem("");
                }catch(Exception ex){d.Problem(ex.Message);}
            }));
            bar.Children.Add(ToolButton("导出配色…",delegate{
                var file=new Microsoft.Win32.SaveFileDialog{Filter="配色方案|*.json",FileName=dark?"night.json":"day.json"};
                if(!get().Valid()){d.Problem("请检查颜色值。");return;}
                if(file.ShowDialog(d.Dialog)!=true)return;
                try{File.WriteAllText(file.FileName,new JavaScriptSerializer().Serialize(get()),new UTF8Encoding(false));d.Problem("");}
                catch(Exception ex){d.Problem(ex.Message);}
            }));
            d.Buttons("应用配色",delegate{
                var look=get();
                if(!look.Valid()){d.Problem("请检查颜色值，正文和背景应使用不同的颜色。");return;}
                if(dark)preferences.DarkColors=look;else preferences.LightColors=look;
                foreach(var s in tabs)ApplyTerminalTheme(s);
                SaveTools();d.Finish();
            });
            d.Display();
        }
    }
}
