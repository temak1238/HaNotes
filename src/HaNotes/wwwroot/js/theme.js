// HA-Design übernehmen: Der Ingress-iframe liegt auf derselben Origin wie HA, also lassen sich die Theme-Variablen
// der HA-Oberfläche direkt lesen (Standard-Design wie eigene Themes). Ohne HA (Entwicklung/Tests) bleiben die
// Vorgaben aus app.css. Wechselt das Theme oder Hell/Dunkel in HA, zieht HaNotes sofort nach.

// eigene Variable ← HA-Variablen (erste gesetzte gewinnt)
const MAP = {
  '--bg': ['--primary-background-color'],
  '--surface': ['--ha-card-background', '--card-background-color'],
  '--text': ['--primary-text-color'],
  '--muted': ['--secondary-text-color'],
  '--border': ['--ha-card-border-color', '--divider-color'],
  '--accent': ['--primary-color'],
  '--accent-text': ['--text-primary-color'],
  '--danger': ['--error-color'],
  '--warning': ['--warning-color'],
  '--radius': ['--ha-card-border-radius'],
  '--font': ['--ha-font-family-body', '--mdc-typography-font-family', '--paper-font-body1_-_font-family'],
  // Dashboard-Hintergrund (Bild oder Farbe) – sonst wirken Glas-Themes mit durchsichtigen Karten leer
  '--page-bg': ['--lovelace-background'],
};

let parentRoot = null;
const CACHE = 'hanotes-theme';

// Dialoge brauchen einen deckenden Hintergrund, auch wenn das Theme Glas-Karten hat
const DIALOG = ['--ha-dialog-surface-background', '--mdc-theme-surface', '--paper-dialog-background-color', '--card-background-color'];

function haRoot() {
  try {
    if (window.parent === window) return null;
    return window.parent.document.documentElement; // wirft bei fremder Origin
  } catch { return null; }
}

/** Beliebige CSS-Farbe → [r,g,b,a] (über den Browser normalisiert). */
function rgba(color) {
  const el = document.createElement('i');
  el.style.color = color;
  document.body.appendChild(el);
  const c = getComputedStyle(el).color;
  el.remove();
  const m = c.match(/rgba?\(([\d.]+)[ ,]+([\d.]+)[ ,]+([\d.]+)(?:[ ,/]+([\d.]+))?/);
  return m ? [+m[1], +m[2], +m[3], m[4] === undefined ? 1 : +m[4]] : null;
}

/** Halbdurchsichtige Farbe auf deckendem Untergrund → deckende Farbe. */
function opaque(color, under) {
  const f = rgba(color), b = rgba(under);
  if (!f || !b) return null;
  const a = f[3];
  const mix = i => Math.round(f[i] * a + b[i] * (1 - a));
  return `rgb(${mix(0)}, ${mix(1)}, ${mix(2)})`;
}

function isDark(color) {
  const c = rgba(color);
  return c ? (0.299 * c[0] + 0.587 * c[1] + 0.114 * c[2]) < 128 : null;
}

function setVars(vars) {
  const root = document.documentElement;
  for (const [k, v] of Object.entries(vars)) if (k.startsWith('--')) root.style.setProperty(k, v);
  if (vars.theme) root.dataset.theme = vars.theme;
  root.classList.toggle('ha-bg', !!vars['--page-bg']);
  root.classList.add('ha-themed');
}

export function applyTheme() {
  if (!parentRoot) return;
  const root = document.documentElement;
  const cs = window.parent.getComputedStyle(parentRoot);
  const vars = {};
  for (const [own, names] of Object.entries(MAP)) {
    const v = names.map(n => cs.getPropertyValue(n).trim()).find(Boolean);
    if (v) vars[own] = v; else root.style.removeProperty(own);
  }
  // Hell/Dunkel für die Notizfarben: Die Textfarbe entscheidet, denn auf den Notizen muss der Text lesbar sein.
  // HAs darkMode taugt nur als Rückfall – bei dunklen Themes ohne „modes“ meldet HA hell.
  const textDark = vars['--text'] ? isDark(vars['--text']) : null;
  let dark = textDark === null ? null : !textDark;
  if (dark === null) try { dark = window.parent.document.querySelector('home-assistant')?.hass?.themes?.darkMode ?? null; } catch { /* egal */ }
  if (typeof dark !== 'boolean') dark = vars['--bg'] ? isDark(vars['--bg']) : null;
  if (typeof dark === 'boolean') vars.theme = dark ? 'dark' : 'light';
  // Halbdurchsichtiger Theme-Hintergrund läge sonst auf Weiß und würde grau
  if (vars['--bg']) vars['--bg'] = opaque(vars['--bg'], dark ? '#111111' : '#ffffff') ?? vars['--bg'];
  const bg = vars['--bg'] ?? getComputedStyle(root).getPropertyValue('--bg').trim();
  const dlg = DIALOG.map(n => cs.getPropertyValue(n).trim()).find(Boolean) ?? vars['--surface'];
  vars['--dialog-bg'] = (dlg && opaque(dlg, bg)) || bg;
  // Ohne Hintergrundbild: Karten deckend machen (durchsichtige Karten auf einfarbigem Grund wirken leer)
  if (!vars['--page-bg'] && vars['--surface']) vars['--surface'] = opaque(vars['--surface'], bg) ?? vars['--surface'];
  setVars(vars);
  // Für den nächsten Start merken: index.html setzt das sofort, bevor etwas gezeichnet wird
  try { localStorage.setItem(CACHE, JSON.stringify(vars)); } catch { /* egal */ }
}

export function initTheme() {
  parentRoot = haRoot();
  if (!parentRoot) return;
  applyTheme();
  // HA setzt Themes als Inline-Style am <html> und schaltet Klassen/Attribute → beobachten
  new MutationObserver(() => applyTheme()).observe(parentRoot, { attributes: true, attributeFilter: ['style', 'class'] });
  const head = window.parent.document.head;
  if (head) new MutationObserver(() => applyTheme()).observe(head, { childList: true });
  window.parent.matchMedia?.('(prefers-color-scheme: dark)').addEventListener?.('change', () => setTimeout(applyTheme, 50));
  document.addEventListener('visibilitychange', () => { if (!document.hidden) applyTheme(); });
}