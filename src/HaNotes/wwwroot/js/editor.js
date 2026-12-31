import { api } from './api.js';
import { store, put, drop, refresh, onChange, userName } from './store.js';
import { shareDialog, labelsDialog, confirmDialog, categoryDialog, amountDialog, groupSetDialog, typeDialog } from './dialogs.js';
import { openSettings } from './settings.js';
import { catBadge, catName, catTitle, groupByCategory, noteSet } from './shopping.js';
import { icon } from './icons.js';
import { buildTree, flatten, syncDoneLocal } from './tree.js';
import { tap, shownValue } from './counter.js';
import { $, esc, debounce, toast, COLORS, COLOR_NAMES, relTime } from './util.js';
import { attachmentsHtml, pickFiles, uploadFiles, openViewer } from './attachments.js';

const dlg = $('#editor');

/**
 * cur.id    = bestehende Notiz (Änderungen gehen sofort an den Server, Live-Abgleich aktualisiert die Ansicht)
 * cur.draft = neue Text-/Listen-Notiz (lokal; wird beim Schließen angelegt, wenn sie Inhalt hat)
 * cur.createdNow = Einkaufsliste/Zähler wurde beim Öffnen angelegt → beim Schließen ohne Inhalt wieder löschen
 */
let cur = null;
let pending = {};          // Titel/Text, die noch nicht gespeichert sind
let showPalette = false;
let lastHtml = '';         // zuletzt gerendertes Editor-HTML (Neuaufbau nur bei Änderungen)
let sugg = { list: [], visible: false };
let history = null;        // geladener Zählerverlauf (nur bei geöffnetem Verlauf)

const note = () => cur && (cur.id ? store.notes.get(cur.id) : cur.draft);
// Einkaufsliste ohne Ladenbereiche (persönliche Einstellung): verhält sich wie eine normale Liste (Ziehen, Einrücken)
const flatShop = n => n?.type === 'shopping' && store.me?.prefs?.shopAreas === false;
// Ziehen und Einrücken: normale Listen und Einkaufslisten (mit und ohne Gruppen)
const treeList = n => n?.type === 'list' || n?.type === 'shopping';
// Eingeklappte Gruppen: persönlich, je Liste (Entwürfe haben noch keine Id → dort nicht einklappbar)
const isCollapsed = catId => !!cur?.id && !!store.me?.prefs?.collapsed?.includes(`${cur.id}:${catId ?? 0}`);
const isEmpty = n => !n.title.trim() && !n.body.trim() && !n.items.length && !n.counters.length && !n.attachments?.length;

export async function openEditor(existing, type = 'text', labels = [], { groupSetId = null } = {}) {
  pending = {};
  showPalette = false;
  lastHtml = '';
  sugg = { list: [], visible: false };
  history = null;
  if (existing) cur = { id: existing.id };
  else if (type === 'counter') {
    // Zähler arbeiten direkt mit dem Server (atomares Zählen) – sofort anlegen; leer beim Schließen wieder weg.
    try {
      const n = await api('notes', { method: 'POST', body: { type, labels } });
      put(n);
      cur = { id: n.id, createdNow: true };
    } catch (e) { toast('Anlegen fehlgeschlagen: ' + e.message); return; }
  } else {
    cur = { id: null, tmp: -1, draft: { type, title: '', body: '', color: '', visibility: 'private', shareUserIds: [], items: [], counters: [], pinned: false, labels, canManage: true, groupSetId } };
  }
  render();
  dlg.showModal();
  // Persönlich „Tastatur beim Öffnen“ aus: bestehende Notizen nur anzeigen; neue bekommen den Cursor trotzdem
  if (existing && store.me?.prefs?.openKeyboard === false) document.activeElement?.blur();
  else focusStart(note());
}

/**
 * Cursor dorthin, wo man weiterschreibt – nicht in den Titel: Text → ans Ende des Textes,
 * Liste/Einkaufsliste → in die Zeile „hinzufügen“, Zähler → neuer Zähler (bzw. nirgends).
 */
function focusStart(n) {
  if (!n) return;
  if (n.type === 'text') {
    const ta = dlg.querySelector('textarea.body');
    if (!ta) return;
    ta.focus();
    ta.setSelectionRange(ta.value.length, ta.value.length);
    return;
  }
  const target = n.type === 'counter' ? dlg.querySelector('input.add-counter') : dlg.querySelector('.add-row input:not(.add-in-group)');
  if (target) target.focus();
  else document.activeElement?.blur(); // sonst setzt der Dialog den Cursor in den Titel
}

// ---------- Speichern ----------

const saveText = debounce(async () => {
  if (!cur?.id || !Object.keys(pending).length) return;
  const sent = { ...pending };
  try {
    const n = await api('notes/' + cur.id, { method: 'PATCH', body: sent });
    for (const k of Object.keys(sent)) if (pending[k] === sent[k]) delete pending[k];
    put(n);
  } catch (e) { fail(e); }
}, 600);

function fail(e) {
  if (e.status === 404) { toast('Die Notiz gibt es nicht mehr oder sie ist nicht mehr freigegeben.'); close(true); }
  else { toast('Fehler: ' + e.message); if (cur) render(true); } // DOM kann vom Server-Stand abweichen
}

async function patch(body) {
  if (!cur.id) { Object.assign(cur.draft, body); render(); return; }
  try { put(await api('notes/' + cur.id, { method: 'PATCH', body })); } catch (e) { fail(e); }
}

async function op(fn) {
  try { const r = await fn(); await refresh(cur.id); return r; } catch (e) { fail(e); }
}

function draftBody(d, type = d.type) {
  return {
    type, title: d.title, body: d.body, color: d.color, visibility: d.visibility,
    shareUserIds: d.shareUserIds, pinned: d.pinned, labels: d.labels, groupSetId: d.groupSetId ?? null,
    items: d.items.map(i => ({ text: i.text, done: i.done, categoryId: i.categoryId ?? null,
      parentIndex: i.parentId == null ? null : d.items.findIndex(p => p.id === i.parentId) })),
  };
}

