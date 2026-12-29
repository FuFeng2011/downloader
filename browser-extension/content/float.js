// IDM-style hover prompt: only while the pointer is over a visible video. Click to hand its media to the desktop app.
(() => {
  'use strict';
  if (window.top !== window.self || window.__fufengHoverPrompt) return;
  window.__fufengHoverPrompt = true;
  const MIN_W = 220, MIN_H = 120, LABEL = '↓ 下载该视频';
  const host = document.createElement('div');
  host.id = 'fufeng-next-sniffer'; host.setAttribute('data-fufeng', 'hover');
  host.style.cssText = 'all:initial;position:fixed;z-index:2147483647;display:none;';
  const root = host.attachShadow({ mode: 'open' });
  const style = document.createElement('style');
  style.textContent = [
    ':host{all:initial}',
    '.btn{display:inline-flex;align-items:center;justify-content:center;cursor:pointer;appearance:none;border:0;',
    'background:linear-gradient(135deg,#4f8cff,#37d5ff);color:#fff;font:13px/1 "Microsoft YaHei UI","Microsoft YaHei","Segoe UI",sans-serif;',
    'padding:8px 12px;border-radius:8px;box-shadow:0 4px 14px rgba(0,0,0,.35);user-select:none;white-space:nowrap;',
    'transition:filter 140ms ease,transform 140ms ease,opacity 140ms ease}',
    '.btn:hover{filter:brightness(1.12);transform:translateY(-1px)}',
    '.btn:focus-visible{outline:2px solid #fff;outline-offset:2px}',
    '.btn.busy{opacity:.65;pointer-events:none}',
    '@media(prefers-reduced-motion:reduce){.btn{transition:none;transform:none}}'
  ].join('');
  const btn = document.createElement('button'); btn.type = 'button'; btn.className = 'btn'; btn.textContent = LABEL; btn.title = '用扶风下载器下载这个视频';
  root.appendChild(style); root.appendChild(btn);
  const mount = () => { const parent = document.fullscreenElement || document.documentElement; if (host.parentNode !== parent) parent.appendChild(host); };
  mount();
  let enabled = false, floating = false, busy = false, gone = false, cur = null, resourceItems = [];
  const pointer = { x: 0, y: 0, has: false };
  let flashTimer = 0, stateTimer = 0, placeTimer = 0, fetching = null;

  function reachable(raw) {
    try { const u = new URL(raw, location.href); return (u.protocol === 'http:' || u.protocol === 'https:') && raw.length <= 16000; } catch { return false; }
  }
  function scan() {
    const found = []; const add = x => { if (typeof x === 'string' && reachable(x) && MEDIA_RE.test(new URL(x, location.href).pathname) && !found.includes(x)) found.push(x); };
    try { for (const e of performance.getEntriesByType('resource')) add(e.name); } catch { }
    document.querySelectorAll('video,audio').forEach(m => { add(m.currentSrc); add(m.getAttribute('src')); m.querySelectorAll('source').forEach(s => { add(s.src); add(s.getAttribute('src')); }); add(m.getAttribute('data-src')); });
    document.querySelectorAll('a[href]').forEach(a => { const h = a.getAttribute('href'); if (h && MEDIA_RE.test(h.split(/[?#]/)[0])) { try { add(new URL(h, location.href).href); } catch { } } });
    return found.slice(0, 40);
  }
  const MEDIA_RE = /\.(m3u8|mp4|m4v|webm|mkv|mov|flv|m4s|mp3|m4a|flac|wav|aac|ogg)$/i;
  async function refreshResources() {
    if (fetching) return fetching;
    fetching = (async () => {
      try { const reply = await chrome.runtime.sendMessage({ type: 'reportDom', items: scan().map(url => ({ url })) }); if (reply && reply.ok && reply.enabled) { resourceItems = Array.isArray(reply.items) ? reply.items : (Array.isArray(reply.resources) ? reply.resources.map(url => ({url, kind: 'video'})) : []); return resourceItems; } } catch { }
      resourceItems = []; return resourceItems;
    })().finally(() => { fetching = null; });
    return fetching;
  }
  function visibleVideo(v) {
    const r = v.getBoundingClientRect();
    if (r.width < MIN_W || r.height < MIN_H) return null;
    if (r.bottom <= 0 || r.right <= 0 || r.top >= innerHeight || r.left >= innerWidth) return null;
    const st = getComputedStyle(v); if (st.visibility === 'hidden' || st.display === 'none' || parseFloat(st.opacity || '1') < 0.05) return null;
    return r;
  }
  function hoveredVideo() {
    if (!pointer.has || !enabled || !floating) return null;
    let best = null, score = -Infinity;
    for (const v of document.querySelectorAll('video')) {
      const r = visibleVideo(v); if (!r || pointer.x < r.left || pointer.x > r.right || pointer.y < r.top || pointer.y > r.bottom) continue;
      const s = (v.paused ? 0 : 100000) + (v.readyState > 0 ? 1000 : 0) - Math.round(r.width * r.height / 1000);
      if (s > score) { score = s; best = v; }
    }
    return best;
  }
  function update() {
    if (gone) return;
    cur = hoveredVideo();
    if (!cur) { host.style.display = 'none'; return; }
    const r = cur.getBoundingClientRect(); host.style.display = 'block';
    const w = host.offsetWidth || 132, h = host.offsetHeight || 32;
    const right = Math.min(r.right, innerWidth), bottom = Math.min(r.bottom, innerHeight);
    const x = Math.max(8, Math.min(right - w - 12, innerWidth - w - 8, r.right - w - 8));
    const y = Math.max(8, Math.min(Math.max(r.top + 12, r.top + 8), bottom - h - 8, innerHeight - h - 8));
    host.style.left = Math.round(x) + 'px'; host.style.top = Math.round(y) + 'px';
  }
  function onPointer(e) { if (!Number.isFinite(e.clientX) || !Number.isFinite(e.clientY)) return; pointer.x = e.clientX; pointer.y = e.clientY; pointer.has = true; update(); }
  function onLeave() { pointer.has = false; update(); }
  function clearTimers() { clearInterval(stateTimer); clearInterval(placeTimer); clearTimeout(flashTimer); }
  function teardown() { if (gone) return; gone = true; clearTimers(); removeEventListener('pointermove', onPointer, true); removeEventListener('mousemove', onPointer, true); removeEventListener('mouseleave', onLeave, true); removeEventListener('scroll', update, true); removeEventListener('resize', update); document.removeEventListener('fullscreenchange', onFullscreen); try { host.remove(); } catch { } }
  function onFullscreen() { pointer.has = false; host.style.display = 'none'; mount(); }
  function resetButton() { flashTimer = 0; busy = false; btn.classList.remove('busy'); btn.textContent = LABEL; update(); }
  function flash(text) { btn.classList.remove('busy'); btn.textContent = text; clearTimeout(flashTimer); flashTimer = setTimeout(resetButton, 2400); }
  function fileName(raw) { try { return decodeURIComponent(new URL(raw).pathname.split('/').filter(Boolean).pop() || ''); } catch { return ''; } }
  function bestMedia(list) {
    const items = (Array.isArray(list) ? list : []).map(x => typeof x === 'string' ? {url: x, kind: 'video'} : x).filter(x => x && typeof x.url === 'string');
    // Bilibili and similar DASH sites expose one complete .m4s file per track; it is a track, not a disposable fragment.
    const videos = items.filter(x => x.kind !== 'audio' && !/\.ts(?:$|[?#])/i.test(x.url));
    const audios = items.filter(x => x.kind === 'audio' && !/\.m3u8(?:$|[?#])/i.test(x.url));
    const video = (videos.find(x => x.kind === 'hls') || videos.find(x => /\.(mp4|m4s|webm|mkv|mov|flv)(?:$|[?#])/i.test(x.url)) || videos.find(x => /videoplayback/i.test(x.url)) || videos[0] || {}).url || '';
    const audio = (audios.find(x => /\.(m4a|mp3|aac|ogg|opus)(?:$|[?#])/i.test(x.url)) || audios.find(x => !/\.(webm|mp4)(?:$|[?#])/i.test(x.url)) || audios[0] || {}).url || '';
    return {video, audio};
  }
  btn.addEventListener('click', async () => {
    if (busy || !cur) return; busy = true; btn.classList.add('busy'); btn.textContent = '正在交给下载器…';
    try {
      let url = '', audioUrl = ''; const src = cur.currentSrc || cur.src || (cur.querySelector('source[src]') || {}).src || '';
      if (/^https?:/i.test(src)) url = src;
      else { const picked = bestMedia(await refreshResources()); url = picked.video; audioUrl = picked.audio; }
      if (!url) { flash('还没发现可下载的地址，请播放几秒后再试'); return; }
      const reply = await chrome.runtime.sendMessage({ type: 'handoff', url, audioUrl, fileName: fileName(url), referer: location.href }).catch(() => null);
      flash(reply && reply.ok ? '已发送到扶风下载器' : ((reply && reply.error) || '没有交给下载器，请确认已开启浏览器接管'));
    } catch { flash('没有交给下载器，请刷新页面后重试'); }
  });
  async function tick() {
    if (gone) return;
    try {
      const state = await chrome.runtime.sendMessage({ type: 'getState' });
      if (!state || !state.ok || !state.enabled) { enabled = false; floating = false; resources = []; update(); return; }
      enabled = true; floating = state.floating !== false; await refreshResources(); update();
    } catch { teardown(); }
  }
  addEventListener('pointermove', onPointer, true); addEventListener('mousemove', onPointer, true); addEventListener('mouseleave', onLeave, true); addEventListener('scroll', update, true); addEventListener('resize', update); document.addEventListener('fullscreenchange', onFullscreen);
  stateTimer = setInterval(tick, 1000); placeTimer = setInterval(update, 250);
  tick();
})();
