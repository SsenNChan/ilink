import {memo,startTransition,useLayoutEffect,useRef,useState,type KeyboardEvent,type MouseEvent} from 'react'
import {Menu,MenuContent,MenuContextTrigger,MenuItem,MenuSeparator} from '@ui-sdk/react/menu'
import {GlassButton} from '@/components/liquid-glass'
import {ContextCard,Icon,Portrait} from './Controls'
import {$,copy,displayName,endSearch,focus,insert,opaque,overlay,post,read,timeline,useDesk,type Entry,type Anchor} from './session'
import {dateOf,timeOf,messageText,useCalendar} from './text'
import {observeBubble} from './corners'
import {observeChat} from './popup-backdrop'
import {Tapback} from './Tapback'

function close(a:Entry|undefined,b:Entry|undefined){
  return a&&b&&a.mine===b.mine&&Math.abs(a.at-b.at)<120000&&dateOf(a.at)===dateOf(b.at)&&!['failed','unknown','sending'].includes(a.state)
}
function Receipt({item}:{item:Entry}){
  const done=item.state==='submitted'
  const label=done?(item.source==='link'?'已交给手机连接':'已交给 iPhone'):
    item.state==='failed'?'未发送，点击放回输入框':item.state==='sending'?'正在提交':'结果待核对，请先在 iPhone 上确认'
  return <div className="receipt" data-state={item.state}>
    {item.state==='failed'?
      <button aria-label={label} onClick={()=>read().draft===item.body?focus('draft'):insert(item.body,true)}><Icon name="exclaim"/></button>:
      <span role="img" aria-label={label}><Icon name={done?'tick':'exclaim'}/></span>}
  </div>
}
const Message=memo(function Message({item,prev,next,term,name,current}:{item:Entry;prev?:Entry;next?:Entry;term:string;name:string;current:boolean;day:number}){
  const bubble=useRef<HTMLDivElement>(null)
  const previousMark=useRef(item.tapback?.kind)
  const pop=!!item.tapback&&item.tapback.kind!==previousMark.current
  useLayoutEffect(()=>{previousMark.current=item.tapback?.kind},[item.tapback])
  useLayoutEffect(()=>{if(bubble.current)messageText(bubble.current,item.body,term)},[item.body,term])
  const dayLabel=dateOf(item.at),clock=timeOf(item.at),stamp=dayLabel+' '+clock
  const heading=!prev||term&&clock!==timeOf(prev.at)||item.at-prev.at>=300000||dayLabel!==dateOf(prev.at)
  const end=!!term||!close(item,next)
  const single=item.body.length<=2&&Array.from(item.body).length===1
  const classes=['msg',item.mine?'self':'',end?'end':'',!term&&close(prev,item)?'next':'',current?'current':'',single?'single':'',
    item.tapback?'marked':'',pop?'newMark':''].join(' ')
  const showReceipt=item.mine&&!term&&(['failed','unknown','sending'].includes(item.state)||!next&&item.state==='submitted')
  const hint=term?stamp+'，查看上下文':(item.mine?'我':name)+'，'+stamp
  const locate=()=>{if(term&&read().term.trim()===term&&!String(window.getSelection()))endSearch(item.id)}
  return <>
    {heading&&<div className="stamp"><span>{dayLabel}</span> {clock}</div>}
    <div id={'m'+item.id} data-mid={item.id} className={classes} data-state={item.state}>
      <div className="bubble" ref={observeBubble} aria-label={hint} dir="auto" tabIndex={term?0:-1}
        onClick={locate} onKeyDown={e=>{if(e.target===e.currentTarget&&e.key==='Enter'){e.preventDefault();locate()}}}>
        <div className="bodyText" ref={bubble}/>
        {item.tapback&&<Tapback key={item.tapback.kind} mark={item.tapback} id={item.id} name={name}/>}
      </div>
      <div className="extras" data-glass-skip="">
        <button className="icon" aria-label="复制消息" tabIndex={-1}
          onMouseDown={e=>e.preventDefault()} onClick={()=>copy(item.body)}><Icon name="copy"/></button>
        <span className="rowtime">{timeOf(item.at)}</span>
      </div>
    </div>
    {showReceipt&&<Receipt item={item}/>}
  </>
})
function selectedText(item:Entry){
  const selection=window.getSelection(),box=$('m'+item.id)
  return selection&&box&&box.contains(selection.anchorNode)&&box.contains(selection.focusNode)?String(selection):''
}

