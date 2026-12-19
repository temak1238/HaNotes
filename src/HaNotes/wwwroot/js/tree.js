// Listen mit Unterpunkten (eine Ebene, wie Google Keep).
// items kommen in Positionsreihenfolge; Unterpunkte verweisen per parentId auf ihren Oberpunkt.

export function buildTree(items) {
  const ids = new Set(items.map(i => i.id));
  return items
    .filter(i => i.parentId == null || !ids.has(i.parentId))
    .map(root => ({ item: root, children: items.filter(i => i.parentId === root.id) }));
}

export const flatten = nodes => nodes.flatMap(n => [n.item, ...n.children]);

/** Abhaken wie auf dem Server (für Entwürfe, die noch nicht gespeichert sind). */
export function syncDoneLocal(items, item, done) {
  item.done = done;
  items.filter(i => i.parentId === item.id).forEach(ch => { ch.done = done; });
  if (item.parentId != null) {
    const parent = items.find(i => i.id === item.parentId);
    if (parent) parent.done = items.filter(i => i.parentId === parent.id).every(i => i.done);
  }
}
