import { execFileSync } from 'node:child_process';
import { expect, type Browser, type BrowserContext, type Page } from '@playwright/test';

const password = process.env.FSVN_DEMO_PASSWORD!;
export const MOBILE = { viewport: { width: 390, height: 844 }, hasTouch: true, isMobile: true };

export function sql(q: string): string {
  return execFileSync(process.env.FSVN_E2E_PSQL!, ['-h', '127.0.0.1', '-p', process.env.FSVN_E2E_PGPORT!, '-U', 'fsvn', '-d', process.env.FSVN_E2E_DB ?? 'fsvn_e2e', '-Atc', q], { encoding: 'utf8' }).trim();
}

export async function login(browser: Browser, user: string, mobile = false): Promise<{ ctx: BrowserContext; page: Page }> {
  const ctx = await browser.newContext(mobile ? MOBILE : { viewport: { width: 1360, height: 860 } });
  const page = await ctx.newPage();
  await page.goto('/');
  await signIn(page, user);
  return { ctx, page };
}
export async function signIn(page: Page, user: string) {
  await page.getByLabel('Tên đăng nhập').fill(user);
  await page.getByLabel('Mật khẩu').fill(password);
  await page.getByRole('button', { name: 'Đăng nhập' }).click();
  await expect(page.getByRole('button', { name: 'Đăng xuất' })).toBeVisible();
}

/** Gọi API bằng phiên của trang, dùng để dựng dữ liệu nền. */
export function api(page: Page, method: string, path: string, body?: unknown): Promise<{ status: number; body: any }> {
  return page.evaluate(async ([m, p, b]) => {
    const me = await (await fetch('/api/v1/me')).json();
    const r = await fetch('/api/v1' + p, { method: m as string, headers: { 'X-CSRF-Token': me.csrf, 'Content-Type': 'application/json' }, body: b === undefined ? undefined : JSON.stringify(b) });
    const t = await r.text();
    return { status: r.status, body: t && (r.headers.get('content-type') ?? '').includes('json') ? JSON.parse(t) : t };
  }, [method, path, body] as const);
}

let n = 0;
/** Tạo phiếu đã giao cho kỹ thuật viên 1, mỗi phiếu một khung giờ riêng. */
export async function assigned(office: Page, title: string, coverage = 'Billable', userLogin = 'ky.thuat1'): Promise<{ id: string; code: string }> {
  const cat = (await api(office, 'GET', '/catalog')).body;
  const asset = cat.assets.find((a: any) => a.code === 'HVAC-F01'), site = cat.sites.find((s: any) => s.id === asset.siteId);
  const tech = cat.technicians.find((t: any) => (userLogin === 'ky.thuat1') === !!t.refrigerantCertificate);
  const start = Date.now() + 3 * 86400_000 + (process.pid % 997) * 40 * 3600_000 + n++ * 3 * 3600_000, id = crypto.randomUUID();
  const r = await api(office, 'POST', '/work-orders', { id, customerId: site.customerId, siteId: site.id, assetId: asset.id, contractId: null, title, description: null, priority: 'normal', sourceRef: null, serviceKind: 'Repair', coverage, scheduledStart: new Date(start).toISOString(), scheduledEnd: new Date(start + 2 * 3600_000).toISOString() });
  expect(r.status).toBe(201);
  const a = await api(office, 'POST', `/work-orders/${id}/assign`, { baseVersion: 1, userId: tech.id, overrideReason: 'Kiểm thử tự động' });
  expect(a.status).toBe(200);
  return { id, code: r.body.code };
}

