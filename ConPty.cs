using System;
using System.IO;
using System.Threading;
using System.Diagnostics;
using System.ComponentModel;
using System.Text;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace SerialScope {
    // ConPTY hosts only the process started for this tab. Keep draining its output during shutdown.
    internal sealed class ConPty {
        const string kernel="kernel32.dll";
        [StructLayout(LayoutKind.Sequential)]
        struct Coord {
            public short X,Y;
            public Coord(int w,int h){X=(short)Math.Max(2,Math.Min(600,w));Y=(short)Math.Max(2,Math.Min(300,h));}
        }
        [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
        struct Startup {
            public int cb;
            public IntPtr reserved,desktop,title;
            public int x,y,w,h,countX,countY,fill,flags;
            public short show,reservedBytes;
            public IntPtr reserved2,input,output,error,attrs;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct ProcessInfo {public IntPtr process,thread;public int pid,tid;}
        [DllImport(kernel,SetLastError=true)]static extern bool CreatePipe(out IntPtr reader,out IntPtr writer,IntPtr security,int size);
        [DllImport(kernel)]static extern int CreatePseudoConsole(Coord size,IntPtr input,IntPtr output,int flags,out IntPtr pc);
        [DllImport(kernel)]static extern int ResizePseudoConsole(IntPtr pc,Coord size);
        [DllImport(kernel)]static extern void ClosePseudoConsole(IntPtr pc);
        [DllImport(kernel,SetLastError=true)]static extern bool InitializeProcThreadAttributeList(IntPtr ptr,int count,int flags,ref IntPtr bytes);
        [DllImport(kernel,SetLastError=true)]static extern bool UpdateProcThreadAttribute(IntPtr ptr,uint flags,IntPtr attr,IntPtr value,IntPtr size,IntPtr previous,IntPtr length);
        [DllImport(kernel)]static extern void DeleteProcThreadAttributeList(IntPtr list);
        [DllImport(kernel,CharSet=CharSet.Unicode,SetLastError=true)]static extern bool CreateProcessW(string path,StringBuilder commandLine,IntPtr psa,IntPtr tsa,bool inherit,uint flags,IntPtr env,string dir,ref Startup info,out ProcessInfo process);
        [DllImport(kernel,SetLastError=true)]static extern bool CloseHandle(IntPtr handle);
        [DllImport(kernel,SetLastError=true)]static extern uint WaitForSingleObject(IntPtr handle,uint timeout);
        [DllImport(kernel,SetLastError=true)]static extern bool GetExitCodeProcess(IntPtr process,out int code);
        [DllImport(kernel,SetLastError=true)]static extern bool TerminateProcess(IntPtr process,uint code);
        readonly object control=new object();
        IntPtr pseudo,process;
        volatile bool stopped;
        FileStream input;
        static void Check(bool ok){if(!ok)throw new Win32Exception(Marshal.GetLastWin32Error());}
        static void Release(ref IntPtr h){if(h!=IntPtr.Zero){CloseHandle(h);h=IntPtr.Zero;}}
        static FileStream Pipe(ref IntPtr h,FileAccess mode){
            var owner=new SafeFileHandle(h,true);h=IntPtr.Zero;
            return new FileStream(owner,mode,16384,false);
        }
        public void Stop(){
            stopped=true;
            lock(control){if(process!=IntPtr.Zero)TerminateProcess(process,1);}
        }
        public void Resize(int cols,int rows){
            lock(control){if(pseudo!=IntPtr.Zero && !stopped)ResizePseudoConsole(pseudo,new Coord(cols,rows));}
        }
        public void Write(byte[] bytes){
            var pipe=input;
            if(pipe==null || stopped)throw new IOException("终端已关闭。");
            pipe.Write(bytes,0,bytes.Length);pipe.Flush();
        }
        public int Run(CommandPlan plan,int cols,int rows,Action ready,Action<byte[],int> receive){
            IntPtr childIn=IntPtr.Zero,childOut=IntPtr.Zero,reader=IntPtr.Zero,writer=IntPtr.Zero;
            IntPtr attrs=IntPtr.Zero,length=IntPtr.Zero;
            var pi=new ProcessInfo();
            bool initialized=false;
            FileStream output=null;
            Thread drain=null;
            Exception readError=null;
            int exit=0;
            try {
                if(stopped)return 0;
                Check(CreatePipe(out childIn,out writer,IntPtr.Zero,0));
                Check(CreatePipe(out reader,out childOut,IntPtr.Zero,0));
                int hr=CreatePseudoConsole(new Coord(cols,rows),childIn,childOut,0,out pseudo);
                if(hr!=0)Marshal.ThrowExceptionForHR(hr);
                Release(ref childIn);Release(ref childOut);
                InitializeProcThreadAttributeList(IntPtr.Zero,1,0,ref length);
                attrs=Marshal.AllocHGlobal(length);
                Check(InitializeProcThreadAttributeList(attrs,1,0,ref length));initialized=true;
                Check(UpdateProcThreadAttribute(attrs,0,(IntPtr)0x00020016,pseudo,(IntPtr)IntPtr.Size,IntPtr.Zero,IntPtr.Zero));
                var start=new Startup{cb=Marshal.SizeOf(typeof(Startup)),attrs=attrs};
                input=Pipe(ref writer,FileAccess.Write);
                output=Pipe(ref reader,FileAccess.Read);
                drain=new Thread(new ThreadStart(delegate{
                    try{
                        var b=new byte[32768];int n;
                        while((n=output.Read(b,0,b.Length))!=0)receive(b,n);
                    }catch(IOException){/* console closed */}
                    catch(ObjectDisposedException){}
                    catch(Exception ex){readError=ex;Stop();}
                })){IsBackground=true,Name="SerialScope PTY output"};
                drain.Start();
                if(stopped)return 0;
                var cwd=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                Check(CreateProcessW(plan.File,new StringBuilder(plan.CommandLine()),IntPtr.Zero,IntPtr.Zero,false,0x00080000,IntPtr.Zero,cwd,ref start,out pi));
                Release(ref pi.thread);
                lock(control){process=pi.process;if(stopped)TerminateProcess(process,1);}
                ready();
                Check(WaitForSingleObject(pi.process,0xffffffff)==0);
                Check(GetExitCodeProcess(pi.process,out exit));
            }catch(EntryPointNotFoundException){
                throw new PlatformNotSupportedException("本机不支持 ConPTY，请使用 Windows 10 1809 或更新版本。");
            }finally{
                IntPtr closing;
                lock(control){
                    if(process!=IntPtr.Zero && WaitForSingleObject(process,0)==258)TerminateProcess(process,1);
                    process=IntPtr.Zero;closing=pseudo;pseudo=IntPtr.Zero;
                }
                Release(ref pi.thread);Release(ref pi.process);
                if(initialized)DeleteProcThreadAttributeList(attrs);
                if(attrs!=IntPtr.Zero)Marshal.FreeHGlobal(attrs);
                Release(ref childIn);Release(ref childOut);Release(ref reader);Release(ref writer);
                if(closing!=IntPtr.Zero)ClosePseudoConsole(closing);
                if(input!=null){try{input.Dispose();}catch(IOException){}input=null;}
                if(drain!=null && drain.IsAlive)drain.Join(4000);
                if(output!=null)output.Dispose();
            }
            if(readError!=null)throw new IOException("终端接收失败。",readError);
            return exit;
        }
    }
}
