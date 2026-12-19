import { clientId, HttpError } from './api.js';
import { icon } from './icons.js';
import { esc, toast } from './util.js';

// Anhänge (Bilder, PDFs): Hochladen mit Vorschaubild aus dem Browser, Raster im Editor, Bild auf der Karte, Vollbild-Ansicht.

const MAX_SIDE = 2560;            // größere Fotos werden vor dem Hochladen verkleinert (Keep macht es ähnlich)
const SHRINK_ABOVE = 4 * 1024 * 1024;
const THUMB_SIDE = 480;
export const ACCEPT = 'image/*,application/pdf';

export const isImage = a => a.contentType.startsWith('image/');
const url = (a, q = '') => `api/attachments/${a.id}${q}`;
// HEIC zeigen nur Apple-Geräte an; mit Vorschaubild (vom iPhone erzeugt) klappt die Kachel trotzdem überall
const thumbUrl = a => url(a, a.hasThumb ? '?thumb=true' : '');
const showable = a => isImage(a) && (a.hasThumb || a.contentType !== 'image/heic');

export function sizeText(b) {
  return b < 1024 * 1024 ? `${Math.max(1, Math.round(b / 1024))} KB` : `${(b / 1024 / 1024).toFixed(1).replace('.', ',')} MB`;
}

// ---------- Darstellung ----------

/** Raster oben im Editor: Bilder als Kacheln, PDFs als Zeilen. */
export function attachmentsHtml(n) {
  const list = n.attachments ?? [];
  if (!list.length) return '';
  const imgs = list.filter(showable), files = list.filter(a => !showable(a));
  return `<div class="att">
    ${imgs.length ? `<div class="att-grid n${Math.min(imgs.length, 3)}">${imgs.map(a =>
      `<button type="button" class="att-img" data-att="${a.id}" title="${esc(a.fileName)}"><img src="${thumbUrl(a)}" alt="" loading="lazy"></button>`).join('')}</div>` : ''}
    ${files.map(a => `<button type="button" class="att-file" data-att="${a.id}">${icon(a.contentType === 'application/pdf' ? 'file' : 'image', 20)}
      <span class="nm">${esc(a.fileName)}</span><span class="muted">${sizeText(a.size)}</span></button>`).join('')}
  </div>`;
}

/** Kachel-Übersicht: erstes Bild oben auf der Karte, sonst nur eine Büroklammer mit Anzahl. */
export function cardAttachmentHtml(n) {
  const list = n.attachments ?? [];
  const img = list.find(showable);
  return img ? `<div class="card-img"><img src="${thumbUrl(img)}" alt="" loading="lazy"></div>` : '';
}
export function cardClipHtml(n) {
  const k = n.attachments?.length ?? 0;
  return k ? `<span class="tag">${icon('clip', 12)} ${k}</span>` : '';
}

// ---------- Hochladen ----------

function canvasBlob(bmp, w, h, quality) {
  const c = document.createElement('canvas');
  c.width = Math.max(1, Math.round(w)); c.height = Math.max(1, Math.round(h));
  const g = c.getContext('2d');
  g.fillStyle = '#fff'; g.fillRect(0, 0, c.width, c.height); // JPEG kennt keine Transparenz
  g.drawImage(bmp, 0, 0, c.width, c.height);
  return new Promise(r => c.toBlob(r, 'image/jpeg', quality));
}

/** Bild vorbereiten: Ausrichtung übernehmen, große Fotos verkleinern, Vorschaubild erzeugen. */
async function prepare(file) {
  if (!file.type.startsWith('image/') || file.type === 'image/gif') return { file };
  let bmp;
  try { bmp = await createImageBitmap(file, { imageOrientation: 'from-image' }); }
  catch { return { file }; } // z. B. HEIC auf Android: unverändert hochladen
  const { width, height } = bmp;
  const side = Math.max(width, height);
  let out = file;
  if (side > MAX_SIDE || file.size > SHRINK_ABOVE) {
    const s = Math.min(1, MAX_SIDE / side);
    const blob = await canvasBlob(bmp, width * s, height * s, 0.88);
    if (blob && blob.size < file.size) out = new File([blob], file.name.replace(/\.\w+$/, '') + '.jpg', { type: 'image/jpeg' });
  }
  const ts = Math.min(1, THUMB_SIDE / side);
  const thumb = await canvasBlob(bmp, width * ts, height * ts, 0.8);
  bmp.close?.();
  return { file: out, thumb, width, height };
}

