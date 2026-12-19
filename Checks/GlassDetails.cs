using System;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;

namespace PokeDesk.Checks;

internal static partial class Program
{
    // 用渲染窗口自己的指针事件检查标题栏命中区和按下中的滑块，绝不触碰系统鼠标。
    private static Task Mouse(CoreWebView2 view,string type,double x,double y,int buttons)=>
        view.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent",JsonSerializer.Serialize(
            new {type,x,y,button="left",buttons,clickCount=1,pointerType="mouse"}));

    private static async Task CheckTitle(DeskWindow window,CoreWebView2 view,Func<string,Task<string>> js)
    {
        int moves=0;
        var hwnd=window.Handle;
        PixelRect Bounds()=>GetWindowRect(hwnd,out var rect)?rect:throw new Exception("无法读取拖动位置");
        var before=Bounds();
        var scale=window.Dpi/96.0;
        bool At(PixelRect r,int x,int y)=>Math.Abs(r.Left-before.Left-x*scale)<=1
            && Math.Abs(r.Top-before.Top-y*scale)<=1
            && r.Right-r.Left==before.Right-before.Left && r.Bottom-r.Top==before.Bottom-before.Top;
        void Receive(object? sender,CoreWebView2WebMessageReceivedEventArgs e)
        {
            using var obj=JsonDocument.Parse(e.WebMessageAsJson);
            if(obj.RootElement.GetProperty("type").GetString()=="dragWindow"&&obj.RootElement.GetProperty("start").GetBoolean())moves++;
        }
        view.WebMessageReceived+=Receive;
        try
        {
            await Mouse(view,"mousePressed",172,26,1);
            await Mouse(view,"mouseMoved",173,27,1);
            await Mouse(view,"mouseReleased",173,27,0);
            await Task.Delay(80);
            if(moves!=0||!At(Bounds(),0,0))throw new Exception("轻点触发拖动");
            await Mouse(view,"mousePressed",172,26,1);
            await Mouse(view,"mouseMoved",188,36,1);
            await Task.Delay(100);
            var first=Bounds();
            await Mouse(view,"mouseMoved",188,36,1);
            await Task.Delay(100);
            var second=Bounds();
            await Mouse(view,"mouseReleased",172,26,0);
            await Task.Delay(100);
            Console.WriteLine($"TITLE PIXELS ({before.Left},{before.Top}) -> ({first.Left},{first.Top}) -> ({second.Left},{second.Top})");
            if(moves!=1||!At(first,16,10)||!At(second,32,20))throw new Exception("标题栏位移异常 "+moves);
            await Mouse(view,"mousePressed",167,52,1);
            await Mouse(view,"mouseMoved",135,32,1);
            await Task.Delay(100);
            await Mouse(view,"mouseReleased",167,52,0);
            if(!At(Bounds(),0,0))throw new Exception("反向拖回失败");
            double x=double.Parse(await js("Math.round(box('#find').left+10)"));
            await Mouse(view,"mousePressed",x,29,1);
            await Mouse(view,"mouseMoved",x-48,50,1);
            await Mouse(view,"mouseReleased",x-48,50,0);
            await Task.Delay(150);
            if(moves!=2||!At(Bounds(),0,0)||await js("!!$('query')")=="true")throw new Exception("搜索按钮拖动命中异常");
            Console.WriteLine("TITLE tap=0 drag=1 return=1 control=0");
        }
        finally { view.WebMessageReceived-=Receive; }
    }

    private static async Task CheckSlider(CoreWebView2 view,Func<string,Task<string>> js,Func<string,Task> check)
    {
        await js("""
            window.thumbStyle=()=>getComputedStyle(one('#font .cursor-grab'),'::before');
            window.track=box('#font .cursor-grab');
            """);
        await check("thumbStyle().opacity==='1' && thumbStyle().boxShadow!=='none' && Math.abs(parseFloat(thumbStyle().left)-track.width*.2)<1");
        double x=double.Parse(await js("Math.round(track.x+track.width*.2)"));
        double y=double.Parse(await js("Math.round(track.y+track.height/2)"));
        await Mouse(view,"mousePressed",x,y,1);
        try
        {
            await Task.Delay(120);
            await check("thumbStyle().opacity==='0'");
        }
        finally { await Mouse(view,"mouseReleased",x,y,0); }
        // 后续测量的是静止尺寸。换页后同一坐标落在退出按钮上，会触发悬停放大。
        await Mouse(view,"mouseMoved",12,74,0);
        await Task.Delay(450);
        await check("thumbStyle().opacity==='1'");
    }

    // 按 CSS 距离读取成品画布，在纯色底上复合后再比较，避免依赖某一种显示缩放。
    private static async Task CheckProfile(Func<string,Task<string>> js,Func<string,Task> check,bool dark)
    {
        await js("""
            window.edgeSample=(sel)=>{
              const c=one(sel+'>canvas'),b=c.getBoundingClientRect(),host=box(sel);
              const sx=c.width/b.width,sy=c.height/b.height,context=c.getContext('2d');
              const page=document.documentElement.classList.contains('dark')?0:255;
              const val=(x,y)=>{
                const ix=Math.floor((host.left-b.left+x)*sx),iy=Math.floor((host.top-b.top+y)*sy);
                const px=context.getImageData(ix,iy,1,1).data;
                return Math.round((px[0]*px[3]+page*(255-px[3]))/255);
              };
              const band=(n)=>val(host.width*.5,n);
              return {center:band(host.height/2),inner:band(10),top:Math.max(band(.15),band(.5)),
                      bottom:Math.max(band(host.height-.15),band(host.height-.5)),
                      side:val(1.5,host.height*.5),under:band(host.height+3),far:band(host.height+8)};
            };
            window.surfaceSamples=['#composer','.composeTools'].map(edgeSample);
            // 逐个读取实际镜片的圆弧。胶囊对角线的入射点约为半径的 29.3%，
            // 如果误用了连续矩形，这个值会变为 24.2%。
            window.arcProbe=(sel)=>{
              const host=box(sel),canvas=one(sel+'>canvas'),b=canvas.getBoundingClientRect();
              const {width:w,height:h}=canvas,ctx=canvas.getContext('2d'),s=w/b.width;
              const mx=Math.round((host.left+host.width/2-b.left)*s),my=Math.round((host.top+host.height/2-b.top)*h/b.height);
              const px=ctx.getImageData(0,0,w,h).data;
              // 以镜片的实际边界为基准。宿主存在分数边框，不能把元素的坐标当成镜片起点。
              const edge=(x,y,dx,dy)=>{
                let prev=0;
                for(;x>=0&&y>=0&&x<w&&y<h;x+=dx,y+=dy){
                  const a=px[(y*w+x)*4+3]/255;
                  if(a>=.5)return (dx?x:y)+.5-(dx||dy)*(a-.5)/(a-prev);
                  prev=a;
                }
                return NaN;
              };
              const left=edge(0,my,1,0),top=edge(mx,0,0,1),radius=(edge(mx,h-1,0,-1)-top)/2-s*.5;
              let round=0,g2=0,n=0;
              for(let iy=Math.ceil(top+radius*.12);iy<top+radius*.74;iy++){
                const v=(radius-(iy+.5-top))/radius;
                const actual=edge(0,iy,1,0)-left;
                round+=Math.abs(actual-radius*(1-Math.sqrt(1-v*v)));
                g2+=Math.abs(actual-radius*(1-(1-v**2.5)**.4));n++;
              }
              return {round:round/(n*s),g2:g2/(n*s)};
            };
            """);
        Console.WriteLine("PROFILE "+await js("surfaceSamples"));
        Console.WriteLine("CAPSULE ERROR "+await js("['#composer','.tools','#state'].map(arcProbe)"));
        await check("['#composer','.tools','#state'].every(sel=>{const {round,g2}=arcProbe(sel);return round<.3 && round<g2*.55})");
        if(dark)
            await check("surfaceSamples.every(p=>Math.abs(p.center-35)<=1 && p.top>60 && p.bottom>60 && p.top<110 && Math.abs(p.side-35)<6 && p.under===0)");
        else
            await check("surfaceSamples.every(p=>Math.abs(p.center-253)<=2 && Math.abs(p.inner-248)<=2 && p.under>=250 && p.under<=254 && p.far>=p.under)");
    }

    private static async Task CheckPickerGlass(Func<string,Task<string>> js,Func<string,Task> wait,Func<string,Task> check)
    {
        await check("one('.pickerMenu[data-glass-popup]:not([data-glass-off])>canvas') && lensPixels('.pickerMenu').n>100");
        // 仅改变弹层背后的面板颜色，证明确实在折射设置页，而非只绘制了一张固定色卡。
        await js("""
            window.pickerBase=lensPixels('.pickerMenu').chroma;
            window.testBehind=document.createElement('div');
            testBehind.style.cssText='position:absolute;inset:0;z-index:5;background:#168bfa;pointer-events:none';
            one('.sheet').append(testBehind);
            """);
        await wait("lensPixels('.pickerMenu').chroma-pickerBase>55");
        await js("testBehind.remove()");
        await wait("Math.abs(lensPixels('.pickerMenu').chroma-pickerBase)<10");
        Console.WriteLine("PICKER GLASS PASS");
    }

    // 直接测量最终玻璃画布，避开在画布上方正常显示的前景图标与文字。
    private static async Task CheckOptics(Func<string,Task<string>> js,Func<string,Task> wait,Func<string,Task> check,Func<string,Task> capture)
    {
        await js("""
            window.lensPixels=(sel,full=false)=>{
              const canvas=one(sel+'>canvas'),bounds=canvas.getBoundingClientRect(),host=box(sel);
              const sx=canvas.width/bounds.width,sy=canvas.height/bounds.height;
              const x=full?0:Math.round((host.left-bounds.left+host.width*.22)*sx),
                    y=full?0:Math.round((host.top-bounds.top+host.height*.24)*sy);
              const w=full?canvas.width:Math.round(host.width*.56*sx),h=full?canvas.height:Math.round(host.height*.52*sy);
              const ctx=canvas.getContext('2d'),pixels=ctx.getImageData(x,y,w,h).data;
              let blue=0,diff=0,count=0,color=0;
              for(let i=0;i<pixels.length;i+=4){
                if(pixels[i+3]<180)continue;
                const b=pixels[i+2]-pixels[i];
                if(b>30&&pixels[i+2]-pixels[i+1]>14)blue++;
                if(i% (w*4)>=8)diff+=Math.abs(pixels[i]-pixels[i-8]);
                color+=b;count++;
              }
              return {n:count,blue,detail:diff/count,chroma:color/count}
            };
            window.plate=document.createElement('div');
            plate.style.cssText='position:absolute;left:0;right:0;height:230px;overflow:hidden;background:#168bfa;color:white;font:16px/18px monospace;z-index:1;pointer-events:none';
            for(let i=0;i<14;i++){const line=document.createElement('div');line.textContent='WM8H'.repeat(35);plate.append(line)}
            $('content').append(plate);
            window.placePlate=()=>{plate.style.top=scrollY+'px';window.dispatchEvent(new Event('resize'))};
            placePlate();
            """);
        await wait("scrollY>2 && getComputedStyle(one('.chatEdge')).display==='block'");
        await capture("glass-edge");
        await js("window.soft=lensPixels('.tools');window.softName=lensPixels('#state');one('.chatEdge').setAttribute('data-glass-skip','');pane.scrollTop+=2;placePlate()");
        await Task.Delay(420);
        await js("window.sharp=lensPixels('.tools');window.sharpName=lensPixels('#state')");
        Console.WriteLine("TOP GLASS "+await js("({soft,sharp,softName,sharpName})"));
        await check("soft.n>100 && soft.chroma>30 && sharp.detail>8 && soft.detail<sharp.detail*.5 && softName.detail<sharpName.detail*.92");
        await js("one('.chatEdge').removeAttribute('data-glass-skip');$('find').click()");
        await wait("$('query') && one('.searchGlass[data-glass-ready]>canvas')");
        await Task.Delay(360);
        await js("pane.scrollTop+=3;placePlate()");
        await capture("search-glass");
        Console.WriteLine("SEARCH GLASS "+await js("[lensPixels('.searchGlass'),lensPixels('.tools')]"));
        await check("lensPixels('.searchGlass').chroma>45 && Math.abs(lensPixels('.tools').chroma-lensPixels('.searchGlass').chroma)<30");
        await js("plate.remove();$('cancelSearch').click();window.dispatchEvent(new Event('resize'))");
        await wait("!$('query')");
    }

    // 让四块聊天玻璃先后经过两块色卡。弹层打开后它们依然能取到新的背景，
    // 而面板里的关闭按钮只应折射设置页。直接测量玻璃，避开模态遮罩的整体压暗。
    private static async Task CheckModalGlass(Func<string,Task<string>> js,Func<string,Task> wait,Func<string,Task> check)
    {
        await js("""
            window.modalCard=document.createElement('div');
            modalCard.style.cssText='position:fixed;inset:0;z-index:1;background:#168bfa;pointer-events:none';
            $('content').append(modalCard);
            window.modalColor=()=>['#composer','.composeTools','#state','.tools'].map(s=>Math.round(lensPixels(s).chroma));
            """);
        await wait("modalColor().every(c=>c>32)");
        await js("window.underChat=modalColor();pressKey(draft,',',{ctrlKey:true})");
        await wait("$('general') && one('#dismiss[data-glass-ready]>canvas')");
        await Task.Delay(450);
        Console.WriteLine("MODAL OPEN "+await js("[underChat,modalColor(),lensPixels('#dismiss').chroma]"));
        await check("!$('content').hasAttribute('data-glass-skip') && modalColor().every((c,i)=>c>32&&Math.abs(underChat[i]-c)<10) && Math.abs(lensPixels('#dismiss').chroma)<10");
        await js("pickOption('sections','外观');modalCard.style.background='#fa7216'");
        await wait("$('appearance') && modalColor().every(c=>c< -32)");
        await Task.Delay(320);
        Console.WriteLine("MODAL UPDATE "+await js("[modalColor(),lensPixels('#dismiss').chroma]"));
        await check("modalColor().every(c=>c< -32) && Math.abs(lensPixels('#dismiss').chroma)<10");
        await js("$('dismiss').click()");
        await wait("!$('panel')");
        await js("modalCard.remove();toBottom()");
        await wait("modalColor().every(c=>c> -10) && Math.abs(lensPixels('#composer').chroma)<10");
    }

    // 仅检查背景快照的平均颜色，会漏掉跨弹层融合造成的局部缺口。按屏幕坐标读完整按钮内圈。
    private static async Task CheckSearchModal(DeskWindow window,CoreWebView2 view,Func<string,Task<string>> js,
        Func<string,Task> wait,Func<string,Task> check,Func<string,Task> capture,bool dark)
    {
        await js("""
            window.discPixels=id=>{
              const btn=$(id),canvas=btn.querySelector(':scope>canvas');
              const r=btn.getBoundingClientRect(),c=canvas.getBoundingClientRect(),half=Math.min(r.width,r.height)/2;
              const sx=c.width/canvas.width,sy=c.height/canvas.height;
              const pixels=canvas.getContext('2d').getImageData(0,0,canvas.width,canvas.height).data;
              let total=0,blue=0,clear=0;
              for(let y=0;y<canvas.height;y++)for(let x=0;x<canvas.width;x++){
                const dx=c.left+(x+.5)*sx-r.left-r.width/2,dy=c.top+(y+.5)*sy-r.top-r.height/2;
                if(dx*dx+dy*dy>(half-1.5)**2)continue;
                const i=(y*canvas.width+x)*4;
                total++;
                if(pixels[i+3]<200)clear++;
                else if(pixels[i+2]-pixels[i]>35)blue++;
              }
              return {total,blue,clear}
            };
            window.discCheck=()=>{
              const a=box('#dismiss'),b=box('#cancelSearch');
              return {offset:[b.x-a.x,b.y-a.y],close:discPixels('dismiss'),done:discPixels('cancelSearch')};
            };
            window.discsIntact=({offset,close,done})=>offset.every(d=>Math.abs(d)<25)
              && close.total>400 && !close.blue && !close.clear && done.total>400 && done.blue>done.total*.95;
            """);
        window.SetLogicalSize(360,776);
        await wait("Math.abs(innerWidth-360)<2 && Math.abs(innerHeight-776)<2");
        await Task.Delay(300);
        await ClickAt(view,js,"#find");
        await wait("$('query') && one('#cancelSearch[data-glass-ready]>canvas')");
        if(!dark)
        {
            await js("typeIn($('query'),'周')");
            await wait("one('.msg.current') && $('matches')?.innerText.includes('/')");
            await Task.Delay(300);
            await js("pressKey($('query'),',',{ctrlKey:true})");
            await wait("$('general')");
        }
        else
        {
            await ClickAt(view,js,"#more");
            await wait("$('settings')");
            await Task.Delay(300);
            await ClickAt(view,js,"#settings");
            await wait("$('general')");
        }
        await wait("one('#dismiss[data-glass-ready]>canvas')");
        await capture(dark?"search-settings-dark":"search-settings");
        Console.WriteLine("SEARCH MODAL "+await js("discCheck()"));
        await check("discsIntact(discCheck())");
        // 改变重叠方向，确认重新测量相邻按钮时仍然分层。
        window.SetLogicalSize(404,734);
        await wait("Math.abs(innerWidth-404)<2 && Math.abs(innerHeight-734)<2");
        await Task.Delay(300);
        Console.WriteLine("SEARCH MODAL RESIZE "+await js("discCheck()"));
        await check("discsIntact(discCheck())");
        await ClickAt(view,js,"#dismiss");
        await wait("!$('panel') && $('query')");
        await check(dark?"$('query').value===''":"$('query').value==='周' && one('.msg.current') && $('matches').innerText.includes('/')");
        await ClickAt(view,js,"#cancelSearch");
        await wait("!$('query') && all('.msg').length===12");
        window.SetLogicalSize(514,746);
        await wait("Math.abs(innerWidth-514)<2 && Math.abs(innerHeight-746)<2");
        await js("toBottom()");
        await Task.Delay(300);
    }

    private static async Task CheckMirror(Func<string,Task<string>> js,Func<string,Task> wait,Func<string,Task> check)
    {
        await js("pref('theme','dark')");
        await wait("document.documentElement.classList.contains('dark') && one('#latest[data-glass-ready]>canvas')");
        await js("pane.scrollTop+=box('#m1 .bubble').top-box('#latest').bottom-3");
        await Task.Delay(1050);
        await js("""
            window.wasBlue=lensPixels('#latest',true).blue;
            pane.scrollTop=132;
            requestAnimationFrame(()=>requestAnimationFrame(()=>{window.nowBlue=lensPixels('#latest',true).blue}));
            """);
        await wait("window.nowBlue!=null");
        Console.WriteLine("MIRROR "+await js("({wasBlue,nowBlue})"));
        await check("wasBlue===0 && nowBlue===0 && box('#m1').top>innerHeight");
        await js("pref('theme','light')");
        await wait("!document.documentElement.classList.contains('dark')");
    }
}
