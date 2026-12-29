import { useLiveQuery } from 'dexie-react-hooks';
import { createContext, useCallback, useContext, useEffect, useRef, useState } from 'react';
import { isQuotaError } from '../lib/db';
import { project } from '../lib/project';
import type { FieldStore } from '../lib/sync';
import type { Me, Order } from '../lib/types';
import { say, warn } from '../ui/kit';

export const Ctx = createContext<{ store: FieldStore; me: Me | null; name: string }>(null!);
export const useStore = () => useContext(Ctx);

export function useOrders(): { order: Order; revoked: boolean; waiting: number; attention: number }[] | undefined {
  const { store } = useStore();
  return useLiveQuery(async () => {
    const [orders, items] = await Promise.all([store.db.orders.toArray(), store.db.outbox.toArray()]);
    return orders.map((s) => {
      const mine = items.filter((i) => i.workOrderId === s.id);
      return { order: project(s.order, mine), revoked: !!s.revoked, waiting: mine.filter((i) => i.status !== 'applied').length, attention: mine.filter((i) => i.status === 'attention').length };
    }).sort((a, b) => (a.order.scheduledStart ?? '9').localeCompare(b.order.scheduledStart ?? '9'));
  }, [store]);
}

/** Lưu xong trên máy mới báo thành công. */
export async function saved(f: () => Promise<unknown>, message = 'Đã lưu trên máy'): Promise<boolean> {
  try { await f(); say(message); return true; }
  catch (e) { warn(isQuotaError(e) ? 'Máy không đủ dung lượng nên chưa lưu được. Dữ liệu đã lưu trước đó vẫn còn. Đồng bộ hoặc giải phóng bộ nhớ rồi thử lại.' : e); return false; }
}

/** Nội dung đang nhập được giữ qua lần tải lại hoặc tắt ứng dụng. */
export function useDraft(key: string): [string, (v: string) => void, () => Promise<void>] {
  const { store } = useStore();
  const [v, set] = useState('');
  const touched = useRef(false);
  useEffect(() => { let on = true; void store.db.drafts.get(key).then((d) => { if (on && d && !touched.current) set(d.value as string); }); return () => { on = false; }; }, [store, key]);
  const change = useCallback((x: string) => { touched.current = true; set(x); void store.db.drafts.put({ key, value: x, at: Date.now() }).catch(warn); }, [store, key]);
  const clear = useCallback(async () => { set(''); await store.db.drafts.delete(key); }, [store, key]);
  return [v, change, clear];
}

export function useFileUrl(id: string | null, remote: boolean): string | null {
  const { store } = useStore();
  const [url, set] = useState<string | null>(null);
  useEffect(() => {
    let on = true, made: string | null = null;
    if (id) void store.db.files.get(id).then((f) => {
      if (!on) return;
      if (f) { made = URL.createObjectURL(new Blob([f.data], { type: f.mime })); set(made); } else set(remote ? `/api/v1/media/${id}` : null);
    });
    return () => { on = false; if (made) URL.revokeObjectURL(made); };
  }, [store, id, remote]);
  return url;
}
