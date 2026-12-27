using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using PokeDesk.Bluetooth;
using Forms=System.Windows.Forms;

namespace PokeDesk;

internal sealed partial class DeskWindow
{
    private const string Origin="https://ilink.invalid/";
    private readonly Launch _launch;
    private Launch.Session? _session;
    private History.Timeline _history=>_book.Timeline;
    private Settings _settings=>_session!.Settings;
    private Conversation _connection=>_session!.Connection;
    private readonly bool _isolated;
    private bool _exiting, _ready;
    private bool _viewDeferred;
    private TaskCompletionSource? _flush;
    private int _flushId;
    private int _badge;
    private Forms.NotifyIcon? _tray;
    private System.Drawing.Icon? _icon;
    private System.Drawing.Font? _trayFont;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr window,int key,ref int value,int length);

    internal bool DwmFrameApplied { get; private set; }
    internal bool StartFailed { get; private set; }
    internal TaskCompletionSource PageReady { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal Conversation Connection => _connection;
    private static Stream Resource(string name) =>
        typeof(DeskWindow).Assembly.GetManifestResourceStream("PokeDesk.Web."+name) ?? throw new FileNotFoundException(name);

    internal DeskWindow(Launch launch)
    {
        _launch=launch;
        _viewDeferred=launch.StartInTray;
        _isolated=launch.Isolated;
        if(!_isolated)_queuedRoute=Program.InitialRoute;
        // 先交给 WebView2 一个不可见的原生父窗口，允许浏览器与数据库同时初始化。
        CreateHandle(new Forms.CreateParams{Caption="iLink",Style=0x02cf0000,
            ExStyle=_isolated?0x08000080:0x40000,X=0,Y=0,Width=640,Height=800});
    }

    private void BeginSession(Launch.Session local)
    {
        _session=local;
        _wallpaper=local.Store.HasWallpaper()?1:0;
        _draft=local.Draft;
        ConfigureFrame();
        _connection.StateChanged+=()=>Ui(PublishState);
        _connection.Readable+=id=>Ui(()=>ReadOpenConversation(id));
        _=SetExclusive(_settings.Value.Exclusive);
        PrepareNotifications();
        _contactTimer.Tick+=(_,_)=>RefreshContactIfDue();
        _selectionTimer.Tick+=(_,_)=>{_selectionTimer.Stop();_selectionWrite=SaveSelection();};
        _connection.Changed+=incoming=>Ui(()=>{
            PublishInbox();
            if(_book.Related(incoming.Thread,_shown))
            {
                if(_through!=0&&incoming.Count>0)Tell("incoming",incoming.Count);
                if(incoming.ContentChanged)PublishMessages();
            }
            if(incoming.ContentChanged)RefreshContactIfDue();
            if(incoming.Count>0)Alert(incoming);
        });
        if(!_isolated)StartRetention();
        _connection.Start();
        ShowFrame();
        if(_launch.StartInTray)PublishInbox();
    }

    private bool IsDark()
    {
        var theme=_settings.Value.Theme;
        if (theme!="system") return theme=="dark";
        try
        {
            return Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","AppsUseLightTheme",1) is int x && x==0;
        }
        catch {return false;}
    }
    private void Ui(Action callback)
    {
        if (!_exiting && !_dispatcher.HasShutdownStarted)
            _dispatcher.BeginInvoke(DispatcherPriority.Normal,new Action(()=>{if(!_exiting)callback();}));
    }
    private void UpdateFrame()
    {
        FitWorkArea();
        int dark=IsDark()?1:0;
        _dark=dark==1;
        DwmSetWindowAttribute(_hwnd,20,ref dark,4);
        int rounding=2; // DWMWCP_ROUND，交给 DWM 抗锯齿。最大化和贴靠时跟随系统。
        int cornerResult=DwmSetWindowAttribute(_hwnd,33,ref rounding,4);
        int none=-2; // DWMWA_COLOR_NONE，不额外绘制窗口边线。
        int borderResult=DwmSetWindowAttribute(_hwnd,34,ref none,4);
        DwmFrameApplied=cornerResult==0&&borderResult==0;
    }
    private void SetupTray()
    {
        _tray=new Forms.NotifyIcon{Icon=_icon,Text="iLink",Visible=!_isolated};
        _tray.MouseClick+=(_,e)=>{if(e.Button==Forms.MouseButtons.Left)Reveal();};
        _tray.BalloonTipClicked+=(_,_)=>Route(_trayThread<0?-2:_trayThread);
        _tray.MouseDown+=(_,e)=>{if(e.Button==Forms.MouseButtons.Right)SetupMenu();};
    }
    internal void SetupMenu()
    {
        if(_tray==null||_tray.ContextMenuStrip!=null)return;
        var menu=new Forms.ContextMenuStrip{ShowImageMargin=false};
        _trayFont=MenuTypeface(menu.Font.SizeInPoints);
        if(_trayFont!=null)menu.Font=_trayFont;
        menu.Items.Add("打开 iLink",null,(_,_)=>Reveal());
        menu.Items.Add("新建信息",null,(_,_)=>Route(-4));
        menu.Items.Add("通知设置",null,(_,_)=>Route(-2));
        menu.Items.Add("重新连接",null,(_,_)=>{_connection.Reconnect();TrackNotifications(true);});
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("退出",null,async (_,_)=>await CloseFromSystem(true));
        _tray.ContextMenuStrip=menu;
    }
    internal static System.Drawing.Font? MenuTypeface(float points)
    {
        // GDI 的字体族名称可能包含字重。缺少苹方时沿用用户的菜单字体。
        foreach(var name in new[]{"PingFang SC Regular","PingFang SC","苹方 常规","苹方"})
        {
            try
            {
                using var family=new System.Drawing.FontFamily(name);
                if(family.IsStyleAvailable(System.Drawing.FontStyle.Regular))return new System.Drawing.Font(family,points);
            }
            catch(ArgumentException) { }
        }
        return null;
    }
    public void Reveal()
    {
        if (_exiting||_session==null) return;
        EnsureView();
        if (!IsVisible)ShowWindow(Handle,_isolated?4:5);
        if (WindowState==WindowState.Minimized) WindowState=WindowState.Normal;
        SetVisibility();
        if(!_isolated){SetForegroundWindow(Handle);FocusWeb();}
        Tell("focus",true);
    }
    private void UpdateTray()
    {
        string channel=_connection.State.Ready?"已连接":"未连接";
        Title=(_badge>0 ? $"({_badge}) " : "")+"iLink  "+channel;
        if (_tray!=null) _tray.Text=_badge>0 ? $"iLink  {_badge} 条未读" : "iLink";
    }
    private void SavePosition()
    {
        if (_isolated || _session==null) return;
        try
        {
            var r=_normal;
            double scale=Dpi/96.0;
            if(r.Width>0&&r.Height>0)
                _settings.Update(p=>p with {Width=r.Width/scale,Height=r.Height/scale,Left=r.Left/scale,Top=r.Top/scale});
        } catch { }
    }
    internal void HideToTray()
    {
        ShowWindow(Handle,0);
        SetVisibility();
    }
    // Alt+F4 和托盘退出不经过网页的关闭按钮。等候输入框先提交最后一段草稿。
    internal async Task FlushDraft()
    {
        if(_exiting||_parked||!_ready||!PageReady.Task.IsCompletedSuccessfully||_handlingSend)return;
        if(_flush!=null){await _flush.Task;return;}
        var ack=_flush=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Tell("flush",++_flushId);
        try{await ack.Task.WaitAsync(TimeSpan.FromMilliseconds(750));}
        catch(TimeoutException){ /* 渲染进程无响应时仍可退出。 */ }
        finally{ack.TrySetResult();_flush=null;}
    }
    private async Task CloseFromSystem(bool quit)
    {
        await FlushDraft();
        if(quit)await Exit();else Close();
    }
    internal void RequestQuit()=>Ui(async ()=>{
        long deadline=Environment.TickCount64+14500;
        while(!_exiting&&(_session==null||_handlingSend||_connection.Sending))
        {
            if(Environment.TickCount64>=deadline)return;
            await Task.Delay(80);
        }
        if(!_exiting)await CloseFromSystem(true);
    });
    private void Close()
    {
        if (_exiting||_session==null) return;
        SavePosition();
        if (_settings.Value.Tray && !_isolated) { HideToTray();return; }
        _=Exit();
    }
    internal async Task Exit()
    {
        if (_exiting) return;
        if (_handlingSend||_session?.Connection.Sending==true) { Tell("notice","正在提交消息，请稍后退出。"); return; }
        _exiting=true;
        var stopExclusive=SetExclusive(false);
        bool saveSelection=_selectionTimer.IsEnabled;
        _selectionTimer.Stop();
        _hideDelay?.Cancel();
        _retention?.Stop();
        _alerts.Dispose();
        _clipboard.Cancel();
        _pageRequest?.Cancel();
        _searchWork?.Cancel();
        _contactTimer.Stop();
        _contactRequest?.Cancel();_directoryRequest?.Cancel();_finding?.Cancel();
        _watch?.Cancel();_phoneDebounce.Stop();
        var restoreCard=StopCard();
        SavePosition();
        if (_tray!=null) _tray.Visible=false;
        ShowWindow(Handle,0);SetVisibility();
        try {
            await _selectionWrite;
            if(saveSelection)await SaveSelection();
            if(_session!=null)await _connection.DisposeAsync();
            await Task.WhenAll(restoreCard,stopExclusive);
            try{await _watchTask.WaitAsync(TimeSpan.FromSeconds(2));}catch{}
        }
        finally
        {
            _tray?.ContextMenuStrip?.Dispose();_tray?.Dispose();_trayFont?.Dispose();
            _controller?.Close();_controller=null;
            DestroyHandle();_icon?.Dispose();
            _dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
        }
    }

    private async Task<(CoreWebView2Environment,CoreWebView2Controller)> CreateBrowser()
    {
        var env=await _launch.TakeBrowser();
        if(_exiting||StartFailed)throw new OperationCanceledException();
        var controller=await env.CreateCoreWebView2ControllerAsync(Handle);
        if(_exiting||StartFailed){controller.Close();throw new OperationCanceledException();}
        return (env,controller);
    }
    private void EnsureView()
    {
        if(!_viewDeferred||_session==null)return;
        _viewDeferred=false;
        UpdateFrame();
        _=StartView();
    }
    private async Task StartView()
    {
        var browser=_viewDeferred?null:CreateBrowser();
        try
        {
            if(_session==null)
            {
                var local=await _launch.Ready;
                if (_exiting) return;
                BeginSession(local);
            }
            if(browser==null)
            {
                if(_queuedRoute!=-1)EnsureView();
                return;
            }
            var (env,controller)=await browser;
            if(_exiting){controller.Close();return;}
            _controller=controller;
            controller.MoveFocusRequested+=(_,e)=>{
                if(_exiting||!IsVisible)return;
                e.Handled=true;
                var reason=e.Reason;
                Ui(()=>{if(IsActive)_controller?.MoveFocus(reason);});
            };
            _controller.DefaultBackgroundColor=_dark?System.Drawing.Color.Black:System.Drawing.Color.White;
            FitWorkArea();SetVisibility();
            var view=_view=controller.CoreWebView2;
            BrowserCreated?.Invoke(view);
            var s=view.Settings;
            s.AreDefaultContextMenusEnabled=false;
            s.AreDevToolsEnabled=false;
            s.IsZoomControlEnabled=false; s.IsPinchZoomEnabled=false;
            s.AreBrowserAcceleratorKeysEnabled=false;
            s.IsStatusBarEnabled=false; s.IsGeneralAutofillEnabled=false;
            s.IsPasswordAutosaveEnabled=false; s.AreHostObjectsAllowed=false;
            s.IsSwipeNavigationEnabled=false;
            s.IsNonClientRegionSupportEnabled=false;
            view.NewWindowRequested+=(_,e)=>e.Handled=true;
            view.NavigationStarting+=(_,e)=>e.Cancel=e.Uri!=Origin && e.Uri!=Origin+"index.html";
            view.PermissionRequested+=(_,e)=>e.State=CoreWebView2PermissionState.Deny;
            view.DownloadStarting+=(_,e)=>e.Cancel=true;
            view.AddWebResourceRequestedFilter("*",CoreWebView2WebResourceContext.All);
            view.WebResourceRequested+=async (_,e)=>
            {
                if(e.Request.Method=="GET"&&(e.Request.Uri.StartsWith(Origin+"avatar/",StringComparison.Ordinal)||
                    e.Request.Uri.StartsWith(Origin+"contact/",StringComparison.Ordinal)||
                    e.Request.Uri.StartsWith(Origin+"app-icon/",StringComparison.Ordinal)||
                    e.Request.Uri.StartsWith(Origin+"wallpaper/",StringComparison.Ordinal)))
                {
                    using var avatarRequest=e.GetDeferral();
                    var path=e.Request.Uri[(Origin.Length-1)..];
                    try
                    {
                        var photo=await ImageResource(path);
                        if(_exiting||view!=_view)return;
                        if(photo is { } image)
                        {
                            e.Response=env.CreateWebResourceResponse(new MemoryStream(image.Bytes,false),200,"OK",
                                "Content-Type: "+image.Mime+"\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff");
                            return;
                        }
                    }
                    catch(Exception){ if(_exiting)return; /* 损坏的联系人图片只回退到首字头像。 */ }
                    if(!_exiting&&view==_view)e.Response=env.CreateWebResourceResponse(null,404,"Not Found","Cache-Control: no-store");
                    return;
                }
                if(e.Request.Uri.StartsWith(Origin+"Han1-",StringComparison.Ordinal) && e.Request.Method=="GET"
                    && e.ResourceContext==CoreWebView2WebResourceContext.Font)
                {
                    string page=e.Request.Uri[Origin.Length..];
                    using var deferral=e.GetDeferral();
                    Stream? file;
                    try{file=await _launch.Font(page);}
                    catch(Exception){file=null;}
                    if(_exiting||view!=_view){file?.Dispose();return;}
                    e.Response=file==null
                        ?env.CreateWebResourceResponse(null,404,"Not Found","Cache-Control: no-store")
                        :env.CreateWebResourceResponse(file,200,"OK","Content-Type: font/ttf\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff");
                    return;
                }
                string name = e.Request.Uri switch
                {
                    Origin or Origin+"index.html"=>"index.html", Origin+"app.css"=>"app.css",
                    Origin+"app.js"=>"app.js",Origin+"boot.js"=>"boot.js",Origin+"App.ico"=>"App.ico",_=>""
                };
                if(name.Length==0 || e.Request.Method!="GET")
                {
                    e.Response=env.CreateWebResourceResponse(null,404,"Not Found","Cache-Control: no-store");
                    return;
                }
                string type=name switch { "app.css"=>"text/css", "app.js" or "boot.js"=>"text/javascript","App.ico"=>"image/x-icon",_=>"text/html" };
                string headers="Content-Type: "+type+"; charset=utf-8\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nReferrer-Policy: no-referrer\r\n"
                    +"Content-Security-Policy: default-src 'none'; script-src 'self'; style-src 'self' 'unsafe-inline'; font-src 'self'; img-src 'self' data:; connect-src 'none'; frame-src 'none'; object-src 'none'; base-uri 'none'; form-action 'none'";
                e.Response=env.CreateWebResourceResponse(Resource(name),200,"OK",headers);
            };
            view.WebMessageReceived+=Receive;
            view.ProcessFailed+=(_,e)=>
            {
                if(_exiting||view!=_view) return;
                if(e.ProcessFailedKind==CoreWebView2ProcessFailedKind.RenderProcessExited) { _ready=false; view.Reload(); }
                else if(e.ProcessFailedKind==CoreWebView2ProcessFailedKind.BrowserProcessExited) _=Exit();
            };
            view.Navigate(Origin);FocusWeb();
            // 页面未成功完成握手时明确报告启动失败，避免长时间停在空窗口上。
            await PageReady.Task.WaitAsync(TimeSpan.FromSeconds(30));
            // GDI+ 首次解析系统字体可能阻塞数百毫秒。等聊天能操作后在后台完成，
            // 只在首次右键时才在 STA 线程创建菜单控件。
            _=Task.Run(()=>{
                try { _=Forms.Control.DefaultFont;using var font=MenuTypeface(9); }
                catch(ArgumentException) { } // 打开时仍会按实际菜单字体回退
            });
        }
        catch (Exception e)
        {
            if(_exiting)return;
            StartFailed=true;
            PageReady.TrySetException(e);
            if(_controller==null&&browser!=null)
            {
                if(browser.IsCompletedSuccessfully)browser.Result.Item2.Close();
                else _=browser.ContinueWith(t=>{_ = t.Exception;},CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted|TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
            }
            if(!_isolated)Program.ShowError(e);
            await Exit();
        }
    }
}
