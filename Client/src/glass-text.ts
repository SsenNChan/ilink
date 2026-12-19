// 玻璃只是正文的第二次绘制。断行、空格、混排间距和字素位置都以 WebView 的行盒为准。
// 缓存用正文块的局部坐标，滚动只移动原点。离开会话的文本节点可随 DOM 一起回收。
type Region=Pick<DOMRect,'left'|'right'|'top'|'bottom'>
type Ink={text:string;x:number;y:number}
type Row={left:number;right:number;top:number;bottom:number;start?:number;ink?:Ink[]}
type Layout={raw:string;key:string;width:number;height:number;rows:Row[]}
let layouts=new WeakMap<Text,Layout>()
const invalidate=()=>{layouts=new WeakMap()}
document.fonts.addEventListener('loadingdone',invalidate)
document.fonts.addEventListener('loadingerror',invalidate)

function lines(node:Text,range:Range,box:DOMRect,key:string):Layout{
  const raw=node.data
  const cached=layouts.get(node)
  if(cached&&cached.raw===raw&&cached.key===key&&cached.width===box.width&&cached.height===box.height)return cached
  range.selectNodeContents(node)
  const rows:Row[]=[]
  // 同一行可能因双向排版、空格或不同字面产生多个矩形。
  for(const rect of range.getClientRects()){
    if(!rect.height)continue
    const left=rect.left-box.left,right=rect.right-box.left,top=rect.top-box.top,bottom=rect.bottom-box.top
    const row=rows.at(-1)
    if(row&&(top+bottom)/2>row.top&&(top+bottom)/2<row.bottom){
      row.left=Math.min(row.left,left);row.right=Math.max(row.right,right)
      row.top=Math.min(row.top,top);row.bottom=Math.max(row.bottom,bottom)
    }else rows.push({left,right,top,bottom})
  }
  if(rows.length)rows[0].start=0
  const layout={raw,key,width:box.width,height:box.height,rows}
  layouts.set(node,layout)
  return layout
}

// 用字符所在的实际行二分定位行首。仅解析本次玻璃取景范围内的几行，长链接也不必从头量起。
function lineStart(rows:Row[],i:number,node:Text,range:Range,box:DOMRect){
  const row=rows[i]
  if(!row)return node.length
  if(row.start!==undefined)return row.start
  const edge=box.top+(rows[i-1].bottom+row.top)/2
  let lo=rows[i-1].start??0,hi=rows[i+1]?.start??node.length
  while(lo<hi){
    const mid=(lo+hi)>>>1
    range.setStart(node,mid);range.setEnd(node,mid+1)
    const r=range.getBoundingClientRect()
    if((r.top+r.bottom)/2<edge)lo=mid+1
    else hi=mid
  }
  return row.start=lo
}

const graphemes=new Intl.Segmenter(undefined,{granularity:'grapheme'})
const individual=/[\p{Ideographic}\p{Script=Hiragana}\p{Script=Katakana}\p{Script=Hangul}\p{Extended_Pictographic}\u3000-\u303f\uff00-\uffef]/u
function position(rows:Row[],i:number,node:Text,range:Range,box:DOMRect){
  const start=lineStart(rows,i,node,range,box),end=lineStart(rows,i+1,node,range,box)
  const text=node.data.slice(start,end),ink:Ink[]=[]
  const put=(a:number,b:number)=>{
    if(a>=b)return
    range.setStart(node,start+a);range.setEnd(node,start+b)
    const r=range.getBoundingClientRect()
    if(r.width>0)ink.push({text:text.slice(a,b),x:r.left-box.left,y:(r.top+r.bottom)/2-box.top})
  }
  // 汉字的 pdNN 字距和 text-autospace 不会自动传给 Canvas。逐字素定位，保留西文连字与字偶距。
  let a=0
  for(const {index,segment} of graphemes.segment(text)){
    const space=/^\s+$/u.test(segment)
    if(!space&&!individual.test(segment))continue
    put(a,index)
    a=index+segment.length
    if(!space)put(index,a)
  }
  put(a,text.length)
  return ink
}

export function drawChatText(ctx:CanvasRenderingContext2D,node:Text,style:CSSStyleDeclaration,
  origin:Pick<DOMRect,'left'|'top'>,region:Region|undefined,range:Range){
  const body=node.parentElement?.closest('.bodyText')
  if(!body)return false
  if(!/\S/u.test(node.data))return true
  const box=body.getBoundingClientRect()
  const font=style.fontStyle+' '+style.fontWeight+' '+style.fontSize+' '+style.fontFamily
  const spacing=style.letterSpacing,dir=style.direction==='rtl'?'rtl':'ltr'
  const key=[font,spacing,dir,style.fontFeatureSettings,style.lineHeight,devicePixelRatio].join('/')
  const {rows}=lines(node,range,box,key)
  let baseline:number|undefined
  for(let i=0;i<rows.length;i++){
    const row=rows[i]
    if(region){
      if(box.top+row.top>=region.bottom)break
      if(box.top+row.bottom<=region.top||box.left+row.right<=region.left||box.left+row.left>=region.right)continue
    }
    if(baseline===undefined){
      ctx.font=font
      ctx.letterSpacing=spacing==='normal'?'0px':spacing
      ctx.direction=dir
      ctx.textAlign='left'
      ctx.textBaseline='alphabetic'
      ctx.fillStyle=style.color
      const metrics=ctx.measureText('Hg')
      baseline=(metrics.fontBoundingBoxAscent-metrics.fontBoundingBoxDescent)/2
    }
    const parts=row.ink??=position(rows,i,node,range,box)
    for(const part of parts)ctx.fillText(part.text,box.left-origin.left+part.x,box.top-origin.top+part.y+baseline)
  }
  return true
}
