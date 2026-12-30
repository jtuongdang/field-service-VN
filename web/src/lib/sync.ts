import { liveQuery } from 'dexie';
import { ApiError, call, me, OfflineError, post } from './api';
import { sha256 } from './canonical';
import { dbName, FieldDb, type OutboxItem } from './db';
import { apply, blocked, hideWithdrawnVoice, legacyNote, project, TRANSITIONS, unlinkedVoice } from './project';
import type { Catalog, Identity, Order } from './types';

interface PushResult { opId: string; status: string; code: string | null; message: string | null; detail: unknown; original: string | null }
interface PullResult { cursor: string; hasMore?: boolean; catalog: Catalog | null; workOrders: Order[]; tombstones?: string[] }
interface FileMeta { kind: string; mime: string; caption: string | null; inReport: boolean; consentId: string | null }
export interface SyncState { phase: 'idle' | 'syncing' | 'offline' | 'login' | 'error'; message: string | null; lastAt: number | null }

interface ReviewField { kind: string; suggestedFrom?: string; noteId: string; value: string }
const independentField = (f: ReviewField) => f.suggestedFrom === 'none' || f.suggestedFrom === 'manual'
  || f.suggestedFrom === 'imageOcr' || (f.suggestedFrom == null && f.kind === 'note');
export const audioRejected = (i: OutboxItem) => i.error?.code === 'audio_unavailable'
  || (i.payload.kind === 'audio' && i.error?.code === 'consent_required');

/** Nội dung chưa tới máy chủ đã bị bỏ khỏi máy. Chỉ giữ số lượng và loại, không giữ nội dung. */
export interface Loss { reviews: number; notes: number; audio: number; kinds: string[] }
export interface Removal extends Loss { workOrderId: string; code: string | null }

const uid = () => crypto.randomUUID();
const BATCH = 40;
const BOOTSTRAP_VERSION = 6; // Làm sạch cả phiếu đã bị gỡ nhưng còn mục cần xử lý trên máy cũ.

/** Kho dữ liệu trên máy và bộ đồng bộ cho một tài khoản. */
export class FieldStore {
  readonly db: FieldDb;
  state: SyncState = { phase: 'idle', message: null, lastAt: null };
  private listeners = new Set<() => void>();
  private timer: ReturnType<typeof setTimeout> | undefined;
  private failures = 0;
  private running: Promise<void> | null = null;
  private again = false;
  private stopped = false;

  constructor(readonly who: Pick<Identity, 'tenantId' | 'userId'>) { this.db = new FieldDb(dbName(who.tenantId, who.userId)); }

  subscribe = (f: () => void) => { this.listeners.add(f); return () => { this.listeners.delete(f); }; };
  private set(s: Partial<SyncState>) { this.state = { ...this.state, ...s }; this.listeners.forEach((f) => f()); }
  /** Dành cho useSyncExternalStore. */
  snapshot = () => this.state;

  start() {
    const kick = () => { if (document.visibilityState === 'visible') void this.sync(); };
    window.addEventListener('online', kick); window.addEventListener('focus', kick); document.addEventListener('visibilitychange', kick);
    void this.db.get<number>('lastSync').then((t) => this.set({ lastAt: t ?? null }));
    void this.sync();
    return () => {
      this.stopped = true; clearTimeout(this.timer);
      window.removeEventListener('online', kick); window.removeEventListener('focus', kick); document.removeEventListener('visibilitychange', kick);
    };
  }

  // ---- Ghi trên máy ----

  async view(workOrderId: string): Promise<Order | null> {
    const [s, items] = await Promise.all([this.db.orders.get(workOrderId), this.db.outbox.where({ workOrderId }).toArray()]);
    return s ? project(s.order, items) : null;
  }

  /** Các mục phải tới máy chủ trước mục mới. */
  private static prior(items: OutboxItem[], type: string, payload: Record<string, unknown>): string[] {
    const open = items.filter((i) => i.status !== 'applied').sort((a, b) => a.seq! - b.seq!);
    if (type === 'consent.record') return [];
    if (type === 'consent.withdraw') return open.filter((i) => i.type === 'consent.record' && i.payload.id === payload.consentId).map((i) => i.id);
    if (['wo.complete', 'wo.amend', 'acceptance.record'].includes(type)) return open.map((i) => i.id);
    const need = new Set<string>();
    const gate = open.filter((i) => TRANSITIONS.includes(i.type)).at(-1);
    if (gate) need.add(gate.id);
    if (type === 'checklist.set') open.filter((i) => i.type === type && i.payload.itemKey === payload.itemKey).forEach((i) => need.add(i.id));
    for (const ref of ['audioAttachmentId', 'imageAttachmentId', 'consentId', 'reversalOfId', 'runId'])
      if (payload[ref]) open.filter((i) => i.payload.id === payload[ref] || i.payload.runId === payload[ref]).forEach((i) => need.add(i.id));
    return [...need];
  }

