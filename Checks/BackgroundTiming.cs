using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;
using PokeDesk.Core;

namespace PokeDesk.Checks;

internal static partial class Program
{
    // 与前台测速共用模拟记录，连接、托盘、浏览器配置均隔离。统计宿主和此 WebView 环境的子进程。
    private static int BackgroundTiming(bool timed)
    {
        int result=1;
        var thread=new Thread(()=>{
            var home=Path.Combine(Path.GetTempPath(),"PokeDeskChecks","Startup-v1");
            var file=Path.Combine(home,"tray-"+Guid.NewGuid().ToString("N")+".db");
            try
            {
                File.Copy(Path.Combine(home,"demo-250.db"),file);
                var phone=new Sandbox();
                using var launch=new Launch(file,Path.Combine(home,"Tray"),()=>phone,startInTray:true);
                var w=new DeskWindow(launch);
                CoreWebView2? web=null;
                w.BrowserCreated+=view=>web=view;
                using var me=Process.GetCurrentProcess();
                var start=me.StartTime.ToUniversalTime();
                double Now()=>Math.Round((DateTime.UtcNow-start).TotalMilliseconds,2);
                (long Private,long Working,double Cpu,int Count) Sample()
                {
                    long bytes=0,working=0;
                    double cpu=0;
                    int count=0;
                    var ids=web?.Environment.GetProcessInfos().Select(x=>x.ProcessId)??[];
                    foreach(var id in ids.Append(Environment.ProcessId).Distinct())
                    {
                        using var p=Process.GetProcessById(id);
                        bytes+=p.PrivateMemorySize64;
                        working+=p.WorkingSet64;
                        cpu+=p.TotalProcessorTime.TotalMilliseconds;
                        count++;
                    }
                    return (bytes,working,cpu,count);
                }
                async Task Record(string phase)
                {
                    await Task.Delay(2400);
                    var before=Sample();
                    double t=Now();
                    await Task.Delay(4000);
                    var after=Sample();
                    Console.WriteLine(JsonSerializer.Serialize(new{phase,after.Count,
                        privateMiB=Math.Round(after.Private/1048576.0,1),workingMiB=Math.Round(after.Working/1048576.0,1),
                        cpuMsPerSecond=Math.Round((after.Cpu-before.Cpu)*1000/(Now()-t),2),suspended=web?.IsSuspended}));
                }
                async Task Open(string phase)
                {
                    double at=Now();
                    w.Reveal();
                    await w.PageReady.Task.WaitAsync(TimeSpan.FromSeconds(20));
                    while(await w.View.ExecuteScriptAsync("!document.hidden && document.getElementById('draft')?.value==='草稿Poke' && document.getElementById('m250')?.getBoundingClientRect().top<innerHeight")!="true")
                    {
                        if(Now()-at>21000)throw new TimeoutException("聊天页面未恢复");
                        await Task.Delay(5);
                    }
                    Console.WriteLine(JsonSerializer.Serialize(new{phase,ms=Math.Round(Now()-at,2)}));
                }
                async Task Run()
                {
                    try
                    {
                        var session=await launch.Ready;
                        while(!session.Connection.State.Ready)
                        {
                            if(Now()>20000)throw new TimeoutException("服务未启动");
                            await Task.Delay(5);
                        }
                        Console.WriteLine(JsonSerializer.Serialize(new{phase="service",ms=Now()}));
                        await Record("autostart");
                        await Open("firstOpen");
                        await Record("visible");
                        w.HideToTray();
                        await Record("hidden");
                        await Open("restore");
                        await w.View.ExecuteScriptAsync("document.getElementById('draft').setSelectionRange(2,2)");
                        w.HideToTray();
                        await Task.Delay(2100);
                        var children=w.View.Environment.GetProcessInfos().Select(x=>Process.GetProcessById(x.ProcessId)).ToArray();
                        try
                        {
                            if(!timed&&!w.ReleaseIdleView())throw new Exception("无法释放空闲页面");
                            await Task.WhenAll(children.Select(p=>p.WaitForExitAsync())).WaitAsync(TimeSpan.FromSeconds(timed?135:12));
                            if(w.PageReady.Task.IsCompleted)throw new Exception("已释放的页面仍接受操作");
                            web=null;
                        }
                        finally{foreach(var p in children)p.Dispose();}
                        await Record("released");
                        await Open("reopen");
                        if(await w.View.ExecuteScriptAsync("document.getElementById('draft').selectionStart")!="2")
                            throw new Exception("托盘恢复时丢失了草稿中的光标");
                        if(phone.Sent!=0)throw new Exception("测试过程中意外提交消息");
                        result=0;
                    }
                    catch(Exception ex){Console.Error.WriteLine(ex);}
                    finally{await w.Exit();}
                }
                _=Run();w.Run();
            }
            catch(Exception ex){Console.Error.WriteLine(ex);}
            finally{foreach(var s in new[]{"","-wal","-shm"})File.Delete(file+s);}
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if(!thread.Join(timed?225000:100000))throw new TimeoutException();
        return result;
    }
}
