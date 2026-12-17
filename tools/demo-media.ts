/**
 * Pictures and a walkthrough video of Heiward as a customer sees it, for showing the product (a portfolio, a site, a
 * talk): made again whenever the page changes. Modelled on Manor's tools/demo-media.ts.
 *
 *   node tools/demo-media.ts [shots] [video] --out <folder> [--shots-out <folder>] [--video-out <folder>]
 *                            [--media <folder>] [--ffmpeg <ffmpeg.exe>] [--hei <hei.dll>] [--no-build] [--only <name>...]
 *
 * The page is Heiward's demo (HEIWARD_DEMO=1, HEI.Agent\Demo): a made-up PC, STUDY-PC, with nothing of this PC's
 * drives, folders, names or Dev Drives, and nothing run on it (no scan, no cleanup: every POST is refused). It and Edge
 * (no window, a profile of its own) run from a folder of their own in the temp folder, removed at the end.
 *
 * shots: each of SHOTS (the home page, a folder of copies, look-alikes, the Developer area), light and dark (<name>-light.png and <name>-dark.png), a WIDTH × HEIGHT window at SCALE times
 * the pixels (2400 × 1500).
 *
 * video: the walkthrough (tour, below), about 50 seconds: a trip's look-alike photos, the duplicates, the video copies
 * on the USB drive (a family video backed up from the old laptop, and a film's 720p copy), a folder of phone backups to
 * clean up, the Dev Drives card and what it wins back at the next restart, and the Developer area. Recorded from Edge's
 * screencast (VIDEO_W × VIDEO_H laid out, at VIDEO_SCALE times the pixels: 1920 × 1080) and made an H.264 MP4 by ffmpeg
 * (heiward-walkthrough.mp4, 30 frames a second, no sound, its index at the front so it starts at once on a site), with
 * its poster, a frame of its opening (heiward-walkthrough.jpg). A pointer drawn in the page shows where each click lands;
 * nothing else is drawn on the page. ffmpeg needs an H.264 encoder: libx264, or Media Foundation's h264_mf.
 *
 * --media: real pictures for the sets' thumbnails in place of the drawn ones (PICTURES, below; HEIWARD_DEMO_PICTURES),
 * made by ffmpeg from a folder of freely licensed files, none of them anyone's own:
 *   - the CC0 photos of HEI.Benchmarks/Lookalike/commons-set.json that PICTURES names, as <series>-<shot>.jpg (as
 *     make-edits.py's originals folder has them; Wikimedia Commons' 1280-pixel copies are enough);
 *   - movie.<ext>: Big Buck Bunny's trailer (https://commons.wikimedia.org/wiki/File:Big_Buck_Bunny_Trailer_1080p.ogv,
 *     (c) Blender Foundation, www.bigbuckbunny.org, CC BY 3.0: a page that shows its frames credits it);
 *   - home.<ext>: waves on a beach (https://commons.wikimedia.org/wiki/File:Sunny_waves_at_Cattle_Point_(40789227201).webm,
 *     public domain).
 * Without it, every thumbnail is the picture Heiward's art draws.
 *
 * Neither named: both. --only takes shots' names. hei: HEI.Agent built in Release (dotnet build) and run with dotnet,
 * unless --hei names a hei.dll (or hei.exe), or --no-build uses the last build. Needs Microsoft Edge, Node 22.4 or later
 * and the .NET SDK.
 */
import { spawn, spawnSync, type ChildProcess } from 'node:child_process';
import { existsSync, mkdirSync, mkdtempSync, readFileSync, readdirSync, realpathSync, rmSync, statSync, writeFileSync } from 'node:fs';
import net from 'node:net';
import os from 'node:os';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const root = path.dirname(path.dirname(fileURLToPath(import.meta.url)));
const project = path.join(root, 'HEI.Agent', 'HEI.Agent.csproj');

/** The pictures' window: a wide desktop, drawn at SCALE times the pixels. */
const WIDTH = 1600;
const HEIGHT = 1000;
const SCALE = 1.5;
/** The video's window, drawn at VIDEO_SCALE times the pixels: 1920 × 1080, its words big enough to read on a site. */
const VIDEO_W = 1280;
const VIDEO_H = 720;
const VIDEO_SCALE = 1.5;
const FPS = 30;
const VIDEO = 'heiward-walkthrough';

/** The made-up PC's folder of phone backups, with the most copies to clean up. */
const BACKUP_2024 = 'C:\\Users\\alex\\Pictures\\Phone backup\\2024';
/** Its trip photos, with look-alikes: shots taken moments apart, which the AI model finds. */
const TRIP = 'D:\\Photos\\2024\\Germany';

/**
 * The real pictures (--media): each picture the demo asks for (HEI.Agent/Demo/DemoWorld.cs names them), from which of
 * the folder's files, and how: a frame `at` seconds into a video, an ffmpeg filter (an edit, a crop, a mirror image).
 * A trip's look-alikes are shots of one moment from one photographer, and where a series has only two, a crop of one;
 * an edit is the photo warmer; the plain copies' photos are the rest, and mirror images of the trip's for more.
 */
