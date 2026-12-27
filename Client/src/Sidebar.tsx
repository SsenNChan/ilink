import {memo,useCallback,useLayoutEffect,useMemo,useRef,useState,type CSSProperties,type PointerEvent as PEvent} from 'react'
import {Menu,MenuContent,MenuContextTrigger,MenuItem} from '@ui-sdk/react/menu'
import {GlassButton,GlassButtonGroup,GlassButtonGroupItem as Item} from '@/components/liquid-glass'
import {GlassDialog,GlassDialogContent,GlassDialogTitle} from '@/components/liquid-glass/glass-dialog'
import {GlassMenu,GlassMenuTrigger,GlassMenuContent,GlassMenuItem,GlassMenuSeparator} from '@/components/liquid-glass/glass-menu'
import {GlassInput} from '@/components/liquid-glass/glass-input'
import {ContextCard,Icon,Portrait,ScrollEdge,Toggle} from './Controls'
import {browse,change,copy,focus,hideList,moreHits,newThread,overlay,post,selectThread,setting,settings,threadAction,useDesk,windowAction,type Thread,type Filter,type Overlay} from './session'
import {dateOf,timeOf,useCalendar} from './text'

function when(at:number){
  if(!at)return ''
  const d=new Date(at),today=dateOf(at)
  if(today==='今天')return timeOf(at)
  if(today==='昨天'||today.startsWith('星期'))return today
  return d.getFullYear()+'/'+(d.getMonth()+1)+'/'+d.getDate()
}
function label(t:Thread){return t.name||t.number}
function person(t:Thread){return <Portrait card={t} lazy/>}
function DragZone({children,className}:{children:React.ReactNode;className:string}){
  const drag=useRef<{id:number;x:number;y:number;moving:boolean}|null>(null)
  return <div className={className} onDoubleClick={e=>{if(e.target===e.currentTarget)windowAction('max')}}
    onPointerDown={e=>{
      if(e.target!==e.currentTarget||e.button!==0)return
      drag.current={id:e.pointerId,x:e.screenX,y:e.screenY,moving:false}
      e.currentTarget.setPointerCapture(e.pointerId)
    }} onPointerMove={e=>{
      const d=drag.current
      if(!d||d.id!==e.pointerId||!(e.buttons&1))return
      const dx=Math.round(e.screenX-d.x),dy=Math.round(e.screenY-d.y)
      if(!d.moving&&Math.max(Math.abs(dx),Math.abs(dy))<3)return
      post('dragWindow',null,{dx,dy,start:!d.moving});d.moving=true
    }} onPointerUp={()=>drag.current=null} onLostPointerCapture={()=>drag.current=null}>{children}</div>
}
export function Lamps(){
  const {prefs,maximize}=useDesk('prefs','maximize')
  const close=prefs.tray?'隐藏到托盘':'退出'
  return <DragZone className="windowButtons">
    <button id="close" aria-label={close} onClick={()=>windowAction('close')}><Icon name="close"/></button>
    <button id="min" aria-label="最小化" onClick={()=>windowAction('min')}><Icon name="min"/></button>
    <button id="max" aria-label={maximize?'还原':'最大化'}
      onClick={()=>windowAction('max')}><Icon name={maximize?'restore':'max'}/></button>
  </DragZone>
}
const filters:{key:Filter;label:string;icon:string}[]=[{key:'all',label:'所有信息',icon:'chat'},{key:'unread',label:'未读信息',icon:'mail'}]
const FilterMenu=memo(function FilterMenu(){
  const {filter,threads}=useDesk('filter','threads')
  const unread=threads.filter(t=>t.unread&&!t.muted).length
  return <div className="filterWrap">
    <GlassMenu>
      <GlassButtonGroup aria-label="筛选会话" className="sideTools barGlass border-0!" material="clear">
        <GlassMenuTrigger asChild><Item id="filters" aria-label="筛选会话" className="w-8 px-0!">
          <Icon name={filter==='all'?'filter':'mail'}/>
        </Item></GlassMenuTrigger>
      </GlassButtonGroup>
      <GlassMenuContent side="bottom" sideOffset={9} align="end" className="toolMenu" aria-label="筛选会话">
        {filters.map(f=><GlassMenuItem key={f.key} onSelect={()=>{browse('');change({filter:f.key})}}>
          <Icon name={f.icon}/>{f.label}{filter===f.key&&<span className="choiceTick"><Icon name="tick"/></span>}
        </GlassMenuItem>)}
        <GlassMenuSeparator/>
        <GlassMenuItem onSelect={()=>overlay('new')}><Icon name="compose"/>新建信息</GlassMenuItem>
        <GlassMenuItem onSelect={()=>settings('general')}><Icon name="settings"/>设置</GlassMenuItem>
        <GlassMenuItem onSelect={hideList}><Icon name="sidebar"/>隐藏边栏</GlassMenuItem>
      </GlassMenuContent>
    </GlassMenu>
    {unread>0&&<span className="filterBadge">{unread>99?'99+':unread}</span>}
  </div>
})
const ThreadButton=memo(function ThreadButton({t,selected,grid,dragStart,drop}:{t:Thread;selected:boolean;grid:boolean;day:number;dragStart:(id:number)=>void;drop:(id:number)=>void}){
  const title=label(t)
  return <button data-thread={t.id} aria-pressed={selected} aria-label={title+(t.unread?'，'+t.unread+' 条未读':'')}
    className={'threadItem '+(grid?'pinItem':'regularItem')+(selected?' chosen':'')} draggable
    onDragStart={e=>{dragStart(t.id);e.dataTransfer.effectAllowed='move';e.dataTransfer.setData('application/x-ilink-thread',String(t.id))}}
    onDragOver={e=>{if(grid)e.preventDefault()}} onDrop={e=>{if(grid){e.preventDefault();e.stopPropagation();drop(t.id)}}}
    onClick={()=>selectThread(t.id)}>
    <span className="avatarSlot">{person(t)}{t.unread>0&&<i className="unreadDot"/>}
      {t.muted&&<span className="railMute"><Icon name="mute"/></span>}</span>
    <span className="threadText">
      <span className="threadTop">{t.muted&&<Icon name="mute"/>}<span className="threadName" dir="auto">{title}</span>
        {!grid&&<time>{when(t.at)}</time>}</span>
      {!grid&&<span className="threadPreview" dir="auto">{t.hasDraft&&!selected?<><b>草稿 </b>{t.draftLine}</>:t.preview||'新信息'}</span>}
    </span>
  </button>
})
function ThreadPopup({t}:{t:Thread}){
  const act=(action:string)=>()=>threadAction(t.id,action)
  return <MenuContent aria-label="对话操作" finalFocus="none" render={ContextCard()}>
    <MenuItem onSelect={act(t.pinned?'unpin':'pin')}><Icon name="pin"/>{t.pinned?'取消置顶':'置顶'}</MenuItem>
    <MenuItem onSelect={act(t.unread?'read':'unread')}><Icon name="mail"/>{t.unread?'标记为已读':'标记为未读'}</MenuItem>
    <MenuItem onSelect={act('mute')}><Icon name={t.muted?'bell':'mute'}/>{t.muted?'显示提醒':'隐藏提醒'}</MenuItem>
    <MenuItem onSelect={()=>copy(t.number)}><Icon name="copy"/>{t.number.includes('@')?'复制地址':'复制号码'}</MenuItem>
  </MenuContent>
}
function Match({text,term}:{text:string;term:string}){
  const at=text.toLocaleLowerCase().indexOf(term)
  return at<0?text:<>{text.slice(0,at)}<mark>{text.slice(at,at+term.length)}</mark>{text.slice(at+term.length)}</>
}
export function Sidebar(){
  const day=useCalendar()
  const {threads,thread,rev,route,prefs,filter,globalTerm,hits,looking,hasMoreHits,sidebarOpen,overlay:dialog,section,confirm,search}=useDesk('threads','thread','rev','route','prefs','filter','globalTerm','hits','looking','hasMoreHits','sidebarOpen','overlay','section','confirm','search')
  const [menu,setMenu]=useState(-1),[drag,setDrag]=useState(-1),[split,setSplit]=useState(0)
  const [width,setWidth]=useState(innerWidth)
  const searching=!!globalTerm.trim(),term=globalTerm.trim().toLocaleLowerCase()
  // 只在没有会话或主动展开搜索时允许列表占满小窗口。缩放不改变显示偏好。
  const hidden=thread>=0&&prefs.sidebarHidden&&!sidebarOpen
  const expanded=sidebarOpen||thread<0||searching&&!hidden
  const cover=expanded&&width<660
  const maxWidth=Math.max(96,Math.min(460,width-prefs.chatMinimum))
  const size=hidden?0:cover?width:Math.min(maxWidth,split||(expanded?Math.max(270,prefs.sidebar):prefs.sidebar))
  const rail=!hidden&&!expanded&&(size<220||width<745&&!split)
  const actual=rail?prefs.railWidth:size
  const rows=useMemo(()=>threads.filter(t=>(filter!=='unread'||t.unread>0)&&(!term||(label(t)+' '+t.number+' '+t.preview+' '+t.draftLine).toLocaleLowerCase().includes(term)||t.endpoints?.some(e=>e.number.toLowerCase().includes(term)))),[threads,filter,term])
  const pinned=useMemo(()=>searching?[]:rows.filter(t=>t.pinned),[rows,searching])
  const regular=useMemo(()=>searching?rows:rows.filter(t=>!t.pinned),[rows,searching])
  const byId=useMemo(()=>{
    const index=new Map<number,Thread>()
    for(const t of threads){index.set(t.id,t);t.endpoints?.forEach(e=>index.set(e.id,t))}
    return index
  },[threads])
  const target=byId.get(menu)
  const composing=useRef(false)
  const list=useRef<HTMLDivElement>(null)
  useLayoutEffect(()=>{
    const resize=()=>setWidth(innerWidth)
    window.addEventListener('resize',resize)
    return ()=>window.removeEventListener('resize',resize)
  },[])
  useLayoutEffect(()=>{
    const root=document.documentElement
    root.style.setProperty('--side',(cover?0:actual)+'px')
    root.dataset.side=hidden?'none':cover?'cover':rail?'rail':'full'
    root.classList.toggle('noThread',thread<0)
    root.classList.toggle('emptyStart',thread<0&&!cover)
  },[actual,cover,hidden,rail,thread<0])
  useLayoutEffect(()=>{
    // 从托盘跳转时，等目标页面挂载后再报告，避免清除上一个会话的未读。
    const open=thread>=0&&!dialog&&!section&&!confirm&&!search&&!cover
    let frame=0
    function report(){
      cancelAnimationFrame(frame)
      if(!open||document.hidden)post('chatVisible',false,{thread,rev,route})
      else frame=requestAnimationFrame(()=>post('chatVisible',!document.hidden,{thread,rev,route}))
    }
    report()
    document.addEventListener('visibilitychange',report)
    return ()=>{cancelAnimationFrame(frame);document.removeEventListener('visibilitychange',report)}
  },[thread,rev,route,dialog,section,confirm,search,cover])
  useLayoutEffect(()=>{if(list.current)list.current.scrollTop=0},[filter,globalTerm])
  useLayoutEffect(()=>{
    if(thread<0||hidden||searching)return
    const el=list.current?.querySelector<HTMLElement>('[data-thread="'+thread+'"]')
    if(el&&list.current){
      const row=el.getBoundingClientRect(),visible=list.current.getBoundingClientRect()
      if(row.top<visible.top||row.bottom>visible.bottom)el.scrollIntoView({block:'nearest'})
    }
  },[thread,rail,hidden,searching])
  const dropBefore=useCallback((id:number)=>{
    if(drag>=0&&drag!==id)threadAction(drag,'move',id)
    setDrag(-1)
  },[drag])
  function button(t:Thread,grid:boolean){
    return <ThreadButton key={t.id} day={day} t={t} selected={thread===t.id} grid={grid} dragStart={setDrag} drop={dropBefore}/>
  }
  function resize(e:PEvent<HTMLDivElement>){
    if(e.currentTarget.hasPointerCapture(e.pointerId))setSplit(Math.max(96,Math.min(maxWidth,Math.round(e.clientX))))
  }
  function context(e:React.SyntheticEvent){
    const el=(e.target as Element).closest<HTMLElement>('[data-thread]')
    if(!el){e.preventDefault();e.stopPropagation();return}
    setMenu(Number(el.dataset.thread))
  }
  return <aside id="sidebar" aria-label="对话" hidden={hidden} style={{width:actual} as CSSProperties} data-glass-skip="">
    <DragZone className="sideTop">
      {cover&&<GlassButton id="composeList" aria-label="新建信息" className="barGlass w-10 px-0!" icon={<Icon name="compose"/>} onClick={()=>overlay('new')}/>}
      <FilterMenu/>
    </DragZone>
    <div className="sideSearch">
      <GlassInput id="sidebarSearch" className="sideSearchGlass w-full" placeholder="搜索" aria-label="搜索所有信息" clearLabel="清除搜索"
        value={globalTerm} maxLength={160} spellCheck={false} autoComplete="off" start={<Icon name="find"/>} onValueChange={value=>browse(value,composing.current)}
        onCompositionStart={()=>{composing.current=true}}
        onCompositionEnd={e=>{composing.current=false;browse((e.target as HTMLInputElement).value)}}
        onKeyDown={e=>{
          if(e.nativeEvent.isComposing)return
          if(e.key==='Escape'&&globalTerm){e.preventDefault();browse('')}
          if(e.key==='Enter'&&term){if(rows[0])selectThread(rows[0].id);else if(hits[0])selectThread(hits[0].thread,hits[0].id)}
        }}/>
    </div>
    {filter!=='all'&&<button className="activeFilter" onClick={()=>{change({filter:'all'});if(globalTerm)browse(globalTerm)}}>{filters.find(x=>x.key===filter)?.label}<Icon name="close"/></button>}
    <div className="threadScroll" ref={list} onDragEnd={()=>setDrag(-1)}>
      <Menu>
        <MenuContextTrigger className="threadList" onContextMenuCapture={context}
          onKeyDownCapture={e=>{if(e.key==='ContextMenu'||e.key==='F10'&&e.shiftKey)context(e)}}>
          {(pinned.length>0||drag>=0)&&<div id="pinned" aria-label="置顶对话" className={drag>=0?'dropping':''}
            onDragOver={e=>e.preventDefault()} onDrop={e=>{e.preventDefault();if(drag>=0)threadAction(drag,'pin');setDrag(-1)}}>
            {pinned.map(t=>button(t,true))}{drag>=0&&!pinned.length&&<span>拖到这里置顶</span>}
          </div>}
          <div id="regular" aria-label="普通对话" onDragOver={e=>e.preventDefault()} onDrop={e=>{e.preventDefault();if(drag>=0)threadAction(drag,'unpin');setDrag(-1)}}>
            {regular.map(t=>button(t,false))}
          </div>
        </MenuContextTrigger>
        {target&&<ThreadPopup t={target}/>}
      </Menu>
      {searching&&hits.length>0&&<div className="globalHits">
        <h3>信息</h3>
        {hits.map(h=>{
          const t=byId.get(h.thread)
          return t&&<button key={h.thread+'-'+h.id} onClick={()=>selectThread(h.thread,h.id)}>
            <span><b dir="auto">{label(t)}</b><time>{when(h.at)}</time></span><small dir="auto"><Match text={h.body} term={term}/></small>
          </button>
        })}
      </div>}
      {searching&&hasMoreHits&&<button className="nextMatches" disabled={looking} onClick={moreHits}>{looking?'正在搜索…':'显示更多信息'}</button>}
      {!rows.length&&!hits.length&&<div className="sidebarEmpty">{looking?'正在搜索…':term?'没有找到结果':filter==='unread'?'没有未读信息':'暂无对话'}
        {!searching&&filter==='all'&&<button onClick={()=>overlay('new')}>新建信息</button>}</div>}
    </div>
    {width>=660&&<div className="splitHandle" role="separator" tabIndex={0} aria-label="调整边栏宽度" aria-orientation="vertical"
      aria-valuenow={actual} aria-valuemin={96} aria-valuemax={maxWidth}
      onDoubleClick={()=>setting('sidebar',rail?302:prefs.railWidth)}
      onKeyDown={e=>{if(e.key==='ArrowLeft'||e.key==='ArrowRight'){e.preventDefault();setting('sidebar',Math.max(96,Math.min(maxWidth,actual+(e.key==='ArrowLeft'?-24:24))))}}}
      onPointerDown={e=>{if(e.button===0){e.preventDefault();e.currentTarget.setPointerCapture(e.pointerId)}}}
      onPointerMove={resize} onPointerCancel={()=>setSplit(0)} onPointerUp={e=>{
        if(split){setting('sidebar',split<220?prefs.railWidth:split);setSplit(0);change({sidebarOpen:false})}
        if(e.currentTarget.hasPointerCapture(e.pointerId))e.currentTarget.releasePointerCapture(e.pointerId)
      }}/>}
  </aside>
}

