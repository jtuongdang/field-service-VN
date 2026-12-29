import { mkdirSync } from 'node:fs';
import { expect, test } from '@playwright/test';
import { api, checklist, login, openJob, photo, sign, sql, started, sync, typeNote } from './helpers';

const out = (process.env.FSVN_E2E_OUT ?? 'test-results') + '/minh-chung';
mkdirSync(out, { recursive: true });

test('kịch bản demo: tạo phiếu, làm ngoại tuyến, báo giá, ký, chuyển kế toán', async ({ browser }) => {
  test.setTimeout(120_000);
  const title = 'Điều hòa báo lỗi và có rung ' + String(Date.now()).slice(-5);
  const office = await login(browser, 'dieu.phoi'), o = office.page;
  await o.getByRole('button', { name: 'Tạo phiếu' }).click();
  const dlg = o.getByRole('dialog');
  await dlg.getByRole('button', { name: 'Tạo phiếu' }).last().click();
  await expect(dlg.getByText('Trường này là bắt buộc').first()).toBeVisible();
  await dlg.getByLabel('Khách hàng').selectOption({ label: 'Kho Lạnh Minh họa' });
  await dlg.getByLabel('Địa điểm').selectOption({ index: 1 });
  await dlg.getByLabel('Thiết bị').selectOption({ label: 'HVAC-F01, Điều hòa kho A, máy số 1' });
  await dlg.getByLabel('Yêu cầu', { exact: true }).fill(title);
  await dlg.getByLabel('Từ', { exact: true }).fill('08:00'); await dlg.getByLabel('Đến', { exact: true }).fill('10:00');
  await dlg.getByRole('button', { name: 'Tạo phiếu' }).last().click();
  await expect(o.getByRole('heading', { name: new RegExp(title) })).toBeVisible();
  const id = sql(`select id from work_orders where title='${title}'`);
  // Thợ chưa có chứng chỉ môi chất: hệ thống cảnh báo
  await dlg.getByLabel('Kỹ thuật viên', { exact: true }).selectOption({ label: 'Hoàng Văn Thợ Máy' });
  await o.getByRole('button', { name: 'Giao việc' }).click();
  await expect(o.getByText('chưa có chứng chỉ phù hợp')).toBeVisible();
  await dlg.getByLabel('Kỹ thuật viên', { exact: true }).selectOption({ label: 'Nguyễn Văn Kỹ Thuật, có chứng chỉ môi chất' });
  await o.getByRole('button', { name: 'Giao việc' }).click();
  await expect(o.getByRole('button', { name: 'Lưu phân công' })).toBeVisible();

  const tech = await login(browser, 'ky.thuat1', true), t = tech.page;
  await openJob(t, title);
  await t.evaluate(() => navigator.serviceWorker.ready);
  await expect(t.getByRole('button', { name: 'Bắt đầu làm việc' })).toBeVisible();
  await t.screenshot({ path: `${out}/01-phieu-dien-thoai.png` });
  await tech.ctx.setOffline(true);
  await started(t);
  await typeNote(t, 'Máy số một kho A báo E3, rung nhẹ, kiểm tra theo checklist');
  await photo(t);
  // Ghi âm khi mất mạng
  await t.getByRole('button', { name: 'Nói' }).click();
  await expect(t.getByRole('button', { name: 'Bắt đầu ghi' })).toBeDisabled();
  await t.getByText('Người nói đồng ý ghi âm').click();
  // Chrome hệ thống trên macOS treo khi xin micro trong chế độ tự động, nên thay nguồn bằng âm tổng hợp. MediaRecorder vẫn chạy thật.
  await t.evaluate(() => { navigator.mediaDevices.getUserMedia = async () => { const a = new AudioContext(), o = a.createOscillator(), d = a.createMediaStreamDestination(); o.connect(d); o.start(); return d.stream; }; });
  await t.getByRole('button', { name: 'Bắt đầu ghi' }).click();
  await t.waitForTimeout(2200);
  await t.getByRole('button', { name: /Dừng ghi/ }).click();
  await expect(t.getByText('Nghe lại trước khi lưu')).toBeVisible();
  await t.getByRole('button', { name: 'Lưu bản ghi' }).click();
  await expect(t.getByRole('dialog')).toHaveCount(0);
  await t.reload();
  await expect(t.getByText('Đang ngoại tuyến')).toBeVisible();
  await expect(t.getByRole('listitem').filter({ hasText: 'báo E3' })).toBeVisible();
  await expect(t.getByAltText('Tem giả')).toBeVisible();
  await t.screenshot({ path: `${out}/02-ngoai-tuyen-sau-tai-lai.png`, fullPage: true });
  await tech.ctx.setOffline(false);
  await sync(t);
  expect(sql(`select count(*) from field_evidence where work_order_id='${id}'`)).toBe('1');
  expect(sql(`select count(*) from attachments where work_order_id='${id}' and status='Ready'`)).toBe('2');

  // Duyệt gợi ý có nhãn dữ liệu mẫu, serial mờ để trống
  await t.getByRole('navigation').getByRole('button', { name: 'Hôm nay' }).click(); await openJob(t, title);
  await expect(async () => { await t.evaluate(() => window.dispatchEvent(new Event('online'))); await expect(t.getByText('Có gợi ý cần duyệt')).toHaveCount(2, { timeout: 1500 }); }).toPass({ timeout: 20_000 });
  await t.getByText('Có gợi ý cần duyệt').last().click();
  await expect(t.getByText('Đang dùng dữ liệu mẫu')).toBeVisible();
  await expect(t.getByLabel('Mã lỗi')).toHaveValue('E3'); await expect(t.getByLabel('Serial')).toHaveValue('');
  await expect(t.getByRole('button', { name: 'Lưu vào phiếu' })).toBeDisabled();
  await t.screenshot({ path: `${out}/03-duyet-goi-y.png` });
  await t.getByText('Tôi đã đối chiếu từng trường với nguồn').click();
  await t.getByRole('button', { name: 'Lưu vào phiếu' }).click();
  await expect(t.getByText('gợi ý AI đã duyệt').first()).toBeVisible();

  // Báo giá
  await o.getByRole('tab', { name: 'Báo giá' }).click();
  await o.getByRole('button', { name: 'Lập báo giá' }).click();
  await o.getByLabel('Diễn giải').fill('Đệm cao su chống rung');
  await expect(o.getByLabel('Đơn giá')).toHaveValue('120000');
  await o.getByLabel('Thuế %').fill('8');
  await o.getByRole('button', { name: 'Thêm dòng' }).click();
  await o.getByLabel('Diễn giải').nth(1).fill('Công kỹ thuật tại chỗ'); await o.getByLabel('Thuế %').nth(1).fill('8');
  await o.getByRole('button', { name: 'Lưu báo giá nháp' }).click();
  await expect(o.getByText('Tổng 399.600 đ')).toBeVisible();
  const sup = await login(browser, 'giam.sat');
  await sup.page.getByRole('button', { name: 'Báo giá', exact: true }).click();
  await sup.page.locator('tr', { hasText: title }).getByRole('button').click();
  await sup.page.getByRole('tab', { name: 'Báo giá' }).click();
  await sup.page.getByRole('button', { name: 'Duyệt báo giá' }).click();
  await expect(sup.page.getByRole('dialog').getByText('Chờ khách')).toBeVisible();
  await expect(async () => { await t.evaluate(() => window.dispatchEvent(new Event('online'))); await expect(t.getByRole('button', { name: 'Khách quyết định' })).toBeVisible({ timeout: 1500 }); }).toPass({ timeout: 20_000 });
  await t.getByRole('button', { name: 'Khách quyết định' }).click();
  await t.getByLabel('Người quyết định').fill('Ông Nguyễn Khách'); await t.getByRole('button', { name: 'Khách đồng ý' }).click();
  await expect(t.getByText('Khách đồng ý', { exact: true })).toBeVisible();

  // Hoàn thành và ký khi mất mạng
  await tech.ctx.setOffline(true);
  await t.getByRole('button', { name: 'Thêm vật tư' }).click();
  await t.getByLabel('Vật tư', { exact: true }).selectOption('CAO-SU-CR'); await t.getByRole('button', { name: 'Lưu vật tư' }).click();
  await checklist(t);
  await t.getByRole('button', { name: 'Hoàn thành việc' }).click();
  await t.getByLabel('Kết quả thực hiện').fill('Đã thay đệm chống rung, vệ sinh dàn nóng. Máy chạy êm.');
  await t.getByRole('button', { name: 'Lưu và hoàn thành' }).click();
  await sign(t);
  await expect(t.getByText('Đã ghi nhận trên máy, chờ đồng bộ')).toBeVisible();
  await t.screenshot({ path: `${out}/04-da-ky-cho-dong-bo.png`, fullPage: true });
  await tech.ctx.setOffline(false);
  await sync(t);
  expect(sql(`select status from acceptance_snapshots where work_order_id='${id}'`)).toBe('Confirmed');
  await t.getByRole('navigation').getByRole('button', { name: 'Hôm nay' }).click(); await openJob(t, title);
  await expect(t.getByText('Đã đồng bộ và xác nhận')).toBeVisible();

  // Tài liệu và kế toán
  const acc = await login(browser, 'ke.toan'), k = acc.page;
  await k.locator('tr', { hasText: title }).getByRole('button').click();
  await k.getByRole('tab', { name: 'Nghiệm thu' }).click();
  await k.getByRole('button', { name: 'Xem bản in' }).click();
  await expect(k.frameLocator('iframe').getByText('BIÊN BẢN HOÀN THÀNH VÀ XÁC NHẬN DỊCH VỤ')).toBeVisible();
  await k.screenshot({ path: `${out}/05-xem-truoc-bien-ban.png` });
  for (const [button, ext] of [['Tải PDF', 'pdf'], ['Tải Word', 'docx']] as const) {
    const [d] = await Promise.all([k.waitForEvent('download', { timeout: 40_000 }), k.getByRole('button', { name: button }).click()]);
    expect(d.suggestedFilename()).toMatch(new RegExp(`^PCV-\\d\\d-\\d+-acceptance-v1\\.${ext}$`)); await d.saveAs(`${out}/bien-ban.${ext}`);
  }
  await k.keyboard.press('Escape');
  await k.getByRole('tab', { name: 'Kế toán' }).click();
  await k.getByRole('button', { name: 'Lập phiếu chuyển' }).click();
  await k.getByRole('button', { name: 'Chuyển duyệt' }).click(); await k.getByRole('button', { name: 'Kế toán duyệt' }).click();
  await k.getByRole('button', { name: 'Thử tình huống hết thời gian chờ' }).click();
  await expect(k.getByRole('dialog').getByText('Cần đối soát')).toBeVisible();
  await k.getByRole('button', { name: 'Tra cứu kết quả' }).click();
  await expect(k.getByText('SIM-')).toBeVisible();
  await k.screenshot({ path: `${out}/06-ke-toan.png` });
  await k.getByRole('button', { name: 'Xem bản in' }).click();
  const [x] = await Promise.all([k.waitForEvent('download'), k.getByRole('button', { name: 'Tải Excel' }).click()]); await x.saveAs(`${out}/chuyen-ke-toan.xlsx`);

  await o.keyboard.press('Escape'); await o.getByRole('button', { name: 'Lịch', exact: true }).click();
  await expect(o.locator('.slot', { hasText: 'HVAC-F01' }).first()).toBeVisible();
  await o.screenshot({ path: `${out}/07-lich-dieu-phoi.png` });
  expect((await api(t, 'GET', `/work-orders/${id}`)).body.payments).toEqual([]);

  // Rút đồng ý ghi âm: tệp vào lịch xóa ngay, biên bản đã ký không đổi
  t.once('dialog', (d) => void d.accept());
  await t.getByRole('button', { name: 'Rút đồng ý' }).click();
  await expect(t.getByText('bản ghi sẽ bị xóa')).toBeVisible();
  await expect.poll(() => sql(`select count(*) from attachments where work_order_id='${id}' and kind='audio' and purge_after <= now()`), { timeout: 15_000 }).toBe('1');
  expect(sql(`select status from acceptance_snapshots where work_order_id='${id}'`)).toBe('Confirmed');
});