async function close(skipSave = false) {
  if (!cur) return;
  const c = cur;
  if (!skipSave) await saveText.flush();
  cur = null;
  if (dlg.open) dlg.close();
  if (skipSave) return;
  if (!c.id) {
    const d = c.draft;
    if (!isEmpty(d)) {
      try { put(await api('notes', { method: 'POST', body: draftBody(d) })); }
      catch (e) { toast('Speichern fehlgeschlagen: ' + e.message); }
    }
  } else if (c.createdNow) {
    const n = store.notes.get(c.id);
    if (n && isEmpty(n)) {
      try { await api('notes/' + c.id, { method: 'DELETE' }); drop(c.id); } catch { /* bleibt eben leer */ }
    }
  }
}
dlg.addEventListener('cancel', e => { e.preventDefault(); close(); });
dlg.addEventListener('close', () => { if (cur) close(); }); // z. B. Formular per Enter abgeschickt
dlg.addEventListener('click', e => { if (e.target === dlg) close(); }); // Klick neben den Editor

// Live-Änderungen (eigene und fremde) in den offenen Editor übernehmen
onChange(id => {
  if (!cur?.id || (id !== null && id !== cur.id)) return;
  if (!store.notes.has(cur.id)) { toast('Die Notiz wurde gelöscht oder die Freigabe entzogen.'); close(true); return; }
  render();
  if (history) reloadHistory();
});
const reloadHistory = debounce(() => loadHistory(), 400);

// ---------- Darstellung ----------

function itemRow(i, kind, { child = false, drag = !i.done, grouped = false, flat = false, sortable = false } = {}) {
  const tree = kind === 'list' || flat || sortable;
  const handle = tree && drag
    ? `<span class="handle" title="Ziehen: verschieben · nach rechts: Unterpunkt · nach links: herausholen">${icon('handle', 18)}</span>`
    : tree ? `<span class="handle" style="visibility:hidden">${icon('handle', 18)}</span>` : '';
  const shop = kind === 'shopping';
  const cat = ((shop && !flat) || grouped) && !i.done && !child
    ? `<button type="button" class="cat-btn" data-cat="${i.id}" title="Gruppe: ${esc(catName(i.categoryId))}">${(i.categoryId && catBadge(i.categoryId)) || icon('layers', 16)}</button>` : '';
  const q = shop ? i.amountLabel : '';
  // Neue Notiz (noch nicht gespeichert): die Menge steht bis zum Speichern im Text
  const qty = !shop || !cur.id ? ''
    : i.done ? (q ? `<span class="qty-done">${esc(q)}</span>` : '')
    : `<button type="button" class="qty ${q ? '' : 'none'}" data-amount="${i.id}" title="Menge ändern" aria-label="Menge${q ? ' ' + esc(q) : ''} ändern">${q ? esc(q) : '+'}</button>`;
  return `<li class="item ${i.done ? 'done' : ''} ${child ? 'child' : ''}" data-item="${i.id}">
    ${handle}<input type="checkbox" ${i.done ? 'checked' : ''} aria-label="erledigt">
    <input class="text" value="${esc(i.text)}" maxlength="2000">
    ${qty}${cat}<button type="button" class="del" title="Entfernen">✕</button></li>`;
}

function shareText(n) {
  if (n.visibility === 'family') return icon('people', 14) + ' Familie';
  if (n.visibility === 'users') return icon('people', 14) + ' ' + esc(n.shareUserIds.map(userName).join(', '));
  return icon('lock', 14) + ' Privat';
}

function suggestHtml() {
  if (!sugg.visible || !sugg.list.length) return '';
  return sugg.list.map(s => `<span class="sugg"><button type="button" data-sugg="${esc(s.text)}">${s.categoryId && catBadge(s.categoryId) ? catBadge(s.categoryId) + ' ' : ''}${esc(s.text)}</button><button type="button" class="sugg-del" data-forget="${esc(s.text)}" title="Nicht mehr vorschlagen" aria-label="${esc(s.text)} nicht mehr vorschlagen">✕</button></span>`).join('');
}

/** Gruppen-Überschrift zum Ein-/Ausklappen; eingeklappt mit Anzahl der offenen Einträge. */
function catHead(catId, label, count) {
  if (!cur.id) return `<h4 class="cat-title">${label}</h4>`;
  const shut = isCollapsed(catId);
  return `<h4 class="cat-title ${shut ? 'collapsed' : ''}"><button type="button" class="cat-toggle" data-collapse="${catId ?? 0}"
    aria-expanded="${!shut}" title="${shut ? 'Ausklappen' : 'Einklappen'}">${icon('chevron', 16)}<span>${label}</span>${shut && count ? `<span class="cat-count">${count}</span>` : ''}</button></h4>`;
}

async function toggleGroup(catId) {
  const me = store.me, noteId = cur.id, key = `${noteId}:${catId}`;
  const set = on => {
    const rest = (me.prefs?.collapsed ?? []).filter(x => x !== key);
    me.prefs = { ...me.prefs, collapsed: on ? [...rest, key] : rest };
    render();
  };
  const collapsed = !isCollapsed(catId);
  set(collapsed); // sofort zeigen, dann speichern
  try { await api('me/collapsed', { method: 'PUT', body: { noteId, groupId: catId, collapsed } }); }
  catch (e) { set(!collapsed); toast('Ansicht nicht gespeichert: ' + e.message); }
}

