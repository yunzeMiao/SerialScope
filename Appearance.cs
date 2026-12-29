using System;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace SerialScope
{
    internal sealed partial class ConsoleWindow
    {
        bool dark=true;
        string customPattern="{COM}_{baud}_yyyyMMdd_HHmmss";
        int patternChoice;
        ComboBox patternList;
        TextBox customName;
        string NamePattern {
            get { return patternChoice<LogNaming.Presets.Length ? LogNaming.Presets[patternChoice] : customPattern; }
        }
        static readonly string[,] colors={
            // Name, daylight, night
            {"Canvas","#F3F6FA","#101723"},
            {"Panel","#FFFFFF","#192333"},
            {"Side","#F5F8FB","#141D2C"},
            {"Bar","#F8FAFC","#172130"},
            {"Track","#EDF2F7","#101826"},
            {"Surface","#FFFFFF","#101A28"},
            {"Paper","#FFFFFF","#0C1420"},
            {"Line","#DDE5ED","#29394B"},
            {"Edge","#CCD8E4","#35465B"},
            {"Thumb","#B5C5D5","#425872"},
            {"Hover","#EAF1F7","#253548"},
            {"Ink","#192B41","#E8EFF7"},
            {"Text","#334C65","#C5D2E0"},
            {"Muted","#536B84","#A3B5CB"},
            {"Hint","#687F94","#8DA2BB"},
            {"Accent","#007669","#56DFC3"},
            {"Strong","#007C70","#49DBBF"},
            {"OnStrong","#FFFFFF","#092823"},
            {"Chip","#DAF4EF","#173F40"},
            {"ChipEdge","#A6DCD2","#296460"},
            {"Light","#008C7A","#37D8B4"},
            {"Dot","#869CB0","#70859B"},
            {"FolderFill","#D6F3EE","#183F44"},
            {"InfoBg","#E8F5F7","#12313B"},
            {"Info","#236775","#8CD4DB"},
            {"Danger","#B33F44","#FF918A"},
            {"Stop","#B33F44","#A93C48"},
            {"DangerBg","#FDE9EB","#492731"},
            {"Warn","#935303","#FBC46E"},
            {"WarnBg","#FFF1D7","#433521"},
            {"LogBody","#253C54","#D6E2F0"},
            {"Clock","#436C80","#82AFC3"},
            {"Number","#70869B","#728BA5"},
            {"Tx","#006A5A","#5DE6C0"},
            {"TxBg","#DCF6EF","#10342F"},
            {"LogHover","#F0F5F9","#162535"},
            {"Selection","#CCE5F8","#21425D"},
            {"WaveGrid","#D1E7E9","#183444"},
            {"Sky","#1266B0","#86B6FF"},
            {"Violet","#7C43A5","#D9A7FF"},
            {"WaveLine","#87CFC7","#236D70"}
        };
        static Brush Tone(string key){return (Brush)Application.Current.Resources[key];}
        void ApplyPalette(){
            var resources=Application.Current.Resources;
            for(int i=0;i<colors.GetLength(0);i++){
                var b=Brush(colors[i,dark?2:1]);b.Freeze();
                resources[colors[i,0]]=b;
            }
            window.Foreground=Tone("Ink");window.Background=Tone("Canvas");
            foreach(string id in new[]{"Day","Night"}){
                var button=Get<Button>(id);
                bool active=(id=="Night")==dark;
                button.Background=active?Tone("Chip"):Brush("Transparent");
                button.Foreground=Tone(active?"Accent":"Muted");
                button.FontWeight=active?FontWeights.SemiBold:FontWeights.Normal;
                button.BorderBrush=active?Tone("ChipEdge"):Brush("Transparent");
                System.Windows.Automation.AutomationProperties.SetName(button,(id=="Night"?"深色模式":"浅色模式")+(active?"，当前主题":""));
            }
        }
        void ChangeTheme(bool night){
            if(dark==night)return;
            dark=night;
            ApplyPalette();
            foreach(var session in tabs)ApplyTerminalTheme(session);
            SetStatus(tab.status,tab.statusKind);
            SetConfig(Get<Border>("ConfigPanel").Visibility==Visibility.Visible);
            UpdateEnabled();
            RenderSessions();
            RefreshNamePreview();
            RebuildTiles();SavePreferences();
        }
        // These two display preferences are shared across tabs and independent of serial profiles.
        void LoadPreferences(){
            try{
                var data=File.ReadAllLines(Path.Combine(home,"preferences.txt"),Encoding.UTF8);
                if(data.Length>0)dark=data[0]!="light";
                int choice;
                if(data.Length>=3 && int.TryParse(data[1],out choice) && choice>=0 && choice<=LogNaming.Presets.Length){
                    LogNaming.Format(data[2],DateTime.Now,"COM1",115200);
                    customPattern=data[2];patternChoice=choice;
                }
            }catch(Exception){}
        }
        void SavePreferences(){
            try{
                Directory.CreateDirectory(home);
                File.WriteAllLines(Path.Combine(home,"preferences.txt"),new[]{dark?"dark":"light",patternChoice.ToString(),customPattern},new UTF8Encoding(false));
            }catch(Exception ex){Alert("无法保存主题和命名偏好。\n"+ex.Message);}
        }
        void SetupAppearance(){
            LoadPreferences();
            var res=Application.Current.Resources;
            res[typeof(ContextMenu)]=window.FindResource("FloatingMenu");
            res[typeof(MenuItem)]=window.FindResource("FloatingItem");
            res[typeof(ToolTip)]=window.FindResource("FloatingTip");
            res[MenuItem.SeparatorStyleKey]=window.FindResource(MenuItem.SeparatorStyleKey);
            res[typeof(ScrollBar)]=window.FindResource(typeof(ScrollBar));
            res[typeof(ComboBoxItem)]=window.FindResource(typeof(ComboBoxItem));
            res[typeof(TextBox)]=window.FindResource(typeof(TextBox));
            ApplyPalette();
            Get<Button>("Day").Click+=delegate{ChangeTheme(false);};
            Get<Button>("Night").Click+=delegate{ChangeTheme(true);};
            patternList=Get<ComboBox>("NameFormat");
            customName=Get<TextBox>("CustomName");
            Choices(patternList,patternChoice,"串口_年月日_时分秒（默认）","串口_年-月-日_时-分-秒","仅年月日_时分秒","自定义格式");
            customName.Text=customPattern;
            patternList.SelectionChanged+=delegate{
                Get<StackPanel>("CustomFormat").Visibility=Show(patternList.SelectedIndex==LogNaming.Presets.Length);
                if(RefreshNamePreview())SavePreferences();
            };
            Get<StackPanel>("CustomFormat").Visibility=Show(patternChoice==LogNaming.Presets.Length);
            customName.TextChanged+=delegate{RefreshNamePreview();};
            customName.LostKeyboardFocus+=delegate{if(RefreshNamePreview())SavePreferences();};
            customName.PreviewKeyDown+=delegate(object sender,System.Windows.Input.KeyEventArgs e){
                if(e.Key==System.Windows.Input.Key.Enter){if(RefreshNamePreview())SavePreferences();e.Handled=true;}
            };
            Ports.SelectionChanged+=delegate{RefreshNamePreview();};
            Baud.AddHandler(TextBox.TextChangedEvent,new TextChangedEventHandler(delegate{RefreshNamePreview();}));
            RefreshNamePreview();
        }
        string ExampleName(string pattern){
            int rate;
            if(!int.TryParse(Baud.Text.Trim(),out rate) || rate<1)rate=115200;
            return LogNaming.Format(pattern,DateTime.Now,Ports.SelectedIndex>0?Ports.SelectedItem.ToString():"COM1",rate)+".log";
        }
        bool RefreshNamePreview(){
            if(patternList==null)return true;
            int i=patternList.SelectedIndex;
            if(i<0)return false;
            var preview=Get<TextBlock>("NamePreview");
            string value=i<LogNaming.Presets.Length?LogNaming.Presets[i]:customName.Text;
            try{
                string sample=ExampleName(value);
                preview.Text="预览   "+sample;
                preview.ToolTip=sample;
                preview.Foreground=Tone("Accent");
                patternChoice=i;
                if(i==LogNaming.Presets.Length)customPattern=value.Trim();
                return true;
            }catch(FormatException ex){
                preview.Text=ex.Message;preview.ToolTip=ex.Message;preview.Foreground=Tone("Danger");return false;
            }
        }
        bool RequireName(){
            if(RefreshNamePreview())return true;
            SetConfig(true);customName.BringIntoView();customName.Focus();
            return false;
        }
    }
}
