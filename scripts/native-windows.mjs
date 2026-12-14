#!/usr/bin/env node
// Native WinUI 3 app (native-windows/). Preview only: releases still ship the
// Tauri Windows installer (see AGENTS.md).
//
//   pnpm windows:native:build                 Debug build of the app
//   pnpm windows:native:test                  Zerus.Core parity tests
//   pnpm windows:native:run [vault-folder]    build, then launch (optionally on a vault)
//   pnpm windows:native:publish               Release Native AOT publish (needs the MSVC linker)
//   node scripts/native-windows.mjs stage-cli Build and stage zerus.exe + SKILL.md into Assets/CLI
import { execFileSync, spawn } from 'node:child_process';
import { copyFileSync, existsSync, mkdirSync, readFileSync } from 'node:fs';
import { arch } from 'node:os';
import { resolve } from 'node:path';

if (process.platform !== 'win32') throw new Error('The native Windows app must be built on Windows.');
const [action = 'build', ...rest] = process.argv.slice(2);
const root = resolve('native-windows');
const app = resolve(root, 'src/Zerus.App/Zerus.App.csproj');
const tests = resolve(root, 'tests/Zerus.Core.Tests/Zerus.Core.Tests.csproj');
const rid = `win-${arch() === 'arm64' ? 'arm64' : 'x64'}`;
const env = { ...process.env, DOTNET_CLI_TELEMETRY_OPTOUT: '1', DOTNET_NOLOGO: '1' };
// Native AOT links through vcvarsall.bat, which runs vswhere.exe by name; the
// Build Tools installer does not put its folder on PATH.
const vsInstaller = resolve(process.env['ProgramFiles(x86)'] ?? 'C:/Program Files (x86)', 'Microsoft Visual Studio/Installer');
const pathKey = Object.keys(env).find((key) => key.toUpperCase() === 'PATH') ?? 'Path';
if (existsSync(resolve(vsInstaller, 'vswhere.exe'))) env[pathKey] = `${vsInstaller};${env[pathKey] ?? ''}`;
const dotnet = (args) => execFileSync('dotnet', args, { stdio: 'inherit', env, cwd: root });

try {
  execFileSync('dotnet', ['--version'], { stdio: 'pipe', env, cwd: root });
} catch {
  throw new Error('The .NET 10 SDK pinned in native-windows/global.json is required: winget install Microsoft.DotNet.SDK.10');
}

function stageCli({ required = false } = {}) {
  const cliAssetsDir = resolve(root, 'src/Zerus.App/Assets/CLI');
  mkdirSync(cliAssetsDir, { recursive: true });
  const skillSource = resolve('src-tauri/skills/zerus-skill.md');
  if (existsSync(skillSource)) {
    copyFileSync(skillSource, resolve(cliAssetsDir, 'SKILL.md'));
  }
  try {
    execFileSync('cargo', ['build', '--manifest-path', 'src-tauri/Cargo.toml', '-p', 'zerus-cli', '--release', '--locked'], { stdio: 'inherit', env });
    const cli = resolve('src-tauri/target/release/zerus.exe');
    if (!existsSync(cli)) throw new Error(`Built CLI not found: ${cli}`);
    const cargoToml = readFileSync(resolve('src-tauri/crates/zerus-cli/Cargo.toml'), 'utf8');
    const expectedVersion = cargoToml.match(/^version\s*=\s*"([^"]+)"/m)?.[1];
    if (expectedVersion) {
      const actual = execFileSync(cli, ['--version'], { encoding: 'utf8', env }).trim();
      if (actual !== `zerus ${expectedVersion}`) {
        throw new Error(`CLI binary version mismatch: expected "zerus ${expectedVersion}", received "${actual}"`);
      }
    }
    copyFileSync(cli, resolve(cliAssetsDir, 'zerus.exe'));
    console.log(`Bundled the Windows CLI (zerus.exe${expectedVersion ? ` ${expectedVersion}` : ''}) and SKILL.md.`);
    return true;
  } catch (error) {
    if (required) throw error;
    console.warn(`Skipping the Windows CLI: ${error.code === 'ENOENT' ? 'cargo is not installed' : error.message}`);
    return false;
  }
}

switch (action) {
  case 'stage-cli':
    stageCli({ required: true });
    break;
  case 'build':
    if (!existsSync(resolve(root, 'src/Zerus.App/Assets/CLI/zerus.exe'))) stageCli();
    dotnet(['build', app, '-r', rid]);
    break;
  case 'test':
    dotnet(['test', '--project', tests]);
    break;
  case 'run': {
    if (!existsSync(resolve(root, 'src/Zerus.App/Assets/CLI/zerus.exe'))) stageCli();
    dotnet(['build', app, '-r', rid]);
    const exe = resolve(`artifacts/native-windows/bin/Zerus.App/debug_${rid}/Zerus.exe`);
    if (!existsSync(exe)) throw new Error(`Built app not found: ${exe}`);
    const vault = rest[0] ? [resolve(rest[0])] : [];
    spawn(exe, vault, { detached: true, stdio: 'ignore' }).unref();
    console.log(`Launched ${exe}${vault.length ? ` on ${vault[0]}` : ''}`);
    break;
  }
  case 'publish': {
    // Bundle the Windows CLI (zerus.exe) and SKILL.md when Rust is available,
    // matching macOS native-macos-cli.mjs.
    stageCli();
    dotnet(['publish', app, '-c', 'Release', '-r', rid]);
    console.log(`Published: ${resolve(`artifacts/native-windows/publish/Zerus.App/release_${rid}`)}`);
    break;
  }
  default:
    throw new Error('Use build, test, run, publish or stage-cli.');
}
