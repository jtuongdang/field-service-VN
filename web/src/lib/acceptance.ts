import { canonical, clean, decimal, sha256, type CanonicalValue } from './canonical';
import { netMaterials } from './project';
import type { Order } from './types';

const time = (t: string | null) => (t ? new Date(t).toISOString() : null);

/** Dựng nội dung khách xác nhận ngay trên máy. Phải trùng từng ký tự với Acceptance.BuildContent phía máy chủ. */
export function acceptanceContent(o: Order, reservations: string | null): { [k: string]: CanonicalValue } {
  const results = new Map(o.results.map((r) => [r.itemKey, r]));
  const quote = o.quotes.filter((q) => q.status === 'Accepted').sort((a, b) => b.versionNo - a.versionNo)[0];
  const started = o.visits.map((v) => v.startedAt).sort((a, b) => Date.parse(a) - Date.parse(b))[0] ?? null;
  return {
    schema: 'acceptance-content/1',
    workOrder: { id: o.id, code: o.code, title: o.title, serviceKind: o.serviceKind, coverage: o.coverage },
    customer: { name: o.customer.name, site: o.site.name, address: o.site.address },
    asset: o.asset ? { code: o.asset.code, name: o.asset.name, model: o.asset.model, serial: o.asset.serial } : null,
    technician: o.assignee?.name ?? null,
    startedAt: time(started),
    completedAt: time(o.completedAt),
    summary: o.completionSummary,
    reservations: clean(reservations),
    checklist: o.checklist.items.filter((i) => results.has(i.key)).map((i) => {
      const r = results.get(i.key)!;
      return { key: i.key, group: i.group, label: i.label, unit: i.unit, state: r.state, value: r.value, note: r.note };
    }),
    materials: netMaterials(o.materials).map((m) => ({ sku: m.sku, name: m.name, unit: m.unit, quantity: decimal(m.quantity) })),
    quote: quote ? { code: quote.code, version: String(quote.versionNo), total: decimal(quote.total) } : null,
    photos: o.attachments.filter((a) => a.inReport && (a.status === 'Ready' || a.status === 'Local')).sort((a, b) => (a.id < b.id ? -1 : 1)).map((a) => ({ id: a.id, sha256: a.sha256, caption: a.caption })),
  };
}

export const acceptanceHash = (o: Order, reservations: string | null) => sha256(canonical(acceptanceContent(o, reservations)));
