/* Aquila on your phone. Served by Aquila on the laptop; talks to it through /api. */
'use strict';

const $ = (sel, root = document) => root.querySelector(sel);
const view = $('#view');
const native = window.AquilaApp || null;

let hello = null;
let timers = [];
let routeToken = 0;

// ---------------- Helpers ----------------

function esc(s) {
  return String(s ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
}

function h(html) {
  const t = document.createElement('template');
  t.innerHTML = html.trim();
  return t.content.firstElementChild;
}

class Unpaired extends Error {}
class Offline extends Error {}

async function api(path, opts = {}) {
  const init = { credentials: 'same-origin', headers: {}, ...opts };
  if (opts.body && typeof opts.body !== 'string') {
    init.body = JSON.stringify(opts.body);
    init.headers['Content-Type'] = 'application/json';
  }
  let res;
  try {
    res = await fetch(path, init);
  } catch (e) {
    throw new Offline('Aquila on the laptop can’t be reached.');
  }
  if (res.status === 401) {
    if (native && native.unpaired) native.unpaired();
    throw new Unpaired('This phone isn’t paired any more.');
  }
  let data = null;
  try { data = await res.json(); } catch (e) { data = null; }
  if (!res.ok) throw new Error((data && data.error) || ('Aquila answered ' + res.status));
  return data;
}

function toast(text, bad = false) {
  const t = $('#toast');
  t.textContent = text;
  t.className = bad ? 'bad' : '';
  t.hidden = false;
  clearTimeout(toast.timer);
  toast.timer = setTimeout(() => { t.hidden = true; }, bad ? 5000 : 3000);
}

// Repeats only while the app is on screen: in the background nothing polls the laptop (that kept the phone's
// radio awake and drained the battery). Coming back to the app reloads the screen anyway.
function every(ms, fn) {
  const id = setInterval(() => { if (!document.hidden) fn(); }, ms);
  timers.push(id);
  return id;
}

function clearTimers() {
  timers.forEach(clearInterval);
  timers = [];
}

function ago(iso) {
  if (!iso) return '';
  const d = new Date(iso);
  const s = (Date.now() - d.getTime()) / 1000;
  if (s < 60) return 'now';
  if (s < 3600) return Math.floor(s / 60) + 'm';
  const today = new Date();
  if (d.toDateString() === today.toDateString()) return d.toLocaleTimeString([], { hour: 'numeric', minute: '2-digit' });
  const y = new Date(today); y.setDate(today.getDate() - 1);
  if (d.toDateString() === y.toDateString()) return 'Yesterday';
  if (s < 6 * 86400) return d.toLocaleDateString([], { weekday: 'short' });
  return d.toLocaleDateString([], { month: 'short', day: 'numeric' });
}

function clock(iso) {
  if (!iso) return '';
  const d = new Date(iso);
  const today = new Date();
  const time = d.toLocaleTimeString([], { hour: 'numeric', minute: '2-digit' });
  return d.toDateString() === today.toDateString() ? time : d.toLocaleDateString([], { month: 'short', day: 'numeric' }) + ', ' + time;
}

function dayName(day) {
  const d = new Date(day + 'T12:00:00');
  const today = new Date();
  const y = new Date(today); y.setDate(today.getDate() - 1);
  if (d.toDateString() === today.toDateString()) return 'Today';
  if (d.toDateString() === y.toDateString()) return 'Yesterday';
  return d.toLocaleDateString([], { weekday: 'long', month: 'short', day: 'numeric' });
}

function pic(url, cls = 'pic') {
  return url ? `<img class="${cls}" src="${esc(url)}" alt="" loading="lazy">` : `<img class="${cls}" src="/crest.png" alt="">`;
}

function media(m) {
  if (!m) return '';
  if (m.kind === 'video') return `<video src="${esc(m.url)}" controls playsinline preload="metadata"></video>`;
  return `<img src="${esc(m.url)}" data-full="${esc(m.full || m.url)}" alt="" loading="lazy" class="zoom">`;
}

// A small, safe Markdown: everything is escaped first, then a few marks are turned into formatting.
function md(text) {
  const blocks = [];
  let s = String(text ?? '').replace(/```[^\n]*\n?([\s\S]*?)(```|$)/g, (m, code) => {
    blocks.push('<pre><code>' + esc(code.replace(/\n$/, '')) + '</code></pre>');
    return '\u0000' + (blocks.length - 1) + '\u0000';
  });
  s = esc(s);
  const inline = t => t
    .replace(/`([^`\n]+)`/g, '<code>$1</code>')
    .replace(/\*\*([^*\n]+)\*\*/g, '<b>$1</b>')
    .replace(/(^|[\s(])\*([^*\n]+)\*(?=[\s.,!?;:)]|$)/g, '$1<i>$2</i>')
    .replace(/(^|[\s(])_([^_\n]+)_(?=[\s.,!?;:)]|$)/g, '$1<i>$2</i>')
    .replace(/\[([^\]\n]+)\]\((https?:\/\/[^\s)]+)\)/g, '<a href="$2" target="_blank" rel="noopener">$1</a>');
  const out = [];
  let list = null;
  for (const raw of s.split('\n')) {
    const line = raw.trimEnd();
    const m = line.match(/^\s*([-*•]|\d+[.)])\s+(.*)$/);
    if (m) {
      const kind = /\d/.test(m[1]) ? 'ol' : 'ul';
      if (!list || list.kind !== kind) { if (list) out.push(`</${list.kind}>`); list = { kind }; out.push(`<${kind}>`); }
      out.push('<li>' + inline(m[2]) + '</li>');
      continue;
    }
    if (list) { out.push(`</${list.kind}>`); list = null; }
    const hd = line.match(/^(#{1,4})\s+(.*)$/);
    if (hd) { out.push(`<h${hd[1].length + 1}>${inline(hd[2])}</h${hd[1].length + 1}>`); continue; }
    out.push(line.length ? inline(line) + '<br>' : '<br>');
  }
  if (list) out.push(`</${list.kind}>`);
  let html = out.join('').replace(/(<br>){3,}/g, '<br><br>').replace(/<br>$/, '');
  html = html.replace(/\u0000(\d+)\u0000/g, (m, i) => blocks[+i]);
  return html;
}

function parts(list) {
  if (!list) return '';
  return list.map(p => p.k === 's' ? `<span>${md(p.x)}</span>` : `<span class="${p.k}">${esc(p.x).replace(/\n/g, '<br>')}</span>`).join('');
}

function setTop(title, sub = '', picture = null, back = false, actions = '') {
  $('#title').textContent = title;
  $('#subtitle').textContent = sub || '';
  const p = $('#title-pic');
  if (picture) { p.src = picture; p.hidden = false; } else { p.hidden = true; }
  $('#back').hidden = !back;
  $('#top-actions').innerHTML = actions;
}

function setTab(tab) {
  document.querySelectorAll('#tabs a').forEach(a => a.classList.toggle('on', a.dataset.tab === tab));
}

function sheet(html, onOpen) {
  const wrap = $('#sheet-wrap');
  $('#sheet').innerHTML = html;
  wrap.hidden = false;
  if (onOpen) onOpen($('#sheet'));
}

function closeSheet() { $('#sheet-wrap').hidden = true; }

$('#sheet-wrap').addEventListener('click', e => { if (e.target.id === 'sheet-wrap') closeSheet(); });
$('#back').addEventListener('click', () => { if (history.length > 1) history.back(); else location.hash = '#/chats'; });

// Pictures open full size.
document.addEventListener('click', e => {
  const img = e.target.closest('img.zoom');
  if (!img) return;
  sheet(`<img class="center-pic" src="${esc(img.dataset.full || img.src)}" alt="">`);
});

function showError(e) {
  if (e instanceof Unpaired) {
    clearTimers();
    view.className = '';
    view.innerHTML = `<div class="offline"><img src="/crest.png" alt=""><h2>Not paired</h2><p class="muted">This phone isn’t paired with Aquila any more. On the laptop, open Settings › Your phone and scan the code again.</p>${native ? '<button class="btn primary" id="repair">Scan the code</button>' : ''}</div>`;
    const b = $('#repair');
    if (b) b.onclick = () => native.repair();
    return;
  }
  if (e instanceof Offline) {
    view.className = '';
    view.innerHTML = `<div class="offline"><img src="/crest.png" alt=""><h2>Can’t reach Aquila</h2><p class="muted">Is the laptop on with Aquila open? Away from home, check that Tailscale is switched on (on the phone and the laptop).</p><button class="btn primary" id="retry">Try again</button></div>`;
    $('#retry').onclick = () => { if (native && native.reconnect) native.reconnect(); else route(); };
    return;
  }
  toast(e.message || String(e), true);
}

// ---------------- Badges ----------------

async function refreshBadges() {
  try {
    const [chats, play, albums, feed] = await Promise.all([api('/api/chats'), api('/api/playground'), api('/api/albums'), api('/api/feed')]);
    $('#tabs a[data-tab=chats] .dot').hidden = !chats.some(c => c.unread > 0);
    $('#tabs a[data-tab=play] .dot').hidden = !play.forYou.some(d => !d.seen);
    $('#tabs a[data-tab=photos] .dot').hidden = !albums.some(a => a.unseen > 0) && !feed.posts.some(p => p.fresh || p.comments.some(c => c.fresh));
  } catch (e) { /* the page itself says what's wrong */ }
}

// ---------------- Chats ----------------

async function chatsView(token) {
  setTab('chats');
  setTop('Chats', hello ? 'On ' + hello.name : '', null, false,
    `<button class="icon-btn" id="newchat" aria-label="New chat"><svg viewBox="0 0 24 24"><path d="M12 5v14M5 12h14"/></svg></button>`);
  $('#newchat').onclick = () => pickNewChat();
  const draw = async () => {
    const list = await api('/api/chats');
    if (token !== routeToken) return;
    if (!list.length) { view.innerHTML = '<div class="empty">No chats yet. Tap + to start one.</div>'; return; }
    view.innerHTML = '<div class="list">' + list.map(c => `
      <a class="row" href="#/chat/${c.id}">
        ${pic(c.picture)}
        <div class="mid">
          <div class="line1"><span class="name">${esc(c.name)}</span><span class="when">${ago(c.updated)}</span></div>
          <div class="snip ${c.generating ? 'typing' : ''}">${c.generating ? 'writing…' : esc(c.snippet)}</div>
          ${c.title && c.title !== 'Chat with ' + c.name ? `<div class="sub">${esc(c.title)}${c.now ? ' · ' + esc(c.now) : ''}</div>` : (c.now ? `<div class="sub">${esc(c.now)}</div>` : '')}
        </div>
        ${c.unread ? `<span class="badge">${c.unread > 9 ? '9+' : c.unread}</span>` : ''}
      </a>`).join('') + '</div>';
  };
  await draw();
  every(15000, () => draw().catch(() => {}));
}

async function pickNewChat() {
  let people = [];
  try { people = await api('/api/companions'); } catch (e) { showError(e); return; }
  sheet(`<div class="section">New chat with</div>` +
    people.filter(p => p.setUp).map(p => `<button class="opt" data-id="${p.id}">${esc(p.name)}${p.live ? '' : ' <span class="muted">(another reality)</span>'}</button>`).join('') +
    `<button class="opt" data-id="">Aquila (your assistant)</button>`, s => {
      s.querySelectorAll('.opt').forEach(b => b.onclick = () => { closeSheet(); newChat(b.dataset.id); });
    });
}

async function newChat(personaId) {
  try {
    const r = await api('/api/chats/new', { method: 'POST', body: { personaId } });
    location.hash = '#/chat/' + r.id;
  } catch (e) { showError(e); }
}

// ---------------- One chat ----------------

async function chatView(token, id) {
  document.body.classList.add('in-chat');
  view.className = 'chat-mode';
  view.innerHTML = `<div id="msgs"><button class="btn more-btn" id="earlier" hidden>Earlier messages</button><div id="turns"></div></div>
    <div id="chip" class="chip" hidden></div>
    <div id="composer">
      <button class="icon-btn" id="extras" aria-label="More" hidden><svg viewBox="0 0 24 24"><path d="M12 3l1.8 4.6L18.5 9l-4.7 1.6L12 15l-1.8-4.4L5.5 9l4.7-1.4z"/><path d="M18 15l.8 2 2 .8-2 .8-.8 2-.8-2-2-.8 2-.8z"/></svg></button>
      <button class="icon-btn" id="photo" aria-label="Add a photo"><svg viewBox="0 0 24 24"><rect x="3" y="5" width="18" height="14" rx="2"/><circle cx="12" cy="12" r="3.5"/><path d="M8 5l1.5-2h5L16 5"/></svg></button>
      <input type="file" id="file" accept="image/*" hidden>
      <textarea id="text" rows="1" placeholder="Message"></textarea>
      <button class="send" id="send" aria-label="Send"><svg viewBox="0 0 24 24"><path d="M5 12h13M13 6l6 6-6 6"/></svg></button>
    </div>`;
  const msgs = $('#msgs');
  const turnsEl = $('#turns');
  const text = $('#text');
  const send = $('#send');
  const known = new Map();
  let first = null;
  let chat = null;
  let generating = false;
  let photo = null;
  let sending = false;
  let lastId = null;
  let wait = 0;
  const data = new Map();

  const nearBottom = () => msgs.scrollHeight - msgs.scrollTop - msgs.clientHeight < 120;

  function turnNodes(t) {
    const frag = document.createDocumentFragment();
    if (t.onlyNote) { frag.appendChild(h(`<div class="note">${esc(t.note)}</div>`)); return frag; }
    if (t.note) frag.appendChild(h(`<div class="note">${esc(t.note)}</div>`));
    const userText = parts(t.user);
    if (!t.unprompted && (userText || t.userPictures.length || t.userFiles.length)) {
      const me = h(`<div class="msg me ${t.reaction ? 'has-react' : ''}"><div class="bubble">${userText}
        ${t.userPictures.length ? '<div class="pics">' + t.userPictures.map(u => `<img src="${esc(u)}" class="zoom" alt="">`).join('') + '</div>' : ''}
        ${t.userFiles.length ? `<div class="muted">📎 ${esc(t.userFiles.join(', '))}</div>` : ''}
        <div class="stamp">${clock(t.at)}</div>
        ${t.reaction ? `<span class="react">${esc(t.reaction)}</span>` : ''}</div></div>`);
      frag.appendChild(me);
    }
    const replyHtml = parts(t.reply);
    const pics = (t.pictures || []).map(media).join('');
    if (replyHtml || pics || t.generating) {
      const who = chat && (chat.guests.length || t.speaker !== chat.name) ? `<div class="speaker">${esc(t.speaker)}</div>` : '';
      const her = h(`<div class="msg her ${t.userReaction ? 'has-react' : ''}" data-turn="${t.id}">
        ${pic(t.speakerPicture, 'av')}
        <div class="bubble">${who}${replyHtml || (t.generating ? '<span class="dots"><i></i><i></i><i></i></span>' : '')}
          ${pics ? '<div class="pics">' + pics + '</div>' : ''}
          ${t.generating ? '' : `<div class="stamp">${clock(t.repliedAt || t.at)}${t.status === 'stopped' ? ' · stopped' : ''}</div>`}
          ${t.userReaction ? `<span class="react">${esc(t.userReaction)}</span>` : ''}</div></div>`);
      if (t._last && !t.generating && !t.byGuest) {
        const row = h(`<div class="again-row"><button class="again" aria-label="Try this reply again">↻ Try again</button></div>`);
        const again = row.querySelector('button');
        again.onclick = () => retry(again);
        her.appendChild(row);
      }
      if (!t.generating && chat && chat.companion) {
        let timer = null;
        const bubble = her.querySelector('.bubble');
        const start = () => { timer = setTimeout(() => react(t), 450); };
        const cancel = () => clearTimeout(timer);
        bubble.addEventListener('touchstart', start, { passive: true });
        bubble.addEventListener('touchend', cancel);
        bubble.addEventListener('touchmove', cancel, { passive: true });
        bubble.addEventListener('contextmenu', e => { e.preventDefault(); react(t); });
        bubble.addEventListener('dblclick', () => react(t));
      }
      frag.appendChild(her);
    }
    return frag;
  }

  function markLast(list) {
    const newest = list.length ? list[list.length - 1] : null;
    if (!newest) return;
    const prev = lastId;
    lastId = newest.id;
    if (prev && prev !== lastId && data.has(prev)) place(data.get(prev));
  }

  function place(t, before = null) {
    t = { ...t, _last: t.id === lastId };
    data.set(t.id, t);
    const sig = JSON.stringify(t);
    const old = known.get(t.id);
    if (old && old.sig === sig) return;
    const wrap = document.createElement('div');
    wrap.dataset.id = t.id;
    wrap.appendChild(turnNodes(t));
    if (old) old.el.replaceWith(wrap);
    else if (before) turnsEl.insertBefore(wrap, before);
    else turnsEl.appendChild(wrap);
    known.set(t.id, { sig, el: wrap });
  }

  function react(t) {
    const choices = (hello && hello.reactions) || ['❤️', '😂', '😮', '😢', '👍', '🔥'];
    sheet(`<div class="section">React to ${esc(t.speaker)}’s message</div><div class="emojis">` +
      choices.map(e => `<button class="${t.userReaction === e ? 'on' : ''}" data-e="${esc(e)}">${esc(e)}</button>`).join('') + '</div>', s => {
        s.querySelectorAll('button[data-e]').forEach(b => b.onclick = async () => {
          closeSheet();
          try {
            await api(`/api/chats/${id}/react`, { method: 'POST', body: { turnId: t.id, emoji: b.dataset.e } });
            await poll();
          } catch (e) { showError(e); }
        });
      });
  }

  function header() {
    const sub = chat.generating ? 'writing…' : (chat.now || (chat.location ? '📍 ' + chat.location : ''));
    setTop(chat.name, sub, chat.picture, true, chat.personaId ? `<button class="icon-btn" id="who" aria-label="Their life"><svg viewBox="0 0 24 24"><circle cx="12" cy="12" r="9"/><path d="M12 11v6M12 7.5v.5"/></svg></button>` : '');
    const who = $('#who');
    if (who) who.onclick = () => { location.hash = '#/person/' + chat.personaId; };
  }

  function setGenerating(on) {
    generating = on;
    send.classList.toggle('stop', on);
    send.innerHTML = on ? '<svg viewBox="0 0 24 24"><rect x="7" y="7" width="10" height="10" rx="1.5"/></svg>' : '<svg viewBox="0 0 24 24"><path d="M5 12h13M13 6l6 6-6 6"/></svg>';
  }

  async function load() {
    chat = await api(`/api/chats/${id}?last=40&read=1`);
    if (token !== routeToken) return;
    header();
    turnsEl.innerHTML = '';
    known.clear();
    data.clear();
    markLast(chat.turns);
    chat.turns.forEach(t => place(t));
    extras();
    first = chat.turns.length ? chat.turns[0].id : null;
    $('#earlier').hidden = !chat.more;
    setGenerating(chat.generating);
    if (!chat.turns.length) turnsEl.appendChild(h(`<div class="empty">${chat.companion ? esc(chat.name) + ' will start the conversation in a moment…' : 'Say hello.'}</div>`));
    msgs.scrollTop = msgs.scrollHeight;
  }

  async function poll() {
    const stick = nearBottom();
    const r = await api(`/api/chats/${id}?last=6&read=${document.hidden ? 0 : 1}`);
    if (token !== routeToken) return;
    const wasEmpty = known.size === 0;
    chat = { ...chat, ...r, turns: undefined };
    if (wasEmpty && r.turns.length) turnsEl.innerHTML = '';
    // A reply that was tried again is gone from the laptop: drop it here too.
    const ids = new Set(r.turns.map(t => t.id));
    const oldest = r.turns.length ? r.turns[0].id : null;
    let after = false;
    for (const el of [...turnsEl.children]) {
      const tid = el.dataset.id;
      if (!tid) continue;
      if (tid === oldest) after = true;
      else if (after && !ids.has(tid)) { el.remove(); known.delete(tid); data.delete(tid); }
    }
    markLast(r.turns);
    r.turns.forEach(t => place(t));
    extras();
    setGenerating(r.generating);
    header();
    if (stick) msgs.scrollTop = msgs.scrollHeight;
  }

  $('#earlier').onclick = async () => {
    if (!first) return;
    const r = await api(`/api/chats/${id}?last=40&before=${first}`);
    const anchor = turnsEl.firstElementChild;
    const height = msgs.scrollHeight;
    r.turns.forEach(t => place(t, anchor));
    first = r.turns.length ? r.turns[0].id : first;
    $('#earlier').hidden = !r.more;
    msgs.scrollTop = msgs.scrollHeight - height;
  };

  text.addEventListener('input', () => {
    text.style.height = 'auto';
    text.style.height = Math.min(140, text.scrollHeight) + 'px';
  });

  function setPhoto(p) {
    photo = p;
    $('#chip').hidden = false;
    $('#chip').innerHTML = `<img src="${esc(p.data)}" alt=""><span>${esc(p.label || p.name || 'Photo')}</span><button class="icon-btn" id="unphoto" aria-label="Remove"><svg viewBox="0 0 24 24"><path d="M6 6l12 12M18 6L6 18"/></svg></button>`;
    $('#unphoto').onclick = () => { photo = null; $('#chip').hidden = true; };
  }

  $('#photo').onclick = () => {
    sheet(`<div class="section">Add a picture</div><div class="list">
      <button class="opt row" id="fromphone"><div class="mid"><div class="name">📱 From your phone</div><div class="sub">A photo or picture saved on this phone</div></div></button>
      <button class="opt row" id="fromalbums"><div class="mid"><div class="name">🖼️ From Aquila’s albums</div><div class="sub">A picture already in Aquila on the laptop</div></div></button></div>`, sh => {
      $('#fromphone', sh).onclick = () => { closeSheet(); $('#file').click(); };
      $('#fromalbums', sh).onclick = () => pickFromAlbums(setPhoto);
    });
  };

  function extras() {
    const can = (chat && chat.can) || {};
    $('#extras').hidden = !(can.pictureThis || can.answerForMe);
  }

  async function retry(btn) {
    if (generating || sending) return;
    btn.disabled = true;
    btn.textContent = 'Trying again…';
    try {
      await api(`/api/chats/${id}/retry`, { method: 'POST' });
      await poll();
      msgs.scrollTop = msgs.scrollHeight;
    } catch (e) { showError(e); btn.disabled = false; btn.textContent = '↻ Try again'; }
  }

  $('#extras').onclick = () => {
    const can = (chat && chat.can) || {};
    const self = can.selfName || 'Your Self Construct';
    sheet(`<div class="list">
      ${can.answerForMe ? `<button class="opt row" id="afm"><div class="mid"><div class="name">💬 ${esc(self)}: answer for me</div><div class="sub">Writes what you’d say into the box. Nothing is sent until you press Send.</div></div></button>` : ''}
      ${can.pictureThis ? `<button class="opt row" id="pt"><div class="mid"><div class="name">🎨 Picture this moment</div><div class="sub">${esc(chat.name)} draws what’s happening now, then sees it and reacts</div></div></button>
      <button class="opt row" id="ptme"><div class="mid"><div class="name">🤫 Picture it just for me</div><div class="sub">Drawn for you only; ${esc(chat.name)} doesn’t know</div></div></button>` : ''}</div>`, sh => {
      const afm = $('#afm', sh);
      if (afm) afm.onclick = async () => {
        afm.disabled = true;
        afm.querySelector('.sub').textContent = esc(self) + ' is writing your answer…';
        try {
          const r = await api(`/api/chats/${id}/answer-for-me`, { method: 'POST', body: { typed: text.value } });
          closeSheet();
          text.value = r.text;
          text.dispatchEvent(new Event('input'));
          text.focus();
          toast('Your answer is in the box. Edit it, then press Send.');
        } catch (e) { closeSheet(); showError(e); }
      };
      const go = async tell => {
        closeSheet();
        try {
          await api(`/api/chats/${id}/picture`, { method: 'POST', body: { tell } });
          toast(tell ? 'Drawing the moment… it appears under the latest reply.' : 'Drawing it just for you…');
          wait = 99999;
        } catch (e) { showError(e); }
      };
      const pt = $('#pt', sh);
      if (pt) pt.onclick = () => go(true);
      const ptme = $('#ptme', sh);
      if (ptme) ptme.onclick = () => go(false);
    });
  };
  $('#file').onchange = async () => {
    const f = $('#file').files[0];
    $('#file').value = '';
    if (!f) return;
    try {
      const shot = await shrink(f);
      setPhoto({ ...shot, label: f.name || 'Photo' });
    } catch (e) { toast('That picture couldn’t be read.', true); }
  };

  send.onclick = async () => {
    if (generating) {
      try { await api(`/api/chats/${id}/stop`, { method: 'POST' }); } catch (e) { showError(e); }
      return;
    }
    const words = text.value.trim();
    if ((!words && !photo) || sending) return;
    sending = true;
    send.disabled = true;
    const keep = text.value;
    text.value = '';
    text.style.height = 'auto';
    const shot = photo;
    photo = null;
    $('#chip').hidden = true;
    const pending = h(`<div class="msg me"><div class="bubble">${md(words)}${shot ? `<div class="pics"><img src="${esc(shot.data)}" alt=""></div>` : ''}<div class="stamp">sending…</div></div></div>`);
    turnsEl.appendChild(pending);
    msgs.scrollTop = msgs.scrollHeight;
    try {
      await api(`/api/chats/${id}/send`, { method: 'POST', body: { text: words, image: shot && !shot.link ? shot.data : '', imageName: shot ? shot.name || '' : '', file: shot && shot.link ? shot.link : '' } });
      pending.remove();
      await poll();
      msgs.scrollTop = msgs.scrollHeight;
    } catch (e) {
      pending.remove();
      text.value = keep;
      if (shot) setPhoto(shot);
      showError(e);
    } finally {
      sending = false;
      send.disabled = false;
    }
  };

  text.addEventListener('keydown', e => {
    if (e.key === 'Enter' && (e.ctrlKey || e.metaKey)) { e.preventDefault(); send.click(); }
  });

  await load();
  every(1200, async () => {
    if (sending) return;
    wait += 1200;
    if (!generating && wait < 8000) return;
    wait = 0;
    try { await poll(); } catch (e) { /* keep trying quietly */ }
  });
}

/** A picture from Aquila's albums, for a message: albums first, then that album's pictures. */
async function pickFromAlbums(done) {
  sheet('<div class="section">Aquila’s albums</div><div class="muted" style="padding:4px 16px">Loading…</div>');
  let list;
  try { list = await api('/api/albums'); } catch (e) { closeSheet(); showError(e); return; }
  if (!list.length) { sheet('<div class="section">Aquila’s albums</div><div class="empty">No albums yet. Make one on the laptop (My Media › Albums).</div>'); return; }
  sheet('<div class="section">Pick an album</div><div class="grid">' + list.map(a => `
    <button class="tile" data-a="${esc(a.id)}" style="padding:0;text-align:left">${a.cover ? `<img src="${esc(a.cover)}" alt="" loading="lazy">` : '<img src="/crest.png" alt="">'}
      <div class="cap"><b>${esc(a.name)}</b><span class="muted">${esc(a.owner)} · ${a.count}</span></div></button>`).join('') + '</div>', sh => {
    sh.querySelectorAll('[data-a]').forEach(b => b.onclick = async () => {
      let a;
      try { a = await api('/api/albums/' + b.dataset.a); } catch (e) { closeSheet(); showError(e); return; }
      sheet(`<div class="section">${esc(a.name)} · tap a picture</div><div class="grid three">` + a.photos.map((p, i) => `
        <button class="tile" data-i="${i}" style="padding:0"><img src="${esc(p.thumb || '/crest.png')}" alt="" loading="lazy"></button>`).join('') + '</div>', sh2 => {
        sh2.querySelectorAll('[data-i]').forEach(t => t.onclick = () => {
          const p = a.photos[+t.dataset.i];
          closeSheet();
          done({ link: p.full, data: p.thumb, name: (p.caption || a.name || 'picture').slice(0, 40), label: p.caption || ('From ' + a.name) });
        });
      });
    });
  });
}

function shrink(file) {
  return new Promise((resolve, reject) => {
    const url = URL.createObjectURL(file);
    const img = new Image();
    img.onload = () => {
      const max = 1600;
      const scale = Math.min(1, max / Math.max(img.width, img.height));
      const c = document.createElement('canvas');
      c.width = Math.round(img.width * scale);
      c.height = Math.round(img.height * scale);
      c.getContext('2d').drawImage(img, 0, 0, c.width, c.height);
      URL.revokeObjectURL(url);
      resolve({ data: c.toDataURL('image/jpeg', 0.86), name: (file.name || 'photo').replace(/\.[^.]+$/, '') + '.jpg' });
    };
    img.onerror = () => { URL.revokeObjectURL(url); reject(new Error('unreadable')); };
    img.src = url;
  });
}

// ---------------- Companions ----------------

async function peopleView(token) {
  setTab('people');
  setTop('Companions', hello && hello.realities.length > 1 ? 'In ' + (hello.realities.find(r => r.active) || {}).name : '');
  const draw = async () => {
    const list = await api('/api/companions');
    if (token !== routeToken) return;
    if (!list.length) { view.innerHTML = '<div class="empty">No companions yet. Create one in Aquila on the laptop.</div>'; return; }
    view.innerHTML = '<div class="list">' + list.map(p => `
      <a class="row" href="#/person/${p.id}">
        ${pic(p.picture)}
        <div class="mid">
          <div class="line1"><span class="name">${esc(p.name)}</span>${p.mood ? `<span class="when mood">${esc(p.mood.word)}</span>` : ''}</div>
          <div class="sub">${esc(p.self ? 'Your Self Construct' : (p.now || (p.live ? '' : 'In another reality (paused)')))}</div>
        </div>
        ${p.unread ? `<span class="badge">${p.unread}</span>` : ''}
      </a>`).join('') + '</div>';
  };
  await draw();
  every(15000, () => draw().catch(() => {}));
}

// A weather-app style card with a little drawn picture of the weather.
const SKY = { clear: ['#3D8FE0', '#7EC2F5'], partly: ['#4A8FD6', '#9CC5EA'], fog: ['#7D8B99', '#AEB9C4'], drizzle: ['#4D6178', '#7C91A8'], rain: ['#4D6178', '#7C91A8'], snow: ['#7F9DBE', '#C3D5E8'], storm: ['#33394A', '#5B6478'], cloudy: ['#6C7D92', '#9EADBF'] };
function weatherSvg(kind, day) {
  const cloud = (dx, dy, s, dark) => `<g transform="translate(${dx} ${dy}) translate(32 32) scale(${s}) translate(-32 -32)" fill="url(#${dark ? 'cd' : 'cw'})"><circle cx="20" cy="34" r="10"/><circle cx="31" cy="27" r="13"/><circle cx="44" cy="33" r="10"/><rect x="16" y="32" width="32" height="12" rx="6"/></g>`;
  const sun = (cx, cy, r) => [0, 1, 2, 3, 4, 5, 6, 7].map(i => { const a = i * Math.PI / 4; return `<line x1="${cx + Math.cos(a) * (r + 3.5)}" y1="${cy + Math.sin(a) * (r + 3.5)}" x2="${cx + Math.cos(a) * (r + 8.5)}" y2="${cy + Math.sin(a) * (r + 8.5)}" stroke="#FFC43D" stroke-width="3" stroke-linecap="round"/>`; }).join('') + `<circle cx="${cx}" cy="${cy}" r="${r}" fill="url(#sn)"/>`;
  const moon = (cx, cy, r) => `<mask id="mm"><rect width="64" height="64" fill="#fff"/><circle cx="${cx + r * 0.55}" cy="${cy - r * 0.35}" r="${r * 0.85}" fill="#000"/></mask><circle cx="${cx}" cy="${cy}" r="${r}" fill="#F7E7A6" mask="url(#mm)"/>`;
  let body = '';
  if (kind === 'clear') body = day ? sun(32, 32, 13) : moon(32, 30, 15);
  else if (kind === 'partly') body = (day ? sun(23, 22, 10) : moon(23, 21, 11)) + cloud(8, 8, 1, false);
  else if (kind === 'fog') body = cloud(0, -4, 1, false) + [0, 1, 2].map(i => `<line x1="${14 + i * 3}" y1="${46 + i * 6}" x2="${50 - i * 3}" y2="${46 + i * 6}" stroke="#E3EAF0" stroke-width="3" stroke-linecap="round"/>`).join('');
  else if (kind === 'drizzle') body = cloud(0, -6, 1, false) + [[22, 46], [32, 50], [42, 46], [27, 56], [37, 58]].map(([x, y]) => `<circle cx="${x}" cy="${y}" r="2.2" fill="#6EC6FF"/>`).join('');
  else if (kind === 'rain') body = cloud(0, -6, 1, false) + [22, 32, 42].map(x => `<path transform="translate(${x} 46) rotate(18)" d="M0 0C1 3 4 6 4 9A4 4 0 1 1-4 9C-4 6-1 3 0 0Z" fill="url(#rd)"/>`).join('');
  else if (kind === 'snow') body = cloud(0, -6, 1, false) + [[22, 47], [32, 52], [42, 47], [27, 58], [37, 59]].map(([x, y]) => [0, 1, 2].map(i => { const a = i * Math.PI / 3; return `<line x1="${x - Math.cos(a) * 3.5}" y1="${y - Math.sin(a) * 3.5}" x2="${x + Math.cos(a) * 3.5}" y2="${y + Math.sin(a) * 3.5}" stroke="#fff" stroke-width="1.6" stroke-linecap="round"/>`; }).join('')).join('');
  else if (kind === 'storm') body = cloud(0, -6, 1, true) + `<polygon points="33,38 25,51 31,51 27,62 40,46 33,46 37,38" fill="url(#bt)" stroke="#E89A00" stroke-width=".8" stroke-linejoin="round"/>`;
  else body = cloud(10, -8, 0.8, true) + cloud(-2, 4, 1, false);
  return `<svg viewBox="0 0 64 64" width="72" height="72" aria-hidden="true"><defs>
    <linearGradient id="cw" gradientUnits="userSpaceOnUse" x1="0" y1="14" x2="0" y2="44"><stop offset="0" stop-color="#fff"/><stop offset="1" stop-color="#DCE5EE"/></linearGradient>
    <linearGradient id="cd" gradientUnits="userSpaceOnUse" x1="0" y1="14" x2="0" y2="44"><stop offset="0" stop-color="#B7C1CC"/><stop offset="1" stop-color="#7D8894"/></linearGradient>
    <radialGradient id="sn" cx=".35" cy=".35" r=".75"><stop offset="0" stop-color="#FFF2A8"/><stop offset="1" stop-color="#FFB300"/></radialGradient>
    <linearGradient id="rd" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="#8FD8FF"/><stop offset="1" stop-color="#2F9BE8"/></linearGradient>
    <linearGradient id="bt" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="#FFE680"/><stop offset="1" stop-color="#FFB300"/></linearGradient>
  </defs>${body}</svg>`;
}
function weatherCard(w) {
  const sky = w.day ? (SKY[w.kind] || SKY.cloudy) : (w.kind === 'clear' || w.kind === 'partly' ? ['#1B2A4E', '#3A4C7E'] : w.kind === 'storm' ? ['#1E2229', '#3B4250'] : ['#252C3D', '#46506A']);
  return `<div class="wx" style="background:linear-gradient(135deg, ${sky[0]}, ${sky[1]})">
    <div class="wx-top"><div class="wx-left"><div class="wx-town">${esc(w.town)}${w.localTime ? ' · ' + esc(w.localTime) : ''}</div><div class="wx-temp">${esc(w.temp)}</div><div class="wx-words">${esc(w.words)}</div></div>
    <div class="wx-right">${weatherSvg(w.kind, w.day)}<div class="wx-hl">H ${esc(w.high)} &nbsp; L ${esc(w.low)}</div></div></div>
    <div class="wx-foot"><span>Feels ${esc(w.feels)} · Wind ${esc(w.wind)} · ${w.humidity}% humid</span><span>${esc(w.updated)}</span></div></div>`;
}

async function personView(token, id, tab) {
  setTab('people');
  const p = await api('/api/companions/' + id);
  if (token !== routeToken) return;
  setTop(p.name, p.mood ? 'Feeling ' + p.mood.word : '', null, true);
  const tabs = p.self ? [['dreams', 'Journal'], ['chats', 'Chats']] : [['timeline', 'Timeline'], ['others', 'With others'], ['days', 'Days'], ['life', 'Life'], ['made', 'Made'], ['dreams', 'Dreams'], ['thoughts', 'Thoughts'], ['chats', 'Chats']];
  tab = tab || tabs[0][0];
  const lastChat = p.chats.length ? p.chats[0].id : '';
  view.innerHTML = `
    <div class="hero">
      ${p.picture ? `<img src="${esc(p.picture)}" alt="">` : ''}
      <h2>${esc(p.name)}</h2>
      ${p.mood ? `<div class="mood">${esc(p.mood.word)}${p.mood.why ? ' · ' + esc(p.mood.why) : ''}</div>` : ''}
      ${p.now ? `<div class="muted" style="margin-top:4px">${esc(p.now)}</div>` : ''}
      ${p.today ? `<div class="small" style="margin-top:8px">${esc(p.today)}</div>` : ''}
      ${p.place ? `<div class="place">${p.place.picture ? `<img src="${esc(p.place.picture)}" alt="">` : ''}<div class="small muted">📍 ${esc(p.place.name)}</div></div>` : ''}
      ${p.weather ? weatherCard(p.weather) : ''}
    </div>
    <div class="btn-row">
      ${lastChat ? `<a class="btn primary" style="text-align:center;text-decoration:none" href="#/chat/${lastChat}">Message</a>` : ''}
      <button class="btn ${lastChat ? '' : 'primary'}" id="fresh">New chat</button>
    </div>
    <div class="segs">${tabs.map(([k, n]) => `<button data-k="${k}" class="${k === tab ? 'on' : ''}">${n}</button>`).join('')}</div>
    <div id="pane"></div>`;
  $('#fresh').onclick = () => newChat(id);
  view.querySelectorAll('.segs button').forEach(b => b.onclick = () => { history.replaceState(null, '', `#/person/${id}/${b.dataset.k}`); personPane(p, b.dataset.k); view.querySelectorAll('.segs button').forEach(x => x.classList.toggle('on', x === b)); });
  await personPane(p, tab);
}

