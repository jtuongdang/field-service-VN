import { useLiveQuery } from 'dexie-react-hooks';
import { useEffect, useState, useSyncExternalStore } from 'react';
import { ambiguousNote } from '../lib/project';
import { audioRejected } from '../lib/sync';
import type { OutboxItem } from '../lib/db';
import type { Order } from '../lib/types';
import { bytes, CHECK, NOTE, OP, stamp, time, WO } from '../ui/labels';
import { lastSync } from './TechApp';
import { Removed, useRemovals } from './Removed';
import { saved, useStore } from './store';

function mine(i: OutboxItem, o: Order | undefined): string {
  if (ambiguousNote(i, o)) return 'Ghi nhận từ phiên bản cũ, chưa xác định nguồn.';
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
  const removals = useRemovals();
  const orders = useLiveQuery(async () => new Map((await store.db.orders.toArray()).map((o) => [o.id, o.order])), [store]);
  const [space, setSpace] = useState<StorageEstimate | null>(null);
  useEffect(() => { void navigator.storage?.estimate?.().then(setSpace).catch(() => undefined); }, [items?.length]);
  if (!items || !orders) return <main className="soft">Đang mở…</main>;
  const bad = items.filter((i) => i.status === 'attention'), queue = items.filter((i) => i.status !== 'attention');
  const exportOne = async (id: string) => {
    const i = await store.db.outbox.where({ id }).first();
    if (!i || i.status !== 'attention' || audioRejected(i) || ambiguousNote(i, (await store.db.orders.get(i.workOrderId))?.order)) return;
    const url = URL.createObjectURL(new Blob([JSON.stringify(i, null, 2)], { type: 'application/json' }));
    Object.assign(document.createElement('a'), { href: url, download: `${orders.get(i.workOrderId)?.code ?? 'phieu'}-${i.type}.json` }).click();
    setTimeout(() => URL.revokeObjectURL(url), 10_000);
  };
  return (
    <main>
      <div className="stack-s"><h1>Đồng bộ</h1><p className="soft">Lần đồng bộ gần nhất: {lastSync(sync.lastAt)}.</p></div>
      <button className="btn primary wide" disabled={sync.phase === 'syncing'} onClick={() => void store.sync()}>{sync.phase === 'syncing' ? 'Đang đồng bộ…' : 'Đồng bộ ngay'}</button>
      <p className="small soft">Điện thoại có thể tạm ngưng gửi khi ứng dụng đóng. Mở ứng dụng khi có mạng để gửi hết.</p>
      <Removed />
      {bad.length > 0 && (
        <section className="stack"><h2>Cần bạn xử lý</h2>
          {bad.map((i) => {
            const server = theirs(i);
            const resign = i.error?.code === 'content_changed';
            return (
              <article className="panel" key={i.id}>
                <div className="row between"><strong>{OP[i.type] ?? i.type}</strong><button className="btn plain" onClick={() => open(i.workOrderId)}>{orders.get(i.workOrderId)?.code ?? 'Phiếu'}</button></div>
                <p className="note bad">{i.error?.message}</p>
                <div className="two"><div><h3>Bản của tôi</h3><p>{mine(i, orders.get(i.workOrderId))}</p></div>{server && <div><h3>Bản trên máy chủ</h3><p>{server}</p></div>}</div>
                <div className="row">
                  {!resign && <button className="btn primary" onClick={() => void saved(() => store.resend(i.id), 'Sẽ gửi lại dựa trên bản mới nhất')}>{i.error?.status === 'conflict' ? 'Giữ bản của tôi' : 'Gửi lại'}</button>}
                  <button className="btn danger" onClick={() => { if (confirm(resign ? 'Bỏ lần xác nhận này để khách ký lại?' : 'Bỏ thay đổi này trên máy? Không khôi phục được.')) void saved(async () => { await store.discard(i.id); if (resign) open(i.workOrderId); }, 'Đã bỏ thay đổi'); }}>
                    {resign ? 'Cho khách ký lại' : i.error?.status === 'conflict' ? 'Dùng bản máy chủ' : 'Bỏ thay đổi'}</button>
                  {!ambiguousNote(i, orders.get(i.workOrderId)) && <button className="btn plain" onClick={() => void exportOne(i.id)}>Xuất ra tệp</button>}
                </div>
              </article>
            );
          })}
        </section>
      )}
      <section className="stack"><h2>Đang chờ gửi</h2>
        {queue.length === 0 ? <p className="panel">{removals.length ? 'Không còn mục chờ gửi.' : 'Mọi dữ liệu đã tới máy chủ.'}</p> : (
          <ul className="panel">{queue.map((i) => (
            <li key={i.id} className="item"><div className="row between"><strong>{OP[i.type] ?? i.type}</strong><span className="soft small num">{orders.get(i.workOrderId)?.code} · {stamp(i.capturedAt)}</span></div>
              <div className="soft">{mine(i, orders.get(i.workOrderId))}</div>{i.attempts > 1 && <div className="small soft">Đã thử {i.attempts} lần</div>}</li>
          ))}</ul>
        )}
      </section>
      {space?.quota && <p className="small soft">Bộ nhớ ứng dụng: {bytes(space.usage ?? 0)} trên {bytes(space.quota)} trình duyệt cho phép.</p>}
    </main>
  );
}
