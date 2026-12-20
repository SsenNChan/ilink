using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using PokeDesk.Core;

namespace PokeDesk.Checks;

internal static partial class Program
{
    private static byte[] SampleWallpaper()
    {
        using var fixture=new Bitmap(3000,1800);
        using(var g=Graphics.FromImage(fixture))
        {
            using var gradient=new System.Drawing.Drawing2D.LinearGradientBrush(new Rectangle(0,0,3000,1800),
                Color.FromArgb(94,118,184),Color.FromArgb(252,206,178),55f);
            g.FillRectangle(gradient,0,0,3000,1800);
            g.FillEllipse(Brushes.MistyRose,1350,360,300,300);
            using var hill=new SolidBrush(Color.FromArgb(72,103,125));
            g.FillEllipse(hill,100,1100,3500,1400);
        }
        using var stream=new MemoryStream();
        fixture.Save(stream,ImageFormat.Png);stream.Position=0;
        return Wallpaper.Decode(stream);
    }

    private static void CheckImages(string directory,Action<bool,string> verify)
    {
        string file=Path.Combine(directory,"images.db");
        var photo=SampleWallpaper();
        using(var decoded=Image.FromStream(new MemoryStream(photo)))
            verify(decoded.Width==2560&&decoded.Height==1536&&decoded.RawFormat.Guid==ImageFormat.Jpeg.Guid,"聊天背景尺寸或格式错误");
        using(var db=new History(file))
        {
            verify(!db.HasWallpaper(),"默认不应设置背景");
            db.SetWallpaper(photo);
        }
        verify(File.ReadAllBytes(file).AsSpan().IndexOf(photo.AsSpan(0,32))<0,"数据库出现明文背景");
        using(var db=new History(file))
        {
            verify(db.HasWallpaper()&&db.ReadWallpaper()!.SequenceEqual(photo),"重启未保留背景");
            db.SetWallpaper(null);
            verify(!db.HasWallpaper()&&db.ReadWallpaper()==null,"未移除背景");
        }
        File.Delete(file);
        try{Wallpaper.Decode(new MemoryStream([1,2,3]));throw new Exception("未拒绝无效图片");}
        catch(Exception ex) when(ex is ArgumentException or InvalidDataException or OutOfMemoryException){verify(true,"图片校验");}
        string icons=Directory.CreateDirectory(Path.Combine(directory,"toast-images")).FullName;
        string source=Path.Combine(icons,"test.jpg");
        File.WriteAllBytes(source,photo);
        const string app="test.sample";
        var fallback=AlertImages.ToastIcon(app,"示例",null,icons);
        var logo=AlertImages.ToastIcon(app,"示例",source,icons);
        verify(File.Exists(fallback)&&File.Exists(logo)&&logo!=fallback,"应用图标没有替换离线首字图标");
        using(var icon=new Bitmap(logo!))
            verify(icon.Width==96&&icon.GetPixel(0,0).A==0&&icon.GetPixel(48,48).A==255,"应用缩略图尺寸或圆角不对");
        var xml=XElement.Parse(DesktopAlerts.Xml("示例","测试内容","notifications",logo));
        var image=xml.Descendants("image").Single();
        verify(image.Attribute("placement")?.Value=="appLogoOverride"&&image.Attribute("hint-crop")?.Value=="none"&&
            image.Attribute("src")?.Value==new Uri(logo!).AbsoluteUri,"桌面应用通知缺少本地图标");
        Directory.Delete(icons,true);
    }
}