  private static baseFor(o: Order, type: string, payload: Record<string, unknown>): number | null {
    if (TRANSITIONS.includes(type)) return o.version;
    if (type === 'checklist.set') return o.results.find((r) => r.itemKey === payload.itemKey)?.version ?? 0;
    return null;
  }

  /** Ghi thay đổi và lệnh gửi trong cùng một giao dịch. Chỉ trả về khi dữ liệu đã nằm trên máy. */
  async enqueue(workOrderId: string, type: string, payload: Record<string, unknown>): Promise<string> {
    const id = await this.db.transaction('rw', this.db.orders, this.db.outbox, this.db.files, this.db.meta, async () => {
      const s = await this.db.orders.get(workOrderId);
      if (!s) throw new Error('Phiếu không có trên máy.');
      const items = await this.db.outbox.where({ workOrderId }).toArray();
      if (type === 'extraction.review' && !(payload.fields as ReviewField[]).every(independentField)) {
        // Hộp thoại ở một tab khác có thể chưa kịp cập nhật sau khi rút.
        const run = s.order.runs.find((r) => r.id === payload.runId);
        const audio = s.order.attachments.find((a) => a.id === run?.audioAttachmentId);
        if (s.revoked || !run || (run.audioAttachmentId && (!audio || audio.status === 'Purged')))
          throw new Error('Bản ghi không còn khả dụng. Hãy kiểm tra lại các trường.');
      }
      const op = await this.queueOp(s.order, items, type, payload);
      // Hộp xác nhận đã nêu số nội dung bị xóa nên không báo lại lần nữa.
      if (type === 'consent.withdraw') await this.cleanAudio(workOrderId, false, true);
      return op;
    });
    void this.sync();
    return id;
  }

  private async queueOp(order: Order, items: OutboxItem[], type: string, payload: Record<string, unknown>): Promise<string> {
    const id = uid();
    const op: OutboxItem = {
      id, kind: 'op', workOrderId: order.id, type, payload,
      baseVersion: FieldStore.baseFor(project(order, items), type, payload), capturedAt: new Date().toISOString(), after: FieldStore.prior(items, type, payload),
      status: 'pending', attempts: 0, appliedAt: null, error: null,
    };
    op.seq = await this.db.outbox.add(op);
    items.push(op);
    return id;
  }

  private async queueFile(workOrderId: string, items: OutboxItem[], data: ArrayBuffer, meta: FileMeta, hash: string): Promise<string> {
    const id = uid(), capturedAt = new Date().toISOString();
    const payload = { id, workOrderId, ...meta, size: data.byteLength, sha256: hash, capturedAt };
    await this.db.files.add({ id, workOrderId, mime: meta.mime, data, createdAt: Date.now() });
    const item: OutboxItem = {
      id, kind: 'media', workOrderId, type: 'media', payload, baseVersion: null, capturedAt, after: FieldStore.prior(items, 'media', payload),
      status: 'pending', attempts: 0, appliedAt: null, error: null,
    };
    item.seq = await this.db.outbox.add(item);
    items.push(item);
    return id;
  }

  async addFile(workOrderId: string, data: ArrayBuffer, meta: FileMeta): Promise<string> {
    const hash = await sha256(data);
    const id = await this.db.transaction('rw', this.db.files, this.db.outbox, async () => {
      const items = await this.db.outbox.where({ workOrderId }).toArray();
      return this.queueFile(workOrderId, items, data, meta, hash);
    });
    void this.sync();
    return id;
  }

