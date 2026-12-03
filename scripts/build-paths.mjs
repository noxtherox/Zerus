// Xcode DerivedData lives outside the checkout so worktrees don't each carry
// gigabytes of build output, and so `pnpm clean:builds` can prune it centrally.
import { createHash } from 'node:crypto';
import { mkdirSync, writeFileSync } from 'node:fs';
import { homedir } from 'node:os';
import { basename, dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

export const repoRoot = resolve(dirname(fileURLToPath(import.meta.url)), '..');
export const derivedDataBase = process.env.ZERUS_DERIVED_DATA_ROOT
  ?? join(homedir(), 'Library/Developer/Xcode/DerivedData');
export const derivedDataPrefix = 'Zerus-';
export const checkoutMarker = '.zerus-checkout';

export function checkoutDerivedData(root = repoRoot) {
  // CI pins a fixed directory so actions/cache paths stay stable.
  if (process.env.ZERUS_DERIVED_DATA_DIR) return resolve(process.env.ZERUS_DERIVED_DATA_DIR);
  const name = basename(root).replace(/[^\w.-]/g, '_');
  const hash = createHash('sha256').update(root).digest('hex').slice(0, 8);
  return join(derivedDataBase, `${derivedDataPrefix}${name}-${hash}`);
}

/** target: 'ios-simulator' | 'ios-device' | 'macos' */
export function derivedDataPath(target, root = repoRoot) {
  return join(checkoutDerivedData(root), target);
}

/** Creates the target directory and records which checkout owns it (also marks last use). */
export function prepareDerivedData(target, root = repoRoot) {
  const path = derivedDataPath(target, root);
  mkdirSync(path, { recursive: true });
  writeFileSync(join(checkoutDerivedData(root), checkoutMarker), `${root}\n`);
  return path;
}
