import { describe, expect, test } from "vitest";
import { readdirSync, readFileSync } from "node:fs";
import { join, win32 } from "node:path";

// Static checks for the one-click update flow (docs/WINDOWS_UPDATE.md). The
// installer itself is only built by the release workflow on Windows, so these
// pin the contracts that a normal CI run can still see.

const updater = readFileSync("crates/backend/src/services/updater.rs", "utf-8");
const workflow = readFileSync(".github/workflows/release.yml", "utf-8");
const build = readFileSync(".github/actions/windows-installer/action.yml", "utf-8");

test("the installer accepts all update switches sent by the backend", () => {
  expect(updater).toContain('pub const INSTALLER_ARGS: [&str; 3] = ["/P", "/UPDATE", "/R"];');
  const installer = readFileSync("native/installer/vibe-usage.nsi", "utf-8");
  for (const flag of ["/P", "/UPDATE", "/R"]) {
    expect(installer).toContain('${GetOptions} $VuArgs "' + flag + '" $0');
  }
});

describe("release workflow", () => {
  test("the rehearsal's direct HTTPS requests target the feed listener and keep its certificate hostname", () => {
    const rehearsal = readFileSync("native/installer/ci/rehearse-update.ps1", "utf-8");
    const feed = readFileSync("native/installer/ci/update_feed.py", "utf-8");
    const address = /ThreadingHTTPServer\(\("([^"]+)"/.exec(feed)?.[1];
    expect(address).toBe("127.0.0.1");
    expect(rehearsal).toContain(`'--resolve', 'localhost:18443:${address}'`);
    expect(rehearsal).toContain("DNS:localhost");
    expect(rehearsal).not.toMatch(/--insecure|-SkipCertificateCheck/i);
  });

  test("the hosted rehearsal installs and removes its leaf without an interactive user-root prompt", () => {
    const rehearsal = readFileSync("native/installer/ci/rehearse-update.ps1", "utf-8");
    expect(rehearsal).not.toMatch(/CurrentUser\\Root/i);
    expect(rehearsal).toMatch(/-addstore['"],\s*['"]Root/i);
    expect(rehearsal).toMatch(/-delstore['"],\s*['"]Root['"],\s*\$thumbprint/i);
  });

  test.each(["native/installer/vibe-usage.nsi"])(
    "Windows makensis can find the file-relative headers in %s",
    (script) => {
      const source = readFileSync(script, "utf-8");
      const fileDir = win32.dirname(win32.normalize(script));
      for (const [, suffix] of source.matchAll(/^\s*!include\s+"\$\{__FILEDIR__\}([^"]+)"/gm)) {
        // Windows !include splits only at backslashes, then matches directory entries.
        // Normalizing the suffix here would hide the mixed-separator failure.
        const parts = (fileDir + suffix).split("\\");
        const name = parts.pop();
        expect(readdirSync(join(...parts)), fileDir + suffix).toContain(name);
      }
    },
  );

  test("only a pushed tag uploads to the GitHub Release", () => {
    expect(workflow).toContain(
      "if: github.event_name == 'push' && startsWith(github.ref, 'refs/tags/')",
    );
    const publish = workflow.split("\n  publish:")[1].split("\n  rehearsal:")[0];
    for (const capability of ["contents: write", "softprops/action-gh-release@", "make_latest: 'true'"]) {
      expect(publish).toContain(capability);
      expect(workflow.replace(publish, "")).not.toContain(capability);
    }
  });

  test("a candidate is named as one and gets no update manifest", () => {
    expect(build).toContain(`'native-candidate' { "-Candidate-$env:GITHUB_RUN_NUMBER" }`);
    expect(build).toMatch(/if \(\$kind -eq 'release'\) \{\s+node scripts\/generate-updater-manifest\.mjs \$dest --release-version/);
    expect(build).toMatch(/elseif \(\$kind -eq 'preview'\) \{\s+node scripts\/generate-updater-manifest\.mjs \$dest --preview-version/);
    expect(build.match(/generate-updater-manifest/g)).toHaveLength(2);
    expect(workflow).not.toContain("name: updater-manifest");
  });
});
