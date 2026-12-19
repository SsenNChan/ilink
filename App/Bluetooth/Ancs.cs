using System.Buffers.Binary;
using System.Threading.Channels;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Enumeration;
using Windows.Storage.Streams;

namespace PokeDesk.Bluetooth;

internal readonly record struct NoticeEvent(byte Kind,byte Flags,byte Category,uint Uid)
{
    internal bool Silent => (Flags & 5)!=0;
    internal static NoticeEvent? Parse(ReadOnlySpan<byte> bytes) =>
        bytes.Length!=8 || bytes[0]>2?null:new(bytes[0],bytes[1],bytes[2],BinaryPrimitives.ReadUInt32LittleEndian(bytes[4..]));
}
internal record MobileNotice(uint Uid,string App,string Name,string Title,string Subtitle,string Body,long At,byte Category,bool Silent);
internal record PhoneStatus(string Code,string Name="",int? Battery=null);

// 每次只发一条属性请求。响应可能在 UTF-8 字符或长度字段的中间被任意分包。
internal sealed class AncsResponse(byte[] header,byte[] attributes)
{
    private byte[] _buffer=new byte[256];
    private int _size;
    internal static byte[] Header(uint uid) => [0,(byte)uid,(byte)(uid>>8),(byte)(uid>>16),(byte)(uid>>24)];
    internal static byte[] AppHeader(string app) => [1,..Encoding.UTF8.GetBytes(app),0];
    internal static byte[] Details(uint uid) => [..Header(uid),0,1,0,1,2,0,1,3,0,8,5];
    internal static bool ValidApp(string id) => id.Length is >0 and <=255 && id.All(c=>char.IsAsciiLetterOrDigit(c)||c is '.' or '-' or '_');
    internal string[]? Push(ReadOnlySpan<byte> part)
    {
        if(part.Length==0||part.Length>8192-_size)throw new InvalidDataException();
        if(_size+part.Length>_buffer.Length)Array.Resize(ref _buffer,Math.Min(8192,(_size+part.Length)*2));
        part.CopyTo(_buffer.AsSpan(_size));_size+=part.Length;
        var bytes=_buffer.AsSpan(0,_size);
        if(!bytes[..Math.Min(_size,header.Length)].SequenceEqual(header.AsSpan(0,Math.Min(_size,header.Length))))throw new InvalidDataException();
        int pos=header.Length;
        Span<int> starts=stackalloc int[attributes.Length],lengths=stackalloc int[attributes.Length];
        for(int i=0;i<attributes.Length;i++)
        {
            if(_size-pos<3)return null;
            if(bytes[pos]!=attributes[i])throw new InvalidDataException();
            int length=BinaryPrimitives.ReadUInt16LittleEndian(bytes[(pos+1)..]);
            pos+=3;
            if(length>8192-pos)throw new InvalidDataException();
            if(_size-pos<length)return null;
            starts[i]=pos;lengths[i]=length;
            pos+=length;
        }
        if(pos!=_size)throw new InvalidDataException();
        var result=new string[attributes.Length];
        for(int i=0;i<attributes.Length;i++)
            result[i]=Encoding.UTF8.GetString(bytes.Slice(starts[i],lengths[i])).Replace("\0","").TrimEnd('\uFFFD');
        return result;
    }
}

