// Chỉ cache vỏ ứng dụng. Dữ liệu nghiệp vụ nằm trong IndexedDB theo từng tài khoản và không bao giờ vào cache này.
const VERSION = '__VERSION__';
const URLS = __URLS__;
const CACHE = 'fsvn-shell-' + VERSION;

self.addEventListener('install', (e) => {
  e.waitUntil(caches.open(CACHE).then((c) => c.addAll(URLS.map((u) => new Request(u, { cache: 'reload' })))));
});
self.addEventListener('activate', (e) => {
  e.waitUntil(
    caches.keys().then((ks) => Promise.all(ks.filter((k) => k.startsWith('fsvn-shell-') && k !== CACHE).map((k) => caches.delete(k)))).then(() => self.clients.claim()),
  );
});
self.addEventListener('message', (e) => { if (e.data === 'activate') self.skipWaiting(); });
self.addEventListener('fetch', (e) => {
  const url = new URL(e.request.url);
  if (e.request.method !== 'GET' || url.origin !== location.origin || url.pathname.startsWith('/api') || url.pathname === '/healthz') return;
  if (e.request.mode === 'navigate') {
    // Ưu tiên bản đã cache cùng phiên bản với script để không trộn hai bản build.
    e.respondWith(caches.match('/', { cacheName: CACHE }).then((r) => r || fetch(e.request)));
    return;
  }
  e.respondWith(caches.match(e.request, { cacheName: CACHE }).then((r) => r || fetch(e.request)));
});
