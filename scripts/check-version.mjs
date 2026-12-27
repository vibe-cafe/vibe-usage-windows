#!/usr/bin/env node
// The test package and Rust workspace share a version. The installer version
// and release type are checked against VibeUsage.App.csproj by the release plan.
// The CLI is resolved through npm's latest dist-tag at run time.

import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "..");
const read = (p) => fs.readFileSync(path.join(root, p), "utf8");

const packageJson = JSON.parse(read("package.json"));
const pkg = packageJson.version;
const cliChannel = packageJson.vibeUsageCliChannel;
const cargo = /\[workspace\.package\][^[]*?version\s*=\s*"([^"]+)"/s.exec(read("Cargo.toml"))?.[1];

console.log(`package.json:     ${pkg}`);
console.log(`Cargo.toml:       ${cargo}`);
console.log(`CLI channel:      ${cliChannel}`);

if (pkg !== cargo) {
  console.error("✗ package.json and Cargo.toml versions disagree");
  process.exit(1);
}
// The channel is the one CLI setting a release can get wrong: anything but
// `latest` would be a pin, and the launcher reads the dist-tag itself.
if (cliChannel !== "latest") {
  console.error("✗ CLI channel must be latest");
  process.exit(1);
}
if (packageJson.vibeUsageCliVersion !== undefined) {
  console.error("✗ vibeUsageCliVersion must not come back — the app resolves latest at run time");
  process.exit(1);
}
if (!fs.existsSync(path.join(root, "native/resources/cli-bootstrap.mjs"))) {
  console.error("✗ native/resources/cli-bootstrap.mjs is missing — the app has no way to run the CLI");
  process.exit(1);
}
console.log("✓ package and workspace versions agree; CLI is resolved from the registry's latest at run time");
