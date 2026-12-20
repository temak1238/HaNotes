import { api } from './api.js';
import { store, loadAll, loadCategories, onChange } from './store.js';
import { icon } from './icons.js';
import { $, esc, toast } from './util.js';
import { loadSync, syncBody, wireSync } from './sync-settings.js';
import { loadHa, haBody, wireHa, inHaHint } from './ha-settings.js';

// Zahnrad-Menü für alle: aufklappbare Abschnitte Familie · Einkaufslisten (Ladenbereiche) · Eigene Gruppierungen · Info.
// Jede Änderung geht sofort an den Server; andere Geräte bekommen sie über den Live-Abgleich.

const dlg = $('#settings');
const open = new Set(['shop']);   // aufgeklappte Abschnitte / Gruppierungen („set:<id>“)
let confirm = null;               // „g:<id>“ oder „s:<id>“ – Löschen wartet auf Bestätigung
let family = null;                // { configured, accounts } – nur für Admins geladen

export async function openSettings(section = null, setId = null) {
  if (section) open.add(section);
  if (setId) { open.add('custom'); open.add('set:' + setId); }
  confirm = null;
  family = null;
  if (store.me?.isAdmin) {
    try { family = await api('settings/family'); } catch { /* Abschnitt zeigt dann nur die Mitglieder */ }
    await Promise.all([loadSync(), loadHa()]);
  }
  render();
  dlg.showModal();
  if (setId) dlg.querySelector(`[data-set-block="${setId}"]`)?.scrollIntoView({ block: 'nearest' });
}

onChange(() => { if (dlg.open && !dlg.contains(document.activeElement)) render(); });
wireSync(dlg, () => render());
wireHa(dlg, () => render());

// ---------- Darstellung ----------

const sec = (key, ic, title, body) => `<details class="sec" data-sec="${key}" ${open.has(key) ? 'open' : ''}>
  <summary>${icon(ic, 20)}<span>${title}</span></summary><div class="sec-body">${body}</div></details>`;

function groupEditor(set) {
  const n = set.groups.length;
  const rows = set.groups.map((g, i) => `<li class="cat-row" data-group="${g.id}" data-set="${set.id}">
      <input class="cat-icon g-icon" value="${esc(g.icon)}" maxlength="8" aria-label="Symbol" placeholder="🏷" title="Emoji oder Kürzel (z. B. AL) – leer: Anfangsbuchstabe">
      <input class="cat-name g-name" value="${esc(g.name)}" maxlength="40" aria-label="Name">
      <button type="button" class="icon-btn small" data-gmove="-1" ${i === 0 ? 'disabled' : ''} title="Nach oben">↑</button>
      <button type="button" class="icon-btn small" data-gmove="1" ${i === n - 1 ? 'disabled' : ''} title="Nach unten">↓</button>
      ${confirm === 'g:' + g.id
        ? `<button type="button" class="btn danger small" data-gdel="${g.id}">Löschen?</button>`
        : `<button type="button" class="icon-btn small" data-ask="g:${g.id}" title="Löschen">${icon('close', 16)}</button>`}</li>`).join('');
  return `<ul class="cat-list">${rows || '<li class="muted">Noch keine Gruppen.</li>'}</ul>
    <div class="cat-row new" data-newgroup="${set.id}">
      <input class="cat-icon" maxlength="8" placeholder="🏷" aria-label="Symbol" title="Emoji oder Kürzel (z. B. AL) – leer: Anfangsbuchstabe">
      <input class="cat-name" maxlength="40" placeholder="Neue Gruppe – Enter für die nächste" aria-label="Name" enterkeyhint="enter">
      <button type="button" class="btn primary small" data-gadd="${set.id}">Hinzufügen</button></div>`;
}

