import type { OutboxItem } from './db';
import type { Attachment, ChecklistResult, Material, Observation, Order } from './types';

/** Trước khi có manualEntry, màn hình giữ phần đã sửa cũng tạo note.add cho ba trường này. */
export const legacyNote = (i: OutboxItem) => i.type === 'note.add' && i.payload.manualEntry !== true
  && ['symptom', 'serial', 'errorCode'].includes(String(i.payload.kind));

/** Chỉ nghi ngờ nguồn khi phiếu có lượt trích xuất từ âm thanh. Trên phiếu khác, ghi chú cũ chắc chắn là nhập tay. */
export const ambiguousNote = (i: OutboxItem, o: Order | undefined) => legacyNote(i) && (!o || o.runs.some((r) => r.audioAttachmentId));

/** Phiếu cũ thiếu liên kết giữa tệp và đồng ý. Khi đã rút, phải đợi bản mới
 * từ máy chủ trước khi hiển thị lại nguồn chưa xác định. */
export function unlinkedVoice(o: Order): Set<string> {
  const linked = new Set(o.attachments.filter((a) => a.kind === 'audio' && a.consentId).map((a) => a.id));
  return new Set(o.runs.flatMap((r) => r.audioAttachmentId && !linked.has(r.audioAttachmentId) ? [r.audioAttachmentId] : []));
}

/** Các lệnh làm tăng phiên bản của phiếu. */
export const TRANSITIONS = ['wo.start', 'wo.wait', 'wo.resume', 'wo.complete', 'wo.amend'];

/** Chồng một mục trong hàng đợi lên bản máy chủ. Bản máy chủ trong IndexedDB không bao giờ bị sửa tại chỗ. */
export function apply(o: Order, i: OutboxItem): Order {
  const p = i.payload as any;
  const next = TRANSITIONS.includes(i.type) ? { ...o, version: Math.max(o.version, i.baseVersion ?? 0) + 1 } : { ...o };
  switch (i.type) {
    case 'wo.start':
      return { ...next, status: 'InProgress', visits: [...o.visits, { id: p.visitId, startedAt: i.capturedAt, endedAt: null }] };
    case 'wo.wait':
      return { ...next, status: p.kind === 'parts' ? 'WaitingParts' : 'WaitingApproval', waitReason: p.reason };
    case 'wo.resume':
      return { ...next, status: 'InProgress', waitReason: null };
    case 'wo.complete':
      return { ...next, status: 'WorkCompleted', completionSummary: p.summary, completedAt: i.capturedAt, visits: o.visits.map((v) => (v.endedAt ? v : { ...v, endedAt: i.capturedAt })) };
    case 'wo.amend':
      return { ...next, status: 'InProgress', snapshots: o.snapshots.map((s) => ({ ...s, status: 'Superseded' as const })) };
    case 'note.add':
      if (ambiguousNote(i, o)) return o;
      return { ...next, notes: [...o.notes, { id: p.id, kind: p.kind, text: p.text, source: 'manual', localRecordedAt: i.capturedAt, receivedAt: null }] };
    case 'checklist.set': {
      const old = o.results.find((r) => r.itemKey === p.itemKey);
      const r: ChecklistResult = { itemKey: p.itemKey, state: p.state, value: p.value, note: p.note, version: Math.max(old?.version ?? 0, i.baseVersion ?? 0) + 1, recordedAt: i.capturedAt };
      return { ...next, results: [...o.results.filter((x) => x.itemKey !== p.itemKey), r] };
    }
    case 'material.use':
      return { ...next, materials: [...o.materials, { id: p.id, kind: 'use', reversalOfId: null, sku: p.sku, name: p.name, unit: p.unit, quantity: p.quantity, occurredAt: i.capturedAt }] };
    case 'material.return': {
      const src = o.materials.find((m) => m.id === p.reversalOfId);
      return src ? { ...next, materials: [...o.materials, { ...src, id: p.id, kind: 'return', reversalOfId: src.id, quantity: p.quantity, occurredAt: i.capturedAt }] } : next;
    }
    case 'safety.set':
      return { ...next, safetyStop: p.stop, safetyNote: p.note };
    case 'consent.record':
      return { ...next, consents: [...o.consents, { id: p.id, purpose: p.purpose, subjectName: p.subjectName, granted: p.granted, noticeVersion: p.noticeVersion, recordedAt: i.capturedAt, withdrawnAt: null }] };
    case 'consent.withdraw':
      return { ...next, consents: o.consents.map((c) => (c.id === p.consentId && !c.withdrawnAt ? { ...c, withdrawnAt: i.capturedAt } : c)) };
    case 'quote.decide':
      return { ...next, quotes: o.quotes.map((q) => (q.id === p.quoteId ? { ...q, status: p.decision === 'accept' ? 'Accepted' : 'Rejected', decidedByName: p.customerName, decidedAt: i.capturedAt } : q)) };
    case 'acceptance.record':
      return {
        ...next,
        snapshots: [...o.snapshots.map((s) => ({ ...s, status: 'Superseded' as const })), {
          id: p.snapshotId, versionNo: Math.max(0, ...o.snapshots.map((s) => s.versionNo)) + 1, status: 'PendingSync', sha256: p.contentHash, createdAt: i.capturedAt,
          confirmation: { decision: p.decision, signerName: p.signerName, signerRole: p.signerRole, reason: p.reason, method: p.method, signedAt: i.capturedAt, receivedAt: null },
        }],
      };
    case 'capture.submit':
      return { ...next, runs: [...o.runs, { id: p.runId, captureId: p.captureId, workOrderId: o.id, audioAttachmentId: p.audioAttachmentId, imageAttachmentId: p.imageAttachmentId, manualText: p.manualText, status: 'Local', provider: '', providerVersion: '', isFixture: false, transcript: null, ocrText: null, draft: null, warnings: [], createdAt: i.capturedAt }] };
    case 'extraction.review':
      return {
        ...next, runs: o.runs.map((r) => (r.id === p.runId ? { ...r, status: 'Reviewed' } : r)),
        notes: [...o.notes, ...(p.fields as { noteId: string; kind: string; value: string; suggestedFrom?: string }[]).map((f) => ({ id: f.noteId, kind: f.kind, text: f.value, source: f.suggestedFrom === 'none' ? 'manual' : 'ai-reviewed', localRecordedAt: i.capturedAt, receivedAt: null }))],
      };
    case 'media': {
      const a: Attachment = { id: p.id, kind: p.kind, mime: p.mime, size: p.size, sha256: p.sha256, caption: p.caption, inReport: p.inReport, consentId: p.consentId, status: 'Local', rejectReason: null, capturedAt: p.capturedAt };
      return { ...next, attachments: [...o.attachments.filter((x) => x.id !== a.id), a] };
    }
    default:
      return next;
  }
}

