using System.Drawing;
using System.Runtime.InteropServices;
using WindowState=System.Windows.WindowState;
using System.Windows.Threading;
using Forms=System.Windows.Forms;
using Microsoft.Web.WebView2.Core;

namespace PokeDesk;

// 单个原生顶层窗口承载 WebView2。像素布局与窗口圆角交给系统，页面仍由浏览器的 GPU 合成。
internal sealed partial class DeskWindow : Forms.NativeWindow
{
    private readonly Dispatcher _dispatcher=Dispatcher.CurrentDispatcher;
    private CoreWebView2Controller? _controller;
    private CoreWebView2? _view;
    internal CoreWebView2 View=>_view??throw new InvalidOperationException();
    internal event Action<CoreWebView2>? BrowserCreated;
    internal event Action? FirstFrame;
    private IntPtr _hwnd=>Handle;
    internal int Dpi=>Handle==IntPtr.Zero?(int)GetDpiForSystem():(int)GetDpiForWindow(Handle);
    private int Px(double value)=>(int)Math.Round(value*Dpi/96.0);
    private bool IsActive=>GetForegroundWindow()==Handle;
    private bool IsVisible=>IsWindowVisible(Handle);
    private bool _dark;
    private Rectangle _normal;
    private WindowState _lastState;
    private bool _painted;
    private long _lastResume;
    private Rectangle _viewport;
    internal WindowState WindowState
    {
        get=>IsIconic(Handle)?WindowState.Minimized:IsZoomed(Handle)?WindowState.Maximized:WindowState.Normal;
        set=>ShowWindow(Handle,value==WindowState.Minimized?6:value==WindowState.Maximized?3:9);
    }
    internal void SetLogicalSize(int? width=null,int? height=null)
    {
        var bounds=Bounds;
        SetWindowPos(Handle,0,0,0,width.HasValue?Px(width.Value):bounds.Width,
            height.HasValue?Px(height.Value):bounds.Height,0x16);
    }
    internal Rectangle Bounds=>GetWindowRect(Handle,out var r)?Rectangle.FromLTRB(r.Left,r.Top,r.Right,r.Bottom):Rectangle.Empty;
    private bool Topmost {set=>SetWindowPos(Handle,value?-1:-2,0,0,0,0,0x13);}
    private string Title {set=>SetWindowText(Handle,value);}