const CROP = 'crop=iw*0.78:ih*0.78';
const WARM = 'colorbalance=rs=0.16:gs=0.03:bs=-0.16:rm=0.1:bm=-0.1';
/** A phone's 4:3 (or 3:4, held upright) from the middle of a wider picture: as the copies' sizes say. */
const PHONE = "crop=w='if(gte(iw,ih),min(iw,ih*4/3),min(iw,ih*3/4))':h='if(gte(iw,ih),min(ih,iw*3/4),min(ih,iw*4/3))'";
export const PICTURES: Record<string, { from: string; at?: number; vf?: string }> = {
  'trip-1-1': { from: 's074-1' }, 'trip-1-2': { from: 's074-2' }, 'trip-1-3': { from: 's074-2', vf: CROP },
  'trip-2-1': { from: 's039-1' }, 'trip-2-2': { from: 's039-2' }, 'trip-2-3': { from: 's039-2', vf: CROP },
  'trip-3-1': { from: 's021-1' }, 'trip-3-2': { from: 's021-2' }, 'trip-3-3': { from: 's021-3' },
  'trip-4-1': { from: 's030-1' }, 'trip-4-2': { from: 's030-2' }, 'trip-4-3': { from: 's030-3' },
  'trip-5-1': { from: 's026-1' }, 'trip-5-2': { from: 's026-2' }, 'trip-5-3': { from: 's026-1', vf: CROP },
  'trip-6-1': { from: 's079-1' }, 'trip-6-2': { from: 's079-2' }, 'trip-6-3': { from: 's079-2', vf: CROP },
  'edit-1-1': { from: 's012-3', vf: PHONE }, 'edit-1-2': { from: 's012-3', vf: `${PHONE},${WARM}` },
  'edit-2-1': { from: 's121-1', vf: PHONE }, 'edit-2-2': { from: 's121-1', vf: `${PHONE},${WARM}` },
  'moment-1': { from: 's081-1' }, 'moment-2': { from: 's081-2' },
  ...Object.fromEntries([
    { from: 's057-2' }, { from: 's012-1' }, { from: 's097-1' }, { from: 's039-3' }, { from: 's057-3' }, { from: 's012-2' },
    { from: 's097-3' }, { from: 's057-1' }, { from: 's097-2' }, { from: 's021-1', vf: 'hflip' }, { from: 's030-3', vf: 'hflip' },
    { from: 's074-1', vf: `hflip,${CROP}` }, { from: 's081-2', vf: 'hflip' }, { from: 's026-2', vf: 'hflip' },
    { from: 's079-1', vf: 'hflip' }, { from: 's030-1', vf: `hflip,${CROP}` }, { from: 's021-3', vf: `hflip,${CROP}` }, { from: 's121-2' },
  ].map((p, i) => [`photo-${i + 1}`, { ...p, vf: [p.vf, PHONE].filter(Boolean).join(',') }])),
  movie: { from: 'movie', at: 16.5 },
  'home-1': { from: 'home', at: 0.5 }, 'home-2': { from: 'home', at: 5.5, vf: 'hflip' }, 'home-3': { from: 'home', at: 9.5, vf: CROP },
  'home-4': { from: 'home', at: 15.3 },
};

/** The thumbnails' size: as big as the review page shows them, at the windows' scale. */
const THUMB = 480;

/** A picture: where the page opens, the home tab it shows, when it's ready, and how far down it's scrolled. */
interface Shot {
  name: string;
  hash: string;
  tab?: 'drives' | 'copies' | 'dev' | 'history';
  /** An expression true once the page shows what the picture needs. */
  ready: string;
  /** An expression giving how far down to scroll the view, in the page's pixels (none: the top). */
  scroll?: string;
}

/** The home page drawn: its tiles, the drives, the Dev Drives card. */
const HOME_READY = "document.querySelectorAll('#tiles .tile').length >= 5 && document.querySelectorAll('#drives .drive, #drives > *').length >= 3 && !document.getElementById('devdrives').classList.contains('hidden')";
/** The thumbnails in view are in: at least `n` (a set's two, in the video's smaller window). */
const THUMBS_IN = (n: number) => `(() => { const shown = [...document.querySelectorAll('img.thumb')].filter((i) => i.getBoundingClientRect().top < innerHeight); return shown.length >= ${n} && shown.every((i) => i.complete && i.naturalWidth > 0); })()`;
const THUMBS_READY = THUMBS_IN(4);
/** What scrolls in the view shown: the home page (and Settings) itself, or a split view's content beside its tree. */
const SCROLLER = "[...document.querySelectorAll('main.view')].map((v) => v.classList.contains('hidden') ? null : v.classList.contains('home') ? v : v.querySelector('.content')).find(Boolean)";
/** Where an element is in the view's scroller, less a margin: how far to scroll to show it at the top. */
const TOP = (selector: string, margin = 16) =>
  `((e, c) => e && c ? e.getBoundingClientRect().top - c.getBoundingClientRect().top + c.scrollTop - ${margin} : 0)(document.querySelector(${JSON.stringify(selector)}), ${SCROLLER})`;

export const SHOTS: Shot[] = [
  { name: 'heiward-home', hash: '#/', tab: 'drives', ready: HOME_READY },
  // A folder of phone backups: copies of the Camera Roll, checked to clean up, the originals kept.
  { name: 'heiward-duplicates', hash: '#/f/' + encodeURIComponent(BACKUP_2024), ready: THUMBS_READY },
  // Look-alikes: shots taken moments apart, found by the AI model on the NPU, kept until you choose.
  { name: 'heiward-look-alikes', hash: '#/f/' + encodeURIComponent(TRIP), ready: THUMBS_READY },
  // The Developer area: the repositories, their pull requests, and what the tools recreate.
  { name: 'heiward-developer', hash: '#/dev', ready: "/garden-planner/.test(document.body.innerText) && /Ready to merge/.test(document.body.innerText)" },
];

