using System;
using System.Threading;
using System.Windows;
using System.Windows.Input;
using Microsoft.Win32;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("ShelfTests")]
namespace WindowShelf
{
    internal static class Program
    {
        [STAThread] public static void Main(string[] args)
        {
            if(args.Length==3 && (args[0]=="--watch" || args[0]=="--watch-retry") && int.TryParse(args[1],out int parent))
            {
                Rescue.Watch(parent,args[2],args[0]=="--watch-retry");
                return;
            }
            bool rescue=Array.IndexOf(args,"--restore")>=0;
            using(var show=new EventWaitHandle(false,EventResetMode.AutoReset,@"Local\WindowShelf.Open.79fe3f59"))
            using(var all=new EventWaitHandle(false,EventResetMode.AutoReset,@"Local\WindowShelf.All.79fe3f59"))
            using(var mutex=new Mutex(false,@"Local\WindowShelf.Main.79fe3f59"))
            {
                bool acquired;
                try { acquired=mutex.WaitOne(0); } catch(AbandonedMutexException) {acquired=true;}
                if(!acquired)
                {
                    Native.AllowSetForegroundWindow(-1);
                    (rescue ? all : show).Set();
                    return;
                }
                try
                {
                    int priorOwner=0;
                    bool resume=!rescue && args.Length>=2 && args[0]=="--resume" &&
                        int.TryParse(args[1],out priorOwner) && priorOwner>0;
                    if(rescue) { Rescue.Recover(); return; }
                    Rescue.AfterFault=Array.IndexOf(args,"--retry")>=0;
                    Diagnostics.Write("start "+typeof(Program).Assembly.GetName().Version+" retry="+Rescue.AfterFault);
                    AppDomain.CurrentDomain.UnhandledException+=(s,e)=>
                        Diagnostics.Write("unhandled",e.ExceptionObject as Exception);
                    var app=new Application {ShutdownMode=ShutdownMode.OnExplicitShutdown};
                    var drawer=new Drawer();
                    if(!Rescue.Ensure()) Diagnostics.Write("recovery helper unavailable");
                    // Markers disappear on window destruction. The mutex excludes other
                    // live instances, even after the host closed both app processes.
                    if(resume) drawer.ResumeStored(priorOwner);
                    else drawer.Reconnect();
                    var openWait=ThreadPool.RegisterWaitForSingleObject(show,(o,t)=>drawer.Dispatcher.BeginInvoke(new Action(()=>drawer.Open())),null,-1,false);
                    var allWait=ThreadPool.RegisterWaitForSingleObject(all,(o,t)=>drawer.Dispatcher.BeginInvoke(new Action(drawer.RestoreAll)),null,-1,false);
                    app.Exit+=(s,e)=>drawer.Cleanup();
                    if(Array.IndexOf(args,"--tray")<0) drawer.Open();
                    app.Run();
                    Diagnostics.Write("normal exit");
                    openWait.Unregister(null);
                    allWait.Unregister(null);
                }
                catch(Exception error)
                {
                    Diagnostics.Write("main fault",error);
                    if(!Rescue.Ready) Rescue.Recover();
                    Environment.ExitCode=Rescue.FaultCode;
                }
                finally {mutex.ReleaseMutex();}
            }
        }
    }

    internal static class Options
    {
        const string Prefs=@"Software\WindowShelf";
        const string Run=@"Software\Microsoft\Windows\CurrentVersion\Run";
        public static int Read(string key,int fallback)
        {
            using(var k=Registry.CurrentUser.OpenSubKey(Prefs))
                return k?.GetValue(key) is int i ? i : fallback;
        }
        public static void Write(string key,int value)
        {
            using(var k=Registry.CurrentUser.CreateSubKey(Prefs)) k.SetValue(key,value);
        }
        public static bool AutoStart
        {
            get
            {
                using(var k=Registry.CurrentUser.OpenSubKey(Run))
                    return k?.GetValue("WindowShelf") as string=="\""+Rescue.Exe+"\" --tray";
            }
            set
            {
                using(var k=Registry.CurrentUser.CreateSubKey(Run))
                {
                    if(value) k.SetValue("WindowShelf","\""+Rescue.Exe+"\" --tray");
                    else k.DeleteValue("WindowShelf",false);
                }
            }
        }
    }

    internal sealed class Shortcut
    {
        readonly IntPtr window;
        readonly int id;
        readonly int defaultKey;
        public int Value {get;private set;}
        public bool Active {get;private set;}
        public string Label
        {
            get
            {
                int mod=Value>>8;
                return ((mod&2)!=0?"Ctrl + ":"")+((mod&1)!=0?"Alt + ":"")+((mod&4)!=0?"Shift + ":"")+
                    (Value%256==32 ? "Space" : KeyInterop.KeyFromVirtualKey(Value%256).ToString());
            }
        }
        public Shortcut(IntPtr handle,int number,int key)
        {
            window=handle;
            id=number;
            defaultKey=0x300+key;
            Value=Options.Read("Hotkey"+id,defaultKey);
            Active=Register(Value);
        }
        bool Register(int val) => Native.RegisterHotKey(window,id,(uint)(val>>8)|0x4000u,(uint)(val%256));
        public bool Update(int? key=null)
        {
            int next=key??defaultKey;
            if(next==Value && Active) return true;
            Release();
            if(!Register(next)) { Active=Register(Value); return false; }
            Active=true;
            Value=next;
            Options.Write("Hotkey"+id,next);
            return true;
        }
        public void Release()
        {
            if(Active) Native.UnregisterHotKey(window,id);
            Active=false;
        }
    }
}
