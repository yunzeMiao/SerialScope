using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace SerialScope
{
    internal sealed partial class ConsoleWindow
    {
        CommandNode clipboardNode;
        TreeViewItem cutView;
        bool moving;

        void SetupCommandMenu(){
            tree.ContextMenu=new ContextMenu{FontFamily=window.FontFamily,FontSize=13,MinWidth=202,Padding=new Thickness(3,4,3,4)};
            tree.ContextMenuOpening+=delegate(object sender,ContextMenuEventArgs e){
                CancelCommandClick();
                if(e.CursorLeft>=0){
                    var hit=ItemAt(e.OriginalSource);
                    if(hit==null){e.Handled=true;return;}
                    hit.IsSelected=true;
                }
                BuildCommandMenu();
            };
            tree.PreviewKeyDown+=delegate(object sender,KeyEventArgs e){
                if(e.Key==Key.Escape && moving){ClearCommandClipboard();e.Handled=true;return;}
                if(Keyboard.Modifiers!=ModifierKeys.Control)return;
                switch(e.Key){
                    case Key.X: StoreNode(true);break;
                    case Key.C: StoreNode(false);break;
                    case Key.V: PasteNode();break;
                    case Key.R: RefreshTree();break;
                    default:return;
                }
                e.Handled=true;
            };
        }
        MenuItem ActionItem(string title,Action action,string glyph="",string shortcut="",bool enabled=true){
            var item=new MenuItem{Header=title,InputGestureText=shortcut,MinHeight=30,IsEnabled=enabled,VerticalContentAlignment=VerticalAlignment.Center};
            if(glyph.Length>0)item.Icon=new TextBlock{
                Text=glyph,FontFamily=new FontFamily("Segoe MDL2 Assets"),FontSize=14,Foreground=Tone("Accent"),
                HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center
            };
            if(action!=null)item.Click+=delegate{action();};
            return item;
        }
        void BuildCommandMenu(){
            var node=selected;
            bool editable=node!=null && node!=root;
            bool leaf=editable && node.Children==null;
            var items=tree.ContextMenu.Items;
            items.Clear();
            if(leaf){
                var execute=ActionItem("执行(_X)",null,"\uE768");
                execute.Items.Add(ActionItem(tab.demoMode?"模拟发送":tab.Remote?"发送到当前终端":"发送到当前串口",delegate{SendCommand(node);},"","双击",send.IsEnabled));
                execute.Items.Add(ActionItem("填入命令窗",delegate{Fill(node);},"","Enter"));
                execute.Items.Add(ActionItem("指定会话或同步发送…",()=>ComposeDialog(node.Text,Array.IndexOf(Library.endings,node.Ending))));
                items.Add(execute);
                items.Add(new Separator());
            }
            if(editable && !leaf && node.Children.Count>0){
                items.Add(ActionItem("预览分组调试步骤…",delegate{
                    var cmds=CommandPaths(node,"").Select(x=>x.Item2).ToArray();
                    string blocks=string.Join("\r\n",cmds.Select(cmd=>"EOL "+SequenceStep.Eols[Math.Max(0,Array.IndexOf(Library.endings,cmd.Ending))]+"\r\nSEND "+cmd.Text));
                    if(blocks.Length>262144 || cmds.Length>2000){Alert("分组过大，请选择较小的子分组。");return;}
                    string draft=scriptDraft;
                    try{scriptDraft=blocks;SequenceDialog();}
                    finally{scriptDraft=draft;}
                },"","",batchStop==null));
            }
            var create=ActionItem("新建(_N)",null,"\uE710");
            create.Items.Add(ActionItem("命令",delegate{EditNode(false,false,false);}));
            create.Items.Add(ActionItem("分组",delegate{EditNode(true,false,false);}));
            items.Add(create);
            items.Add(ActionItem("编辑(_E)",delegate{if(selected==node)EditNode(node.Children!=null,true,false);},
                "\uE70F","F2",editable));
            var delete=ActionItem("删除(_D)",delegate{if(selected==node)DeleteNode();},"\uE74D","Del",editable);
            if(editable)delete.Foreground=Tone("Danger");
            items.Add(delete);
            items.Add(new Separator());
            items.Add(ActionItem("剪切(_U)",delegate{StoreNode(true);}, "\uE8C6","Ctrl+X",editable));
            items.Add(ActionItem("复制(_C)",delegate{StoreNode(false);}, "\uE8C8","Ctrl+C",editable));
            items.Add(ActionItem("粘贴(_P)",PasteNode,"\uE77F","Ctrl+V",CanPaste()));
            if(leaf)items.Add(ActionItem("复制指令文本",delegate{
                try{Clipboard.SetText(node.Text);}catch(Exception ex){Alert(ex.Message);}
            }));
            items.Add(new Separator());
            items.Add(ActionItem("刷新(_R)",RefreshTree,"\uE72C","Ctrl+R"));
        }
        void ClearCommandClipboard(){
            if(cutView!=null)cutView.Opacity=1;
            clipboardNode=null;moving=false;cutView=null;
        }
        void StoreNode(bool cut){
            if(selected==null || selected==root)return;
            ClearCommandClipboard();
            moving=cut;
            clipboardNode=cut?selected:selected.Copy();
            if(cut){
                cutView=tree.SelectedItem as TreeViewItem;
                if(cutView!=null)cutView.Opacity=0.52;
            }
        }
        CommandNode Destination(){
            return selected==null?root:selected.Children!=null?selected:root.ParentOf(selected);
        }
        bool CanPaste(){
            if(clipboardNode==null)return false;
            var parent=Destination();
            if(parent==null)return false;
            if(!moving)return true;
            return selected!=clipboardNode && parent!=clipboardNode && root.ParentOf(clipboardNode)!=null && clipboardNode.ParentOf(parent)==null;
        }
        void PasteNode(){
            if(!CanPaste())return;
            var dest=Destination();
            var inserted=moving?clipboardNode:clipboardNode.Copy();
            var old=moving?root.ParentOf(inserted):null;
            int original=old==null?-1:old.Children.IndexOf(inserted);
            string originalName=inserted.Name;
            // A cut stays in the source tree until the user actually pastes.
            if(old!=null)old.Children.RemoveAt(original);
            if(!moving || (inserted.Children!=null && dest!=old)){
                int i=1;
                while(dest.Children.Any(n=>n.Name==inserted.Name)){
                    string suffix=i==1?"（副本）":"（副本 "+i+"）";
                    inserted.Name=originalName.Substring(0,Math.Min(originalName.Length,512-suffix.Length))+suffix;
                    i++;
                }
            }
            int after=selected!=null && selected.Children==null?dest.Children.IndexOf(selected)+1:dest.Children.Count;
            dest.Children.Insert(after,inserted);
            for(var g=dest;g!=null;g=root.ParentOf(g))g.Expanded=true;
            if(!Persist()){
                dest.Children.Remove(inserted);
                inserted.Name=originalName;
                if(old!=null)old.Children.Insert(original,inserted);
                return;
            }
            if(moving)ClearCommandClipboard();
            cmdFilter.Clear();RenderTree(inserted);
        }
        void RefreshTree(){
            try{
                if(File.Exists(commandPath))root=Library.Read(commandPath);
                if(moving)ClearCommandClipboard();
                RenderTree(null);
            }catch(Exception ex){Alert("刷新失败，当前命令库仍保留。\n"+ex.Message);}
        }
    }
}