async function personPane(p, tab) {
  const pane = $('#pane');
  if (!pane) return;
  const he = p.name;
  if (tab === 'timeline') {
    pane.innerHTML = '<div class="empty">Loading…</div>';
    const t = await api(`/api/companions/${p.id}/timeline`);
    if (!$('#pane')) return;
    if (!t.items.length) { pane.innerHTML = `<div class="empty">Nothing in the last few days yet. With Living mode on, ${esc(he)} goes out, thinks, dreams and talks with the others while you’re away.</div>`; return; }
    let day = '';
    pane.innerHTML = t.items.map(x => {
      const d = (x.at || '').slice(0, 10);
      const head = d !== day ? `<div class="section">${esc(dayName(d))}</div>` : '';
      day = d;
      return head + `<div class="entry">
        <div class="head"><span>${esc(x.icon)} ${esc(x.title)}</span><span>${clock(x.at)}</span></div>
        ${x.place ? `<div class="muted">📍 ${esc(x.place)}</div>` : ''}
        ${x.text ? `<div class="body">${esc(x.text)}</div>` : ''}
        ${x.picture ? media(x.picture) : ''}
        ${x.postId ? `<a class="muted small" href="#/post/${esc(x.postId)}">Open the post ›</a>` : ''}
      </div>`;
    }).join('');
    return;
  }
  if (tab === 'others') {
    pane.innerHTML = '<div class="empty">Loading…</div>';
    const o = await api(`/api/companions/${p.id}/others`);
    if (!$('#pane')) return;
    const people = o.people.length ? o.people.map(x => `
      <div class="entry"><div style="display:flex;gap:10px;align-items:center">${pic(x.picture, 'av')}<div style="flex:1">
        <b>${esc(x.name)}</b>${x.sameWorld ? '' : ' <span class="pill">another reality</span>'}
        <div class="small">${esc(he)} → ${esc(x.name)}: ${esc(x.feels)} (${x.score > 0 ? '+' : ''}${x.score})${x.label ? ' · ' + esc(x.label) : ''}</div>
        <div class="small muted">${esc(x.name)} → ${esc(he)}: ${esc(x.theyFeel)} (${x.theirScore > 0 ? '+' : ''}${x.theirScore})</div>
      </div></div></div>`).join('') : `<div class="empty">${esc(he)} doesn’t know any of the others yet.</div>`;
    const talks = o.days.length ? o.days.map(d => `<div class="section">${esc(dayName(d.day))}</div>` + d.talks.map(t => `
      <details class="entry"><summary><b>${esc(t.how)} with ${esc(t.with)}</b> <span class="muted">· ${clock(t.at)}${t.place ? ' · 📍 ' + esc(t.place) : ''}</span></summary>
        ${t.lines.map(l => l.said ? `<div style="margin-top:8px"><b>${esc(l.who)}</b> <span class="muted small">${clock(l.at)}</span><div class="body">${esc(l.text)}</div>${l.picture ? media(l.picture) : ''}</div>` : `<div class="muted small" style="margin-top:8px;font-style:italic">${esc(l.text)}</div>${l.picture ? media(l.picture) : ''}`).join('')}
      </details>`).join('')).join('') : '<div class="empty">No talks with the others yet.</div>';
    pane.innerHTML = '<div class="section">How they feel about each other</div>' + people + '<div class="section">Their talks</div>' + talks;
    return;
  }
  if (tab === 'days') {
    if (!p.days.length) { pane.innerHTML = `<div class="empty">No outings yet. ${esc(he)} goes after their own pursuits while you’re away (Living mode).</div>`; return; }
    pane.innerHTML = p.days.map(d => `<div class="section">${esc(dayName(d.day))}</div>` + d.outings.map(o => `
      <div class="entry">
        <div class="head"><span>${o.night ? '🌙 ' : '👣 '}${esc(o.title || o.intent)}</span><span>${clock(o.at)}</span></div>
        ${o.place ? `<div class="muted">📍 ${esc(o.place)}</div>` : ''}
        <div class="body">${esc(o.summary || o.intent)}</div>
        ${o.outcome ? `<span class="pill ${o.outcome === 'good' || o.outcome === 'great' ? 'accent' : ''}">${esc(o.outcome)}</span>` : ''}${o.mood ? `<span class="pill">${esc(o.mood)}</span>` : ''}
        ${o.consequences && o.consequences.length ? '<div class="small" style="margin-top:6px">' + o.consequences.map(c => '• ' + esc(c)).join('<br>') + '</div>' : ''}
        ${o.picture ? media(o.picture) : ''}
        ${o.scene ? `<details><summary>What happened</summary><div class="body small" style="margin-top:6px">${esc(o.scene)}</div></details>` : ''}
      </div>`).join('')).join('');
    return;
  }
  if (tab === 'life') {
    const l = p.life;
    if (!l) { pane.innerHTML = '<div class="empty">Nothing here yet.</div>'; return; }
    pane.innerHTML =
      `<div class="section">Going after</div>` + (l.pursuits.length ? l.pursuits.map(x => `
        <div class="card"><h3>${esc(x.title)}</h3><div class="small">${esc(x.want)}</div>
          <div class="bar"><i style="width:${Math.max(4, x.progress * 10)}%"></i></div>
          <div class="muted" style="margin-top:6px">${x.progress}/10 · ${esc(x.status)}</div>
          ${x.notes.length ? '<div class="small" style="margin-top:6px">' + x.notes.map(n => '• ' + esc(n)).join('<br>') + '</div>' : ''}
        </div>`).join('') : '<div class="empty">No pursuits yet.</div>') +
      `<div class="section">Interests</div><div style="padding:4px 14px">` + (l.interests.map(i => `<span class="pill" title="${esc(i.why)}">${esc(i.name)}</span>`).join('') || '<span class="muted">None yet.</span>') + '</div>' +
      `<div class="section">People</div>` + (l.people.map(x => `<div class="entry"><b>${esc(x.name)}</b> <span class="muted">${x.feeling > 0 ? '♥'.repeat(Math.min(3, x.feeling)) : ''} · met ${x.times}×</span><div class="small">${esc(x.who)}</div></div>`).join('') || '<div class="empty">Nobody yet.</div>') +
      `<div class="section">Places</div>` + (l.places.map(x => `<div class="entry"><b>${esc(x.name)}</b> <span class="muted">· ${x.visits} visit${x.visits === 1 ? '' : 's'}</span><div class="small">${esc(x.what)}</div></div>`).join('') || '<div class="empty">Nowhere yet.</div>');
    return;
  }
  if (tab === 'made') {
    if (!p.works.length) { pane.innerHTML = `<div class="empty">${esc(he)} hasn’t made anything yet.</div>`; return; }
    pane.innerHTML = p.works.map(w => `<div class="section">${esc(w.title)}${w.kind ? ' · ' + esc(w.kind) : ''}</div>` + w.pieces.map(x => `
      <div class="entry"><div class="head"><span>${esc(x.heading)}</span><span>${clock(x.at)}</span></div><div class="body">${esc(x.text)}</div>${x.note ? `<div class="muted" style="margin-top:6px">${esc(x.note)}</div>` : ''}</div>`).join('')).join('');
    return;
  }
  if (tab === 'dreams' || tab === 'thoughts') {
    pane.innerHTML = '<div class="empty">Loading…</div>';
    const list = await api(`/api/companions/${p.id}/journal?kind=${p.self ? '' : tab}`);
    if (!$('#pane')) return;
    if (!list.length) { pane.innerHTML = `<div class="empty">${tab === 'dreams' ? 'No dreams yet.' : 'Nothing in the journal yet.'}</div>`; return; }
    pane.innerHTML = list.map(e => `
      <div class="entry">
        <div class="head"><span>${esc(e.icon)} ${esc(e.kind)}${e.mood ? ' · ' + esc(e.mood) : ''}</span><span>${clock(e.at)}</span></div>
        <div class="body">${esc(e.text)}</div>
        ${e.video ? media(e.video) : (e.picture ? media(e.picture) : '')}
        ${e.message ? `<div class="small" style="margin-top:6px">💬 ${esc(e.message)}</div>` : ''}
      </div>`).join('');
    return;
  }
  if (tab === 'chats') {
    pane.innerHTML = '<div class="list">' + (p.chats.map(c => `<a class="row" href="#/chat/${c.id}"><div class="mid"><div class="line1"><span class="name">${esc(c.title)}</span><span class="when">${ago(c.updated)}</span></div></div>${c.unread ? `<span class="badge">${c.unread}</span>` : ''}</a>`).join('') || '<div class="empty">No chats yet.</div>') + '</div>';
  }
}

