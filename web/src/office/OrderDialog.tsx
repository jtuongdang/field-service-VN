import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { ApiError, get, post } from '../lib/api';
import { clean } from '../lib/canonical';
import { netMaterials } from '../lib/project';
import type { BillingRequest, Me, Order } from '../lib/types';
import { Dialog, Field, PaperDialog, say, Tag, useBusy, type PaperKind } from '../ui/kit';
import { BILL, CHECK, COVER, day, fromLocal, isoDay, money, NOTE, qty, QUOTE, SERVICE, SNAP, stamp, time, window_, WO } from '../ui/labels';
import { AuditTable, type AuditRow } from './Lists';
import { canApprove, canBill, canDispatch, canQuote, useCatalog } from './OfficeApp';
import { QuoteEditor } from './QuoteEditor';

type Tab = 'job' | 'field' | 'quote' | 'accept' | 'bill' | 'log';
export type Act = (f: () => Promise<unknown>, msg: string) => Promise<boolean>;

export function OrderDialog({ id, me, onClose, onOpen }: { id: string; me: Me; onClose: () => void; onOpen: (id: string) => void }) {
  const client = useQueryClient();
  const q = useQuery({ queryKey: ['order', id], queryFn: () => get<Order>(`/work-orders/${id}`), refetchInterval: 10_000 });
  const [tab, setTab] = useState<Tab>('job');
  const [paper, setPaper] = useState<{ kind: PaperKind; id: string; title: string } | null>(null);
  const [busy, run] = useBusy();
  const act: Act = (f, msg) => run(async () => { try { await f(); say(msg); } finally { await Promise.all([client.invalidateQueries({ queryKey: ['order', id] }), client.invalidateQueries({ queryKey: ['orders'] })]); } });
  const o = q.data;
  const tabs: [Tab, string][] = [['job', 'Công việc'], ['field', 'Hiện trường'], ['quote', 'Báo giá'], ['accept', 'Nghiệm thu'], ['bill', 'Kế toán'], ['log', 'Nhật ký']];
  return (
    <Dialog title={o ? `${o.code}: ${o.title}` : 'Đang mở phiếu…'} onClose={onClose} large>
      {q.error && <p className="note bad" role="alert" style={{ margin: 16 }}>{q.error.message}</p>}
      {o && <>
        <div className="tabs" role="tablist">{tabs.map(([t, l]) => <button key={t} role="tab" aria-selected={tab === t} onClick={() => setTab(t)}>{l}</button>)}</div>
        <div className="dlg-body stack" role="tabpanel">
          <div className="row"><Tag v={WO[o.status]} />{o.waitReason && <span>{o.waitReason}</span>}{o.safetyStop && <span className="tag bad">Dừng an toàn</span>}</div>
          {tab === 'job' && <Job o={o} me={me} act={act} busy={busy} paper={setPaper} onOpen={onOpen} />}
          {tab === 'field' && <FieldTab o={o} paper={setPaper} />}
          {tab === 'quote' && <QuoteTab o={o} me={me} act={act} busy={busy} paper={setPaper} />}
          {tab === 'accept' && <AcceptTab o={o} paper={setPaper} />}
          {tab === 'bill' && <BillTab o={o} me={me} act={act} busy={busy} paper={setPaper} />}
          {tab === 'log' && <Log id={id} />}
        </div></>}
      {paper && <PaperDialog {...paper} pdf={me.features.pdf} onClose={() => setPaper(null)} />}
    </Dialog>
  );
}
type P = { o: Order; me: Me; act: Act; busy: boolean; paper: (p: { kind: PaperKind; id: string; title: string }) => void };

