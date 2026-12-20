using System;
using System.Linq;
using System.Threading.Tasks;
using PokeDesk.Core;

namespace PokeDesk.Checks;

internal static partial class Program
{
    private static async Task CheckTapbackUi(DeskWindow w,Sandbox sim,Func<string,Task<string>> js,
        Func<string,Task> wait,Func<string,Task> check,Func<string,Task> capture)
    {
        long now=DateTimeOffset.Now.ToUnixTimeMilliseconds()/1000*1000;
        string[] kinds=["heart","like","dislike","laugh","emphasis","question"];
        string[] words=["Loved","Liked","Disliked","Laughed at","Emphasized","Questioned"];
        string[] texts=["晚霞那张我最喜欢。","周六还是九点半见。","要不早上六点出发？","闹钟响了，醒的是隔壁的猫。","记得带上胶卷，山上没有卖的。","1"];
        Observed Row(string key,int sec,bool mine,string text)=>new("bt","check-"+key,now+sec*1000L,mine,text);
        void Inject(params Observed[] rows){sim.Inbox=rows;w.Connection.Signal();}
        w.SetLogicalSize(426,832);
        await wait("innerWidth>=425 && innerWidth<=427 && innerHeight>820");
        Inject(Row("a",0,true,texts[0]),Row("b",7,false,"我也喜欢，特别是桥边那一张。"),
            Row("c",18,true,texts[1]),Row("d",23,true,texts[2]),Row("e",28,false,"说好的睡个懒觉呢？"),
            Row("f",33,true,texts[3]),Row("g",45,true,texts[4]),Row("h",55,false,"最后再选一张吧。"),
            Row("i",62,true,texts[5]));
        await wait("all('.msg').length===21 && $('m21') && !one('.tapback')");
        await js("""
            window.six=[13,15,16,18,19,21];
            window.shape=()=>six.map(i=>{const r=box('#m'+i+' .bubble');return [r.width,r.height]});
            window.orig=JSON.stringify(shape());window.lastBody=one('#m21 .bodyText');
            window.onBottom=()=>Math.abs(pane.scrollHeight-pane.scrollTop-pane.clientHeight)<2;
            window.safeBadges=()=>all('.tapback').every(el=>{
              const b=el.getBoundingClientRect(),p=el.closest('.bubble'),t=p.querySelector('.bodyText').getBoundingClientRect();
              const r=p.getBoundingClientRect(),row=p.closest('.msg').getBoundingClientRect();
              const cx=b.left+b.width*23/40,cy=b.top+b.height*17/40,radius=b.width*.4;
              const clear=Math.hypot(Math.max(0,t.left-cx),Math.max(0,t.top-cy))-radius;
              const br=Math.min(r.width/2,r.height/2,parseFloat(getComputedStyle(p).borderTopLeftRadius));
              const overlap=br+radius-Math.hypot(r.left+br-cx,r.top+br-cy);
              return b.left>4 && b.right<innerWidth && clear>=.3 && overlap>=2 && b.top<r.top && b.bottom>r.top &&
                b.top>=row.top-.6 && !el.closest('.bodyText') && el.querySelectorAll('svg').length===1
            });
            typeIn(draft,'草稿保留');draft.setSelectionRange(1,3);toBottom();
            """);
        for(int i=0;i<6;i++)
        {
            Inject(Row("add"+i,70+i,false,words[i]+" “1”"));
            await wait($"one('#m21 .tapback')?.dataset.kind==='{kinds[i]}'");
            await check("all('.tapback').length===1 && lastBody===one('#m21 .bodyText') && all('.msg').length===21 && onBottom()");
        }
        Inject(Row("replay",74,false,"小岛 questioned “1”"),
            Row("late-remove",79,false,"Removed an exclamation from “1”"),
            Row("signal",80,false,"好的。"));
        await wait("all('.msg').length===22");
        await check("one('#m21 .tapback').dataset.kind==='question' && !one('#rows').innerText.includes('Removed') && !one('#rows').innerText.includes('questioned')");
        Inject(Row("remove",81,false,"Removed a question mark from “1”"));
        await wait("!one('.tapback')");
        await check("lastBody===one('#m21 .bodyText') && draft.value==='草稿保留' && draft.selectionStart===1 && draft.selectionEnd===3");
        await check("JSON.stringify(shape())===orig && onBottom() && all('.msg').length===22");
        await js("typeIn(draft,'');draft.blur()");
        Inject(words.Select((t,i)=>Row("example"+i,90+i,false,t+" “"+texts[i]+"”")).ToArray());
        await wait("all('.tapback').length===6 && onBottom()");
        await js("window.kinds=['heart','like','dislike','laugh','emphasis','question']");
        await check("safeBadges() && okBounds() && JSON.stringify(shape())===orig");
        await check("six.every((id,i)=>{let el=one('#m'+id+' .tapback');return el.dataset.kind===kinds[i] && el.getAttribute('aria-label').includes('小岛') && !el.closest('button') && el.textContent===''} )");
        await check("all('.tapback linearGradient').length===6 && new Set(all('.tapback linearGradient').map(g=>g.id)).size===6");
        await check("!one('[data-glass-toast]') && !$('latest') && !one('#rows').innerText.includes('Loved')");
        await capture("tapbacks-light");
        await js("pref('theme','dark')");
        await wait("pane.classList.contains('dark') && onBottom()");
        await capture("tapbacks-dark");
        await js("""
            window.copied='';
            Object.defineProperty(navigator,'clipboard',{configurable:true,value:{writeText:async t=>{window.copied=t}}});
            one('#m21 .extras button').click();
            """);
        await wait("copied==='1'");
        await js("$('find').click()");
        await wait("$('query')");
        await js("typeIn($('query'),'Removed a')");
        await wait("!!$('blank') && !one('.msg')");
        await js("typeIn($('query'),'晚霞')");
        await wait("all('.msg').length===1 && one('#m13 .tapback')?.dataset.kind==='heart'");
        await check("one('.bodyText').textContent==='晚霞那张我最喜欢。' && one('.bodyText mark').textContent==='晚霞'");
        Inject(Row("search",99,false,"Liked “"+texts[0]+"”"));
        await wait("one('#m13 .tapback')?.dataset.kind==='like'");
        await js("one('#m13 .bubble').click()");
        await wait("!$('query') && all('.msg').length===22 && one('#m13 .tapback')?.dataset.kind==='like'");
        await js("pref('font',28);pref('reduceMotion',true);pref('reduceGlass',true);toBottom()");
        w.SetLogicalSize(360,520);
        await wait("innerWidth<=361 && pane.classList.contains('reduce') && pane.classList.contains('opaque') && getComputedStyle(draft).fontSize==='28px'");
        await js("toBottom()");
        await wait("onBottom() && safeBadges()");
        await check("okBounds() && all('.tapback').every(e=>getComputedStyle(e).animationName==='none')");
        await capture("tapbacks-compact");
        await js("pref('font',13);pref('theme','light');pref('reduceGlass',false);pref('reduceMotion',false)");
        await wait("getComputedStyle(draft).fontSize==='13px' && safeBadges()");
        await check("okBounds() && all('.tapback').length===6");
        await js("one('#m18').scrollIntoView({block:'center'});window.oldY=box('#m18').top");
        await wait("$('latest') && Math.abs(box('#m18').top-oldY)<2");
        Inject(Row("above",103,false,"Removed a like from “"+texts[0]+"”"));
        await wait("all('.tapback').length===5");
        await check("Math.abs(box('#m18').top-oldY)<2 && !$('latest').innerText.includes('新消息') && !one('[data-glass-toast]')");
        if(sim.Sent!=0)throw new Exception("接收点回时触发了发送");
    }
}
