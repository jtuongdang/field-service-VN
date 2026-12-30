import { expect, test, type Browser, type Page, type Route } from '@playwright/test';
import { assigned, login, openJob, photo, sql, started, sync } from './helpers';

async function selectAudio(t: Page) {
  await t.getByRole('button', { name: 'Nói', exact: true }).click();
  const dialog = t.getByRole('dialog', { name: 'Ghi âm' });
  await dialog.getByRole('checkbox').check();
  const wav = Buffer.alloc(44 + 16000);
  wav.write('RIFF', 0);
  wav.writeUInt32LE(wav.length - 8, 4);
  wav.write('WAVEfmt ', 8);
  wav.writeUInt32LE(16, 16);
  wav.writeUInt16LE(1, 20);
  wav.writeUInt16LE(1, 22);
  wav.writeUInt32LE(8000, 24);
  wav.writeUInt32LE(16000, 28);
  wav.writeUInt16LE(2, 32);
  wav.writeUInt16LE(16, 34);
  wav.write('data', 36);
  wav.writeUInt32LE(wav.length - 44, 40);
  await dialog.locator('input[type=file]').setInputFiles({ name: 'im-lang.wav', mimeType: 'audio/wav', buffer: wav });
  return dialog;
}

test('đóng hộp thoại trước khi nhận quyền micro dừng mọi track và không bắt đầu thu', async ({ browser }) => {
  const office = (await login(browser, 'dieu.phoi')).page;
  const title = 'Quyền micro đến muộn';
  await assigned(office, title);
  const { page } = await login(browser, 'ky.thuat1', true);
  await openJob(page, title);
  await started(page);
  // Dùng luồng im lặng, không xin quyền truy cập micro thật.
  const mic = await page.evaluateHandle(() => {
    const context = new AudioContext();
    const stream = context.createMediaStreamDestination().stream;
    let grant!: () => void;
    navigator.mediaDevices.getUserMedia = () => new Promise<MediaStream>((resolve) => { grant = () => resolve(stream); });
    let starts = 0;
    const start = MediaRecorder.prototype.start;
    MediaRecorder.prototype.start = function (...args) { starts++; start.apply(this, args); };
    return { grant: () => grant(), state: () => ({ starts, tracks: stream.getTracks().map((t) => t.readyState) }), close: () => context.close() };
  });
  await page.getByRole('button', { name: 'Nói', exact: true }).click();
  const dialog = page.getByRole('dialog');
  await dialog.getByRole('checkbox').check();
  await dialog.getByText('Bắt đầu ghi').click();
  await expect(dialog.getByText(/Đang chờ quyền/)).toBeVisible();
  await dialog.getByText('Đóng').click();
  await expect(dialog).toHaveCount(0);
  await mic.evaluate((m) => m.grant());
  await expect.poll(() => mic.evaluate((m) => m.state())).toEqual({ starts: 0, tracks: ['ended'] });
  await mic.evaluate((m) => m.close());
});

test('bỏ chọn đồng ý trước khi lưu xóa bản nghe thử và không tạo đồng ý', async ({ browser }) => {
  const o = (await login(browser, 'dieu.phoi')).page;
  const title = 'Bỏ chọn đồng ý ghi âm';
  const { id } = await assigned(o, title);
  const { page: t } = await login(browser, 'ky.thuat1', true);
  await openJob(t, title);
  await started(t);
  const dialog = await selectAudio(t);
  const save = dialog.getByRole('button', { name: 'Lưu bản ghi' });
  await expect(save).toBeEnabled();
  await dialog.getByRole('checkbox').uncheck();
  await expect(save).toBeDisabled();
  await expect(dialog.getByText('Nghe lại trước khi lưu')).toHaveCount(0);
  await dialog.getByRole('checkbox').check();
  await expect(save).toBeDisabled();
  await dialog.getByRole('button', { name: 'Đóng' }).click();
  await sync(t);
  expect(sql(`select count(*) from consents where work_order_id='${id}'`)).toBe('0');
  expect(sql(`select count(*) from attachments where work_order_id='${id}'`)).toBe('0');
});

