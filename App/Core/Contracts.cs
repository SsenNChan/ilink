namespace PokeDesk.Core;

// 示例号码用于离线测试和通讯录诊断，实际收件人由会话确定。
internal static class Target
{
    public const string Number = "+12025550142";
    public const string Display = "+1 202-555-0142";
    public const int MaxChars = 6000;
    public static bool IsMatch(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 80) return false;
        var s = Regex.Replace(value.Trim(), @"[\s().\-\u200e\u200f\u202a-\u202e\u2066-\u2069\u2010\u2011]", "");
        if (s.StartsWith("tel:", StringComparison.OrdinalIgnoreCase)) s = s[4..];
        return s == Number || s == Number[1..] || s == Number[2..] || s == "00" + Number[1..];
    }
    public static string Text(string value)
    {
        string s = value.ReplaceLineEndings("\n");
        if (string.IsNullOrWhiteSpace(s) || s.Length > MaxChars || s.Any(c => char.IsControl(c) && c != '\n' && c != '\t'))
            throw new ArgumentException("只支持 1 到 6000 个字符的纯文本。");
        _ = new UTF8Encoding(false, true).GetByteCount(s);
        return s;
    }
}

internal record Observed(string Source,string Identity,long At,bool Mine,string Body,
    string Peer=Target.Number,string Name="",string Handle="",bool? Read=null);
internal static class Address
{
    // 不用末尾几位猜收件人。号码在保存和生成信封时各校验一次，拒绝多号码与 vCard 控制字符。
    internal static string? Phone(string? input)
    {
        if(string.IsNullOrEmpty(input)||input.Length>80||input.Contains('@'))return null;
        // 手机清单中的号码通常已经规范化，纯 ASCII 数字无需正则替换和二次分配。
        if(input.Length is >=3 and <=24&&!input.AsSpan().ContainsAnyExceptInRange('0','9'))return input;
        if(input.Length is >=4 and <=16&&input[0]=='+'&&input[1] is >= '1' and <= '9'
            &&!input.AsSpan(2).ContainsAnyExceptInRange('0','9'))return input;
        if(input.Any(char.IsControl))return null;
        var s=input.Trim();
        if(s.StartsWith("tel:",StringComparison.OrdinalIgnoreCase))s=s[4..];
        s=Regex.Replace(s,@"[ ()\.\-\u00a0\u200e\u200f\u202a-\u202e\u2066-\u2069\u2010\u2011]","");
        if(!Regex.IsMatch(s,@"\A(?:\+[1-9][0-9]{2,14}|[0-9]{3,24})\z"))return null;
        return s;
    }
    // iMessage 与 RCS 都可能使用带域名的地址。不能把 @ 前的数字当成电话号码。
    internal static string? Mailbox(string? input)
    {
        if(string.IsNullOrEmpty(input)||input.Length>270||!input.Contains('@'))return null;
        var value=input.Trim(' ');
        if(value.StartsWith("mailto:",StringComparison.OrdinalIgnoreCase))value=value[7..];
        else if(value.StartsWith("sip:",StringComparison.OrdinalIgnoreCase))value=value[4..];
        int at=value.IndexOf('@');
        if(at is <1 or >64||value.Length>254||value[0]=='.'||value[at-1]=='.'||value.Contains("..",StringComparison.Ordinal))return null;
        foreach(char c in value.AsSpan(0,at))
            if(!char.IsAsciiLetterOrDigit(c)&&c is not ('.' or '-' or '_' or '+' or '\'' or '%' or '='))return null;
        var domain=value.AsSpan(at+1);
        if(!domain.Contains('.'))return null;
        int size=0;
        for(int i=0;i<domain.Length;i++)
        {
            char c=domain[i];
            if(c=='.')
            {
                if(size==0||domain[i-1]=='-')return null;
                size=0;
                continue;
            }
            if(!char.IsAsciiLetterOrDigit(c)&&(c!='-'||size==0))return null;
            if(++size>63)return null;
        }
        return size>=2&&domain[^1]!='-'?value:null;
    }
    internal static string? Recipient(string? input)=>input?.Contains('@')==true?Mailbox(input):Phone(input);
    internal static string? Incoming(string? input)
    {
        if(Recipient(input) is { } number)return number;
        if(string.IsNullOrWhiteSpace(input)||input.Length>128||input.Any(char.IsControl))return null;
        string s=input.Trim();
        // 保留旧版记录及只读的字母发信人，发送时另行校验。
        return Regex.IsMatch(s,@"\A(?:[a-zA-Z0-9_.+\-]+@[a-zA-Z0-9.\-]+|[\p{L}0-9][\p{L}0-9 ._\-]{0,47})\z")?s:null;
    }
    internal static string Key(string number)=>number.Contains('@')?number.ToLowerInvariant():
        number.Length==14&&number.StartsWith("+86",StringComparison.Ordinal)?number[3..]:number;
    internal static bool Same(string? a,string? b) => Incoming(a) is { } left&&Incoming(b) is { } right&&Key(left)==Key(right);
    internal static string Display(string value) => value==Target.Number?Target.Display:value;
}
internal record Entry(long Id, long At, bool Mine, string Body, string State, string Source,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    Tapback? Tapback=null);
internal record LinkState(string Code, string Title, string Detail, bool Ready = false, string Via = "", bool CanOpen = false);
internal record Snapshot(LinkState State, IReadOnlyList<Observed> Items,string PeerName="")
{
    public static Snapshot Empty(LinkState state) => new(state, Array.Empty<Observed>());
}
internal record Result(string State, string Detail)
{
    public static readonly Result Unknown = new("unknown", "提交结果不明，请先在 iPhone 上核对。程序不会自动重发。");
    public static Result No(string explanation) => new("failed", explanation);
}
internal interface ITransport : IAsyncDisposable
{
    string Via { get; }
    Task<Snapshot> ReadAsync(CancellationToken ct);
    Task<Result> SendAsync(string number,string body,CancellationToken ct);
    Task<bool> SetReadAsync(Observed item,CancellationToken ct)=>Task.FromResult(false);
}
internal static class Hash
{
    public static string Of(string raw) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));
}

