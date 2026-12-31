/*
 * HaNotes-Dashboard-Karte (custom:hanotes-card) – wird von der HA-Erweiterung „HaNotes“ automatisch geladen.
 *
 *   type: custom:hanotes-card
 *   note: 12            # ID der Notiz (im Karten-Editor auswählbar); ohne Angabe: die Einkaufsliste
 *   title: Einkauf      # optional, sonst der Notiztitel
 *   show_done: false    # erledigte Einträge zeigen (eingeklappt)
 *   show_add: true      # Eingabezeile für neue Einträge
 *
 * Daten kommen per WebSocket (hanotes/subscribe) über die normale HA-Anmeldung; alle Karten teilen eine Verbindung.
 * Es gibt nur Notizen, die in HaNotes unter Zahnrad → „Home Assistant“ freigegeben sind.
 */

const TYPE_ICON = { shopping: 'mdi:cart-outline', list: 'mdi:format-list-checks', counter: 'mdi:counter', text: 'mdi:note-text-outline' };
const NOTE_COLOR = {
  red: '#e57373', orange: '#ffb74d', yellow: '#fff176', green: '#81c784', teal: '#4db6ac',
  blue: '#64b5f6', purple: '#ba68c8', pink: '#f48fb1', brown: '#a1887f', gray: '#9e9e9e',
};

// ---------- gemeinsame Datenquelle aller Karten ----------
const source = {
  conn: null, unsub: null, data: null, error: null, listeners: new Set(),
  attach(hass, fn) {
    this.listeners.add(fn);
    if (this.data || this.error) fn();
    if (this.conn !== hass.connection) {
      this.unsub?.then(u => u()).catch(() => {});
      this.conn = hass.connection;
      this.unsub = hass.connection.subscribeMessage(msg => { this.data = msg; this.error = null; this.emit(); }, { type: 'hanotes/subscribe' });
      this.unsub.catch(err => { this.error = err?.message || 'HaNotes ist nicht erreichbar.'; this.emit(); });
    }
  },
  detach(fn) { this.listeners.delete(fn); },
  emit() { for (const fn of this.listeners) fn(); },
  notes() { return this.data?.notes ?? []; },
};

