// licenses.html: point the source link at the exact commit this client was built from (build.json, written by
// oss-client's web/build.sh). Without build.json the link stays on the repository.
const build = await fetch(new URL("build.json", location.href), { cache: "no-cache" })
  .then((r) => (r.ok ? r.json() : {})).catch(() => ({}));
if (build.source) document.getElementById("source").href = build.source;
if (/^[0-9a-f]{40}$/.test(build.commit ?? "")) {
  const code = document.createElement("code");
  code.textContent = build.commit.slice(0, 12);
  document.getElementById("commit").append(" at commit ", code, build.modified ? " (with local changes)" : "");
}