function Job({ o, me, act, busy, paper, onOpen }: P & { onOpen: (id: string) => void }) {
  const [ask, setAsk] = useState<null | 'cancel' | 'close' | 'reopen' | 'safety'>(null);
  const [reason, setReason] = useState(''), [material, setMaterial] = useState('');
  const done = ['WorkCompleted', 'Closed', 'Canceled'].includes(o.status);
  const go = async () => {
    const r = clean(reason); const newId = crypto.randomUUID();
    const ok = ask === 'cancel' ? await act(() => post(`/work-orders/${o.id}/cancel`, { baseVersion: o.version, reason: r, materialNote: clean(material) }), 'Đã hủy phiếu')
      : ask === 'close' ? await act(() => post(`/work-orders/${o.id}/close`, { baseVersion: o.version, reason: r }), 'Đã đóng phiếu')
      : ask === 'safety' ? await act(() => post(`/work-orders/${o.id}/safety`, { workOrderId: o.id, stop: false, note: r }), 'Đã gỡ dừng an toàn')
      : await act(() => post(`/work-orders/${o.id}/reopen`, { newId, reason: r }), 'Đã tạo phiếu mới có liên kết');
    if (ok) { if (ask === 'reopen') onOpen(newId); setAsk(null); setReason(''); }
  };
  const accepted = o.snapshots.some((s) => s.status === 'Confirmed');
  return <>
    <div className="two">
      <dl className="kv"><dt>Khách hàng</dt><dd>{o.customer.name}{o.customer.phone ? `, ${o.customer.phone}` : ''}</dd><dt>Địa điểm</dt><dd>{o.site.name}, {o.site.address}</dd><dt>Thiết bị</dt><dd>{o.asset ? `${o.asset.code}, ${o.asset.name}` : 'Chưa xác định'}</dd><dt>Dịch vụ</dt><dd>{SERVICE[o.serviceKind]}, {COVER[o.coverage].toLowerCase()}</dd></dl>
      <dl className="kv"><dt>Nguồn</dt><dd>{o.sourceRef ?? 'Không ghi'}</dd><dt>Tạo lúc</dt><dd className="num">{stamp(o.createdAt)}</dd>{o.completedAt && <><dt>Hoàn thành</dt><dd className="num">{stamp(o.completedAt)}</dd><dt>Máy chủ nhận</dt><dd className="num">{stamp(o.completedReceivedAt!)}</dd></>}{o.cancelReason && <><dt>Lý do hủy</dt><dd>{o.cancelReason}</dd></>}{o.reopenedFromId && <><dt>Mở lại từ</dt><dd><button className="link" onClick={() => onOpen(o.reopenedFromId!)}>Phiếu cũ</button></dd></>}</dl>
    </div>
    {o.description && <p style={{ whiteSpace: 'pre-wrap' }}>{o.description}</p>}
    {o.safetyStop && <p className="note bad">{o.safetyNote}</p>}
    {canDispatch(me) && !done && <Assign key={o.version} o={o} act={act} busy={busy} />}
    {!canDispatch(me) && <p>Lịch: {o.scheduledStart ? `${day(o.scheduledStart)} ${window_(o.scheduledStart, o.scheduledEnd)}` : 'chưa xếp'}. Kỹ thuật viên: {o.assignee?.name ?? 'chưa giao'}.</p>}
    <div className="row">
      <button className="btn" onClick={() => paper({ kind: 'work-order', id: o.id, title: 'Phiếu công việc' })}>Xem phiếu công việc</button>
      {canDispatch(me) && o.safetyStop && <button className="btn primary" onClick={() => setAsk('safety')}>Gỡ dừng an toàn</button>}
      {(canDispatch(me) || canApprove(me)) && o.status === 'WorkCompleted' && <button className="btn primary" onClick={() => setAsk('close')}>Đóng phiếu</button>}
      {canDispatch(me) && o.status === 'Closed' && <button className="btn" onClick={() => setAsk('reopen')}>Mở lại</button>}
      {canDispatch(me) && !done && <button className="btn danger" onClick={() => setAsk('cancel')}>Hủy phiếu</button>}
    </div>
    {ask && <div className="panel"><h3>{{ cancel: 'Hủy phiếu', close: 'Đóng phiếu', reopen: 'Mở lại thành phiếu mới', safety: 'Gỡ dừng an toàn' }[ask]}</h3>
      {ask === 'close' && !accepted && <p className="note wait">Khách chưa xác nhận nghiệm thu. Ghi lý do nếu vẫn đóng.</p>}
      <Field label={ask === 'safety' ? 'Biện pháp đã xác minh' : ask === 'close' && accepted ? 'Ghi chú (không bắt buộc)' : 'Lý do'}><textarea maxLength={500} value={reason} onChange={(e) => setReason(e.target.value)} /></Field>
      {ask === 'cancel' && netMaterials(o.materials).length > 0 && <Field label="Đối soát vật tư đã dùng"><textarea maxLength={1000} value={material} onChange={(e) => setMaterial(e.target.value)} /></Field>}
      <div className="row"><button className="btn primary" disabled={busy || (!clean(reason) && !(ask === 'close' && accepted))} onClick={() => void go()}>Xác nhận</button><button className="btn" onClick={() => setAsk(null)}>Bỏ qua</button></div></div>}
  </>;
}

