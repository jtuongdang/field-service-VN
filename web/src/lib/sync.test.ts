import 'fake-indexeddb/auto';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { call, OfflineError } from './api';
import { FieldStore } from './sync';
import { order } from './testdata';
import type { Order } from './types';

const who = { tenantId: 't1', userId: 'u1' };
const json = (b: unknown, status = 200) => new Response(JSON.stringify(b), { status, headers: { 'content-type': 'application/json' } });

/** Máy chủ giả: nhớ opId, tăng phiên bản, có thể làm rơi ACK. */
class FakeServer {
  order: Order = order(); seen = new Map<string, any>(); applied: string[] = []; online = true; dropAck = 0; rejectMedia = false; media = new Map<string, string>(); revoked = false; pushes: any[] = [];
  bootstrapOrders: Order[] = [];
  bootstrapUnavailable = false;
  fetch = async (url: string, init: RequestInit): Promise<Response> => {
    if (!this.online) throw new TypeError('offline');
    const path = url.replace('/api/v1', '');
    if (path === '/me') return json({ csrf: 'x', user: { id: 'u1', name: 'KT', role: 'Technician' }, tenant: { id: 't1', name: 'T' }, features: {} });
    if (path === '/devices') return json({});
    if (path === '/sync/push') {
      const { ops } = JSON.parse(init.body as string); this.pushes.push(ops);
      const results = ops.map((op: any) => this.one(op));
      if (this.dropAck > 0) { this.dropAck--; throw new TypeError('mất ACK'); }
      return json({ results });
    }
    if (path === '/media/init') {
      const p = JSON.parse(init.body as string);
      if (this.rejectMedia) return json({ code: 'too_large', title: 'Tệp quá lớn' }, 413);
      if (!this.media.has(p.id)) this.media.set(p.id, 'Pending');
      return json({ status: this.media.get(p.id), rejectReason: null });
    }
    if (path.endsWith('/content')) return new Response(null, { status: 204 });
    if (path.endsWith('/complete')) { this.media.set(path.split('/')[2]!, 'Ready'); return json({ status: 'Ready', rejectReason: null }); }
    if (path.startsWith('/bootstrap') && this.bootstrapUnavailable) return json({}, 503);
    if (path.startsWith('/bootstrap')) return json({ cursor: 'c1', catalog: { materials: [] }, workOrders: this.revoked ? [] : [this.order, ...this.bootstrapOrders] });
    if (path.startsWith('/sync/pull')) return json({ cursor: 'c2', hasMore: false, catalog: null, workOrders: this.revoked ? [] : [this.order], tombstones: this.revoked ? [this.order.id] : [] });
    throw new Error(path);
  };
  one(op: any) {
    const base = { opId: op.opId, code: null as string | null, message: null as string | null, detail: null as unknown, original: null as string | null };
    const old = this.seen.get(op.opId);
    if (old) return { ...old, status: 'duplicate', original: old.status };
    if (op.dependsOn.some((d: string) => this.seen.get(d)?.status !== 'applied')) return { ...base, status: this.seen.has(op.dependsOn[0]) ? 'conflict' : 'retryable', code: 'dependency_failed' };
    const done = (r: any) => { this.seen.set(op.opId, r); return r; };
    if (this.revoked) return done({ ...base, status: 'forbidden', code: 'forbidden', message: 'Không còn được giao' });
    if (op.type.startsWith('wo.')) {
      if (op.baseVersion !== this.order.version) return done({ ...base, status: 'conflict', code: 'version_conflict', message: 'Khác phiên bản', detail: { serverVersion: this.order.version } });
      this.order = { ...this.order, version: this.order.version + 1, status: op.type === 'wo.start' ? 'InProgress' : this.order.status };
    }
    if (op.type === 'note.add') this.order = { ...this.order, notes: [...this.order.notes, { id: op.payload.id, kind: 'note', text: op.payload.text, source: 'manual', localRecordedAt: op.capturedAt, receivedAt: op.capturedAt }] };
    this.applied.push(op.type);
    return done({ ...base, status: 'applied' });
  }
}

