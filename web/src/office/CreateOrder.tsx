import { useQueryClient } from '@tanstack/react-query';
import { useForm } from 'react-hook-form';
import { post } from '../lib/api';
import type { Order } from '../lib/types';
import { Dialog, Field, say, useBusy } from '../ui/kit';
import { COVER, fromLocal, isoDay, PRIORITY, SERVICE } from '../ui/labels';
import { useCatalog } from './OfficeApp';

interface Form { customerId: string; siteId: string; assetId: string; contractId: string; title: string; description: string; priority: string; sourceRef: string; serviceKind: string; coverage: string; date: string; start: string; end: string }

export function CreateOrder({ onClose, onDone }: { onClose: () => void; onDone: (id: string) => void }) {
  const catalog = useCatalog(); const client = useQueryClient(); const [busy, run] = useBusy();
  const { register, handleSubmit, watch, setValue, formState: { errors } } = useForm<Form>({ defaultValues: { customerId: '', siteId: '', assetId: '', contractId: '', title: '', description: '', priority: 'normal', sourceRef: '', serviceKind: 'Repair', coverage: 'Billable', date: isoDay(Date.now()), start: '08:00', end: '10:00' } });
  const customerId = watch('customerId'), siteId = watch('siteId'), coverage = watch('coverage');
  const c = catalog.data;
  const sites = c?.sites?.filter((s) => s.customerId === customerId) ?? [];
  const save = handleSubmit((v) => void run(async () => {
    const id = crypto.randomUUID();
    await post<Order>('/work-orders', {
      id, customerId: v.customerId, siteId: v.siteId, assetId: v.assetId || null, contractId: v.contractId || null, title: v.title, description: v.description || null, priority: v.priority, sourceRef: v.sourceRef || null, serviceKind: v.serviceKind, coverage: v.coverage,
      scheduledStart: v.date ? fromLocal(v.date, v.start) : null, scheduledEnd: v.date ? fromLocal(v.date, v.end) : null,
    });
    await client.invalidateQueries({ queryKey: ['orders'] });
    say('Đã tạo phiếu'); onDone(id);
  }));
  const need = 'Trường này là bắt buộc';
  return (
    <Dialog title="Tạo phiếu công việc" onClose={onClose} foot={<button className="btn primary" disabled={busy} onClick={() => void save()}>Tạo phiếu</button>}>
      <form className="dlg-body stack" onSubmit={(e) => { e.preventDefault(); void save(); }}>
        <div className="cols">
          <Field label="Khách hàng" error={errors.customerId?.message}><select {...register('customerId', { required: need, onChange: () => { setValue('siteId', ''); setValue('assetId', ''); setValue('contractId', ''); } })} aria-invalid={!!errors.customerId}><option value="">Chọn khách hàng</option>{c?.customers?.map((x) => <option key={x.id} value={x.id}>{x.name}</option>)}</select></Field>
          <Field label="Địa điểm" error={errors.siteId?.message}><select {...register('siteId', { required: need, onChange: () => setValue('assetId', '') })} aria-invalid={!!errors.siteId} disabled={!customerId}><option value="">Chọn địa điểm</option>{sites.map((x) => <option key={x.id} value={x.id}>{x.name}, {x.address}</option>)}</select></Field>
          <Field label="Thiết bị"><select {...register('assetId')} disabled={!siteId}><option value="">Chưa xác định</option>{c?.assets?.filter((a) => a.siteId === siteId).map((x) => <option key={x.id} value={x.id}>{x.code}, {x.name}</option>)}</select></Field>
        </div>
        <Field label="Yêu cầu" error={errors.title?.message}><input maxLength={200} placeholder="Ví dụ: Máy báo lỗi E3 và rung" {...register('title', { required: need, validate: (v) => !!v.trim() || need })} aria-invalid={!!errors.title} /></Field>
        <Field label="Mô tả thêm"><textarea maxLength={4000} {...register('description')} /></Field>
        <div className="cols">
          <Field label="Loại dịch vụ"><select {...register('serviceKind')}>{Object.entries(SERVICE).map(([k, v]) => <option key={k} value={k}>{v}</option>)}</select></Field>
          <Field label="Cách tính phí"><select {...register('coverage')}>{Object.entries(COVER).map(([k, v]) => <option key={k} value={k}>{v}</option>)}</select></Field>
          {coverage === 'Contract' && <Field label="Hợp đồng" error={errors.contractId?.message}><select {...register('contractId', { validate: (v, f) => f.coverage !== 'Contract' || !!v || need })}><option value="">Chọn hợp đồng</option>{c?.contracts?.filter((x) => x.customerId === customerId).map((x) => <option key={x.id} value={x.id}>{x.code}, {x.scope}</option>)}</select></Field>}
          <Field label="Mức độ"><select {...register('priority')}>{Object.entries(PRIORITY).map(([k, v]) => <option key={k} value={k}>{v}</option>)}</select></Field>
          <Field label="Nguồn yêu cầu" hint="Điện thoại, Zalo, mã tin nhắn"><input maxLength={200} {...register('sourceRef')} /></Field>
        </div>
        <div className="cols">
          <Field label="Ngày hẹn" hint="Để trống nếu chưa xếp lịch"><input type="date" {...register('date')} /></Field>
          <Field label="Từ"><input type="time" {...register('start')} /></Field>
          <Field label="Đến" error={errors.end?.message}><input type="time" {...register('end', { validate: (v, f) => !f.date || v > f.start || 'Giờ kết thúc phải sau giờ bắt đầu' })} aria-invalid={!!errors.end} /></Field>
        </div>
        <button className="sr" type="submit" tabIndex={-1}>Tạo phiếu</button>
      </form>
    </Dialog>
  );
}
