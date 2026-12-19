import { build } from 'esbuild';
import { readFileSync,writeFileSync,readdirSync } from 'node:fs';
import { execFileSync } from 'node:child_process';
import { createHash } from 'node:crypto';
import { resolve } from 'node:path';
import { withDeskEdges } from './glass-profile.mjs';
import { withCorners,withCanvasCorners,withLayerBackdrop,withPopupBackdrop,withPickerPress,withParallelLink,withGlassPlanes } from './glass-geometry.mjs';

const base='src/components/liquid-glass/';
const files=JSON.parse(readFileSync('upstream.json','utf8'));
for(const [file,digest] of Object.entries(files.files)){
  const actual=createHash('sha256').update(readFileSync(base+file)).digest('hex');
  if(actual!==digest)throw Error('组件库原文件有改动 '+file);
}
console.log('Liquid Glass UI · '+Object.keys(files.files).length+' 个原文件校验通过');
// 如果新增的界面需要多水滴或 bezel 光学模式，先恢复对应的 uniform。
for(const path of readdirSync('src',{recursive:true})){
  if(!/\.tsx?$/.test(path)||/^components[\\/]/.test(path))continue;
  if(/\bGlassSearch\b|data-glass-drop|['"]bezel['"]|\b(?:bezel|droplets)\s*:/.test(readFileSync(resolve('src',path),'utf8')))
    throw Error('请检查 glass-geometry.mjs 中的着色器常量与新控件匹配性 '+path);
}
execFileSync(process.execPath,['node_modules/@tailwindcss/cli/dist/index.mjs','-i','src/design.css','-o','../App/Web/app.css','--minify'],{stdio:'inherit'});
// 常用字面未覆盖的汉字才请求相应分片。各范围互斥，保留完整的字重轴与字距设置。
const pages=JSON.parse(readFileSync('font-pages.json','utf8'));
const extended={compat:'F900-FAFF',ext1:'20000-23FFF',ext2:'24000-27FFF',ext3:'28000-323AF'};
const rules=Object.keys(pages).filter(name=>name!=='Han1-core.ttf').map(name=>{
  const key=name.slice(5,-4),start=parseInt(key,16)*2048;
  const range=extended[key]??[Math.max(0x3400,start),start+2047].map(n=>n.toString(16)).join('-');
  return `@font-face{font-family:"Desk Extra";src:url("/${name}") format("truetype");font-weight:100 900;font-display:swap;size-adjust:96.8%;unicode-range:U+${range}}`;
});
writeFileSync('../App/Web/app.css',rules.join(''),{flag:'a'});
// 只给 Layer 和 Popup 提供应用的镜片配置。Slider 与 Switch 使用自己的独立渲染器。
const material={name:'desk-material',setup(builder){
  // 上游文件保持逐字校验。边缘在原来的 WebGL 绘制中完成，沿用镜片真实轮廓。
  builder.onLoad({filter:/[\\/]liquid-glass[\\/]engine\.ts$/},({path})=>{
    const geometry=withGlassPlanes(withCorners(readFileSync(path,'utf8')));
    return {contents:withParallelLink(withDeskEdges(geometry)),loader:'ts'};
  });
  builder.onLoad({filter:/[\\/]liquid-glass[\\/](?:dom-snapshot|glass-lens)\.tsx?$/},({path})=>({
    contents:withCanvasCorners(readFileSync(path,'utf8')),loader:path.endsWith('x')?'tsx':'ts',
  }));
  builder.onLoad({filter:/[\\/]liquid-glass[\\/]glass-layer\.tsx$/},({path})=>({
    contents:withLayerBackdrop(readFileSync(path,'utf8').replaceAll('\r\n','\n')),loader:'tsx',
  }));
  builder.onLoad({filter:/[\\/]liquid-glass[\\/]glass-popup\.tsx$/},({path})=>({
    contents:withPickerPress(withPopupBackdrop(readFileSync(path,'utf8').replaceAll('\r\n','\n'))),loader:'tsx',
  }));
  builder.onResolve({filter:/^\.\/engine$/},({importer})=>{
    if([resolve(base,'glass-layer.tsx'),resolve(base,'glass-popup.tsx')].includes(importer))
      return {path:resolve('src/material.ts')};
  });
}};
const result=await build({entryPoints:['src/main.tsx'],plugins:[material],bundle:true,minify:true,charset:'utf8',target:'chrome120',format:'iife',jsx:'automatic',metafile:true,legalComments:'inline',
  define:{'process.env.NODE_ENV':'"production"'},outfile:'../App/Web/app.js'});
const included=new Set();
for(const source of Object.keys(result.metafile.inputs)){
  if(!source.startsWith('node_modules/'))continue;
  let path=source.split('/').slice(1);included.add(path[0].startsWith('@')?path.slice(0,2).join('/'):path[0]);
}
const notices=[['Liquid Glass UI',base+'LICENSE'],...Array.from(included).sort().map(name=>[name,'node_modules/'+name+'/LICENSE']),['tailwindcss','node_modules/tailwindcss/LICENSE']];
const license=notices.map(([name,path])=>name+'\n'+readFileSync(path,'utf8').trim()).join('\n\n');
writeFileSync('../App/Web/ThirdPartyNotices.txt',license+'\n');
const components=Object.keys(result.metafile.inputs).filter(x=>x.startsWith(base)&&x.endsWith('tsx')).map(x=>x.slice(base.length)).sort();
console.log(components.join(' '));
