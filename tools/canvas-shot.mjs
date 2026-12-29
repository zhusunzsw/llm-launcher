#!/usr/bin/env node
// Capture a web page (for example an Open Artifacts canvas board) with local Chromium via CDP.
// Node 22+ is required (global WebSocket and fetch). Zero npm dependencies.

import { spawn, spawnSync } from 'node:child_process';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import net from 'node:net';
import crypto from 'node:crypto';

const HELP = [
  'Usage: node tools/canvas-shot.mjs --url <url> --out <png> [options]',
  '',
  'Options:',
  '  --url <url>             Page URL to capture (required)',
  '  --out <png>             Output PNG path (required)',
  '  --width <px>            Viewport width (default 1800)',
  '  --height <px>           Viewport height (default 1100)',
  '  --scale <n>             Device scale factor (default 1)',
  '  --settle-ms <ms>        Wait after load/before capture (default 2500)',
  '  --timeout-ms <ms>       Navigation and CDP timeout (default 20000)',
  '  --selector <css>        Clip capture to the first matching element',
  '  --full-page             Capture the full scrollable page instead of viewport',
  '  --chrome <path>         Chromium/Chrome executable (or CHROME_PATH)',
  '  --help                  Show this help',
  '',
  'Output: one JSON object on stdout. Errors: JSON on stderr with exit code 1.'
].join('\n');

function fail(message) {
  throw new Error(message);
}

function sleep(ms) {
  return new Promise((resolve) => setTimeout(resolve, ms));
}

function parsePositiveNumber(value, name, integerOnly) {
  const number = Number(value);
  if (!Number.isFinite(number) || number <= 0 || (integerOnly && !Number.isInteger(number))) {
    fail('Invalid --' + name + ' value: ' + value);
  }
  return number;
}

function parseArgs(argv) {
  const opts = {
    url: '', out: '', width: 1800, height: 1100, scale: 1, settleMs: 2500,
    timeoutMs: 20000, selector: '', fullPage: false, chrome: ''
  };
  const next = (i) => {
    if (i + 1 >= argv.length) fail('Missing value for ' + argv[i]);
    return argv[i + 1];
  };
  for (let i = 0; i < argv.length; i++) {
    const arg = argv[i];
    if (arg === '--help' || arg === '-h') { process.stdout.write(HELP + '\n'); process.exit(0); }
    if (arg === '--full-page') { opts.fullPage = true; continue; }
    if (arg === '--url') { opts.url = next(i++); continue; }
    if (arg === '--out') { opts.out = next(i++); continue; }
    if (arg === '--selector') { opts.selector = next(i++); continue; }
    if (arg === '--chrome') { opts.chrome = next(i++); continue; }
    if (arg === '--width') { opts.width = parsePositiveNumber(next(i++), 'width', true); continue; }
    if (arg === '--height') { opts.height = parsePositiveNumber(next(i++), 'height', true); continue; }
    if (arg === '--scale') { opts.scale = parsePositiveNumber(next(i++), 'scale', false); continue; }
    if (arg === '--settle-ms') { opts.settleMs = parsePositiveNumber(next(i++), 'settle-ms', true); continue; }
    if (arg === '--timeout-ms') { opts.timeoutMs = parsePositiveNumber(next(i++), 'timeout-ms', true); continue; }
    fail('Unknown argument: ' + arg);
  }
  if (!opts.url) fail('--url is required');
  if (!opts.out) fail('--out is required');
  return opts;
}

function resolveChrome(explicit) {
  const candidates = [];
  if (explicit) candidates.push(explicit);
  if (process.env.CHROME_PATH) candidates.push(process.env.CHROME_PATH);
  if (process.platform === 'win32') {
    const bases = [process.env.PROGRAMFILES, process.env['PROGRAMFILES(X86)'], process.env.LOCALAPPDATA].filter(Boolean);
    for (const base of bases) {
      candidates.push(path.join(base, 'Google', 'Chrome', 'Application', 'chrome.exe'));
      candidates.push(path.join(base, 'Microsoft', 'Edge', 'Application', 'msedge.exe'));
    }
  } else if (process.platform === 'darwin') {
    candidates.push('/Applications/Google Chrome.app/Contents/MacOS/Google Chrome');
    candidates.push('/Applications/Chromium.app/Contents/MacOS/Chromium');
  } else {
    candidates.push('/usr/bin/google-chrome', '/usr/bin/chromium', '/usr/bin/chromium-browser');
  }
  for (const candidate of candidates) {
    if (candidate && fs.existsSync(candidate)) return candidate;
  }
  fail('Chrome/Edge executable not found. Pass --chrome <path> or set CHROME_PATH.');
}

