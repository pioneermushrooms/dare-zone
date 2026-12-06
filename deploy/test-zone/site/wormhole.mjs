// Wormhole's page around oss-client's play.mjs: fills the zone panel from what the deploy wrote beside the page,
// and nothing else. config.json: the zone's name and address (the same file play.mjs reads). deploy.json
// (deploy/deploy-test-zone.sh): the oss-server commit and the packs offered. No player counts: oss-server has no
// web API for them, and the page shows only what it can read.
const $ = (id) => document.getElementById(id);
const json = (name) => fetch(new URL(name, import.meta.url), { cache: "no-cache" })
  .then((r) => (r.ok ? r.json() : null)).catch(() => null);

/** "arena-clock" -> "Arena Clock" (deploy.json lists the packs by their oss-client examples/ folder). */
export function packTitle(folder) {
  return String(folder).split(/[-_]+/).filter(Boolean).map((w) => w[0].toUpperCase() + w.slice(1)).join(" ");
}

/** A GitHub tree link for <repo> at <commit>/<path>, or "" when either is missing or not a GitHub address. */
export function treeUrl(repo, commit, path = "") {
  const base = String(repo ?? "").replace(/\.git$/, "");
  if (!/^https:\/\/github\.com\/[\w.-]+\/[\w.-]+$/.test(base) || !/^[0-9a-f]{7,40}$/.test(String(commit ?? ""))) return "";
  return `${base}/tree/${commit}${path ? `/${path}` : ""}`;
}

async function fill() {
  const [config, deploy] = await Promise.all([json("config.json"), json("deploy.json")]);
  if (config?.name) $("brand-name").textContent = String(config.name);
  $("zone-address").textContent = config?.zone ? String(config.zone) : "not set";
  const server = treeUrl("https://github.com/subspace-foundation/oss-server", deploy?.oss_server_commit);
  if (server) $("server-link").href = server;
  const packs = Array.isArray(deploy?.packs) ? deploy.packs : [];
  if (!packs.length) return;
  const list = $("packs");
  for (const p of packs) {
    const li = document.createElement("li");
    const href = treeUrl(deploy.packs_repo, deploy.packs_commit, `examples/${p}`);
    const name = document.createElement(href ? "a" : "span");
    name.textContent = packTitle(p);
    if (href) { name.href = href; name.target = "_blank"; name.rel = "noopener"; }
    li.append(name);
    list.append(li);
  }
  $("packs-panel").hidden = false;
}

if (typeof document !== "undefined") fill();
