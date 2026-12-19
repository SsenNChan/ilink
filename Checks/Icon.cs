using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;

namespace PokeDesk.Checks;
internal static partial class Program
{
    private static int Icon()
    {
        int[] sizes={16,20,24,32,40,48,64,96,128,256};
        var parts=sizes.Select(Badge).ToList();
        using var file=File.Create("App/Web/App.ico");
        using var writer=new BinaryWriter(file);
        writer.Write((short)0); writer.Write((short)1); writer.Write((short)sizes.Length);
        int offset=6+16*sizes.Length;
        for(int k=0;k<sizes.Length;++k)
        {
            writer.Write((byte)sizes[k]);writer.Write((byte)sizes[k]);
            writer.Write((short)0);writer.Write((short)1);writer.Write((short)32);
            writer.Write(parts[k].Length);writer.Write(offset);
            offset+=parts[k].Length;
        }
        foreach(var bytes in parts) writer.Write(bytes);
        return 0;
    }
    private static byte[] Badge(int size)
    {
        using var b=new Bitmap(size*4,size*4,PixelFormat.Format32bppPArgb);
        using(var g=Graphics.FromImage(b))
        {
            g.SmoothingMode=SmoothingMode.AntiAlias;
            g.ScaleTransform(4f*size/64,4f*size/64);
            using var bg=new LinearGradientBrush(new PointF(32,0),new PointF(32,64),Color.FromArgb(63,170,255),Color.FromArgb(1,94,239));
            using var frame=new GraphicsPath();
            frame.AddArc(2,2,31,31,180,90);frame.AddArc(31,2,31,31,270,90);
            frame.AddArc(31,31,31,31,0,90);frame.AddArc(2,31,31,31,90,90);frame.CloseFigure();
            g.FillPath(bg,frame);
            using var bubble=new GraphicsPath();
            bubble.AddBezier(32,14,20,14,11.5f,21.3f,11.5f,31.2f);
            bubble.AddBezier(11.5f,31.2f,11.5f,36.8f,14.3f,41.4f,19.1f,44.6f);
            bubble.AddBezier(19.1f,44.6f,19.1f,47.3f,17.6f,49.1f,15.2f,51.1f);
            bubble.AddBezier(15.2f,51.1f,19.8f,51.8f,24.5f,50.2f,27.5f,47.9f);
            bubble.AddBezier(27.5f,47.9f,29.1f,48.3f,30.6f,48.4f,32,48.4f);
            bubble.AddBezier(32,48.4f,44,48.4f,52.5f,41,52.5f,31.2f);
            bubble.AddBezier(52.5f,31.2f,52.5f,21.3f,44,14,32,14);
            bubble.CloseFigure();
            g.FillPath(Brushes.White,bubble);
            using var ink=new SolidBrush(Color.FromArgb(19,125,250));
            foreach (float x in new[]{26f,38f}) g.FillEllipse(ink,x-3.4f,27.8f,6.8f,6.8f);
        }
        using var result=new Bitmap(size,size,PixelFormat.Format32bppArgb);
        using (var g=Graphics.FromImage(result))
        {
            g.InterpolationMode=InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode=PixelOffsetMode.HighQuality;
            g.DrawImage(b,new Rectangle(0,0,size,size),0,0,b.Width,b.Height,GraphicsUnit.Pixel);
        }
        using var data=new MemoryStream();result.Save(data,ImageFormat.Png);return data.ToArray();
    }
}
