// node test.mjs <ws url> <key>: checks who gets in and what passes through.
import assert from 'node:assert/strict';
const [url, key] = [process.argv[2], process.argv[3] ?? process.env.PIP_KEY];
function dial(role, k = key) {
  return new Promise((ok, no) => {
    const ws = new WebSocket(`${url}/${role}`, { headers: { 'X-Pip-Key': k } });
    ws.binaryType = 'arraybuffer';
    const got = [], waiting = [];
    const push = (v) => (waiting.length ? waiting.shift()(v) : got.push(v));
    ws.next = () => got.length ? Promise.resolve(got.shift())
      : new Promise((r, x) => { const t = setTimeout(() => x(new Error('nothing came')), 5000); waiting.push((v) => { clearTimeout(t); r(v); }); });
    ws.onmessage = (e) => push(typeof e.data === 'string' ? e.data : Buffer.from(e.data).toString('hex'));
    ws.onclose = (e) => push(`closed ${e.code}`);
    ws.onopen = () => ok(ws);
    ws.onerror = () => no(new Error('refused'));
  });
}
for (const [r, k] of [['laptop', 'wrong'], ['laptop', ''], ['spy', key], ['constructor', key]]) await assert.rejects(dial(r, k), /refused/);
assert.equal((await fetch(`${url.replace(/^ws/, 'http')}/laptop`, { headers: { 'X-Pip-Key': key } })).status, 404);
const a = await dial('laptop'); assert.equal(await a.next(), 'alone');
const b = await dial('phone'); assert.equal(await b.next(), 'peer'); assert.equal(await a.next(), 'peer');
a.send(new Uint8Array([1, 2, 3])); assert.equal(await b.next(), '010203');
b.send('peer'); b.send(new Uint8Array(16384).fill(7)); assert.equal((await a.next()).length, 32768);   // text from an end is dropped
const c = await dial('phone'); assert.equal(await c.next(), 'peer'); assert.equal(await b.next(), 'closed 4000'); assert.equal(await a.next(), 'peer');
c.send(new Uint8Array([9])); assert.equal(await a.next(), '09');        // the replaced socket's goodbye didn't say "alone"
c.close(); assert.equal(await a.next(), 'alone');
a.close();
console.log('relay ok');
setTimeout(() => process.exit(), 200);