// ---------------- Playground ----------------

let playTab = 'for';

async function playView(token) {
  setTab('play');
  setTop('Playground', 'Reading for them, and what they leave you');
  const d = await api('/api/playground');
  if (token !== routeToken) return;
  view.innerHTML = `<div class="segs"><button data-k="for" class="${playTab === 'for' ? 'on' : ''}">Left for you</button><button data-k="mine" class="${playTab === 'mine' ? 'on' : ''}">What you left them</button></div><div id="pane"></div>
    <button class="btn primary fab" id="leave" style="position:fixed;bottom:calc(76px + var(--safe-b))">+ Leave something</button>`;
  const draw = () => {
    const pane = $('#pane');
    if (playTab === 'for') {
      pane.innerHTML = d.forYou.length ? '<div class="list">' + d.forYou.map(x => `
        <a class="row" href="#/drop/${x.id}">${pic(x.fromPicture)}
          <div class="mid"><div class="line1"><span class="name">${esc(x.title || 'Untitled')}</span><span class="when">${ago(x.at)}</span></div>
          <div class="sub">From ${esc(x.from)}${x.note ? ' · ' + esc(x.note) : ''}</div></div>${x.seen ? '' : '<span class="badge">new</span>'}</a>`).join('') + '</div>'
        : '<div class="empty">Nothing yet. When your companions make something for you, it lands here.</div>';
    } else {
      pane.innerHTML = d.fromYou.length ? d.fromYou.map(x => `
        <a class="card" style="display:block;text-decoration:none;color:inherit" href="#/drop/${x.id}"><h3>${esc(x.title || 'Untitled')}</h3>
          <div class="muted">${ago(x.at)}${x.note ? ' · ' + esc(x.note) : ''}</div>
          ${x.readers.map(r => `<div class="small" style="margin-top:8px"><b>${esc(r.name)}</b>: ${esc(r.words)}</div><div class="bar"><i style="width:${Math.max(3, r.percent)}%"></i></div>`).join('')}
        </a>`).join('') : '<div class="empty">You haven’t left them anything yet.</div>';
    }
  };
  view.querySelectorAll('.segs button').forEach(b => b.onclick = () => { playTab = b.dataset.k; view.querySelectorAll('.segs button').forEach(x => x.classList.toggle('on', x === b)); draw(); });
  $('#leave').onclick = () => { location.hash = '#/leave'; };
  draw();
}

