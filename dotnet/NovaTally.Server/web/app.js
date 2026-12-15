/* NovaTally – Oberfläche (Vanilla JS, eigene SVG-Diagramme, keine externen Bibliotheken). */
'use strict';

/* ================================================================ Grundlagen */
const $ = (sel, root = document) => root.querySelector(sel);
const $$ = (sel, root = document) => Array.from(root.querySelectorAll(sel));
const main = $('#main');
const params = new URLSearchParams(location.search);

const state = {
  status: null,
  range: load('range', '30'),
  gamesSort: load('gamesSort', 'time'),
  gamesStatus: load('gamesStatus', 'all'),
  gamesQuery: '',
  historyLimit: 300,
  redraw: null,        // zeichnet die Diagramme der aktuellen Ansicht neu (Größe/Thema)
  pageTimer: null,     // periodische Aktualisierung der aktuellen Ansicht
  route: '',
  serverOffset: 0,     // Serverzeit - Browserzeit (Sekunden)
  cmpKind: load('cmpKind', 'week'),
  cmpCustom: (() => { try { const c = JSON.parse(load('cmpCustom', 'null')); return c && Array.isArray(c.a) && Array.isArray(c.b) ? c : null; } catch (e) { return null; } })(),
};

function load(key, fallback) {
  try { return localStorage.getItem('novatally.' + key) || fallback; } catch (e) { return fallback; }
}
function save(key, value) {
  try { localStorage.setItem('novatally.' + key, value); } catch (e) { /* egal */ }
}

async function api(path, body) {
  const opts = { method: body === undefined ? 'GET' : 'POST', headers: { 'X-NovaTally': '1' } };
  if (body !== undefined) {
    opts.headers['Content-Type'] = 'application/json';
    opts.body = JSON.stringify(body);
  }
  const res = await fetch('/api/' + path, opts);
  const isJson = (res.headers.get('Content-Type') || '').includes('json');
  const data = isJson ? await res.json() : await res.text();
  if (!res.ok) {
    if (res.status === 403 && data && data.denied) noAccess();
    const err = new Error((data && data.error) || ('Fehler ' + res.status));
    err.status = res.status;
    throw err;
  }
  return data;
}
// Dieses Browserfenster hat den Zugriffsschlüssel der laufenden Instanz nicht (NovaTally wurde neu gestartet, oder die
// Adresse wurde von Hand geöffnet). Der Titel ändert sich, damit das Tray-Symbol dieses Fenster nicht mehr nach vorn
// holt, sondern ein neues öffnet.
function noAccess() {
  if (state.denied) return;
  state.denied = true;
  document.title = 'Kein Zugriff – NovaTally';
  const el = $('#sidebar-status');
  if (el) { el.className = 'sidebar-status off'; $('.label', el).textContent = 'Kein Zugriff'; }
  main.innerHTML = `<div class="page"><div class="card empty" id="no-access"><h2>Dieses Fenster hat keinen Zugriff</h2>
    <p>NovaTally wurde neu gestartet, oder die Adresse wurde von Hand geöffnet.
    Schließe dieses Fenster und öffne NovaTally über das Symbol im Infobereich.</p></div></div>`;
}

function esc(s) {
  return String(s == null ? '' : s).replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
}

/* ================================================================ Formate */
const WD = ['So', 'Mo', 'Di', 'Mi', 'Do', 'Fr', 'Sa'];
const MON = ['Jan', 'Feb', 'Mär', 'Apr', 'Mai', 'Jun', 'Jul', 'Aug', 'Sep', 'Okt', 'Nov', 'Dez'];
const WD_LONG = ['Montag', 'Dienstag', 'Mittwoch', 'Donnerstag', 'Freitag', 'Samstag', 'Sonntag'];  // 0 = Montag
const MON_LONG = ['Januar', 'Februar', 'März', 'April', 'Mai', 'Juni', 'Juli', 'August', 'September', 'Oktober', 'November', 'Dezember'];
const nf1 = new Intl.NumberFormat('de-DE', { minimumFractionDigits: 1, maximumFractionDigits: 1 });
const nf0 = new Intl.NumberFormat('de-DE', { maximumFractionDigits: 0 });

function nowSec() { return Date.now() / 1000 + state.serverOffset; }

function fmtDur(sec) {
  sec = Math.max(0, Math.round(sec || 0));
  const m = Math.floor(sec / 60);
  if (m < 1) return sec > 0 ? '< 1 Min' : '0 Min';
  const h = Math.floor(m / 60), mm = m % 60;
  if (!h) return `${mm} Min`;
  return mm ? `${nf0.format(h)} Std ${mm} Min` : `${nf0.format(h)} Std`;
}
function fmtHours(sec) { return nf1.format((sec || 0) / 3600) + ' Std'; }
function fmtClock(sec) {
  sec = Math.max(0, Math.floor(sec));
  const h = Math.floor(sec / 3600), m = Math.floor(sec / 60) % 60, s = sec % 60;
  return `${h}:${String(m).padStart(2, '0')}:${String(s).padStart(2, '0')}`;
}
function pad(n) { return String(n).padStart(2, '0'); }
function parseDay(iso) { const [y, m, d] = iso.split('-').map(Number); return new Date(y, m - 1, d); }
function fmtDay(date, withYear) {
  const y = withYear || date.getFullYear() !== new Date().getFullYear();
  return `${WD[date.getDay()]}, ${pad(date.getDate())}.${pad(date.getMonth() + 1)}.${y ? date.getFullYear() : ''}`;
}
function fmtTime(ts) { const d = new Date(ts * 1000); return `${pad(d.getHours())}:${pad(d.getMinutes())}`; }
function fmtDate(ts, withYear) { return fmtDay(new Date(ts * 1000), withYear); }
function fmtDateShort(ts) { const d = new Date(ts * 1000); return `${pad(d.getDate())}.${pad(d.getMonth() + 1)}.${d.getFullYear()}`; }
function dayKey(date) { return `${date.getFullYear()}-${pad(date.getMonth() + 1)}-${pad(date.getDate())}`; }
function relDay(ts) {
  if (!ts) return 'noch nie';
  const d = new Date(ts * 1000); d.setHours(0, 0, 0, 0);
  const t = new Date(); t.setHours(0, 0, 0, 0);
  const diff = Math.round((t - d) / 86400000);
  if (diff <= 0) return 'heute';
  if (diff === 1) return 'gestern';
  if (diff < 7) return `vor ${diff} Tagen`;
  return fmtDate(ts);
}
function kpiHtml(sec) {
  const m = Math.floor((sec || 0) / 60), h = Math.floor(m / 60), mm = m % 60;
  if (h >= 100) return `${nf0.format(h)}<small>Std</small>`;
  if (!h) return `${mm}<small>Min</small>`;
  return `${h}<small>Std</small> ${mm}<small>Min</small>`;
}

/* ================================================================ Farben & Cover */
function seriesColor(slot) { return slot ? `var(--s${slot})` : 'var(--s-other)'; }

function hashStr(s) { let h = 2166136261; for (const c of String(s)) { h ^= c.codePointAt(0); h = Math.imul(h, 16777619); } return h >>> 0; }
function initials(name) {
  let words = String(name).replace(/[^\p{L}\p{N} ]/gu, ' ').trim().split(/\s+/).filter(Boolean);
  if (!words.length) return '?';
  const caps = words.filter(w => /^[\p{Lu}\p{N}]/u.test(w));  // „of“, „the“ … überspringen
  if (caps.length) words = caps;
  return (words.length === 1 ? words[0].slice(0, 2) : words[0][0] + words[1][0]).toUpperCase();
}
function placeholderStyle(name) {
  return `background: oklch(45% 0.12 ${hashStr(name) % 360})`;  // gleiche Helligkeit für jeden Farbton: Weiß bleibt lesbar
}
function steamUrl(game) {
  return game && game.appid && /^\d+$/.test(String(game.appid))
    ? `https://cdn.cloudflare.steamstatic.com/steam/apps/${game.appid}/header.jpg` : null;
}
/** Bildebenen von unten nach oben: Buchstaben < EXE-Symbol < Steam-Cover – oder ein eigenes Bild.
 *  Jede Ebene verschwindet, wenn ihr Bild nicht lädt; dann ist die darunter sichtbar. */
function artLayers(game, withIcon = true) {
  if (!game) return '';
  if (game.cover) return `<img src="/art/${game.id}/cover?v=${game.cover}" alt="" data-cover style="position:absolute;inset:0">`;
  let html = '';
  if (game.icon && withIcon) {
    html += `<div class="icon-layer" data-cover-layer style="${placeholderStyle(game.name)}">` +
      `<img src="/art/${game.id}/icon?v=${game.icon}" alt="" data-cover></div>`;
  }
  const url = steamUrl(game);
  if (url) html += `<img src="${url}" alt="" loading="lazy" data-cover style="position:absolute;inset:0">`;
  return html;
}
/** Cover mit Platzhalter darunter – fällt das Bild aus, bleibt der Platzhalter sichtbar. */
function coverHtml(game, cls = '') {
  return `<div class="cover ${cls}"><div class="ph" style="${placeholderStyle(game.name)}"><span class="full">${esc(game.name)}</span><span class="ini">${esc(initials(game.name))}</span></div>` +
    artLayers(game) + '</div>';
}
/** Unscharfer Hintergrund: Ein Symbol wird groß und verwischt zur Farbfläche. */
function bgHtml(game) {
  let layers = artLayers(game, false);
  if (!game.cover && game.icon) {
    layers = `<img src="/art/${game.id}/icon?v=${game.icon}" alt="" data-cover style="position:absolute;inset:0">` + layers;
  }
  return `<div class="bg"><div class="ph" style="${placeholderStyle(game.name)}"></div>${layers}</div>`;
}
function wireCovers(root = document) {
  for (const img of $$('img[data-cover]', root)) {
    const fail = () => (img.closest('[data-cover-layer]') || img).remove();
    if (img.complete && img.naturalWidth === 0 && img.src) { fail(); continue; }
    img.addEventListener('error', fail, { once: true });
  }
}

/** Gewähltes Bild verkleinern (max. 1280 px), damit Upload und Anzeige leicht bleiben. */
async function shrinkImage(file) {
  const url = URL.createObjectURL(file);
  try {
    const img = await new Promise((ok, bad) => {
      const i = new Image();
      i.onload = () => ok(i);
      i.onerror = () => bad(new Error('Das Bild konnte nicht gelesen werden.'));
      i.src = url;
    });
    const scale = Math.min(1, 1280 / Math.max(img.naturalWidth, img.naturalHeight));
    if (scale === 1 && file.size <= 4 * 1024 * 1024 && /^image\/(png|jpeg|webp|gif)$/.test(file.type)) return file;
    const c = document.createElement('canvas');
    c.width = Math.max(1, Math.round(img.naturalWidth * scale));
    c.height = Math.max(1, Math.round(img.naturalHeight * scale));
    c.getContext('2d').drawImage(img, 0, 0, c.width, c.height);
    const type = file.type === 'image/jpeg' ? 'image/jpeg' : 'image/png';  // PNG behält Transparenz
    return await new Promise((ok, bad) => c.toBlob(b => b ? ok(b) : bad(new Error('Bild konnte nicht umgewandelt werden.')), type, 0.9));
  } finally {
    URL.revokeObjectURL(url);
  }
}
async function uploadCover(gameId, file) {
  const blob = await shrinkImage(file);
  const res = await fetch(`/api/game/${gameId}/cover`, {
    method: 'POST', headers: { 'X-NovaTally': '1', 'Content-Type': blob.type || 'application/octet-stream' }, body: blob,
  });
  const data = await res.json().catch(() => ({}));
  if (!res.ok) throw new Error(data.error || ('Fehler ' + res.status));
  return data;
}

/* ================================================================ Tooltip */
const tipEl = $('#tooltip');
const tip = {
  show(html, ev) { tipEl.innerHTML = html; tipEl.classList.add('show'); tip.move(ev); },
  move(ev) {
    if (!ev) return;
    const pad = 14, r = tipEl.getBoundingClientRect();
    let x = ev.clientX + pad, y = ev.clientY + pad;
    if (x + r.width > innerWidth - 8) x = ev.clientX - r.width - pad;
    if (y + r.height > innerHeight - 8) y = ev.clientY - r.height - pad;
    tipEl.style.left = Math.max(8, x) + 'px';
    tipEl.style.top = Math.max(8, y) + 'px';
  },
  hide() { tipEl.classList.remove('show'); },
};
function bindTip(el, htmlFn) {
  el.addEventListener('mouseenter', ev => tip.show(htmlFn(), ev));
  el.addEventListener('mousemove', ev => tip.move(ev));
  el.addEventListener('mouseleave', () => tip.hide());
}
function ttRow(color, label, value) {
  return `<div class="tt-row"><span>${color ? `<i style="background:${color}"></i>` : ''}${esc(label)}</span><b>${esc(value)}</b></div>`;
}

/* ================================================================ Modal & Toast */
const modal = $('#modal');
/* fields: HTML mit Eingabefeldern (name="…") – dann liefert der Dialog {name: wert} bzw. null. */
function openModal({ title, text = '', value = null, fields = null, okLabel = 'OK', danger = false }) {
  $('#modal-title').textContent = title;
  $('#modal-text').textContent = text;
  $('#modal-text').style.display = text ? '' : 'none';
  const input = $('#modal-input');
  input.style.display = value === null ? 'none' : '';
  input.value = value || '';
  const box = $('#modal-fields');
  box.innerHTML = fields || '';
  box.style.display = fields ? '' : 'none';
  const ok = $('#modal-ok');
  ok.textContent = okLabel;
  ok.className = 'btn ' + (danger ? 'danger' : 'primary');
  modal.returnValue = '';
  return new Promise(resolve => {
    const onKey = ev => { if (ev.key === 'Enter' && ev.target.tagName !== 'BUTTON') { ev.preventDefault(); modal.close('ok'); } };
    input.addEventListener('keydown', onKey);
    box.addEventListener('keydown', onKey);
    modal.addEventListener('close', () => {
      input.removeEventListener('keydown', onKey);
      box.removeEventListener('keydown', onKey);
      const okd = modal.returnValue === 'ok';
      if (fields) resolve(okd ? Object.fromEntries($$('[name]', box).map(el => [el.name, el.value])) : null);
      else resolve(value === null ? okd : (okd ? input.value.trim() : null));
    }, { once: true });
    modal.showModal();
    const first = fields && $('[name]', box);
    if (first) first.focus();
    else if (value !== null) { input.focus(); input.select(); } else ok.focus();
  });
}
let toastTimer = null;
function toast(msg, error = false) {
  const t = $('#toast');
  t.textContent = msg;
  t.classList.toggle('error', error);
  t.classList.add('show');
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => t.classList.remove('show'), 3200);
}
async function act(fn, okMsg) {
  try { const r = await fn(); if (okMsg) toast(okMsg); return r; }
  catch (e) { toast(e.message || String(e), true); return undefined; }
}

/* ================================================================ Diagramme */
function niceStep(maxHours, targetTicks = 4) {
  const steps = [0.25, 0.5, 1, 2, 3, 4, 5, 10, 15, 20, 25, 50, 100, 150, 200, 250, 500, 1000, 2000, 5000];
  for (const s of steps) if (maxHours / s <= targetTicks) return s;
  return Math.ceil(maxHours / targetTicks);
}
function hourLabel(h) {
  if (h === 0) return '0';
  if (h < 1) return `${Math.round(h * 60)} Min`;
  return `${nf0.format(h)} Std`;
}
/** Balken mit abgerundetem Datenende (oben, 4 px) und gerader Grundlinie. */
function barPath(x, y, w, h) { return `M${x},${y + h}V${y}H${x + w}V${y + h}Z`; }
/** Gemeinsames Gerüst für Säulendiagramme: Raster + Achse. Gibt Skalen zurück. */
function frame(width, height, maxSec, m) {
  const maxH = Math.max(maxSec / 3600, 0.5);
  const step = niceStep(maxH);
  const top = Math.ceil(maxH / step) * step;
  const pw = width - m.l - m.r, ph = height - m.t - m.b;
  const y = sec => m.t + ph - (sec / 3600) / top * ph;
  let grid = '';
  for (let v = 0; v <= top + 1e-9; v += step) {
    const yy = Math.round(y(v * 3600)) + 0.5;
    grid += `<line class="${v === 0 ? 'baseline' : 'gridline'}" x1="${m.l}" x2="${width - m.r}" y1="${yy}" y2="${yy}"/>` +
      `<text class="axis" x="${m.l - 8}" y="${yy + 4}" text-anchor="end">${hourLabel(v)}</text>`;
  }
  return { pw, ph, y, grid };
}

