using System;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;

namespace PokeDesk.Checks;

internal static partial class Program
{
    // 让 WebView2 自行命中元素，覆盖按下、指针捕获、松开和最终点击。
    private static async Task ClickAt(CoreWebView2 view,Func<string,Task<string>> js,string selector)
    {
        var center=JsonSerializer.Deserialize<double[]>(await js(
            "((r)=>[r.x+r.width/2,r.y+r.height/2])(box("+JsonSerializer.Serialize(selector)+"))"))!;
        await Mouse(view,"mouseMoved",center[0],center[1],0);
        await Mouse(view,"mousePressed",center[0],center[1],1);
        await Task.Delay(50);
        await Mouse(view,"mouseReleased",center[0],center[1],0);
    }

    private static async Task CheckToolbar(CoreWebView2 view,Func<string,Task<string>> js,Func<string,Task> wait,
        Func<string,Task> check,Func<string,Task> capture,bool checkGlass)
    {
        await js("""
            window.iconMetrics=id=>{
              const icon=one('#'+id+' .symbol'),scale=icon.clientWidth/icon.viewBox.baseVal.width;
              const stroke=icon.querySelector('use').getAttribute('href')==='#i-more'?0:parseFloat(getComputedStyle(icon).strokeWidth);
              return {width:(icon.getBBox().width+stroke)*scale,stroke:stroke*scale}
            };
            window.iconAligned=id=>Math.abs(iconMetrics(id).width-iconMetrics('add').width)<1.1 &&
              (!iconMetrics(id).stroke || Math.abs(iconMetrics(id).stroke-iconMetrics('add').stroke)<.1);
            """);
        Console.WriteLine("ICON "+await js("['find','more','add'].map(iconMetrics)"));
        await check("iconAligned('find') && iconAligned('more') && one('#more use').getAttribute('href')==='#i-more'");
        await ClickAt(view,js,"#more");
        await wait("$('pin')?.getAttribute('aria-checked')==='false'");
        await Mouse(view,"mouseMoved",14,68,0);
        await capture("more-light");
        if(checkGlass)await CheckMenuGlass(".toolMenu",js,wait,check);
        await ClickAt(view,js,"#pin");
        await wait("!$('pin') && $('more').getAttribute('aria-label').includes('已置顶')");
        await check("one('#more use').getAttribute('href')==='#i-pin' && iconAligned('more')");
        await ClickAt(view,js,"#more");
        await wait("$('pin')?.getAttribute('aria-checked')==='true'");
        await Task.Delay(300);
        await ClickAt(view,js,"#pin");
        await wait("!$('pin') && !$('more').getAttribute('aria-label').includes('已置顶')");
        await ClickAt(view,js,"#more");
        await wait("$('settings')");
        await Task.Delay(300);
        await ClickAt(view,js,"#settings .menuShortcut");
        await wait("$('general') && !$('settings')");
        await Task.Delay(300);
        await ClickAt(view,js,"#dismiss");
        await wait("!$('panel')");
        await ClickAt(view,js,"#more");
        await wait("$('settings')");
        await Task.Delay(300);
        await ClickAt(view,js,"#more");
        await wait("!$('settings')");
        await ClickAt(view,js,"#find");
        await wait("$('query')");
        await ClickAt(view,js,"#find");
        await wait("!$('query')");
        await Mouse(view,"mouseMoved",14,68,0);
        await check("!$('panel') && !$('pin') && !$('query')");
        Console.WriteLine("TOOLBAR PASS");
    }
}
