import { expect, test } from '@playwright/test';
import { assigned, checklist, login, openJob, started } from './helpers';

test('biên bản trên điện thoại: khách thấy đủ checklist và vật tư trước khi ký', async ({ browser }) => {
  const o = (await login(browser, 'dieu.phoi')).page; const title = 'Biên bản ' + Date.now(); await assigned(o, title);
  const { page: t } = await login(browser, 'ky.thuat1', true);
  await openJob(t, title); await started(t);
  await t.getByRole('button', { name: 'Thêm vật tư' }).click();
  await t.getByLabel('Vật tư', { exact: true }).selectOption('CAO-SU-CR'); await t.getByRole('button', { name: 'Lưu vật tư' }).click();
  await checklist(t);
  await t.getByRole('button', { name: 'Hoàn thành việc' }).click();
  await t.getByLabel('Kết quả thực hiện').fill('Đã thay đệm chống rung.'); await t.getByRole('button', { name: 'Lưu và hoàn thành' }).click();
  await t.getByRole('button', { name: 'Xem biên bản và lấy xác nhận' }).click();
  const dlg = t.getByRole('dialog'), tables = dlg.locator('.tablewrap');
  await expect(tables).toHaveCount(2);
  for (const [width, height] of [[390, 844], [390, 667], [360, 640]] as const) {
    await t.setViewportSize({ width, height });
    // Khung bảng bị ép thấp hơn bảng thì khách không thấy hết nội dung mình ký.
    const hidden = () => tables.evaluateAll((l) => l.map((w) => w.querySelector('table')!.offsetHeight - w.clientHeight));
    await expect.poll(hidden, { message: `phần bảng bị che ở ${width}×${height}` }).toEqual([0, 0]);
    for (const text of ['Đã cắt nguồn và treo biển trước khi mở máy', '9,4 °C', 'Đệm cao su chống rung']) {
      const cell = tables.locator('td', { hasText: text }); await cell.scrollIntoViewIfNeeded(); await expect(cell).toBeInViewport({ ratio: 0.99 });
    }
    await expect(dlg.getByRole('button', { name: 'Khách đã xem, tới phần xác nhận' })).toBeInViewport({ ratio: 1 });
  }
});