test('rút đồng ý ngoại tuyến rồi mở lại không tải âm thanh hoặc tạo lượt trích xuất', async ({ browser }) => {
  const o = (await login(browser, 'dieu.phoi')).page;
  const title = 'Rút đồng ý ghi âm ngoại tuyến';
  const { id } = await assigned(o, title);
  const { page: t, ctx } = await login(browser, 'ky.thuat1', true);
  await openJob(t, title);
  await t.evaluate(() => navigator.serviceWorker.ready);
  await ctx.setOffline(true);
  await started(t);
  await selectAudio(t);
  await t.getByRole('button', { name: 'Lưu bản ghi' }).click();
  await expect(t.getByText('bản ghi đang chờ xử lý')).toBeVisible();
  t.once('dialog', (d) => void d.accept());
  await t.getByRole('button', { name: 'Rút đồng ý' }).click();
  await expect(t.getByText('bản ghi sẽ bị xóa')).toBeVisible();
  await expect(t.getByText('bản ghi đang chờ xử lý')).toHaveCount(0);
  await photo(t);
  await t.reload();
  await expect(t.getByText('bản ghi sẽ bị xóa')).toBeVisible();
  await ctx.setOffline(false);
  await sync(t);

  expect(sql(`select count(*) from consents where work_order_id='${id}' and withdrawn_at is not null`)).toBe('1');
  expect(sql(`select kind from attachments where work_order_id='${id}'`)).toBe('nameplate');
  expect(sql(`select count(*) from capture_bundles where work_order_id='${id}' and audio_attachment_id is not null`)).toBe('0');
});

test('rút đồng ý hủy PUT đang chờ và máy chủ từ chối dữ liệu đến muộn', async ({ browser }) => {
  const office = (await login(browser, 'dieu.phoi')).page;
  const title = 'Rút đồng ý trong lúc tải';
  const { id } = await assigned(office, title);
  const { page, ctx } = await login(browser, 'ky.thuat1', true);
  await openJob(page, title);
  await started(page);
  await page.evaluate(() => {
    const original = window.fetch;
    window.fetch = (input, init) => {
      if (init?.method === 'PUT' && String(input).endsWith('/content')) {
        init.signal?.addEventListener('abort', () => { document.body.dataset.uploadAborted = 'yes'; });
      }
      return original(input, init);
    };
  });
  let hold!: (route: Route) => void;
  const upload = new Promise<Route>((resolve) => { hold = resolve; });
  await ctx.route('**/api/v1/media/*/content', hold, { times: 1 });
  const sequence: string[] = [];
  page.on('request', (request) => {
    if (request.url().endsWith('/media/init')) sequence.push(request.postDataJSON().kind);
    if (request.url().endsWith('/sync/push') && request.postDataJSON().ops.some((op: { type: string }) => op.type === 'consent.withdraw')) {
      sequence.push('withdraw');
    }
  });
  await selectAudio(page);
  await page.getByRole('button', { name: 'Lưu bản ghi' }).click();
  const route = await upload;
  try {
    await photo(page);
    page.once('dialog', (dialog) => void dialog.accept());
    await page.getByRole('button', { name: 'Rút đồng ý' }).click();
    await expect(page.locator('body')).toHaveAttribute('data-upload-aborted', 'yes', { timeout: 3000 });
    await expect.poll(() => sql(`select count(*) from consents where work_order_id='${id}' and withdrawn_at is not null`)).toBe('1');
    // Mô phỏng phần dữ liệu đã rời trình duyệt trước khi yêu cầu bị hủy.
    const late = await route.fetch();
    expect(late.status()).toBe(409);
    expect((await late.json()).code).toBe('audio_unavailable');
  } finally {
    await route.abort();
  }
  await sync(page);
  expect(sequence).toEqual(['audio', 'withdraw', 'nameplate']);
  expect(sql(`select kind from attachments where work_order_id='${id}' and status='Ready'`)).toBe('nameplate');
  expect(sql(`select count(*) from capture_bundles where work_order_id='${id}' and audio_attachment_id is not null`)).toBe('0');
});

