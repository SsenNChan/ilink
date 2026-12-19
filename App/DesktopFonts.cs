namespace PokeDesk;

// 只接受内置清单列出的文件名和散列。每一片在交给 WebView2 前独立校验。
internal static class DesktopFonts
{
    internal const string Core="Han1-core.ttf";
    private const string Legacy="PingFangUI-SC-21.4d1e1-Desk1.ttf";
    private const string Digest="4B690F576D931B57DF2261C9652A040610831C062AC10BDACC2BD1E4D75F3CED";
    private static readonly Dictionary<string,string> Pages=ReadPages();

    private static Dictionary<string,string> ReadPages()
    {
        using var data=typeof(DesktopFonts).Assembly.GetManifestResourceStream("PokeDesk.FontPages")!;
        return JsonSerializer.Deserialize<Dictionary<string,string>>(data)!;
    }

    internal static Stream? Open(string name,bool isolated)
    {
        if(isolated && Environment.GetEnvironmentVariable("POKEDESK_CHECK_NO_PRIVATE_FONT")=="1")return null;
        if(!Pages.TryGetValue(name,out var digest))return null;
        // 兼容只装有 0.3.9 完整字体的机器，以及个别分片受损的情况。
        return Verified(name,digest,5_000_000) ?? Verified(Legacy,Digest,68_354_544);
    }

    private static Stream? Verified(string name,string digest,int maxLength)
    {
        FileStream? file=null;
        try
        {
            var path=Path.Combine(Storage.Current.Fonts,name);
            if(!File.Exists(path))path=Path.Combine(History.Home,"Fonts",name);
            if(!File.Exists(path))path=Path.Combine(History.LegacyHome,"Fonts",name);
            file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,65536,FileOptions.SequentialScan);
            if(file.Length<=maxLength && Convert.ToHexString(SHA256.HashData(file)).Equals(digest,StringComparison.OrdinalIgnoreCase))
            {
                file.Position=0;
                return file;
            }
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or CryptographicException) { }
        file?.Dispose();
        return null;
    }
}
