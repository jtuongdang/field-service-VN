import { useLiveQuery } from 'dexie-react-hooks';
import { useEffect, useState, useSyncExternalStore } from 'react';
import { legacyNote } from '../lib/project';
import { audioRejected } from '../lib/sync';
import type { OutboxItem } from '../lib/db';
import { bytes, CHECK, NOTE, OP, stamp, time, WO } from '../ui/labels';
import { lastSync } from './TechApp';
import { saved, useStore } from './store';

function mine(i: OutboxItem): string {
  if (legacyNote(i)) return 'Ghi nhận từ phiên bản cũ, chưa xác định nguồn.';
  const p = i.payload as any;
  switch (i.type) {
    case 'note.add': return p.text;
    case 'checklist.set': return [CHECK[p.state], p.value, p.note].filter(Boolean).join(', ');
    case 'material.use': return `${p.name}: ${p.quantity} ${p.unit}`;
    case 'wo.complete': return p.summary;
    case 'wo.wait': case 'wo.amend': return p.reason;
    case 'acceptance.record': return `${p.decision === 'accept' ? 'Đồng ý' : 'Từ chối'}, ${p.signerName}`;
    case 'extraction.review': return (p.fields as { kind: string; value: string }[]).map((f) => `${NOTE[f.kind] ?? f.kind}: ${f.value}`).join('; ');
    case 'media': return `${p.caption ?? 'Tệp'} (${bytes(p.size)})`;
    default: return `Ghi lúc ${time(i.capturedAt)}`;
  }
}
function theirs(i: OutboxItem): string | null {
  const d = i.error?.detail as any;
  if (!d) return null;
  if (i.type === 'checklist.set') return d.server ? [CHECK[d.server.state], d.server.value, d.server.note].filter(Boolean).join(', ') : 'Chưa có dữ liệu';
  if (d.serverStatus) return WO[d.serverStatus as keyof typeof WO]?.[0] ?? String(d.serverStatus);
  if (d.missing) return 'Còn thiếu: ' + d.missing.join('; ');
  return null;
}

export function SyncPage({ open }: { open: (id: string) => void }) {
  const { store } = useStore();
  const sync = useSyncExternalStore(store.subscribe, store.snapshot);
  const items = useLiveQuery(async () => (await store.db.outbox.orderBy('seq').toArray()).filter((i) => i.status !== 'applied' && !audioRejected(i)), [store]);
  const removedLegacy = useLiveQuery(() => store.db.get<boolean>('removedLegacyNote'), [store]);
  const removedVoice = useLiveQuery(() => store.db.get<boolean>('removedVoiceReview'), [store]);
  const codes = useLiveQuery(async () => new Map((await store.db.orders.toArray()).map((o) => [o.id, o.order.code])), [store]);
  const [space, setSpace] = useState<StorageEstimate | null>(null);
  useEffect(() => { void navigator.storage?.estimate?.().then(setSpace).catch(() => undefined); }, [items?.length]);
  if (!items) return <main className="soft">Đang mở…</main>;
  const bad = items.filter((i) => i.status === 'attention'), queue = items.filter((i) => i.status !== 'attention');
  const exportOne = async (id: string) => {
    const i = await store.db.outbox.where({ id }).first();
    if (!i || i.status !== 'attention' || audioRejected(i) || legacyNote(i)) return;
    const url = URL.createObjectURL(new Blob([JSON.stringify(i, null, 2)], { type: 'application/json' }));
    Object.assign(document.createElement('a'), { href: url, download: `${codes?.get(i.workOrderId) ?? 'phieu'}-${i.type}.json` }).click();
    setTimeout(() => URL.revokeObjectURL(url), 10_000);
  };
  return (
    <main>
      <div className="stack-s"><h1>Đồng bộ</h1><p className="soft">Lần đồng bộ gần nhất: {lastSync(sync.lastAt)}.</p></div>
      <button className="btn primary wide" disabled={sync.phase === 'syncing'} onClick={() => void store.sync()}>{sync.phase === 'syncing' ? 'Đang đồng bộ…' : 'Đồng bộ ngay'}</button>
      <p className="small soft">Điện thoại có thể tạm ngưng gửi khi ứng dụng đóng. Mở ứng dụng khi có mạng để gửi hết.</p>
      {removedLegacy && <div className="note wait" role="status">
        Đã bỏ ghi nhận cũ không xác định được nguồn vì bản ghi âm không còn khả dụng. Hãy kiểm tra phiếu và nhập lại từ nguồn độc lập.
        <button className="btn plain" onClick={() => void store.db.meta.delete('removedLegacyNote')}>Đã hiểu</button>
      </div>}
      {removedVoice && <div className="note wait" role="status">
        Đã dọn gợi ý từ bản ghi không còn khả dụng. Ghi nhận đã lưu trên máy chủ vẫn được giữ.
        <button className="btn plain" onClick={() => void store.db.meta.delete('removedVoiceReview')}>Đã hiểu</button>
      </div>}
      {bad.length > 0 && (
        <section className="stack"><h2>Cần bạn xử lý</h2>
          {bad.map((i) => {
            const server = theirs(i);
            const resign = i.error?.code === 'content_changed';
            return (
              <article className="panel" key={i.id}>
                <div className="row between"><strong>{OP[i.type] ?? i.type}</strong><button className="btn plain" onClick={() => open(i.workOrderId)}>{codes?.get(i.workOrderId) ?? 'Phiếu'}</button></div>
                <p className="note bad">{i.error?.message}</p>
                <div className="two"><div><h3>Bản của tôi</h3><p>{mine(i)}</p></div>{server && <div><h3>Bản trên máy chủ</h3><p>{server}</p></div>}</div>
                <div className="row">
                  {!resign && <button className="btn primary" onClick={() => void saved(() => store.resend(i.id), 'Sẽ gửi lại dựa trên bản mới nhất')}>{i.error?.status === 'conflict' ? 'Giữ bản của tôi' : 'Gửi lại'}</button>}
                  <button className="btn danger" onClick={() => { if (confirm(resign ? 'Bỏ lần xác nhận này để khách ký lại?' : 'Bỏ thay đổi này trên máy? Không khôi phục được.')) void saved(async () => { await store.discard(i.id); if (resign) open(i.workOrderId); }, 'Đã bỏ thay đổi'); }}>
                    {resign ? 'Cho khách ký lại' : i.error?.status === 'conflict' ? 'Dùng bản máy chủ' : 'Bỏ thay đổi'}</button>
                  {!legacyNote(i) && <button className="btn plain" onClick={() => void exportOne(i.id)}>Xuất ra tệp</button>}
                </div>
              </article>
            );
          })}
        </section>
      )}
      <section className="stack"><h2>Đang chờ gửi</h2>
        {queue.length === 0 ? <p className="panel">{removedVoice || removedLegacy ? 'Không còn mục chờ gửi.' : 'Mọi dữ liệu đã tới máy chủ.'}</p> : (
          <ul className="panel">{queue.map((i) => (
            <li key={i.id} className="item"><div className="row between"><strong>{OP[i.type] ?? i.type}</strong><span className="soft small num">{codes?.get(i.workOrderId)} · {stamp(i.capturedAt)}</span></div>
              <div className="soft">{mine(i)}</div>{i.attempts > 1 && <div className="small soft">Đã thử {i.attempts} lần</div>}</li>
          ))}</ul>
        )}
      </section>
      {space?.quota && <p className="small soft">Bộ nhớ ứng dụng: {bytes(space.usage ?? 0)} trên {bytes(space.quota)} trình duyệt cho phép.</p>}
    </main>
  );
}