// ————— Arguments —————

const args = process.argv.slice(2);
const VALUED = ['--out', '--shots-out', '--video-out', '--media', '--ffmpeg', '--only', '--hei'];
const flag = (name: string) => args.flatMap((a, i) => (a === name && args[i + 1] ? [args[i + 1]] : []));
const words = args.filter((a, i) => !a.startsWith('--') && !VALUED.includes(args[i - 1]));
const out = flag('--out')[0];
const shotsOut = flag('--shots-out')[0] ?? out;
const videoOut = flag('--video-out')[0] ?? out;
const only = flag('--only');
const media = flag('--media')[0];

// ————— Small things —————

const sleep = (ms: number) => new Promise((r) => setTimeout(r, ms));

export const freePort = () =>
  new Promise<number>((resolve, reject) => {
    const s = net.createServer();
    s.once('error', reject);
    s.listen(0, '127.0.0.1', () => {
      const { port } = s.address() as net.AddressInfo;
      s.close(() => resolve(port));
    });
  });

export async function until<T>(what: string, ms: number, check: () => Promise<T | null | undefined | false>): Promise<T> {
  const end = Date.now() + ms;
  for (;;) {
    const v = await Promise.race([check().catch(() => null), sleep(5000).then(() => null)]);
    if (v) return v;
    if (Date.now() > end) throw new Error(`${what} didn't happen within ${Math.round(ms / 1000)} s`);
    await sleep(250);
  }
}

const alive = (child: ChildProcess) => !!child.pid && child.exitCode === null && child.signalCode === null;

function exited(child: ChildProcess, ms: number): Promise<boolean> {
  if (!alive(child)) return Promise.resolve(true);
  return new Promise((resolve) => {
    const done = () => {
      clearTimeout(timer);
      resolve(true);
    };
    const timer = setTimeout(() => {
      child.off('exit', done);
      resolve(false);
    }, ms);
    child.once('exit', done);
  });
}

/** A process and every process it started, ended, and waited for. */
async function stopTree(child: ChildProcess) {
  if (alive(child) && process.platform === 'win32') spawnSync('taskkill', ['/PID', String(child.pid), '/T', '/F'], { stdio: 'ignore', windowsHide: true });
  if (!(await exited(child, 5000))) {
    child.kill('SIGKILL');
    await exited(child, 5000);
  }
}

function run(exe: string, argv: string[], cwd = root): string {
  const r = spawnSync(exe, argv, { cwd, encoding: 'utf8', windowsHide: true, maxBuffer: 64 * 1024 * 1024 });
  if (r.error) throw new Error(`${exe} couldn't run: ${r.error.message}`);
  if (r.status !== 0) throw new Error(`${path.basename(exe)} failed (${r.status}): ${(r.stderr || r.stdout).trim().split(/\r?\n/).slice(-6).join('\n')}`);
  return r.stdout;
}

// ————— Heiward's demo —————

/** The hei.dll to run: --hei's, or HEI.Agent built in Release now (or as last built, with --no-build). */
function heiDll(): string {
  const asked = flag('--hei')[0];
  if (asked) return path.resolve(asked);
  if (!args.includes('--no-build')) {
    console.log('Building HEI.Agent (Release)…');
    run('dotnet', ['build', project, '-c', 'Release', '-nologo', '-v', 'q']);
  }
  const found: { file: string; at: number }[] = [];
  const walk = (dir: string) => {
    if (!existsSync(dir)) return;
    for (const name of readdirSync(dir)) {
      const p = path.join(dir, name);
      if (statSync(p).isDirectory()) walk(p);
      else if (name === 'hei.dll') found.push({ file: p, at: statSync(p).mtimeMs });
    }
  };
  walk(path.join(root, 'HEI.Agent', 'bin', 'Release'));
  if (!found.length) throw new Error('No Release build of HEI.Agent: run without --no-build, or give --hei <hei.dll>.');
  return found.sort((a, b) => b.at - a.at)[0].file;
}

const pages = new Set<ChildProcess>();

/** Heiward's demo on a free port, its data folder in `work`: its page's address once its ping says it's the demo. */
async function startDemo(dll: string, work: string, pictures?: string): Promise<{ url: string; child: ChildProcess }> {
  const port = await freePort();
  const temp = path.join(work, 'hei');
  mkdirSync(temp, { recursive: true });
  const [exe, argv] = dll.toLowerCase().endsWith('.exe') ? [dll, []] : ['dotnet', [dll]];
  const child = spawn(exe, [...argv, 'serve', '--no-browser', '--port', String(port)], {
    cwd: root,
    env: { ...process.env, HEIWARD_DEMO: '1', TEMP: temp, TMP: temp, ...(pictures ? { HEIWARD_DEMO_PICTURES: pictures } : {}) },
    stdio: 'ignore',
    windowsHide: true,
  });
  pages.add(child);
  const url = `http://heiward.localhost:${port}`;
  try {
    await until(`Heiward's demo coming up on port ${port}`, 60_000, async () => {
      const r = await fetch(`http://127.0.0.1:${port}/api/ping`, { headers: { Host: `heiward.localhost:${port}` }, signal: AbortSignal.timeout(2000) });
      return r.ok && ((await r.json()) as { demo?: boolean }).demo === true;
    });
  } catch (e) {
    await stopDemo(child);
    throw e;
  }
  return { url, child };
}

async function stopDemo(child: ChildProcess) {
  await stopTree(child);
  pages.delete(child);
}

