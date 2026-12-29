import { cloneElement, useEffect, useId, useLayoutEffect, useRef, useState, type ReactElement, type ReactNode } from 'react';
import { download } from '../lib/api';

export function Tag({ v }: { v: readonly [string, string] }) { return <span className={`tag ${v[1]}`}>{v[0]}</span>; }

/** Dùng <dialog> gốc: ESC để đóng, giữ focus bên trong và trả focus về nút đã mở. */
export function Dialog({ title, onClose, children, foot, large }: { title: string; onClose: () => void; children: ReactNode; foot?: ReactNode; large?: boolean }) {
  const ref = useRef<HTMLDialogElement>(null);
  const id = useId();
  // Layout effect: phải đóng trước khi React gỡ phần tử thì trình duyệt mới trả focus về nút đã mở.
  useLayoutEffect(() => { const d = ref.current!; if (!d.open) d.showModal(); return () => d.close(); }, []);
  return (
    <dialog ref={ref} className={large ? 'large' : ''} aria-labelledby={id} onCancel={(e) => { if (e.target === ref.current) { e.preventDefault(); onClose(); } }}>
      <div className="dlg-head"><h2 id={id}>{title}</h2><button type="button" className="btn" onClick={onClose}>Đóng</button></div>
      {children}
      {foot && <div className="dlg-foot">{foot}</div>}
    </dialog>
  );
}

/** Tên trường tách khỏi gợi ý và lỗi, để trình đọc màn hình đọc đúng tên rồi mới tới mô tả. */
export function Field({ label, hint, error, children }: { label: string; hint?: string; error?: string | undefined; children: ReactElement<{ id?: string; 'aria-describedby'?: string }> }) {
  const id = useId();
  return (
    <div className="field">
      <label htmlFor={id}>{label}</label>
      {cloneElement(children, { id, ...(hint || error ? { 'aria-describedby': id + '-d' } : {}) })}
      {(hint || error) && <span id={id + '-d'} className="stack-s">{hint && <span className="hint">{hint}</span>}{error && <span className="err" role="alert">{error}</span>}</span>}
    </div>
  );
}

type Toast = { id: number; text: string; bad: boolean };
let push: (t: Omit<Toast, 'id'>) => void = () => undefined;
export const say = (text: string) => push({ text, bad: false });
export const warn = (e: unknown) => push({ text: e instanceof Error ? e.message : String(e), bad: true });
export function Toasts() {
  const [list, set] = useState<Toast[]>([]);
  useEffect(() => {
    let n = 0;
    push = (t) => { const id = ++n; set((l) => [...l.slice(-2), { ...t, id }]); setTimeout(() => set((l) => l.filter((x) => x.id !== id)), t.bad ? 7000 : 3000); };
  }, []);
  return <div className="toasts" role="status" aria-live="polite">{list.map((t) => <div key={t.id} className={`toast ${t.bad ? 'bad' : ''}`}>{t.text}</div>)}</div>;
}

/** Chạy một thao tác, khóa nút trong lúc chờ và hiện lỗi. */
export function useBusy(): [boolean, (f: () => Promise<unknown>) => Promise<boolean>] {
  const [busy, set] = useState(false);
  return [busy, async (f) => { set(true); try { await f(); return true; } catch (e) { warn(e); return false; } finally { set(false); } }];
}

export type PaperKind = 'work-order' | 'incident' | 'quote' | 'acceptance' | 'materials' | 'billing';
const SHEET: PaperKind[] = ['quote', 'materials', 'billing'];
export function PaperDialog({ kind, id, title, pdf, onClose }: { kind: PaperKind; id: string; title: string; pdf: boolean; onClose: () => void }) {
  const frame = useRef<HTMLIFrameElement>(null);
  const [zoom, setZoom] = useState(window.innerWidth < 860 ? 45 : 100);
  const [gray, setGray] = useState(false);
  const [height, setHeight] = useState(1200);
  const [busy, run] = useBusy();
  const out = (format: string) => run(() => download(`/documents/${kind}/${id}/exports`, { format, gray }));
  return (
    <Dialog title={title} onClose={onClose} large>
      <div className="dlg-foot" style={{ justifyContent: 'flex-start', borderTop: 0, borderBottom: '1px solid var(--line)' }} role="toolbar" aria-label="Công cụ tài liệu">
        <button className="btn" onClick={() => frame.current?.contentWindow?.print()}>In</button>
        {pdf && <button className="btn primary" disabled={busy} onClick={() => out('pdf')}>Tải PDF</button>}
        <button className="btn" disabled={busy} onClick={() => out('docx')}>Tải Word</button>
        {SHEET.includes(kind) && <button className="btn" disabled={busy} onClick={() => out('xlsx')}>Tải Excel</button>}
        <label className="row small">Thu phóng<select className="input" style={{ width: 90 }} value={zoom} onChange={(e) => setZoom(+e.target.value)}>{[45, 60, 75, 100, 125, 150].map((z) => <option key={z} value={z}>{z}%</option>)}</select></label>
        <label className="row small"><input type="checkbox" checked={gray} onChange={(e) => setGray(e.target.checked)} /> Ảnh xám</label>
        {busy && <span className="soft" role="status">Đang tạo tệp…</span>}
      </div>
      <div className="paper">
        <div style={{ height: (height * zoom) / 100 + 32 }}>
          <iframe ref={frame} title={title} src={`/api/v1/documents/${kind}/${id}/preview${gray ? '?gray=true' : ''}`} style={{ height, transform: `scale(${zoom / 100})`, ...(zoom < 100 ? { marginLeft: `calc((100% - 210mm) / 2)` } : {}) }}
            onLoad={() => { const h = frame.current?.contentDocument?.documentElement.scrollHeight; if (h) setHeight(h); }} />
        </div>
      </div>
    </Dialog>
  );
}
