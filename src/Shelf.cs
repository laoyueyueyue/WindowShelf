using System;
using System.Diagnostics;
using System.Threading;
using System.Collections.Generic;
using static WindowShelf.Native;

namespace WindowShelf
{
    internal static class Rescue
    {
        internal static string Exe => System.Reflection.Assembly.GetEntryAssembly().Location;
        internal const int FaultCode=0x5753;
        internal static bool AfterFault;
        static Process guard;
        static EventWaitHandle stop;
        internal static bool Ready
        {
            get { try {return guard!=null && !guard.HasExited;} catch {return false;} }
        }

        // The helper acquires a process handle before we allow the first hide.
        internal static bool Ensure()
        {
            if (Ready) return true;
            try
            {
                ReleaseIdle();
                string signal=@"Local\WindowShelf.Ready."+Guid.NewGuid().ToString("N");
                using(var ready=new EventWaitHandle(false,EventResetMode.ManualReset,signal))
                {
                    stop=new EventWaitHandle(false,EventResetMode.ManualReset,signal+".stop");
                    string mode=AfterFault?"--watch-retry ":"--watch ";
                    guard=Process.Start(new ProcessStartInfo(Exe,mode+Pid+" "+signal)
                        {UseShellExecute=false,CreateNoWindow=true});
                    if(ready.WaitOne(3500) && Ready) return true;
                }
            }
            catch(Exception ex) { Diagnostics.Write("helper start failed",ex); }
            ReleaseIdle();
            return false;
        }

        internal static void ReleaseIdle()
        {
            stop?.Set();
            stop?.Dispose();
            guard?.Dispose();
            stop=null;
            guard=null;
        }

        internal static bool Retryable(int code,bool retry,TimeSpan uptime)
        {
            // Only program faults. Explicit exit, session end and administrative
            // termination must leave the app stopped.
            if(retry && uptime<TimeSpan.FromMinutes(2)) return false;
            return code==FaultCode || code==unchecked((int)0xe0434352) || code==unchecked((int)0xc0000005);
        }

        internal static void Watch(int pid, string signal,bool retry)
        {
            var uptime=Stopwatch.StartNew();
            int code;
            try
            {
                using(var p=Process.GetProcessById(pid))
                using(var ready=EventWaitHandle.OpenExisting(signal))
                using(var done=EventWaitHandle.OpenExisting(signal+".stop"))
                using(var exited=new ManualResetEvent(false))
                {
                    exited.SafeWaitHandle=new Microsoft.Win32.SafeHandles.SafeWaitHandle(p.Handle,false);
                    if (!string.Equals(p.MainModule.FileName,Exe,StringComparison.OrdinalIgnoreCase)) return;
                    ready.Set();
                    if(WaitHandle.WaitAny(new WaitHandle[]{exited,done})==1) return;
                    code=p.ExitCode;
                }
            }
            catch(Exception ex) {Diagnostics.Write("helper wait failed",ex);return;}
            Diagnostics.Write($"main {pid} ended code=0x{code:X8}");
            if(Retryable(code,retry,uptime.Elapsed))
            {
                try
                {
                    Diagnostics.Write("retry after program fault");
                    using(var next=Process.Start(new ProcessStartInfo(Exe,"--tray --retry"){UseShellExecute=false}))
                    {
                        // Give a replacement a chance to adopt the tagged windows.
                        // Only restore those still tagged with the dead owner's PID.
                        for(int i=0;i<50 && !next.WaitForExit(100);i++)
                        {
                            bool remaining=false;
                            foreach(var h in All())
                                if(GetProp(h,Marker)==(IntPtr)pid) {remaining=true; break;}
                            if(!remaining) break;
                        }
                    }
                }
                catch(Exception ex) {Diagnostics.Write("retry launch failed",ex);}
            }
            Recover(pid);
        }

        // A window property belongs to one HWND lifetime. Reused handles don't inherit it.
        internal static void Recover(int owner=0)
        {
            for(int pass=0;pass<16;pass++)
            {
                bool pending=false;
                foreach(var h in All())
                {
                    int tag=GetProp(h,Marker).ToInt32();
                    if(tag<=0 || (owner!=0 && tag!=owner)) continue;
                    if(IsWindowVisible(h))
                    {
                        if (pass>0) RemoveProp(h,Marker);
                        else pending=true;
                    }
                    else
                    {
                        if(pass%5==0) ShowWindowAsync(h,8); // SW_SHOWNA preserves maximization
                        pending=true;
                    }
                }
                if(!pending) break;
                Thread.Sleep(100);
            }
        }
    }