function familyBody() {
  if (store.me.isAdmin && store.me.haManaged) {
    const names = store.users.map(u => esc(u.name)).join(', ') || '–';
    return `<p>${names}</p>${inHaHint('Familie')}`;
  }
  if (!store.me.isAdmin || !family) {
    const names = store.users.map(u => esc(u.name)).join(', ') || '–';
    return `<p>${names}</p><p class="muted">Nur Home-Assistant-Admins können festlegen, wer zur Familie gehört.</p>`;
  }
  const isOn = a => family.configured ? family.configured.includes(a.id) : a.active;
  const rows = family.accounts.slice().sort((a, b) => (a.name || a.username).localeCompare(b.name || b.username, 'de'))
    .map(a => `<label class="opt"><input type="checkbox" class="fam" value="${esc(a.id)}" ${isOn(a) ? 'checked' : ''}>
      <span>${esc(a.name || a.username)}<small>${esc(a.username)}${a.admin ? ' · Admin' : ''}${a.active ? '' : ' · deaktiviert'}</small></span></label>`).join('');
  return `<p class="muted">Wer zur Familie gehört, sieht Familien-Notizen und kann für Freigaben gewählt werden.
      Technische Konten (Geräte, Wand-Dashboards) abwählen.</p>${rows}
    <div class="actions"><button type="button" class="btn primary" data-famsave>Familie speichern</button></div>`;
}

function mainListBody() {
  const lists = [...store.notes.values()].filter(n => n.type === 'shopping' && !n.archived)
    .sort((a, b) => a.title.localeCompare(b.title, 'de'));
  const main = store.me.mainShoppingId;
  const rows = lists.map(n => `<label class="opt"><input type="radio" name="mainlist" value="${n.id}" ${n.id === main ? 'checked' : ''} ${store.me.isFamily ? '' : 'disabled'}>
      <span>${esc(n.title || 'Ohne Titel')}<small>${n.visibility === 'family' ? 'Familie' : n.visibility === 'users' ? 'Bestimmte Personen' : 'Privat'}${n.canManage ? '' : ' · von ' + esc(n.ownerName)}</small></span></label>`).join('');
  return `<h4 class="sub">Haupt-Einkaufsliste</h4>
    <p class="muted">Öffnet sich mit ${icon('cart', 14)} und ist später das Ziel von Sprachbefehlen.</p>
    ${rows || '<p class="muted">Noch keine – sie entsteht beim ersten Tippen auf den Einkaufswagen.</p>'}`;
}

