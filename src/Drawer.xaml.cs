using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Forms=System.Windows.Forms;
using Drawing=System.Drawing;
using static WindowShelf.Native;

namespace WindowShelf
{
    public partial class Drawer : Window
    {
        readonly Shelf shelf=new Shelf();
        readonly Forms.NotifyIcon tray;
        readonly Forms.ContextMenuStrip menu=new Forms.ContextMenuStrip();
        readonly Drawing.Icon icon;
        readonly IntPtr handle;
        readonly Shortcut[] shortcuts;
        readonly Button[] keys;
        readonly DispatcherTimer timer=new DispatcherTimer();
        readonly int[] dwell={300,500,900};
        readonly System.Diagnostics.Stopwatch clock=System.Diagnostics.Stopwatch.StartNew();
        readonly int taskbarCreated=RegisterWindowMessage("TaskbarCreated");
        long entered=-1, left=-1, noticeUntil, checkAt, suppressUntil, helperCheck=10000, trayRefresh=-1;
        bool edgeOpen, loaded, exiting, pinned;
        int recording=-1;
        List<Entry> available=new List<Entry>();
        static Visibility When(bool enabled)=>enabled?Visibility.Visible:Visibility.Collapsed;

        public Drawer()
        {
            InitializeComponent();
            handle=new WindowInteropHelper(this).EnsureHandle();
            SetStyle(handle,-20,(Style(handle)|ToolWindow)&~0x40000);
            HwndSource.FromHwnd(handle).AddHook(Hook);
            keys=new[]{K0,K1,K2};
            shortcuts=new[]{new Shortcut(handle,1,'H'), new Shortcut(handle,2,'B'),new Shortcut(handle,3,'U')};
            var frames=System.Windows.Media.Imaging.BitmapDecoder.Create(
                new Uri("pack://application:,,,/后台收纳箱;component/Shelf.ico"),
                System.Windows.Media.Imaging.BitmapCreateOptions.None,
                System.Windows.Media.Imaging.BitmapCacheOption.OnLoad).Frames;
            Logo.Source=frames.OrderBy(f=>Math.Abs(f.PixelWidth-64)).First();
            Edge.SelectedIndex=Math.Max(0,Math.Min(2,Options.Read("Edge",0)));
            Delay.SelectedIndex=Math.Max(0,Math.Min(2,Options.Read("Delay",1)));
            Startup.IsChecked=Options.AutoStart;
            loaded=true;
            Labels();

            icon=Drawing.Icon.ExtractAssociatedIcon(Rescue.Exe);
            menu.Items.Add("打开收纳箱",null,(s,e)=>Open());
            menu.Items.Add("选择窗口收纳…",null,(s,e)=>{Open();PickClick(null,null);});
            menu.Items.Add("全部恢复",null,(s,e)=>RestoreAll());
            menu.Items.Add("设置",null,(s,e)=>{Open();SettingsClick(null,null);});
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add("恢复所有窗口并退出",null,ExitClick);
            menu.Opening+=(s,e)=>menu.Items[2].Enabled=shelf.Items.Count>0;
            tray=new Forms.NotifyIcon{Icon=icon,Text="后台收纳箱",ContextMenuStrip=menu,Visible=true};
            tray.MouseClick+=(s,e)=>{if(e.Button==Forms.MouseButtons.Left) Open();};
            shelf.Changed+=RefreshHome;
            shelf.Warning+=Warn;
            RefreshHome();
            PreviewKeyDown+=KeyDownHandler;
            PreviewMouseDown+=(s,e)=>edgeOpen=false;
            Deactivated+=(s,e)=>Dispatcher.BeginInvoke(new Action(()=>{
                if(IsVisible && !IsActive && !edgeOpen && !pinned && !Edge.IsDropDownOpen && !Delay.IsDropDownOpen) Dismiss();
            }));
            Closing+=(s,e)=>{ if(!exiting && !Dispatcher.HasShutdownStarted) {e.Cancel=true;Dismiss();} };
            Application.Current.SessionEnding+=(s,e)=>{Diagnostics.Write("session ending");exiting=true;shelf.RestoreAll();};
            timer.Interval=TimeSpan.FromMilliseconds(100);
            timer.Tick+=Tick;
            timer.Start();
            if(shortcuts.Any(k=>!k.Active)) Warn("有快捷键已被占用，请在设置里更换。");
        }

