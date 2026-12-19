// Alle Pfade relativ: Ingress liefert die App unter /api/hassio_ingress/<token>/ aus.

// crypto.randomUUID gibt es nur in sicheren Kontexten (nicht bei http://192.168.x.x).
export const clientId = (crypto.randomUUID?.() ?? Math.random().toString(36).slice(2) + Date.now().toString(36));

export class HttpError extends Error {
  constructor(status, text) { super(text || `HTTP ${status}`); this.status = status; }
}

export async function api(path, { method = 'GET', body } = {}) {
  const headers = { 'X-Client-Id': clientId };
  if (body !== undefined) headers['Content-Type'] = 'application/json';
  const r = await fetch('api/' + path, { method, headers, body: body === undefined ? undefined : JSON.stringify(body) });
  if (!r.ok) throw new HttpError(r.status, await r.text());
  return r.status === 204 ? null : r.json();
}

/** Live-Verbindung mit automatischem Wiederverbinden. onReconnect: nach einer Unterbrechung alles neu laden. */
export function connectLive(onMessage, onReconnect) {
  let ws, ping, retry = 1000, wasOpen = false;
  const open = () => {
    const url = new URL('api/ws?client=' + encodeURIComponent(clientId), location.href);
    url.protocol = location.protocol === 'https:' ? 'wss:' : 'ws:';
    ws = new WebSocket(url);
    ws.onopen = () => {
      if (wasOpen) onReconnect();
      wasOpen = true;
      retry = 1000;
      ping = setInterval(() => ws.readyState === 1 && ws.send('ping'), 25000);
    };
    ws.onmessage = e => { try { onMessage(JSON.parse(e.data)); } catch { /* ignorieren */ } };
    ws.onclose = () => {
      clearInterval(ping);
      setTimeout(open, retry);
      retry = Math.min(retry * 2, 30000);
    };
  };
  open();
}
