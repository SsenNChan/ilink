using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;

namespace PokeDesk.Checks;

internal static partial class Program
{
    // 只向隔离页面注入写入器。后备命令由测试窗口截获，无需访问用户的系统剪贴板。
    private static async Task CheckEditing(CoreWebView2 view,Func<string,Task<string>> js,
        Func<string,Task> wait,Func<string,Task> check,Func<string,Task> capture)
    {
        List<string> writes=[];
        int request=0;
        void Receive(object? sender,CoreWebView2WebMessageReceivedEventArgs e)
        {
            using var cmd=JsonDocument.Parse(e.WebMessageAsJson);
            var msg=cmd.RootElement;
            switch(msg.GetProperty("type").GetString())
            {
                case "copy":writes.Add(msg.GetProperty("value").GetString()!);break;
                case "paste":request=msg.GetProperty("value").GetInt32();break;
            }
        }
        async Task<int> Paste(bool add=false)
        {
            int previous=request;
            await js(add?"$('add').click()":"rightClick(draft)");
            string title=add?"粘贴文字":"粘贴";
            await wait($"menuItem('{title}')");
            await js($"menuItem('{title}').click()");
            await wait("!one('[role=menu]') && document.activeElement===draft");
            for(int i=0;request==previous&&i<40;i++)await Task.Delay(15);
            if(request<=previous)throw new Exception("菜单粘贴没有发送唯一请求");
            return request;
        }
        void Reply(int id,string text)=>view.PostWebMessageAsJson(JsonSerializer.Serialize(new{type="paste",value=new{id,text}}));
        view.WebMessageReceived+=Receive;
        try
        {
            await js("""
                window.clipTest={pending:0,max:0,values:[],slow:true,fail:false,resume:null};
                Object.defineProperty(navigator,'clipboard',{configurable:true,value:{
                  writeText:async text=>{
                    const p=clipTest;
                    p.values.push(text);p.max=Math.max(++p.pending,p.max);
                    if(p.slow)await new Promise(resolve=>p.resume=resolve);
                    p.pending--;
                    if(p.fail)throw new DOMException('busy','NotAllowedError');
                  }
                }});
                window.copyButton=id=>one('#m'+id+' .extras button');
                toBottom();typeIn(draft,'原有的草稿');draft.focus({preventScroll:true});draft.setSelectionRange(1,4);
                const t=performance.now();
                for(let i=0;i<200;i++)copyButton(12).click();
                copyButton(10).click();copyButton(11).click();
                clipTest.ms=performance.now()-t;
                requestAnimationFrame(()=>clipTest.painted=true);
                """);
            await wait("clipTest?.painted && clipTest.pending===1");
            Console.WriteLine("COPY selection "+await js("[document.activeElement?.id,draft.selectionStart,draft.selectionEnd,draft.value.length]"));
            await check("clipTest.values.length===1 && clipTest.max===1 && clipTest.values[0]===one('#m12 .bodyText').textContent");
            await check("document.activeElement===draft && draft.selectionStart===1 && draft.selectionEnd===4 && draft.value==='原有的草稿'");
            await js("clipTest.slow=false;clipTest.resume()");
            await wait("clipTest.pending===0 && clipTest.values.length===2");
            await check("clipTest.values[1]===one('#m11 .bodyText').textContent && clipTest.max===1 && !one('[data-glass-toast]')");
            Console.WriteLine("COPY 202 clicks "+await js("clipTest.ms")+" ms, writes="+await js("clipTest.values.length"));
            await js("clipTest.fail=true;copyButton(10).click()");
            for(int i=0;writes.Count==0&&i<60;i++)await Task.Delay(15);
            if(writes.Count!=1||!writes[0].Contains("09:30  北山街散步\n10:15"))throw new Exception("后备复制未保留换行或双空格");
            await js("clipTest.fail=false;typeIn(draft,'');window.getSelection().removeAllRanges();rightClick(one('#m12 .bubble'))");
            await wait("menuItem('复制整条消息')");
            await check("!one('.contextList').textContent.includes('引用') && all('#m12 .extras button').length===1 && !one('[data-glass-toast]')");
            await capture("contextMenu");
            await js("menuItem('复制整条消息').click()");
            await wait("!one('[role=menu]') && clipTest.values.length===4 && clipTest.values.at(-1)===one('#m12 .bodyText').textContent");
            await js("""
                const r=document.createRange();r.selectNodeContents(one('#m12 .keepWord'));
                const sel=window.getSelection();sel.removeAllRanges();sel.addRange(r);clipTest.chosen=sel.toString();
                rightClick(one('#m12 .bubble'));
                """);
            await wait("menuItem('复制所选文字')");
            await js("menuItem('复制所选文字').click()");
            await wait("!one('[role=menu]') && clipTest.chosen.length && clipTest.values.at(-1)===clipTest.chosen");
            await js("window.getSelection().removeAllRanges();typeIn(draft,'左边右边');draft.focus({preventScroll:true});draft.setSelectionRange(1,3);rightClick(draft)");
            await wait("menuItem('复制')");
            await js("menuItem('复制').click()");
            await wait("!one('[role=menu]') && clipTest.values.at(-1)==='边右'");
            await js("draft.focus({preventScroll:true});draft.setSelectionRange(1,3)");
            Reply(await Paste(),"甲  A\r\n乙");
            await wait("draft.value==='左甲  A\\n乙边' && draft.selectionStart===7 && draft.selectionEnd===7");
            await js("document.execCommand('undo')");
            await wait("draft.value==='左边右边'");
            await js("draft.setSelectionRange(2,2)");
            Reply(await Paste(true),"已粘贴");
            await wait("draft.value==='左边已粘贴右边'");
            int stale=await Paste();
            await js("typeIn(draft,'等待期间的新输入')");
            Reply(stale,"不应覆盖");
            await Task.Delay(80);
            await check("draft.value==='等待期间的新输入'");
            int first=await Paste(),last=await Paste();
            Reply(first,"过期");Reply(last,"保留");
            await wait("draft.value.endsWith('保留') && !draft.value.includes('过期')");
            int change=await Paste();
            await js("draft.setSelectionRange(0,0)");
            Reply(change,"移动光标前的内容");
            await Task.Delay(80);
            await check("draft.value==='等待期间的新输入保留'");
            int away=await Paste();
            await js("$('find').focus({preventScroll:true})");
            Reply(away,"离开编辑器");
            await Task.Delay(80);
            await check("draft.value==='等待期间的新输入保留' && !one('[data-glass-toast]')");
            await js("""
                draft.focus({preventScroll:true});draft.select();
                window.sendPaste=text=>{
                  const data=new DataTransfer();data.setData('text/plain',text);
                  return draft.dispatchEvent(new ClipboardEvent('paste',{clipboardData:data,bubbles:true,cancelable:true}));
                };
                """);
            await check("sendPaste('正常\\r\\n文本') && !sendPaste('甲'.repeat(6001)) && draft.value==='等待期间的新输入保留'");
            int before=request;
            await js("draft.select();clipTest.slow=true;copyButton(11).click();$('add').click()");
            await wait("menuItem('粘贴文字') && clipTest.pending===1");
            await js("menuItem('粘贴文字').click()");
            await wait("!one('[role=menu]') && document.activeElement===draft");
            if(request!=before)throw new Exception("复制未完成就读取了旧剪贴板");
            await js("clipTest.slow=false;clipTest.resume()");
            for(int i=0;request==before&&i<60;i++)await Task.Delay(15);
            if(request<=before)throw new Exception("复制完成后没有继续粘贴");
            Reply(request,"不错，周五晚上提醒我带相机。");
            await wait("draft.value===one('#m11 .bodyText').textContent && !one('[data-glass-toast]')");
            await js("typeIn(draft,'');toBottom()");
            Console.WriteLine("EDITING PASS");
        }
        finally
        {
            view.WebMessageReceived-=Receive;
            await js("delete navigator.clipboard;delete window.clipTest;delete window.copyButton;delete window.sendPaste");
        }
    }
}