  async recordAudio(workOrderId: string, data: ArrayBuffer, consent: { subjectName: string; noticeVersion: string; mime: string }) {
    const consentId = uid(), hash = await sha256(data);
    await this.db.transaction('rw', this.db.orders, this.db.files, this.db.outbox, async () => {
      const s = await this.db.orders.get(workOrderId);
      if (!s || s.revoked) throw new Error('Phiếu không còn được giao cho bạn.');
      const items = await this.db.outbox.where({ workOrderId }).toArray();
      await this.queueOp(s.order, items, 'consent.record', { id: consentId, workOrderId, purpose: 'audio', noticeVersion: consent.noticeVersion, subjectName: consent.subjectName, granted: true });
      const audio = await this.queueFile(workOrderId, items, data, { kind: 'audio', mime: consent.mime, caption: null, inReport: false, consentId }, hash);
      await this.queueOp(s.order, items, 'capture.submit', { captureId: uid(), runId: uid(), workOrderId, audioAttachmentId: audio, imageAttachmentId: null, manualText: null });
    });
    void this.sync();
  }

  /** Cùng giao dịch với lệnh rút, kết quả từ chối hoặc thay đổi phiếu.
   * Không cần chờ pull thành công để dọn dữ liệu đã biết là không còn được dùng.
   * Trả về phần chưa tới máy chủ bị bỏ, và lưu lại để báo trên giao diện trừ khi người dùng đã được hỏi. */
  private async cleanAudio(id: string, archived = false, told = false): Promise<Loss> {
    const { orders, outbox, files } = this.db;
    const stored = await orders.get(id);
    archived ||= !!stored?.revoked;
    const items = await outbox.where({ workOrderId: id }).toArray();
    const withdrawals = items.filter((i) => i.type === 'consent.withdraw');
    const consents = new Set(withdrawals.map((i) => i.payload.consentId));
    const order = stored?.order;
    for (const c of order?.consents ?? []) if (c.withdrawnAt) consents.add(c.id);

    const rejected = items.filter(audioRejected);
    const runs = new Set(rejected.filter((i) => i.type === 'extraction.review').map((i) => i.payload.runId));
    const audio = new Set<string>();
    if (order && (withdrawals.length || order.consents.some((c) => c.withdrawnAt && c.purpose === 'audio')))
      for (const key of unlinkedVoice(order)) audio.add(key);
    for (const r of order?.runs ?? []) if (r.audioAttachmentId && runs.has(r.id)) audio.add(r.audioAttachmentId);
    for (const a of order?.attachments ?? [])
      if (a.kind === 'audio' && (archived || a.status === 'Purged' || consents.has(a.consentId))) audio.add(a.id);
    for (const i of items)
      if (i.kind === 'media' && i.payload.kind === 'audio' && (archived || audioRejected(i) || consents.has(i.payload.consentId))) audio.add(i.id);
    for (const r of order?.runs ?? []) if (r.audioAttachmentId && audio.has(r.audioAttachmentId)) runs.add(r.id);

    // Phiếu bị gỡ có thể chỉ có mã phiếu, không có danh sách tệp hay đồng ý.
    if (archived) await files.where({ workOrderId: id }).filter((f) => f.mime.startsWith('audio/')).delete();
    await files.bulkDelete([...audio]);
    const removed = new Set(audio);
    for (const i of items) {
      const attachment = i.payload.audioAttachmentId;
      if (i.type === 'capture.submit' && typeof attachment === 'string' && (archived || audio.has(attachment))) {
        removed.add(i.id);
        runs.add(i.payload.runId);
      }
      if (archived && i.type === 'consent.record' && i.payload.purpose === 'audio' && !consents.has(i.payload.id)) removed.add(i.id);
    }

    const loss: Loss = { reviews: 0, notes: 0, audio: 0, kinds: [] };
    // Bản ghi do chính người dùng rút trên máy này là yêu cầu xóa, không phải mất dữ liệu.
    const requested = new Set(withdrawals.map((i) => i.payload.consentId));
    for (const i of items)
      if (removed.has(i.id) && i.kind === 'media' && i.status !== 'applied' && !requested.has(i.payload.consentId)) loss.audio++;

    // Không còn mã lượt hay nguồn trên note.add cũ. Chỉ loại trường mơ hồ nếu
    // phiếu có lượt dùng âm thanh đã thu hồi, hoặc máy chủ xác nhận rủi ro này.
    const affected = order ? order.runs.some((r) => r.audioAttachmentId && (archived || runs.has(r.id))) : archived;
    for (const i of items) {
      if (!legacyNote(i) || (!affected && i.error?.code !== 'legacy_voice_unverified')) continue;
      removed.add(i.id);
      if (i.status !== 'applied' && !order?.notes.some((n) => n.id === i.payload.id)) {
        loss.notes++;
        loss.kinds.push(String(i.payload.kind));
      }
    }

    const replacements = new Map<string, string>();
    for (const i of items) {
      if (i.type !== 'extraction.review' || (!archived && !runs.has(i.payload.runId))) continue;
      const run = order?.runs.find((r) => r.id === i.payload.runId);
      if (run && !run.audioAttachmentId && !audioRejected(i)) continue;
      const fields = i.payload.fields as ReviewField[];
      // Bản trước có thể đã báo xung đột giả sau khi mất phản hồi.
      // Chỉ giải phóng lệnh nếu từng ghi chú đã có đúng mã, loại và giá trị trên máy chủ.
      if (run?.status === 'Reviewed' && fields.length && fields.every((f) =>
        order?.notes.some((n) => n.id === f.noteId && n.kind === f.kind && n.text === f.value))) {
        removed.add(i.id);
        continue;
      }
      const safe = fields.filter((f) => {
        if (independentField(f)) return true;
        // Máy cũ chưa gửi nguồn, chỉ giữ trường có thể đối chiếu với dự thảo còn lại.
        if (f.suggestedFrom != null || !run?.draft) return false;
        const key = f.kind === 'serial' ? 'assetSerial' : f.kind;
        if (key !== 'assetSerial' && key !== 'errorCode' && key !== 'symptom') return false;
        const source = run.draft[key]?.source.kind;
        return source === 'imageOcr' || source === 'manual';
      });
      if (safe.length === fields.length && !audioRejected(i)) continue;
      if (i.status !== 'applied') {
        const dropped = safe.length === fields.length ? fields : fields.filter((f) => !safe.includes(f));
        loss.reviews += dropped.length;
        loss.kinds.push(...dropped.map((f) => f.kind));
      }
      if (!safe.length || safe.length === fields.length) {
        removed.add(i.id);
        continue;
      }
      // Mã lệnh cũ gắn với nội dung cũ trên máy chủ. Giữ mã ghi chú để không ghi trùng.
      const fresh = uid();
      replacements.set(i.id, fresh);
      i.id = fresh;
      i.payload = { ...i.payload, fields: safe };
      if (audioRejected(i) || i.status === 'sending') {
        i.status = 'pending';
        i.error = null;
        i.attempts = 0;
      }
    }
    if (!told) await this.reportLoss(id, order?.code ?? null, loss);
    await outbox.bulkDelete(items.filter((i) => removed.has(i.id)).map((i) => i.seq!));
    const remaining = items.filter((i) => !removed.has(i.id));
    for (const i of remaining) {
      i.after = i.after.filter((dep) => !removed.has(dep)).map((dep) => replacements.get(dep) ?? dep);
      if (i.type === 'consent.withdraw') i.after = FieldStore.prior(remaining, i.type, i.payload);
      if (i.type === 'consent.record' && consents.has(i.payload.id)) i.after = [];
    }
    await outbox.bulkPut(remaining);
    if (archived && !remaining.length) {
      await orders.delete(id);
      await files.where({ workOrderId: id }).delete();
    } else if (order) {
      // Chỉ áp việc rút vào bản lưu gốc, tránh chồng hai lần các thay đổi khác.
      const clean = hideWithdrawnVoice(project(order, withdrawals), archived, audio);
      await orders.put({ id, order: clean, revoked: archived ? 1 : 0 });
    }
    return loss;
  }

