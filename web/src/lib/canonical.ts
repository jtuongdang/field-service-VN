export type CanonicalValue = string | null | CanonicalValue[] | { [k: string]: CanonicalValue };

function str(s: string): string {
  let o = '"';
  for (const c of s.normalize('NFC')) {
    const n = c.codePointAt(0)!;
    if (c === '"') o += '\\"';
    else if (c === '\\') o += '\\\\';
    else if (c === '\b') o += '\\b';
    else if (c === '\f') o += '\\f';
    else if (c === '\n') o += '\\n';
    else if (c === '\r') o += '\\r';
    else if (c === '\t') o += '\\t';
    else if (n < 0x20) o += '\\u' + n.toString(16).padStart(4, '0');
    else o += c;
  }
  return o + '"';
}

/** Cùng quy tắc với Canonical.Serialize phía máy chủ. So sánh chuỗi mặc định của JS cũng theo mã UTF-16. */
export function canonical(v: CanonicalValue): string {
  if (v === null) return 'null';
  if (typeof v === 'string') return str(v);
  if (Array.isArray(v)) return '[' + v.map(canonical).join(',') + ']';
  if (typeof v !== 'object') throw new Error('Nội dung băm chỉ nhận chuỗi.');
  return '{' + Object.keys(v).sort().map((k) => str(k) + ':' + canonical(v[k]!)).join(',') + '}';
}

export async function sha256(data: string | ArrayBuffer): Promise<string> {
  const bytes = typeof data === 'string' ? new TextEncoder().encode(data) : data;
  return [...new Uint8Array(await crypto.subtle.digest('SHA-256', bytes))].map((b) => b.toString(16).padStart(2, '0')).join('');
}

/** Làm sạch văn bản giống Clean.Text phía máy chủ để nội dung ký trùng mã băm. */
export function clean(s: string | null | undefined): string | null {
  if (!s) return null;
  // eslint-disable-next-line no-control-regex
  const t = s.normalize('NFC').replace(/[\u0000-\u0008\u000b-\u001f\u007f-\u009f]/g, '').trim();
  return t || null;
}

export function decimal(n: number): string {
  return Number(n.toFixed(4)).toString();
}

/** Nhận cả dấu phẩy và dấu chấm thập phân. */
export function parseMeasure(s: string): number | null {
  const t = s.trim().replace(',', '.');
  return /^-?\d+(\.\d+)?$/.test(t) ? Number(t) : null;
}