// 系统通知使用独立的 BLE 连接。只允许与消息设备有同一 Windows 容器标识的已配对端点。
internal sealed class Ancs
{
    internal static readonly Guid ServiceId=new("7905F431-B5CE-4E99-A40F-4B1E122D00D0");
    private static readonly Guid SourceId=new("9FBF120D-6301-42D9-8C58-25E699A21DBD");
    private static readonly Guid ControlId=new("69D1D8F3-45E1-49A8-9821-9BBDFDAAD9D9");
    private static readonly Guid DataId=new("22EAC6E9-24D6-4BB5-BE44-B36ACE7C7BFB");
    private const string Container="System.Devices.Aep.ContainerId";
    private readonly Channel<NoticeEvent> _events=Channel.CreateBounded<NoticeEvent>(2048);
    private readonly Channel<byte[]> _data=Channel.CreateBounded<byte[]>(512);
    private readonly Dictionary<string,string> _names=new(StringComparer.OrdinalIgnoreCase);
    private readonly CancellationTokenSource _lost=new();
    private GattCharacteristic? _control;
    internal event Action<PhoneStatus>? Status;
    internal event Action<MobileNotice>? Received;
    internal event Action<uint>? Removed;
    private PhoneStatus _status=new("connecting");
    private void Report(PhoneStatus s){_status=s;Status?.Invoke(s);}
    private static byte[] BytesOf(IBuffer buffer)
    {
        using var reader=DataReader.FromBuffer(buffer);
        byte[] bytes=new byte[reader.UnconsumedBufferLength];
        reader.ReadBytes(bytes);return bytes;
    }
    private static IBuffer Buffer(byte[] bytes)
    {
        using var writer=new DataWriter();
        writer.WriteBytes(bytes);return writer.DetachBuffer();
    }
    private void Lost(){try{_lost.Cancel();}catch(ObjectDisposedException){}}
    private void OnState(BluetoothLEDevice sender,object args)
    {
        try{if(sender.ConnectionStatus==BluetoothConnectionStatus.Disconnected)Lost();}catch{Lost();}
    }
    private void OnSource(GattCharacteristic sender,GattValueChangedEventArgs e)
    {
        try
        {
            if(NoticeEvent.Parse(BytesOf(e.CharacteristicValue)) is { } item && !_events.Writer.TryWrite(item))Lost();
        }
        catch{Lost();}
    }
    private void OnData(GattCharacteristic sender,GattValueChangedEventArgs e)
    {
        try{if(!_data.Writer.TryWrite(BytesOf(e.CharacteristicValue)))Lost();}catch{Lost();}
    }
    private void BatteryChanged(GattCharacteristic sender,GattValueChangedEventArgs e)
    {
        try{SetBattery(BytesOf(e.CharacteristicValue));}catch{ }
    }
    private void SetBattery(byte[] bytes)
    {
        if(bytes.Length==1&&bytes[0]<=100&&_status.Battery!=bytes[0])Report(_status with {Battery=bytes[0]});
    }

