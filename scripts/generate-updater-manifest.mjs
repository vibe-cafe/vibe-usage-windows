#!/usr/bin/env node
// Generate updater manifests from the final NSIS installer.
// Counterpart of the macOS generate-appcast.sh (Sparkle appcast).
import { createHash } from "node:crypto";
import fs from "node:fs";
import path from "node:path";

const preview = process.argv[3] === "--preview-version";
const stable = process.argv[3] === "--release-version";
const version = process.argv[4];
if (!stable && !preview) throw Error("Expected --release-version or --preview-version");
if (!/^\d+\.\d+\.\d+$/.test(version)) throw Error("Expected installer version X.Y.Z");

const installer = process.argv[2];
if (!installer || !fs.existsSync(installer)) {
  console.error("usage: node scripts/generate-updater-manifest.mjs <installer.exe> --release-version|--preview-version X.Y.Z [notes]");
  process.exit(1);
}
const notes = process.argv[5] ?? `Vibe Usage for Windows ${preview ? "" : "v"}${version}`;

const sha256 = createHash("sha256").update(fs.readFileSync(installer)).digest("hex");
const repo = process.env.GITHUB_REPOSITORY ?? "vibe-cafe/vibe-usage-windows";
const manifest = {
  version,
  notes,
  pub_date: new Date().toISOString(),
  url: `https://github.com/${repo}/releases/download/${preview ? "preview-" : "v"}${version}/${path.basename(installer)}`,
  sha256,
};

const out = path.join(path.dirname(installer), preview ? "preview.json" : "latest.json");
fs.writeFileSync(out, JSON.stringify(manifest, null, 2));
if (stable) fs.copyFileSync(out, path.join(path.dirname(installer), "preview.json"));
console.log(`[manifest] wrote ${out}`);
console.log(JSON.stringify(manifest, null, 2));
