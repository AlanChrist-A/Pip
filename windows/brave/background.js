// Knows the tabs. The sound itself is handled in offscreen.js, because a service worker can't hold it.
const NAMES = { 'open.spotify.com': 'Spotify', 'www.youtube.com': 'YouTube', 'music.youtube.com': 'YouTube Music', 'meet.google.com': 'Google Meet', 'www.netflix.com': 'Netflix', 'www.primevideo.com': 'Prime Video' };
const ALWAYS = ['open.spotify.com', 'meet.google.com'];     // listed while silent too: a paused song, a quiet call

let making;
async function ensure() {
  if (await chrome.offscreen.hasDocument()) return;
  making ||= chrome.offscreen.createDocument({ url: 'offscreen.html', reasons: ['USER_MEDIA'], justification: 'Sends the sound of one tab to Pip on this computer.' }).finally(() => { making = null; });
  await making;
}
const hostOf = t => { try { return new URL(t.url).hostname; } catch { return ''; } };

async function list() {
  const all = (await chrome.tabs.query({})).filter(t => t.audible || ALWAYS.includes(hostOf(t))).sort((a, b) => b.audible - a.audible).slice(0, 6);
  const name = t => NAMES[hostOf(t)] || hostOf(t).replace(/^www\./, '') || 'A tab';
  return all.map(t => {
    const twins = all.filter(o => name(o) === name(t)).length > 1;
    return { id: t.id, name: (twins ? t.title || name(t) : name(t)).replace(/[\t\r\n]/g, ' ') };
  });
}
// Browsers give out a tab's sound only after the user clicked the extension on that tab. Null until then.
const stream = id => chrome.tabCapture.getMediaStreamId({ targetTabId: id }).catch(() => null);

chrome.runtime.onMessage.addListener((m, from, reply) => {
  if (from.id !== chrome.runtime.id) return;
  if (m.ask === 'list') { list().then(reply); return true; }
  if (m.ask === 'stream') { stream(m.id).then(reply); return true; }
  if (m.ask === 'badge') { chrome.action.setBadgeText({ tabId: m.id, text: m.text }).catch(() => {}); chrome.action.setBadgeBackgroundColor({ color: '#2E8B57' }); }
});
chrome.action.onClicked.addListener(async tab => {
  await ensure();
  chrome.runtime.sendMessage({ to: 'sound', id: tab.id, stream: await stream(tab.id) });
});
chrome.runtime.onStartup.addListener(ensure);
chrome.runtime.onInstalled.addListener(ensure);
chrome.tabs.onUpdated.addListener((id, change) => { if ('audible' in change) ensure(); });
