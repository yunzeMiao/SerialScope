using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Controls;
using System.Windows.Media;

namespace SerialScope
{
    internal sealed class DisplaySettings {
        public string Query;
        public bool Wrap, Timestamp,Compact;
        public TextPattern Pattern;
        public List<HighlightRule> Rules;
    }

    // Render only the visible rows. Recycling a row also resets its highlights.
    public sealed class Entry : DockPanel
    {
        static SolidColorBrush ColorOf(string s) {
            var brush=(SolidColorBrush)new BrushConverter().ConvertFromString(s);
            brush.Freeze();return brush;
        }
        static readonly Brush match=ColorOf("#F8D274"), ink=ColorOf("#172332");
        public static readonly DependencyProperty StyleInfoProperty=DependencyProperty.Register("StyleInfo",typeof(object),typeof(Entry),
            new PropertyMetadata(null,delegate(DependencyObject d,DependencyPropertyChangedEventArgs e){((Entry)d).Update();}));
        readonly TextBlock index=new TextBlock{TextAlignment=TextAlignment.Right,Margin=new Thickness(6,0,17,0)};
        readonly TextBlock time=new TextBlock{Margin=new Thickness(0,0,20,0)};
        readonly TextBlock msg=new TextBlock();
        public Entry(){
            index.SetResourceReference(TextBlock.ForegroundProperty,"Number");
            time.SetResourceReference(TextBlock.ForegroundProperty,"Clock");
            Children.Add(index);Children.Add(time);Children.Add(msg);
            DataContextChanged+=delegate{Update();};
            Loaded+=delegate{Update();};
        }
        void Update(){
            var style=GetValue(StyleInfoProperty) as DisplaySettings;
            var r=DataContext as LogRow;
            if(r==null || style==null)return;
            index.Visibility=style.Compact?Visibility.Collapsed:Visibility.Visible;
            time.Margin=style.Compact?new Thickness(10,0,11,0):new Thickness(0,0,20,0);
            index.Width=Math.Max(50,TextBlock.GetFontSize(this)*0.56*Math.Max(6,r.Number.ToString().Length));
            index.Text=r.Number.ToString();
            time.Visibility=style.Timestamp && r.Stamp.Length!=0?Visibility.Visible:Visibility.Collapsed;
            time.Text=r.Stamp;
            HighlightRule tint=null;
            if(!r.IsTransmission && style.Rules!=null)foreach(var h in style.Rules)if(h.Pattern.IsMatch(r.Message)){tint=h;break;}
            if(tint!=null && tint.Custom!=null)msg.Foreground=tint.Custom;
            else msg.SetResourceReference(TextBlock.ForegroundProperty,r.IsTransmission?"Tx":tint!=null?tint.Key:r.Level==2?"Danger":r.Level==1?"Warn":"LogBody");
            msg.FontWeight=r.IsTransmission?FontWeights.Bold:FontWeights.Normal;
            msg.TextWrapping=style.Wrap?TextWrapping.Wrap:TextWrapping.NoWrap;
            string s=r.Message;
            int size=0;
            int p=style.Pattern==null?-1:style.Pattern.Locate(s,0,out size);
            if(p<0){
                msg.Inlines.Clear();msg.Text=s;return;
            }
            msg.Inlines.Clear();
            int last=0, num=0;
            while(p>=0 && num++<128) {
                if(p>last)msg.Inlines.Add(new Run(s.Substring(last,p-last)));
                msg.Inlines.Add(new Run(s.Substring(p,size)){Foreground=ink,Background=match});
                last=p+size;
                p=style.Pattern.Locate(s,last,out size);
            }
            if(last<s.Length)msg.Inlines.Add(new Run(s.Substring(last)));
        }
    }
}