/** Mục cần xử lý và mọi mục phụ thuộc vào nó không được chồng lên, vì máy chủ chưa chấp nhận. */
export function blocked(items: OutboxItem[]): Set<string> {
  const out = new Set(items.filter((i) => i.status === 'attention').map((i) => i.id));
  for (const i of items) if (i.after.some((a) => out.has(a))) out.add(i.id);
  return out;
}

export function project(order: Order, items: OutboxItem[]): Order {
  const mine = items.filter((i) => i.workOrderId === order.id).sort((a, b) => a.seq! - b.seq!);
  const stop = blocked(mine);
  return hideWithdrawnVoice(mine.filter((i) => !stop.has(i.id)).reduce(apply, order));
}

/** Rút đồng ý có hiệu lực ngay trên máy: ẩn bản ghi, bản chép lời và gợi ý từ giọng nói, không chờ máy chủ xóa. Gợi ý từ nguồn khác được giữ. */
export function hideWithdrawnVoice(o: Order, archived = false, unavailable: ReadonlySet<string> = new Set()): Order {
  const withdrawn = new Set(o.consents.filter((c) => c.withdrawnAt).map((c) => c.id));
  const voice = new Set(o.attachments.filter((a) => a.kind === 'audio' && (archived || a.status === 'Purged' || (a.consentId && withdrawn.has(a.consentId)))).map((a) => a.id));
  if (o.consents.some((c) => c.purpose === 'audio' && c.withdrawnAt))
    for (const id of unlinkedVoice(o)) voice.add(id);
  for (const id of unavailable) voice.add(id);
  if (!archived && !voice.size) return o;
  return {
    ...o,
    // Phiếu bị gỡ chỉ còn dữ liệu cần để xử lý hàng đợi. Không suy đoán trạng thái đồng ý trên máy chủ.
    consents: archived ? o.consents.filter((c) => c.purpose !== 'audio' || c.withdrawnAt) : o.consents,
    attachments: o.attachments.map((a) => (voice.has(a.id) ? { ...a, status: 'Purged' as const } : a)),
    runs: o.runs.map((r) => {
      if (!r.audioAttachmentId || (!archived && !voice.has(r.audioAttachmentId))) return r;
      const keep = <T extends { source: Observation['source'] }>(x: T | null) => (x?.source.kind === 'transcript' ? null : x);
      const d = r.draft && {
        ...r.draft, symptom: keep(r.draft.symptom), assetSerial: keep(r.draft.assetSerial), errorCode: keep(r.draft.errorCode),
        suggestedMaterials: r.draft.suggestedMaterials.filter((m) => m.source.kind !== 'transcript'),
      };
      const draft = d && (d.symptom || d.assetSerial || d.errorCode || d.suggestedMaterials.length) ? d : null;
      // Nhật ký duyệt có thể chứa giá trị gợi ý cũ. Giá trị đã duyệt vẫn nằm trong notes.
      return { ...r, transcript: null, draft, review: null, status: !draft && r.status === 'NeedsReview' ? 'NeedsManual' as const : r.status };
    }),
  };
}

export function netMaterials(ms: Material[]) {
  const by = new Map<string, { sku: string; name: string; unit: string; quantity: number }>();
  for (const m of ms) {
    const k = JSON.stringify([m.sku, m.name, m.unit]);
    const row = by.get(k) ?? { sku: m.sku, name: m.name, unit: m.unit, quantity: 0 };
    row.quantity = Number((row.quantity + (m.kind === 'use' ? m.quantity : -m.quantity)).toFixed(4));
    by.set(k, row);
  }
  const c = (a: string, b: string) => (a < b ? -1 : a > b ? 1 : 0);
  return [...by.values()].filter((m) => m.quantity !== 0).sort((a, b) => c(a.sku, b.sku) || c(a.name, b.name) || c(a.unit, b.unit));
}
