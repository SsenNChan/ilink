namespace PokeDesk;
internal static class Program
{
    private const string Instance=@"Local\PokeDesk.Conversation.01";
    private const string QuitEvent=@"Local\iLink.Quit.1";
    // 仅命令行可用，不允许网页或通知用 ilink-desktop: 链接让程序退出。
    internal static int Quit(string instance,string request,int timeout)
    {
        if(!Mutex.TryOpenExisting(instance,out var owner))return 0;
        using(owner)
        {
            if(!EventWaitHandle.TryOpenExisting(request,out var stop))return 2;
            using(stop)stop.Set();
            try{if(!owner.WaitOne(timeout))return 3;}
            catch(AbandonedMutexException){ }
            owner.ReleaseMutex();
            return 0;
        }
    }
    [System.Runtime.InteropServices.DllImport("shell32.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode,ExactSpelling=true)]
    private static extern int SetCurrentProcessExplicitAppUserModelID(string id);

    internal static int InitialRoute {get;private set;}=-1;
    internal static int Destination(string? value)
    {
        if(!Uri.TryCreate(value,UriKind.Absolute,out var uri)||uri.Scheme!=DesktopAlerts.Protocol||
            uri.Query.Length!=0||uri.Fragment.Length!=0||uri.UserInfo.Length!=0||!uri.IsDefaultPort)return -1;
        return uri.Host switch {
            "messages"=>-6,"notifications"=>-2,"settings"=>-3,"compose"=>-4,
            "conversation" when int.TryParse(uri.AbsolutePath.Trim('/'),NumberStyles.None,CultureInfo.InvariantCulture,out int id)&&id>=0=>id,
            _=>-1
        };
    }
    [STAThread]
    public static int Main(string[] args)
    {
        if(args is ["--unregister"])
        {
            DesktopAlerts.Unregister(Environment.ProcessPath!);
            return 0;
        }
        if(args is ["--quit"])return Quit(Instance,QuitEvent,20000);
        using var single=new Mutex(true,Instance,out var first);
        using var signal=new EventWaitHandle(false,EventResetMode.AutoReset,@"Local\PokeDesk.Show.01");
        InitialRoute=args.Length==1?Destination(args[0]):-1;
        using var routes=System.IO.MemoryMappedFiles.MemoryMappedFile.CreateOrOpen(@"Local\iLink.OpenPage.1",4);
        using var port=routes.CreateViewAccessor();
        bool background=args is ["--tray"];
        if (!first) {if(!background){port.Write(0,InitialRoute);signal.Set();}return 0;}
        using var quit=new EventWaitHandle(false,EventResetMode.AutoReset,QuitEvent);
        try
        {
            // 独立的任务栏分组，即使从其他桌面应用启动也使用本程序的身份。
            _=SetCurrentProcessExplicitAppUserModelID("iLink.Desktop");
            Storage.Current.Prepare();
            using var launch=new Launch(startInTray:background);
            var window=new DeskWindow(launch);
            var registration=ThreadPool.RegisterWaitForSingleObject(signal,(_,__)=>window.RequestRoute(port.ReadInt32(0)),null,Timeout.Infinite,false);
            var shutdown=ThreadPool.RegisterWaitForSingleObject(quit,(_,__)=>window.RequestQuit(),null,Timeout.Infinite,false);
            try { window.Run();return window.StartFailed?1:0; }
            finally { registration.Unregister(null);shutdown.Unregister(null); }
        }
        catch (Exception e)
        {
            ShowError(e);
            return 1;
        }
        finally { single.ReleaseMutex(); }
    }
    internal static void ShowError(Exception e)
    {
        string detail=e is CryptographicException ? "当前 Windows 账户无法解密记录，原始文件已保留。" :
            e is Microsoft.Data.Sqlite.SqliteException ? "本地记录暂时无法打开，请确认磁盘空间及目录权限。" :
            "请确认已安装 Microsoft Edge WebView2 运行时，并重新打开窗口。";
        System.Windows.MessageBox.Show(detail+"\n错误编号 "+e.HResult.ToString("X8"),"iLink",System.Windows.MessageBoxButton.OK,System.Windows.MessageBoxImage.Warning);
    }
}