function stackedChart(el, hist) {
  const width = Math.max(320, el.clientWidth), height = 270;
  const m = { l: 56, r: 6, t: 10, b: 28 };
  const n = hist.buckets.length;
  const totals = hist.buckets.map(b => b.values.reduce((a, v) => a + v, 0));
  const { pw, y, grid } = frame(width, height, Math.max(...totals, 0), m);
  const band = pw / n;
  const bw = Math.max(2, Math.min(band * 0.62, 30));
  const base = y(0);
  let bars = '', hits = '', labels = '';
  hist.buckets.forEach((b, i) => {
    const x = m.l + i * band + (band - bw) / 2;
    let cur = base;
    const segs = b.values.map((v, si) => ({ v, si })).filter(s => s.v > 0);
    segs.forEach((s, k) => {
      const h = base - y(s.v);
      const isTop = k === segs.length - 1;
      const gap = isTop ? 0 : Math.min(2, h / 2);
      const top = cur - h;
      const color = seriesColor(hist.series[s.si].slot);
      bars += isTop
        ? `<path d="${barPath(x, top, bw, h)}" style="fill:${color}"/>`
        : `<rect x="${x}" y="${top + gap}" width="${bw}" height="${Math.max(0, h - gap)}" style="fill:${color}"/>`;
      cur = top;
    });
    hits += `<rect class="hit" data-i="${i}" x="${m.l + i * band}" y="${m.t}" width="${band}" height="${base - m.t}"/>`;
  });
  // Beschriftung der x-Achse
  const d0 = hist.buckets.map(b => parseDay(b.start));
  const maxLabels = Math.max(2, Math.floor(pw / 70));
  if (hist.unit === 'week') {
    let lastX = -999;
    d0.forEach((d, i) => {
      const end = new Date(d); end.setDate(d.getDate() + 6);
      if (end.getMonth() !== d.getMonth() || d.getDate() === 1 || i === 0) {
        const md = end.getMonth() !== d.getMonth() ? end : d;
        const x = m.l + i * band + band / 2;
        if (x - lastX < 42) return;
        lastX = x;
        labels += `<text class="axis" x="${x}" y="${height - 8}" text-anchor="middle">${MON[md.getMonth()]}</text>`;
      }
    });
  } else {
    const step = Math.ceil(n / maxLabels);
    d0.forEach((d, i) => {
      if ((n - 1 - i) % step !== 0) return;
      const x = m.l + i * band + band / 2;
      let t;
      if (hist.unit === 'month') t = `${MON[d.getMonth()]} ${String(d.getFullYear()).slice(2)}`;
      else if (n <= 7) t = `${WD[d.getDay()]} ${pad(d.getDate())}.${pad(d.getMonth() + 1)}.`;
      else t = `${pad(d.getDate())}.${pad(d.getMonth() + 1)}.`;
      labels += `<text class="axis" x="${x}" y="${height - 8}" text-anchor="middle">${t}</text>`;
    });
  }
  el.innerHTML = `<svg width="${width}" height="${height}" role="img" aria-label="Spielzeit-Verlauf">${grid}${bars}${labels}${hits}</svg>`;
  $$('.hit', el).forEach(r => bindTip(r, () => {
    const i = +r.dataset.i, b = hist.buckets[i], d = d0[i];
    let title;
    if (hist.unit === 'day') title = fmtDay(d, true);
    else if (hist.unit === 'week') { const e = new Date(d); e.setDate(d.getDate() + 6); title = `${pad(d.getDate())}.${pad(d.getMonth() + 1)}. – ${pad(e.getDate())}.${pad(e.getMonth() + 1)}.${e.getFullYear()}`; }
    else title = `${MON_LONG[d.getMonth()]} ${d.getFullYear()}`;
    const rows = hist.series.map((s, si) => ({ s, v: b.values[si] })).filter(x => x.v > 0).reverse();
    if (!rows.length) return `<div class="tt-title">${esc(title)}</div><div class="muted">Nicht gespielt</div>`;
    return `<div class="tt-title">${esc(title)}</div>` +
      rows.map(x => ttRow(seriesColor(x.s.slot), x.s.name, fmtDur(x.v))).join('') +
      (rows.length > 1 ? `<div class="tt-total">${ttRow(null, 'Gesamt', fmtDur(totals[i]))}</div>` : '');
  }));
}

function simpleBars(el, values, opts) {
  const width = Math.max(260, el.clientWidth), height = opts.height || 220;
  const m = { l: 56, r: 6, t: 10, b: 28 };
  const n = values.length;
  const { pw, y, grid } = frame(width, height, Math.max(...values, 0), m);
  const band = pw / n, bw = Math.max(2, Math.min(band * 0.62, opts.maxBar || 26));
  const base = y(0);
  let bars = '', hits = '', labels = '';
  values.forEach((v, i) => {
    const x = m.l + i * band + (band - bw) / 2;
    if (v > 0) bars += `<path d="${barPath(x, y(v), bw, base - y(v))}" style="fill:${opts.color}"/>`;
    hits += `<rect class="hit" data-i="${i}" x="${m.l + i * band}" y="${m.t}" width="${band}" height="${base - m.t}"/>`;
    const lab = opts.label(i);
    if (lab) labels += `<text class="axis" x="${m.l + i * band + band / 2}" y="${height - 8}" text-anchor="middle">${lab}</text>`;
  });
  el.innerHTML = `<svg width="${width}" height="${height}" role="img" aria-label="${esc(opts.aria)}">${grid}${bars}${labels}${hits}</svg>`;
  $$('.hit', el).forEach(r => bindTip(r, () => opts.tooltip(+r.dataset.i)));
}

function heatLevel(sec) {
  if (sec <= 0) return 0;
  if (sec < 1800) return 1;
  if (sec < 5400) return 2;
  if (sec < 10800) return 3;
  if (sec < 18000) return 4;
  return 5;
}
function heatmap(el, heat, todayIso) {
  const width = Math.max(320, el.clientWidth);
  const cols = Math.ceil(heat.days.length / 7);
  const left = 28, topPad = 20, gap = 3;
  const cell = Math.max(7, Math.min(17, Math.floor((width - left) / cols) - gap));
  const height = topPad + 7 * (cell + gap);
  const start = parseDay(heat.start);
  let cells = '', months = '', lastMonth = -1, lastX = -99;
  heat.days.forEach((sec, i) => {
    const c = Math.floor(i / 7), r = i % 7;
    const d = new Date(start); d.setDate(start.getDate() + i);
    const x = left + c * (cell + gap), yy = topPad + r * (cell + gap);
    cells += `<rect class="hc" data-i="${i}" x="${x}" y="${yy}" width="${cell}" height="${cell}" rx="1" style="fill:var(--h${heatLevel(sec)})"/>`;
    if (r === 0 && d.getMonth() !== lastMonth) {
      // Monatslabel an der ersten Woche, die (überwiegend) im neuen Monat liegt
      if (x - lastX > 30 && (i > 0 || d.getDate() <= 7)) {
        months += `<text class="axis" x="${x}" y="12">${MON[d.getMonth()]}</text>`;
        lastX = x;
      }
      lastMonth = d.getMonth();
    }
  });
  const wd = ['Mo', '', 'Mi', '', 'Fr', '', ''].map((t, r) => t ? `<text class="axis" x="0" y="${topPad + r * (cell + gap) + cell - 1}">${t}</text>` : '').join('');
  const svgW = left + cols * (cell + gap);
  el.innerHTML = `<svg width="${svgW}" height="${height}" role="img" aria-label="Aktivitäts-Kalender">${months}${wd}${cells}</svg>`;
  $$('.hc', el).forEach(r => bindTip(r, () => {
    const i = +r.dataset.i, d = new Date(start); d.setDate(start.getDate() + i);
    const sec = heat.days[i];
    return `<div class="tt-title">${esc(fmtDay(d, true))}</div><div>${sec > 0 ? esc(fmtDur(sec)) : '<span class="muted">Nicht gespielt</span>'}</div>`;
  }));
}

/* ================================================================ Status & Seitenleiste */
async function refreshStatus() {
  if (state.denied) return;
  try {
    const s = await api('status');
    state.serverOffset = s.now - Date.now() / 1000;
    state.status = s;
    const el = $('#sidebar-status');
    el.className = 'sidebar-status ' + (s.demo ? 'demo' : !s.tracking ? 'off' : s.paused ? 'paused' : 'on');
    $('.label', el).textContent = s.demo ? 'Demo-Modus' : !s.tracking ? 'Erkennung aus' : s.paused ? 'Tracking pausiert' : 'Tracking aktiv';
    el.title = s.tracker_note || '';
    renderCopyBanner(s.copy);
    const upd = $('#sidebar-update');
    upd.hidden = !s.update;
    if (s.update) upd.textContent = /^\d/.test(s.update.latest) ? `Update auf ${s.update.latest} verfügbar` : `Update verfügbar: ${s.update.latest}`;
    applyTheme(s.theme);
    const nowCard = $('#now-card');
    if (nowCard) renderNowCard(nowCard);
  } catch (e) {
    const el = $('#sidebar-status');
    el.className = 'sidebar-status off';
    $('.label', el).textContent = state.denied ? 'Kein Zugriff' : 'Keine Verbindung';
  }
}
function applyTheme(theme) {
  const t = params.get('theme') || theme || 'dark';
  if (document.documentElement.dataset.theme !== t) {
    document.documentElement.dataset.theme = t;
    if (state.redraw) state.redraw();
  }
}
function tickTimers() {
  for (const el of $$('[data-since]')) {
    const text = fmtClock(nowSec() - Number(el.dataset.since));
    if (el.textContent !== text) el.textContent = text;
  }
}

