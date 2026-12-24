// Joins Pip's laptop and phone when they aren't on the same Wi-Fi.
// It only passes sealed bytes along: the two ends run their own encryption inside, with a key made at pairing.
import { DurableObject } from 'cloudflare:workers';

const PEER = { laptop: 'phone', phone: 'laptop' };

async function same(a, b) {
  const h = (s) => crypto.subtle.digest('SHA-256', new TextEncoder().encode(s));
  const [x, y] = await Promise.all([h(a), h(b)]);
  return crypto.subtle.timingSafeEqual(x, y);
}

export default {
  async fetch(req, env) {
    const role = new URL(req.url).pathname.slice(1);
    const ok = env.KEY && Object.hasOwn(PEER, role) && req.headers.get('Upgrade') === 'websocket'
      && await same(req.headers.get('X-Pip-Key') ?? '', env.KEY);
    return ok ? env.ROOM.get(env.ROOM.idFromName('pip')).fetch(req) : new Response('Not found', { status: 404 });
  },
};

export class Room extends DurableObject {
  other(role, not) { return this.ctx.getWebSockets(role).find((w) => w !== not && w.readyState === WebSocket.OPEN); }

  fetch(req) {
    const role = new URL(req.url).pathname.slice(1);
    for (const old of this.ctx.getWebSockets(role)) old.close(4000, 'replaced');
    const [client, server] = Object.values(new WebSocketPair());
    this.ctx.acceptWebSocket(server, [role]);
    const peer = this.other(PEER[role]);
    server.send(peer ? 'peer' : 'alone');
    peer?.send('peer');                         // a new pair starts a new handshake
    return new Response(null, { status: 101, webSocket: client });
  }

  webSocketMessage(ws, msg) {
    if (typeof msg !== 'string') this.other(PEER[this.ctx.getTags(ws)[0]])?.send(msg);
  }

  webSocketClose(ws) {
    const [role] = this.ctx.getTags(ws);
    if (!this.other(role, ws)) this.other(PEER[role])?.send('alone');
  }
  webSocketError(ws) { this.webSocketClose(ws); }
}
