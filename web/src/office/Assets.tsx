import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useForm } from 'react-hook-form';
import { ApiError, get, post } from '../lib/api';
import type { Me, WoStatus } from '../lib/types';
import { Dialog, Field, say, Tag, useBusy } from '../ui/kit';
import { qty, stamp, WO } from '../ui/labels';
import { canDispatch, useCatalog } from './OfficeApp';

export function Assets({ me, open }: { me: Me; open: (id: string) => void }) {
  const { data: c, error } = useCatalog();
  const [sel, setSel] = useState<string | null>(null);
  const [adding, setAdding] = useState<'asset' | 'customer' | null>(null);
  const site = new Map(c?.sites?.map((s) => [s.id, s])), cust = new Map(c?.customers?.map((x) => [x.id, x]));
  const a = c?.assets?.find((x) => x.id === sel);
  return (
    <>
      <div className="row between"><h1>Thiết bị</h1>{canDispatch(me) && <div className="row"><button className="btn" onClick={() => setAdding('customer')}>Thêm khách và địa điểm</button><button className="btn primary" onClick={() => setAdding('asset')}>Thêm thiết bị</button></div>}</div>
      {error && <p className="note bad" role="alert">{error.message}</p>}
      <div className="tablewrap"><table className="data"><thead><tr><th>Mã</th><th>Thiết bị</th><th>Serial</th><th>Địa điểm</th><th>Môi chất</th><th className="n">Công suất lạnh</th></tr></thead>
        <tbody>{c?.assets?.map((x) => { const s = site.get(x.siteId); return <tr key={x.id} className="click" onClick={() => setSel(x.id)}><td><button className="link">{x.code}</button></td><td>{x.name}<div className="small soft">{x.model}</div></td><td>{x.serial ?? 'Chưa có'}</td><td>{s?.name}<div className="small soft">{s && cust.get(s.customerId)?.name}</div></td><td>{x.refrigerant ?? 'Không'}</td><td className="n">{x.coolingKw ? `${qty(x.coolingKw)} kW` : ''}</td></tr>; })}</tbody></table></div>
      {a && <History id={a.id} title={`${a.code}, ${a.name}`} qr={a.qrToken} kw={a.coolingKw} refrigerant={a.refrigerant} onClose={() => setSel(null)} open={(id) => { setSel(null); open(id); }} />}
      {adding === 'asset' && <AddAsset onClose={() => setAdding(null)} />}
      {adding === 'customer' && <AddCustomer onClose={() => setAdding(null)} />}
    </>
  );
}

function History({ id, title, qr, kw, refrigerant, onClose, open }: { id: string; title: string; qr: string; kw: number | null; refrigerant: string | null; onClose: () => void; open: (id: string) => void }) {
  const h = useQuery({ queryKey: ['orders', 'asset', id], queryFn: () => get<{ id: string; code: string; title: string; status: WoStatus; completedAt: string | null; completionSummary: string | null }[]>(`/assets/${id}/history`) });
  return <Dialog title={title} onClose={onClose}><div className="dlg-body stack">
    <p>Mã QR: <code>{qr}</code></p>
    {refrigerant && <p className="note">Kỹ thuật viên lắp đặt, bảo dưỡng, sửa chữa thiết bị chứa chất được kiểm soát cần văn bằng hoặc chứng chỉ phù hợp (Điều 28 khoản 4 Nghị định 06/2022, bản hợp nhất 2026).{kw !== null && kw >= 26.5 ? ' Thiết bị từ 26,5 kW: chủ sở hữu có thể thuộc diện đăng ký, báo cáo theo Điều 24. Hãy xác minh với khách.' : ''}</p>}
    <h3>Lịch sử phiếu</h3>
    {h.data?.length === 0 && <p className="soft">Chưa có phiếu nào.</p>}
    <ul className="stack">{h.data?.map((x) => <li key={x.id} className="item"><div className="row between"><button className="link num" onClick={() => open(x.id)}>{x.code}</button><Tag v={WO[x.status]} /></div>{x.title}{x.completedAt && <div className="small soft">Hoàn thành {stamp(x.completedAt)}. {x.completionSummary}</div>}</li>)}</ul>
  </div></Dialog>;
}

