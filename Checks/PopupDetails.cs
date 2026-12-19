using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Web.WebView2.Core;

namespace PokeDesk.Checks;

internal static partial class Program
{
    private static async Task ClickPicker(CoreWebView2 view,Func<string,Task<string>> js,string id)
    {
        double x=double.Parse(await js($"Math.round(box('#{id} button').right-12)"));
        double y=double.Parse(await js($"Math.round(box('#{id} button').top+box('#{id} button').height/2)"));
        await Mouse(view,"mouseMoved",x,y,0);
        await Mouse(view,"mousePressed",x,y,1);
        await Task.Delay(55);
        await Mouse(view,"mouseReleased",x,y,0);
        await Mouse(view,"mouseMoved",14,68,0);
    }

    // 让中灰色均匀铺在滚动层下方。同一张图上取五个高度，单独核对渐变亮度的方向。
    private static async Task CheckTint(CoreWebView2 view,Func<string,Task<string>> js,bool dark)
    {
        await js("""
            window.grayCard=document.createElement('div');
            grayCard.style.cssText='position:fixed;inset:0;z-index:1;background:#808080;pointer-events:none';
            $('content').append(grayCard)
            """);
        try
        {
            await Task.Delay(130);
            using var memory=new MemoryStream();
            await view.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,memory);
            memory.Position=0;
            var source=BitmapFrame.Create(memory,BitmapCreateOptions.None,BitmapCacheOption.OnLoad);
            var image=new FormatConvertedBitmap(source,PixelFormats.Gray8,null,0);
            double scale=(double)image.PixelWidth/int.Parse(await js("innerWidth"));
            double height=double.Parse(await js("box('.chatEdge').height"));
            int[] levels=new int[5];
            byte[] pixel=new byte[1];
            for(int i=0;i<5;i++)
            {
                image.CopyPixels(new Int32Rect((int)(172*scale),(int)((3+height*i/4)*scale),1,1),pixel,1,0);
                levels[i]=pixel[0];
            }
            Console.WriteLine($"EDGE TINT {(dark?"dark":"light")} "+string.Join(" ",levels));
            for(int i=0;i<4;i++)
                if((levels[i]-levels[i+1])*(dark?-1:1)<2)throw new Exception("顶部色阶方向不正确");
            if(Math.Abs(levels[4]-128)>2||Math.Abs(levels[0]-128)<35)throw new Exception("顶部色阶范围不正确");
        }
        finally { await js("grayCard.remove()"); }
    }

    // 在真实菜单背后同时检查背景色、密集字形、边缘折射和远端衰减。
    private static async Task CheckMenuGlass(string selector,Func<string,Task<string>> js,Func<string,Task> wait,Func<string,Task> check)
    {
        await js("window.menuSel="+JsonSerializer.Serialize(selector));
        await check("one(menuSel+'[data-glass-popup]:not([data-glass-off])>canvas') && getComputedStyle(one(menuSel)).backdropFilter==='none' && getComputedStyle(one(menuSel)).cornerShape.startsWith('superellipse')");
        await js("""
            window.menuBase=lensPixels(menuSel).chroma;
            window.menuCard=document.createElement('div');
            menuCard.style.cssText='position:fixed;inset:0;z-index:1;background:#168bfa;pointer-events:none';
            window.menuProbe=x=>{
              const c=one(menuSel+'>canvas'),r=c.getBoundingClientRect(),m=box(menuSel);
              const px=c.getContext('2d').getImageData(Math.floor((m.x+x-r.x)*c.width/r.width),
                Math.floor((m.y+m.height*.66-r.y)*c.height/r.height),1,1).data;
              return px[2]-px[0];
            };
            $('content').append(menuCard);
            """);
        try
        {
            await wait("lensPixels(menuSel).chroma>90");
            await js("""
                menuCard.style.cssText+=';background:#101010;color:white;white-space:nowrap;overflow:hidden;font:500 18px/21px var(--font-sans)';
                for(let i=0;i<Math.ceil(innerHeight/21);i++){
                  const row=document.createElement('div');
                  row.textContent='清晨微光穿过薄雾洒在青石板街道两旁'.repeat(5);
                  menuCard.append(row);
                }
                """);
            await wait("Math.abs(lensPixels(menuSel).chroma)<5");
            Console.WriteLine("MENU FROST "+selector+" "+await js("lensPixels(menuSel)"));
            await check("lensPixels(menuSel).detail<1.1");
            await js("""
                {
                  menuCard.replaceChildren();
                  const stripe=document.createElement('div');
                  menuCard.style.background='#333';
                  stripe.style.cssText='position:absolute;top:0;bottom:0;width:34px;background:#168bfa;left:'+(box(menuSel).left+11)+'px';
                  menuCard.append(stripe);
                }
                """);
            await wait("menuProbe(28)>65 && Math.abs(menuProbe(90))<5");
            Console.WriteLine("MENU "+selector+" "+await js("[2,6,12,18,28,44,56,90].map(menuProbe)"));
            await check("menuProbe(2)>65 && menuProbe(2)>menuProbe(6)+8 && menuProbe(28)>80 && menuProbe(56)>8 && Math.abs(menuProbe(90))<5");
        }
        finally { await js("menuCard.remove()"); }
        await wait("Math.abs(lensPixels(menuSel).chroma-menuBase)<12");
    }

    private static async Task CheckPickerMotion(Func<string,Task<string>> js,Func<string,Task> check)
    {
        Console.WriteLine("PICKER MOTION "+await js("({steps:ride.size,visible:reveal.size})"));
        // Glass Menu 的文字从略放大收至原尺寸，区别于 Dropdown Menu 从缩小状态展开的曲线。
        await check("ride.size>=3 && [...ride].some(s=>Number(s)>1.02) && reveal.size>=2 && one('.pickerMenu').style.getPropertyValue('--glass-out')==='1.000'");
        await check("one('#theme button[data-glass-tempo=quick]') && !one('.pickerOptions').style.getPropertyValue('--glass-clip')");
    }
}
