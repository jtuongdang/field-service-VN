import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import { App } from './App';
import './styles.css';

if (import.meta.env.PROD && 'serviceWorker' in navigator) {
  // Có bản mới thì báo cho người dùng chọn lúc tải lại, tránh mất nội dung đang nhập.
  void navigator.serviceWorker.register('/sw.js').then((r) => {
    const tell = () => { if (r.waiting && navigator.serviceWorker.controller) window.dispatchEvent(new CustomEvent('fsvn-update', { detail: r.waiting })); };
    tell();
    r.addEventListener('updatefound', () => r.installing?.addEventListener('statechange', tell));
  }).catch(() => undefined);
}

createRoot(document.getElementById('root')!).render(<StrictMode><App /></StrictMode>);
