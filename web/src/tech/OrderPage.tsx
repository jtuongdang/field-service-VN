import { useLiveQuery } from 'dexie-react-hooks';
import { useState } from 'react';
import { clean, decimal, parseMeasure } from '../lib/canonical';
import { blocked } from '../lib/project';
import type { Attachment, ChecklistItem, ChecklistResult, Order } from '../lib/types';
import { Dialog, Field, PaperDialog, Tag, warn, type PaperKind } from '../ui/kit';
import { COVER, money, NOTE, qty, QUOTE, SERVICE, SNAP, stamp, time, window_, WO } from '../ui/labels';
import { AcceptDialog } from './Accept';
import { kindNames, Removed } from './Removed';
import { PhotoDialog, ReviewDialog, SpeakDialog } from './Capture';
import { saved, useDraft, useFileUrl, useStore } from './store';

type Open = null | 'speak' | 'photo' | 'type' | 'material' | 'wait' | 'safety' | 'complete' | 'accept' | 'amend' | { review: string } | { quote: string } | { paper: PaperKind; id: string; title: string };

export function OrderPage({ id, back }: { id: string; back: () => void }) {
  const { store, me } = useStore();
  const data = useLiveQuery(async () => {
    const [s, order, items] = await Promise.all([store.db.orders.get(id), store.view(id), store.db.outbox.where({ workOrderId: id }).toArray()]);
    return { revoked: !!s?.revoked, order, stuck: blocked(items).size };
  }, [store, id]);
  const [open, setOpen] = useState<Open>(null);
  const close = () => setOpen(null);
  if (!data) return <main className="soft">Đang mở…</main>;
  const o = data.order;
  if (!o) return <main><p className="panel">Phiếu không còn trên máy.</p><button className="btn" onClick={back}>Về danh sách</button></main>;
  const send = (type: string, payload: Record<string, unknown>, msg?: string) => saved(() => store.enqueue(id, type, { workOrderId: id, ...payload }), msg);
  const withdraw = async (consentId: string) => {
    const loss = await store.withdrawalLoss(id, consentId).catch((e) => { warn(e); return null; });
    if (!loss) return;
    const n = loss.reviews + loss.notes;
    if (confirm('Rút đồng ý và xóa bản ghi âm trên máy chủ? Ghi chú đã duyệt và đã tới máy chủ vẫn được giữ.'
      + (n ? `\n\n${n} ghi chú (${kindNames(loss.kinds)}) chưa tới máy chủ và sẽ bị xóa. Muốn giữ, bấm Hủy rồi đồng bộ trước khi rút.` : '')))
      await send('consent.withdraw', { consentId }, 'Đã ghi rút đồng ý trên máy');
  };
  const working = o.status === 'InProgress' && !data.revoked;
  const waiting = (o.status === 'WaitingApproval' || o.status === 'WaitingParts') && !data.revoked;
  const missing = o.checklist.items.filter((i) => i.required && !o.results.some((r) => r.itemKey === i.key));
  const review = o.runs.filter((r) => ['NeedsReview', 'NeedsManual', 'Failed'].includes(r.status));
  const reviewing = open && typeof open === 'object' && 'review' in open ? o.runs.find((r) => r.id === open.review) : undefined;
  const processing = o.runs.filter((r) => ['Local', 'Queued', 'Running'].includes(r.status)).length;
  const snap = o.snapshots.filter((s) => s.status !== 'Superseded').at(-1);
  const quotes = o.quotes.filter((q) => q.status !== 'Superseded');

  return (
    <main>
      <div className="stack-s">
        <button className="btn plain" style={{ justifySelf: 'start' }} onClick={back}>← Danh sách phiếu</button>
        <div className="row between"><span className="num soft">{o.code}</span><Tag v={WO[o.status]} /></div>
        <h1>{o.title}</h1>
        {o.description && <p>{o.description}</p>}
      </div>
      {data.revoked && <p className="note bad">Phiếu không còn được giao cho bạn. Dữ liệu chưa gửi vẫn nằm ở mục Đồng bộ.</p>}
      <Removed only={id} />
      {data.stuck > 0 && <p className="note wait">{data.stuck} mục chưa được máy chủ nhận nên chưa hiện ở đây. Xem mục Đồng bộ.</p>}
      {o.safetyStop && <p className="note bad"><strong>Đang dừng vì an toàn.</strong> {o.safetyNote} Điều phối gỡ dừng sau khi xác minh.</p>}
      {o.waitReason && waiting && <p className="note wait">Đang chờ: {o.waitReason}</p>}

      <section className="panel">
        <dl className="kv">
          <dt>Giờ hẹn</dt><dd className="num">{window_(o.scheduledStart, o.scheduledEnd)}</dd>
          <dt>Nơi làm</dt><dd>{o.site.name}, {o.customer.name}<br />{o.site.address}</dd>
          {o.site.accessNote && <><dt>Ra vào</dt><dd>{o.site.accessNote}</dd></>}
          {o.asset && <><dt>Thiết bị</dt><dd>{o.asset.code}, {o.asset.name}{o.asset.model ? `, ${o.asset.model}` : ''}{o.asset.refrigerant ? `, môi chất ${o.asset.refrigerant}` : ''}</dd></>}
          <dt>Dịch vụ</dt><dd>{SERVICE[o.serviceKind]}, {COVER[o.coverage].toLowerCase()}</dd>
          {o.customer.phone && <><dt>Liên hệ</dt><dd><a href={`tel:${o.customer.phone.replace(/\s/g, '')}`}>{o.customer.phone}</a></dd></>}
        </dl>
      </section>

      {o.status === 'Assigned' && !data.revoked && <button className="btn primary wide" style={{ minHeight: 56 }} onClick={() => void send('wo.start', { visitId: crypto.randomUUID() }, 'Đã bắt đầu, lưu trên máy')}>Bắt đầu làm việc</button>}
      {o.status === 'WorkCompleted' && !data.revoked && (
        <section className="stack">
          {(!snap || snap.status === 'Rejected') && <button className="btn primary wide" style={{ minHeight: 56 }} onClick={() => setOpen('accept')}>Xem biên bản và lấy xác nhận</button>}
          <button className="btn wide" onClick={() => setOpen('amend')}>Sửa lại nội dung</button>
        </section>
      )}
      {waiting && <button className="btn primary wide" onClick={() => void send('wo.resume', {})}>Tiếp tục công việc</button>}

      {working && (
        <section className="stack" aria-label="Ghi nhận">
          <div className="big3">
            <button onClick={() => setOpen('speak')}><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2" aria-hidden><rect x="9" y="3" width="6" height="11" rx="3" /><path d="M5 11a7 7 0 0 0 14 0M12 18v3" /></svg>Nói</button>
            <button onClick={() => setOpen('photo')}><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2" aria-hidden><path d="M4 7h4l2-3h4l2 3h4v12H4z" /><circle cx="12" cy="13" r="3.5" /></svg>Chụp</button>
            <button onClick={() => setOpen('type')}><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2" aria-hidden><path d="M4 20l1-5L16 4l4 4L9 19z" /></svg>Nhập tay</button>
          </div>
          {processing > 0 && <p className="note">{processing} bản ghi đang chờ xử lý gợi ý. Bạn có thể nhập tay ngay.</p>}
          {review.map((r) => <button key={r.id} className="note wait row between" style={{ border: 0, minHeight: 48 }} onClick={() => setOpen({ review: r.id })}><strong>{r.status === 'NeedsReview' ? 'Có gợi ý cần duyệt' : 'Bản ghi cần nhập tay'}</strong><span>Mở</span></button>)}
        </section>
      )}

      {o.notes.length > 0 && (
        <section className="panel"><h2>Đã ghi nhận</h2>
          <ul className="stack">{o.notes.map((n) => <li key={n.id} className="item"><div className="row between small soft"><span>{NOTE[n.kind] ?? n.kind}{n.source === 'ai-reviewed' ? ', gợi ý AI đã duyệt' : ''}</span><span className="num">{time(n.localRecordedAt)}{n.receivedAt ? '' : ', chờ gửi'}</span></div><div style={{ whiteSpace: 'pre-wrap' }}>{n.text}</div></li>)}</ul>
        </section>
      )}
      {o.attachments.some((a) => a.kind !== 'audio') && <section className="panel"><h2>Ảnh</h2><div className="thumbs">{o.attachments.filter((a) => a.kind !== 'audio').map((a) => <Thumb key={a.id} a={a} />)}</div></section>}

      {o.status !== 'Assigned' && (
        <section className="panel"><div className="row between"><h2>Checklist</h2><span className="small soft">{missing.length ? `Còn ${missing.length} mục bắt buộc` : 'Đủ mục bắt buộc'}</span></div>
          {[...new Set(o.checklist.items.map((i) => i.group))].map((g) => (
            <div key={g} className="stack"><h3>{g}</h3>{o.checklist.items.filter((i) => i.group === g).map((i) => {
              const r = o.results.find((x) => x.itemKey === i.key);
              return <CheckRow key={i.key + (r?.version ?? 0)} item={i} result={r} locked={!working} save={(state, value, note) => send('checklist.set', { itemKey: i.key, state, value, note })} />;
            })}</div>
          ))}
        </section>
      )}

      {o.status !== 'Assigned' && (
        <section className="panel"><div className="row between"><h2>Vật tư</h2>{working && <button className="btn" onClick={() => setOpen('material')}>Thêm vật tư</button>}</div>
          {o.materials.length === 0 ? <p className="soft">Chưa dùng vật tư.</p> : <ul className="stack">{o.materials.filter((m) => m.kind === 'use').map((m) => {
            const back_ = o.materials.filter((x) => x.reversalOfId === m.id).reduce((s, x) => s + x.quantity, 0);
            return <li key={m.id} className="row between"><span>{m.name} <span className="soft small">{m.sku}</span></span><span className="row"><strong className="num">{qty(m.quantity - back_)} {m.unit}</strong>
              {working && back_ < m.quantity && <button className="btn" onClick={() => { const v = parseMeasure(prompt(`Hoàn trả bao nhiêu ${m.unit}?`, decimal(m.quantity - back_)) ?? ''); if (v && v > 0 && v <= m.quantity - back_) void send('material.return', { id: crypto.randomUUID(), reversalOfId: m.id, quantity: v }); }}>Hoàn trả</button>}</span></li>;
          })}</ul>}
        </section>
      )}

      {quotes.length > 0 && (
        <section className="panel"><h2>Báo giá</h2>{quotes.map((q) => <div key={q.id} className="stack-s"><div className="row between"><strong>{q.code} phiên bản {q.versionNo}</strong><Tag v={QUOTE[q.status]} /></div><div className="row between"><span className="num">{money(q.total)}</span>
          {q.status === 'Approved' && <button className="btn primary" onClick={() => setOpen({ quote: q.id })}>Khách quyết định</button>}</div></div>)}</section>
      )}

      {snap && <section className="panel"><h2>Xác nhận của khách</h2><Tag v={SNAP[snap.status]} />{snap.confirmation && <p>{snap.confirmation.signerName}, {snap.confirmation.signerRole}, {stamp(snap.confirmation.signedAt)}{snap.confirmation.reason ? `. ${snap.confirmation.reason}` : ''}</p>}
        {(snap.status === 'Confirmed' || snap.status === 'Rejected') && <button className="btn" onClick={() => setOpen({ paper: 'acceptance', id: snap.id, title: 'Biên bản xác nhận dịch vụ' })}>Xem biên bản</button>}</section>}

      {o.consents.some((c) => c.granted) && (
        <section className="panel"><h2>Đồng ý ghi âm</h2>
          <ul className="stack">{o.consents.filter((c) => c.granted).map((c) => (
            <li key={c.id} className="row between"><span>{c.subjectName}<br /><span className="small soft num">{c.withdrawnAt ? `Đã rút ${stamp(c.withdrawnAt)}, bản ghi sẽ bị xóa` : `Đồng ý ${stamp(c.recordedAt)}`}</span></span>
              {!c.withdrawnAt && <button className="btn" onClick={() => void withdraw(c.id)}>Rút đồng ý</button>}</li>))}</ul>
        </section>
      )}

      {working && (
        <section className="stack">
          <button className="btn primary wide" style={{ minHeight: 56 }} disabled={o.safetyStop} onClick={() => setOpen('complete')}>Hoàn thành việc</button>
          <div className="row"><button className="btn grow" onClick={() => setOpen('wait')}>Tạm chờ</button>{!o.safetyStop && <button className="btn danger grow" onClick={() => setOpen('safety')}>Dừng vì an toàn</button>}</div>
        </section>
      )}
      <button className="btn wide" onClick={() => setOpen({ paper: 'incident', id, title: 'Phiếu ghi nhận sự cố' })}>Xem phiếu ghi nhận (cần mạng)</button>

      {open === 'speak' && <SpeakDialog order={o} onClose={close} />}
      {open === 'photo' && <PhotoDialog order={o} onClose={close} />}
      {open === 'type' && <TypeDialog id={id} onClose={close} />}
      {open === 'material' && <MaterialDialog id={id} onClose={close} />}
      {open === 'complete' && <TextDialog title="Hoàn thành việc" draft={`${id}:complete`} label="Kết quả thực hiện" button="Lưu và hoàn thành" onClose={close}
        before={missing.length > 0 && <div className="note wait"><strong>Còn thiếu mục bắt buộc:</strong> {missing.map((m) => m.label).join('; ')}. Ghi đủ trước khi hoàn thành.</div>} blocked={missing.length > 0}
        save={(t) => send('wo.complete', { summary: t }, 'Đã ghi hoàn thành trên máy')} />}
      {open === 'amend' && <TextDialog title="Sửa lại nội dung" draft={`${id}:amend`} label="Lý do sửa" button="Mở để sửa" onClose={close} before={snap?.status === 'Confirmed' || snap?.status === 'PendingSync' ? <p className="note wait">Khách đã xác nhận bản hiện tại. Sau khi sửa, khách cần xem và xác nhận lại bản mới.</p> : null} save={(t) => send('wo.amend', { reason: t })} />}
      {open === 'safety' && <TextDialog title="Dừng vì an toàn" draft={`${id}:safety`} label="Mô tả nguy cơ" button="Dừng công việc" danger onClose={close} before={<p>Rời khỏi khu vực nguy hiểm trước. Sau khi dừng, chỉ điều phối hoặc chủ đội gỡ được.</p>} save={(t) => send('safety.set', { stop: true, note: t }, 'Đã ghi dừng an toàn trên máy')} />}
      {open === 'wait' && <WaitDialog onClose={close} save={(kind, reason) => send('wo.wait', { kind, reason })} />}
      {open === 'accept' && <AcceptDialog order={o} onClose={close} />}
      {reviewing && <ReviewDialog key={reviewing.id} order={o} run={reviewing} onClose={close} />}
      {open && typeof open === 'object' && 'quote' in open && <DecideDialog order={o} quoteId={open.quote} onClose={close} />}
      {open && typeof open === 'object' && 'paper' in open && <PaperDialog kind={open.paper} id={open.id} title={open.title} pdf={me?.features.pdf ?? true} onClose={close} />}
    </main>
  );
}