/** Ghi âm rồi chờ máy chủ tạo gợi ý từ dữ liệu mẫu. */
async function suggested(t: Page) {
  await selectAudio(t);
  await t.getByRole('button', { name: 'Lưu bản ghi' }).click();
  const card = t.getByRole('button', { name: /Có gợi ý cần duyệt/ });
  await expect(async () => { await t.evaluate(() => window.dispatchEvent(new Event('online'))); await expect(card).toBeVisible({ timeout: 1500 }); }).toPass({ timeout: 25_000 });
  return card;
}

test('rút đồng ý khi mất mạng ẩn ngay bản chép lời và gợi ý đang chờ duyệt', async ({ browser }) => {
  const o = (await login(browser, 'dieu.phoi')).page;
  const title = 'Rút đồng ý khi còn gợi ý';
  const { id } = await assigned(o, title);
  const { page: t, ctx } = await login(browser, 'ky.thuat1', true);
  await openJob(t, title);
  await started(t);
  const card = await suggested(t);
  await ctx.setOffline(true);
  t.once('dialog', (d) => void d.accept());
  await t.getByRole('button', { name: 'Rút đồng ý' }).click();
  await expect(card).toHaveCount(0);
  const saved = JSON.parse((await localData(t, id)).snapshot);
  expect(saved.order.runs[0]).toMatchObject({ transcript: null, draft: null });
  expect(saved.order.consents[0].withdrawnAt).toBeTruthy();
  await t.getByRole('button', { name: /Bản ghi cần nhập tay/ }).click();
  const dialog = t.getByRole('dialog', { name: 'Duyệt gợi ý' });
  await expect(dialog.getByLabel('Triệu chứng')).toHaveValue('');
  await expect(dialog.getByText(/Trích:/)).toHaveCount(0);
  await dialog.getByRole('tab', { name: 'Nguồn' }).click();
  await expect(dialog.getByText('Không có nguồn để xem lại.')).toBeVisible();
  await dialog.getByRole('tab', { name: 'Các trường' }).click();
  await dialog.getByLabel('Triệu chứng').fill('Tự kiểm tra thấy rung');
  await dialog.getByRole('checkbox').check();
  await dialog.getByRole('button', { name: 'Lưu vào phiếu' }).click();
  await ctx.setOffline(false);
  await sync(t);
  expect(sql(`select source || '|' || text from field_evidence where work_order_id='${id}'`)).toBe('manual|Tự kiểm tra thấy rung');
});

test('máy khác rút đồng ý thì bỏ cả phần sửa gợi ý giọng nói, giữ ghi chú riêng và yêu cầu đối chiếu lại', async ({ browser }) => {
  const office = (await login(browser, 'dieu.phoi')).page;
  const title = 'Rút đồng ý khi đang sửa';
  const { id } = await assigned(office, title);
  const { page: a } = await login(browser, 'ky.thuat1', true);
  await openJob(a, title);
  await started(a);
  const card = await suggested(a);
  const { page: b } = await login(browser, 'ky.thuat1', true);
  await openJob(b, title);
  await card.click();
  const dialog = a.getByRole('dialog');
  const symptom = dialog.getByLabel('Triệu chứng');
  await expect(symptom).not.toHaveValue('');
  await symptom.fill((await symptom.inputValue()) + '.');
  await dialog.getByLabel('Ghi chú thêm').fill('Đã kiểm tra tại chỗ');
  await dialog.getByRole('checkbox').check();
  b.once('dialog', (d) => void d.accept());
  await b.getByRole('button', { name: 'Rút đồng ý' }).click();
  await expect(b.getByText('bản ghi sẽ bị xóa')).toBeVisible();
  await sync(b);
  await expect(async () => {
    await a.evaluate(() => window.dispatchEvent(new Event('online')));
    await expect(symptom).toHaveValue('', { timeout: 1500 });
  }).toPass({ timeout: 15_000 });
  await expect(dialog.getByRole('checkbox')).not.toBeChecked();
  await expect(dialog.getByLabel('Ghi chú thêm')).toHaveValue('Đã kiểm tra tại chỗ');
  await dialog.getByRole('checkbox').check();
  await dialog.getByRole('button', { name: 'Lưu vào phiếu' }).click();
  await expect(dialog).toHaveCount(0);
  await sync(a);
  expect(sql(`select source || '|' || text from field_evidence where work_order_id='${id}'`)).toBe('manual|Đã kiểm tra tại chỗ');
});

