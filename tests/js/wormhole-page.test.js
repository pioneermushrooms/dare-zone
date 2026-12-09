// Wormhole's browser page (deploy/test-zone/site): wormhole.mjs's DOM-free helpers, and the ids play.mjs needs.
const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");
const fs = require("node:fs");
const { pathToFileURL } = require("node:url");

const SITE = path.join(__dirname, "../../deploy/test-zone/site");
const load = () => import(pathToFileURL(path.join(SITE, "wormhole.mjs")).href);

test("public arenas read as players know them; Enter sends \"\" for the main one", async () => {
  const { arenaLabel, arenaValue } = await load();
  assert.equal(arenaLabel("0"), "public");
  assert.equal(arenaLabel(""), "public");
  assert.equal(arenaLabel("1"), "public 1");
  assert.equal(arenaLabel("duel"), "duel");
  assert.equal(arenaValue("0"), "");
  assert.equal(arenaValue("1"), "1");
  assert.equal(arenaValue("duel"), "duel");
});

test("arenas sort busiest first (ties A–Z), or by name; junk is dropped", async () => {
  const { sortArenas } = await load();
  const list = [{ name: "turf", players: 0 }, { name: "0", players: 3 }, { name: "duel", players: 3 }, { name: "2", players: "x" }, null, { players: 4 }];
  assert.deepEqual(sortArenas(list).map((a) => a.label), ["duel", "public", "public 2", "turf"]);
  assert.deepEqual(sortArenas(list, "name").map((a) => a.label), ["duel", "public", "public 2", "turf"]);
  assert.equal(sortArenas(list).find((a) => a.name === "2").players, 0);
  assert.deepEqual(sortArenas(undefined), []);
});

test("the line under Next stop counts pilots", async () => {
  const { metaLine } = await load();
  assert.equal(metaLine(0), "Nobody flying yet");
  assert.equal(metaLine(1), "1 pilot flying");
  assert.equal(metaLine(5), "5 pilots flying");
});

test("pilots group by team, spectators last, with their ship", async () => {
  const { groupPlayers } = await load();
  const g = groupPlayers([{ name: "b", ship: 1, freq: 1 }, { name: "z", ship: 8, freq: 8025 }, { name: "a", ship: 0, freq: 1 }, { name: "c", ship: 7, freq: 0 }, { ship: 2 }]);
  assert.deepEqual(g.map((x) => x.title), ["Team 0", "Team 1", "Spectating"]);
  assert.deepEqual(g[1].players, [{ name: "a", ship: "Warbird" }, { name: "b", ship: "Javelin" }]);
  assert.deepEqual(g[0].players, [{ name: "c", ship: "Shark" }]);
  assert.deepEqual(g[2].players, [{ name: "z", ship: "" }]);
});

test("chat lines merge by id, in order, keeping the newest", async () => {
  const { mergeLines } = await load();
  const shown = [{ id: 1, text: "a" }, { id: 2, text: "b" }];
  const merged = mergeLines(shown, [{ id: 3, text: "c" }, { id: 2, text: "b" }, { text: "no id" }]);
  assert.deepEqual(merged.map((l) => l.id), [1, 2, 3]);
  assert.deepEqual(mergeLines(merged, [{ id: 4 }], 2).map((l) => l.id), [3, 4]);
});

test("times read as hh:mm, nothing for a bad one", async () => {
  const { clock } = await load();
  assert.match(clock(Date.UTC(2026, 11, 5, 9, 3)), /^\d\d:\d\d$/);
  assert.equal(clock("x"), "");
});

test("the page has every element oss-client's play.mjs looks up, and links its source and licences", () => {
  const html = fs.readFileSync(path.join(SITE, "index.html"), "utf8");
  for (const id of ["entry", "login", "zone-name", "zone-blurb", "name", "password", "arena", "start", "start-label", "status", "links", "source"]) {
    assert.match(html, new RegExp(`id="${id}"`), id);
  }
  assert.match(html, /<script type="module" src="play\.mjs"><\/script>/);
  assert.match(html, /<a id="source" href="https:\/\/github\.com\/subspace-foundation\/oss-client">Source<\/a>/);
  assert.match(html, /<a href="licenses\.html">Licenses<\/a>/);
  assert.match(html, /<link rel="stylesheet" href="play\.css">/); // the Foundation site's, copied in by the deploy
});

test("licenses.html makes the GPL source offer for the exact build and names the graphics' owners", () => {
  const html = fs.readFileSync(path.join(SITE, "licenses.html"), "utf8");
  assert.match(html, /href="LICENSE\.txt"/);
  assert.match(html, /href="ASSETS\.md"/);
  assert.match(html, /id="source"/);
  assert.match(html, /<script type="module" src="licenses\.mjs"><\/script>/);
  assert.match(html, /SubSpace Foundation Client/);
  assert.match(html, /SubSpace Foundation Server/);
  const js = fs.readFileSync(path.join(SITE, "licenses.mjs"), "utf8");
  assert.match(js, /build\.json/);
  assert.match(js, /build\.source/);
});

