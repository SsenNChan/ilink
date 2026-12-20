import {useSyncExternalStore} from 'react'
import {post} from './session'
import {readable} from './reading'
import tlds from 'tlds'

// 同一条消息的分组、悬停时间和时间戳共用一次日期换算。睡眠跨日后也刷新标签。
type Stamp={date:string;time:string}
const formatted=new Map<number,Stamp>()
const subscribers=new Set<()=>void>()
const dayOf=(d:Date)=>new Date(d.getFullYear(),d.getMonth(),d.getDate()).getTime()
let today=dayOf(new Date()),zone=new Date().getTimezoneOffset(),nextDay=0,revision=0
function watchDate(){
  const now=new Date(),start=dayOf(now)
  if(start!==today||zone!==now.getTimezoneOffset()){
    today=start;zone=now.getTimezoneOffset();formatted.clear();revision++
    subscribers.forEach(fn=>fn())
  }
  clearTimeout(nextDay)
  const tomorrow=new Date(now.getFullYear(),now.getMonth(),now.getDate()+1)
  nextDay=window.setTimeout(watchDate,Math.max(1000,tomorrow.getTime()-Date.now()+100))
}
watchDate()
document.addEventListener('visibilitychange',watchDate)
window.addEventListener('focus',watchDate)
const subscribe=(fn:()=>void)=>{subscribers.add(fn);return ()=>{subscribers.delete(fn)}}
export const useCalendar=()=>useSyncExternalStore(subscribe,()=>revision)
function stamp(t:number){
  const cached=formatted.get(t)
  if(cached)return cached
  const d=new Date(t),days=Math.round((today-dayOf(d))/86400000)
  const date=days===0?'今天':days===1?'昨天':
    days>1&&days<7?'星期'+'日一二三四五六'[d.getDay()]:
    (new Date(today).getFullYear()===d.getFullYear()?'':d.getFullYear()+'年')+(d.getMonth()+1)+'月'+d.getDate()+'日'
  const time=String(d.getHours()).padStart(2,'0')+':'+String(d.getMinutes()).padStart(2,'0')
  const value={date,time}
  if(formatted.size>=4096)formatted.clear()
  formatted.set(t,value)
  return value
}
export const timeOf=(t:number)=>stamp(t).time
export const dateOf=(t:number)=>stamp(t).date

// 消息一直保留原文。只标记可见网址和搜索命中，不解析任何富文本语法。
function paint(parent:HTMLElement,text:string,pattern:RegExp|null,end=false){
  if(!text)return
  const link=parent.tagName==='A'
  const put=(into:HTMLElement,s:string,last:boolean)=>link?into.append(s):readable(into,s,last)
  if(!pattern){put(parent,text,end);return}
  let start=0
  for(const m of text.matchAll(pattern)){
    if(m.index>start)put(parent,text.slice(start,m.index),false)
    start=m.index+m[0].length
    const mark=document.createElement('mark')
    put(mark,m[0],end&&start===text.length)
    parent.append(mark)
  }
  if(start<text.length)put(parent,text.slice(start),end)
}

// 省略协议时只识别已登记的域名后缀。名单随程序打包，显示消息不发起网络请求。
const suffixes=new Set(tlds)
const urlChar=/[^\s<>"\x60，。！？、；：“”‘’「」『』【】（）《》…]/.source
const domain=/(?<![\w.@/\\-])(?:[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.)+([a-z]{2,63})(?![\w@-]|\.[\w-])(?::\d{1,5})?(?!:\d)/
const addresses=new RegExp(`https?://${urlChar}+|${domain.source}(?:[/?#]${urlChar}*)?`,'gi')

// 留下网址内部成对的括号，将句末标点、引号和外侧括号留在链接外面。
function address(raw:string,suffix?:string){
  if(suffix&&!suffixes.has(suffix.toLowerCase()))return null
  let open=0,bracket=0
  for(let i=0;i<raw.length;i++){
    if(raw[i]==='(')open++
    if(raw[i]==='[')bracket++
    if(raw[i]===')'&&--open<0 || raw[i]===']'&&--bracket<0){raw=raw.slice(0,i);break}
  }
  const label=raw.replace(/[.,;:!?'*}]+$/,'')
  try{
    const url=new URL(suffix?'https://'+label:label)
    if((url.protocol==='http:'||url.protocol==='https:')&&!url.username&&!url.password&&url.href.length<=4096)
      return {label,href:url.href}
  }catch{}
  return null
}

export function messageText(parent:HTMLElement,text:string,term:string){
  parent.replaceChildren()
  const pattern=term?new RegExp(term.replace(/[.*+?^${}()|[\]\\]/g,c=>'\\'+c),'giu'):null
  const lines=text.split('\n')
  for(let i=0;i<lines.length;i++){
    if(i)parent.append('\n')
    const line=lines[i]
    if(!line.includes('.')&&!line.includes('://')){paint(parent,line,pattern,true);continue}
    let pos=0
    for(const m of line.matchAll(addresses)){
      const part=address(m[0],m[1])
      if(!part)continue
      paint(parent,line.slice(pos,m.index),pattern)
      const a=document.createElement('a')
      a.className='rawUrl';a.href=part.href;a.rel='noreferrer'
      paint(a,part.label,pattern)
      a.draggable=false
      a.addEventListener('click',e=>{
        e.preventDefault()
        e.stopPropagation()
        const selection=window.getSelection()
        if(e.detail&&selection&&!selection.isCollapsed&&selection.containsNode(a,true))return
        post('link',part.href)
      })
      parent.append(a)
      pos=m.index+part.label.length
    }
    paint(parent,line.slice(pos),pattern,true)
  }
}