// 以稳定的消息 ID 划分离屏批次。滑动一条或在前面加载一页时，中间的气泡可继续复用。
function batches(items:Entry[]){
  const parts:{key:string;start:number;end:number}[]=[]
  const seen=new Set<number>()
  for(let start=0;start<items.length;){
    const group=Math.floor((items[start].id-1)/16)
    let end=start+1
    while(end<items.length&&Math.floor((items[end].id-1)/16)===group)end++
    // 补同步的记录可能打断同一批次，保持每一段的 React key 唯一。
    parts.push({key:seen.has(group)?group+'-'+items[start].id:String(group),start,end})
    seen.add(group)
    start=end
  }
  return parts
}
const Rows=memo(function Rows({items,term,name,hit}:{items:Entry[];term:string;name:string;hit:number}){
  const day=useCalendar()
  const [action,setAction]=useState<{row:Entry;text:string}|null>(null)
  function open(e:MouseEvent<HTMLDivElement>|KeyboardEvent<HTMLDivElement>){
    let n=(e.target as Element).closest<HTMLElement>('[data-mid]')
    if(!n&&e.type==='keydown')n=document.querySelector<HTMLElement>('#rows .msg:last-of-type')
    const row=items.find(item=>item.id===Number(n?.dataset.mid))
    if(!row){e.preventDefault();e.stopPropagation();return}
    setAction({row,text:selectedText(row)})
  }
  return <Menu>
    <MenuContextTrigger id="rows" className={term?'searching':''}
      onContextMenuCapture={open} onKeyDownCapture={e=>{if(e.key==='ContextMenu'||e.key==='F10'&&e.shiftKey)open(e)}}>
      {/* 原库按相交矩形跳过整组离屏消息，滚动时不必逐条检查全部记录。 */}
      {batches(items).map(({key,start,end})=>{
        return <div key={key} className="batch">
          {items.slice(start,end).map((m,j)=>{
            const i=start+j
            return <Message key={m.id} day={day} item={m} next={items[i+1]} prev={items[i-1]} name={name} term={term} current={!!term&&hit===i}/>
          })}
        </div>
      })}
    </MenuContextTrigger>
    <MenuContent aria-label="消息操作" finalFocus="none" render={ContextCard()}>
      {action&&<>
        <span className="menuStamp">{dateOf(action.row.at)} {timeOf(action.row.at)}</span>
        <MenuSeparator className="mx-2 my-1 h-px bg-current/10"/>
        {action.text&&<MenuItem onSelect={()=>copy(action.text)}><Icon name="copy"/>复制所选文字</MenuItem>}
        <MenuItem onSelect={()=>copy(action.row.body)}><Icon name="copy"/>复制整条消息</MenuItem>
        {action.row.mine&&<MenuItem onSelect={()=>insert(action.row.body,true)}><Icon name="edit"/>放入输入框</MenuItem>}
        {term&&<MenuItem onSelect={()=>endSearch(action.row.id)}><Icon name="chat"/>查看上下文</MenuItem>}
      </>}
    </MenuContent>
  </Menu>
})