function getFreePort() {
  return new Promise((resolve, reject) => {
    const server = net.createServer();
    server.unref();
    server.on('error', reject);
    server.listen(0, '127.0.0.1', () => {
      const port = server.address().port;
      server.close(() => resolve(port));
    });
  });
}

async function connectCdp(wsUrl) {
  const ws = new WebSocket(wsUrl);
  await new Promise((resolve, reject) => {
    ws.addEventListener('open', resolve, { once: true });
    ws.addEventListener('error', () => reject(new Error('CDP WebSocket connection failed')), { once: true });
  });
  let seq = 0;
  const pending = new Map();
  const events = [];
  ws.addEventListener('message', (event) => {
    const raw = typeof event.data === 'string' ? event.data : Buffer.from(event.data).toString('utf8');
    const message = JSON.parse(raw);
    if (message.id && pending.has(message.id)) {
      const entry = pending.get(message.id);
      pending.delete(message.id);
      if (message.error) entry.reject(new Error('CDP ' + message.error.message));
      else entry.resolve(message.result);
    } else if (message.method) {
      events.push(message);
    }
  });
  const send = (method, params) => new Promise((resolve, reject) => {
    const id = ++seq;
    pending.set(id, { resolve, reject });
    ws.send(JSON.stringify({ id, method, params: params || {} }));
  });
  return { ws, send, events };
}

async function evaluate(cdp, expression) {
  const response = await cdp.send('Runtime.evaluate', { expression, returnByValue: true, awaitPromise: true });
  if (response.exceptionDetails) {
    const detail = response.exceptionDetails.exception && response.exceptionDetails.exception.description || response.exceptionDetails.text;
    fail('Page evaluation failed: ' + detail);
  }
  return response.result ? response.result.value : undefined;
}

function validatePng(buffer) {
  const signature = Buffer.from([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a]);
  if (buffer.length < 24 || !buffer.subarray(0, 8).equals(signature)) fail('Capture is not a valid PNG.');
  const width = buffer.readUInt32BE(16);
  const height = buffer.readUInt32BE(20);
  if (width <= 0 || height <= 0) fail('Capture has invalid PNG dimensions.');
  return { width, height };
}

async function stopChrome(child) {
  if (!child || child.exitCode !== null) return;
  await new Promise((resolve) => {
    let done = false;
    const finish = () => { if (!done) { done = true; resolve(); } };
    child.once('exit', finish);
    child.kill();
    setTimeout(() => {
      if (!done && process.platform === 'win32') {
        try { spawnSync('taskkill', ['/PID', String(child.pid), '/T', '/F'], { stdio: 'ignore', windowsHide: true }); } catch {}
      }
      finish();
    }, 1500);
    setTimeout(finish, 4000);
  });
}