    [StructLayout(LayoutKind.Sequential)]
    private struct Margins {public int Left,Right,Top,Bottom;}
    [StructLayout(LayoutKind.Sequential)]
    private struct MinMax {public NativePoint Reserved,MaxSize,MaxPosition,MinTrack,MaxTrack;}
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr h,int command);
    [DllImport("user32.dll")] private static extern bool InvalidateRect(IntPtr h,IntPtr r,bool erase);
    [DllImport("user32.dll")] private static extern bool UpdateWindow(IntPtr h);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr h);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr h);
    [DllImport("user32.dll")] private static extern uint GetDpiForSystem();
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern bool SetWindowText(IntPtr h,string text);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern IntPtr SendMessage(IntPtr h,uint msg,IntPtr w,IntPtr l);
    [DllImport("user32.dll")] private static extern int FillRect(IntPtr dc,ref NativeRect rect,IntPtr brush);
    [DllImport("gdi32.dll")] private static extern IntPtr GetStockObject(int index);
    [DllImport("dwmapi.dll")] private static extern int DwmExtendFrameIntoClientArea(IntPtr h,ref Margins margins);

    // WebView2 对视口的逻辑宽度向上取整。原生下限向下取整，避免 150% 下 461 变成 462。
    private int MinimumWidthPx=>(int)Math.Floor((_session?.Settings.Value.MinimumWidth()??Preferences.ChatMinimum)*Dpi/96.0);

    // 重新显示边栏时只补不足的宽度。窗口靠右时向左让出空间，保持在原屏幕内。
    private void MakeRoomForSidebar()
    {
        if(WindowState!=WindowState.Normal)return;
        var bounds=Bounds;
        int width=MinimumWidthPx;
        if(bounds.Width>=width)return;
        var work=Forms.Screen.FromHandle(Handle).WorkingArea;
        int left=Math.Min(bounds.Left,work.Right-width);
        SetWindowPos(Handle,0,left,bounds.Top,width,bounds.Height,0x14);
    }

    private void ConfigureFrame()
    {
        var config=_settings.Value;
        _dark=IsDark();
        var screen=Forms.Screen.PrimaryScreen??Forms.Screen.AllScreens[0];
        var point=new Point(Px(config.Left??0),Px(config.Top??0));
        if(config.Left.HasValue&&config.Top.HasValue)screen=Forms.Screen.FromPoint(point);
        var work=screen.WorkingArea;
        int width=config.Width<=config.MinimumWidth()?MinimumWidthPx:Px(config.Width);
        var size=new Size(Math.Min(width,work.Width),Math.Min(Px(config.Height),work.Height));
        var visible=Rectangle.Intersect(work,new Rectangle(point,new Size(size.Width,Px(70))));
        if(!config.Left.HasValue||!config.Top.HasValue||visible.Width<Px(70)||visible.Height<Px(48))
            point=new Point(work.Left+(work.Width-size.Width)/2,work.Top+(work.Height-size.Height)/2);
        if(_isolated)point=new Point(Forms.SystemInformation.VirtualScreen.Left-Px(3000),0);
        _normal=new Rectangle(point,size);
        SetWindowPos(Handle,0,point.X,point.Y,size.Width,size.Height,0x14);
        var inset=new Margins{Left=1,Right=1,Top=1,Bottom=1};
        DwmExtendFrameIntoClientArea(Handle,ref inset);
        using(var data=Resource("App.ico"))_icon=new Icon(data,32,32);
        SendMessage(Handle,0x80,0,_icon.Handle);SendMessage(Handle,0x80,1,_icon.Handle);
        if(config.Pin&&!_isolated)Topmost=true;
        UpdateFrame();
    }
    internal void Run()
    {
        _=StartView();
        Dispatcher.Run();
    }
    private void ShowFrame()
    {
        if(_launch.StartInTray){SetupTray();return;}
        ShowWindow(Handle,_isolated?4:5);
        InvalidateRect(Handle,0,true);
        UpdateWindow(Handle);
        SetupTray();
    }
    internal static void PrepareThread()
    {
        if(SynchronizationContext.Current is not DispatcherSynchronizationContext)
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
    }

    private CancellationTokenSource? _hideDelay;
    private bool _parked,_messagesChanged,_canRelease;
    private void SetVisibility()
    {
        if(_controller==null||_exiting)return;
        bool visible=IsVisible&&WindowState!=WindowState.Minimized;
        if(_controller.IsVisible!=visible)_controller.IsVisible=visible;
        if(!visible)
        {
            _chatVisible=false;
            if(!_parked&&_hideDelay==null&&PageReady.Task.IsCompletedSuccessfully)_=SuspendWhenHidden();
            return;
        }
        _hideDelay?.Cancel();
        _hideDelay=null;
        if(!_parked)return;
        // IsVisible=true 会恢复 WebView。只递交隐藏期间的最终快照，避免逐条回放整页气泡。
        _parked=false;
        _draftPosition=null;
        PublishState();
        PublishInbox();
        if(_messagesChanged){_messagesChanged=false;PublishMessages();}
    }
    private async Task SuspendWhenHidden()
    {
        using var delay=new CancellationTokenSource();
        _hideDelay=delay;
        try
        {
            // 快速切回时保留热页面；停留在托盘时先提交草稿，再让渲染进程休眠。
            await Task.Delay(1500,delay.Token);
            _canRelease=false;
            await FlushDraft();
            if(_exiting||delay.IsCancellationRequested||_controller!.IsVisible)return;
            _parked=true;
            await View.TrySuspendAsync();
            if(!_canRelease||IsVisible)return;
            await Task.Delay(TimeSpan.FromMinutes(2),delay.Token);
            ReleaseIdleView();
        }
        catch(OperationCanceledException) when(delay.IsCancellationRequested) { }
        catch(COMException) { /* 窗口恢复或运行时拒绝休眠时仍可合并后台更新。 */ }
        finally{if(_hideDelay==delay)_hideDelay=null;}
    }
    // 长驻托盘且无临时操作时只销毁页面，保留蓝牙会话、原生通知、数据库和窗口。
    internal bool ReleaseIdleView()
    {
        if(_exiting||!_parked||!_canRelease||IsVisible||_handlingSend||_changingWallpaper||_pageRequest!=null)return false;
        _hideDelay?.Cancel();
        _hideDelay=null;
        _ready=_parked=_messagesChanged=_canRelease=false;
        _viewDeferred=true;
        _shown=-2;
        _liveRows=null;
        _publishedRows=null;
        _summaries.Clear();
        _directory=null;
        _viewport=default;
        PageReady=new(TaskCreationOptions.RunContinuationsAsynchronously);
        View.WebMessageReceived-=Receive;
        _view=null;
        _controller!.Close();
        _controller=null;
        if(_finding==null&&_prepared.IsCompleted&&_oldTapbacks.IsCompleted&&!_connection.Sending)
            _book.ReleaseIdlePages();
        return true;
    }

    private void FitWorkArea()
    {
        if(Handle==0||_exiting||WindowState==WindowState.Minimized||!GetClientRect(Handle,out var r))return;
        var viewport=new Rectangle(0,0,r.Right,r.Bottom);
        if(WindowState==WindowState.Maximized)
        {
            var work=Forms.Screen.FromHandle(Handle).WorkingArea;
            var at=new NativePoint();
            if(ClientToScreen(Handle,ref at))
            {
                work.Offset(-at.X,-at.Y);
                var clipped=Rectangle.Intersect(viewport,work);
                if(clipped.Width>0&&clipped.Height>0)viewport=clipped;
            }
        }
        if(_controller!=null&&viewport!=_viewport)_controller.Bounds=_viewport=viewport;
    }
    private void FocusWeb()
    {
        if(_controller!=null&&!_exiting&&IsVisible&&IsActive&&WindowState!=WindowState.Minimized)
            _controller.MoveFocus(CoreWebView2MoveFocusReason.Programmatic);
    }
    protected override void WndProc(ref Forms.Message m)
    {
        // 标题、按钮与缩放手柄在客户区内；保留系统窗口样式以便吸附和 DWM 抗锯齿。
        switch(m.Msg)
        {
            case 0x0083: m.Result=0;return; // WM_NCCALCSIZE
            case 0x0024: // WM_GETMINMAXINFO
                base.WndProc(ref m);
                var limits=Marshal.PtrToStructure<MinMax>(m.LParam);
                limits.MinTrack=new NativePoint{X=MinimumWidthPx,Y=Px(445)};
                Marshal.StructureToPtr(limits,m.LParam,false);return;
            case 0x0014: // WM_ERASEBKGND，WebView2 建立前也使用当前主题。
                if(GetClientRect(Handle,out var area))FillRect(m.WParam,ref area,GetStockObject(_dark?4:0));
                m.Result=1;return;
            case 0x0010: _=CloseFromSystem(false);return;
            case 0x0231: _titleOrigin=null;break;
            case 0x0218: // Windows 唤醒时经常连续发出两种恢复事件，消息和通知各重连一次。
                if((m.WParam==18||m.WParam==7)&&_session!=null&&!_exiting&&
                   (_lastResume==0||Environment.TickCount64-_lastResume>2500))
                {
                    _lastResume=Environment.TickCount64;
                    _phoneLink?.Check();QueueCard();
                    _connection.Reconnect();TrackNotifications(true);
                }
                break;
            case 0x031a: // WM_THEMECHANGED
            case 0x001a: if(_ready)Ui(()=>{UpdateFrame();PublishPrefs();QueueCard();});break;
            case 0x02e0: // WM_DPICHANGED
                var next=Marshal.PtrToStructure<NativeRect>(m.LParam);
                SetWindowPos(Handle,0,next.Left,next.Top,Math.Max(next.Right-next.Left,MinimumWidthPx),next.Bottom-next.Top,0x14);
                return;
            case 0x0006: // WM_ACTIVATE
                bool active=(m.WParam.ToInt64()&65535)!=0;
                if(active&&_session!=null){UpdateTray();if(_ready)RefreshContactIfDue();}
                Tell("active",active);break;
            case 0x0007: if(_controller!=null)Ui(FocusWeb);break;
        }
        base.WndProc(ref m);
        if(_exiting||Handle==0)return;
        switch(m.Msg)
        {
            case 0x000f: if(!_painted){_painted=true;FirstFrame?.Invoke();}break;
            case 0x0003: _controller?.NotifyParentWindowPositionChanged();break;
            case 0x0018: if(_controller!=null)Ui(SetVisibility);break;
            case 0x0005:
            case 0x0047:
                var state=WindowState;
                if(state==WindowState.Normal)_normal=Bounds;
                FitWorkArea();
                if(state!=_lastState)
                {
                    bool restoring=_lastState==WindowState.Minimized;
                    _lastState=state;SetVisibility();Tell("max",state==WindowState.Maximized);
                    if(restoring)Tell("focus",true);
                }
                break;
        }
    }
}
