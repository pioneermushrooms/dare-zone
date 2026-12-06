// Wormhole's browser page (deploy/test-zone/site): the zone panel's helpers in wormhole.mjs.
const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");
const { pathToFileURL } = require("node:url");

const load = () => import(pathToFileURL(path.join(__dirname, "../../deploy/test-zone/site/wormhole.mjs")).href);

test("pack folders read as names", async () => {
  const { packTitle } = await load();
  assert.equal(packTitle("arena-clock"), "Arena Clock");
  assert.equal(packTitle("big-ship"), "Big Ship");
  assert.equal(packTitle("lighting"), "Lighting");
  assert.equal(packTitle("kill_streak"), "Kill Streak");
});

test("source links only for a GitHub repository and a real commit", async () => {
  const { treeUrl } = await load();
  const c = "235bbc246779308744cceb29fd28d73e12729f2d";
  assert.equal(treeUrl("https://github.com/subspace-foundation/oss-client.git", c, "examples/chimes"),
    `https://github.com/subspace-foundation/oss-client/tree/${c}/examples/chimes`);
  assert.equal(treeUrl("https://github.com/subspace-foundation/oss-server", c), `https://github.com/subspace-foundation/oss-server/tree/${c}`);
  assert.equal(treeUrl("/tmp/oss-client.git", c), "");
  assert.equal(treeUrl("https://github.com/a/b", "main"), "");
  assert.equal(treeUrl("https://github.com/a/b", undefined), "");
  assert.equal(treeUrl("javascript:alert(1)//github.com/a/b", c), "");
});

test("the page has every element oss-client's play.mjs looks up", () => {
  const html = require("node:fs").readFileSync(path.join(__dirname, "../../deploy/test-zone/site/index.html"), "utf8");
  for (const id of ["entry", "login", "zone-name", "zone-blurb", "name", "password", "arena", "start", "start-label", "status", "links", "source"]) {
    assert.match(html, new RegExp(`id="${id}"`), id);
  }
  assert.match(html, /<script type="module" src="play\.mjs"><\/script>/);
  assert.match(html, /href="LICENSE\.txt"/); // the GPL notice stays on the page
});
