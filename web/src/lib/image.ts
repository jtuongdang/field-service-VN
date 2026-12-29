export const MAX_IMAGE = 8 * 1024 * 1024;
export const MAX_AUDIO = 10 * 1024 * 1024;
export const MAX_SECONDS = 60;

/** Vẽ lại ảnh qua canvas: giảm dung lượng và loại EXIF/GPS trước khi lưu hay gửi. */
export async function prepareImage(file: Blob, max = 2000): Promise<{ data: ArrayBuffer; mime: string }> {
  if (file.size > 40 * 1024 * 1024) throw new Error('Ảnh quá lớn. Chọn ảnh dưới 40 MB.');
  let bmp: ImageBitmap;
  try { bmp = await createImageBitmap(file, { imageOrientation: 'from-image' }); }
  catch { throw new Error('Không đọc được ảnh. Dùng ảnh JPEG hoặc PNG, hoặc nhập tay.'); }
  const k = Math.min(1, max / Math.max(bmp.width, bmp.height));
  const c = document.createElement('canvas');
  c.width = Math.max(1, Math.round(bmp.width * k)); c.height = Math.max(1, Math.round(bmp.height * k));
  c.getContext('2d')!.drawImage(bmp, 0, 0, c.width, c.height);
  bmp.close();
  const out = await new Promise<Blob | null>((r) => c.toBlob(r, 'image/jpeg', 0.82));
  if (!out) throw new Error('Không nén được ảnh.');
  if (out.size > MAX_IMAGE) throw new Error('Ảnh sau khi nén vẫn vượt 8 MB.');
  return { data: await out.arrayBuffer(), mime: 'image/jpeg' };
}
