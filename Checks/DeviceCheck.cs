using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using PokeDesk.Bluetooth;
namespace PokeDesk.Checks;
internal static partial class Program
{
    // 仅核对唯一已配对手机的消息和电话簿服务，不输出设备名、地址或联系人。
    private static async Task<int> PairedServices()
    {
        using var timeout=new CancellationTokenSource(36000);
        var ct=timeout.Token;
        try
        {
            var paired=await DeviceCatalog.Find(ct);
            if(paired.Count!=1||!paired[0].Allowed)return 2;
            using var device=await BluetoothDevice.FromIdAsync(paired[0].AepId).AsTask(ct);
            if(device==null||!device.DeviceInformation.Pairing.IsPaired)return 3;
            bool ready=true;
            foreach(var id in new[]{Windows.Devices.Bluetooth.Rfcomm.RfcommServiceId.FromShortId(0x1132),Windows.Devices.Bluetooth.Rfcomm.RfcommServiceId.PhoneBookAccessPse})
            foreach(var mode in new[]{BluetoothCacheMode.Cached,BluetoothCacheMode.Uncached})
            {
                var result=await device.GetRfcommServicesForIdAsync(id,mode).AsTask(ct);
                Console.WriteLine($"RFCOMM {id.AsShortId():x} {mode}: {result.Error}, count={result.Services.Count}, state={device.ConnectionStatus}");
                if(mode==BluetoothCacheMode.Uncached&&result.Services.Count==0)ready=false;
                foreach(var service in result.Services)service.Dispose();
            }
            return ready?0:4;
        }
        catch(Exception ex){Console.WriteLine($"RFCOMM {ex.GetType().Name} 0x{ex.HResult:X8}");return 1;}
    }
    private static async Task<int> TestAncs()
    {
        using var stop=new CancellationTokenSource(19000);
        var ct=stop.Token;
        var mas=await DeviceCatalog.Find(ct);
        if(mas.Count!=1)return 2;
        var ancs=new Ancs();
        int count=0,previews=0,labels=0,silent=0,removed=0;
        bool ready=false;
        var apps=new System.Collections.Generic.HashSet<string>();
        ancs.Status+=s=>{ready=s.Code=="ready";Console.WriteLine($"ANCS {s.Code} battery={s.Battery.HasValue}");};
        ancs.Received+=m=>{count++;if(m.Body.Length>0)previews++;if(m.Silent)silent++;apps.Add(m.App);if(m.Name.Length>0)labels++;};
        ancs.Removed+=_=>removed++;
        try{await ancs.Run(mas[0].Key,ct);}
        catch(OperationCanceledException)when(ct.IsCancellationRequested){}
        catch(Exception e){Console.WriteLine($"{e.GetType().Name} 0x{e.HResult:X8} {e.StackTrace?.Split('\n')[0]}");return 3;}
        finally{Console.WriteLine($"notifications={count} apps={apps.Count} previews={previews} labels={labels} silent={silent} removed={removed}");}
        return ready?0:1;
    }
    private static async Task<int> MapFeatures()
    {
        using var stop=new CancellationTokenSource(26000);
        var ct=stop.Token;
        var mas=await DeviceCatalog.Find(ct);
        if(mas.Count!=1)return 2;
        using var radio=new Radio();
        await radio.Open(mas[0],ct);
        foreach(var folder in new[]{"","inbox","sent"})
        try{
            var data=await radio.Protocol.Get(folder,folder.Length==0?"x-obex/folder-listing":"x-bt/MAP-msg-listing",folder.Length==0?[]:Bytes.App(1,2,4,0,0x10,4,0,0,0x1d,0xfe),ct);
            using var reader=System.Xml.XmlReader.Create(new System.IO.MemoryStream(data),new System.Xml.XmlReaderSettings{XmlResolver=null,DtdProcessing=System.Xml.DtdProcessing.Ignore});
            var doc=System.Xml.Linq.XDocument.Load(reader);
            var rows=doc.Descendants("msg").ToList();
            var folders=doc.Descendants("folder").Select(f=>f.Attribute("name")?.Value).Where(s=>s is "inbox" or "sent" or "outbox" or "deleted");
            if(folder.Length==0)Console.WriteLine("Folders "+string.Join(",",folders));
            else Console.WriteLine($"{folder} records={rows.Count} fields={string.Join(',',rows.SelectMany(r=>r.Attributes().Select(a=>a.Name.LocalName)).Distinct())} read={rows.Count(r=>r.Attribute("read")?.Value=="yes")} unread={rows.Count(r=>r.Attribute("read")?.Value=="no")} types={string.Join(',',rows.GroupBy(r=>r.Attribute("type")?.Value).Select(x=>x.Key+":"+x.Count()))} peers={rows.Select(r=>r.Attribute("sender_addressing")?.Value).Distinct().Count()}");
        }catch(ObexException ex){Console.WriteLine($"{folder} rejected {ex.Code:X2}");}
        await radio.Protocol.Disconnect(ct);
        return 0;
    }
    private static async Task<int> DeviceCheck()
    {
        var service=new Guid("7905F431-B5CE-4E99-A40F-4B1E122D00D0");
        using var stop=new CancellationTokenSource(30000);
        var ct=stop.Token;
        var mas=await DeviceCatalog.Find(ct);
        string[] props=["System.Devices.ContainerId","System.Devices.Aep.ContainerId","System.Devices.Aep.DeviceAddress","System.Devices.Aep.IsConnected"];
        var classic=await DeviceInformation.FindAllAsync(BluetoothDevice.GetDeviceSelectorFromPairingState(true),props).AsTask(ct);
        var le=await DeviceInformation.FindAllAsync(BluetoothLEDevice.GetDeviceSelectorFromPairingState(true),props).AsTask(ct);
        Console.WriteLine($"MAP={mas.Count}, paired LE={le.Count}");
        foreach(var a in classic.Where(a=>mas.Any(m=>m.AepId.Equals(a.Id,StringComparison.OrdinalIgnoreCase))))
        {
            Console.WriteLine("Classic properties: "+string.Join(",",props.Select(p=>a.Properties.TryGetValue(p,out var v)?v?.GetType().Name:"none")));
            foreach(var b in le)
            {
                var matches=props.Take(3).Select(p=>a.Properties.TryGetValue(p,out var x)&&x!=null&&b.Properties.TryGetValue(p,out var y)&&x.Equals(y)).ToArray();
                bool same=a.Name==b.Name;
                Console.WriteLine($"LE paired: match={string.Join(',',matches)} sameName={same} connected={b.Properties[props[3]]}");
                if(!matches.Any(x=>x)&&!same)continue;
                using var device=await BluetoothLEDevice.FromIdAsync(b.Id).AsTask(ct);
                if(device==null){Console.WriteLine("No access");continue;}
                var svcs=await device.GetGattServicesForUuidAsync(service,BluetoothCacheMode.Cached).AsTask(ct);
                Console.WriteLine($"ANCS={svcs.Status} instances={svcs.Services.Count} paired={device.DeviceInformation.Pairing.IsPaired}");
                foreach(var svc in svcs.Services)
                {
                    using(svc)
                    {
                        Console.WriteLine($"request={await svc.RequestAccessAsync().AsTask(ct)} open={await svc.OpenAsync(GattSharingMode.SharedReadAndWrite).AsTask(ct)}");
                        var chars=await svc.GetCharacteristicsAsync(BluetoothCacheMode.Uncached).AsTask(ct);
                        Console.WriteLine($"ANCS characteristics={chars.Status} count={chars.Characteristics.Count}");
                        foreach(var c in chars.Characteristics)Console.WriteLine(c.Uuid+" "+c.CharacteristicProperties);
                    }
                }
            }
        }
        return 0;
    }
}