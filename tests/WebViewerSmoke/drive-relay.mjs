// Relay smoke for the Pro Workbench viewer served by the Go router at /viewer/.
//
// Starts the real router (PIXELWIZARD_ROUTER_EXE, a built router binary), then RelayHost: a test-only
// C# host that registers over /signal, prints the code, runs HostSession over WebRtcTransport and
// auto-approves (in that test host only). Headless Chromium opens /viewer/, types the code, and the
// script asserts that a frame renders from the media-jpeg channel and that the channel stays open.
//
// Does not cover: H.264 (headless Chromium's decoder support varies), TURN/relay-forced paths, remote
// networks, drawing/freeze/bookmark round trips (those are unit-tested in router-server/viewer/tests).
// Does not change or replace drive.mjs.
import { chromium } from 'playwright';
import { spawn } from 'node:child_process';
import net from 'node:net';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const hostProject = path.join(__dirname, 'RelayHost', 'RelayHost.csproj');
const routerExe = process.env.PIXELWIZARD_ROUTER_EXE;

function fail(msg) {
  console.error('[relay-smoke] FAIL:', msg);
  process.exitCode = 1;
}

function freePort() {
  return new Promise((resolve, reject) => {
    const s = net.createServer();
    s.listen(0, '127.0.0.1', () => { const { port } = s.address(); s.close(() => resolve(port)); });
    s.on('error', reject);
  });
}

async function waitHealth(port, ms) {
  const until = Date.now() + ms;
  while (Date.now() < until) {
    try { if ((await fetch(`http://127.0.0.1:${port}/health`)).ok) return; } catch { /* not up yet */ }
    await new Promise((r) => setTimeout(r, 100));
  }
  throw new Error('router /health did not answer');
}

let router, host, browser;
try {
  if (!routerExe) throw new Error('PIXELWIZARD_ROUTER_EXE is not set (path to the built router binary)');
  const port = await freePort();
  router = spawn(routerExe, [], { env: { ...process.env, PORT: String(port), RATE_LIMIT_MAX: '1000', SIGNAL_ALLOWED_ORIGINS: `http://127.0.0.1:${port}` }, stdio: ['ignore', 'inherit', 'inherit'] });
  await waitHealth(port, 30_000);
  console.log('[relay-smoke] router up on', port);

  host = spawn('dotnet', ['run', '--project', hostProject, '-c', 'Release', '--', String(port)], { stdio: ['ignore', 'pipe', 'inherit'] });
  let code = null;
  const codePromise = new Promise((resolve, reject) => {
    const t = setTimeout(() => reject(new Error('host did not print CODE within 120s')), 120_000);
    host.stdout.on('data', (chunk) => {
      const text = chunk.toString();
      process.stdout.write('[host] ' + text);
      const m = code === null && text.match(/CODE ([A-Z0-9]{6})/);
      if (m) { code = m[1]; clearTimeout(t); resolve(code); }
    });
    host.on('exit', (c) => { if (code === null) { clearTimeout(t); reject(new Error(`host exited early with ${c}`)); } });
  });
  await codePromise;

  browser = await chromium.launch({ headless: true });
  const page = await browser.newPage();
  page.on('console', (msg) => console.log('[browser]', msg.text()));
  page.on('pageerror', (e) => console.log('[browser pageerror]', e.message));
  await page.goto(`http://127.0.0.1:${port}/viewer/`);
  await page.fill('#code-input', code);
  await page.click('#connect-button');

  await page.waitForFunction(() => document.body.dataset.media === 'jpeg' && Number(document.body.dataset.frames) > 0, null, { timeout: 45_000 });
  console.log('[relay-smoke] a frame rendered');
  // Let more frames flow, then check the channel is still open.
  const before = Number(await page.evaluate(() => document.body.dataset.frames));
  await page.waitForTimeout(2000);
  const state = await page.evaluate(() => ({ ch: document.body.dataset.mediaChannel, frames: Number(document.body.dataset.frames), phase: document.body.dataset.phase }));
  if (state.ch !== 'open') throw new Error(`media-jpeg channel is ${state.ch}, expected open`);
  if (state.frames < before) throw new Error('frame counter went backwards');
  console.log('[relay-smoke] PASS: frame rendered, media-jpeg open, phase', state.phase, 'frames', state.frames);
} catch (err) {
  fail(err.message);
} finally {
  if (browser) await browser.close();
  if (host) host.kill();
  if (router) router.kill();
  process.exit(process.exitCode ?? 0);
}
