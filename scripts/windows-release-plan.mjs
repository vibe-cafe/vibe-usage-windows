// One matrix entry per installer. Only tag pushes select public builds.
import { readFileSync } from "node:fs";
import { pathToFileURL } from "node:url";

function version(value) {
  if (!/^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$/.test(value) ||
      value.split(".").some(n => Number(n) > 65535)) throw Error("Expected Windows version X.Y.Z: " + value);
  return value;
}
export function compareVersions(a, b) {
  const parts = b.split(".").map(Number);
  return a.split(".").map((n, i) => Number(n) - parts[i]).find(n => n !== 0) ?? 0;
}
export function releaseTag(tag) {
  const match = /^(v|preview-)(\d+\.\d+\.\d+)$/.exec(tag);
  if (!match) throw Error("Invalid release tag: " + tag);
  return { version: version(match[2]), preview: match[1] === "preview-" };
}
export function checkVersionHistory(tag, tags) {
  const current = releaseTag(tag);
  for (const other of tags) {
    const match = /^(?:v|preview-|fallback-)(\d+\.\d+\.\d+)$/.exec(other);
    if (other !== tag && match && compareVersions(current.version, match[1]) <= 0) {
      throw Error(`${tag} must exceed retained tag ${other}`);
    }
  }
}
function build(kind, value, artifact) {
  return { kind, version: version(value), artifact };
}
function plan(event, ref, kind, override, run) {
  const project = readFileSync("native/src/VibeUsage.App/VibeUsage.App.csproj", "utf8");
  const native = /<Version>([^<]+)<\/Version>/.exec(project)[1];
  if (event === "push") {
    const type = /<WindowsReleaseType>([^<]+)<\/WindowsReleaseType>/.exec(project)?.[1];
    const { version: tagged, preview } = releaseTag(ref);
    if (tagged !== native || type !== (preview ? "preview" : "stable")) {
      throw Error("Tag does not match the source version and release type");
    }
    return [build(preview ? "preview" : "release", native, "release-input")];
  }
  if (event !== "workflow_dispatch") throw Error("Unsupported release event");
  switch (kind) {
    case "native-candidate":
      return [build(kind, override || native, "windows-native-candidate-" + run)];
    case "rehearsal": {
      const base = build("native-candidate", override || native, "rehearse-native");
      const [major, minor, patch] = base.version.split(".").map(Number);
      return [base, build("native-candidate", `${major}.${minor}.${patch + 1}`, "rehearse-native-next")];
    }
    default: throw Error("Unknown manual build kind: " + kind);
  }
}
if (import.meta.url === pathToFileURL(process.argv[1]).href) {
  console.log(JSON.stringify(plan(...process.argv.slice(2))));
}
