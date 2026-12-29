import { useQuery } from '@tanstack/react-query';
import { useState } from 'react';
import { get } from '../lib/api';
import type { Catalog, Me } from '../lib/types';
import { Assets } from './Assets';
import { Audit, BillingPage, QuotesPage } from './Lists';
import { CreateOrder } from './CreateOrder';
import { OrderDialog } from './OrderDialog';
import { Orders } from './Orders';
import { Schedule } from './Schedule';

export const useCatalog = () => useQuery({ queryKey: ['catalog'], queryFn: () => get<Catalog>('/catalog'), staleTime: 60_000 });
export const canDispatch = (m: Me) => m.user.role === 'Owner' || m.user.role === 'Dispatcher';
export const canApprove = (m: Me) => m.user.role === 'Owner' || m.user.role === 'Supervisor';
export const canBill = (m: Me) => m.user.role === 'Owner' || m.user.role === 'Accountant';
export const canQuote = (m: Me) => canDispatch(m) || canApprove(m);

const pages = [['schedule', 'Lịch'], ['orders', 'Phiếu'], ['assets', 'Thiết bị'], ['quotes', 'Báo giá'], ['billing', 'Kế toán'], ['audit', 'Nhật ký']] as const;
type Page = (typeof pages)[number][0];

export function OfficeApp({ me, onLogout }: { me: Me; onLogout: () => Promise<void> }) {
  const allowed = pages.filter(([p]) => (p !== 'billing' || canBill(me)) && (p !== 'audit' || me.user.role === 'Owner'));
  const [page, setPage] = useState<Page>(() => (allowed.find(([p]) => '#' + p === location.hash)?.[0] ?? (me.user.role === 'Accountant' ? 'billing' : 'schedule')));
  const [open, setOpen] = useState<string | null>(null);
  const [creating, setCreating] = useState(false);
  const [q, setQ] = useState('');
  const go = (p: Page) => { setPage(p); history.replaceState(null, '', '#' + p); };
  return (
    <div className="office">
      <aside><b>FieldService VN</b>{allowed.map(([p, label]) => <button key={p} aria-current={page === p ? 'page' : undefined} onClick={() => go(p)}>{label}</button>)}</aside>
      <div>
        <header className="top">
          <input className="input" type="search" placeholder="Tìm phiếu, khách hàng, thiết bị" aria-label="Tìm phiếu" value={q} onChange={(e) => { setQ(e.target.value); if (e.target.value && page !== 'orders') go('orders'); }} />
          <span className="grow" />
          <span className="small"><strong>{me.user.name}</strong><br /><span className="soft">{me.tenant.name}</span></span>
          {canDispatch(me) && <button className="btn primary" onClick={() => setCreating(true)}>Tạo phiếu</button>}
          <button className="btn" onClick={() => void onLogout()}>Đăng xuất</button>
        </header>
        <main>
          {page === 'schedule' && <Schedule me={me} open={setOpen} />}
          {page === 'orders' && <Orders q={q} open={setOpen} />}
          {page === 'assets' && <Assets me={me} open={setOpen} />}
          {page === 'quotes' && <QuotesPage open={setOpen} />}
          {page === 'billing' && <BillingPage open={setOpen} />}
          {page === 'audit' && <Audit open={setOpen} />}
        </main>
      </div>
      {creating && <CreateOrder onClose={() => setCreating(false)} onDone={(id) => { setCreating(false); setOpen(id); }} />}
      {open && <OrderDialog key={open} id={open} me={me} onClose={() => setOpen(null)} onOpen={setOpen} />}
    </div>
  );
}
