import {useLayoutEffect,useMemo,useRef,useState,type CSSProperties} from 'react'
import {GlassButton,GlassTabs} from '@/components/liquid-glass'
import {GlassPopupAnchor,GlassPopupSurface,useGlassPopup} from '@/components/liquid-glass/glass-popup'
import {GlassDialog,GlassDialogContent,GlassDialogTitle,GlassDialogDescription,GlassDialogFooter,GlassDialogClose} from '@/components/liquid-glass/glass-dialog'
import {createSelectController,Select,SelectLabel,SelectTrigger,SelectValue,SelectContent,SelectList,SelectItem,SelectItemIndicator,SelectItemText} from '@ui-sdk/react/select'
import {RangeSlider} from '@/components/liquid-glass/controls/RangeSlider'
import {getGlassEngine} from '@/components/liquid-glass/engine'
import {finishConfirm,opaque,post,reconnect,setting,settings,status,useDesk,windowAction,type Section} from './session'
import {Portrait,Icon,ScrollEdge,Toggle} from './Controls'
import {observeBubble} from './corners'

const sections=[{value:'general',label:'通用'},{value:'appearance',label:'外观'},{value:'notifications',label:'通知'}] as const
const themes=[{value:'system',label:'跟随系统'},{value:'light',label:'浅色'},{value:'dark',label:'深色'}] as const
const previews=[{value:'full',label:'显示正文'},{value:'sender',label:'仅显示标题'},{value:'hidden',label:'隐藏内容'}] as const
const tabs='w-full justify-between [&_[role=radio]]:min-w-0 [&_[role=radio]]:flex-1 [&_[role=radio]]:px-1!'
const pickerInset=10

// macOS 式弹出式按钮。SDK 负责菜单避让、键盘和焦点。
type PickerProps={
  id:string;label:string;options:readonly {value:string;label:string}[]
  value:string|null;placeholder?:string;disabled?:boolean;onChange:(value:string)=>void
}
function Picker({id,label,options,value,placeholder,disabled,onChange}:PickerProps){
  // 与 GlassMenu 共用 grow 弹簧。Select 仍负责键盘操作和勾选，选中项贴合原值。
  const popup=useGlassPopup({opening:'grow',tempo:'quick'})
  const button=useRef<HTMLButtonElement>(null),menu=useRef<HTMLDivElement>(null)
  const select=useMemo(()=>createSelectController(),[])
  const offset=useRef<number|null>(null)
  const press=useRef<AbortController|null>(null)
  useLayoutEffect(()=>()=>press.current?.abort(),[])
  function openChanged(open:boolean,event?:Event){
    press.current?.abort()
    if(!open)return
    offset.current=null
    if(!(event instanceof PointerEvent)||event.type!=='pointerdown'||event.pointerType!=='mouse')return
    // Select 处理选项上的松开。只在本次按压期间补充拖出菜单取消，避免影响下一次单击。
    const tracking=new AbortController()
    press.current=tracking
    const finish=(up:PointerEvent)=>{
      if(up.pointerId!==event.pointerId)return
      tracking.abort()
      if(up.type==='pointerup'&&up.target instanceof Node&&
        (menu.current?.contains(up.target)||button.current?.contains(up.target)))return
      select.close()
    }
    const listener={capture:true,signal:tracking.signal}
    window.addEventListener('pointerup',finish,listener)
    window.addEventListener('pointercancel',finish,listener)
    window.addEventListener('blur',()=>select.close(),{signal:tracking.signal})
  }
  // SDK 的默认锚点会在收回过程中缓存缩放中的行坐标。每次展开从未变形的布局读一次，
  // 本次收起前保持同一行，避免选择新值时改变弹簧的终点。
  const anchor=useMemo(()=>({getBoundingClientRect(){
    const box=button.current?.getBoundingClientRect()??new DOMRect()
    const panel=menu.current
    if(!panel||!panel.offsetHeight)return box
    if(offset.current===null){
      const list=panel.querySelector<HTMLElement>('.pickerOptions')
      const row=list?.querySelector<HTMLElement>('[aria-selected=true]')??list?.querySelector<HTMLElement>('[role=option]')
      if(!list||!row?.offsetHeight)return box
      offset.current=list.offsetTop+row.offsetTop+row.offsetHeight/2-list.scrollTop
    }
    // 碰到窗口边缘时只平移越界的距离，避免整个列表翻到按钮另一侧。
    const ideal=box.y+box.height/2-offset.current
    const y=Math.max(pickerInset,Math.min(ideal,innerHeight-pickerInset-panel.offsetHeight))
    // 设备名过长时菜单会先达到宽度上限，保证双箭头仍在列表的可点范围。
    return {x:Math.max(box.x,box.right+40-panel.offsetWidth),y,width:box.width,height:0}
  }}),[])
  const current=options.find(option=>option.value===value)?.label??placeholder
  return <Select controller={select} value={value} disabled={disabled} onOpenChange={(open,details)=>openChanged(open,details.event)}
    onValueChange={(next,details)=>{
      if(details.event?.type==='pointerup'&&!select.isOpen())return
      if(next&&next!==value)onChange(next)
    }}>
    <div className="pickerRow" id={id}>
      <SelectLabel className="pickerLabel">{label}</SelectLabel>
      <SelectTrigger ref={button} className="pickerButton" data-picker-trigger="" data-glass-host="">
        <GlassPopupAnchor popup={popup}/>
        <SelectValue className="pickerValue">{current}</SelectValue>
        <span className="pickerArrows" aria-hidden="true">
          <svg className="symbol" viewBox="0 0 14 16"><path d="m3.5 5.8 3.5-3.4 3.5 3.4m-7 4.4L7 13.6l3.5-3.4"/></svg>
        </span>
      </SelectTrigger>
    </div>
    <SelectContent ref={menu} anchor={anchor} align="start" alignOffset={-35} sideOffset={0} collisionPadding={pickerInset}
      data-glass-popup="" data-glass-skip="" className="pickerMenu">
      <GlassPopupSurface popup={popup}/>
      <SelectList className="pickerOptions" data-glass-list="">
        {options.map(item=><SelectItem key={item.value} value={item.value} className="pickerItem">
          <SelectItemIndicator><Icon name="tick"/></SelectItemIndicator>
          <SelectItemText>{item.label}</SelectItemText>
        </SelectItem>)}
      </SelectList>
    </SelectContent>
  </Select>
}