async function dropView(token, id) {
  setTab('play');
  const d = await api('/api/playground/' + id);
  if (token !== routeToken) return;
  setTop(d.title || 'Untitled', d.fromYou ? 'You left this' : 'From ' + d.from, null, true);
  view.innerHTML = `
    ${d.note ? `<div class="card small">${esc(d.note)}</div>` : ''}
    ${d.readers.length ? '<div class="section">Their reading</div>' + d.readers.map(r => `<div class="card"><b>${esc(r.name)}</b> <span class="muted">${esc(r.words)}</span><div class="bar"><i style="width:${Math.max(3, r.percent)}%"></i></div>
      ${r.takeaway ? `<div class="small" style="margin-top:8px">${esc(r.takeaway)}</div>` : ''}
      ${r.sessions.length ? `<details><summary>${r.sessions.length} sitting${r.sessions.length === 1 ? '' : 's'}</summary>${r.sessions.map(s => `<div class="small" style="margin-top:8px"><span class="muted">${clock(s.at)}${s.mood ? ' · ' + esc(s.mood) : ''}</span><br>${esc(s.thoughts)}${s.quote ? `<br><i>“${esc(s.quote)}”</i>` : ''}</div>`).join('')}</details>` : ''}</div>`).join('') : ''}
    ${d.pictures.length ? '<div class="media" style="padding:0 12px">' + d.pictures.map(media).join('') + '</div>' : ''}
    ${d.text ? `<div class="section">${d.fromYou ? 'The text' : 'What they wrote'}</div><div class="entry"><div class="body">${md(d.text)}</div></div>` : ''}
    ${d.source ? `<div class="entry muted">Source: ${esc(d.source)}</div>` : ''}`;
}

