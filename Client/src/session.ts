import { useRef,useSyncExternalStore } from 'react'
import {chatSize} from './typography'
import { toast } from '@/components/liquid-glass/glass-toast'

type WebView = {
  postMessage(data:unknown):void
}
declare global {interface Window {attachInbox(receive:(event:MessageEvent)=>void):void}}
const bridge=(window as unknown as {chrome:{webview:WebView}}).chrome.webview
export const post=(type:string,value?:unknown,extra={})=>bridge.postMessage({type,value,thread:view.thread,rev:view.rev,...extra})
export const setting=(key:string,value:unknown)=>post('prefs',value,{key})
export const note=(text:string)=>{if(text)toast(text,{duration:text.length>14?4900:2100})}
export const $=<T extends HTMLElement=HTMLElement>(id:string)=>document.getElementById(id) as T|null
export const input=()=>$<HTMLTextAreaElement>('draft')
export const focus=(id:string)=>requestAnimationFrame(()=>$(id)?.focus({preventScroll:true}))
export type Reaction={kind:'heart'|'like'|'dislike'|'laugh'|'emphasis'|'question';at:number}
export type Entry={id:number;at:number;mine:boolean;body:string;state:string;source:string;tapback?:Reaction}
export type Device={key:string;name:string;selected:boolean}
export type Contact={name:string;photo:string}
export type Link={code:string;title:string;detail:string;ready:boolean;via:string;canOpen:boolean}
export type Section='general'|'notifications'|'appearance'
export type Endpoint={id:number;number:string;hasDraft:boolean}
export type Thread=Contact&{id:number;number:string;at:number;preview:string;mine:boolean;pinned:number;muted:boolean;unread:number;hasDraft:boolean;draftLine:string;lastId:number;endpoints?:Endpoint[]|null;replyId:number;followIncoming:boolean}
export type PhoneApp={app:string;name:string;enabled:boolean}
export type Phone={status:{code:string;name:string;battery:number|null};apps:PhoneApp[]}
export type GlobalHit={thread:number;id:number;at:number;body:string}
export type Overlay='new'|'details'|null
type Directory={loading:boolean;rows:{name:string;number:string;photo?:string}[]}
export type Filter='all'|'unread'
export type Settings={wallpaper:number;theme:string;dark:boolean;pin:boolean;notify:boolean;
  ctrlSend:boolean;tray:boolean;autoStart:boolean;acknowledged:boolean;font:number;
  transport:string;forward:boolean;preview:'hidden'|'sender'|'full';syncRead:boolean;chatMinimum:number;railWidth:number;sidebar:number;sidebarHidden:boolean;startPanel:boolean;exclusive:boolean;reduceGlass:boolean;reduceMotion:boolean;systemMotion:boolean;highContrast:boolean}
type Page={rows:Entry[];total:number;query:string;focus:number;newer?:number;partial?:boolean}
type View={
  wallpaperBusy:boolean;prefs:Settings;contact:Contact&{number:string};link:Link;epoch:number;devices:Device[];maximize:boolean
  thread:number;rev:number;route:number;canSend:boolean;threads:Thread[];phone:Phone;panelState:string;overlay:Overlay;directory:Directory
  filter:Filter;sidebarOpen:boolean;globalTerm:string;hits:GlobalHit[];looking:boolean;hasMoreHits:boolean
  page:Page;term:string;search:boolean;hit:number;section:Section|null;confirm:boolean
  draft:string;pending:string;composing:boolean;started:boolean;submitted:boolean
}
let view:View={
  wallpaperBusy:false,
  prefs:{dark:false,font:16,theme:'system',transport:'bt',sidebar:302,systemMotion:true} as Settings,
  link:{code:'connecting',ready:false,title:'正在连接',detail:'正在检查 iPhone 连接。',via:'',canOpen:false},
  contact:{name:'',photo:'',number:''},epoch:0,devices:[],maximize:false,
  thread:-1,rev:0,route:0,canSend:false,threads:[],phone:{status:{code:'connecting',name:'',battery:null},apps:[]},
  panelState:'',overlay:null,directory:{loading:false,rows:[]},filter:'all',sidebarOpen:false,
  globalTerm:'',hits:[],looking:false,hasMoreHits:false,
  page:{rows:[],total:0,query:'',focus:0},term:'',hit:-1,search:false,section:null,confirm:false,
  draft:'',pending:'',composing:false,started:false,submitted:false
}
const subscribers=new Set<()=>void>()
const subscribe=(fn:()=>void)=>{subscribers.add(fn);return ()=>{subscribers.delete(fn)}}
export const read=()=>view
// 每个组件只订阅实际用到的字段。输入草稿时，消息、菜单和标题无需跟着重绘。
export function useDesk<K extends keyof View>(...keys:K[]):Pick<View,K>{
  const last=useRef(view)
  return useSyncExternalStore(subscribe,()=>{
    if(keys.some(k=>last.current[k]!==view[k]))last.current=view
    return last.current
  })
}
export function change(next:Partial<View>){
  if(!(Object.keys(next) as (keyof View)[]).some(key=>next[key]!==view[key]))return
  view={...view,...next}
  subscribers.forEach(fn=>fn())
}
export const displayName=(v:Pick<View,'contact'>)=>v.contact.name||v.contact.number||'信息'
export const status=(link:Link)=>link.ready?'已连接':'未连接'
export const opaque=(p:Settings)=>p.reduceGlass||p.highContrast||matchMedia('(prefers-reduced-transparency: reduce)').matches