function listBody(n) {
  const shop = n.type === 'shopping';
  let openHtml, doneHtml, doneCount;
  const set = flatShop(n) ? null : noteSet(n);
  const title = id => id !== null ? catTitle(id) : !shop ? 'Ohne Gruppe' : 'Ohne Zuordnung';
  if (shop && set) {
    const open = n.items.filter(i => !i.done), done = n.items.filter(i => i.done);
    // Unterpunkte (aus der Ansicht ohne Bereiche) stehen unter ihrem Oberpunkt, im Bereich des Oberpunkts
    const kids = new Map();
    for (const i of open) if (i.parentId != null) kids.set(i.parentId, [...(kids.get(i.parentId) ?? []), i]);
    const roots = open.filter(i => i.parentId == null || !open.some(p => p.id === i.parentId));
    const withKids = i => itemRow(i, 'shopping', { sortable: true }) + (kids.get(i.id) ?? []).map(ch => itemRow(ch, 'shopping', { child: true, sortable: true })).join('');
    // Alle Ladenbereiche zeigen – auch leere –, jeder mit eigener Eingabezeile (Artikel direkt ins „Kühlregal“)
    const grouped = new Map(groupByCategory(roots, set).map(g => [g.categoryId, g.items]));
    const size = catId => (grouped.get(catId) ?? []).reduce((s, i) => s + 1 + (kids.get(i.id)?.length ?? 0), 0);
    // Eingeklappt blendet nur das CSS aus: Die Reihenfolge wird beim Ziehen aus dem DOM gelesen (structureFromDom)
    const block = catId => `${catHead(catId, title(catId), size(catId))}
        <ul class="open" data-cat="${catId ?? 0}">${(grouped.get(catId) ?? []).map(withKids).join('')}</ul>
        <div class="add-row group-add">＋ <input class="add-in-group" data-addcat="${catId ?? 0}" placeholder="In ${esc(catId === null ? 'Ohne Zuordnung' : catName(catId))} eintragen" maxlength="2000" enterkeyhint="enter"></div>`;
    // Nicht zugeordnete Artikel zuerst – sie sollen auffallen und nicht unter allen Läden verschwinden
    openHtml = (grouped.has(null) ? block(null) : '') + (set?.groups ?? []).map(g => block(g.id)).join('');
    doneHtml = done.map(i => itemRow(i, 'shopping')).join('');
    doneCount = done.length;
  } else {
    // Oberpunkte mit ihren Unterpunkten; ein Block wandert erst ins „Erledigt“, wenn der Oberpunkt abgehakt ist.
    // Mit Gruppierung: Blöcke unter Gruppen-Überschriften (Gruppe gilt für den Oberpunkt).
    const nodes = buildTree(n.items);
    const kind = shop ? 'shopping' : 'list'; // shop hier = Einkaufsliste ohne Ladenbereiche
    const rows = list => list.flatMap(x => [itemRow(x.item, kind, { grouped: !!set, flat: shop }),
      ...x.children.map(ch => itemRow(ch, kind, { child: true, drag: !x.item.done, flat: shop }))]).join('');
    const openNodes = nodes.filter(x => !x.item.done), doneNodes = nodes.filter(x => x.item.done);
    if (set) {
      const byRoot = new Map(openNodes.map(x => [x.item.id, x]));
      // Alle Gruppen zeigen – auch leere –, jede mit eigener Eingabezeile (Eintrag direkt unter „Filme“)
      const grouped = new Map(groupByCategory(openNodes.map(x => x.item), set).map(g => [g.categoryId, g.items]));
      const size = catId => (grouped.get(catId) ?? []).reduce((s, i) => s + 1 + byRoot.get(i.id).children.length, 0);
      const block = (catId, label) => `${catHead(catId, label, size(catId))}
        <ul class="open" data-cat="${catId ?? 0}">${rows((grouped.get(catId) ?? []).map(i => byRoot.get(i.id)))}</ul>
        <div class="add-row group-add">＋ <input class="add-in-group" data-addcat="${catId ?? 0}" placeholder="In ${esc(catId === null ? 'Ohne Gruppe' : catName(catId))} eintragen" maxlength="2000" enterkeyhint="enter"></div>`;
      openHtml = (grouped.has(null) ? block(null, title(null)) : '')
        + set.groups.map(g => block(g.id, title(g.id))).join('');
    } else openHtml = `<ul class="open">${rows(openNodes)}</ul>`;
    doneHtml = rows(doneNodes);
    doneCount = flatten(doneNodes).length;
  }
  const mainAdd = `<div class="add-row ${set ? 'main-add' : ''}">＋ <input placeholder="${shop ? (set ? 'Artikel hinzufügen – wird zugeordnet' : 'Artikel hinzufügen') : set ? 'Eintrag – Gruppe wird erkannt' : 'Listenelement'}" maxlength="2000" enterkeyhint="enter"></div>
    ${shop ? `<div class="suggest">${suggestHtml()}</div>` : ''}`;
  // Mit Gruppen (Einkaufsliste, gruppierte Liste) steht die allgemeine Zeile oben – sonst muss man an allen Gruppen
  // vorbei nach unten scrollen; ohne Gruppen bleibt sie wie in Keep unter der Liste.
  return `${set ? mainAdd : ''}${openHtml}${set ? '' : mainAdd}
    ${doneCount ? `<details class="done" ${cur.doneOpen ? 'open' : ''}><summary>${doneCount} ${shop ? 'im Wagen' : 'erledigt'}</summary>
      <ul>${doneHtml}</ul>
      <button type="button" class="link-btn" data-act="clearDone">${shop ? 'Einkauf abschließen (Erledigtes löschen)' : 'Erledigte löschen'}</button></details>` : ''}`;
}

function counterBody(n) {
  const sum = n.counters.reduce((s, c) => s + shownValue(c), 0);
  return `<ul class="counters">${n.counters.map(c => `<li class="counter" data-counter="${c.id}">
      <input class="cname" value="${esc(c.name)}" maxlength="60" aria-label="Name">
      <button type="button" class="cbtn" data-delta="-1" aria-label="weniger">−</button>
      <span class="cval">${shownValue(c)}</span>
      <button type="button" class="cbtn plus" data-delta="1" aria-label="mehr">+</button>
      <button type="button" class="del" data-delcounter="${c.id}" title="Zähler löschen">✕</button></li>`).join('')}</ul>
    <div class="add-row">＋ <input class="add-counter" placeholder="Zähler hinzufügen (z. B. Name oder Getränk)" maxlength="60" enterkeyhint="done"></div>
    ${n.counters.length > 1 ? `<div class="csum">Summe: <b>${sum}</b></div>` : ''}
    ${n.counters.length ? `<button type="button" class="link-btn" data-act="reset">Alle auf 0 zurücksetzen</button>` : ''}
    <details class="history" ${history ? 'open' : ''}><summary>Verlauf</summary><ul class="hist">${historyHtml()}</ul></details>`;
}

