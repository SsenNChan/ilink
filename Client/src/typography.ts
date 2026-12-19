import metrics from './font-metrics.json'

// 让正文在最终字面下首次测量，避免换字导致气泡折行、滚动锚点和玻璃快照错位。
export async function loadType(){
  const load=async(family:string,sample:string)=>{
    try{return (await document.fonts.load('435 16px "'+family+'"',sample)).some(face=>face.status==='loaded')}
    catch{return false}
  }
  const [han,text,display]=await Promise.all([load('Desk Han','信息'),load('Desk Text','iPhone'),load('Desk Display','iPhone')])
  const root=document.documentElement
  if(han)root.dataset.han='ui'
  if(text)root.dataset.sfText='true'
  if(display)root.dataset.sfDisplay='true'
  metrics.track2048.forEach((value,i)=>root.style.setProperty('--track-'+(i+metrics.firstSize),value/2048+'em'))
}

export function chatSize(px:number){
  const root=document.documentElement
  const display=px>=metrics.displayStart&&!!root.dataset.sfDisplay
  const matched=root.dataset.han&&(display||px<metrics.displayStart&&root.dataset.sfText)
  root.style.setProperty('--size',px+'px')
  root.style.setProperty('--chat-face',display?'var(--desk-display)':'var(--font-sans)')
  root.style.setProperty('--chat-track',matched?'var(--track-'+px+')':'normal')
  root.style.setProperty('--chat-step',matched?'"pd'+px+'"':'"pd12"')
}