export async function openJob(page: Page, title: string) {
  await page.getByRole('button', { name: 'Đồng bộ', exact: false }).first().waitFor();
  const card = page.locator('.job', { hasText: title });
  await expect(async () => { if (!(await card.count())) { await page.evaluate(() => window.dispatchEvent(new Event('online'))); } await expect(card).toBeVisible({ timeout: 1500 }); }).toPass({ timeout: 20_000 });
  await card.click();
}
export const started = (page: Page) => page.getByRole('button', { name: 'Bắt đầu làm việc' }).click();
export async function typeNote(page: Page, text: string, kind = 'symptom') {
  await page.getByRole('button', { name: 'Nhập tay' }).click();
  await page.getByLabel('Loại ghi nhận').selectOption(kind);
  await page.getByLabel('Nội dung').fill(text);
  await page.getByRole('button', { name: 'Lưu vào phiếu' }).click();
  await expect(page.getByRole('listitem').filter({ hasText: text })).toBeVisible();
}
export async function checklist(page: Page) {
  for (const l of ['Đã cắt nguồn và treo biển trước khi mở máy', 'Lưới lọc và mặt nạ sạch', 'Dàn trao đổi nhiệt và quạt không cản trở']) await page.getByRole('group', { name: l }).getByRole('button', { name: 'Đạt', exact: true }).click();
  for (const [l, v] of [['Dòng điện máy nén', '12,5'], ['Nhiệt độ gió ra', '9,4']] as const) {
    const row = page.locator('.item', { has: page.getByRole('group', { name: l }) });
    await row.getByRole('textbox').first().fill(v);
    await row.getByRole('button', { name: 'Lưu mục này' }).click();
    await expect(row.getByText('Đã ghi')).toBeVisible();
  }
}
export async function photo(page: Page, name = 'Tem giả') {
  await page.getByRole('button', { name: 'Chụp', exact: true }).click();
  await page.getByTestId('pick-photo').setInputFiles({ name: 'tem.png', mimeType: 'image/png', buffer: await picture(page) });
  await expect(page.getByAltText('Ảnh vừa chọn')).toBeVisible();
  await page.getByLabel('Chú thích').fill(name);
  await page.getByRole('button', { name: 'Lưu ảnh' }).click();
  await expect(page.getByRole('dialog')).toHaveCount(0);
}
/** Vẽ một ảnh tem giả ngay trong trình duyệt. */
export async function picture(page: Page): Promise<Buffer> {
  const b64 = await page.evaluate(() => {
    const c = document.createElement('canvas'); c.width = 900; c.height = 600; const g = c.getContext('2d')!;
    g.fillStyle = '#dfe4e6'; g.fillRect(0, 0, 900, 600); g.fillStyle = '#111'; g.font = '54px sans-serif'; g.fillText('MODEL DEMO-48R32', 60, 200); g.fillText('S/N E0??217  (TEM GIẢ)', 60, 320);
    return c.toDataURL('image/png').split(',')[1]!;
  });
  return Buffer.from(b64, 'base64');
}
export async function sync(page: Page) {
  await page.getByRole('navigation').getByRole('button', { name: /Đồng bộ/ }).click();
  await expect(async () => { await page.getByRole('button', { name: 'Đồng bộ ngay' }).click({ timeout: 1500 }).catch(() => undefined); await expect(page.getByText('Mọi dữ liệu đã tới máy chủ.')).toBeVisible({ timeout: 2500 }); }).toPass({ timeout: 25_000 });
}
export async function sign(page: Page, name = 'Ông Nguyễn Khách') {
  await page.getByRole('button', { name: 'Xem biên bản và lấy xác nhận' }).click();
  await page.getByRole('button', { name: 'Khách đã xem, tới phần xác nhận' }).click();
  await page.getByLabel('Họ tên').fill(name); await page.getByLabel('Vai trò').fill('Quản lý kho');
  const pad = page.getByLabel('Khung ký tên'); await pad.scrollIntoViewIfNeeded();
  const b = (await pad.boundingBox())!;
  await page.mouse.move(b.x + 40, b.y + 60); await page.mouse.down(); for (let i = 0; i < 12; i++) await page.mouse.move(b.x + 40 + i * 18, b.y + 60 + (i % 2 ? 30 : -20)); await page.mouse.up();
  await page.getByRole('button', { name: 'Khách xác nhận' }).click();
  await expect(page.getByRole('dialog')).toHaveCount(0);
}
