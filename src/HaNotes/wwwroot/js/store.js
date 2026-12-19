import { api } from './api.js';

/**
 * Gemeinsamer Zustand: Notizen vom Server, angemeldeter Benutzer, Familienmitglieder,
 * Gruppierungen (groupSets, je mit groups) und alle Gruppen flach (categories).
 */
export const store = { me: null, users: [], groupSets: [], categories: [], notes: new Map() };

function setGroupSets(sets) {
  store.groupSets = sets;
  store.categories = sets.flatMap(s => s.groups);
}

const listeners = new Set();
export const onChange = fn => listeners.add(fn);
const emit = id => listeners.forEach(fn => fn(id));

export function put(note) { store.notes.set(note.id, note); emit(note.id); }
export function drop(id) { store.notes.delete(id); emit(id); }

// Antworten können sich überholen: Ein älterer Stand (Server-Zeitstempel „updated“) darf einen neueren nicht ersetzen.
const newer = (incoming, existing) => !existing || incoming.updated >= existing.updated;

export async function refresh(id) {
  try {
    const n = await api('notes/' + id);
    if (newer(n, store.notes.get(id))) put(n);
  }
  catch (e) { if (e.status === 404) drop(id); else throw e; }
}

export async function loadAll() {
  // Beim ersten Mal die schon in index.html gestarteten Anfragen nutzen
  const boot = window.__boot; window.__boot = null;
  const get = p => boot?.[p] ?? api(p);
  const [me, users, sets, notes] = await Promise.all([get('me'), get('users'), get('groupsets'), get('notes')]);
  store.me = me;
  store.users = users;
  setGroupSets(sets);
  store.notes = new Map(notes.map(n => {
    const existing = store.notes.get(n.id);
    return [n.id, newer(n, existing) ? n : existing];
  }));
  emit(null);
}

export async function loadCategories() {
  setGroupSets(await api('groupsets'));
  emit(null);
}

export function userName(id) {
  if (id === store.me?.id) return store.me.displayName;
  return store.users.find(u => u.id === id)?.name ?? 'Unbekannt';
}

export function allLabels() {
  const s = new Set();
  for (const n of store.notes.values()) n.labels.forEach(l => s.add(l));
  return [...s].sort((a, b) => a.localeCompare(b, 'de'));
}
