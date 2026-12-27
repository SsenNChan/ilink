namespace PokeDesk;

// 本地记录与浏览器进程并行启动。窗口只在设置与草稿可读后显示。
internal sealed class Launch : IDisposable
{
    internal sealed record Session(History Store,Settings Settings,string Draft,Conversation Connection);
    internal readonly Task<Session> Ready;
    private Task<Microsoft.Web.WebView2.Core.CoreWebView2Environment>? _browser;
    internal Task<Microsoft.Web.WebView2.Core.CoreWebView2Environment> TakeBrowser()
        =>Interlocked.Exchange(ref _browser,null)??StartBrowser();
    internal readonly bool StartInTray;
    private Task<Stream?>? _font;
    internal readonly string Profile;
    internal Task<Stream?> Font(string name)
        =>name==DesktopFonts.Core&&Interlocked.Exchange(ref _font,null) is { } job?job:Task.Run(()=>DesktopFonts.Open(name,Isolated));
    internal readonly bool Isolated;
    private readonly bool _ownsStore;

    internal Launch(string? file=null,string? profile=null,Func<ITransport>? transport=null,History? existing=null,bool startInTray=false)
    {
        StartInTray=startInTray;
        Isolated=transport!=null;
        if(Isolated && (profile==null || file==null&&existing==null))throw new ArgumentException("隔离运行需要独立目录和数据库。");
        Profile=profile??Storage.Current.Profile;
        _ownsStore=existing==null;
        Ready=Task.Run(()=>{
            var store=existing??new History(file??History.PrepareLive(),deferOldTapbacks:true);
            try
            {
                var settings=new Settings(store);
                var inbox=new Inbox(store,settings.Value.BoundDevice);
                if(!Isolated)inbox.Expire(DateTimeOffset.UtcNow);
                if(transport==null&&inbox.FirstRun&&settings.Value.Width<800)
                    settings.Update(p=>p with{Width=988,Height=Math.Max(720,p.Height),Left=null,Top=null});
                var draft=inbox.Active==null?"":inbox.Current.Draft;
                // 首屏解密错误在显示前报告。同步后重新取列表，避免使用旧快照。
                if(!startInTray&&inbox.Active!=null)inbox.Timeline.Get("",History.PageSize,out _);
                return new Session(store,settings,draft,new Conversation(store,settings,transport,inbox));
            }
            catch { if(_ownsStore)store.Dispose();throw; }
        });
        // 前台仍与数据库并行加载。登录时仅运行同步服务，首次打开窗口才创建浏览器和校验字体。
        DeskWindow.PrepareThread();
        if(!startInTray)_browser=StartBrowser();
    }
    private Task<Microsoft.Web.WebView2.Core.CoreWebView2Environment> StartBrowser()
    {
        _font=Task.Run(()=>DesktopFonts.Open(DesktopFonts.Core,Isolated));
        return Microsoft.Web.WebView2.Core.CoreWebView2Environment.CreateAsync(null,Profile);
    }

    public void Dispose()
    {
        if(Interlocked.Exchange(ref _font,null) is { } job)
            _=job.ContinueWith(t=>t.Result?.Dispose(),CancellationToken.None,TaskContinuationOptions.OnlyOnRanToCompletion,TaskScheduler.Default);
        if(!_ownsStore)return;
        if(Ready.IsCompletedSuccessfully)Ready.Result.Store.Dispose();
        else _=Ready.ContinueWith(t=>t.Result.Store.Dispose(),CancellationToken.None,
            TaskContinuationOptions.OnlyOnRanToCompletion|TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
    }
}