internal sealed record Preferences
{
    public const int ChatMinimum=360, RailWidth=101;
    public int MinimumWidth()=>ChatMinimum+(SidebarHidden?0:RailWidth);
    public string Transport { get; init; } = "bt";
    public string Theme { get; init; } = "system";
    public bool Acknowledged { get; init; }
    public bool CtrlSend { get; init; }
    public bool Notify { get; init; } = true;
    public bool Forward { get; init; } = true;
    public bool SyncRead { get; init; } = true;
    public bool StartPanel { get; init; } = true;
    public bool Exclusive { get; init; } = true;
    public string Preview { get; init; } = "full";
    public int Sidebar { get; init; } = 302;
    public bool SidebarHidden { get; init; }
    public bool Pin { get; init; }
    public bool AutoStart { get; init; }
    public bool Tray { get; init; } = true;
    public bool ReduceGlass { get; init; }
    public bool ReduceMotion { get; init; }
    public int Font { get; init; } = 16;
    public string BoundDevice { get; init; } = "";
    public double Width { get; init; } = 988;
    public double Height { get; init; } = 774;
    public double? Left { get; init; }
    public double? Top { get; init; }
    public Preferences Validate() => this with
    {
        Transport = "bt",
        Preview = Preview is "sender" or "hidden" ? Preview : "full",
        Theme = Theme is "light" or "dark" ? Theme : "system",
        Font = Math.Clamp(Font, 13, 28), Sidebar = Math.Clamp(Sidebar, 96, 460),
        Width = Math.Clamp(Width, MinimumWidth(), 3400), Height = Math.Clamp(Height, 445, 2250)
    };
}
