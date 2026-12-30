import { expect, test, type Page, type Route } from '@playwright/test';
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
