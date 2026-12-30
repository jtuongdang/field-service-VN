import { useEffect, useLayoutEffect, useRef, useState } from 'react';
import { clean } from '../lib/canonical';
import { MAX_AUDIO, MAX_SECONDS, prepareImage } from '../lib/image';
import type { Order, Run } from '../lib/types';
import { Dialog, Field, useBusy } from '../ui/kit';
import { bytes } from '../ui/labels';
import { saved, useFileUrl, useStore } from './store';

export const NOTICE = '2026-12-30/audio-1';

const micError = (e: unknown) => {
  const n = (e as DOMException)?.name;
  if (n === 'NotAllowedError') return 'Trình duyệt chưa được phép dùng micro. Bật quyền trong cài đặt trang, chọn tệp ghi âm có sẵn hoặc nhập tay.';
  if (n === 'NotFoundError') return 'Không tìm thấy micro. Chọn tệp ghi âm hoặc nhập tay.';
  return 'Không mở được micro. Chọn tệp ghi âm hoặc nhập tay.';
};

export function SpeakDialog({ order, onClose }: { order: Order; onClose: () => void }) {
  const { store, name } = useStore();
  const [agree, setAgree] = useState(false);
  const [who, setWho] = useState(name);
  const [rec, setRec] = useState<MediaRecorder | null>(null);
  const [secs, setSecs] = useState(0);
  const [clip, setClip] = useState<{ blob: Blob; url: string } | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [busy, run] = useBusy();
  const [asking, setAsking] = useState(false);
  const stream = useRef<MediaStream | null>(null);
  const request = useRef(0);
  const stop = () => {
    request.current++;
    stream.current?.getTracks().forEach((t) => t.stop());
    stream.current = null;
  };
  useLayoutEffect(() => stop, []);
  useEffect(() => () => { if (clip) URL.revokeObjectURL(clip.url); }, [clip]);
  useEffect(() => {
    if (!rec) return;
    const t = setInterval(() => setSecs((s) => { if (s + 1 >= MAX_SECONDS && rec.state === 'recording') rec.stop(); return s + 1; }), 1000);
    return () => clearInterval(t);
  }, [rec]);
  const take = (blob: Blob) => {
    if (blob.size === 0) return setError('Bản ghi trống. Ghi lại hoặc nhập tay.');
    if (blob.size > MAX_AUDIO) return setError(`Bản ghi ${bytes(blob.size)} vượt giới hạn 10 MB.`);
    setError(null); setClip({ blob, url: URL.createObjectURL(blob) });
  };
  const begin = async () => {
    setError(null); setClip(null); setSecs(0);
    if (!navigator.mediaDevices?.getUserMedia || typeof MediaRecorder === 'undefined') return setError('Trình duyệt này không hỗ trợ ghi âm, hoặc trang chưa chạy trên HTTPS. Chọn tệp hoặc nhập tay.');
    setAsking(true);
    const token = ++request.current;
    try {
      const input = await navigator.mediaDevices.getUserMedia({ audio: true });
      // Trình duyệt vẫn có thể trả quyền sau khi hộp thoại đã đóng.
      if (token !== request.current) { input.getTracks().forEach((t) => t.stop()); return; }
      stream.current = input;
      setAsking(false);
      const type = ['audio/webm;codecs=opus', 'audio/mp4', 'audio/ogg'].find((t) => MediaRecorder.isTypeSupported(t));
      const r = new MediaRecorder(stream.current, type ? { mimeType: type, audioBitsPerSecond: 32_000 } : {});
      const parts: Blob[] = [];
      r.ondataavailable = (e) => { if (e.data.size) parts.push(e.data); };
      r.onstop = () => {
        if (token !== request.current) return;
        stop(); setRec(null); take(new Blob(parts, { type: r.mimeType }));
      };
      r.start(1000); setRec(r);
    } catch (e) {
      if (token !== request.current) return;
      setAsking(false); stop(); setError(micError(e));
    }
  };
  const save = () => run(async () => {
    const subjectName = clean(who);
    if (!agree || !clip || !subjectName) return;
    const ok = await saved(async () => store.recordAudio(order.id, await clip.blob.arrayBuffer(), {
      subjectName, noticeVersion: NOTICE, mime: (clip.blob.type || 'audio/webm').split(';')[0]!,
    }));
    if (ok) onClose();
  });
  const locked = !!rec || asking || busy;
  const resetConsent = () => { setAgree(false); setClip(null); };
  return (
    <Dialog title="Ghi âm" onClose={() => { if (rec?.state === 'recording') { rec.onstop = null; rec.stop(); } stop(); onClose(); }} foot={<button className="btn primary" disabled={!agree || !clip || !clean(who) || locked} onClick={() => void save()}>Lưu bản ghi</button>}>
      <div className="dlg-body stack">
        <div className="note"><strong>Trước khi ghi âm.</strong> Giọng nói là dữ liệu cá nhân. Bản ghi dùng để điền phiếu này, chỉ người trong đội được giao mới nghe được, và tự xóa sau 90 ngày. Bạn có thể rút đồng ý hoặc nhập tay thay cho ghi âm.</div>
        <Field label="Người nói trong bản ghi"><input maxLength={160} value={who} onChange={(e) => { setWho(e.target.value); resetConsent(); }} disabled={locked} /></Field>
        <label className="check"><input type="checkbox" checked={agree} disabled={locked} onChange={(e) => { if (e.target.checked) setAgree(true); else resetConsent(); }} /><span>Người nói đồng ý ghi âm cho mục đích trên, và đã báo cho người xung quanh.</span></label>
        {!rec && <button className="btn primary wide" style={{ minHeight: 64 }} disabled={!agree || !clean(who) || locked} onClick={() => void begin()}>{asking ? 'Đang chờ quyền dùng micro…' : clip ? 'Ghi lại từ đầu' : 'Bắt đầu ghi'}</button>}
        {rec && <button className="btn danger wide" style={{ minHeight: 64 }} onClick={() => rec.stop()}>Dừng ghi ({secs} giây)</button>}
        {rec && <p className="soft">Tự dừng sau {MAX_SECONDS} giây. Nên nói mã máy, mã lỗi, hiện tượng.</p>}
        {clip && <div className="stack-s"><strong>Nghe lại trước khi lưu</strong><audio controls src={clip.url} style={{ width: '100%' }} /></div>}
        {error && <p className="note bad" role="alert">{error}</p>}
        <label className="btn" aria-disabled={!agree || !clean(who) || locked}>Chọn tệp ghi âm<input className="sr" type="file" accept="audio/*" disabled={!agree || !clean(who) || locked} onChange={(e) => { const f = e.target.files?.[0]; if (f) take(f); e.target.value = ''; }} /></label>
      </div>
    </Dialog>
  );
}

