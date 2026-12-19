using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;

namespace PokeDesk.Checks;

internal static partial class Program
{
    // 在隔离窗口内按下并保持鼠标左键。仅用 click() 会跳过玻璃层对按下事件的处理。
    private static async Task CheckPickerPress(CoreWebView2 view,Func<string,Task<string>> js,
        Func<string,Task> wait,Func<string,Task> check,Func<string,Task> capture)
    {
        var changes=new List<string>();
        void Receive(object? sender,CoreWebView2WebMessageReceivedEventArgs e)
        {
            using var json=JsonDocument.Parse(e.WebMessageAsJson);
            var data=json.RootElement;
            var type=data.GetProperty("type").GetString();
            if(type=="pick" || (type=="prefs" && data.GetProperty("key").GetString() is "theme" or "preview"))
                changes.Add(data.GetProperty("value").GetString()!);
        }
        async Task<double[]> Point(string expr)=>JsonSerializer.Deserialize<double[]>(await js(expr))!;
        async Task CancelAndFlick()
        {
            int before=changes.Count;
            var start=await Point("((r)=>[r.right-12,r.top+r.height/2])(box('#theme button'))");
            double x=start[0],y=start[1];
            // 快速划到下面一项，松开时菜单可能尚未结束入场。
            await Mouse(view,"mouseMoved",x,y,0);
            await Mouse(view,"mousePressed",x,y,1);
            await Task.Delay(40);
            await Mouse(view,"mouseMoved",x,y+29,1);
            await Mouse(view,"mouseReleased",x,y+29,0);
            await Task.Delay(350);
            await check("pickersClosed() && one('#theme .pickerValue').textContent==='深色'");
            await Mouse(view,"mouseMoved",x,y,0);
            await Mouse(view,"mousePressed",x,y,1);
            await Task.Delay(275);
            await Mouse(view,"mouseMoved",x,y-29,1);
            await Mouse(view,"mouseMoved",x-170,y,1);
            await Mouse(view,"mouseReleased",x-170,y,0);
            await Task.Delay(350);
            await check("pickersClosed() && one('#theme .pickerValue').textContent==='深色'");
            // 按住时可用 Esc 取消，随后松开也不能误选仍在收起的选项。
            await Mouse(view,"mouseMoved",x,y,0);
            await Mouse(view,"mousePressed",x,y,1);
            await Task.Delay(275);
            await Mouse(view,"mouseMoved",x,y-29,1);
            await js("pressKey(document.activeElement,'Escape')");
            await Mouse(view,"mouseReleased",x,y-29,0);
            await wait("pickersClosed()");
            await check("!!$('appearance') && one('#theme .pickerValue').textContent==='深色'");
            if(changes.Count!=before+1 || changes[^1]!="dark")throw new Exception("快速滑选或移出菜单时发生误选");
            await Mouse(view,"mouseMoved",14,68,0);
            await js("pref('theme','light')");
            await wait("one('#theme .pickerValue').textContent==='浅色'");
        }
        async Task Slide(string id,int index,string value,bool arrow=true,bool preview=false)
        {
            int before=changes.Count;
            await js($"window.pickerSel='#{id} button';window.rowIndex={index};window.startBox=box(pickerSel)");
            var from=await Point(arrow?"[startBox.right-12,startBox.top+startBox.height/2]":"[startBox.left+12,startBox.top+startBox.height/2]");
            await Mouse(view,"mouseMoved",from[0],from[1],0);
            await Mouse(view,"mousePressed",from[0],from[1],1);
            await check("one(pickerSel).getAttribute('aria-expanded')==='true' && !!one('.pickerMenu[data-open]')");
            await Task.Delay(310);
            var target=await Point("((r)=>[r.left+r.width/2,r.top+r.height/2])(pickerRow().getBoundingClientRect())");
            // 从箭头按下时沿竖直方向移动，不能要求用户先把鼠标移回文字上。
            if(arrow)target[0]=from[0];
            await Mouse(view,"mouseMoved",target[0],target[1],1);
            await Task.Delay(90);
            await check("pickerRow().hasAttribute('data-highlighted') && !pickerRow().matches('[aria-selected=true]')");
            await check("['x','y','width','height'].every(k=>Math.abs(box(pickerSel)[k]-startBox[k])<.5)");
            if(changes.Count!=before)throw new Exception("松开鼠标之前不应更改设置");
            if(preview)await capture("picker-held");
            await Mouse(view,"mouseReleased",target[0],target[1],0);
            await Mouse(view,"mouseMoved",14,68,0);
            await wait("pickersClosed()");
            if(changes.Count!=before+1 || changes[^1]!=value)throw new Exception("滑选提交异常 "+id+" "+string.Join(",",changes));
            Console.WriteLine($"PICKER DRAG {id} -> {value}");
        }
        view.WebMessageReceived+=Receive;
        try
        {
            await js("window.pickerRow=()=>all('.pickerMenu[data-open] [role=option]')[rowIndex];pressKey(draft,',',{ctrlKey:true})");
            await wait("$('general') && $('chooseDevice')");
            await Task.Delay(350);
            await js("pickOption('sections','通知')");
            await wait("$('preview')");
            await Task.Delay(260);
            await Slide("preview",1,"sender",preview:true);
            await wait("one('#preview .pickerValue').textContent==='仅显示标题' && screenReady()");
            await Slide("preview",0,"full");
            await wait("one('#preview .pickerValue').textContent==='显示正文' && screenReady()");
            await js("pickOption('sections','通用')");
            await wait("$('chooseDevice')");
            await Task.Delay(260);
            view.PostWebMessageAsJson("""{"type":"devices","value":[{"key":"sample","name":"Xiaomi 16","selected":true},{"key":"other","name":"iPhone","selected":false}]}""");
            await wait("one('#chooseDevice .pickerValue').textContent==='Xiaomi 16'");
            await Slide("chooseDevice",1,"other");
            view.PostWebMessageAsJson("""{"type":"devices","value":[{"key":"sample","name":"这台设备的蓝牙名称很长很长很长很长，需要截断显示","selected":true},{"key":"next","name":"iPhone","selected":false}]}""");
            await wait("one('#chooseDevice .pickerValue').scrollWidth>one('#chooseDevice .pickerValue').clientWidth");
            await Slide("chooseDevice",1,"next");
            await js("pickOption('sections','外观')");
            await wait("$('theme')");
            await Task.Delay(260);
            await Slide("theme",2,"dark",arrow:false);
            await wait("one('#theme .pickerValue').textContent==='深色'");
            await Slide("theme",1,"light");
            await wait("one('#theme .pickerValue').textContent==='浅色'");
            await CancelAndFlick();
            await ClickPicker(view,js,"theme");
            await wait("one('.pickerMenu[data-open]')");
            await Task.Delay(310);
            await ClickAt(view,js,".pickerMenu[data-open] [aria-selected=true]");
            await wait("pickersClosed()");
            await check("one('#theme .pickerValue').textContent==='浅色'");
            await js("$('dismiss').click()");
            await wait("!$('panel')");
            Console.WriteLine("PICKER PRESS PASS");
        }
        finally { view.WebMessageReceived-=Receive; }
    }
}
