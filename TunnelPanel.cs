using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace SerialScope {
    internal sealed partial class ConsoleWindow {
        void TunnelPanel(){
            var d=new ToolDialog(this,"SSH 端口转发","列出当前标签中设置的转发规则和进程状态。系统配置文件内定义的规则不在此列。请通过实际服务核对连通性。",760,778);
            var list=ResultList(d,251);list.FontFamily=window.FontFamily;
            var note=Info(d.Body,"");
            Action load=delegate{
                list.Items.Clear();
                foreach(var s in tabs.Where(t=>t.Remote && (t.profile.Target.Kind=="隧道" || t.profile.Target.Kind=="SSH"))){
                    var e=s.profile.Target;
                    var config=e.Rules();
                    for(int i=0;i<config.Count;i+=2){
                        string kind=config[i]=="-L"?"本地":config[i]=="-R"?"远端":"动态";
                        var state=s.Running?s.waiting?"准备中":s.stopping?"停止中":"进程运行中":"未运行";
                        string title=kind+"    "+config[i+1]+"     ·     "+s.Caption()+"     ·     "+state;
                        list.Items.Add(new ListBoxItem{Tag=s,Content=title,Foreground=Tone(s.Running?"Accent":"Text"),ToolTip=title});
                    }
                }
                if(list.Items.Count>0)list.SelectedIndex=0;
                note.Text=list.Items.Count==0?"暂无转发。可在已打开的 SSH 标签上独立新建转发。":"共 "+list.Items.Count+" 条。断开独立转发会结束该标签的全部规则。";
            };
            load();
            Info(d.Body,"独立转发会另开标签并在终端中验证身份，不修改正在运行的 Shell。要修改和 Shell 绑定的规则，请在原会话断开后编辑其高级选项。");
            var row=Row(d.Body);
            Func<SerialTab> current=()=>list.SelectedItem==null?null:(SerialTab)((ListBoxItem)list.SelectedItem).Tag;
            Endpoint edit=null;SerialTab focus=null;
            row.Children.Add(ToolButton("刷新",load));
            row.Children.Add(ToolButton("复制配置…",delegate{
                var s=current();if(s==null)return;
                edit=s.profile.Target.Copy();edit.Kind="隧道";edit.X11=false;d.Finish();
            }));
            row.Children.Add(ToolButton("断开独立转发",delegate{
                var s=current();if(s==null)return;
                if(s.profile.Target.Kind!="隧道" || !s.Running){d.Problem("请选择正在运行的独立转发标签。");return;}
                if(MessageBox.Show(d.Dialog,"确定断开「"+s.Caption()+"」的全部独立转发？","停止转发",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
                StopSession(s);load();
            }));
            d.Act("关闭",()=>d.Dialog.Close());
            Action go=delegate{focus=current();if(focus!=null)d.Finish();};
            d.Act("前往标签",go);
            list.MouseDoubleClick+=delegate{go();};
            d.Act("新建独立转发…",delegate{
                edit=tab.Remote && tab.profile.Target.IsSecureShell?tab.profile.Target.Copy():new Endpoint();
                edit.Kind="隧道";edit.Forward="";edit.X11=false;d.Finish();
            },true);
            if(d.Display()){
                if(edit!=null)ConnectionDialog(edit);
                else if(focus!=null)SelectTab(focus);
            }
        }
    }
}