const KINDS = [['nameplate', 'Tem máy'], ['before', 'Trước khi làm'], ['after', 'Sau khi làm'], ['photo', 'Ảnh khác']] as const;

export function PhotoDialog({ order, onClose }: { order: Order; onClose: () => void }) {
  const { store } = useStore();
  const [kind, setKind] = useState<string>('nameplate');
  const [caption, setCaption] = useState('');
  const [inReport, setInReport] = useState(true);
  const [read, setRead] = useState(true);
  const [shot, setShot] = useState<{ data: ArrayBuffer; mime: string; url: string } | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [busy, run] = useBusy();
  useEffect(() => () => { if (shot) URL.revokeObjectURL(shot.url); }, [shot]);
  const take = (f: File) => run(async () => {
    setError(null);
    try { const p = await prepareImage(f); setShot({ ...p, url: URL.createObjectURL(new Blob([p.data], { type: p.mime })) }); }
    catch (e) { setError((e as Error).message); }
  });
  const save = () => run(async () => {
    const ok = await saved(async () => {
      const id = await store.addFile(order.id, shot!.data, { kind, mime: shot!.mime, caption: clean(caption) ?? KINDS.find((k) => k[0] === kind)![1], inReport, consentId: null });
      if (kind === 'nameplate' && read) await store.enqueue(order.id, 'capture.submit', { captureId: crypto.randomUUID(), runId: crypto.randomUUID(), workOrderId: order.id, audioAttachmentId: null, imageAttachmentId: id, manualText: null });
    });
    if (ok) onClose();
  });
  return (
    <Dialog title="Chụp ảnh" onClose={onClose} foot={<button className="btn primary" disabled={!shot || busy} onClick={() => void save()}>Lưu ảnh</button>}>
      <div className="dlg-body stack">
        <p className="note">Chụp thiết bị, tránh có mặt người hoặc giấy tờ cá nhân. Vị trí và thông tin máy ảnh được xóa khỏi ảnh trước khi lưu.</p>
        <Field label="Loại ảnh"><select value={kind} onChange={(e) => setKind(e.target.value)}>{KINDS.map(([v, l]) => <option key={v} value={v}>{l}</option>)}</select></Field>
        <div className="row"><label className="btn primary grow">{shot ? 'Chụp lại' : 'Mở máy ảnh'}<input className="sr" type="file" accept="image/*" capture="environment" onChange={(e) => { const f = e.target.files?.[0]; if (f) void take(f); e.target.value = ''; }} /></label>
          <label className="btn grow">Chọn từ máy<input className="sr" type="file" accept="image/*" data-testid="pick-photo" onChange={(e) => { const f = e.target.files?.[0]; if (f) void take(f); e.target.value = ''; }} /></label></div>
        {error && <p className="note bad" role="alert">{error}</p>}
        {shot && <figure style={{ margin: 0 }}><img src={shot.url} alt="Ảnh vừa chọn" style={{ width: '100%', maxHeight: 320, objectFit: 'contain' }} /><figcaption className="small soft">{bytes(shot.data.byteLength)}</figcaption></figure>}
        <Field label="Chú thích"><input maxLength={240} value={caption} onChange={(e) => setCaption(e.target.value)} /></Field>
        <label className="check"><input type="checkbox" checked={inReport} onChange={(e) => setInReport(e.target.checked)} /><span>Đưa vào phụ lục biên bản</span></label>
        {kind === 'nameplate' && <label className="check"><input type="checkbox" checked={read} onChange={(e) => setRead(e.target.checked)} /><span>Gợi ý serial và model từ tem</span></label>}
      </div>
    </Dialog>
  );
}

