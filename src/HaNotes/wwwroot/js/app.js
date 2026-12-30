import { api, connectLive, clientId } from './api.js';
import { store, put, loadAll, loadCategories, refresh, onChange, userName, allLabels } from './store.js';
import { openEditor } from './editor.js';
import { openSettings } from './settings.js';
import { $, esc, debounce, toast } from './util.js';
import { watchViewport } from './viewport.js';
import { icon, applyIcons } from './icons.js';
import { buildTree } from './tree.js';
import { sortForShop, catBadge, catName, noteSet } from './shopping.js';
import { tap, shownValue, shownQty } from './counter.js';
import { initTheme, applyTheme } from './theme.js';
import { cardAttachmentHtml, cardClipHtml } from './attachments.js';

// Filter: all | mine | shared | archive | label:<name>
const view = { filter: 'all', q: '' };


// ---------- Filter ----------
function matches(n) {
  const archive = view.filter === 'archive';
  if (n.archived !== archive) return false;
  if (view.filter === 'mine' && !n.canManage) return false;
  if (view.filter === 'shared' && n.visibility === 'private') return false;
  if (view.filter.startsWith('label:') && !n.labels.includes(view.filter.slice(6))) return false;
  if (view.q) {
    const q = view.q.toLowerCase();
    const hay = [n.title, n.body, ...n.items.map(i => i.text), ...n.counters.map(c => c.name), ...n.labels].join('\n').toLowerCase();
    if (!hay.includes(q)) return false;
  }
  return true;
}

function renderChips() {
  const chip = (f, text) => `<button class="chip ${view.filter === f ? 'active' : ''}" data-filter="${esc(f)}">${text}</button>`;
  $('#chips').innerHTML = chip('all', 'Alle') + chip('mine', 'Meine') + chip('shared', 'Geteilt')
    + allLabels().map(l => chip('label:' + l, icon('tag', 15) + ' ' + esc(l))).join('') + chip('archive', icon('archive', 15) + ' Archiv');
}

// ---------- Karten ----------
function shareBadge(n) {
  const parts = [];
  if (!n.canManage) parts.push('von ' + esc(n.ownerName));
  if (n.visibility === 'family') parts.push(icon('people', 13) + ' Familie');
  else if (n.visibility === 'users') parts.push(icon('people', 13) + ' ' + esc(n.shareUserIds.map(userName).join(', ')));
  return parts.length ? `<span class="share">${parts.join(' · ')}</span>` : '';
}