test('gợi ý được duyệt ở máy khác thì phần đang gõ vẫn còn và lưu được', async ({ browser }) => {
  const o = (await login(browser, 'dieu.phoi')).page;
  const title = 'Duyệt gợi ý trên hai máy';
  const { id } = await assigned(o, title);
  const { page: a } = await login(browser, 'ky.thuat1', true);
  await openJob(a, title);
  await started(a);
  const card = await suggested(a);
  const { page: b } = await login(browser, 'ky.thuat1', true);
  await openJob(b, title);
  await b.getByRole('button', { name: /Có gợi ý cần duyệt/ }).click();
  const dialog = b.getByRole('dialog', { name: 'Duyệt gợi ý' });
  await dialog.getByLabel('Ghi chú thêm').fill('Đệm chân máy đã mòn');

  await card.click();
  await a.getByRole('checkbox').check();
  await a.getByRole('button', { name: 'Lưu vào phiếu' }).click();
  await sync(a);

  await expect(async () => { await b.evaluate(() => window.dispatchEvent(new Event('online'))); await expect(dialog.getByText('vừa được duyệt ở máy khác')).toBeVisible({ timeout: 1500 }); }).toPass({ timeout: 20_000 });
  await expect(dialog.getByLabel('Ghi chú thêm')).toHaveValue('Đệm chân máy đã mòn');
  await dialog.getByRole('button', { name: 'Lưu phần đã gõ thành ghi nhận' }).click();
  await expect(b.getByRole('dialog')).toHaveCount(0);
  await sync(b);
  expect(sql(`select source from field_evidence where work_order_id='${id}' and text='Đệm chân máy đã mòn'`)).toBe('manual');
  expect(sql(`select count(*) from field_evidence where work_order_id='${id}' and source='ai-reviewed'`)).toBe('2');
});

async function job(browser: Browser, title: string) {
  const office = (await login(browser, 'dieu.phoi')).page;
  const { id } = await assigned(office, title);
  const { page, ctx } = await login(browser, 'ky.thuat1', true);
  await openJob(page, title);
  await started(page);
  return { page, ctx, id };
}

async function withdrawOnOtherDevice(page: Page, id: string) {
  page.once('dialog', (d) => void d.accept());
  await page.getByRole('button', { name: 'Rút đồng ý' }).click();
  await expect(page.getByText('bản ghi sẽ bị xóa')).toBeVisible();
  await sync(page);
  expect(sql(`select withdrawn_at is not null from consents where work_order_id='${id}'`)).toBe('t');
}

// Đọc dữ liệu thật trên máy, kể cả những mục giao diện đã ẩn.
function localData(page: Page, id: string) {
  return page.evaluate(async (orderId) => {
    const name = (await indexedDB.databases()).find((d) => d.name?.startsWith('fsvn-'))!.name!;
    function read<T>(request: IDBRequest<T>) {
      return new Promise<T>((resolve, reject) => {
        request.onsuccess = () => resolve(request.result);
        request.onerror = () => reject(request.error);
      });
    }
    const db = await read(indexedDB.open(name));
    const tx = db.transaction(['orders', 'outbox', 'files']);
    const [order, items, files] = await Promise.all([
      read(tx.objectStore('orders').get(orderId)),
      read(tx.objectStore('outbox').index('workOrderId').getAll(orderId)),
      read(tx.objectStore('files').index('workOrderId').getAll(orderId)),
    ]);
    db.close();
    return { snapshot: JSON.stringify(order ?? null), queue: items.map((i) => i.type), bytes: files.map((f) => f.data.byteLength) };
  }, id);
}

