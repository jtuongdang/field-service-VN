import { useLiveQuery } from 'dexie-react-hooks';
import { NOTE } from '../ui/labels';
import { useStore } from './store';

export const kindNames = (kinds: string[]) => [...new Set(kinds)].map((k) => (NOTE[k] ?? k).toLowerCase()).join(', ');

export const useRemovals = () => { const { store } = useStore(); return useLiveQuery(() => store.removals(), [store]) ?? []; };

/** Báo phần chưa tới máy chủ đã bị bỏ, theo từng phiếu, cho tới khi người dùng xác nhận đã đọc. */
export function Removed({ only }: { only?: string }) {
  const { store } = useStore();
  const list = useRemovals().filter((r) => !only || r.workOrderId === only);
  return <>{list.map((r) => (
    <div key={r.workOrderId} className="note bad stack-s" role="status">
      <strong>Phiếu {r.code ?? 'không còn trên máy'}: có nội dung chưa tới máy chủ đã bị bỏ</strong>
      {r.reviews > 0 && <span>Đã dọn gợi ý từ bản ghi không còn khả dụng: {r.reviews} ghi chú đã duyệt.</span>}
      {r.notes > 0 && <span>Đã bỏ ghi nhận cũ không xác định được nguồn: {r.notes} ghi chú.</span>}
      {r.kinds.length > 0 && <span>Loại nội dung: {kindNames(r.kinds)}. Hãy kiểm tra phiếu và nhập lại từ nguồn độc lập nếu cần.</span>}
      {r.audio > 0 && <span>Đã xóa {r.audio} bản ghi âm vì phiếu không còn trên máy này hoặc bản ghi không còn được phép dùng.</span>}
      <button className="btn" style={{ justifySelf: 'start' }} onClick={() => void store.acknowledge(r.workOrderId)}>Đã hiểu</button>
    </div>))}</>;
}
