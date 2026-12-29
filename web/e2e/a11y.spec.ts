import AxeBuilder from '@axe-core/playwright';
import { expect, test } from '@playwright/test';
import { assigned, login, openJob, started } from './helpers';

const scan = async (page: any) => (await new AxeBuilder({ page }).withTags(['wcag2a', 'wcag2aa', 'wcag21aa']).analyze()).violations.map((v) => `${v.id}: ${v.nodes.map((n) => n.target.join(' ')).slice(0, 3).join(' | ')}`);

test('tiếp cận: các màn hình chính đạt WCAG AA theo axe, không tràn ngang trên điện thoại', async ({ browser }) => {
  const { page: o } = await login(browser, 'chu.doi'); const title = 'Tiếp cận ' + Date.now(); await assigned(o, title);
  for (const p of ['Lịch', 'Phiếu', 'Thiết bị', 'Báo giá', 'Kế toán', 'Nhật ký']) { await o.getByRole('complementary').getByRole('button', { name: p, exact: true }).click(); await o.waitForTimeout(400); expect(await scan(o), p).toEqual([]); }
  await o.getByRole('banner').getByRole('button', { name: 'Tạo phiếu' }).click(); expect(await scan(o), 'Tạo phiếu').toEqual([]);
  await o.keyboard.press('Escape'); await expect(o.getByRole('dialog')).toHaveCount(0); await expect(o.getByRole('banner').getByRole('button', { name: 'Tạo phiếu' })).toBeFocused();
  const { page: t } = await login(browser, 'ky.thuat1', true);
  expect(await scan(t), 'Hôm nay').toEqual([]);
  await openJob(t, title); await started(t); await expect(t.getByRole('button', { name: 'Nói' })).toBeVisible(); expect(await scan(t), 'Phiếu').toEqual([]);
  expect(await t.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth)).toBe(true);
  const small = await t.locator('button:visible').evaluateAll((l) => l.filter((b) => b.getBoundingClientRect().height < 43.5).map((b) => b.textContent)); expect(small).toEqual([]);
});