for (const skew of [-30_000, 0]) test(`từ chối gợi ý sau khi máy khác rút, dọn cả khi pull lỗi (lệch ${skew} ms)`, async ({ browser }) => {
  const title = 'Duyệt ngoại tuyến sau khi rút ' + skew;
  const { page: a, ctx, id } = await job(browser, title);
  const card = await suggested(a);
  const { page: b } = await login(browser, 'ky.thuat1', true);
  await openJob(b, title);
  await card.click();
  await ctx.setOffline(true);
  const dialog = a.getByRole('dialog');
  const symptom = await dialog.getByLabel('Triệu chứng').inputValue();
  expect(symptom).toBeTruthy();
  await withdrawOnOtherDevice(b, id);
  if (skew) await a.clock.setFixedTime(new Date(Date.now() + skew));
  await dialog.getByRole('checkbox').check();
  await dialog.getByRole('button', { name: 'Lưu vào phiếu' }).click();
  await expect(dialog).toHaveCount(0);
  expect((await localData(a, id)).queue).toContain('extraction.review');
  await ctx.route('**/api/v1/sync/pull**', (r) => r.fulfill({ status: 503, json: {} }));
  const pushed = a.waitForResponse('**/api/v1/sync/push');
  await ctx.setOffline(false);
  await a.evaluate(() => window.dispatchEvent(new Event('online')));
  expect((await (await pushed).json()).results).toContainEqual(expect.objectContaining({ code: 'audio_unavailable' }));
  await expect.poll(async () => (await localData(a, id)).queue).toEqual([]);
  expect(sql(`select count(*) from field_evidence where work_order_id='${id}'`)).toBe('0');
  await a.reload();
  // Báo ngay trên phiếu và ở dải cảnh báo, không chỉ trong trang Đồng bộ.
  const code = sql(`select code from work_orders where id='${id}'`);
  const notice = a.getByRole('status').filter({ hasText: `Phiếu ${code}` });
  await expect(notice).toContainText('triệu chứng');
  await a.getByRole('navigation').getByRole('button', { name: 'Hôm nay' }).click();
  await expect(a.getByRole('alert').filter({ hasText: '1 phiếu có nội dung ghi âm chưa gửi đã bị bỏ' })).toBeVisible();
  await a.getByRole('button', { name: 'Xem phiếu nào' }).click();
  await expect(notice).toBeVisible();
  await expect(a.getByRole('heading', { name: 'Đang chờ gửi' })).toBeVisible();
  await expect(a.getByText(/Đã dọn gợi ý từ bản ghi/)).toBeVisible();
  await expect(a.getByText(symptom, { exact: false })).toHaveCount(0);
  await expect(a.getByText('Xuất ra tệp')).toHaveCount(0);
  await expect(a.getByText('Giữ bản của tôi')).toHaveCount(0);
  const local = await localData(a, id);
  expect(local.snapshot).not.toContain(symptom);
  expect(local.queue).toEqual([]);
  await a.getByRole('button', { name: 'Đã hiểu' }).click();
  await expect(notice).toHaveCount(0);
  await expect(a.getByText('Mọi dữ liệu đã tới máy chủ.')).toBeVisible();
});

test('lưu phần đã gõ sau khi máy khác duyệt rồi rút chỉ giữ ghi chú độc lập', async ({ browser }) => {
  const title = 'Ghi nhận riêng sau khi rút';
  const { page: a, ctx, id } = await job(browser, title);
  const card = await suggested(a);
  const { page: b } = await login(browser, 'ky.thuat1', true);
  await openJob(b, title);
  await card.click();
  const dialog = a.getByRole('dialog');
  const symptom = dialog.getByLabel('Triệu chứng');
  const edit = (await symptom.inputValue()) + '.';
  await symptom.fill(edit);
  await dialog.getByLabel('Ghi chú thêm').fill('Đã kiểm tra nguồn điện');
  await b.getByRole('button', { name: /Có gợi ý cần duyệt/ }).click();
  const other = b.getByRole('dialog');
  await other.getByLabel('Triệu chứng').fill('Đã đo lại bằng tay');
  await other.getByRole('checkbox').check();
  await other.getByRole('button', { name: 'Lưu vào phiếu' }).click();
  await expect(other).toHaveCount(0);
  const keep = dialog.getByRole('button', { name: 'Lưu phần đã gõ thành ghi nhận' });
  await expect(async () => {
    await a.evaluate(() => window.dispatchEvent(new Event('online')));
    await expect(keep).toBeVisible({ timeout: 1200 });
  }).toPass({ timeout: 12_000 });
  await ctx.setOffline(true);
  await withdrawOnOtherDevice(b, id);
  await keep.click();
  await expect(dialog).toHaveCount(0);
  expect((await localData(a, id)).queue).toEqual(['extraction.review']);
  await ctx.setOffline(false);
  await a.evaluate(() => window.dispatchEvent(new Event('online')));
  await a.getByRole('navigation').getByRole('button', { name: /Đồng bộ/ }).click();
  await expect(a.getByText('Không còn mục chờ gửi.')).toBeVisible();
  const notes = sql(`select source,text from field_evidence where work_order_id='${id}' order by received_at`);
  expect(notes).not.toContain(edit);
  expect(notes).toContain('ai-reviewed|Đã đo lại bằng tay');
  expect(notes).toContain('manual|Đã kiểm tra nguồn điện');
  expect((await localData(a, id)).queue).toEqual([]);
});

