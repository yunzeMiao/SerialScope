using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Runtime.Serialization.Json;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace SerialScope {
    public sealed class WorkspaceSet {
        public string Name;
        public int Layout,Active,Compare;
        public bool HideCommands,HideSessions;
        public List<SessionProfile> Profiles;
        public bool Valid(){
            return !string.IsNullOrWhiteSpace(Name) && Name.Length<=48 && !Name.Any(char.IsControl) &&
                Profiles!=null && Profiles.Count>0 && Profiles.Count<=100 && Profiles.All(p=>p!=null && p.Valid()) &&
                Active>=0 && Active<Profiles.Count && Compare>=-1 && Compare<Profiles.Count && Layout>=0 && Layout<4;
        }
        public override string ToString(){
            return Name+"    ·    "+Profiles.Count+" 个标签    ·    "+new[]{"单窗","左右","上下","四窗"}[Layout];
        }
    }
    internal sealed partial class ConsoleWindow {
        string WorkspacePath {get{return Path.Combine(home,"workspaces.json");}}
        static bool Restorable(SerialTab s){
            return s.offline==null && !s.demoMode && !s.closing && s.profile.Valid();
        }
        WorkspaceSet SnapshotSet(string name){
            SaveCurrentView();
            var items=tabs.Where(Restorable).ToArray();
            if(items.Length==0)throw new InvalidOperationException("请先选择 COM 端口或新建一个有效连接。");
            if(items.Length>100)throw new InvalidOperationException("一个工作区最多保存 100 个标签。");
            var bundle=new WorkspaceSet{Name=name.Trim(),Layout=items.Length>1?layout:0,Active=Math.Max(0,Array.IndexOf(items,tab)),
                Compare=Array.IndexOf(items,preferred),HideCommands=commandsHidden,HideSessions=sessionPaneHidden,
                Profiles=items.Select(x=>x.profile.Copy()).ToList()};
            if(!bundle.Valid())throw new FormatException("请输入工作区名称。");
            return bundle;
        }
        List<WorkspaceSet> ReadSets(){
            if(!File.Exists(WorkspacePath))return new List<WorkspaceSet>();
            using(var file=File.OpenRead(WorkspacePath)){
                if(file.Length>4194304)throw new InvalidDataException("工作区配置过大。");
                var list=(List<WorkspaceSet>)new DataContractJsonSerializer(typeof(List<WorkspaceSet>)).ReadObject(file);
                if(list==null || list.Count>60 || list.Any(x=>x==null || !x.Valid()))throw new InvalidDataException("工作区配置格式有误，已保留原文件。");
                return list;
            }
        }
        void WriteSets(List<WorkspaceSet> items){
            if(items.Count>60)throw new InvalidOperationException("最多可保存 60 个工作区。");
            Directory.CreateDirectory(home);
            string tmp=WorkspacePath+"."+Guid.NewGuid().ToString("N")+".tmp";
            try{
                using(var f=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                    new DataContractJsonSerializer(typeof(List<WorkspaceSet>)).WriteObject(f,items);
                    if(f.Length>4194304)throw new IOException("工作区配置超过 4 MiB，请减少会话数量。");
                }
                if(File.Exists(WorkspacePath))File.Replace(tmp,WorkspacePath,null);else File.Move(tmp,WorkspacePath);
            }finally{try{if(File.Exists(tmp))File.Delete(tmp);}catch(IOException){}}
        }
        readonly List<SerialTab> restoredOrder=new List<SerialTab>();
        void RestoreSet(WorkspaceSet set){
            if(!CanChangeTab() || !set.Valid())return;
            SaveCurrentView();
            var json=new JavaScriptSerializer();
            var ordered=new List<SerialTab>();
            foreach(var profile in set.Profiles){
                string match=json.Serialize(profile);
                var found=tabs.FirstOrDefault(x=>!ordered.Contains(x) && Restorable(x) && json.Serialize(x.profile)==match);
                if(found==null){
                    found=TabFor(profile.Copy());
                    found.savedAs=saved.FirstOrDefault(p=>json.Serialize(p)==match);
                    tabs.Add(found);
                }
                ordered.Add(found);
            }
            if(tabs.Count==ordered.Count+1 && !ordered.Contains(tab) && !tab.Running && !tab.Remote && !tab.unsaved &&
                tab.offline==null && tab.all.Count==0 && tab.tail==null && tab.savedAs==null && string.IsNullOrEmpty(tab.profile.Port) &&
                tab.history.Count==0 && input.Text=="" && Search.Text=="" && tab.surface==null)tabs.Remove(tab);
            var rest=tabs.Where(s=>!ordered.Contains(s)).ToArray();
            tabs.Clear();tabs.AddRange(ordered);tabs.AddRange(rest);
            restoredOrder.Clear();restoredOrder.AddRange(ordered);
            SelectTab(ordered[set.Active]);
            sessionSearch.Clear();sessionPaneHidden=set.HideSessions;
            preferred=set.Compare<0?null:ordered[set.Compare];
            ChooseLayout(set.Layout);HideCommands(set.HideCommands);
            ResizeWorkspace();RenderSessions();UpdateEnabled();UpdateStats();
        }
        void WorkspaceSets(){
            if(!CanChangeTab())return;
            SaveCurrentView();
            List<WorkspaceSet> data;
            try{data=ReadSets();}catch(Exception ex){Alert(ex.Message);return;}
            var d=new ToolDialog(this,"会话工作区","按任务保存标签组合和分屏方式。恢复时复用相同的标签，保留其他连接，新标签不会自动连接或发送。",650,780);
            var list=ResultList(d,144);list.FontFamily=window.FontFamily;
            var detail=Info(d.Body,"");detail.MaxHeight=98;
            list.SelectionChanged+=delegate{
                var w=list.SelectedItem as WorkspaceSet;
                detail.Text=w==null?"还没有工作区。打开常用会话后，在下方保存组合。":
                    string.Join("     ",w.Profiles.Take(10).Select(x=>(x.Target==null?"串口":x.Target.Kind)+"  "+x.Label()))+(w.Profiles.Count>10?"  …":"");
            };
            Action refresh=delegate{list.ItemsSource=data.ToArray();list.SelectedIndex=data.Count==0?-1:0;};
            refresh();if(data.Count==0)detail.Text="还没有工作区。打开常用会话后，在下方保存组合。";
            Section(d.Body,"保存当前组合");
            var name=Field(d.Body,"工作区名称","",48);
            var current=tabs.Where(Restorable).ToArray();
            Info(d.Body,"可保存 "+current.Length+" 个会话    "+string.Join("  /  ",current.Take(5).Select(x=>x.Caption()))+
                (current.Length>5?"  …":"")+"\n仅保存连接参数和布局。跳过模拟会话、空白标签、文件浏览和单次 SCP 任务。");
            var store=ToolButton("保存当前组合",delegate{
                try{
                    var snap=SnapshotSet(name.Text);
                    var list2=data.Where(x=>!x.Name.Equals(snap.Name,StringComparison.OrdinalIgnoreCase)).ToList();
                    if(list2.Count<data.Count && MessageBox.Show(d.Dialog,"替换同名工作区？","保存工作区",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
                    list2.Insert(0,snap);WriteSets(list2);data=list2;refresh();name.Clear();d.Problem("");
                }catch(Exception ex){d.Problem(ex.Message);}
            });
            store.HorizontalAlignment=HorizontalAlignment.Left;store.Margin=new Thickness(0,7,0,0);d.Body.Children.Add(store);
            d.Act("删除所选",delegate{
                var w=list.SelectedItem as WorkspaceSet;if(w==null)return;
                if(MessageBox.Show(d.Dialog,"移除「"+w.Name+"」？已保存的会话和当前窗口不受影响。","移除工作区",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
                try{var list2=data.Where(x=>x!=w).ToList();WriteSets(list2);data=list2;refresh();d.Problem("");}
                catch(Exception ex){d.Problem(ex.Message);}
            });
            list.MouseDoubleClick+=delegate{if(list.SelectedItem!=null)d.Finish();};
            d.Buttons("恢复工作区",delegate{if(list.SelectedItem==null)d.Problem("请选择已保存的工作区。");else d.Finish();});
            if(d.Display(data.Count==0?(Control)name:list))RestoreSet((WorkspaceSet)list.SelectedItem);
        }
    }
}
