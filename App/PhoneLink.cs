using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace PokeDesk;

// 只在当前桌面会话内运行。前台切换时及时检查，纯后台启动由低频核对覆盖。
internal sealed class PhoneLink : IAsyncDisposable
{
    internal const string Family="Microsoft.YourPhone_8wekyb3d8bbwe";
    private static readonly string[] Hosts=["PhoneExperienceHost","YourPhoneAppProxyHost"];
    private readonly CancellationTokenSource _stop=new();
    private readonly SemaphoreSlim _wake=new(0,1);
    private readonly Task _worker;
    private readonly WinEvent _foreground;
    private readonly nint _hook;
    private delegate void WinEvent(nint hook,uint kind,nint window,int id,int child,uint thread,uint time);
    [DllImport("user32.dll")]
    private static extern nint SetWinEventHook(uint first,uint last,nint module,WinEvent callback,uint process,uint thread,uint flags);
    [DllImport("user32.dll")]
    private static extern bool UnhookWinEvent(nint hook);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    private static extern int GetPackageFamilyName(SafeProcessHandle handle,ref uint length,StringBuilder family);
    [DllImport("advapi32.dll",SetLastError=true)]
    private static extern bool OpenProcessToken(SafeProcessHandle handle,uint access,out SafeAccessTokenHandle token);

    internal PhoneLink(Action released)
    {
        _foreground=(_,_,_,_,_,_,_)=>Check();
        _hook=SetWinEventHook(3,3,0,_foreground,0,0,2); // EVENT_SYSTEM_FOREGROUND，跳过本进程
        _worker=Task.Run(()=>Run(released,_stop.Token));
    }
    internal void Check()
    {
        if(!_stop.IsCancellationRequested&&_wake.CurrentCount==0)_wake.Release();
    }
    internal static bool Matches(string name,string family,int session,int current,string? owner,string? user)=>
        session==current&&user!=null&&user==owner&&Family.Equals(family,StringComparison.OrdinalIgnoreCase)&&
        Hosts.Contains(name,StringComparer.OrdinalIgnoreCase);

    private static bool Ours(Process process,int session,string user)
    {
        // 先取得进程句柄，确认应用包与令牌归属。进程名本身不足以识别手机连接。
        var handle=process.SafeHandle;
        var family=new StringBuilder(128);
        uint length=(uint)family.Capacity;
        if(GetPackageFamilyName(handle,ref length,family)!=0||!OpenProcessToken(handle,8,out var token))return false;
        using(token)
        using(var identity=new WindowsIdentity(token.DangerousGetHandle()))
            return Matches(process.ProcessName,family.ToString(),process.SessionId,session,identity.User?.Value,user);
    }
    private static async Task<bool> Close(Process process,int session,string user,CancellationToken stop)
    {
        if(!Ours(process,session,user)||process.HasExited||stop.IsCancellationRequested)return false;
        if(process.CloseMainWindow())await Task.Delay(500,stop).ConfigureAwait(false);
        if(!process.HasExited&&!stop.IsCancellationRequested)process.Kill();
        return !stop.IsCancellationRequested;
    }
    private async Task Run(Action released,CancellationToken stop)
    {
        using var self=Process.GetCurrentProcess();
        using var identity=WindowsIdentity.GetCurrent();
        if(identity.User?.Value is not string user)return;
        int session=self.SessionId;
        try
        {
            while(!stop.IsCancellationRequested)
            {
                bool closed=false;
                foreach(string name in Hosts)
                {
                    Process[] hosts;
                    try{hosts=Process.GetProcessesByName(name);}
                    catch(Win32Exception){continue;}
                    foreach(var process in hosts)
                    {
                        using(process)
                        {
                            if(stop.IsCancellationRequested)continue;
                            try{closed|=await Close(process,session,user,stop).ConfigureAwait(false);}
                            catch(Exception e) when(e is InvalidOperationException or Win32Exception or UnauthorizedAccessException)
                            { /* 进程已退出或无权操作，下一轮重新核对。 */ }
                        }
                    }
                }
                if(closed&&!stop.IsCancellationRequested)released();
                // 合并短时间内的前台变动，后台没有窗口时也能及时释放蓝牙。
                await Task.Delay(closed?800:250,stop).ConfigureAwait(false);
                await _wake.WaitAsync(2750,stop).ConfigureAwait(false);
            }
        }
        catch(OperationCanceledException) when(stop.IsCancellationRequested){ }
    }
    public async ValueTask DisposeAsync()
    {
        if(_hook!=0)UnhookWinEvent(_hook);
        _stop.Cancel();
        await _worker.ConfigureAwait(false);
        _wake.Dispose();_stop.Dispose();
        GC.KeepAlive(_foreground);
    }
}

internal sealed partial class DeskWindow
{
    private PhoneLink? _phoneLink;
    private Task SetExclusive(bool enabled)
    {
        if(_isolated)return Task.CompletedTask;
        if(enabled)
        {
            _phoneLink??=new PhoneLink(()=>Ui(()=>{
                if(_phoneLink==null)return;
                if(!_connection.State.Ready)_connection.Signal();
                if(_phone.Code=="offline")TrackNotifications(true);
                QueueCard();
            }));
            return Task.CompletedTask;
        }
        var previous=_phoneLink;
        _phoneLink=null;
        return previous?.DisposeAsync().AsTask()??Task.CompletedTask;
    }
}
