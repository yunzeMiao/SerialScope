using System;
using System.Linq;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Input;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace SerialScope
{
    internal sealed partial class ConsoleWindow {
        // Consistent, resizable, keyboard-accessible tool windows using the active application palette.
        sealed class ToolDialog {
            public Window Dialog;
            public StackPanel Body,Actions;
            public TextBlock Error;
            public Button Primary;
            public ScrollViewer Scroll;
            public ToolDialog(ConsoleWindow owner,string title,string caption,double width=520,double maxHeight=820,Window parent=null){
                Dialog=new Window{Owner=parent??owner.Window,Title=title+"  ·  SerialScope",ShowInTaskbar=false,Background=Tone("Bar"),
                    FontFamily=owner.window.FontFamily,FontSize=13,Foreground=Tone("Ink"),SizeToContent=SizeToContent.Height,UseLayoutRounding=true,
                    WindowStartupLocation=WindowStartupLocation.CenterOwner,Width=Math.Min(width,SystemParameters.WorkArea.Width-36),
                    MinWidth=Math.Min(370,SystemParameters.WorkArea.Width-42),ResizeMode=ResizeMode.CanResize,MaxHeight=Math.Min(maxHeight,SystemParameters.WorkArea.Height-32)};
                foreach(Type t in new[]{typeof(ComboBox),typeof(CheckBox),typeof(Button)})Dialog.Resources[t]=owner.window.FindResource(t);
                Dialog.Resources["Field"]=owner.window.FindResource("Field");
                Dialog.Resources["Heading"]=owner.window.FindResource("Heading");
                Dialog.PreviewKeyDown+=delegate(object sender,KeyEventArgs e){if(!e.Handled && e.Key==Key.Escape && !Dialog.IsMouseCaptured){var box=e.OriginalSource as ComboBox;if(box!=null && box.IsDropDownOpen)return;Dialog.Close();e.Handled=true;}};
                var frame=new DockPanel{Background=Tone("Bar")};Dialog.Content=frame;
                var titleBox=new StackPanel();
                var head=new Border{Background=Tone("Panel"),BorderBrush=Tone("Line"),BorderThickness=new Thickness(0,0,0,1),Padding=new Thickness(22,15,22,13),Child=titleBox};
                var h=Info(titleBox,title,"Ink");h.FontSize=18;h.FontWeight=FontWeights.DemiBold;h.Margin=new Thickness(0,0,0,3);
                if(caption!=""){var c=Info(titleBox,caption);c.Margin=new Thickness(0,2,0,0);}
                DockPanel.SetDock(head,Dock.Top);frame.Children.Add(head);
                var foot=new StackPanel();
                Error=Info(foot,"","Danger");Error.Visibility=Visibility.Collapsed;
                Actions=new StackPanel{HorizontalAlignment=HorizontalAlignment.Right,Orientation=Orientation.Horizontal};
                foot.Children.Add(Actions);
                var bar=new Border{Background=Tone("Panel"),BorderBrush=Tone("Line"),BorderThickness=new Thickness(0,1,0,0),Padding=new Thickness(20,12,20,12),Child=foot};
                DockPanel.SetDock(bar,Dock.Bottom);frame.Children.Add(bar);
                Body=new StackPanel{Margin=new Thickness(22,7,22,19)};
                Scroll=new ScrollViewer{Content=Body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
                frame.Children.Add(Scroll);
            }
            public Button Act(string text,Action action,bool primary=false){
                var b=ToolButton(text,action);
                b.Margin=new Thickness(7,0,0,0);
                if(primary){b.Background=Tone("Strong");b.Foreground=Tone("OnStrong");b.FontWeight=FontWeights.DemiBold;Primary=b;}
                Actions.Children.Add(b);return b;
            }
            public void Buttons(string label,Action action){
                Act("取消",()=>Dialog.Close());Act(label,action,true);
            }
            public void Problem(string text){Error.Text=text;Error.Visibility=Show(text.Length!=0);}
            public void Finish(){Dialog.DialogResult=true;}
            public bool Display(Control first=null){
                if(first!=null)Dialog.Loaded+=delegate{first.Focus();var t=first as TextBox;if(t!=null)t.SelectAll();};
                return Dialog.ShowDialog()==true;
            }
        }
        static TextBlock Info(Panel panel,string text,string tone="Muted"){
            var result=new TextBlock{Text=text,Foreground=Tone(tone),FontSize=12,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,0,5),VerticalAlignment=VerticalAlignment.Center};
            panel.Children.Add(result);return result;
        }
        static Button ToolButton(string label,Action action){
            var b=new Button{Content=label,Background=Tone("Surface"),BorderBrush=Tone("Edge"),Foreground=Tone("Text"),MinHeight=33,Margin=new Thickness(0,0,6,0),Padding=new Thickness(11,3,11,3)};
            if(action!=null)b.Click+=delegate{action();};return b;
        }
        static CheckBox Flag(Panel p,string label,bool value){
            var b=new CheckBox{IsChecked=value,Content=label,Margin=new Thickness(0,10,16,4)};
            p.Children.Add(b);return b;
        }
        static void Label(Panel p,string label){
            var block=Info(p,label);block.FontSize=13;block.Margin=new Thickness(0,11,0,6);
        }
        static ComboBox Pick(Panel p,string label,int index,params string[] values){
            if(label!="")Label(p,label);
            var box=new ComboBox();Choices(box,index,values);p.Children.Add(box);return box;
        }
        static StackPanel Row(Panel p){
            var panel=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,8,0,0)};
            p.Children.Add(panel);return panel;
        }
        static StackPanel[] Columns(Panel p,double ratio=1){
            var g=new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(ratio,GridUnitType.Star)});
            g.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(14)});
            g.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
            var a=new StackPanel();var b=new StackPanel();Grid.SetColumn(b,2);g.Children.Add(a);g.Children.Add(b);p.Children.Add(g);return new[]{a,b};
        }
        static void Section(Panel panel,string heading){
            panel.Children.Add(new Border{Background=Tone("Line"),Height=1,Margin=new Thickness(0,16,0,5)});
            var t=Info(panel,heading,"Ink");t.FontWeight=FontWeights.DemiBold;t.FontSize=14;
        }
        static TextBox Area(Panel p,string label,string text,int limit=262144,double height=116){
            if(label!="")Label(p,label);
            var box=new TextBox{Text=text??"",Height=height,Background=Tone("Surface"),BorderBrush=Tone("Edge"),BorderThickness=new Thickness(1),
                Foreground=Tone("Ink"),Padding=new Thickness(9,7,9,7),AcceptsReturn=true,MaxLength=limit,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
                TextWrapping=TextWrapping.Wrap,FontSize=14,FontFamily=new FontFamily("Consolas,Microsoft YaHei UI")};
            p.Children.Add(box);return box;
        }
        static TextBox FileBox(Panel panel,string label,string path,Action<TextBox> choose){
            Label(panel,label);
            var dock=new DockPanel();panel.Children.Add(dock);
            var box=new TextBox{Text=path??"",Height=34,MaxLength=480,Background=Tone("Surface"),BorderBrush=Tone("Edge"),BorderThickness=new Thickness(1),VerticalContentAlignment=VerticalAlignment.Center,Padding=new Thickness(7,0,7,0)};
            var browse=ToolButton("选择…",delegate{choose(box);});browse.Margin=new Thickness(6,0,0,0);
            DockPanel.SetDock(browse,Dock.Right);dock.Children.Add(browse);dock.Children.Add(box);
            return box;
        }
        static void OpenPicker(Window owner,TextBox box,string title){
            var dlg=new Microsoft.Win32.OpenFileDialog{Title=title,CheckFileExists=true};
            if(dlg.ShowDialog(owner)==true)box.Text=dlg.FileName;
        }
        static void SavePicker(Window owner,TextBox box,string title){
            var dlg=new Microsoft.Win32.SaveFileDialog{Title=title,OverwritePrompt=true};
            if(dlg.ShowDialog(owner)==true)box.Text=dlg.FileName;
        }
        static int Number(string value,string what,int min,int max){
            int n;
            if(!int.TryParse(value.Trim(),out n) || n<min || n>max)throw new FormatException(what+"范围为 "+min+" 至 "+max+"。");
            return n;
        }
        static ContextMenu Popup(Button anchor){return new ContextMenu{PlacementTarget=anchor,Placement=PlacementMode.Bottom,MinWidth=212};}
        static void AddLine(ItemsControl menu){menu.Items.Add(new Separator());}
        static void MenuOpen(ContextMenu m){m.IsOpen=true;}
    }
}
