import { readFileSync } from 'node:fs';
import Ajv2020 from 'ajv/dist/2020';
import addFormats from 'ajv-formats';
import { describe, expect, it } from 'vitest';
import { acceptanceContent } from './acceptance';
import { canonical, clean, decimal, parseMeasure, sha256 } from './canonical';
import { netMaterials } from './project';
import { order } from './testdata';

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
