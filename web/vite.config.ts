import { createHash } from 'node:crypto';
import { readFileSync } from 'node:fs';
import react from '@vitejs/plugin-react';
import type { Plugin } from 'vite';
import { defineConfig } from 'vitest/config';

/** Sinh sw.js kèm danh sách tệp của đúng bản build, nên lần mở sau chạy được khi mất mạng. */
function serviceWorker(): Plugin {
  return {
    name: 'fsvn-sw',
    apply: 'build',
    generateBundle(_, bundle) {
      const files = Object.keys(bundle).filter((f) => !f.endsWith('.map') && f !== 'index.html' && !/-(cyrillic|greek|latin-ext)-/.test(f) && !f.endsWith('.woff'));
      const urls = ['/', '/manifest.webmanifest', '/icon-192.png', ...files.map((f) => '/' + f)];
      const version = createHash('sha256').update(urls.join()).update(readFileSync('index.html')).digest('hex').slice(0, 12);
      const source = readFileSync('src/sw.js', 'utf8').replace('__VERSION__', version).replace('__URLS__', JSON.stringify(urls));
      this.emitFile({ type: 'asset', fileName: 'sw.js', source });
    },
  };
}

const api = process.env.FSVN_API ?? 'http://127.0.0.1:5187';
export default defineConfig({
  plugins: [react(), serviceWorker()],
  server: { host: '127.0.0.1', port: 5173, proxy: { '/api': { target: api, changeOrigin: true, headers: { origin: api } } } },
  build: { target: 'es2022', sourcemap: false, assetsInlineLimit: 0 },
  test: { include: ['src/**/*.test.ts'], environment: 'node' },
});