    private static async Task<(BluetoothLEDevice Device,string Name)> Resolve(string key,CancellationToken ct)
    {
        var paired=await DeviceInformation.FindAllAsync(BluetoothDevice.GetDeviceSelectorFromPairingState(true),[Container]).AsTask(ct);
        var phone=paired.SingleOrDefault(x=>Hash.Of(x.Id)==key);
        if(phone?.Properties.GetValueOrDefault(Container) is not Guid id||id==Guid.Empty)throw new IOException("未找到绑定设备。");
        var le=await DeviceInformation.FindAllAsync(BluetoothLEDevice.GetDeviceSelectorFromPairingState(true),[Container]).AsTask(ct);
        var endpoint=le.SingleOrDefault(x=>x.Properties.GetValueOrDefault(Container) is Guid group&&group==id);
        if(endpoint==null)throw new IOException("未找到低功耗蓝牙端点。");
        var bt=await BluetoothLEDevice.FromIdAsync(endpoint.Id).AsTask(ct)??throw new UnauthorizedAccessException();
        if(!bt.DeviceInformation.Pairing.IsPaired){bt.Dispose();throw new UnauthorizedAccessException();}
        return (bt,phone.Name);
    }
    private static async Task<GattDeviceService> Open(BluetoothLEDevice bt,Guid uuid,CancellationToken ct)
    {
        var found=await bt.GetGattServicesForUuidAsync(uuid,BluetoothCacheMode.Cached).AsTask(ct);
        if(found.Status==GattCommunicationStatus.AccessDenied)throw new UnauthorizedAccessException();
        if(found.Services.Count==0)found=await bt.GetGattServicesForUuidAsync(uuid,BluetoothCacheMode.Uncached).AsTask(ct);
        if(found.Services.Count==0)throw new IOException("蓝牙服务不可用。");
        var service=found.Services[0];
        foreach(var other in found.Services.Skip(1))other.Dispose();
        try
        {
            if(await service.RequestAccessAsync().AsTask(ct)!=DeviceAccessStatus.Allowed)throw new UnauthorizedAccessException();
            var open=await service.OpenAsync(GattSharingMode.SharedReadAndWrite).AsTask(ct);
            if(open is not (GattOpenStatus.Success or GattOpenStatus.AlreadyOpened))throw new IOException(open.ToString());
            return service;
        }
        catch{service.Dispose();throw;}
    }
    private static async Task Subscribe(GattCharacteristic c,CancellationToken ct)
    {
        var status=await c.WriteClientCharacteristicConfigurationDescriptorWithResultAsync(
            GattClientCharacteristicConfigurationDescriptorValue.Notify).AsTask(ct);
        if(status.Status==GattCommunicationStatus.AccessDenied||status.ProtocolError is 5 or 8 or 15)
            throw new UnauthorizedAccessException();
        if(status.Status!=GattCommunicationStatus.Success)throw new IOException(status.Status.ToString());
    }
    private async Task WatchBattery(BluetoothLEDevice bt,CancellationToken ct)
    {
        try
        {
            using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(9000);
            using var service=await Open(bt,GattServiceUuids.Battery,limit.Token);
            var chars=await service.GetCharacteristicsForUuidAsync(GattCharacteristicUuids.BatteryLevel).AsTask(limit.Token);
            var c=chars.Characteristics.FirstOrDefault();
            if(c==null)return;
            var read=await c.ReadValueAsync(BluetoothCacheMode.Uncached).AsTask(limit.Token);
            if(read.Status==GattCommunicationStatus.Success)SetBattery(BytesOf(read.Value));
            c.ValueChanged+=BatteryChanged;
            try{
                if(c.CharacteristicProperties.HasFlag(GattCharacteristicProperties.Notify))
                {
                    await Subscribe(c,limit.Token);
                    await Task.Delay(Timeout.Infinite,ct);
                }
                else while(!ct.IsCancellationRequested)
                {
                    await Task.Delay(TimeSpan.FromMinutes(5),ct);
                    read=await c.ReadValueAsync(BluetoothCacheMode.Uncached).AsTask(ct);
                    if(read.Status==GattCommunicationStatus.Success)SetBattery(BytesOf(read.Value));
                }
            }finally{c.ValueChanged-=BatteryChanged;}
        }
        catch(Exception){ /* 电量是可选服务。 */ }
    }
    private async Task<string[]?> Request(byte[] request,AncsResponse response,CancellationToken ct)
    {
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(6000);
        var write=await _control!.WriteValueWithResultAsync(Buffer(request),GattWriteOption.WriteWithResponse).AsTask(limit.Token);
        if(write.Status==GattCommunicationStatus.ProtocolError&&write.ProtocolError is >=0xa0 and <=0xa3)return null;
        if(write.Status==GattCommunicationStatus.AccessDenied||write.ProtocolError is 5 or 8 or 15)throw new UnauthorizedAccessException();
        if(write.Status!=GattCommunicationStatus.Success)throw new IOException(write.Status.ToString());
        while(true)
        {
            var part=await _data.Reader.ReadAsync(limit.Token);
            if(response.Push(part) is { } fields)return fields;
        }
    }
    private async Task Consume(NoticeEvent e,CancellationToken ct)
    {
        if(e.Kind==2){Removed?.Invoke(e.Uid);return;}
        if(e.Category==1)return; // 不提供来电控制。
        var fields=await Request(AncsResponse.Details(e.Uid),new(AncsResponse.Header(e.Uid),[0,1,2,3,5]),ct);
        if(fields==null||!AncsResponse.ValidApp(fields[0]))return;
        var app=fields[0];
        if(!_names.TryGetValue(app,out var name))
        {
            var label=AncsResponse.AppHeader(app);
            var info=await Request([..label,0],new(label,[0]),ct);
            name=MessageAlert.Line(info?[0]??"",80);
            if(name.Length==0)name=app.Split('.').Last();
            _names[app]=name;
        }
        long at=MapText.Time(fields[4])??DateTimeOffset.Now.ToUnixTimeMilliseconds();
        ct.ThrowIfCancellationRequested();
        Received?.Invoke(new(e.Uid,app,name,fields[1],fields[2],fields[3],at,e.Category,e.Silent));
    }
    public async Task Run(string key,CancellationToken stop)
    {
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(stop,_lost.Token);
        var ct=linked.Token;
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(25000);
        var (device,name)=await Resolve(key,budget.Token);
        using var bt=device;
        using var service=await Open(bt,ServiceId,budget.Token);
        var discovered=await service.GetCharacteristicsAsync(BluetoothCacheMode.Uncached).AsTask(budget.Token);
        if(discovered.Status==GattCommunicationStatus.AccessDenied)throw new UnauthorizedAccessException();
        var chars=discovered.Characteristics;
        var source=chars.Single(x=>x.Uuid==SourceId);
        var data=chars.Single(x=>x.Uuid==DataId);
        _control=chars.Single(x=>x.Uuid==ControlId);
        bt.ConnectionStatusChanged+=OnState;
        data.ValueChanged+=OnData;
        source.ValueChanged+=OnSource;
        Task battery=Task.CompletedTask;
        try
        {
            if(service.Session.CanMaintainConnection)service.Session.MaintainConnection=true;
            await Subscribe(data,budget.Token);
            await Subscribe(source,budget.Token);
            Report(new("ready",name));
            battery=WatchBattery(bt,ct);
            await foreach(var e in _events.Reader.ReadAllAsync(ct))
                await Consume(e,ct);
        }
        finally
        {
            Lost();
            source.ValueChanged-=OnSource;
            data.ValueChanged-=OnData;
            bt.ConnectionStatusChanged-=OnState;
            try{if(service.Session.CanMaintainConnection)service.Session.MaintainConnection=false;}catch{}
            try{await battery.WaitAsync(TimeSpan.FromSeconds(1));}catch{}
            _lost.Dispose();
        }
    }
}