  /** Cộng dồn theo phiếu và giữ tới khi người dùng xác nhận đã đọc, kể cả khi phiếu đã rời khỏi máy. */
  private async reportLoss(workOrderId: string, code: string | null, loss: Loss) {
    if (!loss.reviews && !loss.notes && !loss.audio) return;
    const all = await this.removals();
    const old = all.find((r) => r.workOrderId === workOrderId);
    const next: Removal = {
      workOrderId, code: code ?? old?.code ?? null, reviews: loss.reviews + (old?.reviews ?? 0), notes: loss.notes + (old?.notes ?? 0),
      audio: loss.audio + (old?.audio ?? 0), kinds: [...new Set([...(old?.kinds ?? []), ...loss.kinds])],
    };
    await this.db.set('removals', [...all.filter((r) => r !== old), next]);
  }
  removals = async () => (await this.db.get<Removal[]>('removals')) ?? [];
  acknowledge(workOrderId: string) {
    return this.db.transaction('rw', this.db.meta, async () => this.db.set('removals', (await this.removals()).filter((r) => r.workOrderId !== workOrderId)));
  }

  /** Số nội dung sẽ mất nếu rút đồng ý lúc này. Chạy thử đúng bước dọn rồi hủy giao dịch, nên con số luôn khớp với việc xóa thật. */
  async withdrawalLoss(workOrderId: string, consentId: string): Promise<Loss> {
    const dryRun = new Error('Chỉ đếm, không ghi.');
    let loss: Loss = { reviews: 0, notes: 0, audio: 0, kinds: [] };
    try {
      await this.db.transaction('rw', this.db.orders, this.db.outbox, this.db.files, this.db.meta, async () => {
        const s = await this.db.orders.get(workOrderId);
        if (!s) return;
        await this.queueOp(s.order, await this.db.outbox.where({ workOrderId }).toArray(), 'consent.withdraw', { workOrderId, consentId });
        loss = await this.cleanAudio(workOrderId, false, true);
        throw dryRun; // Dexie hủy mọi thay đổi trong giao dịch khi có lỗi.
      });
    } catch (e) { if (e !== dryRun) throw e; }
    return loss;
  }

