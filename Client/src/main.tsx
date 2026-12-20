import {useLayoutEffect,type ReactNode} from 'react'
import {refreshChat} from './popup-backdrop'
import {createRoot} from 'react-dom/client'
import {flushSync} from 'react-dom'
import {GlassToaster} from '@/components/liquid-glass/glass-toast'
import {setGlassTempo} from '@/components/liquid-glass'
import {Header,Composer,ResizeEdges} from './Controls'
import {Messages} from './Messages'
import {Panels} from './Panels'
import {Sidebar,Lamps,ExtraPanels} from './Sidebar'
import {focus,input,opaque,post,read,start,useDesk} from './session'
import {chatSize,loadType} from './typography'

// 用原库示例的全局开关，菜单、下拉选择、按钮与标签统一继承 Quick。
setGlassTempo('quick')
function ChatSurface({children}:{children:ReactNode}){
  const {prefs:p}=useDesk('prefs')
  const visible=p.wallpaper>0&&!p.highContrast
  useLayoutEffect(()=>{
    document.documentElement.classList.toggle('hasWallpaper',visible)
    refreshChat()
  },[visible,p.wallpaper,p.dark])
  return <div className={visible?'chatSurface dark':'chatSurface'} data-theme={visible?'dark':undefined}>
    {visible&&<div id="wallpaperLayer" aria-hidden="true">
      <img id="chatWallpaper" alt="" src={'/wallpaper/'+p.wallpaper} decoding="async" onLoad={refreshChat}/>
      {!opaque(p)&&<div className="scrollEdge composeEdge"><i/><i/><i/><span/></div>}
    </div>}
    {children}
  </div>
}
function Timeline(){
  const {rev}=useDesk('rev')
  return <Messages key={rev}/>
}
function Desk(){
  return <>
    <Sidebar/>
    <Lamps/>
    <ChatSurface>
      <Timeline/>
      <Header/>
      <Composer/>
    </ChatSurface>
    <ResizeEdges/>
    <Panels/>
    <ExtraPanels/>
    <GlassToaster gather={false} className="deskNotices" side="top" align="center" title="提示" offset={16} maxVisible={2}
      labels={{less:'收起',clear:'清除'}} aria-label="操作提示"/>
  </>
}
// 本地首屏和字面并行获取，带着正确主题、草稿和气泡一次挂载。
void Promise.all([start(),loadType()]).then(([position])=>{
  chatSize(read().prefs.font)
  const root=createRoot(document.getElementById('app')!)
  flushSync(()=>root.render(<Desk/>))
  if(position&&position.thread===read().thread){
    const editor=input()
    if(editor){
      editor.setSelectionRange(position.cursor,position.cursor)
      editor.scrollTop=position.scroll
    }
  }
  focus('draft')
  post('ready')
})