async function main() {
  const opts = parseArgs(process.argv.slice(2));
  if (typeof WebSocket === 'undefined') fail('Node 22+ with global WebSocket is required.');
  const chromePath = resolveChrome(opts.chrome);
  const port = await getFreePort();
  const profileDir = fs.mkdtempSync(path.join(os.tmpdir(), 'llm-canvas-shot-'));
  const outPath = path.resolve(opts.out);
  fs.mkdirSync(path.dirname(outPath), { recursive: true });
  const chromeArgs = [
    '--headless=new',
    '--remote-debugging-port=' + port,
    '--user-data-dir=' + profileDir,
    '--no-first-run',
    '--no-default-browser-check',
    '--disable-extensions',
    '--hide-scrollbars',
    '--window-size=' + opts.width + ',' + opts.height,
    '--force-device-scale-factor=' + opts.scale,
    'about:blank'
  ];
  if (process.platform === 'linux') chromeArgs.push('--no-sandbox', '--disable-dev-shm-usage');
  let stderrTail = '';
  const child = spawn(chromePath, chromeArgs, { stdio: ['ignore', 'ignore', 'pipe'], windowsHide: true });
  child.stderr.on('data', (chunk) => { stderrTail = (stderrTail + chunk.toString()).slice(-4000); });
  let cdp = null;
  const startedAt = Date.now();
  try {
    const deadline = startedAt + opts.timeoutMs;
    let page = null;
    while (Date.now() < deadline) {
      if (child.exitCode !== null) fail('Chrome exited before DevTools was ready: ' + stderrTail.slice(-800));
      try {
        const response = await fetch('http://127.0.0.1:' + port + '/json/list');
        if (response.ok) {
          const targets = await response.json();
          page = targets.find((target) => target.type === 'page');
          if (page) break;
        }
      } catch {}
      await sleep(200);
    }
    if (!page) fail('Timed out waiting for Chrome DevTools page target.');
    cdp = await connectCdp(page.webSocketDebuggerUrl);
    await cdp.send('Page.enable');
    await cdp.send('Runtime.enable');
    await cdp.send('Log.enable').catch(() => {});
    await cdp.send('Emulation.setDeviceMetricsOverride', {
      width: opts.width, height: opts.height, deviceScaleFactor: opts.scale, mobile: false
    });
    await cdp.send('Page.navigate', { url: opts.url });
    let ready = false;
    while (Date.now() < deadline) {
      if (await evaluate(cdp, 'document.readyState') === 'complete') { ready = true; break; }
      await sleep(150);
    }
    if (!ready) fail('Timed out waiting for document.readyState=complete.');
    if (opts.selector) {
      let found = false;
      while (Date.now() < deadline) {
        const expression = '(() => { const el = document.querySelector(' + JSON.stringify(opts.selector) + '); return el ? true : false; })()';
        if (await evaluate(cdp, expression) === true) { found = true; break; }
        await sleep(150);
      }
      if (!found) fail('Timed out waiting for selector: ' + opts.selector);
    }
    if (opts.settleMs > 0) await sleep(opts.settleMs);
    const uncaught = cdp.events
      .filter((event) => event.method === 'Runtime.exceptionThrown')
      .map((event) => event.params && event.params.exceptionDetails && event.params.exceptionDetails.text || 'uncaught exception');
    const consoleErrors = cdp.events
      .filter((event) => event.method === 'Log.entryAdded' && event.params && event.params.entry && event.params.entry.level === 'error')
      .map((event) => event.params.entry.text || 'console error');
    let clip = null;
    if (opts.selector) {
      const expression = '(() => { const el = document.querySelector(' + JSON.stringify(opts.selector) + '); if (!el) return null; const r = el.getBoundingClientRect(); return { x: r.x, y: r.y, width: r.width, height: r.height }; })()';
      const rect = await evaluate(cdp, expression);
      if (!rect || rect.width <= 0 || rect.height <= 0) fail('Selector has an empty bounding box: ' + opts.selector);
      clip = { x: rect.x, y: rect.y, width: rect.width, height: rect.height, scale: 1 };
    } else if (opts.fullPage) {
      const metrics = await cdp.send('Page.getLayoutMetrics');
      const size = metrics.cssContentSize || metrics.contentSize;
      clip = { x: 0, y: 0, width: size.width, height: size.height, scale: 1 };
    }
    const shotParams = { format: 'png' };
    if (clip) { shotParams.clip = clip; shotParams.captureBeyondViewport = true; }
    const shot = await cdp.send('Page.captureScreenshot', shotParams);
    if (!shot || !shot.data) fail('Page.captureScreenshot returned no data.');
    const buffer = Buffer.from(shot.data, 'base64');
    const dimensions = validatePng(buffer);
    fs.writeFileSync(outPath, buffer);
    const result = {
      schemaVersion: 1, ok: true, url: opts.url, title: await evaluate(cdp, 'document.title'),
      screenshot: outPath, bytes: buffer.length, width: dimensions.width, height: dimensions.height,
      scale: opts.scale, selector: opts.selector || null, fullPage: opts.fullPage, clip,
      sha256: crypto.createHash('sha256').update(buffer).digest('hex'),
      consoleErrors, uncaughtExceptions: uncaught, durationMs: Date.now() - startedAt
    };
    if (uncaught.length > 0) fail('Page raised uncaught exception(s): ' + uncaught.join('; '));
    process.stdout.write(JSON.stringify(result) + '\n');
  } finally {
    if (cdp) { try { cdp.ws.close(); } catch {} }
    await stopChrome(child);
    for (let attempt = 0; attempt < 5; attempt++) {
      try { fs.rmSync(profileDir, { recursive: true, force: true }); break; } catch { await sleep(200); }
    }
  }
}

main().catch((error) => {
  process.stderr.write(JSON.stringify({ schemaVersion: 1, ok: false, error: { type: error.name, message: error.message } }) + '\n');
  process.exit(1);
});
