import {Switch} from '@/components/liquid-glass/controls/Switch'
import {getGlassEngine} from '@/components/liquid-glass/engine'
import {memo,useLayoutEffect,useRef,useState} from 'react'
import {Button} from '@ui-sdk/react/button'
import {Textarea} from '@ui-sdk/react/textarea'
import {Menu,MenuContent,MenuContextTrigger,MenuItem} from '@ui-sdk/react/menu'
import {GlassButton,GlassButtonGroup,GlassButtonGroupItem as Item,GlassCard,GlassLayer,GlassSwap,type GlassOptics} from '@/components/liquid-glass'
import {GlassInput} from '@/components/liquid-glass/glass-input'
import {GlassMenu,GlassMenuContent,GlassMenuItem,GlassMenuTrigger,GlassMenuCheckboxItem,GlassMenuShortcut} from '@/components/liquid-glass/glass-menu'
import {
  $,canPaste,copy,displayName,composition,endSearch,focus,input,insert,opaque,openSearch,paste,post,read,save,searchFor,setText,
  change,overlay,toggleList,setting,settings,status,stepResult,submit,submitKey,useDesk,windowAction,type Contact
} from './session'

// 常规镜片的阴影在原库画布中与边缘一起计算，包括从搜索框分离的清除按钮。
const noCast:GlassOptics={shadow:0}
const fieldOptics:GlassOptics={...noCast,outlineAlpha:0,mirror:0,saturation:1}

export function ScrollEdge({chat=false}:{chat?:boolean}){
  return <div className={chat?'scrollEdge chatEdge':'scrollEdge'} aria-hidden="true">
    <i/><i/><i/><i/><i/><i/>{chat&&<span/>}
  </div>
}

// 与 Windows 的 WMSZ 顺序一致。命中区透明，不为缩放留白。
export function ResizeEdges(){
  const {maximize}=useDesk('maximize')
  return maximize?null:<div className="resizeEdges" aria-hidden="true" data-glass-skip="">
    {['w','e','n','nw','ne','s','sw','se'].map((edge,i)=><i key={edge} className={edge}
      onPointerDown={e=>{if(e.button===0){e.preventDefault();post('resize',i+1)}}}/>)}
  </div>
}

// 标题与名片使用同一张手机照片。
let lastPhoto='',validPhoto=false
function isPhoto(src:string){
  if(src!==lastPhoto){
    lastPhoto=src
    validPhoto=/^\/(?:avatar|contact)\/\d+\/\d+$/.test(src)||/^data:image\/(?:jpeg|png);base64,[a-zA-Z0-9+/]+=*$/.test(src)
  }
  return validPhoto
}

export function Icon({name}:{name:string}){
  return <svg className="symbol" aria-hidden="true" viewBox="0 0 24 24"><use href={'#i-'+name}/></svg>
}
export const Portrait=memo(function Portrait({card,lazy=false}:{card:Contact;lazy?:boolean}){
  const [bad,setBad]=useState('')
  const src=card.photo
  const ok=src&&src!==bad&&isPhoto(src)
  return <span className="portrait" aria-hidden="true">
    {ok?<img src={src} alt="" loading={lazy?'lazy':'eager'} decoding="async" draggable={false} onError={()=>setBad(src)}/>:
      card.name?Array.from(card.name)[0].toLocaleUpperCase():<Icon name="avatar"/>}
  </span>
})

