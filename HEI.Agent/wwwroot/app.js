// The review page, laid out like File Explorer: drives, a folder tree, and the duplicates of the
// folder you're in. Plain DOM, no build step. Every string from the agent goes in as text, never HTML.
'use strict';

const token = document.querySelector('meta[name="agent-token"]').content;
const $ = (id) => document.getElementById(id);
const SEP = '\\';
const PAGE = 8;

let state = null;
let route = parseRoute();
let groupsShown = PAGE;
let groupFilter = 'copies';
let sortBy = { key: 'reclaim', desc: true };
const checks = new Map();      // group key -> Set of checked paths (the user's edits survive refreshes)
const listings = new Map();   // folder path (lower case, + '|all') -> /api/tree answer, a promise from when it's asked (see listing)
const expanded = new Map();   // lower-case folder path -> the folder's path, for each folder open in the tree
const showAll = new Set();    // lower-case folder paths showing their empty subfolders too
const exemptOpen = new Set(); // lower-case folder paths whose exempt subfolders are unfolded
const folderSizes = new Map(); // lower-case folder path -> its size on disk, from /api/sizes (see askSizes)
const FOLD_EXEMPT = 5;        // more exempt subfolders than this fold into one row
const showKeptHere = new Set(); // lower-case folder paths showing the sets that only keep their original there
let devDrivesAsked = false;   // the Dev Drives card was asked for from another page: the home page shows it once drawn (openDevDrives)

const KIND = {
  identical: ['identical', 'Identical copies'],
  copies: ['same', 'Copies of one picture'],
  similar: ['similar', 'Look alike: your call'],
};

// What each file is to the kept one (decided by code, see ReportBuilder.Relation).
const RELATION = {
  identical: 'Identical copy',
  smaller: 'Smaller copy',
  compressed: 'More compressed copy',
  resaved: 'Saved again (same picture)',
  edited: 'Edited version',
  variant: 'Edited, cropped, flipped, or a similar shot',
  original: 'Smaller, but may be the original: your call',
  wording: 'Looks the same, but its words differ: your call',
};

// ---------------------------------------------------------------- icons

const ICONS = {
  back: [['path', 'M10 3 5 8l5 5', 'stroke']],
  fwd: [['path', 'M6 3l5 5-5 5', 'stroke']],
  up: [['path', 'M8 13V3M3.5 7.5 8 3l4.5 4.5', 'stroke']],
  home: [['path', 'M2 7.6 8 2.6l6 5M3.8 6.2v7.2h8.4V6.2M6.6 13.4V9.8h2.8v3.6', 'stroke']],
  chevron: [['path', 'M6 3l5 5-5 5', 'stroke']],
  sep: [['path', 'M6 4l4 4-4 4', 'stroke']],
  check: [['path', 'M3 8.5 6.5 12 13 4.5', 'stroke']],
  info: [['circle', '8,8,6.5', 'stroke'], ['path', 'M8 7.2V11.5M8 4.6v.2', 'stroke']],
  code: [['path', 'M5.5 4.5 2 8l3.5 3.5M10.5 4.5 14 8l-3.5 3.5', 'stroke']],
  layers: [['path', 'M8 2 2 5l6 3 6-3-6-3zM2 8l6 3 6-3M2 11l6 3 6-3', 'stroke']],
  branch: [['circle', '4.5,3.5,1.5', 'stroke'], ['circle', '4.5,12.5,1.5', 'stroke'], ['circle', '11.5,5,1.5', 'stroke'],
    ['path', 'M4.5 5v6M11.5 6.5c0 3-3.5 3.2-7 4.6', 'stroke']],
  db: [['path', 'M3 4c0-1.1 2.2-2 5-2s5 .9 5 2-2.2 2-5 2-5-.9-5-2zM3 4v8c0 1.1 2.2 2 5 2s5-.9 5-2V4M3 8c0 1.1 2.2 2 5 2s5-.9 5-2', 'stroke']],
  phone: [['rect', '4.5,1.5,7,13,1.6', 'stroke'], ['path', 'M7 12.2h2', 'stroke']],
  clock: [['circle', '8,8,6', 'stroke'], ['path', 'M8 4.8V8l2.3 1.4', 'stroke']],
  gear: [['circle', '8,8,2', 'stroke'],
    ['path', 'M6.9 1.8h2.2l.4 1.8 1.2.7 1.7-.6 1.1 1.9-1.3 1.2v1.4l1.3 1.2-1.1 1.9-1.7-.6-1.2.7-.4 1.8H6.9l-.4-1.8-1.2-.7-1.7.6-1.1-1.9 1.3-1.2V7.3L2.5 6.1l1.1-1.9 1.7.6 1.2-.7z', 'stroke']],
  stack: [['rect', '2,5.5,9,8,1.5', 'stroke'], ['path', 'M5 3.5h7.5a1.5 1.5 0 0 1 1.5 1.5v6', 'stroke']],
  merge: [['circle', '4.5,3.5,1.5', 'stroke'], ['circle', '4.5,12.5,1.5', 'stroke'], ['circle', '11.5,12.5,1.5', 'stroke'],
    ['path', 'M4.5 5v6M4.5 5c0 4.5 3 7.5 5.5 7.5', 'stroke']],
  pull: [['circle', '4.5,3.5,1.5', 'stroke'], ['circle', '4.5,12.5,1.5', 'stroke'], ['circle', '11.5,12.5,1.5', 'stroke'],
    ['path', 'M4.5 5v6M11.5 11V6.5a2 2 0 0 0-2-2H7M8.6 3 7 4.5 8.6 6', 'stroke']],
  pad: [['path', 'M4.8 4.5h6.4a3 3 0 0 1 2.9 3.7l-.6 2.6a1.5 1.5 0 0 1-2.7.6L9.7 10H6.3l-1.1 1.4a1.5 1.5 0 0 1-2.7-.6l-.6-2.6a3 3 0 0 1 2.9-3.7zM5.2 6.4v2.2M4.1 7.5h2.2', 'stroke'],
    ['circle', '10.6,6.9,0.6', 'fill'], ['circle', '11.8,8.1,0.6', 'fill']],
  box: [['path', 'M2.5 5 8 2.5 13.5 5v6L8 13.5 2.5 11zM2.5 5 8 7.5 13.5 5M8 7.5v6', 'stroke']],
  spark: [['path', 'M8 1.8v3M8 11.2v3M1.8 8h3M11.2 8h3M3.6 3.6l2.1 2.1M10.3 10.3l2.1 2.1M3.6 12.4l2.1-2.1M10.3 5.7l2.1-2.1', 'stroke']],
  alert: [['path', 'M8 2 14.5 13.5h-13zM8 6.5v3.2M8 11.6v.2', 'stroke']],
  pause: [['path', 'M6 3.5v9M10 3.5v9', 'stroke']],
  copies: [['rect', '5,5,8.5,8.5,1.5', 'stroke'], ['path', 'M2.5 10.5V4A1.5 1.5 0 0 1 4 2.5h6.5M6.5 12l2-2.3 1.4 1.4 1-1 1.6 1.9', 'stroke']],
  folder: [['path', 'M2 4.5A1.5 1.5 0 0 1 3.5 3h2.8l1.4 1.5h4.8A1.5 1.5 0 0 1 14 6v5.5a1.5 1.5 0 0 1-1.5 1.5h-9A1.5 1.5 0 0 1 2 11.5z', 'stroke']],
  bars: [['path', 'M2.5 13.5h11M4.5 11V8M8 11V4M11.5 11V6.5', 'stroke']],
  bin: [['path', 'M3 4.5h10M6.5 4.5V3h3v1.5M4.5 4.5l.7 9h5.6l.7-9', 'stroke']],
  play: [['path', 'M5.5 3.2v9.6l7.5-4.8z', 'stroke']],
  chip: [['rect', '4,4,8,8,1.5', 'stroke'], ['rect', '6.5,6.5,3,3,0.5', 'fill'],
    ['path', 'M6 1.5V4M10 1.5V4M6 12v2.5M10 12v2.5M1.5 6H4M1.5 10H4M12 6h2.5M12 10h2.5', 'stroke']],
  palette: [['path', 'M8 1.8a6.2 6.2 0 1 0 0 12.4c.9 0 1.5-.6 1.5-1.4 0-.9-.8-1.3-.8-2.1 0-.8.6-1.3 1.4-1.3h1.6a2.5 2.5 0 0 0 2.5-2.5C14.2 4.2 11.5 1.8 8 1.8z', 'stroke'],
    ['circle', '5,7.2,1', 'fill'], ['circle', '7.4,4.6,1', 'fill'], ['circle', '10.6,5.3,1', 'fill'], ['circle', '5.3,10.5,1', 'fill']],
};

// The Developer area's mark: code brackets on an accent tile.
function devIcon(cls) {
  return svg('0 0 40 40', [
    ['rect', '4,6,32,28,6', 'fill', 'var(--accent)'],
    ['path', 'M16 14l-6 6 6 6M24 14l6 6-6 6', 'stroke'],
  ], cls);
}

function svg(viewBox, parts, cls) {
  const s = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
  s.setAttribute('viewBox', viewBox);
  s.setAttribute('aria-hidden', 'true');
  if (cls) s.setAttribute('class', cls);
  for (const [tag, data, mode, fill] of parts) {
    const e = document.createElementNS('http://www.w3.org/2000/svg', tag);
    if (tag === 'path') e.setAttribute('d', data);
    else if (tag === 'circle') { const [cx, cy, r] = data.split(','); e.setAttribute('cx', cx); e.setAttribute('cy', cy); e.setAttribute('r', r); }
    else if (tag === 'rect') { const [x, y, w, h, rx] = data.split(','); e.setAttribute('x', x); e.setAttribute('y', y); e.setAttribute('width', w); e.setAttribute('height', h); e.setAttribute('rx', rx || 0); }
    if (mode === 'stroke') {
      e.setAttribute('fill', 'none'); e.setAttribute('stroke', 'currentColor');
      e.setAttribute('stroke-width', '1.5'); e.setAttribute('stroke-linecap', 'round'); e.setAttribute('stroke-linejoin', 'round');
    } else {
      // Theme colours are CSS variables, which a fill attribute doesn't take everywhere; the style does.
      if (fill && fill.startsWith('var(')) e.style.fill = fill;
      else e.setAttribute('fill', fill || 'currentColor');
    }
    s.append(e);
  }
  return s;
}

const icon = (name, cls) => svg('0 0 16 16', ICONS[name], cls);

// A Windows 11 style folder; exempt folders are grey with a "no entry" mark.
function folderIcon(exempt, cls) {
  const back = exempt ? 'var(--exempt)' : 'var(--folder-dark)';
  const front = exempt ? 'var(--exempt)' : 'var(--folder)';
  const parts = [
    ['path', 'M2 5.5A1.5 1.5 0 0 1 3.5 4h5.2l2 2H20.5A1.5 1.5 0 0 1 22 7.5V18a1.5 1.5 0 0 1-1.5 1.5h-17A1.5 1.5 0 0 1 2 18z', 'fill', back],
    ['path', 'M2 9a1.5 1.5 0 0 1 1.5-1.5h17A1.5 1.5 0 0 1 22 9v9a1.5 1.5 0 0 1-1.5 1.5h-17A1.5 1.5 0 0 1 2 18z', 'fill', front],
  ];
  if (exempt) {
    parts.push(['circle', '17.5,16.5,4.2', 'fill', 'var(--surface)']);
    parts.push(['path', 'M14.8 19.2l5.4-5.4M17.5 13.3a3.2 3.2 0 1 1 0 6.4 3.2 3.2 0 0 1 0-6.4z', 'stroke']);
  }
  const s = svg('0 0 24 24', parts, cls);
  if (exempt) s.style.color = 'var(--muted)';
  return s;
}

function driveIcon(type, cls) {
  if (type === 'folder') return folderIcon(false, cls);
  const body = type === 'removable' ? 'var(--muted)' : 'var(--faint)';
  return svg('0 0 40 40', [
    ['rect', '4,13,32,16,3', 'fill', body],
    ['rect', '4,13,32,11,3', 'fill', 'var(--line)'],
    ['rect', '8,25,6,2,1', 'fill', type === 'network' ? 'var(--accent)' : 'var(--ok)'],
    ['rect', '26,25,6,2,1', 'fill', 'var(--surface)'],
  ], cls);
}

function pcIcon(cls) {
  return svg('0 0 16 16', [
    ['rect', '1.5,2.5,13,9,1.2', 'stroke'],
    ['path', 'M5.5 14h5M8 11.5V14', 'stroke'],
  ], cls);
}

// ---------------------------------------------------------------- helpers

function el(tag, cls, text) {
  const e = document.createElement(tag);
  if (cls) e.className = cls;
  if (text !== undefined && text !== null) e.textContent = String(text);
  return e;
}

// Writes for what a poll redraws in place (the scan's progress, the title bar): each only when the value changed, so a
// poll that finds nothing new touches nothing, and one that does touches just that text, attribute or width.
function setText(node, text) { if (node.textContent !== text) node.textContent = text; }
function setTitle(node, title) { if (node.title !== title) node.title = title; }
function setAttr(node, name, value) {
  if (value === null) { if (node.hasAttribute(name)) node.removeAttribute(name); }
  else if (node.getAttribute(name) !== value) node.setAttribute(name, value);
}
function setWidth(node, width) { if (node.style.width !== width) node.style.width = width; }
function setDisabled(node, disabled) { if (node.disabled !== disabled) node.disabled = disabled; }

function bytes(b) {
  if (b >= 2 ** 40) return (b / 2 ** 40).toFixed(1) + ' TB';
  if (b >= 2 ** 30) return (b / 2 ** 30).toFixed(1) + ' GB';
  if (b >= 2 ** 20) return (b / 2 ** 20).toFixed(1) + ' MB';
  if (b >= 1024) return Math.round(b / 1024) + ' KB';
  return b + ' bytes';
}

const count = (n, one, many) => n.toLocaleString() + ' ' + (n === 1 ? one : many);

function ago(iso) {
  const s = (Date.now() - new Date(iso).getTime()) / 1000;
  if (s < 90) return 'just now';
  if (s < 5400) return Math.round(s / 60) + ' min ago';
  if (s < 129600) return Math.round(s / 3600) + ' h ago';
  return Math.round(s / 86400) + ' days ago';
}

function took(sec) {
  if (sec < 1) return 'under a second';
  if (sec < 60) return Math.round(sec) + ' s';
  const m = Math.floor(sec / 60), s = Math.round(sec % 60);
  if (m < 60) return m + ' min' + (s ? ' ' + s + ' s' : '');
  return Math.floor(m / 60) + ' h ' + (m % 60) + ' min';
}

function duration(sec) {
  const m = Math.floor(sec / 60), s = Math.round(sec % 60);
  return m + ':' + String(s).padStart(2, '0');
}

const key = (p) => trimSep(p).toLowerCase();
function trimSep(p) { return p.length > 3 && p.endsWith(SEP) ? p.slice(0, -1) : p; }
function isUnder(file, folder) {
  const f = trimSep(folder);
  return file.toLowerCase().startsWith((f.endsWith(SEP) ? f : f + SEP).toLowerCase());
}
function sameFolder(a, b) { return key(a) === key(b); }

/** The drive (or extra scanned folder) a path lives on: the card whose root is its longest prefix. */
function cardFor(path) {
  if (!state) return null;
  let best = null;
  for (const d of state.drives) {
    if ((sameFolder(d.root, path) || isUnder(path, d.root)) && (!best || d.root.length > best.root.length)) best = d;
  }
  return best;
}

function parentOf(path) {
  const d = cardFor(path);
  if (!d || sameFolder(d.root, path)) return null;
  const t = trimSep(path);
  const parent = t.slice(0, t.lastIndexOf(SEP));
  return parent.length <= trimSep(d.root).length ? d.root : parent;
}

function nameOf(path) {
  const d = cardFor(path);
  if (d && sameFolder(d.root, path)) return d.name;
  const t = trimSep(path);
  return t.slice(t.lastIndexOf(SEP) + 1);
}

async function post(url, body) {
  const res = await fetch(url, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json', 'X-Agent-Token': token },
    body: body ? JSON.stringify(body) : '{}',
  });
  let data = null;
  try { data = await res.json(); } catch { /* empty body */ }
  if (!res.ok) {
    const err = new Error((data && data.error) || res.status + ' ' + res.statusText);
    err.data = data;
    throw err;
  }
  return data;
}

function showError(msg) {
  $('error').textContent = msg;
  $('error').classList.toggle('hidden', !msg);
}

let noticeTimer = null;
/** A short green line under the title bar after an action, with an optional button; it goes after a while. */
function showNotice(msg, action) {
  const n = $('notice');
  clearTimeout(noticeTimer);
  n.replaceChildren(el('span', null, msg));
  if (action) {
    const b = el('button', 'btn secondary', action.label);
    b.addEventListener('click', () => { n.classList.add('hidden'); action.run(); });
    n.append(b);
  }
  n.classList.remove('hidden');
  noticeTimer = setTimeout(() => n.classList.add('hidden'), 12000);
}

/** One action on a whole folder: its sets share this id, so History lists them as one row. */
function batchId() {
  return [...crypto.getRandomValues(new Uint8Array(8))].map((b) => b.toString(16).padStart(2, '0')).join('');
}

/** The title bar's button: Scan now, or Stop scan while one runs. */
async function scanNow() {
  const running = state && state.scan.running;
  try { await post(running ? '/api/scan/stop' : '/api/scan'); refresh(true); } catch (e) { showError(e.message); }
}

// ---------------------------------------------------------------- the page's own questions

// The page asks in its own dialog, never in the browser's windows: askDialog(text, { title, ok, cancel, danger }) for a
// question, answered true for its OK button and false for Cancel, and askTextDialog(text, value, { title, ok, cancel })
// for one with a line to type in, answered with what's typed there, or null for Cancel. Each is the card of a game's
// Uninstall dialog over the page, held the same way: the page under it inert, focus moved in and kept there (Tab goes
// round its line and buttons), Esc answering Cancel, and focus back where it was afterwards. A danger question (what can't
// be got back: deleted for good, from the cloud too, forgotten) has its OK in the alert colour, and Cancel has the focus.
// Questions asked together wait their turn, oldest first, and going to another page answers Cancel to them all: a
// question belongs to the page it was asked on.
const questions = [];     // asked and not yet answered, the one showing first: { text, o, value, done }
let questionShown = null; // the one showing: { box, keydown, held, back, input, q }
let questionIds = 0;      // each dialog's own ids, for its title and text

function askDialog(text, o) {
  return askQuestion(text, o, null);
}

function askTextDialog(text, value, o) {
  return askQuestion(text, o, value === undefined || value === null ? '' : String(value));
}

function askQuestion(text, o, value) {
  return new Promise((done) => {
    questions.push({ text: text || '', o: o || {}, value, done });
    if (!questionShown) showQuestion();
  });
}

function showQuestion() {
  const q = questions[0];
  if (!q) return;
  const n = ++questionIds;
  const box = el('div', 'modal ask');
  box.setAttribute('role', 'alertdialog');
  box.setAttribute('aria-modal', 'true');
  const card = el('div', 'tour-card');
  if (q.o.title) {
    const title = el('h2', null, q.o.title);
    title.id = 'ask-title-' + n;
    box.setAttribute('aria-labelledby', title.id);
    card.append(title);
  } else box.setAttribute('aria-label', 'Question');
  let text = null;
  if (q.text) {
    text = el('p', 'ask-text', q.text);
    text.id = 'ask-text-' + n;
    box.setAttribute('aria-describedby', text.id);
    card.append(text);
  }
  let input = null;
  if (q.value !== null) {
    input = el('input', 'ask-input');
    input.type = 'text';
    input.value = q.value;
    input.spellcheck = false;
    if (text) input.setAttribute('aria-labelledby', text.id);
    else input.setAttribute('aria-label', q.o.title || 'Answer');
    card.append(input);
  }
  const buttons = el('div', 'tour-buttons');
  const cancel = el('button', 'btn secondary', q.o.cancel || 'Cancel');
  cancel.type = 'button';
  cancel.addEventListener('click', () => answerQuestion(false));
  const ok = el('button', 'btn' + (q.o.danger ? ' danger' : ''), q.o.ok || 'OK');
  ok.type = 'button';
  ok.addEventListener('click', () => answerQuestion(true));
  buttons.append(cancel, ok);
  card.append(buttons);
  box.append(card);
  const stops = input ? [input, cancel, ok] : [cancel, ok];
  const keydown = (e) => {
    if (e.key === 'Escape') {
      e.preventDefault();
      e.stopPropagation();
      answerQuestion(false);
    } else if (e.key === 'Enter' && input && e.target === input && !e.isComposing) {
      e.preventDefault();
      answerQuestion(true);
    } else if (e.key === 'Tab') {
      const at = stops.indexOf(document.activeElement);
      if (e.shiftKey ? at <= 0 : at < 0 || at === stops.length - 1) {
        e.preventDefault();
        stops[e.shiftKey ? stops.length - 1 : 0].focus();
      }
    }
  };
  document.addEventListener('keydown', keydown, true);
  const back = document.activeElement;
  const held = [...document.body.children].filter((c) => !c.inert);
  for (const c of held) c.inert = true;
  document.body.append(box);
  questionShown = { box, keydown, held, back, input, q };
  if (input) {
    input.focus();
    input.select();
  } else (q.o.danger ? cancel : ok).focus();
}

/** Closes the question showing with its answer (true for OK), and shows the next one waiting. */
function answerQuestion(yes) {
  const shown = questionShown;
  if (!shown) return;
  questionShown = null;
  questions.shift();
  document.removeEventListener('keydown', shown.keydown, true);
  for (const c of shown.held) c.inert = false;
  shown.box.remove();
  if (shown.back && shown.back.isConnected && shown.back.focus) shown.back.focus();
  shown.q.done(shown.input ? (yes ? shown.input.value : null) : yes);
  showQuestion();
}

/** Going to another page: Cancel to the question showing and to every one waiting. */
function dropQuestions() {
  while (questionShown) answerQuestion(false);
}

// ---------------------------------------------------------------- the agent: pause, resume, start

// Whether Heiward scans on its own. Paused (scheduled scans skip themselves for a while), its scan task
// gone or disabled in Task Scheduler, or Heiward not running at all (this page then can't reach it): a
// banner says so, with the button that fixes it.
async function pauseScans(minutes) {
  try { await post('/api/agent/pause', { minutes }); refresh(true); } catch (e) { showError(e.message); }
}

async function resumeScans() {
  try { await post('/api/agent/resume'); refresh(true); } catch (e) { showError(e.message); }
}

async function startSchedule() {
  try { await post('/api/agent/schedule'); refresh(true); } catch (e) { showError(e.message); }
}

/** "Scan by itself": a new install's first scan starts with the next scheduled scan, not now. */
async function firstScanByItself() {
  try { await post('/api/first-scan/auto'); refresh(true); } catch (e) { showError(e.message); }
}

/** Whether "Scan by itself" can be offered: scheduled scans are on (a development build has none). */
const scansByItself = (s) => !!(s.schedule && s.schedule.everyMinutes > 0);

/**
 * One banner at a time; rebuilt only when it says something else, so a poll doesn't steal the focus. action: a
 * [label, run] pair, or a list of them (the first is the main one).
 */
function showAgentBanner(text, action, down) {
  const banner = $('agent-banner');
  banner.classList.toggle('hidden', !text);
  banner.classList.toggle('down', !!down);
  const actions = !action ? [] : Array.isArray(action[0]) ? action : [action];
  const key = text ? text + '|' + actions.map((a) => a[0]).join('|') : '';
  if (banner.dataset.key === key) return;
  banner.dataset.key = key;
  if (!text) { banner.replaceChildren(); return; }
  const parts = [el('span', null, text)];
  actions.forEach(([label, run], i) => {
    const cls = i === 0 ? 'btn' : 'btn secondary';
    const b = typeof run === 'string' ? el('a', cls, label) : el('button', cls, label);
    if (typeof run === 'string') b.href = run;
    else b.addEventListener('click', run);
    parts.push(b);
  });
  banner.replaceChildren(...parts);
}

function renderAgent(s) {
  const a = s.agent;
  const btn = $('pause-btn');
  const label = a.paused ? 'Resume scans' : 'Pause scans';
  const glyph = a.paused ? 'play' : 'pause';
  if (btn.dataset.icon !== glyph) {
    btn.dataset.icon = glyph;
    btn.replaceChildren(icon(glyph));
  }
  setTitle(btn, a.paused ? 'Resume scans (paused ' + a.pausedText + ')' : label);
  setAttr(btn, 'aria-label', label);
  setAttr(btn, 'aria-haspopup', a.paused ? 'false' : 'menu');
  setAttr(btn, 'aria-pressed', String(a.paused));
  setDisabled(btn, !!s.setup.needed);
  // The setup's window, its Done too until Open Heiward, and the uninstall's: no banner over them.
  if (setupShowing(s) || uninstallShowing()) showAgentBanner(null);
  else if (a.paused) {
    showAgentBanner('Scans are paused ' + a.pausedText + ': scheduled scans skip themselves. Scan now still works.', ['Resume scans', resumeScans]);
  } else if (a.firstScanWaits && !s.scan.running) {
    // A new install scans nothing until the person says. The tour's last step asks the same, so while the tour shows, or
    // is about to open by itself, this waits for its end (tour.js, tourHolds); skipped, or left with Later, it asks here.
    if (typeof tourHolds === 'function' && tourHolds()) showAgentBanner(null);
    else showAgentBanner(scansByItself(s)
      ? 'Heiward\'s first scan waits for you. Scan now starts it at full speed; or let it scan by itself: the first runs with the next scheduled scan, ' + s.schedule.text + '.'
      : 'Heiward\'s first scan waits for you: Scan now starts it.',
    scansByItself(s) ? [['Scan now', scanNow], ['Scan by itself', firstScanByItself]] : ['Scan now', scanNow]);
  } else if (a.scheduleMissing) {
    showAgentBanner('Scheduled scans aren\'t running: Heiward\'s scan task is missing, or turned off in Task Scheduler.', ['Turn them back on', startSchedule]);
  } else if (a.dev) {
    showAgentBanner('A development build: it doesn\'t scan on a schedule, and keeps apart from the installed Heiward. Scan now works.');
  } else showAgentBanner(null);
  renderSettling(a.firstRound);
}

/** The manor's door, footsteps walking up to it: the settling-in drawing, as the Steward's kit draws it. */
const SETTLING_SVG = '<svg class="settling-mark" viewBox="0 0 44 28" width="44" height="28" aria-hidden="true"><path class="st-house" d="M24 26V11l9-7 9 7v15z"/><path class="st-door" d="M30 26v-7.5a3 3 0 0 1 6 0V26"/><circle class="st-step st-s1" cx="4" cy="23.5" r="1.4"/><circle class="st-step st-s2" cx="10" cy="21.5" r="1.4"/><circle class="st-step st-s3" cx="16" cy="23.5" r="1.4"/><circle class="st-step st-s4" cx="22" cy="21.5" r="1.4"/><path class="st-ground" d="M1 26.5h42"/></svg>';

/**
 * Settling into the manor: while its first scan waits its turn among the agents' first rounds, or runs (FirstRound),
 * the words the Steward's kit gives every agent (settlingText), Heiward's first round being a scan of every drive.
 */
function renderSettling(first) {
  const banner = $('settling-banner');
  const text = first === 'waiting'
    ? 'Heiward is new to the manor and waits their turn at the door: newcomers do their first rounds one at a time, so this PC is never swamped. They start as soon as the one before them has finished.'
    : first === 'running'
      ? 'Heiward is learning the lay of the land in their first scan: scanning every drive for the first time, at full speed while they have their turn. It takes longer than the scans after it, which only look at what changed.'
      : null;
  banner.classList.toggle('hidden', !text);
  if (banner.dataset.key === (text || '')) return;
  banner.dataset.key = text || '';
  if (!text) { banner.replaceChildren(); return; }
  banner.innerHTML = SETTLING_SVG;
  const words = el('span');
  words.append(el('strong', null, 'Settling into the manor'), ': ' + text);
  banner.append(words);
}

/** The pause button's menu: how long to pause for. While paused, the button resumes at once. */
function setupPauseMenu() {
  const btn = $('pause-btn');
  const menu = $('pause-menu');
  const show = (open) => {
    menu.classList.toggle('hidden', !open);
    btn.setAttribute('aria-expanded', String(open));
    if (open) menu.querySelector('.theme-item')?.focus();
  };
  const tomorrowMorning = () => {
    const at = new Date();
    at.setDate(at.getDate() + 1);
    at.setHours(8, 0, 0, 0);
    return Math.round((at - new Date()) / 60000);
  };
  menu.append(el('div', 'menu-label', 'Pause scans, and stop the one running'));
  for (const [label, minutes] of [['For 1 hour', () => 60], ['For 4 hours', () => 240], ['Until tomorrow morning', tomorrowMorning], ['Until I resume', () => null]]) {
    const item = el('button', 'theme-item');
    item.type = 'button';
    item.setAttribute('role', 'menuitem');
    item.append(el('span', 'ti-label', label));
    item.addEventListener('click', () => { show(false); pauseScans(minutes()); });
    menu.append(item);
  }
  btn.append(icon('pause'));
  btn.addEventListener('click', () => { if (state && state.agent.paused) resumeScans(); else show(menu.classList.contains('hidden')); });
  document.addEventListener('click', (e) => {
    if (!menu.classList.contains('hidden') && !menu.contains(e.target) && !btn.contains(e.target)) show(false);
  });
  menu.addEventListener('keydown', (e) => {
    const items = [...menu.querySelectorAll('.theme-item')];
    const at = items.indexOf(document.activeElement);
    if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
      e.preventDefault();
      items[(at + (e.key === 'ArrowDown' ? 1 : items.length - 1)) % items.length].focus();
    } else if (e.key === 'Escape') {
      show(false);
      btn.focus();
    } else if (e.key === 'Tab') show(false);
  });
}

function checked(g) {
  if (!checks.has(g.key)) checks.set(g.key, new Set(g.items.filter((i) => i.suggested).map((i) => i.path)));
  return checks.get(g.key);
}

// ---------------------------------------------------------------- routing

function parseRoute() {
  const h = location.hash;
  if (h === '#/settings') return { view: 'settings' };
  if (h === '#/about') return { view: 'about' };
  // Settings > Apps' uninstall (Installer.OpenUninstallWindow); /purge: --purge, so keeping the settings starts unchecked.
  if (h === '#/uninstall' || h === '#/uninstall/purge') return { view: 'uninstall', purge: h === '#/uninstall/purge' };
  if (h === '#/dev') return { view: 'dev', cat: null };
  if (h.startsWith('#/dev/g/')) return { view: 'dev', group: decodeURIComponent(h.slice(8)) };
  if (h.startsWith('#/dev/s/')) return { view: 'dev', cat: decodeURIComponent(h.slice(8)) };
  // The Games area: the overview, a kind of thing games leave (k), a drive (d), a game (g).
  if (h === '#/games') return { view: 'games' };
  if (h.startsWith('#/games/k/')) return { view: 'games', cat: decodeURIComponent(h.slice(10)) };
  if (h.startsWith('#/games/d/')) return { view: 'games', drive: decodeURIComponent(h.slice(10)) };
  if (h.startsWith('#/games/g/')) return { view: 'games', game: decodeURIComponent(h.slice(10)) };
  if (h.startsWith('#/f/')) {
    try { return { view: 'folder', path: decodeURIComponent(h.slice(4)) }; } catch { /* fall through */ }
  }
  return { view: 'home' };
}

function go(path) {
  const next = path ? '#/f/' + encodeURIComponent(path) : '#/';
  if (location.hash === next) renderRoute();
  else location.hash = next;
}

/** Back and Forward by page, skipping the folder view's steps (trail.js). */
const trail = makeTrail(window);

window.addEventListener('hashchange', () => {
  trail.sync();
  closeUninstallDialog(); // a game's dialog belongs to its page
  dropQuestions(); // and a question to the page it was asked on
  route = parseRoute();
  groupsShown = PAGE;
  if (route.view === 'folder') expanded.set(key(route.path), route.path); // opening a folder opens it in the tree too
  renderRoute();
  $('content').scrollTop = 0;
});

// ---------------------------------------------------------------- the title bar

/** A scan's AI model ran this recently (scan-status.json's aiRanUtc): it's running now, as the manor's Accelerators card would say. */
const AI_RUNNING_MS = 10000;

/** Whether the running scan's AI model is at work on the NPU now: a model run in the last few seconds, not just a scan under way. */
function npuRunningNow(scan) {
  const st = scan && scan.running && scan.status;
  return !!(st && st.aiDevice === 'NPU' && st.aiRanUtc && Date.now() - Date.parse(st.aiRanUtc) < AI_RUNNING_MS);
}

// Where AI matching runs, from ai-status.json: the install and "hei setup" write it, then every scan,
// with the device it actually used. Green only when the NPU is set up and (after a scan) really ran; "Running on the NPU"
// only while a scan's model is at work there (scan), since a scan spends most of its time listing, reading and comparing
// files. The commands, the settings file and the log are named only with developer mode on (dev); otherwise it says the
// same in plain words.
function renderAiBadge(ai, dev, scan) {
  const badge = $('ai-badge');
  if (!ai) { badge.classList.add('hidden'); return; }
  const npu = ai.npuDisplayName || ai.npuName || 'The NPU';
  // short: what the badge says when a narrow window folds it (fitTitlebar), beside its dot.
  let text, tone, tip, short;
  if (ai.device === 'NPU') {
    tone = 'good'; short = 'NPU';
    const now = npuRunningNow(scan);
    text = now ? 'Running on the NPU' : 'NPU ready';
    tip = now ? npu + ' is matching pictures and video frames for this scan now.'
      : scan && scan.running ? npu + ' is set up; this scan uses it only while it matches pictures and video frames.'
      : ai.source === 'scan' ? npu + ' ran the last scan; scans run on it.' : npu + ' is set up; scans run on it.';
  } else if (ai.device === 'off') {
    tone = 'warn'; short = 'AI off';
    text = 'AI matching off';
    tip = dev ? 'The AI components are not installed. Run "hei setup".' : 'The AI components aren\'t installed, so AI matching is off. Reinstalling Heiward adds them.';
  } else {
    const on = ai.device;
    short = on;
    if (ai.npuVendor === 'None') {
      tone = 'quiet'; text = 'No NPU available · ' + on;
      tip = 'This PC has no NPU, so AI matching runs on the ' + on + '.';
    } else if (!ai.npuSupported) {
      tone = 'warn'; text = 'Unsupported NPU · ' + on;
      tip = (ai.npuName || 'This NPU') + ' isn\'t supported by this version yet, so AI matching runs on the ' + on + '.';
    } else if (!ai.npuInstalled) {
      tone = 'warn'; text = 'NPU not set up · ' + on;
      tip = dev ? 'The ' + npu + ' pack is not installed. Run "hei setup" to download it.'
        : 'What the ' + npu + ' needs isn\'t installed, so AI matching runs on the ' + on + '. Reinstalling Heiward adds it.';
    } else if (ai.setting === 'gpu' || ai.setting === 'cpu') {
      tone = 'quiet'; text = 'On the ' + on;
      tip = dev ? 'settings.json asks for the ' + ai.setting.toUpperCase() + ' (aiDevice), so the ' + npu + ' is not used.'
        : 'Heiward\'s settings ask for the ' + (ai.setting === 'gpu' ? 'graphics card' : 'processor') + ', so the ' + npu + ' is not used.';
    } else {
      tone = 'warn'; text = 'NPU fell back · ' + on;
      tip = 'The ' + npu + ' is set up, but it could not run AI matching, so it ran on the ' + on + '.' + (dev ? ' heiward.log has the reason.' : '');
    }
    if (ai.card) tip += ' The graphics card: ' + ai.card + '.';
  }
  // Why the last run didn't run where it was meant to (ai-status.json's fallback, also in heiward.log): technical, so only for developers.
  if (ai.fallback && dev) tip += ' It fell back: ' + ai.fallback + '.';
  setText(badge, text);
  setTitle(badge, tip);
  if (badge.dataset.short !== short) badge.dataset.short = short;
  if (badge.className !== 'ai-badge ' + tone) badge.className = 'ai-badge ' + tone;
}

/**
 * When the next scan is due by the last one and the interval ("in 20 min"), as the page starting checks
 * before it scans; null when scans run only when asked or there's been none.
 */
function scanDueIn(schedule) {
  if (!schedule || !schedule.dueUtc) return null;
  const min = Math.round((Date.parse(schedule.dueUtc) - Date.now()) / 60000);
  return min <= 1 ? 'now' : min < 90 ? 'in ' + min + ' min' : 'in about ' + Math.round(min / 60) + ' hours';
}

function renderHeader(s) {
  const r = s.report;
  const parts = [];
  if (s.scan.running) parts.push('Scanning now');
  if (r) {
    parts.push((s.scan.running ? 'last finished ' : 'Last scan ') + ago(r.scannedAtUtc));
    parts.push(r.device === 'off' ? 'AI matching off' : 'AI on the ' + r.device);
  } else {
    // A new build set the last report aside: its sets were judged by the old rules. The next due scan
    // (or Scan now) finds them again; opening or reloading the page doesn't start one before it's due.
    parts.push(!s.updated ? 'No scan yet' : s.scan.running ? 'Heiward was updated: finding the sets again with this version'
      : 'Heiward was updated: the next scan finds the sets again');
  }
  if (s.agent.paused) parts.push('scans paused ' + s.agent.pausedText);
  else if (s.scan.running) { /* the next is counted from this one's end */ }
  else if (s.agent.firstScanWaits && s.schedule.everyMinutes) parts.push('first scan waits for you');
  else if (s.schedule.next) parts.push('next ' + s.schedule.next);
  else if (s.schedule.everyMinutes === 0) parts.push('scans when you press Scan now');
  else if (scanDueIn(s.schedule)) parts.push('next scan ' + scanDueIn(s.schedule));
  // Beside the AI badge, and Scan now's tooltip too, for when a narrow window folds it away (fitTitlebar).
  const status = parts.join(' · ');
  setText($('subtitle'), status);
  setTitle($('subtitle'), status);
  renderAiBadge(s.ai, s.dev.enabled, s.scan);

  const running = s.scan.running;
  // Just started: running from the click, though it can't be stopped until its process has begun.
  const starting = !!s.scan.starting;
  const scanBtn = $('scan-now');
  setDisabled(scanBtn, !!(s.setup.needed || s.agent.stopping || starting));
  setText(scanBtn, starting ? 'Starting…' : running ? (s.agent.stopping ? 'Stopping…' : 'Stop scan') : 'Scan now');
  setTitle(scanBtn, status);
  scanBtn.classList.toggle('secondary', running);
  // The row's parts take their room again when what they say changes.
  const fits = [status, $('ai-badge').textContent, $('ai-badge').className, scanBtn.textContent].join('\n');
  if (fits !== titleFits) { titleFits = fits; fitTitlebar(); }
  renderAgent(s);
  // The scan's step and progress at the top of the page; each drive's card shows how far it has got on it.
  renderScanStatus(s);
  renderDriveProgress(s);
  const notes = (r && r.notes) || [];
  const notesKey = JSON.stringify(notes);
  if ($('notes').dataset.key !== notesKey) {
    $('notes').dataset.key = notesKey;
    $('notes').replaceChildren(...notes.map((n) => el('li', null, n)));
  }
}

function renderCrumbs() {
  const crumbs = $('crumbs');
  const items = [];
  const crumb = (label, glyph, path) => {
    const li = el('li');
    if (items.length) li.append(icon('sep', 'sep'));
    const b = el('button', 'crumb');
    b.title = path || 'This PC';
    if (glyph) b.append(glyph);
    b.append(el('span', null, label));
    b.addEventListener('click', () => go(path));
    li.append(b);
    items.push(li);
  };
  crumb('This PC', pcIcon(), null);
  if (route.view === 'settings') {
    const li = el('li');
    li.append(icon('sep', 'sep'));
    const b = el('button', 'crumb');
    b.append(icon('gear'), el('span', null, 'Settings'));
    b.addEventListener('click', () => { location.hash = '#/settings'; });
    li.append(b);
    items.push(li);
  }
  if (route.view === 'about') {
    const li = el('li');
    li.append(icon('sep', 'sep'));
    const b = el('button', 'crumb');
    b.append(icon('info'), el('span', null, 'About'));
    b.addEventListener('click', () => { location.hash = '#/about'; });
    li.append(b);
    items.push(li);
  }
  if (route.view === 'dev') {
    const li = el('li');
    li.append(icon('sep', 'sep'));
    const b = el('button', 'crumb');
    b.append(icon('code'), el('span', null, 'Developer area'));
    b.addEventListener('click', () => { location.hash = '#/dev'; });
    li.append(b);
    items.push(li);
    const g = route.group ? devGroupById(route.group) : null;
    const label = g ? g.name : route.cat && DEV_META[route.cat] ? DEV_META[route.cat].short : null;
    if (label) {
      const li2 = el('li');
      li2.append(icon('sep', 'sep'));
      const c = el('button', 'crumb');
      c.append(g ? (g.project ? icon('stack') : folderIcon(false)) : icon(DEV_META[route.cat].icon), el('span', null, label));
      c.addEventListener('click', () => { location.hash = g ? '#/dev/g/' + encodeURIComponent(g.id) : '#/dev/s/' + route.cat; });
      li2.append(c);
      items.push(li2);
    }
  }
  if (route.view === 'games') {
    const li = el('li');
    li.append(icon('sep', 'sep'));
    const b = el('button', 'crumb');
    b.append(icon('pad'), el('span', null, 'Games'));
    b.addEventListener('click', () => { location.hash = '#/games'; });
    li.append(b);
    items.push(li);
    const game = route.game ? gameById(route.game) : null;
    const label = game ? game.name : route.cat && GAME_META[route.cat] ? GAME_META[route.cat].short : route.drive || null;
    if (label) {
      const li2 = el('li');
      li2.append(icon('sep', 'sep'));
      const c = el('button', 'crumb');
      c.append(game ? icon('pad') : route.cat ? icon(GAME_META[route.cat].icon) : driveIcon('fixed'), el('span', null, label));
      const hash = game ? '#/games/g/' + encodeURIComponent(game.id) : route.cat ? '#/games/k/' + route.cat : '#/games/d/' + encodeURIComponent(route.drive);
      c.addEventListener('click', () => { if (location.hash === hash) renderRoute(); else location.hash = hash; });
      li2.append(c);
      items.push(li2);
    }
  }
  if (route.view === 'folder') {
    const d = cardFor(route.path);
    if (d) {
      crumb(d.name, driveIcon(d.type), d.root);
      const rel = trimSep(route.path).slice(trimSep(d.root).length).split(SEP).filter(Boolean);
      let p = trimSep(d.root);
      for (const part of rel) {
        p = p.endsWith(SEP) ? p + part : p + SEP + part;
        crumb(part, null, p);
      }
    }
  }
  // The whole path, as the bar's tooltip: a folder's own path, or the crumbs' names.
  const full = route.view === 'folder' && cardFor(route.path) ? route.path : items.map((li) => li.textContent).join(' › ');
  // Three crumbs or more: those between This PC and the last can fold into "…" when the bar is too narrow (fitCrumbs).
  if (items.length > 2) items.splice(1, 0, crumbFold());
  crumbs.replaceChildren(...items);
  setTitle(crumbs, full);
  fitCrumbs();
  crumbs.scrollLeft = crumbs.scrollWidth;
  $('nav-up').disabled = route.view === 'home';
  $('nav-back').disabled = !trail.canBack();
  $('nav-fwd').disabled = !trail.canForward();
}

/** "…" in the path, standing for the crumbs folded into it (fitCrumbs); its menu goes to any of them. */
function crumbFold() {
  const li = el('li', 'crumb-fold folded');
  li.append(icon('sep', 'sep'));
  const b = el('button', 'crumb crumb-more', '…');
  b.type = 'button';
  b.setAttribute('aria-label', 'More of the path');
  b.setAttribute('aria-haspopup', 'menu');
  b.addEventListener('click', (e) => {
    const { items, item } = menuItems();
    for (const hidden of $('crumbs').querySelectorAll('li.folded:not(.crumb-fold) .crumb')) item(hidden.textContent, () => hidden.click());
    showMenu(e, 'Path', items);
  });
  li.append(b);
  return li;
}

/**
 * How many crumbs after the first fold into "…" so the rest fit: widths are the crumbs' own (with the gap after each),
 * room the bar's, more the "…" crumb's. The first (This PC) and the last (where you are) never fold; the ones nearest
 * This PC fold first, so the folders nearest where you are stay longest.
 */
function crumbsToFold(widths, room, more) {
  let total = widths.reduce((a, b) => a + b, 0);
  if (total <= room) return 0;
  total += more;
  let n = 0;
  while (n < widths.length - 2 && total > room) total -= widths[1 + n++];
  return n;
}

/**
 * Fits the path to its bar: folds its middle into "…" (crumbsToFold), and when even This PC, "…" and the last are too
 * wide, This PC keeps just its icon and the last one's name ends in an ellipsis (app.css).
 */
function fitCrumbs() {
  const crumbs = $('crumbs');
  const fold = crumbs.querySelector('.crumb-fold');
  if (!fold || !crumbs.clientWidth) return;
  const rest = [...crumbs.children].filter((li) => li !== fold);
  for (const li of rest) li.classList.remove('folded', 'bare');
  // Each crumb's own width: none shrunk to fit while it's measured.
  crumbs.classList.add('measuring');
  const style = getComputedStyle(crumbs);
  const gap = parseFloat(style.columnGap) || 0;
  const width = (li) => li.getBoundingClientRect().width + gap;
  fold.classList.remove('folded');
  const more = width(fold);
  fold.classList.add('folded');
  const widths = rest.map(width);
  crumbs.classList.remove('measuring');
  const room = crumbs.clientWidth - parseFloat(style.paddingLeft) - parseFloat(style.paddingRight) + gap;
  const n = crumbsToFold(widths, room, more);
  rest.forEach((li, i) => li.classList.toggle('folded', i >= 1 && i <= n));
  fold.classList.toggle('folded', n === 0);
  setTitle(fold.querySelector('.crumb'), rest.slice(1, n + 1).map((li) => li.textContent).join(' › '));
  if (n && widths[0] + more + widths[widths.length - 1] > room) rest[0].classList.add('bare');
}

// The title bar's one row (index.html): when the path would be narrower than this, the next fold goes on, in this order.
const CRUMBS_LEAST = 180;
const TITLE_FOLDS = ['fold-manor', 'fold-badge', 'fold-status', 'fold-wrap'];
let titleFits = null;

/**
 * Fits the title bar to the window. The path gives way first (app.css): it takes only the room left over. Below its least,
 * one fold at a time: the way back to Manor keeps just its icon, the AI badge just its dot and a word, the scan's status
 * goes (Scan now's tooltip still says it), and last the path takes a row of its own. On that row of their own, the parts
 * before it unfold again as far as they fit. Then the path folds its middle (fitCrumbs).
 */
function fitTitlebar() {
  const bar = document.querySelector('.titlebar');
  if (!bar.clientWidth) return; // the setup's window has none
  const controls = bar.querySelector('.scanstate');
  bar.classList.remove(...TITLE_FOLDS);
  for (const fold of TITLE_FOLDS) {
    if ($('crumbs').clientWidth >= CRUMBS_LEAST && bar.scrollWidth <= bar.clientWidth) break;
    bar.classList.add(fold);
  }
  if (bar.classList.contains('fold-wrap')) {
    // One row of buttons is Scan now's height; taller, they've wrapped.
    const oneRow = () => bar.scrollWidth <= bar.clientWidth && controls.offsetHeight <= $('scan-now').offsetHeight + 4;
    for (const fold of TITLE_FOLDS.slice(0, -1).reverse()) {
      if (!bar.classList.contains(fold)) continue;
      bar.classList.remove(fold);
      if (!oneRow()) bar.classList.add(fold);
    }
  }
  fitCrumbs();
}

// ---------------------------------------------------------------- home: This PC

/** The home page's tabs, in order. The one showing is kept for this browser, a convenience: without it, Drives. */
const HOME_TABS = ['drives', 'copies', 'dev', 'games', 'history'];
const HOME_TAB_KEY = 'heiward.tab';
let homeTab = (() => { try { return localStorage.getItem(HOME_TAB_KEY) || 'drives'; } catch { return 'drives'; } })();

/** Shows a home tab; one that isn't there (Developer mode off, say) shows Drives instead. */
function showTab(name) {
  if (!HOME_TABS.includes(name) || $('tab-' + name).classList.contains('hidden')) name = 'drives';
  homeTab = name;
  for (const t of HOME_TABS) {
    const on = t === name;
    $('tab-' + t).setAttribute('aria-selected', String(on));
    $('tab-' + t).tabIndex = on ? 0 : -1;
    $('panel-' + t).hidden = !on;
  }
}

function pickTab(name) {
  showTab(name);
  try { localStorage.setItem(HOME_TAB_KEY, homeTab); } catch { /* kept for this visit only */ }
}

/** The tab a part of the home page is in, for the tour: false when that tab isn't there; else it's shown. */
function showTabOf(node) {
  const panel = node && node.closest('.tab-panel');
  if (!panel) return true;
  const name = panel.id.slice('panel-'.length);
  if ($('tab-' + name).classList.contains('hidden')) return false;
  showTab(name);
  return true;
}

for (const t of HOME_TABS) $('tab-' + t).addEventListener('click', () => pickTab(t));
// The arrow keys move between the tabs, as in any tab list.
$('home-tabs').addEventListener('keydown', (e) => {
  if (!['ArrowRight', 'ArrowLeft', 'Home', 'End'].includes(e.key)) return;
  const shown = HOME_TABS.filter((t) => !$('tab-' + t).classList.contains('hidden'));
  const at = shown.indexOf(homeTab);
  const next = e.key === 'Home' ? 0 : e.key === 'End' ? shown.length - 1 : (at + (e.key === 'ArrowRight' ? 1 : shown.length - 1)) % shown.length;
  pickTab(shown[next]);
  $('tab-' + shown[next]).focus();
  e.preventDefault();
});

/** A tab's name, with a count beside it when there's one to give. */
function tabLabel(name, text, n) {
  const b = $('tab-' + name);
  b.replaceChildren(text);
  if (n) b.append(el('span', 'tab-count', String(n)));
}

/** A tile: the answer to one of the page's questions, at the top, opening the tab with the rest (or doing what open does). */
function tile(tab, label, value, note, tone) {
  const t = el('button', 'tile' + (tone ? ' tile-' + tone : ''));
  t.append(el('span', 'tile-label', label), el('span', 'tile-value', value));
  if (note) t.append(el('span', 'tile-note', note));
  t.addEventListener('click', typeof tab === 'function' ? tab : () => pickTab(tab));
  return t;
}

function renderHome(s) {
  renderDevCard(s.dev);
  renderGamesCard(s.games);
  const devShown = !$('dev-section').classList.contains('hidden');
  const gamesShown = !$('games-section').classList.contains('hidden');

  const g = s.glance;
  const copies = s.totals.groups - s.totals.similar;
  // A drive read whole, or sets a folder's scan found: a folder's scan alone doesn't say there's nothing to free anywhere.
  const scanned = s.drives.some((d) => d.scan && d.lastScanUtc) || copies > 0;
  const autoCopies = s.auto.settings.duplicates ? s.auto.upcoming.groups.count : 0;
  const last = s.done.find((d) => d.recycledBytes > 0);
  const tiles = [];
  if (g && g.drives) tiles.push(tile('drives', 'Free space', bytes(g.freeBytes), 'of ' + bytes(g.totalBytes) + ' on ' + count(g.drives, 'drive', 'drives'), g.low.length ? 'caution' : ''));
  const dd = devDrivesTile(s.devDrives);
  if (dd) {
    const t = tile(openDevDrives, 'Dev Drives', dd.value, dd.note, dd.tone);
    if (dd.act) t.append(el('span', 'tile-act', dd.act));
    t.title = 'The Dev Drives card, on the Drives tab';
    tiles.push(t);
  }
  tiles.push(tile('copies', 'Copies to review', scanned ? count(copies, 'set', 'sets') : '–',
    !scanned ? 'After the first scan' : copies ? bytes(s.totals.reclaimableBytes) + ' to free' + (autoCopies ? ' · ' + autoCopies + (autoCopies === 1 ? ' goes' : ' go') + ' automatically' : '') : 'None: nothing to free', scanned && !copies ? 'success' : ''));
  if (devShown) tiles.push(tile('dev', 'Developer files', s.dev.scannedAtUtc ? bytes(s.dev.totalBytes) : '–',
    !s.dev.scannedAtUtc ? 'Not looked at yet' : s.dev.suggestedBytes ? bytes(s.dev.suggestedBytes) + ' checked to clean' : 'Nothing checked for you'));
  if (gamesShown) tiles.push(tile('games', 'Games', s.games.scannedAtUtc ? count(s.games.installed, 'game', 'games') : '–',
    !s.games.scannedAtUtc ? 'Not looked at yet' : s.games.totalBytes ? bytes(s.games.totalBytes) + ' left behind' : 'Nothing left behind'));
  tiles.push(tile('history', 'Freed so far', bytes(s.totals.recycledBytes), last ? 'Last cleanup ' + new Date(last.atUtc).toLocaleDateString([], { day: 'numeric', month: 'short' }) : 'Nothing yet'));
  $('tiles').replaceChildren(...tiles);

  $('tab-dev').classList.toggle('hidden', !devShown);
  $('tab-games').classList.toggle('hidden', !gamesShown);
  tabLabel('copies', 'Duplicates', copies);
  tabLabel('history', 'History', s.done.length);
  showTab(homeTab);

  renderGlance(g);
  renderDevDrives(s.devDrives);
  if (devDrivesAsked) { devDrivesAsked = false; revealDevDrives(); }
  renderTypes(g);
  const drives = $('drives');
  drives.replaceChildren(...s.drives.map(driveCard));
  if (!s.drives.length) drives.append(el('p', 'muted', 'No drives found.'));

  const spots = s.hotspots;
  const max = Math.max(1, ...spots.map((h) => h.reclaim));
  if (!spots.length) {
    $('hotspots').replaceChildren(el('div', 'empty-state', scanned ? 'No copies to review: the last scan found none to free.' : 'After the first scan.'));
  } else $('hotspots').replaceChildren(...spots.map((h) => {
    const row = el('button', 'hotspot');
    row.append(folderIcon(false));
    const where = el('div', 'where');
    const name = el('div', null, h.folder.slice(h.folder.lastIndexOf(SEP) + 1));
    name.style.fontWeight = '600';
    where.append(name);
    const path = el('div', 'muted small', h.folder);
    where.append(path);
    row.append(where);
    const amount = el('div', 'amount');
    amount.append(el('div', null, bytes(h.reclaim)), el('div', 'muted small', count(h.copies, 'set of copies', 'sets of copies')));
    row.append(amount);
    const meter = el('div', 'meter');
    const fill = el('div', 'fill');
    fill.style.width = Math.max(2, (100 * h.reclaim) / max) + '%';
    meter.append(fill);
    row.append(meter);
    row.title = h.folder;
    row.addEventListener('click', () => go(h.folder));
    row.addEventListener('contextmenu', (e) => openFolderMenu(e, { name: h.folder.slice(h.folder.lastIndexOf(SEP) + 1), path: h.folder }));
    return row;
  }));

  kindRows($('dev-kinds'), (s.dev.categories || []).map((c) => ({
    name: (DEV_META[c.key] || {}).short || c.title, title: c.title, bytes: c.bytes, tone: 'developer',
    open: () => { location.hash = SHARED.includes(c.key) ? '#/dev/s/' + c.key : '#/dev'; },
  })), s.dev.scannedAtUtc ? 'Nothing that tools recreate.' : 'After the first check.');
  kindRows($('game-kinds'), ((s.games && s.games.categories) || []).map((c) => ({
    name: (GAME_META[c.key] || {}).short || c.title, title: c.title, bytes: c.bytes, note: count(c.count, 'game', 'games'), tone: 'games',
    open: () => { location.hash = '#/games/k/' + c.key; },
  })), s.games && s.games.scannedAtUtc ? 'Nothing left behind.' : 'After the first check.');
  renderFreed(s);
  renderDone(s);
  // A tab with nothing in it yet says so once, across the tab, rather than in two small boxes.
  emptyTab('copies', scanned ? null : copiesEmpty(s));
  emptyTab('history', s.done.length || s.totals.recycledBytes ? null : historyEmpty(s, copies));
}

/** Shows a tab's empty panel (its parts, or null for the tab's own parts instead). */
function emptyTab(name, parts) {
  $('panel-' + name).classList.toggle('is-empty', !!parts);
  const box = $(name + '-empty');
  box.classList.toggle('hidden', !parts);
  if (!parts) { box.replaceChildren(); return; }
  const inner = el('div', 'empty-inner');
  inner.append(...parts);
  box.replaceChildren(inner);
}

/** An empty tab's main part: a mark, what's missing, and why. */
function emptyMain(glyph, title, text) {
  const main = el('div', 'empty-main');
  const mark = el('div', 'empty-mark');
  mark.append(icon(glyph));
  main.append(mark, el('h3', 'empty-title', title), el('p', 'empty-text', text));
  return main;
}

/** Beside it on a wide window: what the tab will show, or what helps, a line each with its icon (and a link). */
function emptyAside(title, points) {
  const aside = el('div', 'empty-aside');
  aside.append(el('div', 'glance-sub', title));
  const list = el('ul', 'empty-points');
  for (const [glyph, text, link] of points) {
    const li = el('li');
    const words = el('span', null, text);
    if (link) words.append(' ', link);
    li.append(icon(glyph), words);
    list.append(li);
  }
  aside.append(list);
  return aside;
}

/** A link-styled button for an empty tab's lines. */
function emptyLink(text, run) {
  const b = el('button', 'link', text);
  b.addEventListener('click', run);
  return b;
}

/** The Duplicates tab before the first scan: what a scan looks for, Scan now, and what the tab will show. */
function copiesEmpty(s) {
  const running = s.scan.running;
  const main = emptyMain('copies', running ? 'The first scan is under way' : 'No scan yet', running
    ? 'Heiward is looking through your drives for photos and videos saved more than once. The copies it finds show here as soon as it\'s done; the top of the page says how far it has got.'
    : 'Heiward looks through your drives for photos and videos saved more than once: the same file in two folders, and look-alikes, such as a photo sent in a chat and saved again smaller. ' +
      (s.auto.settings.duplicates ? 'Automatic cleanup is on, so plain copies go to the Recycle Bin by themselves after the wait you set; the rest wait for you.' : 'Nothing is moved until you say so.'));
  if (!running) {
    const actions = el('div', 'empty-actions');
    const scan = el('button', 'btn', 'Scan now');
    scan.addEventListener('click', scanNow);
    actions.append(scan);
    if (scansByItself(s)) actions.append(el('span', 'muted small', 'Or let it: Heiward ' + s.schedule.text + '.'));
    main.append(actions);
  }
  return [main, emptyAside('After the first scan', [
    ['folder', 'Where the duplicates are: the folders where cleaning up frees the most, biggest first. Open one to see its copies.'],
    ['bars', 'Your photos and videos by file type, and the space each type takes.'],
    ['bin', 'Copies you clean up go to the Recycle Bin, so you can still get one back until it\'s emptied.'],
  ])];
}

/** The History tab before anything is cleaned up: what it will list, and what helps fill it. */
function historyEmpty(s, copies) {
  const keep = s.config.keepHistory;
  const main = emptyMain('clock', keep ? 'Nothing cleaned up yet' : 'History is off', keep
    ? 'What you clean up, and what you choose to keep, is listed here: when, how many files, how much space, and in which folder. The space freed adds up week by week, in a chart.'
    : 'Nothing new is listed, and no file names are kept. Sets you kept still stay hidden.');
  const actions = el('div', 'empty-actions');
  if (!keep) actions.append(emptyLink('Turn it on in Settings', () => { location.hash = '#/settings'; }));
  else if (copies) {
    const review = el('button', 'btn', 'Review the duplicates');
    review.addEventListener('click', () => pickTab('copies'));
    actions.append(review);
  }
  if (actions.childElementCount) main.append(actions);
  const auto = s.auto.settings.duplicates;
  return [main, emptyAside('Ways to free space', [
    ['spark', auto
      ? 'Automatic cleanup is on: plain copies go to the Recycle Bin by themselves after the wait you set, and are listed here.'
      : 'Automatic cleanup can move plain copies to the Recycle Bin by itself, a few days after they\'re listed. Edits and look-alikes always wait for you.',
    emptyLink(auto ? 'Settings' : 'Turn it on in Settings', () => { location.hash = '#/settings'; })],
    ['copies', copies ? count(copies, 'set of copies waits', 'sets of copies wait') + ' for your review, under Duplicates.' : 'After a scan, the copies to review are listed under Duplicates.'],
    ['bin', 'Copies of photos and videos go to the Recycle Bin, so one can still come back until it\'s emptied.'],
  ])];
}

/**
 * The Developer and Games tabs' second part: each kind of thing as a bar of its share, biggest first, opening its
 * page. A kind with no size (games installed twice, say) gives its count instead.
 */
function kindRows(box, kinds, empty) {
  const total = kinds.reduce((n, k) => n + (k.bytes || 0), 0);
  const rows = el('div', 'type-rows kind-rows');
  for (const k of [...kinds].sort((a, b) => (b.bytes || 0) - (a.bytes || 0))) {
    const row = el('button', 'type-row kind-row');
    row.title = k.title;
    const meter = el('span', 'type-meter');
    if (k.bytes) {
      const fill = el('span', 'fill k-' + k.tone);
      fill.style.width = Math.max(1.5, (100 * k.bytes) / total) + '%';
      meter.append(fill);
    }
    row.append(el('span', 'type-name', k.name), meter, el('span', 'type-pct', k.bytes ? share(k.bytes, total) : ''),
      el('span', 'muted small type-bytes', k.bytes ? bytes(k.bytes) : k.note || ''));
    row.addEventListener('click', k.open);
    rows.append(row);
  }
  box.replaceChildren(kinds.length ? rows : el('div', 'muted small', empty));
}

/** What a history entry freed, by kind: the copies of photos and videos, developer files, or what games left. */
function freedKind(d) {
  return d.action === 'dev-cleaned' || d.action === 'branches-pruned' ? 'developer' : d.action === 'game-recycled' ? 'games' : 'photos';
}

const FREED_KINDS = [['photos', 'Copies'], ['developer', 'Developer files'], ['games', 'Games']];
const WEEKS = 12;

/** Monday 00:00 of the week a time falls in, on this PC's clock. */
function weekOf(t) {
  const d = new Date(t);
  d.setHours(0, 0, 0, 0);
  d.setDate(d.getDate() - ((d.getDay() + 6) % 7));
  return d.getTime();
}

/**
 * History's first part: what was freed, all told and in the last 30 days, then a bar a week for the last 12 weeks,
 * each kind in its colour (At a glance's), from the history's entries.
 */
function renderFreed(s) {
  const box = $('freed');
  const now = Date.now();
  const month = s.done.filter((d) => now - Date.parse(d.atUtc) < 30 * 86400000).reduce((n, d) => n + (d.recycledBytes || 0), 0);
  const stats = el('div', 'glance-stats freed-stats');
  const stat = (value, label) => {
    const x = el('div', 'glance-stat');
    x.append(el('div', 'glance-value', value), el('div', 'muted small', label));
    return x;
  };
  stats.append(stat(bytes(s.totals.recycledBytes), 'freed so far'), stat(month ? bytes(month) : '–', 'in the last 30 days'));
  if (!s.done.length) {
    box.replaceChildren(stats, el('div', 'muted small', s.config.keepHistory ? 'Each week\'s will show here once something is cleaned up.' : 'History is off, so there are no weeks to show.'));
    return;
  }

  const first = weekOf(now) - (WEEKS - 1) * 7 * 86400000;
  const weeks = Array.from({ length: WEEKS }, (_, i) => ({ at: first + i * 7 * 86400000, by: { photos: 0, developer: 0, games: 0 } }));
  for (const d of s.done) {
    const i = Math.floor((weekOf(Date.parse(d.atUtc)) - first) / (7 * 86400000));
    if (i >= 0 && i < WEEKS && d.recycledBytes > 0) weeks[i].by[freedKind(d)] += d.recycledBytes;
  }
  const most = Math.max(1, ...weeks.map((w) => w.by.photos + w.by.developer + w.by.games));
  const day = (t) => new Date(t).toLocaleDateString([], { day: 'numeric', month: 'short' });
  const chart = el('div', 'week-chart');
  chart.setAttribute('role', 'img');
  chart.setAttribute('aria-label', 'Freed a week, for the last ' + WEEKS + ' weeks: ' +
    weeks.map((w) => day(w.at) + ' ' + bytes(w.by.photos + w.by.developer + w.by.games)).join(', '));
  for (const w of weeks) {
    const sum = w.by.photos + w.by.developer + w.by.games;
    const col = el('div', 'week');
    col.title = 'Week of ' + day(w.at) + ': ' + (sum ? bytes(sum) + FREED_KINDS.filter(([k]) => w.by[k]).map(([k, label]) => '\n' + label + ' ' + bytes(w.by[k])).join('') : 'nothing freed');
    const bar = el('div', 'week-bar');
    bar.style.height = sum ? Math.max(3, (100 * sum) / most) + '%' : '0';
    for (const [k] of FREED_KINDS) {
      if (!w.by[k]) continue;
      const seg = el('div', 'seg k-' + k);
      seg.style.flexGrow = String(w.by[k]);
      bar.append(seg);
    }
    col.append(bar);
    chart.append(col);
  }
  const axis = el('div', 'week-axis muted small');
  axis.append(el('span', null, day(weeks[0].at)), el('span', null, day(weeks[Math.floor(WEEKS / 2)].at)), el('span', null, 'this week'));
  const legend = el('div', 'glance-legend');
  for (const [k, label] of FREED_KINDS) {
    const amount = weeks.reduce((n, w) => n + w.by[k], 0);
    if (!amount) continue;
    const it = el('div', 'glance-item');
    const text = el('span', null, label + ' ');
    text.append(el('b', null, bytes(amount)));
    it.append(el('span', 'swatch k-' + k), text);
    legend.append(it);
  }
  const head = el('div', 'glance-sub', 'A week at a time, the last ' + WEEKS + ' weeks');
  box.replaceChildren(stats, head, chart, axis, legend);
}

// ---------------------------------------------------------------- home: at a glance

/** A share as a percentage that never rounds a real part away: "<1%" rather than "0%". */
function share(part, whole) {
  if (!whole || part <= 0) return '0%';
  const p = (100 * part) / whole;
  return p < 1 ? '<1%' : p >= 99.5 && part < whole ? '>99%' : Math.round(p) + '%';
}

const GLANCE_TIPS = {
  videos: 'Videos the last scan found, in the folders it scans (not Windows, programs, games, app data or code).',
  photos: 'Photos the last scan found, in the folders it scans (not Windows, programs, games, app data or code).',
  developer: 'What development tools recreate: build outputs, worktrees, package caches, emulators (Developer area).',
  games: 'Your installed games, and what they and their launchers leave behind (Games area).',
  bin: 'Files in the Recycle Bin take their space until it\'s emptied, the copies Heiward recycled too.',
  other: 'Windows, apps, games, documents and everything else Heiward doesn\'t sort.',
};

const kindClass = (kind) => (kind === 'video' ? 'videos' : kind === 'photo' ? 'photos' : 'other');

/**
 * Every drive of this PC in one card, beside the drive cards: how big, how full, what the used space is
 * (photos, videos, developer files, the Recycle Bin, everything else), the drives nearly full, and what could
 * be freed now, each with its tab. Network drives have their cards but aren't counted.
 */
function renderGlance(g) {
  const box = $('glance');
  box.classList.toggle('hidden', !g || !g.drives);
  if (!g || !g.drives) { box.replaceChildren(); return; }

  const head = el('div', 'glance-head');
  // Its heading is the section's (At a glance): here, what it counts.
  head.append(el('div', 'muted small', count(g.drives, 'drive', 'drives') + ' on this PC' +
    (g.networkDrives ? ' · ' + count(g.networkDrives, 'network drive', 'network drives') + ' not counted' : '')));

  const stats = el('div', 'glance-stats');
  const stat = (value, label, cls) => {
    const s = el('div', 'glance-stat' + (cls ? ' ' + cls : ''));
    s.append(el('div', 'glance-value', value), el('div', 'muted small', label));
    return s;
  };
  stats.append(
    stat(bytes(g.totalBytes), 'total space'),
    stat(bytes(g.usedBytes), share(g.usedBytes, g.totalBytes) + ' used', g.usedBytes / g.totalBytes >= 0.9 ? 'low' : ''),
    stat(bytes(g.freeBytes), share(g.freeBytes, g.totalBytes) + ' free'),
    stat(g.reclaim.total ? bytes(g.reclaim.total) : '–', 'you could free', g.reclaim.total ? 'good' : ''));

  // The capacity as one bar: each kind of used space in its colour, the rest free.
  const bar = el('div', 'glance-bar');
  bar.setAttribute('role', 'img');
  bar.setAttribute('aria-label', g.kinds.map((k) => k.label + ' ' + bytes(k.bytes)).join(', ') + ', free ' + bytes(g.freeBytes));
  const legend = el('div', 'glance-legend');
  const item = (key, label, amount, pct, tip) => {
    const it = el('div', 'glance-item');
    it.title = tip || '';
    const text = el('span', null, label + ' ');
    text.append(el('b', null, bytes(amount)));
    it.append(el('span', 'swatch k-' + key), text, el('span', 'muted', pct));
    return it;
  };
  for (const k of g.kinds) {
    if (k.bytes <= 0) continue;
    const seg = el('div', 'seg k-' + k.key);
    seg.style.width = (100 * k.bytes) / g.totalBytes + '%';
    seg.title = k.label + ': ' + bytes(k.bytes) + (k.files ? ', ' + count(k.files, 'file', 'files') : '');
    bar.append(seg);
    legend.append(item(k.key, k.label, k.bytes, share(k.bytes, g.usedBytes), GLANCE_TIPS[k.key]));
  }
  legend.append(item('free', 'Free', g.freeBytes, share(g.freeBytes, g.totalBytes), 'Free space on these drives.'));
  const note = el('div', 'muted small', 'Each kind\'s share is of the used space; free is of the total.');

  // What needs a look: drives nearly full, and what can be freed now.
  const notes = el('div', 'glance-notes');
  notes.append(el('div', 'glance-sub', 'Worth knowing'));
  const list = el('ul', 'glance-list');
  for (const d of g.low) {
    const li = el('li', 'warn-line');
    li.append(el('b', null, d.name), document.createTextNode(' is ' + Math.round(100 * d.usedShare) + '% full: ' + bytes(d.freeBytes) + ' left.'));
    list.append(li);
  }
  const r = g.reclaim;
  const toTab = (text, tab, label) => {
    const li = el('li', null, text + ' ');
    const link = el('button', 'link', label);
    link.addEventListener('click', () => pickTab(tab));
    li.append(link);
    return li;
  };
  if (r.duplicates) list.append(toTab(bytes(r.duplicates) + ' in copies to review:', 'copies', 'Duplicates'));
  if (r.developer) list.append(toTab(bytes(r.developer) + ' of developer files checked to clean:', 'dev', 'Developer'));
  if (r.games) list.append(toTab(bytes(r.games) + ' that games left behind, checked to remove:', 'games', 'Games'));
  if (r.recycleBin) list.append(el('li', null, bytes(r.recycleBin) + ' in the Recycle Bin: empty it to get that space back.'));
  if (!list.childElementCount) list.append(el('li', 'muted', 'No drive is nearly full, and there\'s nothing to free right now.'));
  notes.append(list);

  box.replaceChildren(head, stats, bar, legend, note, notes);
}

const shortDate = (iso) => new Date(iso).toLocaleString([], { day: 'numeric', month: 'short', hour: '2-digit', minute: '2-digit' });

/**
 * A Dev Drive whose measure is out of date (disk.stale: its file has grown, or the drive holds less, by what a run must
 * win back since the job measured it): what changed since, and that Heiward measures again (measuring: asked already).
 */
function devDrivesStale(disk, measuring) {
  const s = disk.stale;
  const when = disk.measuredUtc ? ' ' + ago(disk.measuredUtc) : '';
  const grown = s.grownBytes >= 2 ** 30 ? 'its file has grown ' + bytes(s.grownBytes) : '';
  const freed = s.freedBytes >= 2 ** 30 ? 'the drive holds ' + bytes(s.freedBytes) + ' less' : '';
  const what = grown && freed ? grown + ' and ' + freed + ' since' : grown ? grown + ' since' : freed ? freed + ' than when' : 'more of its file is unused than when';
  return what + ' Heiward measured it' + when + ', so ' + (measuring ? 'Heiward is measuring again.' : 'Heiward measures it again within the hour.');
}

/**
 * Under At a glance: each Dev Drive's file (an expandable virtual disk), how much more it holds on its drive than the
 * Dev Drive uses, and the job that wins that back at a restart or shutdown: its card while it's off, its next and last
 * run once it's on (and an update for an older job, which a restart alone starts). Nothing on a PC without such disks.
 */
function renderDevDrives(d) {
  const box = $('devdrives');
  box.classList.toggle('hidden', !d);
  if (!d) { box.replaceChildren(); return; }
  const parts = [el('div', 'glance-sub', 'Dev Drives')];

  const list = el('ul', 'glance-list');
  for (const disk of d.disks) {
    const li = el('li');
    if (disk.file) li.title = disk.file;
    const host = disk.host ? disk.host.replace(/\\$/, '') : 'its drive';
    // What can really come back once the job has measured it (winBytes): the file's blocks that hold no data. Before,
    // only how much more the file holds than the drive uses, which is often far more than can come back.
    const win = disk.winBytes;
    const spread = win != null && !disk.stale ? disk.slackBytes - win : 0;
    // A measure out of date (disk.stale): what changed since, never what could come back then as if it were now.
    li.append(el('b', null, disk.name + ': '),
      disk.stale ? el('span', null, devDrivesStale(disk, d.measuring))
      : win != null
        ? win >= 2 ** 30 ? el('span', 'good-text', bytes(win) + ' can come back.') : el('span', 'muted', 'nothing much can come back now.')
        : disk.slackBytes >= 2 ** 30 ? el('span', null, 'its file holds ' + bytes(disk.slackBytes) + ' more than it uses.') : el('span', 'muted', 'nothing much to win back.'),
      el('span', 'muted', ' It uses ' + bytes(disk.usedBytes) + ' of its ' + bytes(disk.fileBytes) + ' file (on ' + host + ').' +
        (spread >= 2 ** 30 ? ' The other ' + bytes(spread) + ' it doesn\'t use is spread among blocks that hold data too, so it can\'t come back.' : '') +
        (d.on && !disk.approved ? ' Not one Heiward compacts.' : '')));
    list.append(li);
  }
  parts.push(list);

  const told = d.manor ? 'If something goes wrong, the staff tell you on Manor\'s page.' : 'Heiward tells you how it went.';
  const turn = (body, label, cls) => {
    const b = el('button', cls, label);
    b.disabled = !!d.pending;
    b.addEventListener('click', async () => {
      b.disabled = true;
      try { await post('/api/devdrives', body); showError(''); } catch (e) { showError(e.message); b.disabled = false; return; }
      refresh(true);
    });
    return b;
  };
  const when = devDrivesWhen(d);

  if (d.pending) {
    parts.push(el('p', 'small', devDrivesDoing(d.pending) + ': Windows asks for your permission first.'));
  } else if (!d.on) {
    if (d.worthBytes > 0) {
      const card = el('div', 'devdrives-card');
      card.append(el('div', 'devdrives-offer', 'Win back space from your Dev Drives at ' + when));
      card.append(el('p', 'small', 'Their files hold ' + bytes(d.worthBytes) + ' more than the drives use, and Windows never gives any of it back by itself. ' +
        'Only the parts of a file that hold no data at all can come back, and a drive spreads its data through its file, so often far less can. ' +
        'Once you turn this on, Heiward measures how much, and whenever ' + bytes(d.thresholds.worthBytes) + ' or more can come back, ' +
        'wins it back at ' + when + ', once you\'ve signed out: that takes ' + devDrivesLonger(d) + ' longer, and while each Dev Drive is compacted and put back where it was, the screen says which one and about how long it takes. ' +
        'Once it\'s on, you can have it wait up to a week between runs, or turn it off. ' +
        (!d.atShutdown ? 'Use Restart, not Shut down. ' : d.fastStartup === 'on' ? 'Until then Heiward pauses Windows\' Fast Startup, so that one start is a little slower; it\'s back on after. ' : '') + told));
      const row = el('div', 'devdrives-actions');
      row.append(turn({ on: true }, 'Turn on', 'btn'), el('span', 'muted small', 'Windows asks once for permission.'));
      card.append(row);
      parts.push(card);
    } else {
      parts.push(el('p', 'muted small', 'Not enough to win back to be worth a restart: Heiward offers it once the files hold ' + bytes(d.thresholds.worthBytes) + ' more than the drives use.'));
    }
  } else {
    const st = el('ul', 'glance-list');
    // Measured (the job set up here measures what can come back): about that much; an older job's, at most that much.
    const about = d.measured ? 'about ' : 'up to ';
    if (d.running) st.append(el('li', null, 'Working on your Dev Drives now, or putting one back.'));
    else if (d.off) st.append(el('li', 'muted', 'Off: Heiward doesn\'t win back space from your Dev Drives. It stays set up, so choosing how often below turns it back on.'));
    else if (d.armed) st.append(el('li', null, 'Next: at ' + when + ', ' + about + bytes(d.armedBytes || d.worthBytes) + '. ' + devDrivesArmedNote(d)));
    else if (d.waitsUntilUtc) st.append(el('li', 'muted', 'Next: from ' + shortDate(d.waitsUntilUtc) + ', when enough can come back' +
      (d.waitsAfterMiss ? ': the last time didn\'t work, so it waits a while before trying again.' : '.')));
    else if (d.worthBytes > 0) st.append(el('li', null, 'Next: at a restart' + (d.atShutdown ? ' or shutdown' : '') + ' soon. Heiward gets it ready within the hour (' + about + bytes(d.worthBytes) + ').'));
    else if (d.stale) st.append(el('li', 'muted', d.measuring ? 'Next: Heiward is measuring again how much can come back.' : 'Next: Heiward measures again within the hour how much can come back.'));
    else if (d.measured && d.disks.some((x) => x.approved && x.winBytes == null)) st.append(el('li', 'muted', 'Next: Heiward measures within the hour how much can come back.'));
    else st.append(el('li', 'muted', 'Next: once ' + bytes(d.thresholds.worthBytes) + ' or more can come back. Heiward looks every day.'));
    const r = d.lastRun;
    if (r && r.endedUtc) {
      const when = 'Last time (' + shortDate(r.endedUtc) + '): ';
      if (r.outcome === 'done' && r.wonBytes > 0) st.append(el('li', null, when + 'won back ' + bytes(r.wonBytes) + ' in ' + Math.max(1, Math.round(r.seconds)) + ' s.'));
      else if (r.outcome === 'failed') st.append(el('li', 'warn-line', when + r.why + ' Your drives are as they were.'));
      else st.append(el('li', 'muted', when + (r.why || 'nothing to win back.')));
      for (const x of r.disks.filter((x) => x.outcome !== 'done')) st.append(el('li', 'muted small', x.name + ': ' + x.why));
    }
    if (d.wonBytes > (r ? r.wonBytes : 0)) st.append(el('li', 'muted', bytes(d.wonBytes) + ' won back so far.'));
    // An older job, set up by an older Heiward: only an administrator can put this one's in its place.
    if (d.update && !d.running) {
      const li = el('li', null, 'A newer job comes with this Heiward: ' + devDrivesNewer(d) + '. ');
      li.append(turn({ on: true, update: true }, 'Update it', 'link'), el('span', 'muted', ' Windows asks once for permission.'));
      st.append(li);
    }
    parts.push(st);
    parts.push(devDrivesEvery(d, async (every, pick) => {
      pick.disabled = true;
      try { await post('/api/devdrives', { on: true, every }); showError(''); } catch (e) { showError(e.message); pick.disabled = false; pick.value = devDrivesChoice(d); return; }
      refresh(true);
    }));
    // Off above keeps the job set up; Remove it takes it off this PC: its services, tasks and folder.
    const row = el('div', 'devdrives-actions');
    row.append(el('span', 'muted small', told), turn({ on: false }, 'Remove it', 'link'));
    parts.push(row);
  }
  if (d.error) parts.push(el('p', 'warn-line small', d.error));
  box.replaceChildren(...parts);
}

/**
 * What to know while a run is armed. This job runs as Windows shuts down or restarts, once everyone has signed out:
 * Windows waits for it, about extraMinutes longer (from how fast the runs here went), and its screen says which Dev Drive it's on and about how long that takes.
 * An older one ran as Windows started, and a sign-in stopped it (the owner's PIN beat it within half a minute,
 * 2026-12-14): it says so, and asks no one to wait; Update it is beside it.
 */
function devDrivesArmedNote(d) {
  const paused = d.fastStartup === 'paused' ? ' Heiward has paused Windows\' Fast Startup until then, so that start is a little slower.' : '';
  if (d.afterSignOut) return 'It takes ' + devDrivesLonger(d) + ' longer than usual, and the screen says which Dev Drive it\'s on and about how long that takes: don\'t turn off your PC then.' + paused;
  if (!d.atShutdown) return 'Until you update it, it runs only as Windows starts after a restart, and signing in stops it.';
  return 'Until you update it, it runs as Windows starts, and signing in stops it.' + paused;
}

/** What the card's request is doing while Windows asks for permission: d.pending's "on", "off", "update" or "every". */
function devDrivesDoing(pending) {
  return { on: 'Turning it on', off: 'Removing it', update: 'Updating it', every: 'Changing how often it runs' }[pending] || 'Changing it';
}

/** What a newer job does that the older one set up here doesn't, for its Update it. */
function devDrivesNewer(d) {
  const newer = [];
  if (!d.afterSignOut) newer.push('it runs as Windows shuts down or restarts, once you\'ve signed out, so signing in quickly can\'t stop it');
  if (!d.measured) newer.push('it measures how much can really come back, and goes by that');
  if (!d.followsChoice) newer.push('it wins back space whenever enough can come back, or as often as you choose below' + (d.everyDays > 0 ? ', where this one waits ' + d.everyDays + ' days after each run' : ''));
  return newer.join('; and ');
}

/** The card's choice as the job has it now: "off", or the days it waits after a run ("0": whenever enough can come back). */
function devDrivesChoice(d) {
  return d.off ? 'off' : String(Math.min(7, Math.max(0, d.everyDays || 0)));
}

/**
 * How often the job wins back space, once it's on (hei devdrives --every): whenever enough can come back (the default),
 * at most once a day or every 2 to 7 days, or never: off, which keeps the job set up, so choosing again turns it back
 * on. The plan is in Program Files, which only administrators can change, so Windows asks for permission; for an
 * older job, choosing updates it too, so that it goes by the choice. Until then this shows what the older job does.
 */
function devDrivesEvery(d, choose) {
  const row = el('div', 'devdrives-actions devdrives-every');
  const wait = el('label', 'auto-wait');
  const pick = el('select');
  const choices = [['0', 'whenever enough can come back'], ['1', 'at most once a day']];
  for (let n = 2; n <= 7; n++) choices.push([String(n), 'at most every ' + n + ' days']);
  choices.push(['off', 'never (off)']);
  for (const [value, name] of choices) {
    const o = el('option', null, name);
    o.value = value;
    pick.append(o);
  }
  pick.value = devDrivesChoice(d);
  pick.disabled = !!d.pending || !!d.running;
  pick.addEventListener('change', () => choose(pick.value, pick));
  wait.append(el('span', null, 'Wins back space'), pick);
  row.append(wait, el('span', 'muted small', 'Windows asks once for permission' + (d.followsChoice ? '.' : ', and this updates the job too.')));
  return row;
}

/** "a minute", "4 minutes": how much longer a shutdown or restart takes for a run (DevDrives.Minutes). */
function devDrivesMinutes(n) {
  const m = Math.max(1, Math.round(n || 1));
  return m === 1 ? 'a minute' : m + ' minutes';
}

/**
 * "about 4 minutes": how much longer a shutdown or restart takes for a run, from what can come back once the job has
 * measured it (extraMinutes); "a few minutes" before (it takes as long as what really comes back).
 */
function devDrivesLonger(d) {
  return d.extraMinutes ? 'about ' + devDrivesMinutes(d.extraMinutes) : 'a few minutes';
}

/** When the job runs: at the next restart or shutdown; at the next restart only, for an older job that pauses no Fast Startup. */
function devDrivesWhen(d) {
  return d && d.atShutdown === false ? 'the next restart' : 'the next restart or shutdown';
}

/**
 * What the Dev Drives card offers: while the job is off, how much more the files hold than the drives use, when that's
 * enough (some of it could come back: the job measures how much once it's on); else 0 (and on a PC without Dev Drives).
 */
function devDrivesOffer(d) {
  return d && !d.on && !d.pending && d.worthBytes > 0 ? d.worthBytes : 0;
}

/**
 * The Dev Drives job's tile at the top of the home page, opening its card (the owner, 2026-12-14: the offer at the foot
 * of the Drives tab went unfound): what could come back while it's off, "Turning it on" while Windows asks, and a quiet
 * word while it waits for the next restart or shutdown. Nothing otherwise, nor on a PC without Dev Drives.
 */
function devDrivesTile(d) {
  const offer = devDrivesOffer(d);
  // Off, the files' unused space is all Heiward can know (some of it can come back); once it measures, what can.
  if (offer) return { value: bytes(offer), note: 'that your Dev Drives\' files don\'t use: some of it could come back', act: 'Turn it on', tone: 'offer' };
  if (!d) return null;
  if (d.pending === 'on' && d.worthBytes > 0) return { value: bytes(d.worthBytes), note: 'Turning it on: Windows asks for your permission first.', tone: 'offer' };
  if (d.on && d.pending !== 'off' && d.armed && !d.running) return { value: (d.measured ? 'About ' : 'Up to ') + bytes(d.armedBytes || d.worthBytes), note: 'comes back at ' + devDrivesWhen(d) + '.' + (d.atShutdown === false ? ' Use Restart, not Shut down.' : '') };
  return null;
}

/** The Dev Drives card on the Drives tab, from its tile, Settings or the Developer area: in view, its Turn on in focus. */
function openDevDrives() {
  if (route.view === 'home') { revealDevDrives(); return; }
  devDrivesAsked = true; // renderHome shows it, once the home page is drawn
  go(null);
}

function revealDevDrives() {
  const box = $('devdrives');
  if (box.classList.contains('hidden')) return;
  pickTab('drives');
  box.scrollIntoView({ block: 'center', behavior: matchMedia('(prefers-reduced-motion: reduce)').matches ? 'auto' : 'smooth' });
  (box.querySelector('.devdrives-card') || box).classList.add('is-asked');
  const on = box.querySelector('.devdrives-card .btn');
  if (on && !on.disabled) on.focus({ preventScroll: true });
}

/**
 * Where the Dev Drives job's switch is, for Settings and the Developer area, where it was looked for: one line while
 * the card offers something to win back, else null.
 */
function devDrivesPointer(d) {
  const offer = devDrivesOffer(d);
  if (!offer) return null;
  const line = el('div', 'devdrives-pointer');
  const show = el('button', 'link', 'Show me');
  show.addEventListener('click', openDevDrives);
  line.append(el('span', null, 'Dev Drives: their files hold ' + bytes(offer) + ' they don\'t use, and some of it could come back at a restart or shutdown, once you turn it on. Its switch is on the Drives tab.'), show);
  return line;
}

/** The Duplicates tab's first part: the photos and videos the last scan found, by file type, each type's share. */
function renderTypes(g) {
  const box = $('types');
  const media = g ? g.types.reduce((n, t) => n + t.bytes, 0) + (g.otherTypes ? g.otherTypes.bytes : 0) : 0;
  if (!g || !g.drives || !g.typed) {
    box.replaceChildren(el('div', 'muted small', g && g.scannedAtUtc ? 'After the next scan: the last one was made before Heiward sorted files by type.' : 'After the first scan.'));
    return;
  }
  if (!media) {
    box.replaceChildren(el('div', 'muted small', 'The last scan found no photos or videos on these drives.'));
    return;
  }
  const rows = el('div', 'type-rows');
  for (const t of g.otherTypes ? [...g.types, g.otherTypes] : g.types) {
    const mixed = t.kind === 'mixed';
    const row = el('div', 'type-row');
    row.title = (mixed ? t.type + ' types: ' : '') + count(t.files, 'file', 'files') + ', ' + bytes(t.bytes) + (mixed ? '' : ' (' + kindClass(t.kind) + ')');
    const meter = el('span', 'type-meter');
    const fill = el('span', 'fill k-' + (mixed ? 'other' : kindClass(t.kind)));
    fill.style.width = Math.max(1.5, (100 * t.bytes) / media) + '%';
    meter.append(fill);
    row.append(el('span', 'type-name' + (mixed ? ' muted' : ''), mixed ? 'Others' : t.type.toUpperCase() || '(none)'),
      meter, el('span', 'type-pct', share(t.bytes, media)), el('span', 'muted small type-bytes', bytes(t.bytes)));
    rows.append(row);
  }
  const files = g.types.reduce((n, t) => n + t.files, 0) + (g.otherTypes ? g.otherTypes.files : 0);
  box.replaceChildren(el('div', 'muted small', count(files, 'photo or video', 'photos and videos') + ', ' + bytes(media) + ' in all'), rows);
}

// ---------------------------------------------------------------- settings

// Every switch in one place: how hard scans work, automatic cleanup, the history, developer mode. The
// rest of settings.json (folders, file types, the AI device) is listed with where to change it.
function renderSettings(s) {
  // The Dev Drives job's switch is on its card, on the Drives tab: while it offers something, this says where.
  const dd = devDrivesPointer(s.devDrives);
  $('settings-devdrives').replaceChildren(...(dd ? [dd] : []));
  renderScanCard(s);
  renderRemoteCard(s);
  renderAutoCard(s);
  renderHistoryCard(s);
  renderGameModeCard(s);
  renderDevModeCard(s);
  renderMoreCard(s);
  renderUpdatesCard(s);
}

// What's read once, behind the About button beside Settings (as on Manor's and every kit agent's page): this
// build, the license's notice, Castellan without Manor, and where its work runs. Its switches stay in Settings.
function renderAbout(s) {
  renderAboutCard(s);
  renderManorCard(s.manorCard);
  renderWhereCard(s);
}

const outLink = (text, href) => {
  const a = el('a', null, text);
  a.href = href;
  a.target = '_blank';
  a.rel = 'noopener noreferrer';
  return a;
};

/**
 * The tour (tour.js) again, from About and Settings. It opens at #/tour, as Manor's Take the tour does, over the home
 * page, and ends there; Back returns to where it was taken from. Taken again, its end writes nothing: only a new
 * install's tour, the one that opens by itself, is marked done.
 */
function takeTheTour() {
  location.hash = '#/tour';
}

/** This build of Heiward and where it came from, the tour again, and the license's "appropriate legal notices". */
function renderAboutCard(s) {
  const [version, commit] = s.about.build.split('+');
  const card = el('div', 'auto-card about');
  const row = el('div', 'auto-row');
  const text = el('div', 'auto-text');
  text.append(el('div', 'auto-title', 'Version ' + version));
  // The commit it was built from is for developers: only with developer mode on.
  if (s.dev.enabled) {
    const built = el('div', 'muted small', commit ? 'Built from commit ' : 'Built from an unknown commit.');
    if (commit) built.append(outLink(commit.slice(0, 7), 'https://github.com/Jcollier0120/Heiward/commit/' + commit), '.');
    text.append(built);
  }
  const from = el('div', 'muted small');
  const update = s.about.update || {};
  if (s.about.store) from.append('From the Microsoft Store, which keeps it up to date.');
  else if (s.about.dev) from.append('A development build, kept apart from the installed Heiward.');
  else if (update.by === 'manor') from.append('From GitHub. Manor keeps it up to date.');
  else from.append('From GitHub: new versions are on its ', outLink('releases page', 'https://github.com/Jcollier0120/Heiward/releases'), '.');
  text.append(from);
  row.append(text);
  card.append(row);
  // The tour again, where people look for help: the app window has no address bar to type #/tour in.
  const tour = el('div', 'auto-row tour-again');
  const tourText = el('div', 'auto-text');
  tourText.append(el('div', 'auto-title', 'The tour'),
    el('div', 'muted small', 'A short walk through the page: what Heiward does, the choices that are yours, and each part of the page.'));
  const take = el('button', 'btn secondary', 'Take the tour');
  take.addEventListener('click', takeTheTour);
  tour.append(tourText, take);
  card.append(tour);
  // The license notice the AGPL asks for, with the copyright of the code Heiward includes. Its full text and the
  // third-party notices are the ones this hei.exe carries (LicenseTexts.cs).
  const foot = el('div', 'auto-foot');
  const license = el('div', 'muted small', 'Heiward is free software: you can share and change it under the ');
  license.append(outLink('GNU AGPL v3', '/license.txt'),
    '. It comes with no warranty. Its ', outLink('source code', 'https://github.com/Jcollier0120/Heiward'), ' is on GitHub. It includes code from ',
    outLink('Video Duplicate Finder', 'https://github.com/0x90d/videoduplicatefinder'),
    ' (© 0x90d and contributors), under the same license, and the work of others, each under its own: see the ',
    outLink('third-party notices', '/third-party-notices.txt'), '.');
  foot.append(license);
  card.append(foot);
  $('about-card').replaceChildren(card);
}

/** Settings' Updates: updating by itself, for the copy from GitHub. Hidden when something else updates it (the Store, Manor) or for a development build. */
function renderUpdatesCard(s) {
  const update = s.about.update || {};
  const card = el('div', 'auto-card');
  // The copy from GitHub, when nothing else updates it: its switch, and what the last daily look found (SelfUpdate).
  if (update.switch) {
    const updateRow = el('div', 'auto-row');
    updateRow.append(toggleSwitch(update.on, 'Update by itself', settingsBusy, (on) => saveSettings({ autoUpdate: on })));
    const updateText = el('div', 'auto-text');
    updateText.append(el('div', 'auto-title', 'Update by itself'),
      el('div', 'muted small', update.on
        ? 'Once a day Heiward looks for a new version on GitHub, and installs it while no scan runs. Your settings stay as they are.'
        : 'Off: new versions wait for you on its releases page.'));
    const last = update.last;
    if (update.on && last) {
      const said = last.outcome === 'up to date' ? 'Up to date'
        : last.outcome.startsWith('updating') ? 'Updating to ' + last.latest
        : last.outcome.startsWith('couldn') ? 'Couldn\'t look for one'
        : last.outcome.charAt(0).toUpperCase() + last.outcome.slice(1);
      const line = el('div', 'muted small', said + ': looked ' + ago(last.checkedAtUtc) + '.');
      line.title = last.outcome;
      updateText.append(line);
    }
    updateRow.append(updateText);
    card.append(updateRow);
  }
  $('updates-section').classList.toggle('hidden', !card.childElementCount);
  $('updates-card').replaceChildren(card);
}

/**
 * Developer mode: the daily developer check, the Developer area (from the home page), and its automatic cleanup, or none of it.
 * With Manor installed and its Developer options set, they decide, for every agent in the manor: the card says which way, with a
 * link to change it in Manor, in place of the switch, as the Theme menu does for Manor's theme.
 */
function renderDevModeCard(s) {
  const on = s.dev.enabled;
  const manor = s.dev.manor;
  // Under Manor with its Developer options off, nothing of developer mode shows: no switch, and no pitch to developers.
  const hidden = !!manor && !on;
  $('devmode-section').classList.toggle('hidden', hidden);
  if (hidden) { $('devmode-card').replaceChildren(); return; }
  const card = el('div', 'auto-card');
  const row = el('div', 'auto-row');
  if (!manor) row.append(toggleSwitch(on, 'Developer mode', settingsBusy, (next) => saveSettings({ developerMode: next })));
  // Where Reeve keeps git state, worktrees are only measured here, and merged branches are its.
  const what = reeveRole() ? 'build outputs of projects you\'ve left, package caches, emulator images, old temp files and crash dumps, and the space worktrees take'
    : 'build outputs and worktrees of projects you\'ve left, package caches, emulator images, old temp files and crash dumps, and branches already merged';
  const text = el('div', 'auto-text');
  text.append(el('div', 'auto-title', 'Developer mode'));
  if (manor) {
    const note = el('div', 'manor-decides small', manor.note + '. ');
    const link = el('a', null, `Change it in ${manor.name}`);
    link.href = manor.url;
    note.append(link);
    text.append(note);
  }
  text.append(el('div', 'muted small', on
    ? 'Once a day Heiward also looks for what development tools recreate: ' + what + '. The Developer area, from the home page, shows them' +
      (stewardRole() ? '' : ' beside your repositories\' open pull requests') + ', and automatic cleanup can take what it checks.'
    : 'Off: nothing of it is checked or shown. For developers: a Developer area with your repositories\' open pull requests, and what development tools recreate: ' + what + '.'));
  // At a manor, who looks after the rest.
  if (on) for (const role of [reeveRole(), stewardRole()]) if (role) text.append(roleNote(role));
  row.append(text);
  card.append(row);
  $('devmode-card').replaceChildren(card);
}

/**
 * Game mode: the daily look at the games, the Games area (from the home page), and its automatic cleanup, or none of it. Heiward's
 * own switch; once Manor passes it down (its settings' "gameMode"), the card says which way, with a link, in place of the switch.
 */
function renderGameModeCard(s) {
  const on = s.games.enabled;
  const manor = s.games.manor;
  const card = el('div', 'auto-card');
  const row = el('div', 'auto-row');
  if (!manor) row.append(toggleSwitch(on, 'Game mode', settingsBusy, (next) => saveSettings({ gameMode: next })));
  const text = el('div', 'auto-text');
  text.append(el('div', 'auto-title', 'Game mode'));
  if (manor) {
    const note = el('div', 'manor-decides small', manor.note + '. ');
    const link = el('a', null, `Change it in ${manor.name}`);
    link.href = manor.url;
    note.append(link);
    text.append(note);
  }
  text.append(el('div', 'muted small', on
    ? 'Once a day Heiward also looks at your games: what each launcher has installed and where, leftovers of games you\'ve uninstalled, ' +
      'launchers\' download caches, shader caches, crash dumps, a game installed twice, and games you haven\'t played in months. ' +
      'The Games area, from the home page, shows them. What you remove goes to the Recycle Bin; your games\' own files and your saves are never touched.'
    : 'Off: nothing of it is checked or shown. For gamers: a Games area with your games by launcher and drive, and what they leave behind, to clean up.'));
  row.append(text);
  card.append(row);
  $('gamemode-card').replaceChildren(card);
}

function renderHistoryCard(s) {
  const card = el('div', 'auto-card');
  card.append(historyBar(s, true));
  $('history-card').replaceChildren(card);
}

/**
 * Where AI matching last ran, as the manor's programs name it (npu, cpu, gpu-…: they take turns on each through
 * its lock), why it fell back, the devices that failed for Heiward lately, which its Auto leaves alone for
 * 10 minutes (Heiward's own marks: other programs' failures, of their model servers, don't count here), and the
 * graphics cards that can't be used on this PC at all (GpuChecks.Unusable), which aren't failures.
 */
function acceleratorNotes(a, dev) {
  const notes = [];
  if (!a) return notes;
  if (a.inUse) {
    const where = a.card ? 'the ' + a.card : a.inUse === 'npu' ? 'the NPU' : a.inUse === 'cpu' ? 'the processor' : dev ? a.inUse : 'the graphics card';
    // The manor's ids for its accelerators (npu, gpu-…) and why one failed are for developers.
    notes.push(el('div', 'muted small', 'Last ran on ' + where + (dev ? ' (' + a.inUse + ')' : '') + '.'));
  }
  if (a.fallback && dev) notes.push(el('div', 'small gpu-note', 'It fell back: ' + a.fallback + '.'));
  const until = (iso) => new Date(iso).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' });
  for (const f of a.failed || []) {
    notes.push(el('div', 'small gpu-note', (f.name.startsWith('the ') ? 'The ' + f.name.slice(4) : f.name) + (dev ? ' (' + f.id + ')' : '') + ' failed at ' +
      until(f.sinceUtc) + ', so Heiward leaves it until ' + until(f.untilUtc) + (dev ? ': ' + f.reason : '.')));
  }
  // A graphics card Windows lists that nothing can use (a Windows Sandbox lists the host's): no fault, one plain line.
  for (const u of a.unusable || []) {
    const on = a.inUse === 'npu' ? 'the NPU' : a.card && a.card !== u.name ? 'the ' + a.card : 'the processor';
    notes.push(el('div', 'muted small', 'The ' + u.name + ' can\'t be used for AI matching on this PC, so it runs on ' + on +
      '; Heiward checks the card again after a driver update or a restart' + (dev ? ' (' + u.id + ': ' + u.reason + ').' : '.')));
  }
  return notes;
}

/** Where AI matching runs on this PC, in a sentence, from ai-status.json as the title bar's badge reads it. */
function modelHere(ai, dev) {
  if (!ai) return '';
  if (ai.device === 'off') return 'On this PC it\'s off: its components aren\'t installed' + (dev ? ' ("hei setup" installs them).' : '.');
  const where = ai.device === 'NPU' ? 'the ' + (ai.npuDisplayName || ai.npuName || 'NPU')
    : ai.device === 'GPU' ? 'the graphics card' + (ai.card ? ', the ' + ai.card : '') : 'the processor';
  const why = ai.device === 'NPU' ? ''
    : ai.npuVendor === 'None' ? ', as this PC has no NPU'
      : !ai.npuSupported ? ', as this version doesn\'t support its NPU yet'
        : !ai.npuInstalled ? ', as its NPU isn\'t set up' + (dev ? ' ("hei setup")' : '')
          : ai.setting === 'gpu' || ai.setting === 'cpu' ? ', as Heiward\'s settings ask' + (dev ? ' (aiDevice)' : '')
            : ', as the NPU couldn\'t run it' + (dev ? ' (heiward.log says why)' : '');
  return 'On this PC it ' + (ai.source === 'scan' ? 'ran' : 'runs') + ' on ' + where + why + '.';
}

/**
 * Where its work runs, in plain words, so processor and graphics use that comes and goes needs no explaining: the model
 * (on this PC, as the badge says), video frames, files, when scans run and how hard, the turns on the NPU, and why the
 * meters move. Every agent at the manor has this section; its facts are Heiward's own (OnnxEmbedder, HardwareVideoDecode,
 * ReportBuilder.ContentHashes, Scheduler, ScanPace, NpuLock).
 */
function renderWhereCard(s) {
  const c = s.config;
  const speed = c.scanSpeed === 'background' || c.scanSpeed === 'full' ? c.scanSpeed : 'auto';
  const background = 'in Windows\' efficiency mode, at low priority and at most ' + c.backgroundCpuPercent + '% of the processor';
  const fast = 'at full speed, on ' + count(c.fullSpeedCores, 'core', 'cores');
  const when = !s.schedule.everyMinutes
    ? (s.about.dev ? 'A development build has no scheduled scans: it scans when you press Scan now.' : 'It scans only when you press Scan now.')
    : 'Heiward ' + (s.schedule.text || 'scans every ' + s.schedule.everyMinutes + ' min') + '; a scan with nothing new is a quick look at the folders.';
  const pace = {
    background: 'Every scan runs ' + background + '.',
    auto: s.schedule.everyMinutes ? 'Scheduled scans run ' + background + '. Scan now, and any scan while this page is open, runs ' + fast + '.'
      : 'Scan now runs ' + fast + '.',
    full: 'Every scan runs ' + fast + (s.schedule.everyMinutes ? ', scheduled ones too.' : '.'),
  }[speed];
  // The model's and its runtimes' names are for developers; otherwise the same in plain words.
  const dev = s.dev.enabled;
  const rows = [
    ['The model', (dev
      ? 'AI matching compares pictures and video frames with DINOv2, a vision model. It runs on the NPU, through its maker\'s runtime ' +
        '(Qualcomm\'s QNN, Intel\'s OpenVINO or AMD\'s Vitis AI, with Windows ML); without an NPU that works, on a graphics card through DirectML; otherwise on the processor. '
      : 'AI matching compares pictures and video frames with a vision model, here on this PC. It runs on the NPU when there\'s one that works, ' +
        'otherwise on the graphics card, otherwise on the processor. ') + modelHere(s.ai, dev)],
    ['Video frames', (dev ? 'FFmpeg decodes the frames Heiward samples' : 'Heiward decodes the frames it samples') + ' from each video. A few videos at a time go to the graphics chip\'s video decoder, ' +
      'which costs the processor little; the rest, and any it can\'t decode, are decoded on the processor. iPhone photos use that decoder too, beside the processor.'],
    ['Files', 'Listing folders, reading files and hashing them is processor and disk work. A rescan reads only new and changed files. ' +
      'Files of the same size are hashed whole, once, to find exact copies; photos are decoded, and the sound of videos fingerprinted, on the processor.'],
    ['When it runs', when + ' ' + pace + ' While a game or anything full screen runs, scans make way.'],
    ['Taking turns', 'On the NPU, the model takes its turn in the queue the household staff on this PC share: Heiward holds the NPU for at most 2 seconds, ' +
      'then joins the back of the line, and work someone is waiting on goes first. On a graphics card it takes that card\'s turn the same way.'],
    ['Why the processor and graphics come and go', 'A scan comes in bursts: the folders, then decoding and comparing what\'s new, then hashing, and between ' +
      'scans Heiward does nothing. The graphics chip is busy only while it decodes videos or runs the model, the NPU in short turns. ' +
      'A scan in the background stays under its cap; one at full speed can fill the processor until it finishes.'],
  ];
  const card = el('div', 'auto-card');
  for (const [title, value] of rows) {
    const r = el('div', 'auto-row');
    const text = el('div', 'auto-text');
    text.append(el('div', 'auto-title', title), el('div', 'muted small', value));
    r.append(text);
    card.append(r);
  }
  $('where-card').replaceChildren(card);
}

/**
 * What the page has no switch for: where it's set, and what it's set to now. What the home page's foot said (what's
 * scanned, skipped file types, the settings file) is here alone since the owner's 2026-11-15 "move the text on this
 * screen at the bottom to the settings screen".
 */
function renderMoreCard(s) {
  const c = s.config;
  // Where each is set (the settings file, its keys) only with developer mode on; plain words otherwise.
  const dev = s.dev.enabled;
  const card = el('div', 'auto-card');
  const extra = c.folders.filter((f) => trimSep(f).length > 3); // not a drive's root
  const device = { npu: 'NPU', gpu: 'graphics card', cpu: 'processor' }[c.aiDevice] || c.aiDevice.toUpperCase();
  const rows = [
    ['What\'s scanned', c.allDrives
      ? 'Every fixed drive, minus Windows, programs, games, app data and code.' + (extra.length ? ' Also: ' + extra.join('; ') : '')
      : c.folders.join('; ') || (dev ? 'Nothing: add folders in the settings file.' : 'Nothing yet: right-click a folder to include it.'),
      (c.allDrives ? 'The folders left out show greyed out as exempt. ' : '') + 'Right-click a folder in a folder\'s view to include it in scans or leave it out.'],
    ['Skipped file types', c.excludeExtensions.length ? c.excludeExtensions.join(' ') : 'None.', dev ? 'excludeExtensions in the settings file.' : null],
    ['Where AI matching runs', c.aiDevice === 'auto'
      ? 'On the NPU when there is one that works, otherwise on the graphics card once Heiward has checked it, otherwise on the processor.'
      : 'On the ' + (dev ? c.aiDevice.toUpperCase() : device) + (c.aiDevice === 'gpu' && s.gpu && (s.gpu.chosen || s.gpu.windowsDefault)
        ? ': the ' + (s.gpu.missing ? s.gpu.windowsDefault : s.gpu.chosen || s.gpu.windowsDefault) : '') + '.',
      dev ? 'aiDevice in the settings file: auto, npu, gpu or cpu.' : null, acceleratorNotes(s.accelerators, dev)],
  ];
  for (const [title, value, how, notes] of rows) {
    const r = el('div', 'auto-row');
    const text = el('div', 'auto-text');
    text.append(el('div', 'auto-title', title), el('div', null, value), ...(notes || []));
    if (how) text.append(el('div', 'muted small', how));
    r.append(text);
    card.append(r);
  }
  const foot = el('div', 'auto-foot');
  if (dev && c.path) {
    const file = el('div', 'muted small', 'Settings file: ');
    file.append(el('code', null, c.path));
    foot.append(file, el('div', 'muted small', 'Changes to the file apply at the next scan. The page\'s own switches above save to it too.'));
  } else {
    foot.append(el('div', 'muted small', 'The switches on this page keep your choices.'));
  }
  // The tour again, as About has it.
  const tour = el('div', 'muted small', 'Not sure what a part of the page is for? ');
  const take = el('button', 'link small', 'Take the tour');
  take.addEventListener('click', takeTheTour);
  tour.append(take);
  foot.append(tour);
  card.append(foot);
  $('more-card').replaceChildren(card);
}

// ---------------------------------------------------------------- scanning and history settings

let settingsBusy = false;

/**
 * Saves, then waits for the page's state to say so: a caller that draws its switches again afterwards (the tour)
 * draws them as saved. Before, it drew them from the state before the save, so a switch's first click sprang back.
 */
async function saveSettings(next) {
  settingsBusy = true;
  try { await post('/api/settings', next); } catch (e) { showError(e.message); }
  settingsBusy = false;
  await refresh(true);
}

/**
 * How hard scans work (ScanPace): always in the background, at full speed while someone waits for them,
 * or always at full speed.
 */
/**
 * Your other PCs (Castellan's Estate): have one whose NPU can scan this PC's photos and videos for it, how that's going,
 * and what it found here. Only where Castellan links PCs that hold the same license: hidden otherwise, free Heiward too.
 */
// The card as last drawn (all but the scan's progress), and how to write new progress into it in place: it's drawn again
// only when what it offers changes, so a poll never swaps a button out from under a click.
let remoteShape = null;
let remoteProgress = null;

function renderRemoteCard(s) {
  const r = s.remote;
  $('remote-section').classList.toggle('hidden', !r);
  if (!r) { remoteShape = null; $('remote-card').replaceChildren(); return; }
  const shape = JSON.stringify({ ...r, asked: r.asked && { pc: r.asked.pc, finished: r.asked.finished, problem: r.asked.problem, waiting: r.asked.waiting, fetching: !!r.asked.fetchedBytes,
    again: r.asked.again, updatedTo: r.asked.updatedTo, done: r.asked.finished ? r.asked.done : 0 } });
  if (shape === remoteShape && $('remote-card').firstChild) {
    if (remoteProgress && r.asked && !r.asked.finished) remoteProgress(r.asked);
    return;
  }
  remoteShape = shape;
  remoteProgress = null;
  const card = el('div', 'auto-card');
  const line = (title, ...notes) => {
    const row = el('div', 'auto-row');
    const text = el('div', 'auto-text');
    text.append(el('div', 'auto-title', title), ...notes.filter(Boolean).map((n) => (typeof n === 'string' ? el('div', 'muted small', n) : n)));
    row.append(text);
    card.append(row);
    return row;
  };
  const a = r.asked;
  if (a && !a.finished) {
    const meter = el('div', 'meter');
    const fill = el('div', 'fill');
    meter.append(fill);
    const stage = el('div', 'muted small');
    const handed = a.fetchedBytes ? el('div', 'muted small') : null;
    remoteProgress = (p) => {
      fill.style.width = (p.total ? Math.max(2, (100 * p.done) / p.total) : 2) + '%';
      stage.textContent = p.stage + (p.total ? ': ' + p.done.toLocaleString() + ' of ' + count(p.total, 'file', 'files') : '');
      if (handed) handed.textContent = bytes(p.fetchedBytes) + ' handed over so far, gently: at very low priority, and never while a game is played here.';
    };
    remoteProgress(a);
    const row = line(a.name + ' is scanning this PC', stage, handed,
      a.waiting === 'game' ? 'Waiting: a game is running on this PC.'
        : a.waiting === 'npu' ? 'Waiting: ' + a.name + '\'s NPU is busy with something more urgent, such as captioning a call. The scan goes on after.'
        : null, meter);
    const stop = el('button', 'btn secondary', 'Stop');
    stop.addEventListener('click', async () => { stop.disabled = true; await post('/api/remote/stop', {}); refresh(); });
    row.append(stop);
  } else if (a && a.problem && a.stopped) {
    // Stopped part way (an update on either PC, a lost link, Stop): Scan again picks up where it stopped, once that PC can.
    const where = a.total ? 'It had checked ' + a.done.toLocaleString() + ' of ' + count(a.total, 'file', 'files') + '.' : null;
    const updated = a.updatedTo ? 'Heiward on ' + a.name + ' was updated since, to ' + a.updatedTo + '.' : null;
    const row = line(a.name + '\'s scan of this PC stopped', a.problem, where, updated,
      a.again ? 'Scan again picks up where it stopped: the files it checked aren\'t read again.'
        : 'Scan again shows here once ' + a.name + ' can scan this PC' + (a.updatedTo || r.updateOn.length || (r.newerOn && r.newerOn.length) ? ', with the same version of Heiward on both PCs' : '') + '. It picks up where it stopped.');
    if (a.again) {
      const go = el('button', 'btn', 'Scan again');
      go.addEventListener('click', async () => {
        go.disabled = true;
        try { await post('/api/remote/scan', { pc: a.pc, name: a.name }); }
        catch { /* shown above, on the next poll */ }
        refresh(true);
      });
      row.append(go);
    }
  } else if (a && a.problem) {
    line(a.name + ' didn\'t scan this PC', a.problem);
  }
  if (!a || a.finished) {
    for (const pc of r.others) {
      if (a && a.again && pc.id === a.pc) continue; // its Scan again is above

      const row = line('Have ' + pc.name + ' scan this PC',
        (pc.npu ? pc.name + '\'s ' + pc.npu : pc.name) + ' finds the copies among this PC\'s photos and videos for it. This PC only lists its files and hands them over, ' +
        'gently: at very low priority, about 20 MB a second, and never while a game is played. Later scans read only what\'s new.',
        'What it finds shows here, marked with its name, and nothing is removed without you.');
      const go = el('button', 'btn', 'Scan this PC');
      go.addEventListener('click', async () => {
        go.disabled = true;
        // Why it couldn't start shows in this card (the state's asked.problem).
        try { await post('/api/remote/scan', { pc: pc.id, name: pc.name }); }
        catch { /* shown above, on the next poll */ }
        refresh(true);
      });
      row.append(go);
    }
    if (r.updateOn.length) line('Update Heiward on ' + r.updateOn.join(' and '), 'It runs another version than this PC\'s, so it can\'t scan this one\'s files until both run the same one.');
    // Older here than there: this PC is the one to update (Castellan does, under Updates).
    if (r.newerOn && r.newerOn.length) line('Update Heiward on this PC', r.newerOn.join(' and ') + ' runs a newer version of Heiward, so it can\'t scan this PC\'s files until both run the same one. Castellan updates it under Updates.');
  }
  if (r.scanningFor) line('Scanning ' + r.scanningFor.name + '\'s files for it', 'Its photos and videos are read over the link and none of them is kept here. ' +
    'At most 8 of this PC\'s cores, in the background, and paused while a game runs here. What it finds goes back to ' + r.scanningFor.name + ', and nothing of the scan stays on this PC.');
  // What a scan here found for another PC, still here: that PC can't be reached, or its Heiward is older.
  for (const h of (r.handingBack || [])) {
    line('What this PC found for ' + h.name + ' waits to go back to it',
      h.why === 'older'
        ? 'Heiward on ' + h.name + ' is older: once it\'s updated, it takes back what this PC found for it, and nothing of it stays here.'
        : h.name + ' can\'t be reached now. This PC offers it back every half hour, and nothing of it stays here once ' + h.name + ' has it.');
  }
  const f = r.found;
  if (f) {
    const row = line(f.setAside ? f.from + '\'s findings are set aside' : f.from + ' found ' + count(f.sets, 'set', 'sets') + ' of copies here',
      f.setAside ? 'They\'re from another version of Heiward: have ' + f.from + ' scan this PC again.' : 'Scanned ' + ago(f.atUtc) + '. They show with this PC\'s own sets, marked "Found by ' + f.from + '".');
    const clear = el('button', 'btn secondary', 'Let go of them');
    clear.addEventListener('click', async () => { clear.disabled = true; await post('/api/remote/clear', {}); refresh(); });
    row.append(clear);
  }
  $('remote-card').replaceChildren(card);
}

function renderScanCard(s) {
  const c = s.config;
  const speed = c.scanSpeed === 'background' || c.scanSpeed === 'full' ? c.scanSpeed : 'auto';
  const card = el('div', 'auto-card');
  const row = el('div', 'auto-row');
  const text = el('div', 'auto-text');
  const head = el('div', 'auto-wait');
  const label = el('label', 'auto-title', 'Scans run');
  label.htmlFor = 'scan-speed';
  const pick = el('select');
  pick.id = 'scan-speed';
  for (const [value, name] of [['background', 'in the background'], ['auto', 'at full speed when you\'re here'], ['full', 'always at full speed']]) {
    const o = el('option', null, name);
    o.value = value;
    o.selected = value === speed;
    pick.append(o);
  }
  pick.disabled = settingsBusy;
  pick.addEventListener('change', () => saveSettings({ scanSpeed: pick.value }));
  head.append(label, pick);
  const background = 'Windows\' efficiency mode, low priority, and at most ' + c.backgroundCpuPercent + '% of the processor';
  const fast = count(c.fullSpeedCores, 'core', 'cores') + ' at normal priority';
  text.append(head, el('div', 'muted small', {
    background: 'Every scan runs in the background: ' + background + '. Slower, and light on the battery and the fans.',
    auto: 'Scan now, and a scheduled scan while this page is open, use ' + fast + '. With the page closed, scheduled scans run in the background: ' + background + '.',
    full: 'Every scan, scheduled ones too, uses ' + fast + ', to finish as fast as it can.',
  }[speed]));
  row.append(text);
  card.append(row);
  // More memory, faster scans (HardwareVideoDecode): how many videos the graphics chip decodes at once.
  const memory = el('div', 'auto-row');
  memory.append(toggleSwitch(c.moreMemory, 'Use more memory to scan faster', settingsBusy, (on) => saveSettings({ moreMemory: on })));
  const memoryText = el('div', 'auto-text');
  memoryText.append(el('div', 'auto-title', 'Use more memory to scan faster'), el('div', 'muted small', c.moreMemory
    ? 'In the background, the graphics chip decodes more videos at once, taking up to ' + bytes(c.moreMemoryBytes) + ' of memory while a scan runs, so it finishes sooner on less of the processor.'
    : 'The graphics chip decodes two videos at once, up to about 1 GB of memory. Scans take longer.'),
    el('div', 'muted small', 'While a game or another 3D program runs, or anything full screen, scans make way: they run in the background with less memory until it\'s closed.'));
  memory.append(memoryText);
  card.append(memory);
  const gpu = gpuSetting(s);
  if (gpu) card.append(gpu);
  const foot = el('div', 'auto-foot');
  foot.append(el('div', 'muted small', s.schedule.everyMinutes && s.agent.firstScanWaits ? 'Heiward\'s first scan waits for you: no drive is scanned on a schedule until it has run.'
    : s.schedule.next ? 'Next scheduled scan: ' + s.schedule.next + '.'
    : s.schedule.everyMinutes === 0 ? 'No scheduled scans: scans run when you press Scan now.'
      : s.dev.enabled ? 'Scheduled scans aren\'t set up on this PC: run "hei install".' : 'Scheduled scans aren\'t set up on this PC: reinstall Heiward to set them up.'));
  card.append(foot);
  $('scan-card').replaceChildren(card);
}

/** "12 GB of its own memory", or "shares the PC's memory" for graphics built into the processor. */
function gpuMemory(memory) {
  return memory >= 512 * 1024 * 1024 ? bytes(memory) + ' of its own memory' : 'shares the PC\'s memory';
}

/**
 * Which graphics card does the GPU work (GpuAdapters): decoding videos and iPhone photos, and AI matching when
 * it runs on the GPU. Only on a PC with more than one, or when the settings name one that's gone. A scan keeps
 * the card it started on, so the choice is locked while one runs, and a change applies from the next scan.
 */
function gpuSetting(s) {
  const g = s.gpu;
  if (!g || (g.cards.length < 2 && !g.chosen)) return null;
  const row = el('div', 'auto-row');
  const text = el('div', 'auto-text');
  const head = el('div', 'auto-wait');
  const label = el('label', 'auto-title', 'Graphics card');
  label.htmlFor = 'gpu-pick';
  const pick = el('select');
  pick.id = 'gpu-pick';
  const options = [['', 'Windows\' default' + (g.windowsDefault ? ' (' + g.windowsDefault + ')' : '')]];
  for (const c of g.cards) {
    options.push([c.key, c.key + ', ' + (c.memory >= 512 * 1024 * 1024 ? bytes(c.memory) : 'shared memory') +
      (c.key === g.recommended ? ' (recommended)' : '')]);
  }
  if (g.missing) options.push([g.chosen, g.chosen + ' (not on this PC now)']);
  for (const [value, name] of options) {
    const o = el('option', null, name);
    o.value = value;
    o.selected = value === g.chosen;
    pick.append(o);
  }
  pick.disabled = settingsBusy || g.locked;
  pick.addEventListener('change', () => saveSettings({ gpu: pick.value }));
  head.append(label, pick);
  const ai = s.ai && ['NPU', 'GPU', 'CPU'].includes(s.ai.device) ? s.ai.device : null;
  text.append(head, el('div', 'muted small', s.config.aiDevice === 'gpu' || ai === 'GPU'
    ? 'It runs AI matching, and decodes videos and iPhone photos.'
    : 'It decodes videos and iPhone photos' + (ai ? '; AI matching runs on the ' + ai + '.' : '.')));
  if (g.locked) text.append(el('div', 'small gpu-note', g.lockedText));
  else if (g.missing) text.append(el('div', 'small gpu-note', g.chosen + ' isn\'t on this PC now, so scans use Windows\' default until it\'s back, or you choose another.'));
  else text.append(el('div', 'muted small', 'A scan keeps the card it started on: a change applies from the next scan.'));
  row.append(text);
  return row;
}

// ---------------------------------------------------------------- setup

// Heiward's first run, on this page (StoreSetup): the GitHub exe's setup window (serve --setup, which the downloaded
// exe opens as an app window of its own) and the Store version's first start, which has no console. A welcome, then
// the questions the console setup asks: where the AI runs (the NPU it found, named, unless the user overrides it,
// against the page's advice), when to scan (on the GPU or CPU), how hard scans work, and whether to remove a copy
// installed from GitHub. Then the install's progress beside a slideshow of what Heiward does (tools/art/make-art.mjs
// draws the slides), and Done, with Castellan, the household staff Heiward is part of. The page keeps the setup's look
// (html.setup-mode) until Open Heiward.
const SETUP_SLIDES = [
  ['found', 'Look-alike photos and videos, found'],
  ['npu', 'AI on your NPU, not in the cloud'],
  ['safe', 'Nothing goes until you say so'],
  ['gentle', 'Gentle in the background'],
  ['more', 'Games and code, tidied too'],
  ['castellan', 'Heiward works for Castellan'],
];
// Where the AI won't run on an NPU (this PC has none, or the person chose the graphics card or the processor), the slides
// that say NPU give way to the graphics card's, as Castellan's own setup does: make-art.mjs draws both.
const GPU_SLIDES = { npu: ['gpu', 'AI on your GPU, not in the cloud'], castellan: ['castellan-gpu', 'Heiward works for Castellan'] };
const SETUP_STEPS = [['welcome', 'Welcome'], ['pc', 'Your PC'], ['progress', 'Setting up'], ['done', 'Done']];
// The install's output, as stages: each matches the lines Installer.InstallStepsAsync writes when it gets there.
const SETUP_STAGES = [
  ['Getting what the AI needs', /^(Prerequisites|Copy )/],
  ['Finding where the AI runs best', /^(NPU found|AI matching|No NPU|The .+ could not run|This build does not|GPU pack|Graphics card)/],
  ['Saving your settings and schedule', /^(Settings:|Remove the copy from GitHub)/],
  ['Adding Heiward to Start and notifications', /^(Start menu|Notifications|Apps & Features|heiward: links)/],
];
// More memory, the history, game mode and developer mode are the Settings page's own switches (moreMemory, keepHistory,
// gameMode, developerMode), saved there before the install runs, which keeps them; null until the form is built from the
// settings as they are.
const setupAnswers = {
  device: null, onDemand: false, scanSpeed: 'background', removeGitHubCopy: true, gpu: null, moreMemory: null, keepHistory: null,
  gameMode: null, developerMode: null,
};
let setupRetry = false;
let setupStep = 'welcome'; // before the install: the welcome or the questions
let setupShown = null; // the view built last: each is built once, so a poll doesn't reset the answers or the slideshow
let setupRan = false; // this page ran the install: Done shows until Open Heiward
let setupRun = null; // the progress view's parts a poll updates
let slideTimer = null;

/** Scans only when the person presses Scan now: asked when the AI runs on the GPU or the CPU. */
const setupOnDemand = () => setupAnswers.device !== 'npu' && setupAnswers.onDemand;

/** Whether the page shows the setup: until it's done, and after, until Open Heiward when this page ran it. */
const setupShowing = (s) => s.setup.needed || setupRan;

/**
 * Whether the AI runs on an NPU: the answer once the person gave it; before that, whether setup found one it can use;
 * once Heiward is set up (the uninstall's slides), where its AI ran last.
 */
function setupOnNpu() {
  if (setupAnswers.device) return setupAnswers.device === 'npu';
  if (!state) return false;
  return state.setup.needed ? !!state.setup.npu : !!(state.ai && state.ai.device === 'NPU');
}

/** The slides, with the graphics card's in place of the NPU's where the AI won't run on one. */
const setupSlides = () => SETUP_SLIDES.map(([name, title]) => (!setupOnNpu() && GPU_SLIDES[name]) || [name, title]);

/**
 * The view's buttons (its .setup-bar) go to the footer, beside the license line: they stay in reach at any window
 * height, and the page above scrolls, when it has to, without them over it.
 */
function setupFootBar(card) {
  const bar = card.querySelector('.setup-bar');
  $('setup-bar').replaceChildren(...(bar ? [bar] : []));
  card.scrollTop = 0;
}

/** Castellan's site, from the page's poll (ManorCard.ManorSiteUrl), as the home page's Castellan card has it. */
function castellanLink(text, cls) {
  const a = outLink(text, state.setup.site);
  if (cls) a.className = cls;
  return a;
}

/** The setup's pictures, one every 8 seconds, and a dot for each to pick it. */
function setupSlideshow(start) {
  clearInterval(slideTimer);
  const box = el('figure', 'setup-show');
  const img = el('img', 'setup-show-img');
  const dots = el('div', 'setup-dots');
  const slides = setupSlides();
  let at = 0;
  const show = (n) => {
    at = (n + slides.length) % slides.length;
    img.src = '/setup/' + slides[at][0] + '.svg';
    img.alt = slides[at][1];
    img.classList.remove('in');
    void img.offsetWidth; // the fade again, for the next picture
    img.classList.add('in');
    [...dots.children].forEach((d, k) => d.setAttribute('aria-current', String(k === at)));
  };
  const restart = () => {
    clearInterval(slideTimer);
    slideTimer = setInterval(() => { if (document.visibilityState === 'visible') show(at + 1); }, 8000);
  };
  slides.forEach(([name, title], k) => {
    new Image().src = '/setup/' + name + '.svg'; // ready before its turn
    const dot = el('button', 'setup-dot');
    dot.type = 'button';
    dot.title = title;
    dot.setAttribute('aria-label', title);
    dot.addEventListener('click', () => { show(k); restart(); });
    dots.append(dot);
  });
  show(start || 0);
  restart();
  box.append(img, dots);
  return box;
}

function setupStepsRail(view) {
  const firstRun = state && state.setup.firstRun;
  const steps = SETUP_STEPS.filter(([id]) => firstRun || id !== 'welcome');
  const now = steps.findIndex(([id]) => id === view);
  $('setup-steps').setAttribute('aria-label', 'Setup steps');
  $('setup-steps').replaceChildren(...steps.map(([, label], i) => stepItem(label, i, now)));
}

/** A step on the rail under the banner: done, now, or to come. The uninstall's rail has them too. */
function stepItem(label, i, now) {
  const li = el('li', i < now ? 'done' : i === now ? 'now' : null);
  li.append(el('span', 'setup-step-dot', i < now ? '' : String(i + 1)), el('span', null, label));
  if (i < now) li.firstChild.append(icon('check'));
  if (i === now) li.setAttribute('aria-current', 'step');
  return li;
}

/** The NPU setup found, named as Windows lists it: the AI runs on it unless the user picks otherwise. */
function npuFound(setup) {
  const card = el('div', 'setup-found');
  const text = el('div', 'setup-found-text');
  text.append(el('span', 'setup-chip', 'NPU detected'), el('div', 'setup-found-name', setup.npuName));
  if (setup.npuHardware) text.append(el('div', 'muted small', setup.npuHardware));
  text.append(el('div', 'muted small', 'Heiward runs its AI matching on it: the NPU is built for this work, uses far less power than ' +
    'the graphics card or the processor, and leaves them free for you.'));
  // Its pack's own terms (Qualcomm's), named before the install downloads it, which it does whichever device is picked.
  if (setup.npuLicense) {
    const terms = el('div', 'muted small', 'Setup downloads its maker\'s libraries for it, whichever device you pick. ' +
      'They come under their own terms, the ');
    terms.append(outLink(setup.npuLicense, '/npu-license.pdf'), ', which setting up Heiward accepts.');
    text.append(terms);
  }
  card.append(icon('chip', 'setup-found-icon'), text);
  return card;
}

function setupChoice(title, name, options, current, onPick) {
  const box = el('fieldset', 'setup-question');
  box.append(el('legend', 'auto-title', title));
  for (const [value, label, detail] of options) {
    const row = el('label', 'setup-option');
    const radio = el('input');
    radio.type = 'radio';
    radio.name = name;
    radio.value = String(value);
    radio.checked = value === current;
    radio.addEventListener('change', () => { if (radio.checked) onPick(value); });
    const text = el('span');
    text.append(el('span', 'setup-label', label), el('span', 'muted small', detail));
    row.append(radio, text);
    box.append(row);
  }
  return box;
}

async function startSetup(button) {
  button.disabled = true;
  try {
    // The switches first, through Settings' own save: the install reads settings.json and keeps them. Game and developer
    // mode only where they're Heiward's own: where Manor decides them, the page asked nothing.
    const switches = { moreMemory: setupAnswers.moreMemory, keepHistory: setupAnswers.keepHistory };
    if (setupAnswers.gameMode != null && !state.games.manor) switches.gameMode = setupAnswers.gameMode;
    if (setupAnswers.developerMode != null && !state.dev.manor) switches.developerMode = setupAnswers.developerMode;
    await post('/api/settings', switches);
    await post('/api/setup', {
      device: setupAnswers.device,
      onDemand: setupOnDemand(),
      scanSpeed: setupAnswers.scanSpeed,
      removeGitHubCopy: !!state.setup.gitHubCopy && setupAnswers.removeGitHubCopy,
      gpu: state.setup.gpus && state.setup.gpus.length > 1 ? setupAnswers.gpu : null,
    });
    setupRetry = false;
    setupRan = true;
    refresh(true);
  } catch (e) {
    showError(e.message);
    button.disabled = false;
  }
}

function renderSetup(s) {
  for (const id of ['home', 'settingsview', 'aboutview', 'devview', 'gamesview', 'folder']) $(id).classList.add('hidden');
  $('setup').classList.remove('hidden');
  document.documentElement.classList.add('setup-mode');
  document.title = 'Set up Heiward';
  const setup = s.setup;
  $('setup-version').textContent = setup.version ? 'Version ' + setup.version : '';
  for (const a of document.querySelectorAll('#setup a[data-castellan]')) a.href = setup.site;
  // The Store version, while Castellan keeps Heiward on this PC (CastellanCopy): no setup, only where Heiward is.
  if (setup.castellan) {
    document.title = 'Heiward';
    $('setup-steps').replaceChildren();
    if (setupShown === 'castellan') return;
    setupShown = 'castellan';
    setupRun = null;
    clearInterval(slideTimer);
    const card = $('setup-card');
    card.className = 'setup-card setup-pc setup-kept';
    card.replaceChildren(...setupKeptByCastellan(setup));
    setupFootBar(card);
    return;
  }
  // The Store version's setup has no welcome: Heiward's Store page was that.
  if (!setup.firstRun && setupStep === 'welcome') setupStep = 'pc';
  const view = !setup.needed ? 'done' : setup.running || (setup.failed && !setupRetry) ? 'progress' : setupStep;
  if (view === 'progress') setupRan = true;
  setupStepsRail(view);
  if (view === 'progress') { renderSetupProgress(setup, s); return; }
  if (setupShown === view) return;
  setupShown = view;
  setupRun = null;
  const card = $('setup-card');
  card.className = 'setup-card setup-' + view;
  if (view === 'welcome') card.replaceChildren(...setupWelcome(setup));
  else if (view === 'pc') card.replaceChildren(...setupForm(s));
  else card.replaceChildren(...setupDone(s));
  setupFootBar(card);
}

/**
 * Castellan installed Heiward from GitHub and keeps it up to date: this copy from the Microsoft Store stands aside. It
 * removes nothing, sets nothing up, and leaves that copy's page where it is; Open Heiward goes there.
 */
function setupKeptByCastellan(setup) {
  const head = el('div', 'setup-head');
  head.append(el('div', 'setup-eyebrow', 'Heiward from the Microsoft Store'),
    el('h1', 'setup-title', 'Castellan already keeps Heiward on this PC'),
    el('p', 'setup-lead', 'Castellan installed Heiward here and keeps it up to date, so this copy from the Microsoft Store isn\'t needed. ' +
      'Only one copy runs on a PC: Castellan\'s carries on as it is, with your settings, the report and the history.'));
  const open = el('a', 'btn setup-go', 'Open Heiward');
  open.href = setup.castellan.url;
  const actions = el('div', 'setup-actions setup-bar');
  actions.append(open);
  return [head, actions,
    el('p', 'muted setup-note', 'You can uninstall this app from the Microsoft Store in Settings > Apps > Installed apps. ' +
      'Castellan\'s Heiward, your settings and the history stay.')];
}

function setupWelcome(setup) {
  const text = el('div', 'setup-col');
  text.append(el('div', 'setup-eyebrow', 'Free · open source · AI on your PC'));
  const h = el('h1', 'setup-title', 'Find the look-alike photos and videos ');
  h.append(el('span', 'setup-hl', 'filling your PC'));
  text.append(h, el('p', 'setup-lead', 'Heiward looks through your pictures and videos with AI that runs on this PC, on its NPU when it has one, ' +
    'lists the copies side by side, and leaves the choice to you.'));
  const facts = el('ul', 'setup-facts');
  for (const [lead, rest] of [
    ['Not just exact copies:', 'resized, edited, re-saved and burst shots too.'],
    ['Private:', 'the AI runs here, and none of your files are sent online.'],
    ['Nothing goes until you say so:', 'what you choose goes to the Recycle Bin.'],
    ['Gentle:', 'it scans in the background, and makes way for games and a low battery.'],
  ]) {
    const li = el('li');
    li.append(icon('check'), el('span', null, ''));
    li.lastChild.append(el('b', null, lead + ' '), document.createTextNode(rest));
    facts.append(li);
  }
  text.append(facts);
  const part = el('p', 'setup-part');
  part.append(document.createTextNode('Heiward is part of Castellan, a household staff that looks after your PC, with its AI on the PC itself. '), castellanLink('castellan-software.com'));
  const go = el('button', 'btn setup-go', 'Get started');
  go.addEventListener('click', () => { setupStep = 'pc'; renderSetup(state); });
  const actions = el('div', 'setup-actions setup-bar');
  actions.append(go);
  text.append(actions, part);
  const art = el('div', 'setup-col setup-art');
  art.append(setupSlideshow(0));
  return [text, art];
}

function setupForm(s) {
  clearInterval(slideTimer);
  const setup = s.setup;
  if (!setupAnswers.device) setupAnswers.device = setup.npu ? 'npu' : 'gpu';
  const head = el('div', 'setup-head');
  head.append(el('h1', 'setup-title', 'Your PC'), el('p', 'setup-lead', 'How Heiward works on this PC. You can change any of it later, in Settings.'));
  // The questions, in as many columns as the window has room for (.setup-questions), each card whole in one, so a
  // wide-ish window shows them all at once.
  const parts = [];
  if (setup.npu) parts.push(npuFound(setup));
  // The plain "no NPU" line gives way on the shortest windows (setup-why-plain): the choices say as much.
  const noNpu = setup.npu ? null : el('p', 'muted small setup-why' + (setup.unsupportedNpu ? '' : ' setup-why-plain'), (setup.unsupportedNpu
    ? 'This version of Heiward can\'t use this PC\'s NPU yet (' + setup.unsupportedNpu + '), so'
    : 'This PC has no NPU, so') + ' AI matching runs on the graphics card or the processor.');

  // Where the AI runs. With an NPU, the GPU and the CPU stay available, with advice against them.
  const devices = [];
  if (setup.npu) devices.push(['npu', 'On the NPU (recommended)', 'The ' + setup.npuName + '. Scans run every hour, and step aside on a low battery.']);
  devices.push(['gpu', 'On the graphics card' + (setup.npu ? '' : ' (recommended)'), 'Any DirectX 12 GPU: fast, and lighter on power than the processor. It downloads about 215 MB more.']);
  devices.push(['cpu', 'On the processor', 'Works on every PC, and uses the most power.']);
  const advice = el('p', 'setup-advice', 'Not recommended on this PC. The ' + setup.npuName + ' does this work on far less power. ' +
    'On the graphics card or the processor, scans draw more power and run warmer, so scheduled ones run only every 6 hours ' +
    'on AC power, and the NPU sits idle.');
  const go = el('button', 'btn setup-go');
  const when = setupChoice('When should it look for new duplicates?', 'setup-when', [
    [false, 'Every 6 hours, on AC power (recommended)', 'Scans skip themselves on battery.'],
    [true, 'Only when I press Scan now', 'Nothing runs on a schedule, and no scan starts after setup.'],
  ], setupAnswers.onDemand, (v) => { setupAnswers.onDemand = v; sync(); });
  // "Set up and scan" only when a scan follows: with scans only on demand, none does until Scan now.
  function sync() {
    advice.classList.toggle('hidden', !setup.npu || setupAnswers.device === 'npu');
    when.classList.toggle('hidden', setupAnswers.device === 'npu');
    go.textContent = 'Set up';
  }
  const where = setupChoice('Where should the AI run?', 'setup-device', devices, setupAnswers.device, (v) => { setupAnswers.device = v; sync(); });
  if (noNpu) where.firstChild.after(noNpu);
  where.append(advice);
  sync();
  parts.push(where, when);

  // More than one graphics card: which one does the GPU work (the console setup asks the same, Installer.AskGpu).
  if (setup.gpus && setup.gpus.length > 1) {
    if (setupAnswers.gpu == null) setupAnswers.gpu = setup.recommendedGpu;
    const cards = setupChoice('Which graphics card should Heiward use?', 'setup-gpu', setup.gpus.map((c) => {
      const memory = gpuMemory(c.memory);
      return [c.key, c.key + (c.key === setup.recommendedGpu ? ' (recommended)' : ''), memory[0].toUpperCase() + memory.slice(1) + '.'];
    }), setupAnswers.gpu, (v) => { setupAnswers.gpu = v; });
    cards.append(el('p', 'muted small', 'It decodes videos and iPhone photos, and runs the AI when that\'s on the graphics card. ' +
      'You can choose another one later, in Settings.'));
    parts.push(cards);
  }

  parts.push(setupChoice('How hard should scans work?', 'setup-speed', [
    ['background', 'In the background (recommended)', 'Low power: Windows\' efficiency mode and low priority. Scans take longer.'],
    ['full', 'At full speed', 'As many cores as it takes, at normal priority, to finish as fast as possible.'],
  ], setupAnswers.scanSpeed, (v) => { setupAnswers.scanSpeed = v; }));

  // Two of Settings' switches, with its words, shorter: more memory for faster scans, and the history (its Clear history
  // stays in Settings).
  if (setupAnswers.moreMemory == null) setupAnswers.moreMemory = s.config.moreMemory !== false;
  if (setupAnswers.keepHistory == null) setupAnswers.keepHistory = s.config.keepHistory !== false;
  const switches = el('fieldset', 'setup-question setup-switches');
  switches.append(el('legend', 'auto-title', 'Memory and history'));
  const memoryText = el('div', 'muted small');
  const historyText = el('div', 'muted small');
  const words = () => {
    memoryText.textContent = setupAnswers.moreMemory
      ? 'More videos decoded at once, with up to ' + bytes(s.config.moreMemoryBytes) + ' of memory while a scan runs, so it finishes sooner. Games and full-screen programs come first.'
      : 'Two videos decoded at once, with up to about 1 GB of memory. Scans take longer.';
    historyText.textContent = setupAnswers.keepHistory
      ? 'What\'s cleaned up or kept is listed under History, with file names.'
      : 'Off: nothing new is listed, and no file names are kept. Sets you kept still stay hidden.';
  };
  const memoryRow = el('div', 'auto-row');
  const memoryInfo = el('div', 'auto-text');
  memoryInfo.append(el('div', 'auto-title', 'Use more memory to scan faster'), memoryText);
  memoryRow.append(toggleSwitch(setupAnswers.moreMemory, 'Use more memory to scan faster', false, (on) => { setupAnswers.moreMemory = on; words(); }), memoryInfo);
  const historyRow = el('div', 'auto-row');
  const historyInfo = el('div', 'auto-text');
  historyInfo.append(el('div', 'auto-title', 'Keep a history'), historyText);
  historyRow.append(toggleSwitch(setupAnswers.keepHistory, 'Keep a history', false, (on) => { setupAnswers.keepHistory = on; words(); }), historyInfo);
  words();
  switches.append(memoryRow, historyRow);
  parts.push(switches);
  const modes = setupModes(s);
  if (modes) parts.push(modes);

  // A copy installed from GitHub, on the Store version's first run: this one replaces it, and the Store keeps it up to date.
  if (setup.gitHubCopy != null) {
    const box = el('fieldset', 'setup-question');
    box.append(el('legend', 'auto-title', 'Heiward from GitHub'));
    const row = el('label', 'setup-option');
    const check = el('input');
    check.type = 'checkbox';
    check.checked = setupAnswers.removeGitHubCopy;
    check.addEventListener('change', () => { setupAnswers.removeGitHubCopy = check.checked; });
    const text = el('span');
    text.append(el('span', 'setup-label', 'Remove the copy installed from GitHub' + (setup.gitHubCopy ? ' (' + setup.gitHubCopy + ')' : '') + ' (recommended)'),
      el('span', 'muted small', 'The Microsoft Store keeps this version up to date by itself: new versions arrive automatically, with ' +
        'nothing to download from GitHub. Removing the old copy takes away its shortcuts, its entry in Installed apps and its folder. ' +
        'Your settings, the report and the history stay: this version uses them.'));
    row.append(check, text);
    box.append(row);
    parts.push(box);
  }

  go.addEventListener('click', () => startSetup(go));
  // The note last in the columns, under the shortest, rather than a line of its own below them. On the shortest windows
  // the head gives way, and the note says what it said (setup-later).
  const note = el('p', 'muted small setup-note', (setup.firstRun ? 'Heiward keeps itself up to date.' : 'The Microsoft Store keeps Heiward up to date.') +
    ' Your photos, videos and files are never deleted unless you choose them on Heiward\'s page.');
  note.append(el('span', 'setup-later', ' You can change any of this later, in Settings.'));
  const questions = el('div', 'setup-questions');
  questions.append(...parts, note);
  const bar = el('div', 'setup-actions setup-bar');
  if (setup.firstRun) {
    const back = el('button', 'btn secondary', 'Back');
    back.addEventListener('click', () => { setupStep = 'welcome'; renderSetup(state); });
    bar.append(back);
  }
  bar.append(go);
  return [head, questions, bar];
}

/**
 * Game mode and developer mode, asked here rather than left to be found in Settings, with Settings' words, shorter. Only
 * where they're Heiward's own switches: where Manor decides one (its Developer options, its game mode), Settings says so
 * and the setup asks nothing about it. Both off unless already on: each adds a daily check.
 */
function setupModes(s) {
  const rows = [];
  const row = (title, on, words, onChange) => {
    const r = el('div', 'auto-row');
    const text = el('div', 'auto-text');
    text.append(el('div', 'auto-title', title), el('div', 'muted small', words));
    r.append(toggleSwitch(on, title, false, onChange), text);
    return r;
  };
  if (!s.games.manor) {
    if (setupAnswers.gameMode == null) setupAnswers.gameMode = !!s.games.enabled;
    rows.push(row('Game mode', setupAnswers.gameMode,
      'Once a day it also finds what games leave behind: leftovers of uninstalled games, download and shader caches, crash ' +
      'dumps. Your games and your saves are never touched.',
      (on) => { setupAnswers.gameMode = on; }));
  }
  if (!s.dev.manor) {
    if (setupAnswers.developerMode == null) setupAnswers.developerMode = !!s.dev.enabled;
    rows.push(row('Developer mode', setupAnswers.developerMode,
      'Once a day it also finds what tools can recreate: build outputs, package caches, old temp files, and the worktrees ' +
      'and merged branches of projects you\'ve left.',
      (on) => { setupAnswers.developerMode = on; }));
  }
  if (!rows.length) return null;
  const box = el('fieldset', 'setup-question setup-switches');
  box.append(el('legend', 'auto-title', 'Games and code'), ...rows);
  return box;
}

/** While the install runs: its stages, its output under Details, and the slideshow; Try again when it failed. */
function renderSetupProgress(setup, s) {
  if (setupShown !== 'progress' || !setupRun) {
    setupShown = 'progress';
    const card = $('setup-card');
    card.className = 'setup-card setup-progress';
    const col = el('div', 'setup-col');
    const title = el('h1', 'setup-title');
    const lead = el('p', 'setup-lead');
    const bar = el('div', 'setup-bar-track');
    bar.append(el('div', 'setup-bar-fill'));
    const stages = el('ol', 'setup-stages');
    for (const [label] of SETUP_STAGES) {
      const li = el('li');
      li.append(el('span', 'setup-stage-mark'), el('span', null, label));
      stages.append(li);
    }
    const details = el('details', 'setup-details');
    const log = el('pre', 'setup-log');
    details.append(el('summary', null, 'Details'), log);
    const again = el('button', 'btn setup-go hidden', 'Try again');
    again.addEventListener('click', () => { setupRetry = true; setupStep = 'pc'; setupShown = null; renderSetup(state); });
    const actions = el('div', 'setup-actions setup-bar');
    actions.append(again);
    col.append(title, lead, bar, stages, details, actions);
    const art = el('div', 'setup-col setup-art');
    art.append(setupSlideshow(1));
    card.replaceChildren(col, art);
    setupFootBar(card);
    setupRun = { title, lead, fill: bar.firstChild, stages, details, log, again };
  }
  const r = setupRun;
  const lines = setup.output || [];
  // The furthest stage the output has reached; the first while it starts.
  let reached = 0;
  SETUP_STAGES.forEach(([, match], i) => { if (lines.some((l) => match.test(l))) reached = i; });
  [...r.stages.children].forEach((li, i) => {
    li.className = i < reached ? 'done' : i === reached ? (setup.failed ? 'failed' : 'now') : '';
    const mark = li.firstChild;
    mark.replaceChildren(i < reached ? icon('check') : setup.failed && i === reached ? icon('alert') : '');
  });
  r.fill.style.width = (setup.failed ? 100 : Math.round(((reached + 0.5) / (SETUP_STAGES.length + 0.5)) * 100)) + '%';
  r.fill.classList.toggle('failed', !!setup.failed);
  r.title.textContent = setup.failed ? 'Setup stopped' : 'Setting up Heiward…';
  r.lead.textContent = setup.failed
    ? 'Something went wrong; Details says what.' + (s.dev.enabled ? ' heiward.log has the rest.' : '')
    : 'Getting the AI ready and finding where it runs best. It takes a minute or two.' + (setupOnDemand()
      ? ' Then Scan now starts the first scan.' : ' Then you choose when the first scan runs.');
  r.again.classList.toggle('hidden', !setup.failed);
  if (setup.failed) r.details.open = true;
  const atBottom = r.log.scrollTop + r.log.clientHeight >= r.log.scrollHeight - 4;
  r.log.textContent = lines.join('\n') || 'Starting…';
  if (atBottom) r.log.scrollTop = r.log.scrollHeight;
}

function setupDone(s) {
  clearInterval(slideTimer);
  const col = el('div', 'setup-col setup-done-col');
  const mark = el('div', 'setup-done-mark');
  mark.append(icon('check'));
  const onDemand = setupOnDemand();
  col.append(mark, el('h1', 'setup-title', 'Heiward is set up'),
    el('p', 'setup-lead', onDemand
      ? 'Press Scan now on Heiward\'s page whenever you like: nothing scans until you do.'
      : 'Its first scan waits for you: Open Heiward, and its tour ends by asking whether to scan now or let it scan by itself.'),
    el('p', 'muted', 'Open it any time from the Start menu or your desktop: Heiward.'));
  const open = el('button', 'btn setup-go', 'Open Heiward');
  open.addEventListener('click', () => {
    setupRan = false;
    setupShown = null;
    document.documentElement.classList.remove('setup-mode');
    document.title = 'Heiward';
    trail.replace('#/');
    route = parseRoute();
    renderRoute();
    // The home page's banners now: the first scan's waits while the tour opens, and asks here if no tour comes.
    renderAgent(state);
  });
  const actions = el('div', 'setup-actions setup-bar');
  actions.append(open);
  col.append(actions);
  // Castellan: the staff Heiward works with, and where to meet them; wired to the graphics card where there's no NPU.
  const more = el('aside', 'setup-castellan');
  const pic = el('img', 'setup-castellan-img');
  pic.src = '/setup/' + (setupOnNpu() ? 'castellan' : 'castellan-gpu') + '.svg';
  pic.alt = 'Heiward among Castellan\'s staff';
  const text = el('div', 'setup-castellan-text');
  text.append(el('div', 'setup-eyebrow castellan', 'Part of Castellan'),
    el('h2', null, 'Heiward has company'),
    el('p', null, 'Castellan is a household staff that looks after your PC: backups, undoing a bad update, display drivers, ' +
      'documents, games and more. Those that use AI run it on this PC, on its NPU when it has one: your files stay here.'),
    castellanLink('Meet the staff at castellan-software.com', 'btn castellan-btn'));
  more.append(pic, text);
  return [col, more];
}

// ---------------------------------------------------------------- uninstall

// Settings > Apps' uninstall (Installer.OpenUninstallWindow): the setup's window and look again, at #/uninstall. It says
// what goes and what stays, and asks whether to keep the settings and the report; then this page's own process
// uninstalls (POST /api/uninstall) and stops, so its folder can go. Done says so, and the page asks the server nothing
// more: no new picture either, so Done keeps the slideshow's last one.
const UNINSTALL_STEPS = [['ask', 'Uninstall'], ['progress', 'Uninstalling'], ['done', 'Done']];
const uninstall = { phase: 'ask', keepData: null, ok: false, lines: [], shown: null, art: null, gone: false };

/** Whether the page shows the uninstall: asked for at #/uninstall, and once it's begun, until the window closes. */
const uninstallShowing = () => route.view === 'uninstall' || uninstall.phase !== 'ask';

function renderUninstall(s) {
  for (const id of ['home', 'settingsview', 'aboutview', 'devview', 'gamesview', 'folder']) $(id).classList.add('hidden');
  $('setup').classList.remove('hidden');
  document.documentElement.classList.add('setup-mode');
  document.title = 'Uninstall Heiward';
  if (uninstall.keepData == null) uninstall.keepData = !route.purge;
  $('setup-version').textContent = s.setup.version ? 'Version ' + s.setup.version : '';
  for (const a of document.querySelectorAll('#setup a[data-castellan]')) a.href = s.setup.site;
  const now = UNINSTALL_STEPS.findIndex(([id]) => id === uninstall.phase);
  $('setup-steps').setAttribute('aria-label', 'Uninstall steps');
  $('setup-steps').replaceChildren(...UNINSTALL_STEPS.map(([, label], i) => stepItem(label, i, now)));
  if (uninstall.shown === uninstall.phase) return;
  uninstall.shown = uninstall.phase;
  setupShown = null; // the setup's card, should it show again, is built again
  const card = $('setup-card');
  card.className = 'setup-card setup-' + (uninstall.phase === 'ask' ? 'welcome' : uninstall.phase);
  card.replaceChildren(...(uninstall.phase === 'ask' ? uninstallAsk() : uninstall.phase === 'progress' ? uninstallProgress() : uninstallDone()));
  setupFootBar(card);
}

/** The slideshow beside the uninstall, from "Nothing goes until you say so": the same one throughout, so Done needs no new picture. */
function uninstallArt() {
  if (!uninstall.art) {
    uninstall.art = el('div', 'setup-col setup-art');
    uninstall.art.append(setupSlideshow(2));
  }
  return uninstall.art;
}

function uninstallAsk() {
  const text = el('div', 'setup-col');
  text.append(el('div', 'setup-eyebrow', 'Uninstall'), el('h1', 'setup-title', 'Uninstall Heiward'),
    el('p', 'setup-lead', 'This removes Heiward from this PC: its scheduled scans, its page, its Start menu and desktop shortcuts, ' +
      'and its entry in Installed apps.'));
  const facts = el('ul', 'setup-facts');
  for (const [lead, rest] of [
    ['Your files stay:', 'the photos and videos you kept stay where they are, and what you cleaned up stays in the Recycle Bin until you empty it.'],
    ['Free to come back:', 'Heiward is free. Installed again, it picks up where it left off, when its settings are kept.'],
  ]) {
    const li = el('li');
    li.append(icon('check'), el('span', null, ''));
    li.lastChild.append(el('b', null, lead + ' '), document.createTextNode(rest));
    facts.append(li);
  }
  const box = el('fieldset', 'setup-question');
  box.append(el('legend', 'auto-title', 'Settings and report'));
  const row = el('label', 'setup-option');
  const check = el('input');
  check.type = 'checkbox';
  check.checked = uninstall.keepData;
  check.addEventListener('change', () => { uninstall.keepData = check.checked; });
  const words = el('span');
  words.append(el('span', 'setup-label', 'Keep Heiward\'s settings and its report'),
    el('span', 'muted small', 'Kept, installing Heiward again picks up where it left off: your settings, what it found, and what you decided. ' +
      'Not kept, they\'re deleted too.'));
  row.append(check, words);
  box.append(row);
  const go = el('button', 'btn setup-go', 'Uninstall');
  go.addEventListener('click', () => runUninstall(go));
  const cancel = el('button', 'btn secondary', 'Cancel');
  cancel.addEventListener('click', leaveUninstall);
  const bar = el('div', 'setup-actions setup-bar');
  bar.append(cancel, go);
  text.append(facts, box, bar);
  return [text, uninstallArt()];
}

function uninstallProgress() {
  const col = el('div', 'setup-col');
  const bar = el('div', 'setup-bar-track');
  bar.append(el('div', 'setup-bar-fill'));
  bar.firstChild.style.width = '60%';
  col.append(el('h1', 'setup-title', 'Uninstalling Heiward…'),
    el('p', 'setup-lead', 'Turning off its scans and taking away its shortcuts. It takes a few seconds.'), bar);
  return [col, uninstallArt()];
}

function uninstallDone() {
  clearInterval(slideTimer);
  const ok = uninstall.ok;
  const col = el('div', 'setup-col setup-done-col');
  const mark = el('div', 'setup-done-mark');
  mark.append(icon(ok ? 'check' : 'alert'));
  col.append(mark, el('h1', 'setup-title', ok ? 'Heiward is uninstalled' : 'Heiward couldn\'t finish uninstalling'));
  if (ok) {
    col.append(el('p', 'setup-lead', uninstall.keepData
      ? 'Your settings and the report are kept, for if you install Heiward again.'
      : 'Its settings and the report are deleted too.'),
    el('p', 'muted', 'Your photos and videos stay where they are; what you cleaned up is in the Recycle Bin until you empty it. ' +
      'Heiward\'s folder goes as this window closes.'));
  } else col.append(el('p', 'setup-lead', (uninstall.lines[uninstall.lines.length - 1] || 'Something went wrong.') + ' Uninstalling again picks up where it stopped.'));
  const details = el('details', 'setup-details');
  const log = el('pre', 'setup-log');
  log.textContent = uninstall.lines.join('\n');
  details.append(el('summary', null, 'Details'), log);
  if (!ok) details.open = true;
  const button = el('button', 'btn setup-go', ok ? 'Close' : 'Try again');
  button.addEventListener('click', () => {
    if (ok) { window.close(); return; }
    uninstall.phase = 'ask';
    renderUninstall(state);
  });
  const actions = el('div', 'setup-actions setup-bar');
  actions.append(button);
  col.append(actions, details);
  return [col, uninstallArt()];
}

async function runUninstall(button) {
  button.disabled = true;
  uninstall.phase = 'progress';
  renderUninstall(state);
  try {
    const r = await post('/api/uninstall', { keepData: uninstall.keepData });
    uninstall.ok = !!(r && r.ok);
    uninstall.lines = (r && r.lines) || [];
  } catch (e) {
    uninstall.ok = false;
    uninstall.lines = [e.message];
  }
  // Done: the page's process stops, so nothing is asked of it again.
  uninstall.gone = uninstall.ok;
  if (uninstall.gone) clearTimeout(timer);
  uninstall.phase = 'done';
  renderUninstall(state);
}

/** Cancel: the app window the uninstall opened closes; a page opened some other way goes back to Heiward's home. */
function leaveUninstall() {
  window.close();
  uninstall.phase = 'ask';
  uninstall.shown = null;
  clearInterval(slideTimer);
  uninstall.art = null;
  document.documentElement.classList.remove('setup-mode');
  document.title = 'Heiward';
  trail.replace('#/');
  route = parseRoute();
  renderRoute();
}

// ---------------------------------------------------------------- automatic cleanup

// Automatic cleanup (AutoCleaner): after each scan Heiward cleans what this page would check, once it has
// been listed for a few days. The card turns it on and off; each set and developer item says when it goes,
// with a "Leave it" button.
let autoBusy = false;

/** The developer kinds it can take (AutoCleaner.DeveloperKinds), safest first. */
function autoKinds(a) {
  return [
    ['branches', 'Merged branches', 'Their commits are already in the remote\'s main branch.'],
    ['temp', 'Temp files and crash dumps', 'Untouched for ' + (a.tempUntouchedDays === 1 ? 'a day' : a.tempUntouchedDays + ' days') +
      ', never a folder a program still holds.'],
    ['buildOutputs', 'Build outputs', 'Of projects untouched for ' + a.staleProjectDays + ' days.'],
    ['worktrees', 'Worktrees', 'Untouched for ' + a.staleProjectDays + ' days, with everything committed and pushed.'],
    ['systemImages', 'Emulator system images', 'That no emulator uses.'],
  ];
}

async function saveAuto(next) {
  autoBusy = true;
  renderAutoCard(state);
  try { await post('/api/auto/settings', next); } catch (e) { showError(e.message); }
  autoBusy = false;
  refresh(true);
}

async function autoHold(target, hold) {
  try { await post('/api/auto/hold', { target, hold }); } catch (e) { showError(e.message); }
  refresh(true);
}

async function autoAllow(pair) {
  if (!(await askDialog('It held them back because many sets have copies in both, which is what a backup looks like. ' +
      'Allow it only if the second copies aren\'t something you keep on purpose.',
      { title: 'Let automatic cleanup take the copies in these two folders?', ok: 'Allow it' }))) return;
  try { await post('/api/auto/allow', { pair, allow: true }); } catch (e) { showError(e.message); }
  refresh(true);
}

/** When something due goes: "at the next scan", "from 14:05 today", "from tomorrow", "from Wed 1 Oct". */
function dueText(iso, dev) {
  const d = new Date(iso);
  const now = new Date();
  if (d <= now) return dev === 'games' ? 'after the next daily look at your games' : dev ? 'after the next daily developer check' : 'at the next scan';
  const day = (x) => new Date(x.getFullYear(), x.getMonth(), x.getDate()).getTime();
  const days = Math.round((day(d) - day(now)) / 86400000);
  if (days === 0) return 'from ' + d.toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' }) + ' today';
  if (days === 1) return 'from tomorrow';
  return 'from ' + d.toLocaleDateString([], { weekday: 'short', day: 'numeric', month: 'short' });
}

function autoSwitch(on, label, onChange) {
  return toggleSwitch(on, label, autoBusy, onChange);
}

/** A Windows-style on/off switch. */
function toggleSwitch(on, label, disabled, onChange) {
  const wrap = el('label', 'switch');
  const box = el('input');
  box.type = 'checkbox';
  box.setAttribute('role', 'switch');
  box.setAttribute('aria-label', label);
  box.checked = on;
  box.disabled = disabled;
  box.addEventListener('change', () => onChange(box.checked, box));
  wrap.append(box, el('span', 'slider'));
  return wrap;
}

/** "12 sets of copies (340 MB) go, the first at the next scan." */
function upcomingText(u, one, many, dev, what) {
  if (!u.count) return 'Nothing is due yet.';
  return count(what === 'files' ? u.files : u.count, one, many) + (u.bytes ? ' (' + bytes(u.bytes) + ')' : '') + ' will go, the first ' + dueText(u.firstDueUtc, dev) + '.';
}

function renderAutoCard(s) {
  const a = s.auto;
  const set = a.settings;
  const days = set.afterDays;
  const waitText = days === 0 ? 'at the next scan after they\'re listed' : count(days, 'day', 'days') + ' after they\'re listed';
  const card = el('div', 'auto-card');

  const row = (on, title, about, onChange, extra) => {
    const r = el('div', 'auto-row');
    r.append(autoSwitch(on, title, onChange));
    const text = el('div', 'auto-text');
    text.append(el('div', 'auto-title', title), el('div', 'muted small', about));
    for (const x of extra) if (x) text.append(x);
    r.append(text);
    return r;
  };

  const dupStatus = set.duplicates ? el('div', 'auto-status small', upcomingText(a.upcoming.groups, 'set of copies', 'sets of copies', false)) : null;
  card.append(row(set.duplicates, 'Duplicate photos and videos',
    'Plain copies go to the Recycle Bin by themselves, ' + waitText + '. Edits and look-alikes, copies in cloud-synced folders, and what looks like a backup of a whole folder always wait for you.',
    async (on, box) => {
      // The switch shows on while it asks: Cancel puts it back.
      if (on && !(await askDialog('After each scan, Heiward moves plain copies of photos, and byte-for-byte identical videos, to the Recycle Bin ' + waitText +
          ', keeping the best copy of each. You can restore them from the Recycle Bin.\n\n' +
          'Edits, look-alikes, copies in cloud-synced folders and what looks like a backup of a whole folder always wait for you. ' +
          'Each set shows when it will go, with a "Leave it" button.',
          { title: 'Clean up duplicates automatically?', ok: 'Turn it on' }))) { box.checked = false; return; }
      await saveAuto({ ...set, duplicates: on });
    }, [dupStatus]));

  if (s.dev.enabled) {
    let kinds = null, devStatus = null, reeveNote = null;
    if (set.developer) {
      kinds = el('div', 'auto-kinds');
      // Where Reeve keeps git state, merged branches are its to delete and worktrees its to remove: what a removal that
      // stopped partway left (a folder git no longer knows) is all of worktrees that's left here.
      const reeve = reeveRole();
      for (const [k, label, hint] of autoKinds(a)) {
        const reeves = !!reeve && k === 'branches', leftovers = !!reeve && k === 'worktrees';
        const l = el('label');
        l.title = reeves ? reeve.note : leftovers ? 'Folders a worktree removal left behind, which git no longer knows. ' + reeve.note + '.' : hint;
        const box = el('input');
        box.type = 'checkbox';
        box.checked = !reeves && set.developerKinds.includes(k);
        box.disabled = autoBusy || reeves;
        box.addEventListener('change', () => saveAuto({ ...set, developerKinds: box.checked ? [...set.developerKinds, k] : set.developerKinds.filter((x) => x !== k) }));
        l.append(box, el('span', null, reeves ? label + ' (' + reeve.name + '\'s)' : leftovers ? 'Worktree leftovers' : label));
        kinds.append(l);
      }
      if (reeve) reeveNote = roleNote(reeve);
      const parts = [];
      if (a.upcoming.dev.count) parts.push(upcomingText(a.upcoming.dev, 'item', 'items', true));
      if (a.upcoming.branches.count) parts.push(upcomingText(a.upcoming.branches, 'merged branch', 'merged branches', true, 'files'));
      devStatus = el('div', 'auto-status small', parts.join(' ') || 'Nothing is due yet.');
    }
    card.append(row(set.developer, 'Developer leftovers',
      'The kinds you check below are deleted by themselves right after the daily developer look, ' + waitText +
      '. They\'re deleted permanently, not to the Recycle Bin: tools recreate them. Package caches and emulators always wait for you.',
      async (on, box) => {
        if (on && !(await askDialog('Right after the daily developer check, Heiward deletes what this page checks for you (of the kinds you pick) ' + waitText + '. ' +
            'They\'re deleted permanently, not to the Recycle Bin: tools rebuild or download them again, so the next build takes longer. ' +
            'Merged branches go only when every commit is in the remote\'s main branch; worktrees only when everything is committed and pushed.\n\n' +
            'Package caches and emulators always wait for you.',
            { title: 'Clean up developer leftovers automatically?', ok: 'Turn it on', danger: true }))) { box.checked = false; return; }
        await saveAuto({ ...set, developer: on });
      }, [kinds, reeveNote, devStatus]));
  }

  // Game mode: what games leave behind, to the Recycle Bin, of the kinds checked (AutoCleaner.GameKinds).
  if (s.games.enabled) {
    let kinds = null, gameStatus = null;
    if (set.games) {
      kinds = el('div', 'auto-kinds');
      for (const [k, label, hint] of [
        ['dumps', 'Crash dumps and reports', 'What games and Windows wrote when a game crashed.'],
        ['caches', 'Launchers\' download caches', 'Left alone while their launcher runs.'],
        ['leftovers', 'Leftovers of uninstalled games', 'Never a folder with saved games in it.'],
        ['shaders', 'Shader caches of uninstalled games', 'Those of games you have always wait for you.'],
      ]) {
        const l = el('label');
        l.title = hint;
        const box = el('input');
        box.type = 'checkbox';
        box.checked = (set.gameKinds || []).includes(k);
        box.disabled = autoBusy;
        box.addEventListener('change', () => saveAuto({ ...set, gameKinds: box.checked ? [...(set.gameKinds || []), k] : (set.gameKinds || []).filter((x) => x !== k) }));
        l.append(box, el('span', null, label));
        kinds.append(l);
      }
      gameStatus = el('div', 'auto-status small', a.upcoming.games && a.upcoming.games.count ? upcomingText(a.upcoming.games, 'item', 'items', 'games') : 'Nothing is due yet.');
    }
    card.append(row(!!set.games, 'What games leave behind',
      'The kinds you check below go to the Recycle Bin by themselves right after the daily look at your games, ' + waitText +
      '. Paused downloads, and shader caches of games you have, always wait for you.',
      async (on, box) => {
        if (on && !(await askDialog('Right after the daily look at your games, Heiward moves what the Games area checks for you (of the kinds you pick) to the Recycle Bin ' + waitText + '. ' +
            'You can restore it from there.\n\n' +
            'Installed games\' own files and saved games are never touched, and nothing of a launcher or game that\'s running.',
            { title: 'Clean up what games leave behind automatically?', ok: 'Turn it on' }))) { box.checked = false; return; }
        await saveAuto({ ...set, games: on });
      }, [kinds, gameStatus]));
  }

  const foot = el('div', 'auto-foot');
  const wait = el('label', 'auto-wait');
  const select = el('select');
  select.disabled = autoBusy;
  for (const d of [0, 1, 3, 7, 14, 30]) {
    const o = el('option', null, d === 0 ? 'no wait' : count(d, 'day', 'days'));
    o.value = String(d);
    select.append(o);
  }
  if (![0, 1, 3, 7, 14, 30].includes(days)) {
    const o = el('option', null, count(days, 'day', 'days'));
    o.value = String(days);
    select.append(o);
  }
  select.value = String(days);
  select.addEventListener('change', () => saveAuto({ ...set, afterDays: Number(select.value) }));
  wait.append(el('span', null, 'Wait'), select, el('span', 'muted', 'after something is first listed, so you can see it coming.'));
  foot.append(wait);
  const last = a.lastRun;
  if (last) {
    const parts = [];
    if (last.files) parts.push(count(last.files, 'copy', 'copies') + ' (' + bytes(last.fileBytes) + ') to the Recycle Bin');
    if (last.devItems) parts.push(bytes(last.devBytes) + ' of developer leftovers');
    // The drive's own count of what it got back: on a Dev Drive (ReFS) it differs from the files' sizes, and comes a while after.
    for (const d of last.drives || []) {
      parts.push(d.drive + ' had ' + bytes(d.before) + ' free, ' + bytes(d.after) + ' after' + (d.later != null ? ' (' + bytes(d.later) + ' ' + ago(d.laterUtc) + ')' : ''));
    }
    if (last.branches) parts.push(count(last.branches, 'merged branch', 'merged branches'));
    if (last.gameItems) parts.push(bytes(last.gameBytes) + ' of game leftovers to the Recycle Bin');
    const line = el('div', 'muted small', 'Last run ' + ago(last.atUtc) + ': ' + (parts.join(' · ') || 'nothing cleaned') + '.');
    if (last.problems.length) {
      const more = el('details', 'auto-problems');
      more.append(el('summary', null, count(last.problems.length, 'thing was', 'things were') + ' left alone'));
      const list = el('ul');
      for (const p of last.problems.slice(0, 20)) list.append(el('li', null, p));
      more.append(list);
      line.append(more);
    }
    foot.append(line);
  }
  card.append(foot);
  $('auto-card').replaceChildren(card);
}

/** Under a set or developer item: when automatic cleanup takes it (with "Leave it"), or why it won't. */
function autoLine(e, target, dueLabel) {
  const line = el('div', 'auto-line small');
  line.append(icon('clock'));
  const act = (label, fn) => {
    const b = el('button', 'link small', label);
    b.addEventListener('click', (ev) => { ev.preventDefault(); ev.stopPropagation(); fn(); });
    return b;
  };
  if (e.held) {
    line.append(el('span', null, 'You\'ll decide: automatic cleanup leaves it.'), act('Let it go automatically', () => autoHold(target, false)));
  } else if (e.dueUtc) {
    line.classList.add('due');
    line.append(el('span', null, dueLabel), act('Leave it', () => autoHold(target, true)));
  } else {
    line.append(el('span', null, 'Not automatic: ' + e.reason + '.'));
    if (e.folderPair) line.append(act('Allow for these folders', () => autoAllow(e.folderPair)));
  }
  return line;
}

// ---------------------------------------------------------------- developer area

let devReport = null;         // /api/dev
const devTicks = new Set();   // checked item ids
const devSeen = new Set();    // ids whose default check was applied (the user's edits survive refreshes)
let devBusy = false;

async function startDevCheck() {
  try { await post('/api/dev/scan'); } catch (e) { showError(e.message); }
  refresh(true);
}

function renderDevCard(dev) {
  const section = $('dev-section');
  section.classList.toggle('hidden', !dev.enabled || (dev.scannedAtUtc && !(dev.categories || []).length && !dev.running));
  const card = el('div', 'dev-card');
  const top = el('div', 'drive-top');
  top.append(devIcon());
  const text = el('div');
  text.style.flex = '1';
  text.style.minWidth = '0';
  if (!dev.scannedAtUtc) {
    text.append(el('div', 'drive-name', 'Developer leftovers'),
      el('div', 'muted small', dev.running ? 'Checking build outputs, worktrees and caches…' : 'Build outputs, git worktrees, package caches and emulators that tools recreate. Not checked yet.'));
  } else {
    // Each kind, beside the card, opens its own page (renderHome's kindRows).
    text.append(el('div', 'drive-name', bytes(dev.totalBytes) + ' that tools can recreate'),
      el('div', 'muted small', (dev.suggestedBytes ? bytes(dev.suggestedBytes) + ' checked for cleaning · ' : 'Nothing checked for you · ') +
        (dev.running ? 'checking again…' : 'checked ' + ago(dev.scannedAtUtc))));
  }
  top.append(text);
  const actions = el('div', 'actions');
  actions.style.marginTop = '0';
  if (dev.scannedAtUtc) {
    const open = el('button', 'btn', 'Review');
    open.addEventListener('click', () => { location.hash = '#/dev'; });
    actions.append(open);
  } else {
    const check = el('button', 'btn', dev.running ? 'Checking…' : 'Check now');
    check.disabled = dev.running;
    check.addEventListener('click', startDevCheck);
    actions.append(check);
  }
  top.append(actions);
  card.append(top);
  $('dev-card').replaceChildren(card);
}

async function loadDevReport() {
  const res = await fetch('/api/dev');
  const data = res.ok ? await res.json() : null;
  devReport = data ? data.report : null;
  devProjects = data ? data.projects || [] : [];
  for (const c of (devReport && devReport.categories) || [])
    for (const i of c.items)
      if (!devSeen.has(i.id)) {
        devSeen.add(i.id);
        if (i.suggested && !i.blocked) devTicks.add(i.id);
      }
}

// Open pull requests, asked of each repository's host (GitHub, Azure DevOps, GitLab …) while this view is open:
// the agent keeps an answer two minutes, and Refresh asks again.
let devPulls = null;          // /api/dev/pulls: { repos: { [repository folder]: { host, web, total, pulls, error } }, fetchedUtc }
let devPullsAsked = 0;        // when they were last asked for (ms)
let devPullsLoading = false;

// At a manor, who looks after what in Heiward's place (ManorRoles): Reeve the worktrees and merged branches, the Steward
// the pull requests, each { name, url, note } or null. Heiward then shows worktrees read-only, and no branches or pull requests.
const reeveRole = () => (state && state.dev.roles && state.dev.roles.worktrees) || null;
const stewardRole = () => (state && state.dev.roles && state.dev.roles.pullRequests) || null;

/** "Reeve's worktree-tidy job removes merged worktrees and branches. Open Reeve", with a link to its page. */
function roleNote(role) {
  const note = el('div', 'manor-decides small', role.note + '. ');
  const link = el('a', null, 'Open ' + role.name);
  link.href = role.url;
  note.append(link);
  return note;
}

async function loadDevPulls(again) {
  if (devPullsLoading) return;
  // The Steward merges them: no host is asked.
  if (stewardRole()) { devPulls = null; return; }
  devPullsLoading = true;
  devPullsAsked = Date.now();
  if (route.view === 'dev') renderDev();
  try {
    const res = await fetch('/api/dev/pulls' + (again ? '?again=true' : ''), { cache: 'no-store' });
    if (res.ok) devPulls = await res.json();
  } catch (e) { /* the section says nothing new; Refresh asks again */ }
  devPullsLoading = false;
  if (route.view === 'dev') renderDev();
}

const pullsOf = (r) => (!stewardRole() && devPulls && devPulls.repos[r.key]) || null;

const VCS_NAMES = {
  git: 'Git', hg: 'Mercurial', svn: 'Subversion', tfvc: 'TFVC', plastic: 'Unity Version Control', bzr: 'Bazaar',
  fossil: 'Fossil', jj: 'Jujutsu', darcs: 'Darcs', pijul: 'Pijul', perforce: 'Perforce',
};

// What a pull request waits for: its tag, and its tone. Ready to merge and waiting for a review come first.
const WAITS = {
  merge: ['Ready to merge', 'good'],
  review: ['Needs review', 'accent'],
  changes: ['Changes requested', 'warn'],
  checks: ['Checks failing', 'bad'],
  conflicts: ['Has conflicts', 'bad'],
  behind: ['Behind its base branch', 'warn'],
  blocked: ['Blocked by branch rules', 'warn'],
  running: ['Checks running', 'quiet'],
  draft: ['Draft', 'quiet'],
};
const WAIT_ORDER = Object.keys(WAITS);
const waitsOnYou = (p) => p.waits === 'merge' || p.waits === 'review';

function devItems() {
  return ((devReport && devReport.categories) || []).flatMap((c) => c.items);
}

function lastUsed(iso) {
  if (!iso) return '';
  const days = (Date.now() - new Date(iso).getTime()) / 86400000;
  if (days < 1) return 'used today';
  if (days < 2) return 'used yesterday';
  if (days < 60) return 'untouched ' + Math.floor(days) + ' days';
  return 'untouched ' + Math.round(days / 30) + ' months';
}

// The developer view, project first: each repository (or a project the user bundled several into)
// has its own page with a section per cleanup area; machine-wide things (package caches, emulators,
// temp files) sit under Shared. Laid out like the folder view: navigation pane, one page at a time,
// and a selection bar that appears once something is checked.
const DEV_META = {
  projects: { short: 'Build outputs', icon: 'layers', blurb: 'node_modules, bin and obj, Gradle and Cargo build folders, Python environments. The next install or build recreates them.' },
  orphans: { short: 'Build outputs without a project', icon: 'layers', blurb: 'bin and obj folders whose project file is gone (a project renamed or moved, usually), with nothing in them that git keeps. Nothing proves a build made them, so they\'re never checked and never cleaned automatically: look at each first.' },
  worktrees: { short: 'Worktrees', icon: 'branch', blurb: 'Extra working folders; git removes one only when it has no uncommitted changes, and the branch stays. One a program or a Claude Code session works in waits.' },
  repos: { short: 'Merged branches', icon: 'merge', blurb: 'Local branches already merged into the remote\'s main or master.' },
  caches: { short: 'Package caches', icon: 'db' },
  android: { short: 'Emulators', icon: 'phone' },
  temp: { short: 'Temp & dumps', icon: 'clock' },
};
const SHARED = ['caches', 'android', 'temp'];
let devProjects = [];         // [{ name, repos: [path] }] from settings.json
let devResult = null;         // [ok, message, what wasn't cleaned] after the last clean, shown until the next
let devProgress = '';         // while cleaning: what, and how far along (the page re-renders meanwhile)
let groupMode = false;        // picking repositories to bundle into a project
const groupPick = new Set();  // repository keys picked

const rkey = (p) => (p || '').replace(/\\+$/, '').toLowerCase();

function catIcon(k, big) {
  const box = el('span', 'cat-icon' + (big ? ' big' : ''));
  box.append(icon((DEV_META[k] || {}).icon || 'code'));
  return box;
}

const devSize = (items) => items.reduce((a, i) => a + i.bytes, 0);
const devPicked = () => devItems().filter((i) => devTicks.has(i.id) && !i.blocked);

/**
 * Repositories with their open pull requests, build outputs, worktrees and branches, bundled as the user asked.
 * Those with pull requests waiting to be merged or reviewed come first.
 */
function devGroups() {
  if (!devReport || !devReport.scannedAtUtc) return [];
  const sources = new Map((devReport.sources || []).map((s) => [rkey(s.path), s]));
  const repos = new Map();
  const repoOf = (path) => {
    const k = rkey(path);
    if (!repos.has(k)) repos.set(k, { key: k, name: path.replace(/\\+$/, '').split(SEP).pop(), path, outputs: [], orphans: [], worktrees: [], branches: null, source: sources.get(k) || null });
    return repos.get(k);
  };
  for (const c of devReport.categories) {
    if (c.key === 'projects') for (const i of c.items) repoOf(i.location).outputs.push(i);
    if (c.key === 'orphans') for (const i of c.items) repoOf(i.repo || i.location).orphans.push(i);
    if (c.key === 'worktrees') for (const i of c.items) repoOf(i.repo || i.location).worktrees.push(i);
  }
  for (const r of devReport.repositories || []) repoOf(r.path).branches = r;
  const groups = [];
  const used = new Set();
  for (const p of devProjects) {
    const members = p.repos.map(rkey).filter((k) => repos.has(k) && !used.has(k)).map((k) => repos.get(k));
    if (!members.length) continue;
    members.forEach((m) => used.add(m.key));
    groups.push({ id: 'p:' + p.name.toLowerCase(), name: p.name, project: p, repos: members });
  }
  for (const r of repos.values()) if (!used.has(r.key)) groups.push({ id: 'r:' + r.key, name: r.name, project: null, repos: [r] });
  for (const g of groups) {
    g.outputs = g.repos.flatMap((r) => r.outputs);
    g.orphans = g.repos.flatMap((r) => r.orphans);
    g.worktrees = g.repos.flatMap((r) => r.worktrees);
    g.branches = g.repos.map((r) => r.branches).filter(Boolean);
    g.items = [...g.outputs, ...g.orphans, ...g.worktrees];
    g.bytes = devSize(g.items);
    g.merged = g.branches.reduce((a, b) => a + b.merged.length, 0);
    g.pulls = g.repos.flatMap((r) => (pullsOf(r) || { pulls: [] }).pulls);
    g.open = g.repos.reduce((a, r) => a + ((pullsOf(r) || {}).total || 0), 0);
    g.waiting = g.pulls.filter(waitsOnYou).length;
  }
  return groups.sort((a, b) => b.waiting - a.waiting || b.bytes - a.bytes || b.merged - a.merged || a.name.localeCompare(b.name));
}

function devGroupById(id) {
  return devGroups().find((g) => g.id === id) || null;
}

function renderDev() {
  renderDevNav();
  renderDevContent();
}

// Every row at full strength, as in the Games list: a repository with no build outputs, merged branches or open pull requests
// isn't greyed, which read as turned off. Its own page says when there's nothing in it to clean.
function renderDevNav() {
  const rows = [];
  const row = (label, glyph, hash, badge, selected, pulls) => {
    const b = el('button', 'tree-row');
    b.style.paddingLeft = '8px';
    glyph.classList.add('glyph');
    b.append(glyph, el('span', 'label', label));
    if (pulls) {
      const n = el('span', 'count pulls', String(pulls));
      n.title = count(pulls, 'pull request', 'pull requests') + ' ready to merge or waiting for a review';
      b.append(n);
    } else if (badge) b.append(el('span', 'count', badge));
    if (selected) { b.classList.add('selected'); b.setAttribute('aria-current', 'page'); }
    b.addEventListener('click', () => { location.hash = hash; $('dev-nav').classList.remove('open'); });
    rows.push(b);
  };
  row('Overview', icon('code'), '#/dev', null, !route.group && !route.cat);
  if (devReport && devReport.scannedAtUtc) {
    const groups = devGroups();
    if (groups.length) rows.push(el('div', 'tree-section', 'Repositories'));
    for (const g of groups)
      row(g.name, g.project ? icon('stack') : folderIcon(false), '#/dev/g/' + encodeURIComponent(g.id),
        g.bytes >= 1 << 20 ? bytes(g.bytes) : g.merged ? count(g.merged, 'branch', 'branches') : '', route.group === g.id, g.waiting);
    const shared = devReport.categories.filter((c) => SHARED.includes(c.key));
    if (shared.length) rows.push(el('div', 'tree-section', 'Shared'));
    for (const c of shared) row(DEV_META[c.key].short, catIcon(c.key), '#/dev/s/' + c.key, bytes(devSize(c.items)), route.cat === c.key);
  }
  $('dev-tree').replaceChildren(...rows);
}

function devHeader(glyph, title, intro, chips, actions) {
  const head = el('div', 'folder-head');
  head.append(glyph);
  const text = el('div');
  text.style.flex = '1';
  text.style.minWidth = '0';
  text.append(el('h1', null, title));
  if (intro) text.append(typeof intro === 'string' ? el('div', 'dev-intro', intro) : intro);
  if (chips.length) {
    const box = el('div', 'chips');
    box.append(...chips);
    text.append(box);
  }
  if (actions) text.append(actions);
  head.append(text);
  return head;
}

function renderDevContent() {
  const content = $('dev-content');
  const y = content.scrollTop;
  const frag = document.createDocumentFragment();
  const dev = state.dev;
  if (!devReport || !devReport.scannedAtUtc) {
    frag.append(devHeader(devIcon(), 'Developer area', 'Your repositories\' open pull requests, and the build outputs, git worktrees, merged branches, package caches and emulators that your tools recreate when needed.', []));
    const empty = el('div', 'empty-state');
    empty.append(el('div', null, dev.running ? 'Checking… this takes a minute or so.' : 'Not checked yet.'));
    if (!dev.running) {
      const b = el('button', 'btn more', 'Check now');
      b.addEventListener('click', startDevCheck);
      empty.append(b);
    }
    frag.append(empty);
  } else if (route.group) {
    const g = devGroupById(route.group);
    frag.append(...(g ? groupPage(g) : [el('div', 'empty-state', 'That project isn\'t in the last check.')]));
  } else if (route.cat) {
    const c = devReport.categories.find((x) => x.key === route.cat);
    frag.append(...(c ? categoryPage(c) : [el('div', 'empty-state', 'Nothing here in the last check.')]));
  } else {
    frag.append(...devOverview(dev));
  }
  if (devResult) {
    const [ok, msg, failed] = devResult;
    const banner = el('div', 'dev-banner ' + (ok ? 'ok' : 'bad'), msg);
    if (failed && failed.length) {
      const list = el('ul');
      for (const f of failed) list.append(el('li', null, f));
      banner.append(list);
    }
    frag.append(banner);
  }
  frag.append(groupMode && !route.group && !route.cat ? groupBar() : selectionBar());
  content.replaceChildren(frag);
  content.scrollTop = y;
}

// ---- overview

// What the overview shows of each repository; its own page shows the rest.
const OVERVIEW_PULLS = 5, OVERVIEW_ITEMS = 4;

/**
 * Every repository at once: a panel each, its open pull requests beside its cleanup, those waiting to be merged or
 * reviewed first. Repositories with nothing open and nothing to clean share one line; machine-wide things come last.
 */
function devOverview(dev) {
  const total = devSize(devItems());
  const groups = devGroups();
  const again = el('button', 'link small', dev.running ? 'Checking…' : 'Check again');
  again.disabled = dev.running;
  again.addEventListener('click', startDevCheck);
  const chips = [];
  const steward = stewardRole(), reeve = reeveRole();
  if (devPulls && !steward) {
    const pulls = groups.flatMap((g) => g.pulls);
    const merge = pulls.filter((p) => p.waits === 'merge').length, review = pulls.filter((p) => p.waits === 'review').length;
    chips.push(el('span', 'chip', count(groups.reduce((a, g) => a + g.open, 0), 'open pull request', 'open pull requests')));
    if (merge) chips.push(el('span', 'chip good', merge + ' ready to merge'));
    if (review) chips.push(el('span', 'chip accent', review + ' to review'));
  }
  chips.push(el('span', 'chip', bytes(total) + ' tools can recreate'), el('span', 'chip quiet', 'checked ' + ago(devReport.scannedAtUtc) + ' in ' + took(devReport.durationSec)), again);
  if (!steward) {
    const pullsAgain = el('button', 'link small', devPullsLoading ? 'Asking for pull requests…' : 'Refresh pull requests');
    pullsAgain.disabled = devPullsLoading;
    pullsAgain.addEventListener('click', () => loadDevPulls(true));
    chips.push(pullsAgain);
  }
  const cleanNote = 'Cleaning deletes permanently, not to the Recycle Bin: tools rebuild or download it again, so the next build takes longer.';
  const intro = el('div');
  intro.append(el('div', 'dev-intro', steward
    ? 'All your repositories in one place, with what your development tools recreate when they need them. ' + cleanNote
    : 'All your repositories in one place: their open pull requests, and what your development tools recreate when they need them. Pull requests open on their host, to merge or review them. ' + cleanNote));
  // At a manor, who looks after the rest: Heiward still measures the worktrees, read-only.
  for (const role of [reeve, steward]) if (role) intro.append(roleNote(role));
  const out = [devHeader(devIcon(), 'Developer area', intro, chips)];

  // Why a host's pull requests couldn't be read (a sign-in, mostly), once each.
  const problems = [...new Set(Object.values((devPulls && devPulls.repos) || {}).map((r) => r.error).filter(Boolean))];
  for (const p of problems.slice(0, 3)) out.push(el('div', 'dev-banner warn', 'Pull requests: ' + p));
  // Where the Dev Drives job's switch is, while its card offers something.
  const dd = devDrivesPointer(state.devDrives);
  if (dd) out.push(dd);
  if (groups.length) {
    const head = el('div', 'list-head');
    head.append(el('h2', null, 'Repositories'));
    const toggle = el('button', 'link small', groupMode ? 'Cancel grouping' : 'Group repositories into a project');
    toggle.addEventListener('click', () => { groupMode = !groupMode; groupPick.clear(); renderDev(); });
    head.append(toggle);
    out.push(head);
    if (groupMode) {
      // Picking is easier on small cards.
      out.push(el('p', 'muted small', 'Check the repositories that belong together (an app and its backend, a monorepo split in two), then name the project.'));
      const grid = el('div', 'cat-grid');
      const biggest = Math.max(1, ...groups.map((g) => g.bytes));
      for (const g of groups) grid.append(projectCard(g, biggest));
      out.push(grid);
    } else {
      const quiet = groups.filter(isQuiet);
      for (const g of groups) if (!quiet.includes(g)) out.push(repoPanel(g));
      if (quiet.length) {
        const line = el('div', 'quiet-repos');
        line.append(el('span', 'muted small', 'No open pull requests and nothing to clean:'));
        for (const g of quiet) {
          const a = el('a', 'chip quiet chip-link', g.name);
          a.href = '#/dev/g/' + encodeURIComponent(g.id);
          line.append(a);
        }
        out.push(line);
      }
    }
  }
  const shared = devReport.categories.filter((c) => SHARED.includes(c.key));
  if (shared.length) {
    out.push(el('h2', null, 'Shared by all projects'));
    const grid = el('div', 'cat-grid');
    for (const c of shared) {
      const blocked = c.items.filter((i) => i.blocked).length;
      const picked = c.items.filter((i) => devTicks.has(i.id) && !i.blocked);
      grid.append(sharedCard(c, blocked, picked));
    }
    out.push(grid);
  }
  if (!groups.length && !shared.length) out.push(el('div', 'empty-state', 'Nothing to clean up.'));
  return out;
}

// A repository whose host may have pull requests: git, with a remote.
const hostedRepo = (r) => !!(r.source && r.source.vcs === 'git' && r.source.remote);

/** Nothing to clean, and no pull requests open, failed or still being asked for. */
function isQuiet(g) {
  if (g.items.length || g.merged || g.open) return false;
  if (stewardRole()) return true;
  return g.repos.every((r) => pullsOf(r) ? !pullsOf(r).error : !(hostedRepo(r) && (devPullsLoading || !devPulls)));
}

function repoPanel(g) {
  const multi = g.repos.length > 1;
  const box = el('section', 'dev-section repo-panel');
  const head = el('div', 'dev-section-head');
  const glyph = el('span', 'cat-icon');
  glyph.append(icon(g.project ? 'stack' : 'branch'));
  head.append(glyph);
  const title = el('div', 'dev-section-title');
  const name = el('a', 'repo-name', g.name);
  name.href = '#/dev/g/' + encodeURIComponent(g.id);
  const src = g.repos[0].source;
  title.append(name, el('span', 'muted', g.project ? ' · ' + count(g.repos.length, 'repository', 'repositories')
    : src ? ' · ' + (src.remote ? shortRemote(src.remote) : VCS_NAMES[src.vcs] || src.vcs) : ''));
  head.append(title);
  box.append(head);
  name.title = g.repos.map((r) => r.path).join('\n');
  const cols = el('div', 'repo-cols');
  // Where the Steward merges pull requests, the panel is its cleanup alone.
  if (!stewardRole()) cols.append(pullColumn(g, multi));
  cols.append(cleanColumn(g, multi));
  box.append(cols);
  return box;
}

function colHead(glyph, title, extra) {
  const head = el('div', 'repo-col-head');
  head.append(icon(glyph), el('span', null, title));
  if (extra) head.append(el('span', 'muted', '· ' + extra));
  return head;
}

/** The overview's pull requests of a repository: the first few, waiting on you first; its page has them all. */
function pullColumn(g, multi) {
  const col = el('div', 'repo-col');
  const known = g.repos.map((r) => [r, pullsOf(r)]).filter(([, p]) => p);
  col.append(colHead('pull', 'Pull requests', known.length ? known.reduce((a, [, p]) => a + p.total, 0) + ' open' : ''));
  if (known.length) col.append(...pullList(known, multi, OVERVIEW_PULLS, g));
  else if (!devPulls) col.append(el('div', 'muted small', !g.repos.some(hostedRepo) ? 'No remote to ask.' : devPullsLoading ? 'Asking its host…' : 'Not asked yet: Refresh pull requests asks.'));
  else {
    const remote = g.repos.map((r) => r.source && r.source.remote).find(Boolean);
    col.append(el('div', 'muted small', remote ? shortRemote(remote) + ' isn\'t a host Heiward reads pull requests from.' : 'No remote to ask.'));
  }
  return col;
}

/** The overview's cleanup of a repository: checked and biggest first, then its merged branches with their Prune button. */
function cleanColumn(g, multi) {
  const col = el('div', 'repo-col');
  col.append(colHead('layers', 'Cleanup', g.bytes ? bytes(g.bytes) : ''));
  const on = (i) => devTicks.has(i.id) && !i.blocked;
  const items = [...g.items].sort((a, b) => on(b) - on(a) || !!a.blocked - !!b.blocked || b.bytes - a.bytes);
  const branches = g.branches.filter((r) => r.merged.length);
  if (!items.length && !branches.length) {
    col.append(el('div', 'muted small', 'Nothing to clean.'));
    return col;
  }
  const list = el('div', 'dev-list');
  for (const i of items.slice(0, OVERVIEW_ITEMS)) list.append(devRow(i, multi, true));
  for (const r of branches) list.append(branchRow(r, true, multi));
  col.append(list);
  const rest = items.slice(OVERVIEW_ITEMS);
  if (rest.length) col.append(pageLink(g, 'And ' + count(rest.length, 'more to clean', 'more to clean') + ', ' + bytes(devSize(rest))));
  return col;
}

/** A link to a repository's (or a project's) own page. */
function pageLink(g, text) {
  const a = el('a', 'link small', text);
  a.href = '#/dev/g/' + encodeURIComponent(g.id);
  return a;
}

function projectCard(g, biggest) {
  const card = el(groupMode ? 'label' : 'button', 'cat-card' + (groupMode && g.repos.every((r) => groupPick.has(r.key)) ? ' picked' : ''));
  const top = el('div', 'cat-top');
  if (groupMode) {
    const box = el('input');
    box.type = 'checkbox';
    box.checked = g.repos.every((r) => groupPick.has(r.key));
    box.addEventListener('change', () => {
      for (const r of g.repos) if (box.checked) groupPick.add(r.key); else groupPick.delete(r.key);
      renderDev();
    });
    top.append(box);
  }
  const glyph = el('span', 'cat-icon big');
  glyph.append(g.project ? icon('stack') : icon('branch'));
  top.append(glyph);
  const text = el('div');
  text.style.minWidth = '0';
  text.append(el('div', 'cat-title', g.name), el('div', 'cat-amount', g.bytes >= 1 << 20 ? bytes(g.bytes) : '–'));
  top.append(text);
  card.append(top);
  const bar = el('div', 'usage');
  const fill = el('div', 'fill');
  fill.style.width = Math.max(1.5, (100 * g.bytes) / biggest) + '%';
  bar.append(fill);
  card.append(bar);
  // Its pull requests first: those waiting to be merged, then reviewed, then the rest.
  if (g.open) {
    const pulls = el('div', 'chips');
    const merge = g.pulls.filter((p) => p.waits === 'merge').length, review = g.pulls.filter((p) => p.waits === 'review').length;
    if (merge) pulls.append(el('span', 'chip good', merge + ' ready to merge'));
    if (review) pulls.append(el('span', 'chip accent', review + ' to review'));
    if (g.open - merge - review > 0) pulls.append(el('span', 'chip quiet', count(g.open - merge - review, 'other pull request', 'other pull requests')));
    card.append(pulls);
  }
  const parts = [];
  if (g.project) parts.push(count(g.repos.length, 'repository', 'repositories'));
  else if (g.repos[0].source && g.repos[0].source.vcs !== 'git') parts.push(VCS_NAMES[g.repos[0].source.vcs] || g.repos[0].source.vcs);
  if (g.outputs.length) parts.push('build outputs');
  if (g.orphans.length) parts.push('build outputs without a project');
  if (g.worktrees.length) parts.push(count(g.worktrees.length, 'worktree', 'worktrees'));
  if (g.merged) parts.push(count(g.merged, 'merged branch', 'merged branches'));
  card.append(el('div', 'muted small', parts.join(' · ') || 'Nothing to clean'));
  const picked = g.items.filter((i) => devTicks.has(i.id) && !i.blocked);
  if (picked.length) card.append(el('span', 'chip good', bytes(devSize(picked)) + ' selected'));
  if (!groupMode) card.addEventListener('click', () => { location.hash = '#/dev/g/' + encodeURIComponent(g.id); });
  return card;
}

function sharedCard(c, blocked, picked) {
  const card = el('button', 'cat-card');
  const top = el('div', 'cat-top');
  top.append(catIcon(c.key, true));
  const text = el('div');
  text.style.minWidth = '0';
  text.append(el('div', 'cat-title', DEV_META[c.key].short), el('div', 'cat-amount', bytes(devSize(c.items))));
  top.append(text);
  card.append(top);
  card.append(el('div', 'muted small', count(c.items.length, 'item', 'items') + (blocked ? ' · ' + blocked + ' in use or kept' : '')));
  if (picked.length) card.append(el('span', 'chip good', bytes(devSize(picked)) + ' selected'));
  card.addEventListener('click', () => { location.hash = '#/dev/s/' + c.key; });
  return card;
}

/** While grouping: how many repositories are picked, and the button that bundles them. */
function groupBar() {
  const bar = el('div', 'sel-bar show');
  const text = el('div', 'sel-text');
  text.append(el('div', 'sel-count', groupPick.size ? count(groupPick.size, 'repository', 'repositories') + ' picked' : 'Pick two or more repositories'));
  text.append(el('div', 'muted small', 'A repository belongs to one project; picking a project\'s card picks all of its repositories.'));
  bar.append(text);
  const cancel = el('button', 'btn secondary', 'Cancel');
  cancel.addEventListener('click', () => { groupMode = false; groupPick.clear(); renderDev(); });
  const make = el('button', 'btn', 'Group as one project');
  make.disabled = groupPick.size < 2;
  make.addEventListener('click', groupPicked);
  bar.append(cancel, make);
  return bar;
}

async function groupPicked() {
  const groups = devGroups();
  const pickedRepos = groups.flatMap((g) => g.repos).filter((r) => groupPick.has(r.key));
  const fromProject = groups.find((g) => g.project && g.repos.some((r) => groupPick.has(r.key)));
  const name = ((await askTextDialog('Name for the project (' + pickedRepos.map((r) => r.name).join(', ') + '):', fromProject ? fromProject.name : pickedRepos[0].name,
    { title: 'Group as one project', ok: 'Group them' })) || '').trim();
  if (!name) return;
  // Picked repositories leave the projects they were in; the new project takes them all.
  const next = devProjects
    .map((p) => ({ name: p.name, repos: p.repos.filter((r) => !groupPick.has(rkey(r))) }))
    .filter((p) => p.name.toLowerCase() !== name.toLowerCase());
  next.push({ name, repos: pickedRepos.map((r) => r.path) });
  await saveProjects(next);
  groupMode = false;
  groupPick.clear();
  location.hash = '#/dev/g/' + encodeURIComponent('p:' + name.toLowerCase());
  renderDev();
}

async function saveProjects(next) {
  try {
    devProjects = await post('/api/dev/projects', next);
  } catch (e) { showError(e.message); }
}

// ---- a project's page

function groupPage(g) {
  const chips = g.bytes ? [el('span', 'chip', bytes(g.bytes))] : [];
  if (g.merged) chips.push(el('span', 'chip quiet', count(g.merged, 'merged branch', 'merged branches')));
  const picked = g.items.filter((i) => devTicks.has(i.id) && !i.blocked);
  if (picked.length) chips.push(el('span', 'chip good', bytes(devSize(picked)) + ' selected'));
  let intro;
  if (g.project) {
    intro = el('div', 'project-repos');
    intro.append(el('span', 'dev-intro', 'A project of ' + count(g.repos.length, 'repository', 'repositories') + ':'));
    for (const r of g.repos) {
      const chip = el('span', 'chip quiet repo-chip');
      chip.append(el('span', null, r.name));
      chip.title = r.path;
      chip.addEventListener('contextmenu', (e) => openPathMenu(e, { name: r.name, path: r.path, folder: true }));
      const x = el('button', 'chip-x', '×');
      x.title = 'Take ' + r.name + ' out of ' + g.name;
      x.setAttribute('aria-label', x.title);
      x.addEventListener('click', async () => {
        await saveProjects(devProjects.map((p) => p === g.project ? { name: p.name, repos: p.repos.filter((q) => rkey(q) !== r.key) } : p));
        if (!devProjects.some((p) => p.name === g.name)) location.hash = '#/dev';
        renderDev();
      });
      chip.append(x);
      intro.append(chip);
    }
    const ungroup = el('button', 'link small', 'Ungroup');
    ungroup.addEventListener('click', async () => {
      await saveProjects(devProjects.filter((p) => p !== g.project));
      location.hash = '#/dev';
      renderDev();
    });
    intro.append(ungroup);
  } else {
    intro = g.repos[0].path;
    // Its version control, and where it's hosted.
    const src = g.repos[0].source;
    if (src) chips.unshift(el('span', 'chip quiet', (VCS_NAMES[src.vcs] || src.vcs) + (src.remote ? ' · ' + shortRemote(src.remote) : '')));
  }
  const out = [devHeader(g.project ? bigIcon('stack') : bigFolder(), g.name, intro, chips)];
  const multi = g.repos.length > 1;
  // Its open pull requests, then its cleanup.
  const pulls = pullSection(g, multi);
  if (pulls) out.push(pulls);
  if (g.outputs.length) out.push(devSection('projects', g.outputs, multi));
  if (g.orphans.length) out.push(devSection('orphans', g.orphans, multi));
  if (g.worktrees.length) out.push(devSection('worktrees', g.worktrees, multi));
  if (g.branches.length) out.push(branchSection(g.branches));
  if (!g.items.length && !g.branches.length) out.push(el('div', 'empty-state', 'Nothing to clean in this ' + (g.project ? 'project.' : 'repository.')));
  return out;
}

/** "github.com/owner/repo" from https://github.com/owner/repo.git or git@github.com:owner/repo.git. */
function shortRemote(url) {
  return url.replace(/^[a-z][a-z0-9+.-]*:\/\//i, '').replace(/^[^@/]+@/, '').replace(/^([^:/]+):(?!\d)/, '$1/').replace(/\.git$/i, '');
}

/**
 * The open pull requests of a repository, or of a project's repositories: those ready to merge and those waiting for
 * a review first. Each opens on its host, where it's merged or reviewed. Null for a repository without a known host.
 */
function pullSection(g, multi) {
  if (stewardRole()) return null;
  const known = g.repos.map((r) => [r, pullsOf(r)]).filter(([, p]) => p);
  if (!known.length && !(devPullsLoading && g.repos.some(hostedRepo))) return null;
  const box = el('section', 'dev-section');
  const head = el('div', 'dev-section-head');
  const glyph = el('span', 'cat-icon');
  glyph.append(icon('pull'));
  head.append(glyph);
  const title = el('div', 'dev-section-title');
  const open = known.reduce((a, [, p]) => a + p.total, 0);
  title.append(el('span', null, 'Pull requests'), el('span', 'muted', known.length ? ' · ' + open + ' open' : ''));
  head.append(title);
  const again = el('button', 'link small', devPullsLoading ? 'Asking…' : 'Refresh');
  again.disabled = devPullsLoading;
  again.addEventListener('click', () => loadDevPulls(true));
  head.append(again);
  box.append(head);
  const hosts = [...new Set(known.map(([, p]) => p.host))];
  box.append(el('p', 'muted small', !known.length ? 'Asking where it\'s hosted…'
    : 'On ' + hosts.join(' and ') + (devPulls ? ', as of ' + ago(devPulls.fetchedUtc) : '') + '. Each opens there, to merge or review it.'));
  box.append(...pullList(known, multi, Infinity, null));
  return box;
}

/**
 * Why a host couldn't be asked, then the pull requests (those ready to merge or waiting for a review first) up to
 * limit, then where the rest are: on the page of g past the limit, on the host past what it sent.
 */
function pullList(known, multi, limit, g) {
  const out = [];
  for (const [r, p] of known) if (p.error) out.push(el('div', 'result small bad', (multi ? r.name + ': ' : '') + p.error));
  const rows = known.flatMap(([r, p]) => p.pulls.map((pr) => [r, p, pr]))
    .sort((a, b) => WAIT_ORDER.indexOf(a[2].waits) - WAIT_ORDER.indexOf(b[2].waits) || (b[2].asksYou - a[2].asksYou) || String(b[2].updatedUtc).localeCompare(String(a[2].updatedUtc)));
  if (rows.length) {
    const list = el('div', 'dev-list');
    for (const [r, p, pr] of rows.slice(0, limit)) list.append(pullRow(pr, p.host, multi ? r.name : null));
    out.push(list);
  } else if (known.some(([, p]) => !p.error)) out.push(el('div', 'muted small', 'No open pull requests.'));
  if (rows.length > limit) out.push(pageLink(g, 'And ' + (rows.length - limit) + ' more'));
  for (const [r, p] of known)
    if (p.total > p.pulls.length) {
      const more = el('a', 'link small', 'And ' + (p.total - p.pulls.length) + ' more on ' + p.host + (multi ? ' (' + r.name + ')' : ''));
      more.href = p.web;
      more.target = '_blank';
      more.rel = 'noopener noreferrer';
      out.push(more);
    }
  return out;
}

function pullRow(p, host, repoName) {
  const row = el('div', 'dev-item pull-item');
  const main = el('div', 'dev-item-main');
  const name = el('div', 'dev-item-name');
  const link = el('a', 'pull-title', p.title || p.ref);
  link.href = p.url;
  link.target = '_blank';
  link.rel = 'noopener noreferrer';
  const [label, tone] = WAITS[p.waits] || [p.waits, 'quiet'];
  name.append(link, el('span', 'tag pull-' + tone, p.waits === 'review' && p.asksYou ? 'Your review is asked for' : label));
  main.append(name);
  main.append(el('div', 'muted small', [repoName, p.ref, p.head && p.base ? p.head + ' → ' + p.base : '', p.yours ? 'yours' : p.author ? 'by ' + p.author : '',
    p.updatedUtc ? 'updated ' + ago(p.updatedUtc) : ''].filter(Boolean).join(' · ')));
  row.append(main);
  const side = el('div', 'dev-item-side');
  const go = el('a', waitsOnYou(p) ? 'btn' : 'btn secondary', (p.waits === 'merge' ? 'Merge' : p.waits === 'review' ? 'Review' : 'Open') + ' ↗');
  go.href = p.url;
  go.target = '_blank';
  go.rel = 'noopener noreferrer';
  go.title = 'Opens it on ' + host;
  side.append(go);
  row.append(side);
  return row;
}

function bigIcon(name) {
  const box = el('span', 'cat-icon big hero');
  box.append(icon(name));
  return box;
}

function bigFolder() {
  const f = folderIcon(false);
  f.classList.add('hero-folder');
  return f;
}

/** One cleanup area of a project: its items, checked ones first to clean, the blocked ones folded. */
function devSection(k, items, showRepo) {
  const box = el('section', 'dev-section');
  const head = el('div', 'dev-section-head');
  head.append(catIcon(k));
  const title = el('div', 'dev-section-title');
  title.append(el('span', null, DEV_META[k].short), el('span', 'muted', ' · ' + bytes(devSize(items))));
  head.append(title);
  const open = items.filter((i) => !i.blocked);
  // A worktree Reeve keeps for you holds work: checked one at a time, never all at once.
  const many = open.filter((i) => !i.keptForYou);
  if (many.length > 1) {
    const allOn = many.every((i) => devTicks.has(i.id));
    const toggle = el('button', 'link small', allOn ? 'Select none' : 'Select all');
    toggle.addEventListener('click', () => { for (const i of many) if (allOn) devTicks.delete(i.id); else devTicks.add(i.id); renderDev(); });
    head.append(toggle);
  }
  box.append(head);
  // Where Reeve keeps git state, its worktrees are listed for the space they take, read-only, with who removes them.
  const reeve = k === 'worktrees' ? reeveRole() : null;
  if (reeve) {
    box.append(el('p', 'muted small', 'Extra working folders, and the space they take.'), roleNote(reeve));
    // Those it keeps for you hold work it won't throw away: yours again, never checked for you, asked about before they go.
    if (items.some((i) => i.keptForYou))
      box.append(el('p', 'muted small', 'Those tagged "' + reeve.keptForYou + '" hold work ' + reeve.name + '\'s tidy won\'t throw away, so ' +
        'they\'re yours again. None is checked for you; removing one asks first and says what goes with it.'));
    // Those its tidy round doesn't go through are Heiward's: never checked for you, cleaned when you check one.
    if (items.some((i) => !i.leftover && i.blocked !== reeve.kept && !i.keptForYou))
      box.append(el('p', 'muted small', 'Those without a tag from ' + reeve.name + ' aren\'t in its tidy: ' +
        'they\'re yours to clean here. None is checked for you; git removes one only when it has no uncommitted changes, and the branch stays.'));
  } else box.append(el('p', 'muted small', DEV_META[k].blurb));
  if (open.length) {
    const list = el('div', 'dev-list');
    for (const i of open) list.append(devRow(i, showRepo));
    box.append(list);
  }
  const blocked = items.filter((i) => i.blocked);
  if (reeve && blocked.length) {
    const list = el('div', 'dev-list');
    for (const i of blocked) list.append(devRow(i, showRepo));
    box.append(list);
    return box;
  }
  if (blocked.length) {
    const group = el('details', 'blocked-group');
    group.append(el('summary', null, count(blocked.length, 'item', 'items') + ' in use or kept, ' + bytes(devSize(blocked))));
    const list = el('div', 'dev-list');
    for (const i of blocked) list.append(devRow(i, showRepo));
    group.append(list);
    box.append(group);
  }
  return box;
}

function branchSection(branches) {
  const box = el('section', 'dev-section');
  const head = el('div', 'dev-section-head');
  head.append(catIcon('repos'));
  const merged = branches.reduce((a, b) => a + b.merged.length, 0);
  const title = el('div', 'dev-section-title');
  title.append(el('span', null, DEV_META.repos.short), el('span', 'muted', ' · ' + count(merged, 'branch', 'branches')));
  head.append(title);
  box.append(head);
  box.append(el('p', 'muted small', DEV_META.repos.blurb + ' Prune fetches first; hover it to see why it\'s safe.'));
  const list = el('div', 'dev-list');
  for (const r of branches) list.append(branchRow(r));
  box.append(list);
  return box;
}

/**
 * A repository's merged branches, and the Prune button that deletes them. On the overview, among build outputs and
 * worktrees, it says what they are (and in which repository, for a project) and names fewer.
 */
function branchRow(r, overview, multi) {
  const row = el('div', 'dev-item repo-item');
  const main = el('div', 'dev-item-main');
  const names = overview ? 6 : 12;
  main.append(el('div', 'dev-item-name', !overview ? r.name : count(r.merged.length, 'merged branch', 'merged branches') + (multi ? ' in ' + r.name : '')));
  main.append(el('div', 'muted small', r.default
    ? count(r.localBranches, 'local branch', 'local branches') + ' · compared with ' + r.default
    : r.note || ''));
  if (r.merged.length) {
    const chips = el('div', 'chips');
    for (const b of r.merged.slice(0, names)) chips.append(el('span', 'chip quiet', b));
    if (r.merged.length > names) chips.append(el('span', 'chip quiet', '+' + (r.merged.length - names) + ' more'));
    main.append(chips);
  }
  if (r.checkedOut.length) main.append(el('div', 'muted small', 'Kept, checked out in a worktree: ' + r.checkedOut.join(', ')));
  const auto = state.auto.repos[r.id];
  if (auto && (auto.dueUtc || auto.held)) main.append(autoLine(auto, 'b:' + r.id, 'Merged branches are deleted automatically, the first ' + dueText(auto.dueUtc, true) + '.'));
  if (pruneResults.has(r.id)) main.append(pruneResult(pruneResults.get(r.id)));
  row.append(main);
  const side = el('div', 'dev-item-side');
  const btn = el('button', r.merged.length ? 'btn' : 'btn secondary', r.merged.length ? 'Prune ' + r.merged.length : 'Nothing to prune');
  btn.disabled = !r.merged.length || devBusy;
  btn.addEventListener('click', () => pruneRepo(r));
  side.append(pruneTip(r, btn));
  row.append(side);
  return row;
}

// ---- a shared category's page

function categoryPage(c) {
  const items = c.items;
  const picked = items.filter((i) => devTicks.has(i.id) && !i.blocked);
  const chips = [el('span', 'chip', bytes(devSize(items))), el('span', 'chip quiet', count(items.length, 'item', 'items'))];
  if (picked.length) chips.push(el('span', 'chip good', bytes(devSize(picked)) + ' selected'));
  return [devHeader(bigIcon(DEV_META[c.key].icon), c.title, c.explain, chips), devSection(c.key, items, false)];
}

/** One thing to clean, with its checkbox. Compact (the overview): its facts on one line, its folder on hover. */
function devRow(i, showRepo, compact) {
  const row = el('label', 'dev-item' + (i.blocked ? ' blocked' : '') + (devTicks.has(i.id) && !i.blocked ? ' on' : ''));
  const box = el('input');
  box.type = 'checkbox';
  box.checked = devTicks.has(i.id) && !i.blocked;
  box.disabled = !!i.blocked || devBusy;
  box.addEventListener('change', () => { if (box.checked) devTicks.add(i.id); else devTicks.delete(i.id); renderDev(); });
  row.append(box);
  const main = el('div', 'dev-item-main');
  const name = el('div', 'dev-item-name');
  // A project's build outputs are one row per repository: name it by what's in it, not the repository twice.
  name.append(el('span', null, i.kind === 'projects' && !showRepo ? 'Build outputs' : i.name));
  if (i.blocked) name.append(el('span', 'tag', i.blocked));
  // A worktree Reeve keeps for you: its reason, and how long it has gone untouched.
  if (i.keptForYou) name.append(el('span', 'tag kept', keptTag(i)));
  else if (!i.blocked && i.suggested) name.append(el('span', 'tag suggested', 'Suggested'));
  main.append(name);
  if (i.keptForYou && i.keptTouchedUtc) main.append(el('div', 'muted small', untouchedFor(i.keptTouchedUtc)));
  const auto = state.auto.devItems[i.id];
  if (auto && (auto.dueUtc || auto.held)) main.append(autoLine(auto, 'd:' + i.id, 'Deleted automatically ' + dueText(auto.dueUtc, true) + '.'));
  if (compact) row.title = i.location;
  else {
    const where = el('div', 'folder muted small', i.location);
    where.title = i.location;
    main.append(where);
  }
  // Left unread by the developer check: it's as its last reading found it, until that drive is scanned.
  if (i.onRequest) main.append(el('div', 'muted small', onRequestLine(i)));
  const places = i.paths || [];
  if (places.length) row.addEventListener('contextmenu', (e) => openPathMenu(e, { name: i.name, path: places[0], folder: true, more: places.length - 1 }));
  // On a single repository's page, 'worktree of <it>' says nothing new.
  const facts = (i.detail || '').split(/, | · /).filter((f) => f && !(i.kind === 'worktrees' && !showRepo && f.startsWith('worktree of ')));
  if (facts.length && compact) main.append(el('div', 'muted small', facts.join(' · ')));
  else if (facts.length) {
    const chips = el('div', 'chips');
    for (const f of facts) chips.append(el('span', 'chip quiet', f));
    main.append(chips);
  }
  row.append(main);
  const side = el('div', 'dev-item-side');
  side.append(el('div', 'dev-size', bytes(i.bytes)));
  // One that Reeve keeps for you says how long it's been untouched beside its reason, as Reeve found it.
  if (i.lastUsedUtc && !i.keptForYou) side.append(el('div', 'muted small', lastUsed(i.lastUsedUtc)));
  row.append(side);
  return row;
}

/** A worktree Reeve keeps for you, as its tag says it: "Reeve keeps it: has changes that aren't committed". */
const keptTag = (i) => ((reeveRole() || {}).keptForYou || 'Reeve keeps it') + ': ' + i.keptForYou;

/** How long a worktree Reeve keeps for you has gone untouched, as Reeve found it: "Untouched for 32 days". */
function untouchedFor(iso) {
  const days = Math.floor((Date.now() - new Date(iso).getTime()) / 86400000);
  if (days < 1) return 'Touched today';
  return 'Untouched for ' + (days === 1 ? 'a day' : days < 60 ? days + ' days' : Math.round(days / 30) + ' months');
}

/**
 * The question before removing worktrees Reeve keeps for you, past the first line: each one's reason, and what goes with
 * them and where it can be got back.
 */
function keptLoss(kept) {
  const one = kept.length === 1;
  const reeve = (reeveRole() || {}).name || 'Reeve';
  return [
    one ? reeve + ' keeps ' + kept[0].name + ' for you: ' + kept[0].keptForYou + '.'
      : reeve + ' keeps them for you:\n' + kept.map((i) => '• ' + i.name + ': ' + i.keptForYou).join('\n'),
    (one ? 'It goes' : 'Each goes') + ' to the Recycle Bin, where you can put it back, with its' +
      ' uncommitted changes, the files git ignores and any merge or rebase under way; only build output is deleted for good. ' +
      (one ? 'Its branch and commits stay' : 'Their branches and commits stay') + ' in the repository.',
  ];
}

/** A developer item on a drive scanned only when asked: which drive, when it was measured, and how to update it. */
function onRequestLine(i) {
  const drive = i.onRequest.replace(/[\\/]+$/, '');
  return 'On ' + drive + ', a drive scanned only when you ask: as measured ' + (i.measuredUtc ? ago(i.measuredUtc) : 'before') +
    '. Scan this drive now, on its page, updates it.';
}

const pruneResults = new Map(); // repository id -> the prune's answer ({ deleted, kept, fetched } or { error })

/** What a Prune did, one branch per line: those deleted, then any kept and why. */
function pruneResult(res) {
  const box = el('div', 'result small ' + (res.error ? 'bad' : 'ok'));
  if (res.error) {
    box.textContent = res.error;
    return box;
  }
  const list = (title, lines) => {
    const ul = el('ul');
    for (const line of lines) ul.append(el('li', null, line));
    box.append(el('div', null, title), ul);
  };
  if (res.deleted.length) list('Deleted ' + count(res.deleted.length, 'branch', 'branches') + ':', res.deleted);
  else box.append(el('div', null, 'No merged branches to delete.'));
  if (res.kept.length) list('Kept ' + count(res.kept.length, 'branch', 'branches') + ':', res.kept.map((k) => k.branch + ' (' + k.reason + ')'));
  if (!res.fetched) box.append(el('div', null, 'Couldn\'t fetch, so the last fetched state was used.'));
  return box;
}

/** The Prune button with a tooltip (hover or keyboard focus) saying what it does and why nothing is lost. */
function pruneTip(r, btn) {
  const wrap = el('span', 'tip');
  const body = el('div', 'tip-body');
  body.id = 'prune-tip-' + r.id;
  body.setAttribute('role', 'tooltip');
  btn.setAttribute('aria-describedby', body.id);
  const target = r.default || 'the remote\'s main branch';
  body.append(el('div', 'tip-title', r.merged.length
    ? 'Deletes ' + count(r.merged.length, 'local branch', 'local branches') + ' in ' + r.name
    : 'Nothing to prune in ' + r.name));
  body.append(el('p', null, 'Branches whose work is already in ' + target + ': they were merged, so they only clutter your branch list.'));
  body.append(el('div', 'tip-title', 'Why it\'s safe'));
  const why = el('ul');
  for (const line of [
    'It fetches first, so "merged" is judged against the remote as it is now.',
    'Every commit on these branches is already in ' + target + '. Nothing is lost, and you can recreate any of them from there.',
    'main, master, develop and branches checked out in a worktree are never deleted.',
    'Only your local copies go: nothing on the remote changes.',
    'git does the deleting (git branch -d), which refuses anything unmerged.',
  ]) why.append(el('li', null, line));
  body.append(why);
  wrap.append(btn, body);
  // Above the button when it fits in the scrolling view, otherwise below: the view scrolls down to
  // whatever doesn't fit there, while a tooltip clipped at the top can't be read.
  const place = () => {
    const view = wrap.closest('.content, .view');
    if (!view) return;
    const above = wrap.getBoundingClientRect().top - view.getBoundingClientRect().top;
    wrap.classList.toggle('below', above < body.offsetHeight + 12);
  };
  wrap.addEventListener('mouseenter', place);
  wrap.addEventListener('focusin', place);
  return wrap;
}

async function pruneRepo(r) {
  // The branches are on the page beside the button: the count is enough here.
  if (!(await askDialog('It fetches first, so the count can change. The commits stay in ' + r.default + '; branches on the remote are not touched.',
      { title: 'Delete ' + count(r.merged.length, 'local branch', 'local branches') + ' in ' + r.name + ', merged into ' + r.default + '?',
        ok: r.merged.length === 1 ? 'Delete the branch' : 'Delete branches', danger: true }))) return;
  devBusy = true;
  devProgress = 'Merged branches in ' + r.name;
  renderDev();
  try {
    pruneResults.set(r.id, await post('/api/dev/repos/' + encodeURIComponent(r.id) + '/prune'));
  } catch (e) {
    pruneResults.set(r.id, { error: e.message });
  }
  devBusy = false;
  devProgress = '';
  await loadDevReport();
  renderDev();
  refresh(true);
}

/** Appears once something is checked, on any page: the one place to clean from. */
function selectionBar() {
  const picked = devPicked();
  const bar = el('div', 'sel-bar' + (picked.length || devBusy ? ' show' : ''));
  if (!picked.length && !devBusy) return bar;
  const text = el('div', 'sel-text');
  const where = [...new Set(picked.map((i) => {
    if (i.kind === 'projects') return i.name;
    if (i.kind === 'worktrees' || i.kind === 'orphans') return (i.repo || '').split(SEP).pop();
    const c = devReport.categories.find((x) => x.items.includes(i));
    return c ? DEV_META[c.key].short : '';
  }))].filter(Boolean);
  text.append(el('div', 'sel-count', devBusy ? 'Cleaning…' : count(picked.length, 'item', 'items') + ' selected · ' + bytes(devSize(picked))));
  const status = el('div', 'muted small');
  status.id = 'dev-status';
  status.textContent = devBusy ? devProgress : 'in ' + where.slice(0, 4).join(', ') + (where.length > 4 ? ' and ' + (where.length - 4) + ' more' : '');
  text.append(status);
  bar.append(text);
  const clear = el('button', 'btn secondary', 'Clear');
  clear.disabled = devBusy;
  clear.addEventListener('click', () => { for (const i of picked) devTicks.delete(i.id); renderDev(); });
  const clean = el('button', 'btn', devBusy ? 'Cleaning…' : 'Clean ' + bytes(devSize(picked)));
  clean.disabled = devBusy;
  clean.addEventListener('click', () => cleanDev(picked));
  bar.append(clear, clean);
  return bar;
}

async function cleanDev(picked) {
  const size = devSize(picked);
  // Worktrees Reeve keeps for you hold work: the question says what goes with them, and where it can be got back.
  const kept = picked.filter((i) => i.keptForYou);
  const others = picked.length - kept.length;
  const lines = !kept.length ? ['Delete ' + count(picked.length, 'item', 'items') + ' (' + bytes(size) + ') permanently?',
    'Tools recreate them when needed; the next build or install takes longer.']
    : [(others ? 'Clean ' + count(picked.length, 'item', 'items') + ' (' + bytes(size) + '), with the work in ' + count(kept.length, 'worktree', 'worktrees') + '?'
      : (kept.length === 1 ? 'Remove the worktree ' + kept[0].name : 'Remove ' + count(kept.length, 'worktree', 'worktrees')) +
        ' (' + bytes(size) + ') with the work in ' + (kept.length === 1 ? 'it' : 'them') + '?'), ...keptLoss(kept)];
  if (kept.length && others) lines.push((others === 1 ? 'The other item is' : 'The other ' + others + ' items are') +
    ' deleted permanently: tools recreate them when needed; the next build or install takes longer.');
  const worktrees = picked.filter((i) => i.kind === 'worktrees' && !i.keptForYou).length;
  if (worktrees) lines.push(count(worktrees, 'worktree folder is', 'worktree folders are') + ' removed by git; the branches stay.');
  if (picked.some((i) => i.kind === 'avd')) lines.push('Deleting an emulator deletes the apps and data inside it.');
  const orphans = picked.filter((i) => i.kind === 'orphans').length;
  if (orphans) lines.push(count(orphans, 'folder has', 'folders have') + ' bin and obj with no project beside them: be sure nothing in them is yours to keep.');
  // The first line is the question, the rest what it means; its button says what the question does.
  const ok = !kept.length ? 'Delete permanently' : others ? 'Clean them' : kept.length === 1 ? 'Remove the worktree' : 'Remove the worktrees';
  if (!(await askDialog(lines.slice(1).join('\n\n'), { title: lines[0], ok, danger: true }))) return;
  devBusy = true;
  devResult = null;
  renderDev();
  let freed = 0, left = 0, busy = 0;
  const failed = [], held = [];
  for (const [n, i] of picked.entries()) {
    devProgress = i.name + ' (' + (n + 1) + ' of ' + picked.length + ')';
    const status = $('dev-status');
    if (status) status.textContent = devProgress;
    try {
      const r = await post('/api/dev/items/' + encodeURIComponent(i.id) + '/clean');
      freed += r.freedBytes;
      left += r.leftInUse;
      busy += r.held || 0;
      if (r.error) failed.push(i.name + ' (' + r.error + ')');
      // What was left, and what holds it: a program working in the folder, one with a file open, or Windows' reason.
      if (r.leftInUse) held.push(i.name + ': ' + count(r.leftInUse, 'item', 'items') + ' left in use' +
        (r.leftPath ? ', ' + r.leftPath : '') + (r.heldBy ? ' (' + r.heldBy + ')' : ''));
      devTicks.delete(i.id);
    } catch (e) {
      failed.push(i.name + ' (' + e.message + ')');
    }
  }
  devBusy = false;
  devProgress = '';
  devResult = [!failed.length, 'Freed ' + bytes(freed) + '.' + (left ? ' ' + count(left, 'file or folder was', 'files or folders were') + ' in use and left alone.' : '') +
    (busy ? ' ' + count(busy, 'folder a program is using was', 'folders programs are using were') + ' left whole, for next time.' : '') +
    (failed.length ? ' Not cleaned:' : ''), [...failed, ...held]];
  await loadDevReport();
  renderDev();
  refresh(true);
}

// ---------------------------------------------------------------- games area

// Game mode: the games every launcher has installed, by game and by drive, and what games and launchers leave behind.
// Laid out like the Developer area: a navigation pane, a page at a time, and a selection bar once something is checked.
// Everything removed goes to the Recycle Bin; an installed game's files and anyone's saves are never touched (GameSafety).
let gameReport = null;         // /api/games
const gameTicks = new Set();   // checked item ids
const gameSeen = new Set();    // ids whose default check was applied (the user's edits survive refreshes)
let gameBusy = false;
let gameResult = null;         // [ok, message, what wasn't removed] after the last removal, shown until the next
let gameProgress = '';         // while removing: what, and how far along
let gamesShowAll = false;      // the Overview's grid: every game, not only the biggest
const BIGGEST_GAMES = 8;       // the games the Overview's grid shows until "Show all"
let gameOpening = null;        // the game whose Uninstall is being asked for, until the answer
let gameUninstallAnswer = null; // [game id, ok, what happened] after its Uninstall, shown on its page
let uninstallDialog = null;    // Heiward's own dialog before a game's own uninstaller opens: { box, keydown, held, back }

const GAME_META = {
  leftovers: { short: 'Leftovers', icon: 'box' },
  caches: { short: 'Download caches', icon: 'db' },
  shaders: { short: 'Shader caches', icon: 'spark' },
  dumps: { short: 'Crash dumps', icon: 'alert' },
  twice: { short: 'Installed twice', icon: 'stack' },
  idle: { short: 'Not played in months', icon: 'clock' },
};
// A game's warning lines (GameWarningLine.State): a requirement not met, an update its makers say may be needed, or one Heiward
// couldn't read, which is never taken as met.
const WARNING_TAGS = {
  unmet: { cls: 'tag unmet', text: 'Not met' },
  advised: { cls: 'tag advised', text: 'Update advised' },
  unchecked: { cls: 'tag', text: 'Not checked' },
};
const LAUNCHERS = {
  steam: 'Steam', epic: 'Epic Games', gog: 'GOG GALAXY', ea: 'EA app', ubisoft: 'Ubisoft Connect', battlenet: 'Battle.net', xbox: 'Xbox',
};

// The Games area's mark: a game controller on an accent tile.
function gamesIcon(cls) {
  return svg('0 0 40 40', [
    ['rect', '4,6,32,28,6', 'fill', 'var(--accent)'],
    ['path', 'M14 15h12a4.5 4.5 0 0 1 4.4 5.5l-1 4.2a2.3 2.3 0 0 1-4 .9L23.5 23h-7l-1.9 2.6a2.3 2.3 0 0 1-4-.9l-1-4.2A4.5 4.5 0 0 1 14 15zM14.5 18v4M12.5 20h4', 'stroke'],
    ['circle', '24.5,19.5,0.9', 'fill'], ['circle', '26.8,21.5,0.9', 'fill'],
  ], cls);
}

function gameCatIcon(k, big) {
  const box = el('span', 'cat-icon' + (big ? ' big' : ''));
  box.append(icon((GAME_META[k] || {}).icon || 'pad'));
  return box;
}

async function startGamesCheck() {
  try { await post('/api/games/scan'); } catch (e) { showError(e.message); }
  refresh(true);
}

/** The home page's games card: what's installed, and what the games left that could go. */
function renderGamesCard(g) {
  const section = $('games-section');
  section.classList.toggle('hidden', !g || !g.enabled);
  if (!g || !g.enabled) { $('games-card').replaceChildren(); return; }
  const card = el('div', 'dev-card');
  const top = el('div', 'drive-top');
  top.append(gamesIcon());
  const text = el('div');
  text.style.flex = '1';
  text.style.minWidth = '0';
  if (!g.scannedAtUtc) {
    text.append(el('div', 'drive-name', 'Your games'),
      el('div', 'muted small', g.running ? 'Looking at your games and launchers…' : 'Your games by launcher and drive, and what they leave behind. Not checked yet.'));
  } else {
    text.append(el('div', 'drive-name', count(g.installed, 'game', 'games') + ' installed, ' + bytes(g.installedBytes)),
      el('div', 'muted small', (g.totalBytes ? bytes(g.totalBytes) + ' left behind · ' : 'Nothing left behind · ') +
        (g.suggestedBytes ? bytes(g.suggestedBytes) + ' checked to remove · ' : '') + (g.running ? 'looking again…' : 'looked at ' + ago(g.scannedAtUtc))));
    // Each kind, beside the card, opens its own page (renderHome's kindRows).
  }
  top.append(text);
  const actions = el('div', 'actions');
  actions.style.marginTop = '0';
  const b = el('button', 'btn', g.scannedAtUtc ? 'Review' : g.running ? 'Checking…' : 'Check now');
  b.disabled = !g.scannedAtUtc && g.running;
  b.addEventListener('click', () => { if (g.scannedAtUtc) location.hash = '#/games'; else startGamesCheck(); });
  actions.append(b);
  top.append(actions);
  card.append(top);
  $('games-card').replaceChildren(card);
}

async function loadGameReport() {
  const res = await fetch('/api/games');
  const data = res.ok ? await res.json() : null;
  gameReport = data ? data.report : null;
  for (const i of gameItems())
    if (!gameSeen.has(i.id)) {
      gameSeen.add(i.id);
      if (i.suggested && !i.blocked && !i.info) gameTicks.add(i.id);
    }
}

const gameItems = () => ((gameReport && gameReport.categories) || []).flatMap((c) => c.items);
const gameSize = (items) => items.reduce((a, i) => a + i.bytes, 0);
const gamePicked = () => gameItems().filter((i) => gameTicks.has(i.id) && !i.blocked && !i.info);
const driveOf = (p) => (p || '').slice(0, 3).toUpperCase();
const gameById = (id) => ((gameReport && gameReport.games) || []).find((g) => g.id === id) || null;
const launcherName = (id) => LAUNCHERS[id] || id || '';
// A launcher's name to start a sentence with: "The EA app opens its own uninstaller".
const launcherSubject = (id) => ({ epic: 'The Epic Games Launcher', ea: 'The EA app', xbox: 'The Xbox app' })[id] || launcherName(id);
// A game's cover: the picture its launcher keeps on this PC (GameCovers), asked for by the game's id. Each check asks afresh.
const coverUrl = (game) => '/api/games/cover/' + encodeURIComponent(game.id) + '?at=' + encodeURIComponent((gameReport && gameReport.scannedAtUtc) || '');

/**
 * A game's cover in a 2:3 frame: a portrait fills it; a wide banner or a square logo sits whole, centred on a dark tile; without one
 * (or once its file has gone), a tile with its name and launcher.
 */
function gameArt(game, alt, cls) {
  const art = el('span', 'game-art' + (cls ? ' ' + cls : ''));
  const blank = () => {
    art.className = 'game-art none' + (cls ? ' ' + cls : '');
    art.replaceChildren(el('span', 'game-art-name', game.name), el('span', 'game-art-launcher', launcherName(game.launcher)));
  };
  if (!game.cover) { blank(); return art; }
  if (game.coverShape !== 'portrait') art.classList.add('fit');
  const img = el('img');
  img.alt = alt;
  img.loading = 'lazy';
  img.decoding = 'async';
  img.addEventListener('error', blank, { once: true });
  img.src = coverUrl(game);
  art.append(img);
  return art;
}

/** The Games list's small cover for a game (about 20×30), or its pad glyph when it has none. */
function gameThumb(game) {
  if (!game.cover) return icon('pad');
  const img = el('img', 'game-thumb' + (game.coverShape !== 'portrait' ? ' fit' : ''));
  img.alt = '';
  img.loading = 'lazy';
  img.decoding = 'async';
  img.addEventListener('error', () => {
    const pad = icon('pad');
    pad.classList.add('glyph');
    img.replaceWith(pad);
  }, { once: true });
  img.src = coverUrl(game);
  return img;
}

function gameCategoryOf(i) {
  const c = ((gameReport && gameReport.categories) || []).find((x) => x.items.includes(i));
  return c ? c.key : null;
}

/** Each drive with games or leftovers on it: its games, and what's left on it, biggest first. */
function gameDrives() {
  const drives = new Map();
  const of = (root) => {
    if (!drives.has(root)) drives.set(root, { root, games: [], items: [] });
    return drives.get(root);
  };
  for (const g of (gameReport && gameReport.games) || []) of(driveOf(g.folder)).games.push(g);
  for (const i of gameItems()) if (!i.info) of(driveOf(i.location)).items.push(i);
  const total = (d) => d.games.reduce((a, g) => a + g.bytes, 0) + gameSize(d.items);
  return [...drives.values()].sort((a, b) => total(b) - total(a) || a.root.localeCompare(b.root));
}

function renderGames() {
  renderGamesNav();
  renderGamesContent();
}

// Every row at full strength: a game with nothing of its own to clean up isn't greyed, which read as turned off. Its own page
// says when there's nothing of it to clean up.
function renderGamesNav() {
  const rows = [];
  const row = (label, glyph, hash, badge, selected, cls) => {
    const b = el('button', 'tree-row' + (cls ? ' ' + cls : ''));
    b.style.paddingLeft = '8px';
    glyph.classList.add('glyph');
    b.append(glyph, el('span', 'label', label));
    if (badge) b.append(el('span', 'count', badge));
    if (selected) { b.classList.add('selected'); b.setAttribute('aria-current', 'page'); }
    b.addEventListener('click', () => { location.hash = hash; $('games-nav').classList.remove('open'); });
    rows.push(b);
  };
  row('Overview', icon('pad'), '#/games', null, !route.game && !route.drive && !route.cat);
  if (gameReport && gameReport.scannedAtUtc) {
    if (gameReport.categories.length) rows.push(el('div', 'tree-section', 'What games leave'));
    for (const c of gameReport.categories)
      row(GAME_META[c.key].short, gameCatIcon(c.key), '#/games/k/' + c.key, gameSize(c.items) ? bytes(gameSize(c.items)) : String(c.items.length), route.cat === c.key);
    const drives = gameDrives();
    if (drives.length) rows.push(el('div', 'tree-section', 'Drives'));
    for (const d of drives)
      row(d.root, driveIcon('fixed'), '#/games/d/' + encodeURIComponent(d.root), bytes(d.games.reduce((a, g) => a + g.bytes, 0) + gameSize(d.items)), route.drive === d.root);
    if (gameReport.games.length) rows.push(el('div', 'tree-section', 'Games'));
    for (const g of gameReport.games)
      row(g.name, gameThumb(g), '#/games/g/' + encodeURIComponent(g.id), g.bytes ? bytes(g.bytes) : '', route.game === g.id, 'game-row');
  }
  $('games-tree').replaceChildren(...rows);
}

function renderGamesContent() {
  const content = $('games-content');
  const y = content.scrollTop;
  const frag = document.createDocumentFragment();
  const g = state.games;
  if (!gameReport || !gameReport.scannedAtUtc) {
    frag.append(devHeader(gamesIcon(), 'Games', 'Your games by launcher and drive, and what they and their launchers leave behind: leftovers of uninstalled games, download caches, shader caches and crash dumps.', []));
    const empty = el('div', 'empty-state');
    empty.append(el('div', null, g.running ? 'Looking at your games… this takes a minute or so.' : 'Not checked yet.'));
    if (!g.running) {
      const b = el('button', 'btn more', 'Check now');
      b.addEventListener('click', startGamesCheck);
      empty.append(b);
    }
    frag.append(empty);
  } else if (route.cat) {
    const c = gameReport.categories.find((x) => x.key === route.cat);
    frag.append(...(c ? gameCategoryPage(c) : [el('div', 'empty-state', 'Nothing here in the last check.')]));
  } else if (route.drive) {
    const d = gameDrives().find((x) => x.root === route.drive);
    frag.append(...(d ? gameDrivePage(d) : [el('div', 'empty-state', 'No games or leftovers on that drive in the last check.')]));
  } else if (route.game) {
    const game = gameById(route.game);
    frag.append(...(game ? gamePage(game) : [el('div', 'empty-state', 'That game isn\'t in the last check.')]));
  } else {
    frag.append(...gamesOverview(g));
  }
  if (gameResult) {
    const [ok, msg, failed] = gameResult;
    const banner = el('div', 'dev-banner ' + (ok ? 'ok' : 'bad'), msg);
    if (failed && failed.length) {
      const list = el('ul');
      for (const f of failed) list.append(el('li', null, f));
      banner.append(list);
    }
    frag.append(banner);
  }
  frag.append(gameSelectionBar());
  content.replaceChildren(frag);
  content.scrollTop = y;
}

const GAMES_SAFE = 'Nothing is removed until you check it, and what you remove goes to the Recycle Bin. Heiward never touches an installed game\'s own files or your saved games.';

function gamesOverview(g) {
  const again = el('button', 'link small', g.running ? 'Checking…' : 'Check again');
  again.disabled = g.running;
  again.addEventListener('click', startGamesCheck);
  const left = gameSize(gameItems().filter((i) => !i.info));
  const chips = [el('span', 'chip', count(gameReport.games.length, 'game', 'games') + ' installed · ' + bytes(gameReport.games.reduce((a, x) => a + x.bytes, 0))),
    el('span', 'chip', bytes(left) + ' left behind'),
    el('span', 'chip quiet', 'checked ' + ago(gameReport.scannedAtUtc) + ' in ' + took(gameReport.durationSec)), again];
  const launchers = (gameReport.launchers || []).map(launcherName);
  const intro = el('div');
  intro.append(el('div', 'dev-intro', (launchers.length ? 'Found ' + launchers.join(', ') + '. ' : 'No game launcher found on this PC. ') + GAMES_SAFE));
  const out = [devHeader(gamesIcon(), 'Games', intro, chips)];

  if (gameReport.categories.length) {
    out.push(el('h2', null, 'What your games leave behind'));
    const grid = el('div', 'cat-grid');
    for (const c of gameReport.categories) grid.append(gameKindCard(c));
    out.push(grid);
  }
  const drives = gameDrives();
  if (drives.length) {
    out.push(el('h2', null, 'By drive'));
    const grid = el('div', 'cat-grid');
    for (const d of drives) {
      const card = el('button', 'cat-card');
      const top = el('div', 'cat-top');
      const glyph = el('span', 'cat-icon big');
      glyph.append(driveIcon('fixed'));
      const text = el('div');
      text.style.minWidth = '0';
      text.append(el('div', 'cat-title', d.root), el('div', 'cat-amount', bytes(d.games.reduce((a, x) => a + x.bytes, 0) + gameSize(d.items))));
      top.append(glyph, text);
      card.append(top, el('div', 'muted small', count(d.games.length, 'game', 'games') + (d.items.length ? ' · ' + bytes(gameSize(d.items)) + ' left behind' : '')));
      card.addEventListener('click', () => { location.hash = '#/games/d/' + encodeURIComponent(d.root); });
      grid.append(card);
    }
    out.push(grid);
  }
  if (gameReport.games.length) {
    // The biggest games as covers, a launcher's library: "Show all" grows it to every game.
    const more = gameReport.games.length > BIGGEST_GAMES;
    const all = gamesShowAll && more;
    const head = el('div', 'list-head');
    head.append(el('h2', null, all ? 'All games' : 'Biggest games'));
    if (more) {
      const toggle = el('button', 'link small', all ? 'Show the biggest' : 'Show all ' + gameReport.games.length);
      toggle.addEventListener('click', () => { gamesShowAll = !all; renderGamesContent(); });
      head.append(toggle);
    }
    const grid = el('div', 'game-grid');
    for (const game of all ? gameReport.games : gameReport.games.slice(0, BIGGEST_GAMES)) grid.append(gameTile(game));
    out.push(head, grid);
  }
  if (!gameReport.games.length && !gameReport.categories.length) out.push(el('div', 'empty-state', 'No games, and nothing they left behind.'));
  return out;
}

function gameKindCard(c) {
  const card = el('button', 'cat-card');
  const top = el('div', 'cat-top');
  top.append(gameCatIcon(c.key, true));
  const text = el('div');
  text.style.minWidth = '0';
  text.append(el('div', 'cat-title', GAME_META[c.key].short), el('div', 'cat-amount', bytes(gameSize(c.items))));
  top.append(text);
  card.append(top);
  const blocked = c.items.filter((i) => i.blocked).length;
  card.append(el('div', 'muted small', count(c.items.length, c.key === 'twice' || c.key === 'idle' ? 'game' : 'item', c.key === 'twice' || c.key === 'idle' ? 'games' : 'items') +
    (blocked ? ' · ' + blocked + ' waiting' : '')));
  const picked = c.items.filter((i) => gameTicks.has(i.id) && !i.blocked && !i.info);
  if (picked.length) card.append(el('span', 'chip good', bytes(gameSize(picked)) + ' selected'));
  card.addEventListener('click', () => { location.hash = '#/games/k/' + c.key; });
  return card;
}

/** A game in the Overview's grid: its cover (or a tile with its name), name, size and when last played; it opens the game's page. */
function gameTile(game) {
  const tile = el('button', 'game-tile');
  tile.title = game.name;
  tile.append(gameArt(game, game.name), el('span', 'game-tile-name', game.name),
    el('span', 'game-tile-meta muted small', bytes(game.bytes) + (game.lastPlayedUtc ? ' · ' + playedText(game.lastPlayedUtc) : '')));
  // A requirement of its security check this PC doesn't meet: said under it, the rest on its page.
  const warn = gameTileWarning(game.warning);
  if (warn) {
    const line = el('span', 'game-tile-warn small', warn);
    line.title = game.warning.title;
    tile.append(line);
  }
  tile.addEventListener('click', () => { location.hash = '#/games/g/' + encodeURIComponent(game.id); });
  tile.addEventListener('contextmenu', (e) => openPathMenu(e, { name: game.name, path: game.folder, folder: true }));
  return tile;
}

/** An installed game: its launcher, size and when it was last played; it opens the game's page. */
function gameInstallRow(game) {
  const row = el('button', 'dev-item game-install game-item');
  const main = el('div', 'dev-item-main');
  main.append(el('div', 'dev-item-name', game.name));
  const where = el('div', 'folder muted small', launcherName(game.launcher) + ' · ' + game.folder);
  where.title = game.folder;
  main.append(where);
  row.append(main);
  const side = el('div', 'dev-item-side');
  side.append(el('div', 'dev-size', bytes(game.bytes)));
  if (game.lastPlayedUtc) side.append(el('div', 'muted small', playedText(game.lastPlayedUtc)));
  row.append(side);
  row.addEventListener('click', () => { location.hash = '#/games/g/' + encodeURIComponent(game.id); });
  row.addEventListener('contextmenu', (e) => openPathMenu(e, { name: game.name, path: game.folder, folder: true }));
  return row;
}

// Whole 30-day months, rounded down, as the games check counts them (GameScanner.MonthsAgo): the two never say different months.
function playedText(iso) {
  const days = (Date.now() - new Date(iso).getTime()) / 86400000;
  if (days < 1) return 'played today';
  if (days < 2) return 'played yesterday';
  if (days < 60) return 'played ' + Math.floor(days) + ' days ago';
  return 'played ' + Math.floor(days / 30) + ' months ago';
}

/**
 * A kind of thing games leave, or one game's, or one drive's: its items, checked ones first, those waiting folded. On a game's own
 * page (<game>), its items don't repeat what the page's head says: when it was last played, and its folder.
 */
function gameSection(k, items, showWhere, game) {
  const box = el('section', 'dev-section');
  const head = el('div', 'dev-section-head');
  head.append(gameCatIcon(k));
  const title = el('div', 'dev-section-title');
  const info = items.every((i) => i.info);
  title.append(el('span', null, GAME_META[k].short), el('span', 'muted', ' · ' + (info ? count(items.length, 'game', 'games') : bytes(gameSize(items)))));
  head.append(title);
  const open = items.filter((i) => !i.blocked && !i.info);
  if (open.length > 1) {
    const allOn = open.every((i) => gameTicks.has(i.id));
    const toggle = el('button', 'link small', allOn ? 'Select none' : 'Select all');
    toggle.addEventListener('click', () => { for (const i of open) if (allOn) gameTicks.delete(i.id); else gameTicks.add(i.id); renderGames(); });
    head.append(toggle);
  }
  box.append(head);
  const listed = items.filter((i) => !i.blocked);
  if (listed.length) {
    const list = el('div', 'dev-list');
    for (const i of listed) list.append(gameRow(i, showWhere, game));
    box.append(list);
  }
  const blocked = items.filter((i) => i.blocked);
  if (blocked.length) {
    const group = el('details', 'blocked-group');
    group.append(el('summary', null, count(blocked.length, 'item waits', 'items wait') + ', ' + bytes(gameSize(blocked))));
    const list = el('div', 'dev-list');
    for (const i of blocked) list.append(gameRow(i, showWhere, game));
    group.append(list);
    box.append(group);
  }
  return box;
}

/**
 * One thing with its checkbox (none for what Heiward only points to): what it is, what removing it means as a block of its own,
 * where it is on a line of its own, and its size. On <game>'s own page, it doesn't say again when the game was last played (the
 * page's chips do) or the game's folder (the page's head does).
 */
function gameRow(i, showWhere, game) {
  const on = gameTicks.has(i.id) && !i.blocked && !i.info;
  const row = el(i.info ? 'div' : 'label', 'dev-item game-item' + (i.info ? ' info' : '') + (i.blocked ? ' blocked' : '') + (on ? ' on' : ''));
  if (!i.info) {
    const box = el('input');
    box.type = 'checkbox';
    box.checked = on;
    box.disabled = !!i.blocked || gameBusy;
    box.addEventListener('change', () => { if (box.checked) gameTicks.add(i.id); else gameTicks.delete(i.id); renderGames(); });
    row.append(box);
  }
  const main = el('div', 'dev-item-main');
  const name = el('div', 'dev-item-name');
  name.append(el('span', null, i.name));
  if (i.blocked) name.append(el('span', 'tag', i.blocked));
  else if (i.suggested) name.append(el('span', 'tag suggested', 'Suggested'));
  else if (i.kind === 'shader' && i.game || i.kind === 'gpu-shader') name.append(el('span', 'tag', 'First launch may stutter'));
  main.append(name);
  if (!(i.kind === 'idle' && game && game.lastPlayedUtc)) main.append(el('div', 'muted small', i.detail + '.'));
  main.append(el('div', 'small game-removing', (i.info ? '' : 'Removing it: ') + i.removing));
  const auto = state.auto.gameItems && state.auto.gameItems[i.id];
  if (auto && (auto.dueUtc || auto.held)) main.append(autoLine(auto, 'm:' + i.id, 'Goes to the Recycle Bin automatically ' + dueText(auto.dueUtc, 'games') + '.'));
  const itsFolder = !!game && (i.location || '').toLowerCase() === game.folder.toLowerCase();
  if (showWhere !== false && i.kind !== 'twice' && !itsFolder) {
    const where = el('div', 'folder muted small', i.location);
    where.title = i.location;
    main.append(where);
  }
  const places = i.paths || [];
  if (places.length) row.addEventListener('contextmenu', (e) => openPathMenu(e, { name: i.name, path: places[0], folder: i.kind !== 'dump', more: places.length - 1 }));
  row.append(main);
  const side = el('div', 'dev-item-side');
  side.append(el('div', 'dev-size', bytes(i.bytes)));
  // Not played in months: its own line says when, once.
  if (i.lastUsedUtc && i.kind !== 'idle') side.append(el('div', 'muted small', lastUsed(i.lastUsedUtc)));
  row.append(side);
  return row;
}

function gameCategoryPage(c) {
  const picked = c.items.filter((i) => gameTicks.has(i.id) && !i.blocked && !i.info);
  const chips = [el('span', 'chip', bytes(gameSize(c.items))), el('span', 'chip quiet', count(c.items.length, 'item', 'items'))];
  if (picked.length) chips.push(el('span', 'chip good', bytes(gameSize(picked)) + ' selected'));
  return [devHeader(bigGameIcon(GAME_META[c.key].icon), c.title, c.explain, chips), gameSection(c.key, c.items)];
}

function bigGameIcon(name) {
  const box = el('span', 'cat-icon big hero');
  box.append(icon(name));
  return box;
}

/** A drive: the games on it, and what games left on it, kind by kind. */
function gameDrivePage(d) {
  const gamesBytes = d.games.reduce((a, g) => a + g.bytes, 0);
  const glyph = el('span', 'cat-icon big hero');
  glyph.append(driveIcon('fixed'));
  const card = (state.drives || []).find((x) => x.root.toUpperCase() === d.root);
  const chips = [el('span', 'chip', count(d.games.length, 'game', 'games') + ' · ' + bytes(gamesBytes))];
  if (d.items.length) chips.push(el('span', 'chip', bytes(gameSize(d.items)) + ' left behind'));
  if (card) chips.push(el('span', 'chip quiet', bytes(card.freeBytes) + ' free of ' + bytes(card.totalBytes)));
  const out = [devHeader(glyph, (card && card.name) || d.root, 'The games on this drive, and what games and their launchers left on it. ' + GAMES_SAFE, chips)];
  if (d.games.length) {
    const box = el('section', 'dev-section');
    const head = el('div', 'dev-section-head');
    const glyphBox = el('span', 'cat-icon');
    glyphBox.append(icon('pad'));
    head.append(glyphBox);
    const title = el('div', 'dev-section-title');
    title.append(el('span', null, 'Games on it'), el('span', 'muted', ' · ' + bytes(gamesBytes)));
    head.append(title);
    box.append(head, el('p', 'muted small', 'To move a game to another drive, use its launcher: each game\'s page says how.'));
    const list = el('div', 'dev-list');
    for (const g of d.games) list.append(gameInstallRow(g));
    box.append(list);
    out.push(box);
  }
  for (const c of gameReport.categories) {
    const here = d.items.filter((i) => c.items.includes(i));
    if (here.length) out.push(gameSection(c.key, here));
  }
  return out;
}

/** One game: where it is, how big, when last played, how to move it, and everything Heiward found of it. */
function gamePage(game) {
  const chips = [el('span', 'chip', bytes(game.bytes)), el('span', 'chip quiet', launcherName(game.launcher))];
  if (game.lastPlayedUtc) chips.push(el('span', 'chip quiet', playedText(game.lastPlayedUtc)));
  const intro = el('div');
  const where = el('div', 'folder muted small', game.folder);
  where.title = game.folder;
  where.addEventListener('contextmenu', (e) => openPathMenu(e, { name: game.name, path: game.folder, folder: true }));
  intro.append(where, el('div', 'dev-intro', game.advice + ' Heiward never touches the game\'s own files or its saves.'));
  // Its cover beside the title, when its launcher keeps one; else the pad glyph.
  let glyph;
  if (game.cover) glyph = gameArt(game, '', 'hero');
  else {
    glyph = el('span', 'cat-icon big hero');
    glyph.append(icon('pad'));
  }
  // Uninstall, under its name beside its cover; what its last press did, beside it.
  const actions = el('div', 'actions');
  actions.append(gameUninstallButton(game));
  if (gameUninstallAnswer && gameUninstallAnswer[0] === game.id)
    actions.append(el('div', 'result small game-uninstall-answer ' + (gameUninstallAnswer[1] ? 'ok' : 'bad'), gameUninstallAnswer[2]));
  const out = [devHeader(glyph, game.name, intro, chips, actions)];
  if (game.warning) out.push(gameWarningSection(game.warning));
  const mine = gameItems().filter((i) => i.game === game.id || (i.kind === 'twice' && (i.paths || []).some((p) => p.toLowerCase() === game.folder.toLowerCase())));
  for (const c of gameReport.categories) {
    const here = mine.filter((i) => c.items.includes(i));
    if (here.length) out.push(gameSection(c.key, here, undefined, game));
  }
  if (!mine.length) out.push(el('p', 'muted small', 'Nothing else of it to look at: no shader cache, crash dumps or second copy found.'));
  return out;
}

/** The line under a game's tile when its warning has a requirement not met, or an update advised; null otherwise. */
function gameTileWarning(w) {
  const lines = (w && w.lines) || [];
  if (lines.some((l) => l.state === 'unmet')) return 'Fails its security check';
  if (lines.some((l) => l.state === 'advised')) return 'TPM update advised';
  return null;
}

/**
 * A game's warning (GameWarning), first on its page: for a Call of Duty title, each security requirement this PC doesn't meet,
 * or that Heiward couldn't read, with what to do or how to look. Heiward only reads them: nothing here changes the PC.
 */
function gameWarningSection(w) {
  const box = el('section', 'dev-section game-warning');
  const head = el('div', 'dev-section-head');
  const glyph = el('span', 'cat-icon');
  glyph.append(icon('alert'));
  head.append(glyph);
  const title = el('div', 'dev-section-title');
  title.append(el('span', null, w.title));
  head.append(title);
  box.append(head, el('p', 'muted small', w.intro));
  const list = el('div', 'dev-list');
  for (const line of w.lines) {
    const tag = WARNING_TAGS[line.state] || WARNING_TAGS.unchecked;
    const row = el('div', 'dev-item game-item info');
    const main = el('div', 'dev-item-main');
    const name = el('div', 'dev-item-name');
    name.append(el('span', null, line.name), el('span', tag.cls, tag.text));
    main.append(name, el('div', 'muted small', line.detail + '.'), el('div', 'small game-removing', line.fix));
    row.append(main);
    list.append(row);
  }
  box.append(list, el('p', 'muted small', w.outro));
  return box;
}

/**
 * A game's Uninstall: its launcher's own uninstaller, which asks before it removes anything; Heiward itself deletes nothing.
 * Steam asks in its own window and an Xbox game opens Windows' Installed apps, so those open at once. An uninstaller Windows
 * lists for the game (GOG GALAXY, the EA app, Ubisoft Connect, Battle.net) opens only from Heiward's own dialog. With none (the
 * Epic Games Launcher, or no uninstaller found) the button is greyed, yet still reached by the pointer and the keyboard, so its
 * tooltip says where to uninstall it instead.
 */
function gameUninstallButton(game) {
  const btn = el('button', 'btn secondary', 'Uninstall');
  btn.id = 'game-uninstall';
  if (!game.uninstall) {
    btn.setAttribute('aria-disabled', 'true');
    btn.addEventListener('click', (e) => e.preventDefault()); // greyed: nothing happens
    const wrap = el('span', 'tip below start');
    const body = el('div', 'tip-body', game.uninstallNote || 'Uninstall it from ' + launcherName(game.launcher) + '.');
    body.id = 'game-uninstall-tip';
    body.setAttribute('role', 'tooltip');
    btn.setAttribute('aria-describedby', body.id);
    wrap.append(btn, body);
    return wrap;
  }
  btn.title = game.uninstall === 'settings' ? 'Opens Windows\' Installed apps, to uninstall it there'
    : game.uninstall === 'steam' ? 'Steam asks whether to uninstall it' : 'Opens its uninstaller, once you say so here';
  btn.disabled = gameOpening === game.id;
  btn.addEventListener('click', () => (game.uninstall === 'entry' ? openUninstallDialog(game) : uninstallGame(game)));
  return btn;
}

/**
 * Heiward's own dialog before a game's uninstaller opens: the game, its size, launcher and folder, and that its uninstaller asks
 * before it removes anything. Cancel has the focus, and Esc or a click beside the dialog is Cancel too: only "Uninstall <game>"
 * asks for it. The page under it is held (inert) until it closes.
 */
function openUninstallDialog(game) {
  closeUninstallDialog();
  const box = el('div', 'modal');
  box.id = 'uninstall-dialog';
  box.setAttribute('role', 'dialog');
  box.setAttribute('aria-modal', 'true');
  box.setAttribute('aria-labelledby', 'uninstall-title');
  box.setAttribute('aria-describedby', 'uninstall-what');
  const card = el('div', 'tour-card');
  const title = el('h2', null, 'Uninstall ' + game.name + '?');
  title.id = 'uninstall-title';
  const what = el('p', null, launcherSubject(game.launcher) + ' opens its own uninstaller, which asks before it removes anything.');
  what.id = 'uninstall-what';
  const facts = el('dl', 'modal-facts');
  for (const [k, v] of [['Game', game.name], ['Size', bytes(game.bytes)], ['Launcher', launcherName(game.launcher)], ['Folder', game.folder]])
    facts.append(el('dt', null, k), el('dd', null, v));
  const safe = el('p', 'muted small', 'Heiward itself deletes nothing: the uninstaller does, once you say so there. The next games check shows whether the game is gone.');
  const buttons = el('div', 'tour-buttons');
  const cancel = el('button', 'btn secondary', 'Cancel');
  cancel.addEventListener('click', closeUninstallDialog);
  const go = el('button', 'btn', 'Uninstall ' + game.name);
  go.addEventListener('click', () => { closeUninstallDialog(); uninstallGame(game); });
  buttons.append(cancel, go);
  card.append(title, what, facts, safe, buttons);
  box.append(card);
  box.addEventListener('click', (e) => { if (e.target === box) closeUninstallDialog(); });
  const keydown = (e) => { if (e.key === 'Escape') { e.preventDefault(); closeUninstallDialog(); } };
  document.addEventListener('keydown', keydown);
  const back = document.activeElement;
  const held = [...document.body.children].filter((c) => !c.inert);
  for (const c of held) c.inert = true;
  document.body.append(box);
  uninstallDialog = { box, keydown, held, back };
  cancel.focus();
}

function closeUninstallDialog() {
  if (!uninstallDialog) return;
  const { box, keydown, held, back } = uninstallDialog;
  uninstallDialog = null;
  document.removeEventListener('keydown', keydown);
  for (const c of held) c.inert = false;
  box.remove();
  // Back to the Uninstall button: the page may have been drawn again meanwhile.
  const btn = $('game-uninstall') || back;
  if (btn && btn.focus) btn.focus();
}

/** Asks Heiward to open the game's uninstaller: the page sends only the game's id, and says what happened, never that it's gone. */
async function uninstallGame(game) {
  if (gameOpening) return;
  gameOpening = game.id;
  gameUninstallAnswer = null;
  renderGamesContent();
  try {
    const r = await post('/api/games/' + encodeURIComponent(game.id) + '/uninstall');
    gameUninstallAnswer = [game.id, true, r.message];
  } catch (e) {
    gameUninstallAnswer = [game.id, false, e.message];
  }
  gameOpening = null;
  renderGamesContent();
}

/** Appears once something is checked, on any page: the one place to remove from. */
function gameSelectionBar() {
  const picked = gamePicked();
  const bar = el('div', 'sel-bar' + (picked.length || gameBusy ? ' show' : ''));
  if (!picked.length && !gameBusy) return bar;
  const text = el('div', 'sel-text');
  text.append(el('div', 'sel-count', gameBusy ? 'Moving to the Recycle Bin…' : count(picked.length, 'item', 'items') + ' selected · ' + bytes(gameSize(picked))));
  const status = el('div', 'muted small');
  status.id = 'games-status';
  const kinds = [...new Set(picked.map((i) => (GAME_META[gameCategoryOf(i)] || {}).short).filter(Boolean))];
  status.textContent = gameBusy ? gameProgress : kinds.join(', ');
  text.append(status);
  bar.append(text);
  const clear = el('button', 'btn secondary', 'Clear');
  clear.disabled = gameBusy;
  clear.addEventListener('click', () => { for (const i of picked) gameTicks.delete(i.id); renderGames(); });
  const go = el('button', 'btn', gameBusy ? 'Moving…' : 'Move ' + bytes(gameSize(picked)) + ' to the Recycle Bin');
  go.disabled = gameBusy;
  go.addEventListener('click', () => removeGames(picked));
  bar.append(clear, go);
  return bar;
}

async function removeGames(picked) {
  const lines = ['Move ' + count(picked.length, 'item', 'items') + ' (' + bytes(gameSize(picked)) + ') to the Recycle Bin?',
    'You can restore them from there until it\'s emptied. Installed games\' files and saved games are never touched.'];
  const stutter = picked.filter((i) => (i.kind === 'shader' && i.game) || i.kind === 'gpu-shader').length;
  if (stutter) lines.push(count(stutter, 'shader cache is', 'shader caches are') + ' of games you have: they rebuild, but the first launch of those games may stutter for a while.');
  if (picked.some((i) => i.kind === 'paused')) lines.push('A paused download starts again from the beginning.');
  if (!(await askDialog(lines.slice(1).join('\n\n'), { title: lines[0], ok: 'Move to the Recycle Bin' }))) return;
  gameBusy = true;
  gameResult = null;
  renderGames();
  let freed = 0;
  const failed = [];
  for (const [n, i] of picked.entries()) {
    gameProgress = i.name + ' (' + (n + 1) + ' of ' + picked.length + ')';
    const status = $('games-status');
    if (status) status.textContent = gameProgress;
    try {
      const r = await post('/api/games/items/' + encodeURIComponent(i.id) + '/remove');
      freed += r.freedBytes;
      if (r.error) failed.push(i.name + ' (' + r.error + ')');
      else if (r.leftInUse) failed.push(i.name + ': ' + count(r.leftInUse, 'part', 'parts') + ' left' + (r.heldBy ? ' (' + r.heldBy + ')' : ''));
      gameTicks.delete(i.id);
    } catch (e) {
      failed.push(i.name + ' (' + e.message + ')');
    }
  }
  gameBusy = false;
  gameProgress = '';
  gameResult = [!failed.length, 'Moved ' + bytes(freed) + ' to the Recycle Bin.' + (failed.length ? ' Not moved:' : ''), failed];
  await loadGameReport();
  renderGames();
  refresh(true);
}

/**
 * The running scan reads this drive (or folder): its card waits for the scan's end. Until the scan says which
 * it reads, every drive but those scanned only when asked.
 */
const normRoot = (p) => p.toLowerCase().replace(/\\+$/, '');

/** The same folder, or one inside the other: a card's drive or folder, and what a scan reads on it. */
function overlaps(a, b) {
  a = normRoot(a);
  b = normRoot(b);
  return a === b || a.startsWith(b + '\\') || b.startsWith(a + '\\');
}

function scanReads(d) {
  if (!state.scan.running) return false;
  // A scan still starting has no status yet; the server says what it will read.
  const roots = (state.scan.status && state.scan.status.roots) || state.scan.roots;
  if (!roots) return !d.onRequest;
  return roots.some((r) => overlaps(d.root, r));
}

/**
 * How far the scan has got on this card's drive: [what it's doing, fraction done], the fraction null
 * while there's nothing to count (the bar then sweeps). A scan finds the files on every drive at once,
 * checks each drive's new and changed files at that drive's own pace, then compares them all together.
 */
function driveProgress(d, st) {
  if (!st) return ['Starting…', null];
  if (st.phase === 'listing') {
    const listed = new Set((st.listed || []).map(normRoot));
    const roots = (st.roots || []).filter((r) => overlaps(d.root, r));
    return roots.length && roots.every((r) => listed.has(normRoot(r))) ? ['Files found · waiting for the other drives', 0] : ['Finding photos and videos…', null];
  }
  if (st.phase === 'checking') {
    if (!st.drives) return ['Getting ready to check the files…', null];
    const mine = st.drives.filter((x) => overlaps(d.root, x.root));
    const done = mine.reduce((n, x) => n + x.done, 0), total = mine.reduce((n, x) => n + x.total, 0);
    const othersBusy = st.drives.some((x) => !mine.includes(x) && x.done < x.total);
    const waiting = othersBusy ? ' · waiting for the other drives' : st.stage && !/^checking files$/i.test(st.stage) ? ' · ' + st.stage : '';
    if (!total) return ['No photos or videos to check' + waiting, 1];
    // Folders on one drive share its count: their cards say whose it is.
    const shared = mine.length === 1 && state.drives.filter((c) => c.scanned && overlaps(c.root, mine[0].root)).length > 1;
    const where = shared ? ' on ' + mine[0].root : '';
    if (done < total) return ['Checking files' + where + ' · ' + done.toLocaleString() + ' of ' + total.toLocaleString(), done / total];
    return ['Checked ' + count(total, 'file', 'files') + where + waiting, 1];
  }
  // Comparing and the report are every drive's together: the status at the top shows how far, not each card.
  const several = state.drives.filter((c) => c.scanned && scanReads(c)).length > 1;
  return ['Files checked · ' + (several ? 'being compared with the other drives' : 'looking for copies among them'), 'done'];
}

/** A scan's three steps, as the status at the top of the page names them (renderScanStatus). */
const SCAN_STEPS = [
  { phases: ['listing'], label: 'Find photos and videos' },
  { phases: ['checking'], label: 'Check new and changed files' },
  { phases: ['comparing', 'finishing'], label: 'Compare and make the report' },
];

/** The whole scan's step now (0 to 2), what it's doing in words, and how far (0 to 1, or null while it can't count). */
function scanProgress(st) {
  if (!st) return { step: 0, text: 'Starting the scan…', fraction: null };
  const step = Math.max(0, SCAN_STEPS.findIndex((x) => x.phases.includes(st.phase)));
  if (st.phase === 'listing') {
    const roots = st.roots || [];
    const listed = new Set((st.listed || []).map(normRoot));
    const done = roots.filter((r) => listed.has(normRoot(r))).length;
    return { step, text: roots.length > 1 ? 'Finding photos and videos · ' + done + ' of ' + roots.length + ' places done' : 'Finding photos and videos…', fraction: null };
  }
  if (st.phase === 'checking') {
    const drives = st.drives || [];
    const done = drives.reduce((n, x) => n + x.done, 0), total = drives.reduce((n, x) => n + x.total, 0);
    if (!total) return { step, text: 'Getting ready to check the files…', fraction: null };
    return { step, text: 'Checking files · ' + done.toLocaleString() + ' of ' + total.toLocaleString(), fraction: done / total };
  }
  if (st.phase === 'comparing') {
    const what = st.stage ? st.stage[0].toUpperCase() + st.stage.slice(1) : 'Comparing the drives together';
    return { step, text: what, fraction: st.max > 0 ? st.position / st.max : null };
  }
  // Making the report, then the checks that follow a scan: the stage says which, and the report how many of the sets' files are sorted.
  const what = st.stage && !/^finishing$/i.test(st.stage) ? st.stage : 'Making the report';
  if (!(st.max > 0)) return { step, text: what, fraction: null };
  return { step, text: what + ' · ' + st.position.toLocaleString() + ' of ' + count(st.max, 'file', 'files'), fraction: st.position / st.max };
}

/**
 * While a scan runs, at the top of the page: that it's scanning, since when and at what pace; what it's doing now, in
 * words; and one bar in three parts, a part a step, each named under it: done, under way (filling, or sweeping while it
 * can't count), or still to come. Updated in place each poll, so the bar glides.
 */
function renderScanStatus(s) {
  const box = $('scan-status');
  const running = s.scan.running;
  box.classList.toggle('hidden', !running);
  if (!running) return;
  const st = s.scan.status;
  if (!box.firstChild) {
    const head = el('div', 'ss-head');
    const who = el('div', 'ss-who');
    who.append(el('span', 'ss-dot'), el('strong', 'ss-title', 'Scanning'), el('span', 'ss-when muted small'));
    head.append(who, el('span', 'ss-pct'));
    const steps = el('ol', 'ss-steps');
    SCAN_STEPS.forEach((x, i) => {
      const li = el('li', 'ss-step');
      const bar = el('div', 'dp-bar');
      bar.append(el('div', 'dp-fill'));
      const label = el('div', 'ss-label small');
      label.append(el('span', 'ss-num', String(i + 1)), el('span', null, x.label));
      li.append(bar, label);
      steps.append(li);
    });
    box.append(head, el('div', 'ss-text'), steps);
  }
  const p = scanProgress(s.scan.starting ? null : st);
  const when = box.querySelector('.ss-when');
  setText(when, st ? 'started ' + ago(st.startedUtc) + ' · ' + (st.fullSpeed ? 'at full speed' : 'in the background') : '');
  setTitle(when, st ? (st.fullSpeed
    ? 'Full speed: every core but one, at normal priority.'
    : "In the background: Windows' efficiency mode, low priority, and a cap on how much of the processor it uses. Open this page and it speeds up, unless the Scanning setting keeps every scan in the background.") : '');
  const sweep = p.fraction === null;
  setText(box.querySelector('.ss-pct'), sweep ? '' : Math.floor(100 * Math.min(1, p.fraction)) + '%');
  setText(box.querySelector('.ss-text'), p.text);
  box.querySelectorAll('.ss-step').forEach((li, i) => {
    const now = i === p.step;
    li.classList.toggle('done', i < p.step);
    li.classList.toggle('now', now);
    setText(li.querySelector('.ss-num'), i < p.step ? '✓' : String(i + 1));
    setTitle(li, now && st ? PHASE_TIPS[st.phase] || '' : '');
    setAttr(li, 'aria-current', now ? 'step' : null);
    const bar = li.querySelector('.dp-bar');
    bar.classList.toggle('sweep', now && sweep);
    // To a tenth of a percent: a bar a few pixels wide doesn't move for less.
    setWidth(bar.querySelector('.dp-fill'), i < p.step ? '100%' : now && !sweep ? widthOf(p.fraction) : now ? '' : '0%');
  });
}

/** A bar's width for a fraction done, to a tenth of a percent. */
const widthOf = (fraction) => Math.round(1000 * Math.min(1, Math.max(0, fraction))) / 10 + '%';

const PHASE_TIPS = {
  listing: 'Step 1 of 3: finding the photos and videos. Where the drive\'s change journal says what changed, only those folders are listed again.',
  checking: 'Step 2 of 3: reading new and changed files, each drive at its own pace. Files checked before go by quickly.',
  comparing: 'Step 3 of 3: comparing the files of every drive together, so this bar is the same on each.',
  finishing: 'Step 3 of 3: making the report, with byte-for-byte checks of the copies.',
};

/** A card's progress: fills its box, or updates the one there in place so the bar glides. */
function fillDriveProgress(box, d, st) {
  const [text, fraction] = driveProgress(d, st);
  if (!box.firstChild) {
    const line = el('div', 'dp-line small');
    line.append(el('span', 'dp-text'), el('span', 'dp-pct'));
    const bar = el('div', 'dp-bar');
    bar.append(el('div', 'dp-fill'));
    box.append(line, bar);
  }
  const done = fraction === 'done';
  const sweep = fraction === null;
  setTitle(box, (st && PHASE_TIPS[st.phase]) || '');
  box.classList.toggle('checked', done);
  setText(box.querySelector('.dp-text'), text);
  box.querySelector('.dp-bar').classList.toggle('hidden', done);
  if (done) {
    setText(box.querySelector('.dp-pct'), '');
    return;
  }
  setText(box.querySelector('.dp-pct'), sweep || fraction === 0 ? '' : Math.floor(100 * Math.min(1, fraction)) + '%');
  box.querySelector('.dp-bar').classList.toggle('sweep', sweep);
  setWidth(box.querySelector('.dp-fill'), sweep ? '' : widthOf(fraction));
}

/** Every poll while a scan runs: the drive cards' progress, without rebuilding the cards. */
function renderDriveProgress(s) {
  for (const box of $('drives').querySelectorAll('.drive-progress')) {
    const d = s.drives.find((x) => x.root === box.dataset.root);
    if (d && s.scan.running) fillDriveProgress(box, d, s.scan.status);
  }
}

function driveCard(d) {
  const card = el('button', 'drive-card');
  card.disabled = !d.scanned;
  const top = el('div', 'drive-top');
  top.append(driveIcon(d.type));
  const id = el('div');
  id.style.minWidth = '0';
  id.style.flex = '1';
  id.append(el('div', 'drive-name', d.name));
  if (d.totalBytes > 0) {
    const used = d.totalBytes - d.freeBytes;
    const usage = el('div', 'usage');
    const fill = el('div', 'fill' + (d.freeBytes / d.totalBytes < 0.1 ? ' low' : ''));
    fill.style.width = (100 * used) / d.totalBytes + '%';
    usage.append(fill);
    id.append(usage, el('div', 'muted small', bytes(d.freeBytes) + ' free of ' + bytes(d.totalBytes)));
  } else {
    id.append(el('div', 'muted small', d.root));
  }
  top.append(id);
  card.append(top);

  const scan = el('div', 'drive-scan');
  if (d.scanned && scanReads(d)) {
    // Its details wait for the scan's end; meanwhile, how far the scan has got on it.
    const box = el('div', 'drive-progress');
    box.dataset.root = d.root;
    fillDriveProgress(box, d, state.scan.status);
    scan.append(box);
  } else if (d.scanned && d.scan && d.lastScanUtc) {
    // A scan has read it whole (a folder's scan on it doesn't count): what it found there.
    const line = el('div', 'scan-line small');
    line.append(icon('check'));
    line.append(el('span', null, count(d.scan.files, 'photo or video', 'photos and videos') + ' · last scan took ' + took(d.scan.listingSec + d.scan.analysisSec)));
    line.title = 'Last scan: listing folders ' + took(d.scan.listingSec) + ', checking new and changed files ' + took(d.scan.analysisSec) +
      '. Files already checked are skipped, so a rescan is much faster than the first scan.';
    scan.append(line);
    const chips = el('div', 'chips');
    const dup = d.duplicates;
    if (dup.copies) chips.append(el('span', 'chip accent', count(dup.copies, 'set of copies', 'sets of copies')));
    if (dup.reclaim) chips.append(el('span', 'chip good', bytes(dup.reclaim) + ' to free'));
    if (dup.lookalikes) chips.append(el('span', 'chip quiet', count(dup.lookalikes, 'look-alike set', 'look-alike sets')));
    if (!dup.copies && !dup.lookalikes) chips.append(el('span', 'chip good', 'No duplicates'));
    if (d.onRequest) chips.append(el('span', 'chip quiet', 'Scanned when you ask'));
    scan.append(chips);
  } else if (d.scanned) {
    scan.append(el('div', 'muted small', d.onRequest ? 'Scanned when you ask: open it to scan it.' : 'Details appear after the next scan.'));
  } else {
    scan.append(el('div', 'muted small', d.type === 'removable'
      ? 'Not scanned. USB drives come and go: add it under "folders" in the settings to include it.'
      : 'Not scanned.'));
  }
  card.append(scan);
  card.addEventListener('click', () => go(d.root));
  // Right-click: scan the drive only when asked, or automatically again.
  if (d.scanned) card.addEventListener('contextmenu', (e) => openFolderMenu(e, { name: d.name, path: d.root, drive: d }));
  return card;
}

/**
 * History's controls. In Settings (withSwitch): keep one or not, and clear it. Above the list on the
 * home page: clear it, and a pointer to Settings while it's off.
 */
function historyBar(s, withSwitch) {
  const bar = el('div', 'history-bar');
  const keep = s.config.keepHistory;
  const text = el('div', 'auto-text');
  if (withSwitch) {
    bar.style.borderBottom = '0';
    bar.append(toggleSwitch(keep, 'Keep a history', settingsBusy, (on) => saveSettings({ keepHistory: on })));
    text.append(el('div', 'auto-title', 'Keep a history'),
      el('div', 'muted small', keep
        ? 'What you and automatic cleanup clean up or keep is listed under History on the home page, with file names.'
        : 'Off: nothing new is listed, and no file names are kept. Sets you kept still stay hidden.'));
  } else if (!keep) {
    const off = el('div', 'muted small', 'History is off: nothing new is listed. ');
    const link = el('button', 'link small', 'Settings');
    link.addEventListener('click', () => { location.hash = '#/settings'; });
    off.append(link);
    text.append(off);
  }
  bar.append(text);
  const clear = el('button', 'btn secondary', 'Clear history');
  clear.disabled = !s.done.length;
  clear.addEventListener('click', async () => {
    if (!(await askDialog('The list empties and the file names in it are forgotten. Nothing on disk changes: sets you kept stay hidden, and "freed so far" stays.',
      { title: 'Clear the history?', ok: 'Clear history', danger: true }))) return;
    try {
      await post('/api/history/clear');
      showNotice('History cleared.');
      refresh(true);
    } catch (e) { showError(e.message); }
  });
  bar.append(clear);
  return bar;
}

/** The history's first entries, the newest; Show all lists the rest. */
const HISTORY_FIRST = 25;
let historyAll = false;

function renderDone(s) {
  const box = $('done');
  if (!s.done.length) {
    box.replaceChildren(historyBar(s), el('p', 'muted small', s.config.keepHistory ? 'Nothing yet.' : 'Nothing listed.'));
    return;
  }
  const where = (folder) => {
    const w = el('span', 'where', nameOf(folder));
    w.title = folder;
    w.addEventListener('contextmenu', (e) => openPathMenu(e, { name: nameOf(folder), path: folder, folder: true }));
    return w;
  };
  const shown = historyAll ? s.done : s.done.slice(0, HISTORY_FIRST);
  const more = [];
  if (s.done.length > HISTORY_FIRST) {
    const b = el('button', 'link small more', historyAll ? 'Show the newest ' + HISTORY_FIRST : 'Show all ' + s.done.length);
    b.addEventListener('click', () => { historyAll = !historyAll; renderDone(s); });
    more.push(b);
  }
  box.replaceChildren(historyBar(s), ...shown.map((d) => {
    const row = el('div', 'done-row');
    // One line each: when, then what; the full time on hover.
    const at = new Date(d.atUtc);
    const when = el('span', 'muted small done-when', at.toLocaleString([], { day: 'numeric', month: 'short', hour: 'numeric', minute: '2-digit' }));
    when.title = at.toLocaleString();
    row.append(when);
    if (d.auto) row.append(el('span', 'tag auto', 'Automatic'));
    if (d.batch && d.action === 'kept') {
      // "Skip all" on a folder's look-alikes.
      row.append(el('span', null, 'Skipped ' + count(d.sets, 'look-alike set', 'look-alike sets') + (d.folder ? ' in' : '')));
      if (d.folder) row.append(where(d.folder));
      if (d.inReport) {
        const undo = el('button', 'link', 'review again');
        undo.addEventListener('click', async () => {
          try { await post('/api/history/reopen', { batch: d.batch }); refresh(true); } catch (e) { showError(e.message); }
        });
        row.append(undo);
      }
    } else if (d.batch && d.action === 'recycled') {
      // A folder's "Move to Recycle Bin", set by set.
      row.append(el('span', null, 'Moved ' + count(d.recycled, 'file', 'files') + ', ' + bytes(d.recycledBytes) + ', from ' + count(d.sets, 'set', 'sets') +
        ' to the Recycle Bin' + (d.folder ? ', in' : '')));
      if (d.folder) row.append(where(d.folder));
    } else if (d.action === 'branches-pruned') {
      row.append(el('span', null, 'Deleted ' + count(d.recycled - 1, 'merged branch', 'merged branches') + ' in ' + (d.label || 'a repository')));
    } else if (d.action === 'game-recycled') {
      row.append(el('span', null, 'Moved ' + (d.label || 'what a game left behind') + ', ' + bytes(d.recycledBytes) + ', to the Recycle Bin'));
    } else if (d.action === 'dev-cleaned') {
      row.append(el('span', null, 'Cleaned ' + (d.label || 'developer files') + ', freed ' + bytes(d.recycledBytes) + ' (deleted permanently)'));
    } else if (d.action === 'recycled') {
      row.append(el('span', null, 'Moved ' + d.recycled + ' file(s), ' + bytes(d.recycledBytes) + ', to the Recycle Bin' + (d.keepName ? ', kept ' + d.keepName : '')));
    } else {
      row.append(el('span', null, 'Kept all' + (d.keepName ? ' (' + d.keepName + ' and its look-alikes)' : '')));
      if (d.inReport) {
        const undo = el('button', 'link', 'review again');
        undo.addEventListener('click', async () => {
          try { await post('/api/groups/' + encodeURIComponent(d.key) + '/reopen'); refresh(true); } catch (e) { showError(e.message); }
        });
        row.append(undo);
      }
    }
    return row;
  }), ...more);
}

// ---------------------------------------------------------------- About: the Castellan card

/** A few of the manor's staff, a line each, for the Castellan card. */
const MANOR_STAFF = [
  ['Porter', 'what\'s new on this PC, and who signed it.'],
  ['Clerk', 'your screenshots and scans, made searchable.'],
  ['Warrener', 'a name and a home for what piles up in Downloads.'],
  ['Lamplighter', 'rolls a graphics driver back when a new one leaves the screen dark.'],
  ['Miller', 'big videos and photos, made small.'],
];

/** Castellan's launch offer, 25% off for anyone who subscribes by this day (its pricing page): after it, the card leaves it out. */
const CASTELLAN_OFFER_ENDS = new Date(2026, 11, 11, 23, 59, 59);

/**
 * Without Manor, in About: what Castellan (Manor, sold) adds, in a few lines, with its prices and a link to its site.
 * It was last on the home page until the owner moved it here (2026-11-09). It's text in the page: nothing is fetched
 * or sent for it. With Manor installed, card is null and there's nothing here: the title bar's "Back to <manor>" says
 * where Heiward works.
 */
function renderManorCard(card) {
  $('manor-card-section').classList.toggle('hidden', !card);
  if (!card) { $('manor-card').replaceChildren(); return; }
  const box = el('div', 'auto-card manor-card');
  box.append(el('p', 'manor-card-lead',
    'Heiward is one of a household staff that look after this PC, each at its own job, all on this PC. Castellan is the house they share.'));
  const staff = el('ul', 'manor-staff');
  for (const [name, does] of MANOR_STAFF) {
    const li = el('li');
    li.append(el('strong', null, name), ': ' + does);
    staff.append(li);
  }
  box.append(staff);
  // The Household plan's prices, as castellan-software.com/pricing gives them; the launch offer until it ends.
  box.append(el('p', null, 'Try all the staff free for 7 days, with no card. After that, the Household plan is $4 a month, or $36 a year (3 months free).' +
    (Date.now() <= CASTELLAN_OFFER_ENDS.getTime() ? ' Until December 11, 2026, it\'s 25% off: $3 a month, or $27 a year.' : '') +
    ' Stop paying and keep what you have: it all keeps working, just without new versions.'));
  box.append(el('p', 'muted small', 'Heiward stays free, and works the same without it.'));
  const actions = el('div', 'manor-card-actions');
  const see = outLink('See Castellan', card.url);
  see.className = 'btn';
  actions.append(see);
  box.append(actions);
  $('manor-card').replaceChildren(box);
}

// ---------------------------------------------------------------- folder sizes

// Each folder's size on disk, beside it in the tree, in the Folders table and on its own page. This PC measures the folders
// the page shows, in the background and never while a request waits, and keeps the sizes in memory for a while: nothing is
// written to disk. Until a size comes the page shows a placeholder, and it asks again while some are still being measured.
// A drive shows its used space, Windows' own figure, until it's opened.
const SIZE_NOTE = 'Size on disk, as File Explorer counts it: a file kept only online in OneDrive counts as next to nothing until it\'s downloaded. ' +
  'Links to other folders aren\'t followed, so nothing is counted twice.';
/** A folder the last scan counted no photos or videos in, with some on disk (or perhaps some: the server's MediaCheck). */
const UNSCANNED_NOTE = 'No scan has counted what\'s in here yet. Scanning it counts its photos and videos and finds their duplicates.';
const SIZES_AGAIN = 1500;
let sizesTimer = null;
let sizesBusy = false;
let sizesAgain = false;

/** A folder's size as the page shows it ({ bytes, files, unreadable, denied, link } from /api/sizes): its text and tooltip. */
function sizeText(s) {
  if (!s || s.bytes === null || s.bytes === undefined) return ['…', 'Measuring the size on disk…'];
  if (s.link) return ['link', 'A link to another folder: not followed, so what it points to is counted once, where it is.'];
  if (s.denied) return ['–', 'Windows didn\'t let Heiward read this folder, so its size isn\'t known.'];
  let title = bytes(s.bytes) + ' on disk, ' + count(s.files, 'file', 'files') + '. ' + SIZE_NOTE;
  if (s.unreadable) title += ' Windows didn\'t let Heiward read ' + count(s.unreadable, 'folder', 'folders') + ' in it: ' + (s.unreadable === 1 ? 'it isn\'t' : 'they aren\'t') + ' counted.';
  return [bytes(s.bytes), title];
}

/** Several folders' sizes added up (a folded row of exempt folders); null until each is known. */
function sumSizes(paths) {
  const sum = { bytes: 0, files: 0, unreadable: 0 };
  for (const p of paths) {
    const s = folderSizes.get(key(p));
    if (!s || s.bytes === null || s.bytes === undefined) return null;
    if (s.link) continue;
    if (s.denied) { sum.unreadable++; continue; }
    sum.bytes += s.bytes;
    sum.files += s.files;
    sum.unreadable += s.unreadable;
  }
  return sum;
}

/** A drive's used space, as Windows counts it: what the tree shows for a drive. */
function driveUsed(d) {
  const used = Math.max(0, d.totalBytes - d.freeBytes);
  return [bytes(used), bytes(used) + ' used of ' + bytes(d.totalBytes) + ', ' + bytes(d.freeBytes) + ' free (Windows\' figures for the whole drive).'];
}

/** A size the page fills in once it comes: one folder's, or several added up. `prefix` goes before it ("Size on disk: "). */
function sizeNode(tag, cls, paths, prefix) {
  const node = el(tag, cls);
  node.dataset.size = JSON.stringify(paths);
  if (prefix) node.dataset.sizePrefix = prefix;
  fillSize(node);
  return node;
}

function fillSize(node) {
  const paths = JSON.parse(node.dataset.size);
  const s = paths.length === 1 ? folderSizes.get(key(paths[0])) : sumSizes(paths);
  const [text, title] = sizeText(s);
  setText(node, (node.dataset.sizePrefix || '') + text);
  setTitle(node, title);
  node.classList.toggle('measuring', !s || s.bytes === null || s.bytes === undefined);
}

/** The folders to ask about: the one shown, then the tree's open ones, the deepest first (quickest, and reused above). */
function sizesWanted() {
  const paths = [];
  const seen = new Set();
  const add = (p) => { if (p && !seen.has(key(p))) { seen.add(key(p)); paths.push(p); } };
  if (route.view === 'folder' && route.path) add(route.path);
  [...$('tree').querySelectorAll('[data-size-ask]')].map((r) => r.dataset.sizeAsk)
    .sort((a, b) => b.split(SEP).length - a.split(SEP).length).forEach(add);
  return paths.slice(0, 32);
}

/** Asks for the sizes the page shows, shortly: after a render, a folder opened, or while some are still being measured. */
function askSizesSoon(ms) {
  clearTimeout(sizesTimer);
  sizesTimer = setTimeout(askSizes, ms === undefined ? 100 : ms);
}

async function askSizes() {
  if (route.view !== 'folder' || document.visibilityState === 'hidden') return; // showing it again renders, and asks
  if (sizesBusy) { sizesAgain = true; return; }
  const paths = sizesWanted();
  if (!paths.length) return;
  sizesBusy = true;
  let pending = false;
  try {
    const res = await fetch('/api/sizes?' + paths.map((p) => 'path=' + encodeURIComponent(p)).join('&'));
    if (res.ok) {
      const data = await res.json();
      for (const f of data.folders) {
        if (f.own) folderSizes.set(key(f.path), f.own);
        for (const c of f.children) folderSizes.set(key(c.path), c);
      }
      pending = data.pending;
      for (const node of document.querySelectorAll('[data-size]')) fillSize(node);
    }
  } catch { /* the page's server is down: the next render asks again */ }
  sizesBusy = false;
  if (sizesAgain) { sizesAgain = false; askSizesSoon(0); }
  else if (pending) askSizesSoon(SIZES_AGAIN);
}

/** How the drive's scans run, for its tag's tooltip: the scan window, and how to change it. */
function scanModeTitle(d) {
  const s = state.schedule;
  const it = d.type === 'folder' ? 'this folder' : 'this drive';
  if (d.scans === 'auto') {
    // Until a new install's first scan has run, the scheduled scans skip themselves: none is next.
    const next = state.agent.firstScanWaits ? ' Its first scan waits for you: no drive is scanned on a schedule until it has run.'
      : s.nextUtc ? ' Next scheduled scan: ' + scanTime(s.nextUtc) + '.' : s.next ? ' Next scheduled scan: ' + s.next + '.'
      : scanDueIn(s) ? ' Next scan ' + scanDueIn(s) + '.' : '';
    return 'Auto: scheduled scans read ' + it + '. Heiward ' + s.text + '.' + next +
      ' Right-click the ' + (d.type === 'folder' ? 'folder' : 'drive') + ' to scan it only when you ask.';
  }
  if (d.manualWhy === 'drive') {
    return 'Manual: ' + it + ' is scanned only when you ask, from its page or its right-click menu. ' +
      (s.everyMinutes ? 'Scheduled scans, Scan now and the developer check leave it alone. Right-click the drive to scan it automatically again.'
        : 'Scan now and the developer check leave it alone. Right-click the drive to scan it now, or to include it in Scan now again.');
  }
  return 'Manual: ' + (d.manualWhy === 'devBuild' ? 'a development build has no scheduled scans: Heiward scans only when you press Scan now.'
    : 'Heiward scans only when you press Scan now, so no drive is scanned on a schedule.') +
    ' Right-click the drive to scan now, or to leave it out of Scan now.';
}

// ---------------------------------------------------------------- folder tree

// At most this many listings on their way at once; the rest wait their turn, in the order asked. Heiward lists one at a
// time on a disk that seeks anyway (DiskListingGate), and the browser has six connections to it: the thumbnails and the
// page's own state need some.
const LISTINGS_AT_ONCE = 3;
let listingsOut = 0;
const listingsWaiting = [];

/**
 * A folder's listing (/api/tree). It's kept from the moment it's asked, as the promise of its answer, so the tree, the
 * folders above the one shown and that folder's own page share one request, however many ask while it's on its way.
 */
function listing(path, all) {
  const k = key(path) + (all ? '|all' : '');
  if (listings.has(k)) return listings.get(k);
  const url = '/api/tree?path=' + encodeURIComponent(path) + (all ? '&all=true' : '');
  const asked = new Promise((resolve, reject) => {
    const start = () => {
      listingsOut++;
      fetch(url).then((res) => (res.ok ? res.json() : null)).then(resolve, reject).finally(() => {
        listingsOut--;
        const next = listingsWaiting.shift();
        if (next) next();
      });
    };
    if (listingsOut < LISTINGS_AT_ONCE) start();
    else listingsWaiting.push(start);
  });
  // No answer (Heiward has stopped): asked again next time, unless the listings were cleared and asked anew meanwhile.
  asked.catch(() => { if (listings.get(k) === asked) listings.delete(k); });
  listings.set(k, asked);
  return asked;
}

/** Whether the folder shows in the tree: each folder above it, up to its drive, is open. */
function shownInTree(path) {
  const d = cardFor(path);
  if (!d || !d.scanned) return false;
  for (let p = parentOf(path); p; p = parentOf(p)) if (!expanded.has(key(p))) return false;
  return true;
}

/**
 * Opens every folder from the drive down to the one shown, and asks for every listing the tree and the page will draw at
 * once: the folder shown first, then each open folder the tree shows. They come back side by side (LISTINGS_AT_ONCE at a
 * time), rather than each only once the tree has drawn the one above it.
 */
function revealInTree(path) {
  const d = cardFor(path);
  if (!d) return;
  for (let p = parentOf(path); p; p = parentOf(p)) expanded.set(key(p), p);
  listing(path, showAll.has(key(path)));
  for (const [k, p] of expanded) if (shownInTree(p)) listing(p, showAll.has(k));
}

async function renderTree() {
  const tree = $('tree');
  const frag = document.createDocumentFragment();
  const pc = el('button', 'tree-row');
  pc.style.paddingLeft = '6px';
  pc.append(el('span', 'twisty'), pcIcon('glyph'), el('span', 'label', 'This PC'));
  pc.addEventListener('click', () => go(null));
  frag.append(pc);
  const list = el('ul');
  list.setAttribute('role', 'group');
  list.append(...await treeItems(state.drives.filter((x) => x.scanned).map((d) => ({
    name: d.name, path: d.root, exempt: null, files: d.scan ? d.scan.files : 0,
    duplicates: d.duplicates, expandable: true, drive: d,
  })), 1));
  frag.append(list);
  tree.replaceChildren(frag);
  const sel = tree.querySelector('.tree-row.selected');
  if (sel) sel.scrollIntoView({ block: 'nearest' });
  askSizesSoon();
}

/** The rows of folders side by side in the tree, in their order: each open one's listing is asked at the same time as the others'. */
function treeItems(nodes, depth) {
  return Promise.all(nodes.map((n) => treeItem(n, depth)));
}

async function treeItem(node, depth) {
  const li = el('li');
  li.setAttribute('role', 'none');
  // A drive with nothing found yet isn't dimmed: it's scanned like any other (its tag says when).
  // Nor is a folder whose photos and videos no scan has counted yet.
  const row = el('button', 'tree-row' + (node.exempt ? ' exempt' : '') + (!node.drive && !node.exempt && !node.files && !node.unscanned ? ' empty' : ''));
  row.setAttribute('role', 'treeitem');
  row.dataset.path = node.path;
  row.style.paddingLeft = (6 + depth * 14) + 'px';
  const open = expanded.has(key(node.path));
  if (node.expandable) row.setAttribute('aria-expanded', String(open));
  if (route.view === 'folder' && sameFolder(route.path, node.path)) {
    row.classList.add('selected');
    row.setAttribute('aria-selected', 'true');
  }
  const twisty = el('span', 'twisty');
  if (node.expandable) twisty.append(icon('chevron'));
  row.append(twisty);
  row.append(node.drive ? driveIcon(node.drive.type, 'glyph') : folderIcon(!!node.exempt, 'glyph'));
  row.append(el('span', 'label', node.name));
  if (node.drive) {
    // Auto: scheduled scans read it; Manual: only a scan someone starts does (its own setting, or no scheduled scans at all).
    const auto = node.drive.scans === 'auto';
    const tag = el('span', 'count scan-mode' + (auto ? ' auto' : ''), auto ? 'Auto' : 'Manual');
    tag.title = scanModeTitle(node.drive);
    row.append(tag);
  }
  // Its size: a drive's used space until it's opened; an open folder's own comes with its subfolders'.
  if (node.drive && node.drive.type !== 'folder' && node.drive.totalBytes) {
    const [text, title] = driveUsed(node.drive);
    const used = el('span', 'size', text);
    used.title = title;
    row.append(used);
  } else {
    row.append(sizeNode('span', 'size', [node.path]));
  }
  if ((node.expandable && open) || (node.drive && node.drive.type === 'folder')) row.dataset.sizeAsk = node.path;
  if (node.exempt) {
    row.append(el('span', 'count', 'Exempt'));
    row.title = node.name + ': not scanned (' + node.exempt + ')';
  } else if (node.duplicates.copies) {
    row.append(el('span', 'count', node.duplicates.copies.toLocaleString()));
    row.title = node.name + ': ' + count(node.duplicates.copies, 'set of copies', 'sets of copies') + ', ' + bytes(node.duplicates.reclaim) + ' to free';
  } else {
    row.title = node.name + (node.unscanned && !node.files ? ': not scanned yet' : '');
  }
  twisty.addEventListener('click', (e) => {
    if (!node.expandable) return;
    e.stopPropagation();
    toggle(node.path);
  });
  row.addEventListener('click', () => go(node.path));
  row.addEventListener('keydown', (e) => treeKeys(e, node));
  row.addEventListener('contextmenu', (e) => openFolderMenu(e, node));
  li.append(row);

  if (node.expandable && open) {
    const data = await listing(node.path, showAll.has(key(node.path)));
    const ul = el('ul');
    ul.setAttribute('role', 'group');
    if (data) {
      const scanned = data.children.filter((c) => !c.exempt);
      const exempt = data.children.filter((c) => c.exempt);
      ul.append(...await treeItems(scanned, depth + 1));
      if (exempt.length > FOLD_EXEMPT) {
        // Many exempt folders (a profile's dot-folders, a drive's system folders): one greyed row that opens.
        const k = key(node.path);
        const li = el('li');
        const row = el('button', 'tree-row exempt');
        row.style.paddingLeft = (6 + (depth + 1) * 14) + 'px';
        row.setAttribute('aria-expanded', String(exemptOpen.has(k)));
        const tw = el('span', 'twisty');
        tw.append(icon('chevron'));
        row.append(tw, folderIcon(true, 'glyph'), el('span', 'label', count(exempt.length, 'exempt folder', 'exempt folders')),
          sizeNode('span', 'size', exempt.map((c) => c.path)));
        row.title = 'Not scanned: ' + [...new Set(exempt.map((c) => c.exempt))].join(', ').toLowerCase();
        row.addEventListener('click', () => { if (exemptOpen.has(k)) exemptOpen.delete(k); else exemptOpen.add(k); renderTree(); });
        li.append(row);
        if (exemptOpen.has(k)) {
          const inner = el('ul');
          inner.append(...await treeItems(exempt, depth + 2));
          li.append(inner);
        }
        ul.append(li);
      } else {
        ul.append(...await treeItems(exempt, depth + 1));
      }
      if (data.hiddenEmpty) {
        const more = el('li', 'tree-note');
        more.style.paddingLeft = (26 + (depth + 1) * 14) + 'px';
        const b = el('button', 'link', count(data.hiddenEmpty, 'folder', 'folders') + ' without photos or videos');
        b.addEventListener('click', () => { showAll.add(key(node.path)); renderTree(); if (route.view === 'folder' && sameFolder(route.path, node.path)) renderContent(); });
        more.append(b);
        ul.append(more);
      }
    }
    li.append(ul);
  }
  return li;
}

async function toggle(path) {
  const k = key(path);
  if (expanded.has(k)) expanded.delete(k); else expanded.set(k, path);
  await renderTree();
  const row = [...$('tree').querySelectorAll('.tree-row')].find((r) => r.dataset.path && sameFolder(r.dataset.path, path));
  if (row) row.focus();
}

function treeKeys(e, node) {
  const rows = [...$('tree').querySelectorAll('.tree-row')];
  const i = rows.indexOf(e.currentTarget);
  if (e.key === 'ArrowDown' && rows[i + 1]) { rows[i + 1].focus(); e.preventDefault(); }
  else if (e.key === 'ArrowUp' && rows[i - 1]) { rows[i - 1].focus(); e.preventDefault(); }
  else if (e.key === 'ArrowRight' && node.expandable && !expanded.has(key(node.path))) { toggle(node.path); e.preventDefault(); }
  else if (e.key === 'ArrowLeft' && expanded.has(key(node.path))) { toggle(node.path); e.preventDefault(); }
}

// ---------------------------------------------------------------- folder menu (right-click)

// Right-click a folder (or press the menu key on it) to include it in scans or leave it out, whichever it
// isn't now. Saved to "folders" / "excludeFolders" in the settings; the next scan follows. Right-click
// any file or folder the page lists to show it in File Explorer, selected in its folder, or copy its path.
let menuReturn = null;

function closeFolderMenu(focusBack) {
  const m = $('folder-menu');
  if (m.classList.contains('hidden')) return;
  m.classList.add('hidden');
  if (focusBack && menuReturn && document.contains(menuReturn)) menuReturn.focus();
  menuReturn = null;
}

/** A right-click menu's items, in order: item(label, run) adds one; a reason instead of run greys it out. */
function menuItems() {
  const items = [];
  const item = (label, run, why) => {
    const b = el('button', 'menu-item', label);
    b.type = 'button';
    b.setAttribute('role', 'menuitem');
    if (why) { b.disabled = true; b.title = why; }
    else b.addEventListener('click', () => { closeFolderMenu(false); run(); });
    items.push(b);
    return b;
  };
  return { items, item };
}

/** Shows the right-click menu: at the pointer, or from the keyboard under the row, its first item focused. */
function showMenu(e, label, items, hint) {
  e.preventDefault();
  e.stopPropagation();
  const m = $('folder-menu');
  m.setAttribute('aria-label', label);
  m.replaceChildren(el('div', 'menu-label', label), ...items);
  if (hint) m.append(el('div', 'menu-hint', hint));
  m.classList.remove('hidden');
  const r = e.currentTarget.getBoundingClientRect();
  const fromKeys = !e.clientX && !e.clientY;
  const x = Math.max(8, Math.min(fromKeys ? r.left + 28 : e.clientX, window.innerWidth - m.offsetWidth - 8));
  const y = Math.max(8, Math.min(fromKeys ? r.bottom : e.clientY, window.innerHeight - m.offsetHeight - 8));
  m.style.left = x + 'px';
  m.style.top = y + 'px';
  menuReturn = e.currentTarget;
  (items.find((b) => !b.disabled) || items[0]).focus();
}

/**
 * File Explorer, from this PC's Heiward: shows the file or folder selected in the folder it's in, or with
 * `open`, opens a folder itself. The server checks it's still there first.
 */
async function revealPath(path, open) {
  try { await post('/api/reveal', { path, open: !!open }); }
  catch (e) { showError(e.message); }
}

async function copyPath(path) {
  try {
    await navigator.clipboard.writeText(path);
    showNotice('Copied ' + path);
  } catch { showError('The path couldn\'t be copied: the browser didn\'t allow it.'); }
}

/**
 * The right-click menu of a file or folder listed on the page (a copy in a set, a developer item, a
 * folder in the history): show it in File Explorer, or copy its path. `more`: further places it covers.
 */
function openPathMenu(e, { name, path, folder, more }) {
  const { items, item } = menuItems();
  item('Show in File Explorer', () => revealPath(path, false));
  if (folder) item('Open in File Explorer', () => revealPath(path, true));
  item('Copy path', () => copyPath(path));
  showMenu(e, name, items, more ? 'Also in ' + count(more, 'other place', 'other places') + '; File Explorer shows the first.' : null);
}

/** node: { name, path, exempt, drive } as the tree and the folder table have them. */
function openFolderMenu(e, node) {
  const { items, item } = menuItems();
  item('Open', () => go(node.path));
  // The scanned drive, or folder scanned as a root, that it's on (or is). Only a drive's own row in the tree has it with
  // the node: a folder's rows come from its listing, and before, every folder below a drive went without Scan now.
  const on = node.drive || cardFor(node.path);
  const card = on && on.scanned !== false ? on : null;
  let hint = null;
  const isDrive = card && sameFolder(card.root, node.path) && card.type !== 'folder';
  // A drive opens in File Explorer; a folder can also be shown selected in the folder it's in.
  item('Open in File Explorer', () => revealPath(node.path, true));
  if (!isDrive) item('Show in File Explorer', () => revealPath(node.path, false));
  if (node.exempt) {
    item('Include in scans', () => overrideFolder(node.path, true));
    hint = 'Not scanned now: ' + node.exempt.toLowerCase() + '.';
  } else if (isDrive && card.onRequest) {
    // Its own setting. With no scheduled scans at all, the setting only leaves it out of Scan now.
    item('Scan this drive now', () => scanDrive(card.root));
    item(state.schedule.everyMinutes ? 'Scan automatically again' : 'Include in Scan now', () => setOnRequest(card.root, false));
    hint = 'Manual: scanned only when you ask. ' + (state.schedule.everyMinutes
      ? 'Scheduled scans, Scan now and the developer check leave it alone.'
      : 'Scan now and the developer check leave it alone, and Heiward has no scheduled scans.');
  } else if (isDrive && card.scans !== 'auto') {
    // No scheduled scans (the setup's "only when I press Scan now", or a development build): every drive is Manual.
    item('Scan now', () => scanNow(), state.scan.running ? 'A scan is already running.' : null);
    item('Leave out of Scan now', () => setOnRequest(card.root, true));
    hint = 'Manual: ' + (card.manualWhy === 'devBuild' ? 'a development build has no scheduled scans' : 'Heiward scans only when you press Scan now') +
      ', so no drive is scanned on a schedule. Left out of Scan now, it\'s scanned only from its page.';
  } else if (isDrive) {
    item('Scan only when I ask', () => setOnRequest(card.root, true));
    hint = 'Auto: Heiward ' + state.schedule.text + '. Scanned only when you ask, scheduled scans, Scan now and the developer check would leave this drive alone, ' +
      'so a disk that sleeps stays asleep. Its sets and developer items stay listed; scan it from its page.';
  } else {
    // A folder on a scanned drive or in a scanned folder: just it and the folders in it.
    if (card) item('Scan now', () => scanFolder(node.path), scanFolderWhy());
    item('Leave out of scans', () => overrideFolder(node.path, false));
  }
  item('Copy path', () => copyPath(node.path));
  showMenu(e, node.name, items, hint);
}

function setupFolderMenu() {
  const m = $('folder-menu');
  document.addEventListener('mousedown', (e) => { if (!m.contains(e.target)) closeFolderMenu(false); });
  window.addEventListener('blur', () => closeFolderMenu(false));
  window.addEventListener('resize', () => closeFolderMenu(false));
  window.addEventListener('hashchange', () => closeFolderMenu(false));
  document.addEventListener('scroll', () => closeFolderMenu(false), true);
  m.addEventListener('keydown', (e) => {
    const list = [...m.querySelectorAll('.menu-item:not(:disabled)')];
    const at = list.indexOf(document.activeElement);
    if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
      e.preventDefault();
      if (list.length) list[(at + (e.key === 'ArrowDown' ? 1 : list.length - 1)) % list.length].focus();
    } else if (e.key === 'Escape') {
      e.preventDefault();
      closeFolderMenu(true);
    } else if (e.key === 'Tab') {
      closeFolderMenu(false);
    }
  });
}

/** A drive scanned only when asked (onRequestDrives), or automatically again. */
async function setOnRequest(root, onRequest) {
  try {
    const r = await post('/api/drives/on-request', { root, onRequest });
    await refresh(true);
    showNotice(nameOf(root) + ': ' + r.message, onRequest ? null : { label: 'Scan now', run: scanNow });
  } catch (e) { showError(e.message); }
}

/**
 * Scan this drive now: only that drive is read, whether scheduled scans read it or it's scanned only when asked, and the
 * others stay as their last scans found them.
 */
async function scanDrive(root) {
  const since = Date.now();
  try {
    await post('/api/scan/drive', { root });
    scanAsked = { name: nameOf(root), since };
    showNotice('Scanning ' + nameOf(root) + ' only. ' + otherDrivesStay(cardFor(root)));
    refresh(true);
  } catch (e) { showError(e.message); }
}

/** What Scan this drive now leaves alone, on drive card `d`: the scheduled scans keep their times only where they read it. */
function otherDrivesStay(d) {
  return 'The other drives stay as their last scans found them' + (d && d.scans === 'auto' ? ', and the scheduled scans keep their times.' : '.');
}

/**
 * Scans only this folder and the folders in it, now, on whatever drive (one scanned only when asked too): the rest
 * of every drive stays as its last scan found it. It isn't the drive's scan: the drive's "Last scanned" stays as it was.
 */
async function scanFolder(path) {
  const since = Date.now();
  try {
    await post('/api/scan/folder', { path });
    scanAsked = { name: nameOf(path), since };
    showNotice('Scanning ' + nameOf(path) + ' and the folders in it.');
    refresh(true);
  } catch (e) { showError(e.message); }
}

/** Why Scan now on a folder can't start now (the menu greys it out), and when it can, or null. */
function scanFolderWhy() {
  return state.scan.running ? 'A scan is running now: once it has finished, this folder can be scanned.' : null;
}

/**
 * The scan this page has just started from a folder's or a drive's page, until it has ended: { name, since }, `since` the
 * page's clock when it was asked for. Then the notice says how it went (sayScanEnded): a folder's scan that took a second
 * otherwise left the drive's page as it was, "Last scanned: never. Next scheduled scan: 20:13", as if it had been put off.
 */
let scanAsked = null;

/** Once the scan this page started has ended (`s`, the state just drawn): what it found, or why it read nothing. */
function sayScanEnded(s) {
  if (!scanAsked || s.scan.running) return;
  const asked = scanAsked;
  scanAsked = null;
  const last = s.scan.last;
  // Its own end, not the scan's before it: it started after it was asked for (the page and the scan share this PC's clock).
  if (last && Date.parse(last.startedUtc) >= asked.since - 2000) showNotice(scanEndedText(last, asked.name));
  else showError('The scan of ' + asked.name + ' didn\'t start. Try again: it starts at once when no other scan is running.');
}

/** How a scan someone started ended, in a line: what it found in the folder or drive it was asked for, or why it read nothing. */
function scanEndedText(last, name) {
  if (last.exitCode === 130) return 'The scan of ' + name + ' was stopped.';
  if (!last.ok) return 'The scan of ' + name + ' didn\'t go through: ' + (last.why || last.error || 'it ended with code ' + last.exitCode) + '.';
  const where = last.scope === 'drive' ? ' on it' : last.scope ? ' in it' : ' on the drives Heiward scans';
  const found = last.found == null ? '' : last.found ? count(last.found, 'photo or video', 'photos and videos') + where : 'no photos or videos' + where;
  let text = (last.scope ? name + ' scanned' : 'Scan done') + (found ? ': ' + found : '') + '.';
  // Nothing found, and scans leave out what's in it: a Steam folder holds its game library, steamapps, and little else.
  const out = last.leftOut || [];
  if (out.length) {
    const named = out.map((f) => f.name + ' (' + f.why.toLowerCase() + ')');
    text += ' Scans leave out ' + (named.length === 1 ? 'its folder ' + named[0] : 'its folders ' + named.join(', ')) +
      ', where pictures and videos belong to something else. Right-click one to include it in scans.';
  }
  return text;
}

/**
 * Brings the next scheduled scan (at `slotUtc`, as the page shows it) forward to now: it scans at once, and once that
 * has gone through, the scheduled one skips itself; the one after runs as usual. One that fails or is stopped skips nothing.
 */
async function bumpScan(slotUtc) {
  const since = Date.now();
  try {
    await post('/api/scan/bump', { slotUtc });
    scanAsked = { name: 'every drive', since };
    showNotice('Scanning now. Once it has gone through, the scheduled scan at ' + scanTime(slotUtc) + ' is skipped.');
    refresh(true);
  } catch (e) { showError(e.message); }
}

/** A scan's time: "today 18:00", "tomorrow 06:00", "yesterday 21:15", "Fri 13 Nov 18:00". */
function scanTime(iso) {
  const t = new Date(iso);
  const time = t.toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' });
  const day = (x) => new Date(x.getFullYear(), x.getMonth(), x.getDate()).getTime();
  const days = Math.round((day(t) - day(new Date())) / 86400000);
  if (days === 0) return 'today ' + time;
  if (days === 1) return 'tomorrow ' + time;
  if (days === -1) return 'yesterday ' + time;
  return t.toLocaleDateString([], { weekday: 'short', day: 'numeric', month: 'short' }) + ' ' + time;
}

/**
 * A drive's page, under its title: when it was last scanned ("never" before its first), when it's scanned next, and
 * its buttons. "Scan this drive now" on every drive, which reads just that drive; on one scheduled scans read, also "Scan now instead of at 18:00",
 * the next scheduled scan brought forward; on one scanned only when asked, the way back to scheduled scans.
 */
function scanStrip(d, folder) {
  const s = state.schedule;
  const it = d.type === 'folder' ? 'this folder' : 'this drive';
  const strip = el('div', 'rest-strip scan-strip');
  const text = el('span');
  text.append(el('span', 'scan-last', d.lastScanUtc ? 'Last scanned ' + ago(d.lastScanUtc) + ' (' + scanTime(d.lastScanUtc) + ').' : 'Last scanned: never.'));
  // A new install's first scan waits for the person: until it has run, the scheduled scans skip themselves.
  const firstWaits = !!state.agent.firstScanWaits;
  let next;
  if (d.scans === 'auto' && firstWaits) {
    next = 'Heiward\'s first scan waits for you: no drive is scanned on a schedule until it has run.';
  } else if (d.scans === 'auto') {
    next = s.nextUtc ? 'Next scheduled scan: ' + scanTime(s.nextUtc) + '.'
      : state.agent.paused ? 'Scheduled scans are paused ' + state.agent.pausedText + '.'
      : 'Heiward ' + s.text + '.';
    if (s.skipped) {
      next += ' The scheduled scan at ' + scanTime(s.skipped.firstUtc) +
        (s.skipped.lastUtc !== s.skipped.firstUtc ? ' and the next ones up to ' + scanTime(s.skipped.lastUtc) : '') +
        ' ' + (s.skipped.lastUtc !== s.skipped.firstUtc ? 'are' : 'is') + ' skipped: you scanned ' + scanTime(s.skipped.scannedUtc) + ' instead.';
    }
  } else if (d.manualWhy === 'drive') {
    next = 'No scheduled scans: ' + it + ' is scanned only when you ask. ' + (s.everyMinutes ? 'Scheduled scans, ' : '') +
      'Scan now and the developer check leave it alone, and its sets and developer items are from its last scan.';
  } else {
    next = 'No scheduled scans: ' + (d.manualWhy === 'devBuild' ? 'a development build has none' : 'Heiward scans only when you press Scan now') + '.';
  }
  if (folder) next += ' Scan this folder now reads only this folder and the folders in it.';
  // Another scan is running: these wait for it, and say so rather than only greying out.
  if (state.scan.running && !scanReads(d)) next += ' Another scan is running now: once it has finished, ' + it + ' can be scanned.';
  text.append(' ', el('span', 'scan-next', next));
  strip.append(text);
  const busy = !!(state.scan.running || state.setup.needed);
  // On a folder's page, its scan reads just that folder and the folders in it; the whole drive is the second choice.
  if (folder) {
    const just = el('button', 'btn', state.scan.running ? 'Scanning…' : 'Scan this folder now');
    just.disabled = busy;
    just.title = 'Reads only this folder and the folders in it. The rest of the drive stays as its last scan found it, and so does its "Last scanned".';
    just.addEventListener('click', () => scanFolder(folder));
    strip.append(just);
  }
  const now = el('button', folder ? 'btn secondary' : 'btn', folder ? 'Scan the whole drive' : state.scan.running ? 'Scanning…' : 'Scan this drive now');
  now.disabled = busy;
  now.title = 'Reads only ' + it + '. ' + otherDrivesStay(d);
  now.addEventListener('click', () => scanDrive(d.root));
  strip.append(now);
  if (!folder && d.scans === 'auto' && firstWaits) {
    // The first scan, of every drive, as the banner's Scan now starts it: no scheduled scan to bring forward yet.
    const all = el('button', 'btn secondary', 'Scan every drive now');
    all.disabled = busy;
    all.title = 'Heiward\'s first scan: every drive, now.';
    all.addEventListener('click', () => scanNow());
    strip.append(all);
  } else if (!folder && d.scans === 'auto' && s.nextUtc) {
    const time = new Date(s.nextUtc).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' });
    const bump = el('button', 'btn secondary', 'Scan now instead of at ' + time);
    bump.disabled = busy;
    bump.title = 'Scans now, and once that scan has gone through, the scheduled scan at ' + scanTime(s.nextUtc) +
      ' is skipped; the one after runs as usual. If this scan fails or you stop it, the scheduled one still runs.';
    bump.addEventListener('click', () => bumpScan(s.nextUtc));
    strip.append(bump);
  }
  if (d.onRequest) {
    const auto = el('button', 'btn secondary', s.everyMinutes ? 'Scan automatically again' : 'Include in Scan now');
    auto.addEventListener('click', () => setOnRequest(d.root, false));
    strip.append(auto);
  }
  return strip;
}

/** Includes the folder in scans, or leaves it out; asks first when that means removing a wider rule of the user's. */
async function overrideFolder(path, include, removeRule) {
  try {
    const r = await post('/api/folders/override', { path, include, removeRule: removeRule || null });
    listings.clear();
    await refresh(true);
    showNotice(nameOf(path) + ': ' + (r.message || 'saved.'),
      include && r.scanned && !state.scan.running ? { label: 'Scan now', run: scanNow } : null);
  } catch (e) {
    const rule = e.data && e.data.rule;
    if (rule && !removeRule) {
      if (await askDialog(e.message + '\n\nEverything it leaves out is scanned again.',
        { title: 'Remove the rule "' + rule + '" from the settings?', ok: 'Remove the rule' }))
        await overrideFolder(path, include, rule);
      return;
    }
    showError(e.message);
  }
}

// ---------------------------------------------------------------- folder content

async function renderContent() {
  const path = route.path;
  const content = $('content');
  const data = await listing(path, showAll.has(key(path)));
  if (route.view !== 'folder' || !sameFolder(route.path, path)) return; // navigated on meanwhile
  if (!data) {
    content.replaceChildren(el('div', 'empty-state', 'This folder isn\'t part of what Heiward scans, or it no longer exists.'));
    return;
  }
  const frag = document.createDocumentFragment();
  const d = cardFor(path);
  const isDrive = d && sameFolder(d.root, path);

  const head = el('div', 'folder-head');
  head.append(isDrive ? driveIcon(d.type) : folderIcon(!!data.exempt));
  const title = el('div');
  title.style.minWidth = '0';
  title.append(el('h1', null, nameOf(path)), el('div', 'folder-path', data.path));
  const chips = el('div', 'chips');
  // Its size on disk; a drive's used space and free space, as Windows counts them.
  if (isDrive && d.type !== 'folder' && d.totalBytes) {
    const [, title] = driveUsed(d);
    const used = el('span', 'chip quiet', bytes(Math.max(0, d.totalBytes - d.freeBytes)) + ' used · ' + bytes(d.freeBytes) + ' free');
    used.title = title;
    chips.append(used);
  } else {
    chips.append(sizeNode('span', 'chip quiet', [data.path], 'Size on disk: '));
  }
  if (data.exempt) {
    chips.append(el('span', 'chip quiet', 'Exempt · ' + data.exempt));
  } else {
    if (data.unscanned) {
      // The last scan counted none here, but there are photos or videos on disk (or may be): not "0 photos and videos".
      const chip = el('span', 'chip', 'Not scanned yet');
      chip.title = UNSCANNED_NOTE;
      chips.append(chip);
    } else {
      chips.append(el('span', 'chip', count(data.files, 'photo or video', 'photos and videos') + (data.bytes ? ' · ' + bytes(data.bytes) : '')));
    }
    if (data.duplicates.copies) chips.append(el('span', 'chip accent', count(data.duplicates.copies, 'set of copies', 'sets of copies')));
    if (data.duplicates.reclaim) chips.append(el('span', 'chip good', bytes(data.duplicates.reclaim) + ' to free here'));
    if (data.duplicates.lookalikes) chips.append(el('span', 'chip quiet', count(data.duplicates.lookalikes, 'look-alike set', 'look-alike sets')));
    // Only of a scan that read the drive whole: a folder's scan on it isn't one, and before any the drive was "never" scanned.
    if (isDrive && d.scan && d.lastScanUtc) chips.append(el('span', 'chip quiet', 'Last scan took ' + took(d.scan.listingSec + d.scan.analysisSec)));
  }
  title.append(chips);
  head.append(title);
  frag.append(head);
  // Every drive's page, and every page of a drive scanned only when asked: when it was last scanned, when it's
  // scanned next, and its scan, here. On a folder's page, its scan reads just that folder and the folders in it.
  if (d && (isDrive || d.onRequest)) frag.append(scanStrip(d, isDrive ? null : path));

  if (data.exempt) {
    const panel = el('div', 'exempt-panel');
    panel.append(icon('info'));
    const text = el('div');
    text.append(el('div', null, 'Not scanned: ' + data.exempt.toLowerCase() + '.'));
    text.append(el('div', 'muted small', data.exempt === 'Excluded in settings'
      ? 'You left it out (excludeFolders in the settings).'
      : 'Pictures and videos here usually belong to Windows, a program, a game or a project, which could break if a "duplicate" went. ' +
        'Include it only if the pictures in it are yours.'));
    const include = el('button', 'btn secondary', 'Include in scans');
    include.addEventListener('click', () => overrideFolder(data.path, true));
    text.append(include);
    panel.append(text);
    frag.append(panel);
    content.replaceChildren(frag);
    askSizesSoon();
    return;
  }

  if (data.children.length || data.hiddenEmpty) frag.append(subfolderTable(path, data));
  frag.append(duplicatesSection(path));
  content.replaceChildren(frag);
  askSizesSoon();
}

function subfolderTable(path, data) {
  const box = el('div');
  const head = el('div', 'section-head');
  head.append(el('h2', null, 'Folders'), el('span', 'muted small', 'Right-click a folder to scan it now, include it in scans or leave it out.'));
  box.append(head);
  const table = el('table', 'details');
  const thead = el('thead');
  const tr = el('tr');
  const columns = [
    ['name', 'Name', ''],
    ['size', 'Size', 'num col-size'],
    ['files', 'Photos & videos', 'num col-files'],
    ['copies', 'Sets of copies', 'num'],
    ['reclaim', 'To free', 'num'],
  ];
  for (const [k, label, cls] of columns) {
    const th = el('th', cls);
    const b = el('button', null, label + (sortBy.key === k ? (sortBy.desc ? ' ↓' : ' ↑') : ''));
    b.addEventListener('click', () => {
      sortBy = { key: k, desc: sortBy.key === k ? !sortBy.desc : k !== 'name' };
      renderContent();
    });
    if (k === 'size') b.title = SIZE_NOTE;
    th.append(b);
    tr.append(th);
  }
  thead.append(tr);
  table.append(thead);

  const sizeOf = (c) => { const s = folderSizes.get(key(c.path)); return s && s.bytes !== null && s.bytes !== undefined ? s.bytes : -1; };
  // A folder not scanned yet sorts between the ones with photos and videos counted and the ones with none.
  const value = (c) => ({ name: c.name.toLowerCase(), size: sizeOf(c), files: c.files || (c.unscanned ? 0.5 : 0), copies: c.duplicates.copies, reclaim: c.duplicates.reclaim })[sortBy.key];
  const rows = [...data.children].sort((a, b) => {
    if (!!a.exempt !== !!b.exempt) return a.exempt ? 1 : -1; // exempt folders last, like a footnote
    const va = value(a), vb = value(b);
    const c = va < vb ? -1 : va > vb ? 1 : 0;
    return (sortBy.desc ? -c : c) || a.name.localeCompare(b.name);
  });
  const tbody = el('tbody');
  const exemptRows = rows.filter((c) => c.exempt);
  const folded = exemptRows.length > FOLD_EXEMPT && !exemptOpen.has(key(path));
  for (const c of rows) {
    if (c.exempt && folded) continue;
    const row = el('tr', 'row' + (c.exempt ? ' exempt' : !c.files && !c.unscanned ? ' none' : ''));
    row.tabIndex = 0;
    const name = el('td');
    const cell = el('div', 'name-cell');
    cell.append(folderIcon(!!c.exempt), el('span', null, c.name));
    if (c.exempt) cell.append(el('span', 'tag', 'Exempt · ' + c.exempt));
    name.append(cell);
    row.append(name);
    row.append(sizeNode('td', 'num col-size', [c.path]));
    const files = el('td', 'num col-files', c.exempt ? '' : c.files ? c.files.toLocaleString() : c.unscanned ? '' : '–');
    if (!c.exempt && !c.files && c.unscanned) {
      files.append(el('span', 'muted', 'Not scanned yet'));
      files.title = UNSCANNED_NOTE;
    }
    row.append(files);
    row.append(el('td', 'num', c.exempt ? '' : c.duplicates.copies ? c.duplicates.copies.toLocaleString() : '–'));
    row.append(el('td', 'num', c.exempt ? '' : c.duplicates.reclaim ? bytes(c.duplicates.reclaim) : '–'));
    row.title = c.path + (c.exempt ? ' (not scanned: ' + c.exempt + ')' : '');
    const open = () => { expanded.set(key(path), path); go(c.path); };
    row.addEventListener('click', open);
    row.addEventListener('keydown', (e) => { if (e.key === 'Enter') open(); });
    row.addEventListener('contextmenu', (e) => openFolderMenu(e, c));
    tbody.append(row);
  }
  if (folded) {
    const row = el('tr', 'row exempt');
    row.tabIndex = 0;
    const td = el('td');
    const cell = el('div', 'name-cell');
    const reasons = [...new Set(exemptRows.map((c) => c.exempt))];
    cell.append(folderIcon(true), el('span', null, count(exemptRows.length, 'exempt folder', 'exempt folders')),
      el('span', 'tag', reasons.slice(0, 3).join(', ') + (reasons.length > 3 ? '…' : '')));
    td.append(cell);
    const rest = el('td');
    rest.colSpan = 3;
    row.append(td, sizeNode('td', 'num col-size', exemptRows.map((c) => c.path)), rest);
    row.title = 'Not scanned: ' + exemptRows.map((c) => c.name).join(', ');
    const unfold = () => { exemptOpen.add(key(path)); renderRoute(); };
    row.addEventListener('click', unfold);
    row.addEventListener('keydown', (e) => { if (e.key === 'Enter') unfold(); });
    tbody.append(row);
  }
  table.append(tbody);
  box.append(table);
  if (data.hiddenEmpty) {
    const b = el('button', 'link small show-empty', 'Show ' + count(data.hiddenEmpty, 'folder', 'folders') + ' without photos or videos');
    b.addEventListener('click', () => { showAll.add(key(path)); renderRoute(); });
    box.append(b);
  }
  return box;
}

function duplicatesSection(path) {
  const box = el('div');
  const here = state.pending.filter((g) => g.items.some((i) => isUnder(i.path, path)));
  // Sets with a copy to clean up here; sets that only keep their original here come after, folded.
  const copies = here.filter((g) => g.kind !== 'similar' && g.items.some((i) => i.suggested && isUnder(i.path, path)));
  const keptHere = here.filter((g) => g.kind !== 'similar' && !copies.includes(g));
  const similar = here.filter((g) => g.kind === 'similar');
  if (groupFilter === 'copies' && !copies.length && similar.length) groupFilter = 'similar';
  const shownGroups = groupFilter === 'copies' ? copies : similar;

  const head = el('div', 'section-head');
  head.append(el('h2', null, 'Duplicates in this folder'));
  const seg = el('div', 'segmented');
  seg.setAttribute('role', 'group');
  for (const [k, label, n] of [['copies', 'Copies to clean up', copies.length], ['similar', 'Look-alikes', similar.length]]) {
    const b = el('button', null, label + ' (' + n + ')');
    b.setAttribute('aria-pressed', String(groupFilter === k));
    b.addEventListener('click', () => { groupFilter = k; groupsShown = PAGE; renderContent(); });
    seg.append(b);
  }
  head.append(seg);
  box.append(head);

  if (!here.length) {
    box.append(el('div', 'empty-state', state.report ? 'No duplicates in this folder.'
      : state.updated ? 'Heiward was updated. Its next scan finds the sets again with this version\'s rules' + (state.scan.running ? ': it\'s running now.'
        : scanDueIn(state.schedule) ? ' (due ' + scanDueIn(state.schedule) + '), or press "Scan now".' : ': press "Scan now".')
      : 'No scan yet: press "Scan now".'));
    return box;
  }
  if (groupFilter === 'copies' && copies.length) box.append(cleanupBar(path, copies));
  if (groupFilter === 'similar') {
    box.append(el('p', 'muted small', 'These look alike but may be edits or different shots. Nothing is checked; pick what you don\'t need, set by set. ' +
      'Burst shots (photos numbered in a row, like IMG_1234 and IMG_1235) and pictures less than 75% alike aren\'t listed: they\'re different photos.'));
    if (similar.length) box.append(skipBar(path, similar));
  }
  if (groupFilter === 'copies' && !copies.length)
    box.append(el('div', 'empty-state', 'Nothing to clean up in this folder.'));
  for (const g of shownGroups.slice(0, groupsShown)) box.append(groupCard(g, path));
  if (shownGroups.length > groupsShown) {
    const more = el('button', 'btn secondary more', 'Show more (' + (shownGroups.length - groupsShown) + ' left)');
    more.addEventListener('click', () => { groupsShown += PAGE * 2; renderContent(); });
    box.append(more);
  }
  if (groupFilter === 'copies' && keptHere.length && shownGroups.length <= groupsShown) {
    const k = key(path);
    const note = el('p', 'muted small');
    note.append(el('span', null, count(keptHere.length, 'more set keeps its', 'more sets keep their') + ' original here; the copies are in other folders. '));
    const b = el('button', 'link small', showKeptHere.has(k) ? 'Hide them' : 'Show them');
    b.addEventListener('click', () => { if (showKeptHere.has(k)) showKeptHere.delete(k); else showKeptHere.add(k); renderContent(); });
    note.append(b);
    box.append(note);
    if (showKeptHere.has(k)) for (const g of keptHere) box.append(groupCard(g, path));
  }
  return box;
}

// Moving checked files to the Recycle Bin (a folder's or one set's), skipping a folder's look-alikes, or keeping a set:
// from the press, once its question is answered, until the page is drawn again without those sets. The button pressed
// spins (the kit's ui-spinner) and stays greyed, the folder's page takes no clicks meanwhile (aria-busy, the busy
// cursor), and the page's polls wait: one drawing the page half-way would put the buttons back, pressable. With many
// sets, drawing the page again is the slow part (the owner, 2026-11-12: "it's slow to reload the ui and needs to display
// a spinner from start to finish"), so the removal awaits it before it lets go, and says how it went after.
let removing = 0; // removals under way

/** Holds the folder's page for a removal, `btn` spinning and `also` greyed, until the call it returns: call it once the page is drawn again. */
function holdForRemoval(btn, ...also) {
  const page = $('folder');
  const buttons = [btn, ...also].map((b) => [b, b.disabled]);
  for (const [b] of buttons) b.disabled = true;
  const spin = el('span', 'ui-spinner');
  spin.setAttribute('aria-hidden', 'true');
  btn.prepend(spin);
  btn.setAttribute('aria-busy', 'true');
  // A click or right-click anywhere on the folder's page goes nowhere: a checkbox, another set, the tree.
  const swallow = (e) => { e.preventDefault(); e.stopPropagation(); };
  page.addEventListener('click', swallow, true);
  page.addEventListener('contextmenu', swallow, true);
  page.setAttribute('aria-busy', 'true');
  removing++;
  let held = true;
  return () => {
    if (!held) return;
    held = false;
    spin.remove();
    btn.removeAttribute('aria-busy');
    // As they were: once the page is drawn again these buttons are gone; after a failure they're pressable again.
    for (const [b, was] of buttons) b.disabled = was;
    page.removeEventListener('click', swallow, true);
    page.removeEventListener('contextmenu', swallow, true);
    if (--removing === 0) page.removeAttribute('aria-busy');
  };
}

/** While a removal runs, a poll waits for it, as holdForRemoval says; a scan's progress still draws in place meanwhile. */
function waitForRemoval(force) {
  if (force || !removing) return false;
  if (state && state.scan.running && !state.setup.needed) schedule(pollProgress, PROGRESS_EVERY);
  else schedule(refresh, 1000);
  return true;
}

/** "Skip all": every look-alike set with a file in this folder is kept as it is, and leaves the list. */
function skipBar(path, groups) {
  const bar = el('div', 'cleanup');
  const text = el('div');
  text.append(el('div', null, count(groups.length, 'look-alike set', 'look-alike sets') + ' with a file in this folder.'));
  text.append(el('div', 'muted small', 'Nothing worth a look? Skip them all: nothing is deleted, they leave the list, and a set only comes back if its files change.'));
  bar.append(text);
  const btn = el('button', 'btn secondary', 'Skip all ' + groups.length);
  btn.addEventListener('click', async () => {
    if (!(await askDialog('Nothing is deleted: they leave the list' +
        (state.config.keepHistory ? ', and History can bring them back.' : '. History is off, so they won\'t be listed there.'),
        { title: 'Skip all ' + count(groups.length, 'look-alike set', 'look-alike sets') + ' in ' + nameOf(path) + '?', ok: 'Skip them all' }))) return;
    const done = holdForRemoval(btn);
    try {
      const r = await post('/api/groups/skip', { keys: groups.map((g) => g.key), batch: batchId(), folder: trimSep(path) });
      for (const g of groups) checks.delete(g.key);
      groupsShown = PAGE;
      await refresh(true);
      showNotice('Skipped ' + count(r.skipped, 'look-alike set', 'look-alike sets') + '.');
    } catch (e) {
      showError(e.message);
    } finally {
      done();
    }
  });
  bar.append(btn);
  return bar;
}

/** One button for every ticked copy inside this folder, set by set, each keeping at least one copy. */
function cleanupBar(path, groups) {
  const plan = [];
  for (const g of groups) {
    const set = checked(g);
    const paths = g.items.filter((i) => set.has(i.path) && isUnder(i.path, path)).map((i) => i.path);
    if (paths.length && paths.length < g.items.length) plan.push({ g, paths });
  }
  const files = plan.reduce((a, p) => a + p.paths.length, 0);
  const size = plan.reduce((a, p) => a + p.g.items.filter((i) => p.paths.includes(i.path)).reduce((s, i) => s + i.size, 0), 0);
  const synced = plan.reduce((a, p) => a + p.g.items.filter((i) => p.paths.includes(i.path) && i.synced).length, 0);

  const bar = el('div', 'cleanup');
  const text = el('div');
  text.append(el('div', null, files
    ? 'Checked in this folder: ' + count(files, 'file', 'files') + ', ' + bytes(size) + ', in ' + count(plan.length, 'set', 'sets') + '.'
    : 'Nothing checked in this folder.'));
  text.append(el('div', 'muted small', 'Each set keeps its kept file. Files go to the Recycle Bin, where you can restore them.'));
  const result = el('div', 'result small');
  text.append(result);
  bar.append(text);
  const btn = el('button', 'btn', files ? 'Move ' + count(files, 'file', 'files') + ' to Recycle Bin' : 'Move to Recycle Bin');
  btn.disabled = !files;
  btn.addEventListener('click', async () => {
    const title = 'Move ' + count(files, 'checked file', 'checked files') + ' (' + bytes(size) + ') from ' + count(plan.length, 'set', 'sets') + ' to the Recycle Bin?';
    const msg = synced ? count(synced, 'of them is', 'of them are') +
      ' in a cloud-synced folder (iCloud Photos, OneDrive…): the Recycle Bin move also deletes ' + (synced === 1 ? 'it' : 'them') +
      ' from the cloud and your other devices (the cloud keeps deleted items for about 30 days).' : '';
    // A cloud-synced file goes from the cloud and the other devices too: then its OK is in the alert colour.
    if (!(await askDialog(msg, { title, ok: 'Move to the Recycle Bin', danger: !!synced }))) return;
    const done = holdForRemoval(btn);
    let moved = 0, freed = 0;
    const failed = [];
    const batch = batchId(); // one History row for the whole folder
    try {
      for (const [i, p] of plan.entries()) {
        result.textContent = 'Moving… set ' + (i + 1) + ' of ' + plan.length;
        try {
          const r = await post('/api/groups/' + encodeURIComponent(p.g.key) + '/recycle', { paths: p.paths, batch, folder: trimSep(path) });
          moved += r.recycled.length;
          freed += r.recycledBytes;
          for (const f of r.failed) failed.push(f.path.split(SEP).pop() + ' (' + f.reason + ')');
          checks.delete(p.g.key);
        } catch (e) {
          failed.push(p.g.items[0].name + ' (' + e.message + ')');
        }
      }
      const said = 'Moved ' + count(moved, 'file', 'files') + ', ' + bytes(freed) + ', to the Recycle Bin.' + (failed.length ? ' Not moved: ' + failed.join('; ') : '');
      result.textContent = said; // while the page is drawn again, the button still spinning
      result.className = 'result small ' + (failed.length ? 'bad' : 'ok');
      await refresh(true);
      // This bar has gone with the sets it moved: what it said stays under the title bar.
      if (failed.length) showError(said); else showNotice(said);
    } finally {
      done();
    }
  });
  bar.append(btn);
  return bar;
}

function itemTile(g, item, index, folder) {
  const set = checked(g);
  const outside = folder && !isUnder(item.path, folder);
  const tile = el('div', 'item' + (item.keep ? ' keep' : '') + (set.has(item.path) ? ' checked' : '') + (outside ? ' outside' : ''));
  const img = el('img', 'thumb');
  img.loading = 'lazy';
  img.alt = item.name;
  img.src = '/api/thumb/' + encodeURIComponent(g.key) + '/' + index;
  tile.append(img);

  const body = el('div', 'item-body');
  body.append(el('div', 'name', item.name));
  const where = el('div', 'folder muted small', item.folder);
  where.title = item.path;
  body.append(where);
  tile.addEventListener('contextmenu', (e) => openPathMenu(e, { name: item.name, path: item.path }));
  if (outside) body.append(el('div', 'elsewhere', 'In another folder'));
  const facts = [];
  if (item.width && item.height) facts.push(item.width + ' × ' + item.height);
  if (g.media === 'video' && item.durationSec) facts.push(duration(item.durationSec));
  facts.push(bytes(item.size));
  facts.push(new Date(item.modifiedUtc).toLocaleDateString());
  body.append(el('div', 'muted small', facts.join(' · ')));
  if (item.keep) body.append(el('span', 'badge keep', 'Keep: ' + g.keepReason));
  else body.append(el('div', 'relation small', (RELATION[item.relation] || item.relation) + (item.aiMatched ? ' · ' + Math.round(item.similarity) + '% alike' : '')));
  if (item.synced) body.append(el('div', 'synced small', 'Synced to the cloud: deleting it here deletes it everywhere'));

  const label = el('label', 'check');
  const box = el('input');
  box.type = 'checkbox';
  box.checked = set.has(item.path);
  box.addEventListener('change', () => {
    if (box.checked) set.add(item.path); else set.delete(item.path);
    renderContent();
  });
  label.append(box, el('span', null, 'Move to Recycle Bin'));
  body.append(label);
  tile.append(body);
  return tile;
}

function groupCard(g, folder) {
  const card = el('div', 'card');
  const head = el('div', 'card-head');
  const left = el('div', 'left');
  const [cls, named] = KIND[g.kind] || ['same', g.kind];
  // A video's copies are copies of one video, not of a picture.
  const label = g.kind === 'copies' && g.media === 'video' ? 'Copies of one video' : named;
  left.append(el('span', 'badge ' + cls, label));
  // Found by another of your PCs, which scanned this one's files for it: removed here as any other set, with your say.
  if (g.foundOn) left.append(el('span', 'badge found', 'Found by ' + g.foundOn));
  left.append(el('span', 'muted small', g.items.length + ' files' + (g.media === 'video' ? ' (video)' : '')));
  head.append(left);
  const set = checked(g);
  const selectedBytes = g.items.filter((i) => set.has(i.path)).reduce((a, i) => a + i.size, 0);
  head.append(el('span', 'muted small', set.size ? 'frees ' + bytes(selectedBytes) : ''));
  card.append(head);
  const auto = state.auto.groups[g.key];
  if (auto && g.kind !== 'similar')
    card.append(autoLine(auto, 'g:' + g.key, count(auto.count, 'copy goes', 'copies go') + ' to the Recycle Bin automatically ' + dueText(auto.dueUtc, false) + '.'));
  if (g.kind !== 'similar' && g.items.some((i) => !i.keep && !i.suggested))
    card.append(el('p', 'muted small', 'Plain copies are checked. Edited, cropped or look-alike versions are not: check them only if you don\'t want them.'));

  const items = el('div', 'items');
  g.items.forEach((item, i) => items.append(itemTile(g, item, i, folder)));
  card.append(items);

  const actions = el('div', 'actions');
  const recycle = el('button', 'btn', set.size ? 'Move ' + set.size + ' to Recycle Bin' : 'Check the files to remove');
  recycle.disabled = set.size === 0 || set.size >= g.items.length;
  if (set.size >= g.items.length) recycle.textContent = 'Keep at least one copy';
  const keep = el('button', 'btn secondary', g.kind === 'similar' ? 'Keep them all' : 'Not duplicates, keep all');
  const result = el('div', 'result small');
  recycle.addEventListener('click', async () => {
    const synced = g.items.filter((i) => set.has(i.path) && i.synced).length;
    if (synced && !(await askDialog(synced + ' of these files ' + (synced === 1 ? 'is' : 'are') + ' in a cloud-synced folder (iCloud Photos, OneDrive…). ' +
        'Moving ' + (synced === 1 ? 'it' : 'them') + ' to the Recycle Bin also deletes ' + (synced === 1 ? 'it' : 'them') +
        ' from the cloud and your other devices (the cloud keeps deleted items for about 30 days). Continue?',
        { ok: 'Move to the Recycle Bin', danger: true }))) return;
    const done = holdForRemoval(recycle, keep);
    try {
      const r = await post('/api/groups/' + encodeURIComponent(g.key) + '/recycle', { paths: [...set] });
      const lines = [];
      if (r.recycled.length) lines.push('Moved ' + r.recycled.length + ' file(s), ' + bytes(r.recycledBytes) + ', to the Recycle Bin.');
      for (const f of r.failed) lines.push('Not moved: ' + f.path.split(SEP).pop() + ' (' + f.reason + ')');
      const said = lines.join(' ');
      result.textContent = said;
      result.className = 'result small ' + (r.failed.length ? 'bad' : 'ok');
      checks.delete(g.key);
      await refresh(true);
      if (r.failed.length) showError(said); else if (said) showNotice(said);
    } catch (e) {
      result.textContent = e.message;
      result.className = 'result small bad';
    } finally {
      done();
    }
  });
  keep.addEventListener('click', async () => {
    const done = holdForRemoval(keep, recycle);
    try {
      await post('/api/groups/' + encodeURIComponent(g.key) + '/keep');
      checks.delete(g.key);
      await refresh(true);
    } catch (e) {
      showError(e.message);
    } finally {
      done();
    }
  });
  actions.append(recycle, keep);
  card.append(actions, result);
  return card;
}

// ---------------------------------------------------------------- render loop

async function renderRoute() {
  if (!state) return;
  if (uninstallShowing()) { renderUninstall(state); return; }
  if (setupShowing(state)) { renderSetup(state); return; }
  // Developer mode is off (Settings): its pages aren't there, so a link to one lands home.
  // Game mode the same way: off, the Games area isn't there.
  if ((route.view === 'dev' && !state.dev.enabled) || (route.view === 'games' && !state.games.enabled)) {
    trail.replace('#/');
    route = parseRoute();
  }
  renderCrumbs();
  const folder = route.view === 'folder';
  $('setup').classList.add('hidden');
  $('home').classList.toggle('hidden', route.view !== 'home');
  $('settingsview').classList.toggle('hidden', route.view !== 'settings');
  $('aboutview').classList.toggle('hidden', route.view !== 'about');
  $('devview').classList.toggle('hidden', route.view !== 'dev');
  $('gamesview').classList.toggle('hidden', route.view !== 'games');
  $('folder').classList.toggle('hidden', !folder);
  $('settings-btn').setAttribute('aria-pressed', String(route.view === 'settings'));
  $('about-btn').setAttribute('aria-pressed', String(route.view === 'about'));
  if (route.view === 'settings') {
    renderSettings(state);
    return;
  }
  if (route.view === 'about') {
    renderAbout(state);
    return;
  }
  if (route.view === 'dev') {
    if (!devReport || (state.dev.scannedAtUtc && devReport.scannedAtUtc !== state.dev.scannedAtUtc)) await loadDevReport();
    // Pull requests come later, from the hosts: the page shows the rest meanwhile.
    if (devReport && devReport.scannedAtUtc && Date.now() - devPullsAsked > 120000) loadDevPulls(false);
    renderCrumbs(); // a project's name comes with the report
    renderDev();
    return;
  }
  if (route.view === 'games') {
    if (!gameReport || (state.games.scannedAtUtc && gameReport.scannedAtUtc !== state.games.scannedAtUtc)) await loadGameReport();
    renderCrumbs(); // a game's name comes with the report
    renderGames();
    return;
  }
  if (!folder) {
    renderHome(state);
    return;
  }
  if (!cardFor(route.path)) {
    $('content').replaceChildren(el('div', 'empty-state', 'That folder isn\'t on a drive Heiward scans.'));
    return;
  }
  const y = $('content').scrollTop;
  revealInTree(route.path); // asks for every listing drawn below at once
  await Promise.all([renderTree(), renderContent()]);
  $('content').scrollTop = y;
}

// How the page keeps up. The whole state (/api/state: the report, the drives, the history...) every 15 seconds when
// nothing runs. While a scan runs, its progress alone (/api/progress) every 1.5 seconds, drawn in place: the percent, the
// line under the title, the bars and each drive card's line, each written only when it changed. The whole state then
// comes every 20 seconds, and at once when the scan starts, stops, or reads other drives. A hidden page polls nothing:
// it catches up when it's shown again.
let timer = null;
let serverLost = false;
let refreshSeq = 0; // the latest poll's number: an older answer arriving after it is dropped
let lastFull = 0;
const FULL_EVERY = 20000;
const PROGRESS_EVERY = 1500;

/** "seen": this page is showing, so a scan runs at full speed; a hidden tab doesn't say so. */
const seenQuery = () => (document.visibilityState === 'visible' ? '?seen=true' : '');

/** The next poll, unless the page is hidden: showing it again polls at once (the visibilitychange listener). */
function schedule(next, ms) {
  clearTimeout(timer);
  timer = document.visibilityState === 'hidden' ? null : setTimeout(next, ms);
}

/** The scan's status file is replaced while the scan runs: a poll that caught it mid-write keeps the last one rather than flicker. */
function keepStatus(next, prev) {
  if (prev && next.running && prev.running && !next.starting && !next.status && prev.status) next.status = prev.status;
  return next;
}

const rootsOf = (scan) => JSON.stringify((scan.status && scan.status.roots) || null);

/** While a scan runs: its progress alone, drawn in place; the whole state when anything else moved, or every 20 seconds. */
async function pollProgress() {
  // The 20 seconds' whole state waits for a removal under way (waitForRemoval), and the progress goes on meanwhile.
  if (!state || !state.scan.running || (Date.now() - lastFull >= FULL_EVERY && !removing)) return refresh();
  const seq = refreshSeq;
  try {
    const res = await fetch('/api/progress' + seenQuery());
    if (!res.ok) throw new Error(res.status + ' ' + res.statusText);
    const p = await res.json();
    if (seq !== refreshSeq || !state) return; // a full poll began meanwhile: it draws
    const scan = keepStatus(p.scan, state.scan);
    if (scan.running !== state.scan.running || !!scan.starting !== !!state.scan.starting || rootsOf(scan) !== rootsOf(state.scan)) return refresh();
    state.scan = scan;
    state.agent = p.agent;
    renderHeader(state);
    schedule(pollProgress, PROGRESS_EVERY);
  } catch {
    refresh(); // says what's wrong when Heiward has gone
  }
}

async function refresh(force) {
  clearTimeout(timer);
  if (uninstall.gone) return; // uninstalled: the page's process has stopped
  if (waitForRemoval(force)) return; // the removal draws the page when it's done
  const seq = ++refreshSeq;
  try {
    const res = await fetch('/api/state' + seenQuery());
    if (!res.ok) throw new Error(res.status + ' ' + res.statusText);
    const s = await res.json();
    if (seq !== refreshSeq) return; // a newer poll (a save's) is under way: its answer is the one to draw
    if (waitForRemoval(force)) return; // asked before a removal began
    // Heiward is back, as a new process: its buttons need the token of a page it served.
    if (serverLost) { location.reload(); return; }
    lastFull = Date.now();
    if (state) keepStatus(s.scan, state.scan);
    // Reeve or the Steward taking over (or handing back) worktrees, branches or pull requests: the report is read again.
    const rolesChanged = !!state && JSON.stringify(s.dev.roles) !== JSON.stringify(state.dev.roles);
    if (rolesChanged) devReport = null;
    const changed = force || !state || setupShowing(s) || state.setup.needed ||
      JSON.stringify(s.pending.map((g) => g.key)) !== JSON.stringify(state.pending.map((g) => g.key)) ||
      s.done.length !== state.done.length || s.totals.decisions !== state.totals.decisions || s.scan.running !== state.scan.running ||
      JSON.stringify(s.scan.status && s.scan.status.roots) !== JSON.stringify(state.scan.status && state.scan.status.roots) ||
      s.dev.running !== state.dev.running || s.dev.scannedAtUtc !== state.dev.scannedAtUtc || s.updated !== state.updated ||
      // Developer mode turned on or off, here or in Manor's Developer options.
      s.dev.enabled !== state.dev.enabled || JSON.stringify(s.dev.manor) !== JSON.stringify(state.dev.manor) ||
      // Game mode turned on or off, its check running or done.
      s.games.enabled !== state.games.enabled || JSON.stringify(s.games.manor) !== JSON.stringify(state.games.manor) ||
      s.games.running !== state.games.running || s.games.scannedAtUtc !== state.games.scannedAtUtc ||
      rolesChanged ||
      (s.report && state.report && s.report.scannedAtUtc !== state.report.scannedAtUtc);
    state = s;
    showError('');
    renderHeader(s);
    sayScanEnded(s);
    // Another of your PCs and this one: who can scan it, and the scan's progress, as they come (its card only).
    renderRemoteCard(s);
    if (changed) {
      listings.clear(); // counts in the tree follow the report
      await renderRoute();
    }
    // Quickly while something is starting, so its progress shows as soon as it has some; a running scan's progress
    // alone in between (pollProgress); the developer and games checks draw from the whole state.
    if (s.setup.running || s.scan.starting) schedule(refresh, 1000);
    else if (s.dev.running || s.games.running) schedule(refresh, 2000);
    else if (s.remote && s.remote.asked && !s.remote.asked.finished) schedule(refresh, 2000);
    else if (s.scan.running && !s.setup.needed) schedule(pollProgress, PROGRESS_EVERY);
    else schedule(refresh, 15000);
  } catch (e) {
    if (seq !== refreshSeq) return;
    // The page stays as it was, and says what's wrong: Heiward isn't running (it stopped, or the PC slept).
    serverLost = true;
    // heiward://start starts the installed Heiward, which isn't a development build's page.
    if (state && state.agent.dev) {
      showAgentBanner('This development build isn\'t running, so this page can\'t update or clean up. Start it again (hei serve), and the page carries on.', null, true);
    } else {
      showAgentBanner('Heiward isn\'t running, so this page can\'t update or clean up. Start it, and the page carries on.',
        ['Start Heiward', 'heiward://start'], true);
    }
    $('scan-now').disabled = true;
    schedule(refresh, 5000);
  }
}

// ---------------------------------------------------------------- theme menu

// The themes and the saved choice come from theme.js, which has already applied it.
const THEME_KEY = 'heiward:theme';
const currentTheme = () => document.documentElement.dataset.theme || 'system';

function setTheme(name) {
  if (name === 'system') delete document.documentElement.dataset.theme;
  else document.documentElement.dataset.theme = name;
  try { localStorage.setItem(THEME_KEY, name); } catch (e) { /* storage blocked: it holds for this visit */ }
  for (const item of $('theme-menu').querySelectorAll('.theme-item'))
    item.setAttribute('aria-checked', String(item.dataset.theme === name));
}

function swatch(colors) {
  const s = el('span', 'swatch');
  ['sw-bg', 'sw-accent', 'sw-fg'].forEach((cls, i) => {
    const part = el('span', cls);
    part.style.background = colors[i];
    s.append(part);
  });
  return s;
}

// With Manor installed, Manor chooses the theme for every page in the manor: Heiward served the page with it
// on <html> (data-theme, unless it's Match Windows), with Manor's name and page (data-manor, data-manor-url).
function manorTheme() {
  const root = document.documentElement;
  if (!root.hasAttribute('data-manor')) return null;
  return { name: root.dataset.manor || 'Manor', url: root.dataset.manorUrl || '' };
}

function themeItem(t, tag) {
  const item = el(tag, 'theme-item');
  item.setAttribute('role', 'menuitemradio');
  item.setAttribute('aria-checked', String(t.name === currentTheme()));
  item.dataset.theme = t.name;
  const text = el('span', 'ti-text');
  text.append(el('span', 'ti-label', t.label), el('span', 'ti-desc', t.description));
  item.append(swatch(t.swatch), text, icon('check', 'ti-check'));
  return item;
}

function setupThemeMenu() {
  const btn = $('theme-btn');
  const menu = $('theme-menu');
  btn.append(icon('palette'));
  const manor = manorTheme();
  if (manor) {
    // Manor's theme, shown, not chosen here: the menu says so and links to Manor, where it's changed.
    const label = `Theme (${manor.name}'s)`;
    btn.title = label;
    btn.setAttribute('aria-label', label);
    menu.append(el('div', 'menu-label', 'Theme'));
    const themes = window.heiwardThemes || [];
    const current = themes.find((t) => t.name === currentTheme()) || themes[0];
    if (current) {
      const item = themeItem(current, 'div');
      item.setAttribute('aria-disabled', 'true');
      menu.append(item);
    }
    menu.append(el('p', 'menu-note', `${manor.name} chooses the theme, for every page in the manor.`));
    const link = el('a', 'menu-link', `Change it in ${manor.name}`);
    link.href = manor.url;
    link.setAttribute('role', 'menuitem');
    menu.append(link);
  } else {
    const labels = { windows: 'Windows', colour: 'Colour themes' };
    let group = null;
    for (const t of window.heiwardThemes || []) {
      if (t.group !== group) {
        group = t.group;
        menu.append(el('div', 'menu-label', labels[group] || ''));
      }
      const item = themeItem(t, 'button');
      item.type = 'button';
      // The menu stays open, so themes can be tried one after another.
      item.addEventListener('click', () => setTheme(t.name));
      menu.append(item);
    }
  }
  // What the keyboard moves between: the themes, or with Manor's, the link to Manor.
  const items = () => [...menu.querySelectorAll(manor ? '.menu-link' : 'button.theme-item')];
  const show = (open) => {
    menu.classList.toggle('hidden', !open);
    btn.setAttribute('aria-expanded', String(open));
    if (open) (items().find((i) => i.getAttribute('aria-checked') === 'true') || items()[0])?.focus();
  };
  btn.addEventListener('click', () => show(menu.classList.contains('hidden')));
  document.addEventListener('click', (e) => {
    if (!menu.classList.contains('hidden') && !menu.contains(e.target) && !btn.contains(e.target)) show(false);
  });
  menu.addEventListener('keydown', (e) => {
    const list = items();
    const at = list.indexOf(document.activeElement);
    if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
      e.preventDefault();
      list[(at + (e.key === 'ArrowDown' ? 1 : list.length - 1)) % list.length].focus();
    } else if (e.key === 'Home' || e.key === 'End') {
      e.preventDefault();
      list[e.key === 'Home' ? 0 : list.length - 1].focus();
    } else if (e.key === 'Escape') {
      show(false);
      btn.focus();
    } else if (e.key === 'Tab') {
      show(false);
    }
  });
}

// Heiward's window remembers where it was and how big (the owner's ask, 2026-11-12; WindowPlace on the agent). Only in its
// own window (an Edge app window), and only when it opened on this page rather than another page went on to it. The page
// puts the window back where it was, or, the first time, centres it at the size the setup is laid out for; then it says
// where the window is whenever it has moved or changed size and stayed so a moment, and once more as it closes. Edge,
// when it starts with the window, opens it in its place itself (Installer.EdgeArguments).
const WINDOW_POLL_MS = 1500;
let windowSent = null;

function ownWindow() {
  if (typeof matchMedia !== 'function' || !matchMedia('(display-mode: standalone)').matches) return false;
  try { return !document.referrer || new URL(document.referrer).origin === location.origin; } catch { return true; }
}

const screenArea = () => ({ x: screen.availLeft || 0, y: screen.availTop || 0, w: screen.availWidth, h: screen.availHeight });

/** The first window: as WindowPlace.Default works it out, on the screen the window is on. */
function defaultWindow(a) {
  const width = a.w < 1200 ? a.w : Math.min(1280, a.w - 48);
  const height = a.h < 720 ? a.h : Math.min(860, a.h - 24);
  return { x: a.x + Math.floor((a.w - width) / 2), y: a.y + Math.floor((a.h - height) / 2), width, height };
}

/** Where the window is: maximized when it fills its screen. */
function windowNow() {
  const a = screenArea();
  return { x: screenX, y: screenY, width: outerWidth, height: outerHeight, maximized: outerWidth >= a.w && outerHeight >= a.h };
}

/** The same place, give or take a pixel of rounding; two maximized windows are in the same place wherever they were before. */
function samePlace(p, q) {
  if (!p || !q || !!p.maximized !== !!q.maximized) return false;
  const near = (a, b) => Math.abs(a - b) <= 2;
  return !!p.maximized || (near(p.x, q.x) && near(p.y, q.y) && near(p.width, q.width) && near(p.height, q.height));
}

function putWindow(p) {
  try { resizeTo(p.width, p.height); moveTo(p.x, p.y); } catch { /* not this page's window to move */ }
}

/** The top of the window, where it's dragged from, on its screen (one unplugged since it was there); else centred on it. */
function keepWindowOnScreen() {
  const a = screenArea();
  const middle = screenX + outerWidth / 2;
  if (middle >= a.x && middle <= a.x + a.w && screenY >= a.y - 12 && screenY + 30 <= a.y + a.h) return;
  const width = Math.min(outerWidth, a.w), height = Math.min(outerHeight, a.h);
  putWindow({ x: a.x + Math.floor((a.w - width) / 2), y: a.y + Math.floor((a.h - height) / 2), width, height });
}

function sendWindow(p, closing) {
  windowSent = p;
  fetch('/api/window', {
    method: 'POST', keepalive: !!closing,
    headers: { 'Content-Type': 'application/json', 'X-Agent-Token': token }, body: JSON.stringify(p),
  }).catch(() => { /* kept next time it moves */ });
}

async function placeWindow() {
  if (!ownWindow()) return;
  let saved = null;
  try { saved = (await (await fetch('/api/window', { cache: 'no-store' })).json()).place; } catch { /* the first window's place, then */ }
  if (saved && saved.maximized) {
    if (!windowNow().maximized) { const a = screenArea(); putWindow({ x: a.x, y: a.y, width: a.w, height: a.h }); }
  } else {
    const want = saved || defaultWindow(screenArea());
    if (!samePlace({ ...want, maximized: false }, windowNow())) putWindow(want);
  }
  windowSent = saved;
  setTimeout(keepWindowOnScreen, 400);
  let seen = null;
  setInterval(() => {
    if (document.hidden || screenX <= -30000) return; // minimized: nothing to keep
    const p = windowNow();
    if (samePlace(p, seen) && !samePlace(p, windowSent)) sendWindow(p);
    seen = p;
  }, WINDOW_POLL_MS);
  addEventListener('pagehide', () => {
    const p = windowNow();
    if (screenX > -30000 && !samePlace(p, windowSent)) sendWindow(p, true);
  });
}

placeWindow();
setupThemeMenu();
setupPauseMenu();
$('nav-back').append(icon('back'));
$('nav-fwd').append(icon('fwd'));
$('nav-up').append(icon('up'));
$('nav-home').append(icon('home'));
// Back and Forward go by page (trail.js): the folder view's folders are Up's to climb.
$('nav-back').addEventListener('click', () => trail.back());
$('nav-fwd').addEventListener('click', () => trail.forward());
// Up: one folder up, and from a drive's root (or Settings, About, an area's first page) to This PC.
$('nav-up').addEventListener('click', () => {
  if (route.view === 'folder') go(parentOf(route.path));
  else if (route.view === 'dev') { if (route.cat || route.group) location.hash = '#/dev'; else go(null); }
  else if (route.view === 'games') { if (route.cat || route.drive || route.game) location.hash = '#/games'; else go(null); }
  else if (route.view === 'settings' || route.view === 'about') go(null);
});
// Home, beside Up, goes to This PC from wherever the page is, at its top.
$('nav-home').addEventListener('click', () => { go(null); $('home').scrollTop = 0; });
// The title bar fits itself again whenever the window's width changes (fitTitlebar); its height changing is its own doing.
let titleWidth = 0;
new ResizeObserver(() => {
  const w = document.querySelector('.titlebar').clientWidth;
  if (w !== titleWidth) { titleWidth = w; fitTitlebar(); }
}).observe(document.querySelector('.titlebar'));
$('settings-btn').append(icon('gear'));
$('settings-btn').addEventListener('click', () => { location.hash = route.view === 'settings' ? '#/' : '#/settings'; });
$('about-btn').append(icon('info'));
$('about-btn').addEventListener('click', () => { location.hash = route.view === 'about' ? '#/' : '#/about'; });
$('dev-nav-toggle').addEventListener('click', () => {
  const open = $('dev-nav').classList.toggle('open');
  $('dev-nav-toggle').setAttribute('aria-expanded', String(open));
});
$('games-nav-toggle').addEventListener('click', () => {
  const open = $('games-nav').classList.toggle('open');
  $('games-nav-toggle').setAttribute('aria-expanded', String(open));
});
$('navpane-toggle').addEventListener('click', () => {
  const open = $('navpane').classList.toggle('open');
  $('navpane-toggle').setAttribute('aria-expanded', String(open));
});
$('scan-now').addEventListener('click', scanNow);
// A tab coming back into view tells the agent at once, so a scan running in the background speeds up.
document.addEventListener('visibilitychange', () => { if (document.visibilityState === 'visible') refresh(); });
setupFolderMenu();
if (route.view === 'folder') expanded.set(key(route.path), route.path);
refresh(true);