function Assign({ o, act, busy }: { o: Order; act: Act; busy: boolean }) {
  const techs = useCatalog().data?.technicians ?? [];
  const [date, setDate] = useState(o.scheduledStart ? isoDay(o.scheduledStart) : isoDay(Date.now()));
  const [s, setS] = useState(o.scheduledStart ? time(o.scheduledStart) : '08:00'), [e, setE] = useState(o.scheduledEnd ? time(o.scheduledEnd) : '10:00');
  const [user, setUser] = useState(o.assignee?.id ?? ''), [reason, setReason] = useState('');
  const [issues, setIssues] = useState<{ code: string; message: string }[]>([]);
  const save = () => act(async () => {
    try { await post(`/work-orders/${o.id}/assign`, { baseVersion: o.version, userId: user || null, scheduledStart: fromLocal(date, s), scheduledEnd: fromLocal(date, e), overrideReason: clean(reason) }); setIssues([]); }
    catch (x) { if (x instanceof ApiError && x.code === 'assignment_warning') setIssues(x.detail.issues); throw x; }
  }, user ? 'Đã giao việc' : 'Đã lưu lịch');
  return <div className="panel"><h3>Lịch và người thực hiện</h3>
    <div className="cols"><Field label="Ngày"><input type="date" value={date} onChange={(x) => setDate(x.target.value)} /></Field><Field label="Từ"><input type="time" value={s} onChange={(x) => setS(x.target.value)} /></Field><Field label="Đến"><input type="time" value={e} onChange={(x) => setE(x.target.value)} /></Field>
      <Field label="Kỹ thuật viên"><select value={user} onChange={(x) => { setUser(x.target.value); setIssues([]); }}><option value="">Chưa giao</option>{techs.map((t) => <option key={t.id} value={t.id}>{t.name}{t.refrigerantCertificate ? ', có chứng chỉ môi chất' : ''}</option>)}</select></Field></div>
    {issues.length > 0 && <div className="note wait stack-s" role="alert">{issues.map((i) => <p key={i.code}>{i.message}</p>)}</div>}
    {(issues.length > 0 || (o.assignee && user !== o.assignee.id)) && <Field label="Lý do ngoại lệ hoặc đổi người"><input maxLength={500} value={reason} onChange={(x) => setReason(x.target.value)} /></Field>}
    <div><button className="btn primary" disabled={busy || !date} onClick={() => void save()}>{user ? (o.assignee ? 'Lưu phân công' : 'Giao việc') : 'Lưu lịch'}</button></div></div>;
}

function FieldTab({ o, paper }: Pick<P, 'o' | 'paper'>) {
  const photos = o.attachments.filter((a) => a.kind !== 'audio');
  return <>
    <div className="row"><button className="btn" onClick={() => paper({ kind: 'incident', id: o.id, title: 'Phiếu ghi nhận sự cố' })}>Phiếu ghi nhận sự cố</button><button className="btn" onClick={() => paper({ kind: 'materials', id: o.id, title: 'Phiếu vật tư' })}>Phiếu vật tư</button></div>
    <h3>Ghi nhận</h3>{o.notes.length === 0 ? <p className="soft">Chưa có ghi nhận từ hiện trường.</p> : <ul className="stack">{o.notes.map((n) => <li key={n.id} className="item"><span className="small soft">{NOTE[n.kind] ?? n.kind}{n.source === 'ai-reviewed' ? ', gợi ý AI đã duyệt' : ''}, {n.by}, {stamp(n.localRecordedAt)}</span><div style={{ whiteSpace: 'pre-wrap' }}>{n.text}</div></li>)}</ul>}
    <h3>Checklist</h3><div className="tablewrap"><table className="data"><thead><tr><th>Hạng mục</th><th>Kết quả</th><th>Số đo</th><th>Ghi chú</th></tr></thead><tbody>{o.checklist.items.map((i) => { const r = o.results.find((x) => x.itemKey === i.key); return <tr key={i.key}><td>{i.label}</td><td>{r ? CHECK[r.state] : 'Chưa ghi'}</td><td className="num">{r?.value ? `${r.value.replace('.', ',')} ${i.unit ?? ''}` : ''}</td><td>{r?.note}</td></tr>; })}</tbody></table></div>
    <h3>Vật tư thực dùng</h3>{netMaterials(o.materials).length === 0 ? <p className="soft">Không dùng vật tư.</p> : <ul>{netMaterials(o.materials).map((m) => <li key={m.sku + m.name}>{m.name} ({m.sku}): <span className="num">{qty(m.quantity)} {m.unit}</span></li>)}</ul>}
    {photos.length > 0 && <><h3>Ảnh</h3><div className="thumbs">{photos.map((a) => <figure key={a.id} style={{ margin: 0 }}>{a.status === 'Ready' ? <a href={`/api/v1/media/${a.id}`} target="_blank" rel="noreferrer"><img loading="lazy" src={`/api/v1/media/${a.id}`} alt={a.caption ?? 'Ảnh hiện trường'} /></a> : <div className="note small">{a.rejectReason ?? (a.status === 'Purged' ? 'Đã xóa' : 'Đang tải lên')}</div>}<figcaption className="small soft">{a.caption}</figcaption></figure>)}</div></>}
  </>;
}