const esc = s => String(s ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' })[c]);
// Gruppen-Symbol wie in HaNotes: Emoji, sonst farbiges Kürzel (eingetragene Buchstaben oder Anfangsbuchstabe)
const EMOJI = /\p{Extended_Pictographic}/u;
const hue = s => [...(s || '')].reduce((h, ch) => (h * 31 + ch.codePointAt(0)) >>> 0, 7) % 360;
function badge(iconText, name) {
  const icon = (iconText || '').trim();
  if (icon && EMOJI.test(icon)) return esc(icon);
  const text = icon ? [...icon].slice(0, 3).join('') : [...(name || '').trim()].slice(0, 1).join('').toUpperCase();
  return text ? `<span class="badge" style="--bh:${hue(name)}">${esc(text)}</span>` : '';
}

function findNote(config) {
  const notes = source.notes();
  if (config.note != null && config.note !== '') return notes.find(n => n.id === Number(config.note)) ?? null;
  return notes.find(n => n.type === 'shopping') ?? notes[0] ?? null;
}

class HaNotesCard extends HTMLElement {
  static getConfigElement() { return document.createElement('hanotes-card-editor'); }
  static getStubConfig() { return { show_add: true }; }

  setConfig(config) {
    this._config = { show_add: true, show_done: false, ...config };
    this._render();
  }

  set hass(hass) {
    this._hass = hass;
    if (!this._attached && this.isConnected) this._attach();
  }

  connectedCallback() { if (this._hass && !this._attached) this._attach(); }
  disconnectedCallback() { source.detach(this._onData); this._attached = false; }

  _attach() {
    this._attached = true;
    this._onData ??= () => this._render();
    source.attach(this._hass, this._onData);
  }

  getCardSize() {
    const n = findNote(this._config ?? {});
    return 2 + Math.ceil(((n?.items?.filter(i => !i.done).length ?? 0) + (n?.counters?.length ?? 0)) * 0.8);
  }

  getGridOptions() { return { columns: 6, min_columns: 3, min_rows: 2 }; }

  _ws(msg) {
    return this._hass.callWS(msg).catch(err => {
      this.dispatchEvent(new CustomEvent('hass-notification', { bubbles: true, composed: true, detail: { message: 'HaNotes: ' + (err?.message || err) } }));
      source.emit(); // optimistische Anzeige zurücknehmen
    });
  }

  _openApp() {
    const panel = Object.values(this._hass?.panels ?? {}).find(p => p.config?.ingress?.endsWith?.('hanotes') || /hanotes/.test(p.url_path ?? ''));
    if (!panel) return;
    history.pushState(null, '', '/' + panel.url_path);
    window.dispatchEvent(new CustomEvent('location-changed', { detail: { replace: false } }));
  }

  _render() {
    if (!this._config) return;
    if (!this.shadowRoot) {
      this.attachShadow({ mode: 'open' }).innerHTML = `<style>${STYLE}</style><ha-card><div id="root"></div></ha-card>`;
      this.shadowRoot.addEventListener('click', e => this._click(e));
      this.shadowRoot.addEventListener('change', e => this._change(e));
      this.shadowRoot.addEventListener('keydown', e => this._key(e));
    }
    const root = this.shadowRoot.getElementById('root');
    // Eingabe nicht verlieren, wenn während des Tippens neue Daten kommen
    const input = root.querySelector('input.add');
    const typed = input?.value ?? '', focused = this.shadowRoot.activeElement === input;
    root.innerHTML = this._html();
    const again = root.querySelector('input.add');
    if (again) { again.value = typed; if (focused) again.focus(); }
  }

  _html() {
    if (source.error) return `<div class="msg warn">${esc(source.error)}<br><small>Ist die Integration „HaNotes“ eingerichtet?</small></div>`;
    if (!source.data) return `<div class="msg">Lade …</div>`;
    const n = findNote(this._config);
    if (!n) {
      return `<div class="msg">${this._config.note ? 'Diese Notiz ist nicht (mehr) für Home Assistant freigegeben.' : 'Keine Notiz freigegeben.'}
        <br><small>In HaNotes: Zahnrad → „Home Assistant“.</small></div>`;
    }
    const color = NOTE_COLOR[n.color];
    const head = `<div class="header" style="${color ? `--note:${color}` : ''}">
        <ha-icon icon="${TYPE_ICON[n.type] ?? TYPE_ICON.text}"></ha-icon>
        <span class="title" data-open>${esc(this._config.title || n.title || 'Ohne Titel')}</span>
        ${color ? '<span class="dot"></span>' : ''}
      </div>`;
    let body = '';
    if (n.type === 'text') body = `<div class="text">${esc(n.body)}</div>`;
    else if (n.type === 'counter') body = this._counters(n);
    else body = this._items(n);
    return head + body;
  }

  _counters(n) {
    if (!n.counters?.length) return '<div class="msg">Noch keine Zähler.</div>';
    return `<div class="counters">${n.counters.map(c => `<div class="counter">
        <span class="name">${esc(c.name)}</span>
        <button class="round" data-count="${c.id}" data-delta="-1" title="weniger"><ha-icon icon="mdi:minus"></ha-icon></button>
        <span class="value">${c.value}</span>
        <button class="round plus" data-count="${c.id}" data-delta="1" title="mehr"><ha-icon icon="mdi:plus"></ha-icon></button>
      </div>`).join('')}</div>`;
  }

  _items(n) {
    const items = n.items ?? [];
    const open = items.filter(i => !i.done), done = items.filter(i => i.done);
    const row = i => `<label class="item ${i.parentId ? 'sub' : ''} ${i.done ? 'done' : ''}">
        <input type="checkbox" data-item="${i.id}" ${i.done ? 'checked' : ''}><span>${esc(i.name ?? i.text)}</span>${i.amount ? `<small class="amount">${esc(i.amount)}</small>` : ''}</label>`;
    const groups = n.groups ?? [];
    let list;
    if (groups.length && open.some(i => i.categoryId)) {
      // nach Gruppen (Einkaufsliste: Ladenbereiche) in der Reihenfolge aus HaNotes; Unterpunkte folgen ihrem Oberpunkt
      const byParent = new Map();
      for (const i of open) if (i.parentId) byParent.set(i.parentId, [...(byParent.get(i.parentId) ?? []), i]);
      const tops = open.filter(i => !i.parentId);
      const withSubs = i => [row(i), ...(byParent.get(i.id) ?? []).map(row)].join('');
      const known = new Set(groups.map(g => g.id));
      list = groups.map(g => {
        const its = tops.filter(i => i.categoryId === g.id);
        return its.length ? `<div class="group">${badge(g.icon, g.name)} ${esc(g.name)}</div>${its.map(withSubs).join('')}` : '';
      }).join('');
      const rest = tops.filter(i => !known.has(i.categoryId));
      if (rest.length) list = `<div class="group">Ohne Zuordnung</div>${rest.map(withSubs).join('')}` + list; // zuerst, wie im Editor
    } else {
      list = open.map(row).join('');
    }
    if (!open.length) list = `<div class="msg small">${n.type === 'shopping' ? 'Alles eingekauft 🎉' : 'Nichts offen.'}</div>`;
    const doneHtml = this._config.show_done && done.length
      ? `<details class="done-list"><summary>${done.length} erledigt</summary>${done.map(row).join('')}</details>` : '';
    const add = this._config.show_add
      ? `<div class="add-row"><ha-icon icon="mdi:plus"></ha-icon><input class="add" type="text" enterkeyhint="done"
          placeholder="${n.type === 'shopping' ? 'Artikel hinzufügen' : 'Eintrag hinzufügen'}"></div>` : '';
    return `<div class="items">${list}</div>${add}${doneHtml}`;
  }

  _click(e) {
    if (e.target.closest('[data-open]')) return this._openApp();
    const b = e.target.closest('[data-count]');
    if (!b) return;
    const n = findNote(this._config);
    const c = n?.counters?.find(x => x.id === Number(b.dataset.count));
    if (!c) return;
    const delta = Number(b.dataset.delta);
    if (c.value + delta < 0) return;
    c.value += delta; // sofort anzeigen
    this._render();
    this._ws({ type: 'hanotes/count', note_id: n.id, counter_id: c.id, delta });
  }

  _change(e) {
    const cb = e.target.closest('input[data-item]');
    if (!cb) return;
    const n = findNote(this._config);
    const item = n?.items?.find(i => i.id === Number(cb.dataset.item));
    if (!item) return;
    item.done = cb.checked;
    setTimeout(() => this._render(), 250); // kurz sichtbar abgehakt, dann verschwindet es
    this._ws({ type: 'hanotes/item/update', note_id: n.id, item_id: item.id, done: cb.checked });
  }

  _key(e) {
    if (e.key !== 'Enter' || !e.target.matches('input.add')) return;
    const text = e.target.value.trim();
    const n = findNote(this._config);
    if (!text || !n) return;
    e.target.value = '';
    this._ws({ type: 'hanotes/item/add', note_id: n.id, text });
  }
}

const STYLE = `
  ha-card { overflow: hidden; height: 100%; box-sizing: border-box; }
  .header { display: flex; align-items: center; gap: 10px; padding: 16px 16px 8px; }
  .header ha-icon { color: var(--state-icon-color, var(--paper-item-icon-color)); --mdc-icon-size: 22px; }
  .title { flex: 1; font-size: var(--ha-card-header-font-size, 1.25rem); font-weight: 500; color: var(--ha-card-header-color, var(--primary-text-color));
    cursor: pointer; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  .dot { width: 10px; height: 10px; border-radius: 50%; background: var(--note); flex: none; }
  .text { padding: 0 16px 16px; white-space: pre-wrap; color: var(--primary-text-color); overflow-wrap: anywhere; }
  .msg { padding: 16px; color: var(--secondary-text-color); }
  .msg.small { padding: 4px 16px 8px; }
  .msg.warn { color: var(--warning-color); }
  .items { padding: 0 8px; }
  .group { font-size: .75rem; font-weight: 500; letter-spacing: .06em; text-transform: uppercase; color: var(--secondary-text-color); padding: 10px 8px 2px; }
  .badge { display: inline-flex; align-items: center; justify-content: center; min-width: 1.5em; height: 1.5em; padding: 0 .35em;
    border-radius: 999px; background: hsl(var(--bh, 210) 55% 42%); color: #fff; font-size: .68rem; font-weight: 700; text-transform: none;
    letter-spacing: 0; vertical-align: middle; box-sizing: border-box; }
  .item { display: flex; align-items: center; gap: 12px; padding: 6px 8px; border-radius: 8px; cursor: pointer; color: var(--primary-text-color); }
  .item:hover { background: color-mix(in srgb, var(--primary-text-color) 6%, transparent); }
  .item.sub { padding-left: 38px; }
  .item.done span { color: var(--secondary-text-color); text-decoration: line-through; }
  .item input { width: 20px; height: 20px; margin: 0; flex: none; accent-color: var(--primary-color); cursor: pointer; }
  .item span { overflow-wrap: anywhere; }
  .item .amount { margin-left: auto; flex: none; max-width: 45%; color: var(--secondary-text-color); font-size: .88em; }
  .add-row { display: flex; align-items: center; gap: 12px; margin: 4px 16px 12px; padding: 0 0 0 4px;
    border-bottom: 1px solid var(--divider-color); color: var(--secondary-text-color); }
  .add-row ha-icon { --mdc-icon-size: 20px; }
  .add { flex: 1; border: none; outline: none; background: transparent; color: var(--primary-text-color); font: inherit; padding: 10px 0; }
  .done-list { padding: 0 8px 12px; }
  .done-list summary { cursor: pointer; padding: 6px 8px; color: var(--secondary-text-color); font-size: .9rem; }
  .counters { padding: 0 16px 12px; }
  .counter { display: flex; align-items: center; gap: 10px; padding: 6px 0; color: var(--primary-text-color); }
  .counter .name { flex: 1; overflow-wrap: anywhere; }
  .counter .value { min-width: 2.2em; text-align: center; font-size: 1.4rem; font-weight: 500; }
  .round { width: 36px; height: 36px; border-radius: 50%; border: 1px solid var(--divider-color); background: transparent;
    color: var(--primary-text-color); display: inline-flex; align-items: center; justify-content: center; cursor: pointer; padding: 0; touch-action: manipulation; }
  .round.plus { background: var(--primary-color); color: var(--text-primary-color, #fff); border-color: transparent; }
  .round ha-icon { --mdc-icon-size: 20px; }
`;

// ---------- Karten-Editor (Notiz auswählen) ----------
class HaNotesCardEditor extends HTMLElement {
  setConfig(config) { this._config = { show_add: true, show_done: false, ...config }; this._render(); }
  set hass(hass) {
    this._hass = hass;
    if (!this._attached) { this._attached = true; this._onData = () => this._render(); source.attach(hass, this._onData); }
  }
  disconnectedCallback() { if (this._onData) source.detach(this._onData); this._attached = false; }

  _render() {
    if (!this._config) return;
    const notes = source.notes();
    const types = { shopping: 'Einkaufsliste', list: 'Liste', counter: 'Zähler', text: 'Notiz' };
    const opts = [`<option value="">Automatisch: Einkaufsliste</option>`].concat(notes.map(n =>
      `<option value="${n.id}" ${Number(this._config.note) === n.id ? 'selected' : ''}>${esc(n.title || 'Ohne Titel')} (${types[n.type] ?? n.type})</option>`));
    this.innerHTML = `<div style="display:grid;gap:12px;padding:4px 0">
      <label style="display:grid;gap:4px">Notiz
        <select id="note" style="padding:8px;font:inherit;border-radius:6px;border:1px solid var(--divider-color);background:var(--card-background-color);color:var(--primary-text-color)">${opts.join('')}</select></label>
      <label style="display:grid;gap:4px">Titel (optional)
        <input id="title" value="${esc(this._config.title ?? '')}" placeholder="Titel der Notiz"
          style="padding:8px;font:inherit;border-radius:6px;border:1px solid var(--divider-color);background:var(--card-background-color);color:var(--primary-text-color)"></label>
      <label><input type="checkbox" id="show_add" ${this._config.show_add ? 'checked' : ''}> Eingabezeile zum Hinzufügen</label>
      <label><input type="checkbox" id="show_done" ${this._config.show_done ? 'checked' : ''}> Erledigte Einträge zeigen</label>
      <small style="color:var(--secondary-text-color)">${source.error ? esc(source.error) : notes.length
        ? 'Zur Auswahl stehen die in HaNotes freigegebenen Notizen (Zahnrad → „Home Assistant“).'
        : 'Lade Notizen …'}</small>
    </div>`;
    this.querySelectorAll('select, input').forEach(el => el.addEventListener('change', () => this._changed()));
  }

  _changed() {
    const note = this.querySelector('#note').value;
    const config = { ...this._config, note: note === '' ? undefined : Number(note),
      title: this.querySelector('#title').value.trim() || undefined,
      show_add: this.querySelector('#show_add').checked, show_done: this.querySelector('#show_done').checked };
    for (const k of Object.keys(config)) if (config[k] === undefined) delete config[k];
    this._config = config;
    this.dispatchEvent(new CustomEvent('config-changed', { detail: { config }, bubbles: true, composed: true }));
  }
}

if (!customElements.get('hanotes-card')) {
  customElements.define('hanotes-card', HaNotesCard);
  customElements.define('hanotes-card-editor', HaNotesCardEditor);
  window.customCards = window.customCards || [];
  window.customCards.push({
    type: 'hanotes-card', name: 'HaNotes', preview: true,
    description: 'Notiz, Liste, Einkaufsliste oder Zähler aus HaNotes – abhaken, hinzufügen, zählen.',
  });
}
