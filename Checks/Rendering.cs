using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using PokeDesk.Core;

namespace PokeDesk.Checks;
internal sealed class Sandbox : ITransport
{
    public string Via=>"bt";
    public bool Online=true;
    public int Sent;
    public string Last="",Recipient="";
    public readonly List<Observed> Seen=[];
    public Task<bool> SetReadAsync(Observed item,CancellationToken ct){Seen.Add(item);return Task.FromResult(true);}
    public string Outcome="submitted";
    public int Delay;
    public Action? Started;
    public IReadOnlyList<Observed> Inbox=Array.Empty<Observed>();
    public Func<CancellationToken,Task<Snapshot>>? DelayedRead;
    public Task<Snapshot> ReadAsync(CancellationToken ct) => DelayedRead?.Invoke(ct)??Task.FromResult(new Snapshot(Online?
        new LinkState("ready","蓝牙直连","iPhone 已连接，正在接收蓝牙消息通知。",true,"bt"):
        new LinkState("occupied","蓝牙通道被占用","请退出占用蓝牙消息通道的应用后重连。",false,"bt"),Inbox));
    public async Task<Result> SendAsync(string number,string body,CancellationToken ct)
    {
        Sent++;Last=body;Recipient=number;Started?.Invoke(); if(Delay>0) await Task.Delay(Delay,ct);
        return Outcome=="submitted" ? new Result("submitted","ok") : Outcome=="unknown" ? Result.Unknown : Result.No("测试未提交");
    }
    public ValueTask DisposeAsync()=>ValueTask.CompletedTask;
}

