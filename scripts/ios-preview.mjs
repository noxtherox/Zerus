#!/usr/bin/env node
// One throwaway "Zerus Preview <id>" Simulator per agent session, deleted when the session is done,
// so parallel sessions never wait on or overwrite each other and old Simulators do not pile up.
//
//   pnpm ios:preview            build this checkout, create/boot this session's Simulator, install, print its UDID
//   pnpm ios:preview --no-build install the existing Simulator build
//   pnpm ios:preview acquire    create/boot this session's Simulator without building (e.g. before Simulator tests)
//   pnpm ios:preview:status     every preview Simulator, its session and whether it is stale
//   pnpm ios:preview:release    delete this session's Simulator
//   pnpm ios:preview cleanup    delete stale preview Simulators now (--all deletes every one)
//
// A session is the T3 thread / Claude / Codex session id, else the checkout path. Its Simulator is
// deleted by `release`, by the Claude Code SessionEnd hook (.claude/settings.json), or by the next
// ios:preview run on this Mac once the session's agent process has exited or the Simulator has been
// idle for ZERUS_PREVIEW_IDLE_HOURS (default 4).
import { execFileSync, spawnSync } from 'node:child_process';
import { createHash } from 'node:crypto';
import { existsSync, mkdirSync, readdirSync, readFileSync, renameSync, rmSync, statSync, writeFileSync } from 'node:fs';
import { homedir } from 'node:os';
import { basename, join } from 'node:path';
import { derivedDataPath, repoRoot } from './build-paths.mjs';

const namePrefix = process.env.ZERUS_PREVIEW_SIMULATOR ?? 'Zerus Preview';
const deviceType = 'com.apple.CoreSimulator.SimDeviceType.iPhone-17-Pro';
const bundleId = 'com.zerus.notes';
const idleMs = Number(process.env.ZERUS_PREVIEW_IDLE_HOURS ?? 4) * 3_600_000;

const stateDir = process.env.ZERUS_PREVIEW_STATE_DIR ?? join(homedir(), 'Library/Application Support/Zerus/ios-preview');
const simsDir = join(stateDir, 'sessions');
const lockDir = join(stateDir, '.lock');

const args = process.argv.slice(2);
const action = args[0]?.startsWith('--') || !args[0] ? 'run' : args[0];
const option = (name) => (args.includes(name) ? args[args.indexOf(name) + 1] : undefined);
const hookSessionId = args.includes('--hook') ? readHookSessionId() : undefined;
const owner = option('--owner') ?? process.env.T3CODE_THREAD_ID ?? process.env.CLAUDE_CODE_SESSION_ID ?? hookSessionId ?? process.env.CODEX_THREAD_ID ?? repoRoot;
const ownerKey = createHash('sha256').update(owner).digest('hex').slice(0, 16);
const recordFile = join(simsDir, `${ownerKey}.json`);
const simulatorName = `${namePrefix} ${ownerKey.slice(0, 6)}`;

const now = () => Date.now();
const sleep = (ms) => Atomics.wait(new Int32Array(new SharedArrayBuffer(4)), 0, 0, ms);
const readJson = (file) => { try { return JSON.parse(readFileSync(file, 'utf8')); } catch { return undefined; } };
const writeJson = (file, value) => { const tmp = `${file}.${process.pid}.tmp`; writeFileSync(tmp, JSON.stringify(value, null, 2)); renameSync(tmp, file); };
const simctl = (...argv) => execFileSync('xcrun', ['simctl', ...argv], { encoding: 'utf8' });
const ps = (field, pid) => { try { return execFileSync('ps', ['-o', `${field}=`, '-p', String(pid)], { encoding: 'utf8', stdio: ['ignore', 'pipe', 'ignore'] }).trim(); } catch { return ''; } };

function readHookSessionId() {
  try { return JSON.parse(readFileSync(0, 'utf8')).session_id; } catch { return undefined; }
}

function withLock(fn) {
  mkdirSync(simsDir, { recursive: true });
  for (let i = 0; ; i++) {
    try { mkdirSync(lockDir); break; } catch {
      try { if (now() - statSync(lockDir).mtimeMs > 30_000) rmSync(lockDir, { recursive: true, force: true }); } catch {}
      if (i > 600) throw new Error('Could not lock the preview Simulator registry.');
      sleep(50);
    }
  }
  try { return fn(); } finally { rmSync(lockDir, { recursive: true, force: true }); }
}

/** The long-lived agent process (claude / codex) this command runs under, so its exit marks the session over. */
function agentProcess() {
  for (let pid = process.ppid, depth = 0; pid > 1 && depth < 20; depth++) {
    if (/^(claude|codex)$/i.test(basename(ps('comm', pid)))) return { pid, startedAt: ps('lstart', pid) };
    pid = Number(ps('ppid', pid));
  }
  return undefined;
}

const agentAlive = (agent) => !!agent && ps('lstart', agent.pid) === agent.startedAt;
const records = () => readdirSync(simsDir).filter((f) => f.endsWith('.json')).map((f) => ({ file: join(simsDir, f), ...readJson(join(simsDir, f)) }));
const previewDevices = () => Object.values(JSON.parse(simctl('list', 'devices', '--json')).devices).flat()
  .filter((d) => d.name === namePrefix || d.name.startsWith(`${namePrefix} `));

function staleReason(record) {
  if (record.agent && !agentAlive(record.agent)) return 'session ended';
  if (now() - (record.lastUsedAt ?? 0) > idleMs) return `idle over ${idleMs / 3_600_000}h`;
  return undefined;
}

