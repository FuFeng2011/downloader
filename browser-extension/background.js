'use strict';
// All processing stays on this machine. No analytics, remote URLs, or logging.
const HOST_NAME = 'com.fufeng.next';
const PORTS = Array.from({length: 11}, (_, i) => 32129 + i);
let config = { connected: false, enabled: false, confirm: true, floating: true, base: null };
let lastCheck = 0, refreshing = null;
const byTab = new Map();
// Chromium can replay existing download entries when an unpacked extension reloads. Only take over a download created after this worker started.
const ACTIVATED_AT = Date.now();

function isHttp(raw) { try { const u = new URL(raw); return u.protocol === 'http:' || u.protocol === 'https:'; } catch { return false; } }
function clearResources() { if (!byTab.size) return; const ids = [...byTab.keys()]; byTab.clear(); for (const id of ids) syncReports(id).catch(() => {}); chrome.tabs.query({}).then(tabs => { for (const t of tabs) chrome.tabs.sendMessage(t.id, {type: 'resourcesChanged'}).catch(() => {}); }).catch(() => {}); }
async function refreshConfig(force) {
  if (!force && Date.now() - lastCheck < 650) return config;
  if (refreshing) return refreshing;
  refreshing = (async () => {
    let found = { connected: false, enabled: false, confirm: true, floating: true, base: null };
    for (const port of PORTS) {
      const base = 'http://127.0.0.1:' + port;
      try {
        const r = await fetch(base + '/ping', {cache: 'no-store', signal: AbortSignal.timeout(800)});
        if (!r.ok) continue;
        const d = await r.json();
        if (d && d.ok && d.app === 'fufeng-next') { found = {connected: true, enabled: !!d.enabled, confirm: !!d.confirm, floating: !!d.floating, base}; break; }
      } catch { /* try the next loopback port */ }
    }
    const wasAllowed = config.connected && config.enabled;
    config = found; lastCheck = Date.now();
    if (!(found.connected && found.enabled)) clearResources();
    else if (!wasAllowed) chrome.tabs.query({}).then(tabs => { for (const t of tabs) chrome.tabs.sendMessage(t.id, {type: 'resourcesChanged'}).catch(() => {}); }).catch(() => {});
    return config;
  })().finally(() => { refreshing = null; });
  return refreshing;
}

function fatal(message) { const e = new Error(message); e.fatal = true; return e; }
async function postTo(base, payload) {
  const r = await fetch(base + '/add', {method: 'POST', headers: {'Content-Type': 'application/json'}, body: JSON.stringify(payload), signal: AbortSignal.timeout(3500)});
  let d = null; try { d = await r.json(); } catch { }
  if (r.ok && d && d.ok) return d;
  throw fatal((d && d.error) || '本机下载器没有接受这个任务。');
}
async function addToApp(payload) {
  let state = await refreshConfig(true);
  if (state.base) { try { return await postTo(state.base, payload); } catch (e) { if (e.fatal) throw e; } }
  try {
    const reply = await chrome.runtime.sendNativeMessage(HOST_NAME, Object.assign({type: 'add'}, payload));
    if (reply && reply.ok) { config.connected = true; return reply; }
    if (reply && reply.error) throw fatal(reply.error);
  } catch (e) { if (e.fatal) throw e; }
  await refreshConfig(true);
  throw new Error('扶风下载器没有响应。请打开应用，并确认已在设置中启用浏览器接管。');
}