        IntPtr Hook(IntPtr h,int msg,IntPtr wp,IntPtr lp,ref bool handled)
        {
            if(taskbarCreated!=0 && msg==taskbarCreated)
            {
                trayRefresh=clock.ElapsedMilliseconds+1200;
                entered=left=-1;
            }
            if(msg!=0x312) return IntPtr.Zero;
            handled=true;
            if(recording>=0) {Warn("该组合已绑定，请换一个。");return IntPtr.Zero;}
            switch(wp.ToInt32())
            {
                case 1:
                    IntPtr target=GetForegroundWindow();
                    if(!Eligible(target)) Warn("请先选中一个普通应用窗口，再按收纳快捷键。");
                    else if(shelf.Store(new Entry(target)) && edgeOpen) Dismiss();
                    break;
                case 2: if(IsVisible) Dismiss(); else Open(); break;
                case 3: RestoreAll(); break;
            }
            return IntPtr.Zero;
        }

        void Warn(string text)
        {
            if(IsVisible)
            {
                Message.Text=text;
                Notice.Visibility=Visibility.Visible;
                noticeUntil=clock.ElapsedMilliseconds+3200;
            }
            else tray.ShowBalloonTip(3200,"后台收纳箱",text,Forms.ToolTipIcon.Info);
        }

        void Tick(object sender,EventArgs e)
        {
            long now=clock.ElapsedMilliseconds;
            if(now>=noticeUntil && Notice.Visibility==Visibility.Visible) Notice.Visibility=Visibility.Collapsed;
            if(shelf.Items.Count>0 && now>=checkAt)
            {
                shelf.Check();
                checkAt=now+(shelf.Items.Any(i=>!i.Hidden || i.Restoring)?100:950);
            }
            if(now>=helperCheck)
            {
                helperCheck=now+30000;
                if(!Rescue.Ready && !Rescue.Ensure()) Diagnostics.Write("helper unavailable");
            }
            if(trayRefresh>=0 && now>=trayRefresh && !exiting)
            {
                trayRefresh=-1;
                try
                {
                    tray.Visible=false;
                    tray.Visible=true;
                    Diagnostics.Write("taskbar recreated; tray registered");
                }
                catch(Exception ex) { Diagnostics.Write("tray registration failed",ex); }
            }
            if(Edge.SelectedIndex==2 || now<suppressUntil || menu.Visible || (IsVisible && (!edgeOpen || pinned))) return;
            if(!GetCursorPos(out var p)) return;
            if(IsVisible)
            {
                if(edgeOpen && GetWindowRect(handle,out var r))
                {
                    if(p.X<r.Left-12 || p.X>r.Right+12 || p.Y<r.Top-8 || p.Y>r.Bottom+8)
                    {
                        if(left<0) left=now;
                        if(now-left>=450) Dismiss();
                    }
                    else left=-1;
                }
                return;
            }
            var b=Forms.Screen.FromPoint(p).Bounds;
            int distance=Edge.SelectedIndex==1?p.X-b.Left:b.Right-1-p.X;
            if(distance>2 || Math.Abs(p.Y-(b.Top+b.Height/2))>b.Height/6 ||
                GetAsyncKeyState(1)<0 || GetAsyncKeyState(2)<0)
            {entered=-1;return;}
            if(entered<0) entered=now;
            if(now-entered>=dwell[Delay.SelectedIndex])
            {
                // Don't intercept full-screen video and games.
                if(BlocksEdge(GetForegroundWindow(),b)) return;
                Open(true);
            }
        }

        public void Open(bool byEdge=false)
        {
            if(exiting) return;
            entered=left=-1;
            edgeOpen=byEdge;
            HomeClick(null,null);
            shelf.Check();
            GetCursorPos(out var p);
            var area=Forms.Screen.FromPoint(p).WorkingArea;
            ShowActivated=!byEdge;
            Position(area);
            if(!IsVisible) Show();
            Position(area);
            if(!byEdge) {Activate();SetForegroundWindow(handle);}
            if(SystemParameters.ClientAreaAnimation)
            {
                Slide.BeginAnimation(TranslateTransform.XProperty,new DoubleAnimation(
                    Edge.SelectedIndex==1?-44:44,0,TimeSpan.FromMilliseconds(185))
                    { EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut} });
                Panel.BeginAnimation(OpacityProperty,new DoubleAnimation(0,1,TimeSpan.FromMilliseconds(145)));
            }
            if(shortcuts.Any(k=>!k.Active)) Warn("有快捷键已被占用，请在设置里更换。");
        }

