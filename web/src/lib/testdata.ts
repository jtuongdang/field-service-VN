import type { Order } from './types';

export function order(over: Partial<Order> = {}): Order {
  return {
    id: '11111111-1111-4111-8111-111111111111', code: 'PCV-26-00001', title: 'Máy báo E3', description: null, priority: 'normal', sourceRef: null, serviceKind: 'Repair', coverage: 'Billable', status: 'Assigned', waitReason: null,
    scheduledStart: '2026-12-30T01:00:00Z', scheduledEnd: '2026-12-30T03:00:00Z', safetyStop: false, safetyNote: null, completionSummary: null, completedAt: null, completedReceivedAt: null, cancelReason: null, reopenedFromId: null,
    version: 2, createdAt: '2026-12-29T01:00:00Z', updatedAt: '2026-12-29T01:00:00Z', assignee: { id: 'u1', name: 'Kỹ thuật' }, customer: { id: 'c', name: 'Kho Lạnh', phone: null, taxCode: null, billingAddress: null },
    site: { id: 's', name: 'Kho A', address: 'KCN', accessNote: null }, asset: null,
    checklist: { name: 'x', version: 1, items: [{ key: 'dong-dien', group: 'Đo', label: 'Dòng điện', type: 'number', unit: 'A', required: true, min: 0, max: 500 }] },
    results: [], materials: [], notes: [], attachments: [], consents: [], visits: [], runs: [], quotes: [], snapshots: [], billing: [], payments: [], ...over,
  };
}