function safeName(raw) {
  if (!raw) return '';
  let s = String(raw).split(/[\\/]/).pop().replace(/[\x00-\x1f<>:"|?*]/g, '_').trim().replace(/[. ]+$/g, '');
  if (s === '.' || s === '..') return '';
  return s.slice(0, 180);
}
function nameFromUrl(raw) { try { const u = new URL(raw); const p = u.pathname.split('/').filter(Boolean).pop() || ''; return safeName(decodeURIComponent(p)); } catch { return ''; } }
async function cookieFor(raw) {
  try { const cs = await chrome.cookies.getAll({url: raw}); return cs.map(c => c.name + '=' + c.value).join('; '); } catch { return ''; }
}
const MEDIA_RE = /\.(m3u8|mp4|m4v|webm|mkv|mov|flv|m4s|mp3|m4a|flac|wav|aac|ogg)$/i;
function isMedia(raw) {
  if (!isHttp(raw) || raw.length > 16000) return false;
  try { const u = new URL(raw); if (MEDIA_RE.test(u.pathname)) return true; return (u.hostname.endsWith('.googlevideo.com') && u.pathname.includes('videoplayback')); } catch { return false; }
}
function classifyMedia(raw, contentType = '') {
  let path = '', query = ''; try { const u = new URL(raw); path = u.pathname.toLowerCase(); query = u.search.toLowerCase(); } catch { return 'video'; }
  const tail = path.split('/').filter(Boolean).pop() || '';
  if (/mime_type=audio/.test(query) || /(^|[-_.])audio([-_.]|$)/.test(tail) || /\.(mp3|m4a|aac|flac|wav|ogg|opus|wma)$/.test(tail) || /^audio\//i.test(contentType)) return 'audio';
  const biliId = (tail.match(/-(\d+)\.m4s$/) || [])[1];
  if (biliId && /(^|\.)bilivideo\.(com|cn)$/i.test(new URL(raw).hostname) && new Set(['30216','30232','30250','30251','30280']).has(biliId)) return 'audio';
  if (/\.m3u8$/.test(tail) || /mpegurl/i.test(contentType)) return 'hls';
  return 'video';
}
function itemsOf(tabId) { return (byTab.get(tabId) || []).slice().sort((a, b) => Number(/\.m3u8$/i.test(b.url.split('?')[0])) - Number(/\.m3u8$/i.test(a.url.split('?')[0]))); }
function resourcesOf(tabId) { return itemsOf(tabId).map(x => x.url); }
function remember(tabId, items, mediaTypeKnown = false) {
  if (!Number.isInteger(tabId) || tabId < 0) return false;
  const list = byTab.get(tabId) || []; let changed = false;
  for (const raw of items) {
    const it = typeof raw === 'string' ? {url: raw} : raw;
    if (!it || typeof it.url !== 'string' || !isHttp(it.url) || it.url.length > 16000) continue;
    if (!mediaTypeKnown && !isMedia(it.url)) continue;
    const kind = it.kind || classifyMedia(it.url, it.contentType || '');
    const existing = list.find(x => x.url.split('?')[0] === it.url.split('?')[0]);
    if (existing) {
      // Range probes can arrive before response headers; replace the guess with the MIME-confirmed track kind.
      if (it.kind && existing.kind !== it.kind) { existing.kind = it.kind; changed = true; }
      continue;
    }
    if (list.length >= 40) break;
    list.push({url: it.url, kind}); changed = true;
  }
  if (changed) byTab.set(tabId, list);
  return changed;
}
function pingTab(tabId) { chrome.tabs.sendMessage(tabId, {type: 'resourcesChanged'}).catch(() => {}); }
// Mirror this tab's current list to the app so its 资源嗅探 window can show and download it.
async function syncReports(tabId) {
  if (!(config.connected && config.enabled && config.base)) return;
  let title = '', pageUrl = '';
  try { const tab = await chrome.tabs.get(tabId); if (tab) { title = tab.title || ''; pageUrl = isHttp(tab.url) ? tab.url : ''; } } catch { }
  const items = [];
  for (const it of itemsOf(tabId)) items.push({url: it.url, kind: it.kind, cookie: await cookieFor(it.url)});
  try { await fetch(config.base + '/sniff', {method: 'POST', headers: {'Content-Type': 'application/json'}, body: JSON.stringify({tabId, title, pageUrl, userAgent: navigator.userAgent, items}), signal: AbortSignal.timeout(3500)}); } catch { }
}

async function backupInBrowser(payload) {
  try { await chrome.downloads.download({url: payload.url, filename: payload.fileName || undefined, conflictAction: 'uniquify', saveAs: false}); } catch { }
}
async function intercept(item) {
  if (!item || item.byExtensionId === chrome.runtime.id) return;
  if (item.state && item.state !== 'in_progress') return;
  const startedAt = Date.parse(item.startTime || '');
  if (!Number.isFinite(startedAt) || startedAt < ACTIVATED_AT - 5000) return;
  const state = await refreshConfig(true);
  if (!state.connected || !state.enabled) return;
  const url = item.url || item.finalUrl;
  if (!isHttp(url)) return;
  const payload = {url, fileName: safeName(item.filename) || nameFromUrl(url), referer: (item.referrer && isHttp(item.referrer)) ? item.referrer : '', userAgent: navigator.userAgent, cookie: await cookieFor(item.finalUrl || url), size: Math.max(0, Number(item.totalBytes || item.fileSize) || 0)};
  try { await chrome.downloads.cancel(item.id); } catch { return; }
  try { await chrome.downloads.erase({id: item.id}); } catch { }
  try { await addToApp(payload); } catch { await backupInBrowser(payload); }
}
chrome.downloads.onCreated.addListener(item => { intercept(item).catch(() => {}); });

async function explicitHandoff(rawUrl, referer, hintName, audioUrl) {
  if (!isHttp(rawUrl) || rawUrl.length > 16000) throw fatal('这个地址不能交给下载器。');
  const payload = {url: rawUrl, fileName: safeName(hintName) || nameFromUrl(rawUrl), referer: isHttp(referer) ? referer : '', userAgent: navigator.userAgent, cookie: await cookieFor(rawUrl), size: 0};
  if (typeof audioUrl === 'string' && audioUrl !== rawUrl && isHttp(audioUrl) && audioUrl.length <= 16000) { payload.audioUrl = audioUrl; payload.audioCookie = await cookieFor(audioUrl); }
  return await addToApp(payload);
}
chrome.runtime.onInstalled.addListener(() => {
  chrome.contextMenus.removeAll(() => {
    chrome.contextMenus.create({id: 'fufeng-link', title: '用扶风下载器下载', contexts: ['link', 'video', 'audio']});
  });
  refreshConfig(true).catch(() => {});
});
chrome.contextMenus.onClicked.addListener((info, tab) => {
  if (info.menuItemId !== 'fufeng-link') return;
  const url = info.linkUrl || info.srcUrl; if (!isHttp(url)) return;
  const hint = info.mediaType === 'video' ? '视频.mp4' : '';
  explicitHandoff(url, info.pageUrl || info.frameUrl || (tab && tab.url) || '', hint).catch(() => {});
});
chrome.runtime.onStartup.addListener(() => { refreshConfig(true).catch(() => {}); });
chrome.webRequest.onBeforeRequest.addListener(d => {
  if (!(config.connected && config.enabled)) return;
  if (d.tabId < 0 || !isMedia(d.url)) return;
  if (remember(d.tabId, [{url: d.url, kind: classifyMedia(d.url)}])) { pingTab(d.tabId); syncReports(d.tabId).catch(() => {}); }
 }, {urls: ['http://*/*', 'https://*/*'], types: ['media', 'xmlhttprequest', 'object']});
// Response type also catches extensionless video and audio URLs from real streaming sites.
chrome.webRequest.onHeadersReceived.addListener(d => {
  if (!(config.connected && config.enabled) || d.tabId < 0 || !isHttp(d.url)) return;
  const ct = ((d.responseHeaders || []).find(h => h.name.toLowerCase() === 'content-type') || {}).value || '';
  if (!/^(video|audio)\/|mpegurl/i.test(ct)) return;
  if (remember(d.tabId, [{url: d.url, kind: classifyMedia(d.url, ct)}], true)) { pingTab(d.tabId); syncReports(d.tabId).catch(() => {}); }
}, {urls: ['http://*/*', 'https://*/*'], types: ['media', 'xmlhttprequest', 'object']}, ['responseHeaders']);
chrome.tabs.onRemoved.addListener(id => { byTab.delete(id); syncReports(id).catch(() => {}); });
chrome.tabs.onUpdated.addListener((id, change) => { if (change.url) { byTab.delete(id); syncReports(id).catch(() => {}); pingTab(id); } });

chrome.runtime.onMessage.addListener((msg, sender, sendResponse) => {
  (async () => {
    if (!msg || typeof msg.type !== 'string') return {ok: false};
    if (msg.type === 'getState') { const s = await refreshConfig(false); return {ok: true, enabled: s.connected && s.enabled, floating: s.connected && s.enabled && s.floating, confirm: s.confirm}; }
    if (msg.type === 'reportDom') {
      const s = await refreshConfig(false); const id = sender.tab && sender.tab.id;
      if (!(s.connected && s.enabled) || !Number.isInteger(id) || !Array.isArray(msg.items)) return {ok: true, enabled: false, resources: []};
      if (remember(id, msg.items.slice(0, 20).map(x => ({url: x && x.url, kind: classifyMedia(x && x.url)})))) await syncReports(id);
      return {ok: true, enabled: true, floating: s.floating, confirm: s.confirm, resources: resourcesOf(id), items: itemsOf(id).map(x => ({url: x.url, kind: x.kind}))};
    }
    if (msg.type === 'handoff') {
      try { await explicitHandoff(msg.url, msg.referer || (sender.tab && sender.tab.url) || '', msg.fileName || '', msg.audioUrl || ''); return {ok: true}; } catch (e) { return {ok: false, error: e.message || '没有交给下载器。'}; }
    }
    if (msg.type === 'status' || msg.type === 'refresh') {
      const s = await refreshConfig(true); let tabId = null;
      try { const tabs = await chrome.tabs.query({active: true, currentWindow: true}); tabId = tabs[0] ? tabs[0].id : null; } catch { }
      return {ok: true, connected: s.connected, enabled: s.enabled, confirm: s.confirm, floating: s.floating, resources: tabId === null ? [] : resourcesOf(tabId)};
    }
    return {ok: false};
  })().then(sendResponse).catch(e => sendResponse({ok: false, error: e && e.message ? e.message : '操作没有完成。'}));
  return true;
});
refreshConfig(true).catch(() => {});