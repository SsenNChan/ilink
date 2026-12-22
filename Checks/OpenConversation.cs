using System;
using System.Linq;
using System.Threading.Tasks;
using PokeDesk.Core;

namespace PokeDesk.Checks;

internal static partial class Program
{
    private static async Task CheckParked(DeskWindow w,Sandbox sim,Func<string,Task<string>> js,Func<string,Task> wait)
    {
        var book=w.Connection.Book;
        var live=w.View;
        int epoch=w.Connection.Epoch;
        async Task Park()
        {
            w.HideToTray();
            for(int i=0;i<120&&!live.IsSuspended;i++)await Task.Delay(40);
            if(!live.IsSuspended)throw new Exception("隐藏窗口没有休眠");
        }
        async Task Receive(int n)
        {
            sim.Inbox=[new Observed("bt","park-"+n,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),false,
                "托盘批次 "+n,Handle:"B00"+n,Read:false)];
            w.Connection.Signal();
            for(int i=0;i<90&&book.Active?.Preview!="托盘批次 "+n;i++)await Task.Delay(35);
            if(book.Active?.Preview!="托盘批次 "+n||book.Active.Unread==0)throw new Exception("后台同步异常");
        }
        await js("typeIn(draft,'未发出的草稿');draft.setSelectionRange(1,3)");
        await Park();
        if(w.ReleaseIdleView()||book.Current.Draft!="未发出的草稿")throw new Exception("忽略了草稿选区");
        await Receive(1);await Receive(2);
        if(!live.IsSuspended||sim.Seen.Count!=0||book.Active?.Unread!=2)throw new Exception("后台来信唤醒了页面或误读");
        w.Reveal();
        await wait("!document.hidden && draft.value==='未发出的草稿' && all('.bodyText').at(-1).textContent==='托盘批次 2'");
        await wait("!one('.unreadDot')");
        await js("typeIn(draft,'');$('find').click()");
        await wait("$('query')");
        await Park();
        if(w.ReleaseIdleView())throw new Exception("搜索界面被释放");
        w.Reveal();
        await wait("!document.hidden && $('query')");
        await js("$('cancelSearch').click();toBottom()");
        await wait("!$('query')&&!$('latest')");
        await js("typeIn(draft,'继续编辑这条草稿');draft.setSelectionRange(2,2)");
        await Park();
        if(book.Current.Draft!="继续编辑这条草稿"||!w.ReleaseIdleView())throw new Exception("未保存草稿或空闲窗口没有释放");
        var seen=sim.Seen.Count;
        await Receive(3);
        if(sim.Seen.Count!=seen||w.PageReady.Task.IsCompleted)throw new Exception("释放页面后误读了新消息");
        w.Route(-4);
        await w.PageReady.Task.WaitAsync(TimeSpan.FromSeconds(15));
        for(int i=0;i<100;i++)
        {
            if(await w.View.ExecuteScriptAsync("!document.hidden && !!document.querySelector('#recipient') && [...document.querySelectorAll('.bodyText')].at(-1)?.textContent==='托盘批次 3'")=="true")break;
            if(i==99)throw new Exception("重新创建页面后没有恢复内容或没有打开新建消息");
            await Task.Delay(35);
        }
        // 故意让恢复前排队的可见性回执晚于“新建信息”到达。
        await w.View.ExecuteScriptAsync($"window.chrome.webview.postMessage({{type:'chatVisible',value:true,route:0,thread:{book.ActiveId},rev:{w.Revision}}})");
        await Task.Delay(180);
        if(ReferenceEquals(live,w.View)||book.Active?.Unread!=1||sim.Seen.Count!=seen||sim.Sent!=0||w.Connection.Epoch!=epoch)
            throw new Exception($"重建窗口异常，沿用旧页面 {ReferenceEquals(live,w.View)}，未读 {book.Active?.Unread}，回执 {seen}→{sim.Seen.Count}，发送 {sim.Sent}，连接 {epoch}→{w.Connection.Epoch}");
        await w.View.ExecuteScriptAsync("document.querySelector('#auxPanel .auxClose').click()");
        for(int i=0;i<100&&book.Active?.Unread!=0;i++)await Task.Delay(35);
        if(book.Active?.Unread!=0)throw new Exception("恢复后没有清除未读");
        if(await w.View.ExecuteScriptAsync("document.querySelector('#draft').value==='继续编辑这条草稿' && document.querySelector('#draft').selectionStart===2")!="true")
            throw new Exception("未恢复草稿和光标位置");
    }

    private static async Task CheckOpenConversation(DeskWindow w,Sandbox sim,Func<string,Task<string>> js,
        Func<string,Task> wait,Func<string,Task> check)
    {
        var book=w.Connection.Book;
        const string peer="13800001234";
        var now=DateTimeOffset.Now.ToUnixTimeMilliseconds();
        var batch=Enumerable.Range(0,145).Select(i=>new Observed("bt","history-"+i,now-200000+i*1000,
            false,"历史消息 "+i,peer,Handle:i==0?"A001":"",Read:i!=0&&i!=144)).ToArray();
        void Receive(params Observed[] rows){sim.Inbox=rows;w.Connection.Signal();}
        async Task Until(Func<bool> done,string reason)
        {
            for(int i=0;i<100;i++){if(done())return;await Task.Delay(40);}
            throw new Exception(reason);
        }
        var other=new Observed("bt","other",now,false,"另一会话","10010",Handle:"B001",Read:false);
        Receive([..batch,other]);
        await Until(()=>book.Rows().Sum(x=>x.Unread)==3,"未打开的会话丢失未读");
        int id=book.Ensure(peer).Id;
        int untouched=book.Ensure(other.Peer).Id;
        string row=$"[data-thread='{id}']";
        await wait($"one(\"{row} .unreadDot\")");
        await js($"one(\"{row}\").click()");
        await wait($"all('.msg').length===120&&$('older')&&!one(\"{row} .unreadDot\")");
        await Until(()=>book.Get(id)?.Unread==0&&sim.Seen.Any(x=>x.Handle=="A001"),"首屏外的消息未标为已读");
        await check("!one('#rows').innerText.includes('历史消息 0')&&!!one('.unreadDot')");
        await js("""
            pane.scrollTop=120;pref('syncRead',false);
            window.deltaRows=[];
            chrome.webview.addEventListener('message',e=>{
              if(e.data.type==='messages'){
                const {drop,keep,rows}=e.data.value;
                deltaRows.push([drop,keep,rows.length]);
              }
            });
            """);
        await wait("!!$('latest')");
        var fresh=new Observed("bt","fresh",now+1000,false,"当前页新消息",peer,Handle:"A002",Read:false);
        Receive(fresh);
        await wait("all('.msg .bodyText').at(-1)?.textContent==='当前页新消息'");
        await check("deltaRows.some(([drop,keep,count])=>drop===1&&keep===119&&count===1)&&all('.msg').length===120");
        await check($"!one(\"{row} .unreadDot\")&&pane.scrollTop<300");
        if(sim.Seen.Any(x=>x.Handle=="A002"))throw new Exception("关闭同步仍然回写");
        await js("pref('syncRead',true)");
        await Until(()=>sim.Seen.Any(x=>x.Handle=="A002"),"重新开启同步没有回写当前会话");
        await js("pressKey(draft,',',{ctrlKey:true})");
        await wait("$('general')");
        Receive(fresh with{Identity="covered",At=now+2000,Body="设置遮挡",Handle=""});
        await Until(()=>book.Get(id)?.Unread==1,"设置页下误读");
        await js("$('dismiss').click()");
        await wait($"!$('panel')&&!one(\"{row} .unreadDot\")");
        w.HideToTray();
        await wait("document.hidden");
        Receive(fresh with{Identity="tray",At=now+3000,Body="托盘来信",Handle="A003"});
        await Until(()=>book.Get(id)?.Unread==1,"托盘期间误读");
        w.Reveal();
        await Until(()=>book.Get(id)?.Unread==0&&sim.Seen.Any(x=>x.Handle=="A003"),"恢复窗口时没有清除整段会话");
        await js("$('find').click()");
        await wait("$('query')");
        Receive(fresh with{Identity="search",At=now+3200,Body="搜索期间",Handle=""});
        await wait($"!!one(\"{row} .unreadDot\")");
        await js("pressKey($('query'),'Escape')");
        await wait($"!$('query')&&!one(\"{row} .unreadDot\")");
        w.WindowState=System.Windows.WindowState.Minimized;
        await wait("document.hidden");
        Receive(fresh with{Identity="minimized",At=now+3400,Body="最小化期间",Handle=""});
        await Until(()=>book.Get(id)?.Unread==1,"最小化期间误读");
        w.WindowState=System.Windows.WindowState.Normal;
        await wait($"!document.hidden&&!one(\"{row} .unreadDot\")");
        await Until(()=>book.Get(id)?.Unread==0,"从最小化恢复后没有标为已读");
        await js($"rightClick(one(\"{row}\"))");
        await wait("menuItem('标记为未读')");
        await js("menuItem('标记为未读').click()");
        await Until(()=>book.Get(id)?.ManualUnread==true,"手动未读没有生效");
        Receive(fresh with{Identity="manual",At=now+4000,Body="保留手动标记",Handle=""});
        await wait("all('.msg .bodyText').at(-1)?.textContent==='保留手动标记'");
        await check($"!!one(\"{row} .unreadDot\")");
        await js($"one(\"{row}\").click()");
        await wait($"!one(\"{row} .unreadDot\")");
        if(book.Get(untouched)?.Unread!=1||sim.Seen.Any(x=>x.Peer!=peer)||sim.Sent!=0)
            throw new Exception("已读跨到其他会话或触发了发送");
    }
}