async function leaveView(token) {
  setTab('play');
  setTop('Leave something', 'For them to read in their own time', null, true);
  const d = await api('/api/playground');
  if (token !== routeToken) return;
  view.innerHTML = `
    <div class="field"><label>For</label></div>
    ${d.people.map(p => `<label class="check"><input type="checkbox" value="${p.id}"> ${esc(p.name)}</label>`).join('')}
    <div class="field"><label>Title (optional)</label><input type="text" id="lt" maxlength="200"></div>
    <div class="field"><label>Text, or a link to a page</label><textarea id="lx" placeholder="Paste a story, an article, or a link…"></textarea></div>
    <div class="field"><label>A note for them (optional)</label><input type="text" id="ln" maxlength="400"></div>
    <div class="btn-row"><button class="btn primary" id="go">Leave it for them</button></div>`;
  $('#go').onclick = async () => {
    const readers = [...view.querySelectorAll('.check input:checked')].map(i => i.value);
    $('#go').disabled = true;
    try {
      const r = await api('/api/playground', { method: 'POST', body: { title: $('#lt').value, text: $('#lx').value, note: $('#ln').value, readers } });
      toast(r.note);
      playTab = 'mine';
      location.hash = '#/play';
    } catch (e) { showError(e); $('#go').disabled = false; }
  };
}

