import { useQuery } from '@tanstack/react-query';
import { useState } from 'react';
import { get } from '../lib/api';
import type { BillingRequest, Coverage, QuoteStatus } from '../lib/types';
import { Tag } from '../ui/kit';
import { BILL, COVER, money, QUOTE, stamp } from '../ui/labels';

export function QuotesPage({ open }: { open: (id: string) => void }) {
  const [status, setStatus] = useState('');
  const l = useQuery({ queryKey: ['orders', 'quotes', status], refetchInterval: 20_000, queryFn: () => get<{ id: string; code: string; versionNo: number; status: QuoteStatus; total: number; validUntil: string; workOrderId: string; workOrder: string; title: string }[]>('/quotes' + (status ? `?status=${status}` : '')) });
  return <>
    <div className="row between"><h1>Báo giá</h1><select className="input" style={{ width: 200 }} aria-label="Lọc trạng thái báo giá" value={status} onChange={(e) => setStatus(e.target.value)}><option value="">Đang hiệu lực</option>{Object.entries(QUOTE).map(([k, v]) => <option key={k} value={k}>{v[0]}</option>)}</select></div>
    {l.error && <p className="note bad" role="alert">{l.error.message}</p>}
    <div className="tablewrap"><table className="data"><thead><tr><th>Báo giá</th><th>Phiếu</th><th className="n">Tổng</th><th>Hiệu lực đến</th><th>Trạng thái</th></tr></thead><tbody>
      {l.data?.map((q) => <tr key={q.id} className="click" onClick={() => open(q.workOrderId)}><td><button className="link num">{q.code} v{q.versionNo}</button></td><td>{q.workOrder}<div className="small soft">{q.title}</div></td><td className="n">{money(q.total)}</td><td className="num">{q.validUntil.split('-').reverse().join('/')}</td><td><Tag v={QUOTE[q.status]} /></td></tr>)}
      {l.data?.length === 0 && <tr><td colSpan={5}>Chưa có báo giá. Mở một phiếu để lập báo giá.</td></tr>}</tbody></table></div></>;
}

export function BillingPage({ open }: { open: (id: string) => void }) {
  const l = useQuery({ queryKey: ['orders', 'billing'], refetchInterval: 20_000, queryFn: () => get<{ requests: { code: string; title: string; request: BillingRequest }[]; ready: { id: string; code: string; title: string; completedAt: string; completedReceivedAt: string; coverage: Coverage }[] }>('/billing') });
  return <>
    <h1>Kế toán</h1>
    <p className="note">Phần mềm chỉ chuyển dữ liệu cho kế toán, không cấp số hóa đơn. Thời điểm lập hóa đơn tính theo mốc nghiệp vụ, không theo ngày đồng bộ hay ngày khách ký (Điều 9 Nghị định 254/2026/NĐ-CP).</p>
    {l.error && <p className="note bad" role="alert">{l.error.message}</p>}
    <h2>Đã hoàn thành, chưa chuyển ({l.data?.ready.length ?? 0})</h2>
    <div className="tablewrap"><table className="data"><thead><tr><th>Phiếu</th><th>Hoàn thành</th><th>Tính phí</th></tr></thead><tbody>
      {l.data?.ready.map((r) => { const late = Date.parse(r.completedReceivedAt) - Date.parse(r.completedAt) > 86400_000; return <tr key={r.id} className="click" onClick={() => open(r.id)}><td><button className="link num">{r.code}</button><div>{r.title}</div></td><td className="num">{stamp(r.completedAt)}{late && <div><span className="tag wait">Đồng bộ muộn, nhận {stamp(r.completedReceivedAt)}</span></div>}</td><td>{COVER[r.coverage]}</td></tr>; })}
      {l.data?.ready.length === 0 && <tr><td colSpan={3}>Không còn phiếu nào chờ chuyển.</td></tr>}</tbody></table></div>
    <h2>Yêu cầu đã lập</h2>
    <div className="tablewrap"><table className="data"><thead><tr><th>Phiếu</th><th>Người mua</th><th className="n">Tổng</th><th>Hoàn thành</th><th>Khách xác nhận</th><th>Trạng thái</th></tr></thead><tbody>
      {l.data?.requests.map(({ code, title, request: b }) => <tr key={b.id} className="click" onClick={() => open(b.workOrderId)}><td><button className="link num">{code}</button><div>{title}</div></td><td>{b.payload.buyer.name}</td><td className="n">{b.payload.quote ? money(b.payload.quote.total) : 'Không tính phí'}</td><td className="num">{stamp(b.completedAt)}</td><td className="num">{b.acceptedAt ? stamp(b.acceptedAt) : 'Chưa có'}</td><td><Tag v={BILL[b.status]} /></td></tr>)}
      {l.data?.requests.length === 0 && <tr><td colSpan={6}>Chưa có yêu cầu nào.</td></tr>}</tbody></table></div></>;
}