test('phiếu bị gỡ sau khi máy khác rút xóa tệp ghi âm bị lỗi 413 và lượt trích xuất đang chờ', async ({ browser }) => {
  const title = 'Gỡ phiếu có bản ghi tải lỗi';
  const { page, ctx, id } = await job(browser, title);
  await ctx.route('**/api/v1/media/*/content', (r) => r.fulfill({ status: 413, json: { code: 'too_large', title: 'Tệp bị từ chối' } }));
  await selectAudio(page);
  await page.getByRole('button', { name: 'Lưu bản ghi' }).click();
  await expect(page.getByText(/mục cần bạn xử lý/)).toBeVisible();
  await expect.poll(async () => (await localData(page, id)).queue).toEqual(['media', 'capture.submit']);
  expect((await localData(page, id)).bytes).toEqual([16044]);
  await ctx.setOffline(true);
  const { page: b } = await login(browser, 'ky.thuat1', true);
  await openJob(b, title);
  await withdrawOnOtherDevice(b, id);
  sql(`update work_orders set status='Closed',updated_at=now()-interval '92 days' where id='${id}'`);
  await ctx.setOffline(false);
  await page.evaluate(() => window.dispatchEvent(new Event('online')));
  await expect.poll(() => localData(page, id), { timeout: 12_000 }).toEqual({ snapshot: 'null', queue: [], bytes: [] });
});

/** Dựng đúng dữ liệu IndexedDB của ứng dụng trước khi có liên kết đồng ý
 * hoặc trước khi "Lưu phần đã gõ" gửi kèm mã lượt và nguồn. */
async function legacyCache(page: Page, id: string, mode: 'missingConsent' | 'keep') {
  return page.evaluate(async ({ id, mode }) => {
    const name = (await indexedDB.databases()).find((d) => d.name?.startsWith('fsvn-'))!.name!;
    const db = await new Promise<IDBDatabase>((resolve, reject) => {
      const req = indexedDB.open(name);
      req.onsuccess = () => resolve(req.result);
      req.onerror = () => reject(req.error);
    });
    const tx = db.transaction(['meta', 'orders', 'outbox'], 'readwrite');
    const orders = tx.objectStore('orders');
    const req = orders.get(id);
    req.onsuccess = () => {
      const stored = req.result;
      if (mode === 'missingConsent') {
        for (const a of stored.order.attachments) delete a.consentId;
        orders.put(stored);
        tx.objectStore('meta').delete('bootstrapVersion');
      } else {
        tx.objectStore('meta').put({ key: 'bootstrapVersion', value: 4 });
        tx.objectStore('outbox').add({
          id: crypto.randomUUID(), workOrderId: id, kind: 'op', type: 'note.add', status: 'pending',
          capturedAt: new Date().toISOString(), after: [], attempts: 0, baseVersion: null, appliedAt: null, error: null,
          payload: { workOrderId: id, id: crypto.randomUUID(), kind: 'symptom', text: stored.order.runs[0].draft.symptom.value + '.' },
        });
      }
    };
    await new Promise<void>((resolve, reject) => {
      tx.oncomplete = () => resolve();
      tx.onabort = () => reject(tx.error);
    });
    db.close();
  }, { id, mode });
}