function Thumb({ a }: { a: Attachment }) {
  const url = useFileUrl(a.id, a.status === 'Ready');
  return <figure style={{ margin: 0 }}>{url ? <img src={url} alt={a.caption ?? 'Ảnh hiện trường'} /> : <div className="note small">{a.status === 'Purged' ? 'Đã xóa' : a.rejectReason ?? 'Chưa có ảnh'}</div>}<figcaption className="small soft">{a.caption}{a.status === 'Local' ? ' (chờ gửi)' : ''}</figcaption></figure>;
}

function CheckRow({ item, result, locked, save }: { item: ChecklistItem; result: ChecklistResult | undefined; locked: boolean; save: (state: string, value: string | null, note: string | null) => Promise<boolean> }) {
  const [state, setState] = useState<string>(result?.state ?? '');
  const [value, setValue] = useState(result?.value?.replace('.', ',') ?? '');
  const [note, setNote] = useState(result?.note ?? '');
  const [error, setError] = useState<string>();
  const number = item.type === 'number';
  const commit = (s: string) => {
    const n = number && s !== 'na' ? parseMeasure(value) : null;
    if (number && s !== 'na' && n === null) return setError('Nhập một số, ví dụ 12,5');
    if (n !== null && ((item.min !== null && n < item.min) || (item.max !== null && n > item.max))) return setError(`Ngoài khoảng ${item.min}–${item.max} ${item.unit}. Kiểm tra lại đơn vị.`);
    if (s === 'na' && item.required && !clean(note)) return setError('Ghi lý do không áp dụng');
    setError(undefined);
    return void save(s, n === null ? null : decimal(n), clean(note));
  };
  const dirty = !!state && (state !== (result?.state ?? '') || clean(note) !== (result?.note ?? null) || (number && state !== 'na' && value !== (result?.value?.replace('.', ',') ?? '')));
  if (locked) return <div className="item locked"><span>{item.label}</span><strong>{result ? `${{ ok: 'Đạt', issue: 'Cần xử lý', na: 'Không áp dụng' }[result.state]}${result.value ? `, ${result.value.replace('.', ',')} ${item.unit ?? ''}` : ''}` : 'Chưa ghi'}</strong></div>;
  return (
    <div className="item">
      <div className="row between"><span>{item.label}{item.required && <span className="soft"> (bắt buộc)</span>}</span>{result && !dirty && <span className="tag good">Đã ghi</span>}</div>
      {number && <div className="row"><input className="input grow num" inputMode="decimal" aria-label={`${item.label}, đơn vị ${item.unit}`} value={value} onChange={(e) => { setValue(e.target.value); if (!state) setState('ok'); }} /><span>{item.unit}</span></div>}
      <div className="seg" role="group" aria-label={item.label}>{(['ok', 'issue', 'na'] as const).map((s) => (
        <button key={s} type="button" className={s} aria-pressed={state === s} onClick={() => { setState(s); if (!number && s === 'ok') commit(s); }}>{{ ok: 'Đạt', issue: 'Cần xử lý', na: 'Không áp dụng' }[s]}</button>))}</div>
      {(state === 'issue' || state === 'na' || note) && <input className="input" placeholder="Ghi chú" aria-label={`Ghi chú ${item.label}`} value={note} onChange={(e) => setNote(e.target.value)} />}
      {error && <span className="note bad" role="alert">{error}</span>}
      {dirty && <button type="button" className="btn" onClick={() => commit(state)}>Lưu mục này</button>}
    </div>
  );
}