function Option({id,label}:{id:'notify'|'forward'|'syncRead'|'startPanel'|'exclusive'|'ctrlSend'|'autoStart'|'tray'|'reduceGlass'|'reduceMotion';label:string}){
  const {prefs}=useDesk('prefs')
  return <Toggle id={id} label={label} checked={prefs[id]} onChange={value=>setting(id,value)}/>
}
function ReconnectButton({disabled}:{disabled:boolean}){
  const [label,setLabel]=useState('重新连接')
  const reset=useRef(0),active=useRef(true)
  useLayoutEffect(()=>{
    active.current=true
    return ()=>{active.current=false;clearTimeout(reset.current)}
  },[])
  async function run(){
    clearTimeout(reset.current)
    setLabel('连接中')
    try{await reconnect();if(active.current)setLabel('已连接')}
    catch{if(active.current)setLabel('重试')}
    finally{if(active.current)reset.current=window.setTimeout(()=>setLabel('重新连接'),1500)}
  }
  return <GlassButton id="refresh" size="sm" material="tinted" className="bg-[#007aff] text-white"
    disabled={disabled||label==='连接中'||label==='已连接'} onClick={run} aria-live="polite">{label}</GlassButton>
}
function Connect(){
  const {link,devices,pending,phone}=useDesk('link','devices','pending','phone')
  const bound=devices.find(d=>d.selected)
  const battery=phone.status.battery
  return <>
    <div className="settingGroup connectInfo">
      {devices.length>0&&<Picker id="chooseDevice" label="配对设备" placeholder="选择 iPhone" disabled={!!pending}
        options={devices.map(d=>({value:d.key,label:d.name}))} value={bound?.key??null} onChange={key=>post('pick',key)}/>}
      <div className="routeRow">
        <span><Icon name="phone"/><strong id="route" role="status">{link.code==='connecting'?'正在连接':status(link)}</strong>
          {battery!=null&&<small className="battery">{battery}%</small>}</span>
        <ReconnectButton disabled={!!pending}/>
      </div>
    </div>
    {!link.ready&&link.code!=='connecting'&&<p id="routeHint" className="help">{link.detail||'请在 Windows 蓝牙设置中配对 iPhone。'}</p>}
  </>
}
function ApplicationRule({app,name,enabled}:{app:string;name:string;enabled:boolean}){
  const [missing,setMissing]=useState(false)
  return <div className="appRule" data-app={app}>
    {missing?<span className="appBadge" aria-hidden="true"><Icon name="bell"/></span>:
      <img className="appBadge" alt="" loading="lazy" src={'/app-icon/'+encodeURIComponent(app)} onError={()=>setMissing(true)}/>}
    <Toggle id={'app-'+app} label={name} checked={enabled} onChange={next=>post('allowApp',next,{app})}/>
  </div>
}
function Notifications(){
  const {phone,prefs,panelState}=useDesk('phone','prefs','panelState')
  const [query,setQuery]=useState('')
  const apps=phone.apps.filter(a=>(a.name+' '+a.app).toLocaleLowerCase().includes(query.trim().toLocaleLowerCase()))
  const status=phone.status.code
  const reason=panelState==='retry'?'正在重新接管手机面板。':
    panelState==='unavailable'?'这台电脑未提供可用的手机面板。':''
  return <section id="notifications" aria-label="通知">
    <div className="settingGroup">
      <Option id="notify" label="新信息提醒"/>
      <Option id="forward" label="转发 iPhone 应用通知"/>
      <Picker id="preview" label="通知预览" options={previews} value={prefs.preview} onChange={s=>setting('preview',s)}/>
    </div>
    {prefs.forward&&status!=='ready'&&<p className="help" id="noticeHint">
      {status==='connecting'?'正在连接 iPhone 通知服务…':'请在 iPhone 的“设置”中打开“蓝牙”，点按这台电脑旁的信息按钮，开启“共享系统通知”。'}
      {status!=='connecting'&&<button onClick={()=>post('retryNotifications')}>重试</button>}
    </p>}
    <div className="settingGroup">
      <Option id="startPanel" label="在开始菜单显示手机动态"/>
    </div>
    {prefs.startPanel&&reason&&<p className="help" id="panelStatus">{reason}</p>}
    <div className="appHeading"><h3>应用通知</h3>{phone.apps.length>8&&<input placeholder="搜索应用" aria-label="搜索应用" value={query} onChange={e=>setQuery(e.target.value)}/>}</div>
    {apps.length>0?<div className="settingGroup appRules">
      {apps.map(a=><ApplicationRule key={a.app} {...a}/>)}
    </div>:<p className="help">{query?'没有匹配的应用':'收到通知的应用会自动出现在这里，默认开启转发。'}</p>}
  </section>
}
function WallpaperSettings(){
  const {prefs:p,wallpaperBusy}=useDesk('prefs','wallpaperBusy')
  const active=p.wallpaper>0
  return <div className="settingGroup wallpaperGroup">
    <div className="pickerRow">
      <span className="pickerLabel">聊天背景</span>
      <div className="wallpaperActions">
        {active&&<button className="plain" id="resetWallpaper" disabled={wallpaperBusy} onClick={()=>post('wallpaper','reset')}>恢复默认</button>}
        <button className="plain" id="chooseWallpaper" disabled={wallpaperBusy} onClick={()=>post('wallpaper','pick')}>
          {wallpaperBusy?'处理中…':active?'更换图片':'选择图片'}
        </button>
      </div>
    </div>
    {active&&<div className="wallpaperPreview" aria-hidden="true">
      <img src={'/wallpaper/'+p.wallpaper} alt=""/>
      <span>你好</span><span>明天见</span>
    </div>}
  </div>
}
function Appearance(){
  const {prefs}=useDesk('prefs')
  return <section id="appearance" aria-label="外观">
    <div className="settingGroup pickers">
      <Picker id="theme" label="外观模式" options={themes} value={prefs.theme} onChange={s=>setting('theme',s)}/>
    </div>
    <WallpaperSettings/>
    <div className="settingGroup fontGroup">
      <div id="fontPreview"><span ref={observeBubble}>明天10点，带上iPhone。</span></div>
      <div id="font" style={{'--thumb-x':((prefs.font-13)/15*100)+'%'} as CSSProperties}>
        {getGlassEngine()&&!prefs.highContrast?
          <RangeSlider min={13} max={28} step={1} value={prefs.font} onChange={n=>setting('font',Math.round(n))}
            size="sm" label="文字大小" startIcon="none" endIcon="none" showValue color="#007aff" theme={prefs.dark?'dark':'light'}/>:
          <label>文字大小 {prefs.font}<input type="range" aria-label="文字大小" role="slider" min="13" max="28" value={prefs.font} onChange={e=>setting('font',e.target.valueAsNumber)}/></label>}
      </div>
    </div>
    <div className="settingGroup">
      <Option id="reduceGlass" label="降低透明度"/>
      <Option id="reduceMotion" label="减弱动态效果"/>
    </div>
  </section>
}
function General(){
  return <section id="general" aria-label="通用">
    <Connect/>
    <div className="settingGroup">
      <Option id="ctrlSend" label="用 Ctrl + Enter 发送"/>
      <Option id="syncRead" label="同步已读到 iPhone"/>
      <Option id="exclusive" label="运行时关闭“手机连接”"/>
      <Option id="autoStart" label="开机时自动启动"/>
      <Option id="tray" label="关闭窗口时保留在托盘"/>
    </div>
    <GlassButton id="quit" className="w-full bg-white dark:bg-[#2c2c2e] text-[#d62d25] dark:text-[#ff6961]"
      material="tinted" pull={false} onClick={()=>windowAction('quit')}>退出 iLink</GlassButton>
  </section>
}
function ConfirmationAddress(){
  const {thread,threads,contact}=useDesk('thread','threads','contact')
  const row=threads.find(t=>t.id===thread)
  return <p id="confirmNumber">{contact.name&&contact.name+'　'}{row?.endpoints?row.number:contact.number}</p>
}