// 只折叠完整的中国大陆手机区号。仅靠相似的前缀或尾号不能确定收件人。
function addressKey(number:string){return /^\+86\d{11}$/.test(number)?number.slice(3):number.toLowerCase()}
function validAddress(s:string){
  if(!s.includes('@'))return /^(?:\+[1-9][0-9]{2,14}|[0-9]{3,24})$/.test(s)
  const [local,domain,extra]=s.split('@')
  if(extra!==undefined||s.length>254||!local||local.length>64||!domain?.includes('.'))return false
  if(!/^[A-Za-z0-9_+'%=-]+(?:\.[A-Za-z0-9_+'%=-]+)*$/.test(local))return false
  const labels=domain.split('.')
  return labels[labels.length-1].length>=2&&labels.every(label=>/^[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?$/.test(label))
}
type Recipient={name:string;number:string;photo:string;key:string;search:string}
function Write(){
  const {directory,threads}=useDesk('directory','threads')
  const [value,setValue]=useState(''),[picked,setPicked]=useState(''),[limit,setLimit]=useState(60)
  const term=value.trim().toLocaleLowerCase()
  const mail=term.includes('@')
  const raw=mail?value.trim().replace(/^(?:mailto|sip):/i,''):term.replace(/^tel:/,'').replace(/[ ().\-\u00a0\u200e\u200f\u202a-\u202e\u2066-\u2069\u2010\u2011]/g,'')
  const valid=validAddress(raw)
  const people=useMemo(()=>{
    const index=new Map<string,Recipient>()
    const add=(r:{name:string;number:string;photo?:string})=>{
      if(!validAddress(r.number))return
      const key=addressKey(r.number),prev=index.get(key)
      if(prev&&(prev.name||!r.name)&&(!r.photo||prev.photo))return
      index.set(key,{name:prev?.name||r.name,number:prev?.number||r.number,photo:prev?.photo||r.photo||'',key,
        search:(r.name+' '+r.number+' '+key).toLocaleLowerCase()})
    }
    for(const t of threads){
      add(t)
      t.endpoints?.forEach(e=>add({name:t.name,number:e.number,photo:t.photo}))
    }
    directory.rows.forEach(add)
    return index
  },[threads,directory.rows])
  const matches=useMemo(()=>{
    const key=valid?addressKey(raw):''
    const result:Recipient[]=[]
    // 完整号码固定为第一项，即使通讯录稍后才返回或另一个号码碰巧包含它。
    if(valid)result.push(people.get(key)??{number:raw,name:'',photo:'',key,search:''})
    for(const r of people.values()){
      if(r.key===key)continue
      if(!term||r.search.includes(term)||!mail&&raw&&r.number.includes(raw))result.push(r)
    }
    return result
  },[people,valid,term,raw,mail])
  const cursor=picked?matches.findIndex(r=>r.key===picked):mail&&!valid?-1:0
  useLayoutEffect(()=>{focus('recipient')},[])
  useLayoutEffect(()=>{
    if(cursor>=limit){setLimit(cursor+60);return}
    if(picked&&cursor>=0)document.getElementById('r'+cursor)?.scrollIntoView({block:'nearest'})
  },[picked,cursor,limit])
  const choose=(n=cursor)=>{if(matches[n])newThread(matches[n].number)}
  return <>
    <div className="toLine">
      <input id="recipient" autoComplete="off" spellCheck={false} aria-label="收件人" maxLength={512} value={value}
        role="combobox" aria-expanded={!!matches.length} aria-controls="recipients" aria-autocomplete="list"
        aria-activedescendant={term&&matches[cursor]?'r'+cursor:undefined}
        onChange={e=>{
          setPicked('');setLimit(60);setValue(e.target.value)
          const scroll=e.currentTarget.closest('.panelContent')
          if(scroll)scroll.scrollTop=0
        }} onKeyDown={e=>{
          if(e.nativeEvent.isComposing||e.keyCode===229)return
          if(e.key==='Enter'){e.preventDefault();if(term||picked)choose()}
          if(e.key==='ArrowDown'||e.key==='ArrowUp'){
            e.preventDefault()
            const start=term||picked?cursor:-1
            const n=Math.max(0,Math.min(matches.length-1,start+(e.key==='ArrowUp'?-1:1)))
            if(matches[n])setPicked(matches[n].key)
          }
        }}/>
      <button disabled={(!term&&!picked)||!matches[cursor]} onClick={()=>choose()} aria-label="打开对话"><Icon name="arrow"/></button>
    </div>
    <div className="peopleList">
      <div id="recipients" role="listbox" aria-label="收件人建议">
        {matches.slice(0,limit).map((t,i)=><button id={'r'+i} key={t.key} role="option" aria-selected={i===cursor&&!!(term||picked)}
          className={i===cursor&&(term||picked)?'picked':''} onClick={()=>choose(i)}>
          <Portrait card={t} lazy/>
          <span><b>{t.name||t.number}</b>{t.name&&<small>{t.number}</small>}</span>
        </button>)}
      </div>
      {matches.length>limit&&<button className="morePeople" onClick={()=>setLimit(v=>v+60)}>显示更多联系人</button>}
      {directory.loading&&<p>正在读取 iPhone 联系人…</p>}
      {!matches.length&&!directory.loading&&<p>{term?'没有匹配的联系人，请检查地址。':'输入电话号码或邮箱地址即可开始对话。'}</p>}
    </div>
  </>
}
function Details(){
  const {threads,thread}=useDesk('threads','thread')
  const t=threads.find(x=>x.id===thread)
  if(!t)return null
  return <div className="threadDetails">
    <Portrait card={t}/><strong>{label(t)}</strong>
    <button className="copyAddress" onClick={()=>copy(t.number)} aria-label={t.number.includes('@')?'复制地址':'复制号码'}>{t.number}<Icon name="copy"/></button>
    {t.endpoints&&<div className="settingGroup endpointChoices" role="group" aria-label="发送地址">
      {t.endpoints.map(e=><button key={e.id} type="button" aria-pressed={t.replyId===e.id}
        onClick={()=>{post('replyAddress',e.id);overlay(null)}}>
        <span>{e.number}</span>{e.hasDraft&&<small>草稿</small>}{t.replyId===e.id&&<Icon name="tick"/>}
      </button>)}
      <div className="detailRow"><Toggle id="followIncoming" label="自动跟随来信地址" checked={t.followIncoming}
        onChange={on=>post('followIncoming',on,{address:t.replyId})}/></div>
    </div>}
    <div className="settingGroup">
      <div className="detailRow"><Icon name="pin"/><Toggle id="pinConversation" label="置顶对话" checked={!!t.pinned}
        onChange={on=>threadAction(t.id,on?'pin':'unpin')}/></div>
      <div className="detailRow"><Icon name="mute"/><Toggle id="muteConversation" label="隐藏提醒" checked={t.muted}
        onChange={on=>{if(on!==t.muted)threadAction(t.id,'mute')}}/></div>
      <button onClick={()=>settings('general')}><Icon name="phone"/>连接与设置<Icon name="arrow"/></button>
    </div>
  </div>
}
export function ExtraPanels(){
  const {overlay:panel,prefs}=useDesk('overlay','prefs')
  const last=useRef<Overlay>(null)
  if(panel)last.current=panel
  const kind=panel||last.current
  return <GlassDialog open={!!panel} onOpenChange={open=>{if(!open)overlay(null)}}>
    <GlassDialogContent dim={prefs.dark?.32:.16} tint={1} blur={0}
      optics={{tintColor:'#f2f2f7',borderAlpha:0,outlineAlpha:0,dark:{tintColor:'#151517',borderAlpha:0}}}
      id="auxPanel" className={'p-0! gap-0! '+kind+'Panel'}>
      <div className="sheetClip"><div className="sheet">
        <div className="sheetHead"><ScrollEdge/><div className="panelTop">
          <GlassDialogTitle>{kind==='new'?'新建信息':'对话信息'}</GlassDialogTitle>
          <GlassButton className="auxClose barGlass w-10 px-0!" icon={<Icon name="close"/>} aria-label="关闭" pull={false} onClick={()=>overlay(null)}/>
        </div></div>
        <div key={kind} className="panelContent" onScroll={e=>e.currentTarget.classList.toggle('hasScroll',e.currentTarget.scrollTop>0)}>
          {kind==='new'?<Write/>:<Details/>}
        </div>
      </div></div>
    </GlassDialogContent>
  </GlassDialog>
}