test('cache cũ thiếu mã đồng ý vẫn xóa bản chép lời khi rút và mở lại ngoại tuyến', async ({ browser }) => {
  const { page, ctx, id } = await job(browser, 'Phiếu cũ thiếu mã đồng ý');
  await suggested(page);
  await page.evaluate(() => navigator.serviceWorker.ready);
  await ctx.setOffline(true);
  await legacyCache(page, id, 'missingConsent');
  await page.reload();
  await expect(page.getByRole('button', { name: /Có gợi ý cần duyệt/ })).toBeVisible();
  page.once('dialog', (d) => void d.accept());
  await page.getByRole('button', { name: 'Rút đồng ý' }).click();
  await expect(page.getByText('bản ghi sẽ bị xóa')).toBeVisible();
  await page.reload();
  await expect(page.getByText('bản ghi sẽ bị xóa')).toBeVisible();
  await expect(page.getByRole('button', { name: /Có gợi ý cần duyệt/ })).toHaveCount(0);
  const { order } = JSON.parse((await localData(page, id)).snapshot);
  expect(order.runs[0]).toMatchObject({ transcript: null, draft: null, review: null });
  expect(order.consents[0].withdrawnAt).toBeTruthy();
  await ctx.setOffline(false);
  await sync(page);
  expect(sql(`select withdrawn_at is not null from consents where work_order_id='${id}'`)).toBe('t');
});

test('nâng cấp không gửi ghi nhận cũ lấy từ giọng nói đã rút trên máy khác', async ({ browser }) => {
  const title = 'Giữ phần đã gõ từ ứng dụng cũ';
  const { page, ctx, id } = await job(browser, title);
  await suggested(page);
  await page.evaluate(() => navigator.serviceWorker.ready);
  await ctx.setOffline(true);
  const { page: b } = await login(browser, 'ky.thuat1', true);
  await openJob(b, title);
  await b.getByRole('button', { name: /Có gợi ý cần duyệt/ }).click();
  const d = b.getByRole('dialog');
  await d.getByLabel('Triệu chứng').fill('Máy B đã kiểm tra');
  await d.getByRole('checkbox').check();
  await d.getByRole('button', { name: 'Lưu vào phiếu' }).click();
  await expect(d).toHaveCount(0);
  await withdrawOnOtherDevice(b, id);
  await legacyCache(page, id, 'keep');
  await page.reload();
  const sent: string[] = [];
  page.on('request', (r) => {
    if (r.url().endsWith('/sync/push')) sent.push(...r.postDataJSON().ops.map((op: { type: string }) => op.type));
  });
  await page.getByRole('navigation').getByRole('button', { name: /Đồng bộ/ }).click();
  await expect(page.getByText(/chưa xác định nguồn/)).toBeVisible();
  await ctx.setOffline(false);
  await page.evaluate(() => window.dispatchEvent(new Event('online')));
  await expect(page.getByText(/Đã bỏ ghi nhận cũ/)).toBeVisible();
  expect(sent).not.toContain('note.add');
  expect((await localData(page, id)).queue).toEqual([]);
  expect(sql(`select count(*) from field_evidence where source='manual' and work_order_id='${id}'`)).toBe('0');
});

test('mất phản hồi duyệt rồi rút không gửi trùng ghi chú hoặc báo xung đột giả', async ({ browser }) => {
  const { page, ctx, id } = await job(browser, 'Rút sau khi mất phản hồi duyệt');
  await (await suggested(page)).click();
  const d = page.getByRole('dialog');
  await d.getByLabel('Ghi chú thêm').fill('Ghi tay đã tới máy chủ');
  let applied = false;
  await ctx.route('**/api/v1/sync/push', async (r) => {
    if (!applied && r.request().postDataJSON().ops[0].type === 'extraction.review') {
      const response = await r.fetch();
      await ctx.setOffline(true);
      applied = (await response.json()).results[0].status === 'applied';
      return r.abort('connectionreset');
    }
    return r.continue();
  });
  await d.getByRole('checkbox').check();
  await d.getByRole('button', { name: 'Lưu vào phiếu' }).click();
  await expect.poll(() => applied).toBe(true);
  page.once('dialog', (dlg) => void dlg.accept());
  await page.getByRole('button', { name: 'Rút đồng ý' }).click();
  await expect(page.getByText('bản ghi sẽ bị xóa')).toBeVisible();
  await ctx.setOffline(false);
  await page.evaluate(() => window.dispatchEvent(new Event('online')));
  await expect.poll(async () => (await localData(page, id)).queue).toEqual([]);
  await page.getByRole('navigation').getByRole('button', { name: /Đồng bộ/ }).click();
  await expect(page.getByRole('heading', { name: 'Đang chờ gửi' })).toBeVisible();
  await expect(page.getByText('Cần bạn xử lý')).toHaveCount(0);
  expect(sql(`select withdrawn_at is not null from consents where work_order_id='${id}'`)).toBe('t');
  expect(sql(`select text from field_evidence where work_order_id='${id}' and source='manual'`)).toBe('Ghi tay đã tới máy chủ');
  expect(sql(`select count(*) from field_evidence where work_order_id='${id}' and source='ai-reviewed'`)).toBe('2');
});

