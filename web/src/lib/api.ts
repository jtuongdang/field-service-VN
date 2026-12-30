import type { Identity, Me } from './types';

export class ApiError extends Error {
  constructor(public status: number, public code: string, message: string, public detail: any, public requestId: string | null) { super(message); }
}
/** Không tới được máy chủ. Khác với lỗi máy chủ trả về. */
export class OfflineError extends Error { constructor() { super('Không kết nối được máy chủ.'); } }

let csrf = '';
const IDENTITY = 'fsvn.identity';
/** Thời gian được mở dữ liệu đã tải khi mất mạng, tính từ lần xác thực gần nhất. */
export const OFFLINE_WINDOW_MS = 16 * 3600_000;

/** Hủy khi hết giờ hoặc khi nơi gọi yêu cầu. Không dùng AbortSignal.any vì Safari trước 17.4 và Chrome trước 116 chưa có. */
function limit(timeout: number, cancel?: AbortSignal): AbortSignal {
  const deadline = AbortSignal.timeout(timeout);
  if (!cancel) return deadline;
  const both = new AbortController();
  for (const s of [cancel, deadline]) {
    if (s.aborted) both.abort(s.reason);
    else s.addEventListener('abort', () => both.abort(s.reason), { once: true, signal: both.signal });
  }
  return both.signal;
}

export async function call<T>(method: string, path: string, body?: unknown, timeout = 30_000, cancel?: AbortSignal): Promise<T> {
  let r: Response;
  const signal = limit(timeout, cancel);
  try {
    r = await fetch('/api/v1' + path, {
      method, credentials: 'same-origin', cache: 'no-store', signal,
      headers: { ...(csrf ? { 'X-CSRF-Token': csrf } : {}), ...(body instanceof ArrayBuffer ? { 'Content-Type': 'application/octet-stream' } : body !== undefined ? { 'Content-Type': 'application/json' } : {}) },
      body: body === undefined ? undefined : body instanceof ArrayBuffer ? body : JSON.stringify(body),
    });
  } catch { throw new OfflineError(); }
  if (r.status === 502 || r.status === 503 || r.status === 504) {
    const p = await r.json().catch(() => null);
    if (!p?.code) throw new OfflineError();
    throw new ApiError(r.status, p.code, p.title, p.detail, p.requestId);
  }
  if (!r.ok) {
    const p = await r.json().catch(() => null);
    const fallback = r.status === 401 ? 'Phiên đăng nhập đã hết hạn.' : r.status === 429 ? 'Thao tác quá nhanh. Chờ một phút rồi thử lại.' : 'Yêu cầu không thực hiện được.';
    throw new ApiError(r.status, p?.code ?? 'http_' + r.status, p?.title ?? fallback, p?.detail ?? null, p?.requestId ?? null);
  }
  if (r.status === 204) return undefined as T;
  return (r.headers.get('content-type') ?? '').includes('json') ? r.json() : (r as unknown as T);
}
export const get = <T>(p: string) => call<T>('GET', p);
export const post = <T>(p: string, b: unknown = {}) => call<T>('POST', p, b);

export async function me(): Promise<Me> {
  const m = await call<Me>('GET', '/me', undefined, 8000);
  csrf = m.csrf;
  const id: Identity = { userId: m.user.id, name: m.user.name, role: m.user.role, tenantId: m.tenant.id, tenantName: m.tenant.name, onlineAt: Date.now() };
  localStorage.setItem(IDENTITY, JSON.stringify(id));
  return m;
}
export function lastIdentity(): Identity | null {
  try { return JSON.parse(localStorage.getItem(IDENTITY) ?? 'null'); } catch { return null; }
}
export function forgetIdentity() { localStorage.removeItem(IDENTITY); csrf = ''; }

const SIGNOUT = 'fsvn.signout';
/** Đăng xuất. Nếu đang mất mạng thì nhớ lại để hủy phiên ở lần có mạng kế tiếp, trước mọi việc khác. */
export async function signOut(): Promise<void> {
  localStorage.setItem(SIGNOUT, '1');
  forgetIdentity();
  await finishSignOut();
}
/** Trả về true nếu còn phiên cần hủy hoặc vừa hủy xong, khi đó phải hiện màn hình đăng nhập. */
export async function finishSignOut(): Promise<boolean> {
  if (!localStorage.getItem(SIGNOUT)) return false;
  try { await me(); await post('/auth/logout'); localStorage.removeItem(SIGNOUT); }
  catch (e) { if (e instanceof ApiError && e.status === 401) localStorage.removeItem(SIGNOUT); }
  forgetIdentity();
  return true;
}
export async function signIn(login: string, password: string): Promise<void> {
  await post('/auth/login', { login, password });
  localStorage.removeItem(SIGNOUT);
}

export async function download(path: string, body: unknown): Promise<void> {
  const r = await call<Response>('POST', path, body, 90_000);
  const blob = await r.blob();
  const name = /filename="?([^";]+)/.exec(r.headers.get('content-disposition') ?? '')?.[1] ?? 'tai-lieu';
  const url = URL.createObjectURL(blob);
  const a = Object.assign(document.createElement('a'), { href: url, download: name });
  document.body.append(a); a.click(); a.remove();
  setTimeout(() => URL.revokeObjectURL(url), 60_000);
}