// ---------------- Albums ----------------

async function albumsView(token) {
  setTab('photos');
  setTop('Albums');
  const list = await api('/api/albums');
  if (token !== routeToken) return;
  if (!list.length) { view.innerHTML = photoSegs('albums') + '<div class="empty">No albums yet. Make one in Aquila on the laptop (My Media › Albums).</div>'; return; }
  view.innerHTML = photoSegs('albums') + '<div class="grid">' + list.map(a => `
    <a class="tile" href="#/album/${a.id}">${a.cover ? `<img src="${esc(a.cover)}" alt="" loading="lazy">` : '<img src="/crest.png" alt="">'}
      ${a.unseen ? `<span class="badge">${a.unseen}</span>` : ''}
      <div class="cap"><b>${esc(a.name)}</b><span class="muted">${esc(a.owner)} · ${a.count}</span></div></a>`).join('') + '</div>';
}

const albumCache = {};

async function albumView(token, id) {
  setTab('photos');
  const a = await api('/api/albums/' + id);
  if (token !== routeToken) return;
  albumCache[id] = a;
  setTop(a.name, a.owner + ' · ' + a.photos.length + ' pictures', null, true);
  view.innerHTML = (a.description ? `<div class="card small">${esc(a.description)}</div>` : '') +
    '<div class="grid three">' + a.photos.map(p => `
      <a class="tile" href="#/photo/${id}/${p.id}"><img src="${esc(p.thumb || '/crest.png')}" alt="" loading="lazy">
      ${p.comments.some(c => c.fresh) ? '<span class="badge">•</span>' : ''}</a>`).join('') + '</div>';
}

async function photoView(token, albumId, photoId) {
  setTab('photos');
  let a = albumCache[albumId];
  if (!a) a = albumCache[albumId] = await api('/api/albums/' + albumId);
  if (token !== routeToken) return;
  const draw = () => {
    const p = a.photos.find(x => x.id === photoId);
    if (!p) { view.innerHTML = '<div class="empty">That picture isn’t there any more.</div>'; return; }
    setTop(a.name, p.caption || clock(p.added), null, true);
    const top = p.comments.filter(c => !c.replyTo);
    const replies = id => p.comments.filter(c => c.replyTo === id);
    const one = (c, reply) => `<div class="comment ${reply ? 'reply' : ''}"><b>${esc(c.name)}</b> ${esc(c.text)} <span class="muted">· ${ago(c.at)}</span>${reply ? '' : ` <a href="#" data-reply="${c.id}" data-name="${esc(c.name)}" class="muted">Reply</a>`}</div>`;
    view.innerHTML = `<img class="center-pic zoom" src="${esc(p.full)}" data-full="${esc(p.full)}" alt="">
      ${p.caption ? `<div class="card small">${esc(p.caption)}</div>` : ''}
      ${p.reactions.length ? '<div style="padding:10px 14px">' + p.reactions.map(r => `<span class="pill">${esc(r.emoji)} ${esc(r.name)}</span>`).join('') + '</div>' : ''}
      <div class="section">Comments</div>
      ${top.map(c => one(c, false) + replies(c.id).map(r => one(r, true)).join('')).join('') || '<div class="muted" style="padding:4px 16px">No comments yet.</div>'}
      <div class="field" style="margin-top:8px"><label id="replying"></label><input type="text" id="cm" placeholder="Add a comment…" maxlength="2000"></div>
      <div class="btn-row"><button class="btn primary" id="post">Post</button></div>`;
    let replyTo = '';
    view.querySelectorAll('a[data-reply]').forEach(l => l.onclick = e => { e.preventDefault(); replyTo = l.dataset.reply; $('#replying').textContent = 'Replying to ' + l.dataset.name; $('#cm').focus(); });
    $('#post').onclick = async () => {
      const text = $('#cm').value.trim();
      if (!text) return;
      $('#post').disabled = true;
      try {
        a = albumCache[albumId] = await api(`/api/albums/${albumId}/comment`, { method: 'POST', body: { photoId, text, replyTo } });
        draw();
      } catch (e) { showError(e); $('#post').disabled = false; }
    };
  };
  draw();
}

// ---------------- Feed ----------------

function photoSegs(on) {
  return `<div class="segs"><button onclick="location.hash='#/feed'" class="${on === 'feed' ? 'on' : ''}">Feed</button><button onclick="location.hash='#/albums'" class="${on === 'albums' ? 'on' : ''}">Albums</button></div>`;
}

const feedCache = {};
const plusIcon = '<svg viewBox="0 0 24 24"><path d="M12 5v14M5 12h14"/></svg>';

function whoSees(p) {
  if (p.mine) return '🔒 Only ' + (p.audience.length ? p.audience.join(', ') : 'you') + ' can see this';
  if (p.isPrivate) return '🔒 Only you' + (p.audience.length ? ' and ' + p.audience.join(', ') : '') + ' can see this';
  return p.audience.length ? 'Seen by ' + p.audience.join(', ') : 'Only you can see this';
}

function postCard(p, full) {
  const tags = p.tags.length ? ' <span class="muted">with ' + esc(p.tags.map(t => t.name).join(', ')) + '</span>' : '';
  const mineR = p.reactions.find(r => r.mine);
  const others = p.reactions.filter(r => !r.mine);
  const comments = p.comments.length;
  return `<article class="post" data-id="${p.id}">
    <div class="post-head">${pic(p.avatar)}<div class="mid"><div><b>${esc(p.name)}</b>${tags}</div><div class="muted">${ago(p.at)}${p.place ? ' · ' + esc(p.place) : ''}</div></div>${p.fresh ? '<span class="badge">new</span>' : ''}</div>
    ${full ? `<img class="post-pic full zoom" src="${esc(p.full || p.thumb || '/crest.png')}" data-full="${esc(p.full || '')}" alt="">` : `<a href="#/post/${p.id}"><img class="post-pic" src="${esc(p.thumb || '/crest.png')}" alt="" loading="lazy"></a>`}
    <div class="post-actions"><button class="icon-btn react-btn ${mineR ? 'on' : ''}" data-id="${p.id}" aria-label="React">${mineR ? esc(mineR.emoji) : '<svg viewBox="0 0 24 24"><path d="M12 20s-7-4.4-7-10a4 4 0 0 1 7-2.6A4 4 0 0 1 19 10c0 5.6-7 10-7 10z"/></svg>'}</button>
      ${full ? '' : `<a class="icon-btn" href="#/post/${p.id}" aria-label="Comments"><svg viewBox="0 0 24 24"><path d="M4 5h16v11H8l-4 4z"/></svg></a>`}
      <span class="muted">${others.map(r => esc(r.emoji) + ' ' + esc(r.name)).join(' · ')}</span></div>
    ${p.caption ? `<div class="post-cap"><b>${esc(p.name)}</b> ${esc(p.caption)}</div>` : ''}
    ${full ? '' : (comments ? `<a class="post-more" href="#/post/${p.id}">${comments === 1 ? 'View 1 comment' : 'View all ' + comments + ' comments'}${p.comments.some(c => c.fresh) ? ' <span class="badge">new</span>' : ''}</a>` : '')}
    ${full ? '' : p.comments.slice(-2).map(c => `<div class="post-cap"><b>${esc(c.name)}</b> ${esc(c.text.length > 140 ? c.text.slice(0, 140) + '…' : c.text)}</div>`).join('')}
    <div class="post-who muted">${esc(whoSees(p))}</div>
  </article>`;
}

