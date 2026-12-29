'use strict';
const $ = id => document.getElementById(id);
let confirmMode = true, busy = false;
function resourceLabel(raw) { try { const u = new URL(raw); const p = decodeURIComponent(u.pathname.split('/').filter(Boolean).pop() || ''); return p || u.hostname; } catch { return raw.slice(0, 80); } }
function resourceKind(raw) { try { const p = new URL(raw).pathname.toLowerCase(); return p.endsWith('.m3u8') ? '流媒体' : (p.split('.').pop() || '媒体').toUpperCase().slice(0, 6); } catch { return '媒体'; } }
function setConnection(tone, title, detail) { $('connect').className = 'connect ' + tone; $('connectTitle').textContent = title; $('connectDetail').textContent = detail; }
async function handoff(url) {
  if (busy) return; busy = true; document.querySelectorAll('.row').forEach(b => b.disabled = true);
  $('foot').textContent = '正在交给扶风下载器…';
  try { const r = await chrome.runtime.sendMessage({type: 'handoff', url, fileName: resourceLabel(url)}); if (r && r.ok) $('foot').textContent = confirmMode ? '已交给应用，请在确认窗口检查文件名和保存位置。' : '已交给下载器，可以在应用里查看进度。'; else $('foot').textContent = (r && r.error) || '没有交给下载器，请确认接管已经开启。'; } catch { $('foot').textContent = '连接中断了。请重新打开这个小窗再试。'; }
  busy = false; document.querySelectorAll('.row').forEach(b => b.disabled = false);
}
function renderList(resources, canDownload) {
  const list = $('list'); list.replaceChildren(); const valid = Array.isArray(resources) ? resources : []; $('count').textContent = canDownload && valid.length ? valid.length + ' 项' : '';
  $('empty').hidden = !canDownload || valid.length > 0; $('empty').textContent = canDownload ? '这个页面暂时没有发现视频或音频。播放后，可下载的地址会出现在这里；也可以右键链接，选择「用扶风下载器下载」。' : '';
  if (!canDownload) return;
  valid.forEach(url => { const row = document.createElement('button'); row.type = 'button'; row.className = 'row'; row.setAttribute('role', 'listitem'); row.title = '交给扶风下载器：' + url; const name = document.createElement('span'); name.className = 'name'; name.textContent = resourceLabel(url); const tag = document.createElement('span'); tag.className = 'tag'; tag.textContent = resourceKind(url); row.append(name, tag); row.addEventListener('click', () => { handoff(url).catch(() => {}); }); list.appendChild(row); });
}
async function refresh() {
  const btn = $('refresh'); btn.disabled = true; $('connectTitle').textContent = '正在检查本机连接';
  try {
    const s = await chrome.runtime.sendMessage({type: 'refresh'});
    if (!s || !s.ok) throw new Error('unavailable');
    if (!s.connected) { setConnection('warn', '还没连上扶风下载器', '请先打开扶风下载器（测试版），并确认扩展已加载到这个浏览器。数据只在这台电脑上传递。'); renderList([], false); $('foot').textContent = '打开应用后，点右侧重新检查。'; return; }
    if (!s.enabled) { setConnection('warn', '接管还没有开启', '在扶风下载器的「设置」里打开「让浏览器把下载交给扶风」，然后回来重新检查。'); renderList([], false); $('foot').textContent = '开启之前，浏览器仍使用自己的下载。'; return; }
    confirmMode = s.confirm !== false; setConnection('ok', '已连接，接管已开启', confirmMode ? '浏览器发起的下载会先交给你确认文件名、大小和位置。' : '浏览器发起的下载会直接交给扶风下载器，不再逐项确认。'); renderList(s.resources, true); $('foot').textContent = s.floating === false ? '页面悬浮按钮已关闭，仍可使用右键菜单。' : '选择媒体，或直接点击网页里的下载链接。';
  } catch { setConnection('warn', '暂时读不到连接状态', '请重新打开这个窗口。若仍无法连接，请重新加载浏览器扩展，并确认应用已经打开。'); renderList([], false); $('foot').textContent = '这次检查没有完成。'; }
  finally { btn.disabled = false; }
}
$('refresh').addEventListener('click', () => { refresh().catch(() => {}); }); refresh().catch(() => {});