/** The real pictures (PICTURES) made from --media's files into `work`\pictures, by ffmpeg: that folder. */
function preparePictures(ffmpeg: string, from: string, work: string): string {
  const dir = path.join(work, 'pictures');
  mkdirSync(dir, { recursive: true });
  const files = readdirSync(from);
  const source = (name: string) => {
    const file = files.find((f) => path.parse(f).name.toLowerCase() === name.toLowerCase());
    if (!file) throw new Error(`--media has no ${name}.* (${from}): see the top of tools/demo-media.ts for what it holds.`);
    return path.join(from, file);
  };
  for (const [name, p] of Object.entries(PICTURES)) {
    const fit = `scale=w='min(${THUMB},iw)':h='min(${THUMB},ih)':force_original_aspect_ratio=decrease`;
    run(ffmpeg, ['-y', '-hide_banner', '-loglevel', 'error', ...(p.at !== undefined ? ['-ss', String(p.at)] : []), '-i', source(p.from),
      '-frames:v', '1', '-vf', [p.vf, fit].filter(Boolean).join(','), '-q:v', '3', path.join(dir, `${name}.jpg`)]);
  }
  console.log(`${Object.keys(PICTURES).length} real pictures from ${from}`);
  return dir;
}

// ————— Edge, by its DevTools protocol —————

function edgeExe(): string {
  for (const base of [process.env['ProgramFiles(x86)'], process.env.ProgramFiles, process.env.LOCALAPPDATA]) {
    const exe = base && path.join(base, 'Microsoft', 'Edge', 'Application', 'msedge.exe');
    if (exe && existsSync(exe)) return exe;
  }
  throw new Error("Microsoft Edge isn't on this PC: it takes the pictures.");
}

type Json = Record<string, unknown>;
class Edge {
  private ws!: WebSocket;
  private next = 1;
  private waiting = new Map<number, { resolve: (v: Json) => void; reject: (e: Error) => void }>();
  private listeners = new Set<(method: string, params: Json, session?: string) => void>();
  private child!: ChildProcess;

  async start(profile: string) {
    this.child = spawn(edgeExe(), ['--headless=new', '--disable-gpu', '--hide-scrollbars', '--no-first-run', '--no-default-browser-check', '--force-color-profile=srgb', '--remote-debugging-port=0', `--user-data-dir=${profile}`, 'about:blank'], { stdio: 'ignore', windowsHide: true });
    const active = path.join(profile, 'DevToolsActivePort');
    const [port, at] = await until("Edge's DevTools port", 30_000, async () => existsSync(active) && readFileSync(active, 'utf8').trim().split(/\r?\n/).length >= 2 && readFileSync(active, 'utf8').trim().split(/\r?\n/));
    this.ws = new WebSocket(`ws://127.0.0.1:${port}${at}`);
    await new Promise<void>((resolve, reject) => {
      this.ws.onopen = () => resolve();
      this.ws.onerror = () => reject(new Error("Edge's DevTools didn't answer"));
    });
    this.ws.onclose = () => {
      for (const w of this.waiting.values()) w.reject(new Error('Edge closed'));
      this.waiting.clear();
    };
    this.ws.onmessage = (e) => {
      const m = JSON.parse(String(e.data)) as { id?: number; result?: Json; error?: { message: string }; method?: string; params?: Json; sessionId?: string };
      if (m.id !== undefined) {
        const w = this.waiting.get(m.id);
        this.waiting.delete(m.id);
        if (m.error) w?.reject(new Error(m.error.message));
        else w?.resolve(m.result ?? {});
      } else if (m.method) for (const l of this.listeners) l(m.method, m.params ?? {}, m.sessionId);
    };
  }

  send(method: string, params: Json = {}, sessionId?: string): Promise<Json> {
    const id = this.next++;
    return new Promise((resolve, reject) => {
      this.waiting.set(id, { resolve, reject });
      this.ws.send(JSON.stringify({ id, method, params, ...(sessionId ? { sessionId } : {}) }));
    });
  }

  on(l: (method: string, params: Json, session?: string) => void) {
    this.listeners.add(l);
    return () => this.listeners.delete(l);
  }

  /** A new tab, w by h at `scale` times the pixels, in the light or dark theme: its session. */
  async tab(w: number, h: number, scale: number, scheme: 'light' | 'dark'): Promise<string> {
    const { targetId } = (await this.send('Target.createTarget', { url: 'about:blank' })) as { targetId: string };
    const { sessionId } = (await this.send('Target.attachToTarget', { targetId, flatten: true })) as { sessionId: string };
    await this.send('Page.enable', {}, sessionId);
    await this.send('Runtime.enable', {}, sessionId);
    await this.send('Emulation.setDeviceMetricsOverride', { width: w, height: h, deviceScaleFactor: scale, mobile: false }, sessionId);
    await this.send('Emulation.setEmulatedMedia', { features: [{ name: 'prefers-color-scheme', value: scheme }, { name: 'prefers-reduced-motion', value: 'no-preference' }] }, sessionId);
    return sessionId;
  }

  async go(session: string, url: string) {
    const loaded = new Promise<void>((resolve) => {
      const off = this.on((m, _p, s) => {
        if (s === session && m === 'Page.loadEventFired') {
          off();
          resolve();
        }
      });
    });
    await this.send('Page.navigate', { url }, session);
    await Promise.race([loaded, sleep(30_000)]);
  }