    internal sealed class Shelf
    {
        internal readonly List<Entry> Items=new List<Entry>();
        internal event Action Changed=delegate {};
        internal event Action<string> Warning=delegate {};
        static readonly IntPtr tag=(IntPtr)Pid;
        static bool Matches(Entry item) => OwnerPid(item.Hwnd)==item.Pid && GetProp(item.Hwnd,Marker)==tag;

        internal void Reconnect()
        {
            var previous=new HashSet<int>();
            foreach(var h in All())
            {
                int owner=GetProp(h,Marker).ToInt32();
                if(owner>0 && owner!=Pid) previous.Add(owner);
            }
            foreach(int owner in previous) ResumeStored(owner);
            Diagnostics.Write("reconnected count="+Items.Count);
        }

        // An explicit update handoff adopts only windows already marked by WindowShelf.
        internal void ResumeStored(int priorOwner)
        {
            if(priorOwner<=0 || priorOwner==Pid) return;
            foreach(var h in All())
            {
                var previous=GetProp(h,Marker);
                if(previous!=(IntPtr)priorOwner) continue;
                if(IsWindowVisible(h)) {RemoveProp(h,Marker); continue;}
                var item=new Entry(h) { Hidden=true, Added=DateTime.UtcNow };
                bool ready=Rescue.Ensure();
                if(GetProp(h,Marker)!=previous || OwnerPid(h)!=item.Pid) continue;
                if(!ready || !SetProp(h,Marker,tag))
                {
                    ShowWindowAsync(h,8);
                    Warning("未能接管窗口，已请求重新显示。");
                    continue;
                }
                Items.Add(item);
            }
            Changed();
        }

        internal bool Store(Entry item)
        {
            IntPtr h=item.Hwnd;
            if (!Eligible(h) || OwnerPid(h)!=item.Pid)
            {
                Warning("该窗口已变化或正在忙碌，未收纳。");
                return false;
            }
            if (!Rescue.Ensure())
            {
                Warning("未能启动恢复保护，已取消收纳。");
                return false;
            }
            if(!Eligible(h) || OwnerPid(h)!=item.Pid || !SetProp(h,Marker,tag))
            {
                Warning("窗口已变化、正在忙碌或权限较高，未收纳。");
                return false;
            }
            if(!ShowWindowAsync(h,0))
            {
                RemoveProp(h,Marker);
                Warning("窗口未接受隐藏请求。");
                return false;
            }
            item.Added=DateTime.UtcNow;
            Items.Insert(0,item);
            Changed();
            return true;
        }

        internal void Restore(Entry item, bool activate=true)
        {
            if(!Items.Contains(item)) return;
            if(!Matches(item)) {Drop(item); return;}
            item.Restoring=true;
            item.Activate=activate;
            item.Added=DateTime.UtcNow;
            // SW_RESTORE only for a minimized window. Restoring a maximized
            // window with SW_RESTORE would inadvertently unmaximize it.
            ShowWindowAsync(item.Hwnd,activate && IsIconic(item.Hwnd) ? 9 : 8);
        }

        internal void RestoreAll()
        {
            foreach(var item in Items.ToArray()) Restore(item,false);
        }

        void Drop(Entry e)
        {
            if(Matches(e)) RemoveProp(e.Hwnd,Marker);
            Items.Remove(e);
            Changed();
        }

        internal void Check()
        {
            if(Items.Count!=0 && !Rescue.Ready && !Rescue.Ensure())
            {
                // Don't reset a pending restore's timeout on every timer tick.
                foreach(var item in Items.ToArray()) if(!item.Restoring) Restore(item,false);
                Warning("恢复保护已停止，正在还原窗口。");
            }
            foreach(var item in Items.ToArray())
            {
                if(!Matches(item)) {Drop(item); continue;}
                bool visible=IsWindowVisible(item.Hwnd);
                var elapsed=(DateTime.UtcNow-item.Added).TotalMilliseconds;
                if(item.Restoring)
                {
                    if(visible && (!item.Activate || !IsIconic(item.Hwnd)))
                    {
                        if(item.Activate) SetForegroundWindow(item.Hwnd);
                        Drop(item);
                    }
                    else if(elapsed>2500)
                    {
                        item.Restoring=false;
                        Warning("该窗口尚未响应，请稍后再试。");
                    }
                }
                else if(!visible) item.Hidden=true;
                else if(item.Hidden || elapsed>2000)
                {
                    if(!item.Hidden && IsHungAppWindow(item.Hwnd)) continue;
                    if(!item.Hidden) Warning("应用仍在显示，未能收纳该窗口。");
                    Drop(item);
                }
            }
        }
    }
}