  private async repairQueuedWithdrawals() {
    const { files, outbox, orders } = this.db;
    return this.db.transaction('rw', files, outbox, orders, this.db.meta, async () => {
      const upgrade = await this.db.get('bootstrapVersion') !== BOOTSTRAP_VERSION;
      const pending = await outbox.filter((i) => i.type === 'consent.withdraw' || audioRejected(i) || legacyNote(i)).toArray();
      const ids = new Set(pending.map((i) => i.workOrderId));
      if (upgrade) {
        const stale = await orders.filter((s) => !!s.revoked || s.order.consents.some((c) => c.withdrawnAt)).primaryKeys();
        for (const id of stale) ids.add(id);
      }
      for (const id of ids) await this.cleanAudio(id);
      return {
        withdrawing: pending.some((i) => i.type === 'consent.withdraw'),
        legacy: pending.some((i) => legacyNote(i) && i.status !== 'applied' && i.status !== 'attention'),
      };
    });
  }

  // ---- Xử lý mục bị từ chối ----

  /** Bỏ thay đổi của mình, dùng bản máy chủ. Mục phụ thuộc được giữ và gửi tiếp. */
  async discard(id: string) {
    await this.db.transaction('rw', this.db.outbox, this.db.files, this.db.orders, async () => {
      const item = await this.db.outbox.where({ id }).first();
      if (!item) return;
      await this.db.outbox.delete(item.seq!);
      if (item.kind === 'media') await this.db.files.delete(item.id);
      await this.rebase(item.workOrderId, item.id, null);
      const s = await this.db.orders.get(item.workOrderId);
      if (s?.revoked && !(await this.db.outbox.where({ workOrderId: item.workOrderId }).count())) await this.db.orders.delete(item.workOrderId);
    });
    void this.sync();
  }

  /** Giữ bản của mình: tạo lệnh mới dựa trên phiên bản máy chủ hiện tại, mã lệnh mới. */
  async resend(id: string) {
    await this.db.transaction('rw', this.db.outbox, this.db.files, this.db.orders, async () => {
      const item = await this.db.outbox.where({ id }).first();
      if (!item || item.status !== 'attention' || audioRejected(item)) return;
      const fresh = item.kind === 'media' ? item.id : uid();
      const seen = (item.error?.detail as { serverVersion?: unknown } | null)?.serverVersion;
      await this.db.outbox.update(item.seq!, { id: fresh, status: 'pending', error: null, attempts: 0,
        acceptedVersion: typeof seen === 'number' ? seen : item.acceptedVersion });
      await this.rebase(item.workOrderId, item.id, fresh);
    });
    void this.sync();
  }

  /** Tính lại phiên bản gốc cho chuỗi lệnh chưa gửi sau khi một mục bị bỏ hoặc gửi lại. */
  private async rebase(workOrderId: string, oldId: string, newId: string | null) {
    const s = await this.db.orders.get(workOrderId);
    const items = (await this.db.outbox.where({ workOrderId }).toArray()).sort((a, b) => a.seq! - b.seq!);
    for (const i of items) if (i.after.includes(oldId)) i.after = newId ? i.after.map((a) => (a === oldId ? newId : a)) : i.after.filter((a) => a !== oldId);
    const stop = blocked(items);
    let o = s?.order ?? null;
    for (const i of items) {
      if (o && i.status === 'pending' && !stop.has(i.id)) {
        const base = FieldStore.baseFor(o, i.type, i.payload);
        // Áp phiên bản vừa báo trước khi tính phiên bản của từng lệnh tiếp theo.
        if (base !== null) i.baseVersion = Math.max(base, i.acceptedVersion ?? 0);
      }
      if (o && !stop.has(i.id)) o = apply(o, i);
      await this.db.outbox.put(i);
    }
  }