function deleteSimulator(udid) {
  spawnSync('xcrun', ['simctl', 'shutdown', udid], { stdio: 'ignore' });
  spawnSync('xcrun', ['simctl', 'delete', udid], { stdio: 'ignore' });
}

/** Deletes Simulators whose session is over, plus any untracked "Zerus Preview…" device (e.g. the old shared one). */
function reap({ all = false, quiet = false } = {}) {
  const tracked = new Set();
  for (const record of records()) {
    const reason = record.ownerKey === ownerKey && !all ? undefined : all ? 'cleanup --all' : staleReason(record);
    if (!reason) { tracked.add(record.udid); continue; }
    deleteSimulator(record.udid);
    rmSync(record.file, { force: true });
    if (!quiet) console.log(`Deleted ${record.name} (${reason}; ${record.checkout}).`);
  }
  for (const device of previewDevices()) {
    if (tracked.has(device.udid)) continue;
    deleteSimulator(device.udid);
    if (!quiet) console.log(`Deleted untracked ${device.name} (${device.udid}).`);
  }
  // Leftovers from the former shared-Simulator queue.
  rmSync(join(stateDir, 'queue'), { recursive: true, force: true });
  rmSync(join(stateDir, 'lease.json'), { force: true });
}

/** This session's Simulator, created on first use; reaps stale ones from other sessions first. */
function sessionSimulator() {
  return withLock(() => {
    reap();
    const existing = readJson(recordFile);
    const devices = previewDevices();
    let udid = devices.find((d) => d.udid === existing?.udid && d.isAvailable)?.udid;
    if (!udid) {
      const { runtimes } = JSON.parse(simctl('list', 'runtimes', 'available', '--json'));
      // Device-specific runtimes (e.g. iOS-27-2-iPhone19-4) can't host the preview device type.
      const runtime = runtimes.filter((r) => r.platform === 'iOS' && (r.supportedDeviceTypes ?? []).some((t) => t.identifier === deviceType)).sort((a, b) => a.version.localeCompare(b.version, undefined, { numeric: true })).at(-1);
      if (!runtime) throw new Error(`No installed iOS Simulator runtime supports ${deviceType}.`);
      console.log(`Creating ${simulatorName} for this session (${runtime.name}).`);
      udid = simctl('create', simulatorName, deviceType, runtime.identifier).trim();
    }
    writeJson(recordFile, {
      owner, ownerKey, name: simulatorName, udid, checkout: repoRoot,
      agent: agentProcess() ?? existing?.agent, createdAt: existing?.udid === udid ? existing.createdAt : now(), lastUsedAt: now(),
    });
    return udid;
  });
}

function boot(udid) {
  spawnSync('xcrun', ['simctl', 'boot', udid], { stdio: 'ignore' }); // already booted is fine
  spawnSync('xcrun', ['simctl', 'bootstatus', udid], { stdio: 'ignore' });
  spawnSync('open', ['-a', 'Simulator']);
}

function status() {
  const list = withLock(records);
  if (!list.length) console.log('No preview Simulators.');
  for (const r of list) {
    const state = staleReason(r) ?? (r.agent ? 'session running' : 'no agent process recorded');
    console.log(`${r.name} (${r.udid}) — ${r.owner} — ${r.checkout} — last used ${new Date(r.lastUsedAt).toLocaleString()} — ${state}${r.ownerKey === ownerKey ? ' (this session)' : ''}`);
  }
}

if (process.platform !== 'darwin') { if (!args.includes('--hook')) console.error('iOS preview Simulators need macOS.'); process.exit(0); }

try {
  if (action === 'status') status();
  else if (action === 'cleanup') withLock(() => reap({ all: args.includes('--all') }));
  else if (action === 'release') {
    // The hook fires on every Claude Code session end; stay silent and cheap when this session made nothing.
    if (!existsSync(recordFile)) { if (!args.includes('--hook')) console.log('This session has no preview Simulator.'); }
    else withLock(() => {
      const record = readJson(recordFile);
      if (record?.udid) deleteSimulator(record.udid);
      rmSync(recordFile, { force: true });
      if (!args.includes('--hook')) console.log(`Deleted ${record?.name ?? simulatorName}.`);
    });
  } else if (action === 'acquire') {
    const udid = sessionSimulator();
    boot(udid);
    console.log(`${simulatorName} is ready for this session.\nUDID: ${udid}`);
  } else if (action === 'run') {
    const udid = sessionSimulator();
    if (!args.includes('--no-build')) {
      const build = spawnSync('node', [join(repoRoot, 'scripts/native-ios.mjs'), 'build', '--simulator', udid], { cwd: repoRoot, stdio: 'inherit' });
      if (build.status !== 0) process.exit(build.status ?? 1);
    }
    const app = join(derivedDataPath('ios-simulator'), 'Build/Products/Debug-iphonesimulator/ZerusNative.app');
    if (!existsSync(app)) throw new Error(`No Simulator build at ${app}. Run without --no-build.`);
    boot(udid);
    simctl('install', udid, app);
    console.log([
      `Installed this checkout's build of ${bundleId} on ${simulatorName}.`,
      `UDID: ${udid}`,
      'Open it with the device tools (device_open with this UDID) and launch the app there.',
      'It is deleted when this session ends; `pnpm ios:preview:release` deletes it sooner.',
    ].join('\n'));
  } else throw new Error('Usage: ios-preview.mjs [--no-build] | acquire | status | release | cleanup [--all]');
} catch (error) {
  console.error(`iOS preview: ${error.message}`);
  process.exitCode = args.includes('--hook') ? 0 : 1;
}
