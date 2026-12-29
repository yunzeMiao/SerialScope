using System;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using System.Threading.Tasks;
using System.Reflection;
using System.Web.Script.Serialization;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace SerialScope {
    // No local file origin, remote navigation or native host objects. The VT stream is always message data.
    internal sealed class TerminalSurface : IDisposable {
        public readonly WebView2 Browser;
        readonly StringBuilder backlog=new StringBuilder();
        readonly TaskCompletionSource<bool> loaded=new TaskCompletionSource<bool>();
        public Action<string,string> Event;
        public bool Ready,Disposed,Paused;
        bool started,failed;
        int outstanding;
        public TerminalSurface(string home,bool dark){
            Browser=new WebView2{
                CreationProperties=new CoreWebView2CreationProperties{UserDataFolder=Path.Combine(home,"TerminalCache"),IsInPrivateModeEnabled=true},
                DefaultBackgroundColor=dark?System.Drawing.Color.FromArgb(12,20,32):System.Drawing.Color.White,
                AllowExternalDrop=false
            };
        }
        static string Source(string name){
            using(var reader=new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream(name),Encoding.UTF8))
                return reader.ReadToEnd();
        }
        public async Task Load(){
            if(!started){
                started=true;
                await Browser.EnsureCoreWebView2Async();
                if(Disposed)return;
                var core=Browser.CoreWebView2;
                var settings=core.Settings;
                settings.AreDefaultContextMenusEnabled=false;
                settings.AreDevToolsEnabled=false;settings.AreHostObjectsAllowed=false;
                settings.IsStatusBarEnabled=false;settings.AreBrowserAcceleratorKeysEnabled=false;
                settings.IsZoomControlEnabled=false;settings.IsWebMessageEnabled=true;
                settings.IsGeneralAutofillEnabled=false;settings.IsPasswordAutosaveEnabled=false;
                settings.AreDefaultScriptDialogsEnabled=false;
                core.PermissionRequested+=(s,e)=>{e.State=CoreWebView2PermissionState.Deny;};
                core.NewWindowRequested+=(s,e)=>{e.Handled=true;};
                core.DownloadStarting+=(s,e)=>{e.Cancel=true;};
                bool initial=true;
                core.NavigationStarting+=(s,e)=>{if(!initial)e.Cancel=true;initial=false;};
                core.FrameNavigationStarting+=(s,e)=>{e.Cancel=true;};
                core.ProcessFailed+=(s,e)=>Failed(e.ProcessFailedKind.ToString());
                core.WebMessageReceived+=Message;
                string nonce=Guid.NewGuid().ToString("N");
                string html=Source("Terminal.html").Replace("__NONCE__",nonce)
                    .Replace("/* XTERM_CSS */",Source("xterm.css")).Replace("/* XTERM_JS */",Source("xterm.js"))
                    .Replace("/* FIT_JS */",Source("addon-fit.js")).Replace("/* SEARCH_JS */",Source("addon-search.js"));
                core.NavigateToString(html);
            }
            if(await Task.WhenAny(loaded.Task,Task.Delay(15000))!=loaded.Task)throw new TimeoutException("终端界面加载超时，请检查 WebView2 运行时。");
        }
        void Message(object sender,CoreWebView2WebMessageReceivedEventArgs e){
            if(Disposed || e.Source!="about:blank")return;
            string s;
            try{s=e.TryGetWebMessageAsString();}catch{ return; }
            if(s==null || s.Length>4194320)return;
            int split=s.IndexOf(':');if(split<=0 || split>10)return;
            string type=s.Substring(0,split),body=s.Substring(split+1);
            if(type=="ready"){Ready=true;loaded.TrySetResult(true);Pump();return;}
            if(!Ready)return;
            if(type=="ack"){
                int n;
                if(int.TryParse(body,out n) && n>0 && n<=outstanding)outstanding-=n;
                Pump();return;
            }
            // Leave the WebView callback before a WPF dialog or clipboard operation can be opened.
            if(Event!=null)Browser.Dispatcher.BeginInvoke(new Action(delegate{
                if(!Disposed && Event!=null)Event(type,body);
            }));
        }
        void Failed(string detail){
            if(Disposed || failed)return;
            failed=true;Ready=false;
            Browser.Dispatcher.BeginInvoke(new Action(delegate{
                if(!Disposed && Event!=null)Event("failure",detail);
            }));
        }
        public void Post(string command,string data=""){
            if(Disposed || !Ready || failed)return;
            try{Browser.CoreWebView2.PostWebMessageAsString(command+":"+data);}
            catch(Exception ex){Failed(ex.Message);}
        }
        public void Json(string command,object data){Post(command,new JavaScriptSerializer().Serialize(data));}
        public void Write(string text){
            if(string.IsNullOrEmpty(text) || Disposed)return;
            if(backlog.Length+text.Length>4194304){
                backlog.Clear();backlog.Append("\x1b[0m\r\n[显示缓存已满，已跳过部分输出]\r\n");
            }
            backlog.Append(text);
            Pump();
        }
        public void Reset(){
            Paused=false;backlog.Clear();Post("reset");
        }
        public void Pump(){
            if(!Ready || Disposed || Paused)return;
            while(Ready && outstanding<262144 && backlog.Length>0){
                int n=Math.Min(backlog.Length,65536);
                if(n<backlog.Length && char.IsHighSurrogate(backlog[n-1]))n--;
                outstanding+=n;
                var part=backlog.ToString(0,n);backlog.Remove(0,n);
                Post("data",part);
            }
        }
        public void Activate(){
            if(Disposed || !Ready || !Browser.IsVisible)return;
            Browser.Focus();Post("focus");
        }
        public void Dispose(){
            if(Disposed)return;
            Disposed=true;Event=null;loaded.TrySetResult(false);backlog.Clear();
            Browser.Dispose();
        }
    }
}