const FIELDS = [['symptom', 'symptom', 'Triệu chứng'], ['errorCode', 'errorCode', 'Mã lỗi'], ['serial', 'assetSerial', 'Serial']] as const;

export function ReviewDialog({ order, run, onClose }: { order: Order; run: Run; onClose: () => void }) {
  const { store } = useStore();
  // Giữ nguồn lúc bắt đầu sửa để phần chép lời đã chỉnh không trở thành nhập tay khi mất nguồn.
  const [edits, setEdits] = useState<Record<string, { value: string; source: string }>>({});
  const v = Object.fromEntries(FIELDS.map(([k, d]) => [k, edits[k]?.value ?? run.draft?.[d]?.value ?? '']));
  const [note, setNote] = useState('');
  const [ok, setOk] = useState(false);
  const voice = FIELDS.some(([, d]) => run.draft?.[d]?.source.kind === 'transcript');
  useLayoutEffect(() => {
    if (voice) return;
    setEdits((old) => Object.fromEntries(Object.entries(old).filter(([, edit]) => edit.source !== 'transcript')));
    setOk(false);
  }, [voice]);
  const [tab, setTab] = useState<'src' | 'form'>('form');
  const audio = order.attachments.find((a) => a.id === run.audioAttachmentId), image = order.attachments.find((a) => a.id === run.imageAttachmentId);
  const url = useFileUrl(audio?.id ?? null, audio?.status === 'Ready');
  const audioUrl = audio?.status === 'Purged' ? null : url;
  const imageUrl = useFileUrl(image?.id ?? null, image?.status === 'Ready');
  const fields = [...FIELDS.map(([k, d]) => ({ kind: k as string, value: clean(v[k]), suggestedFrom: edits[k]?.source ?? run.draft?.[d]?.source.kind ?? 'none' })), { kind: 'note', value: clean(note), suggestedFrom: 'none' }]
    .filter((f) => f.value).map((f) => ({ ...f, noteId: crypto.randomUUID() }));
  const [saving, setSaving] = useState(false);
  // Gợi ý có thể được duyệt ở máy khác khi đang gõ. Giữ phần đã gõ và cho lưu thành ghi nhận riêng.
  const elsewhere = run.status === 'Reviewed' && !saving;
  const typed = [...FIELDS.map(([k]) => ({ kind: k as string, value: clean(edits[k]?.value) })), { kind: 'note', value: clean(note) }].filter((f) => f.value);
  const review = async () => {
    setSaving(true);
    if (await saved(() => store.enqueue(order.id, 'extraction.review', { runId: run.id, workOrderId: order.id, fields }))) onClose();
    else setSaving(false);
  };
  const keep = async () => {
    setSaving(true);
    for (const f of typed) {
      if (!(await saved(() => store.enqueue(order.id, 'note.add', { id: crypto.randomUUID(), workOrderId: order.id, kind: f.kind, text: f.value })))) return setSaving(false);
      // Bỏ phần đã lưu khỏi biểu mẫu để lần thử lại không ghi trùng.
      if (f.kind === 'note') setNote(''); else setEdits((e) => ({ ...e, [f.kind]: { value: '', source: 'none' } }));
    }
    onClose();
  };
  const wide = window.innerWidth >= 640;
  return (
    <Dialog title="Duyệt gợi ý" onClose={onClose} large foot={elsewhere ? <button className="btn primary" disabled={typed.length === 0} onClick={() => void keep()}>Lưu phần đã gõ thành ghi nhận</button> : <><label className="check grow"><input type="checkbox" checked={ok} onChange={(e) => setOk(e.target.checked)} /><span>Tôi đã đối chiếu từng trường với nguồn</span></label>
      <button className="btn primary" disabled={!ok || fields.length === 0 || saving} onClick={() => void review()}>Lưu vào phiếu</button></>}>
      <div className="dlg-body stack">
        {elsewhere && <p className="note bad" role="alert">Gợi ý này vừa được duyệt ở máy khác. {typed.length ? 'Phần bạn đã gõ vẫn còn dưới đây và có thể lưu thành ghi nhận riêng.' : 'Bạn chưa gõ gì thêm, có thể đóng.'}</p>}
        <p className="note wait">Gợi ý do phần mềm tạo ({run.provider} {run.providerVersion}). {run.isFixture && <strong>Đang dùng dữ liệu mẫu, không phải nội dung bản ghi thật. </strong>}Chỉ nội dung bạn duyệt mới vào phiếu.</p>
        {run.warnings.map((w) => <p key={w} className="note bad">{w}</p>)}
        {!wide && <div className="tabs" role="tablist"><button role="tab" aria-selected={tab === 'form'} onClick={() => setTab('form')}>Các trường</button><button role="tab" aria-selected={tab === 'src'} onClick={() => setTab('src')}>Nguồn</button></div>}
        <div className="two">
          {(wide || tab === 'src') && <section className="stack"><h3>Nguồn</h3>
            {audioUrl && <audio controls src={audioUrl} style={{ width: '100%' }} />}
            {run.transcript && <blockquote className="panel" style={{ margin: 0 }}>{run.transcript}</blockquote>}
            {imageUrl && <img src={imageUrl} alt="Tem máy" style={{ width: '100%' }} />}
            {run.ocrText && <blockquote className="panel" style={{ margin: 0 }}>{run.ocrText}</blockquote>}
            {!audioUrl && !imageUrl && !run.transcript && !run.ocrText && <p className="soft">Không có nguồn để xem lại.</p>}</section>}
          {(wide || tab === 'form') && <section className="stack"><h3>Các trường</h3>
            {FIELDS.map(([k, d, label]) => {
              const s = run.draft?.[d];
              return <div key={k} className="stack-s"><Field label={label}><input maxLength={800} value={v[k]} onChange={(e) => setEdits({ ...edits, [k]: { value: e.target.value, source: edits[k]?.source ?? s?.source.kind ?? 'none' } })} /></Field>
                <span className="small">{s ? <><span className="tag wait">Cần kiểm tra</span> Trích: “{s.source.excerpt}”</> : <span className="soft">Không đọc được từ nguồn. Nhập tay nếu cần.</span>}</span></div>;
            })}
            {!!run.draft?.suggestedMaterials.length && <div><strong>Vật tư được nhắc tới</strong><ul>{run.draft.suggestedMaterials.map((m, i) => <li key={i}>{m.description}</li>)}</ul><p className="small soft">Thêm ở mục Vật tư nếu thực sự dùng.</p></div>}
            <Field label="Ghi chú thêm"><textarea maxLength={4000} value={note} onChange={(e) => setNote(e.target.value)} /></Field></section>}
        </div>
      </div>
    </Dialog>
  );
}
