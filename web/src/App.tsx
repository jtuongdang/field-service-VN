import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { lazy, Suspense, useCallback, useEffect, useState } from 'react';
import { ApiError, finishSignOut, lastIdentity, me, OFFLINE_WINDOW_MS, OfflineError, signIn, signOut } from './lib/api';
import type { Identity, Me } from './lib/types';
import { TechApp } from './tech/TechApp';
import { Field, Toasts, useBusy } from './ui/kit';

const OfficeApp = lazy(() => import('./office/OfficeApp').then((m) => ({ default: m.OfficeApp })));
const queries = new QueryClient({ defaultOptions: { queries: { staleTime: 5000, retry: (n, e) => n < 2 && !(e instanceof ApiError && e.status < 500) } } });

type State = { at: 'loading' } | { at: 'login'; note: string | null } | { at: 'offline'; expired: boolean } | { at: 'in'; who: Identity; me: Me | null };

function Login({ note, onDone }: { note: string | null; onDone: () => void }) {
  const [busy, run] = useBusy();
  const [error, setError] = useState<string | null>(null);
  return (
    <div className="login">
      <form onSubmit={(e) => {
        e.preventDefault();
        const f = new FormData(e.currentTarget);
        setError(null);
        void run(async () => {
          try { await signIn(String(f.get('login')), String(f.get('password'))); onDone(); }
          catch (x) { setError(x instanceof Error ? x.message : 'Không đăng nhập được.'); }
        });
      }}>
        <div className="stack-s"><h1>FieldService VN</h1><p className="soft">Điều phối và ghi nhận dịch vụ hiện trường</p></div>
        {note && <p className="note wait">{note}</p>}
        <Field label="Tên đăng nhập"><input name="login" autoComplete="username" autoCapitalize="none" required autoFocus /></Field>
        <Field label="Mật khẩu"><input name="password" type="password" autoComplete="current-password" required /></Field>
        {error && <p className="note bad" role="alert">{error}</p>}
        <button className="btn primary" disabled={busy}>{busy ? 'Đang đăng nhập…' : 'Đăng nhập'}</button>
      </form>
    </div>
  );
}

export function App() {
  const [s, set] = useState<State>({ at: 'loading' });
  const [update, setUpdate] = useState<ServiceWorker | null>(null);

  const load = useCallback(async () => {
    if (await finishSignOut()) return set({ at: 'login', note: null });
    const last = lastIdentity();
    try {
      const m = await me();
      set({ at: 'in', me: m, who: { userId: m.user.id, name: m.user.name, role: m.user.role, tenantId: m.tenant.id, tenantName: m.tenant.name, onlineAt: Date.now() } });
    } catch (e) {
      if (e instanceof OfflineError) {
        const fresh = last?.role === 'Technician' && Date.now() - last.onlineAt < OFFLINE_WINDOW_MS;
        set(fresh ? { at: 'in', who: last, me: null } : { at: 'offline', expired: !!last && last.role === 'Technician' });
      } else set({ at: 'login', note: null });
    }
  }, []);
  useEffect(() => { void load(); }, [load]);
  useEffect(() => {
    const f = (e: Event) => setUpdate((e as CustomEvent<ServiceWorker>).detail);
    window.addEventListener('fsvn-update', f);
    return () => window.removeEventListener('fsvn-update', f);
  }, []);

  const logout = async () => { await signOut(); queries.clear(); set({ at: 'login', note: null }); };

  return (
    <QueryClientProvider client={queries}>
      {update && (
        <div className="banner row between"><span>Có bản mới của ứng dụng.</span>
          <button className="btn" onClick={() => { navigator.serviceWorker.addEventListener('controllerchange', () => location.reload(), { once: true }); update.postMessage('activate'); }}>Tải bản mới</button></div>
      )}
      {s.at === 'loading' && <div className="login soft">Đang mở…</div>}
      {s.at === 'login' && <Login note={s.note} onDone={() => void load()} />}
      {s.at === 'offline' && (
        <div className="login"><div className="stack">
          <h1>Không có kết nối</h1>
          <p>{s.expired ? 'Đã quá thời gian được mở dữ liệu ngoại tuyến. Kết nối mạng và đăng nhập lại. Dữ liệu chưa gửi vẫn nằm trên máy.' : 'Kiểm tra mạng rồi thử lại. Làm việc ngoại tuyến chỉ có trên tài khoản kỹ thuật viên đã tải ca.'}</p>
          <button className="btn primary" onClick={() => void load()}>Thử lại</button>
        </div></div>
      )}
      {s.at === 'in' && (s.who.role === 'Technician'
        ? <TechApp key={s.who.userId} who={s.who} me={s.me} onLogout={logout} onNeedLogin={(note) => set({ at: 'login', note })} />
        : s.me ? <Suspense fallback={<div className="login soft">Đang mở…</div>}><OfficeApp me={s.me} onLogout={logout} /></Suspense> : null)}
      <Toasts />
    </QueryClientProvider>
  );
}
