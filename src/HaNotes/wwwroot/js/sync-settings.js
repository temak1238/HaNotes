import { api } from './api.js';
import { store, loadAll } from './store.js';
import { icon } from './icons.js';
import { esc, toast, relTime } from './util.js';
import { inHaHint } from './ha-settings.js';

// Zahnrad → „Sync mit OpenTodo“ (nur Admins): Verbindung, Zeitplan, Einstellungen je Liste, Protokoll.
// Jede Änderung an einer Liste wird sofort gespeichert. Das API-Token geht nur zum Server, nie zurück.

let data = null;      // GET /api/sync
let ot = null;        // { version, projects:[{id,name,sections:[{id,name}]}] } aus „Verbindung testen“
let otError = null;
let busy = false;
const openLists = new Set(); // aufgeklappte Listen-Blöcke über den Neuaufbau retten

export async function loadSync() {
  if (!store.me?.isAdmin) { data = null; return; }
  try { data = await api('sync'); } catch { data = null; }
  if (data?.hasToken && data.url && !ot) await testConnection(true);
}

async function testConnection(quiet = false) {
  try { ot = await api('sync/test', { method: 'POST' }); otError = null; if (!quiet) toast(`Verbunden mit OpenTodo ${ot.version}.`); }
  catch (e) { ot = null; otError = e.message; if (!quiet) toast('Keine Verbindung: ' + e.message); }
}

const INTERVALS = [1, 2, 3, 4, 6, 8, 12, 24];
const DUE = [['', 'keine Fälligkeit'], ['0', 'heute'], ['1', 'morgen'], ['2', 'in 2 Tagen'], ['3', 'in 3 Tagen'], ['7', 'in einer Woche']];

function listBlock(l) {
  const s = l.settings;
  const projects = ot?.projects ?? [];
  const project = projects.find(p => p.id === s.projectId);
  const projOptions = [`<option value="">Automatisch: Projekt „${esc(l.title || 'Ohne Titel')}“ (finden oder anlegen)</option>`]
    .concat(projects.map(p => `<option value="${esc(p.id)}" ${p.id === s.projectId ? 'selected' : ''}>${esc(p.name)}</option>`));
  if (s.projectId && !project) projOptions.push(`<option value="${esc(s.projectId)}" selected>${esc(s.projectName ?? s.projectId)}</option>`);
  const set = store.groupSets.find(g => g.id === l.groupSetId) ?? (l.type === 'shopping' ? store.groupSets.find(g => g.kind === 'shop') : null);
  // Abschnitte im Projekt kommen aus HaNotes (Name + Reihenfolge der Gruppen) – nur Hinweis, keine Zuordnung nötig
  const map = set && set.groups.length ? `<p class="muted sl-hint">${icon('layers', 14)} Abschnitte im Projekt = Gruppen aus HaNotes
    (${set.groups.map(g => esc(g.name)).join(', ')}) – Name und Reihenfolge werden bei jedem Sync übernommen.</p>` : '';
  const state = s.enabled ? `an → ${esc(project?.name ?? s.projectName ?? 'automatisch')}` : 'aus';
  return `<details class="set" data-synclist="${l.noteId}" ${openLists.has(l.noteId) ? 'open' : ''}>
    <summary>${l.type === 'shopping' ? icon('cart', 15) : icon('checklist', 15)} ${esc(l.title || 'Ohne Titel')} <span class="muted">· ${state}</span></summary>
    <label class="opt"><input type="checkbox" class="sl-enabled" ${s.enabled ? 'checked' : ''}> <span>Nach OpenTodo übertragen</span></label>
    <label class="sl-row"><span>Ziel-Projekt</span><select class="sl-project">${projOptions.join('')}</select></label>
    <label class="opt"><input type="checkbox" class="sl-cleanup" ${s.cleanup ? 'checked' : ''}>
      <span>Nach der Übertragung aus HaNotes entfernen<small>Abhaken wird dann nicht mehr abgeglichen.</small></span></label>
    <label class="sl-row"><span>Fälligkeit</span><select class="sl-due">${DUE.map(([v, t]) => `<option value="${v}" ${String(s.dueDays ?? '') === v ? 'selected' : ''}>${t}</option>`).join('')}</select>
      <input type="time" class="sl-time" value="${esc(s.dueTime ?? '')}" ${s.dueDays == null ? 'disabled' : ''} title="Uhrzeit mit Erinnerung (leer = ganztägig)"></label>
    ${map}
    <div class="actions"><button type="button" class="btn small" data-syncrun="${l.noteId}" ${s.enabled ? '' : 'disabled'}>Nur diese Liste jetzt übertragen</button></div>
  </details>`;
}

