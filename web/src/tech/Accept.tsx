import { useEffect, useRef, useState } from 'react';
import { acceptanceContent, acceptanceHash } from '../lib/acceptance';
import { clean } from '../lib/canonical';
import type { Order } from '../lib/types';
import { Dialog, Field, useBusy } from '../ui/kit';
import { CHECK, money, stamp } from '../ui/labels';
import { saved, useStore } from './store';

const STATEMENT = 'Tôi đã xem nội dung trên và xác nhận dịch vụ đã thực hiện như ghi nhận.';

/** Nét ký lưu dạng đoạn thẳng trong khung 1000×400 nên không phụ thuộc cỡ màn hình. */
function Pad({ onChange }: { onChange: (path: string) => void }) {
  const ref = useRef<HTMLCanvasElement>(null);
  const strokes = useRef<[number, number][][]>([]);
  const draw = () => {
    const c = ref.current!, g = c.getContext('2d')!;
    g.clearRect(0, 0, c.width, c.height); g.lineWidth = 7; g.lineCap = 'round'; g.lineJoin = 'round'; g.strokeStyle = '#000';
    for (const s of strokes.current) { g.beginPath(); s.forEach(([x, y], i) => (i ? g.lineTo(x, y) : g.moveTo(x, y))); if (s.length === 1) g.lineTo(s[0]![0] + 1, s[0]![1]); g.stroke(); }
  };
  const at = (e: React.PointerEvent): [number, number] => {
    const r = ref.current!.getBoundingClientRect(); const k = (v: number, m: number) => Math.min(m, Math.max(0, Math.round(v)));
    return [k(((e.clientX - r.left) / r.width) * 1000, 1000), k(((e.clientY - r.top) / r.height) * 400, 400)];
  };
  const emit = () => onChange(strokes.current.filter((s) => s.length > 1).map((s) => s.map(([x, y], i) => `${i ? 'L' : 'M'}${x} ${y}`).join(' ')).join(' '));
  return (
    <div className="stack-s">
      <canvas ref={ref} className="sign" width={1000} height={400} aria-label="Khung ký tên"
        onPointerDown={(e) => { e.currentTarget.setPointerCapture(e.pointerId); strokes.current.push([at(e)]); draw(); }}
        onPointerMove={(e) => { if (!e.currentTarget.hasPointerCapture(e.pointerId)) return; const s = strokes.current.at(-1)!, p = at(e), q = s.at(-1)!; if (Math.hypot(p[0] - q[0], p[1] - q[1]) >= 4 && strokes.current.reduce((n, x) => n + x.length, 0) < 5000) { s.push(p); draw(); } }}
        onPointerUp={emit} onPointerCancel={emit} />
      <button type="button" className="btn" style={{ justifySelf: 'start' }} onClick={() => { strokes.current = []; draw(); onChange(''); }}>Xóa nét ký</button>
    </div>
  );
}

