import type {Reaction} from './session'
import {dateOf,timeOf} from './text'

const kinds={
  heart:['比心','#ff798c','#f32853'],
  like:['赞','#ffdc65','#ffac19'],
  dislike:['踩','#ffdc65','#ffac19'],
  laugh:['好笑','#70cfff','#1287ed'],
  emphasis:['感叹号','#ff8277','#f13b33'],
  question:['问号','#bf8cfb','#8856ef']
} as const

// 以路径绘制六个符号，字形不依赖系统的表情字体，也不会混入正文选区。
function SymbolPath({kind}:{kind:Reaction['kind']}){
  switch(kind){
    case 'heart':return <>
      <path d="M12 21.7C10.4 21.7 1.5 15 1.5 8.7 1.5 2.2 8.4.7 12 5.6 15.6.7 22.5 2.2 22.5 8.7 22.5 15 13.6 21.7 12 21.7Z"/>
      <path d="M4.1 8.4C4.2 6.9 5.4 5.5 7 5.5" fill="none" stroke="white" strokeOpacity=".44" strokeWidth="1.6" strokeLinecap="round"/>
    </>
    case 'like':
    case 'dislike':return <g transform={kind==='dislike'?'rotate(180 12 12)':undefined}>
      <rect x="1.7" y="9.3" width="4.5" height="11.7" rx="1.6"/>
      <path d="M7.5 10.4C7.5 9 9.9 8.1 11 6c.7-1.4.7-2.9 1.2-4.1.6-1.4 3.7-1 3.7 2.5 0 1.3-.5 2.7-1 4h4.4c3.5 0 4 3.1 2.3 4.5 1.1 1.1.7 3.1-.7 3.8.7 1.2.1 2.7-1.1 3.1 0 1.5-1.2 2.3-3.2 2.3h-3.1c-2.3 0-4.2-.8-5.2-1.4-.6-.3-.8-.7-.8-1.5z"/>
      <path d="M15.8 10.1h3.4" fill="none" stroke="white" strokeOpacity=".42" strokeWidth="1.45" strokeLinecap="round"/>
    </g>
    case 'laugh':return <g transform="rotate(-12 12 12)">
      {[0,1].map(i=><g key={i} transform={'translate('+(i?4.3:1.6)+' '+(i?12.3:1.6)+')'}>
        <path d="M0 1.3Q0 0 1.4 0t1.4 1.3v2.2h2.6V1.3Q5.4 0 6.8 0t1.4 1.3v7.2q0 1.3-1.4 1.3T5.4 8.5V6H2.8v2.5q0 1.3-1.4 1.3T0 8.5Z"/>
        <path fillRule="evenodd" d="M9 8.1 11.3 1.5Q11.8 0 13.6 0t2.3 1.5l2.3 6.6q.45 1.7-1.3 1.7-1.1 0-1.4-1l-.3-1.1H12l-.3 1.1q-.3 1-1.4 1Q8.55 9.8 9 8.1Zm3.6-2.6h2l-1-3.4Z"/>
      </g>)}
    </g>
    case 'emphasis':return <g transform="rotate(7 12 12)">
      {[7.8,16.2].map(x=><g key={x} transform={'translate('+x+' 0)'}>
        <path d="M-2.8 4.9Q-3 1.5 0 1.5t2.8 3.4L2 13.7q-.2 1.8-2 1.8t-2-1.8Z"/>
        <circle cy="19.7" r="2.7"/>
      </g>)}
    </g>
    case 'question':return <g transform="rotate(9 12 12)">
      <path d="M4.5 7.1C4.5 3.4 8.2 1 12.1 1c4.9 0 7.9 2.6 7.9 6.4 0 5.7-5.8 5.3-6.1 8-.2 1.8-4.7 1.8-4.7-.7 0-4.7 5.3-4.9 5.3-7.2 0-1.3-1-2.1-2.6-2.1-1.4 0-2.3.7-2.9 2.3C8.2 10.3 4.5 9.7 4.5 7.1Z"/>
      <circle cx="11.4" cy="20.3" r="2.7"/>
    </g>
  }
}

export function Tapback({mark,id,name}:{mark:Reaction;id:number;name:string}){
  const [label,bright,deep]=kinds[mark.kind]
  const hint=name+'，'+label+'，'+dateOf(mark.at)+' '+timeOf(mark.at)
  const paint='tap-ink-'+id
  return <span className="tapback" role="img" data-kind={mark.kind} aria-label={hint} dir="ltr">
    <svg aria-hidden="true" viewBox="0 0 40 40">
      <g className="tapbackCloud" strokeWidth="1.8">
        <circle cx="23" cy="17" r="16"/>
        <circle cx="8.2" cy="30.9" r="4.45"/>
        <circle cx="2.65" cy="37.6" r="2.1" stroke="none"/>
      </g>
      <defs><linearGradient id={paint} x2="0%" y2="100%">
        <stop stopColor={bright}/><stop offset="1" stopColor={deep}/>
      </linearGradient></defs>
      <g transform="translate(11 5)" fill={'url(#'+paint+')'}><SymbolPath kind={mark.kind}/></g>
    </svg>
  </span>
}
