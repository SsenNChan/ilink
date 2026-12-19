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
    // 用实际页面截图交叉核对字形的位置，不依赖上面的 Range 坐标断言或镜片边缘的折射。
    private static async Task CheckGlyphPixels(CoreWebView2 view,Func<string,Task<string>> js,int size)
    {
        var sample=await js("""
            (()=>{
              const p=box('#composer'),b=probeBody.getBoundingClientRect(),d=devicePixelRatio;
              const {context:c,matrix:m}=probePage;
              const x=Math.ceil(Math.max(b.left,p.left+8)*d),y=Math.ceil((p.top+2)*d),
                    w=Math.floor(Math.min(b.right,p.right-8)*d)-x,h=Math.floor((p.height-4)*d);
              const ink=c.getImageData(0,0,c.canvas.width,c.canvas.height).data,red=new Uint8Array(w*h);
              for(let j=0;j<h;j++)for(let i=0;i<w;i++){
                const a=Math.floor(((x+i+.5)/d-p.left)*m.a+m.e),b=Math.floor(((y+j+.5)/d-p.top)*m.d+m.f);
                red[j*w+i]=ink[4*(a+b*c.canvas.width)];
              }
              one('footer').style.opacity='0';
              return {x,y,w,h,d,red:btoa(String.fromCharCode(...red))};
            })()
            """);
        try
        {
            using var msg=JsonDocument.Parse(sample);
            var obj=msg.RootElement;
            int Field(string name)=>obj.GetProperty(name).GetInt32();
            int x=Field("x"),y=Field("y"),w=Field("w"),h=Field("h");
            double dpi=obj.GetProperty("d").GetDouble();
            byte[] back=obj.GetProperty("red").GetBytesFromBase64();
            await Task.Delay(100);
            using var stream=new MemoryStream();
            await view.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,stream);
            stream.Position=0;
            using var screen=new Bitmap(stream);
            var front=new byte[w*h];
            for(int j=0;j<h;j++)for(int i=0;i<w;i++)front[j*w+i]=screen.GetPixel(x+i,y+j).R;
            double best=double.MaxValue;
            int dx=0,dy=0;
            for(int v=-4;v<=4;v++)for(int u=-4;u<=4;u++)
            {
                double error=0;
                for(int j=4;j<h-4;j++)for(int i=4;i<w-4;i++)
                    error+=Math.Abs(back[j*w+i]-front[(j+v)*w+i+u]);
                if(error<best){dx=u;dy=v;best=error;}
            }
            double mae=best/((h-8)*(w-8));
            Console.WriteLine($"GLYPH PIXELS size={size} dx={dx} dy={dy} mae={mae:F2} dpi={dpi}");
            if(Math.Abs(dx)>1.5*dpi||Math.Abs(dy)>1.5*dpi||mae>46)
                throw new Exception("玻璃和浏览器实际绘制的字形偏差过大");
        }
        finally { await js("one('footer').style.removeProperty('opacity')"); }
    }

    // 用同一条混排长消息依次穿过输入框。记录原库取景画布实际绘制的文字和坐标，
    // 独立逐字检查浏览器的行、列和覆盖范围，避免仅凭截图主观判断折射是否正确。
    private static async Task CheckChatText(DeskWindow window,CoreWebView2 view,Func<string,Task<string>> js,
        Func<string,Task> wait,Func<string,Task> check,Func<string,Task> capture)
    {
        const string message="こちらの文章をよくお読みください。Python、コード実行ツール、計算機、検索、API、外部の仕組みなど、いかなるツールも呼び出したり利用したりしません。\n"
            +"同一段中文Text混排  09:30  再来一次，输入框下的文字应当逐行对齐。春のにわにはきれいなはながたくさんさいています。\n"
            +"https://example.org/letters/abcdefghijklmnopqrstuvwxyz0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ/verylongaddresswithoutwordbreaks?check=tail\n"
            +"  保留空格    A\u0301  𠀀  and   punctuation.  終わり。";
        var rows=Enumerable.Range(0,21).Select(i=>new{id=500+i,body=i==10?message:"第 "+i+" 行，滚动对照。",mine=i==10,
            source="demo",state=i==10?"submitted":"received",at=DateTimeOffset.Now.ToUnixTimeMilliseconds()+1000L*i}).ToArray();
        await js("typeIn(draft,'');pref('theme','light');pref('font',16)");
        view.PostWebMessageAsJson(JsonSerializer.Serialize(new{type="messages",value=new{rows,total=rows.Length,query="",focus=0,newer=0,rev=window.Revision}}));
        await wait("one('#m510 .bodyText .rawUrl') && one('#composer[data-glass-ready]>canvas') && !pane.classList.contains('dark')");
        await js("""
            window.probeBody=one('#m510 .bodyText');
            for(const el of [probeBody,...probeBody.querySelectorAll('a')])el.style.color='rgb(254,254,254)';
            window.paintText=CanvasRenderingContext2D.prototype.fillText;
            window.probeInk=[];
            CanvasRenderingContext2D.prototype.fillText=function(s,x,y,...rest){
              if(this.fillStyle==='#fefefe' && this.canvas.width/this.getTransform().a>=box('#composer').width-1){
                const p=box('#composer'),m=this.measureText('Hg');
                window.probePage={context:this,matrix:this.getTransform()};
                probeInk.push({s,x:p.left+x,y:p.top+y-(m.fontBoundingBoxAscent-m.fontBoundingBoxDescent)/2,scroll:scrollY});
              }
              return paintText.call(this,s,x,y,...rest);
            };
            window.probeRows=()=>{
              const w=document.createTreeWalker(probeBody,NodeFilter.SHOW_TEXT),range=new Range();
              const rows=[],cells=[];
              for(let n=w.nextNode();n;n=w.nextNode()){
                for(let i=0;i<n.length;i++){
                  if(/\s/u.test(n.data[i]))continue;
                  range.setStart(n,i);range.setEnd(n,i+1);
                  const r=range.getBoundingClientRect();
                  if(!r.height)continue;
                  const y=(r.top+r.bottom)/2;
                  if(!rows.length || Math.abs(rows.at(-1)-y)>r.height/2)rows.push(y);
                  cells.push({n,i,x:r.left,y});
                }
              }
              return {rows,cells};
            };
            window.moveProbe=i=>{
              const p=box('#composer'),rows=probeRows().rows;
              probeInk.length=0;
              pane.scrollTop+=rows[i]-p.top-p.height/2;
            };
            window.checkProbe=()=>{
              const p=box('#composer'),{rows,cells}=probeRows();
              const inside=c=>c.y>=p.top+1&&c.y<=p.bottom-1 && c.x>=p.left+1&&c.x<p.right-1;
              const painted=probeInk.filter(c=>c.scroll===scrollY&&inside(c));
              const expected=cells.filter(inside);
              const covers=(f,c)=>{
                const start=c.i-f.s.indexOf(c.n.data[c.i]);
                if(start>c.i||start<0)return false;
                for(let k=Math.max(0,c.i-f.s.length+1);k<=c.i;k++){
                  if(!c.n.data.startsWith(f.s,k))continue;
                  const r=new Range();r.setStart(c.n,k);r.setEnd(c.n,k+f.s.length);
                  const rect=r.getBoundingClientRect();
                  if(Math.abs(rect.left-f.x)<.8 && Math.abs((rect.top+rect.bottom)/2-f.y)<.8 &&
                     Math.abs(c.y-f.y)<.8 && rect.height<parseFloat(getComputedStyle(probeBody).lineHeight)*1.7)return true;
                }
                return false;
              };
              const missed=expected.filter(c=>!painted.some(f=>covers(f,c)));
              const extra=painted.filter(f=>!expected.some(c=>covers(f,c)));
              return {count:expected.length,missed:missed.slice(0,3).map(c=>[c.n.data[c.i],c.x,c.y]),
                extra:extra.slice(0,3),seen:painted.length,rows:rows.length,
                pass:expected.length>0 && !missed.length && !extra.length};
            };
            """);
        try
        {
            int checkedRows=0,characters=0;
            foreach(var (width,size) in new[]{(398,16),(540,16),(540,21),(360,28),(724,13)})
            {
                window.SetLogicalSize(width,548);
                await js($"pref('font',{size})");
                await wait($"Math.abs(innerWidth-{width})<2 && getComputedStyle(probeBody).fontSize==='{size}px' && document.fonts.status==='loaded'");
                await Task.Delay(190);
                int n=int.Parse(await js("probeRows().rows.length"));
                if(n<5)throw new Exception("混排样例没有正常折行");
                foreach(int i in Enumerable.Range(0,n))
                {
                    await js($"moveProbe({i})");
                    await wait("probeInk.some(c=>c.scroll===scrollY && Math.abs(c.y-box('#composer').top-20)<18)");
                    string info=await js("checkProbe()");
                    using var result=JsonDocument.Parse(info);
                    if(!result.RootElement.GetProperty("pass").GetBoolean())
                        throw new Exception($"玻璃文字位置不一致 {width}/{size} row={i} {info} "+await js("probeInk.slice(-8)"));
                    characters+=result.RootElement.GetProperty("count").GetInt32();
                    checkedRows++;
                    if(i==2)await CheckGlyphPixels(view,js,size);
                    if(i==2 && width==398)await capture("glass-text");
                    if(i==3 && width==360)await capture("glass-text-large");
                }
                Console.WriteLine($"GLASS TEXT width={width} size={size} rows={n}");
            }
            await check("probeBody.textContent.includes('混排  09:30  再来一次') && probeBody.textContent.includes('A\\u0301')");
            Console.WriteLine($"GLASS TEXT PASS rows={checkedRows} chars={characters}");
        }
        finally
        {
            await js("CanvasRenderingContext2D.prototype.fillText=paintText");
        }
    }
}
