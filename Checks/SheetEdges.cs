using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;

namespace PokeDesk.Checks;
internal static partial class Program
{
    private static async Task CheckSheetEdges(DeskWindow w,CoreWebView2 view,Func<string,Task<string>> js,
        Func<string,Task> wait,Func<string,Task> check,Func<string,Task> capture)
    {
        w.SetLogicalSize(370,446);
        await wait("innerHeight<450 && innerWidth<=371");
        await js("pressKey(draft,',',{ctrlKey:true})");
        await wait("$('general') && one('.panelContent').scrollHeight>one('.panelContent').clientHeight");
        await Task.Delay(400);
        async Task<Bitmap> Image()
        {
            await Task.Delay(150);
            using var stream=new MemoryStream();
            await view.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,stream);
            stream.Position=0;
            using var source=new Bitmap(stream);
            return new Bitmap(source);
        }
        foreach(bool dark in new[]{false,true})
        {
            string name=dark?"dark":"light";
            await js($"pref('theme','{name}');one('.panelContent').scrollTop=0");
            await wait($"document.documentElement.classList.contains('dark')==={name.Equals("dark").ToString().ToLowerInvariant()} && !one('.panelContent.hasScroll')");
            await Task.Delay(270);
            var xy=JsonSerializer.Deserialize<double[]>(await js("[box('.sheet').left,box('.sheet').top,box('.sheet').right,devicePixelRatio]"))!;
            using var before=await Image();
            await js("one('.panelContent').scrollTop=8");
            await wait("one('.panelContent.hasScroll') && getComputedStyle(one('.sheetHead .scrollEdge')).display==='block'");
            await check("!one('.sheetHead .scrollEdge>span') && all('.sheetHead .scrollEdge>i').length===6 && one('.chatEdge>span')");
            await capture("sheet-edges-"+name);
            using var after=await Image();
            double d=xy[3];
            for(int side=0;side<2;side++)
            {
                // 只取滚动前确实是面板底色的像素，略过描边、圆角以外和右上的关闭按钮。
                var delta=(from i in Enumerable.Range(0,(int)(37*d))
                    from j in Enumerable.Range(0,(int)(32*d))
                    let x=side==0?(int)Math.Round(xy[0]*d)+i:(int)Math.Round(xy[2]*d)-i-1
                    let y=(int)Math.Round(xy[1]*d)+j
                    let a=before.GetPixel(x,y)
                    where Math.Abs(a.R-(dark?21:242))<=1&&Math.Abs(a.B-(dark?23:247))<=1
                    let b=after.GetPixel(x,y)
                    select Math.Max(Math.Abs(b.R-a.R),Math.Abs(b.B-a.B))).Order().ToArray();
                Console.WriteLine($"SHEET {name} side={side} n={delta.Length} mean={delta.Average():F2} p95={delta[delta.Length*95/100]} max={delta[^1]}");
                if(delta.Length<250||delta[delta.Length*95/100]>2||delta.Average()>1)
                    throw new Exception("滚动使面板圆角底色偏移");
            }
            // 条纹从下往上进入标题区，先模糊，再逐渐淡出至面板本色。
            await js("""
                window.sheetPattern=document.createElement('div');
                sheetPattern.style.cssText='position:absolute;top:0;left:35%;width:30%;height:160px;z-index:1;pointer-events:none;background:repeating-linear-gradient(to right,#222 0 4px,#ddd 4px 8px)';
                one('.panelContent').append(sheetPattern);
                """);
            using var pattern=await Image();
            int[] Band(int offset)
            {
                int cx=(int)Math.Round((xy[0]+xy[2])*d/2),y=(int)Math.Round((xy[1]+offset)*d);
                return Enumerable.Range(cx-(int)(32*d),(int)(64*d)).Select(x=>(int)pattern.GetPixel(x,y).R).ToArray();
            }
            var upper=Band(8);var middle=Band(54);var lower=Band(126);
            int sheet=dark?21:242;
            int contrast(int[] band)=>band.Max()-band.Min();
            Console.WriteLine($"SHEET BLUR {name} upper={upper.Average():F2} middle={middle.Average():F2} lower={lower.Average():F2} contrast={contrast(middle)}/{contrast(lower)}");
            await js("sheetPattern.remove();one('.panelContent').scrollTop=115");
            await capture("sheet-fade-"+name);
            if(Math.Abs(upper.Average()-sheet)>3||contrast(upper)>5||contrast(lower)<160||
                Math.Abs(middle.Average()-sheet) is <10 or >80||contrast(middle)>40)
                throw new Exception("设置内容没有随模糊逐渐淡出至面板底色");
        }
        await js("$('dismiss').click()");
        await wait("!$('panel')");
    }
}
