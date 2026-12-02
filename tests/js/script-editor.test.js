// node --test tests/js/*.test.js   (no packages needed)
"use strict";
const test = require("node:test");
const assert = require("node:assert/strict");
const E = require("../../src/Dare.Arenas/Web/wwwroot/script-editor.js");

const SAMPLE = `-- a comment
--[[ block
comment ]]
--[==[ level two ]] still ]==]
local api = { x = 0x1F, y = 1e3, z = .5, w = 3.14e-2 }
local s = "esc \\" quote" .. 'it\\'s' .. [[long
string]] .. [==[with ]] inside]==]
function f(a, b) if a and not b then return nil elseif a or b then goto done end ::done::
  for i = 1, 10 do break end while true do end repeat until false end
Game.say("hi") player:name() unknown_name
`.repeat(6);

const cat = (src, api) => E.tokens(src, api).map(x => x.v).join("");
// Adjacent plain tokens are merged, so identifiers and punctuation between marked tokens share one "x" run.
const kinds = (src, api) => E.tokens(src, api).filter(x => x.t !== "x" || x.v.trim()).map(x => x.t + ":" + x.v.trim());

test("tokens cover the whole input", () => {
  assert.ok(SAMPLE.length > 2000);
  assert.equal(cat(SAMPLE, ["Game"]), SAMPLE);
  assert.equal(cat("", []), "");
  assert.equal(cat("a\r\nb\n\tc", []), "a\r\nb\n\tc");
});

test("keyword, string and comment classification", () => {
  assert.deepEqual(kinds('local x = "end" -- end'), ["k:local", "x:x =", 's:"end"', "c:-- end"]);
});

test("long strings and comments", () => {
  assert.deepEqual(kinds("[[a]]"), ["s:[[a]]"]);
  assert.deepEqual(kinds("--[==[ ]] ]==] x"), ["c:--[==[ ]] ]==]", "x:x"]);
  assert.deepEqual(kinds("--[[a\nb]]c"), ["c:--[[a\nb]]", "x:c"]);
  assert.deepEqual(kinds("-- [[ not block\nx"), ["c:-- [[ not block", "x:x"]);
  assert.equal(E.tokens("[[never closed", [])[0].t, "s");
});

test("numbers", () => {
  for (const n of ["0x1F", "1e3", ".5", "3.14", "1E-2", "0xff"])
    assert.deepEqual(kinds("v = " + n).filter(k => k[0] === "n"), ["n:" + n], n);
  assert.deepEqual(kinds("a1 = 2"), ["x:a1 =", "n:2"]);
});

test("api names", () => {
  assert.deepEqual(kinds("Game.say(x)", ["Game", "say"]), ["api:Game", "x:.", "api:say", "x:(x)"]);
  const t = E.tokens("Game.say(Gamer)", ["Game", "say"]);
  assert.equal(t.find(x => x.v === "Game").t, "api");
  assert.equal(t.find(x => x.v === "say").t, "api");
  assert.equal(t.find(x => x.v.includes("Gamer")).t, "x");
  assert.equal(E.tokens("end", ["end"])[0].t, "k");
});

test("unterminated string runs to end of line", () => {
  assert.deepEqual(kinds('x = "abc\ny'), ["x:x =", 's:"abc', "x:y"]);
  assert.equal(cat('"abc\\', []), '"abc\\');
});

test("lineOf and offsetOfLine are inverse", () => {
  for (const src of ["ab\ncd\n\nef", "ab\r\ncd\r\n\r\nef"]) {
    const lines = src.split(/\r?\n/).length;
    for (let l = 1; l <= lines; l++) assert.equal(E.lineOf(src, E.offsetOfLine(src, l)), l);
  }
  assert.equal(E.lineOf("a\nb", 0), 1);
  assert.equal(E.lineOf("a\nb", 2), 2);
  assert.equal(E.offsetOfLine("a\r\nb", 2), 3);
  assert.equal(E.offsetOfLine("a\nb", 9), 3);
});

test("byteSize is UTF-8", () => {
  assert.equal(E.byteSize("é"), 2);
  assert.equal(E.byteSize("abc"), 3);
  assert.equal(E.byteSize("€😀"), 7);
  assert.equal(E.byteSize(""), 0);
});

// ---- review fixes ------------------------------------------------------------------------------------------------
test("a number stops at '..'", () => {
  assert.deepEqual(E.tokens("1..2").map(x => [x.t, x.v]), [["n", "1"], ["x", ".."], ["n", "2"]]);
  assert.deepEqual(E.tokens("1.5..x").map(x => x.v), ["1.5", "..x"]);
  assert.deepEqual(E.tokens("0x1F..1").map(x => [x.t, x.v]), [["n", "0x1F"], ["x", ".."], ["n", "1"]]);
});
test("indentEdit: an empty first line is line 1, not line 2", () => {
  const r = E.indentEdit("\nfoo", 0, 0, false);
  assert.equal(r.from, 0); assert.equal(r.text.split("\n")[0], "  "); assert.equal(r.to, 0);
  const s = E.indentEdit("\n  foo", 0, 0, true);  // nothing to remove on the empty first line; line 2 untouched
  assert.equal(s.from, 0); assert.equal(s.to, 0); assert.equal(s.text, "");
});
test("indentEdit: indent every touched line and move the selection", () => {
  const v = "a\nb\nc";
  const r = E.indentEdit(v, 0, 3, false);  // selects "a\nb"
  assert.equal(r.text, "  a\n  b"); assert.equal(r.to, 3);
  assert.equal(r.selStart, 2); assert.equal(r.selEnd, 7);
});
test("indentEdit: Shift+Tab with the caret inside the leading spaces keeps start <= end", () => {
  const v = "  a\n  b";
  const r = E.indentEdit(v, 1, 1, true);  // caret between the two spaces
  assert.equal(r.text, "a"); assert.equal(r.selStart, 0); assert.equal(r.selEnd, 0);
  const q = E.indentEdit(v, 1, 6, true);  // from inside line 1's spaces to inside line 2's
  assert.equal(q.text, "a\nb");
  assert.ok(q.selStart <= q.selEnd); assert.equal(q.selStart, 0); assert.equal(q.selEnd, 2);
  const one = E.indentEdit(" a", 1, 1, true);  // only one space to remove
  assert.equal(one.text, "a"); assert.equal(one.selStart, 0);
});
test("indentEdit: a selection ending after a newline leaves the next line alone", () => {
  const r = E.indentEdit("a\nb", 0, 2, false);
  assert.equal(r.text, "  a"); assert.equal(r.selEnd, 4);
});
