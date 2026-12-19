using System;
using System.Threading.Tasks;

namespace PokeDesk.Checks;

internal static partial class Program
{
    // 仅在隔离页面记录每个新滚动位置的纹理上传与四张最终画布的绘制。
    // 直接计数渲染结果，避免把定时器或 rAF 回调次数误当成背景帧数。
    private static async Task CheckGlassFrames(Func<string,Task<string>> js)
    {
        await js("""
            (()=>{
              const count=72, start=scrollY, ticks=[], samples=new Map();
              const canvases=['#composer','#state','.tools','.composeTools'].map(s=>one(s+'>canvas'));
              const a=WebGL2RenderingContext.prototype,b=CanvasRenderingContext2D.prototype;
              const upload=a.texSubImage2D,draw=b.drawImage;
              a.texSubImage2D=function(...args){
                const row=samples.get(scrollY);
                if(row)row.uploads++;
                return upload.apply(this,args);
              };
              b.drawImage=function(...args){
                const row=samples.get(scrollY),index=canvases.indexOf(this.canvas);
                if(row && index>=0)row.drawn[index]=true;
                return draw.apply(this,args);
              };
              const clock=new MessageChannel();
              const finish=()=>{
                clock.port1.close();clock.port2.close();
                a.texSubImage2D=upload;b.drawImage=draw;
                const rows=[...samples.values()];
                const delta=ticks.slice(1).map((t,i)=>t-ticks[i]).sort((x,y)=>x-y);
                const redraws=canvases.map((_,i)=>rows.filter(s=>s.drawn[i]).length);
                const textures=rows.filter(s=>s.uploads>=4).length;
                window.glassCheck={positions:samples.size,redraws,textures,medianMs:delta[Math.floor(delta.length/2)],
                  uploads:rows.slice(0,12).map(s=>s.uploads),
                  pass:samples.size===count && textures===count && redraws.every(n=>n===count)};
                pane.scrollTop=start;
              };
              // 用户滚动发生在两帧之间。不要在引擎的同一批 rAF 回调里先改 scrollY，
              // 否则下一次 scroll 事件到来前就会把第一帧尚未绘制的坐标覆盖掉。
              clock.port1.onmessage=()=>{
                pane.scrollTop=start+(ticks.length+1)*5;
                samples.set(scrollY,{drawn:[false,false,false,false],uploads:0});
                requestAnimationFrame(t=>{
                  ticks.push(t);
                  if(ticks.length<count)clock.port2.postMessage(0);
                  else requestAnimationFrame(finish);
                });
              };
              clock.port2.postMessage(0);
            })()
            """);
        for(int i=0;i<220;i++)
        {
            if(await js("!!window.glassCheck")=="true")
            {
                Console.WriteLine("GLASS "+await js("window.glassCheck"));
                if(await js("window.glassCheck.pass")!="true")throw new Exception("滚动时有玻璃背景未跟随刷新");
                return;
            }
            await Task.Delay(65);
        }
        throw new TimeoutException("隔离窗口未完成滚动采样");
    }
}
