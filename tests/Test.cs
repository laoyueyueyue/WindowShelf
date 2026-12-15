using System;
using System.Linq;
using System.Threading;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Interop;
using System.Windows.Threading;
using System.Runtime.InteropServices;
using Forms=System.Windows.Forms;
using WindowShelf;
using static WindowShelf.Native;

class Verify
{
    [DllImport("user32")] static extern bool PostMessage(IntPtr h,int msg,IntPtr w,IntPtr p);
    [DllImport("user32")] static extern bool IsZoomed(IntPtr h);
    static Drawer drawer;
    static void Pump(int ms=250)
    {
        var sw=Stopwatch.StartNew();
        do { Forms.Application.DoEvents(); Thread.Sleep(10); } while(sw.ElapsedMilliseconds<ms);
    }
    static void Check(bool ok,string what)
    {
        if(!ok) throw new Exception(what);
        Console.WriteLine("PASS "+what);
    }
    static T Find<T>(string name) where T:FrameworkElement => (T)drawer.FindName(name);
    static void Click(string name)
    {
        Find<Button>(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump();
    }
    static void Capture(string name)
    {
        Pump();
        var image=new RenderTargetBitmap((int)drawer.ActualWidth,(int)drawer.ActualHeight,96,96,PixelFormats.Pbgra32);
        image.Render(drawer);
        var encoder=new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using(var f=File.Create(name+".png")) encoder.Save(f);
    }
    static int Fixture()
    {
        var windows=Enumerable.Range(0,5).Select(i=>new Forms.Form{
            Text="WindowShelf QA "+i,Width=240,Height=90,StartPosition=Forms.FormStartPosition.Manual,Left=-5000,Top=-5000}).ToArray();
        windows[3].Text=windows[4].Text="";
        windows[4].FormBorderStyle=Forms.FormBorderStyle.FixedToolWindow;
        windows[4].ShowInTaskbar=false;
        for(int i=3;i<=4;i++) SetProp(windows[i].Handle,"WindowShelf.QA",(IntPtr)i);
        foreach(var w in windows) w.Show();
        windows[2].WindowState=Forms.FormWindowState.Minimized;
        int ticks=0;
        var timer=new Forms.Timer{Interval=50};
        timer.Tick+=(s,e)=>{
            windows[0].Text="WindowShelf QA 0  •  "+(++ticks);
            if(windows.All(w=>w.IsDisposed) || ticks>900) Forms.Application.Exit();
        };
        timer.Start();
        Forms.Application.Run();
        return 0;
    }
    static Process Start(string args) => Process.Start(new ProcessStartInfo(Rescue.Exe,args){CreateNoWindow=true,UseShellExecute=false});
    [STAThread] public static int Main(string[] args)
    {
        if(args.Length>0 && args[0]=="--desktop-test") {Thread.Sleep(6000);return 0;}
        if(args.Length>0 && (args[0]=="--watch" || args[0]=="--watch-retry")) {WindowShelf.Program.Main(args);return 0;}
        if(args.SequenceEqual(new[]{"--tray","--retry"}))
        {
            // Restrict the retry fixture to the window tagged by our own test child.
            var h=All().FirstOrDefault(x=>GetProp(x,"WindowShelf.QA.Fault")!=(IntPtr)0 &&
                Caption(x).StartsWith("WindowShelf QA "));
            if(h==IntPtr.Zero) return 7;
            var old=GetProp(h,"WindowShelf.QA.Fault");
            if(old==IntPtr.Zero || old!=GetProp(h,Marker)) return 8;
            RemoveProp(h,"WindowShelf.QA.Fault");
            Rescue.AfterFault=true;
            var recovered=new Shelf();
            recovered.ResumeStored(old.ToInt32());
            if(recovered.Items.Count!=1 || recovered.Items[0].Hwnd!=h) return 9;
            Thread.Sleep(900);
            Environment.Exit(Rescue.FaultCode);
        }
        if(args.Length>0 && args[0]=="fixture") return Fixture();
        if(args.Length>0 && (args[0]=="crash" || args[0]=="fault"))
        {
            var h=(IntPtr)long.Parse(args[1]);
            if(OwnerPid(h)!=int.Parse(args[2]) || !Caption(h).StartsWith("WindowShelf QA ")) return 2;
            if(!new Shelf().Store(new Entry(h))) return 3;
            Thread.Sleep(400);
            if(args[0]=="fault" && SetProp(h,"WindowShelf.QA.Fault",(IntPtr)Pid))
                Environment.Exit(Rescue.FaultCode);
            Environment.Exit(IsWindowVisible(h)?4:0);
        }

        IntPtr[] handles={};
        using(var fixture=Start("fixture"))
        try
        {
            for(int j=0;j<50;j++){
                Pump(80);
                handles=All().Where(h=>OwnerPid(h)==fixture.Id && Caption(h).StartsWith("WindowShelf QA ")).OrderBy(h=>Caption(h)).ToArray();
                if(handles.Length==3 && handles.All(Eligible)) break;
            }
            Check(handles.Length==3 && handles.All(Eligible),"3 fixture windows eligible");
            var a=handles[0];var b=handles[1];var c=handles[2];
            Check(!Rescue.Retryable(0,false,TimeSpan.FromHours(1)) &&
                !Rescue.Retryable(1,false,TimeSpan.Zero) &&
                !Rescue.Retryable(Rescue.FaultCode,true,TimeSpan.FromSeconds(10)) &&
                Rescue.Retryable(Rescue.FaultCode,true,TimeSpan.FromMinutes(3)),"no restart on exit; retry limit");
            using(var child=Start("fault "+a.ToInt64()+" "+fixture.Id))
            {
                Check(child.WaitForExit(8000) && child.ExitCode==Rescue.FaultCode,"simulated program fault");
                bool adopted=false;
                for(int j=0;j<100;j++)
                {
                    var owner=GetProp(a,Marker);
                    if(owner!=IntPtr.Zero && owner!=(IntPtr)child.Id && !IsWindowVisible(a)) adopted=true;
                    if(adopted && owner==IntPtr.Zero && IsWindowVisible(a)) break;
                    Pump(80);
                }
                Check(adopted,"fault retry reconnected the hidden fixture");
                Check(GetProp(a,Marker)==IntPtr.Zero && IsWindowVisible(a),"second fault restores instead of looping");
            }
            using(var child=Start("crash "+a.ToInt64()+" "+fixture.Id))
            {
                Check(child.WaitForExit(7000) && child.ExitCode==0,"abrupt host exit while stored");
                Pump(900);
                Check(IsWindowVisible(a) && GetProp(a,Marker)==IntPtr.Zero,"watcher recovery");
            }
            var shelf=new Shelf();
            var blank=All().Single(h=>OwnerPid(h)==fixture.Id && GetProp(h,"WindowShelf.QA")== (IntPtr)3);
            var tool=All().Single(h=>OwnerPid(h)==fixture.Id && GetProp(h,"WindowShelf.QA")== (IntPtr)4);
            handles=handles.Concat(new[]{blank,tool}).ToArray();
            Check(Caption(blank)=="" && Eligible(blank) && !Eligible(tool),"untitled main allowed, tool excluded");
            var untitled=new Entry(blank);
            Check(untitled.Title.Length>0 && shelf.Store(untitled),"untitled window has label and stores");
            Pump();
            Check(!IsWindowVisible(blank) && IsWindowVisible(tool),"untitled isolated");
            Check(SetProp(blank,Marker,(IntPtr)fixture.Id),"handoff prepared");
            shelf.Check();
            Check(shelf.Items.Count==0,"old owner releases handoff");
            shelf.ResumeStored(fixture.Id);
            Check(shelf.Items.Count==1 && shelf.Items[0].Hwnd==blank && !IsWindowVisible(blank) &&
                  GetProp(blank,Marker)==(IntPtr)Pid,"adoption without showing window");
            shelf.RestoreAll();
            Pump();
            shelf.Check();
            Check(IsWindowVisible(blank) && GetProp(blank,Marker)==IntPtr.Zero,"untitled restore");
            var first=new Entry(a);
            var third=new Entry(c);
            Check(shelf.Store(first),"hide request");
            Pump();
            shelf.Check();
            Check(!IsWindowVisible(a) && IsWindowVisible(b) && !Eligible(a),"single-window isolation");
            var old=Caption(a);
            Pump(350);
            Check(old!=Caption(a),"timer continued while hidden");
            Check(IsIconic(c) && shelf.Store(third),"minimized window accepted");
            Pump();
            shelf.Check();
            Check(!IsWindowVisible(c) && shelf.Items.Count==2,"batch hide");
            ShowWindowAsync(a,8);
            Pump();
            shelf.Check();
            Check(shelf.Items.Count==1 && GetProp(a,Marker)==IntPtr.Zero,"external re-show reconciled");
            shelf.RestoreAll();
            Pump();
            shelf.Check();
            Check(IsWindowVisible(c) && IsIconic(c) && shelf.Items.Count==0,"restore all preserves minimized state");
            Check(shelf.Store(new Entry(b)),"second hide");
            Pump();
            PostMessage(b,16,IntPtr.Zero,IntPtr.Zero);
            Pump();
            shelf.Check();
            Check(shelf.Items.Count==0 && OwnerPid(b)==0,"closed window removed");

            var app=new Application {ShutdownMode=ShutdownMode.OnExplicitShutdown};
            drawer=new Drawer();
            drawer.Open(true);
            Click("Pin");
            Pump(500);
            IntPtr handle=new WindowInteropHelper(drawer).Handle;
            Check(IsWindowVisible(handle) && (Style(handle)&ToolWindow)!=0 && (Style(handle)&0x40000)==0,"drawer has tool-window style");
            Check(!Eligible(handle),"own window excluded");
            PostMessage(handle,RegisterWindowMessage("TaskbarCreated"),IntPtr.Zero,IntPtr.Zero);
            Pump(1550);
            Check(IsWindowVisible(handle),"drawer survives taskbar recreation message");
            Capture("empty");
            Click("Gear");
            Capture("settings");
            Console.WriteLine("Hotkeys: "+string.Join(", ",new[]{"K0","K1","K2"}.Select(s=>Find<Button>(s).Content+" "+Find<Button>(s).ToolTip)));
            Click("Back");
            var pick=Find<Grid>("Home").Children.OfType<Button>().Last();
            pick.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
            Find<TextBox>("Filter").Text="ShelfTests.exe";
            Pump();
            Check(Find<ItemsControl>("Candidates").Items.Cast<Entry>().Any(i=>i.Hwnd==blank),
                "full executable name search includes untitled window");
            Find<TextBox>("Filter").Text="WindowShelf QA";
            Pump();
            var list=Find<ItemsControl>("Candidates");
            Check(list.Items.Count==2,"picker search finds only fixture windows");
            foreach(Entry row in list.Items) {
                Check(row.Pid==fixture.Id,"verified fixture pid");
                var holder=list.ItemContainerGenerator.ContainerFromItem(row);
                var box=(CheckBox)VisualTreeHelper.GetChild(holder,0);
                box.IsChecked=true;
                Pump(40);
            }
            Check(Find<Button>("StoreButton").IsEnabled && (string)Find<Button>("StoreButton").Content=="收纳选中的 2 个窗口",
                "selection count updates without a mouse click");
            Capture("picker");
            Click("StoreButton");
            Pump(500);
            Check(!IsWindowVisible(a) && !IsWindowVisible(c) && Find<TextBlock>("Total").Text=="2","drawer batch store");
            Capture("stored");
            PostMessage(handle,0x312,(IntPtr)3,IntPtr.Zero);
            Pump(700);
            Check(IsWindowVisible(a) && IsWindowVisible(c) && Find<TextBlock>("Total").Text=="0","restore shortcut handler");
            PostMessage(handle,0x312,(IntPtr)2,IntPtr.Zero);
            Pump();
            Check(!IsWindowVisible(handle),"toggle drawer off");
            drawer.Open(true); Pump(150);
            Check(IsWindowVisible(handle),"edge opening");
            Check(shelf.Store(new Entry(a)),"store before normal shutdown");
            Pump();
            Check(!IsWindowVisible(a),"hidden before normal shutdown");
            shelf.RestoreAll();
            Pump();
            Check(IsWindowVisible(a),"show request on normal shutdown");
            drawer.Cleanup();
            drawer=null;
            app.Shutdown();
            return 0;
        }
        catch(Exception ex) {Console.Error.WriteLine(ex); return 1;}
        finally
        {
            if(drawer!=null) drawer.Cleanup();
            foreach(var h in handles) if(OwnerPid(h)==fixture.Id) PostMessage(h,16,IntPtr.Zero,IntPtr.Zero);
        }
    }
}
