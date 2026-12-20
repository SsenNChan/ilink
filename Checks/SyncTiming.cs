using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using PokeDesk.Bluetooth;
using PokeDesk.Core;

namespace PokeDesk.Checks;

internal static partial class Program
{
    // 模拟一份超过首屏长度的蓝牙收件清单，计时仅覆盖本地比对与折叠，不发起蓝牙连接。
    private static int SyncTiming()
    {
        string home=Path.Combine(Path.GetTempPath(),"PokeDeskChecks","Startup-v1");
        string source=Path.Combine(home,"demo-50000.db");
        if(!File.Exists(source))throw new InvalidOperationException("请先运行 startup 50000 seed。");
        string file=Path.Combine(home,"sync-"+Guid.NewGuid().ToString("N")+".db");
        var inbox=Enumerable.Range(1,512).Select(i=>new Observed("bt","replay-"+i,1770000000000L+71000L*i,false,"收到的消息 "+i)).ToArray();
        try
        {
            File.Copy(source,file);
            using(var db=new History(file))
            {
                if(db.Count!=50000||db.Import(inbox).Count!=512)throw new Exception("预置近期消息失败");
            }
            for(int i=0;i<6;i++)
            {
                using var db=new History(file);
                db.Get("",History.PageSize,out int count);
                long before=GC.GetAllocatedBytesForCurrentThread();
                var watch=Stopwatch.StartNew();
                var added=db.Import(inbox,out var changed);
                watch.Stop();
                long allocated=GC.GetAllocatedBytesForCurrentThread()-before;
                if(added.Count!=0 || changed || db.Count!=count || count!=50512)throw new Exception("重放已知消息影响了会话");
                double ms=watch.Elapsed.TotalMilliseconds;
                before=GC.GetAllocatedBytesForCurrentThread();
                watch.Restart();
                for(int j=0;j<20;j++)
                    if(db.Import(inbox,out changed).Count!=0||changed)throw new Exception("重复清单改变了消息");
                watch.Stop();
                long replayBytes=(GC.GetAllocatedBytesForCurrentThread()-before)/20;
                Console.WriteLine(JsonSerializer.Serialize(new{round=i,ms=Math.Round(ms,3),allocated,
                    replayMs=Math.Round(watch.Elapsed.TotalMilliseconds/20,3),replayBytes}));
            }
            TimeListing(file);
            return 0;
        }
        finally
        {
            foreach(string suffix in new[]{"","-wal","-shm"})File.Delete(file+suffix);
        }
    }

    // 计入清单解析、缓存、跨会话分组和已读句柄。模拟只收到清单、无需再向手机请求正文的常见轮次。
    private static void TimeListing(string file)
    {
        using var db=new History(file);
        var book=new Inbox(db,"bench");
        var batch=new MessageBatch();
        var xml=Encoding.UTF8.GetBytes("<MAP-msg-listing>"+string.Concat(Enumerable.Range(0,256).Select(i=>
            $"<msg handle='{i:X}' datetime='{new DateTime(2026,1,1).AddMinutes(i):yyyyMMddTHHmmss}' "+
            $"sender_addressing='+861380000{i%16:D4}' read='{(i%8==0?"no":"yes")}' size='48'/>"))+"</MAP-msg-listing>");
        var body=MapText.Compose("测试正文",Target.Number);
        int fetched=0;
        int Scan()
        {
            var list=batch.ReadListing(xml,null,(_,_)=>{fetched++;return Task.FromResult(body);},default)
                .GetAwaiter().GetResult();
            var result=book.Import(list.Items);
            return result.Sum(x=>x.Handles.Count);
        }
        for(int i=0;i<10;i++)Scan();
        var clock=new Stopwatch();
        for(int round=0;round<5;round++)
        {
            long before=GC.GetAllocatedBytesForCurrentThread();
            clock.Restart();
            for(int n=0;n<40;n++)
                if(Scan()!=32||fetched!=256)throw new Exception("重复清单请求了正文或丢失了已读句柄");
            clock.Stop();
            long allocated=(GC.GetAllocatedBytesForCurrentThread()-before)/40;
            Console.WriteLine(JsonSerializer.Serialize(new{round,listingMs=Math.Round(clock.Elapsed.TotalMilliseconds/40,3),listingBytes=allocated}));
        }
    }
}
