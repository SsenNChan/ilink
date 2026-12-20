using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using PokeDesk.Core;
using PokeDesk.Bluetooth;

namespace PokeDesk.Checks;

internal static partial class Program
{
    private static int WorkspaceTiming(string[] args)
    {
        string root=Path.Combine(Path.GetTempPath(),"PokeDeskChecks","Workspace-v1");
        Directory.CreateDirectory(root);
        string seed=Path.Combine(root,"sample.db");
        if(args.Contains("seed"))
        {
            if(File.Exists(seed)){Console.WriteLine("已有隔离夹具。");return 0;}
            using var db=new History(seed);
            db.SavePreferences(new Preferences{BoundDevice="sample",Theme="light",Width=1030,Height=794,Acknowledged=true});
            var inbox=new Inbox(db,"sample");
            long now=DateTimeOffset.Now.ToUnixTimeMilliseconds();
            var image=new Bitmap(88,88);
            using var g=Graphics.FromImage(image);
            var rng=new Random(5438);
            for(int i=1;i<=200;i++)
            {
                string peer="1380"+i.ToString("0000000");
                string name="会话"+i;
                int id=inbox.Ensure(peer,name).Id;
                if(i<=120)
                {
                    g.Clear(Color.FromArgb(255,rng.Next(60,200),rng.Next(60,200),rng.Next(60,200)));
                    for(int k=0;k<64;k++)
                    {
                        using var brush=new SolidBrush(Color.FromArgb(128,rng.Next(255),rng.Next(255),rng.Next(255)));
                        g.FillEllipse(brush,rng.Next(85)-6,rng.Next(85)-6,18,18);
                    }
                    using var ms=new MemoryStream();
                    image.Save(ms,ImageFormat.Jpeg);
                    inbox.SetContact(id,"sample",new(name,"data:image/jpeg;base64,"+Convert.ToBase64String(ms.ToArray())));
                }
                var rows=Enumerable.Range(0,i<=12?120:5).Select(n=>new Observed("demo",i+"-"+n,
                    now-i*86400000L+n*15000L,n%3==0,"清晨的西湖，和你约好在北山街见面。 "+i+" / "+n,peer,name,"",true));
                _=inbox.Import(rows).ToArray();
                if(i<=3)inbox.Modify(id,"pin");
            }
            inbox.Select(1);
            Console.WriteLine("200 threads, 120 photos, 2380 messages.");
            return 0;
        }
        if(!File.Exists(seed))throw new InvalidOperationException("先执行 workspace seed。");
        int exit=1;
        var main=new Thread(()=>
        {
            var file=Path.Combine(root,"test-"+Guid.NewGuid().ToString("N")+".db");
            try
            {
                File.Copy(seed,file);
                double Start()=>(DateTime.UtcNow-Process.GetCurrentProcess().StartTime.ToUniversalTime()).TotalMilliseconds;
                using var launch=new Launch(file,Path.Combine(root,"Window"),()=>new Sandbox());
                DeskWindow.PrepareThread();
                var w=new DeskWindow(launch);
                var result=new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                double paint=0;

                w.BrowserCreated+=v=>{
                    v.WebMessageReceived+=(_,e)=>{
                        using var data=JsonDocument.Parse(e.WebMessageAsJson);
                        string? type=data.RootElement.GetProperty("type").GetString();
                        if(type=="workspacePaint")paint=Start();
                        if(type=="workspaceError")result.TrySetException(new Exception(data.RootElement.GetProperty("value").GetString()));
                        if(type=="workspaceResult")result.TrySetResult(data.RootElement.GetProperty("value").GetRawText());
                    };
                    _=v.AddScriptToExecuteOnDocumentCreatedAsync(WorkspaceScript);
                };
                async Task Watch()
                {
                    try{
                        var raw=await result.Task.WaitAsync(TimeSpan.FromSeconds(42));
                        using var data=JsonDocument.Parse(raw);
                        var stats=data.RootElement.EnumerateObject().ToDictionary(x=>x.Name,x=>Math.Round(x.Value.GetDouble(),2));
                        stats["paint"]=Math.Round(paint,2);
                        Console.WriteLine(JsonSerializer.Serialize(stats));
                        exit=0;
                    }catch(Exception e){Console.Error.WriteLine(e);}
                    finally{await w.Exit();}
                }
                _=Watch();w.Run();
            }catch(Exception e){Console.Error.WriteLine(e);}
            finally{foreach(var suffix in new[]{"","-wal","-shm"})File.Delete(file+suffix);}
        });
        main.SetApartmentState(ApartmentState.STA);main.Start();
        if(!main.Join(52000))throw new TimeoutException();
        return exit;
    }

