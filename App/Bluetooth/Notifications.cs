using Windows.Devices.Bluetooth.Rfcomm;
using Windows.Networking.Sockets;
using Windows.Storage.Streams;

namespace PokeDesk.Bluetooth;

// MNS 只用作刷新信号。绝不把通知里的正文或联系人写进历史记录。
internal sealed class Notifications(ulong address,Action refresh) : IDisposable
{
    private RfcommServiceProvider? _service;
    private StreamSocketListener? _listener;
    private readonly CancellationTokenSource _stop = new();
    private readonly object _access = new();
    private StreamSocket? _active;
    private bool _disposed;
    public bool Live { get; private set; }
    public int Events { get; private set; }

    private static IBuffer Buffer(byte[] payload)
    {
        using var writer = new DataWriter();
        writer.WriteBytes(payload);
        return writer.DetachBuffer();
    }
    public async Task Start(CancellationToken ct)
    {
        var service = await RfcommServiceProvider.CreateAsync(RfcommServiceId.FromShortId(0x1133)).AsTask(ct);
        if (service is null) throw new IOException("MNS 不可用。");
        _service=service;
        _listener = new StreamSocketListener();
        _listener.ConnectionReceived += Accept;
        await _listener.BindServiceNameAsync(service.ServiceId.AsString(),SocketProtectionLevel.BluetoothEncryptionWithAuthentication).AsTask(ct);
        service.SdpRawAttributes[0x0009]=Buffer([0x35,8,0x35,6,0x19,0x11,0x34,0x09,1,4]);
        service.SdpRawAttributes[0x0317]=Buffer([0x0a,0,0,0,0x1f]);
        byte[] name=Encoding.UTF8.GetBytes("iLink MNS");
        service.SdpRawAttributes[0x0100]=Buffer([0x25,(byte)name.Length,..name]);
        service.StartAdvertising(_listener,false);
    }
    private async void Accept(StreamSocketListener sender,StreamSocketListenerConnectionReceivedEventArgs args)
    {
        var socket = args.Socket;
        try
        {
            string raw = socket.Information.RemoteAddress.CanonicalName;
            string hex = Regex.Replace(raw,@"[^0-9A-Fa-f]","");
            if (hex.Length!=12 || !ulong.TryParse(hex,NumberStyles.HexNumber,CultureInfo.InvariantCulture,out var from) || from!=address)
                return;
            lock(_access)
            {
                if (_disposed || _active!=null) return;
                _active=socket;
            }
            var ct=_stop.Token;
            using var input=socket.InputStream.AsStreamForRead();
            using var output=socket.OutputStream.AsStreamForWrite();
            var open=await Bytes.Receive(input,ct);
            if (open.Code!=0x80 || open.Data.Length<4 || !open.Headers(4).Any(h=>h.Tag==0x46 && h.Bytes.SequenceEqual(Bytes.Mns)))
            {
                await Bytes.Write(output,0xc3,[],ct);
                return;
            }
            await Bytes.Write(output,0xa0,[0x10,0,0x40,0,0xcb,0,0,0,1,..Bytes.H(0x4a,Bytes.Mns)],ct);
            Live=true;
            int length=0;
            while (!ct.IsCancellationRequested)
            {
                var p=await Bytes.Receive(input,ct);
                if (p.Code==0x81) { await Bytes.Write(output,0xa0,[],ct); break; }
                if (p.Code==0xff) { length=0; await Bytes.Write(output,0xa0,[],ct); continue; }
                if (p.Code is not (0x02 or 0x82)) { await Bytes.Write(output,0xd1,[],ct); continue; }
                length+=p.Data.Length;
                if (length>131072) break;
                bool final=p.Code==0x82;
                await Bytes.Write(output,final ? (byte)0xa0 : (byte)0x90,[],ct);
                if (final) { length=0; Events++; refresh(); }
            }
        }
        catch { /* 收不到推送时改用定时读取。 */ }
        finally
        {
            lock(_access) if (_active==socket) { _active=null; Live=false; }
            try { socket.Dispose(); } catch { }
        }
    }
    public void Dispose()
    {
        lock(_access)
        {
            if (_disposed) return;
            _disposed=true;
            try { _stop.Cancel(); } catch { }
            try { _service?.StopAdvertising(); } catch { }
            try { if (_listener!=null) _listener.ConnectionReceived -= Accept; _listener?.Dispose(); } catch { }
            try { _active?.Dispose(); } catch { }
            Live=false;
        }
    }
}