internal static partial class Program
{
    private static int Render()
    {
        int result=1;
        var thread=new Thread(()=>
        {
            try { result=RenderSta(); }
            catch(Exception e){Console.Error.WriteLine(e);result=1;}
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if(!thread.Join(160000))throw new TimeoutException("Window test timeout");
        return result;
    }
    private static int RenderSta()
    {
        DeskWindow.PrepareThread();
        bool noGpu=Environment.GetEnvironmentVariable("POKEDESK_CHECK_FALLBACK")=="1";
        if(noGpu)Environment.SetEnvironmentVariable("WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS","--disable-webgl");
        string root=Path.GetFullPath(noGpu?"../qa/fallback":"../qa");
        Directory.CreateDirectory(root);
        string scratch=Path.Combine(root,Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        using var data=new History(Path.Combine(scratch,"sample.db"));
        var sim=new Sandbox();
        data.SavePreferences(new Preferences{BoundDevice="sample",Theme="light",Width=514,Height=746});
        data.SaveContact("sample",new PokeDesk.Bluetooth.ContactCard("小岛"));
        long start=DateTimeOffset.Now.AddMinutes(-38).ToUnixTimeMilliseconds();
        var samples=new (int Seconds,bool Out,string Text)[]{
            (0,true,"这周的照片整理好了吗？"),
            (13,false,"整理好了，按日期和地点分了三个相册。"),
            (15,false,"西湖那组的光线最好，我把它排在了最前面。"),
            (1100,true,"周六想出去走走，帮我挑条轻松的路线。"),
            (1114,false,"可以从北山街出发，沿着湖边走到曲院风荷。全程约 3 公里，边走边拍差不多一个小时。"),
            (1117,false,"想顺路喝杯咖啡吗？"),
            (1200,true,"好，找家靠窗能看到湖的。"),
            (1211,false,"那就把咖啡放在行程最后，走累了正好休息。"),
            (1214,false,"我把路线和时间放在一起了。"),
            (1220,false,"周六上午\n09:30  北山街散步\n10:15  曲院风荷拍照\n11:00  湖边咖啡"),
            (1350,true,"不错，周五晚上提醒我带相机。"),
            (1361,false,"好，周五晚上 8 点提醒你。"),
        };
        bool wallpaper=Environment.GetEnvironmentVariable("ILINK_CHECK_WALLPAPER")=="1";
        if(wallpaper)
        {
            data.SetWallpaper(SampleWallpaper());
            samples[0]=(0,false,"test");
            samples[2]=(15,false,"e");
        }
        bool links=Environment.GetEnvironmentVariable("ILINK_CHECK_LINKS")=="1";
        if(links)
        {
            samples[6]=(1200,true,"邮箱 user@example.org 版本 1.2.3 文件 notes.txt Console.WriteLine ftp://example.org https://name@example.org/x");
            samples[7]=(1211,false,"请看（www.example.org:8080/wiki/A_(B)?v=2&lang=en#more），还有 http://example.net/a。");
            samples[8]=(1214,false,"测试网址：");
            samples[9]=(1220,false,"\U0001F517 view-link.cx/AbC123");
            samples[10]=(1350,true,"example.com/"+new string('x',180)+"?a=1&b=2");
            samples[11]=(1361,false,"访问example.com，或看 example.org。");
        }
        bool typeOnly=Environment.GetEnvironmentVariable("POKEDESK_CHECK_TYPE")=="1";
        if(typeOnly)samples=TypeSamples();
        long SampleTime(int i,int seconds)
        {
            if(!wallpaper)return start+1000L*seconds;
            int daysAgo=i<3?2:i<6?1:0;
            return new DateTimeOffset(DateTime.Today.AddDays(-daysAgo)).ToUnixTimeMilliseconds()+1000L*seconds;
        }
        data.Import(samples.Select((m,i)=>new Observed("demo","item"+i,SampleTime(i,m.Seconds),m.Out,m.Text)));
        bool trayStart=Environment.GetEnvironmentVariable("POKEDESK_CHECK_TRAY")=="1";
        using var launch=new Launch(existing:data,transport:()=>sim,profile:Path.Combine(root,"TestWindow"),startInTray:trayStart);
        var w=new DeskWindow(launch);
        int result=1;
        async Task RunChecks(){
            var errors=new List<string>();
            try
            {
                if(trayStart)
                {
                    bool created=false;
                    w.BrowserCreated+=_=>created=true;
                    var session=await launch.Ready;
                    for(int i=0;i<100&&!session.Connection.State.Ready;i++)await Task.Delay(40);
                    if(!session.Connection.State.Ready||created||IsWindowVisible(w.Handle))
                        throw new Exception("托盘启动未连接，或提前创建了聊天界面");
                    await CheckTrayResume(w,sim);
                    if(created||w.PageReady.Task.IsCompleted)throw new Exception("后台来信意外创建了浏览器");
                    w.Route(-4);
                    await w.PageReady.Task.WaitAsync(TimeSpan.FromSeconds(18));
                    for(int i=0;i<55;i++){
                        if(await w.View.ExecuteScriptAsync("!document.hidden && !!document.getElementById('recipient')")=="true")break;
                        await Task.Delay(80);
                    }
                    if(await w.View.ExecuteScriptAsync("!document.hidden && !!document.getElementById('recipient')")!="true"||sim.Sent!=0||sim.Seen.Count!=0)
                        throw new Exception("从托盘路由到新建信息失败或后台产生了回执");
                    await Task.Delay(250);
                    if(w.Connection.Book.Active?.Unread!=1||sim.Seen.Count!=0)
                        throw new Exception("托盘直接进入新建信息时误读了原会话");
                    await w.View.ExecuteScriptAsync("document.querySelector('#auxPanel .auxClose').click()");
                    for(int i=0;i<80&&(w.Connection.Book.Active?.Unread!=0||sim.Seen.Count==0);i++)await Task.Delay(40);
                    if(w.Connection.Book.Active?.Unread!=0||sim.Seen.Count!=1)
                        throw new Exception("返回聊天页面后没有清除本机未读或同步已读");
                    Console.WriteLine("TRAY START PASS");
                    result=0;return;
                }
                await w.PageReady.Task.WaitAsync(TimeSpan.FromSeconds(18));
                if(Environment.GetEnvironmentVariable("POKEDESK_CHECK_FRAME")=="1")
                {
                    await CheckFrameRestore(w);
                    Console.WriteLine("FRAME PASS");
                    result=0;return;
                }
                using var menuFace=DeskWindow.MenuTypeface(10);
                Console.WriteLine("TRAY FONT "+(menuFace?.Name??"system"));
                if(menuFace==null&&Environment.GetEnvironmentVariable("POKEDESK_CHECK_PINGFANG")=="1")
                    throw new Exception("托盘字体回退");
                var view=w.View;
                var exceptions=view.GetDevToolsProtocolEventReceiver("Runtime.exceptionThrown");
                exceptions.DevToolsProtocolEventReceived+=(_,x)=>errors.Add(x.ParameterObjectAsJson[..Math.Min(480,x.ParameterObjectAsJson.Length)]);
                await view.CallDevToolsProtocolMethodAsync("Runtime.enable","{}");
                async Task<string> Js(string cmd)=>await view.ExecuteScriptAsync(cmd);
                async Task Wait(string query)
                {
                    for(int i=0;i<85;i++) {if(await Js("Boolean("+query+")")=="true")return;await Task.Delay(70);}
                    throw new Exception("Condition failed: "+query+" "+await Js("JSON.stringify([document.readyState,document.title,document.body.innerText.slice(0,160)])"));
                }
                async Task AssertJs(string test)
                {
                    if(await Js("Boolean("+test+")")!="true")throw new Exception("Assertion failed: "+test);
                    Console.WriteLine("OK "+test);
                }
                // 检查引擎实际取字的字体。CSS 声明包含苹方时，系统仍可能发生字体回退。
                await view.CallDevToolsProtocolMethodAsync("DOM.enable","{}");
                await view.CallDevToolsProtocolMethodAsync("CSS.enable","{}");
                async Task CheckFont(string selector,bool han=true,bool latin=false,bool display=false)
                {
                    async Task<JsonElement> Dev(string method,object args)
                    {
                        var raw=await view.CallDevToolsProtocolMethodAsync(method,JsonSerializer.Serialize(args));
                        using var json=JsonDocument.Parse(raw);
                        return json.RootElement.Clone();
                    }
                    var rootId=(await Dev("DOM.getDocument",new {depth=selector is "#draft" or "#query"?-1:0,pierce=selector is "#draft" or "#query"})).GetProperty("root").GetProperty("nodeId").GetInt32();
                    var id=(await Dev("DOM.querySelector",new {nodeId=rootId,selector})).GetProperty("nodeId").GetInt32();
                    var fonts=(await Dev("CSS.getPlatformFontsForNode",new {nodeId=id})).GetProperty("fonts").EnumerateArray().ToArray();
                    if(fonts.Length==0 && (selector=="#draft"||selector=="#query"))
                    {
                        // textarea 的字形位于浏览器的内部编辑节点。
                        static IEnumerable<int> Children(JsonElement n)
                        {
                            if(n.GetProperty("nodeType").GetInt32()==1 && n.TryGetProperty("nodeId",out var v) && v.GetInt32()>0)yield return v.GetInt32();
                            foreach(var key in new[]{"children","shadowRoots"})
                                if(n.TryGetProperty(key,out var kids))foreach(var k in kids.EnumerateArray())
                                    foreach(var child in Children(k))yield return child;
                        }
                        var tree=(await Dev("DOM.describeNode",new {nodeId=id,depth=-1,pierce=true})).GetProperty("node");
                        foreach(var child in Children(tree).Where(n=>n!=id))
                        {
                            fonts=(await Dev("CSS.getPlatformFontsForNode",new {nodeId=child})).GetProperty("fonts").EnumerateArray().ToArray();
                            if(fonts.Length>0)break;
                        }
                    }
                    string[] names=fonts.Select(x=>x.GetProperty("familyName").GetString()+" "+x.GetProperty("postScriptName").GetString()+" x"+x.GetProperty("glyphCount").GetInt32()).ToArray();
                    Console.WriteLine("FONT "+selector+" "+string.Join(", ",names));
                    if(han && Environment.GetEnvironmentVariable("POKEDESK_CHECK_PINGFANG")=="1"
                        && !names.Any(n=>n.Contains("PingFang",StringComparison.OrdinalIgnoreCase)||n.Contains("苹方")))
                        throw new Exception("指定节点没有使用苹方 "+selector);
                    if(Environment.GetEnvironmentVariable("POKEDESK_CHECK_APPLE_FONTS")=="1")
                    {
                        if(han&&!names.Any(n=>n.Replace("-","").Contains("PingFangUISC")))throw new Exception("没有使用苹方 UI "+selector);
                        if(selector=="#typeTest" && !latin && names.Any(n=>!n.Replace("-","").Contains("PingFangUISC")))
                            throw new Exception("生僻字使用了不同的回退字体");
                        string sf=(display?"SFProDisplay-":"SFProText-")+(selector is "#typeTest" or "#draft" or "#fontPreview span"?"Regular":"");
                        if(latin&&!names.Any(n=>n.Contains(sf)))throw new Exception("没有使用对应 SF Pro 字面 "+selector);
                    }
                }
                async Task Capture(string name)
                {
                    await Task.Delay(450);
                    using var image=File.Create(Path.Combine(root,name+".png"));
                    // 只获取 WebView2 客户区。外框的最终合成由 Windows 负责。
                    await view.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,image);
                    Console.WriteLine(name+" "+await Js("JSON.stringify([innerWidth,innerHeight,document.querySelectorAll('.msg').length,pane.scrollHeight-pane.scrollTop-pane.clientHeight,document.body.scrollWidth])"));
                }
                await Js("""
                    window.$=id=>document.getElementById(id);
                    window.one=q=>document.querySelector(q);
                    window.all=q=>[...document.querySelectorAll(q)];
                    window.box=sel=>one(sel).getBoundingClientRect();
                    window.centered=sel=>Math.abs(box(sel).left+box(sel).width/2-(box('#upper').left+innerWidth)/2)<1;
                    window.aligned=()=>Math.abs(box('.composeTools').bottom-box('#composer').bottom)<1
                      && Math.abs(box('.composeTools').height-40)<1 && Math.abs(box('#composer').left-box('.composeTools').right-12)<1;
                    window.sendAligned=()=>box('#send').width===38&&box('#send').height===28
                      && Math.abs(box('#composer').right-box('#send').right-6)<.5
                      && Math.abs(box('#composer').bottom-box('#send').bottom-6)<.5
                      && Math.abs(box('#send .symbol').left+box('#send .symbol').width/2-box('#send').left-19)<1
                      && Math.abs(box('#send .symbol').top+box('#send .symbol').height/2-box('#send').top-14)<1;
                    window.pane=document.scrollingElement;
                    window.draft=$('draft');
                    window.toBottom=()=>pane.scrollTop=pane.scrollHeight;
                    window.typeIn=(el,value)=>{
                      Object.getOwnPropertyDescriptor(Object.getPrototypeOf(el),'value').set.call(el,value);
                      el.dispatchEvent(new InputEvent('input',{inputType:'insertText',data:value,bubbles:true,composed:true}));
                    };
                    window.pressKey=(el,key,flags={})=>el.dispatchEvent(new KeyboardEvent('keydown',{key,code:key,bubbles:true,cancelable:true,...flags}));
                    window.action=(el)=>el?.click();
                    window.pickOption=(group,label)=>all('#'+group+' [role=radio]').find(e=>e.innerText===label)?.click();
                    window.pref=(key,value)=>chrome.webview.postMessage({type:'prefs',key,value});
                    window.screenReady=()=>!!one('#stateText[data-ready=true]');
                    window.okBounds=()=>document.body.scrollWidth===innerWidth&&pane.scrollWidth===pane.clientWidth
                      && Math.abs($('upper').getBoundingClientRect().top)<1
                      && Math.abs(one('footer').getBoundingClientRect().bottom-innerHeight)<1 && Math.abs(window.scrollY-pane.scrollTop)<1;
                    window.sameInsets=(...selectors)=>selectors.every(sel=>{
                      const r=box(sel),p=box('#panel');
                      return Math.abs(r.left-p.left-16)<1 && Math.abs(p.right-r.right-16)<1;
                    });
                    window.menuItem=txt=>all('[role=menuitem]').find(e=>e.textContent.trim()===txt);
                    // 鼠标经过或焦点返回时 Select 会保留隐藏列表，以便键盘选项检索。
                    window.pickersClosed=()=>!one('.pickerButton[aria-expanded=true]') &&
                      all('.pickerMenu').every(m=>!m.hasAttribute('data-ending-style')&&!m.getClientRects().length);
                    window.rightClick=(el)=>{let r=el.getBoundingClientRect();el.dispatchEvent(new PointerEvent('contextmenu',
                      {button:2,buttons:2,bubbles:true,clientX:r.x+10,clientY:r.y+9,pointerType:'mouse',cancelable:true}))};
                    """);
                await Wait("all('.msg').length===12 && screenReady() && draft");
                await Wait("one('#state .peer')?.innerText==='小岛'");
                if(links)
                {
                    await AssertJs("!one('#m7 a') && all('#rows a').length===6");
                    await AssertJs("all('#m8 a').map(a=>a.href).join(' ')==='https://www.example.org:8080/wiki/A_(B)?v=2&lang=en#more http://example.net/a'");
                    await AssertJs("one('#m10 a').textContent==='view-link.cx/AbC123' && one('#m10 a').href==='https://view-link.cx/AbC123'");
                    await AssertJs("getComputedStyle(one('#m10 a')).textDecorationLine==='underline' && !one('#m10 a').draggable");
                    await AssertJs("one('#m11 a').getClientRects().length>1 && one('#m11 a').href.endsWith('?a=1&b=2') && okBounds()");
                    await AssertJs("one('#m12 .bodyText').textContent==='访问example.com，或看 example.org。'");
                    List<string> opened=[];
                    view.WebMessageReceived+=(_,e)=>{
                        using var msg=JsonDocument.Parse(e.WebMessageAsJson);
                        if(msg.RootElement.GetProperty("type").GetString()=="link")
                            opened.Add(msg.RootElement.GetProperty("value").GetString()!);
                    };
                    await Js("toBottom();window.link=one('#m10 a');getSelection().selectAllChildren(link);link.dispatchEvent(new MouseEvent('click',{bubbles:true,cancelable:true,detail:1}))");
                    await AssertJs("String(getSelection())==='view-link.cx/AbC123'");
                    await Js("getSelection().removeAllRanges();link.click();$('find').click()");
                    await Wait("$('query')");
                    await Js("typeIn($('query'),'AbC123')");
                    await Wait("one('#rows a mark')");
                    await Js("one('#rows a mark').click()");
                    for(int i=0;opened.Count<2&&i<40;i++)await Task.Delay(15);
                    await AssertJs("$('query') && one('#rows a mark') && all('.msg').length===1");
                    if(!opened.SequenceEqual(new[]{"https://view-link.cx/AbC123","https://view-link.cx/AbC123"})||errors.Count>0)
                        throw new Exception("链接点击、选择或搜索操作异常 "+string.Join(" ",opened));
                    Console.WriteLine("LINKS PASS");
                    result=0;return;
                }
                if(wallpaper)
                {
                    await Wait("$('chatWallpaper')?.naturalWidth===2560");
                    await AssertJs("box('#chatWallpaper').left===box('#upper').left && getComputedStyle($('chatWallpaper')).objectFit==='cover'");
                    await AssertJs("one('#wallpaperLayer > .composeEdge') && getComputedStyle($('wallpaperLayer')).zIndex==='-1' && all('.composeEdge > i').length===3");
                    await AssertJs("all('.composeEdge > i').every(n=>getComputedStyle(n).backdropFilter.startsWith('blur(')) && box('.composeEdge').bottom===innerHeight && !one('#rows .composeEdge')");
                    await AssertJs("all('.msg:not(.self) .bubble').every(n=>getComputedStyle(n,'::before').backdropFilter.includes('blur(') && getComputedStyle(n).color==='rgb(255, 255, 255)')");
                    await AssertJs("all('.msg.end:not(.self) .bubble').every(n=>getComputedStyle(n,'::before').maskImage.includes('url(') && getComputedStyle(n,'::after').content==='none')");
                    await AssertJs("one('.self .bubble') && getComputedStyle(one('.self .bubble')).backgroundImage.includes('linear-gradient')");
                    await AssertJs("all('.stamp>span').map(n=>n.innerText).join(',').match(/^星期[日一二三四五六],昨天,今天$/) && getComputedStyle(one('.stamp')).backgroundColor==='rgba(0, 0, 0, 0)'");
                    await Js("window.scheme=selector=>getComputedStyle(one(selector)).colorScheme;window.chatDark=()=>['main','#upper','footer'].every(s=>scheme(s)==='dark')");
                    await AssertJs("chatDark() && scheme('#sidebar')==='light' && !pane.classList.contains('dark') && getComputedStyle($('chatWallpaper')).opacity==='1'");
                    await Wait("['#composer','#state','.tools','.composeTools'].every(s=>one(s).dataset.glassTone==='dark')");
                    await Capture("ilink-wallpaper");
                    await Js("$('find').click()");
                    await Wait("$('query') && scheme('#query')==='dark' && one('.searchGlass').dataset.glassTone==='dark'");
                    await Js("$('cancelSearch').click()");
                    await Wait("!$('query')");
                    await Js("$('more').click()");
                    await Wait("one('.toolMenu')?.dataset.glassTone==='dark'");
                    await Js("pressKey(one('.toolMenu'),'Escape')");
                    await Wait("!one('.toolMenu')");
                    await Js("pref('sidebarHidden',true);pref('theme','dark');pane.scrollTop=0");
                    await Wait("pane.classList.contains('dark')&&chatDark()&&box('#chatWallpaper').left===0");
                    await AssertJs("box('#chatWallpaper').top===0&&box('#chatWallpaper').height===innerHeight");
                    await Capture("ilink-wallpaper-dark");
                    await Js("pref('reduceGlass',true)");
                    await Wait("pane.classList.contains('opaque')&&!one('.composeEdge')&&getComputedStyle(one('.msg:not(.self) .bubble'),'::before').content==='none'");
                    await Js("pref('reduceGlass',false)");
                    await Wait("one('.composeEdge')");
                    await Js("pref('theme','light');pref('sidebarHidden',false)");
                    await Wait("chatDark() && scheme('#sidebar')==='light' && box('#chatWallpaper').left>0");
                    await Js("pressKey(draft,',',{ctrlKey:true})");
                    await Wait("$('general')");
                    await Js("pickOption('sections','外观')");
                    await Wait("$('resetWallpaper')&&one('.wallpaperPreview img').naturalWidth===2560");
                    await AssertJs("sameInsets('#sections','.wallpaperGroup','.fontGroup') && one('.panelContent').scrollWidth===one('.panelContent').clientWidth");
                    await AssertJs("scheme('#panel')==='light' && chatDark() && getComputedStyle(one('.wallpaperPreview img')).opacity==='1' && !one('.wallpaperGroup [role=slider],.wallpaperGroup input[type=range]')");
                    await Capture("ilink-wallpaper-settings");
                    await Js("$('resetWallpaper').click()");
                    await Wait("!$('chatWallpaper')&&!$('resetWallpaper')&&$('chooseWallpaper')");
                    await AssertJs("!$('wallpaperLayer')&&!one('.composeEdge')&&getComputedStyle(one('.msg:not(.self) .bubble'),'::before').content==='none'");
                    await Wait("['main','#upper','footer','#sidebar','#panel'].every(s=>scheme(s)==='light') && $('composer').dataset.glassTone==='light'");
                    if(data.HasWallpaper()||errors.Count>0)throw new Exception("背景重置或渲染出错 "+string.Join("\n",errors.Take(3)));
                    Console.WriteLine("WALLPAPER PASS");
                    result=0;return;
                }
                if(Environment.GetEnvironmentVariable("ILINK_CHECK_PARKED")=="1")
                {
                    await CheckParked(w,sim,Js,Wait);
                    Console.WriteLine("PARKED PASS");
                    result=0;return;
                }
                if(Environment.GetEnvironmentVariable("POKEDESK_CHECK_READ")=="1")
                {
                    await CheckOpenConversation(w,sim,Js,Wait,AssertJs);
                    if(errors.Count>0)throw new Exception(string.Join("\n",errors.Take(4)));
                    Console.WriteLine("OPEN CONVERSATION PASS");
                    result=0;return;
                }
                if(Environment.GetEnvironmentVariable("POKEDESK_CHECK_ILINK")=="1")
                {
                    await CheckILink(w,sim,Js,Wait,AssertJs,Capture);
                    if(errors.Count>0)throw new Exception(string.Join("\n",errors.Take(4)));
                    Console.WriteLine("ILINK UI PASS");
                    result=0;return;
                }
                // 单会话像素取样以整个窗口为坐标系。带边栏的布局由 CheckILink 单独测量。
                await Js("pref('sidebarHidden',true)");
                await Wait("pane.dataset.side==='none'&&box('#upper').left===0");
                if(Environment.GetEnvironmentVariable("POKEDESK_CHECK_TAPBACK")=="1")
                {
                    await CheckTapbackUi(w,sim,Js,Wait,AssertJs,Capture);
                    if(errors.Count>0)throw new Exception(string.Join("\n",errors.Take(4)));
                    Console.WriteLine("TAPBACK UI PASS");
                    result=0;return;
                }
                if(Environment.GetEnvironmentVariable("POKEDESK_CHECK_SHEET")=="1")
                {
                    await CheckSheetEdges(w,view,Js,Wait,AssertJs,Capture);
                    if(errors.Count>0)throw new Exception(string.Join("\n",errors.Take(4)));
                    Console.WriteLine("SHEET PASS");
                    result=0;return;
                }
                if(Environment.GetEnvironmentVariable("POKEDESK_CHECK_CHAT")=="1")
                {
                    await CheckEditing(view,Js,Wait,AssertJs,Capture);
                    if(!noGpu)await CheckChatText(w,view,Js,Wait,AssertJs,Capture);
                    if(errors.Count>0)throw new Exception(string.Join("\n",errors.Take(4)));
                    Console.WriteLine("CHAT PASS");
                    result=0;return;
                }
                if(Environment.GetEnvironmentVariable("POKEDESK_CHECK_PICKER")=="1")
                {
                    await CheckPickerPress(view,Js,Wait,AssertJs,Capture);
                    if(errors.Count>0)throw new Exception(string.Join("\n",errors.Take(4)));
                    result=0;return;
                }
                if(Environment.GetEnvironmentVariable("POKEDESK_CHECK_SEARCH_MODAL")=="1")
                {
                    await CheckSearchModal(w,view,Js,Wait,AssertJs,Capture,false);
                    await Js("pref('theme','dark')");
                    await Wait("document.documentElement.classList.contains('dark')");
                    await CheckSearchModal(w,view,Js,Wait,AssertJs,Capture,true);
                    if(errors.Count>0)throw new Exception(string.Join("\n",errors.Take(4)));
                    Console.WriteLine("SEARCH MODAL PASS");
                    result=0;return;
                }
                if(Environment.GetEnvironmentVariable("POKEDESK_CHECK_TOOLBAR")=="1")
                {
                    await Capture("toolbar");
                    await CheckToolbar(view,Js,Wait,AssertJs,Capture,false);
                    if(errors.Count>0)throw new Exception(string.Join("\n",errors.Take(4)));
                    result=0;return;
                }
                if(typeOnly)
                {
                    await CheckTypography(Js,Wait,AssertJs,CheckFont,Capture);
                    if(errors.Count>0)throw new Exception(string.Join("\n",errors.Take(4)));
                    Console.WriteLine("TYPE PASS");
                    result=0;return;
                }
                await Js("toBottom()");
                await Capture("light");
                await AssertJs("CSS.supports('corner-shape','superellipse(1.321928)') && getComputedStyle(one('#m10 .bubble')).cornerShape.startsWith('superellipse') && getComputedStyle(one('.face .portrait')).cornerShape==='round'");
                await AssertJs("['.tools','#state','.composeTools','#composer','#m12 .bubble'].every(s=>getComputedStyle(one(s)).cornerShape==='round')");
                await Js("""
                    window.bubbleProfile=el=>{
                      const css=getComputedStyle(el),em=parseFloat(css.fontSize),rect=el.getBoundingClientRect();
                      const radius=parseFloat(css.borderTopLeftRadius),single=rect.height/em<3;
                      if(single)return css.cornerShape==='round' && radius>=rect.height/2;
                      return Math.abs(radius/em-1.65)<.001 && Math.abs(2**parseFloat(css.cornerShape.split('(')[1])-2.6)<.001;
                    };
                    """);
                await AssertJs("all('.bubble').every(bubbleProfile)");
                await AssertJs("all('.windowButtons button').every((b,i)=>{const r=b.getBoundingClientRect(),c=getComputedStyle(b,'::before');return c.width==='15px' && c.height==='15px' && c.cornerShape==='round' && r.left+r.width/2===28+i*25 && r.top+r.height/2===28})");
                await AssertJs("all('.bubble').every(b=>{const s=getComputedStyle(b),em=parseFloat(s.fontSize);return parseFloat(s.paddingLeft)===em && parseFloat(s.paddingRight)===em && Math.abs(parseFloat(s.paddingTop)+parseFloat(s.paddingBottom)-1.44*em)<.05 && Math.abs(parseFloat(s.lineHeight)-1.23*em)<.05})");
                await AssertJs("all('.face .portrait').every(p=>{const s=getComputedStyle(p);return s.borderTopWidth==='0px' && s.boxShadow!=='none' && !s.boxShadow.includes('inset') && getComputedStyle(p,'::after').content==='none'})");
                if(!noGpu)await CheckProfile(Js,AssertJs,false);
                await CheckFont("#state .peer");
                await CheckFont("#m12 .bodyText",true,true);
                await CheckFont("#m10 .bodyText",true,true);
                await AssertJs("getComputedStyle(one('#m12 .bodyText')).fontWeight===(pane.dataset.han==='ui'?'435':'500') && pane.dataset.glassTempo==='quick'");
                await AssertJs("all('.resizeEdges i').length===8 && document.documentElement===pane");
                await CheckTitle(w,view,Js);
                await AssertJs("one('#m5 .bodyText').textContent.includes('约 3 公里，') && all('#m5 .keepWord').some(e=>e.textContent==='3 公里'&&e.getClientRects().length===1)");
                await AssertJs("all('#m10 .keepWord').some(e=>e.textContent==='09:30') && all('#m12 .keepWord').at(-1).textContent.endsWith('提醒你')");
                CheckWindowInsets(w);
                int pixelWidth=int.Parse(await Js("Math.round(innerWidth*devicePixelRatio)"));
                int pixelHeight=int.Parse(await Js("Math.round(innerHeight*devicePixelRatio)"));
                if(Math.Abs(pixelWidth-w.Bounds.Width)>1||Math.Abs(pixelHeight-w.Bounds.Height)>1)
                    throw new Exception("WebView2 没有铺满原生窗口");
                await CheckFont(".stamp",true,true);
                await AssertJs("centered('#state') && centered('.face') && box('.face').top>=10 && box('.face').bottom-box('#state').top>=4");
                await AssertJs("document.elementFromPoint(innerWidth/2,box('.face').bottom-2)?.closest('.face') && !one('.msg .portrait')");
                await AssertJs("aligned() && box('#composer').height<=41 && !$('send').getClientRects().length");
                await AssertJs("!one('.bubble [data-glass-host]') && !one('#composer [data-glass-host]') && !one('#dot')");
                await AssertJs("box('#close').x<box('#min').x && box('#min').x<box('#max').x && box('#find').x>innerWidth/2");
                await Js("typeIn(draft,'发送按钮')");
                await Wait("!$('send').disabled && box('#send').height>0");
                await Capture("send");
                await AssertJs("aligned() && sendAligned() && box('#composer').height===40");
                await CheckFont("#draft");
                await Js("typeIn(draft,'多行\\n大输入框')");
                await Capture("send-multi");
                await AssertJs("aligned() && sendAligned() && box('#composer').height>55 && box('#composer').height<62");
                await AssertJs("getComputedStyle($('send')).cornerShape==='round' && getComputedStyle($('composer')).cornerShape.startsWith('superellipse')");
                await Js("typeIn(draft,'')");
                w.SetLogicalSize(398,852);
                await Wait("Math.abs(innerWidth-398)<2 && innerHeight>=840");
                await Js("toBottom()");
                await Capture("phone");
                await AssertJs("all('.bubble').every(bubbleProfile) && !one('#m4 .bubble').hasAttribute('data-one-line')");
                await AssertJs("getComputedStyle(draft).overflowY==='hidden' && box('#m12 .bubble').left>=15");
                await Js("""
                    window.gradientTarget=one('#m2 .bodyText');
                    window.placeInTitle=y=>{pane.scrollTop+=gradientTarget.getBoundingClientRect().top-y};
                    """);
                await AssertJs("aligned() && centered('#state') && !one('.msg .portrait') && okBounds()");
                // 让同一行字在三个高度经过标题区，测量实窗截图里相同字形的局部对比度。
                w.SetLogicalSize(height:622);
                // 等 WebView2 收到 resize 并完成应用的底部锚定，再设置测量位置。
                await Wait("innerHeight<=623 && pane.scrollHeight-pane.clientHeight>210 && Math.abs(pane.scrollHeight-pane.scrollTop-pane.clientHeight)<2");
                var contrasts=new List<double>();
                foreach(var y in new[]{106,50,9})
                {
                    await Js($"placeInTitle({y})");
                    await Wait($"Math.abs(gradientTarget.getBoundingClientRect().top-{y})<1");
                    await Capture("edge-"+y);
                    var raw=new System.Windows.Media.Imaging.BitmapImage();
                    raw.BeginInit();raw.CacheOption=System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                    raw.UriSource=new Uri(Path.Combine(root,"edge-"+y+".png"));raw.EndInit();
                    var gray=new System.Windows.Media.Imaging.FormatConvertedBitmap(raw,System.Windows.Media.PixelFormats.Gray8,null,0);
                    double scale=(double)gray.PixelWidth/int.Parse(await Js("innerWidth"));
                    // 取样区避开红绿灯和中间的名片。
                    int width=(int)(26*scale),height=(int)(19*scale);
                    var pixels=new byte[width*height];
                    gray.CopyPixels(new Int32Rect((int)(134*scale),(int)((y+1)*scale),width,height),pixels,width,0);
                    double average=pixels.Average(b=>(double)b);
                    contrasts.Add(Math.Sqrt(pixels.Average(b=>Math.Pow(b-average,2))));
                }
                Console.WriteLine("EDGE "+string.Join(" > ",contrasts.Select(c=>c.ToString("F2"))));
                if(contrasts[0]<25 || contrasts[0]<contrasts[1]*1.25 || contrasts[1]<contrasts[2]*1.12)
                    throw new Exception("Progressive blur pixel test failed");
                // 用密集的原文同时经过加号和撰写栏，核对前景与玻璃底下的字。
                await Js("pane.scrollTop+=box('#m10 .bodyText').top+17-box('#draft').top");
                await Capture("overlap");
                await Js("typeIn(draft,'记得把这周的照片发给我。')");
                await Capture("overlap-typing");
                await Js("typeIn(draft,'')");
                if(!noGpu)await CheckOptics(Js,Wait,AssertJs,Capture);
                w.SetLogicalSize(1056,835);
                await Wait("innerWidth>=1000 && innerHeight>=820");
                await Js("toBottom()");
                await Capture("desktop");
                CheckWindowInsets(w);
                await AssertJs("aligned() && centered('#state') && okBounds() && !one('.msg .portrait,.sender')");
                await AssertJs("all('.msg:not(.self)').every(m=>Math.abs(m.getBoundingClientRect().left-m.querySelector('.bubble').getBoundingClientRect().left)<1)");
                w.SetLogicalSize(514,746);
                await Wait("Math.abs(innerWidth-514)<2 && Math.abs(innerHeight-746)<2");
                await Js("toBottom()");
                await Task.Delay(280);
                Console.WriteLine("HARDWARE "+await Js("JSON.stringify([!!document.createElement('canvas').getContext('webgl2'),all('[data-glass-ready]').length,all('canvas').map(c=>[c.width,c.height]),document.documentElement.className])"));
                if(noGpu)await AssertJs("!document.createElement('canvas').getContext('webgl2') && !one('[data-glass-ready]') && box('#state').width>0");
                else if(await Js("!!document.createElement('canvas').getContext('webgl2')")=="true")
                    await AssertJs("all('[data-glass-ready]').length>=4 && one('#composer>canvas') && one('#state>canvas')");
                await AssertJs("okBounds() && one('#composer').getBoundingClientRect().bottom<innerHeight");
                await AssertJs("one('#m12 .bubble').getBoundingClientRect().bottom < one('footer').getBoundingClientRect().top+2");
                await AssertJs("one('#state').getAttribute('aria-label').includes('小岛')&&draft.getAttribute('aria-label').includes('小岛') && draft.placeholder===''");
                await AssertJs("one('.face .portrait').innerText==='小' && !one('.face img')");
                await CheckTint(view,Js,false);
                if(!noGpu)await CheckModalGlass(Js,Wait,AssertJs);
                if(!noGpu)await CheckSearchModal(w,view,Js,Wait,AssertJs,Capture,false);
                await CheckToolbar(view,Js,Wait,AssertJs,Capture,!noGpu);
                await CheckPickerPress(view,Js,Wait,AssertJs,Capture);
                await Js("pressKey(draft,',',{ctrlKey:true})");
                await Wait("$('general')&&$('chooseDevice')");
                await Capture("settings");
                await AssertJs("!$('content').hasAttribute('data-glass-skip') && $('panel').hasAttribute('data-glass-skip')");
                await CheckFont("#route",true,true);
                await CheckFont("#chooseDevice .pickerValue",false,true);
                await AssertJs("!$('syncContact') && !$('contactSource') && !$('connectionDescription') && one('#dismiss[data-glass-host]')");
                await Js("window.sheetH=box('#panel').height");
                await AssertJs("sameInsets('#sections','.connectInfo','#general .settingGroup:last-of-type')");
                await AssertJs("Math.abs(box('#chooseDevice button').right-box('#refresh').right)<2 && all('.pickerArrows').length===1 && !$('transport')");
                if(!noGpu)await AssertJs("one('#dismiss[data-glass-ready]>canvas')");
                await AssertJs("Math.abs(box('#refresh').top+box('#refresh').height/2-box('.routeRow').top-box('.routeRow').height/2)<1");
                await AssertJs("!one('#refresh [data-glass-drop],#refresh svg') && $('refresh').innerText.trim()==='重新连接' && getComputedStyle($('refresh')).justifyContent==='center'");
                await AssertJs("(()=>{let r=document.createRange();r.selectNodeContents($('refresh'));const t=r.getBoundingClientRect(),b=box('#refresh');return Math.abs(t.x+t.width/2-b.x-b.width/2)<1.5})()");
                await ClickPicker(view,Js,"chooseDevice");
                await Wait("one('[role=option]') && one('[role=option]').innerText.includes('iPhone')");
                await Task.Delay(320);
                await AssertJs("Math.abs(box('#chooseDevice .pickerValue').top+box('#chooseDevice .pickerValue').height/2-box('.pickerItem[aria-selected=true]').top-14.5)<2");
                await ClickAt(view,Js,".pickerItem[aria-selected=true]");
                await Wait("pickersClosed()");
                w.DemoContact(new PokeDesk.Bluetooth.ContactCard("新名字","data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII="));
                await Js("chrome.webview.postMessage({type:'devices'})");
                await Wait("one('.face img')?.naturalWidth===1 && one('.threadItem.chosen img')?.src===one('.face img')?.src && draft.getAttribute('aria-label').includes('新名字') && !one('.msg img')");
                await AssertJs("one('#state .peer').innerText==='新名字' && one('.threadItem.chosen').getAttribute('aria-label').includes('新名字')");
                w.DemoContact(new PokeDesk.Bluetooth.ContactCard(""));
                await Js("chrome.webview.postMessage({type:'devices'})");
                await Wait("one('.face .portrait svg') && one('#state .peer').innerText.includes('0142')");
                w.DemoContact(new PokeDesk.Bluetooth.ContactCard("小岛"));
                await Js("chrome.webview.postMessage({type:'devices'})");
                await Wait("one('.face .portrait').innerText==='小'");
                int oldEpoch=w.Connection.Epoch;
                await Js("$('refresh').click()");
                await Wait("screenReady()&&$('refresh').textContent.includes('已连接')");
                if(w.Connection.Epoch!=oldEpoch+1)throw new Exception("Repeated reconnect");
                Console.WriteLine("SECTIONS "+await Js("JSON.stringify(all('#sections [role=radio]').map(x=>[x.innerText,x.ariaChecked]))"));
                await Js("pickOption('sections','外观')");
                await Wait("$('appearance')");
                await Capture("appearance");
                if(!noGpu)await CheckSlider(view,Js,AssertJs);
                await AssertJs("Math.abs(sheetH-box('#panel').height)<1 && sameInsets('#sections','#appearance .pickers','.fontGroup','#appearance .settingGroup:last-child')");
                await AssertJs("getComputedStyle(one('#fontPreview span')).cornerShape==='round' && getComputedStyle(one('.settingGroup')).cornerShape.startsWith('superellipse') && getComputedStyle(one('#sections [role=radio]')).cornerShape==='round'");
                await Js("typeIn(one('#font [role=slider]'),'28')");
                await Wait("getComputedStyle(draft).fontSize==='28px' && getComputedStyle(one('#fontPreview span')).fontSize==='28px'");
                await CheckFont("#fontPreview span",true,true,true);
                await Wait("bubbleProfile(one('#fontPreview span')) && all('.bubble').every(bubbleProfile)");
                await Js("typeIn(one('#font [role=slider]'),'16')");
                await Wait("getComputedStyle(draft).fontSize==='16px'");
                await Js("one('#reduceMotion [role=switch]').click()");
                await Wait("document.documentElement.classList.contains('reduce') && matchMedia('(prefers-reduced-motion: reduce)').matches");
                await Js("one('#reduceGlass [role=switch]').click()");
                await Wait("document.documentElement.classList.contains('opaque')");
                await AssertJs("$('content').hasAttribute('data-glass-skip')");
                await Js("one('#reduceGlass [role=switch]').click();one('#reduceMotion [role=switch]').click()");
                await Wait("!document.documentElement.classList.contains('opaque') && !document.documentElement.classList.contains('reduce')");
                await Js("""
                    window.ride=new Set();window.reveal=new Set();
                    window.observePicker=()=>{
                      const menu=one('.pickerMenu'),list=one('.pickerOptions');
                      if(!menu||!list||menu.hasAttribute('data-glass-off'))return;
                      const zoom=list.style.getPropertyValue('--glass-zoom'),out=Number(menu.style.getPropertyValue('--glass-out'));
                      if(zoom)ride.add(zoom);
                      if(out>0&&out<1)reveal.add(out);
                      if(out<1||zoom)requestAnimationFrame(observePicker);
                    };
                    one('#theme button').click();requestAnimationFrame(observePicker);
                    """);
                await Wait("all('.pickerItem').length===3 && one('.pickerItem[aria-selected=true]')");
                await Capture("theme-menu");
                if(!noGpu)await CheckPickerMotion(Js,AssertJs);
                await AssertJs("one('.pickerMenu').closest('.sheet') && getComputedStyle(one('.pickerMenu')).overflow==='visible' && one('.pickerOptions').scrollWidth<=one('.pickerOptions').clientWidth+1");
                await AssertJs("Math.abs(box('.pickerItem[aria-selected=true]>span:last-child').left-box('#theme .pickerValue').left)<1.5 && Math.abs(box('.pickerItem[aria-selected=true]').top+14.5-box('#theme .pickerValue').top-box('#theme .pickerValue').height/2)<2");
                await ClickAt(view,Js,".pickerItem:last-child");
                await Wait("document.documentElement.classList.contains('dark')");
                await Capture("appearanceDark");
                await AssertJs("one('#theme .pickerValue').textContent==='深色' && pickersClosed()");
                await ClickPicker(view,Js,"theme");
                await Wait("one('.pickerItem[aria-selected=true]')?.textContent.includes('深色')");
                await Capture("theme-menu-dark");
                await AssertJs("Math.abs(box('.pickerItem[aria-selected=true]').top+14.5-box('#theme .pickerValue').top-box('#theme .pickerValue').height/2)<2");
                if(!noGpu)await CheckPickerGlass(Js,Wait,AssertJs);
                await Js("one('.pickerItem[aria-selected=true]').click()");
                await Wait("pickersClosed()");
                await Js("pickOption('sections','通知')");
                await Wait("$('notifications') && one('#preview button')");
                await Task.Delay(280);
                await Js("one('#preview button').click()");
                await Wait("one('.pickerItem[aria-selected=true]')?.textContent.includes('显示正文')");
                await Capture("preview-menu-dark");
                await AssertJs("Math.abs(box('.pickerItem[aria-selected=true]').top+14.5-box('#preview .pickerValue').top-box('#preview .pickerValue').height/2)<2");
                await Js("one('.pickerItem[aria-selected=true]').click()");
                await Wait("pickersClosed()");
                await Js("pickOption('sections','通用')");
                await Wait("$('general')");
                await Capture("general");
                await AssertJs("Math.abs(sheetH-box('#panel').height)<1 && sameInsets('#sections','#general .settingGroup','#quit')");
                await AssertJs("!$('hotkey') && !one('#general small:not(.battery),#general .note') && $('exclusive') && all('#general .option').length===5");
                await Js("$('dismiss').click()");
                await Wait("!$('panel')");
                await CheckTint(view,Js,true);
                if(!noGpu)await CheckModalGlass(Js,Wait,AssertJs);
                if(!noGpu)await CheckSearchModal(w,view,Js,Wait,AssertJs,Capture,true);
                await Js("pane.scrollTop=Math.max(1,pane.scrollTop+box('#m1 .bubble').top-85)");
                await Task.Delay(230);
                await Js("$('more').click()");
                await Wait("$('pin') && $('settings')");
                await Capture("more-dark");
                await AssertJs("Number(getComputedStyle(one('.toolMenu .menuShortcut')).opacity)>=.7");
                if(!noGpu)await AssertJs("lensPixels('.toolMenu').chroma>20 && lensPixels('.toolMenu').blue>200");
                await Js("pressKey(one('.toolMenu'),'Escape')");
                await Wait("!one('.toolMenu')");
                await Js("toBottom()");
                await Task.Delay(250);
                await Js("$('add').click()");
                await Wait("menuItem('插入换行')");
                await AssertJs("!menuItem('插入代码块') && !one('.composeMenu').textContent.includes('引用')");
                await Capture("composeMenu");
                if(!noGpu)await CheckMenuGlass(".composeMenu",Js,Wait,AssertJs);
                await CheckFont(".composeMenu [role=menuitem]");
                await Js("menuItem('插入换行').click()");
                await Wait("draft.value==='\\n' && draft.selectionStart===1 && !one('[role=menu]')");
                await Js("typeIn(draft,'')");
                await CheckEditing(view,Js,Wait,AssertJs,Capture);
                await Js("rightClick(one('#rows .stamp'))");
                await Task.Delay(140);
                await AssertJs("!one('[role=menu]')");
                await Js("draft.focus({preventScroll:true});draft.select();rightClick(draft)");
                await Wait("menuItem('全选') && menuItem('粘贴')");
                await Js("menuItem('全选').click()");
                await Wait("!one('[role=menu]') && draft.selectionEnd===draft.value.length");
                await Js("typeIn(draft,'');toBottom()");
                await Js("pane.scrollTop=40");
                await Task.Delay(150);
                await Js("$('find').click()");
                await Wait("$('query')");
                await Js("typeIn($('query'),'无匹配的关键词')");
                await Wait("$('blankTitle')?.innerText==='没有找到消息'");
                await Js("$('cancelSearch').click()");
                await Wait("!$('query') && all('.msg').length===12 && Math.abs(pane.scrollTop-40)<2");
                await Js("toBottom()");
                await Js("$('find').click()");
                await Wait("$('query')");
                await Js("typeIn($('query'),'咖啡')");
                await Wait("all('#rows mark').length===3");
                await Wait("one('.searchGlass [data-glass-drop] svg') && $('nextHit')");
                await Js("""
                    window.searchMetrics=()=>['#add .symbol','.searchGlass .symbol','.searchGlass [data-glass-drop] svg','#previousHit svg','#nextHit svg','#cancelSearch svg'].map(sel=>{
                        const el=one(sel),scale=parseFloat(getComputedStyle(el).width)/el.viewBox.baseVal.width;
                        const stroke=parseFloat(getComputedStyle(el).strokeWidth)*scale;
                        return [el.getBBox().width*scale+stroke,stroke]
                    })
                    """);
                Console.WriteLine("SEARCH ICONS "+await Js("searchMetrics()"));
                await AssertJs("searchMetrics().every(([w,s])=>Math.abs(w-15)<.65&&Math.abs(s-1.7)<.12)");
                await Capture("search");
                await AssertJs("""
                    (()=>{const field=box('.searchGlass'),cross=box('.searchGlass [data-glass-drop] svg');
                      return Math.abs(cross.x+cross.width/2-field.right+field.height/2)<.1 &&
                        Math.abs(cross.y+cross.height/2-field.y-field.height/2)<.1})()
                    """);
                await CheckFont("#query");
                await AssertJs("box('.navHits').left-box('#query').right>=8 && box('#cancelSearch').left-box('.navHits').right>=8");
                await AssertJs("one('#m10.current')&&$('matches').innerText.includes('1 / 3')");
                await Js("pressKey($('query'),'ArrowUp')");
                await Wait("one('#m8.current')");
                await Js("$('nextHit').click()");
                await Wait("one('#m10.current')");
                await Js("pressKey($('query'),'Enter')");
                await Wait("!$('query') && $('m10')?.classList.contains('flash')");
                await Js("toBottom()");
                await Capture("dark-idle");
                if(!noGpu)await CheckProfile(Js,AssertJs,true);
                await Js("typeIn(draft,'在路上了。\\n第二行，测试多行输入。')");
                await Wait("!$('send').disabled && draft.value.includes('第二行')");
                await Task.Delay(880);
                await Capture("dark");
                await AssertJs("aligned() && sendAligned() && box('#draft').height>36 && getComputedStyle(draft).overflowY==='hidden'");
                await CheckFont("#draft");
                await AssertJs("okBounds() && Math.abs(pane.scrollHeight-pane.scrollTop-pane.clientHeight)<2");
                await Js("draft.dispatchEvent(new CompositionEvent('compositionstart',{bubbles:true}));pressKey(draft,'Enter',{isComposing:true})");
                await AssertJs("!$('confirm') && !$('send').matches('[aria-busy=true]')");
                await Js("draft.dispatchEvent(new CompositionEvent('compositionend',{bubbles:true}))");
                await Task.Delay(160);
                await Js("$('send').click()");
                await Wait("$('confirm')");
                await Capture("confirm");
                await AssertJs("!$('content').hasAttribute('data-glass-skip') && $('confirm').hasAttribute('data-glass-skip')");
                await AssertJs("$('confirmNumber').innerText.includes('小岛')");
                await Js("$('decline').click()");
                await Wait("!$('confirm')");
                await AssertJs("draft.value.includes('第二行')");
                await Js("$('send').click()");
                await Wait("$('accept')");
                sim.Delay=420;
                await Js("$('accept').click()");
                await Wait("one('.receipt[data-state=sending] use')?.getAttribute('href')==='#i-exclaim'");
                await Wait("!$('confirm') && !draft.value && all('.msg').length===13");
                await Wait("one('.receipt[data-state=submitted] use')?.getAttribute('href')==='#i-tick'");
                await AssertJs("!one('.receipt').textContent.trim() && draft.placeholder==='' && !$('warning') && !$('dot')");
                if (sim.Sent!=1 || !sim.Last.Contains('\n')) throw new Exception("Unexpected submit count");
                w.SetLogicalSize(368,562);
                sim.Online=false;w.Connection.Reconnect();
                await Wait("!screenReady() && draft.placeholder==='未连接' && !$('warning') && !$('dot') && !draft.value");
                await AssertJs("getComputedStyle(draft,'::placeholder').opacity==='1' && !one('[data-glass-toast]') && $('send').hidden");
                await Capture("disconnected");
                await Js("typeIn(draft,'这个草稿会留在电脑上。');toBottom()");
                await AssertJs("!draft.matches(':placeholder-shown') && $('send').disabled && draft.value.includes('草稿')");
                await Capture("offline");
                await Js("pref('font',28);pref('reduceGlass',true)");
                w.SetLogicalSize(360,445);
                await Wait("innerWidth<=361 && innerHeight<=446 && document.documentElement.classList.contains('opaque') && getComputedStyle(draft).fontSize==='28px'");
                await Capture("minimum");
                CheckWindowInsets(w);
                await AssertJs("all('.bubble').every(bubbleProfile) && box('.receipt').top-box('#m13 .bubble').bottom>=28*.45");
                await AssertJs("box('.windowButtons').right<box('.identity').left && box('.identity').right<box('.tools').left");
                await AssertJs("okBounds() && aligned() && !$('warning') && getComputedStyle(one('.scrollEdge')).display==='none'");
                await AssertJs("all('.msg').every(m=>m.scrollWidth<=m.clientWidth+1) && box('#state').right<box('.tools').left");
                await Js("pref('font',16);pref('reduceGlass',false)");
                w.SetLogicalSize(368,562);
                await Wait("innerHeight>550 && !document.documentElement.classList.contains('opaque') && getComputedStyle(draft).fontSize==='16px'");
                await AssertJs("$('send').disabled&&okBounds()");
                await Js("toBottom()");
                await Task.Delay(160);
                await Js("$('more').click()");
                await Wait("$('settings') && $('pin')");
                await Capture("tools");
                await ClickAt(view,Js,"#settings");
                await Wait("$('general')");
                await Capture("compactSettings");
                await Wait("$('general') && $('refresh')");
                await Js("$('refresh').click()");
                await Wait("!screenReady() && $('refresh').innerText.includes('重试') && !$('refresh').disabled");
                w.DemoContact(new PokeDesk.Bluetooth.ContactCard("一个很长很长的联系人备注名称，用于检查窗口布局是否正常"));
                w.SetLogicalSize(height:445);
                sim.Online=true;
                await Js("$('refresh').click()");
                await Wait("$('refresh').textContent.includes('已连接')");
                await Wait("screenReady() && innerHeight<=446 && one('#state .peer').innerText.includes('备注')");
                await AssertJs("draft.placeholder==='' && draft.value.includes('草稿')");
                await Wait("!$('showSidebar')&&Math.abs(box('.face').left+box('.face').width/2-innerWidth/2)<1");
                await AssertJs("box('.identity').left>=10 && box('.identity').right<=innerWidth-10");
                await Capture("longName");
                await AssertJs("one('#state .peer').getBoundingClientRect().width < $('state').clientWidth && one('#state .peer').scrollWidth>one('#state .peer').clientWidth");
                await AssertJs("one('.panelContent').scrollHeight>one('.panelContent').clientHeight");
                await Js("one('.panelContent').scrollTop=one('.panelContent').scrollHeight");
                await Wait("!$('routeHint') && $('quit').getBoundingClientRect().bottom <= $('panel').getBoundingClientRect().bottom");
                w.DemoContact(new PokeDesk.Bluetooth.ContactCard("小岛"));
                await Wait("getComputedStyle(one('.sheetHead .scrollEdge')).display==='block'");
                await AssertJs("!one('.sheetHead .scrollEdge>span') && all('.sheetHead .scrollEdge>i').length===6 && all('.sheetHead .scrollEdge>i').every(n=>getComputedStyle(n).backdropFilter.includes('blur(') && getComputedStyle(n).backgroundImage==='none') && one('.chatEdge>span')");
                await Capture("sheet-scroll");
                await Js("pickOption('sections','通知')");
                await Wait("$('preview')");
                await Js("$('preview').scrollIntoView({block:'center'})");
                await Task.Delay(230);
                await ClickPicker(view,Js,"preview");
                await Wait("one('.pickerMenu[data-open] .pickerItem[aria-selected=true]')");
                await Capture("picker-compact");
                await AssertJs("box('.pickerMenu').top>=9 && box('.pickerMenu').bottom<=innerHeight-9");
                await AssertJs("Math.abs(box('.pickerItem[aria-selected=true]').top+14.5-Math.min(box('#preview .pickerValue').top+box('#preview .pickerValue').height/2,innerHeight-10-box('.pickerMenu').height+19.5))<2");
                await ClickAt(view,Js,".pickerItem[aria-selected=true]");
                await Wait("pickersClosed()");
                await Js("chrome.webview.postMessage({type:'devices'});$('dismiss').click()");
                await Wait("!$('panel') && one('.face .portrait').innerText==='小'");
                await Js("pressKey(draft,'=',{ctrlKey:true})");
                await Wait("getComputedStyle(draft).fontSize==='17px'");
                await Js("pressKey(draft,'0',{ctrlKey:true})");
                await Wait("getComputedStyle(draft).fontSize==='16px'");
                if(!data.Draft.Contains("草稿"))throw new Exception("Draft didn't persist");
                // 上一步已经重连成功。再次重连会让提交与连接代次切换竞争。
                sim.Outcome="failed";
                await Wait("screenReady()&&!$('send').disabled");
                await Js("$('send').click();$('send').click()");
                await Wait("one('.msg[data-state=failed]')&& !$('send').matches('[aria-busy=true]')");
                await AssertJs("draft.value.includes('草稿')");
                await Wait("one('.receipt[data-state=failed] button use')?.getAttribute('href')==='#i-exclaim'");
                await Task.Delay(320);
                await AssertJs("!one('[data-glass-toast]') && !one('.receipt[data-state=failed]').textContent.trim()");
                await Js("one('.receipt[data-state=failed] button').click()");
                await AssertJs("draft.value==='这个草稿会留在电脑上。'");
                sim.Outcome="unknown";
                await Wait("screenReady()");
                await Js("$('send').click()");
                await Wait("one('.msg[data-state=unknown]')&&!draft.value");
                await AssertJs("one('.receipt[data-state=unknown] use')?.getAttribute('href')==='#i-exclaim' && !one('[data-glass-toast]')");
                w.SetLogicalSize(545,744);
                await Js("pref('theme','light')");
                data.Import(new[]{new Observed("demo","one-more",DateTimeOffset.Now.ToUnixTimeMilliseconds()+1000,false,
                    "这里是一个例子，详见 [本地文档](https://example.org/guide)。\n\u0060\u0060\u0060csharp\nvar text = \"测试\";\nConsole.WriteLine(text);\n\u0060\u0060\u0060\n**不用联网**，也不会执行 <script>alert(1)</script>。")});
                await Js("chrome.webview.postMessage({type:'more',thread:0,rev:"+w.Revision+"})");
                await Wait("one('#rows .rawUrl') && one('#rows .rawUrl').closest('.bodyText').textContent.includes('**不用联网**')");
                await AssertJs("!one('#rows script,#rows code,#rows pre,#rows strong,#rows blockquote,.codecut') && all('#rows a').length===1 && one('#rows a').textContent==='https://example.org/guide'");
                await Js("toBottom()");
                await Capture("plain-text");
                await Js("pref('ctrlSend',true)");
                await Wait("$('hint').innerText.includes('Ctrl')");
                await Js("typeIn(draft,'Ctrl 发送');pressKey(draft,'Enter')");
                await AssertJs("!$('send').matches('[aria-busy=true]') && draft.value==='Ctrl 发送'");
                await Js("pressKey(draft,'Enter',{ctrlKey:true})");
                await Wait("!draft.value");
                if (sim.Sent!=4) throw new Exception("duplicate in simulation "+sim.Sent);
                await Js("typeIn(draft,'长内容测试。'.repeat(600))");
                await Wait("draft.value.length===3600 && draft.scrollHeight>draft.clientHeight");
                await AssertJs("okBounds() && draft.clientHeight<=innerHeight*.30 && $('state').getBoundingClientRect().top>0");
                await Js("typeIn(draft,'')");
                await Wait("draft.value==='' && $('send').disabled");
                if(sim.Sent!=4)throw new Exception("Unexpected send on edit");
                data.Import(Enumerable.Range(0,320).Select(i=>new Observed("demo","archive"+i,
                    start-100000000+i*240000L,false,"更早的记录 "+i)));
                await Js("chrome.webview.postMessage({type:'search',value:'',thread:0,rev:"+w.Revision+"})");
                await Wait("$('older') && all('.msg').length>=120");
                await Js("$('older').click()");
                await Wait("!$('older') && all('.msg').length===337");
                await Js("pane.scrollTop=132;window.savedY=one('.msg').getBoundingClientRect().top");
                await Wait("$('app').classList.contains('underTop')");
                await AssertJs("new Set(all('.scrollEdge i').map(el=>getComputedStyle(el).backdropFilter)).size===6");
                await Wait("!one('[data-glass-toast]')");
                await Capture("scroll");
                if(!noGpu)await CheckMirror(Js,Wait,AssertJs);
                await AssertJs("!one('.scrollThumb').hidden && box('.scrollThumb').right<=innerWidth-3 && box('.scrollThumb').top>=8");
                if(!noGpu && await Js("!!one('#composer[data-glass-ready]>canvas')")=="true")
                    await CheckGlassFrames(Js);
                await Task.Delay(150);
                await Js("$('find').click()");
                await Wait("$('query')");
                await Js("typeIn($('query'),'周六上午')");
                await Wait("all('.msg').length===1 && one('.msg.current')");
                await Js("pressKey($('query'),'Escape')");
                await Wait("!$('query') && all('.msg').length===337 && Math.abs(one('.msg').getBoundingClientRect().top-savedY)<2");
                await AssertJs("okBounds() && !$('older') && !!$('latest')");
                await Js("pressKey(draft,',',{ctrlKey:true})");
                await Wait("$('general')");
                await Js("$('dismiss').click()");
                await Wait("!$('panel')");
                await AssertJs("Math.abs(one('.msg').getBoundingClientRect().top-savedY)<2");
                await Js("pressKey(draft,'End',{ctrlKey:true})");
                await Wait("!$('latest') && document.activeElement===draft");
                await Js("pref('font',13)");
                await Wait("getComputedStyle(draft).fontSize==='13px'");
                await AssertJs("okBounds() && aligned() && Math.abs(pane.scrollHeight-pane.scrollTop-pane.clientHeight)<2");
                // 在窄窗和最大字号下同时核对断行位置及文本保真。
                const string reading="周五 09:30 走 3 公里，然后提醒你。\nSave it for next time.\nhttps://example.org/verylongaddressforsmallwindows/1234567890";
                data.Import(new[]{new Observed("demo","reading",DateTimeOffset.Now.ToUnixTimeMilliseconds()+8000,false,
                    reading+"\n[阅读完整文档](https://example.org/guide)\n\u0060const  plain = 2;\u0060")});
                w.SetLogicalSize(width:360);
                await Js("pref('font',28);chrome.webview.postMessage({type:'more',thread:0,rev:"+w.Revision+"})");
                await Wait("innerWidth<=361 && one('#rows .rawUrl') && getComputedStyle(draft).fontSize==='28px'");
                await Wait("!$('composer').hasAttribute('data-multiline') && getComputedStyle($('composer')).cornerShape==='round'");
                await Js("typeIn(draft,'字号')");
                Console.WriteLine("LARGE COMPOSER "+await Js("[draft.value,draft.scrollHeight,getComputedStyle(draft).lineHeight,box('#composer').height,getComputedStyle($('composer')).borderTopLeftRadius,$('composer').hasAttribute('data-multiline')]"));
                await AssertJs("!$('composer').hasAttribute('data-multiline') && parseFloat(getComputedStyle($('composer')).borderTopLeftRadius)>=box('#composer').height/2");
                await Js("typeIn(draft,'大字号窄窗口内需要自动换行的一段文字')");
                await Wait("$('composer').hasAttribute('data-multiline') && getComputedStyle($('composer')).cornerShape.startsWith('superellipse')");
                await Js("typeIn(draft,'')");
                await Wait("!$('composer').hasAttribute('data-multiline')");
                await Wait("all('#rows .rawUrl').length>=3");
                await Js("window.copySample=all('#rows .rawUrl').at(-1).closest('.bodyText');toBottom()");
                await AssertJs("copySample.textContent.startsWith("+JsonSerializer.Serialize(reading)+") && copySample.scrollWidth<=copySample.clientWidth+1 && okBounds()");
                await AssertJs("['09:30','3 公里','提醒你','next time'].every(s=>[...copySample.querySelectorAll('.keepWord')].some(e=>e.textContent===s&&e.getClientRects().length===1))");
                await AssertJs("getComputedStyle(copySample.querySelector('.rawUrl')).lineBreak==='anywhere' && !copySample.querySelector('a:not(.rawUrl)')");
                await AssertJs("!copySample.querySelector('code') && copySample.textContent.includes('[阅读完整文档](https://example.org/guide)') && copySample.textContent.endsWith('`const  plain = 2;`')");
                await Capture("reading");
                // 模拟正在读一段旧对话时收到新消息，验证聊天锚点、未读和回到底部。
                await Js("pref('font',16);$('find').click()");
                await Wait("$('query')");
                await Js("typeIn($('query'),'不会命中');typeIn($('query'),'');typeIn($('query'),'更早的记录 111')");
                await Wait("one('.msg.current .bodyText')?.textContent==='更早的记录 111'");
                await Js("window.oldId=one('.msg.current').id;one('.msg.current .bubble').click()");
                await Wait("!$('query') && $('later') && $('latest') && all('.msg').length===120 && $(oldId)");
                await Task.Delay(160);
                await Js("window.oldNode=$(oldId);window.oldY=oldNode.getBoundingClientRect().top");
                sim.Inbox=[new Observed("bt","while-reading",DateTimeOffset.Now.ToUnixTimeMilliseconds()+11000,false,"新消息仍在最新一页")];
                w.Connection.Signal();
                await Wait("$('latest')?.innerText.includes('1 条新消息')");
                await AssertJs("$(oldId)===oldNode && Math.abs(oldNode.getBoundingClientRect().top-oldY)<2 && !one('#rows').innerText.includes('新消息仍在最新一页')");
                await Js("$('latest').click()");
                await Wait("!$('later') && !$('latest') && all('.msg .bodyText').at(-1)?.textContent==='新消息仍在最新一页'");
                await Js("typeIn(draft,'托盘里留着草稿')");
                await Wait("draft.value==='托盘里留着草稿'");
                await CheckFrameRestore(w);
                // 最小化期间 WebView2 暂停合成，等还原后的页面重新响应，再分别检查界面和落盘数据。
                await Wait("document.visibilityState==='visible' && screenReady()");
                await Wait("$('draft').value==='托盘里留着草稿'");
                await Wait("document.activeElement===$('draft')");
                if(data.Draft!="托盘里留着草稿")throw new Exception("托盘恢复后本地草稿不一致");
                if(!noGpu)await CheckChatText(w,view,Js,Wait,AssertJs,Capture);
                if(errors.Count>0)throw new Exception("WebView runtime errors: "+string.Join("\n",errors.Take(4)));
                Console.WriteLine("RENDER PASS");
                result=0;
            }
            catch(Exception e)
            {
                Console.Error.WriteLine(e);
                foreach(var error in errors.Take(3))Console.Error.WriteLine(error);
                try
                {
                    if(w.View!=null)
                    {
                        Console.WriteLine(await w.View.ExecuteScriptAsync("JSON.stringify([location.href,document.title,document.readyState,document.body.innerText.slice(0,190)])"));
                        using var debug=File.Create(Path.Combine(root,"failed.png"));
                        await w.View.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,debug);
                    }
                }catch{}
            }
            finally { await w.Exit(); }
        }
        _=RunChecks();w.Run();
        return result;
    }
}
