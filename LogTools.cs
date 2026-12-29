using System;
using System.Linq;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Controls;
using System.Threading;
using System.Threading.Tasks;
using System.Text.RegularExpressions;
using System.Collections.Generic;
using WinForms=System.Windows.Forms;
namespace SerialScope {
    internal sealed partial class ConsoleWindow {
        TextPattern findPattern;
        WinForms.NotifyIcon tray;
        static readonly string[] colorRoles={"Accent","Warn","Danger","Sky","Violet","Hint"};
        void PreparePattern(){
            findPattern=query.Length>0?new TextPattern(query,tab.regex,tab.matchCase,tab.wholeWord):null;
            var b=Get<Button>("FindMore");
            b.Foreground=Tone(tab.regex || tab.matchCase || tab.wholeWord?"Accent":"Muted");
            b.Background=tab.regex || tab.matchCase || tab.wholeWord?Tone("Chip"):Brush("Transparent");
        }
        void LogMenu(ContextMenu m){
            m.Items.Add(ActionItem("添加 / 取消书签",Bookmark,"\uE8A4","Ctrl+B"));
            m.Items.Add(ActionItem("查看书签",Bookmarks,"","Ctrl+Shift+B"));
            m.Items.Add(ActionItem("按所选行新建高亮",delegate{
                var r=Log.SelectedItem as LogRow;
                RulesDialog(r==null?"":r.Message.Substring(0,Math.Min(128,r.Message.Length)));
            }));
            m.Items.Add(ActionItem("在编辑器中打开副本…",EditorCopy));
            m.Items.Add(ActionItem("复制正文（不带时间）",delegate{
                try{if(Log.SelectedItems.Count>0)Clipboard.SetText(string.Join(Environment.NewLine,Log.SelectedItems.Cast<LogRow>().OrderBy(r=>r.Number).Select(r=>r.Message)));}
                catch(Exception e){Alert(e.Message);}
            }));
            AddLine(m);
        }
        void FindMenu(){
            var m=Popup(Get<Button>("FindMore"));
            Action reset=delegate{
                PreparePattern();ApplySearch();Search.Focus();
            };
            var cs=ActionItem("区分大小写",delegate{tab.matchCase=!tab.matchCase;reset();});cs.IsChecked=tab.matchCase;m.Items.Add(cs);
            var words=ActionItem("整词匹配",delegate{tab.wholeWord=!tab.wholeWord;reset();});words.IsChecked=tab.wholeWord;m.Items.Add(words);
            var rx=ActionItem("正则表达式",delegate{tab.regex=!tab.regex;reset();},"","",!tab.vt);rx.IsChecked=tab.regex&&!tab.vt;m.Items.Add(rx);
            if(tab.vt)m.Items.Add(ActionItem("切至文本日志使用正则",ToggleTerminal));
            AddLine(m);
            m.Items.Add(ActionItem("高亮与提醒…",RulesDialog));
            m.Items.Add(ActionItem("书签…",Bookmarks));
            if(tab.offline!=null)m.Items.Add(ActionItem("跨页搜索…",SearchAll,"","Ctrl+Shift+F"));
            MenuOpen(m);
        }
        void Bookmark(){
            var r=Log.SelectedItem as LogRow;
            if(r==null && visible.Count>0)r=visible.Last();
            if(r==null)return;
            var old=tab.bookmarks.FirstOrDefault(x=>x.Page==tab.page && x.Line.Number==r.Number);
            if(old==null){AddBookmark(tab,r);tab.alertText="已标记第 "+r.Number+" 行    ·    Ctrl+Shift+B 查看书签";}
            else{tab.bookmarks.Remove(old);tab.alertText="已取消第 "+r.Number+" 行的书签";}
            UpdateStats();
        }
        static void AddBookmark(SerialTab s,LogRow r){
            if(s.bookmarks.Count>=1000)s.bookmarks.RemoveAt(0);
            s.bookmarks.Add(new Mark{Line=r,Page=s.page});
        }
        void JumpToRow(int index){
            var r=visible.FirstOrDefault(x=>x.Number==index);
            if(r==null){Alert("这一行已超出当前缓存，可从自动保存文件打开。");return;}
            Follow.IsChecked=false;Log.SelectedItem=r;Log.ScrollIntoView(r);
        }
        void Visit(Mark result){
            if(tab.vt)ToggleTerminal();
            if(tab.snapshot!=null)TogglePause();
            Search.Clear();Only.IsChecked=false;ApplySearch();
            if(tab.offline!=null && result.Page!=tab.page){
                tab.navigateRow=(int)result.Line.Number;ReadLog(tab.offline.Path,result.Page);
            }else JumpToRow((int)result.Line.Number);
        }
        ListBox ResultList(ToolDialog d,double h){
            var list=new ListBox{HorizontalContentAlignment=HorizontalAlignment.Stretch,Height=h,Foreground=Tone("Text"),Background=Tone("Surface"),
                FontFamily=Log.FontFamily,FontSize=14,BorderBrush=Tone("Edge"),ItemContainerStyle=Log.ItemContainerStyle,Margin=new Thickness(0,8,0,0)};
            ScrollViewer.SetHorizontalScrollBarVisibility(list,ScrollBarVisibility.Auto);
            d.Body.Children.Add(list);return list;
        }
        void Bookmarks(){
            var d=new ToolDialog(this,"书签   ·   "+tab.Caption(),"双击跳转，最近 1000 个书签保存在当前会话内。",760);
            var results=ResultList(d,295);results.ItemsSource=tab.bookmarks.ToArray();results.SelectedIndex=0;
            if(results.Items.Count==0)d.Problem("尚无书签。选中一行后按 Ctrl+B，也可以设置关键词自动标记。");
            d.Act("删除所选",delegate{
                var r=results.SelectedItem as Mark;if(r==null)return;
                tab.bookmarks.Remove(r);results.ItemsSource=tab.bookmarks.ToArray();results.SelectedIndex=0;
            });
            d.Act("复制",delegate{
                if(results.SelectedItem!=null)try{Clipboard.SetText(((Mark)results.SelectedItem).Line.ToText(true));}catch(Exception ex){d.Problem(ex.Message);}
            });
            d.Act("跳转",delegate{if(results.SelectedItem!=null)d.Finish();},true);
            results.MouseDoubleClick+=delegate{if(results.SelectedItem!=null)d.Finish();};
            if(d.Display() && results.SelectedItem!=null)Visit((Mark)results.SelectedItem);
        }
        static List<Mark> SearchPages(LogFile file,TextPattern pat,CancellationToken token){
            var all=new List<Mark>();
            for(int i=0;i<file.PageCount;i++){
                token.ThrowIfCancellationRequested();
                foreach(var row in file.ReadPage(i,token)){
                    if((row.Number&255)==0)token.ThrowIfCancellationRequested();
                    if(pat.IsMatch(row.Message))all.Add(new Mark{Line=row,Page=i});
                    if(pat.Error!=null)throw new InvalidDataException(pat.Error);
                    if(all.Count>=3000)return all;
                }
            }
            return all;
        }
        void SearchAll(){
            if(tab.offline==null || busy)return;
            var file=tab.offline;
            var d=new ToolDialog(this,"搜索整个日志","扫描全部 "+file.PageCount+" 页，最多列出前 3000 行。双击结果跳到对应页。",780);
            var text=Field(d.Body,"关键词或正则表达式",Search.Text,256);
            var flags=Row(d.Body);
            var exact=Flag(flags,"区分大小写",tab.matchCase);var word=Flag(flags,"整词",tab.wholeWord);var regex=Flag(flags,"正则表达式",tab.regex);
            var result=ResultList(d,278);var status=Info(d.Body,"");
            var cancel=new CancellationTokenSource();
            d.Dialog.Closed+=delegate{cancel.Cancel();};
            d.Act("关闭",()=>d.Dialog.Close());
            var jump=d.Act("跳转",delegate{if(result.SelectedItem!=null)d.Finish();});
            result.MouseDoubleClick+=delegate{if(result.SelectedItem!=null)d.Finish();};
            var start=d.Act("搜索",null,true);start.IsDefault=true;
            start.Click+=async delegate{
                if(text.Text.Length==0)return;
                var pat=new TextPattern(text.Text,regex.IsChecked==true,exact.IsChecked==true,word.IsChecked==true);
                if(pat.Error!=null){d.Problem(pat.Error);return;}
                var token=cancel.Token;
                start.IsEnabled=false;jump.IsEnabled=false;d.Problem("");status.Text="扫描中…";result.ItemsSource=null;
                try{
                    var found=await Task.Run(()=>SearchPages(file,pat,token));
                    if(token.IsCancellationRequested)return;
                    result.ItemsSource=found;result.SelectedIndex=0;
                    status.Text=(found.Count==3000?"仅显示前 ":"找到 ")+found.Count+" 条结果";
                }catch(OperationCanceledException){}catch(Exception e){d.Problem(e.Message);}
                finally{start.IsEnabled=jump.IsEnabled=true;}
            };
            if(d.Display(text) && result.SelectedItem!=null)Visit((Mark)result.SelectedItem);
        }
        void RulesDialog(){RulesDialog("");}
        void RulesDialog(string seed){
            var d=new ToolDialog(this,"高亮与提醒","按顺序匹配文本日志，第一条匹配规则决定行色。提醒与自动书签只作用于新收到的行，发送记录保留独立颜色。",644);
            var list=ResultList(d,156);
            var working=preferences.Highlights.Where(x=>x!=null).ToList();
            Action refresh=delegate{
                list.Items.Clear();
                foreach(var spec in working){
                    var rule=new HighlightRule(spec);
                    list.Items.Add(new ListBoxItem{Content=spec.Text+(spec.Regex?"   .*":"")+(spec.Alarm?"   ·  提醒":"")+(spec.Mark?"   ·  书签":""),Foreground=rule.Custom??Tone(rule.Key),Tag=spec});
                }
            };refresh();
            var q=Field(d.Body,"关键词",seed,256);
            var cols=Columns(d.Body);
            var color=Pick(cols[0],"行颜色",0,"青绿","琥珀","红色","蓝色","紫色","灰色");
            var custom=Field(cols[1],"自定义色值（可选）","",7);custom.ToolTip="#RRGGBB";
            var flags=Row(d.Body);
            var regex=Flag(flags,"正则",false);var exact=Flag(flags,"区分大小写",false);
            var alarm=Flag(flags,"提醒",false);var book=Flag(flags,"自动标记",false);
            list.SelectionChanged+=delegate{
                int i=list.SelectedIndex;if(i<0 || i>=working.Count)return;
                var spec=working[i];q.Text=spec.Text;regex.IsChecked=spec.Regex;exact.IsChecked=spec.MatchCase;
                alarm.IsChecked=spec.Alarm;book.IsChecked=spec.Mark;
                int index=Array.IndexOf(colorRoles,spec.Color);
                color.SelectedIndex=Math.Max(0,index);custom.Text=index<0?spec.Color:"";
            };
            Func<bool,bool> set=replace=>{
                int index=list.SelectedIndex;if(index<0)replace=false;
                if(!replace && working.Count>=50){d.Problem("最多 50 条规则。");return false;}
                if(q.Text.Length==0){d.Problem("请输入关键词。");return false;}
                if(custom.Text!="" && !Regex.IsMatch(custom.Text,@"\A#[0-9a-fA-F]{6}\z")){d.Problem("自定义颜色格式为 #RRGGBB。");return false;}
                var item=new RuleSpec{Text=q.Text,Color=custom.Text.Length>0?custom.Text:colorRoles[color.SelectedIndex],Regex=regex.IsChecked==true,MatchCase=exact.IsChecked==true,Alarm=alarm.IsChecked==true,Mark=book.IsChecked==true};
                var check=new HighlightRule(item);
                if(check.Pattern.Error!=null){d.Problem(check.Pattern.Error);return false;}
                if(replace)working[index]=item;else working.Add(item);
                refresh();d.Problem("");q.Clear();return true;
            };
            var row=Row(d.Body);
            row.Children.Add(ToolButton("＋ 添加",()=>set(false)));
            row.Children.Add(ToolButton("更新所选",()=>set(true)));
            row.Children.Add(ToolButton("上移",delegate{int i=list.SelectedIndex;if(i>0){var r=working[i];working.RemoveAt(i);working.Insert(i-1,r);refresh();list.SelectedIndex=i-1;}}));
            row.Children.Add(ToolButton("移除",delegate{int i=list.SelectedIndex;if(i>=0){working.RemoveAt(i);refresh();q.Clear();}}));
            Info(d.Body,"提醒会标亮后台标签。声音和系统通知可在「工具 → 终端外观与响铃」启用。");
            d.Buttons("保存",delegate{
                if(q.Text.Length>0 && !set(list.SelectedIndex>=0))return;
                preferences.Highlights=working;rules.Clear();rules.AddRange(working.Select(x=>new HighlightRule(x)));
                SaveTools();SetAppearance();RebuildTiles();d.Finish();
            });
            d.Display(q);
        }
        void CheckRules(SerialTab s,History rows){
            if(rules.Count==0 || rows.Count==0)return;
            bool alarmed=false;
            foreach(var r in rows){
                if(r.IsTransmission)continue;
                bool marked=false;
                foreach(var rule in rules){
                    if(!(rule.Value.Alarm||rule.Value.Mark) || !rule.Pattern.IsMatch(r.Message))continue;
                    if(rule.Value.Mark && !marked){AddBookmark(s,r);marked=true;}
                    if(rule.Value.Alarm && !alarmed){alarmed=true;Signal(s,"命中关键词   "+rule.Value.Text);}
                }
            }
        }
        void Signal(SerialTab s,string info){
            var now=DateTime.UtcNow;
            if((now-s.lastSignal).TotalSeconds<3 || exiting)return;
            s.lastSignal=now;s.alertText=info;
            if(s!=tab && !s.unread){s.unread=true;RenderSessions();}
            if(s==tab)UpdateStats();
            if(preferences.Bell)System.Media.SystemSounds.Asterisk.Play();
            if(preferences.Notify && (!window.IsActive || window.WindowState==WindowState.Minimized)){
                try{
                    if(tray==null){
                        tray=new WinForms.NotifyIcon{Icon=System.Drawing.SystemIcons.Information,Text="SerialScope"};
                        tray.BalloonTipClicked+=delegate{window.WindowState=WindowState.Normal;window.Activate();};
                    }
                    tray.Visible=true;tray.ShowBalloonTip(3000,"SerialScope",s.Caption()+" 有新提醒",WinForms.ToolTipIcon.Info);
                }catch(Exception){}
            }
        }
    }
}
