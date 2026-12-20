import { store, allLabels } from './store.js';
import { $, esc } from './util.js';
import { icon } from './icons.js';
import { groupBadge } from './shopping.js';

const dlg = () => $('#popup');

/** Zeigt den Inhalt im Popup; resolve(value) schließt es. Escape/Abbrechen → null. */
function show(html, wire) {
  return new Promise(resolve => {
    const d = dlg();
    d.innerHTML = `<form class="popup" method="dialog">${html}</form>`;
    let done = false;
    const finish = v => { if (done) return; done = true; d.close(); resolve(v); };
    // Ein verspätetes close-Ereignis eines vorherigen Popups darf dieses nicht schließen
    d.onclose = () => { if (!d.open) finish(null); };
    d.querySelector('[data-cancel]')?.addEventListener('click', e => { e.preventDefault(); finish(null); });
    wire(d, finish);
    d.showModal();
  });
}

export function confirmDialog(text, okText = 'OK', danger = false) {
  return show(`<p>${esc(text)}</p>
    <div class="actions"><button class="btn" data-cancel>Abbrechen</button>
    <button class="btn ${danger ? 'danger' : 'primary'}" data-ok>${esc(okText)}</button></div>`,
    (d, finish) => d.querySelector('[data-ok]').addEventListener('click', e => { e.preventDefault(); finish(true); }))
    .then(v => v === true);
}

/** Freigabe wählen: privat / Familie / bestimmte Personen. */
export function shareDialog(visibility, userIds) {
  const others = store.users.filter(u => u.id !== store.me.id);
  const people = others.length
    ? others.map(u => `<label class="opt"><input type="checkbox" name="u" value="${esc(u.id)}" ${userIds.includes(u.id) ? 'checked' : ''}> ${esc(u.name)}</label>`).join('')
    : '<p class="muted">Noch keine weiteren Familienmitglieder.</p>';
  const radio = (v, title, sub) => `<label class="opt"><input type="radio" name="vis" value="${v}" ${visibility === v ? 'checked' : ''}>
      <span>${title}<small>${sub}</small></span></label>`;
  return show(`<h3>Freigabe</h3>
    ${radio('private', 'Privat', 'Nur du siehst diese Notiz.')}
    ${radio('family', 'Familie', 'Alle Familienmitglieder sehen und bearbeiten sie.')}
    ${radio('users', 'Bestimmte Personen', 'Nur die ausgewählten Personen.')}
    <div class="indent" id="people">${people}</div>
    <div class="actions"><button class="btn" data-cancel>Abbrechen</button><button class="btn primary" data-ok>Übernehmen</button></div>`,
    (d, finish) => {
      const sync = () => {
        const v = d.querySelector('input[name=vis]:checked')?.value;
        d.querySelectorAll('#people input').forEach(i => { i.disabled = v !== 'users'; });
      };
      d.querySelectorAll('input[name=vis]').forEach(i => i.addEventListener('change', sync));
      sync();
      d.querySelector('[data-ok]').addEventListener('click', e => {
        e.preventDefault();
        const vis = d.querySelector('input[name=vis]:checked')?.value ?? 'private';
        const ids = [...d.querySelectorAll('#people input:checked')].map(i => i.value);
        finish({ visibility: vis === 'users' && ids.length === 0 ? 'private' : vis, userIds: vis === 'users' ? ids : [] });
      });
    });
}

/** Labels (je Benutzer) auswählen oder neu anlegen. */
export function labelsDialog(current) {
  const labels = [...new Set([...allLabels(), ...current])].sort((a, b) => a.localeCompare(b, 'de'));
  const row = (l, on) => `<label class="opt"><input type="checkbox" value="${esc(l)}" ${on ? 'checked' : ''}> ${esc(l)}</label>`;
  return show(`<h3>Labels</h3>
    <input type="text" id="newLabel" placeholder="Neues Label – Enter" maxlength="40">
    <div id="labelList">${labels.map(l => row(l, current.includes(l))).join('')}</div>
    <div class="actions"><button class="btn" data-cancel>Abbrechen</button><button class="btn primary" data-ok>Übernehmen</button></div>`,
    (d, finish) => {
      const input = d.querySelector('#newLabel');
      input.addEventListener('keydown', e => {
        if (e.key !== 'Enter') return;
        e.preventDefault();
        const v = input.value.trim();
        if (!v) return;
        const existing = [...d.querySelectorAll('#labelList input')].find(i => i.value.toLowerCase() === v.toLowerCase());
        if (existing) existing.checked = true;
        else d.querySelector('#labelList').insertAdjacentHTML('afterbegin', row(v, true));
        input.value = '';
      });
      d.querySelector('[data-ok]').addEventListener('click', e => {
        e.preventDefault();
        const v = input.value.trim();
        const picked = [...d.querySelectorAll('#labelList input:checked')].map(i => i.value);
        if (v && !picked.some(p => p.toLowerCase() === v.toLowerCase())) picked.push(v);
        finish(picked);
      });
    });
}

