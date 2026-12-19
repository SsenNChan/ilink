using System;
using System.Threading.Tasks;

namespace PokeDesk.Checks;
internal static partial class Program
{
    private static (int Seconds,bool Out,string Text)[] TypeSamples()=>new (int,bool,string)[]
    {
        (0,true,"去西湖拍照，手机还有32GB空间够吗？"),
        (12,false,"够用。记得把iCloud里的原片也留一份。"),
        (20,false,"相册链接在这里\nhttps://example.org/hangzhou/03?size=2"),
        (950,true,"明天几点出发？"),
        (961,false,"上午9:30在北山街见，顺着湖边走到曲院风荷。"),
        (965,false,"全程3.5公里，拍照加散步大约要90分钟。"),
        (984,true,"带上iPhone就够了吧？"),
        (994,false,"够了。湖边逆光的时候可以试试2倍焦距，拍一张Live Photo。"),
        (1100,true,"那午饭呢？"),
        (1110,false,"去Blue Lake吃三明治吧，靠窗能看见湖。"),
        (1120,true,"帮我把行程发给Alex。"),
        (1130,false,"好，周六9:30出发，11:30在Blue Lake见。")
    };

    private static async Task CheckTypography(Func<string,Task<string>> js,Func<string,Task> wait,
        Func<string,Task> assert,Func<string,bool,bool,bool,Task> font,Func<string,Task> capture)
    {
        bool strict=Environment.GetEnvironmentVariable("POKEDESK_CHECK_APPLE_FONTS")=="1";
        bool fallback=Environment.GetEnvironmentVariable("POKEDESK_CHECK_NO_PRIVATE_FONT")=="1";
        await js("""
            window.testRun=document.createElement('span');
            testRun.id='typeTest';
            testRun.style.cssText='position:fixed;left:0;bottom:0;white-space:pre;opacity:0;width:max-content;pointer-events:none';
            one('#m12 .bodyText').append(testRun);
            window.widthOf=s=>{testRun.textContent=s;return testRun.getBoundingClientRect().width};
            window.typeMeasures=()=>{
              const s=getComputedStyle(testRun),em=parseFloat(s.fontSize),field=getComputedStyle(draft);
              const han=widthOf('汉'.repeat(16))/16,cap=widthOf('H'.repeat(16))/16;
              const space=widthOf('H H')-widthOf('HH');
              const gap=mid=>(widthOf('中'+mid+'文')-widthOf('中文')-widthOf(mid.trim()))/2;
              const m={em,han,cap,space,alpha:gap('H'),number:gap('7'),explicit:gap(' H '),double:gap('  H  '),
                auto:s.textAutospace,letter:s.letterSpacing,weight:s.fontWeight,features:s.fontFeatureSettings,
                matchesDraft:['fontSize','fontFamily','fontWeight','fontFeatureSettings','letterSpacing','textAutospace']
                    .every(key=>s[key]===field[key])};
              testRun.textContent='今天iPhone有7条信息。';
              testRun.getBoundingClientRect();
              return m;
            };
            window.measureOK=({em,han,cap,space,alpha,number,explicit,double,auto,matchesDraft})=>
              matchesDraft && auto==='normal' && Math.abs(alpha-em/8)<.025 && Math.abs(number-em/8)<.025 &&
              Math.abs(explicit-space)<.025 && Math.abs(double-2*space)<.04 && han>0 && cap>0;
            window.appleOK=({em,han,cap,letter,weight,features})=>{
              // H 的 advance 分别是 Text Regular 1520、Display Regular 1432（UPM 2048）。
              const normal=[-12,-22,-32,-40,-47,-149/3,-157/3,37,34.5,32,31,30,29,28,27,26][em-13];
              const expected=em*((em<20?1520:1432)+normal)/2048;
              return weight==='435' && features.includes('pd'+em) && Math.abs(han-em)<.025 &&
                Math.abs(cap-expected)<.01 && Math.abs(parseFloat(letter)-normal*em/2048)<.001;
            };
            toBottom();typeIn(draft,'记得提醒我给iPhone充电。');
            """);
        await wait("!$('send').disabled && draft.value.includes('iPhone')");
        if(strict)await assert("pane.dataset.han==='ui' && pane.dataset.sfText && pane.dataset.sfDisplay");
        if(fallback)await assert("!pane.dataset.han && [...document.fonts].some(f=>f.family==='Desk Han'&&f.status==='error')");
        foreach(int size in new[]{13,14,15,16,17,18,19,20,21,22,23,24,25,26,27,28,16})
        {
            await js($"pref('font',{size})");
            await wait($"getComputedStyle(draft).fontSize==='{size}px' && document.fonts.status==='loaded'");
            Console.WriteLine("TYPE "+await js("window.measurement=typeMeasures()"));
            await assert("measureOK(measurement) && okBounds()");
            if(strict)await assert("appleOK(measurement)");
            if(size is 13 or 16 or 19 or 20 or 28)
            {
                await font("#typeTest",true,true,size>=20);
                await font("#draft",true,true,size>=20);
            }
        }
        if(strict)
        {
            await js("widthOf('龘鱻靐麤喆璟祎');void testRun.offsetWidth");
            await wait("document.fonts.status==='loaded'");
            await font("#typeTest",true,false,false);
            await assert("Math.abs(widthOf('龘鱻靐麤喆璟祎')/7-16)<.025");
            using var core=DesktopFonts.Open(DesktopFonts.Core,true);
            if(core is {Length:<5_000_000})
                await assert("[...document.fonts].some(f=>f.family.includes('Desk Extra')&&f.status==='loaded')");
        }
        await js("testRun.remove();toBottom()");
        await assert("all('#m5 .keepWord').some(n=>n.textContent==='曲院风荷' && n.getClientRects().length===1)");
        await assert("all('#m8 .keepWord').some(n=>n.textContent==='拍一张' && n.getClientRects().length===1)");
        await assert("one('#m12 .bodyText').textContent==='好，周六9:30出发，11:30在Blue Lake见。' && all('#m12 .keepWord').some(n=>n.textContent==='11:30')");
        await assert("one('#m3 a').textContent==='https://example.org/hangzhou/03?size=2' && getComputedStyle(one('#m3 a')).textAutospace==='no-autospace'");
        await assert("getComputedStyle(one('#m12 .bodyText')).textAutospace==='normal' && all('.bodyText').every(b=>b.scrollWidth<=b.clientWidth+1)");
        await font("#m12 .bodyText",true,true,false);
        await font("#m3 a",false,true,false);
        await js("toBottom()");
        await capture(fallback?"mixed-fallback":"mixed-type");
        if(!fallback)
        {
            await js("pref('theme','dark')");
            await wait("pane.classList.contains('dark')");
            await capture("mixed-dark");
        }
        await js("""
            window.original='用iPhone约Alex  9:30见，电量85%。\n保存 A B 和 3.5 公里。';
            typeIn(draft,original);
            draft.setSelectionRange(1,7);
            draft.dispatchEvent(new CompositionEvent('compositionstart',{bubbles:true}));
            pressKey(draft,'Enter',{isComposing:true});
            """);
        await assert("draft.value===original && draft.value.slice(draft.selectionStart,draft.selectionEnd)==='iPhone' && !$('confirm')");
        await js("draft.dispatchEvent(new CompositionEvent('compositionend',{bubbles:true}));typeIn(draft,'');$('find').click()");
        await wait("$('query')");
        await js("typeIn($('query'),'在Blue')");
        await wait("one('#rows mark') && $('query').value==='在Blue'");
        await assert("one('#rows mark').textContent==='在Blue' && one('#rows .bodyText').textContent.endsWith('在Blue Lake见。')");
        await font("#query",true,true,false);
        await js("""
            const r=document.createRange(); r.selectNodeContents(one('#rows .bodyText'));
            getSelection().removeAllRanges();getSelection().addRange(r);
            """);
        await assert("String(getSelection())==='好，周六9:30出发，11:30在Blue Lake见。'");
    }
}