test("the header is Wormhole with its mark and a Foundation link; the old descriptors are gone", () => {
  const html = fs.readFileSync(path.join(SITE, "index.html"), "utf8");
  const body = html.slice(html.indexOf("<body>")).replace(/<!--[\s\S]*?-->/g, "");
  assert.match(body, /<span class="wormhole-logo"><span class="wormhole-mark" aria-hidden="true"><\/span><span\s+class="wormhole-word" id="zone-name">Wormhole<\/span><\/span>/);
  assert.match(html, /<link rel="stylesheet" href="art\/wormhole\.css">/);
  assert.match(body, /<a href="https:\/\/subspacefoundation\.com\/">Foundation<\/a>/);
  assert.match(body, /<a href="https:\/\/subspacefoundation\.com\/">SubSpace Foundation<\/a>/);
  for (const gone of ["Next stop", "Pick an arena, read the chat", "Open SubSpace", "template zone", "◈", "<span>SubSpace</span>", "free software under"]) {
    assert.ok(!body.includes(gone), gone);
  }
  for (const f of ["wormhole.css", "wormhole.png", "wormhole-still.png"]) assert.ok(fs.existsSync(path.join(SITE, "art", f)), f);
});

test("the old tagline is gone from the page's description and the zone's blurb", () => {
  const html = fs.readFileSync(path.join(SITE, "index.html"), "utf8");
  const description = html.match(/<meta name="description" content="([^"]*)">/)[1];
  const deploy = fs.readFileSync(path.join(__dirname, "../../deploy/deploy-test-zone.sh"), "utf8");
  const blurb = deploy.match(/^TZ_BLURB="([^"]*)"$/m)[1];
  for (const [what, text] of [["description", description], ["TZ_BLURB", blurb]]) {
    assert.equal(text, "Wormhole runs SubSpace Foundation Server.", what);
    for (const old of ["Play SubSpace", "in your browser", "no download", "no install"]) assert.ok(!text.toLowerCase().includes(old.toLowerCase()), `${what}: ${old}`);
  }
});

test("the chat protocol's lines read as the page uses them; colons stay in the text", async () => {
  const { parseChat } = await load();
  assert.deepEqual(parseChat("LOGINOK:carol"), { type: "loginok", name: "carol" });
  assert.deepEqual(parseChat("LOGINBAD:Wrong password"), { type: "loginbad", reason: "Wrong password" });
  assert.equal(parseChat("LOGINBAD:").reason, "The zone refused the login.");
  assert.deepEqual(parseChat("INARENA:0:8025"), { type: "inarena", arena: "0" });
  assert.deepEqual(parseChat("MSG:PUB:bob:hi: there"), { type: "line", kind: "pub", name: "bob", text: "hi: there" });
  assert.deepEqual(parseChat("MSG:PUBM:bob:macro"), { type: "line", kind: "pub", name: "bob", text: "macro" });
  assert.deepEqual(parseChat("MSG:PRIV:bob:psst"), { type: "line", kind: "priv", name: "bob", text: "psst" });
  assert.deepEqual(parseChat("MSG:FREQ:bob:team"), { type: "line", kind: "team", name: "bob", text: "team" });
  assert.deepEqual(parseChat("MSG:ARENA:Zone: restart at 5"), { type: "line", kind: "arena", name: "", text: "Zone: restart at 5" });
  assert.deepEqual(parseChat("ENTERING:bob:8:8025"), { type: "players" });
  for (const junk of ["", "NOOP", "MSG:PUB:noname", "MSG:CHAT:1:x", "KILL:a:b:1:0", undefined]) assert.equal(parseChat(junk), null, String(junk));
});

test("the login line keeps the name and password on one line, with no colon in the name", async () => {
  const { loginLine } = await load();
  assert.equal(loginLine("carol", "pw"), "LOGIN:1;Wormhole web:carol:pw");
  assert.equal(loginLine("ca:rol", "p:w"), "LOGIN:1;Wormhole web:carol:p:w");
  assert.equal(loginLine("carol\nSEND:PUB:x", "pw\r\n"), "LOGIN:1;Wormhole web:carolSENDPUBx:pw");
});

test("the GO line keeps the arena on one line, as one field", async () => {
  const { goLine } = await load();
  assert.equal(goLine(""), "GO:");
  assert.equal(goLine("duel"), "GO:duel");
  assert.equal(goLine("du:el\r\nSEND:PUB:x"), "GO:duelSENDPUBx");
});