export function Panels(){
  const {section,confirm,prefs,contact}=useDesk('section','confirm','prefs','contact')
  const [last,setLast]=useState<Section>('general')
  if(section&&last!==section)setLast(section)
  const selected=section||last
  return <>
    <GlassDialog open={!!section} onOpenChange={open=>{if(!open)settings(null)}}>
      <GlassDialogContent id="panel" dim={prefs.dark?.32:.16} tint={1} blur={0}
        optics={{tintColor:'#f2f2f7',borderAlpha:0,outlineAlpha:0,dark:{tintColor:'#151517',borderAlpha:0}}}
        className="max-w-[408px] p-0! gap-0!"
        onTransitionEnd={e=>{
          // 弹窗进场时缩放会改变弹出控件的视口尺寸，结束后让上游引擎再测一次。
          if(e.currentTarget===e.target&&e.propertyName==='scale')window.dispatchEvent(new Event('resize'))
        }}>
        <div className="sheetClip"><div className="sheet">
          <div className="sheetHead">
            <ScrollEdge/>
            <div className="panelTop">
              <GlassDialogTitle id="settingTitle">设置</GlassDialogTitle>
              <GlassButton id="dismiss" aria-label="关闭设置" className="w-10 px-0!"
                onClick={()=>settings(null)} pull={false} icon={<Icon name="close"/>}/>
            </div>
            <div id="sections"><GlassTabs key={prefs.dark?'dark':'light'} options={sections} value={selected} aria-label="设置分类" className={tabs}
              onValueChange={section=>{if(section)settings(section)}}/></div>
          </div>
          <div key={selected} className="panelContent" tabIndex={0} aria-label={sections.find(x=>x.value===selected)?.label}
            onScroll={e=>e.currentTarget.classList.toggle('hasScroll',e.currentTarget.scrollTop>0)}>
            {selected==='notifications'?<Notifications/>:selected==='appearance'?<Appearance/>:<General/>}
          </div>
        </div></div>
      </GlassDialogContent>
    </GlassDialog>
    <GlassDialog alert open={confirm} onOpenChange={open=>{if(!open&&confirm)finishConfirm(false)}}>
      <GlassDialogContent id="confirm" dim={.22} tint={opaque(prefs)?1:undefined}>
        <div className="recipient"><Portrait card={contact}/>
          <div><GlassDialogTitle id="confirmTitle">通过 iPhone 发送？</GlassDialogTitle>
          <ConfirmationAddress/></div>
        </div>
        <GlassDialogDescription id="confirmText">iPhone 会自动选择发送线路。如果 iMessage 不可用，可能回退到国际短信并产生费用。</GlassDialogDescription>
        <GlassDialogFooter>
          <GlassDialogClose id="decline">取消</GlassDialogClose>
          <GlassDialogClose variant="solid" id="accept" onClick={()=>finishConfirm(true)}>确认并发送</GlassDialogClose>
        </GlassDialogFooter>
      </GlassDialogContent>
    </GlassDialog>
  </>
}