function render() {
  const a = document.activeElement;
  const focus = a && dlg.contains(a) && a.matches('input')
    ? { sel: a.closest('[data-group]') ? `[data-group="${a.closest('[data-group]').dataset.group}"] .${a.classList[1] ?? a.classList[0]}`
        : a.closest('[data-newgroup]') ? `[data-newgroup="${a.closest('[data-newgroup]').dataset.newgroup}"] .${a.classList[0]}`
        : a.closest('[data-set-head]') ? `[data-set-head="${a.closest('[data-set-head]').dataset.setHead}"] .${a.classList[0]}`
        : a.id ? '#' + a.id : null, start: a.selectionStart }
    : null;
  const scroll = dlg.querySelector('.scroll')?.scrollTop ?? 0;
  // Noch nicht abgeschickte Eingaben (Neu-Zeilen, gerade bearbeitetes Feld) über den Neuaufbau retten
  const keep = new Map();
  dlg.querySelectorAll('[data-newgroup] input, #newSetRow input').forEach(i => {
    if (i.value) keep.set(i.closest('[data-newgroup]') ? `[data-newgroup="${i.closest('[data-newgroup]').dataset.newgroup}"] .${i.classList[0]}` : '#' + i.id, i.value);
  });
  if (focus?.sel && !keep.has(focus.sel) && a.value !== a.defaultValue) keep.set(focus.sel, a.value);

  const shop = store.groupSets.find(s => s.kind === 'shop');
  const custom = store.groupSets.filter(s => s.kind !== 'shop');
  const customBody = custom.map(s => `<details class="set" data-set-block="${s.id}" ${open.has('set:' + s.id) ? 'open' : ''}>
      <summary>${esc([s.icon, s.name].filter(Boolean).join(' '))} <span class="muted">· ${s.groups.length} Gruppen</span></summary>
      <div class="set-head cat-row" data-set-head="${s.id}">
        <input class="cat-icon set-icon" value="${esc(s.icon)}" maxlength="8" aria-label="Symbol" placeholder="🏷">
        <input class="cat-name set-name" value="${esc(s.name)}" maxlength="40" aria-label="Name der Gruppierung">
        ${confirm === 's:' + s.id
          ? `<button type="button" class="btn danger small" data-setdel="${s.id}">Gruppierung löschen?</button>`
          : `<button type="button" class="icon-btn small" data-ask="s:${s.id}" title="Gruppierung löschen">${icon('trash', 18)}</button>`}
      </div>
      ${groupEditor(s)}
      <div class="actions"><button type="button" class="btn primary small" data-newlist="${s.id}">${icon('checklist', 16)} Neue Liste mit dieser Gruppierung</button></div></details>`).join('')
    + `<div class="cat-row new" id="newSetRow"><input class="cat-icon" id="newSetIcon" maxlength="8" placeholder="🎬" aria-label="Symbol">
        <input class="cat-name" id="newSetName" maxlength="40" placeholder="Neue Gruppierung (z. B. Packliste)" aria-label="Name">
        <button type="button" class="btn primary small" data-setadd>Anlegen</button></div>
       <p class="muted">Eine normale Liste wählt ihre Gruppierung im Editor über ${icon('layers', 14)}.</p>`;

  dlg.innerHTML = `<form class="settings" method="dialog" autocomplete="off">
    <header class="settings-head"><h2>Einstellungen</h2><button type="button" class="btn" data-close>Fertig</button></header>
    <div class="scroll">
      ${sec('me', 'settings', 'Bedienung',
        `<label class="opt"><input type="checkbox" id="prefOpenKeyboard" ${store.me.prefs?.openKeyboard !== false ? 'checked' : ''}>
          <span>Tastatur beim Öffnen einer Notiz<small>Nur für dich. Aus: Notizen und Listen öffnen sich zum Anschauen,
          die Tastatur kommt erst, wenn du in ein Feld tippst. Neue Notizen starten immer mit Tastatur.</small></span></label>`)}
      ${sec('family', 'people', 'Familie', familyBody())}
      ${shop ? sec('shop', 'cart', 'Einkaufslisten · Gruppen',
        `<label class="opt"><input type="checkbox" id="prefShopAreas" ${store.me.prefs?.shopAreas !== false ? 'checked' : ''}>
          <span>Einkaufsliste nach Gruppen sortieren<small>Nur für dich. Aus: einfache Liste wie in Keep –
          selbst sortieren und einrücken. Die anderen sehen die Liste weiter so, wie sie es eingestellt haben.</small></span></label>`
        + mainListBody() + `<h4 class="sub">Gruppen</h4><p class="muted">Zum Beispiel Bereiche im Laden oder eure Läden. Die Reihenfolge hier ist die Reihenfolge in der Einkaufsliste. Gilt für alle Einkaufslisten; neu angelegte Gruppen lernen die Zuordnung von euch.</p>${groupEditor(shop)}`) : ''}
      ${sec('custom', 'layers', 'Eigene Gruppierungen', customBody)}
      ${store.me.isAdmin ? sec('voice', 'mic', 'Home Assistant · Sprache & Dashboard', haBody()) : ''}
      ${store.me.isAdmin ? sec('sync', 'convert', 'Sync mit OpenTodo', syncBody()) : ''}
      ${sec('info', 'info', 'Info', `<p>Angemeldet als <b>${esc(store.me.displayName)}</b>${store.me.isAdmin ? ' (Admin)' : ''}</p>
        <p class="muted">HaNotes ${esc(store.me.version)}${store.me.dev ? ' · Entwicklungsmodus' : ''}</p>`)}
    </div></form>`;

  dlg.querySelector('.scroll').scrollTop = scroll;
  for (const [sel, value] of keep) { const el = dlg.querySelector(sel); if (el) el.value = value; }
  if (focus?.sel) {
    const el = dlg.querySelector(focus.sel);
    el?.focus();
    try { el?.setSelectionRange(focus.start, focus.start); } catch { /* egal */ }
  }
}

// ---------- Aktionen ----------

const fail = e => toast('Fehler: ' + e.message);
async function run(fn) {
  try { await fn(); confirm = null; await loadCategories(); render(); } catch (e) { fail(e); }
}

async function addGroup(setId) {
  const row = dlg.querySelector(`[data-newgroup="${setId}"]`);
  const nameEl = row.querySelector('.cat-name'), iconEl = row.querySelector('.cat-icon');
  const name = nameEl.value.trim(), ic = iconEl.value;
  if (!name) return;
  nameEl.value = iconEl.value = ''; // vor dem Neuaufbau leeren, sonst landet der Text wieder in der Neu-Zeile
  await run(() => api(`groupsets/${setId}/groups`, { method: 'POST', body: { name, icon: ic } }));
  dlg.querySelector(`[data-newgroup="${setId}"] .cat-name`)?.focus(); // gleich die nächste Gruppe tippen
}