export function syncBody() {
  if (!data) return '<p class="muted">Sync-Einstellungen konnten nicht geladen werden.</p>';
  const runs = data.runs.map(r => `<li class="${r.ok ? '' : 'err'}"><b>${r.ok ? '✓' : '⚠'} ${esc(relTime(r.started))}</b>
      <span class="muted">(${esc(r.trigger)})</span> ${esc(r.summary)}${r.errors.length ? `<br><small>${r.errors.map(esc).join('<br>')}</small>` : ''}</li>`).join('');
  const status = ot ? `${icon('info', 14)} Verbunden mit OpenTodo ${esc(ot.version)}` : otError ? `⚠ ${esc(otError)}` : '';
  const runBtn = `<button type="button" class="btn primary small" data-syncrun="" ${busy ? 'disabled' : ''}>${busy ? 'Läuft …' : 'Jetzt synchronisieren'}</button>`;
  // Verbindung (Adresse, Token, Takt) wird in HA eingestellt, wenn die HA-Erweiterung verbunden ist
  const connection = store.me?.haManaged
    ? `<p>${data.url ? esc(data.url) : 'Keine Adresse'} · ${data.enabled ? `alle ${data.intervalHours === 1 ? 'Stunde' : data.intervalHours + ' Stunden'}` : 'automatisch aus'}</p>
      ${inHaHint('OpenTodo')}
      <div class="actions">${runBtn}</div>`
    : `<label class="sl-row"><span>Adresse</span><input id="syncUrl" type="url" value="${esc(data.url)}" placeholder="https://todo.example.com"></label>
    <label class="sl-row"><span>API-Token</span><input id="syncToken" type="password" autocomplete="off"
      placeholder="${data.hasToken ? 'gespeichert – nur zum Ändern ausfüllen' : 'ot_… (Bereich „full“)'}"></label>
    <label class="sl-row"><span>Takt</span><select id="syncInterval">${INTERVALS.map(h => `<option value="${h}" ${h === data.intervalHours ? 'selected' : ''}>alle ${h === 1 ? 'Stunde' : h + ' Stunden'}</option>`).join('')}</select></label>
    <label class="opt"><input type="checkbox" id="syncEnabled" ${data.enabled ? 'checked' : ''}> <span>Automatisch synchronisieren</span></label>
    <div class="actions">
      <button type="button" class="btn small" data-synctest>Verbindung testen</button>
      <button type="button" class="btn small" data-syncsave>Speichern</button>
      ${runBtn}
    </div>`;
  return `<p class="muted">Überträgt ausgewählte Listen regelmäßig nach OpenTodo. Abhaken wird in beide Richtungen abgeglichen.</p>
    ${connection}
    ${status ? `<p class="sl-status">${status}</p>` : ''}
    <h4 class="sub">Listen</h4>
    ${data.lists.length ? data.lists.map(listBlock).join('') : '<p class="muted">Noch keine Listen.</p>'}
    <h4 class="sub">Protokoll</h4>
    ${runs ? `<ul class="sl-runs">${runs}</ul>` : '<p class="muted">Noch kein Lauf.</p>'}`;
}

/** Einstellungen eines Listen-Blocks lesen und speichern. */
async function saveList(block) {
  const q = sel => block.querySelector(sel);
  const noteId = Number(block.dataset.synclist);
  const old = data.lists.find(l => l.noteId === noteId)?.settings ?? {};
  const projectId = q('.sl-project').value || null;
  const dueDays = q('.sl-due').value === '' ? null : Number(q('.sl-due').value);
  const body = {
    enabled: q('.sl-enabled').checked, cleanup: q('.sl-cleanup').checked,
    projectId, projectName: projectId ? (ot?.projects.find(p => p.id === projectId)?.name ?? old.projectName ?? null) : null,
    dueDays, dueTime: dueDays == null ? null : (q('.sl-time').value || null),
    // Anderes Projekt → gemerkte Abschnitte passen nicht mehr (sonst unverändert lassen)
    sectionMap: projectId === (old.projectId ?? null) ? undefined : {},
  };
  await api(`sync/lists/${noteId}`, { method: 'PUT', body });
  data = await api('sync');
}

/** Ereignisse des Sync-Abschnitts; rerender baut das Zahnrad-Menü neu auf. */
export function wireSync(dlg, rerender) {
  dlg.addEventListener('toggle', e => {
    const id = e.target.dataset?.synclist;
    if (id) e.target.open ? openLists.add(Number(id)) : openLists.delete(Number(id));
  }, true);

  dlg.addEventListener('change', async e => {
    const block = e.target.closest('[data-synclist]');
    if (!block || !data) return;
    try { await saveList(block); rerender(); } catch (err) { toast('Fehler: ' + err.message); }
  });

  dlg.addEventListener('click', async e => {
    const t = e.target;
    if (!data) return;
    if (t.closest('[data-syncsave]') || t.closest('[data-synctest]')) {
      e.preventDefault();
      const token = dlg.querySelector('#syncToken').value.trim();
      try {
        await api('sync/config', { method: 'PUT', body: {
          url: dlg.querySelector('#syncUrl').value.trim(), token: token || null,
          intervalHours: Number(dlg.querySelector('#syncInterval').value), enabled: dlg.querySelector('#syncEnabled').checked } });
        data = await api('sync');
        if (t.closest('[data-synctest]')) await testConnection(); else toast('Gespeichert.');
      } catch (err) { toast('Fehler: ' + err.message); }
      return rerender();
    }
    const run = t.closest('[data-syncrun]');
    if (run && !busy) {
      e.preventDefault();
      busy = true;
      rerender();
      try {
        const noteId = run.dataset.syncrun ? Number(run.dataset.syncrun) : null;
        const r = await api('sync/run', { method: 'POST', body: { noteId } });
        toast(r.ok ? 'Sync fertig: ' + r.summary : 'Sync mit Fehlern – siehe Protokoll.');
        data = await api('sync');
        await testConnection(true); // neue Projekte/Abschnitte für die Auswahl
        await loadAll();
      } catch (err) { toast('Fehler: ' + err.message); }
      busy = false;
      rerender();
    }
  });
}
