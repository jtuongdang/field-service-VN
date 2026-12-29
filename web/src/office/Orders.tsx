import { keepPreviousData, useInfiniteQuery } from '@tanstack/react-query';
import { useDeferredValue, useState } from 'react';
import { get } from '../lib/api';
import type { OrderRow, WoStatus } from '../lib/types';
import { Tag } from '../ui/kit';
import { day, window_, WO } from '../ui/labels';
import { useCatalog } from './OfficeApp';

const KEY = 'fsvn.orders.filter';
export function Orders({ q, open }: { q: string; open: (id: string) => void }) {
  const catalog = useCatalog();
  const [f, setF] = useState<{ status: string; assignee: string }>(() => { try { return JSON.parse(sessionStorage.getItem(KEY)!) ?? { status: '', assignee: '' }; } catch { return { status: '', assignee: '' }; } });
  const change = (x: Partial<typeof f>) => { const n = { ...f, ...x }; setF(n); sessionStorage.setItem(KEY, JSON.stringify(n)); };
  const text = useDeferredValue(q.trim());
  const list = useInfiniteQuery({
    queryKey: ['orders', 'list', f, text], initialPageParam: '', getNextPageParam: (l: { next: string | null }) => l.next ?? undefined, placeholderData: keepPreviousData, refetchInterval: 20_000,
    queryFn: ({ pageParam }) => {
      const p = new URLSearchParams({ take: '50' });
      if (f.status) p.set('status', f.status); if (f.assignee) p.set('assignee', f.assignee); if (text) p.set('q', text); if (pageParam) p.set('after', pageParam);
      return get<{ items: OrderRow[]; next: string | null }>('/work-orders?' + p);
    },
  });
  const rows = list.data?.pages.flatMap((p) => p.items) ?? [];
  const names = new Map(catalog.data?.technicians?.map((t) => [t.id, t.name]));
  return (
    <>
      <div className="row between"><h1>Phiếu công việc</h1><div className="row">
        <select className="input" style={{ width: 180 }} aria-label="Lọc trạng thái" value={f.status} onChange={(e) => change({ status: e.target.value })}><option value="">Mọi trạng thái</option>{(Object.keys(WO) as WoStatus[]).map((s) => <option key={s} value={s}>{WO[s][0]}</option>)}</select>
        <select className="input" style={{ width: 210 }} aria-label="Lọc kỹ thuật viên" value={f.assignee} onChange={(e) => change({ assignee: e.target.value })}><option value="">Mọi kỹ thuật viên</option>{catalog.data?.technicians?.map((t) => <option key={t.id} value={t.id}>{t.name}</option>)}</select></div></div>
      {list.error && <p className="note bad" role="alert">{list.error.message}</p>}
      <div className="tablewrap"><table className="data">
        <thead><tr><th>Phiếu</th><th>Khách và thiết bị</th><th>Lịch</th><th>Kỹ thuật viên</th><th>Trạng thái</th></tr></thead>
        <tbody>{rows.map((r) => (
          <tr key={r.id} className="click" onClick={() => open(r.id)}>
            <td><button className="link num" onClick={(e) => { e.stopPropagation(); open(r.id); }}>{r.code}</button><div>{r.title}</div></td><td>{r.customer}<div className="soft small">{r.site}{r.asset ? `, ${r.asset}` : ''}</div></td>
            <td className="num">{r.scheduledStart ? <>{day(r.scheduledStart)}<br />{window_(r.scheduledStart, r.scheduledEnd)}</> : 'Chưa xếp'}</td><td>{r.assigneeUserId ? names.get(r.assigneeUserId) ?? 'Đã giao' : 'Chưa giao'}</td>
            <td><Tag v={WO[r.status]} />{r.safetyStop && <> <span className="tag bad">Dừng an toàn</span></>}{r.waitReason && <div className="small soft">{r.waitReason}</div>}</td>
          </tr>))}
          {list.isSuccess && rows.length === 0 && <tr><td colSpan={5}>Không có phiếu nào khớp bộ lọc.</td></tr>}
        </tbody></table></div>
      {list.hasNextPage && <button className="btn" disabled={list.isFetchingNextPage} onClick={() => void list.fetchNextPage()}>Xem thêm phiếu</button>}
    </>
  );
}