/**
 * Gruppe für einen Eintrag wählen (Gruppen der Gruppierung „set“).
 * Ergebnis: Gruppen-ID, 0 (keine), 'manage' (im Zahnrad-Menü bearbeiten) oder null (abgebrochen).
 */
export function categoryDialog(set, currentId) {
  const opt = (value, label) => `<label class="opt"><input type="radio" name="cat" value="${value}" ${(currentId ?? 0) === value ? 'checked' : ''}> ${label}</label>`;
  return show(`<h3>${esc(set.kind === 'shop' ? 'Zuordnung' : set.name)}</h3>
    ${set.groups.map(c => opt(c.id, [groupBadge(c.icon, c.name), esc(c.name)].filter(Boolean).join(' '))).join('')}
    ${opt(0, set.kind === 'shop' ? 'Ohne Zuordnung' : 'Ohne Gruppe')}
    <p class="muted">Die Zuordnung wird für diesen Eintrag gemerkt.</p>
    <div class="actions"><button class="btn" data-manage>Gruppen bearbeiten …</button><button class="btn" data-cancel>Abbrechen</button></div>`,
    (d, finish) => {
      d.querySelectorAll('input[name=cat]').forEach(i => i.addEventListener('change', () => finish(Number(i.value))));
      d.querySelector('[data-manage]').addEventListener('click', e => { e.preventDefault(); finish('manage'); });
    });
}

/** Gruppierung einer normalen Liste wählen. Ergebnis: Gruppierungs-ID, 0 (keine), 'manage' oder null. */
/** allowNone = false: Einkaufsliste (immer gruppiert – Ladenbereiche oder z. B. „Läden“). */
export function groupSetDialog(currentId, { allowNone = true } = {}) {
  const opt = (value, label) => `<label class="opt"><input type="radio" name="gs" value="${value}" ${(currentId ?? 0) === value ? 'checked' : ''}> ${label}</label>`;
  return show(`<h3>Gruppieren nach …</h3>
    ${allowNone ? opt(0, 'Nicht gruppieren') : ''}
    ${store.groupSets.map(s => opt(s.id, `${esc([s.icon, s.name].filter(Boolean).join(' '))} <small class="muted">(${s.groups.map(g => esc(g.name)).slice(0, 4).join(', ')}${s.groups.length > 4 ? ', …' : ''})</small>`)).join('')}
    <div class="actions"><button class="btn" data-manage>Gruppierungen verwalten …</button><button class="btn" data-cancel>Abbrechen</button></div>`,
    (d, finish) => {
      d.querySelectorAll('input[name=gs]').forEach(i => i.addEventListener('change', () => finish(Number(i.value))));
      d.querySelector('[data-manage]').addEventListener('click', e => { e.preventDefault(); finish('manage'); });
    });
}

/** Notiztyp wechseln (Text, Liste, Einkaufsliste). */
export function typeDialog(current) {
  const types = [['text', icon('text', 18) + ' Text'], ['list', icon('checklist', 18) + ' Liste'], ['shopping', icon('cart', 18) + ' Einkaufsliste']];
  return show(`<h3>Umwandeln in …</h3>
    ${types.filter(([t]) => t !== current).map(([t, label]) => `<label class="opt"><input type="radio" name="t" value="${t}"> ${label}</label>`).join('')}
    <div class="actions"><button class="btn" data-cancel>Abbrechen</button></div>`,
    (d, finish) => d.querySelectorAll('input[name=t]').forEach(i => i.addEventListener('change', () => finish(i.value))));
}
