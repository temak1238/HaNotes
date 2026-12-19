import { api } from './api.js';
import { store, put, refresh } from './store.js';
import { toast } from './util.js';

/**
 * Schnelles Tippen auf +/−: Die Anzeige ändert sich sofort, die Klicks werden gebündelt nacheinander
 * gesendet (der Server rechnet atomar; mehrere Personen gleichzeitig gehen nicht verloren).
 * Nach jedem gesendeten Bündel wird die Notiz neu geladen, erst dann zählt der Serverwert.
 */
function makeTapper({ send, min, max, maxStep = 100 }) {
  const pending = new Map(); // id → { queued, inflight }

  const shown = (id, value) => {
    const p = pending.get(id);
    return Math.max(min, Math.min(max, value + (p ? p.queued + p.inflight : 0)));
  };

  function tap(noteId, id, delta) {
    const p = pending.get(id) ?? { queued: 0, inflight: 0 };
    pending.set(id, p);
    p.queued += delta;
    const n = store.notes.get(noteId);
    if (n) put(n); // Anzeige sofort aktualisieren
    pump(noteId, id);
  }

  async function pump(noteId, id) {
    const p = pending.get(id);
    if (!p || p.inflight !== 0 || p.queued === 0) return;
    const delta = Math.max(-maxStep, Math.min(maxStep, p.queued));
    p.queued -= delta;
    p.inflight = delta;
    try {
      await send(noteId, id, delta);
      await refresh(noteId);
    } catch (e) {
      p.queued = 0;
      toast('Fehler: ' + e.message);
    }
    p.inflight = 0;
    if (p.queued !== 0) return pump(noteId, id);
    pending.delete(id);
    const n = store.notes.get(noteId);
    if (n) put(n);
  }

  return { tap, shown };
}

const counters = makeTapper({
  send: (noteId, id, delta) => api(`notes/${noteId}/counters/${id}/count`, { method: 'POST', body: { delta } }),
  min: 0, max: Number.MAX_SAFE_INTEGER,
});
export const tap = counters.tap;
export const shownValue = c => counters.shown(c.id, c.value);

const quantities = makeTapper({
  send: (noteId, id, qtyDelta) => api(`notes/${noteId}/items/${id}`, { method: 'PATCH', body: { qtyDelta } }),
  min: 1, max: 999,
});
export const tapQty = quantities.tap;
export const shownQty = item => quantities.shown(item.id, item.qty ?? 1);