  // ---- Gửi và nhận ----

  sync(): Promise<void> {
    if (this.stopped) return Promise.resolve();
    if (this.running) { this.again = true; return this.running; }
    clearTimeout(this.timer);
    this.running = this.locked().finally(() => {
      this.running = null;
      if (this.again && !this.stopped) { this.again = false; void this.sync(); }
    });
    return this.running;
  }

  /** Khóa theo cơ sở dữ liệu để hai tab không cùng gửi một hàng đợi. */
  private locked(): Promise<void> {
    if (!navigator.locks) return this.round();
    return navigator.locks.request('sync-' + this.db.name, { ifAvailable: true }, (l) => {
      if (l) return this.round();
      // Tab khác đang đồng bộ; kiểm tra lại sau.
      this.timer = setTimeout(() => void this.sync(), 20_000);
      return undefined;
    }) as Promise<void>;
  }

  private async round() {
    this.set({ phase: 'syncing', message: null });
    try {
      const { withdrawing, legacy } = await this.repairQueuedWithdrawals();
      const m = await me();
      if (m.user.id !== this.who.userId || m.tenant.id !== this.who.tenantId) { this.set({ phase: 'login', message: 'Phiên hiện tại thuộc tài khoản khác. Dữ liệu chưa gửi vẫn được giữ.' }); return; }
      await this.ensureDevice();
      // Mục đang gửi dở trước khi tắt ứng dụng: gửi lại cùng mã, máy chủ sẽ nhận ra nếu đã xử lý.
      await this.db.outbox.where({ status: 'sending' }).modify({ status: 'pending' });
      // Bản cũ chưa lưu mã đồng ý của tệp đã tải. Lấy thông tin đó trước khi gửi lượt trích xuất còn chờ.
      // Khi nâng cấp, máy khác có thể đã rút lúc máy này mất mạng.
      // Không gửi nội dung từ phiên bản cũ trước khi xác minh lại các phiếu.
      if (legacy || (await this.db.get('bootstrapVersion') !== BOOTSTRAP_VERSION && await this.db.get('cursor'))) {
        if (withdrawing) await this.pushAll(true);
        await this.pullAll();
        await this.repairQueuedWithdrawals();
      }
      const retry = await this.pushAll();
      await this.pullAll();
      this.failures = retry ? this.failures + 1 : 0;
      const now = Date.now();
      await this.db.set('lastSync', now);
      this.set({ phase: 'idle', message: null, lastAt: now });
    } catch (e) {
      this.failures++;
      if (e instanceof OfflineError) this.set({ phase: 'offline', message: null });
      else if (e instanceof ApiError && e.code === 'unknown_device') { await this.db.meta.delete('deviceReady'); this.set({ phase: 'error', message: e.message }); }
      else if (e instanceof ApiError && e.status === 401) this.set({ phase: 'login', message: 'Cần đăng nhập lại để đồng bộ. Dữ liệu trên máy vẫn được giữ.' });
      else this.set({ phase: 'error', message: e instanceof Error ? e.message : 'Lỗi đồng bộ.' });
    }
    if (!this.stopped) this.timer = setTimeout(() => void this.sync(), this.delay());
  }

  private delay() {
    if (this.failures === 0) return 20_000;
    return Math.min(60_000, 1000 * 2 ** Math.min(this.failures, 6)) * (0.5 + Math.random() / 2);
  }

  private async ensureDevice() {
    let id = await this.db.get<string>('deviceId');
    if (!id) { id = uid(); await this.db.set('deviceId', id); }
    if (await this.db.get('deviceReady')) return;
    await post('/devices', { id, name: navigator.userAgent.slice(0, 100) });
    await this.db.set('deviceReady', true);
  }