test("the chat socket is wss on https, and plain ws only on localhost", async () => {
  const { chatSocketUrl } = await load();
  assert.equal(String(chatSocketUrl("https://zone.example.org/play/api/chat/ws")), "wss://zone.example.org/play/api/chat/ws");
  for (const local of ["http://localhost:8080/api/chat/ws", "http://127.0.0.1/api/chat/ws", "http://[::1]:8080/api/chat/ws", "http://zone.localhost/api/chat/ws"])
    assert.equal(chatSocketUrl(local)?.protocol, "ws:", local);
  for (const open of ["http://zone.example.org/play/api/chat/ws", "http://192.0.2.7/api/chat/ws", "http://localhost.example.org/x", "ftp://localhost/x"])
    assert.equal(chatSocketUrl(open), null, open);
});

test("the sign-in window: the open zone's rule, or on the central biller the site and a guest button", async () => {
  const { signinNote } = await load();
  assert.deepEqual(signinNote({ logins: "site" }).guest, true);
  assert.match(signinNote({ logins: "site" }).text, /Make an account on the site, or fly as a guest/);
  for (const c of [{}, { logins: "open" }, undefined, null]) {
    assert.equal(signinNote(c).guest, false);
    assert.match(signinNote(c).text, /the password you first use keeps it yours/);
  }
});