function historyHtml() {
  if (!history) return '';
  if (!history.length) return '<li class="muted">Noch nichts gezählt.</li>';
  // Schnelles Tippen derselben Person auf denselben Zähler (≤ 2 Min.) als einen Eintrag zeigen
  const folded = [];
  for (const h of history) {
    const last = folded.at(-1);
    if (last && h.kind === 'count' && last.kind === 'count' && last.userName === h.userName && last.counterName === h.counterName
        && Math.abs(new Date(last.first) - new Date(h.at)) <= 120000) {
      last.delta += h.delta;
      last.first = h.at;
    } else folded.push({ ...h, first: h.at });
  }
  return folded.filter(h => h.kind !== 'count' || h.delta !== 0).map(h => {
    const when = relTime(h.at);
    if (h.kind === 'reset') {
      const snap = JSON.parse(h.snapshot || '[]').map(s => `${esc(s.Name)} ${s.Value}`).join(', ');
      return `<li><b>${esc(h.userName)}</b> hat zurückgesetzt <span class="muted">(${snap}) · ${when}</span></li>`;
    }
    return `<li><b>${esc(h.userName)}</b> ${h.delta > 0 ? '+' : ''}${h.delta} ${esc(h.counterName)} <span class="muted">· ${when}</span></li>`;
  }).join('');
}

async function loadHistory() {
  if (!cur?.id) return;
  try {
    history = await api(`notes/${cur.id}/history`);
    const ul = dlg.querySelector('ul.hist');
    if (ul) ul.innerHTML = historyHtml();
  } catch (e) { fail(e); }
}

function captureFocus() {
  const a = document.activeElement;
  if (!a || !dlg.contains(a) || !a.matches('input.title, textarea.body, input.text, input.cname, .add-row input')) return null;
  const li = a.closest('li.item'), ct = a.closest('li.counter');
  return {
    kind: a.matches('input.title') ? 'title' : a.matches('textarea.body') ? 'body' : li ? 'item' : ct ? 'cname' : 'add',
    id: li?.dataset.item ?? ct?.dataset.counter ?? a.dataset.addcat, value: a.value, start: a.selectionStart, end: a.selectionEnd,
  };
}

function restoreFocus(f) {
  if (!f) return;
  const el = f.kind === 'title' ? dlg.querySelector('input.title')
    : f.kind === 'body' ? dlg.querySelector('textarea.body')
    : f.kind === 'add' ? dlg.querySelector(f.id != null ? `.add-in-group[data-addcat="${f.id}"]` : '.add-row input:not(.add-in-group)')
    : f.kind === 'cname' ? dlg.querySelector(`li.counter[data-counter="${f.id}"] input.cname`)
    : dlg.querySelector(`li.item[data-item="${f.id}"] input.text`);
  if (!el) return;
  if (f.kind !== 'title' && f.kind !== 'body') el.value = f.value; // ungespeicherte Eingabe behalten
  el.focus({ preventScroll: true });
  try { el.setSelectionRange(f.start, f.end); } catch { /* egal */ }
}

function render(force = false) {
  const n = note();
  if (!n) return;
  const focus = captureFocus();
  const scrollTop = dlg.querySelector('.scroll')?.scrollTop ?? 0;
  const title = pending.title ?? n.title;
  const body = pending.body ?? n.body;
  const ownerLine = cur.id
    ? `${n.canManage ? '' : 'Von ' + esc(n.ownerName) + ' · '}${shareText(n)} · Geändert ${relTime(n.updated)}`
    : shareText(n);
  const content = n.type === 'text' ? `<textarea class="body" placeholder="Notiz schreiben …">${esc(body)}</textarea>`
    : n.type === 'counter' ? counterBody(n) : listBody(n);

  const html = `<form class="editor type-${n.type} ${n.color ? 'c-' + n.color : ''}" method="dialog" autocomplete="off">
    <div class="scroll">
      ${attachmentsHtml(n)}
      <input class="title" placeholder="Titel" maxlength="500" value="${esc(title)}">
      ${content}
    </div>
    ${showPalette ? `<div class="palette">${COLORS.map(c => `<button type="button" class="swatch ${c ? 'c-' + c : 'none'} ${n.color === c ? 'active' : ''}"
        data-color="${c}" title="${COLOR_NAMES[c]}"></button>`).join('')}</div>` : ''}
    <div class="meta">${ownerLine}${n.labels.length ? ' · ' + n.labels.map(esc).join(', ') : ''}</div>
    <div class="toolbar">
      <button type="button" class="icon-btn ${showPalette ? 'active' : ''}" data-act="palette" title="Farbe">${icon('palette')}</button>
      <button type="button" class="icon-btn ${n.pinned ? 'active' : ''}" data-act="pin" title="${n.pinned ? 'Loslösen' : 'Anheften'}">${icon('pin')}</button>
      <button type="button" class="icon-btn" data-act="labels" title="Labels">${icon('tag')}</button>
      <button type="button" class="icon-btn" data-act="attach" title="Bild oder PDF anhängen">${icon('clip')}</button>
      ${n.canManage ? `<button type="button" class="icon-btn" data-act="share" title="Freigabe">${icon('people')}</button>` : ''}
      ${['list', 'shopping'].includes(n.type) ? `<button type="button" class="icon-btn ${n.groupSetId && (n.type === 'list' || noteSet(n)?.kind !== 'shop') ? 'active' : ''}" data-act="group" title="Gruppieren nach …">${icon('layers')}</button>` : ''}
      ${['text', 'list', 'shopping'].includes(n.type) ? `<button type="button" class="icon-btn" data-act="type" title="Umwandeln">${icon('convert')}</button>` : ''}
      ${cur.id ? `<button type="button" class="icon-btn ${n.archived ? 'active' : ''}" data-act="archive" title="${n.archived ? 'Aus dem Archiv holen' : 'Archivieren'}">${icon('archive')}</button>` : ''}
      ${cur.id && (n.canManage || n.visibility === 'users') ? `<button type="button" class="icon-btn" data-act="delete" title="${n.canManage ? 'Löschen' : 'Für mich entfernen'}">${icon('trash')}</button>` : ''}
      <span class="spacer"></span>
      <button type="button" class="btn" data-act="close">Fertig</button>
    </div>
  </form>`;
  // Unverändert → DOM nicht ersetzen: sonst gehen Tipps verloren, die genau während eines Neuaufbaus landen
  if (!force && html === lastHtml && dlg.firstElementChild) return;
  lastHtml = html;
  dlg.innerHTML = html;

  const ta = dlg.querySelector('textarea.body');
  if (ta) autosize(ta);
  const sc = dlg.querySelector('.scroll');
  if (sc) sc.scrollTop = scrollTop;
  restoreFocus(focus);
}