        void Position(Drawing.Rectangle area)
        {
            double scale=Math.Max(1,GetDpiForWindow(handle)/96d);
            Height=Math.Min(576,area.Height/scale);
            Width=Math.Min(400,area.Width/scale);
            int w=(int)Math.Round(Width*scale), height=(int)Math.Round(Height*scale);
            SetWindowPos(handle,IntPtr.Zero,Edge.SelectedIndex==1?area.Left:area.Right-w,
                area.Top+(area.Height-height)/2,w,height,0x14);
        }

        void Dismiss()
        {
            if(pinned) PinClick(null,null);
            recording=-1;
            edgeOpen=false;
            entered=left=-1;
            suppressUntil=clock.ElapsedMilliseconds+800;
            Notice.Visibility=Visibility.Collapsed;
            Hide();
            available.Clear();
            Candidates.ItemsSource=null;
        }
        void DismissClick(object s,RoutedEventArgs e)=>Dismiss();
        void PinClick(object s,RoutedEventArgs e)
        {
            pinned=!pinned;
            Pin.Content=pinned?"\uE77A":"\uE718";
            Pin.ToolTip=pinned?"取消固定":"保持抽屉展开";
            Pin.Background=pinned?new SolidColorBrush(Color.FromRgb(192,232,226)):Brushes.Transparent;
        }

        void Navigate(FrameworkElement page,string title)
        {
            recording=-1;
            Heading.Text=title;
            Home.Visibility=Logo.Visibility=Gear.Visibility=When(page==Home);
            Back.Visibility=When(page!=Home);
            Picker.Visibility=When(page==Picker);
            Settings.Visibility=When(page==Settings);
            Notice.Visibility=Visibility.Collapsed;
            if(page!=Picker) {available.Clear();Candidates.ItemsSource=null;}
        }
        void HomeClick(object s,RoutedEventArgs e) => Navigate(Home,"后台收纳箱");
        void RefreshHome()
        {
            int n=shelf.Items.Count;
            Total.Text=n.ToString();
            Empty.Visibility=When(n==0);
            AllButton.IsEnabled=n>0;
            StoredList.ItemsSource=shelf.Items.ToArray();
            tray.Text="后台收纳箱 · 已收纳 "+n+" 个窗口";
            checkAt=0;
        }

