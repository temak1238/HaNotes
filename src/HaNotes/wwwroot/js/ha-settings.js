import { api } from './api.js';
import { store } from './store.js';
import { icon } from './icons.js';
import { esc, toast, relTime } from './util.js';

// Zahnrad → „Home Assistant“ (nur Admins): welche Notizen HA sieht – alle als Dashboard-Karte,
// Listen zusätzlich als To-do-Liste (Assist). Die Haupt-Einkaufsliste ist immer dabei; weitere per Häkchen.

let data = null; // GET /api/ha-integration
const TYPE_ICON = { shopping: 'cart', list: 'checklist', counter: 'tally', text: 'text' };

/** Hinweis, wenn eine Einstellung in Home Assistant gepflegt wird (HA-Erweiterung verbunden). */
export function inHaHint(step) {
  return `<p class="sl-status">${icon('info', 14)} Wird in Home Assistant eingestellt:
    <b>Einstellungen → Geräte &amp; Dienste → HaNotes → Konfigurieren → ${step}</b>.</p>`;
}

export async function loadHa() {
  if (!store.me?.isAdmin) { data = null; return; }
  try { data = await api('ha-integration'); } catch { data = null; }
}

export function haBody() {
  if (!data) return '<p class="muted">Einstellungen konnten nicht geladen werden.</p>';
  if (store.me?.haManaged) {
    const shown = data.lists.filter(l => l.exposed).map(l => esc(l.title || 'Ohne Titel')).join(', ') || '–';
    return `<p>Für Home Assistant freigegeben: ${shown}</p>${inHaHint('Freigaben')}`;
  }
  const status = data.lastAccess
    ? `${icon('info', 14)} Home Assistant hat zuletzt ${esc(relTime(data.lastAccess))} abgefragt.`
    : '⚠ Die HA-Erweiterung „HaNotes“ hat sich noch nicht gemeldet (Einstellungen → Geräte & Dienste).';
  const rows = data.lists.map(l => `<label class="opt">
      <input type="checkbox" data-halist="${l.noteId}" ${l.exposed ? 'checked' : ''} ${l.isMain ? 'disabled' : ''}>
      <span>${icon(TYPE_ICON[l.type] ?? 'text', 15)} ${esc(l.title || 'Ohne Titel')}
      ${l.isMain ? '<small>Haupt-Einkaufsliste – immer dabei</small>' : ''}</span></label>`).join('');
  return `<p class="muted">Freigegebene Notizen gibt es in Home Assistant als Dashboard-Karte (Karte „HaNotes“).
      Listen kommen zusätzlich als To-do-Liste dazu – für Assist („Setz Milch auf die Einkaufsliste“),
      die To-do-Ansicht und Automationen.</p>
    <p class="muted">Achtung: Freigegebenes sieht jeder, der das Dashboard bzw. die To-do-Liste in HA sieht.</p>
    <p class="sl-status">${status}</p>
    ${rows || '<p class="muted">Noch keine Listen.</p>'}`;
}

export function wireHa(dlg, rerender) {
  dlg.addEventListener('change', async e => {
    if (!e.target.matches('[data-halist]') || !data) return;
    const ids = [...dlg.querySelectorAll('[data-halist]:checked:not(:disabled)')].map(x => Number(x.dataset.halist));
    try {
      await api('ha-integration/lists', { method: 'PUT', body: { noteIds: ids } });
      data = await api('ha-integration');
      toast('Gespeichert – Home Assistant übernimmt es innerhalb von 20 Sekunden.');
    } catch (err) { toast('Fehler: ' + err.message); }
    rerender();
  });
}