function autosize(ta) {
  ta.style.height = 'auto';
  ta.style.height = Math.max(120, ta.scrollHeight) + 'px';
}

// ---------- Vorschläge (Einkaufsliste) ----------

function drawSuggest() {
  const box = dlg.querySelector('.suggest');
  if (box) box.innerHTML = suggestHtml();
}

const loadSuggest = debounce(async q => {
  if (!cur?.id || note()?.type !== 'shopping' || sugg.q !== q) return;
  const mine = sugg;
  try {
    const list = await api(`notes/${cur.id}/suggestions?q=${encodeURIComponent(q)}`);
    if (sugg !== mine || sugg.q !== q) return; // inzwischen weitergetippt, eingetragen oder andere Notiz
    sugg.list = list;
    drawSuggest();
  } catch { /* Vorschläge sind optional */ }
}, 150);

/** Vorschläge erst ab dem ersten Buchstaben – ohne Eingabe sähen sie aus wie Einträge der Liste. */
function fetchSuggest(q) {
  sugg.q = q;
  if (q) return loadSuggest(q);
  loadSuggest.cancel();
  sugg.list = [];
  drawSuggest();
}

async function forgetSuggest(text) {
  try {
    await api(`notes/${cur.id}/suggestions?text=${encodeURIComponent(text)}`, { method: 'DELETE' });
    toast(`„${text}“ wird nicht mehr vorgeschlagen.`);
    if (cur) fetchSuggest(sugg.q ?? '');
  } catch (e) { toast('Fehler: ' + e.message); }
}

function showSuggest(on) {
  sugg.visible = on;
  drawSuggest();
}

dlg.addEventListener('focusin', e => {
  if (e.target.matches('.type-shopping .add-row input:not(.add-in-group)')) { sugg.visible = true; fetchSuggest(e.target.value.trim()); }
});
dlg.addEventListener('focusout', e => {
  if (e.target.matches('.type-shopping .add-row input:not(.add-in-group)')) setTimeout(() => {
    if (!dlg.querySelector('.add-row input:not(.add-in-group)')?.matches(':focus')) showSuggest(false);
  }, 150);
});
// Vorschlag antippen, ohne dass das Eingabefeld den Fokus verliert (Tastatur bleibt offen)
dlg.addEventListener('pointerdown', e => { if (e.target.closest('.sugg')) e.preventDefault(); });

// ---------- Eingaben ----------

dlg.addEventListener('input', e => {
  const t = e.target;
  if (t.matches('input.title') || t.matches('textarea.body')) {
    const key = t.matches('input.title') ? 'title' : 'body';
    if (cur.id) { pending[key] = t.value; saveText(); }
    else cur.draft[key] = t.value;
    if (key === 'body') autosize(t);
  } else if (t.matches('.type-shopping .add-row input:not(.add-in-group)')) {
    fetchSuggest(t.value.trim());
  }
});

dlg.addEventListener('toggle', e => {
  if (!cur) return;
  if (e.target.matches('details.done')) cur.doneOpen = e.target.open;
  if (e.target.matches('details.history')) { if (e.target.open) loadHistory(); else history = null; }
}, true);

dlg.addEventListener('change', async e => {
  const t = e.target;
  const ct = t.closest('li.counter');
  if (ct && t.matches('input.cname')) {
    const name = t.value.trim();
    if (!name) return render(true); // leerer Name → alten wiederherstellen
    return op(() => api(`notes/${cur.id}/counters/${ct.dataset.counter}`, { method: 'PATCH', body: { name } }));
  }
  const li = t.closest('li.item');
  if (!li) return;
  const itemId = Number(li.dataset.item);
  if (t.type === 'checkbox') await setItem(itemId, { done: t.checked });
  else if (t.matches('input.text')) {
    const text = t.value.trim();
    if (!text) return deleteItem(itemId);
    await setItem(itemId, { text });
  }
});