test("a refused guest login reads as guests aren't on yet; other endings are left alone", async () => {
  const { guestRefused, GUEST_NAME } = await load();
  assert.equal(GUEST_NAME, "guest");
  assert.equal(guestRefused("The zone refused the login: Bad password"),
    "Guests aren't on yet: make an account on the site to fly. (The zone refused the login: Bad password)");
  assert.match(guestRefused("No account named 'guest' on this zone."), /^Guests aren't on yet/);
  assert.equal(guestRefused("The gateway disconnected."), null);
  assert.equal(guestRefused(""), null);
  assert.equal(guestRefused(undefined), null);
});

test("the sign-in window has the line wormhole.mjs sets and a hidden guest button", () => {
  const html = fs.readFileSync(path.join(SITE, "index.html"), "utf8");
  assert.match(html, /<p class="small" id="signin-note">New here\? Pick a name/);
  assert.match(html, /<button type="button" class="ghost" id="signin-guest" hidden>Fly as a guest<\/button>/);
});

test("phones: one column, a 16px chat input, a dialog that fits; touch: chat first, a keyboard note, Enter kept", () => {
  const css = fs.readFileSync(path.join(SITE, "wormhole.css"), "utf8");
  const html = fs.readFileSync(path.join(SITE, "index.html"), "utf8");
  const block = (q) => { const i = css.indexOf(`@media ${q} {`); assert.ok(i >= 0, `no @media ${q}`); return css.slice(i, css.indexOf("\n}\n", i)); };
  const phone = block("(max-width: 600px)");
  assert.match(phone, /\.chat \.chatbody \{ display: flex; flex-direction: column; \}/);
  assert.match(phone, /\.chat \.sayrow input \{ font-size: 16px;/);   // under 16px, iOS zooms in on focus
  assert.match(phone, /dialog \{ width: calc\(100% - 24px\); max-height: calc\(100vh - 24px\); max-height: calc\(100dvh - 24px\); overflow-y: auto;/);
  const touch = block("(hover: none) and (pointer: coarse)");
  assert.match(touch, /#entry > \.chat \{ order: 1; \}/);
  assert.match(touch, /\.launch \.newhere\.desk \{ display: none; \}/);
  assert.doesNotMatch(touch, /\.controls/);                            // Enter stays on touch devices
  assert.match(touch, /\.touchnote \{ display: block;/);
  assert.match(css, /^\.touchnote \{ display: none; \}$/m);              // hidden everywhere else
  assert.match(html, /<p class="touchnote" id="touchnote">Flying needs a keyboard\. On a phone you can read and join the chat here\.<\/p>\s*<div class="controls">/);
  assert.match(html, /<meta name="viewport" content="width=device-width, initial-scale=1, interactive-widget=resizes-content">/);
});

test("the Foundation site comes from config.json's sign-up link, https only", async () => {
  const { siteOrigin, SITE_ORIGIN } = await load();
  assert.equal(siteOrigin({ links: { register: "https://example.org/sign-up/?return=x" } }), "https://example.org");
  assert.equal(siteOrigin({ links: { register: "http://example.org/sign-up/" } }), SITE_ORIGIN);
  assert.equal(siteOrigin({ links: { register: "not a url" } }), SITE_ORIGIN);
  assert.equal(siteOrigin({}), SITE_ORIGIN);
  assert.equal(siteOrigin(null), SITE_ORIGIN);
});

test("the pass page and sign-up come back to this page, in the picked arena, with no fragment", async () => {
  const { backUrl, passPage, signUpPage } = await load();
  const here = "https://zone.example.org/play/?arena=duel#name=a&pass=b";
  assert.equal(backUrl(here, "duel"), "https://zone.example.org/play/?arena=duel");
  assert.equal(backUrl(here, ""), "https://zone.example.org/play/");
  assert.equal(backUrl("https://zone.example.org/play/", "1"), "https://zone.example.org/play/?arena=1");
  const back = "https://zone.example.org/play/?arena=duel";
  const pass = passPage("https://example.org", back);
  assert.equal(pass, "https://example.org/sign-in/pass/?return=" + encodeURIComponent(back));
  assert.equal(new URL(pass).searchParams.get("return"), back);
  const up = new URL(signUpPage("https://example.org", back));
  assert.equal(up.origin + up.pathname, "https://example.org/sign-up/");
  assert.equal(up.searchParams.get("return"), pass);
});

test("a game pass is read from the fragment only when every part reads right", async () => {
  const { readPass, hasPass } = await load();
  const P = "Ab3_-Ab3_-Ab3_-Ab3_-Ab"; // 22 URL-safe characters, like the site's
  assert.deepEqual(readPass(`#name=Nova%20Two&pass=${P}&exp=1800000060`), { name: "Nova Two", pass: P, exp: 1800000060 });
  assert.deepEqual(readPass(`name=Nova&pass=${P}&exp=5`), { name: "Nova", pass: P, exp: 5 });
  for (const bad of [
    "", "#", `#name=Nova&exp=5`, `#pass=${P}&exp=5`, `#name=Nova&pass=${P}`, `#name=Nova&pass=${P}&exp=soon`,
    `#name=Nova&pass=${P}&exp=-1`, `#name=Nova&pass=short&exp=5`, `#name=Nova&pass=${P}!&exp=5`,
    `#name=${"x".repeat(21)}&pass=${P}&exp=5`, `#name=a%3Ab&pass=${P}&exp=5`, `#name=a%0Ab&pass=${P}&exp=5`,
    `#name=%20&pass=${P}&exp=5`,
  ]) assert.equal(readPass(bad), null, bad);
  assert.equal(hasPass(`#name=Nova&pass=${P}&exp=5`), true);
  assert.equal(hasPass(`#pass=x`), true, "cleared even when it does not read right");
  assert.equal(hasPass("#arena=1"), false);
  assert.equal(hasPass(""), false);
});

test("a pass's time left is counted from its arrival on this computer's clock, never the server's exp", async () => {
  const { passLeft, PASS_MARGIN_S, PASS_TTL_S } = await load();
  assert.equal(PASS_TTL_S, 55);
  assert.equal(passLeft(1_000_000, 1_000_000), 55);
  assert.equal(passLeft(1_000_000, 1_045_900), 10);
  assert.equal(passLeft(1_000_000, 1_060_000), -5);
  assert.ok(PASS_MARGIN_S >= 5 && PASS_MARGIN_S < PASS_TTL_S);
});

test("a pass flies on its own only when this tab set out for the site, lately", async () => {
  const { tripStarted, TRIP_MS } = await load();
  const now = 10_000_000;
  assert.equal(tripStarted(String(now - 5000), now), true);
  assert.equal(tripStarted(String(now - TRIP_MS + 1), now), true);
  for (const t of [null, undefined, "", "x", "0", "-5", String(now - TRIP_MS), String(now + 60_000)]) {
    assert.equal(tripStarted(t, now), false, String(t));
  }
});

test("the page hands the pass over in a hidden field and asks for a click when the tab did not set out", () => {
  const js = fs.readFileSync(path.join(SITE, "wormhole.mjs"), "utf8");
  assert.match(js, /pw\.type = "hidden";\n\s*pw\.setAttribute\("autocomplete", "off"\);\n\s*pw\.value = pass\.pass;/);
  assert.match(js, /if \(!ownTrip\) \{/);
  assert.match(js, /a\.removeAttribute\("target"\);/, "Make an account opens in this tab, which carries the trip mark");
  assert.ok(!/console\./.test(js), "nothing is logged");
});

test("a refused pass says the sign-in ran out; other endings keep their own line", async () => {
  const { passRefused } = await load();
  assert.match(passRefused("Login refused: wrong password"), /ran out/);
  assert.equal(passRefused("The connection to the zone was lost: Disconnected (Timeout)."), null);
  assert.equal(passRefused(""), null);
});

test("the sign-in window leads with the Foundation sign-in, hidden until config.json asks for site logins", () => {
  const html = fs.readFileSync(path.join(SITE, "index.html"), "utf8");
  const site = html.indexOf('id="signin-site"');
  assert.ok(site > 0, "the link is there");
  assert.ok(site < html.indexOf('id="name"'), "above the pilot name");
  assert.match(html, /<a class="sitebtn" id="signin-site" href="https:\/\/subspacefoundation\.com\/sign-in\/pass\/" hidden>/);
});