let server: FakeServer; let store: FieldStore;
const id = order().id;
const start = () => store.enqueue(id, 'wo.start', { workOrderId: id, visitId: crypto.randomUUID() });
const note = (text = 'rung nhẹ') => store.enqueue(id, 'note.add', { id: crypto.randomUUID(), workOrderId: id, kind: 'symptom', text, manualEntry: true });
const settle = async () => { for (let i = 0; i < 4; i++) await store.sync(); };
const box = async () => (await store.db.outbox.orderBy('seq').toArray());

beforeEach(async () => {
  server = new FakeServer();
  vi.stubGlobal('localStorage', { getItem: () => null, setItem: () => undefined, removeItem: () => undefined });
  vi.stubGlobal('navigator', { userAgent: 'test' });
  vi.stubGlobal('fetch', (u: string, i: RequestInit) => server.fetch(u, i));
  store = new FieldStore(who);
  await store.sync();
});
afterEach(async () => { await store.destroy(); vi.unstubAllGlobals(); });

describe('hàng đợi ngoại tuyến', () => {
  it('giữ dữ liệu qua lần mở lại rồi gửi đúng một lần khi có mạng', async () => {
    server.online = false;
    await start(); await note();
    const file = await store.addFile(id, new Uint8Array([1, 2, 3]).buffer, { kind: 'photo', mime: 'image/jpeg', caption: null, inReport: true, consentId: null });
    await store.sync();
    await vi.waitFor(() => expect(store.state.phase).toBe('offline'));
    store.db.close();
    store = new FieldStore(who); // mở lại ứng dụng
    const v = (await store.view(id))!;
    expect([v.status, v.version, v.notes[0]!.text, v.attachments[0]!.status]).toEqual(['InProgress', 3, 'rung nhẹ', 'Local']);
    expect(new Uint8Array((await store.db.files.get(file))!.data)).toEqual(new Uint8Array([1, 2, 3]));
    server.online = true;
    await settle();
    expect(server.applied).toEqual(['wo.start', 'note.add']);
    expect(await box()).toEqual([]);
    expect(await store.db.files.count()).toBe(0);
    expect((await store.view(id))!.notes).toHaveLength(1);
  });

  it('mất ACK rồi gửi lại cùng mã không tạo bản ghi thứ hai', async () => {
    server.dropAck = 1;
    server.online = false; await start(); await note(); server.online = true;
    await store.sync();
    await settle();
    expect(server.pushes.length).toBeGreaterThan(1);
    expect(server.pushes[0].map((o: any) => o.opId)).toEqual(server.pushes[1].map((o: any) => o.opId));
    expect(server.applied).toEqual(['wo.start', 'note.add']);
    expect(await box()).toEqual([]);
  });

  it('xung đột phiên bản dừng cả chuỗi, chọn gửi lại thì dựa trên bản máy chủ', async () => {
    server.online = false; const s = await start(); await note(); server.online = true;
    server.order = { ...server.order, version: 5, title: 'Điều phối đã đổi giờ' };
    await settle();
    let items = await box();
    expect(items.map((i) => i.status)).toEqual(['attention', 'pending']);
    expect(server.applied).toEqual([]);
    const v = (await store.view(id))!;
    expect([v.status, v.title]).toEqual(['Assigned', 'Điều phối đã đổi giờ']); // không ghi đè ngầm
    await store.resend(s); await settle();
    expect(server.applied).toEqual(['wo.start', 'note.add']);
    expect(server.pushes.at(-1)[0].baseVersion ?? server.pushes.at(-2)[0].baseVersion).toBe(5);
    items = await box(); expect(items).toEqual([]);
  });

  it('bỏ thay đổi của mình thì dùng bản máy chủ', async () => {
    server.online = false; const s = await start(); server.online = true;
    server.order = { ...server.order, version: 5 };
    await settle(); await store.discard(s);
    expect(await box()).toEqual([]); expect((await store.view(id))!.status).toBe('Assigned');
  });

  it('thu hồi phân công giữ dữ liệu chưa gửi, và xóa phiếu khi không còn gì chờ', async () => {
    server.online = false; const s = await start(); server.online = true; server.revoked = true;
    await settle();
    const kept = await store.db.orders.get(id);
    expect(kept?.revoked).toBe(1); expect((await box())[0]!.error!.status).toBe('forbidden');
    await store.discard(s);
    expect(await store.db.orders.get(id)).toBeUndefined();
  });

  it('tệp bị từ chối vẫn còn trên máy và không chặn ghi chú', async () => {
    server.rejectMedia = true;
    server.online = false; await start();
    const f = await store.addFile(id, new ArrayBuffer(8), { kind: 'photo', mime: 'image/jpeg', caption: null, inReport: true, consentId: null }); await note(); server.online = true;
    await settle();
    expect(server.applied).toEqual(['wo.start', 'note.add']);
    expect((await box()).map((i) => [i.kind, i.status])).toEqual([['media', 'attention']]);
    expect(await store.db.files.get(f)).toBeDefined();
  });

  it('hoàn thành phụ thuộc mọi mục trước đó', async () => {
    server.online = false; await start(); await note();
    await store.enqueue(id, 'wo.complete', { workOrderId: id, summary: 'Xong' });
    const items = await box();
    expect(items[2]!.after).toEqual([items[0]!.id, items[1]!.id]); expect(items[2]!.baseVersion).toBe(3);
  });

  it('hủy bản ghi và lượt trích xuất trong hàng đợi cũ chứa lệnh rút đồng ý', async () => {
    server.online = false;
    const startId = await start();
    await store.recordAudio(id, new ArrayBuffer(8), { mime: 'audio/wav', subjectName: 'KT', noticeVersion: 'v1' });
    await settle();
    const items = await box();
    const consent = items.find((i) => i.type === 'consent.record')!;
    const file = items.find((i) => i.kind === 'media')!;
    await store.db.outbox.update(consent.seq!, { after: [startId] });
    await store.db.outbox.update(file.seq!, { status: 'sending' });
    await store.db.outbox.add({
      id: crypto.randomUUID(), kind: 'op', workOrderId: id, type: 'consent.withdraw',
      payload: { workOrderId: id, consentId: consent.payload.id }, baseVersion: null,
      capturedAt: new Date().toISOString(), after: [startId, consent.id],
      status: 'pending', attempts: 0, appliedAt: null, error: null,
    });

    server.order = { ...server.order, version: 5 };
    server.online = true;
    await settle();
    expect(server.applied).toEqual(['consent.record', 'consent.withdraw']);
    expect(server.media.size).toBe(0);
    expect(await store.db.files.get(file.id)).toBeUndefined();
    expect((await box()).map((i) => [i.type, i.status])).toEqual([['wo.start', 'attention']]);
  });

  it('tải lại phiếu từng bị bỏ sót khi nâng cấp lần tải dữ liệu đầu tiên', async () => {
    server.online = false;
    await note('giữ ghi chú chờ gửi');
    await settle();
    expect(await store.db.get('cursor')).toBe('c1');
    await store.db.meta.delete('bootstrapVersion');
    const missing = order({ id: crypto.randomUUID(), title: 'Phiếu cũ chưa tải' });
    server.bootstrapOrders = [missing];
    server.online = true;
    await settle();

    expect((await store.view(missing.id))?.title).toBe(missing.title);
    expect((await store.view(id))?.notes[0]?.text).toBe('giữ ghi chú chờ gửi');
    expect(await box()).toEqual([]);
  });

  it('khi nâng cấp, hủy lượt trích xuất chờ gửi của tệp đã tải xong và đã rút đồng ý', async () => {
    const consentId = crypto.randomUUID(), audioId = crypto.randomUUID(), at = new Date().toISOString();
    const audio = {
      id: audioId, kind: 'audio', mime: 'audio/wav', size: 8, sha256: '', caption: null, inReport: false,
      status: 'Ready' as const, rejectReason: null, capturedAt: at,
    };
    server.order = order({
      consents: [{ id: consentId, purpose: 'audio', granted: true, subjectName: 'KT', noticeVersion: 'v1', recordedAt: at, withdrawnAt: null }],
      attachments: [{ ...audio, consentId }],
    });
    server.online = false;
    await store.db.orders.put({ id, order: { ...server.order, attachments: [audio] }, revoked: 0 });
    await store.db.meta.delete('bootstrapVersion');
    await store.enqueue(id, 'capture.submit', {
      captureId: crypto.randomUUID(), runId: crypto.randomUUID(), workOrderId: id, audioAttachmentId: audioId, imageAttachmentId: null, manualText: null,
    });
    await store.enqueue(id, 'consent.withdraw', { workOrderId: id, consentId });
    await settle();
    expect((await box()).map((i) => i.type)).toEqual(['capture.submit', 'consent.withdraw']);

    await store.db.set('bootstrapVersion', 2);
    server.bootstrapUnavailable = true;
    server.online = true;
    await settle();
    expect(server.applied).toEqual(['consent.withdraw']);
    expect(store.state.phase).toBe('offline');
    expect(await store.db.get('bootstrapVersion')).toBe(2);
    expect((await box()).find((i) => i.type === 'capture.submit')?.status).toBe('pending');
    server.bootstrapUnavailable = false;
    await settle();
    expect(server.applied).toEqual(['consent.withdraw']);
    expect(await box()).toEqual([]);
  });

  it('nâng cấp khi bootstrap lỗi chỉ gửi đồng ý và lệnh rút phụ thuộc, không tải tệp lên', async () => {
    server.online = false;
    await store.db.set('bootstrapVersion', 2);
    await start();
    await store.recordAudio(id, new ArrayBuffer(8), { mime: 'audio/wav', subjectName: 'KT', noticeVersion: 'v1' });
    const consentId = (await store.view(id))!.consents[0]!.id;
    await store.enqueue(id, 'consent.withdraw', { workOrderId: id, consentId });
    await settle();
    server.bootstrapUnavailable = true;
    server.online = true;
    await settle();
    expect(server.applied).toEqual(['consent.record', 'consent.withdraw']);
    expect(server.media.size).toBe(0);
    expect(await store.db.files.count()).toBe(0);
    server.bootstrapUnavailable = false;
    await settle();
    expect(server.applied).toEqual(['consent.record', 'consent.withdraw', 'wo.start']);
    expect(await box()).toEqual([]);
  });

  it('phiếu cũ đến muộn không khôi phục nguồn đã rút và không xóa bản ghi khác', async () => {
    server.online = false;
    const at = new Date().toISOString();
    const both = ['a', 'b'];
    const cached = order({
      consents: both.map((key) => ({ id: key, purpose: 'audio', subjectName: 'KT', granted: true, noticeVersion: 'v1', recordedAt: at, withdrawnAt: null })),
      attachments: both.map((key) => ({ id: key, kind: 'audio', mime: 'audio/wav', size: 8, sha256: '', caption: null, inReport: false,
        consentId: key, status: 'Ready', rejectReason: null, capturedAt: at })),
      runs: both.map((key) => ({ id: key, captureId: key, workOrderId: id, audioAttachmentId: key, imageAttachmentId: null, manualText: null,
        status: 'NeedsReview', provider: 'test', providerVersion: '1', isFixture: true, transcript: 'nội dung ' + key, ocrText: null, warnings: [], createdAt: at, draft: null })),
    });
    await store.db.orders.put({ id, order: cached, revoked: 0 });
    const review = (key: string) => store.enqueue(id, 'extraction.review', { workOrderId: id, runId: key,
      fields: [{ noteId: key, kind: 'symptom', value: 'nội dung ' + key, suggestedFrom: 'transcript' }] });
    await review('a');
    await review('b');
    await store.enqueue(id, 'consent.withdraw', { workOrderId: id, consentId: 'a' });
    await settle();
    await store.receive({ cursor: 'c3', workOrders: [cached], catalog: null }, false, Date.now());
    expect((await store.db.orders.get(id))!.order.runs.map((r) => r.transcript)).toEqual([null, 'nội dung b']);
    expect((await box()).map((i) => i.payload.runId ?? i.type)).toEqual(['b', 'consent.withdraw']);
    await expect(review('a')).rejects.toThrow('không còn khả dụng');
  });

  it('chặn ghi nhận cũ trước khi tải lại, giữ nhập tay mới và giải phóng phụ thuộc sau khi rút', async () => {
    server.online = false;
    const at = new Date().toISOString();
    const cached = order({
      consents: [{ id: 'c', purpose: 'audio', subjectName: 'KT', granted: true, noticeVersion: 'v1', recordedAt: at, withdrawnAt: null }],
      attachments: [{ id: 'a', kind: 'audio', mime: 'audio/wav', size: 8, sha256: '', caption: null, inReport: false, consentId: 'c', status: 'Ready', rejectReason: null, capturedAt: at }],
      runs: [{ id: 'r', captureId: 'k', workOrderId: id, audioAttachmentId: 'a', imageAttachmentId: null, manualText: null,
        status: 'Reviewed', provider: 'test', providerVersion: '1', isFixture: true, transcript: 'máy rung', ocrText: null, warnings: [], createdAt: at, draft: null }],
    });
    await store.db.orders.put({ id, order: cached, revoked: 0 });
    await store.db.set('bootstrapVersion', 5);
    const old = await store.enqueue(id, 'note.add', { id: 'old', workOrderId: id, kind: 'symptom', text: 'máy rung.' });
    await note('tự đo lại');
    await store.enqueue(id, 'wo.complete', { workOrderId: id, summary: 'Xong' });
    await settle();
    expect((await store.view(id))?.notes.map((n) => n.text)).toEqual(['tự đo lại']);
    server.order = { ...cached, consents: [{ ...cached.consents[0]!, withdrawnAt: at }] };
    server.online = true;
    server.bootstrapUnavailable = true;
    await settle();
    expect(server.pushes).toEqual([]);
    server.bootstrapUnavailable = false;
    await settle();
    expect(server.applied).toEqual(['note.add', 'wo.complete']);
    expect(server.pushes[0][0].payload.text).toBe('tự đo lại');
    expect(server.pushes[0][1].dependsOn).not.toContain(old);
    expect(JSON.stringify(server.pushes)).not.toContain('máy rung');
    expect(await box()).toEqual([]);
  });

  it.each(['tombstone', 'bootstrap', 'nâng cấp ngoại tuyến'])('dọn cả tệp lỗi và tệp mồ côi, không xóa ảnh và ghi chú (%s)', async (mode) => {
    server.online = false;
    await store.recordAudio(id, new ArrayBuffer(8), { mime: 'audio/wav', subjectName: 'KT', noticeVersion: 'v1' });
    const photo = await store.addFile(id, new ArrayBuffer(12), { kind: 'photo', mime: 'image/jpeg', caption: null, inReport: true, consentId: null });
    const text = await note('giữ ghi chú');
    await store.enqueue(id, 'wo.complete', { workOrderId: id, summary: 'Xong' });
    await settle();
    const audio = (await box()).find((i) => i.payload.kind === 'audio')!;
    await store.db.outbox.update(audio.seq!, { status: 'attention', error: { status: 'invalid', code: 'too_large', message: '413', detail: null } });
    await store.db.files.add({ id: 'orphan', workOrderId: id, mime: 'audio/webm', data: new ArrayBuffer(16), createdAt: Date.now() });
    if (mode === 'nâng cấp ngoại tuyến') {
      await store.db.orders.update(id, { revoked: 1 });
      await store.db.set('bootstrapVersion', 4);
      await settle();
    } else {
      await store.receive({ catalog: null, cursor: 'c3', workOrders: [], tombstones: mode === 'tombstone' ? [id] : [] }, mode === 'bootstrap', Date.now());
    }
    expect((await store.db.orders.get(id))?.revoked).toBe(1);
    expect(await store.db.files.toCollection().primaryKeys()).toEqual([photo]);
    const items = await box();
    expect(items.map((i) => i.type)).toEqual(['media', 'note.add', 'wo.complete']);
    expect(items[2]!.after).toEqual([photo, text]);
  });

  it('dọn lệnh bị từ chối từ bản cũ khi ngoại tuyến, giữ trường độc lập và nối lại lệnh phụ thuộc', async () => {
    server.online = false;
    const fields = [
      { kind: 'symptom', noteId: 'n1', value: 'giọng nói', suggestedFrom: 'transcript' },
      { kind: 'errorCode', noteId: 'n2', value: 'nguồn chưa rõ' },
      { kind: 'note', noteId: 'n3', value: 'tự ghi', suggestedFrom: 'none' },
      { kind: 'serial', noteId: 'n4', value: 'ABC', suggestedFrom: 'imageOcr' },
    ];
    await store.db.outbox.add({
      id: 'old', type: 'extraction.review', workOrderId: id, kind: 'op', status: 'attention', baseVersion: null,
      capturedAt: new Date().toISOString(), attempts: 1, after: [], appliedAt: null, payload: { workOrderId: id, runId: 'r', fields },
      error: { code: 'audio_unavailable', status: 'conflict', message: 'Không còn bản ghi', detail: null },
    });
    await store.enqueue(id, 'wo.complete', { workOrderId: id, summary: 'Xong' });
    await settle();
    const items = await box();
    expect(items[0]!.id).not.toBe('old');
    expect(items[0]).toMatchObject({ status: 'pending', error: null, payload: { fields: fields.slice(2) } });
    expect(items[1]!.after).toEqual([items[0]!.id]);
    server.online = true;
    await settle();
    expect(server.applied).toEqual(['extraction.review', 'wo.complete']);
    expect(server.pushes[0][0].payload.fields).toEqual(fields.slice(2));
  });

  it.each(['tải toàn bộ', 'nhiều trang', 'gỡ từ máy khác'])('gỡ phiếu còn ghi chú, dọn dữ liệu ghi âm trong IndexedDB (%s)', async (mode) => {
    const full = mode === 'tải toàn bộ';
    server.online = false;
    const at = new Date().toISOString();
    const source = { kind: 'transcript', evidenceId: 'a', excerpt: 'máy rung' };
    const cached = order({
      consents: [{ id: 'c', purpose: 'audio', subjectName: 'KT', granted: true, noticeVersion: 'v1', recordedAt: at, withdrawnAt: null }],
      attachments: [{ id: 'a', kind: 'audio', mime: 'audio/wav', size: 8, sha256: '', caption: null, inReport: false, consentId: 'c', status: 'Ready', rejectReason: null, capturedAt: at }],
      runs: [{ id: 'r', captureId: 'k', workOrderId: id, audioAttachmentId: 'a', imageAttachmentId: null, manualText: null,
        status: 'NeedsReview', provider: 'test', providerVersion: '1', isFixture: true, transcript: 'máy rung', ocrText: null, warnings: [], createdAt: at,
        draft: { schemaVersion: 1, symptom: { value: 'rung', source }, assetSerial: null, errorCode: null, suggestedMaterials: [], needsReview: true } }],
    });
    await store.db.orders.put({ id, order: cached, revoked: 0 });
    await note('giữ lại');
    if (mode !== 'gỡ từ máy khác') {
      const withdraw = await store.enqueue(id, 'consent.withdraw', { workOrderId: id, consentId: 'c' });
      await settle();
      await store.db.outbox.where({ id: withdraw }).modify({ status: 'applied', appliedAt: Date.now() });
    }
    if (mode === 'nhiều trang') {
      await store.receive({ cursor: 'intermediate', catalog: null, workOrders: [], hasMore: true }, false, Date.now());
      expect((await store.db.orders.get(id))?.order.runs[0]?.transcript).toBeNull();
    }
    await store.receive({ cursor: 'c2', catalog: null, workOrders: [], tombstones: full ? [] : [id] }, full, Date.now());
    const stored = await store.db.orders.get(id);
    expect(stored?.revoked).toBe(1);
    if (mode === 'gỡ từ máy khác') expect(stored?.order.consents).toEqual([]);
    else expect(stored?.order.consents[0]?.withdrawnAt).toBeTruthy();
    expect(stored?.order.runs[0]).toMatchObject({ transcript: null, draft: null });
    expect(JSON.stringify(stored)).not.toContain('máy rung');
    expect((await box()).map((i) => i.payload.text)).toEqual(['giữ lại']);
  });

  it('gửi lại phiên bản mới cho cả chuỗi khi chưa tải được phiếu sau xung đột', async () => {
    server.online = false;
    const first = await start();
    await store.enqueue(id, 'wo.wait', { workOrderId: id, kind: 'parts', reason: 'Thiếu vật tư' });
    await settle();
    server.order = { ...server.order, version: 5 };
    await store.db.outbox.where({ id: first }).modify({ status: 'attention', error: {
      status: 'conflict', code: 'version_conflict', message: 'x', detail: { serverVersion: 5, baseVersion: 2 },
    } });
    await store.resend(first);
    await store.discard(await note('bỏ ghi chú trước khi kết nối lại'));
    await store.enqueue(id, 'wo.resume', { workOrderId: id });
    expect((await box()).map((i) => i.baseVersion)).toEqual([5, 6, 7]);
    server.online = true;
    await settle();
    expect(server.applied).toEqual(['wo.start', 'wo.wait', 'wo.resume']);
    expect(await box()).toEqual([]);
  });

  it('giữ bản của mình khi chưa kịp tải bản mới vẫn gửi theo phiên bản máy chủ vừa báo', async () => {
    server.online = false;
    await store.enqueue(id, 'checklist.set', { workOrderId: id, itemKey: 'dong-dien', state: 'ok', value: '15.5', note: null });
    const [item] = await box();
    expect(item!.baseVersion).toBe(0);
    await store.enqueue(id, 'checklist.set', { workOrderId: id, itemKey: 'dong-dien', state: 'ok', value: '16', note: null });
    await store.db.outbox.update(item!.seq!, { status: 'attention', error: { status: 'conflict', code: 'version_conflict', message: 'x', detail: { serverVersion: 1, baseVersion: 0, server: {} } } });
    await store.resend(item!.id);
    const [again] = await box();
    expect(again!.id).not.toBe(item!.id);
    expect(again!.baseVersion).toBe(1);
    expect((await box())[1]!.baseVersion).toBe(2);
  });

  const voiceOrder = () => {
    const at = new Date().toISOString(), source = { kind: 'transcript', evidenceId: 'a', excerpt: 'x' };
    return order({
      status: 'InProgress',
      consents: [{ id: 'c', purpose: 'audio', subjectName: 'KT', granted: true, noticeVersion: 'v1', recordedAt: at, withdrawnAt: null }],
      attachments: [{ id: 'a', kind: 'audio', mime: 'audio/wav', size: 8, sha256: '', caption: null, inReport: false, consentId: 'c', status: 'Ready', rejectReason: null, capturedAt: at }],
      runs: [{ id: 'r', captureId: 'k', workOrderId: id, audioAttachmentId: 'a', imageAttachmentId: null, manualText: null, status: 'NeedsReview', provider: 't', providerVersion: '1', isFixture: true,
        transcript: 'máy rung', ocrText: null, warnings: [], createdAt: at,
        draft: { schemaVersion: 1, symptom: { value: 'rung', source }, assetSerial: null, errorCode: { value: 'E3', source }, suggestedMaterials: [], needsReview: true } }],
    });
  };
  const approve = () => store.enqueue(id, 'extraction.review', { workOrderId: id, runId: 'r', fields: [
    { noteId: 'n1', kind: 'symptom', value: 'rung', suggestedFrom: 'transcript' }, { noteId: 'n2', kind: 'errorCode', value: 'E3', suggestedFrom: 'transcript' },
    { noteId: 'n3', kind: 'note', value: 'tự ghi', suggestedFrom: 'none' }] });

  it('đếm trước ghi chú sẽ mất khi rút đồng ý mà không thay đổi dữ liệu, rồi xóa đúng số đó', async () => {
    server.online = false;
    await store.db.orders.put({ id, order: voiceOrder(), revoked: 0 });
    expect(await store.withdrawalLoss(id, 'c')).toEqual({ reviews: 0, notes: 0, audio: 0, kinds: [] });
    await approve();
    await settle();
    const before = [await box(), await store.db.orders.toArray(), await store.db.meta.toArray()];
    expect(await store.withdrawalLoss(id, 'c')).toEqual({ reviews: 2, notes: 0, audio: 0, kinds: ['symptom', 'errorCode'] });
    expect([await box(), await store.db.orders.toArray(), await store.db.meta.toArray()]).toEqual(before);
    await store.enqueue(id, 'consent.withdraw', { workOrderId: id, consentId: 'c' });
    expect((await store.view(id))!.notes.map((n) => n.text)).toEqual(['tự ghi']);
    // Người dùng đã được hỏi trước khi rút nên không báo lại.
    expect(await store.removals()).toEqual([]);
  });

  it('báo theo phiếu khi máy khác rút đồng ý làm mất ghi chú chưa gửi, cộng dồn và giữ tới khi xác nhận', async () => {
    server.online = false;
    const cached = voiceOrder();
    await store.db.orders.put({ id, order: cached, revoked: 0 });
    await approve();
    const gone = { ...cached, consents: [{ ...cached.consents[0]!, withdrawnAt: new Date().toISOString() }] };
    await store.receive({ cursor: 'c3', catalog: null, workOrders: [gone] }, false, Date.now());
    const first = { workOrderId: id, code: cached.code, reviews: 2, notes: 0, audio: 0, kinds: ['symptom', 'errorCode'] };
    expect(await store.removals()).toEqual([first]);
    await store.receive({ cursor: 'c4', catalog: null, workOrders: [gone] }, false, Date.now());
    expect(await store.removals()).toEqual([first]);
    await store.recordAudio(id, new ArrayBuffer(8), { mime: 'audio/wav', subjectName: 'KT', noticeVersion: 'v1' });
    await store.receive({ cursor: 'c5', catalog: null, workOrders: [], tombstones: [id] }, false, Date.now());
    expect(await store.removals()).toEqual([{ ...first, audio: 1 }]);
    await store.acknowledge(id);
    expect(await store.removals()).toEqual([]);
  });

  it('báo bản ghi chưa gửi bị xóa kể cả khi phiếu đã rời khỏi máy', async () => {
    server.online = false;
    await store.recordAudio(id, new ArrayBuffer(8), { mime: 'audio/wav', subjectName: 'KT', noticeVersion: 'v1' });
    await store.receive({ cursor: 'c3', catalog: null, workOrders: [], tombstones: [id] }, false, Date.now());
    expect(await store.db.orders.get(id)).toBeUndefined();
    expect(await store.db.files.count()).toBe(0);
    expect(await store.removals()).toEqual([{ workOrderId: id, code: order().code, reviews: 0, notes: 0, audio: 1, kinds: [] }]);
  });

  it('trình duyệt chưa có AbortSignal.any vẫn gửi được bản ghi âm và các mục phía sau', async () => {
    const any = Object.getOwnPropertyDescriptor(AbortSignal, 'any')!;
    Object.defineProperty(AbortSignal, 'any', { ...any, value: undefined });
    try {
      await start();
      await store.recordAudio(id, new ArrayBuffer(8), { mime: 'audio/wav', subjectName: 'KT', noticeVersion: 'v1' });
      await note('ghi chú sau bản ghi');
      await settle();
      expect([...server.media.values()]).toEqual(['Ready']);
      expect(server.applied).toEqual(['wo.start', 'consent.record', 'capture.submit', 'note.add']);
      expect(await box()).toEqual([]);
    } finally { Object.defineProperty(AbortSignal, 'any', any); }
  });
});

describe('giới hạn thời gian và hủy yêu cầu', () => {
  const hang = () => vi.stubGlobal('fetch', (_: string, i: RequestInit) => new Promise((_ok, no) => {
    if (i.signal!.aborted) no(i.signal!.reason);
    i.signal!.addEventListener('abort', () => no(i.signal!.reason));
  }));
  it('nơi gọi hủy, đã hủy từ trước, hoặc hết giờ đều dừng yêu cầu', async () => {
    hang();
    const stop = new AbortController();
    const running = call('PUT', '/x', undefined, 60_000, stop.signal);
    stop.abort();
    await expect(running).rejects.toBeInstanceOf(OfflineError);
    await expect(call('PUT', '/x', undefined, 60_000, stop.signal)).rejects.toBeInstanceOf(OfflineError);
    await expect(call('PUT', '/x', undefined, 20, new AbortController().signal)).rejects.toBeInstanceOf(OfflineError);
  });
});
