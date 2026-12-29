import { useFieldArray, useForm } from 'react-hook-form';
import { parseMeasure } from '../lib/canonical';
import { netMaterials } from '../lib/project';
import type { Order, Quote } from '../lib/types';
import { Field } from '../ui/kit';
import { addDays, isoDay, money } from '../ui/labels';
import { useCatalog } from './OfficeApp';

interface Line { sku: string; kind: string; description: string; unit: string; quantity: string; unitPrice: string; discountPercent: string; taxRate: string }
interface Form { validUntil: string; discountAmount: string; paymentTerms: string; warrantyTerms: string; lines: Line[] }
const dec = (n: number) => String(n).replace('.', ',');
const num = (s: string) => parseMeasure(s || '0');

export function QuoteEditor({ order, base, save, onCancel, busy }: { order: Order; base: Quote | null; save: (b: unknown) => Promise<void>; onCancel: () => void; busy: boolean }) {
  const price = useCatalog().data?.priceList;
  const blank: Line = { sku: '', kind: 'labor', description: '', unit: '', quantity: '1', unitPrice: '0', discountPercent: '0', taxRate: '' };
  const used = netMaterials(order.materials).map((m): Line => ({ ...blank, sku: m.sku, kind: 'material', description: m.name, unit: m.unit, quantity: dec(m.quantity), unitPrice: String(price?.items.find((p) => p.sku === m.sku)?.price ?? 0) }));
  const { register, control, handleSubmit, setValue, watch, formState: { errors } } = useForm<Form>({
    defaultValues: {
      validUntil: addDays(isoDay(Date.now()), 15), discountAmount: base ? String(base.discountAmount) : '0', paymentTerms: base?.paymentTerms ?? 'Thanh toán trong 7 ngày sau khi nghiệm thu.', warrantyTerms: base?.warrantyTerms ?? '',
      lines: base ? base.lines.map((l) => ({ sku: l.sku ?? '', kind: l.kind, description: l.description, unit: l.unit, quantity: dec(l.quantity), unitPrice: String(l.unitPrice), discountPercent: dec(l.discountPercent), taxRate: l.taxRate === null ? '' : dec(l.taxRate) })) : used.length ? used : [blank],
    },
  });
  const { fields, append, remove } = useFieldArray({ control, name: 'lines' });
  const v = watch();
  const est = v.lines.reduce((s, l) => s + Math.round((num(l.quantity) ?? 0) * (num(l.unitPrice) ?? 0) * (1 - (num(l.discountPercent) ?? 0) / 100)), 0);
  const off = v.lines.filter((l) => l.sku && price?.items.some((p) => p.sku === l.sku && p.price !== num(l.unitPrice)));
  const n = (msg: string, ok: (x: number) => boolean = (x) => x >= 0) => ({ validate: (s: string) => { const x = num(s); return (x !== null && ok(x)) || msg; } });
  const submit = handleSubmit((f) => save({
    id: crypto.randomUUID(), validUntil: f.validUntil, discountAmount: num(f.discountAmount), paymentTerms: f.paymentTerms || null, warrantyTerms: f.warrantyTerms || null,
    lines: f.lines.map((l) => ({ kind: l.kind, sku: l.sku || null, description: l.description, unit: l.unit, quantity: num(l.quantity), unitPrice: num(l.unitPrice), discountPercent: num(l.discountPercent), taxRate: l.taxRate.trim() ? num(l.taxRate) : null })),
  }));
  return (
    <form className="stack" onSubmit={(e) => { e.preventDefault(); void submit(); }}>
      <h3>{base ? `Phiên bản ${base.versionNo + 1} của ${base.code}` : 'Báo giá mới'}</h3>
      {price && <p className="small soft">{price.name}, phiên bản {price.version}, hiệu lực từ {price.effectiveFrom.split('-').reverse().join('/')}. Để trống thuế suất nếu kế toán chưa xác định.</p>}
      <div className="lines">{fields.map((f, i) => {
        const e = errors.lines?.[i];
        return <div className="l" key={f.id}>
          <Field label="Diễn giải" error={e?.description?.message}><input list="gia" {...register(`lines.${i}.description`, { required: 'Nhập diễn giải', onChange: (x) => { const p = price?.items.find((q) => q.name === x.target.value); if (p) { setValue(`lines.${i}.sku`, p.sku); setValue(`lines.${i}.kind`, p.kind); setValue(`lines.${i}.unit`, p.unit); setValue(`lines.${i}.unitPrice`, String(p.price)); if (p.taxRate !== null) setValue(`lines.${i}.taxRate`, dec(p.taxRate)); } } })} /></Field>
          <Field label="Số lượng" error={e?.quantity?.message}><input inputMode="decimal" {...register(`lines.${i}.quantity`, n('Lớn hơn 0', (x) => x > 0))} /></Field><Field label="Đơn vị" error={e?.unit?.message}><input {...register(`lines.${i}.unit`, { required: 'Nhập' })} /></Field>
          <Field label="Đơn giá" error={e?.unitPrice?.message}><input inputMode="numeric" {...register(`lines.${i}.unitPrice`, n('Không hợp lệ'))} /></Field><Field label="Giảm %" error={e?.discountPercent?.message}><input inputMode="decimal" {...register(`lines.${i}.discountPercent`, n('0–100', (x) => x >= 0 && x <= 100))} /></Field><Field label="Thuế %" error={e?.taxRate?.message}><input inputMode="decimal" {...register(`lines.${i}.taxRate`, n('0–100', (x) => x >= 0 && x <= 100))} /></Field>
          <button type="button" className="btn" aria-label={`Xóa dòng ${i + 1}`} disabled={fields.length === 1} onClick={() => remove(i)}>×</button></div>;
      })}</div>
      <datalist id="gia">{price?.items.map((p) => <option key={p.sku} value={p.name} />)}</datalist>
      <div><button type="button" className="btn" onClick={() => append(blank)}>Thêm dòng</button></div>
      {off.length > 0 && <p className="note wait">Giá khác bảng giá: {off.map((l) => l.description).join('; ')}. Người duyệt cần xem lại.</p>}
      <div className="cols"><Field label="Giảm giá chung (đồng)" error={errors.discountAmount?.message}><input inputMode="numeric" {...register('discountAmount', n('Không vượt tạm tính', (x) => x >= 0 && x <= est && Number.isInteger(x)))} /></Field><Field label="Hiệu lực đến"><input type="date" {...register('validUntil', { required: true })} /></Field></div>
      <div className="cols"><Field label="Điều kiện thanh toán"><textarea maxLength={1000} {...register('paymentTerms')} /></Field><Field label="Bảo hành"><textarea maxLength={1000} {...register('warrantyTerms')} /></Field></div>
      <p className="num">Tạm tính trước thuế: <strong>{money(est)}</strong>. Máy chủ tính lại tổng và thuế khi lưu.</p>
      <div className="row"><button className="btn primary" disabled={busy}>Lưu báo giá nháp</button><button type="button" className="btn" onClick={onCancel}>Bỏ qua</button></div>
    </form>
  );
}