function near(p:HTMLElement){return p.scrollHeight-p.scrollTop-p.clientHeight<48}
// 保留鼠标拖动滚动条的操作。滑块覆盖在窗口里侧，避开系统缩放区域，
// 不占用内容宽度，也不需要用动画来表示卷动位置。
function firstVisible(nodes:NodeListOf<HTMLElement>,top:number){
  let low=0,high=nodes.length
  while(low<high){
    const m=(low+high)>>>1
    if(nodes[m].getBoundingClientRect().bottom<=top)low=m+1
    else high=m
  }
  return low
}
function ScrollThumb(){
  const ref=useRef<HTMLDivElement>(null)
  const drag=useRef({offset:0,ratio:1})
  useLayoutEffect(()=>{
    const thumb=ref.current!,root=document.documentElement
    function place(){
      const h=root.clientHeight,length=root.scrollHeight,range=length-h
      thumb.hidden=range<2
      if(range<2)return
      const track=h-16,size=Math.max(28,track*h/length)
      drag.current.ratio=range/(track-size)
      const y=root.scrollTop/drag.current.ratio
      thumb.style.height=size+'px'
      thumb.style.transform='translateY('+y+'px)'
    }
    const observer=new ResizeObserver(place)
    observer.observe(document.body)
    window.addEventListener('scroll',place,{passive:true})
    window.addEventListener('resize',place)
    place()
    return ()=>{observer.disconnect();window.removeEventListener('scroll',place);window.removeEventListener('resize',place)}
  },[])
  return <div ref={ref} className="scrollThumb" data-glass-skip="" aria-hidden="true"
    onPointerDown={e=>{
      if(e.button!==0)return
      e.preventDefault()
      drag.current.offset=e.clientY-e.currentTarget.getBoundingClientRect().top
      e.currentTarget.setPointerCapture(e.pointerId)
    }}
    onPointerMove={e=>{
      if(e.currentTarget.hasPointerCapture(e.pointerId))
        document.documentElement.scrollTop=(e.clientY-8-drag.current.offset)*drag.current.ratio
    }}/>
}
export function Messages(){
  const v=useDesk('contact','page','hit','prefs','thread'),{contact,hit,prefs}=v
  // 先排版一屏和向上的缓冲区。整页数据已在本地，滚动、搜索和定位不需要再请求。
  const [first,setFirst]=useState(()=>{
    const page=v.page
    const count=Math.max(24,Math.ceil(innerHeight/(prefs.font*2.67))+8)
    if(page.rows.length<=count||page.query||page.focus||page.newer||timeline.restore)return null
    return {source:page,preview:{...page,rows:page.rows.slice(-count)}}
  })
  const page=first?.source===v.page?first.preview:v.page
  useLayoutEffect(()=>{
    if(!first)return
    let idle=0
    const frame=requestAnimationFrame(()=>{
      idle=requestIdleCallback(()=>startTransition(()=>setFirst(null)),{timeout:120})
    })
    return ()=>{cancelAnimationFrame(frame);cancelIdleCallback(idle)}
  },[first])
  const name=displayName(v)
  // 让浏览器自己的滚动坐标进入原库的采样键。固定控件每次滚动都能在下一次
  // requestAnimationFrame 读取新背景，不会命中静态背景 120 ms 的复用分支。
  const surface=document.documentElement
  const rows=useRef<NodeListOf<HTMLElement>|null>(null)
  const tracking=useRef({sticky:true,top:0,bottom:0,timer:0,unread:0,position:null as Anchor|null})
  const [jump,setJump]=useState({visible:false,count:0})
  const prev=useRef<typeof page|null>(null)
  const sizes=useRef({w:0,h:0,pane:0})
  const update=()=>{
    const p=surface
    const s=tracking.current;s.sticky=near(p)&&!read().page.newer
    const shell=$('app')!
    shell.classList.toggle('underTop',p.scrollTop>1)
    if(s.sticky&&!read().page.query)s.unread=0
    const visible=!s.sticky&&!read().page.query
    setJump(old=>old.visible===visible&&old.count===s.unread?old:{visible,count:s.unread})
  }
  const bottom=()=>{
    surface.scrollTop=surface.scrollHeight;update()
  }
  const latest=()=>{
    if(!read().page.newer)return bottom()
    timeline.restore={bottom:true,top:0}
    post('latest')
  }
  const capture=():Anchor=>{
    const p=surface
    if(near(p)&&!read().page.newer)return {bottom:true,top:0}
    const top=tracking.current.top
    const nodes=rows.current??=p.querySelectorAll<HTMLElement>('#rows .msg')
    const n=nodes[firstVisible(nodes,top+1)]
    return {bottom:false,id:n?.id,y:n?n.getBoundingClientRect().top-top:0,top:p.scrollTop}
  }
  const restore=(a:Anchor)=>{
    const p=surface
    if(a.bottom)return bottom()
    const node=a.id&&$(a.id)
    if(node)p.scrollTop+=node.getBoundingClientRect().top-tracking.current.top-(a.y||0)
    else p.scrollTop=a.top
    update()
  }
  const center=(node:HTMLElement)=>{
    const p=surface,s=tracking.current
    const box=node.getBoundingClientRect()
    const available=p.clientHeight-s.top-s.bottom
    // 标题、工具和撰写栏固定在视口，定位时扣除它们占用的高度。
    p.scrollTop+=box.top-s.top-Math.max(0,(available-box.height)/2)
    update()
  }
  const measure=()=>{
    const s=tracking.current,root=surface
    const upper=$('upper')!,pane=upper.offsetWidth,top=upper.offsetHeight,bottomSize=document.querySelector('footer')!.offsetHeight
    if(top===s.top&&bottomSize===s.bottom&&sizes.current.w===innerWidth&&sizes.current.h===innerHeight&&sizes.current.pane===pane)return
    if(top!==s.top)root.style.setProperty('--top',top+'px')
    if(bottomSize!==s.bottom)root.style.setProperty('--bottom',bottomSize+'px')
    s.top=top;s.bottom=bottomSize
    sizes.current={w:innerWidth,h:innerHeight,pane}
    if(s.sticky)bottom();else if(s.position && !read().page.query)restore(s.position)
    update()
  }
  useLayoutEffect(()=>{
    timeline.capture=capture;timeline.bottom=latest
    timeline.incoming=n=>{tracking.current.unread+=n;update()}
    const observer=new ResizeObserver(measure)
    for(const el of [$('upper')!,document.querySelector('footer')!,document.body])observer.observe(el)
    window.addEventListener('resize',measure)
    window.addEventListener('scroll',onScroll,{passive:true})
    measure()
    return ()=>{observer.disconnect();window.removeEventListener('resize',measure);window.removeEventListener('scroll',onScroll);clearTimeout(tracking.current.timer)}
  },[])
  useLayoutEffect(()=>{
    const s=tracking.current,old=prev.current
    rows.current=null
    const last=page.rows.at(-1),before=old?.rows.at(-1)
    const changed=old?.query!==page.query
    const fresh=last&&before&&last.id!==before.id&&!changed&&!old?.newer&&!page.newer&&last.at>=before.at
    const more=old&&page.rows.length>old.rows.length&&!fresh&&!changed
    const pinned=s.sticky
    measure()
    const target=page.focus&&$('m'+page.focus)
    if(target&&old!==page){
      center(target)
      target.classList.remove('flash');void target.offsetHeight;target.classList.add('flash')
    }else if(old!==page&&timeline.restore&&!page.query&&page.rows.length){
      restore(timeline.restore);timeline.restore=null
    }else if(!old||changed||!old.rows.length||!more&&(pinned||fresh&&last.mine)){
      bottom()
      if(fresh&&!page.query&&!last.mine){
        const node=$('m'+last.id)
        node?.classList.add('arrived')
      }
    }else if(s.position)restore(s.position)
    if(fresh&&!page.query&&!pinned&&!last.mine){
      const ix=page.rows.findIndex(r=>r.id===before.id)
      s.unread+=ix<0?1:page.rows.slice(ix+1).filter(r=>!r.mine).length
    }
    prev.current=page
    update()
    s.position=capture()
  },[page,prefs.font])
  useLayoutEffect(()=>{
    if(!page.query||!page.rows[hit])return
    const node=$('m'+page.rows[hit].id)
    const box=node?.getBoundingClientRect()
    if(node&&box&&(box.top<tracking.current.top||box.bottom>innerHeight-tracking.current.bottom))
      center(node)
  },[hit,page])
  function onScroll(){
    const s=tracking.current
    if(sizes.current.w!==innerWidth||sizes.current.h!==innerHeight)measure()
    update()
    s.position=capture()
    const log=$('history')!
    log.classList.add('scrolling')
    clearTimeout(s.timer);s.timer=window.setTimeout(()=>log.classList.remove('scrolling'),650)
  }
  const empty=!page.rows.length
  return <main>
    <div id="history" role="log" tabIndex={0} aria-label={'与 '+name+' 的对话'} aria-live="off">
      {/* 弹窗和遮罩已从玻璃取景中排除。底层的聊天控件仍然需要采样消息。 */}
      {!empty?<div id="content" ref={observeChat} data-glass-skip={opaque(prefs)?'':undefined}>
        {page.total>v.page.rows.length+(page.newer??0)&&<button id="older" className="plain" onClick={()=>post('more')}>{page.query?'加载更早的结果':'加载更早的消息'}</button>}
        <Rows name={name} items={page.rows} hit={hit} term={page.query}/>
        {!!page.newer&&<button id="later" className="plain" onClick={()=>post('later')}>加载较新的消息</button>}
      </div>:<section id="blank">
        {v.thread<0?<Icon name="chat"/>:page.query?<Icon name="find"/>:<Portrait card={contact}/>}
        <h1 id="blankTitle">{page.query?'没有找到消息':name}</h1>
        {v.thread<0?<button className="newChat" onClick={()=>overlay('new')}>新建信息</button>:<p>{page.query?'换个关键词试试。':'发送第一条信息，开始对话。'}</p>}
      </section>}
      <ScrollThumb/>
    </div>
    {jump.visible&&<div className="jump" data-glass-skip=""><GlassButton id="latest" tint={opaque(prefs)?1:undefined} aria-label="回到最新消息"
       icon={<Icon name="down"/>} className={jump.count?'barGlass':'barGlass w-10 px-0!'} onClick={()=>{latest();focus('draft')}}>
       {jump.count?jump.count+' 条新消息':null}
    </GlassButton></div>}
    <span className="sr-only" role="status">{jump.count?jump.count+' 条新消息':''}</span>
  </main>
}
