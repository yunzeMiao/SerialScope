using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Threading;

namespace SerialScope {
internal sealed class AboutGesture {
    static readonly MouseButton[] clicks = {MouseButton.Left,MouseButton.Left,MouseButton.Right,
        MouseButton.Right,MouseButton.Left,MouseButton.Right,MouseButton.Left};
    const ModifierKeys Chord=ModifierKeys.Control|ModifierKeys.Shift;
    int step;
    long deadline;
    internal bool Started {get{return step!=0;}}
    internal bool AwaitingKeys {get{return step>=clicks.Length;}}
    internal void Reset(){step=0;deadline=0;}
    internal bool Click(MouseButton button,ModifierKeys modifiers,long now){
        if(Started && now>deadline)Reset();
        if(modifiers!=Chord || AwaitingKeys || button!=clicks[step]){Reset();return false;}
        if(step==0)deadline=now+6000;
        if(++step==clicks.Length)deadline=now+3000;
        return true;
    }
    internal bool Press(Key key,ModifierKeys modifiers,long now){
        if(!AwaitingKeys || modifiers!=Chord || now>deadline ||
           key!=(step==clicks.Length?Key.Y:Key.Z)){Reset();return false;}
        if(step++==clicks.Length)return false;
        Reset();return true;
    }
}

internal sealed partial class ConsoleWindow {
    void WireAbout(){
        var logo=Get<Grid>("Brand");
        var gesture=new AboutGesture();
        var clock=Stopwatch.StartNew();
        var expiry=new DispatcherTimer();
        IInputElement previous=null;
        // The logo stays out of tab navigation. Only the complete mouse sequence
        // grants it temporary focus, so no keystrokes go to a search or note field.
        KeyboardNavigation.SetIsTabStop(logo,false);
        logo.FocusVisualStyle=null;
        InputMethod.SetIsInputMethodEnabled(logo,false);
        Action reset=delegate{
            expiry.Stop();
            gesture.Reset();
            if(logo.IsKeyboardFocused && previous!=null && window.IsActive)Keyboard.Focus(previous);
            previous=null;
            logo.Focusable=false;
        };
        expiry.Tick+=delegate{reset();};
        window.Deactivated+=delegate{reset();};
        window.Closed+=delegate{reset();};
        logo.MouseLeave+=delegate{reset();};
        window.PreviewKeyUp+=delegate(object sender,KeyEventArgs e){
            if(gesture.Started && (e.Key==Key.LeftCtrl||e.Key==Key.RightCtrl||
                e.Key==Key.LeftShift||e.Key==Key.RightShift))reset();
        };
        logo.PreviewMouseDown+=delegate(object sender,MouseButtonEventArgs e){
            bool first=!gesture.Started;
            if(!gesture.Click(e.ChangedButton,Keyboard.Modifiers,clock.ElapsedMilliseconds)){reset();return;}
            e.Handled=true;
            if(first || gesture.AwaitingKeys){
                expiry.Stop();
                expiry.Interval=TimeSpan.FromSeconds(first?6:3);
                expiry.Start();
            }
            if(!gesture.AwaitingKeys)return;
            previous=Keyboard.FocusedElement;
            logo.Focusable=true;
            if(!logo.Focus())reset();
        };
        logo.PreviewKeyDown+=delegate(object sender,KeyEventArgs e){
            if(!gesture.AwaitingKeys)return;
            e.Handled=true;
            if(e.IsRepeat)return;
            bool show=gesture.Press(e.Key,Keyboard.Modifiers,clock.ElapsedMilliseconds);
            if(gesture.Started)return;
            reset();
            if(show){
                var about=CreateAbout();
                about.Owner=window;
                about.ShowDialog();
            }
        };
    }
    Window CreateAbout(){
        Window about;
        using(var stream=typeof(ConsoleWindow).Assembly.GetManifestResourceStream("About.xaml"))about=(Window)XamlReader.Load(stream);
        
        var version=typeof(ConsoleWindow).Assembly.GetName().Version;
        ((TextBlock)about.FindName("Version")).Text="v"+version.ToString(3)+"    ·    "+
            "个人版";
        ((Button)about.FindName("Dismiss")).Click+=delegate{about.Close();};
        about.PreviewKeyDown+=delegate(object sender,KeyEventArgs e){
            if(e.Key==Key.Escape){e.Handled=true;about.Close();}
        };
        return about;
    }
}
}