function SearchBar(){
  const {page,prefs,hit,term}=useDesk('page','prefs','hit','term')
  const ime=useRef(false)
  const list=page.query&&page.rows.length
  const waiting=!!term.trim()&&term.trim()!==page.query
  const toHit=(dir:number)=>stepResult(dir)
  return <div id="searchbar" role="search">
    <GlassInput id="query" aria-label="搜索聊天记录" value={term} placeholder="搜索聊天记录"
      clearLabel="清除搜索" maxLength={160} autoComplete="off" spellCheck={false} blur={0} optics={fieldOptics}
      className="searchGlass w-full min-w-0 flex-1! shrink! font-normal" start={<Icon name="find"/>}
      end={waiting||page.query?<span id="matches" aria-live="polite" aria-busy={waiting||page.partial}>{waiting?'…':list?(page.rows.length-hit)+' / '+(page.partial?'…':page.total):'0 条'}</span>:null}
      onValueChange={s=>searchFor(s,ime.current)}
      onCompositionStart={()=>ime.current=true}
      onCompositionEnd={e=>{ime.current=false;searchFor(e.currentTarget.value)}}
      onKeyDown={e=>{
        if(ime.current||e.nativeEvent.isComposing||e.keyCode===229||!list||term.trim()!==page.query)return
        if(e.key==='Enter'){e.preventDefault();endSearch(page.rows[hit]?.id)}
        if(e.key==='ArrowUp'||e.key==='ArrowDown'){e.preventDefault();toHit(e.key==='ArrowUp'?-1:1)}
      }}/>
    {Boolean(!waiting&&list&&page.total>1)&&<GlassButtonGroup aria-label="查找结果" material="clear" tint={opaque(prefs)?1:undefined} className="navHits barGlass border-0!">
      <Item id="previousHit" aria-label="较早的结果" disabled={hit<=0&&page.rows.length>=page.total} onClick={()=>toHit(-1)} className="w-8 px-0!"><Icon name="prev"/></Item>
      <Item id="nextHit" aria-label="较新的结果" disabled={hit>=page.rows.length-1} onClick={()=>toHit(1)} className="w-8 px-0!"><Icon name="next"/></Item>
    </GlassButtonGroup>}
    <GlassButton id="cancelSearch" material="tinted" className="w-10 bg-[#007aff] px-0! text-white" aria-label="完成搜索" onClick={()=>endSearch()} icon={<Icon name="tick"/>}/>
  </div>
}

export function Header(){
  const v=useDesk('contact','link','prefs','search','thread','sidebarOpen'),{contact,link,prefs,search,thread}=v
  const name=displayName(v),route=status(link)
  const drag=useRef<{id:number;x:number;y:number;moving:boolean}|null>(null)
  // 弹出的菜单仍在 header 内，菜单项也可能是 div。仅让标题栏本身和两个空隙容器接管指针。
  const blank=(el:EventTarget)=>el instanceof Element&&el.matches('#top,.identity,.windowButtons')
  return <>
    {/* 独立的滚动边缘让原库的 DOM 快照读到与页面相同的六层遮罩。工具本身仍不进快照。 */}
    <ScrollEdge chat/>
    <div id="upper" data-glass-skip="">
    <header id="top"
      onPointerDown={e=>{
        if(e.button!==0||!e.isPrimary||!blank(e.target))return
        drag.current={id:e.pointerId,x:e.screenX,y:e.screenY,moving:false}
        e.currentTarget.setPointerCapture(e.pointerId)
      }}
      onPointerMove={e=>{
        const down=drag.current
        if(!down||e.pointerId!==down.id||!(e.buttons&1))return
        const dx=Math.round(e.screenX-down.x),dy=Math.round(e.screenY-down.y)
        if(!down.moving&&Math.max(Math.abs(dx),Math.abs(dy))<3)return
        // 保留按下的锚点。原生移动循环接管前，短距离拖动和触控也能跟手。
        post('dragWindow',null,{dx,dy,start:!down.moving})
        down.moving=true
      }}
      onPointerUp={()=>{drag.current=null}} onPointerCancel={()=>{drag.current=null}}
      onLostPointerCapture={()=>{drag.current=null}}
      onDoubleClick={e=>{if(e.button===0&&blank(e.target))windowAction('max')}}>
      <GlassButton id="newMessage" aria-label="新建信息" className="barGlass w-10 px-0!" icon={<Icon name="compose"/>} onClick={()=>overlay('new')}/>
      <div className="identity">
        <button className="face" aria-label={name+'，查看联系人'}
          aria-haspopup="dialog" onClick={()=>overlay('details')}>
          <Portrait card={contact}/>
        </button>
        <Button id="state" type="button" data-glass-host="" aria-label={name+'，查看联系人'}
          aria-haspopup="dialog" onClick={()=>overlay('details')}
          className="namePlate rounded-full border border-black/10 bg-white/85 dark:border-white/20 dark:bg-neutral-800">
          <GlassLayer optics={noCast} pull={false}/>
          <GlassSwap><span key={name} className="peer block truncate">{name}</span></GlassSwap>
          <Icon name="arrow"/>
        </Button>
        <span className="sr-only" id="stateText" role="status" data-ready={link.ready}>{route}</span>
      </div>
      <GlassMenu>
        <GlassButtonGroup aria-label="会话工具" className="tools barGlass border-0!" size="md" material="clear">
          <Item id="find" disabled={thread<0} aria-label="搜索聊天记录" aria-expanded={search}
            className="w-9 px-0!" onClick={()=>search?endSearch():openSearch()}><Icon name="find"/></Item>
          <GlassMenuTrigger asChild>
            <Item id="more" aria-label={prefs.pin?'更多选项，窗口已置顶':'更多选项'}
              className="w-9 px-0!"><Icon name={prefs.pin?'pin':'more'}/></Item>
          </GlassMenuTrigger>
        </GlassButtonGroup>
        <GlassMenuContent side="bottom" align="end" sideOffset={10} aria-label="会话选项" className="toolMenu">
          <GlassMenuItem id="moreCompose" onSelect={()=>overlay('new')}><Icon name="compose"/>新建信息<GlassMenuShortcut className="menuShortcut">Ctrl+N</GlassMenuShortcut></GlassMenuItem>
          <GlassMenuItem id="toggleSidebar" onSelect={toggleList} disabled={thread<0}>
            <Icon name="sidebar"/>{prefs.sidebarHidden&&!v.sidebarOpen&&thread>=0?'显示边栏':'隐藏边栏'}
          </GlassMenuItem>
          <GlassMenuCheckboxItem id="pin" value="pin" checked={!!prefs.pin} closeOnSelect
            onCheckedChange={value=>setting('pin',value)}><Icon name="pin"/>窗口置顶</GlassMenuCheckboxItem>
          <GlassMenuItem id="settings" onSelect={()=>settings('general')}><Icon name="settings"/>设置
            <GlassMenuShortcut className="menuShortcut">Ctrl+,</GlassMenuShortcut>
          </GlassMenuItem>
        </GlassMenuContent>
      </GlassMenu>
    </header>
    {search&&<SearchBar/>}
    </div>
  </>
}