function QuoteTab({ o, me, act, busy, paper }: P) {
  const [edit, setEdit] = useState(false);
  const list = [...o.quotes].reverse(); const cur = list[0];
  const locked = ['Closed', 'Canceled'].includes(o.status) || o.snapshots.some((s) => s.status === 'Confirmed') || o.billing.some((b) => b.status !== 'Canceled');
  if (edit) return <QuoteEditor order={o} base={cur ?? null} onCancel={() => setEdit(false)} save={async (b) => { if (await act(() => post(`/work-orders/${o.id}/quotes`, b), 'Đã lập phiên bản báo giá')) setEdit(false); }} busy={busy} />;
  return <>
    {canQuote(me) && !locked && <div><button className="btn primary" onClick={() => setEdit(true)}>{cur ? 'Lập phiên bản mới' : 'Lập báo giá'}</button></div>}
    {list.length === 0 && <p className="soft">Chưa có báo giá.</p>}
    {list.map((q) => <div key={q.id} className="panel"><div className="row between"><strong>{q.code} phiên bản {q.versionNo}</strong><Tag v={QUOTE[q.status]} /></div>
      <div className="tablewrap"><table className="data"><thead><tr><th>Diễn giải</th><th className="n">SL</th><th className="n">Đơn giá</th><th className="n">Thuế</th><th className="n">Thành tiền</th></tr></thead><tbody>{q.lines.map((l) => <tr key={l.lineNo}><td>{l.description}</td><td className="n">{qty(l.quantity)} {l.unit}</td><td className="n">{money(l.unitPrice)}</td><td className="n">{l.taxRate === null ? 'Chờ kế toán' : `${qty(l.taxRate)}%`}</td><td className="n">{money(l.amount)}</td></tr>)}</tbody></table></div>
      <div className="row between"><span>Giảm {money(q.discountAmount)}, thuế {money(q.taxAmount)}</span><strong className="num">Tổng {money(q.total)}</strong></div>
      {q.decidedByName && <p>{q.status === 'Rejected' ? 'Từ chối' : 'Đồng ý'} bởi {q.decidedByName}, {stamp(q.decidedAt!)}</p>}
      <div className="row"><button className="btn" onClick={() => paper({ kind: 'quote', id: q.id, title: `Báo giá ${q.code} phiên bản ${q.versionNo}` })}>Xem bản in</button>
        {canApprove(me) && q.status === 'Draft' && <button className="btn primary" disabled={busy} onClick={() => void act(() => post(`/quotes/${q.id}/approve`), 'Đã duyệt báo giá')}>Duyệt báo giá</button>}</div></div>)}
  </>;
}

function AcceptTab({ o, paper }: Pick<P, 'o' | 'paper'>) {
  return o.snapshots.length === 0 ? <p className="soft">Khách chưa xem hoặc xác nhận biên bản. Kỹ thuật viên lấy xác nhận sau khi hoàn thành việc.</p> : <>{[...o.snapshots].reverse().map((s) => <div className="panel" key={s.id}><div className="row between"><strong>Biên bản phiên bản {s.versionNo}</strong><Tag v={SNAP[s.status]} /></div>
    {s.confirmation && <dl className="kv"><dt>Người xác nhận</dt><dd>{s.confirmation.signerName}, {s.confirmation.signerRole}</dd><dt>Ký lúc</dt><dd className="num">{stamp(s.confirmation.signedAt)} (giờ thiết bị)</dd><dt>Máy chủ nhận</dt><dd className="num">{s.confirmation.receivedAt && stamp(s.confirmation.receivedAt)}</dd>{s.confirmation.reason && <><dt>Ghi chú</dt><dd>{s.confirmation.reason}</dd></>}</dl>}
    <p className="small soft" style={{ overflowWrap: 'anywhere' }}>SHA-256: {s.sha256}</p><div><button className="btn" onClick={() => paper({ kind: 'acceptance', id: s.id, title: `Biên bản ${o.code} phiên bản ${s.versionNo}` })}>Xem bản in</button></div></div>)}</>;
}