function wireReacts(root, after) {
  root.querySelectorAll('.react-btn').forEach(b => b.onclick = () => {
    const p = feedCache[b.dataset.id];
    const mine = p && p.reactions.find(r => r.mine);
    const choices = (hello && hello.reactions) || ['❤️', '😂', '😮', '😢', '👍', '🔥'];
    sheet(`<div class="section">React</div><div class="emojis">` + choices.map(e => `<button class="${mine && mine.emoji === e ? 'on' : ''}" data-e="${esc(e)}">${esc(e)}</button>`).join('') + '</div>', s => {
      s.querySelectorAll('[data-e]').forEach(x => x.onclick = async () => {
        closeSheet();
        try { feedCache[b.dataset.id] = await api(`/api/feed/${b.dataset.id}/react`, { method: 'POST', body: { emoji: x.dataset.e } }); after(); } catch (e) { showError(e); }
      });
    });
  });
}

async function feedView(token) {
  setTab('photos');
  setTop('Feed', 'Photos from their days, and yours', null, false, `<a class="icon-btn" href="#/newpost" aria-label="Post a photo">${plusIcon}</a>`);
  const draw = async () => {
    const d = await api('/api/feed?read=1');
    if (token !== routeToken) return;
    d.posts.forEach(p => { feedCache[p.id] = p; });
    view.innerHTML = photoSegs('feed') + (d.posts.length
      ? d.posts.map(p => postCard(p, false)).join('')
      : '<div class="empty">Nothing posted yet. When they’re out living their own days, they post photos here. You can post one too with the + button.</div>');
    wireReacts(view, draw);
  };
  await draw();
}

async function postView(token, id) {
  setTab('photos');
  const draw = (p) => {
    feedCache[id] = p;
    setTop(p.mine ? 'Your photo' : p.name + '’s photo', ago(p.at), null, true, p.mine ? '<button class="icon-btn" id="del" aria-label="Delete"><svg viewBox="0 0 24 24"><path d="M5 7h14M10 7V5h4v2M7 7l1 13h8l1-13"/></svg></button>' : '');
    const top = p.comments.filter(c => !c.replyTo || !p.comments.some(x => x.id === c.replyTo));
    const replies = cid => p.comments.filter(c => c.replyTo === cid);
    const one = (c, reply) => `<div class="comment ${reply ? 'reply' : ''}"><b>${esc(c.name)}</b> ${esc(c.text)} <span class="muted">· ${ago(c.at)}</span>${reply ? '' : ` <a href="#" data-reply="${c.id}" data-name="${esc(c.name)}" class="muted">Reply</a>`}</div>`;
    const thread = (c, depth) => one(c, depth > 0) + replies(c.id).map(r => thread(r, depth + 1)).join('');
    view.innerHTML = postCard(p, true) +
      `<div class="section">Comments</div>
      ${top.map(c => thread(c, 0)).join('') || '<div class="muted" style="padding:4px 16px">No comments yet.</div>'}
      <div class="field" style="margin-top:8px"><label id="replying"></label><input type="text" id="cm" placeholder="Add a comment…" maxlength="2000"></div>
      <div class="btn-row"><button class="btn primary" id="post">Post</button></div>
      ${p.mine ? '' : '<div class="muted" style="padding:2px 16px 20px">What you say or react here is only seen by ' + esc(p.isPrivate ? 'the people who can see this photo' : p.name) + '.</div>'}`;
    wireReacts(view, () => draw(feedCache[id]));
    let replyTo = '';
    view.querySelectorAll('a[data-reply]').forEach(l => l.onclick = e => { e.preventDefault(); replyTo = l.dataset.reply; $('#replying').textContent = 'Replying to ' + l.dataset.name; $('#cm').focus(); });
    $('#post').onclick = async () => {
      const text = $('#cm').value.trim();
      if (!text) return;
      $('#post').disabled = true;
      try { draw(await api(`/api/feed/${id}/comment`, { method: 'POST', body: { text, replyTo } })); } catch (e) { showError(e); $('#post').disabled = false; }
    };
    const del = $('#del');
    if (del) del.onclick = () => sheet(`<div class="section">Delete this photo?</div><div class="small" style="padding:0 16px 8px">It’s removed from the feed for everyone, with its comments.</div><div class="btn-row"><button class="btn" id="no">Keep it</button><button class="btn primary" id="yes">Delete</button></div>`, s => {
      $('#no', s).onclick = closeSheet;
      $('#yes', s).onclick = async () => { closeSheet(); try { await api(`/api/feed/${id}/delete`, { method: 'POST' }); toast('Deleted.'); location.hash = '#/feed'; } catch (e) { showError(e); } };
    });
  };
  const p = await api('/api/feed/' + id);
  if (token !== routeToken) return;
  draw(p);
}

async function newPostView(token) {
  setTab('photos');
  setTop('Post a photo', 'Only the companions you pick will see it', null, true);
  const d = await api('/api/feed');
  if (token !== routeToken) return;
  let photo = null;
  view.innerHTML = `
    <div class="field"><label>Photo</label><input type="file" id="pf" accept="image/*"></div>
    <div id="pv"></div>
    <div class="field"><label>Caption (optional)</label><input type="text" id="pc" maxlength="900"></div>
    <div class="field"><label>Who it’s for (only they see it, and they’re tagged in it)</label></div>
    ${d.people.map(p => `<label class="check"><input type="checkbox" value="${p.id}"> ${esc(p.name)}</label>`).join('')}
    <div class="muted" style="padding:4px 16px 8px">A companion you don’t pick never sees this photo or anything said under it.</div>
    <div class="btn-row"><button class="btn primary" id="go">Post</button></div>`;
  $('#pf').onchange = async e => {
    const f = e.target.files && e.target.files[0];
    if (!f) return;
    try { photo = await shrink(f); $('#pv').innerHTML = `<img class="center-pic" src="${photo.data}" alt="">`; } catch (err) { toast('That photo couldn’t be read.', true); }
  };
  $('#go').onclick = async () => {
    const people = [...view.querySelectorAll('.check input:checked')].map(i => i.value);
    if (!photo) { toast('Pick a photo first.', true); return; }
    if (!people.length) { toast('Pick who it’s for.', true); return; }
    $('#go').disabled = true;
    try {
      const p = await api('/api/feed', { method: 'POST', body: { image: photo.data, caption: $('#pc').value, people } });
      toast('Posted.');
      location.hash = '#/post/' + p.id;
    } catch (e) { showError(e); $('#go').disabled = false; }
  };
}

// ---------------- You (status, reality, settings) ----------------

async function moreView(token) {
  setTab('more');
  hello = await api('/api/hello');
  if (token !== routeToken) return;
  setTop(hello.you || 'You', 'Aquila on ' + hello.name);
  const st = hello.status;
  view.innerHTML = `
    <div class="section">What you’re doing</div>
    <div class="card"><div>${st.text ? 'You’re <b>' + esc(st.text) + '</b>' : 'No status set'}</div><div class="muted">${st.following ? 'From your usual day' : 'Set by you, until your usual day moves on'}</div></div>
    <div style="padding:4px 12px">${st.choices.map(c => `<button class="pill ${!st.following && c.toLowerCase() === (st.text || '').toLowerCase() ? 'accent' : ''}" data-s="${esc(c)}" style="font-size:14px;padding:7px 12px">${esc(c)}</button>`).join('')}
      <button class="pill" id="other" style="font-size:14px;padding:7px 12px">Something else…</button>
      <button class="pill ${st.following ? 'accent' : ''}" data-s="" style="font-size:14px;padding:7px 12px">Follow my usual day</button></div>
    ${hello.realities.length > 1 ? `<div class="section">Reality</div><div class="list">${hello.realities.map(r => `<button class="opt row" data-r="${r.id}" style="width:100%;background:none;border:0;text-align:left"><div class="mid"><div class="name">${r.active ? '● ' : ''}${esc(r.name)}</div><div class="sub">${esc(r.people.join(', '))}</div></div></button>`).join('')}</div>` : ''}
    <div class="section">Settings</div>
    <div class="switch-row"><div><div>Living mode</div><div class="muted">They think, dream and live their own days while you’re away</div></div><label class="switch"><input type="checkbox" id="living" ${hello.living ? 'checked' : ''}><span></span></label></div>
    <div class="switch-row"><div><div>Show their private thoughts</div><div class="muted">The blue lines in chats</div></div><label class="switch"><input type="checkbox" id="thoughts" ${hello.showThoughts ? 'checked' : ''}><span></span></label></div>
    <div class="btn-row"><a class="btn" href="#/settings" style="text-align:center;text-decoration:none">All settings ›</a></div>
    ${native && native.lockState ? '<div class="section">Lock</div><div id="lockbox"></div>' : ''}
    <div class="section">Chat model</div>
    <div id="modelbox"><div class="muted" style="padding:4px 16px">Looking…</div></div>
    <div class="section">Connection</div>
    <div class="card small">Connected to <b>${esc(hello.name)}</b></div>
    ${native ? '<div class="btn-row"><button class="btn" id="repair">Pair with the laptop again</button></div>' : ''}`;
  const setStatus = async s => {
    try { hello = await api('/api/status', { method: 'POST', body: { status: s } }); moreView(routeToken); } catch (e) { showError(e); }
  };
  view.querySelectorAll('[data-s]').forEach(b => b.onclick = () => setStatus(b.dataset.s));
  $('#other').onclick = () => {
    sheet(`<div class="field"><label>What are you doing?</label><input type="text" id="sx" maxlength="60" placeholder="at the gym, visiting my parents…"></div><div class="btn-row"><button class="btn primary" id="sok">Set</button></div>`, s => {
      $('#sx', s).focus();
      $('#sok', s).onclick = () => { const v = $('#sx', s).value.trim(); closeSheet(); if (v) setStatus(v); };
    });
  };
  view.querySelectorAll('[data-r]').forEach(b => b.onclick = async () => {
    try { hello = await api('/api/reality', { method: 'POST', body: { id: b.dataset.r } }); toast('Switched reality.'); moreView(routeToken); } catch (e) { showError(e); }
  });
  $('#living').onchange = async e => { try { hello = await api('/api/settings', { method: 'POST', body: { living: e.target.checked } }); } catch (err) { showError(err); } };
  $('#thoughts').onchange = async e => { try { hello = await api('/api/settings', { method: 'POST', body: { showThoughts: e.target.checked } }); } catch (err) { showError(err); } };
  const rp = $('#repair');
  if (rp) rp.onclick = () => native.repair();
  drawLock();
  drawModels(token);
}