let saveTimer=0,successTimer=0,searchTimer=0,lastSaved='',lastCompose=-Infinity
export function save(){
  clearTimeout(saveTimer)
  if(view.thread>=0&&!view.pending&&!view.composing&&view.started&&lastSaved!==view.draft){
    lastSaved=view.draft;post('draft',lastSaved)
  }
}
export function setText(text:string){
  if(view.pending)return
  if(text.length>6000){note('内容超过 6000 个字符，请分段发送。');return}
  change({draft:text,submitted:false})
  clearTimeout(saveTimer)
  if(!view.composing)saveTimer=window.setTimeout(save,180)
}
export function composition(on:boolean){
  if(!on)lastCompose=performance.now()
  change({composing:on})
  if(!on)save()
}
export function insert(text:string,append=false){
  if(view.pending)return
  const editor=input()
  if(!editor)return
  const a=append?view.draft.length:editor.selectionStart,b=append?a:editor.selectionEnd
  if(append&&view.draft)text='\n'+text
  const next=view.draft.slice(0,a)+text+view.draft.slice(b)
  if(next.length>6000){note('内容超过 6000 个字符，请分段发送。');return}
  if(view.search)endSearch()
  setText(next);save()
  requestAnimationFrame(()=>{
    // 菜单收起后若已经开始下一次编辑，就保留新选区，不再把光标移回旧插入点。
    if(view.draft!==next||editor.value!==next||view.pending||view.composing||view.section||view.confirm)return
    editor.focus({preventScroll:true})
    editor.setSelectionRange(a+text.length,a+text.length)
    if(append)editor.scrollTop=editor.scrollHeight
  })
}
// 按钮和菜单只写纯文本，不改动焦点、选区或草稿。一次只交给浏览器一个写入，
// 等待期间的重复点击合并，不同消息只保留最后一次选择。
let queuedCopy='',writing=false
export async function copy(text:string){
  if(!text)return
  queuedCopy=text
  if(writing)return
  writing=true
  try{
    while(queuedCopy){
      const value=queuedCopy
      queuedCopy=''
      try{await navigator.clipboard.writeText(value)}
      catch{if(!queuedCopy||queuedCopy===value)post('copy',value)}
      if(queuedCopy===value)queuedCopy=''
    }
  }finally{
    writing=false
    // 紧跟复制的菜单粘贴要等最后一次写入提交。原生后备操作也会按消息顺序取得同一把锁。
    if(pasteTarget?.waiting)requestPaste(pasteTarget)
  }
}

