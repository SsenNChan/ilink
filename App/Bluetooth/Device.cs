using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Rfcomm;
using Windows.Devices.Enumeration;
using Windows.Networking.Sockets;
using Windows.Storage.Streams;

namespace PokeDesk.Bluetooth;

internal record PairedPhone(string ServiceId, string AepId, string Key, bool Connected, bool Allowed);

internal static class DeviceCatalog
{
    public static async Task<List<(string Key,string Name)>> Choices(CancellationToken ct)
    {
        var scan=Find(ct);
        var names=DeviceInformation.FindAllAsync(BluetoothDevice.GetDeviceSelectorFromPairingState(true)).AsTask(ct);
        await Task.WhenAll(scan,names);
        var services=await scan;
        var paired=await names;
        return services.Select((item,index) =>
        {
            string? name=paired.FirstOrDefault(dev=>dev.Id.Equals(item.AepId,StringComparison.OrdinalIgnoreCase))?.Name;
            return (item.Key,string.IsNullOrWhiteSpace(name)?$"已配对设备 {index+1}":name);
        }).ToList();
    }
    private const string Parent = "System.Devices.AepService.AepId";
    private const string Paired = "System.Devices.AepService.ParentAepIsPaired";
    public static async Task<List<PairedPhone>> Find(CancellationToken ct, bool phoneBook=false, bool diagnostics=false)
    {
        string query = RfcommDeviceService.GetDeviceSelector(phoneBook
            ? RfcommServiceId.PhoneBookAccessPse : RfcommServiceId.FromShortId(0x1132));
        var services = await DeviceInformation.FindAllAsync(query, [Parent,Paired]).AsTask(ct);
        // 已连接列表只用于诊断。实际连接由服务配对信息、权限及加密套接字共同核对。
        var connected = diagnostics ? await DeviceInformation.FindAllAsync(BluetoothDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected)).AsTask(ct) : null;
        var result = new List<PairedPhone>();
        foreach (var s in services)
        {
            if (s.Properties.GetValueOrDefault(Paired) is not true || s.Properties.GetValueOrDefault(Parent) is not string parent
                || string.IsNullOrWhiteSpace(parent)) continue;
            var status = DeviceAccessInformation.CreateFromId(s.Id).CurrentStatus;
            bool active = connected?.Any(d => d.Id.Equals(parent,StringComparison.OrdinalIgnoreCase))==true;
            result.Add(new PairedPhone(s.Id,parent,Hash.Of(parent),active,status is DeviceAccessStatus.Allowed or DeviceAccessStatus.Unspecified));
        }
        return result.GroupBy(x => x.Key).Select(g => g.First()).ToList();
    }
}

internal sealed class Radio : IDisposable
{
    private RfcommDeviceService? _service;
    private StreamSocket? _socket;
    private Stream? _reader, _writer;
    public ulong Address { get; private set; }
    public string Stage { get; private set; } = "start";
    public Obex Protocol { get; private set; } = null!;
    internal bool Refreshed { get; private set; }
    private BluetoothDevice? _parent;

    private static void Verify(BluetoothDevice phone,PairedPhone expected)
    {
        if(!string.Equals(phone.DeviceId,expected.AepId,StringComparison.OrdinalIgnoreCase)||
           !phone.DeviceInformation.Pairing.IsPaired)
            throw new InvalidDataException("设备配对状态有变化。");
    }
    private async Task Refresh(PairedPhone device,bool phoneBook,CancellationToken ct)
    {
        // 手机刚唤醒时 Windows 仍可列出旧服务，但直接连接可能返回 WSASERVICE_NOT_FOUND。
        // 只向绑定的已配对手机重新查询本次使用的服务，不改变配对、权限和加密级别。
        Stage="refresh";
        Refreshed=true;
        _parent=await BluetoothDevice.FromIdAsync(device.AepId).AsTask(ct)??throw new IOException("无法打开已配对设备。");
        Verify(_parent,device);
        var type=phoneBook?RfcommServiceId.PhoneBookAccessPse:RfcommServiceId.FromShortId(0x1132);
        var found=await _parent.GetRfcommServicesForIdAsync(type,BluetoothCacheMode.Uncached).AsTask(ct);
        var services=found.Services.ToArray();
        RfcommDeviceService? chosen=null;
        try
        {
            foreach(var service in services)
            {
                if(service.ServiceId.Uuid!=type.Uuid)continue;
                Verify(service.Device,device);
                if(service.Device.BluetoothAddress!=_parent.BluetoothAddress)continue;
                chosen=service;break;
            }
            if(chosen==null)throw new IOException("当前无法连接手机蓝牙服务。");
            if(!ReferenceEquals(_service,chosen))_service?.Dispose();
            _service=chosen;
        }
        finally{foreach(var service in services)if(!ReferenceEquals(service,chosen))service.Dispose();}
    }
    private async Task Connect(CancellationToken ct)
    {
        Stage="socket";
        var service=_service??throw new IOException("蓝牙服务未就绪。");
        Address=service.Device.BluetoothAddress;
        _socket=new StreamSocket();
        await _socket.ConnectAsync(service.ConnectionHostName,service.ConnectionServiceName,
            SocketProtectionLevel.BluetoothEncryptionWithAuthentication).AsTask(ct);
    }

    public async Task Open(PairedPhone device, CancellationToken ct, bool phoneBook=false)
    {
        if (!device.Allowed) throw new UnauthorizedAccessException();
        Stage = "rfcomm";
        _service = await RfcommDeviceService.FromIdAsync(device.ServiceId).AsTask(ct);
        if (_service is null) throw new IOException("蓝牙消息服务正在使用中，或系统未授权访问。");
        Verify(_service.Device,device);
        if(_service.Device.ConnectionStatus==BluetoothConnectionStatus.Disconnected)
            await Refresh(device,phoneBook,ct);
        try{await Connect(ct);}
        catch(Exception ex) when(!Refreshed&&(ex.HResult&0xffff)==10108&&!ct.IsCancellationRequested)
        {
            _socket?.Dispose();_socket=null;
            await Refresh(device,phoneBook,ct);
            await Connect(ct);
        }
        _reader = _socket!.InputStream.AsStreamForRead();
        _writer = _socket.OutputStream.AsStreamForWrite();
        Protocol = new Obex(_reader,_writer);
        Stage = phoneBook ? "pbap" : "map";
        await Protocol.Connect(ct,phoneBook);
        Stage = "ready";
    }

    public void Dispose()
    {
        try { _socket?.Dispose(); } catch { }
        try { _reader?.Dispose(); } catch { }
        try { _writer?.Dispose(); } catch { }
        try { _service?.Dispose(); } catch { }
        try { _parent?.Dispose(); } catch { }
        _socket = null; _service = null; _parent=null; _reader = null; _writer = null;
    }
}
