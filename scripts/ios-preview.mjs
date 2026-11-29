#!/usr/bin/env node
// One shared "Zerus Preview" Simulator, handed out to sessions through a FIFO queue,
// so sessions stop creating their own Simulators and stop overwriting each other's build.
//
//   pnpm ios:preview            build this checkout, wait for the Simulator, install, print its UDID
//   pnpm ios:preview --no-build install the existing Simulator build (still queued)
//   pnpm ios:preview acquire    wait for and hold the Simulator without building or installing
//   pnpm ios:preview:status     who holds the Simulator and who is waiting
//   pnpm ios:preview:release    hand the Simulator to the next session in the queue
//
// The lease belongs to the calling session (T3 thread / Claude / Codex session id, else the
// checkout path). It lasts 20 minutes after the last install or renew; re-running
// `pnpm ios:preview` while holding it renews it without waiting.
import { execFileSync, spawnSync } from 'node:child_process';
import { createHash } from 'node:crypto';
import { existsSync, mkdirSync, readdirSync, readFileSync, renameSync, rmSync, statSync, writeFileSync } from 'node:fs';
import { homedir } from 'node:os';
import { join } from 'node:path';
import { derivedDataPath, repoRoot } from './build-paths.mjs';

const simulatorName = process.env.ZERUS_PREVIEW_SIMULATOR ?? 'Zerus Preview';
const deviceType = 'com.apple.CoreSimulator.SimDeviceType.iPhone-17-Pro';
const bundleId = 'com.zerus.notes';
const leaseMinutes = Number(process.env.ZERUS_PREVIEW_LEASE_MINUTES ?? 20);
const waitMinutes = Number(process.env.ZERUS_PREVIEW_WAIT_MINUTES ?? 9); // stays under agent shell timeouts
const ticketTtlMs = 120_000; // a waiter that stops polling loses its place after 2 minutes
const pollMs = 3_000;

const stateDir = process.env.ZERUS_PREVIEW_STATE_DIR ?? join(homedir(), 'Library/Application Support/Zerus/ios-preview');
const ticketsDir = join(stateDir, 'queue');
const leaseFile = join(stateDir, 'lease.json');
const lockDir = join(stateDir, '.lock');

const args = process.argv.slice(2);
const action = args[0]?.startsWith('--') || !args[0] ? 'run' : args[0];
const ownerArg = args.includes('--owner') ? args[args.indexOf('--owner') + 1] : undefined;
const owner = ownerArg ?? process.env.T3CODE_THREAD_ID ?? process.env.CLAUDE_CODE_SESSION_ID ?? process.env.CODEX_THREAD_ID ?? repoRoot;
const ownerKey = createHash('sha256').update(owner).digest('hex').slice(0, 16);
const ticketFile = join(ticketsDir, `${ownerKey}.json`);

const now = () => Date.now();
const sleep = (ms) => Atomics.wait(new Int32Array(new SharedArrayBuffer(4)), 0, 0, ms);
const readJson = (file) => { try { return JSON.parse(readFileSync(file, 'utf8')); } catch { return undefined; } };
const writeJson = (file, value) => { const tmp = `${file}.${process.pid}.tmp`; writeFileSync(tmp, JSON.stringify(value, null, 2)); renameSync(tmp, file); };
const simctl = (...argv) => execFileSync('xcrun', ['simctl', ...argv], { encoding: 'utf8' });

function withLock(fn) {
  mkdirSync(ticketsDir, { recursive: true });
  for (let i = 0; ; i++) {
    try { mkdirSync(lockDir); break; } catch {
      try { if (now() - statSync(lockDir).mtimeMs > 30_000) rmSync(lockDir, { recursive: true, force: true }); } catch {}
      if (i > 200) throw new Error('Could not lock the Simulator queue.');
      sleep(50);
    }
  }
  try { return fn(); } finally { rmSync(lockDir, { recursive: true, force: true }); }
}

const liveLease = () => { const lease = readJson(leaseFile); return lease && lease.expiresAt > now() ? lease : undefined; };
function liveTickets() {
  mkdirSync(ticketsDir, { recursive: true });
  return readdirSync(ticketsDir).filter((f) => f.endsWith('.json')).map((f) => ({ file: join(ticketsDir, f), ...readJson(join(ticketsDir, f)) }))
    .filter((t) => { if (t.heartbeatAt > now() - ticketTtlMs) return true; rmSync(t.file, { force: true }); return false; })
    .sort((a, b) => a.queuedAt - b.queuedAt);
}
function grantLease(simulator) {
  const lease = { owner, ownerKey, checkout: repoRoot, simulator, acquiredAt: liveLease()?.ownerKey === ownerKey ? liveLease().acquiredAt : now(), expiresAt: now() + leaseMinutes * 60_000 };
  writeJson(leaseFile, lease);
  rmSync(ticketFile, { force: true });
  return lease;
}