// 菜单粘贴只在明确选择时读取一次。读取期间用户已经编辑、移动光标或切换窗口就丢弃旧结果。
let pasteId=0
type PasteTarget={id:number;draft:string;start:number;end:number;waiting:boolean}
let pasteTarget:PasteTarget|null=null
function requestPaste(target:PasteTarget){
  target.waiting=false
  if(document.activeElement===input()&&!view.pending&&!view.composing&&!view.section&&!view.confirm)post('paste',target.id)
  else pasteTarget=null
}
export function paste(){
  if(view.pending||view.composing||view.section||view.confirm)return
  const editor=input()
  if(!editor)return
  if(view.search)endSearch()
  editor.focus({preventScroll:true})
  pasteTarget={id:++pasteId,draft:editor.value,start:editor.selectionStart,end:editor.selectionEnd,waiting:writing}
  if(!writing)requestPaste(pasteTarget)
}
function pasted({id,text}:{id:number;text:string}){
  const target=pasteTarget
  if(!target||id!==target.id)return
  pasteTarget=null
  const editor=input()
  if(!text||!editor||editor!==document.activeElement||view.pending||view.composing||view.section||view.confirm||
    editor.value!==target.draft||editor.selectionStart!==target.start||editor.selectionEnd!==target.end)return
  const plain=text.replace(/\r\n?/g,'\n')
  if(!canPaste(editor,plain))return
  // 使用编辑器的原生编辑事务，让菜单粘贴也能用 Ctrl+Z 一次撤销。
  if(!document.execCommand('insertText',false,plain))insert(plain)
}
export function canPaste(editor:HTMLTextAreaElement,plain:string){
  return !editor.readOnly && editor.value.length+plain.length-editor.selectionEnd+editor.selectionStart<=editor.maxLength
}
export function windowAction(action:string){save();post(action)}
export function settings(section:Section|null){
  if(view.confirm)return
  save()
  change({section,overlay:null})
  if(section==='general')post('devices')
  if(!section)focus(view.search?'query':'draft')
}
let globalTimer=0,globalTicket=0,lastBrowse=-Infinity
export function browse(term:string,composing=false){
  clearTimeout(globalTimer)
  const ticket=++globalTicket
  const query=term.trim()
  if(view.looking||!query)post('globalSearch','')
  change({globalTerm:term,hits:[],looking:!!query,hasMoreHits:false})
  if(!query||composing)return
  const now=performance.now()
  globalTimer=window.setTimeout(()=>post('globalSearch',query,{ticket,filter:view.filter,size:120}),now-lastBrowse<100?45:0)
  lastBrowse=now
}
export function moreHits(){
  if(view.looking||!view.hasMoreHits||!view.globalTerm.trim())return
  const ticket=++globalTicket
  change({looking:true})
  post('globalSearch',view.globalTerm.trim(),{ticket,filter:view.filter,size:view.hits.length+120})
}
export function threadAction(id:number,action:string,before=-1){
  if(!view.pending){save();post('action',id,{action,before})}
}
// 只在本次运行中保留少量阅读位置，不保存正文或搜索词。定位搜索结果及通知始终优先。
const places=new Map<number,Anchor>()
let opening=-1
function rememberPlace(){
  if(view.thread<0||!view.started||!view.page.rows.length&&!timeline.source)return
  const a=timeline.source??timeline.capture()
  places.delete(view.thread)
  if(a.id&&!a.bottom)places.set(view.thread,a)
  if(places.size>32)places.delete(places.keys().next().value!)
}
export function selectThread(id:number,message=0){
  if(view.pending||view.composing||view.confirm)return
  save()
  if(id===view.thread&&opening<0&&!message&&!view.search&&!view.globalTerm&&!view.threads.find(t=>t.id===id)?.unread){
    change({sidebarOpen:false});focus('draft');return
  }
  opening=id
  rememberPlace()
  const anchor=!message?Number(places.get(id)?.id?.slice(1))||0:0
  post('select',id,{message,anchor})
}
export function newThread(number:string){
  if(view.pending||view.composing||view.confirm)return
  save();post('new',number)
}
export function overlay(value:Overlay){
  if(view.confirm||view.pending)return
  save()
  change({overlay:value,section:null})
  if(value==='new')post('directory')
  if(!value)focus(view.search?'query':'draft')
}
export function hideList(){
  if(view.thread<0)return
  change({sidebarOpen:false})
  setting('sidebarHidden',true)
}
export function toggleList(){
  if(view.pending||view.confirm)return
  if(!view.prefs.sidebarHidden||view.sidebarOpen){hideList();return}
  setting('sidebarHidden',false)
}
function threadChanged(x:{id:number;revision:number;anchor?:number;draft:string;number:string;name:string;photo:string;canSend:boolean;page?:Page}){
  clearTimeout(saveTimer);clearTimeout(successTimer);clearTimeout(searchTimer);clearTimeout(globalTimer)
  pasteTarget=null;lastCompose=-Infinity;nextEarlier=0;lastSaved=x.draft
  if(opening===x.id)opening=-1
  if(view.thread!==x.id)rememberPlace()
  const filter=view.overlay==='new'?'all':view.filter
  const position=places.get(x.id)
  timeline.source=null
  timeline.restore=x.anchor&&position?.id==='m'+x.anchor?position:null
  change({thread:x.id,filter,rev:x.revision,draft:x.draft,canSend:x.canSend,
    contact:{name:x.name,photo:x.photo,number:x.number},
    term:'',hit:-1,search:false,confirm:false,pending:'',composing:false,submitted:false,
    page:x.page??{rows:[],total:0,query:'',focus:0},overlay:null,sidebarOpen:x.id<0,
    globalTerm:'',hits:[],looking:false,hasMoreHits:false})
  if(view.started&&x.id>=0&&!view.section)focus('draft')
}
export function submit(confirmed=false){
  const {pending,link,prefs,draft,composing,started,epoch}=view
  if(!started||view.thread<0||!view.canSend||view.overlay||view.section||pending||!link.ready||!draft.trim()||composing||performance.now()-lastCompose<65)return
  save()
  if(!prefs.acknowledged&&!confirmed){change({confirm:true});return}
  const returnToLatest=view.search||view.page.newer
  if(view.search)endSearch()
  if(returnToLatest){
    timeline.restore={bottom:true,top:0}
    post('latest')
  }
  const nonce=crypto.randomUUID()
  change({pending:nonce,confirm:false,submitted:false})
  post('send',draft,{nonce,via:link.via,epoch,confirmed})
}
export function finishConfirm(ok:boolean){
  change({confirm:false})
  if(ok)submit(true)
  focus('draft')
}
export function submitKey(e:React.KeyboardEvent<HTMLTextAreaElement>){
  if(view.composing||e.nativeEvent.isComposing||e.keyCode===229)return
  if(e.key==='Enter'&&!e.shiftKey&&!e.altKey&&e.ctrlKey===view.prefs.ctrlSend){
    e.preventDefault()
    if(!e.repeat)submit()
  }
}
// 打开搜索时保留阅读锚点，关闭时恢复；定位到某一条则以那条为准。
export type Anchor={id?:string;y?:number;bottom:boolean;top:number}
export const timeline={capture:():Anchor=>({bottom:true,top:0}),bottom:()=>{},incoming:(_n:number)=>{},restore:null as Anchor|null,source:null as Anchor|null}
let nextEarlier=0
export function openSearch(){
  if(view.section||view.confirm)return
  if(!view.search){timeline.source=timeline.capture();timeline.restore=null;post('prepareSearch');change({search:true})}
  requestAnimationFrame(()=>{const q=$<HTMLInputElement>('query');q?.focus({preventScroll:true});q?.select()})
}
export function searchFor(s:string,ime=false){
  clearTimeout(searchTimer);nextEarlier=0
  change({term:s})
  if(ime)return
  searchTimer=window.setTimeout(()=>{
    if(!view.search)return
    timeline.restore=s.trim()?null:timeline.source
    post('search',s.trim())
  },s.trim()&&view.page.total>500?16:0)
}
export function endSearch(id=0){
  clearTimeout(searchTimer);nextEarlier=0
  timeline.restore=id?null:timeline.source;timeline.source=null
  change({search:false,term:'',hit:-1})
  if(id)post('locate',id)
  else post('search','',{close:true})
  focus('draft')
}
export function stepResult(dir:number){
  const {page,hit,term}=view
  if(!page.query||term.trim()!==page.query)return
  if(dir<0&&hit===0&&page.rows.length<page.total&&!nextEarlier){
    nextEarlier=page.rows.length;post('more');return
  }
  const next=hit+dir
  if(next>=0&&next<page.rows.length){change({hit:next});focus('query')}
}
function receivePage(page:Page){
  if(!page.focus&&page.query!==view.term.trim())return
  const old=view.page,prev=old.query===page.query?old.rows[view.hit]:null
  let hit=prev?page.rows.findIndex(x=>x.id===prev.id):-1
  if(nextEarlier&&page.rows.length>nextEarlier)hit=page.rows.length-nextEarlier-1
  nextEarlier=0
  if(hit<0&&page.query)hit=page.rows.length-1
  if(old.query===page.query){
    const existing=new Map(old.rows.map(r=>[r.id,r]))
    page.rows=page.rows.map(r=>{
      const prev=existing.get(r.id)
      return prev&&r.state===prev.state&&r.body===prev.body&&r.at===prev.at&&r.mine===prev.mine&&r.source===prev.source&&
        r.tapback?.kind===prev.tapback?.kind&&r.tapback?.at===prev.tapback?.at?prev:r
    })
    if(!timeline.restore&&!page.focus&&!old.focus&&old.total===page.total&&old.partial===page.partial&&old.newer===page.newer&&
       old.rows.length===page.rows.length&&page.rows.every((r,i)=>r===old.rows[i]))return
  }
  change({page,hit})
}
let reconn:{resolve:()=>void;reject:()=>void;epoch:number;timer:number}|null=null
export function reconnect(){
  if(view.pending||reconn)return Promise.reject(Error('正在操作'))
  return new Promise<void>((resolve,reject)=>{
    const timer=window.setTimeout(()=>{reconn=null;reject(Error('等待超时'))},30000)
    reconn={resolve,reject,epoch:view.epoch,timer}
    post('retry')
  })
}
function applyPrefs(p:Settings){
  const root=document.documentElement
  root.classList.toggle('dark',p.dark)
  root.classList.toggle('reduce',p.reduceMotion||!p.systemMotion)
  root.classList.toggle('opaque',opaque(p))
  chatSize(p.font)
  change({prefs:p})
}
export function start(){
  type Position={thread:number;cursor:number;scroll:number}|null
  let initialized!:(position:Position)=>void
  // 与宿主的最新一页同步。输入搜索词时界面可以暂时忽略新消息，下一次增量仍要基于最新数据。
  let liveRows:Entry[]=[]
  const initial=new Promise<Position>(resolve=>{initialized=resolve})
  window.attachInbox(e=>{
    const {type,value}=e.data
    switch(type){
      case 'startup':
        lastSaved=value.draft
        change({draft:value.draft,started:true,maximize:value.maximized})
        initialized(value.position);break
      case 'settings':applyPrefs(value);break
      case 'wallpaperBusy':change({wallpaperBusy:value});break
      case 'thread':liveRows=value.page?.rows??[];threadChanged(value);break
      case 'inbox':change({threads:value.rows});break
      case 'inboxPatch':{
        const rows:Thread[]=value.rows,order:number[]|null=value.order
        if(order){
          const items=new Map(view.threads.map(t=>[t.id,t]))
          for(const row of rows)items.set(row.id,row)
          change({threads:order.map(id=>items.get(id)!).filter(Boolean)})
        }else{
          const changes=new Map(rows.map(t=>[t.id,t]))
          change({threads:view.threads.map(t=>changes.get(t.id)??t)})
        }
        break
      }
      case 'phone':change({phone:{...value,apps:value.apps??view.phone.apps}});break
      case 'panelState':change({panelState:value});break
      case 'directory':change({directory:value});break
      case 'expired':
        for(const id of value)places.delete(id)
        if(view.globalTerm.trim())browse(view.globalTerm)
        break
      case 'matches':if(globalTicket===value.ticket&&view.globalTerm.trim()===value.term)change({hits:value.rows,looking:!!value.partial,hasMoreHits:!!value.more});break
      case 'route':{
        const {target,sequence}=value
        if(typeof target==='number'){
          if(!view.pending&&!view.composing&&!view.confirm){
            save();rememberPlace();opening=target
            change({overlay:null,section:null,sidebarOpen:false,filter:'all'})
            post('select',target,{message:0,anchor:0})
          }
        }
        else if(target==='messages'){change({overlay:null,section:null,sidebarOpen:view.thread<0});focus('draft')}
        else if(target==='compose')overlay('new')
        else settings(target)
        change({route:sequence})
        break
      }
      case 'devices':change({devices:value});break
      case 'contact':change({contact:{...view.contact,...value}});break
      case 'connection':
        change({link:value.status,epoch:value.epoch})
        if(reconn&&reconn.epoch!==value.epoch&&value.status.code!=='connecting'){
          clearTimeout(reconn.timer)
          if(value.status.ready)reconn.resolve();else reconn.reject()
          reconn=null
        }
        break
      case 'messages':{
        if(value.rev!==view.rev)break
        const rows=value.keep?liveRows.slice(value.drop,value.drop+value.keep).concat(value.rows):value.rows
        if(!value.query)liveRows=rows
        receivePage({...value,rows})
        break
      }
      case 'incoming':timeline.incoming(value);break
      case 'result':
        if(!view.pending||view.pending!==value.nonce)break
        const success=value.state==='submitted'
        if(value.state!=='failed')lastSaved=''
        change({pending:'',draft:value.state==='failed'?view.draft:'',submitted:success})
        clearTimeout(successTimer);successTimer=window.setTimeout(()=>change({submitted:false}),750)
        if(!view.section)focus('draft')
        requestAnimationFrame(()=>timeline.bottom())
        break
      case 'notice':note(value);break
      case 'paste':pasted(value);break
      case 'max':change({maximize:value});break
      case 'flush':{
        save()
        // 宿主核对已保存的草稿，光标和滚动位置只在本次运行中保留。编辑选区、搜索等状态保留原页面。
        const editor=input()
        const idle=!view.section&&!view.overlay&&!view.confirm&&!view.pending&&!view.composing&&
          !view.search&&!view.globalTerm&&(!view.sidebarOpen||view.thread<0)&&view.filter==='all'&&!places.size&&
          !view.page.newer&&timeline.capture().bottom&&window.getSelection()?.isCollapsed&&
          editor?.selectionStart===editor?.selectionEnd&&(!view.draft||editor?.value===view.draft)
        post('flushed',value,{idle,draft:idle?view.draft:undefined,cursor:editor?.selectionStart,scroll:Math.round(editor?.scrollTop??0)})
        break
      }
      case 'active':if(!value){pasteTarget=null;save()}break
      case 'focus':if(!view.section&&!view.confirm&&!view.overlay&&document.documentElement.dataset.side!=='cover')focus(view.search?'query':'draft');break
    }
  })
  document.addEventListener('keydown',e=>{
    if(e.defaultPrevented||e.isComposing||view.composing||e.keyCode===229||view.section||view.confirm)return
    if(document.querySelector('[role=menu]:not([data-ending-style])'))return
    if(e.key==='Escape'&&view.search){endSearch();e.preventDefault();return}
    if(view.overlay)return
    if(e.key==='Escape'&&view.sidebarOpen&&view.thread>=0){change({sidebarOpen:false});e.preventDefault();focus('draft');return}
    if(e.ctrlKey&&!e.altKey&&(e.key==='PageUp'||e.key==='PageDown')&&!view.search&&!view.pending){
      const choices=Array.from(document.querySelectorAll<HTMLElement>('.threadItem[data-thread]'))
      const current=choices.findIndex(x=>x.getAttribute('aria-pressed')==='true')
      const next=current<0?0:current+(e.key==='PageDown'?1:-1)
      if(choices[next]){choices[next].scrollIntoView({block:'nearest'});choices[next].click()}
      e.preventDefault();return
    }
    if(!e.ctrlKey||e.altKey)return
    if(e.key.toLowerCase()==='n'){e.preventDefault();overlay('new');return}
    if(e.shiftKey&&e.key.toLowerCase()==='f'){
      e.preventDefault();if(!view.pending){save();change({sidebarOpen:true});focus('sidebarSearch')}return
    }
    if(e.shiftKey&&e.key.toLowerCase()==='s'){
      e.preventDefault();toggleList();return
    }
    if(e.key.toLowerCase()==='f'){e.preventDefault();if(view.thread>=0)openSearch();else focus('sidebarSearch')}
    else if(e.key===','){e.preventDefault();settings('general')}
    else if(e.key==='End'){e.preventDefault();timeline.bottom();focus('draft')}
    else if(['=','+','-','0'].includes(e.key)){
      e.preventDefault()
      setting('font',e.key==='0'?16:Math.max(13,Math.min(28,view.prefs.font+(e.key==='-'?-1:1))))
    }
  })
  document.addEventListener('visibilitychange',()=>{if(document.hidden)save()})
  document.addEventListener('dragover',e=>e.preventDefault())
  document.addEventListener('drop',e=>e.preventDefault())
  return initial
}
