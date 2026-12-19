import {createRoot} from 'react-dom/client'
import {flushSync} from 'react-dom'
import {GlassToaster} from '@/components/liquid-glass/glass-toast'
import {setGlassTempo} from '@/components/liquid-glass'
import {Header,Composer,ResizeEdges} from './Controls'
import {Messages} from './Messages'
import {Panels} from './Panels'
import {Sidebar,Lamps,ExtraPanels} from './Sidebar'
import {focus,post,read,start,useDesk} from './session'
import {chatSize,loadType} from './typography'

// 用原库示例的全局开关，菜单、下拉选择、按钮与标签统一继承 Quick。
setGlassTempo('quick')
function Desk(){
  const {rev}=useDesk('rev')
  return <>
    <Sidebar/>
    <Lamps/>
    <Messages key={rev}/>
    <Header/>
    <Composer/>
    <ResizeEdges/>
    <Panels/>
    <ExtraPanels/>
    <GlassToaster gather={false} className="deskNotices" side="top" align="center" title="提示" offset={16} maxVisible={2}
      labels={{less:'收起',clear:'清除'}} aria-label="操作提示"/>
  </>
}
// 本地首屏和字面并行获取，带着正确主题、草稿和气泡一次挂载。
void Promise.all([start(),loadType()]).then(()=>{
  chatSize(read().prefs.font)
  const root=createRoot(document.getElementById('app')!)
  flushSync(()=>root.render(<Desk/>))
  focus('draft')
  post('ready')
})