async function uploadOne(noteId, file) {
  const p = await prepare(file);
  const form = new FormData();
  form.append('file', p.file, p.file.name);
  if (p.thumb) form.append('thumb', p.thumb, 'thumb.jpg');
  if (p.width) { form.append('width', p.width); form.append('height', p.height); }
  const r = await fetch(`api/notes/${noteId}/attachments`, { method: 'POST', headers: { 'X-Client-Id': clientId }, body: form });
  if (!r.ok) throw new HttpError(r.status, r.status === 413 ? 'Die Datei ist zu groß.' : await r.text());
  return r.json();
}

/** Dateiauswahl öffnen (Handy: Kamera, Fotos oder Dateien) und alles Ausgewählte hochladen. */
export function pickFiles() {
  return new Promise(resolve => {
    const input = document.createElement('input');
    input.type = 'file'; input.accept = ACCEPT; input.multiple = true;
    input.addEventListener('change', () => resolve([...input.files]), { once: true });
    input.addEventListener('cancel', () => resolve([]), { once: true });
    input.click();
  });
}

export async function uploadFiles(noteId, files) {
  let ok = 0;
  for (const [i, f] of files.entries()) {
    if (files.length > 1) toast(`Lade hoch … ${i + 1}/${files.length}`);
    else toast('Lade hoch …');
    try { await uploadOne(noteId, f); ok++; }
    catch (e) { toast(`„${f.name}“: ${e.message}`); }
  }
  if (ok) toast(ok === 1 ? 'Anhang gespeichert.' : `${ok} Anhänge gespeichert.`);
  return ok;
}

// ---------- Vollbild ----------

let viewer = null;
/** Bild/PDF groß zeigen; Blättern zwischen den Anhängen der Notiz, Herunterladen, Löschen. */
export function openViewer(n, attId, onDelete) {
  const list = n.attachments ?? [];
  let idx = Math.max(0, list.findIndex(a => a.id === attId));
  if (!viewer) {
    viewer = document.createElement('dialog');
    viewer.className = 'viewer';
    document.body.appendChild(viewer);
    viewer.addEventListener('click', e => { if (e.target === viewer || e.target.classList.contains('v-stage')) viewer.close(); });
  }
  const show = () => {
    const a = list[idx];
    if (!a) return viewer.close();
    const stage = showable(a)
      ? `<img src="${url(a)}" alt="${esc(a.fileName)}">`
      : a.contentType === 'application/pdf'
        ? `<iframe src="${url(a)}" title="${esc(a.fileName)}"></iframe>`
        : `<p class="muted">Vorschau nicht möglich – bitte herunterladen.</p>`;
    viewer.innerHTML = `<div class="v-bar">
        <span class="v-name">${esc(a.fileName)} <span class="muted">· ${sizeText(a.size)}${list.length > 1 ? ` · ${idx + 1}/${list.length}` : ''}</span></span>
        <a class="icon-btn" href="${url(a, '?download=true')}" download="${esc(a.fileName)}" title="Herunterladen">${icon('download')}</a>
        <button type="button" class="icon-btn" data-v="del" title="Anhang löschen">${icon('trash')}</button>
        <button type="button" class="icon-btn" data-v="close" title="Schließen">${icon('close')}</button>
      </div>
      <div class="v-stage">${stage}</div>
      ${list.length > 1 ? `<button type="button" class="v-nav prev" data-v="prev" aria-label="Zurück">‹</button>
        <button type="button" class="v-nav next" data-v="next" aria-label="Weiter">›</button>` : ''}`;
  };
  viewer.onclick = async e => {
    const b = e.target.closest('[data-v]');
    if (!b) return;
    const act = b.dataset.v;
    if (act === 'close') return viewer.close();
    if (act === 'prev') { idx = (idx - 1 + list.length) % list.length; return show(); }
    if (act === 'next') { idx = (idx + 1) % list.length; return show(); }
    if (act === 'del' && await onDelete(list[idx])) { list.splice(idx, 1); idx = Math.min(idx, list.length - 1); show(); }
  };
  viewer.onkeydown = e => {
    if (e.key === 'ArrowLeft' && list.length > 1) { idx = (idx - 1 + list.length) % list.length; show(); }
    if (e.key === 'ArrowRight' && list.length > 1) { idx = (idx + 1) % list.length; show(); }
  };
  show();
  if (!viewer.open) viewer.showModal();
}
