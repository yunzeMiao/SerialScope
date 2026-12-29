using System;
using System.IO;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Text.RegularExpressions;
using Microsoft.Web.WebView2.Core;

namespace SerialScope {
    internal sealed partial class ConsoleWindow {
        static string Component(string name){
            string file=Path.Combine(Environment.SystemDirectory,name);
            if(!File.Exists(file))return "未找到";
            try{return "已找到    "+FileVersionInfo.GetVersionInfo(file).FileVersion;}
            catch{return "已找到";}
        }
        void EnvironmentCheck(){
            var d=new ToolDialog(this,"运行环境检查","只检查本机组件和可见端口。不会打开串口、启动远程桌面或连接服务器。",660,824);
            string web;
            try{web=CoreWebView2Environment.GetAvailableBrowserVersionString();}
            catch{web="未检测到 WebView2 运行时";}
            string ports;
            try{
                var names=System.IO.Ports.SerialPort.GetPortNames().Where(p=>Regex.IsMatch(p,@"^COM\d+$")).OrderBy(p=>p.Length).ThenBy(p=>p).ToArray();
                ports=names.Length==0?"暂无可见端口":string.Join("    ",names);
            }catch{ports="无法枚举串口。";}
            Section(d.Body,"串口与终端");
            Info(d.Body,"串口    "+ports,"Ink");
            Info(d.Body,"Windows    "+Component("kernel32.dll")+"\nEdge WebView2    "+web+"\n终端进程    "+(Environment.Is64BitProcess?"64 位":"32 位"),"Text");
            Section(d.Body,"远程连接");
            Info(d.Body,"OpenSSH    "+Component(@"OpenSSH\ssh.exe")+"\nSFTP    "+Component(@"OpenSSH\sftp.exe")+"\nSCP    "+Component(@"OpenSSH\scp.exe")+
                "\nOpenSSH 密钥工具    "+Component(@"OpenSSH\ssh-keygen.exe")+"\n远程桌面    "+Component("mstsc.exe")+"\nFTP 客户端    "+Component("ftp.exe"),"Text");
            Section(d.Body,"本地命令行");
            Info(d.Body,"CMD    "+Component("cmd.exe")+"\nPowerShell    "+Component(@"WindowsPowerShell\v1.0\powershell.exe")+
                "\nWSL 启动程序    "+Component("wsl.exe"),"Text");
            Info(d.Body,"检测到启动程序不代表已配置 WSL 发行版、ssh-agent 服务、设备驱动或网络权限。缺少组件时请联系公司 IT。");
            d.Act("关闭",()=>d.Dialog.Close(),true);d.Display();
        }
        async void EditorCopy(){
            if(visible.Count==0 || exporting || busy)return;
            var d=new ToolDialog(this,"在编辑器中打开副本","将当前文本视图保存为独立的 UTF-8 文件，再交给选定的本地编辑器。原始日志保持不变。",602,688);
            var destination=FileBox(d.Body,"副本文件",Path.Combine(folder,"View_"+DateTime.Now.ToString("yyyyMMdd_HHmmss")+".txt"),b=>SavePicker(d.Dialog,b,"保存新副本"));
            string systemEditor=Path.Combine(Environment.SystemDirectory,"notepad.exe");
            string editor=systemEditor;
            var label=Info(d.Body,"编辑器    "+editor);
            var row=Row(d.Body);
            row.Children.Add(ToolButton("选择本机编辑器…",delegate{
                var choose=new Microsoft.Win32.OpenFileDialog{Title="选择受信任的编辑器",CheckFileExists=true,Filter="可执行程序|*.exe"};
                if(choose.ShowDialog(d.Dialog)!=true)return;
                try{
                    string path=Path.GetFullPath(choose.FileName);
                    if(!Regex.IsMatch(path,@"\A[A-Za-z]:[\\/]") || new DriveInfo(Path.GetPathRoot(path)).DriveType!=DriveType.Fixed || !path.EndsWith(".exe",StringComparison.OrdinalIgnoreCase))throw new FormatException("请选择本机磁盘上的编辑器程序。");
                    editor=path;label.Text="编辑器    "+editor;d.Problem("");
                }catch(Exception ex){d.Problem(ex.Message);}
            }));
            row.Children.Add(ToolButton("使用记事本",delegate{editor=systemEditor;label.Text="编辑器    "+editor;}));
            var selected=Flag(d.Body,"仅保存选中行（"+Log.SelectedItems.Count+" 行）",Log.SelectedItems.Count>0 && !tab.vt);
            selected.IsEnabled=Log.SelectedItems.Count>0 && !tab.vt;
            var stamps=Flag(d.Body,"包含电脑时间戳",ShowTime.IsChecked==true);
            Info(d.Body,"仅处理当前页和当前筛选结果。副本可能包含设备信息和发送指令。请确认保存目录及编辑器符合公司要求。");
            string file=null;
            d.Buttons("保存并打开",delegate{
                try{
                    if(string.IsNullOrWhiteSpace(destination.Text))throw new FormatException("请选择副本的保存位置。");
                    file=Path.GetFullPath(destination.Text.Trim());
                    if(File.Exists(file) || Directory.Exists(file))throw new IOException("该名称已占用，请另存一份。");
                    if(!new[]{".txt",".log"}.Contains(Path.GetExtension(file).ToLowerInvariant()))throw new FormatException("副本使用 .txt 或 .log 扩展名。");
                    if(!File.Exists(editor))throw new FileNotFoundException("请选择有效编辑器。");
                    if(editor!=systemEditor && MessageBox.Show(d.Dialog,"启动下面的本地程序打开日志副本？\n"+editor,"确认编辑器",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
                    d.Finish();
                }catch(Exception ex){d.Problem(ex.Message);}
            });
            if(!d.Display())return;
            var copy=selected.IsChecked==true?Log.SelectedItems.Cast<LogRow>().OrderBy(x=>x.Number).ToArray():visible.ToArray();
            bool stamp=stamps.IsChecked==true;
            exporting=true;UpdateStats();
            try{
                await Task.Run(delegate{
                    Directory.CreateDirectory(Path.GetDirectoryName(file));
                    using(var f=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                    using(var writer=new StreamWriter(f,new UTF8Encoding(true))){
                        foreach(var line in copy)writer.WriteLine(stamp && line.Stamp.Length>0?line.FileText():line.Message);
                    }
                });
                if(!exiting)Process.Start(new ProcessStartInfo(editor,CommandPlan.Quote(file)){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(editor)});
            }catch(Exception ex){if(!exiting)Alert(ex.Message);}
            finally{exporting=false;UpdateStats();if(exiting && !exporting && !tabs.Any(x=>x.Running))window.Close();}
        }
    }
}