dlg.addEventListener('keydown', async e => {
  const t = e.target;
  if (e.key === 'Tab' && t.matches('ul.open li.item input.text') && treeList(note())) {
    e.preventDefault();
    const li = t.closest('li.item');
    const text = t.value.trim();
    const item = note().items.find(i => i.id === Number(li.dataset.item));
    if (item && text && text !== item.text) await setItem(item.id, { text }); // Eingabe nicht verlieren
    await indent(dlg.querySelector(`li.item[data-item="${li.dataset.item}"]`), e.shiftKey);
    dlg.querySelector(`li.item[data-item="${li.dataset.item}"] input.text`)?.focus();
    return;
  }
  if (e.key !== 'Enter' && e.key !== 'Backspace') return;
  if (e.key === 'Enter' && t.matches('input.title')) {
    e.preventDefault();
    (dlg.querySelector('textarea.body') ?? dlg.querySelector('.add-row input:not(.add-in-group)'))?.focus();
  } else if (e.key === 'Enter' && t.matches('input.add-counter')) {
    e.preventDefault();
    const name = t.value.trim();
    if (!name) return;
    t.value = '';
    await op(() => api(`notes/${cur.id}/counters`, { method: 'POST', body: { name } }));
    dlg.querySelector('input.add-counter')?.focus();
  } else if (e.key === 'Enter' && t.closest('.add-row')) {
    e.preventDefault();
    const text = t.value.trim();
    if (!text) return;
    t.value = '';
    fetchSuggest('');
    const cat = t.dataset.addcat; // Zeile einer Gruppe → genau dort eintragen
    await addItem(text, cat != null ? Number(cat) : null);
    dlg.querySelector(cat != null ? `.add-in-group[data-addcat="${cat}"]` : '.add-row input:not(.add-in-group)')?.focus();
  } else if (e.key === 'Enter' && t.matches('li.item input.text, input.cname')) {
    e.preventDefault();
    dlg.querySelector('.add-row input:not(.add-in-group)')?.focus(); // „change“ beim Verlassen speichert
  } else if (e.key === 'Backspace' && t.matches('li.item input.text') && t.value === '') {
    e.preventDefault();
    const li = t.closest('li.item');
    const prev = li.previousElementSibling?.querySelector('input.text');
    await deleteItem(Number(li.dataset.item));
    prev?.focus();
  }
});

dlg.addEventListener('click', async e => {
  const t = e.target;
  const del = t.closest('li.item .del');
  if (del) return deleteItem(Number(del.closest('li.item').dataset.item));
  const sg = t.closest('[data-sugg]');
  if (sg) {
    // Angefangene Eingabe gehört zum Vorschlag → leeren, sonst trägt Enter sie zusätzlich ein
    const input = dlg.querySelector('.add-row input:not(.add-in-group)');
    if (input) input.value = '';
    fetchSuggest('');
    return addItem(sg.dataset.sugg);
  }
  const forget = t.closest('[data-forget]');
  if (forget) return forgetSuggest(forget.dataset.forget);
  const fold = t.closest('[data-collapse]');
  if (fold) return toggleGroup(Number(fold.dataset.collapse));
  const catBtn = t.closest('button[data-cat]');
  if (catBtn) {
    const item = note().items.find(i => i.id === Number(catBtn.dataset.cat));
    const set = noteSet(note());
    if (!item || !set) return;
    const cat = await categoryDialog(set, item.categoryId);
    if (cat === 'manage') return openSettings(set.kind === 'shop' ? 'shop' : null, set.kind === 'shop' ? null : set.id);
    if (cat !== null) await setItem(item.id, { categoryId: cat });
    return;
  }
  const qbtn = t.closest('button[data-amount]');
  if (qbtn) {
    const item = note().items.find(i => i.id === Number(qbtn.dataset.amount));
    const amount = item && await amountDialog(item.text, item.amountLabel);
    if (item && amount !== null && amount !== item.amountLabel) await setItem(item.id, { amount });
    return;
  }
  const delta = t.closest('[data-delta]');
  if (delta) return tap(cur.id, Number(delta.closest('li.counter').dataset.counter), Number(delta.dataset.delta));
  const delCounter = t.closest('[data-delcounter]');
  if (delCounter) {
    const c = note().counters.find(x => x.id === Number(delCounter.dataset.delcounter));
    if (c && await confirmDialog(`Zähler „${c.name}“ löschen?`, 'Löschen', true))
      await op(() => api(`notes/${cur.id}/counters/${c.id}`, { method: 'DELETE' }));
    return;
  }
  const att = t.closest('[data-att]');
  if (att && cur.id) return openViewer(note(), Number(att.dataset.att), deleteAttachment);
  const sw = t.closest('[data-color]');
  if (sw) return patch({ color: sw.dataset.color });
  const btn = t.closest('[data-act]');
  if (!btn) return;
  const n = note();
  switch (btn.dataset.act) {
    case 'close': return close();
    case 'attach': return attach(await pickFiles());
    case 'palette': showPalette = !showPalette; return render();
    case 'pin': return patch({ pinned: !n.pinned });
    case 'labels': {
      const labels = await labelsDialog(n.labels);
      if (labels) await patch({ labels });
      return;
    }
    case 'share': {
      const s = await shareDialog(n.visibility, n.shareUserIds);
      if (!s) return;
      if (!cur.id) { cur.draft.visibility = s.visibility; cur.draft.shareUserIds = s.userIds; return render(); }
      try { put(await api(`notes/${cur.id}/sharing`, { method: 'PUT', body: s })); } catch (err) { fail(err); }
      return;
    }
    case 'group': {
      const gs = await groupSetDialog(n.type === 'shopping' ? (noteSet(n)?.id ?? 0) : n.groupSetId, { allowNone: n.type !== 'shopping' });
      if (gs === 'manage') return openSettings('custom');
      if (gs === null || gs === (n.groupSetId ?? 0)) return;
      if (!cur.id) {
        // Entwurf: nur merken; gelernte Gruppen ordnet der Server beim Speichern zu
        cur.draft.groupSetId = gs || null;
        cur.draft.items.forEach(i => { i.categoryId = null; });
        return render();
      }
      return patch({ groupSetId: gs });
    }
    case 'type': {
      const to = await typeDialog(n.type);
      if (to) await changeType(n, to);
      return;
    }
    case 'archive': {
      await patch({ archived: !n.archived });
      toast(n.archived ? 'Aus dem Archiv geholt.' : 'Archiviert.');
      return close();
    }
    case 'delete': {
      const ok = await confirmDialog(n.canManage
        ? (n.visibility === 'private' ? 'Notiz endgültig löschen?' : 'Notiz für alle endgültig löschen?')
        : 'Diese Notiz aus deiner Ansicht entfernen? Für die anderen bleibt sie bestehen.', n.canManage ? 'Löschen' : 'Entfernen', true);
      if (!ok) return;
      try { await api('notes/' + cur.id, { method: 'DELETE' }); const id = cur.id; await close(true); drop(id); }
      catch (err) { fail(err); }
      return;
    }
    case 'reset': {
      if (!await confirmDialog('Alle Zähler auf 0 setzen? Der bisherige Stand bleibt im Verlauf.', 'Zurücksetzen')) return;
      try { put(await api(`notes/${cur.id}/counters/reset`, { method: 'POST' })); } catch (err) { fail(err); }
      return;
    }
    case 'clearDone':
      if (!cur.id) { cur.draft.items = cur.draft.items.filter(i => !i.done); return render(); }
      try { put(await api(`notes/${cur.id}/items/done`, { method: 'DELETE' })); } catch (err) { fail(err); }
  }
});

