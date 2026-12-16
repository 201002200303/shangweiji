import {useId,useLayoutEffect,useRef,useState} from 'react';
import {Check,ChevronDown,X} from 'lucide-react';

export type SearchOption={value:string;label:string;detail?:string;keywords?:string};
type Props={label:string;value:string;options:SearchOption[];onSelect:(value:string)=>void};

export function SearchableSelect({label,value,options,onSelect}:Props) {
  const id=useId();
  const input=useRef<HTMLInputElement>(null);
  const list=useRef<HTMLDivElement>(null);
  const [open,setOpen]=useState(false);
  const [query,setQuery]=useState('');
  const [cursor,move]=useState(0);
  const selected=options.find(o=>o.value===value);
  const tokens=query.trim().toLowerCase().split(/\s+/);
  const matches=options.filter(o=>{
    const text=[o.label,o.detail,o.keywords,o.value].join(' ').toLowerCase();
    return tokens.every(token=>text.includes(token));
  });
  const index=Math.min(cursor,matches.length-1);
  function show() {
    if(open)return;
    setQuery('');
    move(Math.max(0,options.findIndex(o=>o.value===value)));
    setOpen(true);
  }
  function search(text:string) {setQuery(text);move(0);setOpen(true)}
  function close() {setOpen(false);setQuery('')}
  function dismiss() {
    close();
    // The next keystroke starts a fresh search even if focus stays in the combobox.
    requestAnimationFrame(()=>{if(document.activeElement===input.current)input.current?.select()});
  }
  function choose(option:SearchOption) {
    dismiss();
    onSelect(option.value);
  }
  useLayoutEffect(()=>{
    const box=list.current;
    if(!box||!input.current)return;
    const rect=input.current.getBoundingClientRect();
    const above=rect.top>window.innerHeight-rect.bottom && window.innerHeight-rect.bottom<240;
    box.style.bottom=above?'100%':'auto';
    box.style.maxHeight=Math.min(240,Math.max(96,(above?rect.top:window.innerHeight-rect.bottom)-12))+'px';
    const row=box.children[index] as HTMLElement|undefined;
    if(!row)return;
    if(row.offsetTop<box.scrollTop)box.scrollTop=row.offsetTop;
    if(row.offsetTop+row.offsetHeight>box.scrollTop+box.clientHeight)
      box.scrollTop=row.offsetTop+row.offsetHeight-box.clientHeight;
  },[open,index,query]);
  return <div className="search-select">
    <label htmlFor={id}>{label}</label>
    <div className="search-control">
      <input id={id} ref={input} role="combobox" aria-autocomplete="list" aria-expanded={open}
        aria-controls={open?id+'-list':undefined} aria-activedescendant={open&&index>=0?id+'-'+index:undefined}
        autoComplete="off" spellCheck={false} placeholder={open?'搜索型号、系列或减速比':selected?.label||'搜索型号、系列或减速比'}
        value={open?query:selected?.label??''} onFocus={show} onClick={show} onBlur={close}
        onChange={e=>search(e.target.value)}
        onKeyDown={e=>{
          if(e.nativeEvent.isComposing)return;
          if(e.key==='Escape'&&open){e.preventDefault();e.stopPropagation();dismiss()}
          if(e.key==='Enter'&&open){e.preventDefault();if(matches[index])choose(matches[index])}
          if(e.key==='ArrowDown'||e.key==='ArrowUp'){
            e.preventDefault();
            if(!open)show();
            else if(matches.length)move((index+(e.key==='ArrowDown'?1:-1)+matches.length)%matches.length);
          }
        }}/>
      {open&&query?<button type="button" aria-label="清空搜索词" tabIndex={-1}
        onMouseDown={e=>e.preventDefault()} onClick={()=>search('')}><X size={15}/></button>:
        <ChevronDown size={15} aria-hidden/>}
    </div>
    {open&&<div id={id+'-list'} ref={list} role="listbox" aria-label={label} className="search-list"
      onMouseDown={e=>e.preventDefault()}>
      {matches.map((o,i)=><div key={o.value} id={id+'-'+i} role="option" aria-selected={o.value===value}
        data-active={i===index} onClick={()=>choose(o)}>
        <span>{o.label}{o.detail&&<small>{o.detail}</small>}</span>
        {o.value===value&&<Check size={15}/>}
      </div>)}
      {!matches.length&&<div role="status">无匹配结果</div>}
    </div>}
  </div>;
}
