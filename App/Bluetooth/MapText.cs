using System.Xml;
using System.Xml.Linq;

namespace PokeDesk.Bluetooth;

internal record MapItem(string Handle, long At, string Preview, int Size, string Name="",string Peer="",bool Mine=false,bool? Read=null)
{
    public string Identity => $"{Peer}|{Mine}|{At}|{Handle}|{Size}";
}

internal static class MapText
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly string[] TimeFormats=["yyyyMMdd'T'HHmmsszzz","yyyyMMdd'T'HHmmss"];
    private static readonly Regex Escaping = new(@"^/*END:MSG", RegexOptions.Multiline | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
    private static readonly Regex Unescaping = new(@"^/(?=/*END:MSG)", RegexOptions.Multiline | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));

    public static byte[] Compose(string body,string recipient)
    {
        var number=Address.Recipient(recipient)??throw new ArgumentException("请检查收件人地址。");
        string field=number.Contains('@')?"EMAIL":"TEL";
        string text = Target.Text(body).ReplaceLineEndings("\r\n");
        string payload = "BEGIN:MSG\r\n" + Escaping.Replace(text, "/$0") + "\r\nEND:MSG\r\n";
        // 保留 iPhone 信息服务的消息类型和完整目的地址。TYPE:EMAIL 会切换到邮件服务。
        // MAP 的 LENGTH 按 UTF-8 字节计算，包括 BEGIN:MSG 与 END:MSG 的行结束符。
        string envelope = "BEGIN:BMSG\r\nVERSION:1.0\r\nSTATUS:UNREAD\r\nTYPE:SMS_GSM\r\nFOLDER:telecom/msg/outbox\r\n"
            + "BEGIN:VCARD\r\nVERSION:2.1\r\nN:\r\nEND:VCARD\r\n"
            + "BEGIN:BENV\r\nBEGIN:VCARD\r\nVERSION:2.1\r\nN:\r\n"+field+":" + number
            + "\r\nEND:VCARD\r\nBEGIN:BBODY\r\nCHARSET:UTF-8\r\nLENGTH:" + Utf8.GetByteCount(payload).ToString(CultureInfo.InvariantCulture)
            + "\r\n" + payload + "END:BBODY\r\nEND:BENV\r\nEND:BMSG\r\n";
        return Utf8.GetBytes(envelope);
    }

    public static string? Extract(byte[] bMessage,string? expected=null,bool mine=false)
    {
        var text = Utf8.GetString(bMessage).TrimStart('\uFEFF').ReplaceLineEndings("\n");
        int start = text.IndexOf("\nBEGIN:MSG\n", StringComparison.OrdinalIgnoreCase);
        if (start < 0) return null;
        string header = text[..start];
        // 二次核对提供了发信人名片的设备，防止会话重建后复用旧句柄。
        int env = header.IndexOf("\nBEGIN:BENV", StringComparison.OrdinalIgnoreCase);
        string sender = env > 0 ? (mine?header[env..]:header[..env]) : "";
        foreach (string line in sender.Split('\n'))
        {
            var colon = line.IndexOf(':');
            if (colon <= 0 || colon == line.Length - 1) continue;
            string key = line[..colon].Split(';')[0];
            key=key[(key.LastIndexOf('.')+1)..];
            if (expected!=null && (key.Equals("TEL",StringComparison.OrdinalIgnoreCase)||key.Equals("EMAIL",StringComparison.OrdinalIgnoreCase)) && !Address.Same(expected,line[(colon+1)..]))
                throw new InvalidDataException("发件人信息不匹配。");
        }
        start += "\nBEGIN:MSG\n".Length;
        int end = text.IndexOf("\nEND:MSG", start, StringComparison.OrdinalIgnoreCase);
        if (end < start) return null;
        return Unescaping.Replace(text[start..end], "").TrimEnd('\0');
    }

    public static long? Time(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var s = raw.Trim();
        if (s.EndsWith('Z')) s = s[..^1] + "+00:00";
        if (s.Length == 20 && s[15] is '+' or '-') s = s.Insert(18, ":");
        if (DateTimeOffset.TryParseExact(s,TimeFormats,
            CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var at))
            return at.ToUnixTimeMilliseconds();
        return null;
    }

    public static List<MapItem> Filter(byte[] xml,bool sent=false)
    {
        var items = new List<MapItem>();
        if (xml.Length == 0) return items;
        using var input = new MemoryStream(xml);
        using var reader = XmlReader.Create(input, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, MaxCharactersInDocument = 4194304,
            MaxCharactersFromEntities = 256, IgnoreComments = true, CheckCharacters = false
        });
        string address=sent?"recipient_addressing":"sender_addressing";
        string name=sent?"recipient_name":"sender_name";
        while (reader.Read())
        {
            if (reader.NodeType != XmlNodeType.Element || !reader.LocalName.Equals("msg", StringComparison.OrdinalIgnoreCase))
                continue;
            if(Address.Incoming(reader.GetAttribute(address)) is not { } peer)continue;
            string? handle = reader.GetAttribute("handle");
            if (handle is null || !Regex.IsMatch(handle, "^[a-fA-F0-9]{1,32}$")) continue;
            if (Time(reader.GetAttribute("datetime")) is not long at) continue;
            string? type = reader.GetAttribute("type");
            if (type is not null && type.Equals("EMAIL",StringComparison.OrdinalIgnoreCase)) continue;
            _ = int.TryParse(reader.GetAttribute("size"), out int size);
            items.Add(new MapItem(handle, at, reader.GetAttribute("subject") ?? "", size,
                ContactCard.CleanName(reader.GetAttribute(name)),peer,sent,
                reader.GetAttribute("read")?.ToLowerInvariant() switch {"yes"=>true,"no"=>false,_=>null}));
        }
        return items.OrderBy(m => m.At).ToList();
    }
}