  async eval<T>(session: string, expression: string): Promise<T> {
    const r = (await this.send('Runtime.evaluate', { expression, awaitPromise: true, returnByValue: true }, session)) as { result: { value: T }; exceptionDetails?: { exception?: { description?: string }; text: string } };
    if (r.exceptionDetails) throw new Error(r.exceptionDetails.exception?.description ?? r.exceptionDetails.text);
    return r.result.value;
  }

  async png(session: string): Promise<Buffer> {
    const r = (await this.send('Page.captureScreenshot', { format: 'png' }, session)) as { data: string };
    return Buffer.from(r.data, 'base64');
  }

  async close(session: string) {
    const { targetInfo } = (await this.send('Target.getTargetInfo', {}, session).catch(() => ({ targetInfo: null }))) as { targetInfo: { targetId: string } | null };
    if (targetInfo) await this.send('Target.closeTarget', { targetId: targetInfo.targetId }).catch(() => {});
  }

  /** Edge closed by its own Browser.close (which ends its renderers and writes its profile out), and its process gone. */
  async quit() {
    if (!this.child) return;
    const open = this.ws?.readyState === WebSocket.OPEN;
    if (open) await Promise.race([this.send('Browser.close').catch(() => {}), exited(this.child, 5000)]);
    try {
      this.ws?.close();
    } catch {
      // Gone already.
    }
    if (!(await exited(this.child, open ? 10_000 : 0))) {
      this.child.kill('SIGKILL');
      await exited(this.child, 5000);
    }
  }
}