const PAY: Record<string, string> = { deposit: 'Đặt cọc', prepayment: 'Trả trước hoặc trong khi làm', payment: 'Thanh toán' };
function BillTab({ o, me, act, busy, paper }: P) {
  const b = o.billing.find((x) => x.status !== 'Canceled');
  const [pay, setPay] = useState({ kind: 'payment', amount: '', date: isoDay(Date.now()) });
  const [buyer, setBuyer] = useState({ name: o.customer.name, taxCode: o.customer.taxCode ?? '', address: o.customer.billingAddress ?? o.site.address });
  const done = !!o.completedAt && (o.status === 'WorkCompleted' || o.status === 'Closed');
  return <>
    <div className="panel"><h3>Khoản đã thu</h3>{o.payments.length === 0 ? <p className="soft">Chưa ghi khoản thu nào.</p> : <ul>{o.payments.map((p) => <li key={p.id} className="num">{stamp(p.receivedAt)}: {PAY[p.kind]}, {money(p.amount)}</li>)}</ul>}
      {(canBill(me) || canDispatch(me)) && !b && <div className="row" style={{ alignItems: 'end' }}><Field label="Bản chất khoản thu"><select value={pay.kind} onChange={(e) => setPay({ ...pay, kind: e.target.value })}>{Object.entries(PAY).map(([k, v]) => <option key={k} value={k}>{v}</option>)}</select></Field><Field label="Số tiền (đồng)"><input inputMode="numeric" value={pay.amount} onChange={(e) => setPay({ ...pay, amount: e.target.value.replace(/\D/g, '') })} /></Field><Field label="Ngày thu"><input type="date" value={pay.date} max={isoDay(Date.now())} onChange={(e) => setPay({ ...pay, date: e.target.value })} /></Field>
        <button className="btn" disabled={busy || !pay.amount} onClick={async () => { const at = pay.date === isoDay(Date.now()) ? new Date().toISOString() : fromLocal(pay.date, '12:00'); if (await act(() => post(`/work-orders/${o.id}/payments`, { id: crypto.randomUUID(), kind: pay.kind, amount: Number(pay.amount), receivedAt: at }), 'Đã ghi khoản thu')) setPay({ ...pay, amount: '' }); }}>Ghi khoản thu</button></div>}</div>
    {!done && <p className="note">Lập phiếu chuyển kế toán sau khi công việc hoàn thành.</p>}
    {done && !b && (canBill(me) || canDispatch(me)) && <div className="panel"><h3>Lập phiếu chuyển dữ liệu</h3><div className="cols"><Field label="Tên người mua"><input maxLength={240} value={buyer.name} onChange={(e) => setBuyer({ ...buyer, name: e.target.value })} /></Field><Field label="Mã số thuế hoặc số định danh"><input maxLength={20} value={buyer.taxCode} onChange={(e) => setBuyer({ ...buyer, taxCode: e.target.value.trim() })} /></Field><Field label="Địa chỉ"><input maxLength={500} value={buyer.address} onChange={(e) => setBuyer({ ...buyer, address: e.target.value })} /></Field></div>
      <div><button className="btn primary" disabled={busy || !clean(buyer.name) || !clean(buyer.address)} onClick={() => void act(() => post(`/work-orders/${o.id}/billing`, { id: crypto.randomUUID(), buyer: { ...buyer, taxCode: buyer.taxCode || null, email: null } }), 'Đã lập phiếu chuyển kế toán')}>Lập phiếu chuyển</button></div></div>}
    {b && <Bill b={b} me={me} act={act} busy={busy} paper={paper} />}
  </>;
}

