import Dexie, { type Table } from 'dexie';
import type { Catalog, Order } from './types';

export type ItemStatus = 'pending' | 'sending' | 'applied' | 'attention';
export interface OutboxItem {
  seq?: number; id: string; kind: 'op' | 'media'; workOrderId: string; type: string; baseVersion: number | null; capturedAt: string;
  /** Phiên bản máy chủ đã chọn khi giải quyết xung đột, có thể mới hơn bản đang lưu trên máy. */
  acceptedVersion?: number;
  /** Mọi mục cục bộ phải xong trước mục này, gồm cả tệp. */
  after: string[];
  payload: Record<string, unknown>; status: ItemStatus; attempts: number; appliedAt: number | null;
  error: { status: string; code: string | null; message: string; detail: unknown } | null;
}
/** Tệp lưu dạng ArrayBuffer: tránh lỗi lưu Blob trong IndexedDB trên một số bản WebKit. */
export interface LocalFile { id: string; workOrderId: string; mime: string; data: ArrayBuffer; createdAt: number }
export interface StoredOrder { id: string; order: Order; revoked: 0 | 1 }

export class FieldDb extends Dexie {
  meta!: Table<{ key: string; value: unknown }, string>;
  orders!: Table<StoredOrder, string>;
  outbox!: Table<OutboxItem, number>;
  files!: Table<LocalFile, string>;
  drafts!: Table<{ key: string; value: unknown; at: number }, string>;

  constructor(name: string) {
    // durability strict: giao dịch chỉ báo xong khi dữ liệu đã được đẩy xuống ổ lưu trữ.
    super(name, { chromeTransactionDurability: 'strict' });
    this.version(1).stores({ meta: 'key', orders: 'id', outbox: '++seq, &id, workOrderId, status', files: 'id, workOrderId', drafts: 'key' });
  }
  async get<T>(key: string): Promise<T | undefined> { return (await this.meta.get(key))?.value as T | undefined; }
  set(key: string, value: unknown) { return this.meta.put({ key, value }); }
  catalog() { return this.get<Catalog>('catalog'); }
}

/** Mỗi tài khoản của mỗi doanh nghiệp có một cơ sở dữ liệu riêng trên máy. */
export const dbName = (tenantId: string, userId: string) => `fsvn-${tenantId}-${userId}`;

export function isQuotaError(e: unknown): boolean {
  const x = e as { name?: string; inner?: { name?: string } } | null;
  return x?.name === 'QuotaExceededError' || x?.inner?.name === 'QuotaExceededError';
}