export interface AuditRow { seq: number; action: string; workOrderId: string | null; detailJson: string | null; localRecordedAt: string | null; serverReceivedAt: string; user: string | null }
const ACT: Record<string, string> = {
  'workOrder.create': 'Tạo phiếu', 'workOrder.assign': 'Xếp lịch, giao việc', 'workOrder.start': 'Bắt đầu', 'workOrder.wait': 'Chuyển sang chờ', 'workOrder.resume': 'Tiếp tục', 'workOrder.complete': 'Hoàn thành', 'workOrder.amend': 'Mở để sửa', 'workOrder.cancel': 'Hủy phiếu', 'workOrder.close': 'Đóng phiếu', 'workOrder.reopen': 'Mở lại thành phiếu mới',
  'note.add': 'Ghi chú', 'checklist.set': 'Checklist', 'material.use': 'Dùng vật tư', 'material.return': 'Hoàn trả vật tư', 'safety.stop': 'Dừng an toàn', 'safety.clear': 'Gỡ dừng an toàn', 'consent.record': 'Ghi nhận đồng ý', 'consent.withdraw': 'Rút đồng ý', 'media.init': 'Đăng ký tệp', 'media.complete': 'Nhận tệp',
  'capture.submit': 'Gửi bản ghi', 'extraction.finish': 'Tạo gợi ý', 'extraction.review': 'Duyệt gợi ý', 'quote.create': 'Lập báo giá', 'quote.approve': 'Duyệt báo giá', 'quote.decide': 'Khách quyết định báo giá', 'acceptance.confirm': 'Khách xác nhận', 'acceptance.reject': 'Khách từ chối', 'payment.record': 'Ghi khoản thu',
  'billing.create': 'Lập yêu cầu kế toán', 'billing.review': 'Gửi kế toán duyệt', 'billing.approve': 'Kế toán duyệt', 'billing.submit': 'Gửi yêu cầu hóa đơn', 'billing.reconcile': 'Đối soát', 'billing.issue': 'Ghi hóa đơn đã đối soát', 'billing.cancel': 'Hủy yêu cầu', 'document.export': 'Xuất tài liệu', 'device.register': 'Đăng ký thiết bị', 'sync.rejected': 'Từ chối lệnh đồng bộ',
  'customer.create': 'Thêm khách hàng', 'site.create': 'Thêm địa điểm', 'asset.create': 'Thêm thiết bị',
};
const KEY: Record<string, string> = {
  code: 'mã', status: 'trạng thái', reason: 'lý do', before: 'trước', after: 'sau', scheduledStart: 'từ', scheduledEnd: 'đến', total: 'tổng', versionNo: 'phiên bản', version: 'phiên bản', kind: 'loại', size: 'dung lượng', sku: 'mã hàng', quantity: 'số lượng', state: 'kết quả', value: 'giá trị',
  note: 'ghi chú', format: 'định dạng', amount: 'số tiền', receivedAt: 'nhận lúc', completedAt: 'hoàn thành', provider: 'bộ xử lý', providerVersion: 'phiên bản xử lý', isFixture: 'dữ liệu mẫu', signerName: 'người ký', method: 'phương thức', purpose: 'mục đích', granted: 'đồng ý', itemKey: 'mục', type: 'lệnh',
  cancelReason: 'lý do', materialNote: 'đối soát vật tư', safetyNote: 'nội dung', waitReason: 'lý do', from: 'từ phiếu', simulated: 'mô phỏng', providerRef: 'mã đối soát', rejectReason: 'lý do từ chối', decidedByName: 'người quyết định', source: 'nguồn', fields: 'số trường', hasAudio: 'có âm thanh', hasImage: 'có ảnh', confirmed: 'đã nghiệm thu',
};
/** Trình bày chi tiết nhật ký dễ đọc; bỏ mã nội bộ và mã băm. */
function readable(v: unknown): string {
  if (typeof v === 'boolean') return v ? 'có' : 'không';
  if (typeof v === 'string') return /^\d{4}-\d\d-\d\dT/.test(v) ? stamp(v) : v;
  if (v === null || typeof v !== 'object') return String(v);
  if (Array.isArray(v)) return v.map(readable).join(', ');
  return Object.entries(v).filter(([k, x]) => x !== null && KEY[k] && !(typeof x === 'string' && /^[0-9a-f-]{36}$/.test(x))).map(([k, x]) => (typeof x === 'object' ? `${KEY[k]} (${readable(x)})` : `${KEY[k]}: ${readable(x)}`)).join('; ');
}

export function AuditTable({ rows, open }: { rows: AuditRow[]; open?: (id: string) => void }) {
  return <div className="tablewrap"><table className="data"><thead><tr><th>Máy chủ nhận</th><th>Người thực hiện</th><th>Việc</th><th>Chi tiết</th></tr></thead><tbody>
    {rows.map((r) => <tr key={r.seq}><td className="num">{stamp(r.serverReceivedAt)}{r.localRecordedAt && Date.parse(r.serverReceivedAt) - Date.parse(r.localRecordedAt) > 60_000 && <div className="small soft">Ghi trên máy {stamp(r.localRecordedAt)}</div>}</td><td>{r.user ?? 'Hệ thống'}</td><td>{open && r.workOrderId ? <button className="link" onClick={() => open(r.workOrderId!)}>{ACT[r.action] ?? r.action}</button> : ACT[r.action] ?? r.action}</td><td className="small soft" style={{ overflowWrap: 'anywhere', maxWidth: 420 }}>{r.detailJson && readable(JSON.parse(r.detailJson))}</td></tr>)}
    {rows.length === 0 && <tr><td colSpan={4}>Chưa có sự kiện.</td></tr>}</tbody></table></div>;
}
export function Audit({ open }: { open: (id: string) => void }) {
  const [before, setBefore] = useState<number | null>(null);
  const l = useQuery({ queryKey: ['audit', before], queryFn: () => get<AuditRow[]>('/audit' + (before ? `?before=${before}` : '')) });
  return <><h1>Nhật ký</h1>{l.error && <p className="note bad" role="alert">{l.error.message}</p>}{l.data && <AuditTable rows={l.data} open={open} />}
    <div className="row">{before && <button className="btn" onClick={() => setBefore(null)}>Mới nhất</button>}{l.data?.length === 200 && <button className="btn" onClick={() => setBefore(l.data!.at(-1)!.seq)}>Cũ hơn</button>}</div></>;
}
