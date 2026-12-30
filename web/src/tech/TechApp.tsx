import { useLiveQuery } from 'dexie-react-hooks';
import { useEffect, useMemo, useState, useSyncExternalStore } from 'react';
import { FieldStore } from '../lib/sync';
import type { Identity, Me, Order } from '../lib/types';
import { Dialog, Tag } from '../ui/kit';
import { day, isoDay, stamp, time, window_, WO } from '../ui/labels';
import { OrderPage } from './OrderPage';
import { useRemovals } from './Removed';
import { SyncPage } from './SyncPage';
import { Ctx, useOrders } from './store';

const next: Partial<Record<Order['status'], string>> = {
  Assigned: 'Mở phiếu và bắt đầu', InProgress: 'Tiếp tục ghi nhận', WaitingApproval: 'Đang chờ duyệt chi phí', WaitingParts: 'Đang chờ vật tư', WorkCompleted: 'Xem biên bản và xác nhận',
};

export function TechApp({ who, me, onLogout, onNeedLogin }: { who: Identity; me: Me | null; onLogout: () => Promise<void>; onNeedLogin: (note: string) => void }) {
  const store = useMemo(() => new FieldStore(who), [who.tenantId, who.userId]);
  useEffect(() => store.start(), [store]);
  useEffect(() => { void navigator.storage?.persist?.().catch(() => undefined); }, []);
  const [page, setPage] = useState<{ at: 'today' } | { at: 'sync' } | { at: 'order'; id: string }>(() => {
    const id = /^#\/phieu\/([\w-]+)$/.exec(location.hash)?.[1];
    return id ? { at: 'order', id } : location.hash === '#/dong-bo' ? { at: 'sync' } : { at: 'today' };
  });
  useEffect(() => {
    const h = page.at === 'order' ? '#/phieu/' + page.id : page.at === 'sync' ? '#/dong-bo' : '#/';
    if (location.hash !== h) history.pushState(null, '', h);
    window.scrollTo(0, 0);
  }, [page]);
  useEffect(() => {
    const f = () => { const id = /^#\/phieu\/([\w-]+)$/.exec(location.hash)?.[1]; setPage(id ? { at: 'order', id } : location.hash === '#/dong-bo' ? { at: 'sync' } : { at: 'today' }); };
    window.addEventListener('popstate', f); return () => window.removeEventListener('popstate', f);
  }, []);
  const sync = useSyncExternalStore(store.subscribe, store.snapshot);
  const waiting = useLiveQuery(() => store.db.outbox.where('status').notEqual('applied').count(), [store]) ?? 0;
  const attention = useLiveQuery(() => store.db.outbox.where({ status: 'attention' }).count(), [store]) ?? 0;
  const [leaving, setLeaving] = useState(false);
  const leave = async (wipe: boolean) => {
    if (wipe) await store.destroy();
    // Người đăng nhập sau không được mở lại đường dẫn phiếu của người trước.
    history.replaceState(null, '', '#/');
    await onLogout();
  };

  return (
    <Ctx.Provider value={{ store, me, name: who.name }}>
      <div className="tech">
        <header>
          <div className="row between"><div><div className="small soft">{who.tenantName}</div><strong>{who.name}</strong></div>
            <button className="btn" onClick={() => (waiting ? setLeaving(true) : void leave(true))}>Đăng xuất</button></div>
        </header>
        {sync.phase === 'offline' && <div className="banner" role="status">Đang ngoại tuyến. Dữ liệu được lưu trên máy{waiting ? `, ${waiting} mục chờ gửi` : ''}.</div>}
        {sync.phase === 'login' && <div className="banner row between" role="alert"><span>{sync.message}</span><button className="btn" onClick={() => onNeedLogin(sync.message ?? '')}>Đăng nhập</button></div>}
        {sync.phase === 'error' && <div className="banner bad" role="alert">{sync.message}</div>}
        {attention > 0 && page.at !== 'sync' && <div className="banner bad row between" role="alert"><span>{attention} mục cần bạn xử lý</span><button className="btn" onClick={() => setPage({ at: 'sync' })}>Xem</button></div>}
        {page.at !== 'sync' && <LossBanner see={() => setPage({ at: 'sync' })} />}
        {page.at === 'today' && <Today open={(id) => setPage({ at: 'order', id })} loaded={sync.lastAt !== null} />}
        {page.at === 'order' && <OrderPage id={page.id} back={() => setPage({ at: 'today' })} />}
        {page.at === 'sync' && <SyncPage open={(id) => setPage({ at: 'order', id })} />}
        <nav aria-label="Chính">
          <button aria-current={page.at !== 'sync' ? 'page' : undefined} onClick={() => setPage({ at: 'today' })}>Hôm nay</button>
          <button aria-current={page.at === 'sync' ? 'page' : undefined} onClick={() => setPage({ at: 'sync' })}>Đồng bộ{waiting ? ` (${waiting})` : ''}</button>
        </nav>
      </div>
      {leaving && (
        <Dialog title="Còn dữ liệu chưa gửi" onClose={() => setLeaving(false)} foot={<><button className="btn" onClick={() => void leave(false)}>Đăng xuất, giữ dữ liệu trên máy</button><button className="btn primary" onClick={() => { setLeaving(false); setPage({ at: 'sync' }); }}>Ở lại để đồng bộ</button></>}>
          <div className="dlg-body"><p>{waiting} mục chưa tới máy chủ. Nếu đăng xuất, dữ liệu vẫn nằm trên máy này và chỉ gửi tiếp khi chính bạn đăng nhập lại.</p></div>
        </Dialog>
      )}
    </Ctx.Provider>
  );
}

function LossBanner({ see }: { see: () => void }) {
  const n = useRemovals().length;
  return n > 0 && <div className="banner bad row between" role="alert"><span>{n} phiếu có nội dung ghi âm chưa gửi đã bị bỏ</span><button className="btn" onClick={see}>Xem phiếu nào</button></div>;
}

function Today({ open, loaded }: { open: (id: string) => void; loaded: boolean }) {
  const orders = useOrders();
  const [q, setQ] = useState('');
  if (!orders) return <main className="soft">Đang mở dữ liệu trên máy…</main>;
  const today = isoDay(Date.now());
  const key = q.trim().toLowerCase();
  const hit = orders.filter(({ order: o }) => !key || [o.code, o.title, o.customer.name, o.asset?.code, o.asset?.qrToken, o.asset?.serial].some((x) => x?.toLowerCase().includes(key)));
  const done = (o: Order) => ['Closed', 'Canceled'].includes(o.status);
  const groups: [string, typeof hit][] = [
    ['Hôm nay và đang làm', hit.filter(({ order: o }) => !done(o) && (!o.scheduledStart || isoDay(o.scheduledStart) <= today))],
    ['Sắp tới', hit.filter(({ order: o }) => !done(o) && !!o.scheduledStart && isoDay(o.scheduledStart) > today)],
    ['Đã đóng', hit.filter(({ order: o }) => done(o))],
  ];
  return (
    <main>
      <div className="stack-s"><h1>Hôm nay</h1><p className="soft">{day(Date.now())}. {orders.length} phiếu đã tải về máy.</p></div>
      <div className="row"><input className="input grow" type="search" placeholder="Tìm theo mã phiếu, mã thiết bị, QR" aria-label="Tìm phiếu" value={q} onChange={(e) => setQ(e.target.value)} /><ScanButton onCode={setQ} /></div>
      {orders.length === 0 && <p className="panel">{loaded ? 'Chưa có phiếu nào được giao cho bạn.' : 'Chưa tải được ca làm. Kết nối mạng để tải lần đầu.'}</p>}
      {groups.filter(([, l]) => l.length).map(([name, list]) => (
        <section className="stack" key={name}><h2>{name}</h2>
          {list.map(({ order: o, revoked, waiting, attention }) => (
            <button key={o.id} className="job" onClick={() => open(o.id)}>
              <div className="row between"><span className="when num">{window_(o.scheduledStart, o.scheduledEnd)}</span><Tag v={WO[o.status]} /></div>
              <div><strong>{o.site.name}, {o.customer.name}</strong></div>
              <div className="soft">{o.asset ? `${o.asset.code} · ` : ''}{o.title}</div>
              {o.scheduledStart && isoDay(o.scheduledStart) !== today && <div className="small soft">{day(o.scheduledStart)}</div>}
              <div className="row small" style={{ marginTop: 6 }}>
                {o.safetyStop && <span className="tag bad">Dừng an toàn</span>}{revoked && <span className="tag bad">Không còn được giao</span>}
                {attention > 0 && <span className="tag bad">{attention} mục cần xử lý</span>}{waiting - attention > 0 && <span className="tag wait">{waiting - attention} mục chờ gửi</span>}
              </div>
              {next[o.status] && <div className="next">{next[o.status]}</div>}
            </button>
          ))}
        </section>
      ))}
    </main>
  );
}

/** Quét QR từ ảnh chụp khi trình duyệt hỗ trợ BarcodeDetector. Nơi khác dùng ô tìm kiếm. */
function ScanButton({ onCode }: { onCode: (s: string) => void }) {
  const Detector = (window as unknown as { BarcodeDetector?: new (o: object) => { detect: (b: ImageBitmap) => Promise<{ rawValue: string }[]> } }).BarcodeDetector;
  const [miss, setMiss] = useState(false);
  if (!Detector) return null;
  return (
    <label className="btn">Quét QR<input className="sr" type="file" accept="image/*" capture="environment" onChange={async (e) => {
      const f = e.target.files?.[0]; e.target.value = '';
      if (!f) return;
      try { const r = await new Detector({ formats: ['qr_code'] }).detect(await createImageBitmap(f)); if (r[0]) { onCode(r[0].rawValue); setMiss(false); } else setMiss(true); } catch { setMiss(true); }
    }} />{miss && <span className="small">Chưa đọc được</span>}</label>
  );
}

export const lastSync = (t: number | null) => (t ? (isoDay(t) === isoDay(Date.now()) ? 'lúc ' + time(t) : stamp(t)) : 'chưa lần nào');
