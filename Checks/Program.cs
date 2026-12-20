using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using PokeDesk.Bluetooth;

namespace PokeDesk.Checks;
internal static partial class Program
{
    public static async Task<int> Main(string[] args)
    {
        if(args is ["otp-bench"])return VerificationBench();
        if(args is ["toast-test"])return await CheckToast();
        if (args.FirstOrDefault()=="map-features") return await MapFeatures();
        if (args.FirstOrDefault()=="ancs") return await TestAncs();
        if (args is ["services"])return await PairedServices();
        if(args.FirstOrDefault()=="directory")
        {
            using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(175));
            try
            {
                var devices=await DeviceCatalog.Find(limit.Token);
                if(devices.Count!=1)return 2;
                var entries=await PhoneBook.Directory(devices[0].Key,limit.Token);
                Console.WriteLine($"PBAP rows={entries.Length} photos={entries.Count(e=>e.Photo.Length>0)}");
                return entries.Length==0?3:0;
            }
            catch(Exception e){Console.WriteLine($"PBAP {e.GetType().Name} 0x{e.HResult:X8}");return 1;}
        }
        if (args.FirstOrDefault()=="le") return await DeviceCheck();
        if (args.FirstOrDefault()=="clipboard") return await ClipboardCheck.Run();
        if (args.FirstOrDefault()=="workspace")return WorkspaceTiming(args);
        if (args.FirstOrDefault()=="background")return BackgroundTiming(args.Contains("timed"));
        if (args.FirstOrDefault()=="startup") return Benchmark(args);
        if (args.FirstOrDefault()=="sync-timing") return SyncTiming();
        if (args.FirstOrDefault()=="render") return Render();
        if (args.FirstOrDefault()=="icon") return Icon();
        if (args.Length==0 || args[0]=="test") return await OfflineTests();
        if (args[0]=="contact")
        {
            using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(32));
            try
            {
                var devices=await DeviceCatalog.Find(limit.Token);
                if(devices.Count!=1) { Console.WriteLine("Select a single paired iPhone first.");return 3; }
                var card=await PhoneBook.Lookup(devices[0].Key,limit.Token,Console.WriteLine);
                Console.WriteLine($"name-chars={card?.Name.Length} photo-chars={card?.Photo.Length}");
                return card is null ? 2 : 0;
            }
            catch(Exception ex)
            {
                Console.WriteLine($"{ex.GetType().Name} 0x{ex.HResult:X8} {ex.Message}");
                return 1;
            }
        }
        if (args.FirstOrDefault() is "devices" or "handshake" or "read-bt")
        {
            using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var ct = budget.Token;
            var radio = new Radio();
            using (radio)
            try
            {
                var all = await DeviceCatalog.Find(ct,diagnostics:true);
                Console.WriteLine($"paired-mas={all.Count} connected={all.Count(p=>p.Connected)} allowed={all.Count(p=>p.Allowed)}");
                if (args[0]=="devices") return 0;
                if (all.Count != 1) return 3;
                await radio.Open(all.Single(),ct);
                Console.WriteLine($"OBEX handshake and folder selection succeeded refreshed={radio.Refreshed}");
                if (args[0]=="read-bt")
                {
                    var list = await radio.Protocol.List(ct);
                    var filtered = MapText.Filter(list);
                    Console.WriteLine("List ok; matches=" + filtered.Count);
                    if (filtered.Count > 0)
                    {
                        var last = await radio.Protocol.ReadBody(filtered[^1].Handle, ct);
                        Console.WriteLine("Latest target body parsed=" + !string.IsNullOrEmpty(MapText.Extract(last)));
                    }
                }
                await radio.Protocol.Disconnect(ct);
                return 0;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Stage {radio.Stage} error={ex.GetType().Name} HRESULT=0x{ex.HResult:X8}");
                if (ex is ObexException ob) Console.WriteLine("OBEX=" + ob.Code.ToString("X2"));
                return 1;
            }
        }
        return 0;
    }
}
