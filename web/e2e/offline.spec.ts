import { expect, test } from '@playwright/test';
import { api, assigned, login, openJob, photo, signIn, sql, started, sync, typeNote } from './helpers';

test('T03: mất ACK rồi tải lại, máy chủ chỉ ghi một lần và tệp còn nguyên', async ({ browser }) => {
  const o = (await login(browser, 'dieu.phoi')).page; const title = 'Mất ACK ' + Date.now(); const { id } = await assigned(o, title);
  const { ctx, page: t } = await login(browser, 'ky.thuat1', true);
  await openJob(t, title); await t.evaluate(() => navigator.serviceWorker.ready);
  let dropped = 0;
  // Máy chủ đã xử lý nhưng phản hồi không về tới máy
  await ctx.route('**/api/v1/sync/push', async (r) => { if (dropped < 2) { dropped++; await r.fetch(); await r.abort('connectionreset'); } else await r.continue(); });
  await started(t); await typeNote(t, 'rung khi khởi động'); await photo(t, 'Ảnh kiểm ACK');
  await t.reload();
  await expect(t.getByRole('listitem').filter({ hasText: 'rung khi khởi động' })).toHaveCount(1);
  await sync(t);
  expect(dropped).toBeGreaterThan(0);
  expect(sql(`select count(*) from field_evidence where work_order_id='${id}'`)).toBe('1');
  expect(sql(`select count(*) from visits where work_order_id='${id}'`)).toBe('1');
  expect(sql(`select count(*) from audit_events where work_order_id='${id}' and action='note.add'`)).toBe('1');
  expect(sql(`select count(*), min(status) from attachments where work_order_id='${id}'`)).toBe('1|Ready');
});

test('T04: hai máy sửa cùng mục, máy sau phải chọn, không ghi đè ngầm', async ({ browser }) => {
  const o = (await login(browser, 'dieu.phoi')).page; const title = 'Hai máy ' + Date.now(); const { id } = await assigned(o, title);
  const a = await login(browser, 'ky.thuat1', true), b = await login(browser, 'ky.thuat1', true);
  await openJob(a.page, title); await started(a.page); await sync(a.page);
  await openJob(b.page, title); await expect(async () => { await b.page.evaluate(() => window.dispatchEvent(new Event('online'))); await expect(b.page.getByText('Đang làm')).toBeVisible({ timeout: 1500 }); }).toPass({ timeout: 25_000 });
  await b.ctx.setOffline(true);
  const set = async (p: typeof a.page, v: string) => { const row = p.locator('.item', { has: p.getByRole('group', { name: 'Dòng điện máy nén' }) }); await row.getByRole('textbox').first().fill(v); await row.getByRole('button', { name: 'Lưu mục này' }).click(); await expect(row.getByText('Đã ghi')).toBeVisible(); };
  await a.page.getByRole('navigation').getByRole('button', { name: 'Hôm nay' }).click(); await openJob(a.page, title);
  await set(a.page, '12'); await sync(a.page);
  await set(b.page, '15,5'); await b.ctx.setOffline(false);
  await b.page.getByRole('navigation').getByRole('button', { name: /Đồng bộ/ }).click();
  await expect(b.page.getByText('Bản trên máy chủ')).toBeVisible({ timeout: 20_000 });
  await expect(b.page.getByText('Đạt, 15.5')).toBeVisible(); await expect(b.page.getByText('Đạt, 12', { exact: true })).toBeVisible();
  expect(sql(`select value from checklist_results where work_order_id='${id}'`)).toBe('12');
  await b.page.getByRole('button', { name: 'Giữ bản của tôi' }).click();
  await expect(b.page.getByText('Mọi dữ liệu đã tới máy chủ.')).toBeVisible({ timeout: 20_000 });
  await expect.poll(() => sql(`select value from checklist_results where work_order_id='${id}'`)).toBe('15.5');
});

test('T04: thu hồi phân công khi máy đang ngoại tuyến giữ lại dữ liệu và báo rõ', async ({ browser }) => {
  const o = (await login(browser, 'dieu.phoi')).page; const title = 'Thu hồi ' + Date.now(); const { id } = await assigned(o, title);
  const { ctx, page: t } = await login(browser, 'ky.thuat1', true);
  await openJob(t, title); await ctx.setOffline(true); await started(t);
  expect((await api(o, 'POST', `/work-orders/${id}/assign`, { baseVersion: 2, userId: null })).status).toBe(200);
  await ctx.setOffline(false);
  await t.getByRole('navigation').getByRole('button', { name: /Đồng bộ/ }).click();
  await expect(t.getByText('Phiếu không còn được giao cho bạn.')).toBeVisible({ timeout: 20_000 });
  t.on('dialog', (d) => void d.accept());
  await t.getByRole('button', { name: 'Bỏ thay đổi' }).click();
  await t.getByRole('navigation').getByRole('button', { name: 'Hôm nay' }).click();
  await expect(t.locator('.job', { hasText: title })).toHaveCount(0);
});