export const ContextCard=()=> <GlassCard data-glass-skip="" blur={12} tint={opaque(read().prefs)?1:undefined} className="contextList rounded-[22px]"/>
const ComposeMenu=memo(function ComposeMenu(){
  const {pending}=useDesk('pending')
  return <GlassMenu>
    <GlassButtonGroup aria-label="撰写工具" className="composeTools barGlass border-0!" size="md" material="clear">
      <GlassMenuTrigger asChild>
        <Item id="add" aria-label="撰写选项" className="w-8 px-0!" disabled={!!pending}>
          <Icon name="add"/>
        </Item>
      </GlassMenuTrigger>
    </GlassButtonGroup>
    <GlassMenuContent side="top" sideOffset={11} align="start" finalFocus="none" aria-label="撰写选项" className="composeMenu">
      <GlassMenuItem onSelect={paste}><Icon name="paste"/>粘贴文字</GlassMenuItem>
      <GlassMenuItem onSelect={()=>insert('\n')}><Icon name="newline"/>插入换行</GlassMenuItem>
    </GlassMenuContent>
  </GlassMenu>
})

const nativeSize=CSS.supports('field-sizing','content')
export function Composer(){
  const v=useDesk('prefs','link','pending','composing','submitted','draft','started','contact','canSend','thread'),{prefs,link,pending,composing,submitted,draft}=v
  const name=displayName(v)
  const sent=link.ready&&submitted
  const canSend=v.started&&v.thread>=0&&v.canSend&&link.ready&&draft.trim()&&!pending&&!composing
  const helper=prefs.ctrlSend?'Ctrl + Enter 发送，Enter 换行':'Enter 发送，Shift + Enter 换行'
  const meta=draft.length>=5000?draft.length+' / 6000':''
  const selected=useRef('')
  const [canCopy,setCanCopy]=useState(false)
  const measuredText=nativeSize?null:draft,measuredFont=nativeSize?null:prefs.font
  const measuredButton=!nativeSize&&!!(draft.trim()||pending||sent)
  useLayoutEffect(()=>{
    const editor=input()
    if(!editor)return
    const surface=$('composer')!
    if(nativeSize){
      // 现代 WebView2 直接在排版时确定高度，仅当实际尺寸改变才调整玻璃轮廓。
      const observer=new ResizeObserver(([entry])=>{
        const style=getComputedStyle(editor),line=parseFloat(style.lineHeight)
        const height=entry.borderBoxSize[0].blockSize
        editor.style.overflowY=height>=parseFloat(style.maxHeight)-1?'auto':'hidden'
        surface.toggleAttribute('data-multiline',height>Math.max(28,line)+line*.5)
      })
      observer.observe(editor,{box:'border-box'})
      return ()=>observer.disconnect()
    }
    const onSize=()=>{
      editor.style.overflowY='hidden'
      editor.style.height='auto'
      // scrollHeight 按整数像素报告。单行以 28 像素为基准，多行在分数 DPI 下给末行多留一像素。
      const height=editor.scrollHeight,line=parseFloat(getComputedStyle(editor).lineHeight)
      // 大字号下，苹方的字形可能比单行行盒再高几像素。分界设在一行和两行的中点。
      const multiline=height>Math.max(28,line)+line*.5
      editor.style.height=(height<=28?28:height+1)+'px'
      if(height>editor.clientHeight)editor.style.overflowY='auto'
      surface.toggleAttribute('data-multiline',multiline)
      surface.dispatchEvent(new Event('glass-measure'))
    }
    onSize()
    let width=editor.clientWidth
    const resize=new ResizeObserver(()=>{
      if(width!==editor.clientWidth){width=editor.clientWidth;onSize()}
    })
    resize.observe(editor)
    return ()=>resize.disconnect()
  },[measuredText,measuredFont,measuredButton])
  return <footer data-glass-skip="" data-can-send={v.canSend}>
    {meta&&<div id="meta" role="status">{meta}</div>}
    <div className="composeRow">
      {v.canSend&&<ComposeMenu/>}
      <div id="composer" data-glass-host="" className="rounded-[20px]">
        <GlassLayer swell={false} restHeight={40} optics={noCast}/>
        <Menu onOpenChange={open=>{if(open){
          const d=input()
          selected.current=d?d.value.slice(d.selectionStart,d.selectionEnd):''
          setCanCopy(!!selected.current)
        }}}>
          <MenuContextTrigger className="draftShell">
            <Textarea id="draft" rows={1} maxLength={6000} readOnly={!!pending||!v.canSend} value={draft} placeholder={!link.ready?'未连接':v.canSend?'':'此地址仅支持接收信息'}
              autoComplete="off" spellCheck={false} aria-label={'发给 '+name} aria-describedby="hint"
              onCompositionStart={()=>composition(true)} onCompositionEnd={()=>composition(false)}
              onKeyDown={submitKey} onBlur={save} onValueChange={setText} onPaste={e=>{
                if(!canPaste(e.currentTarget,e.clipboardData.getData('text/plain').replace(/\r\n?/g,'\n')))e.preventDefault()
              }}/>
          </MenuContextTrigger>
          <MenuContent render={ContextCard()} finalFocus="none" aria-label="编辑信息">
            {canCopy&&<MenuItem onSelect={()=>copy(selected.current)}><Icon name="copy"/>复制</MenuItem>}
            <MenuItem onSelect={()=>{focus('draft');requestAnimationFrame(()=>input()?.select())}}><Icon name="select"/>全选</MenuItem>
            <MenuItem disabled={!!pending} onSelect={paste}><Icon name="paste"/>粘贴</MenuItem>
          </MenuContent>
        </Menu>
        <Button id="send" type="button" hidden={!draft.trim()&&!pending&&!sent} disabled={!canSend}
          aria-label="发送" aria-busy={!!pending}
          data-success={sent} onClick={()=>submit()}>
          <GlassSwap><Icon key={pending?'sending':sent?'submitted':'normal'} name={pending?'refresh':sent?'tick':'up'}/></GlassSwap>
        </Button>
      </div>
    </div>
    <span className="sr-only" id="hint">{helper}</span>
  </footer>
}

export function Toggle({id,label,checked,onChange}:{id:string;label:string;checked:boolean;onChange:(value:boolean)=>void}){
  const {prefs}=useDesk('prefs')
  return <div className="option" id={id}>
    {getGlassEngine()&&!prefs.highContrast?
      <Switch label={label} labelSide="left" color={prefs.dark?'#30d158':'#34c759'}
        size="sm" theme={prefs.dark?'dark':'light'} checked={checked} onChange={onChange} name={id}/>:
      <label className="basicOption"><span>{label}</span>
        <input type="checkbox" role="switch" checked={checked} onChange={e=>onChange(e.target.checked)}/></label>}
  </div>
}
