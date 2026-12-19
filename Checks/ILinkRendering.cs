using System;
using System.Linq;
using System.Threading.Tasks;
using PokeDesk.Core;
using PokeDesk.Bluetooth;

namespace PokeDesk.Checks;

internal static partial class Program
{
    private static async Task CheckILink(DeskWindow w,Sandbox sim,Func<string,Task<string>> js,
        Func<string,Task> wait,Func<string,Task> check,Func<string,Task> capture)
    {
        long now=DateTimeOffset.Now.ToUnixTimeMilliseconds();
        var book=w.Connection.Book;
        var threads=new (string Name,string Phone,string Body,int Minutes)[]{
            ("子宁","+8613800000141","到了发我消息，我去接你。",24),
            ("阿远","+8613800000142","上次在杭州拍的照片整理好了。",25),
            ("林知夏","+8613800000143","周末见。",80),
            ("","10086900","尊敬的客户，您好！您的本月账单已出，请及时查看。",2),
            ("许言","+8613800000101","刚拿到票，靠窗的位置。你几点到车站？",32),
            ("中国移动","10086","本月剩余流量 21.8 GB，祝您生活愉快。",105),
            ("","12306","您候补的列车已兑现，请留意出行时间。",120),
            ("夏至","+8613800000137","有空把那本书的名字发我一下。",282),
            ("陈哲","+8613800000138","下周去沿江散步怎么样？",1220),
            ("明川","+8613800000139","今天辛苦啦！",2300),
            ("洛洛","+8613800000140","明天十点出发。",5100)
        };
        var newItems=threads.Select((r,i)=>new Observed("demo","recent-"+i,now-r.Minutes*60000L,false,r.Body,r.Phone,r.Name,
            (10+i).ToString("X16"),i!=3&&i!=5)).ToArray();
        sim.Inbox=newItems;
        w.Connection.Signal();
        for(int i=0;i<100&&book.Rows().Length!=threads.Length+1;i++)await Task.Delay(50);
        if(book.Rows().Length!=threads.Length+1)throw new Exception("会话导入数异常");
        foreach(var t in threads.Take(3))book.Modify(book.Ensure(t.Phone).Id,"pin");
        book.Modify(book.Ensure(threads[1].Phone).Id,"mute");
        int first=book.Ensure(threads[0].Phone).Id;
        string[] apps={"日历","邮件","天气","提醒事项","地图","相机","家庭","音乐","图书","备忘录","播客","照片"};
        w.DemoPhone(new("ready","iPhone",87));
        for(int i=0;i<apps.Length;i++)w.ReceiveNotice(new((uint)(100+i),"test.example."+i,apps[i],
            i==0?"周末出行":i==1?"旅行清单":"日常提醒","",i==0?"明天 09:30 在北山街集合。":i==1?"你订阅的行程已更新。":"收到一条新通知",now-i*1200000,4,i>1));
        w.SetLogicalSize(1040,812);
        await js("chrome.webview.postMessage({type:'select',value:0})");
        await wait("document.documentElement.dataset.side==='full'&&all('.pinItem').length===3&&all('.regularItem').length===9");
        await check("okBounds() && aligned() && box('#sidebar').width>=260 && Math.abs(box('#sidebar').right-box('#upper').left)<1");
        await check("all('#regular .unreadDot').length===2 && all('#pinned .threadPreview').length===0&&one('#pinned .threadTop .symbol')");
        await check("Math.abs(box('.face').left+box('.face').width/2-(box('#sidebar').right+innerWidth)/2)<1");
        await check("all('.regularItem').every(x=>Math.abs(x.getBoundingClientRect().height-84)<1)");
        await js("window.feedLengths=[];chrome.webview.addEventListener('message',e=>{if(e.data.type==='phone')feedLengths.push(Number('items' in e.data.value))})");
        await capture("ilink-light");
        await js("pref('theme','dark')");
        await wait("document.documentElement.classList.contains('dark')");
        await capture("ilink-dark");
        await js("rightClick(one('.regularItem:not(.chosen)'))");
        await wait("menuItem('置顶')");
        await js("menuItem('置顶').click()");
        await wait("all('.pinItem').length===4");
        await check("Math.abs(all('.pinItem')[3].getBoundingClientRect().left+box('.pinItem').width/2-box('#pinned').left-box('#pinned').width/2)<1.1");
        await js("rightClick(all('.pinItem')[3])");
        await wait("menuItem('取消置顶')");
        await js("menuItem('取消置顶').click()");
        await wait("all('.pinItem').length===3");
        w.SetLogicalSize(1040,525);
        await wait("innerHeight<530&&pane.scrollHeight>innerHeight+180");
        await Task.Delay(300);
        await js("pane.scrollTop=144");
        await wait("Math.abs(pane.scrollTop-144)<2");
        await js("window.place=[...all('.msg')].find(x=>x.getBoundingClientRect().bottom>box('#upper').bottom+1);window.placeY=place.getBoundingClientRect().top;window.placeId=place.id");
        await js("typeIn(draft,'未发送的草稿 A');one('.pinItem').click()");
        await wait("one('#state .peer')?.innerText==='子宁'&&all('.msg').length===1&&draft.value===''");
        await check("one('.bodyText').innerText.includes('接你')&&one('.regularItem .threadPreview b')&&one('[data-thread=\"0\"] .threadPreview').innerText.includes('未发送的草稿 A')");
        await js("typeIn(draft,'未发送的草稿 B');one('[data-thread=\"0\"]').click()");
        await wait("one('#state .peer')?.innerText==='小岛'&&draft.value==='未发送的草稿 A'&&all('.msg').length===12");
        await wait("$(placeId)&&Math.abs($(placeId).getBoundingClientRect().top-placeY)<2");
        int sameRevision=w.Revision;
        await js("one('[data-thread=\"0\"]').click()");
        await Task.Delay(90);
        if(sameRevision!=w.Revision)throw new Exception("重复点按同一会话造成页面重建");
        await check("Math.abs($(placeId).getBoundingClientRect().top-placeY)<2");
        await js("pref('sidebar',375)");
        await wait("box('#sidebar').width>370&&Math.abs($(placeId).getBoundingClientRect().top-placeY)<2");
        await js("pref('sidebar',302);pressKey(draft,'s',{ctrlKey:true,shiftKey:true})");
        await wait("document.documentElement.dataset.side==='none'");
        await js("pressKey(draft,'s',{ctrlKey:true,shiftKey:true})");
        await wait("document.documentElement.dataset.side==='full'&&box('#sidebar').width<305");
        w.SetLogicalSize(1040,812);
        await wait("innerHeight>800");
        await js("typeIn(one('#sidebarSearch'),'北山街')");
        await wait("one('.globalHits button mark')?.textContent==='北山街'");
        await js("one('.globalHits button').click()");
        await wait("one('.msg.flash')&&one('#sidebarSearch').value===''");
        await js("toBottom();typeIn(draft,'');$('newMessage').click()");
        await wait("one('#recipient')&&one('#auxPanel')");
        await check("$('recipient').placeholder===''&&!one('.threadItem[title],.tools [title]')");
        await js("typeIn($('recipient'),'许宁')");
        await wait("one('#r0 img')?.naturalWidth===1");
        await js("typeIn($('recipient'),'10086')");
        await wait("$('r0')?.querySelector('small')?.textContent==='10086'&&$('r1')?.textContent==='10086900'");
        await js("pressKey($('recipient'),'ArrowDown')");
        await wait("$('recipient').getAttribute('aria-activedescendant')==='r1'");
        await js("typeIn($('recipient'),'138 0000 0141')");
        await wait("$('r0')?.querySelector('small')?.textContent==='+8613800000141'&&one('#r1')===null");
        await js("typeIn($('recipient'),'139 0000 0022')");
        await wait("one('#r0').innerText.includes('13900000022')");
        await capture("ilink-new");
        await js("one('#r0').click()");
        await wait("one('#state .peer')?.textContent==='13900000022'&&!one('#auxPanel')&&draft.value===''");
        await js("typeIn(draft,'独立会话测试');$('send').click()");
        await wait("$('accept')");
        await check("$('confirmNumber').innerText.includes('13900000022')");
        await js("$('accept').click()");
        await wait("one('.receipt [aria-label=\"已交给 iPhone\"]')&&!$('confirm')");
        if(sim.Sent!=1||sim.Recipient!="13900000022"||sim.Last!="独立会话测试")throw new Exception("错误的模拟信封");
        await js("one('[data-thread=\"0\"]').click();pref('theme','light')");
        await wait("all('.msg').length===12&&!document.documentElement.classList.contains('dark')");
        await js("$('more').click()");
        await wait("$('settings')");
        await js("$('settings').click()");
        await wait("$('general')&&$('syncRead')&&$('chooseDevice')");
        await check("!$('transport')&&!$('connection')&&$('route').textContent==='已连接'&&$('autoStart')&&$('quit').textContent.includes('iLink')");
        await capture("ilink-general");
        await js("pickOption('sections','通知')");
        await wait("all('.appRule').length===12 && $('preview')");
        await check("sameInsets('#notifications .settingGroup','.appRules')&&$('forward')&&$('notify')&&$('startPanel')");
        await capture("ilink-notifications");
        await js("one('.panelContent').scrollTop=one('.panelContent').scrollHeight");
        await wait("one('.panelContent.hasScroll')");
        await capture("ilink-apps");
        await js("window.app0=one('.appRule').dataset.app;one('.appRule [role=switch],.appRule input').click()");
        await wait("one('.appRule [role=switch]')?.getAttribute('aria-checked')==='false'||one('.appRule input')?.checked===false");
        await check("!one('.recentLink') && feedLengths.every(n=>n===0)");
        await js("$('dismiss').click()");
        await wait("!$('panel')");
        await js("$('state').click()");
        await wait("one('.threadDetails')");
        await check("$('pinConversation')&&$('muteConversation')&&all('.detailRow [role=switch],.detailRow input[type=checkbox]:not([role])').length>=2");
        await capture("ilink-details");
        await js("one('#auxPanel .auxClose').click()");
        await wait("!$('auxPanel')");
        w.SetLogicalSize(708,800);
        await wait("document.documentElement.dataset.side==='rail'&&box('#sidebar').width<120");
        await check("okBounds() && aligned() && !one('.threadPreview').getClientRects().length");
        await check("all('.threadItem').every(x=>Math.abs(x.getBoundingClientRect().height-91)<1)");
        await capture("ilink-rail");
        await js("pref('sidebar',355)");
        w.SetLogicalSize(519,748);
        await wait("innerWidth<521&&document.documentElement.dataset.side==='rail'&&box('#sidebar').width===101");
        await check("!$('showSidebar')&&centered('.face')&&box('#upper').left===box('#sidebar').right&&okBounds()");
        await capture("ilink-narrow");
        await js("$('more').click()");
        await wait("menuItem('隐藏边栏')");
        await js("$('toggleSidebar').click()");
        await wait("document.documentElement.dataset.side==='none'&&!one('[role=menu]')");
        w.SetLogicalSize(950,748);
        await wait("innerWidth>940&&document.documentElement.dataset.side==='none'");
        w.SetLogicalSize(519,748);
        await wait("innerWidth<521&&document.documentElement.dataset.side==='none'");
        await js("$('more').click()");
        await wait("menuItem('显示边栏')");
        await js("$('toggleSidebar').click()");
        await wait("document.documentElement.dataset.side==='rail'&&!one('[role=menu]')");
        await js("pressKey(draft,'f',{ctrlKey:true,shiftKey:true})");
        await wait("document.documentElement.dataset.side==='cover'&&box('#sidebar').width===innerWidth&&document.activeElement===$('sidebarSearch')");
        await check("box('#composeList').left>box('.windowButtons').right&&box('#composeList').right<box('#filters').left");
        await check("!one('.sideDone,.railExpand')&&box('.pinItem').width-box('.pinItem .portrait').width<=29&&box('#pinned').width<=316.1");
        await capture("ilink-list");
        await js("one('.pinItem').click()");
        await wait("document.documentElement.dataset.side==='rail'&&draft.value==='未发送的草稿 B'");
        w.SetLogicalSize(360,445);
        // 同时验证三个区域在不同缩放比例下的逻辑宽度。
        await js("window.minimumChat=()=>['#upper','footer','main'].every(q=>Math.abs(box(q).width-360)*devicePixelRatio<=1)");
        await wait("innerWidth<470&&innerHeight<=446");
        await check("innerWidth===461&&minimumChat()");
        Console.WriteLine("MINIMUM RAIL "+w.Bounds.Width+" "+await js("[innerWidth,box('#sidebar').width,box('#upper').width,box('main').width,devicePixelRatio]"));
        await capture("ilink-small");
        await check("okBounds()&&aligned()&&centered('.face')&&centered('#state')&&box('#more').right<=innerWidth&&box('#sidebar').width===101&&box('#upper').left===101");
        await check("box('#newMessage').right<box('.face').left&&box('.face').right<box('.tools').left&&box('.threadItem').width>0");
        await js("pressKey(draft,'s',{ctrlKey:true,shiftKey:true})");
        await wait("document.documentElement.dataset.side==='none'&&box('#upper').left===0");
        w.SetLogicalSize(320,445);
        await wait("innerWidth===360&&minimumChat()");
        Console.WriteLine("MINIMUM HIDDEN "+await js("[innerWidth,box('#sidebar').width,box('#upper').width,devicePixelRatio]"));
        await js("pressKey(draft,'s',{ctrlKey:true,shiftKey:true})");
        await wait("document.documentElement.dataset.side==='rail'&&box('#upper').left===101&&innerWidth===461");
        await check("minimumChat()&&draft.value==='未发送的草稿 B'");
        await check("okBounds()&&aligned()&&centered('.face')");
        w.SetLogicalSize(1030,760);
        await wait("document.documentElement.dataset.side==='full'&&box('#sidebar').width===355");
        await js("pref('sidebar',101)");
        await wait("document.documentElement.dataset.side==='rail'");
        await check("!one('.railExpand,.sideDone')");
        await js("one('.splitHandle').dispatchEvent(new MouseEvent('dblclick',{bubbles:true}))");
        await wait("document.documentElement.dataset.side==='full'");
        await js("one('#filters').click()");
        await wait("menuItem('未读信息')");
        await js("menuItem('未读信息').click()");
        await wait("all('.threadItem').length===2");
        await js("one('.activeFilter').click()");
        await wait("all('.threadItem').length===13");
        await js("one('[data-thread=\"0\"]').click()");
        await wait("one('#state .peer').textContent==='小岛'");
        await check("draft.value===''&&all('.msg').length===12&&all('.threadItem').length===13");
        if(book.Store(first).Draft!="未发送的草稿 B"||book.Store(0).Draft!="")throw new Exception("会话草稿串行");
        await js("$('newMessage').click()");
        await wait("one('#recipient')");
        await check("$('recipient').placeholder===''&&!one('.threadItem[title],.tools [title]')");
        await js("typeIn($('recipient'),'许宁')");
        await wait("one('#r0 img')?.naturalWidth===1");
        await js("typeIn($('recipient'),'10086')");
        await wait("one('#r0 small')?.textContent==='10086'");
        await js("pressKey($('recipient'),'Enter')");
        await wait("!$('auxPanel')&&one('#state .peer')?.textContent==='中国移动'");
        if(book.Active?.Number!="10086"||sim.Sent!=1)throw new Exception("收件人或提交次数错误");

        // 通知与开始菜单通过相同的入口恢复窗口。即使草稿尚未到达延迟写入时间也要保留。
        int from=book.ActiveId;
        await js("typeIn(draft,'通过通知切换前的草稿')");
        w.Route(first);
        await wait("one('#state .peer')?.textContent==='子宁'&&draft.value==='未发送的草稿 B'");
        if(book.Store(from).Draft!="通过通知切换前的草稿")throw new Exception("通知跳转丢失草稿");
        await js("pressKey(draft,'PageDown',{ctrlKey:true})");
        await wait("one('#state .peer')?.textContent==='阿远'&&draft.value===''");
        await js("pressKey(draft,'PageUp',{ctrlKey:true})");
        await wait("one('#state .peer')?.textContent==='子宁'&&draft.value==='未发送的草稿 B'");
        w.Route(0);
        await wait("one('#state .peer')?.textContent==='小岛'&&all('.msg').length===12");
        w.SetLogicalSize(932,518);
        await wait("innerHeight<522&&pane.scrollHeight>innerHeight+180");
        await Task.Delay(220);
        await js("pane.scrollTop=65;typeIn(draft,'原地打开最新')");
        await wait("Math.abs(pane.scrollTop-65)<2");
        w.Route(0);
        await wait("Math.abs(pane.scrollHeight-pane.clientHeight-pane.scrollTop)<2&&draft.value==='原地打开最新'");
        w.Route(-2);
        await wait("$('notifications')&&!$('auxPanel')&&feedLengths.at(-1)===0");
        w.ReceiveNotice(new(375,"test.example.other","课堂","作业","","此文字不应送至未打开的页面",now,4,true));
        await wait("all('.appRule').length===13");
        await check("feedLengths.at(-1)===0 && !document.body.innerText.includes('此文字不应')");
        if(sim.Sent!=1)throw new Exception("跳转意外触发发送");
        w.Route(0);
        await wait("!$('panel')&&draft.value==='原地打开最新'");
        await js("typeIn(draft,'关闭前最后一个字')");
        await w.FlushDraft();
        if(book.Store(0).Draft!="关闭前最后一个字")throw new Exception("系统关闭未及时写入最后编辑的草稿");
        w.Route(first);
        await wait("one('[data-thread=\"0\"] .threadPreview').innerText.includes('最后一个字')");
        w.SetLogicalSize(640,630);
        await wait("document.documentElement.dataset.side==='rail'&&draft.value==='未发送的草稿 B'");
        await js("pressKey(draft,'f',{ctrlKey:true,shiftKey:true})");
        await wait("document.documentElement.dataset.side==='cover'&&one('.pinItem.chosen')");
        for(int remaining=2;remaining>=1;remaining--)
        {
            await js("rightClick(all('.pinItem').at(-1))");
            await wait("menuItem('取消置顶')");
            await js("menuItem('取消置顶').click()");
            await wait("all('.pinItem').length==="+remaining);
        }
        await check("Math.abs(box('.pinItem.chosen').left+box('.pinItem').width/2-innerWidth/2)<1.1&&box('.pinItem').width-box('.pinItem .portrait').width<=29");
        await capture("ilink-pinned");
        await js("one('.pinItem.chosen').click()");
        await wait("document.documentElement.dataset.side==='rail'&&draft.value==='未发送的草稿 B'");
    }
}
