// Chấm bộ gợi ý bằng câu tổng hợp trên bản dev đang chạy. Dùng: node scripts/eval-draft.mjs
import { readFileSync } from 'node:fs';
import { randomUUID as id } from 'node:crypto';
const root = new URL('..', import.meta.url), read = (p) => readFileSync(new URL(p, root), 'utf8');
const base = `http://localhost:${read('.runtime/current-port').trim()}/api/v1`, password = read('.local/demo-password').trim();
async function session(login) {
  const r = await fetch(base + '/auth/login', { method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify({ login, password }) });
  if (!r.ok) throw new Error('Không đăng nhập được ' + login);
  const cookie = r.headers.getSetCookie()[0].split(';')[0], me = await (await fetch(base + '/me', { headers: { cookie } })).json();
  return async (m, p, b) => { const x = await fetch(base + p, { method: m, headers: { cookie, 'content-type': 'application/json', 'x-csrf-token': me.csrf }, body: b && JSON.stringify(b) }); const t = await x.text(); if (!x.ok) throw new Error(p + ' ' + t); return t ? JSON.parse(t) : null; };
}
const office = await session('dieu.phoi'), tech = await session('ky.thuat1');
const cat = await office('GET', '/catalog'), asset = cat.assets.find((a) => a.code === 'HVAC-F01'), site = cat.sites.find((s) => s.id === asset.siteId), t = cat.technicians.find((x) => x.refrigerantCertificate);
const wo = id(), at = Date.now() + 400 * 86400e3 + Math.floor(Math.random() * 1e10), device = id();
await office('POST', '/work-orders', { id: wo, customerId: site.customerId, siteId: site.id, assetId: asset.id, title: 'Chấm bộ gợi ý (câu tổng hợp)', serviceKind: 'Repair', coverage: 'Warranty', scheduledStart: new Date(at), scheduledEnd: new Date(at + 3600e3) });
await office('POST', `/work-orders/${wo}/assign`, { baseVersion: 1, userId: t.id });
await tech('POST', '/devices', { id: device, name: 'eval' });
const { cases } = JSON.parse(read('contracts/draft-eval-cases.json'));
const runs = cases.map(() => id());
const { results } = await tech('POST', '/sync/push', { deviceId: device, ops: cases.map((c, i) => ({ opId: id(), entityId: wo, baseVersion: null, type: 'capture.submit', capturedAt: new Date(), dependsOn: [], payload: { captureId: id(), runId: runs[i], workOrderId: wo, audioAttachmentId: null, imageAttachmentId: null, manualText: c.text } })) });
if (results.some((r) => r.status !== 'applied')) throw new Error(JSON.stringify(results));
const times = [], score = { errorCode: 0, serial: 0, symptom: 0 }, wrong = []; let provider, prev = null;
for (let i = 0; i < runs.length; i++) {
  let r; do { await new Promise((k) => setTimeout(k, 150)); r = await tech('GET', '/extractions/' + runs[i]); } while (r.status === 'Queued' || r.status === 'Running');
  provider = `${r.provider}/${r.providerVersion}`; const done = Date.parse(r.finishedAt); if (prev) times.push(done - prev); prev = done;
  const d = r.draft, c = cases[i], got = { errorCode: d?.errorCode?.value ?? null, serial: d?.assetSerial?.value ?? null, symptom: d?.symptom?.value ?? null };
  if (got.errorCode === c.errorCode) score.errorCode++; else wrong.push(`${i + 1} mã lỗi: ${got.errorCode}, đúng ${c.errorCode}`);
  if (got.serial === c.serial) score.serial++; else wrong.push(`${i + 1} serial: ${got.serial}, đúng ${c.serial}`);
  if (c.symptom === null ? got.symptom === null : got.symptom?.toLowerCase().includes(c.symptom)) score.symptom++; else wrong.push(`${i + 1} triệu chứng: ${got.symptom}, cần "${c.symptom}" [${r.status}] ${r.warnings.join(' ').slice(0, 120)}`);
}
times.sort((a, b) => a - b);
console.log(`${provider}: mã lỗi ${score.errorCode}/${cases.length}, serial ${score.serial}/${cases.length}, triệu chứng ${score.symptom}/${cases.length}; mỗi ca trung vị ${times[times.length >> 1]} ms, chậm nhất ${times.at(-1)} ms`);
wrong.forEach((w) => console.log('  ca ' + w));