test('rút đồng ý khi còn ghi chú chưa gửi nêu rõ số lượng, bấm Hủy thì giữ nguyên', async ({ browser }) => {
  const { page, ctx } = await job(browser, 'Rút khi còn ghi chú chưa gửi');
  const card = await suggested(page);
  await ctx.setOffline(true);
  await card.click();
  const dialog = page.getByRole('dialog');
  const symptom = await dialog.getByLabel('Triệu chứng').inputValue();
  await dialog.getByRole('checkbox').check();
  await dialog.getByRole('button', { name: 'Lưu vào phiếu' }).click();
  await expect(dialog).toHaveCount(0);
  const saved = page.getByRole('listitem').filter({ hasText: symptom });
  await expect(saved).toBeVisible();

  let asked = '';
  page.once('dialog', (d) => { asked = d.message(); void d.dismiss(); });
  await page.getByRole('button', { name: 'Rút đồng ý' }).click();
  await expect.poll(() => asked).toMatch(/2 ghi chú \(triệu chứng, mã lỗi\) chưa tới máy chủ và sẽ bị xóa/);
  await expect(saved).toBeVisible();
  page.once('dialog', (d) => void d.accept());
  await page.getByRole('button', { name: 'Rút đồng ý' }).click();
  await expect(page.getByText('bản ghi sẽ bị xóa')).toBeVisible();
  await expect(saved).toHaveCount(0);
});

test('ghi chú tự gõ từ bản cũ trên phiếu không có ghi âm vẫn đọc và xuất được khi bị từ chối', async ({ browser }) => {
  const { page, ctx, id } = await job(browser, 'Ghi chú cũ không có ghi âm');
  await sync(page);
  await ctx.setOffline(true);
  await page.evaluate(async (workOrderId) => {
    const name = (await indexedDB.databases()).find((d) => d.name?.startsWith('fsvn-'))!.name!;
    const db = await new Promise<IDBDatabase>((resolve) => { const r = indexedDB.open(name); r.onsuccess = () => resolve(r.result); });
    const tx = db.transaction('outbox', 'readwrite');
    tx.objectStore('outbox').add({
      id: crypto.randomUUID(), workOrderId, kind: 'op', type: 'note.add', status: 'attention', capturedAt: new Date().toISOString(), after: [], attempts: 1, baseVersion: null, appliedAt: null,
      error: { status: 'forbidden', code: 'forbidden', message: 'Phiếu không còn được giao cho bạn.', detail: null },
      payload: { workOrderId, id: crypto.randomUUID(), kind: 'symptom', text: 'Quạt kêu to khi khởi động' },
    });
    await new Promise<void>((resolve) => { tx.oncomplete = () => resolve(); });
    db.close();
  }, id);
  await page.getByRole('navigation').getByRole('button', { name: 'Hôm nay' }).click();
  await page.getByRole('navigation').getByRole('button', { name: /Đồng bộ/ }).click();
  await expect(page.getByText('Quạt kêu to khi khởi động')).toBeVisible();
  const download = page.waitForEvent('download');
  await page.getByRole('button', { name: 'Xuất ra tệp' }).click();
  expect((await download).suggestedFilename()).toContain('note.add');
});
