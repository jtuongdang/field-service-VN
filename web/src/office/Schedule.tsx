import { useQuery } from '@tanstack/react-query';
import { useState } from 'react';
import { get } from '../lib/api';
import type { Me, OrderRow } from '../lib/types';
import { Tag } from '../ui/kit';
import { addDays, day, fromLocal, isoDay, PRIORITY, time, window_, WO } from '../ui/labels';
import { useCatalog } from './OfficeApp';

const START = 6, HOURS = 14;
const tone = (r: OrderRow) => (r.safetyStop || r.status.startsWith('Waiting') ? 'wait' : ['WorkCompleted', 'Closed'].includes(r.status) ? 'done' : '');

export function Schedule({ open }: { me: Me; open: (id: string) => void }) {
  const [date, setDate] = useState(isoDay(Date.now()));
  const [week, setWeek] = useState(false);
  const monday = addDays(date, -((new Date(`${date}T12:00:00+07:00`).getUTCDay() + 6) % 7));
  const from = week ? monday : date, days = week ? 7 : 1;
  const catalog = useCatalog();
  const rows = useQuery({
    queryKey: ['orders', 'schedule', from, days], refetchInterval: 15_000,
    queryFn: () => get<{ items: OrderRow[] }>(`/work-orders?take=200&from=${encodeURIComponent(fromLocal(from, '00:00'))}&to=${encodeURIComponent(fromLocal(addDays(from, days), '00:00'))}`),
  });
  const queue = useQuery({ queryKey: ['orders', 'queue'], refetchInterval: 15_000, queryFn: () => get<{ items: OrderRow[] }>('/work-orders?take=100&unassigned=true&status=New,Scheduled') });
  const items = (rows.data?.items ?? []).filter((r) => r.status !== 'Canceled');
  const techs = catalog.data?.technicians ?? [];
  const place = (r: OrderRow) => {
    const base = Date.parse(fromLocal(date, `${String(START).padStart(2, '0')}:00`));
    const a = Math.max(0, (Date.parse(r.scheduledStart!) - base) / 3600_000), b = Math.min(HOURS, (Date.parse(r.scheduledEnd!) - base) / 3600_000);
    return b <= 0 || a >= HOURS ? null : { left: `${(a / HOURS) * 100}%`, width: `${(Math.max(0.5, b - a) / HOURS) * 100}%` };
  };
  const card = (r: OrderRow, style?: React.CSSProperties) => (
    <button key={r.id} className={`slot ${tone(r)}`} style={style} onClick={() => open(r.id)} title={`${r.code} ${r.title}`}>
      <strong className="num">{time(r.scheduledStart!)}</strong> {r.asset ?? r.code}<br />{r.site}, {WO[r.status][0].toLowerCase()}
    </button>
  );
  return (
    <>
      <div className="row between"><h1>{week ? `Tuần từ ${day(fromLocal(monday, '12:00'))}` : `Lịch ${day(fromLocal(date, '12:00'))}`}</h1>
        <div className="row"><button className="btn" onClick={() => setDate(addDays(date, week ? -7 : -1))} aria-label="Lùi lại">←</button><button className="btn" onClick={() => setDate(isoDay(Date.now()))}>Hôm nay</button><button className="btn" onClick={() => setDate(addDays(date, week ? 7 : 1))} aria-label="Tiến tới">→</button>
          <input className="input" style={{ width: 160 }} type="date" aria-label="Chọn ngày" value={date} onChange={(e) => e.target.value && setDate(e.target.value)} />
          <div className="seg" style={{ width: 150 }}><button aria-pressed={!week} onClick={() => setWeek(false)}>Ngày</button><button aria-pressed={week} onClick={() => setWeek(true)}>Tuần</button></div></div></div>
      {rows.error && <p className="note bad" role="alert">{rows.error.message}</p>}
      <div className="board">
        <div className="sched" aria-label="Lịch theo kỹ thuật viên">
          <div className="line"><div className="who small soft">Kỹ thuật viên</div>{week
            ? <div className="week">{Array.from({ length: 7 }, (_, i) => <div key={i} className="small soft">{day(fromLocal(addDays(monday, i), '12:00'))}</div>)}</div>
            : <div className="hours head">{Array.from({ length: HOURS }, (_, i) => <span key={i} style={{ left: `${(i / HOURS) * 100}%` }}>{START + i}h</span>)}</div>}</div>
          {techs.map((t) => {
            const mine = items.filter((r) => r.assigneeUserId === t.id && r.scheduledStart);
            const outside = week ? [] : mine.filter((r) => !place(r));
            return <div className="line" key={t.id}><div className="who">{t.name}{outside.length > 0 && <div className="small">{outside.map((r) => <button key={r.id} className="link" onClick={() => open(r.id)}>{time(r.scheduledStart!)} {r.code}</button>)}</div>}</div>{week
              ? <div className="week">{Array.from({ length: 7 }, (_, i) => <div key={i}>{mine.filter((r) => isoDay(r.scheduledStart!) === addDays(monday, i)).map((r) => card(r))}</div>)}</div>
              : <div className="hours">{mine.map((r) => { const p = place(r); return p && card(r, p); })}</div>}</div>;
          })}
          {catalog.isSuccess && techs.length === 0 && <p style={{ padding: 16 }}>Chưa có kỹ thuật viên đang hoạt động.</p>}
        </div>
        <section className="queue" aria-label="Chưa phân công"><h2>Chưa phân công ({queue.data?.items.length ?? 0})</h2>
          {queue.data?.items.length === 0 && <p className="soft">Mọi phiếu đã có người nhận.</p>}
          {queue.data?.items.map((r) => <button key={r.id} className="job" onClick={() => open(r.id)}><div className="row between"><strong className="num">{r.code}</strong>{(r.priority === 'urgent' || r.priority === 'high') ? <span className="tag bad">{PRIORITY[r.priority]}</span> : <Tag v={WO[r.status]} />}</div><div>{r.title}</div><div className="small soft">{r.customer}, {r.scheduledStart ? `${day(r.scheduledStart)} ${window_(r.scheduledStart, r.scheduledEnd)}` : 'chưa xếp giờ'}</div></button>)}
        </section>
      </div>
    </>
  );
}
