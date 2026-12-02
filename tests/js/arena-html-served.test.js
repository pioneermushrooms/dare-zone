"use strict";
// Every script the Arena Editor page loads must be routed and embedded by the web server (a missing one is a 404 the
// browser reports as a MIME error, and the whole tab silently never loads).
const test = require("node:test");
const assert = require("node:assert");
const fs = require("node:fs");
const path = require("node:path");

const root = path.join(__dirname, "..", "..", "src", "Dare.Arenas", "Web");
const html = fs.readFileSync(path.join(root, "wwwroot", "arena.html"), "utf8");
const server = fs.readFileSync(path.join(root, "WebServer.cs"), "utf8");

test("every /arena/*.js of arena.html is routed and in the static list", () => {
  const files = [...html.matchAll(/<script src="\/arena\/([\w.-]+\.js)"/g)].map(m => m[1]);
  assert.ok(files.includes("script.js") && files.includes("script-editor.js"));
  for (const f of files) {
    assert.ok(server.includes(`case "/${f}":`), `${f} has no route in WebServer.cs`);
    assert.ok(new RegExp(`"${f.replace(".", "\\.")}"`).test(server.split("LoadStatic")[1]), `${f} is not in the static list`);
  }
});

test("every API path script.js calls exists in ScriptsApi.cs (the page's API root is /arena/api)", () => {
  const js = fs.readFileSync(path.join(root, "wwwroot", "script.js"), "utf8");
  const api = fs.readFileSync(path.join(root, "ScriptsApi.cs"), "utf8");
  const called = new Set([...js.matchAll(/(?:API \+ |postJson\()"(\/[\w/-]+)/g)].map(m => m[1]));
  assert.ok(called.size >= 4, [...called].join());
  for (const p of called) assert.ok(api.includes(`case "/api${p}"`), `${p} is not routed as /api${p}`);
});