test('T05: từ chối micro, tệp sai loại và hết dung lượng đều có thông báo, nhập tay vẫn chạy', async ({ browser }) => {
  const o = (await login(browser, 'dieu.phoi')).page; const title = 'Lỗi tệp ' + Date.now(); const { id } = await assigned(o, title);
  const { page: t } = await login(browser, 'ky.thuat1', true);
  await openJob(t, title); await started(t);
  await t.evaluate(() => { navigator.mediaDevices.getUserMedia = () => Promise.reject(new DOMException('x', 'NotAllowedError')); });
  await t.getByRole('button', { name: 'Nói' }).click(); await t.getByText('Người nói đồng ý ghi âm').click(); await t.getByRole('button', { name: 'Bắt đầu ghi' }).click();
  await expect(t.getByText('chưa được phép dùng micro')).toBeVisible(); await t.getByRole('button', { name: 'Đóng' }).click();
  await t.getByRole('button', { name: 'Chụp', exact: true }).click();
  await t.getByTestId('pick-photo').setInputFiles({ name: 'a.png', mimeType: 'image/png', buffer: Buffer.from('<svg><script>1</script></svg>') });
  await expect(t.getByText('Không đọc được ảnh')).toBeVisible(); await t.getByRole('button', { name: 'Đóng' }).click();
  await t.evaluate(() => { const w = window as any; w.real = IDBObjectStore.prototype.add; IDBObjectStore.prototype.add = function () { throw new DOMException('full', 'QuotaExceededError'); }; });
  await t.getByRole('button', { name: 'Nhập tay' }).click(); await t.getByLabel('Nội dung').fill('ghi khi đầy bộ nhớ'); await t.getByRole('button', { name: 'Lưu vào phiếu' }).click();
  await expect(t.getByText('Máy không đủ dung lượng')).toBeVisible(); await expect(t.getByLabel('Nội dung')).toHaveValue('ghi khi đầy bộ nhớ');
  await t.evaluate(() => { IDBObjectStore.prototype.add = (window as any).real; });
  await t.getByRole('button', { name: 'Lưu vào phiếu' }).click(); await expect(t.getByRole('dialog')).toHaveCount(0);
  await sync(t); expect(sql(`select text from field_evidence where work_order_id='${id}'`)).toBe('ghi khi đầy bộ nhớ');
});

test('T02: đổi tài khoản trên cùng trình duyệt không lộ dữ liệu của tài khoản trước', async ({ browser }) => {
  const o = (await login(browser, 'dieu.phoi')).page; const title = 'Riêng tư ' + Date.now(); const { id } = await assigned(o, title);
  const { ctx, page: t } = await login(browser, 'ky.thuat1', true);
  await openJob(t, title); await ctx.setOffline(true); await started(t);
  await t.getByRole('button', { name: 'Đăng xuất' }).click(); await expect(t.getByText('mục chưa tới máy chủ')).toBeVisible();
  await t.getByRole('button', { name: 'Đăng xuất, giữ dữ liệu trên máy' }).click();
  await expect(t.getByLabel('Mật khẩu')).toBeVisible();
  // Đăng xuất lúc mất mạng: có mạng rồi tải lại cũng không được tự vào lại bằng phiên cũ
  await ctx.setOffline(false); await t.reload(); await expect(t.getByLabel('Mật khẩu')).toBeVisible();
  expect(await t.evaluate(async () => (await fetch('/api/v1/me')).status)).toBe(401);
  await signIn(t, 'b.ky.thuat');
  await expect(t.getByRole('heading', { name: 'Hôm nay', exact: true })).toBeVisible(); await expect(t.getByText(title)).toHaveCount(0);
  for (const p of [`/work-orders/${id}`, `/documents/work-order/${id}/preview`]) expect((await api(t, 'GET', p)).status).toBe(404);
  expect(sql(`select status from work_orders where id='${id}'`)).toBe('Assigned');
  await t.getByRole('button', { name: 'Đăng xuất' }).click(); await signIn(t, 'ky.thuat1');
  await expect.poll(() => sql(`select status from work_orders where id='${id}'`), { timeout: 20_000 }).toBe('InProgress');
});

test('nội dung đang gõ còn nguyên sau khi tải lại; đo tốc độ ngoại tuyến', async ({ browser }) => {
  const o = (await login(browser, 'dieu.phoi')).page; const title = 'Tốc độ ' + Date.now(); await assigned(o, title);
  const { ctx, page: t } = await login(browser, 'ky.thuat1', true);
  await openJob(t, title); await started(t); await t.evaluate(() => navigator.serviceWorker.ready); await ctx.setOffline(true);
  await t.getByRole('button', { name: 'Nhập tay' }).click(); await t.getByLabel('Nội dung').fill('đang gõ dở'); await t.waitForTimeout(300);
  const t0 = Date.now(); await t.reload(); await expect(t.getByRole('button', { name: 'Nhập tay' })).toBeVisible(); const open = Date.now() - t0;
  await t.getByRole('button', { name: 'Nhập tay' }).click(); await expect(t.getByLabel('Nội dung')).toHaveValue('đang gõ dở');
  await t.keyboard.press('Escape');
  const saves: number[] = [];
  for (let i = 0; i < 5; i++) { await t.getByRole('button', { name: 'Nhập tay' }).click(); await t.getByLabel('Nội dung').fill('đo ' + i); const s = Date.now(); await t.getByRole('button', { name: 'Lưu vào phiếu' }).click(); await expect(t.getByRole('listitem').filter({ hasText: 'đo ' + i })).toBeVisible(); saves.push(Date.now() - s); }
  console.log(`ĐO: mở màn hình đã cache ${open} ms; lưu ngoại tuyến ${saves.join(', ')} ms`);
  expect(open).toBeLessThan(2000); expect(Math.max(...saves)).toBeLessThan(500);
});