function card(n) {
  let content = '';
  if (n.type === 'list' || n.type === 'shopping') {
    const shop = n.type === 'shopping';
    // Normale Liste: offene Oberpunkte mit ihren offenen Unterpunkten (eingerückt)
    // Gruppierte Liste: Oberpunkte in Gruppen-Reihenfolge
    // Einkaufsliste ohne Ladenbereiche (persönliche Einstellung) wird wie eine normale Liste gezeigt
    const flat = shop && store.me?.prefs?.shopAreas === false;
    const set = flat ? null : noteSet(n);
    let open;
    if (shop && !flat) {
      const items = n.items.filter(i => !i.done);
      const roots = items.filter(i => i.parentId == null || !items.some(p => p.id === i.parentId));
      open = sortForShop(roots, set, true).flatMap(r => [r, ...items.filter(c => c.parentId === r.id)]);
    } else {
      const nodes = buildTree(n.items).filter(x => !x.item.done);
      const byRoot = new Map(nodes.map(x => [x.item.id, x]));
      const roots = set ? sortForShop(nodes.map(x => x.item), set) : nodes.map(x => x.item);
      open = roots.flatMap(r => [r, ...byRoot.get(r.id).children.filter(c => !c.done)]);
    }
    const done = n.items.filter(i => i.done).length;
    content = `<ul class="items">${open.slice(0, 10).map(i =>
      `<li class="${i.parentId != null ? 'child' : ''}"><button class="chk" data-check="${i.id}" title="Abhaken" aria-label="Abhaken"></button><span>${shop && shownQty(i) > 1 ? `<b class="q">${shownQty(i)}×</b> ` : ''}${esc(i.text)}</span>${set && i.categoryId && catBadge(i.categoryId) ? `<span class="ci" title="${esc(catName(i.categoryId))}">${catBadge(i.categoryId)}</span>` : ''}</li>`).join('')}</ul>`;
    const more = [];
    if (open.length > 10) more.push(`+ ${open.length - 10} weitere`);
    if (done) more.push(`${done} ${shop ? 'im Wagen' : 'erledigt'}`);
    if (shop && !n.items.length) more.push('Liste ist leer');
    if (more.length) content += `<div class="more">${more.join(' · ')}</div>`;
  } else if (n.type === 'counter') {
    content = `<ul class="counts">${n.counters.slice(0, 8).map(c => `<li><span class="cn">${esc(c.name)}</span>
        <b class="cv">${shownValue(c)}</b><button class="inc" data-inc="${c.id}" title="+1">+1</button></li>`).join('')}</ul>`;
    if (n.counters.length > 8) content += `<div class="more">+ ${n.counters.length - 8} weitere</div>`;
    if (!n.counters.length) content += '<div class="more">Noch keine Zähler</div>';
  } else if (n.body) {
    content = `<p class="body">${esc(n.body.length > 1200 ? n.body.slice(0, 1200) + ' …' : n.body)}</p>`;
  }
  const img = cardAttachmentHtml(n);
  const empty = !n.title && !content && !img;
  const main = n.id === store.me?.mainShoppingId ? `<span class="tag main">${icon('cart', 12)} Hauptliste</span>` : '';
  const foot = main + cardClipHtml(n) + n.labels.map(l => `<span class="tag">${esc(l)}</span>`).join('') + shareBadge(n);
  return `<article class="card ${n.color ? 'c-' + n.color : ''}" data-id="${n.id}">
    ${img}${n.pinned ? `<span class="pin">${icon('pin', 16)}</span>` : ''}
    ${n.title ? `<h3>${n.type === 'shopping' ? icon('cart', 17, 'ti') : n.type === 'counter' ? icon('tally', 17, 'ti') : ''}${esc(n.title)}</h3>` : ''}${content}${empty ? '<p class="muted">Leere Notiz</p>' : ''}
    ${foot ? `<div class="foot">${foot}</div>` : ''}</article>`;
}

/** Nur bei Änderungen ersetzen – sonst gehen Tipps verloren, die während eines Neuaufbaus landen. */
const lastHtml = new WeakMap();
function setHtml(el, html) {
  if (lastHtml.get(el) === html) return;
  if (el.classList.contains('grid')) for (const c of el.children) masonryObserver.unobserve(c);
  el.innerHTML = html;
  lastHtml.set(el, html);
  if (el.classList.contains('grid')) for (const c of el.children) masonryObserver.observe(c);
}

/**
 * Masonry: jede Karte belegt so viele 4-px-Zeilen, wie sie hoch ist (+ Abstand). Der ResizeObserver meldet sich vor dem
 * ersten Zeichnen und bei jeder Größenänderung (Bilder geladen, Spaltenbreite, Inhalt) – kein Springen, kein Nachmessen.
 */
const ROW = 4;
const masonryObserver = new ResizeObserver(entries => {
  for (const e of entries) {
    const card = e.target, grid = card.parentElement;
    if (!grid) continue;
    const gap = parseFloat(getComputedStyle(grid).getPropertyValue('--gap')) || 0;
    const h = e.borderBoxSize?.[0]?.blockSize ?? card.getBoundingClientRect().height;
    card.style.gridRowEnd = `span ${Math.max(1, Math.ceil((h + gap) / ROW))}`;
  }
});

function render() {
  renderChips();
  const notes = [...store.notes.values()].filter(matches).sort((a, b) => b.updated.localeCompare(a.updated));
  const pinned = notes.filter(n => n.pinned && view.filter !== 'archive');
  const others = notes.filter(n => !pinned.includes(n));
  $('#pinned').hidden = !pinned.length;
  setHtml($('#pinnedGrid'), pinned.map(card).join(''));
  $('#othersTitle').hidden = !pinned.length || !others.length;
  setHtml($('#grid'), others.map(card).join(''));
  $('#composer').hidden = view.filter === 'archive';

  const empty = $('#empty');
  empty.hidden = notes.length > 0;
  empty.textContent = view.q ? 'Keine Treffer.' : view.filter === 'archive' ? 'Das Archiv ist leer.' : 'Noch keine Notizen. Leg oben die erste an.';

  const me = store.me;
  const banner = $('#banner');
  banner.hidden = !(me.isAdmin && !me.familyConfigured);
  banner.innerHTML = me.haManaged
    ? `<span>Lege fest, wer zur Familie gehört – sonst zählen auch technische HA-Konten dazu.
        In Home Assistant: <b>Einstellungen → Geräte &amp; Dienste → HaNotes → Konfigurieren → Familie</b>.</span>`
    : `<span>Lege fest, wer zur Familie gehört – sonst zählen auch technische HA-Konten dazu.</span>
    <button class="btn primary" data-family>Familie festlegen</button>`;
  $('#footer').textContent = `Angemeldet als ${me.displayName} · HaNotes ${me.version}${me.dev ? ' · Entwicklungsmodus' : ''}`;
}