async function addSet() {
  const nameEl = $('#newSetName', dlg), iconEl = $('#newSetIcon', dlg);
  const name = nameEl.value.trim(), ic = iconEl.value;
  if (!name) return;
  nameEl.value = iconEl.value = '';
  let created;
  await run(async () => { created = await api('groupsets', { method: 'POST', body: { name, icon: ic } }); });
  if (created) { open.add('set:' + created.id); render(); dlg.querySelector(`[data-newgroup="${created.id}"] .cat-name`)?.focus(); }
}

dlg.addEventListener('toggle', e => {
  const d = e.target;
  const key = d.dataset?.sec ?? (d.dataset?.setBlock ? 'set:' + d.dataset.setBlock : null);
  if (key) d.open ? open.add(key) : open.delete(key);
}, true);

dlg.addEventListener('change', e => {
  const t = e.target;
  if (t.id === 'prefShopAreas') return run(async () => {
    await api('me/prefs', { method: 'PUT', body: { shopAreas: t.checked } });
    await loadAll(); // store.me.prefs neu → Editor und Kacheln zeichnen sich neu
  });
  if (t.id === 'prefOpenKeyboard') return run(async () => {
    await api('me/prefs', { method: 'PUT', body: { openKeyboard: t.checked } });
    store.me.prefs = { ...store.me.prefs, openKeyboard: t.checked };
  });
  if (t.name === 'mainlist') return run(async () => { await api('shopping/main', { method: 'PUT', body: { noteId: Number(t.value) } }); await loadAll(); });
  const g = t.closest('[data-group]');
  if (g && t.matches('.g-name, .g-icon'))
    return run(() => api('groups/' + g.dataset.group, { method: 'PATCH', body: t.matches('.g-name') ? { name: t.value } : { icon: t.value } }));
  const s = t.closest('[data-set-head]');
  if (s && t.matches('.set-name, .set-icon'))
    return run(() => api('groupsets/' + s.dataset.setHead, { method: 'PATCH', body: t.matches('.set-name') ? { name: t.value } : { icon: t.value } }));
});

dlg.addEventListener('keydown', e => {
  if (e.key !== 'Enter' || !e.target.matches('input')) return;
  e.preventDefault();
  const ng = e.target.closest('[data-newgroup]');
  if (ng) return addGroup(Number(ng.dataset.newgroup));
  if (e.target.closest('#newSetRow')) return addSet();
  e.target.blur(); // Änderung übernehmen
});

dlg.addEventListener('click', async e => {
  const t = e.target;
  if (t.closest('[data-close]')) { dlg.close(); return; }
  const nl = t.closest('[data-newlist]');
  if (nl) { dlg.close(); document.dispatchEvent(new CustomEvent('hanotes:newlist', { detail: { groupSetId: Number(nl.dataset.newlist) } })); return; }
  const ask = t.closest('[data-ask]');
  if (ask) { e.preventDefault(); confirm = ask.dataset.ask; return render(); }
  const gdel = t.closest('[data-gdel]');
  if (gdel) return run(() => api('groups/' + gdel.dataset.gdel, { method: 'DELETE' }));
  const sdel = t.closest('[data-setdel]');
  if (sdel) return run(() => api('groupsets/' + sdel.dataset.setdel, { method: 'DELETE' }));
  const gadd = t.closest('[data-gadd]');
  if (gadd) return addGroup(Number(gadd.dataset.gadd));
  if (t.closest('[data-setadd]')) return addSet();
  const mv = t.closest('[data-gmove]');
  if (mv) {
    const row = mv.closest('[data-group]');
    const set = store.groupSets.find(s => s.id === Number(row.dataset.set));
    const ids = set.groups.map(g => g.id);
    const i = ids.indexOf(Number(row.dataset.group)), j = i + Number(mv.dataset.gmove);
    if (j < 0 || j >= ids.length) return;
    [ids[i], ids[j]] = [ids[j], ids[i]];
    return run(() => api(`groupsets/${set.id}/order`, { method: 'PUT', body: { ids } }));
  }
  if (t.closest('[data-famsave]')) {
    const ids = [...dlg.querySelectorAll('input.fam:checked')].map(i => i.value);
    try {
      await api('settings/family', { method: 'PUT', body: { userIds: ids } });
      family = await api('settings/family');
      await loadAll();
      toast('Familie gespeichert.');
      render();
    } catch (err) { fail(err); }
  }
});