        void RestoreClick(object s,RoutedEventArgs e)
        {
            var item=(Entry)((Button)s).DataContext;
            Dismiss();
            shelf.Restore(item);
            checkAt=0;
        }
        internal void ResumeStored(int priorOwner) => shelf.ResumeStored(priorOwner);
        internal void Reconnect() => shelf.Reconnect();
        public void RestoreAll()
        {
            shelf.RestoreAll();
            checkAt=0;
        }
        void AllClick(object s,RoutedEventArgs e)=>RestoreAll();
        void PickClick(object s,RoutedEventArgs e)
        {
            Navigate(Picker,"选择窗口");
            Filter.Clear();
            RefreshClick(s,e);
            Filter.Focus();
        }
        void RefreshClick(object s,RoutedEventArgs e)
        {
            var selected=available.Where(x=>x.Selected).ToList();
            available=All().Where(Eligible).Select(h=>new Entry(h)).ToList();
            foreach(var item in available)
                item.Selected=selected.Any(i=>i.Hwnd==item.Hwnd && i.Pid==item.Pid);
            FilterChanged(null,null);
        }
        void FilterChanged(object s,TextChangedEventArgs e)
        {
            string q=Filter.Text.Trim();
            Placeholder.Visibility=When(Filter.Text.Length==0);
            var rows=available.Where(i=>(i.Title+" "+i.App+".exe").IndexOf(q,StringComparison.CurrentCultureIgnoreCase)>=0).ToArray();
            Candidates.ItemsSource=rows;
            NoMatch.Visibility=When(rows.Length==0);
            CandidateScroll.ScrollToTop();
            SelectionUpdated(null,null);
        }
        void SelectionUpdated(object s,RoutedEventArgs e)
        {
            int n=available.Count(i=>i.Selected);
            StoreButton.Content=n==0?"请选择要收纳的窗口":"收纳选中的 "+n+" 个窗口";
            StoreButton.IsEnabled=n>0;
        }
        void StoreClick(object s,RoutedEventArgs e)
        {
            var chosen=available.Where(i=>i.Selected).ToArray();
            HomeClick(null,null);
            int failed=chosen.Count(i=>!shelf.Store(i));
            if(failed>1) Warn(failed+" 个窗口未能收纳，请检查权限或窗口状态。");
        }
        void SettingsClick(object s,RoutedEventArgs e)
        {
            Navigate(Settings,"设置");
            Labels();
        }
        void Labels()
        {
            for(int i=0;i<keys.Length;i++)
            {
                keys[i].Content=i==recording?"请按下组合键":shortcuts[i].Label;
                keys[i].ToolTip=shortcuts[i].Active?"点击修改":"注册失败，请更换";
                keys[i].Foreground=shortcuts[i].Active?(Brush)Resources["Teal"]:Brushes.Firebrick;
            }
            Hint.Text=shortcuts[0].Active?"在目标窗口按 "+shortcuts[0].Label+" 快速收纳":"点击下方按钮选择要收纳的窗口";
            HotLabel.Text=shortcuts[1].Active?shortcuts[1].Label:"托盘打开";
            EdgeLabel.Text=Edge.SelectedIndex==2?"系统托盘已启用":(Edge.SelectedIndex==0?"右":"左")+"侧边缘停留 "+dwell[Delay.SelectedIndex]/1000.0+" 秒";
            Delay.IsEnabled=Edge.SelectedIndex!=2;
        }
        void ChangeSetting(object s,SelectionChangedEventArgs e)
        {
            if(!loaded) return;
            try {Options.Write("Edge",Edge.SelectedIndex);Options.Write("Delay",Delay.SelectedIndex);}
            catch(Exception) { Warn("设置无法保存，重启后将还原。"); }
            Labels();
        }
        void StartupClick(object s,RoutedEventArgs e)
        {
            try {Options.AutoStart=Startup.IsChecked==true;}
            catch(Exception) {Startup.IsChecked=Options.AutoStart; Warn("无法修改当前用户的登录启动项。");}
        }
        void RecordClick(object s,RoutedEventArgs e)
        {
            int index=Array.IndexOf(keys,(Button)s);
            recording=recording==index?-1:index;
            Labels();
        }
        void DefaultClick(object s,RoutedEventArgs e)
        {
            recording=-1;
            foreach(var key in shortcuts) key.Release();
            try {foreach(var key in shortcuts) if(!key.Update()) Warn("默认组合已被占用，请更换快捷键。");}
            catch(Exception) { Warn("设置未保存。"); }
            Labels();
        }
        void KeyDownHandler(object s,KeyEventArgs e)
        {
            var key=e.Key==Key.System?e.SystemKey:e.Key;
            if(key==Key.Escape)
            {
                if(Edge.IsDropDownOpen || Delay.IsDropDownOpen) return;
                if(recording>=0) {recording=-1;Labels();}
                else if(Home.Visibility==Visibility.Visible) Dismiss();
                else HomeClick(null,null);
                e.Handled=true;
            }
            else if(recording>=0)
            {
                e.Handled=true;
                var mod=(int)Keyboard.Modifiers;
                var vk=KeyInterop.VirtualKeyFromKey(key);
                if(vk>=160 && vk<=165) return;
                if((mod&3)==0 || (mod&8)!=0 || !(vk==32 || (vk>=65 && vk<=90) || (vk>=112 && vk<=123)))
                {Warn("请用 Ctrl 或 Alt 搭配字母、空格或 F1–F12，可加 Shift。");return;}
                try
                {
                    if(!shortcuts[recording].Update(mod*256+vk)) Warn("该组合已被占用，请换一个。");
                }
                catch(Exception) {Warn("设置未保存。");}
                recording=-1;
                Labels();
            }
        }

        void ExitClick(object s,EventArgs e)
        {
            Diagnostics.Write("exit requested");
            exiting=true;
            Application.Current.Shutdown();
        }
        internal void Cleanup()
        {
            exiting=true;
            timer.Stop();
            foreach(var key in shortcuts) key.Release();
            shelf.RestoreAll();
            tray.Visible=false;
            tray.Dispose();
            menu.Dispose();
            icon?.Dispose();
        }
    }
}