// ---------- Ereignisse ----------
$('#chips').addEventListener('click', e => {
  const f = e.target.closest('[data-filter]')?.dataset.filter;
  if (f) { view.filter = f; render(); }
});

$('#search').addEventListener('input', debounce(e => { view.q = e.target.value.trim(); render(); }, 150));

const newLabels = () => view.filter.startsWith('label:') ? [view.filter.slice(6)] : [];
$('#newText').addEventListener('click', () => openEditor(null, 'text', newLabels()));
$('#newList').addEventListener('click', () => openEditor(null, 'list', newLabels()));
// 🛒 öffnet immer die Haupt-Einkaufsliste (legt sie beim ersten Mal an) – eine Liste für alle, Ziel späterer Sprachbefehle
$('#newShopping').addEventListener('click', async () => {
  try {
    const n = await api('shopping/main', { method: 'POST' });
    put(n);
    if (store.me.mainShoppingId !== n.id && n.visibility === 'family') store.me.mainShoppingId = n.id;
    openEditor(n);
  } catch (err) { toast('Fehler: ' + err.message); }
});
// Aus dem Zahnrad-Menü: „Neue Liste mit dieser Gruppierung“
document.addEventListener('hanotes:newlist', e => openEditor(null, 'list', newLabels(), { groupSetId: e.detail.groupSetId }));
$('#newCounter').addEventListener('click', () => openEditor(null, 'counter', newLabels()));

document.querySelector('main').addEventListener('click', async e => {
  const chk = e.target.closest('[data-check]');
  const cardEl = e.target.closest('.card');
  if (!cardEl) return;
  const id = Number(cardEl.dataset.id);
  const inc = e.target.closest('[data-inc]');
  if (inc) { e.stopPropagation(); tap(id, Number(inc.dataset.inc), 1); return; }
  if (chk) {
    e.stopPropagation();
    try {
      await api(`notes/${id}/items/${chk.dataset.check}`, { method: 'PATCH', body: { done: true } });
      await refresh(id);
    } catch (err) { toast('Fehler: ' + err.message); }
    return;
  }
  const n = store.notes.get(id);
  if (n) openEditor(n);
});

$('#settingsBtn').addEventListener('click', () => openSettings());
$('#banner').addEventListener('click', e => { if (e.target.closest('[data-family]')) openSettings('family'); });

onChange(render);

// Handy aus dem Hintergrund zurück → alles neu laden (Live-Verbindung war evtl. weg)
document.addEventListener('visibilitychange', () => {
  if (document.visibilityState === 'visible') { applyTheme(); loadAll().catch(() => {}); }
});

// ---------- Start ----------
(async () => {
  initTheme(); // HA-Design (Farben, Rundungen, Schrift) übernehmen
  applyIcons();
  watchViewport();
  try {
    await loadAll();
  } catch (err) {
    document.querySelector('main').innerHTML = `<p class="empty">Fehler beim Laden: ${esc(err.message)}</p>`;
    return;
  }
  connectLive(msg => {
    if (msg.kind === 'note' && msg.origin !== clientId) refresh(msg.id).catch(() => {});
    else if (msg.kind === 'family') loadAll().catch(() => {});
    else if (msg.kind === 'categories') loadCategories().catch(() => {});
    else if (msg.kind === 'settings' && msg.origin !== clientId) loadAll().catch(() => {});
  }, () => loadAll().catch(() => {}));
})();

// für UI-Tests
window.__hanotes = { store, put };