function TypeDialog({ id, onClose }: { id: string; onClose: () => void }) {
  const { store } = useStore();
  const [kind, setKind] = useState('symptom');
  const [text, setText, clear] = useDraft(`${id}:note`);
  return (
    <Dialog title="Nhập tay" onClose={onClose} foot={<button className="btn primary" disabled={!clean(text)} onClick={async () => { if (await saved(() => store.enqueue(id, 'note.add', { id: crypto.randomUUID(), workOrderId: id, kind, text: clean(text), manualEntry: true }))) { await clear(); onClose(); } }}>Lưu vào phiếu</button>}>
      <div className="dlg-body stack">
        <Field label="Loại ghi nhận"><select value={kind} onChange={(e) => setKind(e.target.value)}>{['symptom', 'errorCode', 'diagnosis', 'action', 'serial', 'note'].map((k) => <option key={k} value={k}>{NOTE[k]}</option>)}</select></Field>
        <Field label="Nội dung" hint="Nội dung đang gõ được giữ lại nếu ứng dụng đóng."><textarea rows={5} maxLength={4000} value={text} onChange={(e) => setText(e.target.value)} autoFocus /></Field>
      </div>
    </Dialog>
  );
}

function TextDialog({ title, draft, label, button, onClose, save, before, blocked: stop, danger }: { title: string; draft: string; label: string; button: string; onClose: () => void; save: (t: string) => Promise<boolean>; before?: React.ReactNode; blocked?: boolean; danger?: boolean }) {
  const [text, setText, clear] = useDraft(draft);
  return (
    <Dialog title={title} onClose={onClose} foot={<button className={`btn ${danger ? 'danger' : 'primary'}`} disabled={stop || !clean(text)} onClick={async () => { if (await save(clean(text)!)) { await clear(); onClose(); } }}>{button}</button>}>
      <div className="dlg-body stack">{before}<Field label={label}><textarea rows={5} maxLength={1000} value={text} onChange={(e) => setText(e.target.value)} autoFocus /></Field></div>
    </Dialog>
  );
}

