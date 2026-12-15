using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Collections.Generic;

namespace WindowShelf
{
    internal static class Native
    {
        internal static readonly int Pid = Process.GetCurrentProcess().Id;
        internal const string Marker = "WindowShelf.Stored.79FE3F59-4632-4BA2-B6D4-B34219F9DB28";
        internal const int ToolWindow = 0x80;
        [StructLayout(LayoutKind.Sequential)] internal struct Rect { internal int Left,Top,Right,Bottom; }
        internal delegate bool EnumProc(IntPtr hwnd, IntPtr arg);
        [DllImport("user32")] static extern bool EnumWindows(EnumProc callback, IntPtr arg);
        [DllImport("user32")] internal static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32")] internal static extern bool IsIconic(IntPtr h);
        [DllImport("user32")] static extern bool IsWindowEnabled(IntPtr h);
        [DllImport("user32")] internal static extern bool IsHungAppWindow(IntPtr h);
        [DllImport("user32")] static extern IntPtr GetShellWindow();
        [DllImport("user32",CharSet=CharSet.Unicode)] internal static extern int RegisterWindowMessage(string message);
        [DllImport("user32")] internal static extern IntPtr GetForegroundWindow();
        [DllImport("user32")] internal static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32")] static extern IntPtr GetWindow(IntPtr h, int flag);
        [DllImport("user32")] internal static extern bool ShowWindowAsync(IntPtr h, int cmd);
        [DllImport("user32", CharSet=CharSet.Unicode)] internal static extern bool SetProp(IntPtr h, string key, IntPtr data);
        [DllImport("user32", CharSet=CharSet.Unicode)] internal static extern IntPtr GetProp(IntPtr h, string key);
        [DllImport("user32", CharSet=CharSet.Unicode)] internal static extern IntPtr RemoveProp(IntPtr h, string key);
        [DllImport("user32")] static extern int GetWindowThreadProcessId(IntPtr h, out int pid);
        [DllImport("user32", CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder title, int size);
        [DllImport("user32", CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder name, int size);
        [DllImport("user32", EntryPoint="GetWindowLongW")] internal static extern int Style(IntPtr h, int index=-20);
        [DllImport("user32", EntryPoint="SetWindowLongW")] internal static extern int SetStyle(IntPtr h, int index, int style);
        [DllImport("dwmapi")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int cloaked, int size);
        [DllImport("user32")] internal static extern bool RegisterHotKey(IntPtr h, int id, uint mod, uint key);
        [DllImport("user32")] internal static extern bool UnregisterHotKey(IntPtr h, int id);
        [DllImport("user32")] internal static extern bool SetWindowPos(IntPtr h, IntPtr after, int x,int y,int w,int height,uint flags);
        [DllImport("user32")] internal static extern uint GetDpiForWindow(IntPtr h);
        [DllImport("user32")] internal static extern bool GetWindowRect(IntPtr h, out Rect rect);
        [DllImport("user32")] internal static extern bool GetCursorPos(out System.Drawing.Point p);
        [DllImport("user32")] internal static extern short GetAsyncKeyState(int key);
        [DllImport("user32",CharSet=CharSet.Unicode)] static extern IntPtr SendMessageTimeout(IntPtr h, uint msg, IntPtr wp, IntPtr lp, uint flags, uint ms, out IntPtr result);
        [DllImport("user32")] internal static extern bool AllowSetForegroundWindow(int pid);

        internal static IEnumerable<IntPtr> All()
        {
            var list = new List<IntPtr>();
            EnumWindows((h,a) => { list.Add(h); return true; }, IntPtr.Zero);
            return list;
        }

        internal static string Caption(IntPtr h)
        {
            var b = new StringBuilder(1024);
            GetWindowText(h,b,b.Capacity);
            return b.ToString().Trim();
        }

        internal static int OwnerPid(IntPtr h)
        {
            GetWindowThreadProcessId(h, out int id);
            return id;
        }

        internal static bool BlocksEdge(IntPtr active,System.Drawing.Rectangle screen)
        {
            if(active==IntPtr.Zero || active==GetShellWindow() || (Style(active)&ToolWindow)!=0 ||
                (Style(active,-16)&0xC00000)!=0) return false;
            var cls=new StringBuilder(256);
            GetClassName(active,cls,cls.Capacity);
            if(cls.ToString()=="WorkerW" || cls.ToString()=="Progman") return false;
            return GetWindowRect(active,out var rect) && rect.Left<=screen.Left && rect.Right>=screen.Right &&
                rect.Top<=screen.Top && rect.Bottom>=screen.Bottom;
        }

        internal static bool Eligible(IntPtr h)
        {
            if (h == IntPtr.Zero || h == GetShellWindow() || OwnerPid(h)==Pid ||
                !IsWindowVisible(h) || !IsWindowEnabled(h) || IsHungAppWindow(h) ||
                GetProp(h,Marker)!=IntPtr.Zero) return false;
            int style=Style(h);
            int windowStyle=Style(h,-16);
            if ((style & (ToolWindow|0x08000000))!=0 || (windowStyle&0x40000000)!=0 ||
                (GetWindow(h,4)!=IntPtr.Zero && (style&0x40000)==0)) return false;
            if (DwmGetWindowAttribute(h,14,out int cloaked,4)==0 && cloaked!=0) return false;
            var name=new StringBuilder(256);
            GetClassName(h,name,name.Capacity);
            switch (name.ToString())
            {
                case "Shell_TrayWnd": case "Shell_SecondaryTrayWnd": case "Progman":
                case "WorkerW": case "Windows.UI.Core.CoreWindow": case "#32768":
                case "MultitaskingViewFrame": case "TaskSwitcherWnd": case "XamlExplorerHostIslandWindow":
                    return false;
            }
            if(Caption(h).Length!=0) return true;
            // Custom-drawn titles can leave GetWindowText empty. Keep this
            // fallback limited to normal top-level application windows.
            const int WS_EX_APPWINDOW=0x40000, WS_CAPTION=0xC00000, WS_SYSMENU=0x80000;
            bool mainStyle=(style&WS_EX_APPWINDOW)!=0 ||
                (windowStyle&(WS_CAPTION|WS_SYSMENU))==(WS_CAPTION|WS_SYSMENU);
            return mainStyle && GetWindow(h,4)==IntPtr.Zero &&
                GetWindowRect(h,out var r) && r.Right>r.Left && r.Bottom>r.Top;
        }

        internal static string UntitledName(string path,string processName)
        {
            try
            {
                var file=FileVersionInfo.GetVersionInfo(path);
                foreach(var label in new[]{file.ProductName,file.FileDescription})
                    if(!string.IsNullOrWhiteSpace(label)) return label.Trim();
                var dir=new FileInfo(path).Directory;
                if(dir!=null && dir.Name.Equals("bin",StringComparison.OrdinalIgnoreCase)
                    && dir.Parent!=null && dir.Parent.Parent!=null)
                    return dir.Parent.Name;
            }
            catch(Exception) { } // The process may have exited or restrict access.
            return processName+"（无标题窗口）";
        }

        internal static ImageSource AppIcon(IntPtr h, int pid)
        {
            try
            {
                SendMessageTimeout(h,0x7F,(IntPtr)1,IntPtr.Zero,2,60,out var icon);
                if (icon!=IntPtr.Zero) return Bitmap(icon);
                using(var p=Process.GetProcessById(pid))
                using(var app=System.Drawing.Icon.ExtractAssociatedIcon(p.MainModule.FileName))
                    if (app!=null) return Bitmap(app.Handle);
            }
            catch (Exception) { } // Exited, inaccessible or packaged process.
            return Bitmap(System.Drawing.SystemIcons.Application.Handle);
        }

        static BitmapSource Bitmap(IntPtr icon)
        {
            var source=Imaging.CreateBitmapSourceFromHIcon(icon,System.Windows.Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            return source;
        }
    }

    internal sealed class Entry
    {
        public IntPtr Hwnd {get;}
        public int Pid {get;}
        public string Title {get;}
        public string App {get;}
        public ImageSource Icon {get;}
        public bool Selected {get;set;}
        public DateTime Added;
        public bool Hidden;
        public bool Restoring;
        public bool Activate;
        public Entry(IntPtr h)
        {
            Hwnd=h;
            Pid=Native.OwnerPid(h);
            Title=Native.Caption(h);
            App="应用窗口";
            string path=null;
            try
            {
                using(var p=Process.GetProcessById(Pid))
                {
                    App=p.ProcessName;
                    if(Title.Length==0) path=p.MainModule.FileName;
                }
            }
            catch(Exception) { }
            if(Title.Length==0) Title=Native.UntitledName(path,App);
            Icon=Native.AppIcon(h,Pid);
        }
    }
}