/* ================================================================ Router */
const routes = {
  uebersicht: renderOverview,
  spiele: arg => (arg ? renderGame(arg) : renderGames()),
  verlauf: renderHistory,
  einstellungen: renderSettings,
  jahr: renderYear,
  vergleich: renderCompare,
};
async function route() {
  const [page, arg] = (location.hash.replace(/^#\/?/, '') || 'uebersicht').split('/');
  const fn = routes[page] || routes.uebersicht;
  state.redraw = null;
  clearInterval(state.pageTimer);
  state.pageTimer = null;
  tip.hide();
  const navPage = { jahr: 'verlauf', vergleich: 'verlauf' }[page] || (routes[page] ? page : 'uebersicht');
  for (const a of $$('.nav a')) a.classList.toggle('active', a.dataset.route === navPage);
  const key = location.hash;
  state.route = key;
  if (state.denied) return;
  try {
    await fn(arg);
  } catch (e) {
    if (state.route === key && !state.denied) main.innerHTML = `<div class="page"><div class="card empty">Konnte nicht geladen werden: ${esc(e.message)}</div></div>`;
  }
}
function isCurrent(key) { return state.route === key; }

/* ================================================================ Übersicht */
function renderNowCard(el) {
  const s = state.status;
  if (!s) return;
  const run = s.running && s.running[0];
  const art = g => (g ? `:${g.icon || ''}:${g.cover || ''}` : '');  // neues Symbol/Bild -> Karte neu zeichnen
  const key = run ? `run:${run.session_id}:${run.name}${art(run)}`
    : `last:${s.last ? s.last.id + ':' + s.last.end + ':' + s.last.name + art(s.last) : 'none'}`;
  if (el.dataset.key === key) return;  // nichts geändert -> Bilder nicht neu laden
  el.dataset.key = key;
  if (run) {
    const more = s.running.length > 1 ? `<div class="now-more">außerdem: ${s.running.slice(1).map(r => esc(r.name)).join(', ')}</div>` : '';
    el.innerHTML = `${bgHtml(run)}<div class="now-inner">${coverHtml(run)}<div class="now-text">
      <div class="now-label"><span class="live"></span>Jetzt im Spiel</div>
      <a class="now-name" href="#/spiele/${run.id}">${esc(run.name)}</a>
      <div class="now-timer" role="timer" aria-label="Spielzeit dieser Sitzung" data-since="${run.start}">${fmtClock(nowSec() - run.start)}</div>
      <div class="now-sub">gestartet um ${fmtTime(run.start)} Uhr</div>${more}</div></div>`;
  } else if (s.last) {
    const l = s.last;
    el.innerHTML = `${bgHtml(l)}<div class="now-inner">${coverHtml(l)}<div class="now-text">
      <div class="now-label">Zuletzt gespielt</div>
      <a class="now-name" href="#/spiele/${l.id}">${esc(l.name)}</a>
      <div class="now-sub">${esc(relDay(l.end))}, ${fmtTime(l.start)}–${fmtTime(l.end)} Uhr, ${esc(fmtDur(l.end - l.start))}</div>
      <div class="now-sub">${s.paused ? 'Tracking ist pausiert.' : 'Starte ein Spiel – es wird automatisch erkannt.'}</div></div></div>`;
  } else {
    el.innerHTML = `<div class="now-inner"><div class="now-text">
      <div class="now-label">Noch keine Spielzeit</div>
      <div class="now-name">Starte ein Spiel!</div>
      <div class="now-sub">NovaTally läuft im Hintergrund und erkennt Spiele aus Steam, Epic, GOG, Ubisoft, Xbox und mehr automatisch.</div></div></div>`;
  }
  wireCovers(el);
}

const RANGES = [['7', '7 T'], ['30', '30 T'], ['90', '90 T'], ['365', '1 J'], ['all', 'Gesamt']];

async function renderOverview() {
  const key = location.hash;
  const month = new Date(nowSec() * 1000).getMonth();  // Jahresrückblick nur im Dezember/Januar abfragen – ob er fällig ist, sagt der Server
  const [o, weekly, yearly, goals] = await Promise.all([api('overview?range=' + state.range), api('weekly').catch(() => null),
    month === 11 || month === 0 ? api('yearly').catch(() => null) : null, api('goals').catch(() => null),
    state.status ? null : refreshStatus()]);
  if (!isCurrent(key)) return;
  const s = state.status || {};
  const today = new Date();
  const longest = o.longest_session;
  main.innerHTML = `<div class="page">
    <div class="page-head"><div><h1>Übersicht</h1><div class="sub">${esc(fmtDay(today, true))}</div></div>
      <a class="btn small ghost" href="#/jahr" id="open-yearly">Jahresrückblick</a></div>
    ${s.tracker_note ? `<div class="banner">${esc(s.tracker_note)}</div>` : ''}
    ${yearly && yearly.due ? yearlyTeaserHtml(yearly) : ''}
    ${weekly && weekly.due ? weeklyHtml(weekly) : ''}
    <div class="hero">
      <div class="card now-card" id="now-card"></div>
      <div class="kpis">
        <div class="card kpi"><div class="label">Heute</div><div class="value">${kpiHtml(o.kpis.today)}</div></div>
        <div class="card kpi"><div class="label">Diese Woche</div><div class="value">${kpiHtml(o.kpis.week)}</div></div>
        <div class="card kpi"><div class="label">Dieser Monat</div><div class="value">${kpiHtml(o.kpis.month)}</div></div>
        <div class="card kpi"><div class="label">Gesamt</div><div class="value">${kpiHtml(o.kpis.total)}</div></div>
      </div>
    </div>
    ${goals && goals.active ? goalsCardHtml(goals) : ''}
    <div class="facts">
      <div class="card fact"><div class="label">Aktuelle Serie</div><div class="value">${o.streak.current} ${o.streak.current === 1 ? 'Tag' : 'Tage'}</div><div class="hint">am Stück gespielt</div></div>
      <div class="card fact"><div class="label">Längste Serie</div><div class="value">${o.streak.longest} ${o.streak.longest === 1 ? 'Tag' : 'Tage'}</div><div class="hint">Rekord</div></div>
      <div class="card fact"><div class="label">Längste Sitzung</div><div class="value">${longest ? esc(fmtDur(longest.seconds)) : '–'}</div><div class="hint">${longest ? esc(longest.game.name) + ', ' + esc(fmtDate(longest.start)) : '&nbsp;'}</div></div>
      <div class="card fact"><div class="label">Spiele</div><div class="value">${nf0.format(o.games)}</div><div class="hint">mit Spielzeit</div></div>
      <div class="card fact"><div class="label">Sitzungen</div><div class="value">${nf0.format(o.sessions)}</div><div class="hint">insgesamt</div></div>
    </div>
    <div class="toolbar">
      <div class="seg" id="range">${RANGES.map(([v, l]) => `<button data-v="${v}" class="${String(o.range) === v ? 'active' : ''}">${l}</button>`).join('')}</div>
      <div class="meta">${esc(fmtDur(o.range_total))} im Zeitraum, an ${o.active_days} von ${o.range_days} Tagen gespielt, im Schnitt ${esc(fmtDur(o.range_total / Math.max(1, o.range_days)))} pro Tag</div>
    </div>
    <div class="card">
      <div class="card-head"><h2>Spielzeit-Verlauf</h2><div class="meta">${{ day: 'pro Tag', week: 'pro Woche', month: 'pro Monat' }[o.history.unit]}</div></div>
      <div class="chart" id="chart-history"></div>
      <div class="legend">${o.history.series.map(x => `<span><i style="background:${seriesColor(x.slot)}"></i>${esc(x.name)}</span>`).join('')}</div>
    </div>
    <div class="grid-2">
      <div class="card"><div class="card-head"><h2>Top-Spiele</h2><div class="meta">im Zeitraum</div></div><div class="top-list" id="top-list"></div></div>
      <div class="card"><div class="card-head"><h2>Wann spielst du?</h2><div class="meta">nach Uhrzeit, im Zeitraum</div></div><div class="chart" id="chart-hours"></div></div>
    </div>
    <div class="card">
      <div class="card-head"><h2>Aktivität</h2>
        <div class="heat-legend"><span class="l">weniger</span>${[0, 1, 2, 3, 4, 5].map(l => `<i style="background:var(--h${l})"></i>`).join('')}<span class="l">mehr</span></div></div>
      <div class="chart" id="chart-heat"></div>
    </div>
  </div>`;

  renderNowCard($('#now-card'));
  if (weekly && weekly.due) wireWeekly(weekly);
  if (yearly && yearly.due) wireYearlyTeaser(yearly);
  wireCovers($('#goals-card') || main);
  // Top-Spiele
  const top = $('#top-list');
  const maxTop = Math.max(1, ...o.top.map(g => g.seconds));
  top.innerHTML = o.top.length ? o.top.map((g, i) => `<a class="top-row" href="#/spiele/${g.id}" data-i="${i}">
      ${coverHtml(g, 'thumb')}
      <div style="min-width:0"><div class="name">${esc(g.name)}</div><div class="bar" style="width:${(g.seconds / maxTop * 100).toFixed(1)}%;background:${seriesColor(g.slot)}"></div></div>
      <div class="val">${esc(fmtDur(g.seconds))}</div></a>`).join('')
    : '<div class="empty">In diesem Zeitraum wurde nicht gespielt.</div>';
  wireCovers(top);
  $$('.top-row', top).forEach(row => bindTip(row, () => {
    const g = o.top[+row.dataset.i];
    return `<div class="tt-title">${esc(g.name)}</div>${ttRow(seriesColor(g.slot), 'Spielzeit', fmtDur(g.seconds))}` +
      ttRow(null, 'Anteil', nf0.format(g.seconds / Math.max(1, o.range_total) * 100) + ' %');
  }));

  $$('#range button').forEach(b => b.addEventListener('click', () => {
    state.range = b.dataset.v; save('range', state.range); renderOverview();
  }));

  state.redraw = () => {
    if (!$('#chart-history')) return;
    stackedChart($('#chart-history'), o.history);
    simpleBars($('#chart-hours'), o.hours, {
      color: 'var(--s1)', aria: 'Spielzeit nach Uhrzeit', height: Math.max(220, top.clientHeight - 4),
      label: i => (i % 3 === 0 ? String(i) : ''),
      tooltip: i => `<div class="tt-title">${i}–${i + 1} Uhr</div><div>${esc(fmtDur(o.hours[i]))}</div>`,
    });
    heatmap($('#chart-heat'), o.heatmap, o.today);
  };
  state.redraw();
  clearInterval(state.pageTimer);
  state.pageTimer = setInterval(() => { if (isCurrent(key) && !document.hidden) renderOverview(); }, 60000);
}

/* Wochenrückblick: einmal pro Woche oben in der Übersicht, bis er weggeklickt wird */
function weeklyHtml(w) {
  const from = parseDay(w.week), to = parseDay(w.end);
  const range = `${fmtDay(from)} – ${fmtDay(to, true)}`;
  const diff = w.total - w.previous;
  let cmp;
  if (!w.previous) cmp = 'In der Woche davor hast du nicht gespielt.';
  else if (Math.abs(diff) < 60) cmp = `Genauso viel wie in der Woche davor (${esc(fmtDur(w.previous))}).`;
  else cmp = `<span class="${diff > 0 ? 'up' : 'down'}">${diff > 0 ? '▲' : '▼'} ${esc(fmtDur(Math.abs(diff)))} ${diff > 0 ? 'mehr' : 'weniger'}</span> als in der Woche davor (${esc(fmtDur(w.previous))}).`;
  const maxDay = Math.max(1, ...w.days);
  const days = w.days.map((sec, i) => `<div class="wday" data-i="${i}"><div class="wbar"><i style="height:${(sec / maxDay * 100).toFixed(1)}%"></i></div><span>${WD[(i + 1) % 7]}</span></div>`).join('');
  const top = w.top.map((g, i) => `<a class="top-row" href="#/spiele/${g.id}"><b class="rank">${i + 1}</b>${coverHtml(g, 'thumb')}
      <div style="min-width:0"><div class="name">${esc(g.name)}</div></div><div class="val">${esc(fmtDur(g.seconds))}</div></a>`).join('');
  return `<div class="card weekly" id="weekly">
    <button class="icon-btn weekly-close" id="weekly-close" title="Rückblick schließen" aria-label="Rückblick schließen"><svg viewBox="0 0 24 24"><path d="M6 6l12 12M18 6L6 18"/></svg></button>
    <div class="weekly-sum">
      <div class="weekly-label">Dein Wochenrückblick</div>
      <div class="sub">${esc(range)}</div>
      <div class="weekly-total">${kpiHtml(w.total)}</div>
      <div class="weekly-cmp">${cmp}</div>
      <div class="sub">an ${w.active_days} von 7 Tagen gespielt, ${w.games} ${w.games === 1 ? 'Spiel' : 'Spiele'}</div>
    </div>
    <div class="weekly-days" aria-label="Spielzeit pro Tag">${days}</div>
    <div class="weekly-top"><div class="weekly-label">Top ${w.top.length}</div><div class="top-list">${top}</div></div>
  </div>`;
}
function wireWeekly(w) {
  const card = $('#weekly');
  if (!card) return;
  wireCovers(card);
  $$('.wday', card).forEach(el => bindTip(el, () => {
    const i = +el.dataset.i, d = parseDay(w.week); d.setDate(d.getDate() + i);
    return `<div class="tt-title">${esc(fmtDay(d, true))}</div><div>${w.days[i] > 0 ? esc(fmtDur(w.days[i])) : '<span class="muted">Nicht gespielt</span>'}</div>`;
  }));
  $('#weekly-close').addEventListener('click', async () => {
    tip.hide();
    card.remove();
    await act(() => api('weekly/seen', { week: w.week }));
  });
}

/* ================================================================ Ziele und Limits */
/* Woche Mo–So. Limit: grün unter 80 %, gelb ab 80 %, rot darüber. Ziel: Haken, sobald erreicht. */
const CHECK = '<svg viewBox="0 0 24 24" class="goal-check" aria-label="Ziel erreicht"><path d="M5 12.5l4.5 4.5L19 7.5"/></svg>';
function goalBar(seconds, target, cls, done) {
  const pct = Math.min(100, seconds / Math.max(1, target) * 100);
  return `<div class="goal-bar ${cls}"><i style="width:${pct.toFixed(1)}%"></i></div>
    <div class="goal-val">${esc(fmtDur(seconds))} <span class="muted">von ${esc(fmtDur(target))}</span>${done ? ' ' + CHECK : ''}</div>`;
}
function limitHtml(seconds, limit, level) { return goalBar(seconds, limit, 'lvl-' + level, false); }
function targetHtml(seconds, goal, done) { return goalBar(seconds, goal, done ? 'goal done' : 'goal', done); }
function goalsCardHtml(w) {
  const rows = [];
  if (w.total.limit) rows.push(`<div class="goal-row"><div class="goal-name"><b>Alle Spiele</b><span class="goal-kind">Limit</span></div>${limitHtml(w.total.seconds, w.total.limit, w.total.level)}</div>`);
  for (const g of w.games) {
    const name = `<a href="#/spiele/${g.id}" class="goal-game">${coverHtml(g, 'mini')}<span>${esc(g.name)}</span></a>`;
    if (g.limit) rows.push(`<div class="goal-row"><div class="goal-name">${name}<span class="goal-kind">Limit</span></div>${limitHtml(g.seconds, g.limit, g.level)}</div>`);
    if (g.goal) rows.push(`<div class="goal-row"><div class="goal-name">${name}<span class="goal-kind">Ziel</span></div>${targetHtml(g.seconds, g.goal, g.goal_done)}</div>`);
  }
  return `<div class="card" id="goals-card"><div class="card-head"><h2>Ziele und Limits</h2>
    <div class="meta">diese Woche, ${esc(fmtDay(parseDay(w.week)))} – ${esc(fmtDay(parseDay(w.end)))} <a href="#/einstellungen" class="link">Ziele ändern</a></div></div>
    <div class="goal-list">${rows.join('')}</div></div>`;
}
/** „2,5“ oder „2.5“ Stunden → Sekunden (auf Minuten gerundet); leer → 0 (aus); ungültig → NaN. */
function parseHours(v) {
  const t = String(v || '').trim().replace(',', '.');
  if (!t) return 0;
  if (!/^\d+(\.\d+)?$/.test(t)) return NaN;
  return Math.round(parseFloat(t) * 60) * 60;
}
/** Sekunden → Stunden fürs Eingabefeld, so genau, dass parseHours wieder dieselbe Minute ergibt (75 min → „1,25“). */
function hoursValue(sec) { return sec ? String(Math.round(sec / 3600 * 10000) / 10000).replace('.', ',') : ''; }

/* ================================================================ Jahresrückblick */
/* Im Dezember (und im Januar fürs Vorjahr) einmal als Hinweis oben in der Übersicht; jederzeit unter #/jahr. */
function yearlyTeaserHtml(y) {
  const best = y.top[0];
  return `<div class="card yearly-teaser" id="yearly-teaser">
    <div class="yt-text">
      <div class="yt-title">Dein Spielejahr ${y.year} ist da</div>
      <div class="sub">${esc(fmtDur(y.total))} in ${y.games} ${y.games === 1 ? 'Spiel' : 'Spielen'}${best ? ', am meisten ' + esc(best.name) : ''}</div></div>
    <a class="btn primary" href="#/jahr/${y.year}" id="yearly-open">Ansehen</a>
    <button class="icon-btn" id="yearly-close" title="Hinweis schließen" aria-label="Hinweis schließen"><svg viewBox="0 0 24 24"><path d="M6 6l12 12M18 6L6 18"/></svg></button>
  </div>`;
}
function wireYearlyTeaser(y) {
  const card = $('#yearly-teaser');
  if (!card) return;
  $('#yearly-close').addEventListener('click', async () => {
    card.remove();
    await act(() => api('yearly/seen', { year: y.year }));
  });
}

function pctChange(now, before) {
  if (!before) return null;
  return Math.round((now - before) / before * 100);
}
function yearCompareHtml(y) {
  if (y.previous == null) return `Für ${y.year - 1} gibt es keine Spielzeit zum Vergleich.`;
  const p = pctChange(y.total, y.previous);
  if (Math.abs(p) < 1) return `Genauso viel wie ${y.year - 1} (${esc(fmtDur(y.previous))}).`;
  return `<span class="${p > 0 ? 'up' : 'down'}">${p > 0 ? '▲' : '▼'} ${nf0.format(Math.abs(p))} %</span> ${p > 0 ? 'mehr' : 'weniger'} als ${y.year - 1} (${esc(fmtDur(y.previous))}).`;
}

async function renderYear(arg) {
  const key = location.hash;
  const y = await api('yearly' + (arg ? '?year=' + encodeURIComponent(arg) : ''));
  if (!isCurrent(key)) return;
  state.yearly = y;
  if (y.due) api('yearly/seen', { year: y.year }).catch(() => null);  // angesehen: der Hinweis verschwindet
  const years = y.years.includes(y.year) ? y.years : y.years.concat([y.year]).sort();
  const today = new Date(nowSec() * 1000), thisYear = today.getFullYear();
  const daysSoFar = y.year === thisYear ? Math.round((new Date(thisYear, today.getMonth(), today.getDate()) - new Date(thisYear, 0, 1)) / 86400000) + 1 : y.days;
  const span = y.year === thisYear ? `1. Januar bis heute` : `1. Januar – 31. Dezember ${y.year}`;
  const ls = y.longest_session;
  const bestMonth = y.best_month != null ? y.months[y.best_month] : null;
  const maxTop = Math.max(1, ...y.top.map(g => g.seconds));
  main.innerHTML = `<div class="page" id="yearly">
    <div class="page-head"><div><h1>Dein Spielejahr ${y.year}</h1><div class="sub">${esc(span)}</div></div>
      <div class="games-tools">
        ${years.length > 1 ? `<div class="seg" id="year-pick">${years.map(v => `<button data-v="${v}" class="${v === y.year ? 'active' : ''}">${v}</button>`).join('')}</div>` : ''}
        <button class="btn" id="year-save" ${y.total ? '' : 'disabled'}>Als Bild speichern</button>
      </div></div>
    ${y.total ? `
    <div class="card year-hero">
      <div><div class="weekly-label">Gesamtzeit</div>
        <div class="year-total">${kpiHtml(y.total)}</div>
        <div class="weekly-cmp">${yearCompareHtml(y)}</div></div>
      <div class="year-kpis">
        <div><div class="label">Spieltage</div><div class="value">${nf0.format(y.active_days)}</div><div class="hint">von ${y.year === thisYear ? 'bisher ' : ''}${daysSoFar} Tagen</div></div>
        <div><div class="label">Spiele</div><div class="value">${nf0.format(y.games)}</div><div class="hint">${y.discovered.length} neu entdeckt</div></div>
        <div><div class="label">Sitzungen</div><div class="value">${nf0.format(y.sessions)}</div><div class="hint">im Schnitt ${esc(fmtDur(y.total / Math.max(1, y.sessions)))}</div></div>
      </div>
    </div>
    <div class="facts">
      <div class="card fact"><div class="label">Längste Sitzung</div><div class="value">${ls ? esc(fmtDur(ls.seconds)) : '–'}</div><div class="hint">${ls ? esc(ls.game.name) + ', ' + esc(fmtDate(ls.start, true)) : '&nbsp;'}</div></div>
      <div class="card fact"><div class="label">Längste Serie</div><div class="value">${y.longest_streak} ${y.longest_streak === 1 ? 'Tag' : 'Tage'}</div><div class="hint">am Stück gespielt</div></div>
      <div class="card fact"><div class="label">Aktivster Monat</div><div class="value">${bestMonth ? MON_LONG[y.best_month] : '–'}</div><div class="hint">${bestMonth ? esc(fmtDur(bestMonth.seconds)) : '&nbsp;'}</div></div>
      <div class="card fact"><div class="label">Aktivster Wochentag</div><div class="value">${y.best_weekday != null ? WD_LONG[y.best_weekday] : '–'}</div><div class="hint">${y.best_weekday != null ? esc(fmtDur(y.weekdays[y.best_weekday])) + ' insgesamt' : '&nbsp;'}</div></div>
    </div>
    <div class="grid-2">
      <div class="card"><div class="card-head"><h2>Top ${y.top.length}</h2><div class="meta">meistgespielt ${y.year}</div></div>
        <div class="top-list" id="year-top">${y.top.map((g, i) => `<a class="top-row year-row" href="#/spiele/${g.id}"><b class="rank">${i + 1}</b>${coverHtml(g, 'thumb')}
          <div style="min-width:0"><div class="name">${esc(g.name)}</div><div class="bar" style="width:${(g.seconds / maxTop * 100).toFixed(1)}%;background:${seriesColor(g.slot)}"></div></div>
          <div class="val">${esc(fmtDur(g.seconds))}</div></a>`).join('')}</div></div>
      <div class="card"><div class="card-head"><h2>Monat für Monat</h2><div class="meta">Farbe: meistgespieltes Spiel</div></div>
        <div class="chart" id="chart-year"></div></div>
    </div>
    <div class="card"><div class="card-head"><h2>Neu entdeckt</h2><div class="meta">${y.discovered.length} ${y.discovered.length === 1 ? 'Spiel' : 'Spiele'} zum ersten Mal gespielt</div></div>
      ${y.discovered.length ? `<div class="year-new">${y.discovered.map(g => `<a class="year-new-item" href="#/spiele/${g.id}">${coverHtml(g, 'thumb')}<div style="min-width:0"><div class="name">${esc(g.name)}</div><div class="d">ab ${esc(fmtDateShort(g.first))}, ${esc(fmtDur(g.seconds))}</div></div></a>`).join('')}</div>`
        : '<div class="empty">Keine neuen Spiele in diesem Jahr.</div>'}
    </div>` : `<div class="card empty">${y.year} hast du (noch) nicht gespielt.</div>`}
  </div>`;
  wireCovers(main);
  $$('#year-pick button').forEach(b => b.addEventListener('click', () => { location.hash = '#/jahr/' + b.dataset.v; }));
  $('#year-save').addEventListener('click', () => act(async () => downloadBlob(await yearPosterBlob(y), `novatally-spielejahr-${y.year}.png`), 'Bild wird gespeichert'));
  state.redraw = () => {
    const el = $('#chart-year');
    if (el) monthTopChart(el, y.months);
  };
  state.redraw();
}

/** Säulen je Monat in der Farbe des meistgespielten Spiels. */
function monthTopChart(el, months) {
  const width = Math.max(260, el.clientWidth), height = 250;
  const m = { l: 56, r: 6, t: 10, b: 28 };
  const { pw, y, grid } = frame(width, height, Math.max(...months.map(x => x.seconds), 0), m);
  const band = pw / 12, bw = Math.max(2, Math.min(band * 0.62, 30)), base = y(0);
  let bars = '', hits = '', labels = '';
  months.forEach((mo, i) => {
    const x = m.l + i * band + (band - bw) / 2;
    if (mo.seconds > 0) bars += `<path d="${barPath(x, y(mo.seconds), bw, base - y(mo.seconds))}" style="fill:${seriesColor(mo.top && mo.top.slot)}"/>`;
    hits += `<rect class="hit" data-i="${i}" x="${m.l + i * band}" y="${m.t}" width="${band}" height="${base - m.t}"/>`;
    labels += `<text class="axis" x="${m.l + i * band + band / 2}" y="${height - 8}" text-anchor="middle">${MON[i].slice(0, band < 30 ? 1 : 3)}</text>`;
  });
  el.innerHTML = `<svg width="${width}" height="${height}" role="img" aria-label="Spielzeit pro Monat">${grid}${bars}${labels}${hits}</svg>`;
  $$('.hit', el).forEach(r => bindTip(r, () => {
    const mo = months[+r.dataset.i], d = parseDay(mo.start);
    return `<div class="tt-title">${MON_LONG[d.getMonth()]} ${d.getFullYear()}</div>` +
      (mo.seconds > 0 ? ttRow(null, 'Gesamt', fmtDur(mo.seconds)) + ttRow(seriesColor(mo.top && mo.top.slot), mo.top ? mo.top.name : 'Andere', fmtDur(mo.top ? mo.top.seconds : 0))
        : '<div class="muted">Nicht gespielt</div>');
  }));
}

function downloadBlob(blob, name) {
  const a = document.createElement('a');
  a.href = URL.createObjectURL(blob);
  a.download = name;
  document.body.appendChild(a); a.click(); a.remove();
  setTimeout(() => URL.revokeObjectURL(a.href), 5000);
}

/** Der Rückblick als eigenständiges SVG (feste Farben des aktuellen Designs, keine Bilder) – Grundlage für das PNG.
 *  Ein SVG als Bild darf nichts nachladen; die Schrift steckt deshalb als data:-URL darin (fontCss). */
function yearPosterSvg(y, fontCss = '') {
  const cs = getComputedStyle(document.documentElement);
  const c = n => cs.getPropertyValue(n).trim() || '#888';
  const col = slot => c(slot ? `--s${slot}` : '--s-other');
  const W = 1080, H = 1350, P = 72;
  const font = 'font-family="Saira, Segoe UI, system-ui, -apple-system, sans-serif"';
  const head = 'font-weight="700"', narrow = 'font-weight="500" style="font-stretch:62%"';
  const short = (s, n) => (s.length > n ? s.slice(0, n - 1).trimEnd() + '…' : s);
  const t = (x, yy, size, fill, text, extra = '') => `<text x="${x}" y="${yy}" font-size="${size}" fill="${fill}" ${extra}>${esc(text)}</text>`;
  let out = `<svg xmlns="http://www.w3.org/2000/svg" width="${W}" height="${H}" viewBox="0 0 ${W} ${H}" ${font} style="font-stretch:108%">
    <style>${fontCss}</style><rect width="${W}" height="${H}" fill="${c('--bg')}"/>`;
  out += t(P, 112, 26, c('--text-2'), 'NovaTally', head);
  out += t(P, 186, 58, c('--text'), `Dein Spielejahr ${y.year}`, head);
  const hours = Math.floor(y.total / 3600);
  out += hours >= 1
    ? `<text x="${P - 6}" y="410" font-size="270" fill="${c('--accent')}" ${narrow}>${nf0.format(hours)}<tspan font-size="64" font-weight="500" fill="${c('--muted')}" style="font-stretch:100%" dx="18">Std</tspan></text>`
    : t(P, 410, 150, c('--accent'), fmtDur(y.total), narrow);
  const cmp = y.previous == null ? 'gespielt' : (() => {
    const p = pctChange(y.total, y.previous);
    return Math.abs(p) < 1 ? `gespielt, genauso viel wie ${y.year - 1}` : `gespielt, ${p > 0 ? '+' : '−'}${nf0.format(Math.abs(p))} % gegenüber ${y.year - 1}`;
  })();
  out += t(P, 462, 30, c('--text-2'), cmp);
  // Kennzahlen: ein Rahmen mit Trennlinien, wie die Anzeigefelder der Oberfläche
  const ls = y.longest_session;
  const stats = [['Spieltage', nf0.format(y.active_days)], ['Spiele', nf0.format(y.games)],
    ['Längste Serie', `${y.longest_streak} ${y.longest_streak === 1 ? 'Tag' : 'Tage'}`], ['Längste Sitzung', ls ? fmtDur(ls.seconds) : '–']];
  const bw = (W - 2 * P) / 4;
  out += `<rect x="${P}" y="506" width="${W - 2 * P}" height="112" fill="${c('--card')}" stroke="${c('--border')}" stroke-width="2"/>`;
  stats.forEach(([label, value], i) => {
    const x = P + i * bw;
    if (i) out += `<rect x="${x - 1}" y="506" width="2" height="112" fill="${c('--border')}"/>`;
    out += t(x + 20, 542, 21, c('--muted'), label);
    out += t(x + 20, 598, 46, c('--text'), short(value, 16), narrow);
  });
  // Top 5
  out += t(P, 684, 28, c('--text'), `Top ${y.top.length}`, 'font-weight="600"');
  const maxTop = Math.max(1, ...y.top.map(g => g.seconds));
  y.top.forEach((g, i) => {
    const yy = 712 + i * 60;
    out += t(P, yy + 28, 28, c('--muted'), String(i + 1), 'font-weight="600"');
    out += t(P + 44, yy + 28, 28, c('--text'), short(g.name, 34), 'font-weight="650"');
    out += t(W - P, yy + 28, 26, c('--text-2'), fmtDur(g.seconds), 'text-anchor="end"');
    out += `<rect x="${P + 44}" y="${yy + 40}" width="${Math.max(6, (W - 2 * P - 44) * g.seconds / maxTop)}" height="6" fill="${col(g.slot)}"/>`;
  });
  // Monate
  out += t(P, 1062, 28, c('--text'), 'Monat für Monat', 'font-weight="600"');
  const maxM = Math.max(1, ...y.months.map(m => m.seconds)), cw = (W - 2 * P) / 12, chartTop = 1086, chartH = 122;
  y.months.forEach((m, i) => {
    const h = m.seconds > 0 ? Math.max(4, chartH * m.seconds / maxM) : 0, x = P + i * cw + cw * 0.18;
    out += `<rect x="${x}" y="${chartTop}" width="${cw * 0.64}" height="${chartH}" fill="${c('--well')}"/>`;
    if (h) out += `<rect x="${x}" y="${chartTop + chartH - h}" width="${cw * 0.64}" height="${h}" fill="${col(m.top && m.top.slot)}"/>`;
    out += t(P + i * cw + cw / 2, chartTop + chartH + 32, 21, c('--muted'), MON[i], 'text-anchor="middle"');
  });
  const bm = y.best_month != null ? MON_LONG[y.best_month] : '–', bwd = y.best_weekday != null ? WD_LONG[y.best_weekday] : '–';
  out += t(P, 1300, 24, c('--text-2'), `Aktivster Monat ${bm}, Lieblingstag ${bwd}, neu entdeckt: ${y.discovered.length} ${y.discovered.length === 1 ? 'Spiel' : 'Spiele'}`);
  return out + '</svg>';
}

/** Die Schrift als @font-face mit data:-URL; fällt sie aus, nimmt das Bild die Systemschrift. */
let posterFontCss = null;
async function posterFont() {
  if (posterFontCss != null) return posterFontCss;
  try {
    const buf = new Uint8Array(await (await fetch('/fonts/saira-latin.woff2')).arrayBuffer());
    let bin = '';
    for (let i = 0; i < buf.length; i += 0x8000) bin += String.fromCharCode(...buf.subarray(i, i + 0x8000));
    posterFontCss = `@font-face{font-family:"Saira";font-weight:100 900;font-stretch:50% 125%;src:url(data:font/woff2;base64,${btoa(bin)}) format("woff2")}`;
  } catch (e) {
    posterFontCss = '';
  }
  return posterFontCss;
}

/** SVG → Canvas → PNG, alles im Browser. */
async function yearPosterBlob(y) {
  const url = URL.createObjectURL(new Blob([yearPosterSvg(y, await posterFont())], { type: 'image/svg+xml' }));
  try {
    const img = await new Promise((ok, bad) => {
      const i = new Image();
      i.onload = () => ok(i);
      i.onerror = () => bad(new Error('Das Bild konnte nicht erzeugt werden.'));
      i.src = url;
    });
    const canvas = document.createElement('canvas');
    canvas.width = img.naturalWidth || 1080;
    canvas.height = img.naturalHeight || 1350;
    canvas.getContext('2d').drawImage(img, 0, 0);
    return await new Promise((ok, bad) => canvas.toBlob(b => (b ? ok(b) : bad(new Error('Das Bild konnte nicht erzeugt werden.'))), 'image/png'));
  } finally {
    URL.revokeObjectURL(url);
  }
}

/* ================================================================ Spiele */
const SORTS = [['time', 'Spielzeit'], ['last', 'Zuletzt gespielt'], ['name', 'Name'], ['price', '€/Stunde']];
/* Kosten pro Stunde (2.2): Kaufpreis geteilt durch die ganze Spielzeit (NovaTally + Steam von vorher) */
const eur = new Intl.NumberFormat('de-DE', { style: 'currency', currency: 'EUR' });
function fmtEuro(v) { return eur.format(v || 0); }
function parseEuro(v) {
  let t = String(v || '').replace(/[€\s]/g, '');
  if (!t) return null;
  if (t.includes(',')) t = t.replace(/\./g, '').replace(',', '.');  // 1.234,56 → 1234.56
  else if (/^\d{1,3}(\.\d{3})+$/.test(t)) t = t.replace(/\./g, '');  // 1.000 → 1000 (Punkt als Tausendertrenner)
  return /^\d+(\.\d+)?$/.test(t) ? Number(t) : NaN;
}
function euroValue(v) { return v == null ? '' : String(Math.round(v * 100) / 100).replace('.', ','); }
/* Sortierung „€/Stunde“: günstigster Wert zuerst, dann mit Preis unter 1 Stunde, ohne Preis ans Ende */
function priceRank(g) { return g.price == null ? 2 : g.price_per_hour == null ? 1 : 0; }
function priceTagHtml(g) {
  if (g.price == null) return '';
  const v = g.price === 0 ? 'kostenlos' : g.price_per_hour == null ? `${fmtEuro(g.price)}, unter 1 Std gespielt` : `${fmtEuro(g.price_per_hour)} pro Std`;
  return `<div class="price-tag" title="Kaufpreis ${esc(fmtEuro(g.price))}">${esc(v)}</div>`;
}
/* Status pro Spiel (2.1) – ohne Status: keine Plakette */
const STATUS = { playing: 'Spiele ich gerade', backlog: 'Backlog', paused: 'Pausiert', finished: 'Durchgespielt', dropped: 'Abgebrochen' };
const STATUS_ORDER = ['playing', 'backlog', 'paused', 'finished', 'dropped'];
function statusBadge(st) { return st && STATUS[st] ? `<span class="status-badge st-${st}">${STATUS[st]}</span>` : ''; }
async function renderGames() {
  const key = location.hash;
  const games = await api('games');
  if (!isCurrent(key)) return;
  const steamOnly = games.filter(g => !g.seconds && g.prior).length;
  main.innerHTML = `<div class="page">
    <div class="page-head"><div><h1>Spiele</h1><div class="sub">${games.length} ${games.length === 1 ? 'Spiel' : 'Spiele'}${steamOnly ? `, davon ${steamOnly} nur mit Steam-Zeit von vorher` : ''}</div></div>
      <div class="games-tools">
        <input class="input" id="search" type="search" placeholder="Spiel suchen …" value="${esc(state.gamesQuery)}">
        <select class="input status-filter" id="status-filter" aria-label="Nach Status filtern">${[['all', 'Alle Status']].concat(STATUS_ORDER.map(v => [v, STATUS[v]]), [['none', 'Ohne Status']])
          .map(([v, l]) => { const n = games.filter(g => v === 'all' || (v === 'none' ? !g.status : g.status === v)).length;
            return `<option value="${v}" ${state.gamesStatus === v ? 'selected' : ''}>${l} (${n})</option>`; }).join('')}</select>
        <div class="seg" id="sort">${SORTS.map(([v, l]) => `<button data-v="${v}" class="${state.gamesSort === v ? 'active' : ''}">${l}</button>`).join('')}</div>
      </div></div>
    <div class="games-grid" id="games-grid"></div></div>`;
  const grid = $('#games-grid');
  const draw = () => {
    const q = state.gamesQuery.trim().toLowerCase();
    const sf = state.gamesStatus;
    const list = games.filter(g => (!q || g.name.toLowerCase().includes(q)) &&
      (sf === 'all' || (sf === 'none' ? !g.status : g.status === sf)));
    const cmp = {
      time: (a, b) => (b.seconds + (b.prior || 0)) - (a.seconds + (a.prior || 0)),  // mit Steam-Zeit von vorher
      last: (a, b) => (b.last || 0) - (a.last || 0),
      name: (a, b) => a.name.localeCompare(b.name, 'de'),
      price: (a, b) => priceRank(a) - priceRank(b) || (a.price_per_hour ?? a.price ?? 0) - (b.price_per_hour ?? b.price ?? 0)
        || a.name.localeCompare(b.name, 'de'),
    }[state.gamesSort] || ((a, b) => b.seconds - a.seconds);
    list.sort(cmp);
    grid.innerHTML = list.length ? list.map(g => `<a class="card tile" href="#/spiele/${g.id}">
        ${coverHtml(g)}${statusBadge(g.status)}
        <div class="body"><div class="name" title="${esc(g.name)}">${esc(g.name)}</div>
          ${!g.seconds && g.prior ? `<div class="row"><div class="hours">${esc(fmtHours(g.prior))}</div><div class="last">nur auf Steam</div></div>
          <div class="prior" title="Spielzeit laut Steam aus der Zeit vor NovaTally">noch nicht mit NovaTally gespielt</div>`
          : `<div class="row"><div class="hours">${esc(fmtHours(g.seconds))}</div>
          <div class="last"><span class="swatch" style="background:${seriesColor(g.slot)}"></span>${esc(relDay(g.last))}</div></div>
          ${g.prior ? `<div class="prior" title="Spielzeit laut Steam aus der Zeit vor NovaTally">+ ${esc(fmtHours(g.prior))} vorher auf Steam</div>` : ''}`}
          ${priceTagHtml(g)}
        </div></a>`).join('')
      : `<div class="card empty" style="grid-column:1/-1">${games.length ? 'Kein Spiel passt zu Suche und Filter.' : 'Noch keine Spiele erfasst. Starte ein Spiel – NovaTally erkennt es automatisch.'}</div>`;
    wireCovers(grid);
  };
  draw();
  $('#search').addEventListener('input', e => { state.gamesQuery = e.target.value; draw(); });
  $('#status-filter').addEventListener('change', e => { state.gamesStatus = e.target.value; save('gamesStatus', e.target.value); draw(); });
  $$('#sort button').forEach(b => b.addEventListener('click', () => {
    state.gamesSort = b.dataset.v; save('gamesSort', b.dataset.v);
    $$('#sort button').forEach(x => x.classList.toggle('active', x === b));
    draw();
  }));
}

const SOURCE_LABELS = {
  steam: 'Steam', epic: 'Epic Games', gog: 'GOG', ubisoft: 'Ubisoft Connect', xbox: 'Xbox / Game Pass', ea: 'EA',
  riot: 'Riot Games', battlenet: 'Battle.net', ggg: 'Grinding Gear Games', installed: 'Installiertes Spiel', folder: 'Spieleordner', custom: 'Eigener Ordner', manual: 'Manuell hinzugefügt',
};

async function renderGame(id) {
  const key = location.hash;
  const g = await api('game/' + encodeURIComponent(id));
  if (!isCurrent(key)) return;
  const color = seriesColor(g.slot);
  main.innerHTML = `<div class="page">
    <div><a class="back" href="#/spiele">← Alle Spiele</a></div>
    <div class="card detail-hero">${bgHtml(g)}<div class="detail-inner">${coverHtml(g)}
      <div class="detail-info">
        <div><span class="badge">${esc(SOURCE_LABELS[g.source] || g.source || 'Unbekannt')}</span>${g.ignored ? ' <span class="badge">ausgeschlossen</span>' : ''} ${statusBadge(g.status)}</div>
        <h1>${esc(g.name)}</h1>
        <div class="muted">${g.session_count || !g.prior ? `${esc(fmtDur(g.seconds))} gespielt, zuletzt ${esc(relDay(g.last))}` : `Noch nicht mit NovaTally gespielt, ${esc(fmtHours(g.prior.seconds))} auf Steam von vorher`}</div>
        <div class="detail-actions">
          <button class="btn small" id="btn-rename">Umbenennen</button>
          <button class="btn small" id="btn-cover">Bild ändern</button>
          ${g.cover ? '<button class="btn small" id="btn-cover-reset">Eigenes Bild entfernen</button>' : ''}
          <input type="file" id="cover-file" accept="image/png,image/jpeg,image/webp,image/gif" hidden>
          <button class="btn small" id="btn-merge">Zusammenführen …</button>
          <button class="btn small" id="btn-ignore">${g.ignored ? 'Wieder erfassen' : 'Ausschließen'}</button>
        </div>
      </div></div></div>
    <div class="stat-grid">
      <div class="card fact"><div class="label">Gesamt</div><div class="value">${esc(fmtHours(g.seconds))}</div></div>
      <div class="card fact"><div class="label">Sitzungen</div><div class="value">${nf0.format(g.session_count)}</div></div>
      <div class="card fact"><div class="label">Sitzung im Schnitt</div><div class="value">${esc(fmtDur(g.average))}</div></div>
      <div class="card fact"><div class="label">Längste Sitzung</div><div class="value">${esc(fmtDur(g.longest))}</div></div>
      <div class="card fact"><div class="label">Erstes Mal</div><div class="value">${g.first ? esc(fmtDateShort(g.first)) : '–'}</div></div>
      <div class="card fact"><div class="label">Zuletzt</div><div class="value">${g.last ? esc(fmtDateShort(g.last)) : '–'}</div></div>
    </div>
    ${statusCardHtml(g)}
    ${gameGoalsHtml(g)}
    ${priorCardHtml(g)}
    ${priceCardHtml(g)}
    ${countCardHtml(g)}
    <div class="card"><div class="card-head"><h2>Spielzeit pro Monat</h2><div class="meta">letzte 12 Monate</div></div><div class="chart" id="chart-months"></div></div>
    <div class="card"><div class="card-head"><h2>Sitzungen</h2><div class="meta">${g.session_count} insgesamt <button class="btn small ghost" id="btn-add-session">Sitzung nachtragen</button></div></div>
      ${g.sessions_list.length ? `<table class="table"><thead><tr><th>Datum</th><th>Uhrzeit</th><th class="r">Dauer</th><th class="act"></th></tr></thead><tbody>
      ${g.sessions_list.map(s => `<tr><td>${esc(fmtDate(s.start, true))}</td><td>${fmtTime(s.start)} – ${s.open ? '<span class="live-tag">läuft</span>' : fmtTime(s.end)}</td>
        <td class="r">${esc(fmtDur(s.end - s.start))}</td>
        <td class="act">${sessionButtons(s)}</td></tr>`).join('')}
      </tbody></table>` : '<div class="empty">Keine Sitzungen.</div>'}
    </div></div>`;
  wireCovers(main);
  state.redraw = () => {
    const el = $('#chart-months');
    if (!el) return;
    simpleBars(el, g.months.map(x => x.seconds), {
      color, aria: 'Spielzeit pro Monat', height: 220, maxBar: 34,
      label: i => MON[parseDay(g.months[i].start).getMonth()],
      tooltip: i => { const d = parseDay(g.months[i].start); return `<div class="tt-title">${MON_LONG[d.getMonth()]} ${d.getFullYear()}</div><div>${esc(fmtDur(g.months[i].seconds))}</div>`; },
    });
  };
  state.redraw();
  $('#btn-rename').addEventListener('click', async () => {
    const name = await openModal({ title: 'Spiel umbenennen', value: g.name, okLabel: 'Speichern' });
    if (name && name !== g.name) { await act(() => api(`game/${g.id}/rename`, { name }), 'Umbenannt'); route(); }
  });
  const fileInput = $('#cover-file');
  $('#btn-cover').addEventListener('click', () => fileInput.click());
  fileInput.addEventListener('change', async () => {
    const file = fileInput.files && fileInput.files[0];
    if (!file) return;
    if (await act(() => uploadCover(g.id, file), 'Bild gespeichert')) route();
  });
  const resetBtn = $('#btn-cover-reset');
  if (resetBtn) resetBtn.addEventListener('click', async () => {
    if (await act(() => api(`game/${g.id}/cover/remove`, {}), 'Eigenes Bild entfernt')) route();
  });
  $('#btn-ignore').addEventListener('click', async () => {
    if (!g.ignored) {
      const ok = await openModal({ title: 'Spiel ausschließen?', text: `„${g.name}“ wird nicht mehr erfasst und verschwindet aus allen Statistiken – auch rückwirkend. Unter Einstellungen kannst du das jederzeit rückgängig machen.`, okLabel: 'Ausschließen', danger: true });
      if (!ok) return;
    }
    await act(() => api(`game/${g.id}/ignore`, { ignored: !g.ignored }), g.ignored ? 'Wird wieder erfasst' : 'Ausgeschlossen');
    if (g.ignored) route(); else location.hash = '#/spiele';
  });
  $('#btn-merge').addEventListener('click', () => mergeGame(g));
  $('#btn-add-session').addEventListener('click', () => addSession(g));
  wireDeletes(main);
  wireEdits(main);
  wireCountCard(g);
  wireStatusCard(g);
  wireGameGoals(g);
  wirePriceCard(g);
}

function priceCardHtml(g) {
  let big, note;
  const basis = `${fmtHours(g.price_seconds)}${g.prior ? ' (mit Steam-Zeit von vorher)' : ''}`;
  if (g.price == null) { big = '–'; note = 'Trag ein, was du für das Spiel bezahlt hast – NovaTally rechnet aus, was dich eine Stunde Spielzeit kostet. 0 = geschenkt oder kostenlos.'; }
  else if (g.price === 0) { big = fmtEuro(0); note = 'Geschenkt oder kostenlos – jede Stunde ist umsonst.'; }
  else if (g.price_per_hour == null) { big = '–'; note = `Noch unter 1 Stunde gespielt – ein Wert pro Stunde wäre jetzt nicht aussagekräftig. Ab 1 Stunde steht er hier.`; }
  else { big = fmtEuro(g.price_per_hour); note = `${esc(fmtEuro(g.price))} geteilt durch ${esc(basis)}. Je länger du spielst, desto günstiger wird jede Stunde.`; }
  return `<div class="card" id="price-card"><div class="card-head"><h2>Kosten pro Stunde</h2><div class="meta">${g.price == null ? 'kein Kaufpreis eingetragen' : 'Kaufpreis ' + esc(fmtEuro(g.price))}</div></div>
    <div class="price-row">
      <div class="price-val"><div class="value">${esc(big)}</div><div class="label">${g.price_per_hour != null && g.price ? 'pro Stunde' : ''}</div></div>
      <div class="d">${note}</div>
    </div>
    <div class="goal-inputs" style="margin-top:14px">
      <label>Kaufpreis<span class="hours-in"><input class="input" id="price-input" inputmode="decimal" placeholder="z. B. 59,99" value="${esc(euroValue(g.price))}"> €</span></label>
      <button class="btn" id="price-save">Speichern</button>
      ${g.price != null ? '<button class="btn ghost" id="price-remove">Preis entfernen</button>' : ''}
    </div></div>`;
}
function wirePriceCard(g) {
  const btn = $('#price-save');
  if (!btn) return;
  const send = async (price, msg) => { if (await act(() => api(`game/${g.id}/price`, { price }), msg)) route(); };
  btn.addEventListener('click', () => {
    const v = parseEuro($('#price-input').value);
    if (v === null) { if (g.price != null) send(null, 'Preis entfernt'); else toast('Bitte einen Preis eintragen, z. B. 59,99', true); return; }
    if (!isFinite(v)) { toast('Bitte den Preis als Zahl angeben, z. B. 59,99', true); return; }
    send(v, 'Preis gespeichert');
  });
  $('#price-input').addEventListener('keydown', e => { if (e.key === 'Enter') btn.click(); });
  const rm = $('#price-remove');
  if (rm) rm.addEventListener('click', () => send(null, 'Preis entfernt'));
}

function gameGoalsHtml(g) {
  const prog = [];
  if (g.weekly_limit) prog.push(`<div class="goal-row"><div class="goal-name"><span class="goal-kind">Limit</span></div>${limitHtml(g.week_seconds, g.weekly_limit, g.week_seconds > g.weekly_limit ? 'over' : g.week_seconds >= g.weekly_limit * 0.8 ? 'warn' : 'ok')}</div>`);
  if (g.weekly_goal) prog.push(`<div class="goal-row"><div class="goal-name"><span class="goal-kind">Ziel</span></div>${targetHtml(g.week_seconds, g.weekly_goal, g.week_seconds >= g.weekly_goal)}</div>`);
  return `<div class="card" id="goals-game"><div class="card-head"><h2>Ziel und Limit pro Woche</h2><div class="meta">Montag bis Sonntag, diese Woche ${esc(fmtDur(g.week_seconds))}</div></div>
    <p class="help">Ein <b>Limit</b> begrenzt die Spielzeit pro Woche (auf Wunsch mit Hinweis im Tray), ein <b>Ziel</b> ist Zeit, die du dir vornimmst – z. B. für ein Spiel aus dem Backlog. Leer lassen = aus.</p>
    <div class="goal-inputs">
      <label>Wochenlimit<span class="hours-in"><input class="input" id="goal-limit" inputmode="decimal" placeholder="aus" value="${hoursValue(g.weekly_limit)}"> Std</span></label>
      <label>Wochenziel<span class="hours-in"><input class="input" id="goal-goal" inputmode="decimal" placeholder="aus" value="${hoursValue(g.weekly_goal)}"> Std</span></label>
      <button class="btn" id="goal-save">Speichern</button>
    </div>
    ${prog.length ? `<div class="goal-list" style="margin-top:14px">${prog.join('')}</div>` : ''}
  </div>`;
}
function wireGameGoals(g) {
  const btn = $('#goal-save');
  if (!btn) return;
  btn.addEventListener('click', async () => {
    const limit = parseHours($('#goal-limit').value), goal = parseHours($('#goal-goal').value);
    if (!isFinite(limit) || !isFinite(goal)) { toast('Bitte Stunden als Zahl angeben, z. B. 2,5', true); return; }
    // nur geänderte Felder schicken – ein unberührter Wert bleibt sekundengenau, wie er war
    const body = {};
    if ($('#goal-limit').value.trim() !== hoursValue(g.weekly_limit)) body.weekly_limit = limit;
    if ($('#goal-goal').value.trim() !== hoursValue(g.weekly_goal)) body.weekly_goal = goal;
    if (!Object.keys(body).length) { toast('Nichts geändert'); return; }
    const r = await act(() => api(`game/${g.id}/goals`, body), 'Gespeichert');
    if (r) route();
  });
}

/* Status: Spiele ich gerade, Backlog, Pausiert, Durchgespielt (mit Datum), Abgebrochen – oder keiner */
function statusCardHtml(g) {
  const today = dayKey(new Date(nowSec() * 1000));
  return `<div class="card" id="status-card"><div class="card-head"><h2>Status</h2>
      <div class="meta">${g.status === 'finished' && g.finished ? 'durchgespielt am ' + esc(fmtDateShort(parseDay(g.finished) / 1000)) : 'eigene Einordnung, ändert keine Statistik'}</div></div>
    <div class="status-row">
      <div class="seg status-seg" id="status-seg">${[['', 'Kein'], ...STATUS_ORDER.map(v => [v, STATUS[v]])].map(([v, l]) =>
        `<button data-v="${v}" class="${(g.status || '') === v ? 'active' : ''}">${l}</button>`).join('')}</div>
      ${g.status === 'finished' ? `<label class="status-date">Durchgespielt am <input class="input" type="date" id="status-date" value="${esc(g.finished || today)}" min="2000-01-01" max="${today}"></label>` : ''}
    </div></div>`;
}
function wireStatusCard(g) {
  const card = $('#status-card');
  if (!card) return;
  $$('#status-seg button', card).forEach(b => b.addEventListener('click', async () => {
    const v = b.dataset.v || null;
    if (v === (g.status || null)) return;
    const r = await act(() => api(`game/${g.id}/status`, { status: v }), v ? `Status: ${STATUS[v]}` : 'Status entfernt');
    if (r) route();
  }));
  const date = $('#status-date', card);
  if (date) date.addEventListener('change', async () => {
    if (!date.value) return;
    const r = await act(() => api(`game/${g.id}/status`, { status: 'finished', finished: date.value }), 'Datum gespeichert');
    if (r) route();
  });
}

/* „Vorher gespielt“: Steam-Spielzeit aus der Zeit vor NovaTally – getrennt, zählt nicht in die Statistik */
function priorCardHtml(g) {
  if (!g.prior) return '';
  return `<div class="card prior-card"><div class="prior-val"><div class="label">Vorher gespielt</div><div class="value">${esc(fmtHours(g.prior.seconds))}</div></div>
    <div class="d">Spielzeit laut Steam aus der Zeit vor NovaTally, übernommen am ${esc(fmtDateShort(g.prior.imported))}.
      Zusammen mit NovaTally: <b>${esc(fmtHours(g.seconds + g.prior.seconds))}</b>. Statistiken, Diagramme und Verlauf zählen nur die Zeit aus NovaTally.</div></div>`;
}

/* Zwei Einträge für dasselbe Spiel (z. B. nach Umzug auf eine andere Platte) zu einem machen */
async function mergeGame(g) {
  const others = (await act(() => api('games')) || []).filter(x => x.id !== g.id)
    .sort((a, b) => a.name.localeCompare(b.name, 'de'));
  if (!others.length) { toast('Es gibt kein anderes Spiel zum Zusammenführen.', true); return; }
  const r = await openModal({
    title: 'Mit einem anderen Spiel zusammenführen',
    text: `Alle Sitzungen von „${g.name}“ wandern zum gewählten Spiel, und „${g.name}“ verschwindet aus der Liste. Startest du es wieder, zählt die Zeit für das gewählte Spiel. Vorher legt NovaTally automatisch eine Sicherung an.`,
    fields: `<label>Zusammenführen mit<select name="into">${others.map(x => `<option value="${x.id}">${esc(x.name)} (${esc(fmtHours(x.seconds))})</option>`).join('')}</select></label>`,
    okLabel: 'Zusammenführen', danger: true,
  });
  if (!r) return;
  const res = await act(() => api(`game/${g.id}/merge`, { into: +r.into }), 'Zusammengeführt');
  if (res) location.hash = '#/spiele/' + res.id;
}

/* Sitzungen nachtragen und bearbeiten – Zeiten als <input type="datetime-local"> (lokale Zeit) */
function toLocalInput(ts) {
  const d = new Date(ts * 1000);
  return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}T${pad(d.getHours())}:${pad(d.getMinutes())}`;
}
function fromLocalInput(v) {
  const m = /^(\d{4})-(\d{2})-(\d{2})T(\d{2}):(\d{2})/.exec(v || '');
  return m ? new Date(+m[1], +m[2] - 1, +m[3], +m[4], +m[5]).getTime() / 1000 : NaN;
}
function sessionFields(start, end) {
  const max = toLocalInput(nowSec());
  return `<label>Start<input type="datetime-local" name="start" value="${start ? toLocalInput(start) : ''}" max="${max}"></label>
    <label>Ende<input type="datetime-local" name="end" value="${end ? toLocalInput(end) : ''}" max="${max}"></label>`;
}
async function askSessionTimes(title, start, end, okLabel) {
  const r = await openModal({ title, fields: sessionFields(start, end), okLabel });
  if (!r) return null;
  // Das Feld zeigt nur Minuten: Unveränderte Zeiten behalten ihre Sekunden (sonst entstehen Schein-Überschneidungen)
  const read = (v, orig) => (orig && v === toLocalInput(orig) ? orig : fromLocalInput(v));
  const s = read(r.start, start), e = read(r.end, end);
  if (!isFinite(s) || !isFinite(e)) { toast('Bitte Start und Ende angeben.', true); return null; }
  return { start: s, end: e };
}
async function addSession(g) {
  const end = Math.floor(nowSec() / 60) * 60;
  const t = await askSessionTimes(`Sitzung nachtragen – ${g.name}`, end - 3600, end, 'Nachtragen');
  if (!t) return;
  if (await act(() => api('session/add', { game_id: g.id, start: t.start, end: t.end }), 'Sitzung nachgetragen')) route();
}
const PENCIL = '<svg viewBox="0 0 24 24"><path d="M4 20h4L19 9l-4-4L4 16v4zM13.5 6.5l4 4"/></svg>';
function sessionButtons(s) {
  if (s.open) return '';
  return `<span class="act-btns"><button class="icon-btn edit" data-edit="${s.id}" data-start="${s.start}" data-end="${s.end}" title="Sitzung bearbeiten" aria-label="Sitzung bearbeiten">${PENCIL}</button><button class="icon-btn" data-del="${s.id}" title="Sitzung löschen" aria-label="Sitzung löschen">${TRASH}</button></span>`;
}
function wireEdits(root) {
  $$('[data-edit]', root).forEach(b => b.addEventListener('click', async ev => {
    ev.preventDefault();
    const t = await askSessionTimes('Sitzung bearbeiten', +b.dataset.start, +b.dataset.end, 'Speichern');
    if (!t) return;
    if (await act(() => api(`session/${b.dataset.edit}/edit`, t), 'Sitzung geändert')) route();
  }));
}

/* „Was zählt als Spielzeit?“ – alle Programme im Spielordner oder nur das eigentliche Spiel */
function countCardHtml(g) {
  if (g.source === 'manual') return '';  // manuell hinzugefügt: zählt ohnehin nur diese eine EXE
  const opts = new Map(g.exes.map(e => [e.exe, e]));
  if (g.only_exe && !opts.has(g.only_exe)) opts.set(g.only_exe, { exe: g.only_exe, display: g.only_exe, last_seen: null });
  const row = (value, title, hint) => `<label class="count-opt"><input type="radio" name="only-exe" value="${esc(value)}" ${((g.only_exe || '') === value) ? 'checked' : ''}>
      <span><span class="t">${title}</span>${hint ? `<span class="d">${hint}</span>` : ''}</span></label>`;
  return `<div class="card" id="count-card"><div class="card-head"><h2>Was zählt als Spielzeit?</h2></div>
    <p class="help">Liegt im Spielordner auch ein Launcher oder Client (z. B. bei League of Legends), wähle das eigentliche Spielprogramm – dann zählt nur die Zeit im Spiel.</p>
    <div class="count-opts">
      ${row('', 'Alle Programme im Spielordner', 'Standard')}
      ${[...opts.values()].map(e => row(e.exe, 'Nur <b>' + esc(e.display) + '</b>', e.last_seen ? 'zuletzt gesehen ' + esc(relDay(e.last_seen)) : 'noch nicht gesehen')).join('')}
    </div>
    <div class="add-row"><input class="input" id="only-exe-input" placeholder="anderes Programm, z. B. game.exe"><button class="btn" id="only-exe-set">Übernehmen</button></div>
    ${g.exes.length ? '' : '<p class="help" style="margin-top:10px">Sobald das Spiel läuft, erscheinen hier seine Programme zur Auswahl.</p>'}
  </div>`;
}

function wireCountCard(g) {
  const card = $('#count-card');
  if (!card) return;
  const save = async exe => {
    const r = await act(() => api(`game/${g.id}/only_exe`, { exe: exe || null }),
      exe ? `Zählt jetzt nur ${exe}` : 'Zählt wieder alle Programme im Spielordner');
    if (r) route();
  };
  $$('input[name="only-exe"]', card).forEach(i => i.addEventListener('change', () => save(i.value)));
  $('#only-exe-set', card).addEventListener('click', () => {
    const v = $('#only-exe-input', card).value.trim();
    if (v) save(v);
  });
}

const TRASH = '<svg viewBox="0 0 24 24"><path d="M4 7h16M10 11v6M14 11v6M6 7l1 12a2 2 0 0 0 2 2h6a2 2 0 0 0 2-2l1-12M9 7V4h6v3"/></svg>';
function wireDeletes(root) {
  $$('[data-del]', root).forEach(b => b.addEventListener('click', async ev => {
    ev.preventDefault();
    const ok = await openModal({ title: 'Sitzung löschen?', text: 'Die Sitzung wird endgültig aus der Statistik entfernt.', okLabel: 'Löschen', danger: true });
    if (!ok) return;
    const r = await act(() => api(`session/${b.dataset.del}/delete`, {}), 'Sitzung gelöscht');
    if (r) route();
  }));
}

/* ================================================================ Verlauf */
async function renderHistory() {
  const key = location.hash;
  const sessions = await api('sessions?limit=' + state.historyLimit);
  if (!isCurrent(key)) return;
  const groups = [];
  for (const s of sessions) {
    const k = dayKey(new Date(s.start * 1000));
    let g = groups[groups.length - 1];
    if (!g || g.key !== k) { g = { key: k, items: [], sum: 0 }; groups.push(g); }
    g.items.push(s);
    g.sum += s.end - s.start;
  }
  main.innerHTML = `<div class="page">
    <div class="page-head"><div><h1>Verlauf</h1><div class="sub">Alle Sitzungen nach Tagen</div></div>
      <div class="row-btns"><a class="btn small ghost" href="#/vergleich">Zeiträume vergleichen</a><a class="btn small ghost" href="#/jahr">Jahresrückblick</a></div></div>
    ${groups.length ? groups.map(g => `<div class="card day-group">
      <div class="day-head"><h3>${esc(fmtDay(parseDay(g.key), true))}</h3><div class="sum">${esc(fmtDur(g.sum))}</div></div>
      ${g.items.map(s => `<a class="sess-row" href="#/spiele/${s.game.id}">
        ${coverHtml(s.game, 'mini')}
        <div class="name">${esc(s.game.name)}</div>
        <div class="time">${fmtTime(s.start)} – ${s.open ? '<span class="live-tag">läuft</span>' : fmtTime(s.end) + ' Uhr'}</div>
        <div class="dur">${esc(fmtDur(s.end - s.start))}</div>
        <div>${sessionButtons(s)}</div>
      </a>`).join('')}</div>`).join('')
      : '<div class="card empty">Noch keine Sitzungen. Starte ein Spiel – NovaTally erkennt es automatisch.</div>'}
    ${sessions.length >= state.historyLimit ? '<div style="text-align:center"><button class="btn" id="more">Ältere Sitzungen laden</button></div>' : ''}
  </div>`;
  wireCovers(main);
  wireDeletes(main);
  wireEdits(main);
  const more = $('#more');
  if (more) more.addEventListener('click', () => { state.historyLimit += 300; renderHistory(); });
}

/* ================================================================ Zeiträume vergleichen (2.2) */
/* Voreinstellungen vergleichen den laufenden Zeitraum bis heute mit dem gleich langen Stück des vorigen
   (z. B. Mo–Mi dieser Woche gegen Mo–Mi letzter Woche) – sonst wäre ein halber Monat immer „weniger“. */
const CMP_PRESETS = [['week', 'Woche'], ['month', 'Monat'], ['year', 'Jahr'], ['custom', 'Eigene Daten']];
function addDays(d, n) { return new Date(d.getFullYear(), d.getMonth(), d.getDate() + n); }
function clampDay(y, m, d) { return new Date(y, m, Math.min(d, new Date(y, m + 1, 0).getDate())); }
function comparePreset(kind, today) {
  const t = new Date(today.getFullYear(), today.getMonth(), today.getDate());
  if (kind === 'week') {
    const mon = addDays(t, -((t.getDay() + 6) % 7));
    return { a: [mon, t], b: [addDays(mon, -7), addDays(t, -7)], la: 'Diese Woche', lb: 'Letzte Woche' };
  }
  if (kind === 'month') {
    const prevFirst = new Date(t.getFullYear(), t.getMonth() - 1, 1);
    return { a: [new Date(t.getFullYear(), t.getMonth(), 1), t], b: [prevFirst, clampDay(prevFirst.getFullYear(), prevFirst.getMonth(), t.getDate())],
      la: 'Dieser Monat', lb: 'Letzter Monat' };
  }
  return { a: [new Date(t.getFullYear(), 0, 1), t], b: [new Date(t.getFullYear() - 1, 0, 1), clampDay(t.getFullYear() - 1, t.getMonth(), t.getDate())],
    la: 'Dieses Jahr', lb: 'Letztes Jahr' };
}
function fmtRange(from, to) {
  const f = parseDay(from), t = parseDay(to);
  if (from === to) return fmtDay(f, true);
  return `${fmtDay(f, f.getFullYear() !== t.getFullYear())} – ${fmtDay(t, true)}`;
}
function diffHtml(diff, pct, fmt) {
  if (!diff) return '<span class="cmp-diff same">± 0</span>';
  const up = diff > 0;
  return `<span class="cmp-diff ${up ? 'up' : 'down'}">${up ? '▲ +' : '▼ −'}${esc(fmt(Math.abs(diff)))}${pct != null ? ` (${up ? '+' : '−'}${nf1.format(Math.abs(pct))} %)` : ''}</span>`;
}
function compareChart(el, games) {
  const W = Math.max(320, el.clientWidth), row = 34, top = 6, labelW = Math.min(200, Math.round(W * 0.3)), right = 70;
  const H = top + games.length * row + 4;
  const max = Math.max(1, ...games.map(g => Math.max(g.a, g.b)));
  const bw = Math.max(40, W - labelW - right);
  let svg = `<svg width="${W}" height="${H}" viewBox="0 0 ${W} ${H}" role="img" aria-label="Spielzeit je Spiel in beiden Zeiträumen">`;
  games.forEach((g, i) => {
    const y = top + i * row;
    const wa = Math.max(g.a ? 2 : 0, g.a / max * bw), wb = Math.max(g.b ? 2 : 0, g.b / max * bw);
    const name = g.name.length > 28 ? g.name.slice(0, 27) + '…' : g.name;
    svg += `<g class="cmp-row" data-i="${i}"><rect class="hit" x="0" y="${y}" width="${W}" height="${row}" fill="transparent"/>
      <text x="${labelW - 10}" y="${y + row / 2 + 4}" text-anchor="end" class="axis">${esc(name)}</text>
      <rect x="${labelW}" y="${y + 5}" width="${wa}" height="11" fill="var(--accent)"/>
      <rect x="${labelW}" y="${y + 18}" width="${wb}" height="11" fill="var(--s-other)"/>
      ${g.a ? `<text x="${labelW + wa + 6}" y="${y + 14}" class="axis">${esc(fmtHours(g.a))}</text>` : ''}
      ${g.b ? `<text x="${labelW + wb + 6}" y="${y + 27}" class="axis">${esc(fmtHours(g.b))}</text>` : ''}</g>`;
  });
  el.innerHTML = svg + '</svg>';
  $$('.cmp-row', el).forEach(r => bindTip(r, () => {
    const g = games[+r.dataset.i];
    return `<div class="tt-title">${esc(g.name)}</div>${ttRow('var(--accent)', 'Zeitraum A', fmtDur(g.a))}${ttRow('var(--s-other)', 'Zeitraum B', fmtDur(g.b))}`;
  }));
}
async function renderCompare() {
  const key = location.hash;
  const kind = CMP_PRESETS.some(([v]) => v === state.cmpKind) ? state.cmpKind : 'week';
  const today = new Date(nowSec() * 1000);
  let r = kind === 'custom' ? null : comparePreset(kind, today);
  if (!r) {
    const c = state.cmpCustom || comparePreset('month', today);
    r = { a: c.a.map(x => (x instanceof Date ? x : parseDay(x))), b: c.b.map(x => (x instanceof Date ? x : parseDay(x))), la: 'Zeitraum A', lb: 'Zeitraum B' };
  }
  const q = `a_from=${dayKey(r.a[0])}&a_to=${dayKey(r.a[1])}&b_from=${dayKey(r.b[0])}&b_to=${dayKey(r.b[1])}`;
  let c;
  try {
    c = await api('compare?' + q);
  } catch (e) {
    if (kind !== 'custom' || !state.cmpCustom || e.status !== 400) throw e;
    // gespeicherter eigener Zeitraum vom Server abgelehnt: verwerfen, sonst bliebe die Ansicht dauerhaft kaputt
    state.cmpCustom = null; save('cmpCustom', 'null');
    if (isCurrent(key)) { toast(e.message, true); renderCompare(); }
    return;
  }
  if (!isCurrent(key)) return;
  const A = c.a, B = c.b;
  const kpi = (label, a, b, diff, pct, fmt) => `<div class="card cmp-kpi"><div class="label">${label}</div>
    <div class="cmp-vals"><div><div class="value">${esc(fmt(a))}</div><div class="hint">${esc(r.la)}</div></div>
      <div><div class="value muted-v">${esc(fmt(b))}</div><div class="hint">${esc(r.lb)}</div></div></div>
    ${diffHtml(diff, pct, fmt)}</div>`;
  const pctOf = (x, y) => (y ? Math.round((x - y) / y * 1000) / 10 : null);
  const num = v => nf0.format(v);
  const topList = (p, lbl) => `<div class="card"><div class="card-head"><h2>${esc(lbl)}</h2><div class="meta">${esc(fmtRange(p.from, p.to))}</div></div>
    ${p.top.length ? `<div class="cmp-top">${p.top.map((g, i) => `<a class="sess-row" href="#/spiele/${g.id}"><span class="rank">${i + 1}</span>${coverHtml(g, 'mini')}<div class="name">${esc(g.name)}</div><div class="dur">${esc(fmtDur(g.seconds))}</div></a>`).join('')}</div>`
      : '<div class="empty">Keine Spielzeit in diesem Zeitraum.</div>'}</div>`;
  main.innerHTML = `<div class="page">
    <div><a class="back" href="#/verlauf">← Verlauf</a></div>
    <div class="page-head"><div><h1>Zeiträume vergleichen</h1><div class="sub">Lokale Zeit. Sitzungen an den Grenzen zählen anteilig, die laufende bis jetzt.</div></div>
      <div class="seg" id="cmp-kind">${CMP_PRESETS.map(([v, l]) => `<button data-v="${v}" class="${kind === v ? 'active' : ''}">${l}</button>`).join('')}</div></div>
    <div class="card cmp-ranges">
      <div class="cmp-range"><span class="swatch" style="background:var(--accent)"></span><b>${esc(r.la)}</b> ${esc(fmtRange(A.from, A.to))} <span class="muted">(${A.days} ${A.days === 1 ? 'Tag' : 'Tage'})</span></div>
      <div class="cmp-range"><span class="swatch" style="background:var(--s-other)"></span><b>${esc(r.lb)}</b> ${esc(fmtRange(B.from, B.to))} <span class="muted">(${B.days} ${B.days === 1 ? 'Tag' : 'Tage'})</span></div>
      ${kind === 'custom' ? `<div class="cmp-custom">
        <label>A von<input class="input" type="date" id="cmp-a-from" value="${A.from}" min="2000-01-01" max="2100-12-31"></label><label>bis<input class="input" type="date" id="cmp-a-to" value="${A.to}" min="2000-01-01" max="2100-12-31"></label>
        <label>B von<input class="input" type="date" id="cmp-b-from" value="${B.from}" min="2000-01-01" max="2100-12-31"></label><label>bis<input class="input" type="date" id="cmp-b-to" value="${B.to}" min="2000-01-01" max="2100-12-31"></label>
        <button class="btn" id="cmp-go">Vergleichen</button></div>` : ''}
    </div>
    <div class="cmp-kpis">
      ${kpi('Spielzeit', A.total, B.total, c.diff.total, c.diff.pct, fmtDur)}
      ${kpi('Sitzungen', A.sessions, B.sessions, A.sessions - B.sessions, pctOf(A.sessions, B.sessions), num)}
      ${kpi('Spieltage', A.play_days, B.play_days, A.play_days - B.play_days, pctOf(A.play_days, B.play_days), num)}
      ${kpi('Im Schnitt pro Spieltag', A.per_play_day, B.per_play_day, A.per_play_day - B.per_play_day, pctOf(A.per_play_day, B.per_play_day), fmtDur)}
    </div>
    <div class="card"><div class="card-head"><h2>Spiele im Vergleich</h2><div class="meta"><span class="swatch" style="background:var(--accent)"></span>${esc(r.la)}&emsp;<span class="swatch" style="background:var(--s-other)"></span>${esc(r.lb)}</div></div>
      ${c.games.length ? `<div class="chart" id="chart-compare"></div>
      <table class="table cmp-table"><thead><tr><th>Spiel</th><th class="r">${esc(r.la)}</th><th class="r">${esc(r.lb)}</th><th class="r">Differenz</th></tr></thead><tbody>
      ${c.games.map(g => `<tr><td><a href="#/spiele/${g.id}">${esc(g.name)}</a></td><td class="r">${esc(fmtDur(g.a))}</td><td class="r">${esc(fmtDur(g.b))}</td>
        <td class="r">${diffHtml(g.diff, g.pct, fmtDur)}</td></tr>`).join('')}</tbody></table>`
      : '<div class="empty">In beiden Zeiträumen wurde nichts gespielt.</div>'}</div>
    <div class="cmp-tops">${topList(A, 'Top-Spiele: ' + r.la)}${topList(B, 'Top-Spiele: ' + r.lb)}</div>
  </div>`;
  wireCovers(main);
  state.redraw = () => { const el = $('#chart-compare'); if (el) compareChart(el, c.games); };
  state.redraw();
  $$('#cmp-kind button').forEach(b => b.addEventListener('click', () => {
    state.cmpKind = b.dataset.v; save('cmpKind', b.dataset.v);
    renderCompare();
  }));
  const go = $('#cmp-go');
  if (go) go.addEventListener('click', () => {
    const v = id => $(id).value;
    const vals = ['#cmp-a-from', '#cmp-a-to', '#cmp-b-from', '#cmp-b-to'].map(v);
    if (vals.some(x => !/^\d{4}-\d{2}-\d{2}$/.test(x))) { toast('Bitte alle vier Daten angeben.', true); return; }
    if (vals.some(x => x < '2000-01-01' || x > '2100-12-31')) { toast('Bitte Daten zwischen 2000 und 2100 wählen.', true); return; }
    if (vals[1] < vals[0] || vals[3] < vals[2]) { toast('Ein Zeitraum endet vor seinem Beginn.', true); return; }
    state.cmpCustom = { a: [vals[0], vals[1]], b: [vals[2], vals[3]] };
    save('cmpCustom', JSON.stringify(state.cmpCustom));
    renderCompare();
  });
}

/* ================================================================ Einstellungen */
async function renderSettings() {
  const key = location.hash;
  const st = await api('settings');
  if (!isCurrent(key)) return;
  main.innerHTML = `<div class="page">
    <div class="page-head"><div><h1>Einstellungen</h1><div class="sub">NovaTally ${esc(st.version)}${st.demo ? ', Demo-Modus' : ''}</div></div></div>
    ${st.tracker_note ? `<div class="banner">${esc(st.tracker_note)}</div>` : ''}
    <div class="settings">
      <div class="col">
        <div class="card"><div class="card-head"><h2>Allgemein</h2></div>
          <div class="set-row"><div><div class="t">Mit Windows starten</div><div class="d">${st.autostart_supported ? 'NovaTally startet unauffällig im Infobereich.' : 'Nur in der Windows-Version verfügbar.'}</div></div>
            <label class="switch"><input type="checkbox" id="set-autostart" ${st.autostart ? 'checked' : ''} ${st.autostart_supported ? '' : 'disabled'}><span></span></label></div>
          <div class="set-row"><div><div class="t">Tracking pausieren</div><div class="d">Solange pausiert, wird keine Spielzeit erfasst.</div></div>
            <label class="switch"><input type="checkbox" id="set-paused" ${st.paused ? 'checked' : ''}><span></span></label></div>
          <div class="set-row"><div><div class="t">Spiel im Tray-Symbol zeigen</div><div class="d">Beim Darüberfahren zeigt das Symbol, was gerade läuft und wie lange schon.</div></div>
            <label class="switch"><input type="checkbox" id="set-tray-game" ${st.tray_show_game ? 'checked' : ''}><span></span></label></div>
          <div class="set-row"><div><div class="t">Pausen-Erinnerung</div><div class="d">Nach so vielen Stunden am Stück erinnert eine Windows-Benachrichtigung an eine Pause – einmal pro Sitzung.</div></div>
            <div class="seg" id="set-break">${[[0, 'Aus'], [1, '1 h'], [2, '2 h'], [3, '3 h'], [4, '4 h']].map(([v, l]) => `<button data-v="${v}" class="${st.break_reminder_hours === v ? 'active' : ''}">${l}</button>`).join('')}</div></div>
          <div class="set-row"><div><div class="t">Wochenrückblick</div><div class="d">Zeigt zu Wochenbeginn einmal die Vorwoche in der Übersicht.</div></div>
            <label class="switch"><input type="checkbox" id="set-weekly" ${st.weekly_review ? 'checked' : ''}><span></span></label></div>
          <div class="set-row"><div><div class="t">Jahresrückblick</div><div class="d">Weist im Dezember (und im Januar fürs Vorjahr) einmal auf „Dein Spielejahr“ hin. Über die Übersicht jederzeit aufrufbar.</div></div>
            <label class="switch"><input type="checkbox" id="set-yearly" ${st.yearly_review ? 'checked' : ''}><span></span></label></div>
          <div class="set-row"><div><div class="t">Status automatisch anpassen</div><div class="d">Startest du ein Spiel mit Status „Backlog“ oder „Pausiert“, wird es zu „Spiele ich gerade“.</div></div>
            <label class="switch"><input type="checkbox" id="set-status-auto" ${st.status_auto ? 'checked' : ''}><span></span></label></div>
          <div class="set-row"><div><div class="t">Design</div><div class="d">Dunkel, hell oder wie Windows.</div></div>
            <div class="seg" id="set-theme">${[['system', 'System'], ['dark', 'Dunkel'], ['light', 'Hell']].map(([v, l]) => `<button data-v="${v}" class="${st.theme === v ? 'active' : ''}">${l}</button>`).join('')}</div></div>
        </div>
        <div class="card" id="limits-card"><div class="card-head"><h2>Ziele und Limits</h2></div>
          <div class="set-row"><div><div class="t">Wochenlimit für alle Spiele</div><div class="d">Spielzeit pro Woche (Montag bis Sonntag). Die Übersicht zeigt den Stand: grün, ab 80 % gelb, darüber rot. Leer = aus.</div></div>
            <div class="row-btns"><span class="hours-in"><input class="input" id="set-limit-total" inputmode="decimal" placeholder="aus" value="${hoursValue(st.weekly_limit_total)}"> Std</span><button class="btn" id="set-limit-save">Speichern</button></div></div>
          <div class="set-row"><div><div class="t">Hinweis im Tray</div><div class="d">Einmal pro Woche bei 80 % und einmal beim Überschreiten eines Limits eine Windows-Benachrichtigung.</div></div>
            <label class="switch"><input type="checkbox" id="set-limit-notify" ${st.limit_notify ? 'checked' : ''}><span></span></label></div>
          <p class="help" style="margin:10px 0 0">Limits und Ziele für einzelne Spiele stellst du auf der Spielseite ein.</p>
        </div>
        <div class="card"><div class="card-head"><h2>Spiel manuell hinzufügen</h2></div>
          <p class="help">Ein Spiel wird nicht erkannt? Starte es, lade die Liste der laufenden Programme und füge es hinzu.</p>
          <button class="btn" id="load-procs">Laufende Programme anzeigen</button>
          <div class="list proc-list" id="proc-list"></div>
          <div class="add-row"><input class="input" id="exe-path" placeholder="oder Pfad zur EXE, z. B. D:\\Spiele\\MeinSpiel\\game.exe"><button class="btn" id="add-exe">Hinzufügen</button></div>
        </div>
        <div class="card"><div class="card-head"><h2>Eigene Spieleordner</h2></div>
          <p class="help">Jeder Unterordner eines solchen Ordners zählt als ein Spiel.</p>
          <div class="list" id="folder-list">${st.extra_folders.length ? st.extra_folders.map((f, i) => `<div class="list-item"><div class="grow path">${esc(f)}</div><button class="btn small ghost" data-rm="${i}">Entfernen</button></div>`).join('') : '<div class="muted">Keine eigenen Ordner.</div>'}</div>
          <div class="add-row"><input class="input" id="folder-path" placeholder="z. B. D:\\Spiele"><button class="btn" id="add-folder">Ordner hinzufügen</button></div>
        </div>
      </div>
      <div class="col">
        <div class="card" id="update-card"><div class="card-head"><h2>Updates</h2><div class="meta">installiert: ${esc(st.version)}</div></div>
          <p class="help">${{
            exe: 'Lädt die neue NovaTally.exe aus den GitHub-Releases, prüft die Prüfsumme und startet neu.',
            git: 'Holt den neuen Stand per <code>git pull</code> aus GitHub und startet neu.',
            setup: 'Lädt den neuen Installer aus den GitHub-Releases, prüft die Prüfsumme und führt ihn aus. NovaTally startet danach wieder.',
            manual: 'Bei dieser Installation wird nur geprüft – die neue Version lädst du selbst unter Releases herunter.',
          }[st.update_mode] || ''}</p>
          <div class="update-actions"><button class="btn" id="update-check" ${st.demo ? 'disabled' : ''}>Nach Updates suchen</button>
            <a class="btn ghost" href="${esc(st.releases_url)}" target="_blank" rel="noopener">Alle Versionen</a></div>
          <div id="update-result"></div>
          <div class="set-row"><div><div class="t">Beim Start automatisch suchen</div><div class="d">Fragt dafür bei github.com nach. Standardmäßig aus – sonst bleibt alles lokal.</div></div>
            <label class="switch"><input type="checkbox" id="set-update-auto" ${st.update_auto ? 'checked' : ''} ${st.demo ? 'disabled' : ''}><span></span></label></div>
        </div>
        <div class="card"><div class="card-head"><h2>Ausgeschlossene Spiele</h2></div>
          <div class="list">${st.ignored.length ? st.ignored.map(g => `<div class="list-item">${coverHtml(g, 'mini')}<div class="grow"><div class="t">${esc(g.name)}</div></div><button class="btn small" data-unhide="${g.id}">Wieder erfassen</button></div>`).join('') : '<div class="muted">Keine ausgeschlossenen Spiele. Programme, die fälschlich als Spiel zählen (z. B. eine Wallpaper-App), schließt du auf ihrer Spielseite oder unten bei den erkannten Bibliotheken aus.</div>'}</div>
        </div>
        <div class="card"><div class="card-head"><h2>Daten</h2></div>
          <div class="set-row"><div><div class="t">CSV-Export</div><div class="d">Alle Sitzungen als Tabelle (Excel-kompatibel).</div></div><button class="btn" id="export">Exportieren</button></div>
          <div class="set-row"><div><div class="t">Steam-Spielzeit von vorher</div><div class="d" id="steam-info">${steamText(st.steam_import)}</div></div>
            <div class="row-btns"><button class="btn" id="steam-import" ${st.steam_import.available ? '' : 'disabled'}>Übernehmen</button>
            <button class="btn ghost" id="steam-remove" ${st.steam_import.count ? '' : 'hidden'}>Entfernen</button></div></div>
          <div class="set-row"><div style="min-width:0"><div class="t">Sicherungen</div><div class="d" id="backup-info">${backupText(st.backup)}</div><div class="path">${esc(st.backup.dir)}</div></div><button class="btn" id="backup-now">Jetzt sichern</button></div>
          <div class="set-row"><div style="min-width:0"><div class="t">Datenordner</div><div class="path">${esc(st.data_dir)}</div></div></div>
          <div class="set-row"><div><div class="t">Datenschutz</div><div class="d">Alles bleibt lokal auf diesem PC. Aus dem Internet kommen nur Steam-Coverbilder und – wenn du danach suchst – Updates von GitHub.</div></div></div>
        </div>
        <div class="card"><div class="card-head"><h2>Erkannte Bibliotheken</h2><div class="meta">${st.library_total} installierte Spiele</div></div>
          ${st.libraries.length ? st.libraries.map(l => `<details class="lib"><summary><span>${esc(l.label)}</span><span class="count">${l.count}</span></summary><div class="lib-games">${l.games.map(x => `<div class="lib-game${x.ignored ? ' off' : ''}"><span>${esc(x.name)}</span><button class="btn small ghost" data-libkey="${esc(x.key)}" data-ignored="${x.ignored ? 1 : 0}">${x.ignored ? 'Wieder erfassen' : 'Ausschließen'}</button></div>`).join('')}</div></details>`).join('')
            : '<div class="muted">Keine Spielebibliotheken gefunden.</div>'}
        </div>
      </div>
    </div></div>`;
  wireCovers(main);

  const post = async (body, msg) => { const r = await act(() => api('settings', body), msg); refreshStatus(); return r; };
  $('#set-autostart').addEventListener('change', e => post({ autostart: e.target.checked }, e.target.checked ? 'Autostart eingeschaltet' : 'Autostart ausgeschaltet').then(r => { if (!r) route(); }));
  $('#set-update-auto').addEventListener('change', e => post({ update_auto: e.target.checked }, e.target.checked ? 'Sucht beim Start nach Updates' : 'Keine automatische Suche'));
  $('#update-check').addEventListener('click', () => checkForUpdate());
  $('#set-paused').addEventListener('change', e => post({ paused: e.target.checked }, e.target.checked ? 'Tracking pausiert' : 'Tracking läuft wieder'));
  $('#set-weekly').addEventListener('change', e => post({ weekly_review: e.target.checked }, e.target.checked ? 'Wochenrückblick eingeschaltet' : 'Wochenrückblick ausgeschaltet'));
  $('#set-limit-notify').addEventListener('change', e => post({ limit_notify: e.target.checked }, e.target.checked ? 'Hinweis bei Limits eingeschaltet' : 'Kein Hinweis bei Limits'));
  $('#set-limit-save').addEventListener('click', async () => {
    const raw = $('#set-limit-total').value.trim();
    if (raw === hoursValue(st.weekly_limit_total)) { toast('Nichts geändert'); return; }
    const sec = parseHours(raw);
    if (!isFinite(sec)) { toast('Bitte Stunden als Zahl angeben, z. B. 15', true); return; }
    const r = await post({ weekly_limit_total: sec }, sec ? `Wochenlimit: ${fmtDur(sec)}` : 'Wochenlimit aus');
    if (r) { st.weekly_limit_total = r.weekly_limit_total; $('#set-limit-total').value = hoursValue(r.weekly_limit_total); }
  });
  $('#set-status-auto').addEventListener('change', e => post({ status_auto: e.target.checked }, e.target.checked ? 'Status passt sich beim Spielen an' : 'Status bleibt, wie du ihn setzt'));
  $('#set-yearly').addEventListener('change', e => post({ yearly_review: e.target.checked }, e.target.checked ? 'Jahresrückblick eingeschaltet' : 'Jahresrückblick ausgeschaltet'));
  $('#set-tray-game').addEventListener('change', e => post({ tray_show_game: e.target.checked }, e.target.checked ? 'Tray-Symbol zeigt das laufende Spiel' : 'Tray-Symbol zeigt kein Spiel'));
  $$('#set-break button').forEach(b => b.addEventListener('click', async () => {
    const hours = +b.dataset.v;
    if (await post({ break_reminder_hours: hours }, hours ? `Erinnert nach ${hours} ${hours === 1 ? 'Stunde' : 'Stunden'} am Stück an eine Pause` : 'Pausen-Erinnerung aus')) {
      $$('#set-break button').forEach(x => x.classList.toggle('active', x === b));
    }
  }));
  $$('#set-theme button').forEach(b => b.addEventListener('click', async () => {
    $$('#set-theme button').forEach(x => x.classList.toggle('active', x === b));
    await post({ theme: b.dataset.v });
  }));
  $$('[data-unhide]').forEach(b => b.addEventListener('click', async () => {
    await act(() => api(`game/${b.dataset.unhide}/ignore`, { ignored: false }), 'Wird wieder erfasst');
    route();
  }));
  $$('[data-libkey]').forEach(b => b.addEventListener('click', async ev => {
    ev.preventDefault();
    const ignored = b.dataset.ignored !== '1';
    const r = await act(() => api('library/ignore', { key: b.dataset.libkey, ignored }), ignored ? 'Ausgeschlossen' : 'Wird wieder erfasst');
    if (!r) return;
    // nur diese Zeile umschalten, damit die aufgeklappte Liste offen bleibt
    b.dataset.ignored = ignored ? '1' : '0';
    b.textContent = ignored ? 'Wieder erfassen' : 'Ausschließen';
    b.parentElement.classList.toggle('off', ignored);
  }));
  const setFolders = async folders => { if (await post({ extra_folders: folders }, 'Ordner gespeichert')) route(); };
  $$('[data-rm]').forEach(b => b.addEventListener('click', () => setFolders(st.extra_folders.filter((_, i) => i !== +b.dataset.rm))));
  $('#add-folder').addEventListener('click', () => {
    const v = $('#folder-path').value.trim();
    if (v) setFolders(st.extra_folders.concat([v]));
  });
  const addGame = async (exe, suggested) => {
    const name = await openModal({ title: 'Spiel hinzufügen', text: exe, value: suggested, okLabel: 'Hinzufügen' });
    if (!name) return;
    const r = await act(() => api('games/add', { exe, name }), `„${name}“ wird ab jetzt erfasst`);
    if (r) route();
  };
  $('#add-exe').addEventListener('click', () => {
    const exe = $('#exe-path').value.trim().replace(/^"|"$/g, '');
    if (exe) addGame(exe, exe.split(/[\\/]/).pop().replace(/\.exe$/i, ''));
  });
  $('#load-procs').addEventListener('click', async () => {
    const box = $('#proc-list');
    box.innerHTML = '<div class="muted">Lade …</div>';
    const r = await act(() => api('processes'));
    if (!r) { box.innerHTML = ''; return; }
    if (!r.available) { box.innerHTML = '<div class="muted">Die Prozessliste ist nur verfügbar, wenn die Erkennung läuft.</div>'; return; }
    box.innerHTML = r.processes.length ? r.processes.map((p, i) => `<div class="list-item"><div class="grow"><div class="t">${esc(p.title)}${p.tracked ? ` <span class="badge">${p.game ? 'erkannt: ' + esc(p.game) : 'bereits erfasst'}</span>` : ''}</div><div class="d" title="${esc(p.exe)}">${esc(p.exe)}</div></div>
      ${p.tracked ? '' : `<button class="btn small" data-proc="${i}">Hinzufügen</button>`}</div>`).join('') : '<div class="muted">Keine passenden Programme gefunden.</div>';
    $$('[data-proc]', box).forEach(b => b.addEventListener('click', () => { const p = r.processes[+b.dataset.proc]; addGame(p.exe, p.title); }));
  });
  const showSteam = si => {
    $('#steam-info').innerHTML = steamText(si);
    $('#steam-remove').hidden = !si.count;
  };
  $('#steam-import').addEventListener('click', async () => {
    const r = await act(() => api('steam/import', {}));
    if (!r) return;
    showSteam(r.steam_import);
    toast(r.stored ? `Steam-Spielzeit für ${r.stored} ${r.stored === 1 ? 'Spiel' : 'Spiele'} übernommen (${r.known} davon schon in NovaTally${r.added ? `, ${r.added} neu in der Sammlung` : ''})`
      : 'Steam meldet keine Spielzeit aus der Zeit vor NovaTally.');
  });
  $('#steam-remove').addEventListener('click', async () => {
    const ok = await openModal({ title: 'Steam-Spielzeit entfernen?', text: 'Die übernommene Spielzeit von vorher verschwindet von allen Spielseiten. Spiele, die nur durch die Übernahme in die Sammlung kamen und sonst nichts haben (keine Sitzungen, kein Status, kein Ziel, kein Preis), verschwinden mit. Die von NovaTally erfasste Zeit bleibt unverändert. Übernehmen kannst du sie jederzeit erneut.', okLabel: 'Entfernen', danger: true });
    if (!ok) return;
    const r = await act(() => api('steam/import/remove', {}), 'Steam-Spielzeit entfernt');
    if (r) showSteam(r.steam_import);
  });
  $('#backup-now').addEventListener('click', async () => {
    const r = await act(() => api('backup', {}), 'Sicherung angelegt');
    if (r) $('#backup-info').innerHTML = backupText(r.backup);
  });
  $('#export').addEventListener('click', async () => {
    try {
      const res = await fetch('/api/export.csv', { headers: { 'X-NovaTally': '1' } });
      if (!res.ok) throw new Error('Export fehlgeschlagen');
      const blob = await res.blob();
      const cd = res.headers.get('Content-Disposition') || '';
      const m = cd.match(/filename="([^"]+)"/);
      const a = document.createElement('a');
      a.href = URL.createObjectURL(blob);
      a.download = m ? m[1] : 'novatally.csv';
      document.body.appendChild(a); a.click(); a.remove();
      setTimeout(() => URL.revokeObjectURL(a.href), 5000);
      toast('CSV-Datei wird heruntergeladen');
    } catch (e) { toast(e.message, true); }
  });
}

function steamText(si) {
  if (!si.available) return 'Im Demo-Modus nicht verfügbar.';
  const what = 'Liest die Spielzeit aus den lokalen Steam-Dateien (ohne Internet) und zeigt sie auf der Spielseite als „vorher gespielt“ – getrennt von der Zeit aus NovaTally. Spiele, die NovaTally noch nicht kennt (auch deinstallierte), kommen dabei in die Sammlung.';
  if (!si.count) return what;
  return `Für ${si.count} ${si.count === 1 ? 'Spiel' : 'Spiele'} übernommen am ${esc(fmtDateShort(si.last))}. Erneut übernehmen aktualisiert die Werte.`;
}
function backupText(b) {
  const last = b.last ? `Letzte: ${esc(fmtDate(b.last, true))}, ${fmtTime(b.last)} Uhr` : 'Noch keine Sicherung';
  return `Einmal täglich automatisch, die letzten ${b.keep} bleiben erhalten. ${last} (${b.count} vorhanden).`;
}

/* ================================================================ Kopie statt Installation */
function renderCopyBanner(copy) {
  const el = $('#copy-banner');
  if (!copy) { el.hidden = true; return; }
  if (!el.hidden && el.dataset.path === copy.running) return;
  el.dataset.path = copy.running;
  el.innerHTML = `<div><b>Du benutzt eine Kopie von NovaTally</b> aus <span class="path">${esc(copy.running)}</span>.
    Installiert ist NovaTally unter <span class="path">${esc(copy.installed)}</span> – diese Version startet auch mit Windows.</div>
    <button class="btn primary small" id="copy-switch">Installierte Version starten</button>`;
  el.hidden = false;
  $('#copy-switch').addEventListener('click', async () => {
    const r = await act(() => api('copy/switch', {}), 'Wechsle zur installierten Version …');
    if (r) setTimeout(() => location.reload(), 6000);
  });
}

/* ================================================================ Updates */
async function checkForUpdate() {
  const box = $('#update-result'), btn = $('#update-check');
  if (!box) return;
  btn.disabled = true;
  box.innerHTML = '<div class="update-box muted">Suche nach Updates …</div>';
  try {
    const u = await api('update/check');
    if (!u.newer) {
      box.innerHTML = `<div class="update-box">✓ Du hast die neueste Version (${esc(u.current)}).</div>`;
    } else {
      box.innerHTML = `<div class="update-box new">
        <div class="t">${u.mode === 'git' ? 'Neuer Stand' : 'Neue Version'}: ${esc(u.latest)}</div>
        ${u.notes ? `<div class="update-notes">${esc(u.notes)}</div>` : ''}
        <div class="update-actions">${u.installable
          ? '<button class="btn primary" id="update-install">Jetzt aktualisieren</button>'
          : `<a class="btn primary" href="${esc(u.url)}" target="_blank" rel="noopener">Zum Download</a>`}</div></div>`;
      const inst = $('#update-install');
      if (inst) inst.addEventListener('click', () => installUpdate(u));
    }
    refreshStatus();
  } catch (e) {
    box.innerHTML = `<div class="update-box error">${esc(e.message)}</div>`;
  } finally {
    btn.disabled = false;
  }
}

async function installUpdate(u) {
  const ok = await openModal({
    title: u.mode === 'git' ? 'Neuen Stand holen?' : `Auf ${u.latest} aktualisieren?`,
    text: u.mode === 'git'
      ? 'NovaTally holt den neuen Stand per git pull und startet danach neu. Laufende Sitzungen werden vorher gespeichert.'
      : 'NovaTally lädt die neue Version, prüft die Prüfsumme und startet danach neu. Laufende Sitzungen werden vorher gespeichert.',
    okLabel: 'Aktualisieren',
  });
  if (!ok) return;
  const box = $('#update-result');
  box.innerHTML = '<div class="update-box muted">Lade und installiere … das dauert einen Moment.</div>';
  try {
    const r = await api('update/install', {});
    if (r.installer) {
      box.innerHTML = '<div class="update-box">Der Installer läuft. NovaTally beendet sich jetzt und startet nach der Installation wieder.</div>';
      return;
    }
    if (!r.restarting) { box.innerHTML = '<div class="update-box">Installiert. Bitte NovaTally neu starten.</div>'; return; }
    box.innerHTML = '<div class="update-box muted">NovaTally startet neu …</div>';
    // warten, bis die neue Version antwortet, dann die Seite neu laden
    const old = state.status && state.status.version;
    let wentDown = false;
    for (let i = 0; i < 60; i++) {
      await new Promise(res => setTimeout(res, 1000));
      try {
        const p = await api('ping');
        // neu laden, sobald die neue Instanz antwortet (neue Version oder nach kurzem Ausfall)
        if (p.version !== old || wentDown || i > 25) { location.reload(); return; }
      } catch (e) { wentDown = true; /* alte Instanz ist weg, neue startet gerade */ }
    }
    box.innerHTML = '<div class="update-box error">Die neue Version antwortet nicht. Bitte NovaTally manuell starten.</div>';
  } catch (e) {
    box.innerHTML = `<div class="update-box error">${esc(e.message)}</div>`;
  }
}

/* ================================================================ Start */
let resizeTimer = null;
addEventListener('resize', () => { clearTimeout(resizeTimer); resizeTimer = setTimeout(() => state.redraw && state.redraw(), 120); });
addEventListener('hashchange', route);
if (window.matchMedia) matchMedia('(prefers-color-scheme: light)').addEventListener('change', () => state.redraw && state.redraw());
applyTheme(null);
refreshStatus().then(route);
setInterval(() => { if (!document.hidden) refreshStatus(); }, 5000);  // versteckt: nicht nachfragen
document.addEventListener('visibilitychange', () => { if (!document.hidden) refreshStatus(); });
setInterval(tickTimers, 1000);
