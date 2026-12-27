#!/usr/bin/env node
/**
 * Subprocess entry point for the DSH parser regression tests.
 *
 * The published CLI is plain ESM with no build step, but it resolves its DSH root
 * from module-load environment state, so tests must not import it into the
 * vitest process. This driver is spawned with `--experimental-*`-free plain Node
 * and prints the parser's raw result as JSON on stdout.
 *
 *   node run-dsh-parser.mjs <sessions-dir>
 *
 * The guard test sets `VIBE_USAGE_DSH_PARSER_PATH` to exercise a pre-fix
 * parser without changing the resolved CLI.
 */

import { cliPath } from './cliUnderTest.mjs';
import { pathToFileURL } from 'node:url';

const sessionsDir = process.argv[2];
if (!sessionsDir) {
  console.error('usage: node run-dsh-parser.mjs <sessions-dir>');
  process.exit(2);
}

const parserPath = process.env.VIBE_USAGE_DSH_PARSER_PATH?.trim()
  || cliPath('src/parsers/dsh.js');

process.env.VIBE_USAGE_DSH_SESSIONS = sessionsDir;

const out = { ok: false };
try {
  const mod = await import(pathToFileURL(parserPath).href);
  const result = await mod.parse();
  out.ok = true;
  out.buckets = result.buckets ?? [];
  out.sessions = result.sessions ?? [];
  out.skipped = result.skipped ?? false;
  out.warnings = result.warnings ?? [];
} catch (error) {
  out.error = {
    name: error?.name ?? 'Error',
    code: error?.code ?? null,
    message: error?.message ?? String(error),
  };
}

process.stdout.write(JSON.stringify(out) + '\n');
