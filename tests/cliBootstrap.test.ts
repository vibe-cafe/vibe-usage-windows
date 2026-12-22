/**
 * The shipped launcher (`src-tauri/resources/cli-bootstrap.mjs`) run as the app
 * runs it — a separate Node process — with `fetch` replaced by a preloaded stub
 * (`--import`), so every registry answer and failure is reproducible offline
 * and the launcher itself carries no test hook. Cached "CLI versions" are tiny
 * fake packages whose `run()` only prints which version ran.
 */
import { fork, spawn, spawnSync } from "node:child_process";
import { once } from "node:events";
import { createHash, generateKeyPairSync, sign } from "node:crypto";
import { appendFileSync, existsSync, mkdirSync, mkdtempSync, readdirSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { dirname, join, resolve } from "node:path";
import http from "node:http";
import https from "node:https";
import net from "node:net";
import { createServer as createTlsServer } from "node:tls";
import { fileURLToPath, pathToFileURL } from "node:url";
import { gzipSync } from "node:zlib";
import { afterEach, beforeEach, describe, expect, it } from "vitest";

const ROOT = resolve(dirname(fileURLToPath(import.meta.url)), "..");
const LAUNCHER = join(ROOT, "src-tauri", "resources", "cli-bootstrap.mjs");
const NOTICE = "vibe-usage launcher notice:";
const FAILURE = "vibe-usage launcher:";

/**
 * Answers the launcher's two requests from `BOOTSTRAP_TEST_FETCH`, and reports
 * on stderr (`stub: …` lines, split off by `launch`) each tarball request and
 * each timeout the launcher asks for, every URL it fetches (`url: …`), and each
 * request's options as JSON (`req: …`: header pairs and option names).
 */
const STUB = `
const plan = JSON.parse(process.env.BOOTSTRAP_TEST_FETCH);
const timeout = AbortSignal.timeout.bind(AbortSignal);
AbortSignal.timeout = (ms) => {
  process.stderr.write("stub: timeout " + ms + "\\n");
  return timeout(ms);
};
const fetchUrl = (url) => process.stderr.write("url: " + url + "\\n");
const fetchRequest = (url, init) => process.stderr.write("req: " + JSON.stringify({
  url,
  headers: [...new Headers(init?.headers ?? {}).entries()],
  options: Object.keys(init ?? {}),
}) + "\\n");
const networkError = () =>
  new TypeError("fetch failed", { cause: Object.assign(new Error("connect ETIMEDOUT 104.16.0.35:443"), { code: "ETIMEDOUT" }) });
const answer = (kind) => {
  switch (kind.type) {
    case "network": throw networkError();
    case "timeout": throw new DOMException("The operation was aborted due to timeout", "TimeoutError");
    case "status": return new Response("", { status: kind.status });
    case "body": return new Response(kind.body, { status: 200 });
    case "bytes": return new Response(Buffer.from(kind.base64, "base64"), { status: 200 });
    case "json": return Response.json(kind.json);
  }
  throw new Error("unplanned request");
};
globalThis.fetch = async (url, init) => {
  const target = String(url);
  // Node's fetch takes absolute URLs only (#279).
  try { new URL(target); } catch (cause) { throw new TypeError("Failed to parse URL from " + target, { cause }); }
  fetchUrl(target);
  fetchRequest(target, init);
  if (target.endsWith("/latest")) return answer(plan.latest);
  process.stderr.write("stub: tarball requested\\n");
  return answer(plan.tarball ?? { type: "network" });
};
`;

let home: string;
let stubUrl: string;

beforeEach(() => {
  home = mkdtempSync(join(tmpdir(), "vu-bootstrap-"));
  const stub = join(home, "fetch-stub.mjs");
  writeFileSync(stub, STUB);
  stubUrl = pathToFileURL(stub).href;
});

afterEach(() => {
  rmSync(home, { recursive: true, force: true });
});

interface FakeVersion {
  complete?: boolean;
  entry?: boolean;
  /** `run()` throws after printing, like a CLI that crashes. */
  crashes?: boolean;
  /** The entry module throws while loading, before `run()` exists. */
  brokenImport?: boolean;
}

/** A cache directory the way the launcher leaves it after an install. */
function cache(versions: Record<string, FakeVersion>) {
  for (const [name, { complete = true, entry = true, crashes = false, brokenImport = false }] of Object.entries(versions)) {
    const dir = join(home, "cli-cache", name);
    mkdirSync(join(dir, "package", "src"), { recursive: true });
    writeFileSync(join(dir, "package", "package.json"), JSON.stringify({ name: "fake", type: "module" }));
    if (entry) {
      writeFileSync(
        join(dir, "package", "src", "index.js"),
        `${brokenImport ? 'throw new Error("cli failed to load");' : ""}
export async function run(argv) {
  process.stdout.write("ran ${name} " + argv.join(" ") + "\\n");
  ${crashes ? 'throw new Error("cli crashed");' : ""}
}
`,
      );
    }
    if (complete) writeFileSync(join(dir, "complete"), name);
  }
}

type Answer =
  | { type: "network" }
  | { type: "timeout" }
  | { type: "status"; status: number }
  | { type: "body"; body: string }
  | { type: "bytes"; base64: string }
  | { type: "json"; json: unknown };

type Plan = { latest: Answer; tarball?: Answer };

function launcherEnvironment(plan: Plan) {
  return {
    // Isolate os.homedir() on both platforms, including ~/.npmrc.
    HOME: home,
    USERPROFILE: home,
    VIBE_USAGE_CONFIG_DIR: home,
    BOOTSTRAP_TEST_FETCH: JSON.stringify(plan),
  };
}

function launch(plan: Plan, extra: Record<string, string> = {}) {
  const result = spawnSync(process.execPath, [`--import=${stubUrl}`, LAUNCHER, "sync"], {
    cwd: home,
    encoding: "utf8",
    timeout: 30_000,
    env: { ...launcherEnvironment(plan), ...extra },
  });
  const lines = result.stderr.split(/\r?\n/).filter(Boolean);
  const stderr = lines.filter(
    (line) => !line.startsWith("stub: ") && !line.startsWith("url: ") && !line.startsWith("req: "),
  );
  return {
    status: result.status,
    stdout: result.stdout,
    stderr,
    /** What the stub saw, e.g. `timeout 10000`, `tarball requested`. */
    stub: lines.filter((line) => line.startsWith("stub: ")).map((line) => line.slice("stub: ".length)),
    /** Every URL the launcher fetched, in order. */
    urls: lines.filter((line) => line.startsWith("url: ")).map((line) => line.slice("url: ".length)),
    /** The options of every request, in order. */
    requests: lines
      .filter((line) => line.startsWith("req: "))
      .map((line) => JSON.parse(line.slice("req: ".length)) as { url: string; headers: [string, string][]; options: string[] }),
    notices: stderr.filter((line) => line.startsWith(NOTICE)),
    failures: stderr.filter((line) => line.startsWith(FAILURE)),
  };
}

const latest = (version: string, extra: Record<string, string> = {}): Answer => ({
  type: "json",
  json: { version, dist: { tarball: `https://registry.npmjs.org/fake/-/fake-${version}.tgz`, ...extra } },
});

/** A gzipped ustar archive laid out like `npm pack` output (`package/…`). */
function npmPack(files: Record<string, string>): Buffer {
  const blocks: Buffer[] = [];
  for (const [name, text] of Object.entries(files)) {
    const body = Buffer.from(text);
    const header = Buffer.alloc(512);
    header.write(`package/${name}`, 0);
    header.write("0000644\0", 100);
    header.write("0000000\0", 108);
    header.write("0000000\0", 116);
    header.write(`${body.length.toString(8).padStart(11, "0")}\0`, 124);
    header.write("00000000000\0", 136);
    header.write("        ", 148);
    header.write("0", 156);
    header.write("ustar\0", 257);
    header.write("00", 263);
    const checksum = header.reduce((sum, byte) => sum + byte, 0);
    header.write(`${checksum.toString(8).padStart(6, "0")}\0 `, 148);
    blocks.push(header, body, Buffer.alloc((512 - (body.length % 512)) % 512));
  }
  blocks.push(Buffer.alloc(1024));
  return gzipSync(Buffer.concat(blocks));
}

/** Makes the launcher started by `launch()` read `version` as its `process.versions[name]`. */
function pretend(name: "node" | "bun", version: string) {
  appendFileSync(new URL(stubUrl), `Object.defineProperty(process.versions, "${name}", { value: "${version}" });\n`);
}

/** `latest` pointing at a real, verifiable tarball of a fake CLI. */
function published(version: string) {
  const tgz = npmPack({
    "package.json": JSON.stringify({ name: "@vibe-cafe/vibe-usage", version, type: "module" }),
    "src/index.js": `export async function run(argv) { process.stdout.write("ran ${version} " + argv.join(" ") + "\\n"); }\n`,
  });
  return {
    latest: latest(version, { integrity: `sha512-${createHash("sha512").update(tgz).digest("base64")}` }),
    tarball: { type: "bytes", base64: tgz.toString("base64") } as Answer,
  };
}

describe("cli-bootstrap: latest cannot be resolved", () => {
  // Every kind of half-finished or foreign entry a real cache can hold, around
  // the version that must win: numeric order (0.14.11 > 0.14.9 > 0.9.0), not
  // string order, and only directories with the marker *and* the entry file.
  const realisticCache = () =>
    cache({
      "0.9.0": {},
      "0.14.9": {},
      "0.14.11": {},
      "0.14.11-rc.1": {},
      "0.15.0": { complete: false },
      "0.15.1": { entry: false },
      ".staging-4242-1794205920000-abc": {},
      "not-a-version": {},
    });

  for (const [name, answer, stage] of [
    ["network error", { type: "network" }, "network"],
    ["timeout", { type: "timeout" }, "network"],
    ["registry error status", { type: "status", status: 503 }, "registry"],
    ["unreadable answer (captive portal page)", { type: "body", body: "<html>login</html>" }, "registry"],
    ["answer without version", { type: "json", json: { name: "@vibe-cafe/vibe-usage" } }, "registry"],
  ] as const) {
    it(`runs the newest complete cached version on ${name}`, () => {
      realisticCache();
      const run = launch({ latest: answer });
      expect(run.status).toBe(0);
      expect(run.stdout).toBe("ran 0.14.11 sync\n");
      expect(run.failures).toEqual([]);
      expect(run.notices).toHaveLength(1);
      expect(run.notices[0]).toMatch(
        new RegExp(`^${NOTICE} stage=${stage}; running cached @vibe-cafe/vibe-usage@0\\.14\\.11 `),
      );
    });
  }

  it("keeps the notice to one line with the network cause", () => {
    cache({ "0.14.11": {} });
    const run = launch({ latest: { type: "network" } });
    expect(run.stderr).toEqual([
      `${NOTICE} stage=network; running cached @vibe-cafe/vibe-usage@0.14.11 because latest is unavailable (fetch failed: ETIMEDOUT)`,
    ]);
  });

  it("fails exactly as before when nothing usable is cached", () => {
    cache({ "0.15.0": { complete: false }, "0.15.1": { entry: false } });
    const network = launch({ latest: { type: "network" } });
    expect(network.status).toBe(1);
    expect(network.stdout).toBe("");
    expect(network.notices).toEqual([]);
    expect(network.stderr[0]).toBe(`${FAILURE} TypeError: fetch failed`);

    const registry = launch({ latest: { type: "status", status: 503 } });
    expect(registry.status).toBe(1);
    expect(registry.stderr).toEqual([`${FAILURE} registry returned 503 for @vibe-cafe/vibe-usage@latest`]);

    // A proxy login page answering 200: the JSON parser's own error, as before.
    const portal = launch({ latest: { type: "body", body: "<html>login</html>" } });
    expect(portal.status).toBe(1);
    expect(portal.notices).toEqual([]);
    expect(portal.stderr[0]).toMatch(new RegExp(`^${FAILURE} SyntaxError: `));
  });

  it("fails as before with no cache directory at all", () => {
    const run = launch({ latest: { type: "status", status: 404 } });
    expect(run.status).toBe(1);
    expect(run.stderr).toEqual([`${FAILURE} registry returned 404 for @vibe-cafe/vibe-usage@latest`]);
  });
});

describe("cli-bootstrap: latest resolves", () => {
  it("runs a cached latest without downloading or a notice", () => {
    cache({ "0.14.9": {}, "0.14.11": {} });
    const run = launch({ latest: latest("0.14.9") });
    expect(run.status).toBe(0);
    expect(run.stdout).toBe("ran 0.14.9 sync\n");
    expect(run.stderr).toEqual([]);
    expect(run.stub).not.toContain("tarball requested");
  });

  it("installs a first download with the long waits and runs it", () => {
    const run = launch(published("0.16.0"));
    expect(run.status).toBe(0);
    expect(run.stdout).toBe("ran 0.16.0 sync\n");
    expect(run.stderr).toEqual([]);
    // Nothing cached to fall back on: wait as long as before.
    expect(run.stub).toEqual(["timeout 20000", "timeout 120000", "tarball requested"]);
    const installed = join(home, "cli-cache", "0.16.0");
    expect(existsSync(join(installed, "complete"))).toBe(true);
    expect(existsSync(join(installed, "package", "src", "index.js"))).toBe(true);
    expect(readdirSync(join(home, "cli-cache")).filter((name) => name.startsWith(".staging-"))).toEqual([]);
  });

  it("waits less for latest and its download when a cached copy can stand in", () => {
    cache({ "0.14.11": {} });
    const run = launch(published("0.16.0"));
    expect(run.status).toBe(0);
    expect(run.stdout).toBe("ran 0.16.0 sync\n");
    expect(run.stub).toEqual(["timeout 10000", "timeout 15000", "tarball requested"]);
  });

  it("accepts a matching sha512 among the registry's integrity hashes", () => {
    const plan = published("0.16.0");
    const dist = (plan.latest as { json: { dist: { integrity: string } } }).json.dist;
    dist.integrity = "sha256-AAAA " + dist.integrity;
    expect(launch(plan).stdout).toBe("ran 0.16.0 sync\n");
  });

  for (const [name, tarball, extra, stage] of [
    ["the download fails", { type: "status", status: 404 }, { integrity: "sha512-AAAA" }, "download"],
    ["the download drops", { type: "network" }, { integrity: "sha512-AAAA" }, "download"],
    ["the download does not verify", { type: "body", body: "not the package" }, { integrity: "sha512-AAAA" }, "download"],
    ["the package will not unpack", { type: "body", body: "not a gzip archive" }, { integrity: "sha512-" + createHash("sha512").update("not a gzip archive").digest("base64") }, "install"],
  ] as const) {
    it(`falls back to the cache when a new latest is out and ${name}`, () => {
      cache({ "0.14.11": {} });
      const run = launch({ latest: latest("0.16.0", extra), tarball });
      expect(run.status).toBe(0);
      expect(run.stdout).toBe("ran 0.14.11 sync\n");
      expect(run.failures).toEqual([]);
      expect(run.stub).toContain("tarball requested");
      expect(run.notices).toHaveLength(1);
      expect(run.notices[0]).toMatch(
        new RegExp(`^${NOTICE} stage=${stage}; running cached @vibe-cafe/vibe-usage@0\\.14\\.11 `),
      );
      expect(readdirSync(join(home, "cli-cache")).filter((name) => name.startsWith(".staging-"))).toEqual([]);
    });
  }

  it("fails with the old download messages when nothing is cached", () => {
    const status = launch({ latest: published("0.16.0").latest, tarball: { type: "status", status: 404 } });
    expect(status.status).toBe(1);
    expect(status.failures).toEqual([`${FAILURE} download failed (404) for @vibe-cafe/vibe-usage@0.16.0`]);

    const integrity = launch({
      latest: latest("0.16.0", { integrity: "sha512-AAAA" }),
      tarball: { type: "body", body: "not the package" },
    });
    expect(integrity.status).toBe(1);
    expect(integrity.failures).toEqual([`${FAILURE} integrity mismatch for @vibe-cafe/vibe-usage@0.16.0`]);
  });

  for (const extra of [{}, { integrity: "sha256-AAAA" }] as Record<string, string>[]) {
    it(`skips the tarball request with ${extra.integrity ?? "no integrity"} and falls back if possible`, () => {
      const plan = { ...published("0.16.0"), latest: latest("0.16.0", extra) };
      for (const warm of [false, true]) {
        if (warm) {
          cache({ "0.14.9": {} });
          expect(launch(published("0.14.11")).status).toBe(0);
        }
        const run = launch(plan);
        expect(run.status).toBe(warm ? 0 : 1);
        expect(run.stdout).toBe(warm ? "ran 0.14.11 sync\n" : "");
        expect(run.stderr).toHaveLength(1);
        const reason = "download failed (missing sha512 integrity) for @vibe-cafe/vibe-usage@0.16.0";
        expect(run.stderr[0]).toBe(warm
          ? `${NOTICE} stage=download; running cached @vibe-cafe/vibe-usage@0.14.11 because latest is unavailable (${reason})`
          : `${FAILURE} ${reason}`);
        expect(run.urls).toEqual(["https://registry.npmjs.org/@vibe-cafe/vibe-usage/latest"]);
        expect(existsSync(join(home, "cli-cache", "0.16.0"))).toBe(false);
      }
    });
  }
});

describe("cli-bootstrap: cache retention", () => {
  it.each([
    ["writeFileSync", "ENOSPC"],
    ["rmdirSync", "EBUSY"],
  ])("uses the next complete version when %s fails with %s while holding latest", (method, code) => {
    cache({ "1.0.0": {}, "1.0.1": {} });
    mkdirSync(join(home, "cli-cache", ".pruning-test"));
    appendFileSync(new URL(stubUrl), `
      import fs from "node:fs";
      import { syncBuiltinESMExports } from "node:module";
      const original = fs.${method};
      fs.${method} = (path, ...args) => {
        if (path.endsWith("1.0.1")) throw Object.assign(new Error("${code}"), { code: "${code}" });
        return original(path, ...args);
      };
      syncBuiltinESMExports();
    `);
    const run = launch(published("1.0.1"));
    expect(run.status).toBe(0);
    expect(run.stdout).toBe("ran 1.0.0 sync\n");
    expect(run.stub).toContain("tarball requested");
    expect(run.notices).toHaveLength(1);
    expect(run.notices[0]).toContain("stage=install;");
  });

  it("keeps the installed rollback and the two newest complete alternatives", () => {
    cache({ "1.0.9": {}, "1.0.10": {}, "1.0.11": {}, "1.0.12": { entry: false }, ".staging-test": {}, "unrelated": {} });
    expect(launch(published("0.9.0")).stdout).toBe("ran 0.9.0 sync\n");
    expect(readdirSync(join(home, "cli-cache")).sort()).toEqual([".staging-test", "0.9.0", "1.0.10", "1.0.11", "1.0.12", "unrelated"]);
    expect(launch({ latest: { type: "network" } }).stdout).toBe("ran 1.0.11 sync\n");
  });

  it("lets a running CLI finish loading its files across another install", async () => {
    cache({ "1.0.0": {}, "1.0.1": {}, "1.0.2": {}, "1.0.3": {} });
    const entry = join(home, "cli-cache", "1.0.0", "package", "src", "index.js");
    writeFileSync(entry, `export async function run() {
      process.send("ready");
      await new Promise(resolve => process.once("message", resolve));
      await import("./later.mjs");
    }`);
    writeFileSync(join(dirname(entry), "later.mjs"), "");
    const child = fork(LAUNCHER, ["sync"], {
      cwd: home, execArgv: [`--import=${stubUrl}`], silent: true,
      env: launcherEnvironment({ latest: latest("1.0.0") }),
    });
    const exited = once(child, "exit");
    try {
      expect((await Promise.race([once(child, "message"), exited]))[0]).toBe("ready");
      expect(launch(published("1.0.4")).stdout).toBe("ran 1.0.4 sync\n");
      expect(existsSync(join(home, "cli-cache", "1.0.1"))).toBe(false);
      child.send("continue");
      expect(await exited).toEqual([0, null]);
      expect(launch(published("1.0.5")).stdout).toBe("ran 1.0.5 sync\n");
      expect(readdirSync(join(home, "cli-cache")).sort()).toEqual(["1.0.3", "1.0.4", "1.0.5"]);
    } finally {
      if (child.exitCode === null && child.signalCode === null) {
        child.kill();
        await exited;
      }
    }
  });

  it("protects a cache hit arriving after the cleaner checked for running CLIs", async () => {
    cache({ "1.0.0": {}, "1.0.1": {}, "1.0.2": {} });
    // Pause the installer immediately before it moves 1.0.0 out of the cache.
    const pause = join(home, "pause-rename.mjs");
    writeFileSync(pause, `
      import fs from "node:fs";
      import { basename } from "node:path";
      import { syncBuiltinESMExports } from "node:module";
      const rename = fs.renameSync;
      fs.renameSync = (from, to) => {
        if (basename(from) === "1.0.0") {
          process.send("pruning");
          const wait = new Int32Array(new SharedArrayBuffer(4));
          while (!fs.existsSync("resume")) Atomics.wait(wait, 0, 0, 10);
        }
        return rename(from, to);
      };
      syncBuiltinESMExports();
    `);
    const child = fork(LAUNCHER, ["sync"], {
      cwd: home, silent: true, env: launcherEnvironment(published("1.0.3")),
      execArgv: [`--import=${stubUrl}`, `--import=${pathToFileURL(pause).href}`],
    });
    const exited = once(child, "exit");
    try {
      expect((await Promise.race([once(child, "message"), exited]))[0]).toBe("pruning");
      expect(launch({ latest: latest("1.0.0") }).stdout).toBe("ran 1.0.0 sync\n");
      writeFileSync(join(home, "resume"), "");
      expect(await exited).toEqual([0, null]);
      expect(existsSync(join(home, "cli-cache", "1.0.0", "complete"))).toBe(true);
    } finally {
      if (child.exitCode === null && child.signalCode === null) {
        child.kill();
        await exited;
      }
    }
  });
});

describe("cli-bootstrap: the CLI itself runs once", () => {
  it("does not retry a crashing cached latest with another version", () => {
    cache({ "0.14.9": {}, "0.14.11": { crashes: true } });
    const run = launch({ latest: latest("0.14.11") });
    expect(run.status).toBe(1);
    expect(run.stdout).toBe("ran 0.14.11 sync\n");
    expect(run.notices).toEqual([]);
  });

  // #34: once run() has started, a crash is the CLI's own failure. Without the
  // launcher prefix the app records it as a CLI exit, not a startup failure.
  it("prints a crash inside run() like Node would, without the launcher prefix", () => {
    cache({ "0.14.11": { crashes: true } });
    const run = launch({ latest: latest("0.14.11") });
    expect(run.status).toBe(1);
    expect(run.failures).toEqual([]);
    expect(run.stderr[0]).toBe("Error: cli crashed");
    expect(run.stderr.slice(1).every((line) => line.trimStart().startsWith("at "))).toBe(true);
  });

  it("still reports a CLI that fails to load as a launcher failure", () => {
    cache({ "0.14.11": { brokenImport: true } });
    const run = launch({ latest: latest("0.14.11") });
    expect(run.status).toBe(1);
    expect(run.stdout).toBe("");
    expect(run.failures[0]).toBe(`${FAILURE} Error: cli failed to load`);
  });

  it("does not retry a crashing fallback version", () => {
    cache({ "0.14.9": {}, "0.14.11": { crashes: true } });
    const run = launch({ latest: { type: "network" } });
    expect(run.status).toBe(1);
    expect(run.stdout).toBe("ran 0.14.11 sync\n");
    expect(run.notices).toHaveLength(1);
  });
});

describe("cli-bootstrap: the registry follows ~/.npmrc", () => {
  const OFFICIAL = "https://registry.npmjs.org/@vibe-cafe/vibe-usage/latest";
  const npmrc = (text: string) => writeFileSync(join(home, ".npmrc"), text);
  const metadataUrl = (plan: { latest: Answer; tarball?: Answer } = { latest: latest("0.14.11") }) => {
    cache({ "0.14.11": {} });
    const run = launch(plan);
    expect(run.status).toBe(0);
    return run.urls[0];
  };

  it("asks registry.npmjs.org without an npmrc", () => {
    expect(metadataUrl()).toBe(OFFICIAL);
  });

  it("asks the mirror the npmrc names and downloads the tarball it returns", () => {
    npmrc("registry=https://registry.npmmirror.com/\n");
    const mirror = published("0.16.0");
    const tarballUrl = "https://registry.npmmirror.com/@vibe-cafe/vibe-usage/-/vibe-usage-0.16.0.tgz";
    const dist = (mirror.latest as { json: { dist: Record<string, string> } }).json.dist;
    dist.tarball = tarballUrl;
    const run = launch(mirror);
    expect(run.status).toBe(0);
    expect(run.stdout).toBe("ran 0.16.0 sync\n");
    expect(run.urls).toEqual(["https://registry.npmmirror.com/@vibe-cafe/vibe-usage/latest", tarballUrl]);
  });

  // #279: Nexus registries (repo.huaweicloud.com/repository/npm) answer the
  // single-version endpoint with a path. npm-registry-fetch joins such a path
  // onto the registry with its own path kept; URL resolution would drop it.
  for (const [name, registry, tarball, expected] of [
    [
      "a root-relative path under a registry with a path",
      "https://repo.huaweicloud.com/repository/npm/",
      "/@vibe-cafe/vibe-usage/-/vibe-usage-0.16.0.tgz",
      "https://repo.huaweicloud.com/repository/npm/@vibe-cafe/vibe-usage/-/vibe-usage-0.16.0.tgz",
    ],
    [
      "a path without a leading slash",
      "https://repo.huaweicloud.com/repository/npm",
      "@vibe-cafe/vibe-usage/-/vibe-usage-0.16.0.tgz",
      "https://repo.huaweicloud.com/repository/npm/@vibe-cafe/vibe-usage/-/vibe-usage-0.16.0.tgz",
    ],
    [
      "a root-relative path from the official registry",
      null,
      "/@vibe-cafe/vibe-usage/-/vibe-usage-0.16.0.tgz",
      "https://registry.npmjs.org/@vibe-cafe/vibe-usage/-/vibe-usage-0.16.0.tgz",
    ],
    [
      "a path that only looks like another host",
      "https://mirror.example/npm",
      "//evil.example/vibe-usage-0.16.0.tgz",
      "https://mirror.example/npm//evil.example/vibe-usage-0.16.0.tgz",
    ],
  ] as const) {
    it(`downloads ${name} from the registry, verified, with nothing cached`, () => {
      if (registry) npmrc(`registry=${registry}\n`);
      const plan = published("0.16.0");
      (plan.latest as { json: { dist: Record<string, string> } }).json.dist.tarball = tarball;
      const run = launch(plan);
      expect(run.status).toBe(0);
      expect(run.stdout).toBe("ran 0.16.0 sync\n");
      expect(run.stderr).toEqual([]);
      expect(run.urls[1]).toBe(expected);
      expect(new URL(run.urls[1]).host).toBe(new URL(run.urls[0]).host);
      expect(existsSync(join(home, "cli-cache", "0.16.0", "complete"))).toBe(true);
    });
  }

  it("still checks the sha512 of a tarball given as a path", () => {
    npmrc("registry=https://repo.huaweicloud.com/repository/npm/\n");
    const plan = {
      latest: latest("0.16.0", { tarball: "/@vibe-cafe/vibe-usage/-/vibe-usage-0.16.0.tgz", integrity: "sha512-AAAA" }),
      tarball: { type: "body", body: "<html>mirror home page</html>" } as Answer,
    };
    const cold = launch(plan);
    expect(cold.status).toBe(1);
    expect(cold.failures).toEqual([`${FAILURE} integrity mismatch for @vibe-cafe/vibe-usage@0.16.0`]);

    cache({ "0.14.11": {} });
    const warm = launch(plan);
    expect(warm.stdout).toBe("ran 0.14.11 sync\n");
    expect(warm.notices[0]).toMatch(new RegExp(`^${NOTICE} stage=download; `));
    expect(existsSync(join(home, "cli-cache", "0.16.0"))).toBe(false);
  });

  it("reads the file the way npm does: comments, quotes, CRLF, BOM, last assignment wins", () => {
    npmrc(
      "\uFEFF; registry=https://commented.example\r\n" +
        "# registry=https://also-commented.example\r\n" +
        "registry=https://first.example\r\n" +
        'registry = "https://npm.example.com/repository/npm/"\r\n',
    );
    expect(metadataUrl()).toBe("https://npm.example.com/repository/npm/@vibe-cafe/vibe-usage/latest");
  });

  it("ends an unquoted value at an inline comment, as npm does", () => {
    for (const text of [
      "registry=https://registry.npmmirror.com/ # 国内镜像\n",
      "registry=https://registry.npmmirror.com/ ; mirror\n",
      "registry=https://registry.npmmirror.com/#mirror\n",
    ]) {
      npmrc(text);
      expect(metadataUrl(), text).toBe("https://registry.npmmirror.com/@vibe-cafe/vibe-usage/latest");
    }
  });

  it("keeps an escaped # or ; as part of the value", () => {
    npmrc("registry=https://npm.example.com/a\\;b/ ; comment\n");
    expect(metadataUrl()).toBe("https://npm.example.com/a;b/@vibe-cafe/vibe-usage/latest");
    // `\#` survives as `#`, which makes the address a URL fragment: not followed.
    npmrc("registry=https://npm.example.com/\\#frag\n");
    expect(metadataUrl()).toBe(OFFICIAL);
  });

  it("never sends credentials from the npmrc, whichever registry it asks", () => {
    const secrets = ["FAKE-mirror-token-123", "FAKE-npmjs-token-456", "ZmFrZTpmYWtl"];
    for (const [text, host] of [
      // A token for the mirror: the mirror is skipped, the official registry is asked.
      [`registry=https://registry.npmmirror.com/\n//registry.npmmirror.com/:_authToken=${secrets[0]}\n`, "registry.npmjs.org"],
      // A token for another host: the mirror is asked, without it.
      [`registry=https://registry.npmmirror.com/\n//registry.npmjs.org/:_authToken=${secrets[1]}\n//registry.npmjs.org/:_auth=${secrets[2]}\n`, "registry.npmmirror.com"],
    ] as const) {
      rmSync(join(home, "cli-cache"), { recursive: true, force: true });
      npmrc(text);
      const plan = published("0.16.0");
      (plan.latest as { json: { dist: Record<string, string> } }).json.dist.tarball =
        `https://${host}/@vibe-cafe/vibe-usage/-/vibe-usage-0.16.0.tgz`;
      const run = launch(plan);
      expect(run.status).toBe(0);
      // Both the metadata and the tarball request, each with no header at all.
      expect(run.requests.map((request) => new URL(request.url).host)).toEqual([host, host]);
      for (const request of run.requests) {
        expect(request.headers).toEqual([]);
        expect(request.options).toEqual(["signal"]);
      }
      const seen = [run.stdout, ...run.stderr, ...run.urls].join("\n");
      for (const secret of secrets) expect(seen).not.toContain(secret);
    }
  });

  it("prefers the @vibe-cafe scope's registry", () => {
    npmrc("@vibe-cafe:registry=https://scoped.example/npm\nregistry=https://registry.npmmirror.com\n");
    expect(metadataUrl()).toBe("https://scoped.example/npm/@vibe-cafe/vibe-usage/latest");
  });

  it("keeps a token for registry.npmjs.org from changing anything", () => {
    npmrc("//registry.npmjs.org/:_authToken=npm_abc\n");
    expect(metadataUrl()).toBe(OFFICIAL);
  });

  for (const [name, text] of [
    ["plain http", "registry=http://registry.npmmirror.com/\n"],
    ["a registry it holds a token for", "registry=https://npm.corp.example/\n//npm.corp.example/:_authToken=secret\n"],
    ["a registry it holds a password for", "registry=https://npm.corp.example:8443/r/\n//npm.corp.example:8443/r/:_password=c2VjcmV0\n"],
    ["an unscoped credential", "registry=https://npm.corp.example/\n_auth=dXNlcjpwYXNz\n"],
    ["credentials in the URL", "registry=https://user:pass@npm.corp.example/\n"],
    ["an unexpanded placeholder", "registry=${NPM_REGISTRY}\n"],
    ["something that is not a URL", "registry=registry.npmmirror.com\n"],
  ] as const) {
    it(`stays on registry.npmjs.org for ${name}`, () => {
      npmrc(text);
      expect(metadataUrl()).toBe(OFFICIAL);
    });
  }

  it("falls back to the cache when the mirror is unreachable, like the official registry", () => {
    npmrc("registry=https://registry.npmmirror.com\n");
    cache({ "0.14.11": {} });
    const run = launch({ latest: { type: "network" } });
    expect(run.status).toBe(0);
    expect(run.stdout).toBe("ran 0.14.11 sync\n");
    expect(run.urls).toEqual(["https://registry.npmmirror.com/@vibe-cafe/vibe-usage/latest"]);
    expect(run.notices).toHaveLength(1);
    expect(run.notices[0]).toMatch(new RegExp(`^${NOTICE} stage=network; `));
  });
});

/**
 * Through a proxy `fetch` does not follow: a SOCKS5 one (vibe-usage-windows#207;
 * the app hands the launcher `socks5://` variables and no
 * `NODE_USE_ENV_PROXY`), or an HTTP one under a Node older than that switch
 * (vibe-usage-app#315). Node's `fetch` would connect directly. These run the
 * real launcher (no `fetch` stub) against a fake proxy in this process, which
 * hands each tunnel to a fake https
 * registry whose certificate the launcher trusts through `NODE_EXTRA_CA_CERTS`
 * (the registry is https only). A preloaded guard logs every TCP connection
 * and DNS lookup the launcher makes (`guard: …`), so "never direct" is checked,
 * not assumed.
 */
describe("cli-bootstrap: through a proxy fetch does not follow", () => {
  // A self-signed P-256 certificate for `hosts`, DER by hand (no dependency).
  const der = (tag: number, content: Buffer): Buffer => {
    const length = content.length;
    const size: number[] = [];
    for (let rest = length; rest > 0; rest >>= 8) size.unshift(rest & 0xff);
    return Buffer.concat([Buffer.from([tag, ...(length < 0x80 ? [length] : [0x80 | size.length, ...size])]), content]);
  };
  const sequence = (...parts: Buffer[]) => der(0x30, Buffer.concat(parts));
  const oid = (text: string) => {
    const [a, b, ...rest] = text.split(".").map(Number);
    const bytes = [40 * a + b];
    for (const n of rest) {
      const chunk: number[] = [];
      let value = n;
      do {
        chunk.unshift(value & 0x7f);
        value >>= 7;
      } while (value);
      bytes.push(...chunk.map((byte, i) => (i < chunk.length - 1 ? byte | 0x80 : byte)));
    }
    return der(0x06, Buffer.from(bytes));
  };
  const utcTime = (date: Date) => der(0x17, Buffer.from(`${date.toISOString().replace(/[-:T]/g, "").slice(2, 14)}Z`));
  function selfSigned(hosts: string[]) {
    const { privateKey, publicKey } = generateKeyPairSync("ec", { namedCurve: "P-256" });
    const algorithm = sequence(oid("1.2.840.10045.4.3.2"));
    const name = sequence(der(0x31, sequence(oid("2.5.4.3"), der(0x0c, Buffer.from(hosts[0])))));
    const now = Date.now();
    const tbs = sequence(
      der(0xa0, der(0x02, Buffer.from([2]))),
      der(0x02, Buffer.from([0x01, 0x23, 0x45, 0x67])),
      algorithm,
      name,
      sequence(utcTime(new Date(now - 86_400_000)), utcTime(new Date(now + 86_400_000))),
      name,
      publicKey.export({ type: "spki", format: "der" }),
      der(
        0xa3,
        sequence(
          sequence(oid("2.5.29.17"), der(0x04, sequence(...hosts.map((host) => der(0x82, Buffer.from(host)))))),
          sequence(oid("2.5.29.19"), der(0x01, Buffer.from([0xff])), der(0x04, sequence(der(0x01, Buffer.from([0xff]))))),
        ),
      ),
    );
    const certificate = sequence(tbs, algorithm, der(0x03, Buffer.concat([Buffer.from([0]), sign("sha256", tbs, privateKey)])));
    return {
      cert: `-----BEGIN CERTIFICATE-----\n${certificate.toString("base64").match(/.{1,64}/g)!.join("\n")}\n-----END CERTIFICATE-----\n`,
      key: privateKey.export({ type: "pkcs8", format: "pem" }) as string,
    };
  }

  const HOSTS = ["registry.npmjs.org", "registry.npmmirror.com"];
  const tls = selfSigned([...HOSTS, "localhost"]);
  /** For the same hosts, but the launcher is not told to trust it. */
  const untrusted = selfSigned([...HOSTS, "localhost"]);
  // Refuses (not just logs) any connection but the ones the test allows (its
  // proxy, a host sent direct), and any lookup of a registry name: a launcher
  // without the fix fails here instead of reaching the real npm.
  const GUARD = `
import net from "node:net";
import dns from "node:dns";
if (process.env.GUARD_NODE) Object.defineProperty(process.versions, "node", { value: process.env.GUARD_NODE });
if (process.env.GUARD_WAIT) {
  const timeout = AbortSignal.timeout.bind(AbortSignal);
  AbortSignal.timeout = (ms) => timeout(Math.min(ms, Number(process.env.GUARD_WAIT)));
}
const allowed = process.env.GUARD_ALLOWED.split(",");
const names = ${JSON.stringify(["registry.npmjs.org", "registry.npmmirror.com"])};
const refusal = (what) => Object.assign(new Error("guard refused " + what), { code: "EGUARD" });
const connect = net.Socket.prototype.connect;
net.Socket.prototype.connect = function (...args) {
  const first = Array.isArray(args[0]) ? args[0][0] : args[0];
  const options = typeof first === "object" && first !== null ? first : { port: first, host: args[1] };
  const where = options.path ?? (options.host ?? "localhost") + ":" + options.port;
  process.stderr.write("guard: connect " + where + "\\n");
  if (allowed.includes(where)) return connect.apply(this, args);
  process.stderr.write("guard: refused " + where + "\\n");
  process.nextTick(() => this.destroy(refusal("a connection to " + where)));
  return this;
};
const lookup = dns.lookup;
dns.lookup = function (host, ...rest) {
  process.stderr.write("guard: lookup " + host + "\\n");
  const callback = rest.at(-1);
  if (names.some((name) => String(host).includes(name)) && typeof callback === "function") {
    process.nextTick(callback, refusal("a lookup of " + host));
    return {};
  }
  return lookup.call(this, host, ...rest);
};
const lookupPromise = dns.promises.lookup;
dns.promises.lookup = function (host, ...rest) {
  process.stderr.write("guard: lookup " + host + "\\n");
  if (names.some((name) => String(host).includes(name))) return Promise.reject(refusal("a lookup of " + host));
  return lookupPromise.call(this, host, ...rest);
};
`;

  type Connect = { atyp: number; host: string; port: number };
  const servers: { close(): void }[] = [];
  afterEach(() => {
    for (const server of servers.splice(0)) server.close();
  });

  type Registry = { secure: import("node:net").Server; plain: import("node:net").Server; seen: string[]; headers: string[] };

  /**
   * A registry fed by the SOCKS server, https on 443 and plain http on 80;
   * `paths` answers by request path. `seen` is `<scheme> <host> <path>`,
   * `headers` the user agent, accept and accept-encoding of each request.
   */
  function registry(paths: Record<string, (res: import("node:http").ServerResponse) => void>, certificate = tls): Registry {
    const seen: string[] = [];
    const headers: string[] = [];
    const handler = (scheme: string) => (req: import("node:http").IncomingMessage, res: import("node:http").ServerResponse) => {
      seen.push(`${scheme} ${req.headers.host} ${req.url}`);
      headers.push(`${req.headers["user-agent"]} | ${req.headers.accept} | ${req.headers["accept-encoding"] ?? "-"}`);
      const answer = paths[req.url ?? ""];
      if (answer) return answer(res);
      res.statusCode = 404;
      res.end();
    };
    const secure = https.createServer(certificate, handler("https"));
    const plain = http.createServer(handler("http"));
    servers.push(secure, plain);
    return { secure, plain, seen, headers };
  }

  /** A SOCKS5 server on 127.0.0.1 that logs each CONNECT and hands the tunnel to the registry by port. */
  async function socks(target: Registry | null, { refuse = false, silent = false } = {}) {
    const connects: Connect[] = [];
    const server = net.createServer((client) => {
      client.on("error", () => {});
      if (silent) return;
      let buffered = Buffer.alloc(0);
      let greeted = false;
      const onData = (chunk: Buffer) => {
        buffered = Buffer.concat([buffered, chunk]);
        if (!greeted) {
          if (buffered.length < 2 || buffered.length < 2 + buffered[1]) return;
          buffered = buffered.subarray(2 + buffered[1]);
          greeted = true;
          client.write(Buffer.from([5, 0]));
        }
        if (buffered.length < 5) return;
        const atyp = buffered[3];
        const end = atyp === 3 ? 5 + buffered[4] : 8;
        if (buffered.length < end + 2) return;
        const host = atyp === 3 ? buffered.subarray(5, end).toString() : [...buffered.subarray(4, 8)].join(".");
        connects.push({ atyp, host, port: buffered.readUInt16BE(end) });
        client.off("data", onData);
        client.write(Buffer.from([5, refuse ? 5 : 0, 0, 1, 0, 0, 0, 0, 0, 0]));
        const server = { 443: target?.secure, 80: target?.plain }[connects.at(-1)!.port];
        if (refuse || !server) return client.end();
        server.emit("connection", client);
      };
      client.on("data", onData);
    });
    servers.push(server);
    await new Promise<void>((done) => server.listen(0, "127.0.0.1", () => done()));
    return { port: (server.address() as import("node:net").AddressInfo).port, connects };
  }

  /**
   * An HTTP proxy that logs each CONNECT and its Host, and hands the tunnel to
   * the registry by port, on TLS with the certificate `secure`. `answer` is
   * what it says instead (then it hangs up); `answers` how many tunnels it
   * opens before it stops answering; `auth` the `user:password` it wants;
   * `split` cuts its reply in two.
   */
  async function httpProxy(target: Registry | null, { answer, answers = Infinity, auth, silent = false, secure, split = false }: { answer?: string; answers?: number; auth?: string; silent?: boolean; secure?: typeof tls; split?: boolean } = {}) {
    const connects: string[] = [];
    const hosts: string[] = [];
    const onClient = (client: import("node:net").Socket) => {
      client.on("error", () => {});
      if (silent) return;
      let head = "";
      const onData = (chunk: Buffer) => {
        head += chunk.toString("latin1");
        if (!head.includes("\r\n\r\n")) return;
        client.off("data", onData);
        const [request, ...headers] = head.split("\r\n");
        connects.push(request);
        hosts.push(headers.find((line) => line.startsWith("Host: "))?.slice("Host: ".length) ?? "");
        if (connects.length > answers) return;
        if (answer !== undefined) return client.end(answer);
        const given = headers.find((line) => line.startsWith("Proxy-Authorization: "))?.slice("Proxy-Authorization: ".length);
        if (given !== (auth && `Basic ${Buffer.from(auth).toString("base64")}`)) return client.end("HTTP/1.1 407 Proxy Authentication Required\r\n\r\n");
        const open = () => (request.includes(":443 ") ? target?.secure : target?.plain)!.emit("connection", client);
        if (!split) {
          client.write("HTTP/1.1 200 Connection established\r\n\r\n");
          return open();
        }
        client.write("HTTP/1.1 200 Connection established\r\n\r");
        setTimeout(() => client.write("\n", open), 100);
      };
      client.on("data", onData);
    };
    const server = secure ? createTlsServer(secure, onClient) : net.createServer(onClient);
    servers.push(server);
    await new Promise<void>((done) => server.listen(0, "127.0.0.1", () => done()));
    return { port: (server.address() as import("node:net").AddressInfo).port, connects, hosts };
  }

  /** `localhost:<port>` where the https side of `target` answers without a proxy. */
  async function reachableDirectly(target: () => Registry) {
    const server = net.createServer((client) => target().secure.emit("connection", client));
    servers.push(server);
    await new Promise<void>((done) => server.listen(0, "127.0.0.1", () => done()));
    return `localhost:${(server.address() as import("node:net").AddressInfo).port}`;
  }

  /** A port nothing listens on. */
  async function closedPort() {
    const server = net.createServer();
    await new Promise<void>((done) => server.listen(0, "127.0.0.1", () => done()));
    const { port } = server.address() as import("node:net").AddressInfo;
    await new Promise((done) => server.close(done));
    return port;
  }

  /** `readAfter`: milliseconds before anything reads the launcher's output. */
  function launchThrough(proxy: string, extra: Record<string, string> = {}, { readAfter = 0 } = {}) {
    const address = new URL(proxy);
    writeFileSync(join(home, "ca.pem"), tls.cert);
    writeFileSync(join(home, "guard.mjs"), GUARD);
    const env: Record<string, string> = {
      HOME: home,
      USERPROFILE: home,
      VIBE_USAGE_CONFIG_DIR: home,
      NODE_EXTRA_CA_CERTS: join(home, "ca.pem"),
      // What the app sets for a SOCKS-only route (`system_proxy::proxy_variables`).
      HTTPS_PROXY: proxy,
      HTTP_PROXY: proxy,
      ALL_PROXY: proxy,
      NODE_USE_ENV_PROXY: "0",
      NO_PROXY: "localhost,127.0.0.1,::1,[::1]",
      GUARD_ALLOWED: `${address.hostname}:${address.port}`,
      ...extra,
    };
    // Windows sockets need the system directory.
    for (const name of ["SystemRoot", "SYSTEMROOT"]) if (process.env[name]) env[name] = process.env[name]!;
    return new Promise<{ status: number | null; stdout: string; stderr: string[]; guard: string[]; closedAt: number }>((done) => {
      const child = spawn(process.execPath, [`--import=${pathToFileURL(join(home, "guard.mjs")).href}`, LAUNCHER, "sync"], { cwd: home, env, timeout: 30_000 });
      let stdout = "";
      let stderr = "";
      setTimeout(() => {
        child.stdout.on("data", (data) => (stdout += data));
        child.stderr.on("data", (data) => (stderr += data));
      }, readAfter);
      child.on("close", (status) => {
        const lines = stderr.split(/\r?\n/).filter(Boolean);
        done({
          status,
          stdout,
          stderr: lines.filter((line) => !line.startsWith("guard: ")),
          guard: lines.filter((line) => line.startsWith("guard: ")).map((line) => line.slice("guard: ".length)),
          closedAt: Date.now(),
        });
      });
    });
  }

  /** Only the proxy was ever connected to, and no registry name was looked up here. */
  function onlyThroughProxy(guard: string[], port: number, { reached = false, host = "127.0.0.1" } = {}) {
    expect(guard.filter((line) => line.startsWith("refused "))).toEqual([]);
    expect(guard.filter((line) => line.startsWith("connect ")).every((line) => line === `connect ${host}:${port}`)).toBe(true);
    expect(guard.filter((line) => line.startsWith("lookup ") && HOSTS.some((host) => line.includes(host)))).toEqual([]);
    if (reached) expect(guard).toContain(`connect ${host}:${port}`);
  }

  /**
   * `latest` and its tarball (by default at `https://<host>/fake/-/moved.tgz`,
   * redirected to the file), as a registry serves them.
   */
  function publishedOn(host: string, version: string, { tarball = `https://${host}/fake/-/moved.tgz`, movedTo = `/fake/-/fake-${version}.tgz`, certificate = tls } = {}) {
    const tgz = npmPack({
      "package.json": JSON.stringify({ name: "@vibe-cafe/vibe-usage", version, type: "module" }),
      "src/index.js": `export async function run(argv) { process.stdout.write("ran ${version} " + argv.join(" ") + "\\n"); }\n`,
    });
    const integrity = `sha512-${createHash("sha512").update(tgz).digest("base64")}`;
    return registry({
      "/@vibe-cafe/vibe-usage/latest": (res) => {
        res.setHeader("content-type", "application/json");
        res.end(JSON.stringify({ version, dist: { tarball, integrity } }));
      },
      "/fake/-/moved.tgz": (res) => {
        res.statusCode = 302;
        res.setHeader("location", movedTo);
        res.end();
      },
      [`/fake/-/fake-${version}.tgz`]: (res) => res.end(tgz),
    }, certificate);
  }

  it("asks for latest and downloads it through the proxy, by name, never directly", async () => {
    const published = publishedOn("registry.npmjs.org", "9.9.9");
    const proxy = await socks(published);
    const run = await launchThrough(`socks5://127.0.0.1:${proxy.port}`);
    expect(run.stderr).toEqual([]);
    expect(run.status).toBe(0);
    expect(run.stdout).toBe("ran 9.9.9 sync\n");
    // Each request, the redirect included, is its own tunnel, named by host (ATYP 3).
    expect(proxy.connects).toEqual(Array(3).fill({ atyp: 3, host: "registry.npmjs.org", port: 443 }));
    expect(published.seen).toEqual([
      "https registry.npmjs.org /@vibe-cafe/vibe-usage/latest",
      "https registry.npmjs.org /fake/-/moved.tgz",
      "https registry.npmjs.org /fake/-/fake-9.9.9.tgz",
    ]);
    // The headers `fetch` sends that matter; no compression asked for.
    expect(published.headers).toEqual(Array(3).fill("node | */* | -"));
    onlyThroughProxy(run.guard, proxy.port, { reached: true });
  }, 30_000);

  it("downloads an http tarball the mirror names through the proxy", async () => {
    writeFileSync(join(home, ".npmrc"), "registry=https://registry.npmmirror.com\n");
    const published = publishedOn("registry.npmmirror.com", "9.9.7", { tarball: "http://registry.npmmirror.com/fake/-/fake-9.9.7.tgz" });
    const proxy = await socks(published);
    const run = await launchThrough(`socks5://127.0.0.1:${proxy.port}`);
    expect(run.status).toBe(0);
    expect(run.stdout).toBe("ran 9.9.7 sync\n");
    expect(published.seen).toEqual([
      "https registry.npmmirror.com /@vibe-cafe/vibe-usage/latest",
      "http registry.npmmirror.com /fake/-/fake-9.9.7.tgz",
    ]);
    expect(proxy.connects.map(({ host, port }) => `${host}:${port}`)).toEqual(["registry.npmmirror.com:443", "registry.npmmirror.com:80"]);
    onlyThroughProxy(run.guard, proxy.port, { reached: true });
  }, 30_000);

  it("follows an https redirect to http through the proxy", async () => {
    const published = publishedOn("registry.npmjs.org", "9.9.6", { movedTo: "http://registry.npmjs.org/fake/-/fake-9.9.6.tgz" });
    const proxy = await socks(published);
    const run = await launchThrough(`socks5://127.0.0.1:${proxy.port}`);
    expect(run.status).toBe(0);
    expect(run.stdout).toBe("ran 9.9.6 sync\n");
    expect(published.seen.at(-1)).toBe("http registry.npmjs.org /fake/-/fake-9.9.6.tgz");
    expect(proxy.connects.map(({ port }) => port)).toEqual([443, 443, 80]);
    onlyThroughProxy(run.guard, proxy.port, { reached: true });
  }, 30_000);

  it("asks the mirror the npmrc names through the proxy too", async () => {
    writeFileSync(join(home, ".npmrc"), "registry=https://registry.npmmirror.com\n");
    const published = publishedOn("registry.npmmirror.com", "9.9.8");
    const proxy = await socks(published);
    const run = await launchThrough(`socks5h://127.0.0.1:${proxy.port}`);
    expect(run.status).toBe(0);
    expect(run.stdout).toBe("ran 9.9.8 sync\n");
    expect(new Set(proxy.connects.map(({ atyp, host, port }) => `${atyp} ${host}:${port}`))).toEqual(new Set(["3 registry.npmmirror.com:443"]));
    onlyThroughProxy(run.guard, proxy.port, { reached: true });
  }, 30_000);

  it("runs the cached CLI when the proxy is closed, and never connects directly", async () => {
    cache({ "1.0.0": {} });
    const port = await closedPort();
    const run = await launchThrough(`socks5://127.0.0.1:${port}`);
    expect(run.status).toBe(0);
    expect(run.stdout).toBe("ran 1.0.0 sync\n");
    expect(run.stderr).toHaveLength(1);
    expect(run.stderr[0]).toMatch(new RegExp(`^${NOTICE} stage=network; .*ECONNREFUSED`));
    onlyThroughProxy(run.guard, port);
  }, 30_000);

  it("fails as before with nothing cached when the proxy is closed, never directly", async () => {
    const port = await closedPort();
    const run = await launchThrough(`socks5://127.0.0.1:${port}`);
    expect(run.status).toBe(1);
    expect(run.stdout).toBe("");
    expect(run.stderr[0]).toMatch(new RegExp(`^${FAILURE} `));
    // Read like fetch's own failure, so the apps file it under network problems.
    expect(run.stderr.join("\n")).toContain("fetch failed: connect ECONNREFUSED");
    onlyThroughProxy(run.guard, port, { reached: true });
  }, 30_000);

  it("treats a refused tunnel as a network failure", async () => {
    cache({ "1.0.0": {} });
    const proxy = await socks(null, { refuse: true });
    const run = await launchThrough(`socks5://127.0.0.1:${proxy.port}`);
    expect(run.stdout).toBe("ran 1.0.0 sync\n");
    expect(run.stderr[0]).toMatch(new RegExp(`^${NOTICE} stage=network; .*refused the connection to registry\\.npmjs\\.org:443`));
    expect(proxy.connects).toEqual([{ atyp: 3, host: "registry.npmjs.org", port: 443 }]);
    onlyThroughProxy(run.guard, proxy.port);
  }, 30_000);

  it("gives up on a proxy that never answers at the usual wait, never directly", async () => {
    cache({ "1.0.0": {} });
    const proxy = await socks(null, { silent: true });
    const started = Date.now();
    const run = await launchThrough(`socks5://127.0.0.1:${proxy.port}`);
    expect(run.stdout).toBe("ran 1.0.0 sync\n");
    expect(run.stderr[0]).toMatch(new RegExp(`^${NOTICE} stage=network; .*timeout`));
    expect(Date.now() - started).toBeLessThan(25_000);
    onlyThroughProxy(run.guard, proxy.port);
  }, 40_000);

  it("sends nothing through a proxy it cannot follow, and nothing directly", async () => {
    cache({ "1.0.0": {} });
    const run = await launchThrough("socks4://127.0.0.1:1080");
    expect(run.stdout).toBe("ran 1.0.0 sync\n");
    expect(run.stderr[0]).toMatch(new RegExp(`^${NOTICE} stage=network; .*cannot follow the socks4 proxy \\(only HTTP and SOCKS5\\)`));
    expect(run.guard.filter((line) => line.startsWith("connect "))).toEqual([]);
  }, 30_000);

  it("sends nothing under Bun (the macOS app's last runtime), which cannot be handed a tunnel", () => {
    cache({ "1.0.0": {} });
    pretend("bun", "1.2.0");
    const run = launch({ latest: { type: "network" } }, { ALL_PROXY: "socks5://127.0.0.1:1" });
    expect(run.urls).toEqual([]);
    expect(run.stdout).toBe("ran 1.0.0 sync\n");
    expect(run.notices[0]).toMatch(/stage=network; .*cannot follow a SOCKS proxy under Bun/);
  });

  it("fetches as before with an HTTP proxy, or for a host on the bypass list", () => {
    const plan = { latest: { type: "network" } as Answer };
    cache({ "1.0.0": {} });
    pretend("node", "22.22.2");
    const viaHttp = launch(plan, { HTTPS_PROXY: "http://127.0.0.1:7890", NODE_USE_ENV_PROXY: "1" });
    expect(viaHttp.urls).toEqual(["https://registry.npmjs.org/@vibe-cafe/vibe-usage/latest"]);
    expect(viaHttp.requests[0].options).toEqual(["signal"]);
    // A host the user's rules (or the PAC, through the app) send direct.
    const bypassed = launch(plan, { ALL_PROXY: "socks5://127.0.0.1:1", NO_PROXY: "localhost,.npmjs.org" });
    expect(bypassed.urls).toEqual(["https://registry.npmjs.org/@vibe-cafe/vibe-usage/latest"]);
    // An HTTP proxy for https beside a SOCKS ALL_PROXY: https takes the HTTP one.
    const mixed = launch(plan, { HTTPS_PROXY: "http://127.0.0.1:7890", ALL_PROXY: "socks5://127.0.0.1:1", NODE_USE_ENV_PROXY: "1" });
    expect(mixed.urls).toEqual(["https://registry.npmjs.org/@vibe-cafe/vibe-usage/latest"]);
  });

  /**
   * An HTTP proxy the way the app hands it over, under a Node that ignores
   * `NODE_USE_ENV_PROXY`: the version is pretended, and the switch left off so
   * that a newer Node running these tests ignores the proxy too.
   */
  const launchOldNode = (proxy: string, extra: Record<string, string> = {}) =>
    launchThrough(proxy, { ALL_PROXY: "", GUARD_NODE: "22.20.0", ...extra });

  it.each([
    ["20.9.0", false],
    ["20.19.5", false],
    ["22.20.0", false],
    ["22.21.0", true],
    ["23.11.1", false],
    ["24.4.1", false],
    ["24.5.0", true],
    ["26.8.1", true],
  ])("leaves an HTTP proxy to fetch only where the runtime follows it (Node %s: %s)", (version, follows) => {
    cache({ "1.0.0": {} });
    pretend("node", version);
    // The closed port the app names when it cannot read the system's proxy.
    const run = launch({ latest: { type: "network" } }, { HTTPS_PROXY: "http://127.0.0.1:1", HTTP_PROXY: "http://127.0.0.1:1", NODE_USE_ENV_PROXY: "1" });
    expect(run.urls).toEqual(follows ? ["https://registry.npmjs.org/@vibe-cafe/vibe-usage/latest"] : []);
    expect(run.stdout).toBe("ran 1.0.0 sync\n");
    expect(run.notices[0]).toMatch(follows ? /stage=network; .*ETIMEDOUT/ : /stage=network; .*fetch failed: connect ECONNREFUSED 127\.0\.0\.1:1\)/);
  }, 30_000);

  it("leaves an HTTP proxy to fetch under Bun, whatever Node version it reports", () => {
    cache({ "1.0.0": {} });
    pretend("node", "22.6.0");
    pretend("bun", "1.2.0");
    const run = launch({ latest: { type: "network" } }, { HTTPS_PROXY: "http://127.0.0.1:1" });
    expect(run.urls).toEqual(["https://registry.npmjs.org/@vibe-cafe/vibe-usage/latest"]);
  });

  it("leaves a request to fetch under an older Node with no proxy, or for a host on the bypass list", () => {
    cache({ "1.0.0": {} });
    pretend("node", "22.20.0");
    const direct = launch({ latest: { type: "network" } });
    expect(direct.urls).toEqual(["https://registry.npmjs.org/@vibe-cafe/vibe-usage/latest"]);
    expect(direct.requests[0].options).toEqual(["signal"]);
    // A redirect may lead to a host that is not on the list: not followed here.
    const bypassed = launch({ latest: { type: "network" } }, { HTTPS_PROXY: "http://127.0.0.1:1", NO_PROXY: "localhost,registry.npmjs.org" });
    expect(bypassed.urls).toEqual(direct.urls);
    expect(bypassed.requests[0].options).toEqual(["redirect", "signal"]);
    expect(bypassed.stderr).toEqual(direct.stderr);
  });

  it("goes through an HTTP proxy itself under an older Node, redirects included, never directly", async () => {
    const published = publishedOn("registry.npmjs.org", "9.9.9");
    const proxy = await httpProxy(published);
    const run = await launchOldNode(`http://127.0.0.1:${proxy.port}`);
    expect(run.stderr).toEqual([]);
    expect(run.status).toBe(0);
    expect(run.stdout).toBe("ran 9.9.9 sync\n");
    expect(proxy.connects).toEqual(Array(3).fill("CONNECT registry.npmjs.org:443 HTTP/1.1"));
    expect(published.seen).toEqual([
      "https registry.npmjs.org /@vibe-cafe/vibe-usage/latest",
      "https registry.npmjs.org /fake/-/moved.tgz",
      "https registry.npmjs.org /fake/-/fake-9.9.9.tgz",
    ]);
    expect(published.headers).toEqual(Array(3).fill("node | */* | -"));
    onlyThroughProxy(run.guard, proxy.port, { reached: true });
  }, 30_000);

  it("downloads an http tarball through the HTTP proxy, from the mirror the npmrc names", async () => {
    writeFileSync(join(home, ".npmrc"), "registry=https://registry.npmmirror.com\n");
    const published = publishedOn("registry.npmmirror.com", "9.9.7", { movedTo: "http://registry.npmmirror.com/fake/-/fake-9.9.7.tgz" });
    const proxy = await httpProxy(published);
    const run = await launchOldNode(`http://127.0.0.1:${proxy.port}`);
    expect(run.stdout).toBe("ran 9.9.7 sync\n");
    expect(published.seen.at(-1)).toBe("http registry.npmmirror.com /fake/-/fake-9.9.7.tgz");
    expect(proxy.connects).toEqual([443, 443, 80].map((port) => `CONNECT registry.npmmirror.com:${port} HTTP/1.1`));
    onlyThroughProxy(run.guard, proxy.port, { reached: true });
  }, 30_000);

  it("signs in to an HTTP proxy, and never prints the password", async () => {
    const published = publishedOn("registry.npmjs.org", "9.9.9");
    const proxy = await httpProxy(published, { auth: "some user:p@ss:word" });
    cache({ "1.0.0": {} });
    const refused = await launchOldNode(`http://someone:s3cret@127.0.0.1:${proxy.port}`);
    expect(refused.stdout).toBe("ran 1.0.0 sync\n");
    expect(refused.stderr[0]).toMatch(new RegExp(`^${NOTICE} stage=network; .*fetch failed: HTTP proxy 127\\.0\\.0\\.1:\\d+ refused the connection to registry\\.npmjs\\.org:443 \\(status 407\\)`));
    expect(refused.stderr.join("\n")).not.toMatch(/someone|s3cret/);
    onlyThroughProxy(refused.guard, proxy.port, { reached: true });
    const run = await launchOldNode(`http://some%20user:p%40ss%3Aword@127.0.0.1:${proxy.port}`);
    expect(run.stderr).toEqual([]);
    expect(run.stdout).toBe("ran 9.9.9 sync\n");
    onlyThroughProxy(run.guard, proxy.port, { reached: true });
  }, 30_000);

  it("goes through an https:// proxy, which the app passes for a PAC's HTTPS entry", async () => {
    const published = publishedOn("registry.npmjs.org", "9.9.9");
    const proxy = await httpProxy(published, { secure: tls });
    const run = await launchOldNode(`https://localhost:${proxy.port}`);
    expect(run.stderr).toEqual([]);
    expect(run.stdout).toBe("ran 9.9.9 sync\n");
    expect(proxy.connects).toEqual(Array(3).fill("CONNECT registry.npmjs.org:443 HTTP/1.1"));
    onlyThroughProxy(run.guard, proxy.port, { reached: true, host: "localhost" });
  }, 30_000);

  it.each([
    ["refuses the tunnel", "HTTP/1.1 502 Bad Gateway\r\n\r\n", "refused the connection to registry\\.npmjs\\.org:443 \\(status 502\\)"],
    ["hangs up during the handshake", "HTTP/1.1 200 Conn", "closed the connection"],
    ["is not an HTTP proxy", "hello\r\n\r\n", "answered with a malformed reply"],
  ])("runs the cached CLI when the HTTP proxy %s, never directly", async (_, answer, reason) => {
    cache({ "1.0.0": {} });
    const proxy = await httpProxy(null, { answer });
    const run = await launchOldNode(`http://127.0.0.1:${proxy.port}`);
    expect(run.stdout).toBe("ran 1.0.0 sync\n");
    expect(run.stderr).toHaveLength(1);
    expect(run.stderr[0]).toMatch(new RegExp(`^${NOTICE} stage=network; .*fetch failed: HTTP proxy 127\\.0\\.0\\.1:\\d+ ${reason}`));
    onlyThroughProxy(run.guard, proxy.port, { reached: true });
  }, 30_000);

  it("runs the cached CLI, or fails with nothing cached, when the HTTP proxy is closed, never directly", async () => {
    const port = await closedPort();
    const failed = await launchOldNode(`http://127.0.0.1:${port}`);
    expect(failed.status).toBe(1);
    expect(failed.stderr[0]).toMatch(new RegExp(`^${FAILURE} TypeError: fetch failed: connect ECONNREFUSED`));
    onlyThroughProxy(failed.guard, port, { reached: true });
    cache({ "1.0.0": {} });
    const run = await launchOldNode(`http://127.0.0.1:${port}`);
    expect(run.stdout).toBe("ran 1.0.0 sync\n");
    expect(run.stderr[0]).toMatch(new RegExp(`^${NOTICE} stage=network; .*ECONNREFUSED`));
    onlyThroughProxy(run.guard, port, { reached: true });
  }, 30_000);

  it("gives up on an HTTP proxy that never answers at the usual wait, never directly", async () => {
    cache({ "1.0.0": {} });
    const proxy = await httpProxy(null, { silent: true });
    const started = Date.now();
    const run = await launchOldNode(`http://127.0.0.1:${proxy.port}`);
    expect(run.stdout).toBe("ran 1.0.0 sync\n");
    expect(run.stderr[0]).toMatch(new RegExp(`^${NOTICE} stage=network; .*timeout`));
    expect(Date.now() - started).toBeLessThan(25_000);
    onlyThroughProxy(run.guard, proxy.port, { reached: true });
  }, 40_000);

  it.each([
    ["does not parse", "http://someone:s3cret@:8080", "the proxy address does not parse"],
    ["is of another kind", "ftp://someone:s3cret@127.0.0.1:8080", "cannot follow the ftp proxy"],
    ["has a scheme named like an object's own member", "constructor://someone:s3cret@127.0.0.1:8080", "cannot follow the constructor proxy"],
  ])("sends nothing when the proxy address %s, and never prints it", async (_, address, reason) => {
    cache({ "1.0.0": {} });
    const run = await launchOldNode("http://127.0.0.1:1", { HTTPS_PROXY: address, HTTP_PROXY: address });
    expect(run.stdout).toBe("ran 1.0.0 sync\n");
    expect(run.stderr[0]).toMatch(new RegExp(`^${NOTICE} stage=network; .*${reason}`));
    expect(run.stderr.join("\n")).not.toMatch(/someone|s3cret/);
    expect(run.guard.filter((line) => line.startsWith("connect "))).toEqual([]);
  }, 30_000);

  // Every hop is routed by its own address, whichever kind of proxy the launcher goes through itself.
  describe.each([
    ["an HTTP proxy under an older Node", async (target: Registry) => {
      const proxy = await httpProxy(target);
      return { address: `http://127.0.0.1:${proxy.port}`, port: proxy.port, names: () => proxy.connects.map((line) => line.split(" ")[1]), extra: { ALL_PROXY: "", GUARD_NODE: "22.20.0" } };
    }],
    ["a SOCKS5 proxy", async (target: Registry) => {
      const proxy = await socks(target);
      return { address: `socks5://127.0.0.1:${proxy.port}`, port: proxy.port, names: () => proxy.connects.map(({ host, port }) => `${host}:${port}`), extra: {} };
    }],
  ])("with %s", (_, start) => {
    it("goes directly to a host on the bypass list a proxied host redirects to", async () => {
      let published: Registry;
      const direct = await reachableDirectly(() => published);
      published = publishedOn("registry.npmjs.org", "9.9.9", { movedTo: `https://${direct}/fake/-/fake-9.9.9.tgz` });
      const proxy = await start(published);
      const run = await launchThrough(proxy.address, { ...proxy.extra, GUARD_ALLOWED: `127.0.0.1:${proxy.port},${direct}` });
      expect(run.stderr).toEqual([]);
      expect(run.stdout).toBe("ran 9.9.9 sync\n");
      expect(proxy.names()).toEqual(["registry.npmjs.org:443", "registry.npmjs.org:443"]);
      expect(published.seen.at(-1)).toBe(`https ${direct} /fake/-/fake-9.9.9.tgz`);
      expect(run.guard.filter((line) => line.startsWith("connect "))).toEqual([
        `connect 127.0.0.1:${proxy.port}`, `connect 127.0.0.1:${proxy.port}`, `connect ${direct}`,
      ]);
    }, 30_000);

    it("goes through the proxy to a host off the list a bypassed host redirects to, never directly", async () => {
      let published: Registry;
      const direct = await reachableDirectly(() => published);
      writeFileSync(join(home, ".npmrc"), `registry=https://${direct}\n`);
      published = publishedOn(direct, "9.9.9", { movedTo: "https://registry.npmmirror.com/fake/-/fake-9.9.9.tgz" });
      const proxy = await start(published);
      const run = await launchThrough(proxy.address, { ...proxy.extra, GUARD_ALLOWED: `127.0.0.1:${proxy.port},${direct}` });
      expect(run.stderr).toEqual([]);
      expect(run.stdout).toBe("ran 9.9.9 sync\n");
      expect(proxy.names()).toEqual(["registry.npmmirror.com:443"]);
      expect(published.seen).toEqual([
        `https ${direct} /@vibe-cafe/vibe-usage/latest`,
        `https ${direct} /fake/-/moved.tgz`,
        "https registry.npmmirror.com /fake/-/fake-9.9.9.tgz",
      ]);
      expect(run.guard.filter((line) => line.startsWith("refused ") || HOSTS.some((host) => line.includes(host)))).toEqual([]);
    }, 30_000);
  });

  it("goes through the http proxy when an https host redirects to http", async () => {
    const published = publishedOn("registry.npmjs.org", "9.9.9", { movedTo: "http://registry.npmjs.org/fake/-/fake-9.9.9.tgz" });
    const [forHttps, forHttp] = [await httpProxy(published), await httpProxy(published)];
    const run = await launchOldNode(`http://127.0.0.1:${forHttps.port}`, {
      HTTP_PROXY: `http://127.0.0.1:${forHttp.port}`,
      GUARD_ALLOWED: `127.0.0.1:${forHttps.port},127.0.0.1:${forHttp.port}`,
    });
    expect(run.stderr).toEqual([]);
    expect(run.stdout).toBe("ran 9.9.9 sync\n");
    expect(forHttps.connects).toEqual(Array(2).fill("CONNECT registry.npmjs.org:443 HTTP/1.1"));
    expect(forHttp.connects).toEqual(["CONNECT registry.npmjs.org:80 HTTP/1.1"]);
    expect(run.guard.filter((line) => line.startsWith("refused "))).toEqual([]);
  }, 30_000);

  it.each([
    ["the https:// proxy", untrusted, tls],
    ["the registry behind the proxy", tls, untrusted],
  ])("does not accept a certificate it does not trust from %s", async (_, ofProxy, ofRegistry) => {
    cache({ "1.0.0": {} });
    const published = publishedOn("registry.npmjs.org", "9.9.9", { certificate: ofRegistry });
    const proxy = await httpProxy(published, { secure: ofProxy });
    const run = await launchOldNode(`https://localhost:${proxy.port}`);
    expect(run.stdout).toBe("ran 1.0.0 sync\n");
    expect(run.stderr[0]).toMatch(new RegExp(`^${NOTICE} stage=network; .*certificate`));
    expect(published.seen).toEqual([]);
    onlyThroughProxy(run.guard, proxy.port, { reached: true, host: "localhost" });
  }, 30_000);

  it("reads a CONNECT reply that arrives in two parts", async () => {
    const proxy = await httpProxy(publishedOn("registry.npmjs.org", "9.9.9"), { split: true });
    const run = await launchOldNode(`http://127.0.0.1:${proxy.port}`);
    expect(run.stderr).toEqual([]);
    expect(run.stdout).toBe("ran 9.9.9 sync\n");
    onlyThroughProxy(run.guard, proxy.port, { reached: true });
  }, 30_000);

  it("names an IPv6 registry to an HTTP proxy in brackets", async () => {
    writeFileSync(join(home, ".npmrc"), "registry=https://[2001:db8::1]\n");
    cache({ "1.0.0": {} });
    const proxy = await httpProxy(null, { answer: "HTTP/1.1 502 Bad Gateway\r\n\r\n" });
    const run = await launchOldNode(`http://127.0.0.1:${proxy.port}`);
    expect(run.stdout).toBe("ran 1.0.0 sync\n");
    expect(proxy.connects).toEqual(["CONNECT [2001:db8::1]:443 HTTP/1.1"]);
    expect(proxy.hosts).toEqual(["[2001:db8::1]:443"]);
    onlyThroughProxy(run.guard, proxy.port, { reached: true });
  }, 30_000);

  /**
   * vibe-usage-windows#214: `fetch` gives up on time, but the CONNECT it sent
   * used to keep the launcher alive for five minutes after the CLI was done.
   * Shows only on a Node whose `fetch` follows the proxy (from 22.21 and 24.5,
   * as in CI); an older one takes the launcher's own tunnel here.
   */
  describe("or an HTTP proxy it does follow, which stops answering", () => {
    /** The cached CLI, `run()` being `body`. */
    const cachedCli = (body: string) => {
      cache({ "1.0.0": {} });
      writeFileSync(join(home, "cli-cache", "1.0.0", "package", "src", "index.js"), `export async function run() {\n${body}\n}\n`);
    };
    const launchFollowed = (proxy: { port: number }, options?: { readAfter: number }) =>
      launchThrough(`http://127.0.0.1:${proxy.port}`, { ALL_PROXY: "", NODE_USE_ENV_PROXY: "1", GUARD_WAIT: "3000" }, options);
    const notices = (run: { stderr: string[] }) => run.stderr.filter((line) => line.startsWith(NOTICE));

    it.each([
      ["latest", 0, "network", ["registry.npmjs.org"]],
      ["the tarball", 1, "download", ["registry.npmjs.org", "registry.npmmirror.com"]],
    ])("exits with the CLI when the proxy is silent about %s, asked once", async (_, answers, stage, hosts) => {
      cachedCli(`
        await new Promise((resolve) => setTimeout(resolve, 200));
        process.exitCode = 3;
        process.stdout.write("done " + Date.now() + "\\n");`);
      const published = publishedOn("registry.npmjs.org", "9.9.9", { tarball: "https://registry.npmmirror.com/fake/-/fake-9.9.9.tgz" });
      const proxy = await httpProxy(published, { answers });
      const run = await launchFollowed(proxy);
      expect(run.status).toBe(3);
      expect(run.stdout).toMatch(/^done \d+\n$/);
      expect(run.closedAt - Number(run.stdout.slice("done ".length))).toBeLessThan(10_000);
      expect(notices(run)).toHaveLength(1);
      expect(notices(run)[0]).toMatch(new RegExp(`^${NOTICE} stage=${stage}; .*timeout`));
      // Given up is given up: closing the connection does not ask again.
      expect(proxy.connects).toEqual(hosts.map((host) => `CONNECT ${host}:443 HTTP/1.1`));
      onlyThroughProxy(run.guard, proxy.port, { reached: true });
    }, 40_000);

    it.each([
      ["never returns, like the daemon", `
        for (let i = 1; ; i++) {
          await new Promise((resolve) => setTimeout(resolve, 250));
          process.stdout.write("tick " + i + "\\n");
          if (i === 10) process.exit(0);
        }`],
      ["returns with work still under way", `
        let i = 0;
        const timer = setInterval(() => {
          process.stdout.write("tick " + ++i + "\\n");
          if (i === 10) clearInterval(timer);
        }, 250);`],
    ])("does not end a CLI whose run() %s", async (_, body) => {
      cachedCli(body);
      const proxy = await httpProxy(null, { answers: 0 });
      const run = await launchFollowed(proxy);
      expect(run.status).toBe(0);
      expect(run.stdout).toBe(Array.from({ length: 10 }, (_, i) => `tick ${i + 1}\n`).join(""));
      expect(proxy.connects).toHaveLength(1);
    }, 40_000);

    it("passes on all of a large output to a slow reader", async () => {
      cachedCli(`
        for (let i = 0; i < 40; i++) {
          process.stdout.write("o".repeat(100_000) + "\\n");
          process.stderr.write("e".repeat(25_000) + "\\n");
        }`);
      const proxy = await httpProxy(null, { answers: 0 });
      const run = await launchFollowed(proxy, { readAfter: 5_000 });
      expect(run.status).toBe(0);
      expect(run.stdout.length).toBe(40 * 100_001);
      expect(run.stderr.filter((line) => line === "e".repeat(25_000))).toHaveLength(40);
      expect(proxy.connects).toHaveLength(1);
    }, 40_000);
  });
});
