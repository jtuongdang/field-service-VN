import type { BillingStatus, Coverage, QuoteStatus, ServiceKind, SnapshotStatus, WoStatus } from '../lib/types';

type Tone = '' | 'wait' | 'bad' | 'good' | 'go';
export const WO: Record<WoStatus, [string, Tone]> = {
  New: ['Mới', ''], Scheduled: ['Đã xếp lịch', ''], Assigned: ['Đã giao', 'go'], InProgress: ['Đang làm', 'go'], WaitingApproval: ['Chờ duyệt', 'wait'], WaitingParts: ['Chờ vật tư', 'wait'],
  WorkCompleted: ['Đã hoàn thành', 'good'], Closed: ['Đã đóng', ''], Canceled: ['Đã hủy', 'bad'],
};
export const QUOTE: Record<QuoteStatus, [string, Tone]> = { Draft: ['Nháp', 'wait'], Approved: ['Chờ khách', 'go'], Accepted: ['Khách đồng ý', 'good'], Rejected: ['Khách từ chối', 'bad'], Superseded: ['Đã thay thế', ''] };
export const SNAP: Record<SnapshotStatus, [string, Tone]> = { Draft: ['Nháp', ''], PendingSync: ['Đã ghi nhận trên máy, chờ đồng bộ', 'wait'], Confirmed: ['Đã đồng bộ và xác nhận', 'good'], Rejected: ['Khách từ chối', 'bad'], Superseded: ['Đã thay thế', ''] };
export const BILL: Record<BillingStatus, [string, Tone]> = {
  Draft: ['Nháp', ''], ReadyForReview: ['Chờ kế toán duyệt', 'wait'], Approved: ['Đã duyệt', 'go'], Submitted: ['Đã gửi', 'go'], Issued: ['Đã đối soát hóa đơn', 'good'], NeedsReconciliation: ['Cần đối soát', 'bad'], Failed: ['Gửi lỗi', 'bad'], Canceled: ['Đã hủy', ''],
};
export const SERVICE: Record<ServiceKind, string> = { Maintenance: 'Bảo trì', Repair: 'Sửa chữa', Installation: 'Lắp đặt' };
export const COVER: Record<Coverage, string> = { Billable: 'Tính phí', Warranty: 'Bảo hành', Contract: 'Theo hợp đồng' };
export const PRIORITY: Record<string, string> = { low: 'Thấp', normal: 'Thường', high: 'Cao', urgent: 'Khẩn' };
export const NOTE: Record<string, string> = { symptom: 'Triệu chứng', errorCode: 'Mã lỗi', diagnosis: 'Nhận định', action: 'Xử lý', serial: 'Serial', note: 'Ghi chú', safety: 'An toàn' };
export const CHECK: Record<string, string> = { ok: 'Đạt', issue: 'Cần xử lý', na: 'Không áp dụng' };
export const OP: Record<string, string> = {
  'wo.start': 'Bắt đầu công việc', 'wo.wait': 'Chuyển sang chờ', 'wo.resume': 'Tiếp tục công việc', 'wo.complete': 'Hoàn thành công việc', 'wo.amend': 'Mở lại để sửa', 'note.add': 'Ghi chú', 'checklist.set': 'Checklist',
  'material.use': 'Dùng vật tư', 'material.return': 'Hoàn trả vật tư', 'safety.set': 'Dừng an toàn', 'consent.record': 'Ghi nhận đồng ý', 'consent.withdraw': 'Rút đồng ý', 'quote.decide': 'Quyết định báo giá',
  'acceptance.record': 'Khách xác nhận', 'capture.submit': 'Gửi bản ghi để gợi ý', 'extraction.review': 'Duyệt gợi ý', media: 'Tệp đính kèm',
};

const VN = 'Asia/Ho_Chi_Minh';
const f = (o: Intl.DateTimeFormatOptions) => new Intl.DateTimeFormat('vi-VN', { timeZone: VN, ...o });
const hm = f({ hour: '2-digit', minute: '2-digit', hour12: false }), dm = f({ weekday: 'short', day: '2-digit', month: '2-digit' }), full = f({ hour: '2-digit', minute: '2-digit', day: '2-digit', month: '2-digit', year: 'numeric', hour12: false });
export const time = (t: string | number) => hm.format(new Date(t));
export const day = (t: string | number) => dm.format(new Date(t));
export const stamp = (t: string | number) => full.format(new Date(t));
export const window_ = (s: string | null, e: string | null) => (s && e ? `${time(s)}–${time(e)}` : 'Chưa xếp giờ');
/** Ngày dạng YYYY-MM-DD theo giờ Việt Nam. */
export const isoDay = (t: string | number | Date) => new Intl.DateTimeFormat('en-CA', { timeZone: VN }).format(new Date(t));
/** Việt Nam dùng UTC+7 quanh năm. */
export const fromLocal = (d: string, t: string) => new Date(`${d}T${t}:00+07:00`).toISOString();
export const addDays = (d: string, n: number) => isoDay(Date.parse(`${d}T12:00:00+07:00`) + n * 86400_000);
export const money = (n: number) => new Intl.NumberFormat('vi-VN', { maximumFractionDigits: 0 }).format(n) + ' đ';
export const qty = (n: number) => new Intl.NumberFormat('vi-VN', { maximumFractionDigits: 4 }).format(n);
export const bytes = (n: number) => (n < 1024 * 1024 ? `${Math.max(1, Math.round(n / 1024))} KB` : `${(n / 1024 / 1024).toFixed(1).replace('.', ',')} MB`);