function WaitDialog({ onClose, save }: { onClose: () => void; save: (kind: string, reason: string) => Promise<boolean> }) {
  const [kind, setKind] = useState('parts'); const [reason, setReason] = useState('');
  return (
    <Dialog title="Tạm chờ" onClose={onClose} foot={<button className="btn primary" disabled={!clean(reason)} onClick={async () => { if (await save(kind, clean(reason)!)) onClose(); }}>Lưu</button>}>
      <div className="dlg-body stack"><Field label="Đang chờ"><select value={kind} onChange={(e) => setKind(e.target.value)}><option value="parts">Vật tư</option><option value="approval">Duyệt chi phí</option></select></Field>
        <Field label="Lý do"><textarea maxLength={500} value={reason} onChange={(e) => setReason(e.target.value)} /></Field></div>
    </Dialog>
  );
}

function MaterialDialog({ id, onClose }: { id: string; onClose: () => void }) {
  const { store } = useStore();
  const list = useLiveQuery(async () => (await store.db.catalog())?.materials ?? [], [store]) ?? [];
  const [sku, setSku] = useState(''); const [n, setN] = useState('1'); const [name, setName] = useState(''); const [unit, setUnit] = useState('');
  const other = sku === '*'; const m = other ? { sku: 'NGOAI-DM', name: clean(name) ?? '', unit: clean(unit) ?? '' } : list.find((x) => x.sku === sku); const q = parseMeasure(n);
  return (
    <Dialog title="Thêm vật tư" onClose={onClose} foot={<button className="btn primary" disabled={!m?.name || !m.unit || !q || q <= 0} onClick={async () => { if (await saved(() => store.enqueue(id, 'material.use', { id: crypto.randomUUID(), workOrderId: id, sku: m!.sku, name: m!.name, unit: m!.unit, quantity: Number(decimal(q!)) }))) onClose(); }}>Lưu vật tư</button>}>
      <div className="dlg-body stack">
        <Field label="Vật tư"><select value={sku} onChange={(e) => setSku(e.target.value)}><option value="">Chọn vật tư</option>{list.map((x) => <option key={x.sku} value={x.sku}>{x.name} ({x.sku})</option>)}<option value="*">Vật tư ngoài danh mục</option></select></Field>
        {other && <><Field label="Tên vật tư"><input maxLength={240} value={name} onChange={(e) => setName(e.target.value)} /></Field><Field label="Đơn vị"><input maxLength={24} value={unit} onChange={(e) => setUnit(e.target.value)} /></Field></>}
        <Field label={`Số lượng${m?.unit ? ` (${m.unit})` : ''}`}><input inputMode="decimal" value={n} onChange={(e) => setN(e.target.value)} /></Field>
      </div>
    </Dialog>
  );
}