function AddAsset({ onClose }: { onClose: () => void }) {
  const { data: c } = useCatalog(); const client = useQueryClient(); const [busy, run] = useBusy();
  const [near, setNear] = useState<{ code: string; name: string; serial: string | null }[] | null>(null);
  const { register, handleSubmit, formState: { errors } } = useForm({ defaultValues: { siteId: '', code: '', name: '', model: '', serial: '', coolingKw: '', refrigerant: '' } });
  const save = (confirmDuplicate: boolean) => handleSubmit((v) => void run(async () => {
    try {
      await post('/assets', { ...v, id: crypto.randomUUID(), model: v.model || null, serial: v.serial || null, refrigerant: v.refrigerant || null, coolingKw: v.coolingKw ? Number(v.coolingKw.replace(',', '.')) : null, confirmDuplicate });
      await client.invalidateQueries({ queryKey: ['catalog'] }); say('Đã thêm thiết bị'); onClose();
    } catch (e) { if (e instanceof ApiError && e.code === 'possible_duplicate') setNear(e.detail.candidates); else throw e; }
  }))();
  return <Dialog title="Thêm thiết bị" onClose={onClose} foot={near ? <button className="btn primary" disabled={busy} onClick={() => void save(true)}>Vẫn tạo thiết bị mới</button> : <button className="btn primary" disabled={busy} onClick={() => void save(false)}>Thêm thiết bị</button>}>
    <form className="dlg-body stack" onSubmit={(e) => { e.preventDefault(); void save(!!near); }}>
      {near && <div className="note wait"><strong>Có thiết bị gần giống:</strong> {near.map((n) => `${n.code} ${n.name}${n.serial ? `, serial ${n.serial}` : ''}`).join('; ')}</div>}
      <Field label="Địa điểm" error={errors.siteId?.message}><select {...register('siteId', { required: 'Chọn địa điểm' })}><option value="">Chọn địa điểm</option>{c?.sites?.map((s) => <option key={s.id} value={s.id}>{s.name}, {s.address}</option>)}</select></Field>
      <div className="cols"><Field label="Mã thiết bị" error={errors.code?.message}><input maxLength={60} {...register('code', { required: 'Nhập mã' })} /></Field><Field label="Tên" error={errors.name?.message}><input maxLength={240} {...register('name', { required: 'Nhập tên' })} /></Field><Field label="Model"><input maxLength={120} {...register('model')} /></Field><Field label="Serial"><input maxLength={80} {...register('serial')} /></Field>
        <Field label="Công suất lạnh (kW)" error={errors.coolingKw?.message}><input inputMode="decimal" {...register('coolingKw', { pattern: { value: /^\d+([.,]\d+)?$/, message: 'Nhập một số' } })} /></Field><Field label="Môi chất"><input maxLength={40} placeholder="R32, R410A" {...register('refrigerant')} /></Field></div>
    </form></Dialog>;
}

function AddCustomer({ onClose }: { onClose: () => void }) {
  const client = useQueryClient(); const [busy, run] = useBusy();
  const { register, handleSubmit, formState: { errors } } = useForm({ defaultValues: { name: '', phone: '', taxCode: '', billingAddress: '', site: '', address: '', accessNote: '' } });
  const save = handleSubmit((v) => void run(async () => {
    const id = crypto.randomUUID();
    await post('/customers', { id, name: v.name, phone: v.phone || null, taxCode: v.taxCode || null, billingAddress: v.billingAddress || null });
    await post('/sites', { id: crypto.randomUUID(), customerId: id, name: v.site, address: v.address, accessNote: v.accessNote || null });
    await client.invalidateQueries({ queryKey: ['catalog'] }); say('Đã thêm khách hàng'); onClose();
  }));
  const need = { required: 'Trường này là bắt buộc' };
  return <Dialog title="Thêm khách và địa điểm" onClose={onClose} foot={<button className="btn primary" disabled={busy} onClick={() => void save()}>Lưu</button>}>
    <form className="dlg-body stack" onSubmit={(e) => { e.preventDefault(); void save(); }}>
      <div className="cols"><Field label="Tên khách hàng" error={errors.name?.message}><input maxLength={240} {...register('name', need)} /></Field><Field label="Điện thoại"><input maxLength={40} {...register('phone')} /></Field><Field label="Mã số thuế"><input maxLength={20} {...register('taxCode')} /></Field></div>
      <Field label="Địa chỉ xuất hóa đơn"><input maxLength={500} {...register('billingAddress')} /></Field>
      <div className="cols"><Field label="Tên địa điểm" error={errors.site?.message}><input maxLength={240} {...register('site', need)} /></Field><Field label="Địa chỉ làm việc" error={errors.address?.message}><input maxLength={500} {...register('address', need)} /></Field></div>
      <Field label="Ghi chú ra vào"><input maxLength={1000} {...register('accessNote')} /></Field>
    </form></Dialog>;
}
