#!/usr/bin/env node
// ============================================================================
// OPTIONAL DEVELOPER HELPER SCRIPT — DISCLAIMER
// ============================================================================
// This script is NOT required to run Shima / IslandX and is NOT affiliated with
// or endorsed by the third-party `agy-powertools` plugin. It applies an in-place
// local patch to a user's installed `agy-powertools` plugin files (creating
// `.orig-backup` copies first) so quota snapshots refresh every 20s and persist
// top-level `fraction` in `quota-samples.json`.
//
// Use at your own discretion; plugin updates may overwrite or invalidate anchors.
// Pass `--restore` to revert from `.orig-backup` files at any time.
//
// Usage:
//   node tools/patch-agy-powertools-quota.mjs [options]
//
// Options:
//   --check                 Verify patch status without modifying files
//   --restore               Restore files from `.orig-backup` copies
//   --plugin-dir <path>     Path to the `agy-powertools` plugin root (uses <path>/lib)
//   --lib-dir <path>        Path directly to the `agy-powertools/lib` directory
//   -h, --help              Show this help message
//
// Environment variables (overridden by CLI options):
//   AGY_POWERTOOLS_LIB_DIR  Direct path to `agy-powertools/lib`
//   AGY_POWERTOOLS_DIR      Path to the `agy-powertools` plugin root
//
// Default path if no option/env is provided:
//   <homedir>/.gemini/config/plugins/agy-powertools/lib
// ============================================================================

import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';

const argv = process.argv.slice(2);
if (argv.includes('--help') || argv.includes('-h')) {
  console.log(
    [
      'Optional helper: idempotent 20s quota sync patcher for local agy-powertools.',
      'Usage:',
      '  node tools/patch-agy-powertools-quota.mjs [--check | --restore] [--plugin-dir <dir> | --lib-dir <dir>]',
      'Env:',
      '  AGY_POWERTOOLS_DIR      Plugin root directory (expects lib/ inside)',
      '  AGY_POWERTOOLS_LIB_DIR  Direct path to plugin lib/ directory',
    ].join('\n')
  );
  process.exit(0);
}

function getArgValue(flag) {
  const idx = argv.indexOf(flag);
  if (idx !== -1 && idx + 1 < argv.length && !argv[idx + 1].startsWith('-')) {
    return argv[idx + 1];
  }
  const prefix = flag + '=';
  const inline = argv.find(a => a.startsWith(prefix));
  return inline ? inline.slice(prefix.length) : null;
}

function resolvePluginLibDir() {
  const cliLibDir = getArgValue('--lib-dir');
  if (cliLibDir) return path.resolve(cliLibDir);

  const cliPluginDir = getArgValue('--plugin-dir');
  if (cliPluginDir) return path.resolve(cliPluginDir, 'lib');

  if (process.env.AGY_POWERTOOLS_LIB_DIR?.trim()) {
    return path.resolve(process.env.AGY_POWERTOOLS_LIB_DIR.trim());
  }
  if (process.env.AGY_POWERTOOLS_DIR?.trim()) {
    return path.resolve(process.env.AGY_POWERTOOLS_DIR.trim(), 'lib');
  }
  return path.join(os.homedir(), '.gemini', 'config', 'plugins', 'agy-powertools', 'lib');
}

const checkOnly = argv.includes('--check');
const restoreOnly = argv.includes('--restore');
const pluginLib = resolvePluginLibDir();
const nativeUiPath = path.join(pluginLib, 'native-ui.js');
const quotaPath = path.join(pluginLib, 'quota.mjs');

if (restoreOnly) {
  const restored = [];
  for (const filePath of [nativeUiPath, quotaPath]) {
    const bakPath = filePath + '.orig-backup';
    if (fs.existsSync(bakPath)) {
      fs.copyFileSync(bakPath, filePath);
      restored.push({ file: path.basename(filePath), status: 'restored' });
    } else {
      restored.push({ file: path.basename(filePath), status: 'no-backup' });
    }
  }
  console.log(JSON.stringify(restored, null, 2));
  process.exit(0);
}

function patchFile(filePath, transforms) {
  if (!fs.existsSync(filePath)) {
    throw new Error(`Missing file: ${filePath}`);
  }
  const orig = fs.readFileSync(filePath, 'utf8');
  let cur = orig;
  const results = [];

  for (const t of transforms) {
    if (t.alreadyRegex.test(cur)) {
      results.push({ name: t.name, status: 'already-patched' });
      continue;
    }
    if (!t.fromRegex.test(cur)) {
      throw new Error(`[${path.basename(filePath)}] Anchor not found for: ${t.name}`);
    }
    cur = cur.replace(t.fromRegex, t.to);
    if (!t.alreadyRegex.test(cur)) {
      throw new Error(`[${path.basename(filePath)}] Post-check failed for: ${t.name}`);
    }
    results.push({ name: t.name, status: checkOnly ? 'needs-patch' : 'patched' });
  }

  if (!checkOnly && cur !== orig) {
    const bakPath = filePath + '.orig-backup';
    if (!fs.existsSync(bakPath)) {
      fs.writeFileSync(bakPath, orig, 'utf8');
    }
    fs.writeFileSync(filePath, cur, 'utf8');
  }

  return { file: path.basename(filePath), changed: cur !== orig, results };
}

