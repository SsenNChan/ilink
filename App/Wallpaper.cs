using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using Forms=System.Windows.Forms;

namespace PokeDesk;

internal static class Wallpaper
{
    // 只保留处理后的像素。文件名、原始路径和相机定位信息都不进入数据库。
    internal static byte[] Decode(Stream input)
    {
        if(input.Length is 0 or > 41943040)throw new InvalidDataException();
        using var image=Image.FromStream(input);
        if(image.RawFormat.Guid!=ImageFormat.Jpeg.Guid&&image.RawFormat.Guid!=ImageFormat.Png.Guid&&
            image.RawFormat.Guid!=ImageFormat.Bmp.Guid)throw new InvalidDataException();
        if((long)image.Width*image.Height>64000000)throw new InvalidDataException();
        if(image.PropertyIdList.Contains(0x112)&&image.GetPropertyItem(0x112)?.Value is [var orientation,..])
            image.RotateFlip(orientation switch {
                2=>RotateFlipType.RotateNoneFlipX,3=>RotateFlipType.Rotate180FlipNone,
                4=>RotateFlipType.Rotate180FlipX,5=>RotateFlipType.Rotate90FlipX,
                6=>RotateFlipType.Rotate90FlipNone,7=>RotateFlipType.Rotate270FlipX,
                8=>RotateFlipType.Rotate270FlipNone,_=>RotateFlipType.RotateNoneFlipNone});
        double scale=Math.Min(1d,2560d/Math.Max(image.Width,image.Height));
        using var copy=new Bitmap(Math.Max(1,(int)Math.Round(image.Width*scale)),Math.Max(1,(int)Math.Round(image.Height*scale)));
        using(var g=Graphics.FromImage(copy))
        {
            g.Clear(Color.White);
            g.InterpolationMode=InterpolationMode.HighQualityBicubic;
            using var edge=new ImageAttributes();
            edge.SetWrapMode(WrapMode.TileFlipXY);
            g.DrawImage(image,new Rectangle(0,0,copy.Width,copy.Height),0,0,image.Width,image.Height,GraphicsUnit.Pixel,edge);
        }
        using var data=new MemoryStream();
        using var options=new EncoderParameters(1);
        options.Param[0]=new EncoderParameter(System.Drawing.Imaging.Encoder.Quality,90L);
        copy.Save(data,ImageCodecInfo.GetImageEncoders().First(c=>c.FormatID==ImageFormat.Jpeg.Guid),options);
        return data.ToArray();
    }
}

internal sealed partial class DeskWindow
{
    private int _wallpaper;
    private int _wallpaperSequence=1;
    private bool _changingWallpaper;
    private async Task ChangeWallpaper(bool reset)
    {
        if(_changingWallpaper||(!reset&&(_isolated||!IsActive)))return;
        _changingWallpaper=true;
        try
        {
            var store=_session!.Store;
            if(reset)
            {
                store.SetWallpaper(null);
                _wallpaper=0;
            }
            else
            {
                // 在 WebView2 消息回调退出后打开系统选图窗口，避免嵌套消息循环。
                await System.Windows.Threading.Dispatcher.Yield();
                if(_exiting)return;
                using var dialog=new Forms.OpenFileDialog{Title="选择聊天背景",Filter="图片文件|*.jpg;*.jpeg;*.png;*.bmp",RestoreDirectory=true};
                if(dialog.ShowDialog(this)!=Forms.DialogResult.OK||_exiting)return;
                Tell("wallpaperBusy",true);
                string file=dialog.FileName;
                var pixels=await Task.Run(()=>{
                    using var stream=File.OpenRead(file);
                    return Wallpaper.Decode(stream);
                });
                if(_exiting)return;
                await Task.Run(()=>store.SetWallpaper(pixels));
                _wallpaper=++_wallpaperSequence;
            }
            PublishPrefs();
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException or
            InvalidDataException or OutOfMemoryException or System.Runtime.InteropServices.ExternalException)
        {
            Tell("notice","无法读取图片，请选择 40 MB、6400 万像素以内的 JPG、PNG 或 BMP 图片。");
        }
        finally{_changingWallpaper=false;Tell("wallpaperBusy",false);}
    }
}
