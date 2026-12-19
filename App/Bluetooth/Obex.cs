using System.Buffers.Binary;

namespace PokeDesk.Bluetooth;

internal sealed class ObexException(byte code) : IOException($"OBEX 0x{code:X2}")
{
    public byte Code { get; } = code;
}

internal record Packet(byte Code, byte[] Data)
{
    public IEnumerable<(byte Tag, byte[] Bytes)> Headers(int start = 0)
    {
        int i = start;
        while (i < Data.Length)
        {
            byte tag = Data[i++];
            int length;
            if (tag < 0x80)
            {
                if (i + 2 > Data.Length) throw new InvalidDataException("OBEX 标头不完整。");
                length = BinaryPrimitives.ReadUInt16BigEndian(Data.AsSpan(i, 2)) - 3;
                i += 2;
            }
            else length = tag < 0xC0 ? 1 : 4;
            if (length < 0 || i + length > Data.Length) throw new InvalidDataException("OBEX 标头越界。");
            yield return (tag, Data[i..(i+length)]);
            i += length;
        }
    }
}

internal static class Bytes
{
    public static readonly byte[] Mas = Convert.FromHexString("BB582B40420C11DBB0DE0800200C9A66");
    private static readonly byte[] Pbap = Convert.FromHexString("796135F0F0C511D809660800200C9A66");
    public static byte[] Service(bool contacts) => contacts ? Pbap : Mas;
    public static readonly byte[] Mns = Convert.FromHexString("BB582B41420C11DBB0DE0800200C9A66");
    public static byte[] H(byte tag, byte[] bytes)
    {
        var length = checked((ushort)(bytes.Length + 3));
        return [tag, (byte)(length >> 8), (byte)length, ..bytes];
    }
    public static byte[] Type(string mime) => H(0x42, Encoding.ASCII.GetBytes(mime + '\0'));
    public static byte[] Name(string name) => H(0x01, name.Length == 0 ? [] : Encoding.BigEndianUnicode.GetBytes(name + "\0"));
    public static byte[] App(params byte[] args) => H(0x4c, args);
    public static async Task<Packet> Receive(Stream stream, CancellationToken ct)
    {
        byte[] header = new byte[3];
        await stream.ReadExactlyAsync(header,ct).ConfigureAwait(false);
        int length = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(1)) - 3;
        if (length < 0) throw new InvalidDataException("OBEX 报文长度无效。");
        byte[] data = new byte[length];
        await stream.ReadExactlyAsync(data,ct).ConfigureAwait(false);
        return new Packet(header[0], data);
    }
    public static async Task Write(Stream stream, byte code, byte[] data, CancellationToken ct)
    {
        await stream.WriteAsync(H(code,data), ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }
}

internal sealed class Obex(Stream input, Stream output)
{
    private int _packetSize = 1024;
    private byte[] _id = [];
    private async Task<Packet> Exchange(byte code, byte[] payload, CancellationToken ct, bool more = false)
    {
        if (payload.Length + 3 > _packetSize) throw new InvalidDataException("数据包超过对端限制。");
        await Bytes.Write(output, code, payload, ct).ConfigureAwait(false);
        var reply = await Bytes.Receive(input, ct).ConfigureAwait(false);
        if (reply.Code != 0xA0 && !(more && reply.Code == 0x90)) throw new ObexException(reply.Code);
        return reply;
    }

    public async Task Connect(CancellationToken ct, bool phoneBook=false)
    {
        var service=Bytes.Service(phoneBook);
        var p = await Exchange(0x80, [0x10,0,0x40,0x00,..Bytes.H(0x46,service)],ct);
        if (p.Data.Length < 4) throw new InvalidDataException("无效的 OBEX 握手。");
        _packetSize = Math.Min(16384, (int)BinaryPrimitives.ReadUInt16BigEndian(p.Data.AsSpan(2,2)));
        if (_packetSize < 255) throw new InvalidDataException("对端的包长无效。");
        foreach (var (tag, value) in p.Headers(4))
        {
            if (tag == 0xcb) _id = [0xcb,..value];
            if (tag == 0x4a && !value.AsSpan().SequenceEqual(service)) throw new InvalidDataException("服务标识不匹配。");
        }
        foreach (string folder in new[]{"","telecom",phoneBook ? "pb" : "msg"})
            await Exchange(0x85,[0x02,0x00,.._id,..Bytes.Name(folder)],ct);
    }

    public async Task<byte[]> Get(string name, string mime, byte[] parameters, CancellationToken ct)
    {
        byte[] next = [.._id,..Bytes.Name(name),..Bytes.Type(mime),..parameters];
        using var result = new MemoryStream();
        for (int i = 0; i < 4096; ++i)
        {
            Packet packet = await Exchange(0x83,next,ct,true);
            foreach (var (tag, data) in packet.Headers())
            {
                if (tag is not (0x48 or 0x49)) continue;
                if (result.Length + data.Length > 4 * 1024 * 1024) throw new InvalidDataException("消息列表过大。");
                result.Write(data);
            }
            if (packet.Code == 0xa0) return result.ToArray();
            next = _id;
        }
        throw new InvalidDataException("对端返回的分包过多。");
    }

    internal async Task Put(byte[] metadata, byte[] value, CancellationToken ct)
    {
        int sent = 0;
        do
        {
            int room = _packetSize - _id.Length - metadata.Length - 6;
            if (room <= 0) throw new InvalidDataException("可用包长不足。");
            int amount = Math.Min(room, value.Length - sent);
            bool last = sent + amount == value.Length;
            byte[] chunk = Bytes.H(last ? (byte)0x49 : (byte)0x48, value[sent..(sent+amount)]);
            var reply = await Exchange(last ? (byte)0x82 : (byte)0x02, [.._id,..metadata,..chunk],ct,!last);
            if (!last && reply.Code != 0x90) throw new InvalidDataException("发送提前结束。");
            sent += amount;
            metadata = [];
        } while (sent < value.Length);
    }

    public Task Notify(CancellationToken ct) => Put([..Bytes.Type("x-bt/MAP-NotificationRegistration"),..Bytes.App(0x0e,1,1)], [0x30],ct);
    public Task Push(byte[] body, CancellationToken ct) =>
        Put([..Bytes.Name("outbox"),..Bytes.Type("x-bt/message"),..Bytes.App(0x14,1,1)],body,ct);
    public Task<byte[]> ReadBody(string handle, CancellationToken ct) =>
        Get(handle, "x-bt/message", Bytes.App(0x0a,1,0,0x14,1,1),ct);
    public Task<byte[]> List(CancellationToken ct, bool basic = false,string folder="inbox") =>
        Get(folder,"x-bt/MAP-msg-listing", basic ? Bytes.App(1,2,4,0,0x13,1,0) :
            Bytes.App(1,2,4,0,0x10,4,0,0,0x10,0xfe),ct);
    public Task MarkRead(string handle,CancellationToken ct)
    {
        if(!Regex.IsMatch(handle,@"\A[0-9a-fA-F]{1,32}\z"))throw new ArgumentException("消息标识无效。");
        // MAP SetMessageStatus。只设置 readStatus=yes，从不请求删除或猜测通知的负向操作。
        return Put([..Bytes.Name(handle),..Bytes.Type("x-bt/messageStatus"),..Bytes.App(0x17,1,0,0x18,1,1)],[0x30],ct);
    }
    public Task Disconnect(CancellationToken ct) => Exchange(0x81,_id,ct);
}
