// Bildschirmtastatur auf dem Handy: Das Ingress-iframe merkt nicht, dass die Tastatur einen Teil verdeckt
// (sie verkleinert nur den „visual viewport“ des HA-Fensters). Wir messen den sichtbaren Bereich im
// HA-Fenster (gleiche Origin) und setzen --vvh = sichtbare Höhe ab Oberkante des iframes.
// Der Editor nutzt diese Höhe, damit seine Leiste über der Tastatur bleibt.

function parentViewport() {
  try {
    if (window.parent !== window && window.frameElement && window.parent.visualViewport) {
      return { vv: window.parent.visualViewport, frame: window.frameElement };
    }
  } catch { /* fremde Origin */ }
  return null;
}

export function fitViewport() {
  let h = window.visualViewport ? window.visualViewport.height : window.innerHeight;
  const p = parentViewport();
  if (p) {
    const top = p.frame.getBoundingClientRect().top;
    const visibleBottom = p.vv.offsetTop + p.vv.height;
    h = Math.min(h, visibleBottom - top);
  }
  h = Math.max(200, Math.min(h, window.innerHeight));
  document.documentElement.style.setProperty('--vvh', `${Math.round(h)}px`);
  // Von der Tastatur verdeckter Teil: Der Editor bleibt bildschirmhoch (Notizfarbe bis unten),
  // nur sein Inhalt und die Leiste rücken um diesen Wert nach oben.
  document.documentElement.style.setProperty('--kb', `${Math.max(0, Math.round(window.innerHeight - h))}px`);

  // Feld mit Fokus sichtbar halten
  const a = document.activeElement;
  if (a && a !== document.body && a.closest?.('dialog[open]')) a.scrollIntoView({ block: 'nearest' });
}

export function watchViewport() {
  const targets = [window, window.visualViewport];
  const p = parentViewport();
  if (p) targets.push(p.vv, p.frame.ownerDocument.defaultView);
  let raf = 0;
  const schedule = () => { cancelAnimationFrame(raf); raf = requestAnimationFrame(fitViewport); };
  for (const t of targets.filter(Boolean)) {
    t.addEventListener('resize', schedule);
    t.addEventListener('scroll', schedule);
  }
  // Manche Tastaturen melden kein resize sofort – nach Fokuswechsel nachmessen.
  document.addEventListener('focusin', () => setTimeout(fitViewport, 300));
  document.addEventListener('focusout', () => setTimeout(fitViewport, 300));
  fitViewport();
}
