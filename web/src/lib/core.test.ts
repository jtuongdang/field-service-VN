import { readFileSync } from 'node:fs';
import Ajv2020 from 'ajv/dist/2020';
import addFormats from 'ajv-formats';
import { describe, expect, it } from 'vitest';
import { acceptanceContent } from './acceptance';
import { canonical, clean, decimal, parseMeasure, sha256 } from './canonical';
import { netMaterials, project } from './project';
import { order } from './testdata';
import type { OutboxItem } from './db';
import type { Run } from './types';

const contract = (f: string) => JSON.parse(readFileSync(`../contracts/${f}`, 'utf8'));

describe('chuẩn hóa và mã băm', () => {
  it('khớp fixture dùng chung với C#', async () => {
    for (const c of contract('canonical-fixture.json').cases) {
      expect(canonical(c.input)).toBe(c.canonical);
      expect(await sha256(c.canonical)).toBe(c.sha256);
    }
  });
  it('từ chối số', () => expect(() => canonical({ a: 1 as never })).toThrow());
  it('làm sạch văn bản như máy chủ', () => {
    expect(clean('  e\u0301\u0000 xong\r\n tiếp ')).toBe('é xong\n tiếp');
    expect(clean('   ')).toBeNull();
  });
  it('số đo nhận dấu phẩy và không nhận chữ', () => {
    expect(parseMeasure('9,4')).toBe(9.4); expect(parseMeasure('-3')).toBe(-3); expect(parseMeasure('1.2.3')).toBeNull(); expect(parseMeasure('12A')).toBeNull();
    expect(decimal(12.5)).toBe('12.5'); expect(decimal(0.1 + 0.2)).toBe('0.3');
  });
});

describe('hợp đồng JSON', () => {
  const ajv = new Ajv2020({ strict: true }); addFormats(ajv);
  const validate = ajv.compile(contract('field-capture.schema.json'));
  it('ví dụ hợp lệ', () => expect(validate(contract('field-capture.example.json'))).toBe(true));
  it('trường thừa bị từ chối', () => expect(validate({ ...contract('field-capture.example.json'), price: 1 })).toBe(false));
});

describe('nội dung nghiệm thu', () => {
  it('chỉ lấy báo giá đã chấp nhận, vật tư thuần và ảnh đưa vào biên bản', () => {
    const c = acceptanceContent(order({
      materials: [
        { id: '1', kind: 'use', reversalOfId: null, sku: 'B', name: 'b', unit: 'cái', quantity: 2, occurredAt: '' }, { id: '2', kind: 'return', reversalOfId: '1', sku: 'B', name: 'b', unit: 'cái', quantity: 2, occurredAt: '' },
        { id: '3', kind: 'use', reversalOfId: null, sku: 'A', name: 'a', unit: 'm', quantity: 1.25, occurredAt: '' },
      ],
    }), '  ');
    expect(c.materials).toEqual([{ sku: 'A', name: 'a', unit: 'm', quantity: '1.25' }]);
    expect(c.reservations).toBeNull(); expect(c.quote).toBeNull();
  });
  it('số thập phân không bị trôi khi cộng trừ', () => expect(netMaterials([0.1, 0.2].map((q, i) => ({ id: String(i), kind: 'use' as const, reversalOfId: null, sku: 'A', name: 'a', unit: 'm', quantity: q, occurredAt: '' })))[0]!.quantity).toBe(0.3));
});

describe('rút đồng ý trên máy', () => {
  const source = (kind: string) => ({ kind, evidenceId: 'e', excerpt: 'x' });
  const run: Run = {
    id: 'r', captureId: 'k', workOrderId: order().id, audioAttachmentId: 'a', imageAttachmentId: null, manualText: null, status: 'NeedsReview', provider: 'rules', providerVersion: '1', isFixture: false,
    transcript: 'máy rung', ocrText: null, warnings: [], createdAt: '',
    draft: { schemaVersion: 1, symptom: { value: 'rung', source: source('transcript') }, assetSerial: null, errorCode: null, suggestedMaterials: [{ description: 'đệm', source: source('transcript') }], needsReview: true },
  };
  const base = (runs: Run[]) => order({
    runs, attachments: [{ id: 'a', kind: 'audio', mime: 'audio/wav', size: 1, sha256: '', caption: null, inReport: false, consentId: 'c1', status: 'Ready', rejectReason: null, capturedAt: '' }],
    consents: ['c1', 'c2'].map((id) => ({ id, purpose: 'audio', granted: true, subjectName: 'KT', noticeVersion: 'v1', recordedAt: '', withdrawnAt: null })),
  });
  const withdraw = (consentId: string): OutboxItem => ({ seq: 1, id: 'w', kind: 'op', workOrderId: order().id, type: 'consent.withdraw', baseVersion: null, capturedAt: '2026-12-30T01:00:00Z', after: [], payload: { consentId }, status: 'pending', attempts: 0, appliedAt: null, error: null });

  it('ẩn ngay bản ghi, bản chép lời và gợi ý từ giọng nói, không sửa bản máy chủ', () => {
    const server = base([run]), o = project(server, [withdraw('c1')]);
    expect(o.runs[0]).toMatchObject({ transcript: null, draft: null, status: 'NeedsManual' });
    expect(o.attachments[0]!.status).toBe('Purged');
    expect(server.runs[0]!.transcript).toBe('máy rung');
  });
  it('giữ gợi ý từ nguồn khác và lượt đã duyệt', () => {
    const mixed = { ...run, draft: { ...run.draft!, errorCode: { value: 'E3', source: source('manual') } } };
    const o = project(base([mixed, { ...run, id: 'r2', status: 'Reviewed' }]), [withdraw('c1')]);
    expect(o.runs[0]).toMatchObject({ status: 'NeedsReview', draft: { symptom: null, errorCode: { value: 'E3' }, suggestedMaterials: [] } });
    expect(o.runs[1]!.status).toBe('Reviewed');
  });
  it('rút một đồng ý khác không ảnh hưởng', () => expect(project(base([run]), [withdraw('c2')]).runs[0]).toEqual(run));
});
