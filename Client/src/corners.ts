// 常规控件与镜片用指数 2.5，多行气泡用 2.6。两段三次贝塞尔在对角线镜像，
// 在直边上的前两个控制点共线，使衔接处曲率归零。最大径向误差小于半径的 0.015%。
const standard={a:.172617241,b:.515716567,d:.757858283}
const message={a:.192696654,b:.531966357,d:.765983179}
type Radii=number|{x:number;y:number}[]
type Path=CanvasRenderingContext2D|Path2D

// 一行文字高 1.23em，上下留白合计 1.44em，二者之比不受字号和显示缩放影响。
// 只在尺寸变化时切换轮廓，滚动时不遍历消息，也不强制读取布局。
const bubbles=new ResizeObserver(entries=>{
  for(const e of entries)e.target.toggleAttribute('data-one-line',2*e.contentRect.height<=e.borderBoxSize[0].blockSize)
})
export function observeBubble(node:HTMLElement|null){
  if(!node)return
  bubbles.observe(node)
  return ()=>bubbles.unobserve(node)
}

export function continuousRect(p:Path,x:number,y:number,w:number,h:number,r:Radii,style?:CSSStyleDeclaration){
  const multi=typeof r==='number'&&r>0&&!!style?.getPropertyValue('--bubble-curve')
  if(w<=0||h<=0||typeof r!=='number'||r<=0||(!multi&&r>=Math.min(w,h)/2-.01)){
    // 胶囊始终保留半圆端头。只有很窄的多行消息在半径受限时仍要保留连续曲率。
    p.roundRect(x,y,w,h,r)
    return
  }
  r=Math.min(r,w/2,h/2)
  const {a,b,d}=multi?message:standard
  const l=x+r,t=y+r,u=x+w-r,v=y+h-r,A=a*r,B=b*r,D=d*r
  p.moveTo(l,y)
  p.lineTo(u,y)
  p.bezierCurveTo(u+A,y,u+B,y,u+D,t-D)
  p.bezierCurveTo(x+w,t-B,x+w,t-A,x+w,t)
  p.lineTo(x+w,v)
  p.bezierCurveTo(x+w,v+A,x+w,v+B,u+D,v+D)
  p.bezierCurveTo(u+B,y+h,u+A,y+h,u,y+h)
  p.lineTo(l,y+h)
  p.bezierCurveTo(l-A,y+h,l-B,y+h,l-D,v+D)
  p.bezierCurveTo(x,v+B,x,v+A,x,v)
  p.lineTo(x,t)
  p.bezierCurveTo(x,t-A,x,t-B,l-D,t-D)
  p.bezierCurveTo(l-B,y,l-A,y,l,y)
  p.closePath()
}
