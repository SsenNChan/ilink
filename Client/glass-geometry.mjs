// 源文件按 upstream.json 校验后，仅在打包时适配几何、取景和弹出控件。
// 只给圆角矩形使用指数 2.5 的距离场。镜片、法线、遮罩与投影共用同一轮廓。
const profile = `
float deskCorner(vec2 q, vec2 halfSize, float radius) {
  if (min(q.x, q.y) <= 0.0) return max(max(q.x, q.y), 0.0);
  float shortSide = min(halfSize.x, halfSize.y);
  // 原引擎将正圆和胶囊半径截在短半轴内侧 0.5 CSS px。展开和收回时平滑切换。
  float curve = smoothstep(0.51 * uCssPx, 0.51 * uCssPx + shortSide * 0.08, shortSide - radius);
  if (curve <= 0.0) return length(q);
  vec2 power = q * q * sqrt(q);
  float g2 = pow(power.x + power.y, 0.4);
  return mix(length(q), g2, curve);
}
`;
function replaceOnce(source, before, after) {
  if (source.split(before).length !== 2) throw Error('无法定位上游实现 '+before);
  return source.replace(before,after);
}
// 主程序仍由上游代码编译、校验、绘制。只将首次可能同步等待的 LINK_STATUS
// 及后续初始化移入链接完成回调。无并行编译扩展时保留同步路径。
export function withParallelLink(source) {
  source=source.replaceAll('\r\n','\n');
  // 这里只用 edge、radial 和一个清除键。保留 uDrop、弹出面板、相邻镜片及 32 点磨砂。
  // 没用到的多水滴和 bezel 通过常量折叠去掉，避免驱动在冷启动重复展开大量分支。
  source=replaceOnce(source,'uniform vec4 uBezel;', 'const vec4 uBezel = vec4(0.0, 0.0, 1.0, 0.0);');
  source=replaceOnce(source,'uniform float uBezelShine;', 'const float uBezelShine = 0.0;');
  source=replaceOnce(source,'uniform float uDropCount;', 'const float uDropCount = 0.0;');
  // 法线和折射的采样坐标完全相同。复用中心与两侧距离，避免把整个形状函数内联六次。
  source=replaceOnce(source,'float height(vec2 p, float bevel) {','float deskHeight(float distanceToEdge, float bevel) {');
  source=replaceOnce(source,'clamp(-shape(p) / bevel,', 'clamp(-distanceToEdge / bevel,');
  source=replaceOnce(source,'float h = height(local, bevel);', 'float sx = shape(local + vec2(e, 0.0)), sy = shape(local + vec2(0.0, e));\n  float h = deskHeight(dist, bevel);');
  source=replaceOnce(source,'height(local + vec2(e, 0.0), bevel)', 'deskHeight(sx, bevel)');
  source=replaceOnce(source,'height(local + vec2(0.0, e), bevel)', 'deskHeight(sy, bevel)');
  source=replaceOnce(source,'vec2(shape(local + vec2(e, 0.0)) - dist, shape(local + vec2(0.0, e)) - dist)', 'vec2(sx - dist, sy - dist)');
  // 循环次数仍等于引擎提供的有效数量，避免静态展开所有四个相邻镜片。
  source=source.replace(/for \(int i = 0; i < 4; i\+\+\) \{\n\s*if \(float\(i\) >= (uNearCount|uDropCount)\) break;/g,'for (int i = 0; i < min(4, int($1)); i++) {');

  // 先提交链接再查询并行编译扩展。部分 WebView2 驱动若提前启用扩展，会在每次启动时重新编译。
  source=replaceOnce(source,'  gl.linkProgram(program)',
    '  gl.linkProgram(program)\n  return linkGlass(gl, program, gl.getExtension("KHR_parallel_shader_compile"), () => {');
  source=replaceOnce(source,'\n}\n\nlet engine: GlassEngine | null | undefined',
    '\n  }, ready => { engine = ready })\n}\n\nlet engine: GlassEngine | null | undefined');
  return "import {linkGlass} from '@/compile'\n"+source;
}
export function withCorners(source) {
  source=replaceOnce(source,'float roundRect(vec2 p, vec2 b, float r) {',
    profile+'float roundRect(vec2 p, vec2 b, float r) {');
  return replaceOnce(source,'length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - r;',
    'deskCorner(q, b, r) + min(max(q.x, q.y), 0.0) - r;');
}
// 只对已进入融合距离的按钮检查所属弹层。跨层按钮不能互相裁切、混色或传递高光。
export function withGlassPlanes(source) {
  const boundary='dialog,[role="dialog"],[role="alertdialog"],[data-glass-popup]';
  return replaceOnce(source,'if (k > 0.05) found.push(',
    `if (k > 0.05 && a.host.closest('${boundary}') === b.host.closest('${boundary}')) found.push(`);
}
export function withCanvasCorners(source) {
  const calls=/\b(ctx|shape|back)\.roundRect\(/g;
  if(!calls.test(source))throw Error('无法定位画布圆角');
  if(source.includes('drawAround(around,'))
    source=replaceOnce(source,'drawAround(around, document.body,', "drawAround(around, root.closest('.sheet') ?? document.body,");
  // 只有背景填充、渐变和裁切路径需要识别气泡的专用曲线。沿用本次绘制已读出的样式。
  if(source.includes('function drawDom(')){
    // 固定的背景图比消息更早绘制。保留固定定位登记，滚动时镜片不能复用旧位置的照片。
    source=replaceOnce(source,'      deferred.push({ element, opacity: parentOpacity })',
      "      if (element.id === 'wallpaperLayer') { found?.pinned.push(element); walk(element, parentOpacity, true, style); return }\n      deferred.push({ element, opacity: parentOpacity })");
    // 气泡的正文、点回与尾巴共用原尺寸，壁纸下的磨砂填充由伪元素绘制。
    source=replaceOnce(source,'  const originX = origin.left',`  const wallpaper = document.documentElement.matches('.hasWallpaper:not(.opaque)')
  const originX = origin.left`);
    source=replaceOnce(source,'    const backdropBlur =',`    const frame = wallpaper && element.matches('.msg:not(.self) > .bubble')
      ? getComputedStyle(element, '::before') : style
    const backdropBlur =`);
    source=replaceOnce(source,'.exec(style.backdropFilter)', '.exec(frame.backdropFilter)');
    source=replaceOnce(source,'} else paintFrame(style, box, rounded)', '} else paintFrame(frame, box, rounded)');
    const path='ctx.roundRect(box.x, box.y, box.w, box.h, rounded())';
    if(!source.includes(path))throw Error('无法定位背景圆角');
    source=source.replaceAll(path,'ctx.roundRect(box.x, box.y, box.w, box.h, rounded(), style)');
    // 消息由浏览器决定断行和中西文间距。原库的空格分词只用于其他界面文字。
    const text='drawText(ctx, node as Text, style, originX, originY, lang, intersects, range)';
    source="import {drawChatText} from '@/glass-text'\n"+replaceOnce(source,text,
      'if (!drawChatText(ctx, node as Text, style, origin, region, range)) '+text);
  }
  return "import {continuousRect} from '@/corners'\n"+source.replace(calls,'continuousRect($1, ');
}
export function withLayerBackdrop(source) {
  // 聊天玻璃读取消息。弹层内控件只读取当前设置页，显式传入的取景范围优先。
  source=replaceOnce(source,'  backdrop,\n  live = false,',"  backdrop = '.sheet',\n  live = false,");
  source=replaceOnce(source,'    engine.add(view)\n\n    return () => {',
    "    const stopReading = clear && readChatBehind(host, () => { page.stale = true; view.repaint = true; engine.wake() })\n    engine.add(view)\n\n    return () => {\n      if (stopReading) stopReading()");
  return "import {readChatBehind} from '@/popup-backdrop'\n"+source;
}
// Select 本身支持按下展开、滑过高亮、松开选择。仅为设置选择器跳过 GlassPopup
// 的延迟派发及按钮拉伸，保留按下高光和面板的 grow 弹簧。其他菜单沿用原库行为。
export function withPickerPress(source) {
  source=replaceOnce(source,'    host = el\n',`    host = el
    const fixedAnchor = el.hasAttribute('data-picker-trigger')
`);
  source=replaceOnce(source,'      pull: true,','      pull: !fixedAnchor,');
  source=replaceOnce(source,'return stepSwell(dt, snap) || morphing',
    'return (fixedAnchor && !snap ? stepGlow(dt) : stepSwell(dt, snap)) || morphing');
  const gate="el.addEventListener('pointerdown', onGate, { capture: true })";
  return replaceOnce(source,gate,'if (!fixedAnchor) '+gate);
}
export function withPopupBackdrop(source) {
  // 对话框自身从聊天快照中排除。设置选择器从对话框内部取景，跳过选项自身。
  source=replaceOnce(source,'drawDom(page.ctx, document.body, {',
    "drawDom(page.ctx, host?.closest('.sheet') ?? document.body, {");
  source=replaceOnce(source,'    panelView = view',`    panelView = view
    const stopWatching = watchPopupBackdrop(host, el, () => {
      page.stale = true
      view.dirty = true
      e.wake()
    })`);
  source=replaceOnce(source,'    return () => {\n      e.remove(view)\n      el.removeEventListener(\'pointerdown\', onPick)',
    "    return () => {\n      stopWatching()\n      e.remove(view)\n      el.removeEventListener('pointerdown', onPick)");
  source=replaceOnce(source,"    e.add(view)\n    return () => {\n      removeEventListener('keydown',",
    "    const stopReading = readChatBehind(el, () => { for (const p of pages) p.stale = true; dirty() })\n    e.add(view)\n    return () => {\n      stopReading()\n      removeEventListener('keydown',");
  return "import {watchPopupBackdrop,readChatBehind} from '@/popup-backdrop'\n"+source;
}