  private async pushAll(withdrawalsOnly = false): Promise<boolean> {
    const deviceId = await this.db.get<string>('deviceId');
    let retry = false;
    const skip = new Set<string>();
    for (;;) {
      const all = (await this.db.outbox.orderBy('seq').toArray()).filter((i) => i.status !== 'applied');
      const stop = blocked(all);
      for (const i of all) if (i.after.some((a) => skip.has(a))) skip.add(i.id);
      let ready = all.filter((i) => i.status === 'pending' && !stop.has(i.id) && !skip.has(i.id));
      if (withdrawalsOnly) {
        const required = new Set(ready.filter((i) => i.type === 'consent.withdraw').flatMap((i) => i.after));
        ready = ready.filter((i) => i.type === 'consent.withdraw' || (i.type === 'consent.record' && required.has(i.id)));
      }
      // Tệp tiếp theo có thể mất vài phút. Gửi trước lệnh rút nếu máy chủ đã nhận đồng ý.
      const open = new Set(all.map((i) => i.id));
      const withdrawal = ready.findIndex((i) => i.type === 'consent.withdraw' && i.after.every((dep) => !open.has(dep)));
      if (withdrawal > 0) ready.unshift(...ready.splice(withdrawal, 1));
      const first = ready[0];
      if (!first) return retry;
      if (first.kind === 'media') {
        if (!(await this.sendFile(first))) { skip.add(first.id); retry = true; }
        continue;
      }
      const cut = ready.findIndex((i) => i.kind === 'media');
      const selected = ready.slice(0, Math.min(BATCH, cut < 0 ? ready.length : cut));
      const batch = await this.db.transaction('rw', this.db.outbox, async () => {
        const current = (await this.db.outbox.bulkGet(selected.map((i) => i.seq!))).filter((i): i is OutboxItem => i?.status === 'pending');
        await this.db.outbox.bulkPut(current.map((i) => ({ ...i, status: 'sending', attempts: i.attempts + 1 })));
        return current;
      });
      if (!batch.length) continue;
      const media = new Set(all.filter((i) => i.kind === 'media').map((i) => i.id));
      const { results } = await post<{ results: PushResult[] }>('/sync/push', {
        deviceId,
        ops: batch.map((i) => ({ opId: i.id, entityId: i.workOrderId, baseVersion: i.baseVersion, type: i.type, capturedAt: i.capturedAt, dependsOn: i.after.filter((a) => open.has(a) && !media.has(a)), payload: i.payload })),
      });
      await this.db.transaction('rw', this.db.outbox, this.db.files, this.db.orders, this.db.meta, async () => {
        const rejected = new Set<string>();
        for (const r of results) {
          const item = await this.db.outbox.where({ id: r.opId }).first();
          if (!item) continue;
          if (r.code === 'audio_unavailable' || r.code === 'legacy_voice_unverified') rejected.add(item.workOrderId);
          const status = r.status === 'duplicate' ? r.original! : r.status;
          if (status === 'applied') await this.db.outbox.update(item.seq!, { status: 'applied', appliedAt: Date.now(), error: null });
          else if (status === 'retryable' || r.code === 'dependency_failed') { await this.db.outbox.update(item.seq!, { status: 'pending' }); skip.add(item.id); retry ||= status === 'retryable'; }
          else await this.db.outbox.update(item.seq!, { status: 'attention', error: { status, code: r.code, message: r.message ?? 'Máy chủ từ chối lệnh.', detail: r.detail } });
        }
        for (const id of rejected) await this.cleanAudio(id);
      });
    }
  }

  /** Trả về false khi nên thử lại sau. Kiểm tra lại hàng đợi giữa các bước tải tệp để xử lý việc rút đồng ý. */
  private async sendFile(i: OutboxItem): Promise<boolean> {
    const file = await this.db.files.get(i.id);
    const fail = (code: string, message: string) => this.db.transaction('rw', this.db.outbox, this.db.files, this.db.orders, this.db.meta, async () => {
      const error = { status: 'invalid', code, message, detail: null };
      await this.db.outbox.update(i.seq!, { status: 'attention', error });
      if (audioRejected({ ...i, error })) await this.cleanAudio(i.workOrderId);
    });
    if (!file) { await fail('file_missing', 'Không còn tệp trên máy.'); return true; }
    if (!(await this.db.outbox.update(i.seq!, { status: 'sending', attempts: i.attempts + 1 }))) return true;
    // Theo dõi giao dịch rút đồng ý kể cả khi một tab khác đang giữ khóa đồng bộ.
    const upload = new AbortController();
    const watch = i.payload.kind === 'audio'
      ? liveQuery(() => this.db.outbox.get(i.seq!)).subscribe((item) => {
          if (!item) upload.abort();
        })
      : undefined;
    const signal = watch ? upload.signal : undefined;
    try {
      let r = await call<{ status: string; rejectReason: string | null }>('POST', '/media/init', i.payload, 30_000, signal);
      if (r.status === 'Pending') {
        if (!(await this.db.outbox.get(i.seq!))) return true;
        await call('PUT', `/media/${i.id}/content`, file.data, 120_000, signal);
        if (!(await this.db.outbox.get(i.seq!))) return true;
        r = await call('POST', `/media/${i.id}/complete`, {}, 30_000, signal);
      }
      if (r.status === 'Purged' && i.payload.kind === 'audio') await fail('audio_unavailable', 'Bản ghi đã bị xóa.');
      else if (r.status === 'Ready' || r.status === 'Purged') await this.db.outbox.update(i.seq!, { status: 'applied', appliedAt: Date.now(), error: null });
      else await fail('media_rejected', r.rejectReason ?? 'Máy chủ không nhận tệp này.');
      return true;
    } catch (e) {
      if (signal?.aborted) return true;
      if (!(e instanceof ApiError) || e.status === 401) { await this.db.outbox.update(i.seq!, { status: 'pending' }); throw e; }
      if (e.code === 'checksum' || e.status === 429 || e.status >= 500) { await this.db.outbox.update(i.seq!, { status: 'pending' }); return false; }
      await fail(e.code, e.message);
      return true;
    } finally {
      watch?.unsubscribe();
    }
  }