    private const string WorkspaceScript="""
    (()=>{
      const frame=()=>new Promise(r=>requestAnimationFrame(r)),now=()=>performance.now(),one=s=>document.querySelector(s);
      const send=(type,value)=>chrome.webview.postMessage({type,value});
      const stats={inboxEvents:0,summaryRows:0,inlinePhotoChars:0};
      let delivered=0;
      const until=async f=>{const t=now();while(!f()&&now()-t<7000)await frame();if(!f())throw Error('等待超时 '+f)};
      chrome.webview.addEventListener('message',e=>{
        const {type,value}=e.data;
        if(type==='thread')delivered=now();
        if(type==='inbox'||type==='inboxPatch'){
          stats.inboxEvents++;stats.summaryRows+=value.rows.length;
          for(const row of value.rows)if(row.photo?.startsWith('data:'))stats.inlinePhotoChars+=row.photo.length;
        }
      });
      const run=async()=>{
        const row=i=>one('[data-thread="'+i+'"]');
        const last=()=>document.querySelector('.batch:last-child .msg:last-of-type .bodyText')||[...document.querySelectorAll('.bodyText')].at(-1);
        const ready=i=>row(i)?.getAttribute('aria-pressed')==='true'&&one('#state .peer')?.textContent==='会话'+i&&last()?.textContent.includes(i+' / 119');
        await until(()=>ready(1)&&one('#draft')&&document.fonts.status==='loaded');
        await frame();send('workspacePaint');
        await until(()=>one('.face img')?.naturalWidth===88);
        await frame();await frame();
        const clicks=[],delivery=[],render=[];
        for(const i of [2,3,4,5,6,7,8,9,10,11,12,1,2,3,4,5,2,1]){
          let t=now();row(i).click();await until(()=>ready(i));
          const r=last().getBoundingClientRect();if(r.bottom>innerHeight||r.top<0)throw Error('底部未在视口内');
          const done=now();
          clicks.push(done-t);delivery.push(delivered-t);render.push(done-delivered);await frame();
        }
        clicks.sort((a,b)=>a-b);stats.switchMedian=(clicks[8]+clicks[9])/2;stats.switchP95=clicks[17];stats.switchMax=clicks.at(-1);
        for(const [stage,cost] of [['delivery',delivery],['render',render]]){
          cost.sort((a,b)=>a-b);stats[stage+'Median']=(cost[8]+cost[9])/2;stats[stage+'Max']=cost.at(-1);
        }
        await until(()=>document.querySelectorAll('.msg').length===120);
        if(!ready(1)||last().getBoundingClientRect().bottom>innerHeight)throw Error('分批加载后丢失会话或阅读位置');
        const steps=[],list=one('.threadScroll');
        stats.listExtentBefore=list.scrollHeight;
        stats.listRowStep=(row(200).offsetTop-row(4).offsetTop)/196;
        let time=await frame();
        for(let i=0;i<65;i++){
          list.scrollTop+=46;
          const next=await frame();steps.push(next-time);time=next;
        }
        stats.listExtentAfter=list.scrollHeight;
        if(Math.abs(stats.listRowStep-84)>.1||stats.listExtentBefore!==stats.listExtentAfter)throw Error('边栏在滚动中改变了行高');
        steps.sort((a,b)=>a-b);stats.listFrameMedian=steps[32];stats.listFrameP95=steps[61];list.scrollTop=0;
        const scroll=[];time=await frame();
        for(let i=0;i<80;i++){
          document.scrollingElement.scrollTop+=i<40?-33:33;
          const next=await frame();scroll.push(next-time);time=next;
        }
        scroll.sort((a,b)=>a-b);stats.chatFrameMedian=scroll[40];stats.chatFrameP95=scroll[75];
        const field=one('#sidebarSearch');
        const t=now();
        Object.getOwnPropertyDescriptor(Object.getPrototypeOf(field),'value').set.call(field,'北山街');
        field.dispatchEvent(new InputEvent('input',{inputType:'insertText',data:'北山街',bubbles:true}));
        await until(()=>one('.globalHits button'));stats.globalSearch=now()-t;
        send('workspaceResult',stats);
      };
      document.addEventListener('DOMContentLoaded',()=>run().catch(e=>send('workspaceError',String(e))));
    })()
    """;
}