async function changeType(n, to) {
  if (!cur.id) {
    const d = cur.draft;
    if (to === 'shopping') {
      // Einkaufsliste braucht den Server (Kategorien) → Entwurf jetzt anlegen
      const items = d.type === 'text' ? d.body.split('\n').map(s => s.trim()).filter(Boolean).map(text => ({ text, done: false })) : d.items;
      try {
        const created = await api('notes', { method: 'POST', body: { ...draftBody(d, 'shopping'), body: '', items } });
        put(created);
        cur = { id: created.id, createdNow: isEmpty(d) };
        return render();
      } catch (e) { return fail(e); }
    }
    if (to === 'list') {
      // Zwei Leerzeichen oder Tab am Zeilenanfang → Unterpunkt der Zeile davor
      let root = null;
      d.items = d.body.split('\n').filter(l => l.trim()).map(line => {
        const child = root !== null && /^( {2}|\t)/.test(line);
        const item = { id: cur.tmp--, text: line.trim().replace(/^- /, ''), done: false, parentId: child ? root : null };
        if (!child) root = item.id;
        return item;
      });
      d.body = '';
    } else {
      const nodes = buildTree(d.items);
      d.body = [...nodes.filter(x => !x.item.done), ...nodes.filter(x => x.item.done)]
        .flatMap(x => [x.item.text, ...x.children.map(ch => '  ' + ch.text)]).join('\n');
      d.items = [];
    }
    d.type = to;
    return render();
  }
  await saveText.flush();
  await patch({ type: to });
}

// ---------- Listeneinträge ----------

async function addItem(text, categoryId = null) {
  if (!cur.id) {
    cur.draft.items.push({ id: cur.tmp--, text, done: false, categoryId: categoryId || null });
    render();
    return;
  }
  const r = await op(() => api(`notes/${cur.id}/items`, { method: 'POST', body: { text, categoryId: categoryId || null } }));
  if (r?.result === 'exists') toast(`„${r.text}“ steht schon auf der Liste.`);
  else if (r?.result === 'increased') toast(`${r.text}: jetzt ${r.amountLabel}`);
  else if (r?.result === 'revived') toast(`„${r.text}“ ist wieder auf der Liste.`);
}

async function setItem(itemId, body) {
  if (!cur.id) {
    const item = cur.draft.items.find(i => i.id === itemId);
    if ('done' in body) syncDoneLocal(cur.draft.items, item, body.done);
    Object.assign(item, body);
    return render();
  }
  return op(() => api(`notes/${cur.id}/items/${itemId}`, { method: 'PATCH', body }));
}

async function deleteItem(itemId) {
  if (!cur.id) { cur.draft.items = cur.draft.items.filter(i => i.id !== itemId && i.parentId !== itemId); return render(); }
  return op(() => api(`notes/${cur.id}/items/${itemId}`, { method: 'DELETE' }));
}

/** Tab / Shift+Tab: Eintrag unter den Oberpunkt darüber einrücken bzw. herausholen. */
async function indent(li, outdent) {
  const n = note();
  const item = n.items.find(i => i.id === Number(li.dataset.item));
  if (!item || !treeList(n)) return;
  if (outdent) {
    if (item.parentId == null) return;
    return applyStructure(structureFromDom(li, false));
  }
  if (item.parentId != null || n.items.some(i => i.parentId === item.id)) return; // schon Unterpunkt / hat selbst welche
  if (!li.previousElementSibling) return; // ganz oben: kein Oberpunkt darüber
  return applyStructure(structureFromDom(li, true));
}

/**
 * Struktur aus der Reihenfolge im DOM: Ein „child“-Eintrag gehört zum letzten Oberpunkt davor.
 * changedLi/asChild: einen Eintrag dabei ein- oder ausrücken.
 */
function structureFromDom(changedLi = null, asChild = null) {
  const lis = [...dlg.querySelectorAll('ul.open li.item')];
  const ids = [], parents = [];
  let root = null;
  for (const li of lis) {
    const id = Number(li.dataset.item);
    const child = li === changedLi ? asChild : li.classList.contains('child');
    if (child && root !== null) { ids.push(id); parents.push(root); }
    else { ids.push(id); parents.push(null); root = id; }
  }
  // Erledigte Blöcke behalten ihre Struktur und stehen dahinter
  for (const x of buildTree(note().items).filter(x => x.item.done))
    for (const it of [x.item, ...x.children]) { ids.push(it.id); parents.push(it === x.item ? null : x.item.id); }
  return { ids, parents };
}