  private async pullAll() {
    const deviceId = await this.db.get<string>('deviceId');
    for (let more = true; more; ) {
      const version = await this.db.get<number>('bootstrapVersion');
      const cursor = version === BOOTSTRAP_VERSION ? await this.db.get<string>('cursor') : undefined;
      const from = Date.now();
      let r: PullResult;
      let full = !cursor;
      try {
        r = await call<PullResult>('GET', cursor ? `/sync/pull?deviceId=${deviceId}&cursor=${encodeURIComponent(cursor)}` : `/bootstrap?deviceId=${deviceId}`);
      } catch (e) {
        if (!(e instanceof ApiError) || e.status !== 410) throw e;
        full = true;
        r = await call<PullResult>('GET', `/bootstrap?deviceId=${deviceId}`);
      }
      more = !!r.hasMore;
      await this.receive(r, full, from);
    }
  }

  /** Áp thay đổi và con trỏ trong một giao dịch. Phiếu bị thu hồi mà còn dữ liệu chưa gửi thì giữ lại để người dùng quyết định,
   * trừ dữ liệu ghi âm: phần này bị xóa và được báo theo phiếu. */
  async receive(r: PullResult, full: boolean, requestedAt: number) {
    const { orders, outbox, files, meta } = this.db;
    await this.db.transaction('rw', orders, outbox, files, meta, async () => {
      const withdrawals = await outbox.filter((i) => i.type === 'consent.withdraw').toArray();
      const done = await outbox.filter((i) => i.status === 'applied' && i.appliedAt! <= requestedAt).toArray();
      await outbox.bulkDelete(done.map((i) => i.seq!));
      await files.bulkDelete(done.filter((i) => i.kind === 'media').map((i) => i.id));
      // Trang đầu có thể chưa chứa phiếu vừa rút. Lưu hiệu lực của lệnh trước khi bỏ nó khỏi hàng đợi.
      const incoming = new Set(r.workOrders.map((o) => o.id));
      for (const id of new Set(withdrawals.map((i) => i.workOrderId))) {
        if (incoming.has(id)) continue;
        const cached = await orders.get(id);
        if (cached) await orders.update(id, { order: project(cached.order, withdrawals) });
      }
      const updated = r.workOrders.map((o) => project(o, withdrawals));
      await orders.bulkPut(updated.map((order) => ({ id: order.id, order, revoked: 0 as const })));
      for (const order of updated) {
        if (order.consents.some((c) => c.withdrawnAt) || order.attachments.some((a) => a.kind === 'audio' && a.status === 'Purged'))
          await this.cleanAudio(order.id);
      }
      let gone = r.tombstones ?? [];
      if (full) gone = (await orders.toCollection().primaryKeys()).filter((id) => !incoming.has(id));
      for (const id of gone) await this.cleanAudio(id, true);
      if (r.catalog) await meta.put({ key: 'catalog', value: r.catalog });
      await meta.put({ key: 'cursor', value: r.cursor });
      if (full) await meta.put({ key: 'bootstrapVersion', value: BOOTSTRAP_VERSION });
    });
  }

  waiting = () => liveQuery(() => this.db.outbox.where('status').notEqual('applied').count());
  async destroy() { this.stopped = true; clearTimeout(this.timer); await this.db.delete(); }
}
