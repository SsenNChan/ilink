// 只在常规镜片上叠加明暗。用原库的轮廓距离和方向，圆形、胶囊和分离的清除键
// 都跟随同一条边。正值为浅色、负值为深色，菜单与触发器共享这条边。
const shadow = `
  if (uDeskEdge != 0.0) {
    float offset = caster(local - vec2(0.0, uShadowOffset)) / uCssPx;
    float ambient = uShadow * abs(uDeskEdge);
    // outsideCol 随后会做伽马换算。下面的值是最终可见的不透明度。
    float alpha = ambient * (1.0 - smoothstep(-8.0, 8.0, offset));
    sh = 1.0 - pow(1.0 - alpha, 2.2);
  }
`;

const light = `
  float deskStroke = 0.0;
  if (uDeskEdge != 0.0) {
    float inset = max(0.0, -dist / uCssPx);
    float sides = dir.x * dir.x;
    float vertical = 1.0 - sides;
    float topPx = max(0.0, (local.y + uHalf.y) / uCssPx);
    float bottomPx = max(0.0, (uHalf.y - local.y) / uCssPx);
    if (uDeskEdge > 0.0) {
      // 在物理像素上积分一条半点宽的细线，避免缩放后亮边断开或变成整圈粗边。
      float footprint = max(0.001, uDevicePx / uCssPx);
      float mid = dist / uCssPx - 0.03;
      float start = max(-0.25, mid - 0.5 * footprint);
      float end = min(0.25, mid + 0.5 * footprint);
      deskStroke = max(0.0, end - start) / footprint * mix(0.105, 0.296, sides) * uDeskEdge;
      // 顶部有一条柔和的内阴影，最靠近上下边界处回到高光。多行时不拉长阴影。
      float topBand = smoothstep(1.6, 9.0, topPx) * (1.0 - smoothstep(10.5, 23.0, topPx));
      float sideBand = (1.0 - smoothstep(2.0, 16.0, inset)) * sides;
      float highlight = (1.0 - smoothstep(2.0, 5.4, min(topPx, bottomPx))) * vertical;
      glass += vec3(0.008) * highlight * uDeskEdge;
      glass *= 1.0 - 0.020 * max(topBand, sideBand) * uDeskEdge;
    } else {
      // 深色无白色描边。亮度在上下两个切面最强，绕到两侧时消失。
      mask = mix(mask, clamp(0.5 - dist / uDevicePx, 0.0, 1.0), -uDeskEdge);
      float bevelPx = inset / 0.88;
      float gleam = 0.252 * exp(-bevelPx * bevelPx) + 0.065 * exp(-inset / 2.25);
      glass = mix(glass, vec3(1.0), gleam * vertical * vertical * -uDeskEdge);
    }
  }
`;

export function withDeskEdges(source) {
  // 只增补最终明暗和影子，快照、折射、按压形变和帧调度仍由原库控制。
  function before(anchor, extra) {
    const at = source.indexOf(anchor);
    if (at < 0 || source.indexOf(anchor, at + 1) !== -1) throw Error('无法定位玻璃配置 '+anchor);
    source = source.slice(0, at) + extra + '\n' + source.slice(at);
  }
  before('uniform float uCssPx;', 'uniform float uDeskEdge;');
  before("    set('uCssPx', 1 / unit)", "    set('uDeskEdge', m.deskEdge ?? 0)");
  before('  vec4 outsideCol = vec4(', shadow);
  before('  // Glow: light let in at one point', light);
  before('  // Front layer (selected labels)', '  col = mix(col, vec4(0.0, 0.0, 0.0, 1.0), deskStroke * cover);');
  return source;
}
