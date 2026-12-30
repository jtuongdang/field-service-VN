import { expect, test, type Page } from '@playwright/test';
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
