// 消息在原地更新时也要让镜片在下一帧重取背景。共用一个观察器，不监听滚动条和玻璃本身。
const chatReaders=new Set<()=>void>()
export const refreshChat=()=>{for(const refresh of chatReaders)refresh()}
export function readChatBehind(host:HTMLElement,refresh:()=>void){
  if(!host.closest('.sheet'))chatReaders.add(refresh)
  return ()=>chatReaders.delete(refresh)
}
export function observeChat(node:HTMLElement|null){
  if(!node)return
  const watch=new MutationObserver(refreshChat)
  watch.observe(node,{subtree:true,childList:true,characterData:true,attributes:true,
    attributeFilter:['style','class','data-one-line','data-glass-skip']})
  node.addEventListener('animationend',refreshChat)
  document.fonts.addEventListener('loadingdone',refreshChat)
  document.fonts.addEventListener('loadingerror',refreshChat)
  refreshChat()
  return ()=>{
    watch.disconnect()
    node.removeEventListener('animationend',refreshChat)
    document.fonts.removeEventListener('loadingdone',refreshChat)
    document.fonts.removeEventListener('loadingerror',refreshChat)
    refreshChat()
  }
}

// 仅在菜单打开期间关注它后面的内容。静止时不轮询，布局和消息有变化才要求下一帧重取。
export function watchPopupBackdrop(anchor:HTMLElement|null,popup:HTMLElement,refresh:()=>void){
  const sheet=anchor?.closest('.sheet')
  const root=sheet??document.getElementById('content')??document.getElementById('history')
  if(!root)return ()=>{}
  const changed=(node:Node)=>{
    const el=node instanceof Element?node:node.parentElement
    if(!el||popup.contains(el)||anchor?.contains(el))return false
    // 设置对话框的外层标记只对聊天快照有效，不能屏蔽面板内的变化。
    const skip=el.closest('[data-glass-popup], [data-glass-skip], canvas')
    return !skip||!root.contains(skip)
  }
  const observer=new MutationObserver(events=>{
    if(popup.hasAttribute('data-open')&&events.some(event=>changed(event.target)))refresh()
  })
  observer.observe(root,{subtree:true,childList:true,characterData:true,attributes:true,
    attributeFilter:['style','class','src','aria-checked','aria-selected']})
  observer.observe(document.documentElement,{attributes:true,attributeFilter:['class','style']})
  const finish=(e:Event)=>{if(popup.hasAttribute('data-open')&&e.target instanceof Node&&changed(e.target))refresh()}
  root.addEventListener('transitionend',finish)
  root.addEventListener('animationend',finish)
  root.addEventListener('scroll',finish,true)
  document.fonts.addEventListener('loadingdone',refresh)
  document.fonts.addEventListener('loadingerror',refresh)
  return ()=>{
    observer.disconnect()
    root.removeEventListener('transitionend',finish)
    root.removeEventListener('animationend',finish)
    root.removeEventListener('scroll',finish,true)
    document.fonts.removeEventListener('loadingdone',refresh)
    document.fonts.removeEventListener('loadingerror',refresh)
  }
}
