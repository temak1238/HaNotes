import { store } from './store.js';
import { esc } from './util.js';

// Gruppierungen und Gruppen kommen vom Server (store.groupSets / store.categories, bearbeitbar).
// „Ladenbereiche“ ist die Gruppierung mit kind = 'shop'; jede normale Liste kann eine Gruppierung wählen.
export const shopSet = () => store.groupSets.find(s => s.kind === 'shop') ?? null;
export const setById = id => store.groupSets.find(s => s.id === id) ?? null;
export const catOf = id => store.categories.find(c => c.id === id) ?? null;
export const catIcon = id => catOf(id)?.icon || '';
/** Symbol und Name bzw. nur der Name, wenn die Gruppe kein Symbol hat. */
export const catLabel = id => [catIcon(id), catName(id)].filter(Boolean).join(' ');
export const catName = id => catOf(id)?.name ?? 'Ohne Gruppe';

const EMOJI = /\p{Extended_Pictographic}/u;
const hue = s => [...(s || '')].reduce((h, ch) => (h * 31 + ch.codePointAt(0)) >>> 0, 7) % 360;

/**
 * Symbol einer Gruppe als HTML: ein Emoji wie eingetragen; sonst ein farbiges Kürzel-Abzeichen – die eingetragenen
 * Buchstaben (z. B. „AL“, „dm“) oder der Anfangsbuchstabe des Namens. Passt für Ladenbereiche wie für Läden.
 */
export function groupBadge(iconText, name) {
  const icon = (iconText || '').trim();
  if (icon && EMOJI.test(icon)) return esc(icon);
  const text = icon ? [...icon].slice(0, 3).join('') : [...(name || '').trim()].slice(0, 1).join('').toUpperCase();
  return text ? `<span class="badge" style="--bh:${hue(name)}" aria-hidden="true">${esc(text)}</span>` : '';
}
export const catBadge = id => { const c = catOf(id); return c ? groupBadge(c.icon, c.name) : ''; };
/** Abzeichen + Name als HTML (Überschriften). */
export const catTitle = id => [catBadge(id), esc(catName(id))].filter(Boolean).join(' ');

/** Gruppierung einer Notiz (Einkaufsliste: die gewählte, z. B. „Läden“, sonst die Ladenbereiche). */
export const noteSet = n => n.type === 'shopping' ? (setById(n.groupSetId) ?? shopSet()) : setById(n.groupSetId);

/** Einträge nach Gruppe in der Reihenfolge der Gruppierung, ohne Gruppe am Ende. */
export function groupByCategory(items, set = shopSet()) {
  const order = new Map((set?.groups ?? []).map((c, i) => [c.id, i]));
  const groups = new Map();
  for (const i of items) {
    const k = order.has(i.categoryId) ? i.categoryId : null;
    if (!groups.has(k)) groups.set(k, []);
    groups.get(k).push(i);
  }
  return [...groups.entries()]
    .sort(([a], [b]) => (a === null ? 1e9 : order.get(a)) - (b === null ? 1e9 : order.get(b)))
    .map(([categoryId, list]) => ({ categoryId, items: list }));
}

/** Für Karten: offene Einträge in Gruppen-Reihenfolge; restFirst = ohne Zuordnung zuerst (Einkaufslisten, wie im Editor). */
export function sortForShop(items, set = shopSet(), restFirst = false) {
  const groups = groupByCategory(items, set);
  if (restFirst && groups.at(-1)?.categoryId === null) groups.unshift(groups.pop());
  return groups.flatMap(g => g.items);
}
