// 只在显示层选择允许断行的位置。原有空格、换行和字符都保存在文本节点中。
const segmenter=typeof Intl.Segmenter==='function'?new Intl.Segmenter('zh-Hans',{granularity:'word'}):null
const clock=/(?<![\d.:])(?:[01]?\d|2[0-3])[:：][0-5]\d(?:[:：][0-5]\d)?(?!\d)/
const measure=/(?<![\d.])\d{1,4}(?:\.\d{1,2})?[ \u00a0]?(?:公里|千米|厘米|毫米|公斤|分钟|小时|毫秒|像素|个月|点钟|[岁层页条天年月日号时点分秒次个元米克度倍万亿℃%％]|°[CF]|(?:kHz|MHz|GHz|Hz|kg|km|cm|mm|GB|MB|TB|px|pt|ms|min|AM|PM)\b)/
const lastWords=/(?<![A-Za-z0-9_])[A-Za-z]{1,6} [A-Za-z]{1,5}(?=[.!?…’”")\]]{0,3}[ \t]*$)/
const token=new RegExp([clock,measure,/\p{Script=Han}+/u,lastWords].map(x=>x.source).join('|'),'giu')
const chineseCount=/[一二两三四五六七八九十几]{1,3}(?:个小时|分钟|小时|公里|公斤|个月|[个条位张本件次杯点天年月周])(?:半)?/gu
const han=/^\p{Script=Han}/u
const closing=/^[，。！？；：、”’」』》】）…,.!?)\]]{0,4}[ \t]*$/u

function group(parent:HTMLElement,s:string){
  const span=document.createElement('span')
  span.className='keepWord'
  span.textContent=s
  parent.append(span)
}

function chinese(parent:HTMLElement,s:string,last:boolean){
  // 标点、数字或西文之间的短语作为一个整体换行，例如「拍一张 Live Photo」。
  if(s.length>=2&&s.length<=4){group(parent,s);return}
  // 先识别带量词的短语，避免分词器把「分了三个」切成「分 / 了三 / 个」。
  let start=0
  for(const m of s.matchAll(chineseCount)){
    if(m.index>start)words(parent,s.slice(start,m.index),false)
    group(parent,m[0])
    start=m.index+m[0].length
  }
  if(start<s.length)words(parent,s.slice(start),last)
}

function words(parent:HTMLElement,s:string,last:boolean){
  if(s.length<2||!segmenter){
    if(last&&s.length>=2){parent.append(s.slice(0,-2));group(parent,s.slice(-2))}
    else parent.append(s)
    return
  }
  // 只保护能放进最窄气泡的短词。末尾为单字时连上前一个词，避免拆开「提醒你」。
  const segments=segmenter.segment(s)
  if(last){
    // 分词器可能将词典外的地名、人名逐字拆开。只合并句末连续的二至四个单字。
    let tail=s.length
    while(tail>0&&s.length-tail<5&&segments.containing(tail-1)?.segment.length===1)tail--
    if(s.length-tail>=2&&s.length-tail<=4){
      if(tail)words(parent,s.slice(0,tail),false)
      group(parent,s.slice(tail));return
    }
  }
  let previous=''
  const put=(word:string)=>word.length>=2&&word.length<=5?group(parent,word):parent.append(word)
  for(const {segment,index} of segments){
    const end=last&&index+1===s.length
    const particle=/^[了着过]$/u.test(segment)&&previous.length>0
    if(segment.length===1&&previous.length<=4&&(end||particle)){
      previous+=segment
    }else{
      if(previous)put(previous)
      previous=segment
    }
  }
  if(previous)put(previous)
}

export function readable(parent:HTMLElement,text:string,atEnd:boolean){
  let i=0
  for(const m of text.matchAll(token)){
    const part=m[0],end=m.index+part.length
    if(m.index>i)parent.append(text.slice(i,m.index))
    if(han.test(part))chinese(parent,part,atEnd&&text.length-end<9&&closing.test(text.slice(end)))
    else if(part.length<=9&&(!/^[a-z]/i.test(part)||atEnd))group(parent,part)
    else parent.append(part)
    i=end
  }
  if(i<text.length)parent.append(text.slice(i))
}
