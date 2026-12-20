using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using PokeDesk.Core;

namespace PokeDesk.Checks;

internal static partial class Program
{
    // 每轮均启动新进程。默认复用测试专用的 WebView2 缓存，fresh 则从空目录开始。
    private static int Benchmark(string[] args)
    {
        int n=args.Length>1 ? int.Parse(args[1]) : 250;
        if(n<1||n>50000)throw new ArgumentOutOfRangeException(nameof(n));
        string home=Path.Combine(Path.GetTempPath(),"PokeDeskChecks","Startup-v1");
        Directory.CreateDirectory(home);
        string file=Path.Combine(home,"demo-"+n+".db");
        if(args.Contains("seed"))
        {
            using var db=new History(file);
            if(db.Count==0)
            {
                db.SavePreferences(new Preferences{BoundDevice="sample",Theme="light"});
                db.SaveContact("sample",new Bluetooth.ContactCard("小岛"));
                string[] lines=["明天9:30到西湖。","骑车还是坐地铁？","我想把行程同步到iPhone，在路上随时都能看。",
                    "往北走3.5公里，沿湖有一排长椅。记得带上充电器和相机，路上还可以拍拍风景。",
                    "步行过桥10分钟，走到路口左转。午饭在Blue Lake见，12:30之前能到吗？",
                    "周六上午\n09:30  北山街散步\n10:15  曲院风荷拍照\n11:00  湖边咖啡","到了之后再联系。","周末见！"];
                db.Import(Enumerable.Range(1,n).Select(i=>new Observed("demo","item"+i,1760000000000L+i*71000L,
                    i%3==0,lines[i%lines.Length]+" "+i)));
            }
            db.Draft="草稿Poke";
            if(db.Count!=n)throw new Exception("模拟数据量不正确");
            Console.WriteLine("SEEDED "+n);
            return 0;
        }
        if(!File.Exists(file))throw new InvalidOperationException("先运行 startup <数量> seed。");
        var fresh=args.Contains("fresh");
        var reusable=args.FirstOrDefault(a=>a.StartsWith("profile="))?[8..];
        if(reusable!=null && !Guid.TryParseExact(reusable,"N",out _))throw new ArgumentException("无效的测试目录名称");
        string profile=Path.Combine(home,reusable!=null?"Fresh-"+reusable:fresh?"Fresh-"+Guid.NewGuid().ToString("N"):"Window");
        int result=1;
        var process=Process.GetCurrentProcess();
        double start=(DateTime.UtcNow-process.StartTime.ToUniversalTime()).TotalMilliseconds;
        var sw=Stopwatch.StartNew();
        double Now()=>Math.Round(start+sw.Elapsed.TotalMilliseconds,2);
        var thread=new Thread(()=>{
            try
            {
                var stats=new Dictionary<string,double>{{"entry",Now()},{"size",n},{"fresh",fresh?1:0}};
                var sim=new Sandbox();
                using var launch=new Launch(file,profile,()=>sim);
                stats["launch"]=Now();
                DeskWindow.PrepareThread();
                stats["host"]=Now();
                var w=new DeskWindow(launch);
                stats["window"]=Now();
                w.FirstFrame+=()=>stats.TryAdd("frame",Now());
                var report=new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                w.BrowserCreated+=v=>{
                    stats["webview"]=Now();
                    v.NavigationStarting+=(_,_)=>stats.TryAdd("navigate",Now());
                    v.WebResourceRequested+=(_,a)=>{
                        if(a.Request.Uri.EndsWith(".ttf"))stats.TryAdd("fontRequest",Now());
                        if(a.Request.Uri.EndsWith(".js"))stats.TryAdd("scriptRequest",Now());
                    };
                    v.WebMessageReceived+=(_,a)=>{
                        using var obj=JsonDocument.Parse(a.WebMessageAsJson);
                        if(!obj.RootElement.TryGetProperty("type",out var type))return;
                        switch(type.GetString())
                        {
                            case "init":stats["init"]=Now();break;
                            case "ready":stats["bridge"]=Now();break;
                            case "benchPaint":stats["paint"]=Now();break;
                            case "benchInput":stats["input"]=Now();break;
                            case "benchGlass":stats["glass"]=Now();break;
                            case "benchError":report.TrySetException(new Exception(obj.RootElement.GetProperty("value").GetString()));break;
                            case "benchResult":report.TrySetResult(obj.RootElement.GetProperty("value").GetRawText());break;
                        }
                    };
                    _=v.AddScriptToExecuteOnDocumentCreatedAsync(StartupScript.Replace("EXPECTED_ID",n.ToString())
                        .Replace("INTERACT",args.Contains("interact")?"true":"false")
                        .Replace("DEEP_TEST",args.Contains("deep")&&n>=1200?"true":"false")
                        .Replace("PROBE_EARLY",args.Contains("early")?"true":"false")
                        .Replace("PROBE_MIDDLE",args.Contains("middle")&&n>=1500&&n%8==0?"true":"false"));
                };
                async Task Results(){
                    try
                    {
                        await w.PageReady.Task.WaitAsync(TimeSpan.FromSeconds(25));
                        stats["hostReady"]=Now();
                        var raw=await report.Task.WaitAsync(TimeSpan.FromSeconds(20));
                        using var values=JsonDocument.Parse(raw);
                        foreach(var p in values.RootElement.EnumerateObject())stats[p.Name]=Math.Round(p.Value.GetDouble(),3);
                        if(!stats.ContainsKey("paint")||!stats.ContainsKey("input"))throw new Exception("未捕获首屏");
                        if(args.Contains("tray"))
                        {
                            double t=Now();
                            w.SetupMenu();
                            stats["tray"]=Math.Round(Now()-t,2);
                        }
                        Console.WriteLine(JsonSerializer.Serialize(stats));
                        result=0;
                    }
                    catch(Exception e){Console.Error.WriteLine(e);}
                    finally {await w.Exit();}
                }
                _=Results();w.Run();
            }
            catch(Exception e){Console.Error.WriteLine(e);}
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if(!thread.Join(52000))throw new TimeoutException();
        return result;
    }

    private const string StartupScript="""
        (()=>{
          const now=()=>performance.now(), send=(type,value)=>chrome.webview.postMessage({type,value});
          const data={};let selected={}; const frame=()=>new Promise(r=>requestAnimationFrame(r));
          chrome.webview.addEventListener('message',e=>{
            if(e.data.type==='thread')selected={thread:e.data.value.id,rev:e.data.value.revision};
            if(e.data.type==='startup'){
              data.navigationToStartup=now();
              if(e.data.value.draft!=='草稿Poke')send('benchError','模拟草稿已变化，请重新执行 seed');
            }
            if(e.data.type==='settings'&&!data.navigationToPrefs)data.navigationToPrefs=now();
          });
          const getContext=HTMLCanvasElement.prototype.getContext;
          let webgl;
          HTMLCanvasElement.prototype.getContext=function(kind,...args){
            const result=getContext.call(this,kind,...args);
            if(kind==='webgl2'&&webgl===undefined)webgl=!!result;
            return result;
          };
          const $=id=>document.getElementById(id);
          const write=(el,s)=>{
            Object.getOwnPropertyDescriptor(Object.getPrototypeOf(el),'value').set.call(el,s);
            el.dispatchEvent(new InputEvent('input',{inputType:'insertText',data:s,bubbles:true,composed:true}));
          };
          const until=async f=>{const t=now();while(!f()&&now()-t<10000)await frame();if(!f())throw Error('等待超时 '+f)};
          const run=async()=>{
            const input=$('draft');
            const resources=performance.getEntriesByType('resource');
            data.fontMs=resources.filter(r=>r.name.endsWith('.ttf')).reduce((a,r)=>a+r.duration,0);
            data.navigationToPaint=now();data.rows=document.querySelectorAll('.msg').length;
            data.fonts=+(document.documentElement.dataset.han==='ui');
            const lenses=()=>['#state','.tools','#composer','.composeTools'].every(sel=>document.querySelector(sel)?.hasAttribute('data-glass-ready'));
            const glass=async()=>{
              let start=now(),last=start,maxGap=0;
              while(!lenses()&&now()-start<10000){
                if(webgl===false){data.fallback=1;return}
                await frame();const t=now();maxGap=Math.max(maxGap,t-last);last=t;
              }
              data.glassGap=maxGap;
              if(lenses())send('benchGlass');
              else throw Error('未完成玻璃绘制');
            };
            const drawn=glass(),typed=now();write(input,'草稿Poke测');void input.offsetHeight;
            await frame();data.firstKey=now()-typed;
            if(input.value!=='草稿Poke测')throw Error('输入未保留');
            write(input,'草稿Poke');
            if(PROBE_EARLY){
              const q=now();$('find').click();await until(()=>$('query'));data.earlySearch=now()-q;
              write($('query'),'骑车');await until(()=>document.querySelector('#rows mark'));data.earlyResult=now()-q;
              $('cancelSearch').click();await until(()=>!$('query')&&$('mEXPECTED_ID'));
              const a=now();$('add').click();await until(()=>document.querySelector('.composeMenu [role=menuitem]'));
              data.earlyMenu=now()-a;
              const menu=document.querySelector('.composeMenu');
              if(!menu.getBoundingClientRect().width)throw Error('菜单没有宽度');
              menu.dispatchEvent(new KeyboardEvent('keydown',{bubbles:true,key:'Escape',code:'Escape'}));
              await until(()=>!document.querySelector('.composeMenu'));
            }
            await drawn;
            if(INTERACT){
              await until(()=>document.querySelector('#stateText[data-ready=true]'));
              await until(()=>document.querySelectorAll('.msg').length===Math.min(120,EXPECTED_ID));
              data.navigationToFullPage=now();
              if($('mEXPECTED_ID').getBoundingClientRect().top>=innerHeight)throw Error('首页补齐后未停留在最新消息');
              await frame();await frame();
              let cost=[];
              for(let i=0;i<32;i++){
                await frame();const t=now();write(input,'草稿Poke '+('西湖明天早上9:30见。'.repeat(5)).slice(0,i+1));void input.offsetHeight;cost.push(now()-t);
              }
              cost.sort((a,b)=>a-b);
              data.keyMedian=(cost[15]+cost[16])/2;data.keyP95=cost[30];
              write(input,'草稿Poke');await frame();
              const t=now();$('find').click();await until(()=>$('query'));data.openSearch=now()-t;
              const q=now();write($('query'),PROBE_MIDDLE?'骑车还是坐地铁？ '+(EXPECTED_ID-999):'骑车');
              await until(()=>document.querySelector('#rows mark'));data.search=now()-q;
              await until(()=>!$('matches')?.hasAttribute('aria-busy')&&$('matches')?.textContent.endsWith('/ '+(PROBE_MIDDLE?1:Math.ceil(EXPECTED_ID/8))));
              data.searchComplete=now()-q;
              const c=now();$('cancelSearch').click();await until(()=>!$('query')&&$('mEXPECTED_ID')&&!document.querySelector('#rows mark'));data.closeSearch=now()-c;
              if(DEEP_TEST){
                $('find').click();await until(()=>$('query'));write($('query'),'骑车还是坐地铁？ 1001');
                await until(()=>$('m1001')?.querySelector('mark'));
                const a=now();$('m1001').querySelector('.bubble').click();
                await until(()=>{
                  const box=$('m1001')?.getBoundingClientRect();
                  return !$('query')&&box&&box.top>0&&box.bottom<innerHeight&&!document.querySelector('#rows mark');
                });
                data.locate=now()-a;data.locateRows=document.querySelectorAll('.msg').length;
                if($('later')){
                  const top=$('m1001').getBoundingClientRect().top;
                  const first=$('m1001');
                  $('older').click();await until(()=>$('m900'));
                  if(first!==$('m1001')||Math.abs(first.getBoundingClientRect().top-top)>2)throw Error('向前翻页未保留位置');
                  $('later').click();await until(()=>$('m1180'));
                  if(first!==$('m1001')||Math.abs(first.getBoundingClientRect().top-top)>2)throw Error('向后翻页未保留位置');
                  $('find').click();await until(()=>$('query'));write($('query'),'未命中');write($('query'),'09:30');
                  await until(()=>document.querySelector('#rows mark'));
                  $('cancelSearch').click();await until(()=>$('m1001')&&$('later')&&!$('query'));
                  if(Math.abs($('m1001').getBoundingClientRect().top-top)>2)throw Error('搜索后历史页位置丢失');
                }
                await until(()=>$('latest'));
                const b=now();$('latest').click();
                await until(()=>$('mEXPECTED_ID')?.getBoundingClientRect().top<innerHeight&&$('mEXPECTED_ID').getBoundingClientRect().bottom>0);
                data.latest=now()-b;
              }
              const s=now();document.dispatchEvent(new KeyboardEvent('keydown',{key:',',ctrlKey:true,bubbles:true,cancelable:true}));
              await until(()=>$('general'));data.openSettings=now()-s;
            }
            // 首帧过慢时，自动保存可能已把第一个测试按键持久化。恢复夹具后再报告完成。
            chrome.webview.postMessage({type:'draft',value:'草稿Poke',...selected});
            send('benchResult',data);
          };
          document.addEventListener('DOMContentLoaded',()=>data.dom=now());
          let input=false;
          function ready(){
            const draft=$('draft'),last=$('mEXPECTED_ID');
            if(!input&&draft&&draft.value==='草稿Poke'&&!draft.disabled&&!draft.readOnly){
               input=true;send('benchInput');data.navigationToInput=now();
            }
            if(input&&last&&last.getBoundingClientRect().top<innerHeight&&last.getBoundingClientRect().bottom>0&&document.fonts.status==='loaded'){
              requestAnimationFrame(()=>{send('benchPaint');run().catch(e=>send('benchError',String(e)))});
            }else requestAnimationFrame(ready);
          }
          requestAnimationFrame(ready);
        })()
        """;
}
