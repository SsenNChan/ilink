using PokeDesk.Bluetooth;
using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Drawing2D;

namespace PokeDesk;

internal static class AlertImages
{
    private static readonly string Icons=Storage.Current.Icons;
    private static readonly string Source=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Packages","Microsoft.YourPhone_8wekyb3d8bbwe","TempState","app_icons");

    internal static string IconPath(string app)=>Path.Combine(Icons,Hash.Of(app.ToLowerInvariant())+".jpg");
    internal static string? Application(string app)
    {
        if(!AncsResponse.ValidApp(app))return null;
        var file=IconPath(app);
        try
        {
            if(File.Exists(file))return file;
            var source=new FileInfo(Path.Combine(Source,"app_icon_"+app+"_1.0.jpg"));
            if(source.Exists&&source.Length is >0 and <2000000)
            {
                Directory.CreateDirectory(Icons);
                File.Copy(source.FullName,file,true);
            }
            return File.Exists(file)?file:null;
        }
        catch(IOException){return null;}
        catch(UnauthorizedAccessException){return null;}
    }
    private static byte[] Render(byte[]? photo,string? label,int size,bool app=false)
    {
        using var image=new Bitmap(size,size);
        using(var g=Graphics.FromImage(image))
        {
            g.SmoothingMode=SmoothingMode.AntiAlias;
            g.InterpolationMode=InterpolationMode.HighQualityBicubic;
            g.Clear(app?Color.FromArgb(63,107,184):Color.FromArgb(139,149,165));
            if(photo!=null)
            {
                using var bytes=new MemoryStream(photo);
                using var source=Image.FromStream(bytes);
                int side=Math.Min(source.Width,source.Height);
                g.DrawImage(source,new Rectangle(0,0,size,size),(source.Width-side)/2,(source.Height-side)/2,side,side,GraphicsUnit.Pixel);
            }
            else if(label!=null)
            {
                bool number=Address.Phone(label)!=null;
                using var family=new FontFamily(number?"Segoe Fluent Icons":"Microsoft YaHei UI");
                using var glyph=new GraphicsPath();
                glyph.AddString(number?"\uE77B":StringInfo.GetNextTextElement(label),family,
                    (int)(number?FontStyle.Regular:FontStyle.Bold),size*.46f,PointF.Empty,StringFormat.GenericTypographic);
                // 字体行框包含上下留白和左右边距，按实际轮廓中心对齐头像。
                var ink=glyph.GetBounds();
                g.TranslateTransform((size-ink.Width)/2-ink.Left,(size-ink.Height)/2-ink.Top);
                g.FillPath(Brushes.White,glyph);
            }
        }
        using var clipped=new Bitmap(size,size,PixelFormat.Format32bppPArgb);
        using(var g=Graphics.FromImage(clipped))
        {
            g.SmoothingMode=SmoothingMode.AntiAlias;
            using var ink=new TextureBrush(image);
            if(label!=null&&!app)g.FillEllipse(ink,0,0,size,size);
            else
            {
                using var path=new GraphicsPath();
                float d=size*.45f,p=size-d;
                path.AddArc(0,0,d,d,180,90);path.AddArc(p,0,d,d,270,90);
                path.AddArc(p,p,d,d,0,90);path.AddArc(0,p,d,d,90,90);path.CloseFigure();
                g.FillPath(ink,path);
            }
        }
        using var stream=new MemoryStream();clipped.Save(stream,ImageFormat.Png);
        return stream.ToArray();
    }
    // Toast 只读本地圆角 PNG。首次离线时用应用首字，独立缓存，不能挡住后续下载的正式图标。
    internal static string? ToastIcon(string app,string name,string? source,string? folder=null)
    {
        var root=folder??Path.Combine(Icons,"Toasts");
        try
        {
            var label=string.IsNullOrWhiteSpace(name)?app:name.Trim();
            string key=Hash.Of(app.ToLowerInvariant()+(source==null?"-fallback-"+label:"-logo"));
            string file=Path.Combine(root,key+".png");
            if(File.Exists(file))return file;
            Directory.CreateDirectory(root);
            byte[] png=source==null?Render(null,label,96,true):Render(File.ReadAllBytes(source),null,96,true);
            var temp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
            try{File.WriteAllBytes(temp,png);File.Move(temp,file,true);}
            finally{File.Delete(temp);}
            return file;
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException or OutOfMemoryException or System.Runtime.InteropServices.ExternalException)
        {
            return source==null?null:ToastIcon(app,name,null,root);
        }
    }

    internal static string Thumbnail(byte[]? photo,string? label,int size)=>
        "data:image/png;base64,"+Convert.ToBase64String(Render(photo,label,size));

    internal static string? Contact((byte[] Bytes,string Mime)? photo,string label)
    {
        try
        {
            var folder=Path.Combine(Icons,"People");
            Directory.CreateDirectory(folder);
            var bytesOut=Render(photo?.Bytes,label,96);
            string file=Path.Combine(folder,Convert.ToHexString(SHA256.HashData(bytesOut))+".png");
            if(File.Exists(file))File.SetLastWriteTimeUtc(file,DateTime.UtcNow);
            else File.WriteAllBytes(file,bytesOut);
            return file;
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException or OutOfMemoryException or System.Runtime.InteropServices.ExternalException){return null;}
    }
    internal static void Prune()
    {
        string folder=Path.Combine(Icons,"People");
        if(!Directory.Exists(folder))return;
        try
        {
            foreach(var file in new DirectoryInfo(folder).EnumerateFiles("*.png"))
                if(file.LastWriteTimeUtc<DateTime.UtcNow.AddHours(-13))file.Delete();
        }
        catch(IOException){}
        catch(UnauthorizedAccessException){}
    }
}

internal sealed partial class DeskWindow
{
    private async Task<(byte[] Bytes,string Mime)?> ImageResource(string path)
    {
        if(path.StartsWith("/wallpaper/",StringComparison.Ordinal))
        {
            if(_wallpaper==0||path!="/wallpaper/"+_wallpaper)return null;
            var image=await Task.Run(_session!.Store.ReadWallpaper);
            return image==null?null:(image,"image/jpeg");
        }
        if(path.StartsWith("/avatar/",StringComparison.Ordinal))return await Task.Run(()=>_book.PhotoFile(path));
        if(path.StartsWith("/contact/",StringComparison.Ordinal))
        {
            var parts=path.Split('/');
            if(parts.Length!=4||!int.TryParse(parts[2],out var generation)||generation!=_directoryGeneration||
                !int.TryParse(parts[3],out int index)||_directory==null||(uint)index>=(uint)_directory.Length)return null;
            string photo=_directory[index].Photo;
            return await Task.Run(()=>Inbox.DecodePhoto(photo));
        }
        var app=path["/app-icon/".Length..];
        if(_isolated||!_feed.Known(app))return null;
        var file=await Task.Run(()=>AlertImages.Application(app));
        file??=await StoreIcons.Fetch(app);
        if(file==null||_exiting||!_feed.Known(app))return null;
        return (await File.ReadAllBytesAsync(file),"image/jpeg");
    }
}
