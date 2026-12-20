// 在原库的同一绘制通道中配置透明玻璃。控件本身仍处理背景、折射、形变和动画。
import {getGlassEngine as original,GLOW,GLOW_SMALL,MORPH_GLOW,MORPH_GLOW_SMALL,LIGHT,type GlassEngine,type GlassView,type GlassLens} from './components/liquid-glass/engine'
export * from './components/liquid-glass/engine'

// 点按的面光和按钮闪光分属两组参数。只调整强度，不改变弹簧和触发范围。
LIGHT.strength*=.2
LIGHT.strengthDark*=.2
for(const light of [GLOW,GLOW_SMALL,MORPH_GLOW,MORPH_GLOW_SMALL])light.amount*=.2

const surfaces='.barGlass,.searchGlass,.sideSearchGlass,#state,#composer,#dismiss,#refresh,#quit,#openPhone,#cancelSearch,.toolMenu,.composeMenu,.pickerMenu,.pickerButton'
const saved=new WeakMap<GlassView,GlassView['lens']>()
const adapters=new WeakMap<GlassEngine,GlassEngine>()

// 由 glass-profile.mjs 给已有的着色器增补一项参数，0 表示沿用原有面板材质。
type DeskLens=GlassLens & {deskEdge?:number}
// 只抬高中性灰的亮度，保持 67% 的背景透过率。黑底上中心从 32 变为 35。
const darkTint=105/255
const mix=(a:number,b:number,t:number)=>a+(b-a)*t
function picker(lens:DeskLens,dark:boolean,opaque:boolean){
  const glass=lens.refraction!
  const color:GlassLens['color']=dark?(opaque?[.26,.26,.27]:[114/255,114/255,116/255]):[249/255,249/255,251/255]
  const frost=opaque ? 1 : dark ? .38 : .46,blur=opaque?0:12
  const edge={bendDepth:.88,bendCurve:5,saturation:1.25,frostEdge:1}
  lens.reflection=undefined
  lens.shadow=0
  lens.cursorLight=false
  lens.strength=0
  lens.color=color
  lens.border=dark?[1,1,1]:[0,0,0]
  lens.borderWidth=.65
  lens.borderAlpha=dark ? .22 : .14
  lens.tune={...lens.tune,...edge,mirror:0}
  Object.assign(glass,{frost,blur,blurMix:1,dispersion:0})
}
function applyMaterial(host:HTMLElement,lens:DeskLens,chat:boolean){
  const glass=lens.refraction
  const root=document.documentElement.classList
  // 弹出的菜单可能挂在 body 上，沿用触发控件传给它的玻璃色调。
  const dark=root.contains('dark')||root.contains('hasWallpaper')&&
    (chat||host.hasAttribute('data-glass-popup')&&host.dataset.glassTone==='dark')
  const opaque=root.contains('opaque')
  if(!glass){
    // 实色操作保留按钮颜色，只去掉过亮的内圈。
    lens.shadow=0
    lens.edgeClear=0
    lens.tune={...lens.tune,mirror:0,rim:0,inner:0,fresnel:0,caustic:0,reflection:0}
    lens.deskEdge=host.id==='quit'?(dark?-1:1):-.32
    return
  }
  if(host.matches('.pickerMenu,.pickerButton'))return picker(lens,dark,opaque)
  const menu=host.matches('.toolMenu,.composeMenu,.tools,.composeTools,.sideTools')
  // GlassPopup 在两个画布上绘制同一次展开，strength 从 1 变为 0。
  const card=menu?Math.max(0,Math.min(1,1-lens.strength)):0
  lens.deskEdge=dark?-1:1
  // 同时把范围传给原库的局部重绘裁剪，避免把下方的淡影切在第三个物理像素。
  lens.shadow=dark ? .040 : .015
  lens.shadowOffset=4/lens.unit
  lens.shadowSoftness=8/(1.5*lens.unit)
  // 各种形状用同一中性底色，保证黑白背景上的中心亮度相同。
  const tint=dark ? .33 : host.id==='composer' ? .54 : .50
  const shade=dark?(opaque?35/255:darkTint):251/255
  glass.frost=opaque?1:mix(tint,dark ? .37 : .52,card)
  lens.color=[shade,shade,shade]
  if(menu){
    // 先折射再磨砂。只在展开的面板上晕开颜色，边缘和中心均不掺回清晰字形。
    glass.blur=opaque?0:12*card
    glass.blurMix=1
    glass.dispersion=mix(.12,.035,card)
    glass.refract=mix(44,51,card)
    lens.tune={...lens.tune,bendCurve:mix(1.6,1.9,card),bendDepth:mix(1,1.85,card),
      frostEdge:1,saturation:mix(1,1.1,card)}
    const second=lens.blob?.material
    if(second)second.blur=opaque?0:12
  }
  // 只折射真实位于镜片下方的内容。远处气泡的镜面贴图需要等到滚动结束才换帧。
  lens.reflection=undefined
  lens.cursorLight=false
  lens.tune={...lens.tune,mirror:0,rim:0,inner:0,fresnel:0,caustic:0,reflection:0}
  if(lens.border)lens.borderAlpha=0
  if(lens.outline)lens.outline={...lens.outline,alpha:0}
}

export function getGlassEngine():GlassEngine|null {
  const engine=original()
  if(!engine)return null
  const existing=adapters.get(engine)
  if(existing)return existing
  const adapted:GlassEngine={
    ...engine,
    add(view){
      const host=view.canvas.parentElement
      if(host?.matches(surfaces)&&!saved.has(view)){
        const source=view.lens
        const anchor=host.classList.contains('pickerButton'),chat=!!host.closest('.chatSurface')
        saved.set(view,source)
        view.lens=refresh=>{
          const lens=source(refresh)
          // grow 的第一段和最后一段在按钮内外分开绘制。仅静止时省去按钮的镜片。
          if(anchor&&!host.matches('[aria-expanded=true],[data-glass-morphing]'))return null
          if(lens)applyMaterial(host,lens,chat)
          return lens
        }
      }
      engine.add(view)
    },
    remove(view){
      engine.remove(view)
      const source=saved.get(view)
      if(source){view.lens=source;saved.delete(view)}
    },
  }
  adapters.set(engine,adapted)
  return adapted
}
