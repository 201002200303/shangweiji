import {useEffect, useState} from 'react';
import {FolderOpen, FolderOutput, Pencil, Trash2, X} from 'lucide-react';
import {api} from '../api';
import type {AppState} from '../types';

type Props = {
  state: AppState;
  sampleCount: number;
  notify: (msg: string, err?: boolean) => void;
  onPathChanged: (nextPath: string) => void;
};

export function RunArchiveBar({state, sampleCount, notify, onPathChanged}: Props) {
  const [dismissedPath, setDismissedPath] = useState('');
  const [renaming, setRenaming] = useState(false);
  const [label, setLabel] = useState('');
  const [busy, setBusy] = useState(false);

  const path = state.archivePath || '';
  const folderName = path.split(/[\\/]/).filter(Boolean).pop() || path;

  useEffect(() => {
    setRenaming(false);
    setLabel(folderName);
  }, [path, folderName]);

  if (!path || state.running || state.calibrating || path === dismissedPath) return null;

  async function runAction(fn: () => Promise<void>) {
    setBusy(true);
    try { await fn(); }
    catch (e: any) { notify(e.message || '操作失败', true); }
    finally { setBusy(false); }
  }

  return (
    <div
      role="status"
      className="shrink-0 px-3.5 py-1.5 hairline-b text-xs flex flex-wrap items-center justify-between gap-2"
      style={{ background: 'var(--elevated)' }}
    >
      <div className="flex items-center gap-2 min-w-0">
        <span className="ready-text font-semibold shrink-0">✓ 已自动归档</span>
        <span className="tabular truncate" title={path} style={{ color: 'var(--ink-2)' }}>
          {folderName}
        </span>
        {sampleCount > 0 && (
          <span className="tabular shrink-0" style={{ color: 'var(--muted)' }}>
            ({sampleCount} 点)
          </span>
        )}
      </div>
      {renaming ? (
        <form
          className="flex items-center gap-1.5"
          onSubmit={(e) => {
            e.preventDefault();
            if (!label.trim()) return;
            runAction(async () => {
              const r = await api.renameArchiveFolder(path, label.trim());
              onPathChanged(r.path);
              setRenaming(false);
              notify('已重命名为 ' + (r.path.split(/[\\/]/).pop() || r.path));
            });
          }}
        >
          <input
            className="studio-input px-2 py-0.5 text-xs w-48"
            value={label}
            disabled={busy}
            autoFocus
            onChange={(e) => setLabel(e.target.value)}
            placeholder="输入新名称（如 样品3号_50Nm）"
          />
          <button type="submit" className="studio-btn-primary px-2.5 py-0.5 text-xs" disabled={busy || !label.trim()}>
            确认
          </button>
          <button type="button" className="studio-btn px-2 py-0.5 text-xs" disabled={busy} onClick={() => setRenaming(false)}>
            取消
          </button>
        </form>
      ) : (
        <div className="flex items-center gap-1.5 shrink-0">
          <button
            className="studio-btn px-2.5 py-1 text-xs flex items-center gap-1"
            disabled={busy}
            onClick={() => runAction(async () => { await api.openArchiveFolder(path); })}
          >
            <FolderOpen size={13} /> 打开文件夹
          </button>
          <button
            className="studio-btn px-2.5 py-1 text-xs flex items-center gap-1"
            disabled={busy}
            onClick={() =>
              runAction(async () => {
                const r = await api.saveArchiveAs(path);
                if (!r.cancelled && r.savedPath) notify('已另存到 ' + r.savedPath);
              })
            }
          >
            <FolderOutput size={13} /> 另存到…
          </button>
          <button
            className="studio-btn px-2.5 py-1 text-xs flex items-center gap-1"
            disabled={busy}
            onClick={() => { setLabel(folderName); setRenaming(true); }}
          >
            <Pencil size={13} /> 改名
          </button>
          <button
            className="studio-btn px-2.5 py-1 text-xs flex items-center gap-1 text-orange-500"
            disabled={busy}
            onClick={() =>
              runAction(async () => {
                await api.discardArchiveFolder(path);
                onPathChanged('');
                notify('已丢弃本次原始记录');
              })
            }
          >
            <Trash2 size={13} /> 丢弃本次
          </button>
          <button
            className="p-1 opacity-60 hover:opacity-100"
            title="收起提示（数据仍保留在归档目录）"
            onClick={() => setDismissedPath(path)}
          >
            <X size={13} />
          </button>
        </div>
      )}
    </div>
  );
}
