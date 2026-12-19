using System;
using System.Linq;
using System.Threading.Tasks;
using PokeDesk.Core;

namespace PokeDesk.Checks;

internal static partial class Program
{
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
        await js("pane.scrollTop=120;pref('syncRead',false)");
        await wait("!!$('latest')");
        var fresh=new Observed("bt","fresh",now+1000,false,"当前页新消息",peer,Handle:"A002",Read:false);
        Receive(fresh);
        await wait("all('.msg .bodyText').at(-1)?.textContent==='当前页新消息'");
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