/** Waits in the FIFO queue until this session holds the lease. */
function acquire(simulator) {
  const deadline = now() + waitMinutes * 60_000;
  let lastNotice = 0;
  for (;;) {
    const result = withLock(() => {
      const lease = liveLease();
      if (lease?.ownerKey === ownerKey) return { lease: grantLease(simulator) };
      const existing = readJson(ticketFile);
      writeJson(ticketFile, { owner, checkout: repoRoot, queuedAt: existing?.queuedAt ?? now(), heartbeatAt: now() });
      const queue = liveTickets();
      if (!lease && queue[0]?.file === ticketFile) return { lease: grantLease(simulator) };
      return { holder: lease, position: queue.findIndex((t) => t.file === ticketFile) + 1, waiting: queue.length };
    });
    if (result.lease) return result.lease;
    if (now() - lastNotice >= 60_000) {
      const holder = result.holder ? `held by ${result.holder.owner} (${result.holder.checkout}) until ${new Date(result.holder.expiresAt).toLocaleTimeString()}` : 'free, next in line goes first';
      console.log(`Queued for ${simulatorName}: position ${result.position} of ${result.waiting}; Simulator ${holder}.`);
      lastNotice = now();
    }
    if (now() > deadline) {
      console.error(`Still queued after ${waitMinutes} minutes. Re-run within 2 minutes to keep your place. Do not create another Simulator.`);
      process.exit(75);
    }
    sleep(pollMs);
  }
}

/** Finds the shared Simulator, creating it only if no device with that name exists. */
function previewSimulator() {
  const { devices } = JSON.parse(simctl('list', 'devices', '--json'));
  const found = Object.values(devices).flat().find((d) => d.name === simulatorName && d.isAvailable);
  if (found) return found.udid;
  const { runtimes } = JSON.parse(simctl('list', 'runtimes', 'available', '--json'));
  const runtime = runtimes.filter((r) => r.platform === 'iOS').sort((a, b) => a.version.localeCompare(b.version, undefined, { numeric: true })).at(-1);
  if (!runtime) throw new Error('No iOS Simulator runtime is installed.');
  console.log(`Creating the shared ${simulatorName} Simulator (${runtime.name}).`);
  return simctl('create', simulatorName, deviceType, runtime.identifier).trim();
}

function status() {
  const lease = liveLease();
  console.log(lease ? `${simulatorName} (${lease.simulator}) held by ${lease.owner} — ${lease.checkout} — until ${new Date(lease.expiresAt).toLocaleTimeString()}` : `${simulatorName} is free.`);
  withLock(liveTickets).forEach((t, i) => console.log(`  ${i + 1}. ${t.owner} — ${t.checkout} (waiting since ${new Date(t.queuedAt).toLocaleTimeString()})`));
}

try {
  if (action === 'status') status();
  else if (action === 'acquire') { const lease = acquire(previewSimulator()); console.log(`Holding ${simulatorName} (${lease.simulator}) until ${new Date(lease.expiresAt).toLocaleTimeString()}.`); }
  else if (action === 'release') {
    withLock(() => {
      if (liveLease()?.ownerKey === ownerKey || args.includes('--force')) { rmSync(leaseFile, { force: true }); console.log(`Released ${simulatorName}.`); }
      else console.log(`This session does not hold ${simulatorName}; nothing to release (use --force to clear another session's lease).`);
      rmSync(ticketFile, { force: true });
    });
  } else if (action === 'run') {
    const simulator = previewSimulator();
    if (!args.includes('--no-build')) {
      const build = spawnSync('node', [join(repoRoot, 'scripts/native-ios.mjs'), 'build', '--simulator', simulator], { cwd: repoRoot, stdio: 'inherit' });
      if (build.status !== 0) process.exit(build.status ?? 1);
    }
    const app = join(derivedDataPath('ios-simulator'), 'Build/Products/Debug-iphonesimulator/ZerusNative.app');
    if (!existsSync(app)) throw new Error(`No Simulator build at ${app}. Run without --no-build.`);
    const lease = acquire(simulator);
    spawnSync('xcrun', ['simctl', 'boot', simulator], { stdio: 'ignore' }); // already booted is fine
    spawnSync('open', ['-a', 'Simulator']);
    simctl('install', simulator, app); // keeps the Simulator's existing vault data
    console.log([
      `Installed this checkout's build of ${bundleId} on ${simulatorName}.`,
      `UDID: ${simulator}`,
      `Lease held until ${new Date(lease.expiresAt).toLocaleTimeString()}; re-run to renew, \`pnpm ios:preview:release\` when done.`,
      'Open it with the device tools (device_open with this UDID) and launch the app there.',
    ].join('\n'));
  } else throw new Error('Usage: ios-preview.mjs [--no-build] | acquire | status | release [--force]');
} catch (error) {
  console.error(`iOS preview: ${error.message}`);
  process.exitCode = 1;
}