function Bill({ b, me, act, busy, paper }: { b: BillingRequest } & Omit<P, 'o'>) {
  const [note, setNote] = useState(''), [no, setNo] = useState(''), [date, setDate] = useState('');
  const go = (action: string, msg: string, extra: object = {}) => act(() => post(`/billing/${b.id}/transition`, { baseVersion: b.version, action, note: clean(note), ...extra }), msg).then((ok) => { if (ok) setNote(''); });
  return <div className="panel"><div className="row between"><h3>Phiếu chuyển dữ liệu lập hóa đơn</h3><Tag v={BILL[b.status]} /></div>
    <dl className="kv"><dt>Người mua</dt><dd>{b.payload.buyer.name}, {b.payload.buyer.taxCode ?? 'chưa có mã số thuế'}</dd><dt>Hoàn thành</dt><dd className="num">{stamp(b.completedAt)}</dd><dt>Khách xác nhận</dt><dd className="num">{b.acceptedAt ? stamp(b.acceptedAt) : 'Chưa có'}</dd><dt>Lập yêu cầu</dt><dd className="num">{stamp(b.createdAt)}</dd>{b.submittedAt && <><dt>Gửi</dt><dd className="num">{stamp(b.submittedAt)}, {b.submitAttempts} lần</dd></>}{b.providerRef && <><dt>Mã đối soát</dt><dd>{b.providerRef}</dd></>}{b.invoiceNumber && <><dt>Hóa đơn</dt><dd>{b.invoiceNumber}</dd></>}{b.note && <><dt>Ghi chú</dt><dd>{b.note}</dd></>}</dl>
    <h3>Mốc cần đối chiếu</h3><ul className="stack-s">{b.payload.milestones.map((m, i) => <li key={i}><strong className="num">{stamp(m.at)}</strong>{m.amount !== null && `, ${money(m.amount)}`}. {m.basis}</li>)}</ul>
    {b.payload.variances.length > 0 && <div className="note wait"><strong>Vật tư lệch báo giá:</strong> {b.payload.variances.map((v) => `${v.sku} báo ${qty(v.quoted)}, dùng ${qty(v.used)}`).join('; ')}</div>}
    {canBill(me) && <>
      {!['Issued', 'Canceled'].includes(b.status) && <Field label="Ghi chú xử lý"><input maxLength={1000} value={note} onChange={(e) => setNote(e.target.value)} /></Field>}
      {b.status === 'Submitted' && <div className="cols"><Field label="Số hóa đơn đã đối soát"><input maxLength={60} value={no} onChange={(e) => setNo(e.target.value)} /></Field><Field label="Ngày hóa đơn"><input type="date" value={date} onChange={(e) => setDate(e.target.value)} /></Field></div>}
      {me.features.simulatedInvoice && ['Approved', 'Failed', 'Submitted', 'NeedsReconciliation'].includes(b.status) && <p className="note">Cổng hóa đơn đang ở chế độ mô phỏng. Không có dữ liệu nào được gửi ra ngoài.</p>}
      <div className="row"><button className="btn" onClick={() => paper({ kind: 'billing', id: b.id, title: 'Phiếu chuyển dữ liệu lập hóa đơn' })}>Xem bản in</button>
        {b.status === 'Draft' && <button className="btn primary" disabled={busy} onClick={() => void go('review', 'Đã chuyển duyệt')}>Chuyển duyệt</button>}
        {b.status === 'ReadyForReview' && <button className="btn primary" disabled={busy} onClick={() => void go('approve', 'Đã duyệt')}>Kế toán duyệt</button>}
        {(b.status === 'Approved' || b.status === 'Failed') && <><button className="btn primary" disabled={busy} onClick={() => void go('submit', 'Đã gửi yêu cầu')}>Gửi yêu cầu (mô phỏng)</button>{me.features.simulatedInvoice && <button className="btn" disabled={busy} onClick={() => void go('submit', 'Chưa rõ kết quả, cần đối soát', { scenario: 'timeout' })}>Thử tình huống hết thời gian chờ</button>}</>}
        {b.status === 'NeedsReconciliation' && <button className="btn primary" disabled={busy} onClick={() => void go('reconcile', 'Đã tra cứu')}>Tra cứu kết quả</button>}
        {b.status === 'Submitted' && <button className="btn primary" disabled={busy || !no || !date || !clean(note)} onClick={() => void go('issue', 'Đã ghi hóa đơn đối soát', { invoiceNumber: no, invoiceDate: date })}>Ghi hóa đơn đã đối soát</button>}
        {['Draft', 'ReadyForReview', 'Approved', 'Failed'].includes(b.status) && <button className="btn danger" disabled={busy || !clean(note)} title="Ghi chú lý do trước khi hủy" onClick={() => void go('cancel', 'Đã hủy yêu cầu')}>Hủy yêu cầu</button>}</div></>}
  </div>;
}

function Log({ id }: { id: string }) {
  const l = useQuery({ queryKey: ['order', id, 'audit'], queryFn: () => get<AuditRow[]>(`/work-orders/${id}/audit`) });
  return l.data ? <AuditTable rows={l.data} /> : <p className="soft">{l.error?.message ?? 'Đang tải…'}</p>;
}