export function AcceptDialog({ order, onClose }: { order: Order; onClose: () => void }) {
  const { store } = useStore();
  const [reservations, setReservations] = useState('');
  const [seen, setSeen] = useState(false);
  const [name, setName] = useState(''); const [role, setRole] = useState(''); const [reason, setReason] = useState('');
  const [drawn, setDrawn] = useState(true); const [path, setPath] = useState(''); const [busy, run] = useBusy();
  const c = acceptanceContent(order, reservations) as any;
  const first = useRef<HTMLHeadingElement>(null);
  useEffect(() => { if (seen) first.current?.scrollIntoView(); }, [seen]);
  const save = (decision: 'accept' | 'reject') => run(async () => {
    // Băm đúng nội dung khách vừa xem, dựng lại từ dữ liệu trên máy tại thời điểm ký.
    const contentHash = await acceptanceHash(order, reservations);
    const ok = await saved(() => store.enqueue(order.id, 'acceptance.record', {
      confirmationId: crypto.randomUUID(), snapshotId: crypto.randomUUID(), workOrderId: order.id, contentHash, reservations: clean(reservations), decision, signerName: clean(name), signerRole: clean(role), statement: STATEMENT,
      reason: clean(reason), method: drawn ? 'drawn-on-technician-device' : 'verbal-witnessed', signaturePath: decision === 'accept' && drawn ? path : null,
    }), 'Đã ghi nhận trên máy. Sẽ xác nhận sau khi đồng bộ.');
    if (ok) onClose();
  });
  const who = !!clean(name) && !!clean(role);
  return (
    <Dialog title="Biên bản hoàn thành và xác nhận dịch vụ" onClose={onClose} large foot={!seen ? <button className="btn primary" onClick={() => setSeen(true)}>Khách đã xem, tới phần xác nhận</button> : <>
      <button className="btn" onClick={() => setSeen(false)}>Xem lại nội dung</button>
      <button className="btn danger" disabled={busy || !who || !clean(reason)} onClick={() => void save('reject')}>Khách từ chối</button>
      <button className="btn primary" disabled={busy || !who || (drawn ? !path : !clean(reason))} onClick={() => void save('accept')}>Khách xác nhận</button></>}>
      <div className="dlg-body stack">
        {!seen ? <>
          <p className="note">Đưa máy cho khách xem nội dung dưới đây. Đây là đúng bản sẽ được ghi nhận khi khách xác nhận.</p>
          <dl className="kv">
            <dt>Phiếu</dt><dd>{c.workOrder.code}</dd><dt>Khách hàng</dt><dd>{c.customer.name}</dd><dt>Địa điểm</dt><dd>{c.customer.site}, {c.customer.address}</dd>
            {c.asset && <><dt>Thiết bị</dt><dd>{[c.asset.code, c.asset.name, c.asset.model, c.asset.serial].filter(Boolean).join(', ')}</dd></>}
            <dt>Người thực hiện</dt><dd>{c.technician}</dd><dt>Bắt đầu</dt><dd className="num">{c.startedAt && stamp(c.startedAt)}</dd><dt>Hoàn thành</dt><dd className="num">{stamp(c.completedAt)}</dd>
            {c.quote && <><dt>Báo giá</dt><dd>{c.quote.code} phiên bản {c.quote.version}, {money(Number(c.quote.total))}</dd></>}
          </dl>
          <h3>{c.workOrder.title}</h3><p style={{ whiteSpace: 'pre-wrap' }}>{c.summary}</p>
          <div className="tablewrap"><table className="data"><thead><tr><th>Hạng mục</th><th>Kết quả</th><th>Ghi chú</th></tr></thead><tbody>{c.checklist.map((i: any) => <tr key={i.key}><td>{i.label}</td><td>{CHECK[i.state]}{i.value ? `, ${i.value.replace('.', ',')} ${i.unit ?? ''}` : ''}</td><td>{i.note}</td></tr>)}</tbody></table></div>
          {c.materials.length > 0 && <div className="tablewrap"><table className="data"><thead><tr><th>Vật tư đã dùng</th><th className="n">Số lượng</th></tr></thead><tbody>{c.materials.map((m: any) => <tr key={m.sku + m.name}><td>{m.name} ({m.sku})</td><td className="n">{m.quantity.replace('.', ',')} {m.unit}</td></tr>)}</tbody></table></div>}
          {c.photos.length > 0 && <p>Kèm {c.photos.length} ảnh trong phụ lục.</p>}
          <Field label="Ý kiến hoặc bảo lưu của khách" hint="Để trống nếu không có."><textarea maxLength={2000} value={reservations} onChange={(e) => setReservations(e.target.value)} /></Field>
        </> : <>
          <h3 ref={first}>Khách xác nhận</h3>
          <div className="two"><Field label="Họ tên"><input maxLength={160} value={name} onChange={(e) => setName(e.target.value)} autoFocus /></Field><Field label="Vai trò"><input maxLength={160} value={role} placeholder="Ví dụ: quản lý kho" onChange={(e) => setRole(e.target.value)} /></Field></div>
          <p>{STATEMENT}</p>
          <label className="check"><input type="checkbox" checked={!drawn} onChange={(e) => setDrawn(!e.target.checked)} /><span>Khách không ký được trên màn hình, xác nhận bằng lời có người chứng kiến</span></label>
          {drawn && <Pad onChange={setPath} />}
          <Field label={drawn ? 'Lý do, nếu khách từ chối' : 'Lý do không ký và tên người chứng kiến'}><textarea maxLength={1000} value={reason} onChange={(e) => setReason(e.target.value)} /></Field>
          <p className="small soft">Nét ký là bằng chứng xác nhận dịch vụ giữa hai bên. Đây không phải chữ ký số.</p>
        </>}
      </div>
    </Dialog>
  );
}
