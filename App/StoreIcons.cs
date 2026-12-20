using System.Net.Http;
using System.Drawing;
using System.Drawing.Imaging;
using PokeDesk.Bluetooth;

namespace PokeDesk;

// 按通知里的应用标识补齐缺失的图标。请求不携带通知、通讯录、设备标识或 Cookie。
internal static class StoreIcons
{
    private static readonly HttpClient Client=new(new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false})
        {Timeout=TimeSpan.FromSeconds(6),MaxResponseContentBufferSize=1024*1024};
    private static readonly SemaphoreSlim Slots=new(2);
    private static readonly Dictionary<string,Task<string?>> Pending=new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string,long> Retry=new(StringComparer.OrdinalIgnoreCase);

    internal static Task<string?> Fetch(string app)
    {
        if(!AncsResponse.ValidApp(app))return Task.FromResult<string?>(null);
        lock(Pending)
        {
            if(Pending.TryGetValue(app,out var task))return task;
            if(Retry.GetValueOrDefault(app)>Environment.TickCount64)
            {
                var file=AlertImages.IconPath(app);
                return Task.FromResult(File.Exists(file)?file:null);
            }
            return Pending[app]=Task.Run(()=>Download(app));
        }
    }
    internal static async Task Warm(IEnumerable<string> apps,Action ready)
    {
        foreach(var app in apps)
        {
            if(File.Exists(AlertImages.IconPath(app)))continue;
            if(AlertImages.Application(app)!=null){ready();continue;}
            if(await Fetch(app)!=null)ready();
            await Task.Delay(2500);
        }
    }
    private static async Task<string?> Download(string app)
    {
        await Slots.WaitAsync();
        var target=AlertImages.IconPath(app);
        try
        {
            if(File.Exists(target))return target;
            foreach(string market in new[]{"","&country=cn"})
            {
                using var result=JsonDocument.Parse(await Client.GetByteArrayAsync(
                    $"https://itunes.apple.com/lookup?bundleId={Uri.EscapeDataString(app)}{market}"));
                if(!result.RootElement.TryGetProperty("results",out var rows))continue;
                foreach(var row in rows.EnumerateArray())
                {
                    if(!row.TryGetProperty("bundleId",out var id)||!app.Equals(id.GetString(),StringComparison.OrdinalIgnoreCase)||
                        (!row.TryGetProperty("artworkUrl512",out var icon)&&!row.TryGetProperty("artworkUrl100",out icon))||!Uri.TryCreate(icon.GetString(),UriKind.Absolute,out var url)||
                        url.Scheme!="https"||!url.IsDefaultPort||!url.IdnHost.EndsWith(".mzstatic.com",StringComparison.OrdinalIgnoreCase))continue;
                    using var input=new MemoryStream(await Client.GetByteArrayAsync(url));
                    using var bitmap=Image.FromStream(input);
                    if(bitmap.Width is <16 or >512||bitmap.Height!=bitmap.Width)continue;
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    using var output=new MemoryStream();bitmap.Save(output,ImageFormat.Jpeg);
                    var temp=target+".tmp";
                    try
                    {
                        await File.WriteAllBytesAsync(temp,output.ToArray());
                        File.Move(temp,target,true);
                    }
                    finally{if(File.Exists(temp))File.Delete(temp);}
                    return target;
                }
            }
        }
        catch(Exception e) when(e is HttpRequestException or TaskCanceledException or JsonException or IOException or
            InvalidOperationException or ArgumentException or UnauthorizedAccessException or OutOfMemoryException or System.Runtime.InteropServices.ExternalException){}
        finally
        {
            Slots.Release();
            lock(Pending){Pending.Remove(app);Retry[app]=Environment.TickCount64+3600000;}
        }
        return null;
    }
}