function DecideDialog({ order, quoteId, onClose }: { order: Order; quoteId: string; onClose: () => void }) {
  const { store } = useStore();
  const q = order.quotes.find((x) => x.id === quoteId)!;
  const [name, setName] = useState(''); const [evidence, setEvidence] = useState('');
  const go = async (decision: string) => { if (await saved(() => store.enqueue(order.id, 'quote.decide', { workOrderId: order.id, quoteId, decision, customerName: clean(name), evidence: clean(evidence) }))) onClose(); };
  return (
    <Dialog title={`Báo giá ${q.code} phiên bản ${q.versionNo}`} onClose={onClose} foot={<><button className="btn danger" disabled={!clean(name)} onClick={() => void go('reject')}>Khách từ chối</button><button className="btn primary" disabled={!clean(name)} onClick={() => void go('accept')}>Khách đồng ý</button></>}>
      <div className="dlg-body stack">
        <ul className="stack-s">{q.lines.map((l) => <li key={l.lineNo} className="row between"><span className="grow">{l.description}<br /><span className="small soft num">{qty(l.quantity)} {l.unit} × {money(l.unitPrice)}{l.discountPercent ? `, giảm ${qty(l.discountPercent)}%` : ''}</span></span><span className="num">{money(l.amount)}</span></li>)}</ul>
        <dl className="kv"><dt>Giảm giá</dt><dd className="num">{money(q.discountAmount)}</dd><dt>Thuế</dt><dd className="num">{money(q.taxAmount)}{q.taxPending ? ' (chưa gồm dòng chờ kế toán xác định)' : ''}</dd><dt>Tổng cộng</dt><dd className="num"><strong>{money(q.total)}</strong></dd></dl>
        {q.warrantyTerms && <p>Bảo hành: {q.warrantyTerms}</p>}
        <Field label="Người quyết định"><input maxLength={160} value={name} onChange={(e) => setName(e.target.value)} /></Field>
        <Field label="Cách khách xác nhận" hint="Ví dụ: đồng ý trực tiếp tại kho, có thủ kho chứng kiến."><input maxLength={1000} value={evidence} onChange={(e) => setEvidence(e.target.value)} /></Field>
      </div>
    </Dialog>
  );
}