async function applyStructure({ ids, parents }) {
  const n = note();
  const same = ids.join() === flatten([...buildTree(n.items).filter(x => !x.item.done), ...buildTree(n.items).filter(x => x.item.done)]).map(i => i.id).join()
    && ids.every((id, k) => (n.items.find(i => i.id === id)?.parentId ?? null) === parents[k]);
  if (same) return render(true); // DOM wurde beim Ziehen verändert
  if (!cur.id) {
    const byId = new Map(n.items.map(i => [i.id, i]));
    cur.draft.items = ids.map((id, k) => Object.assign(byId.get(id), { parentId: parents[k] }));
    for (const p of new Set(parents.filter(p => p !== null))) {
      const kids = cur.draft.items.filter(i => i.parentId === p);
      byId.get(p).done = kids.every(i => i.done);
    }
    return render();
  }
  await op(() => api(`notes/${cur.id}/items/order`, { method: 'PUT', body: { itemIds: ids, parentIds: parents } }));
}

// Ziehen am Griff (Maus und Touch): hoch/runter = sortieren, nach rechts = Unterpunkt, nach links = herausholen.
// Ein Oberpunkt nimmt seine Unterpunkte mit.
const INDENT_PX = 28;
let drag = null;
dlg.addEventListener('pointerdown', e => {
  const h = e.target.closest('ul.open .handle');
  if (!h) return;
  e.preventDefault();
  const li = h.closest('li.item');
  const children = [];
  if (!li.classList.contains('child'))
    for (let s = li.nextElementSibling; s?.classList.contains('child'); s = s.nextElementSibling) children.push(s);
  children.forEach(c => c.remove()); // Block zusammenklappen, während er wandert
  drag = { li, pointer: e.pointerId, startX: e.clientX, children, wasChild: li.classList.contains('child'), moved: false };
  h.setPointerCapture(e.pointerId);
  li.classList.add('dragging');
});
dlg.addEventListener('pointermove', e => {
  if (!drag || e.pointerId !== drag.pointer) return;
  const dx = e.clientX - drag.startX;
  const canIndent = drag.children.length === 0 && treeList(note());
  if (dx > INDENT_PX && canIndent) drag.li.classList.add('child');
  else if (dx < -INDENT_PX) drag.li.classList.remove('child');
  else if (Math.abs(dx) <= INDENT_PX) drag.li.classList.toggle('child', drag.wasChild);
  const under = document.elementFromPoint(e.clientX, e.clientY);
  let over = under?.closest('ul.open li.item');
  if (!over) {
    // Über einer Gruppen-Überschrift, ihrer (evtl. leeren) Liste oder ihrer Eingabezeile → ans Ende dieser Gruppe
    const zone = under?.closest('ul.open[data-cat], .cat-title, .group-add');
    const ul = !zone ? null
      : zone.matches('ul.open') ? zone
      : zone.classList.contains('cat-title') ? zone.nextElementSibling
      : zone.previousElementSibling;
    if (ul?.matches('ul.open[data-cat]') && drag.li.parentNode !== ul && !drag.li.classList.contains('child')) {
      ul.appendChild(drag.li);
      drag.moved = true;
    }
    return;
  }
  if (over === drag.li) return;
  const r = over.getBoundingClientRect();
  const before = e.clientY < r.top + r.height / 2;
  if (drag.children.length && over.classList.contains('child')) {
    // Oberpunkt mit Unterpunkten nicht zwischen fremde Unterpunkte schieben: an den Rand des fremden Blocks
    let root = over;
    while (root.classList.contains('child') && root.previousElementSibling) root = root.previousElementSibling;
    let end = root;
    while (end.nextElementSibling?.classList.contains('child')) end = end.nextElementSibling;
    over = before ? root : end;
  }
  over.parentNode.insertBefore(drag.li, before ? over : over.nextSibling);
  drag.moved = true;
});
const endDrag = async e => {
  if (!drag || e.pointerId !== drag.pointer) return;
  const d = drag;
  drag = null;
  d.li.classList.remove('dragging');
  let after = d.li;
  for (const c of d.children) { after.after(c); after = c; } // Unterpunkte wieder hinter den Oberpunkt
  // In eine andere Gruppe gezogen? (gruppierte Liste, nur Oberpunkte)
  const targetCat = d.li.classList.contains('child') ? null : d.li.closest('ul.open')?.dataset.cat;
  const item = note()?.items.find(i => i.id === Number(d.li.dataset.item));
  const moveCat = targetCat !== undefined && targetCat !== null && item && Number(targetCat) !== (item.categoryId ?? 0);
  await applyStructure(structureFromDom());
  if (moveCat && cur?.id) await setItem(item.id, { categoryId: Number(targetCat) });
};
dlg.addEventListener('pointerup', endDrag);
dlg.addEventListener('pointercancel', endDrag);


// ---------- Anhänge ----------

/** Dateien anhängen; ein Entwurf wird dafür zuerst gespeichert (Anhänge brauchen eine Notiz auf dem Server). */
async function attach(files) {
  if (!files?.length || !cur) return;
  if (!cur.id) {
    try {
      const created = await api('notes', { method: 'POST', body: draftBody(cur.draft) });
      put(created);
      cur = { id: created.id };
    } catch (e) { return fail(e); }
  }
  const id = cur.id;
  await uploadFiles(id, files);
  try { await refresh(id); } catch { /* Live-Abgleich holt es nach */ }
  if (cur?.id === id) render();
}

async function deleteAttachment(a) {
  if (!await confirmDialog(`Anhang „${a.fileName}“ löschen?`, 'Löschen', true)) return false;
  try { await api(`attachments/${a.id}`, { method: 'DELETE' }); await refresh(cur.id); return true; }
  catch (e) { fail(e); return false; }
}

// Bilder einfügen (Strg+V / Zwischenablage am Handy) und Dateien ins Fenster ziehen
dlg.addEventListener('paste', e => {
  const files = [...(e.clipboardData?.files ?? [])].filter(f => /^image\/|^application\/pdf$/.test(f.type));
  if (!files.length) return;
  e.preventDefault();
  attach(files);
});
dlg.addEventListener('dragover', e => { if (e.dataTransfer?.types?.includes('Files')) e.preventDefault(); });
dlg.addEventListener('drop', e => {
  const files = [...(e.dataTransfer?.files ?? [])];
  if (!files.length) return;
  e.preventDefault();
  attach(files);
});