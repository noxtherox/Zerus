#!/usr/bin/env node
// Removes rebuildable build output. Release outputs (DMGs, appcast/update
// folders, iOS archives/IPAs, JSON receipts) are never touched.
//
//   pnpm clean:builds                     this checkout's build output
//   pnpm clean:builds --merged-worktrees  build output of other worktrees whose branch is merged into main
//   pnpm clean:builds --stale 7           Zerus DerivedData unused for 7 days or whose checkout is gone
//   pnpm clean:builds --scheduled         --merged-worktrees --stale 7 (used by the weekly LaunchAgent)
//   add --dry-run to only list what would be removed
import { execFileSync } from 'node:child_process';
import { existsSync, readdirSync, readFileSync, rmSync, statSync } from 'node:fs';
import { join, resolve } from 'node:path';
import {
  checkoutDerivedData, checkoutMarker, derivedDataBase, derivedDataPrefix, repoRoot,
} from './build-paths.mjs';

const args = process.argv.slice(2);
const flag = (name) => args.includes(name);
const scheduled = flag('--scheduled');
const dryRun = flag('--dry-run');
const mergedWorktrees = scheduled || flag('--merged-worktrees');
const staleIndex = args.indexOf('--stale');
const staleDays = scheduled ? 7 : staleIndex >= 0 ? Number(args[staleIndex + 1]) : undefined;
const cleanCurrent = !scheduled && !flag('--merged-worktrees') && staleIndex < 0;
if (staleDays !== undefined && !(staleDays > 0)) throw new Error('--stale needs a positive number of days.');

// Build output inside a checkout: the pre-build-paths DerivedData folders and eval builds.
const inRepoBuildDirs = [
  'artifacts/native-ios/simulator',
  'artifacts/native-ios/device',
  'artifacts/native-macos/DerivedData',
  'evals/local-ai/runner/.build',
  'evals/local-ai/probe-ios/build',
];

const git = (cwd, ...argv) => execFileSync('git', argv, { cwd, encoding: 'utf8', stdio: ['ignore', 'pipe', 'ignore'] }).trim();
const tryGit = (cwd, ...argv) => { try { return git(cwd, ...argv); } catch { return undefined; } };

// Never delete a directory a running build is using.
const running = (() => {
  try { return execFileSync('ps', ['-axo', 'command='], { encoding: 'utf8' }).split('\n').filter((line) => /xcodebuild|swift-build|swift-frontend/.test(line)); } catch { return []; }
})();
const inUse = (dir) => running.some((line) => line.includes(dir));

const sizeOf = (dir) => { try { return execFileSync('du', ['-sk', dir], { encoding: 'utf8' }).split('\t')[0] * 1024; } catch { return 0; } };
let freed = 0;
function remove(dir, reason) {
  if (!existsSync(dir)) return;
  if (inUse(dir)) { console.log(`skip (build running)  ${dir}`); return; }
  const bytes = sizeOf(dir);
  console.log(`${dryRun ? 'would remove' : 'remove'}  ${(bytes / 1e9).toFixed(2)} GB  ${dir}  (${reason})`);
  if (!dryRun) {
    try { rmSync(dir, { recursive: true, force: true, maxRetries: 5, retryDelay: 200 }); }
    catch { execFileSync('rm', ['-rf', dir]); } // large Xcode trees can race Node's rmSync
  }
  freed += bytes;
}
function cleanCheckout(root, reason) {
  remove(checkoutDerivedData(root), reason);
  for (const dir of inRepoBuildDirs) remove(join(root, dir), reason);
}

if (cleanCurrent) cleanCheckout(repoRoot, 'this checkout');

if (mergedWorktrees) {
  const mainRef = ['origin/main', 'main'].filter((ref) => tryGit(repoRoot, 'rev-parse', '--verify', '--quiet', ref));
  const worktrees = (tryGit(repoRoot, 'worktree', 'list', '--porcelain') ?? '')
    .split('\n\n').map((block) => Object.fromEntries(block.split('\n').map((line) => [line.split(' ')[0], line.slice(line.indexOf(' ') + 1)])))
    .filter((entry) => entry.worktree);
  const primary = worktrees[0]?.worktree;
  for (const { worktree, HEAD } of worktrees) {
    if (worktree === primary || !HEAD || !existsSync(worktree)) continue;
    const merged = mainRef.some((ref) => tryGit(repoRoot, 'merge-base', '--is-ancestor', HEAD, ref) !== undefined);
    if (merged) cleanCheckout(worktree, 'worktree merged into main');
  }
}

if (staleDays !== undefined && existsSync(derivedDataBase)) {
  const cutoff = Date.now() - staleDays * 86_400_000;
  for (const name of readdirSync(derivedDataBase)) {
    if (!name.startsWith(derivedDataPrefix)) continue;
    const dir = join(derivedDataBase, name);
    const marker = join(dir, checkoutMarker);
    const owner = existsSync(marker) ? readFileSync(marker, 'utf8').trim() : undefined;
    if (owner && !existsSync(owner)) remove(dir, `checkout ${owner} is gone`);
    else if (statSync(existsSync(marker) ? marker : dir).mtimeMs < cutoff) remove(dir, `unused for ${staleDays}+ days`);
  }
}

console.log(`${dryRun ? 'Would free' : 'Freed'} ${(freed / 1e9).toFixed(2)} GB.`);