const nativeUiRes = patchFile(nativeUiPath, [
  {
    name: 'quota-poll-intervals-20s',
    alreadyRegex: /const ACCOUNT_POLL_MS = 20000;\r?\n\s*const ACCOUNT_FAIL_BACKOFF_MS = 10000;\r?\n\s*const TURN_FINISH_PASSIVE_MIN_GAP_MS = 5000;\r?\n\s*const MANUAL_FORCE_COOLDOWN_MS = 18000;/,
    fromRegex: /const ACCOUNT_POLL_MS = \d+;\r?\n(\s*)const ACCOUNT_FAIL_BACKOFF_MS = \d+;\r?\n\s*const TURN_FINISH_PASSIVE_MIN_GAP_MS = \d+;\r?\n\s*const MANUAL_FORCE_COOLDOWN_MS = \d+;/,
    to: (_m, indent) =>
      `const ACCOUNT_POLL_MS = 20000;\n${indent}const ACCOUNT_FAIL_BACKOFF_MS = 10000;\n${indent}const TURN_FINISH_PASSIVE_MIN_GAP_MS = 5000;\n${indent}const MANUAL_FORCE_COOLDOWN_MS = 18000;`,
  },
  {
    name: 'always-sync-when-enabled',
    alreadyRegex: /function needsBackgroundQuotaSync\(\) \{\r?\n\s*return Boolean\(options\.enabled\); \/\/ islandx-20s-sync\r?\n\s*\}/,
    fromRegex: /function needsBackgroundQuotaSync\(\) \{\r?\n(\s*)if \(!options\.enabled\) return false;\r?\n[\s\S]*?\r?\n\s*\}/,
    to: (_m, indent) =>
      `function needsBackgroundQuotaSync() {\n${indent}return Boolean(options.enabled); // islandx-20s-sync\n${indent.slice(0, Math.max(0, indent.length - 2))}}`,
  },
  {
    name: 'force-poll-on-20s-interval',
    alreadyRegex: /void refreshAccount\(true, \{ forceSource: 'islandx-poll' \}\)\.catch\(\(\) => \{\}\);/,
    fromRegex: /(\s*)else if \(needsBackgroundQuotaSync\(\) && canRetryFail &&\r?\n(\s*)nowMs - lastAccountAt >= \(turnJustFinished \? TURN_FINISH_PASSIVE_MIN_GAP_MS : ACCOUNT_POLL_MS\)\) \{\r?\n(\s*)void refreshAccount\(false\)\.catch\(\(\) => \{\}\);/,
    to: (_m, i1, i2, i3) =>
      `${i1}else if (needsBackgroundQuotaSync() && canRetryFail &&\n${i2}nowMs - lastAccountAt >= (turnJustFinished ? TURN_FINISH_PASSIVE_MIN_GAP_MS : ACCOUNT_POLL_MS)) {\n${i3}void refreshAccount(true, { forceSource: 'islandx-poll' }).catch(() => {});`,
  },
  {
    name: 'background-hidden-20s-quota-refresh',
    alreadyRegex: /if \(typeof document\?\.visibilityState === 'string' && document\.visibilityState === 'hidden'\) \{\r?\n\s*const nowMs = Date\.now\(\);/,
    fromRegex: /(\s*)if \(typeof document\?\.visibilityState === 'string' && document\.visibilityState === 'hidden'\) return;/,
    to: (_m, indent) =>
      `${indent}if (typeof document?.visibilityState === 'string' && document.visibilityState === 'hidden') {\n` +
      `${indent}  const nowMs = Date.now();\n` +
      `${indent}  const canRetryFail = !lastAccountFailAt || nowMs - lastAccountFailAt > ACCOUNT_FAIL_BACKOFF_MS;\n` +
      `${indent}  if (options.enabled && canRetryFail && nowMs - lastAccountAt >= ACCOUNT_POLL_MS) {\n` +
      `${indent}    void refreshAccount(true, { forceSource: 'islandx-poll' }).catch(() => {});\n` +
      `${indent}  }\n` +
      `${indent}  return;\n` +
      `${indent}}`,
  },
]);

const quotaRes = patchFile(quotaPath, [
  {
    name: 'persist-live-top-level-fraction',
    alreadyRegex: /lastAt: now,\r?\n\s*fraction,\r?\n\s*checkpoints: activeCheckpoints,/,
    fromRegex: /(lastAt: now,\r?\n)(\s*)(checkpoints: activeCheckpoints,)/,
    to: (_m, g1, indent, g3) => `${g1}${indent}fraction,\n${indent}${g3}`,
  },
]);

const summary = [nativeUiRes, quotaRes];
console.log(JSON.stringify(summary, null, 2));

if (checkOnly) {
  const needs = summary.some(s => s.results.some(r => r.status !== 'already-patched'));
  process.exit(needs ? 1 : 0);
}
