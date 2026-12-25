// Talks to Pip on this computer, and holds the sound of the one tab that plays on the phone.
// While a tab is held the browser doesn't play it here. Letting go brings it back.
const browser = navigator.brave ? 'brave' : /Edg\//.test(navigator.userAgent) ? 'msedge' : 'chrome';
let ws, held = null, turn = 0;

function connect() {
  ws = new WebSocket('ws://localhost:47616/pip/');
  ws.onopen = () => ws.send('hello\t' + browser);
  ws.onclose = () => { release(); setTimeout(connect, 5000); };      // Pip closed: nobody may lose their sound over it
  ws.onmessage = async e => {
    const [what, n] = String(e.data).split('\t'), id = Number(n);
    if (what === 'look') tell('tabs' + (await chrome.runtime.sendMessage({ ask: 'list' })).map(t => `\n${t.id}\t${t.name}`).join(''));
    else if (what === 'give') release();
    else if (what === 'take' && id) {
      if (held?.id === id) return tell('took\t' + id);
      hold(id, await chrome.runtime.sendMessage({ ask: 'stream', id }));
    }
  };
}
const tell = s => { if (ws.readyState === 1) ws.send(s); };
const badge = (id, text) => chrome.runtime.sendMessage({ ask: 'badge', id, text });

function release() {
  turn++;
  if (!held) return;
  const h = held; held = null;
  h.media.getTracks().forEach(t => t.stop());
  h.ctx.close();
  badge(h.id, '');
}
async function hold(id, stream) {
  release();
  const mine = turn;
  if (!stream) return tell('click\t' + id);
  let media, ctx;
  try {
    media = await navigator.mediaDevices.getUserMedia({ audio: { mandatory: { chromeMediaSource: 'tab', chromeMediaSourceId: stream } } });
    ctx = new AudioContext({ sampleRate: 48000 });
    await ctx.audioWorklet.addModule('worklet.js');
  } catch { media?.getTracks().forEach(t => t.stop()); ctx?.close(); return tell('lost\t' + id); }
  if (mine !== turn || ws.readyState !== 1) { media.getTracks().forEach(t => t.stop()); ctx.close(); return; }
  const tap = new AudioWorkletNode(ctx, 'tap', { outputChannelCount: [2] });
  tap.port.onmessage = e => { if (held?.ctx === ctx && ws.readyState === 1 && ws.bufferedAmount < 40000) ws.send(e.data); };
  ctx.createMediaStreamSource(media).connect(tap).connect(ctx.destination);      // the tap itself stays silent
  media.getAudioTracks()[0].onended = () => { if (held?.ctx === ctx) { release(); tell('lost\t' + id); } };
  held = { id, media, ctx };
  badge(id, 'ON');
  tell('took\t' + id);
}
chrome.runtime.onMessage.addListener((m, from) => {
  if (from.id !== chrome.runtime.id || m.to !== 'sound') return;
  if (held?.id === m.id) { release(); tell('lost\t' + m.id); }
  else if (ws.readyState === 1) { if (m.stream) hold(m.id, m.stream); }
  else badge(m.id, 'OFF');           // Pip isn't running
});
connect();
