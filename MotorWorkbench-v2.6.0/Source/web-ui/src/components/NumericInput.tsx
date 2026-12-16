import React, { useLayoutEffect, useRef, useState } from 'react';

interface Props {
  value: number;
  onChange: (value: number) => void;
  min?: number;
  max?: number;
  step?: number;
  allowEmptyZero?: boolean;
  fallbackOnBlur?: number;
  className?: string;
  disabled?: boolean;
  placeholder?: string;
}

const decimalDraft = /^[+-]?(?:(?:\d+(?:\.\d*)?|\.\d+)(?:[eE][+-]?\d*)?|\.)?$/;
const decimalNumber = /^[+-]?(?:\d+(?:\.\d*)?|\.\d+)(?:[eE][+-]?\d+)?$/;

function readNumber(text: string): number | undefined {
  if (!decimalNumber.test(text)) return undefined;
  const n = Number(text);
  return Number.isFinite(n) ? n : undefined;
}

export function NumericInput({
  value, onChange, min, max, step = 1, allowEmptyZero = true, fallbackOnBlur, className,
  disabled, placeholder = '0'
}: Props) {
  const [draft, setDraft] = useState(String(value));
  const [isFocused, setIsFocused] = useState(false);
  const pendingValue = useRef<number>();

  useLayoutEffect(() => {
    // Preserve partial text when the parent echoes this input's own update.
    if (!isFocused || value !== pendingValue.current) setDraft(String(value));
    pendingValue.current = undefined;
  }, [value, isFocused]);

  const fallback = fallbackOnBlur ?? (min !== undefined && min > 0 ? min : 0);
  const clamp = (n: number) => Math.min(max ?? Infinity, Math.max(min ?? -Infinity, n));
  const range = '编辑范围 ' + (min ?? '无下限') + ' 至 ' + (max ?? '无上限') + '，实际还受设备和模式限制';
  const explain = (from:string, to:number) => window.dispatchEvent(new CustomEvent('mwb-input-limit',
    {detail:`输入 ${from || '空值'} 已调整为 ${to} · ${range}`}));

  const publish = (n: number) => {
    pendingValue.current = n;
    onChange(n);
  };

  const edit = (text: string) => {
    if (!decimalDraft.test(text)) return;
    setDraft(text);
    if (text === '' && allowEmptyZero && (min === undefined || min <= 0)) {
      publish(0);
    } else if (!text.endsWith('.')) {
      const n = readNumber(text);
      if (n !== undefined) publish(n);
    }
  };

  const finish = () => {
    const n = readNumber(draft);
    const next = n ?? (draft===''&&allowEmptyZero&&clamp(0)===0?0:value);
    if(n===undefined)explain(draft,next);
    else if(clamp(n)!==n)window.dispatchEvent(new CustomEvent('mwb-input-limit',{detail:'保留输入 '+n+' · '+range}));
    setDraft(String(next));
    setIsFocused(false);
    if (n === undefined || next !== value) publish(next);
  };

  return (
    <input
      type="text"
      title={range}
      aria-invalid={clamp(value)!==value}
      inputMode="decimal"
      value={draft}
      placeholder={placeholder}
      spellCheck={false}
      className={className}
      disabled={disabled}
      onFocus={() => setIsFocused(true)}
      onChange={(e) => edit(e.currentTarget.value)}
      onBlur={finish}
      onWheel={(e) => e.currentTarget.blur()}
      onKeyDown={(e) => {
        if (e.key === 'Enter') {
          e.preventDefault();
          e.currentTarget.blur();
        } else if (step > 0 && (e.key === 'ArrowUp' || e.key === 'ArrowDown')) {
          e.preventDefault();
          const next = (readNumber(draft) ?? fallback) + (e.key === 'ArrowUp' ? step : -step);
          if (!Number.isFinite(next)) return;
        const stepped=Number(next.toPrecision(15));
          setDraft(String(stepped));
          publish(stepped);
        }
      }}
    />
  );
}