/** The processes whose command line names `folder` (Edge's browser, renderers and helpers name their profile): what holds it. */
function holding(folder: string): number[] {
  if (process.platform !== 'win32') return [];
  const table = spawnSync('powershell.exe', ['-NoProfile', '-NonInteractive', '-Command', "Get-CimInstance Win32_Process | ForEach-Object { \"{0}`t{1}\" -f $_.ProcessId, ($_.CommandLine -replace '[\\r\\n]+', ' ') }"], { encoding: 'utf8', windowsHide: true, timeout: 30_000 }).stdout ?? '';
  const name = path.win32.normalize(folder).replace(/\\+$/, '').toLowerCase();
  const pids: number[] = [];
  for (const line of table.split(/\r?\n/)) {
    const tab = line.indexOf('\t');
    const pid = Number(line.slice(0, tab));
    if (tab > 0 && Number.isInteger(pid) && pid > 0 && pid !== process.pid && line.slice(tab + 1).replace(/\//g, '\\').toLowerCase().includes(name)) pids.push(pid);
  }
  return pids;
}

/** Waits, 15 seconds at most, until nothing holds `folder`, and ends what still does then. */
async function letGo(folder: string) {
  const end = Date.now() + 15_000;
  for (let left = holding(folder); left.length; left = holding(folder)) {
    if (Date.now() >= end) {
      for (const pid of left) {
        try {
          process.kill(pid, 'SIGKILL');
        } catch {
          // Gone in the meantime.
        }
      }
      await sleep(500);
      return;
    }
    await sleep(250);
  }
}

/** The run's folder removed, trying again for some seconds while Edge's helpers let go of it: why not, if it couldn't be. */
function remove(folder: string): string | null {
  try {
    rmSync(folder, { recursive: true, force: true, maxRetries: 20, retryDelay: 500 });
    return existsSync(folder) ? 'it is still there' : null;
  } catch (e) {
    return (e as Error).message;
  }
}

/** The page loaded on `hash`, the home tab shown, ready by `check`, its fonts and pictures in, and a moment for its last paint. */
async function ready(edge: Edge, session: string, url: string, s: Pick<Shot, 'hash' | 'tab' | 'ready'>) {
  await edge.go(session, url + '/' + s.hash);
  if (s.tab) await until(`the ${s.tab} tab`, 30_000, () => edge.eval<boolean>(session, `(() => { const t = document.getElementById('tab-${s.tab}'); if (!t) return false; t.click(); return t.getAttribute('aria-selected') === 'true'; })()`));
  await until(`${s.hash} ready (${s.ready})`, 30_000, () => edge.eval<boolean>(session, `!!(${s.ready})`));
  // Fonts, and the pictures in view (a lazy one below never loads): a few seconds at most.
  await edge.eval(session, "Promise.race([Promise.all([document.fonts.ready, ...[...document.images].filter((i) => i.getBoundingClientRect().top < innerHeight && !i.complete).map((i) => i.decode().catch(() => {}))]), new Promise((r) => setTimeout(r, 8000))]).then(() => true)");
  await sleep(900);
}

// ————— The pictures —————

async function shots(edge: Edge, url: string, dir: string) {
  const chosen = only.length ? SHOTS.filter((s) => only.includes(s.name)) : SHOTS;
  if (!chosen.length) throw new Error(`no such picture: ${only.join(', ')} (${SHOTS.map((s) => s.name).join(', ')})`);
  for (const s of chosen)
    for (const scheme of ['light', 'dark'] as const) {
      const session = await edge.tab(WIDTH, HEIGHT, SCALE, scheme);
      try {
        await ready(edge, session, url, s);
        if (s.scroll) {
          await edge.eval(session, `(() => { (${SCROLLER}).scrollTo(0, Math.max(0, ${s.scroll})); return true; })()`);
          await sleep(700);
        }
        const png = await edge.png(session);
        const file = path.join(dir, `${s.name}-${scheme}.png`);
        writeFileSync(file, png);
        console.log(`${path.basename(file)}: ${WIDTH * SCALE} × ${HEIGHT * SCALE}, ${Math.round(png.length / 1024)} KB`);
      } finally {
        await edge.close(session);
      }
    }
}

// ————— The video —————

/** The pointer drawn in the page, over everything, that moves to each click. */
const POINTER = `(() => {
  if (document.getElementById('demo-pointer')) return true;
  const p = document.createElement('div');
  p.id = 'demo-pointer';
  p.innerHTML = '<svg width="30" height="30" viewBox="0 0 30 30" aria-hidden="true"><path d="M6 3 L6 24 L11.5 19 L15.2 27.2 L19 25.6 L15.4 17.6 L22.6 17.2 Z" fill="#fff" stroke="#1b1b1f" stroke-width="1.7" stroke-linejoin="round"/></svg>';
  Object.assign(p.style, { position: 'fixed', left: '${VIDEO_W * 0.62}px', top: '${VIDEO_H * 0.58}px', width: '30px', height: '30px', margin: '-4px 0 0 -6px', zIndex: '2147483647', pointerEvents: 'none', transition: 'left 0.8s cubic-bezier(.45,0,.2,1), top 0.8s cubic-bezier(.45,0,.2,1)', filter: 'drop-shadow(0 2px 3px rgba(0,0,0,.35))' });
  document.documentElement.appendChild(p);
  return true;
})()`;

interface Frame {
  file: string;
  /** When Edge drew it, by Edge's clock (seconds). */
  at: number;
  /** When it came, by this process's clock. */
  got: number;
}

/** Edge's screencast of one tab, frame by frame, to `dir`. */
class Recording {
  frames: Frame[] = [];
  private off: () => void = () => {};
  started = 0;
  ended = 0;
  private edge: Edge;
  private session: string;
  private dir: string;
  constructor(edge: Edge, session: string, dir: string) {
    this.edge = edge;
    this.session = session;
    this.dir = dir;
  }

  async start() {
    mkdirSync(this.dir, { recursive: true });
    this.off = this.edge.on((m, p, s) => {
      if (s !== this.session || m !== 'Page.screencastFrame') return;
      const { data, sessionId, metadata } = p as { data: string; sessionId: number; metadata: { timestamp?: number } };
      const file = path.join(this.dir, `f${String(this.frames.length).padStart(5, '0')}.jpg`);
      writeFileSync(file, Buffer.from(data, 'base64'));
      const got = Date.now() / 1000;
      this.frames.push({ file, at: metadata.timestamp ?? got, got });
      void this.edge.send('Page.screencastFrameAck', { sessionId }, this.session).catch(() => {});
    });
    this.started = Date.now() / 1000;
    await this.edge.send('Page.startScreencast', { format: 'jpeg', quality: 92, maxWidth: VIDEO_W * VIDEO_SCALE, maxHeight: VIDEO_H * VIDEO_SCALE, everyNthFrame: 1 }, this.session);
  }

  async stop() {
    this.ended = Date.now() / 1000;
    await this.edge.send('Page.stopScreencast', {}, this.session).catch(() => {});
    this.off();
  }

  /** The video's frames, FPS a second from the recording's start to its end: for each, the frame on screen then. */
  timeline(): string[] {
    const frames = this.frames;
    if (!frames.length) throw new Error('the screencast drew no frames');
    const offset = Math.min(...frames.map((f) => f.got - f.at));
    const shown = frames.map((f) => Math.max(f.at + offset, this.started));
    const list: string[] = [];
    let i = 0;
    for (let t = this.started; t < this.ended; t += 1 / FPS) {
      while (i + 1 < frames.length && shown[i + 1] <= t) i++;
      list.push(frames[i].file);
    }
    return list;
  }
}

/** What the tour does on the page: point and click, scroll, wait. */
class Guide {
  private edge: Edge;
  private session: string;
  constructor(edge: Edge, session: string) {
    this.edge = edge;
    this.session = session;
  }

  eval<T>(expression: string) {
    return this.edge.eval<T>(this.session, expression);
  }

  hold(ms: number) {
    return sleep(ms);
  }

  /** The middle of the first element `selector` matches whose text matches `text` (if given), in the window's pixels. */
  private async where(selector: string, text?: RegExp, beside = false): Promise<{ x: number; y: number }> {
    return until(`${selector}${text ? ` (${text})` : ''} on the page`, 10_000, () =>
      this.eval<{ x: number; y: number } | null>(`(() => {
        const t = ${text ? text.toString() : 'null'};
        const e = [...document.querySelectorAll(${JSON.stringify(selector)})].find((e) => e.getClientRects().length && (!t || t.test(e.textContent)));
        if (!e) return null;
        e.scrollIntoView({ block: 'nearest', inline: 'nearest' });
        const r = e.getBoundingClientRect();
        return ${beside ? "{ x: r.left - 22, y: r.top + 12 }" : "{ x: r.left + Math.min(r.width / 2, 60), y: r.top + r.height / 2 }"};
      })()`),
    );
  }

  /** The pointer moved to (x, y), at its pace, and the mouse with it: what it hovers is what it points at. */
  async point(x: number, y: number) {
    await this.eval(POINTER);
    await this.eval(`(() => { const p = document.getElementById('demo-pointer'); p.style.left = '${x}px'; p.style.top = '${y}px'; return true; })()`);
    await sleep(900);
    await this.edge.send('Input.dispatchMouseEvent', { type: 'mouseMoved', x, y }, this.session);
  }

  /** The pointer beside the element's first line, without a click, off its words: what the person reads next. */
  async show(selector: string, text?: RegExp) {
    const { x, y } = await this.where(selector, text, true);
    await this.point(x, y);
  }

  /** The pointer to the element, a click there as a person's would be, and a moment for what it opens. */
  async click(selector: string, text?: RegExp, after = 900) {
    const { x, y } = await this.where(selector, text);
    await this.point(x, y);
    await this.eval(`(() => { const p = document.getElementById('demo-pointer'); p.animate([{ transform: 'scale(1)' }, { transform: 'scale(0.82)' }, { transform: 'scale(1)' }], { duration: 260 }); return true; })()`);
    for (const type of ['mousePressed', 'mouseReleased']) await this.edge.send('Input.dispatchMouseEvent', { type, x, y, button: 'left', clickCount: 1 }, this.session);
    await sleep(after);
  }

  /** The view's scroller scrolled smoothly to `y` (an expression, in the page's pixels) over `ms`. */
  async scroll(y: string, ms = 1400) {
    await this.eval(`new Promise((done) => {
      const c = ${SCROLLER};
      const from = c.scrollTop, to = Math.max(0, Math.min(${y}, c.scrollHeight - c.clientHeight)), start = performance.now();
      const ease = (t) => (t < 0.5 ? 4 * t * t * t : 1 - Math.pow(-2 * t + 2, 3) / 2);
      const step = (now) => { const t = Math.min(1, (now - start) / ${ms}); c.scrollTo(0, from + (to - from) * ease(t)); t < 1 ? requestAnimationFrame(step) : done(true); };
      requestAnimationFrame(step);
    })`);
  }

  /** Waits until the expression is true. */
  until(what: string, check: string, ms = 15_000) {
    return until(what, ms, () => this.eval<boolean>(`!!(${check})`));
  }
}

/** The `n`th set's card in the view shown, at the top of its scroller, less a margin. */
const CARD = (n: number, margin = 16) =>
  `((c) => { const e = [...document.querySelectorAll('main.view:not(.hidden) .card')].filter((e) => e.querySelector('img.thumb'))[${n}]; return e && c ? e.getBoundingClientRect().top - c.getBoundingClientRect().top + c.scrollTop - ${margin} : 0; })(${SCROLLER})`;

/** The view shown has `n` sets' cards, loaded or not. */
const CARDS = (n: number) => `document.querySelectorAll('main.view:not(.hidden) .card img.thumb').length >= ${n * 2}`;

/** The walkthrough, about 50 seconds. */
async function tour(g: Guide) {
  // Look-alikes: a trip's shots of one moment, found by the AI model on the NPU; nothing checked, the person picks.
  await g.hold(2400);
  await g.show('main.view:not(.hidden) .item .relation', /alike/);
  await g.hold(2600);
  await g.scroll(CARD(1), 1500);
  await g.until('the next sets\' thumbnails', THUMBS_IN(3));
  await g.hold(2000);
  // The duplicates: the folders where cleaning up frees the most.
  await g.click('#crumbs button, #crumbs a', /This PC/, 1000);
  await g.click('#tab-copies', undefined, 1300);
  // The old laptop's videos: a family video backed up there, and a film's 720p copy; the copies checked, the originals kept.
  await g.click('#hotspots .hotspot', /Old laptop.Videos/, 1200);
  // The folder view shows the look-alikes, as the trip's did last: its copies are a click away.
  await g.click('main.view:not(.hidden) .segmented button', /Copies to clean up/, 1000);
  await g.until('the videos\' sets', CARDS(2));
  await g.scroll(CARD(0), 1300);
  await g.until('the videos\' thumbnails', THUMBS_IN(2));
  await g.hold(2200);
  await g.scroll(CARD(1), 1400);
  await g.until('the film\'s thumbnails', THUMBS_IN(2));
  await g.show('main.view:not(.hidden) .item .relation', /Smaller copy/);
  await g.hold(2800);
  // A folder of phone backups: copies of the Camera Roll, checked; the originals kept.
  await g.click('#crumbs button, #crumbs a', /This PC/, 1000);
  await g.click('#hotspots .hotspot', /Phone backup.2024/, 1200);
  await g.until('the sets', CARDS(3));
  await g.until('the thumbnails', THUMBS_IN(2));
  await g.hold(2000);
  await g.scroll(CARD(2), 1600);
  await g.hold(1800);
  // Home: the Dev Drives tile opens its card: at the next restart or shutdown, about 14.2 GB comes back.
  await g.click('#crumbs button, #crumbs a', /This PC/, 1000);
  await g.until('the home page', HOME_READY);
  await g.click('#tiles .tile', /Dev Drives/, 1500);
  await g.scroll(TOP('#devdrives', 90), 1300);
  await g.hold(1000);
  await g.show('#devdrives li', /next restart or shutdown/);
  await g.hold(2600);
  // The Developer area: the repositories, their pull requests, and what the tools recreate.
  await g.scroll('0', 900);
  await g.click('#tab-dev', undefined, 1200);
  await g.hold(900);
  await g.click('#dev-card .btn', /Review/, 1200);
  await g.until('the Developer area', "/Ready to merge/.test(document.body.innerText)");
  await g.hold(2600);
  await g.scroll('innerHeight * 0.7', 1700);
  await g.hold(2600);
}

async function video(edge: Edge, url: string, work: string, dir: string, ffmpeg: string) {
  const session = await edge.tab(VIDEO_W, VIDEO_H, VIDEO_SCALE, 'light');
  try {
    await ready(edge, session, url, { hash: '#/f/' + encodeURIComponent(TRIP), ready: THUMBS_IN(3) });
    const rec = new Recording(edge, session, path.join(work, 'frames'));
    await rec.start();
    try {
      await tour(new Guide(edge, session));
    } finally {
      await rec.stop();
    }
    const mp4 = path.join(dir, `${VIDEO}.mp4`);
    await encode(ffmpeg, rec.timeline(), mp4);
    const poster = path.join(dir, `${VIDEO}.jpg`);
    run(ffmpeg, ['-y', '-hide_banner', '-loglevel', 'error', '-ss', '1.5', '-i', mp4, '-frames:v', '1', '-q:v', '2', poster]);
    const seconds = rec.ended - rec.started;
    console.log(`${path.basename(mp4)}: ${VIDEO_W * VIDEO_SCALE} × ${VIDEO_H * VIDEO_SCALE}, ${seconds.toFixed(1)} s, ${(statSync(mp4).size / 1024 ** 2).toFixed(1)} MB (${rec.frames.length} frames drawn)`);
    console.log(`${path.basename(poster)}: its poster, ${Math.round(statSync(poster).size / 1024)} KB`);
  } finally {
    await edge.close(session);
  }
}

/** The H.264 encoder this ffmpeg has, and how to ask it for a small file that keeps the page's words sharp. */
function h264(ffmpeg: string): string[] {
  const encoders = run(ffmpeg, ['-hide_banner', '-encoders']);
  if (/\slibx264\s/.test(encoders)) return ['-c:v', 'libx264', '-preset', 'slow', '-crf', '24', '-tune', 'stillimage'];
  if (/\sh264_mf\s/.test(encoders)) return ['-c:v', 'h264_mf', '-rate_control', 'quality', '-quality', '70', '-scenario', 'display_remoting'];
  throw new Error(`${ffmpeg} has no H.264 encoder (libx264 or h264_mf)`);
}

/** The frames (JPEG files, one for each of the video's frames, FPS a second) piped to ffmpeg, made an H.264 MP4. */
async function encode(ffmpeg: string, frames: string[], mp4: string) {
  const child = spawn(ffmpeg, ['-y', '-hide_banner', '-loglevel', 'error', '-f', 'image2pipe', '-framerate', String(FPS), '-c:v', 'mjpeg', '-i', '-', '-vf', `scale=${VIDEO_W * VIDEO_SCALE}:${VIDEO_H * VIDEO_SCALE}:flags=lanczos,format=yuv420p`, ...h264(ffmpeg), '-r', String(FPS), '-g', String(FPS * 4), '-an', '-movflags', '+faststart', mp4], { stdio: ['pipe', 'ignore', 'pipe'], windowsHide: true });
  let said = '';
  child.stderr.on('data', (c) => (said += c));
  const done = new Promise<number | null>((resolve, reject) => child.once('error', reject).once('close', resolve));
  let last = '';
  let bytes = Buffer.alloc(0);
  for (const file of frames) {
    if (file !== last) bytes = readFileSync((last = file));
    if (!child.stdin.write(bytes)) await new Promise<void>((resolve) => child.stdin.once('drain', resolve));
  }
  child.stdin.end();
  const code = await done;
  if (code !== 0) throw new Error(`${path.basename(ffmpeg)} failed (${code}): ${said.trim().split(/\r?\n/).slice(-6).join('\n')}`);
}

function ffmpegExe(): string {
  const asked = flag('--ffmpeg')[0];
  if (asked) return asked;
  const found = spawnSync(process.platform === 'win32' ? 'where' : 'which', ['ffmpeg'], { encoding: 'utf8', windowsHide: true }).stdout?.split(/\r?\n/)[0]?.trim();
  if (found) return found;
  throw new Error('No ffmpeg on the PATH: give one with --ffmpeg <ffmpeg.exe>.');
}

// ————— The run —————

async function main() {
  const makeShots = !words.length || words.includes('shots');
  const makeVideo = !words.length || words.includes('video');
  if ((makeShots && !shotsOut) || (makeVideo && !videoOut)) throw new Error('Say where the pictures go: --out <folder> (or --shots-out and --video-out).');
  const ffmpeg = makeVideo || media ? ffmpegExe() : '';
  if (makeVideo) h264(ffmpeg);
  const dll = heiDll();
  for (const dir of [makeShots && shotsOut, makeVideo && videoOut]) if (dir) mkdirSync(dir, { recursive: true });
  const work = mkdtempSync(path.join(os.tmpdir(), 'heiward-demo-media-'));
  const edge = new Edge();
  let end: Promise<void> | undefined;
  const finish = () =>
    (end ??= (async () => {
      for (const child of [...pages]) await stopDemo(child);
      await edge.quit();
      await letGo(work);
      const failed = remove(work);
      if (failed) console.error(`The run's folder in the temp folder couldn't be removed (${failed}): ${work}`);
    })());
  const interrupted = () => void finish().finally(() => process.exit(130));
  process.once('SIGINT', interrupted).once('SIGTERM', interrupted);
  try {
    const { url } = await startDemo(dll, work, media ? preparePictures(ffmpeg, media, work) : undefined);
    await edge.start(path.join(work, 'edge'));
    if (makeShots) await shots(edge, url, shotsOut!);
    if (makeVideo) await video(edge, url, work, videoOut!, ffmpeg);
  } finally {
    await finish();
    process.off('SIGINT', interrupted).off('SIGTERM', interrupted);
  }
}

if (process.argv[1] && realpathSync(path.resolve(process.argv[1])) === realpathSync(fileURLToPath(import.meta.url))) {
  main().catch((e: Error) => {
    console.error(e.message);
    process.exit(1);
  });
}
