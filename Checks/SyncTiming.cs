using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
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
                Console.WriteLine(JsonSerializer.Serialize(new{round=i,ms=Math.Round(watch.Elapsed.TotalMilliseconds,3),allocated}));
            }
            return 0;
        }
        finally
        {
            foreach(string suffix in new[]{"","-wal","-shm"})File.Delete(file+suffix);
        }
    }
}
