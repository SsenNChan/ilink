import type {GlassEngine,GlassView} from './components/liquid-glass/engine'

// 首次创建浏览器配置时，显卡驱动可能需要几秒来编译着色器。链接完成前控件沿用
// 首帧样式，仍可输入、搜索、操作菜单。只登记仍挂载的视图，不回放过期帧与按压。
export function linkGlass(gl:WebGL2RenderingContext,program:WebGLProgram,
    extension:KHR_parallel_shader_compile|null,finish:()=>GlassEngine|null,replace:(e:GlassEngine|null)=>void):GlassEngine|null{
  if(!extension)return finish()
  const done=()=>gl.isContextLost()||gl.getProgramParameter(program,extension.COMPLETION_STATUS_KHR)
  if(done())return finish()
  let engine:GlassEngine|null|undefined
  const waiting=new Set<GlassView>()
  const temporary=new Map<GlassView,HTMLElement>()
  const check=()=>{
    if(!done()){requestAnimationFrame(check);return}
    engine=gl.isContextLost()?null:finish()
    replace(engine)
    if(engine){
      for(const el of temporary.values())delete el.dataset.glassOff
      for(const view of waiting){view.dirty=true;engine.add(view)}
    }else for(const view of waiting)view.lost()
    waiting.clear()
    temporary.clear()
  }
  requestAnimationFrame(check)
  return {
    add(view){
      if(engine!==undefined){if(engine)engine.add(view);else view.lost();return}
      const el=view.canvas.parentElement
      if(el?.hasAttribute('data-glass-popup')&&!el.hasAttribute('data-glass-off')){
        el.dataset.glassOff=''
        temporary.set(view,el)
      }
      waiting.add(view)
    },
    remove(view){
      waiting.delete(view)
      const el=temporary.get(view)
      if(el){delete el.dataset.glassOff;temporary.delete(view)}
      engine?.remove(view)
    },
    wake(){engine?.wake()},
    light(view,how){engine?.light(view,how)},
    lit:view=>engine?.lit(view)??false,
    resolveColor:css=>engine?.resolveColor(css)??[1,1,1,1],
    drive(step){
      if(engine)return engine.drive(step)
      let last=performance.now(),off:(()=>void)|undefined
      const frame=(now:number)=>{
        if(engine){off=engine.drive(step);return}
        const dt=Math.max(0,Math.min(.05,(now-last)/1000));last=now
        if(step(dt))id=requestAnimationFrame(frame)
      }
      let id=requestAnimationFrame(frame)
      return ()=>{cancelAnimationFrame(id);off?.()}
    }
  }
}