// ---------------- Settings ----------------

const BUDGETS = [[512, 'Short'], [1024, 'Medium'], [2048, 'Long'], [4096, 'Very long'], [8192, 'As long as it needs']];
const LENGTHS = [[1024, 'Short'], [2048, 'Medium'], [4096, 'Long'], [8192, 'Very long']];

async function settingsView(token) {
  setTab('more');
  setTop('Settings', 'Changes apply on the laptop right away', null, true);
  const st = await api('/api/settings/all');
  if (token !== routeToken) return;
  const sw = (key, title, sub) => `<div class="switch-row"><div><div>${title}</div>${sub ? `<div class="muted">${sub}</div>` : ''}</div><label class="switch"><input type="checkbox" data-k="${key}" ${st[key] ? 'checked' : ''}><span></span></label></div>`;
  const pick = (key, title, sub, options) => `<div class="field"><label>${title}</label><select data-n="${key}">${options.map(([v, n]) => `<option value="${v}" ${Number(st[key]) === v ? 'selected' : ''}>${esc(n)}</option>`).join('')}${options.some(([v]) => v === Number(st[key])) ? '' : `<option value="${st[key]}" selected>${st[key]}</option>`}</select>${sub ? `<div class="muted" style="margin-top:4px">${sub}</div>` : ''}</div>`;
  const lengths = LENGTHS.filter(([v]) => v <= st.maxTokensLimit).map(([v, n]) => [v, n + ' (' + v.toLocaleString() + ' tokens)']);
  view.innerHTML = `
    <div class="section">Replies</div>
    ${sw('thinking', 'Thinking', 'They think before replying. Slower, but more thoughtful.')}
    ${sw('smartThinking', 'Think only when it helps', 'Quick messages get no thinking, ordinary ones a little, and real questions the full allowance.')}
    ${pick('thinkingBudget', 'How long they may think', 'The full allowance, for replies that need it.', BUDGETS.map(([v, n]) => [v, n + ' (' + v.toLocaleString() + ' tokens)']))}
    ${pick('maxTokens', 'Longest reply', '', lengths)}
    <div class="field"><label>Creativity: <b id="tv">${Number(st.temperature).toFixed(2)}</b></label><input type="range" min="0.2" max="1.5" step="0.05" value="${st.temperature}" data-r="temperature" style="width:100%"><div class="muted">Lower is steadier, higher is more surprising.</div></div>
    ${sw('replyEmoji', 'Emoji in replies', '')}
    ${sw('readReceipts', 'Read receipts', 'They know when you’ve read their messages.')}
    ${sw('showThoughts', 'Show their private thoughts on the phone', 'The blue lines in chats.')}
    <div class="section">Living mode</div>
    ${sw('living', 'Living mode', 'They think, dream and live their own days while you’re away.')}
    ${sw('livingOwnDays', 'Their own days', 'Outings and pursuits of their own.')}
    ${sw('livingMeetups', 'Time with each other', 'Companions who know each other call, text and meet up.')}
    ${sw('livingMessageFirst', 'They can message you first', '')}
    ${pick('livingMaxMessages', 'Messages from them per day, at most', '', [[0, 'None'], [1, '1'], [2, '2'], [3, '3'], [5, '5'], [8, '8']])}
    ${sw('livingQuietHours', 'Quiet hours', 'No messages from them overnight.')}
    ${sw('livingDreams', 'Draw their dreams', '')}
    <div class="section">Pictures</div>
    ${sw('pictures', 'Pictures', 'They can draw pictures, and you can picture a moment.')}
    <div class="muted" style="padding:8px 16px 24px">Everything else (voice, avatar, models’ fine-tuning) is in Aquila’s settings on the laptop.</div>`;
  const save = async body => {
    try { const r = await api('/api/settings/all', { method: 'POST', body }); Object.assign(st, r); toast('Saved.'); }
    catch (e) { showError(e); settingsView(routeToken); }
  };
  view.querySelectorAll('input[data-k]').forEach(i => i.onchange = () => save({ [i.dataset.k]: i.checked }));
  view.querySelectorAll('select[data-n]').forEach(i => i.onchange = () => save({ [i.dataset.n]: Number(i.value) }));
  const r = view.querySelector('input[data-r]');
  r.oninput = () => { $('#tv').textContent = Number(r.value).toFixed(2); };
  r.onchange = () => save({ temperature: Number(r.value) });
}

async function drawModels(token, watch = false) {
  let m;
  try { m = await api('/api/models'); } catch (e) { return; }
  const box = $('#modelbox');
  if (!box || token !== routeToken) return;
  const state = m.loaded ? '<span style="color:var(--on)">● Loaded and ready</span>'
    : m.busy ? '<span style="color:var(--warn)">● ' + esc(m.status || 'Busy…') + '</span>'
    : '<span style="color:var(--text3)">● Not loaded</span>';
  box.innerHTML = `<div class="card"><div><b>${esc(m.current || 'No model chosen')}</b></div><div class="muted">${state}</div></div>
    <div class="field"><label>Model</label><select id="msel" ${m.busy ? 'disabled' : ''}>${m.models.map(x => `<option value="${esc(x.path)}" ${x.current ? 'selected' : ''}>${esc(x.name)}${x.gb ? ' (' + x.gb + ' GB)' : ''}</option>`).join('')}</select></div>
    <div class="btn-row">${m.loaded ? '<button class="btn" id="munload">Unload</button>' : `<button class="btn primary" id="mload" ${m.busy || !m.current ? 'disabled' : ''}>Load</button>`}</div>
    <div class="muted" style="padding:0 16px 8px">Loading takes about a minute. Only one model fits at a time, so choosing another unloads the current one.</div>`;
  const sel = $('#msel');
  if (sel) sel.onchange = async () => {
    sel.disabled = true;
    try { await api('/api/models/select', { method: 'POST', body: { path: sel.value } }); toast('Model chosen. Press Load to start it.'); } catch (e) { showError(e); }
    drawModels(token);
  };
  const ld = $('#mload');
  if (ld) ld.onclick = async () => {
    ld.disabled = true;
    try { await api('/api/models/load', { method: 'POST' }); } catch (e) { showError(e); }
    drawModels(token, true);
  };
  const ul = $('#munload');
  if (ul) ul.onclick = async () => { try { await api('/api/models/unload', { method: 'POST' }); } catch (e) { showError(e); } drawModels(token); };
  // While it loads, look again every few seconds.
  if ((watch || m.busy) && !m.loaded) setTimeout(() => { if (token === routeToken) drawModels(token); }, 3000);
}

function drawLock() {
  const box = $('#lockbox');
  if (!box) return;
  let st = { enabled: false, method: 'phone' };
  try { st = JSON.parse(native.lockState()); } catch (e) { /* older app */ }
  box.innerHTML = `<div class="switch-row"><div><div>Lock the app</div><div class="muted">Ask for ${st.method === 'pin' ? 'your Aquila PIN' : 'your fingerprint, face or phone PIN'} when the app was closed or left alone for 15 minutes</div></div><label class="switch"><input type="checkbox" id="lockon" ${st.enabled ? 'checked' : ''}><span></span></label></div>
    ${st.enabled ? '<div class="btn-row"><button class="btn" id="locknow">Lock now</button></div>' : ''}`;
  $('#lockon').onchange = e => { native.setLock(e.target.checked); setTimeout(drawLock, 150); };
  const ln = $('#locknow');
  if (ln) ln.onclick = () => native.lockNow();
}

// ---------------- Routing ----------------

async function route() {
  clearTimers();
  closeSheet();
  const token = ++routeToken;
  document.body.classList.remove('in-chat');
  view.className = '';
  view.scrollTop = 0;
  const parts = (location.hash.replace(/^#\/?/, '') || 'chats').split('/');
  try {
    if (!hello) {
      hello = await api('/api/hello');
      if (hello.thoughtColor) document.documentElement.style.setProperty('--thought', hello.thoughtColor);
      if (hello.actionColor) document.documentElement.style.setProperty('--action', hello.actionColor);
    }
    switch (parts[0]) {
      case 'chat': await chatView(token, parts[1]); break;
      case 'people': await peopleView(token); break;
      case 'person': await personView(token, parts[1], parts[2]); break;
      case 'play': await playView(token); break;
      case 'drop': await dropView(token, parts[1]); break;
      case 'leave': await leaveView(token); break;
      case 'feed': await feedView(token); break;
      case 'post': await postView(token, parts[1]); break;
      case 'newpost': await newPostView(token); break;
      case 'albums': await albumsView(token); break;
      case 'album': await albumView(token, parts[1]); break;
      case 'photo': await photoView(token, parts[1], parts[2]); break;
      case 'more': await moreView(token); break;
      case 'settings': await settingsView(token); break;
      default: await chatsView(token);
    }
  } catch (e) {
    if (token === routeToken) showError(e);
  }
  refreshBadges();
}

window.addEventListener('hashchange', route);
document.addEventListener('visibilitychange', () => { if (!document.hidden) refreshBadges(); });
setInterval(() => { if (!document.hidden) refreshBadges(); }, 60000);
// The Android app calls this when it comes back to the front.
window.aquilaResume = () => { route(); };
route();
