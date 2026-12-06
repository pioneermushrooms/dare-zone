// The zone's tutorial, as the home page shows it over the game: the mentor's box bottom-left above
// the game's chat (Vex's portrait, name and call sign, "n/m", one line typed out with the keys on
// keycaps), with Skip and Leave; the objective tracker, a dim one-line strip on top of the box; the countdown before the run ends,
// with Go now; the "Try the tutorial" offer; and, when a newcomer's first run ends, a small arena
// chooser. The look is Chris's approved retro CRT mockup (tutorial.css); the portrait is
// tutorial-vex.svg, inlined so its eye glow can pulse while Vex talks.
//
// The game (play/start.mjs) hands over the zone's hint lines through globalThis.foundationTutorial,
// and takes the buttons' commands and the player's keys through globalThis.dareTutorial
// ({ command, keyFor }). Hint lines: "~tut~ " then
//   say <n>/<of> <text>   the mentor's line; {gun}, {bomb}... are the game's action names
//   reveal <part>          a HUD part was uncovered (the game draws the glow; nothing to do here)
//   prompt skip | try      point out Skip | offer the tutorial
//   end list | none        it's over: offer the arena list | don't
//   objective [<text>]     what to do now, {action}s and all; no text clears it
//   waypoint <x> <y> | none, point <part>   the game draws these (an arrow and radar dot; a glow)
//   countdown <seconds>    the run ends then: "Heading out in N", and Go now (?leave) to go at once
//   offline                the zone answers ?tutorial so: the page reloads into the offline training
// and an empty line when the player leaves an arena, which ends whatever the box was showing there
// (a ?go out of the tutorial gets no "end"), the objective and countdown among it; the chooser stays, since "end list" comes just before
// the zone moves the player on.
// The buttons are for the mouse and touch only: nothing here takes the keyboard from the game.
//
// The offline training (Subspace Reloaded's layering): a newcomer pressing Play first gets the welcome card
// (play/start.mjs asks globalThis.foundationTrainingGate); START TRAINING fetches /tutorial/script.json,
// training.lvl and settings.json and hands them to the game (globalThis.dareStartTraining), which plays the
// script with no zone and sends the same hint lines, and these besides:
//   steps <n> <of> <ACT TITLE>   the step dots and act title, top centre
//   keys [<action>...]           the big keycaps, bottom centre, with the objective dim under them
//   finished                     the end card: Fly in Foundation, or Train again
// "Skip tutorial →" sits top right all the while. Skipping or finishing marks the pilot done (this
// browser's flag; for a signed-in pilot the site too, POST /arena/api/tutorial/done), then the page
// reloads to fly: winit can't start the game twice in one page.
//
// The DOM-free half is exported for node (tests/js/tutorial.test.js).
(function (root, factory) {
  const api = factory();
  if (typeof module === "object" && module.exports) module.exports = api;
  if (root && root.document) api.mount(root);
})(typeof self !== "undefined" ? self : this, () => {
  /** The mentor's name: src/Dare.Arenas/tutorial/script.json's "mentor" (hint lines don't carry it). */
  const MENTOR = "Vex";
  /** The mentor's call sign beside the name (tools/tutorial-lvz/build.js draws the same for Continuum). */
  const CALL_SIGN = "WING LEADER";
  /** Set when a tutorial ends; play/start.mjs then logs a guest in as "guest:done". */
  const DONE_KEY = "dare.tutorial.done";
  /** Set when the offline training ended but the site didn't record it for an account (signed out, or the
   *  call failed): play/start.mjs then sends ?tutorial done once a signed-in pilot is in the zone. */
  const UNRECORDED_KEY = "dare.tutorial.unrecorded";
  /** In sessionStorage: start the offline training on the next Play (the zone's "offline" hint reloads so). */
  const TRAIN_KEY = "dare.tutorial.train";
  /** The offline training's files: the script, the map and the arena's settings (deploy/install-public-site.sh). */
  const TRAINING_FILES = ["/tutorial/script.json", "/tutorial/training.lvl", "/tutorial/settings.json"];
  const DONE_API = "/arena/api/tutorial/done";
  const PROFILE_API = "/account/api/me";
  /** Back to the Foundation zone's play page, pressing Enter once it's ready (fly.html's enter=1). */
  const PLAY_URL = "/fly.html?enter=1";
  const PREFIX = "~tut~ ";
  const PARTS = new Set(["radar", "energy", "statbox", "items", "chat"]);
  /** The zone's name for the main public arena (the page lists it as ""). */
  const MAIN_PUBLIC = "0";

  /** Tiles across (and down) a map. */
  const MAP_TILES = 1024;

  /** A hint line, read: { kind: "say", step, of, text } | { kind: "reveal", part } |
   *  { kind: "prompt", prompt } | { kind: "end", list } | { kind: "objective", text } |
   *  { kind: "waypoint", at: { x, y } | null } | { kind: "point", part } | { kind: "countdown", seconds } |
   *  null for anything else. */
  function parseHint(line) {
    if (typeof line !== "string" || !line.startsWith(PREFIX)) return null;
    const body = line.slice(PREFIX.length);
    const space = body.indexOf(" ");
    const word = space < 0 ? body : body.slice(0, space);
    const rest = space < 0 ? "" : body.slice(space + 1);
    switch (word) {
      case "say": {
        const m = /^(\d+)\/(\d+)(?: ([\s\S]*))?$/.exec(rest);
        if (!m) return null;
        const step = Number(m[1]), of = Number(m[2]);
        if (step < 1 || step > of) return null;
        return { kind: "say", step, of, text: m[3] ?? "" };
      }
      case "reveal": return PARTS.has(rest) ? { kind: "reveal", part: rest } : null;
      case "prompt": return rest === "skip" || rest === "try" ? { kind: "prompt", prompt: rest } : null;
      case "end": return rest === "list" || rest === "none" ? { kind: "end", list: rest === "list" } : null;
      case "objective": return { kind: "objective", text: rest };
      case "waypoint": {
        if (rest === "none") return { kind: "waypoint", at: null };
        const m = /^(\d+) (\d+)$/.exec(rest);
        if (!m) return null;
        const x = Number(m[1]), y = Number(m[2]);
        return x < MAP_TILES && y < MAP_TILES ? { kind: "waypoint", at: { x, y } } : null;
      }
      case "point": return PARTS.has(rest) ? { kind: "point", part: rest } : null;
      case "countdown": return /^\d+$/.test(rest) ? { kind: "countdown", seconds: Number(rest) } : null;
      case "steps": {
        const m = /^(\d+) (\d+)(?: ([\s\S]*))?$/.exec(rest);
        if (!m) return null;
        const step = Number(m[1]), of = Number(m[2]);
        return step >= 1 && step <= of ? { kind: "steps", step, of, act: m[3] ?? "" } : null;
      }
      case "keys": return { kind: "keys", actions: rest.split(" ").filter(Boolean) };
      case "welcome": case "finished": case "offline": return rest ? null : { kind: body };
      default: return null;
    }
  }

  /** `text` as runs [{ t, key }]: each {action} becomes how the player's keys for it read (key: true,
   *  shown on a keycap); where the game has no answer (an unknown action, or no game yet), the action's
   *  own name as plain text. */
  function keySegments(text, keyFor) {
    const out = [];
    const push = (t, key) => {
      if (!t) return;
      const last = out[out.length - 1];
      if (last && !last.key && !key) last.t += t;
      else out.push({ t, key });
    };
    const re = /\{([a-z_]+)\}/g;
    const s = String(text);
    let at = 0, m;
    while ((m = re.exec(s))) {
      push(s.slice(at, m.index), false);
      let key = "";
      try { key = typeof keyFor === "function" ? String(keyFor(m[1]) ?? "") : ""; } catch {}
      push(key || m[1], !!key);
      at = re.lastIndex;
    }
    push(s.slice(at), false);
    return out;
  }

  /** `text` with each {action} replaced by how the player's keys for it read (see keySegments). */
  function fillKeys(text, keyFor) {
    return keySegments(text, keyFor).map((s) => s.t).join("");
  }

  /** The line a button sends: skip, leave, go now (the countdown's: leave at once), try (the
   *  tutorial), or go to `arena`; null for anything else (the game refuses every other line too). */
  function commandFor(button, arena) {
    switch (button) {
      case "skip": return "?skip";
      case "leave": case "gonow": return "?leave";
      case "try": return "?tutorial";
      case "go": {
        const name = arena ? String(arena) : MAIN_PUBLIC;
        return /^[A-Za-z0-9#]{1,16}$/.test(name) ? `?go ${name}` : null;
      }
      default: return null;
    }
  }

  /** The chooser's rows, from the arena list's ({ value, name, players, mine }): the open
   *  arenas, busiest first, without the tutorial's own. */
  function arenaChoices(rows) {
    return (Array.isArray(rows) ? rows : [])
      .filter((a) => a && !a.mine && !/^#training\d*$/i.test(a.value ?? ""))
      .map((a) => ({ name: a.name || "public", players: a.players ?? 0, command: commandFor("go", a.value) }))
      .filter((a) => a.command)
      .sort((a, b) => b.players - a.players || a.name.localeCompare(b.name, undefined, { sensitivity: "base", numeric: true }));
  }

  /** Whether Play should first offer the training: not if this browser has trained or skipped; for a
   *  signed-in pilot (`profile`, /account/api/me's answer), only when the site says they never have
   *  (no tutorialDone counts as done); a guest who hasn't, yes. */
  function isNewcomer({ localDone, profile }) {
    if (localDone) return false;
    if (profile && profile.name) return profile.tutorialDone === false;
    return true;
  }

  /** The keycap strip for a step's actions: [{ action, key }], the key as the player's own keys read
   *  (the action's name where the game has no answer), each action once. */
  function keycaps(actions, keyFor) {
    const seen = new Set();
    const out = [];
    for (const action of Array.isArray(actions) ? actions : []) {
      if (!/^[a-z_]+$/.test(action) || seen.has(action)) continue;
      seen.add(action);
      let key = "";
      try { key = typeof keyFor === "function" ? String(keyFor(action) ?? "") : ""; } catch {}
      out.push({ action, key: key || action });
    }
    return out;
  }

  /** The step dots: "done" before step `step`, "now" for it, "next" after, `of` in all. */
  function stepDots(step, of) {
    const n = Math.max(0, Math.min(of | 0, 60));
    return Array.from({ length: n }, (_, i) => (i + 1 < step ? "done" : i + 1 === step ? "now" : "next"));
  }

  /** Where Fly in Foundation goes, from the arena list's rows: into the busiest open arena with pilots in
   *  it (Enter pressed for you), or the play page with its arena list when nobody is on. */
  function flyUrl(rows) {
    const open = (Array.isArray(rows) ? rows : [])
      .filter((a) => a && !a.mine && !/^#training\d*$/i.test(a.value ?? "") && (a.players ?? 0) > 0 && commandFor("go", a.value))
      .sort((a, b) => b.players - a.players);
    return open.length ? `/fly.html?arena=${encodeURIComponent(open[0].value ?? "")}&enter=1` : "/fly.html";
  }

  /** The countdown's words for `seconds` left. */
  function countdownText(seconds) {
    return `Heading out in ${Math.max(0, seconds | 0)}`;
  }

  // ---- the page ------------------------------------------------------------------------------
  const TYPE_MS = 40; // per character
  const TALK_MS = 120; // the eye glow dims and brightens this often while the line types
  const NUDGE_MS = 10000;
  const PORTRAIT = "/tutorial-vex.svg?v=1";

  function mount(win) {
    const doc = win.document;
    const el = (tag, cls, text) => {
      const e = doc.createElement(tag);
      if (cls) e.className = cls;
      if (text != null) e.textContent = text;
      return e;
    };
    // Mouse and touch only: a press doesn't move the keyboard focus off the game's canvas.
    const button = (cls, text, onClick) => {
      const b = el("button", cls, text);
      b.type = "button";
      b.tabIndex = -1;
      b.addEventListener("pointerdown", (e) => e.preventDefault());
      b.addEventListener("mousedown", (e) => e.preventDefault());
      b.addEventListener("click", onClick);
      return b;
    };
    const send = (cmd) => {
      if (!cmd) return;
      try { win.dareTutorial?.command(cmd); } catch (error) { console.warn(`tutorial: ${error?.message ?? error}`); }
    };
    const keyFor = (action) => win.dareTutorial?.keyFor(action);
    const reducedMotion = () => !!win.matchMedia?.("(prefers-reduced-motion: reduce)").matches;
    // Vex's portrait, inlined into each face (the glow's filter id made unique per copy)
    let faces = 0;
    const portrait = win.fetch ? win.fetch(PORTRAIT).then((r) => (r.ok ? r.text() : "")).catch(() => "") : Promise.resolve("");
    const putPortrait = (into) => portrait.then((svg) => {
      if (!svg.includes("<svg")) return;
      const id = `vex-glow-${++faces}`;
      into.insertAdjacentHTML("afterbegin", svg.replaceAll('id="vex-glow"', `id="${id}"`).replaceAll("url(#vex-glow)", `url(#${id})`));
    });

    // the mentor's box
    const box = el("section", "tut tut-box");
    box.hidden = true;
    box.setAttribute("aria-label", "Tutorial");
    const face = el("div", "tut-face");
    face.setAttribute("aria-hidden", "true");
    putPortrait(face);
    const main = el("div", "tut-main");
    const head = el("div", "tut-head");
    const name = el("span", "tut-name", MENTOR);
    const callSign = el("span", "tut-callsign", CALL_SIGN);
    const step = el("span", "tut-step");
    head.append(name, callSign, step);
    const line = el("p", "tut-line");
    line.setAttribute("aria-live", "polite");
    const cursor = el("span", "tut-cursor", "\u2588");
    cursor.setAttribute("aria-hidden", "true");
    const skip = button("tut-btn", "Skip", () => send(commandFor("skip")));
    skip.title = "Skip this step";
    const leave = button("tut-btn ghost", "Leave", () => send(commandFor("leave")));
    leave.title = "Leave the tutorial";
    const buttons = el("div", "tut-buttons");
    buttons.append(skip, leave);
    main.append(head, line, buttons);
    box.append(face, main);

    // the offer, for a newcomer the tutorial wasn't started for
    const offer = el("section", "tut tut-offer");
    offer.hidden = true;
    offer.setAttribute("aria-label", "Tutorial");
    const offerFace = el("div", "tut-face");
    offerFace.setAttribute("aria-hidden", "true");
    putPortrait(offerFace);
    const offerMain = el("div", "tut-main");
    const offerButtons = el("div", "tut-buttons");
    offerButtons.append(
      button("tut-btn", "Try the tutorial", () => { offer.hidden = true; send(commandFor("try")); }),
      button("tut-btn ghost", "Not now", () => { offer.hidden = true; }),
    );
    offerMain.append(el("div", "tut-head", "New here?"), el("p", "tut-line", "A few minutes of flying lessons, then you're in."), offerButtons);
    offer.append(offerFace, offerMain);

    // where to go once it's over
    const chooser = el("section", "tut tut-choose");
    chooser.hidden = true;
    chooser.setAttribute("aria-label", "Pick an arena");
    const list = el("ul", "tut-arenas");
    const close = button("tut-btn ghost", "Stay here", () => { chooser.hidden = true; });
    chooser.append(el("div", "tut-head", "Where next?"), list, close);

    // what to do now: a strip on top of the mentor's box, as one unit with it (in the box, so it shows with it)
    const tracker = el("section", "tut-objective");
    tracker.hidden = true;
    tracker.setAttribute("aria-label", "Objective");
    const goal = el("p", "tut-goal");
    goal.setAttribute("aria-live", "polite");
    tracker.append(el("div", "tut-label", "Objective"), goal);

    // the run ends in a few seconds: count it down, or go at once
    const countdown = el("section", "tut tut-countdown");
    countdown.hidden = true;
    countdown.setAttribute("aria-label", "Leaving the tutorial");
    const digits = el("div", "tut-digits");
    digits.setAttribute("aria-hidden", "true");
    const heading = el("p", "tut-heading");
    heading.setAttribute("aria-live", "polite");
    // (in the offline training the end card comes at once instead)
    const goNow = button("tut-btn", "Go now", () => (training ? finishTraining() : send(commandFor("gonow"))));
    goNow.title = "Leave the tutorial now";
    countdown.append(digits, heading, goNow);

    box.append(tracker);
    doc.body.append(box, offer, chooser, countdown);

    // ---- the offline training --------------------------------------------------------------
    let training = false; // the game is playing the offline training
    let signedIn = false; // as /account/api/me said when Play was pressed
    const store = (name) => { try { return win[name] ?? null; } catch { return null; } };
    const getItem = (where, key) => { try { return store(where)?.getItem(key) ?? null; } catch { return null; } };
    const setItem = (where, key, value) => { try { store(where)?.setItem(key, value); } catch {} };
    const removeItem = (where, key) => { try { store(where)?.removeItem(key); } catch {} };
    const timeout = (ms) => { try { return win.AbortSignal?.timeout?.(ms); } catch { return undefined; } };
    const go = (url) => win.location.assign(url);

    // A card over the page (the welcome, before the game starts) or over the game (the end).
    const card = (cls, label) => {
      const shade = el("div", "tut-shade");
      shade.hidden = true;
      const c = el("section", `tut-card ${cls}`);
      c.setAttribute("role", "dialog");
      c.setAttribute("aria-label", label);
      shade.append(c);
      doc.body.append(shade);
      return { shade, card: c };
    };
    // The welcome card's buttons take the keyboard as any page's do (the game hasn't started).
    const pageButton = (cls, text, onClick) => {
      const b = el("button", cls, text);
      b.type = "button";
      b.addEventListener("click", onClick);
      return b;
    };

    const welcomeCard = card("tut-welcome", "Welcome, pilot");
    const welcomeFace = el("div", "tut-face");
    welcomeFace.setAttribute("aria-hidden", "true");
    putPortrait(welcomeFace);
    const welcomeWho = el("div", "tut-who", `${MENTOR.toUpperCase()} \u2014 ${CALL_SIGN}`);
    let answerWelcome = null;
    const answer = (choice) => () => { welcomeCard.shade.hidden = true; answerWelcome?.(choice); answerWelcome = null; };
    const startButton = pageButton("tut-btn", "START TRAINING", answer("train"));
    const welcomeButtons = el("div", "tut-buttons");
    welcomeButtons.append(startButton, pageButton("tut-btn ghost", "Skip, I've played before", answer("skip")));
    welcomeCard.card.append(el("h2", "tut-title", "WELCOME, PILOT"), welcomeFace, welcomeWho,
      el("p", "tut-line", "Five minutes of training before you fly. Vex is waiting."), welcomeButtons);
    /** Shows the welcome card; resolves "train" or "skip". */
    const welcome = () => new Promise((resolve) => {
      answerWelcome = resolve;
      welcomeCard.shade.hidden = false;
      try { startButton.focus?.(); } catch {}
    });

    const endCard = card("tut-end", "Training complete");
    const flyButton = button("tut-btn", "Fly in Foundation", () => void fly());
    const againButton = button("tut-btn ghost", "Train again", () => { endCard.shade.hidden = true; send("again"); });
    const endButtons = el("div", "tut-buttons");
    endButtons.append(flyButton, againButton);
    endCard.card.append(el("h2", "tut-title", "You're ready, rookie."), endButtons);

    // top centre: the step dots and the act's title
    const steps = el("section", "tut-hud tut-steps");
    steps.hidden = true;
    steps.setAttribute("aria-label", "Training progress");
    const dots = el("div", "tut-dots");
    dots.setAttribute("aria-hidden", "true");
    const act = el("div", "tut-act");
    steps.append(dots, act);
    // bottom centre: the step's keys on big keycaps, the objective dim under them
    const strip = el("section", "tut-hud tut-keys");
    strip.hidden = true;
    strip.setAttribute("aria-label", "Objective");
    const caps = el("div", "tut-caps");
    const stripGoal = el("p", "tut-keysgoal");
    stripGoal.setAttribute("aria-live", "polite");
    strip.append(caps, stripGoal);
    // top right, always: out of the training
    const skipAll = button("tut-hud tut-skipall", "Skip tutorial \u2192", () => void leaveTraining(PLAY_URL));
    skipAll.hidden = true;
    skipAll.title = "Skip the training and fly";
    doc.body.append(steps, strip, skipAll);

    function finishTraining() {
      stopCountdown();
      endCard.shade.hidden = false;
    }

    let stripActions = [], stripText = "";
    function renderStrip() {
      caps.replaceChildren(...keycaps(stripActions, keyFor).map((c) => {
        const cap = el("div", "tut-cap");
        cap.append(el("kbd", "tut-bigkey", c.key), el("span", "tut-capname", c.action));
        return cap;
      }));
      const goalSegments = keySegments(stripText, keyFor);
      stripGoal.replaceChildren(...goalSegments.map((g) => (g.key ? el("kbd", "tut-key", g.t) : doc.createTextNode(g.t))));
      stripGoal.hidden = !goalSegments.length;
      strip.hidden = !training || (!stripActions.length && !goalSegments.length);
    }
    function showSteps(n, of, title) {
      dots.replaceChildren(...stepDots(n, of).map((state) => el("span", `tut-dot ${state}`)));
      act.textContent = title;
      steps.setAttribute("aria-label", `Training: step ${n} of ${of}${title ? `, ${title}` : ""}`);
      steps.hidden = false;
    }
    function trainingHud(on) {
      training = on;
      skipAll.hidden = !on;
      if (!on) { steps.hidden = true; endCard.shade.hidden = true; stripActions = []; stripText = ""; }
      renderStrip();
    }

    async function profile() {
      if (!win.fetch) return null;
      try {
        const r = await win.fetch(PROFILE_API, { cache: "no-store", credentials: "same-origin" });
        return r.ok ? await r.json() : null;
      } catch { return null; }
    }
    /** This browser's flag, and the site's record for a signed-in pilot; what the site didn't take,
     *  the zone gets once a signed-in pilot flies in (play/start.mjs: ?tutorial done). */
    async function markDone() {
      setItem("localStorage", DONE_KEY, "1");
      let recorded = false;
      if (signedIn && win.fetch) {
        try {
          const r = await win.fetch(DONE_API, { method: "POST", credentials: "same-origin", body: "{}", signal: timeout(5000),
            headers: { "Content-Type": "application/json", "X-Requested-With": "dare-arena" } });
          recorded = r.ok;
        } catch {}
      }
      if (recorded) removeItem("localStorage", UNRECORDED_KEY);
      else setItem("localStorage", UNRECORDED_KEY, "1");
    }
    let leaving = false;
    async function leaveTraining(url) {
      if (leaving) return;
      leaving = true;
      await markDone();
      go(url);
    }
    const fly = () => leaveTraining(flyUrl(win.foundationArenaRows?.()));

    // the loading screen opened on Enter names the arena picked on the page; this is the training
    const loaderSaysTraining = () => {
      const loaderArena = doc.getElementById?.("loader-arena");
      if (loaderArena) loaderArena.textContent = "training";
    };
    async function startTraining() {
      const files = await Promise.all(TRAINING_FILES.map(async (path) => {
        const r = await win.fetch(path, { cache: "no-cache" });
        if (!r.ok) throw new Error(`${path}: ${r.status}`);
        return path.endsWith(".lvl") ? new Uint8Array(await r.arrayBuffer()) : r.text();
      }));
      if (typeof win.dareStartTraining !== "function") throw new Error("the game can't train offline");
      loaderSaysTraining();
      trainingHud(true);
      try { await win.dareStartTraining(...files); } catch (error) { trainingHud(false); throw error; }
    }

    // Play: a newcomer gets the welcome card first. "train" once the training has started; "play" to fly.
    win.foundationTrainingGate = async () => {
      const now = getItem("sessionStorage", TRAIN_KEY) === "1";
      removeItem("sessionStorage", TRAIN_KEY);
      if (now) loaderSaysTraining(); // before anything is fetched: the warp is already fading in
      if (!now && getItem("localStorage", DONE_KEY)) return "play";
      const me = await profile();
      signedIn = !!me?.name;
      if (!now) {
        if (!isNewcomer({ localDone: false, profile: me })) return "play";
        if ((await welcome()) === "skip") { await markDone(); return "play"; }
      }
      try {
        await startTraining();
        return "train";
      } catch (error) {
        console.warn(`tutorial: ${error?.message ?? error}`);
        return "play";
      }
    };

    // the line, typed out behind a block cursor while Vex's eyes pulse; a key comes up whole, on its keycap
    let typing = null, talking = null, nudge = null;
    const stopTyping = () => {
      clearInterval(typing); clearInterval(talking);
      typing = talking = null;
      face.classList.remove("dim");
      cursor.remove();
    };
    /** The first `count` characters of the line's runs, as nodes. */
    const typed = (segments, count) => {
      const out = [];
      for (const s of segments) {
        if (count <= 0) break;
        const chars = [...s.t];
        out.push(s.key ? el("kbd", "tut-key", s.t) : doc.createTextNode(chars.slice(0, count).join("")));
        count -= chars.length;
      }
      return out;
    };
    function say(text, n, of) {
      stopTyping();
      offer.hidden = true;
      chooser.hidden = true;
      box.hidden = false;
      step.textContent = `${n}/${of}`;
      const segments = keySegments(text, keyFor);
      const full = segments.map((s) => s.t).join("");
      const total = [...full].length;
      line.setAttribute("aria-label", full);
      if (reducedMotion() || !total) { line.replaceChildren(...typed(segments, total)); return; }
      let shown = 0;
      line.replaceChildren(cursor);
      typing = setInterval(() => {
        shown += 1;
        line.replaceChildren(...typed(segments, shown), cursor);
        if (shown >= total) stopTyping();
      }, TYPE_MS);
      talking = setInterval(() => face.classList.toggle("dim"), TALK_MS);
    }

    function objective(text) {
      if (training) { stripText = text; tracker.hidden = true; renderStrip(); return; }
      const segments = keySegments(text, keyFor);
      if (!segments.length) { tracker.hidden = true; goal.replaceChildren(); return; }
      goal.replaceChildren(...segments.map((s) => (s.key ? el("kbd", "tut-key", s.t) : doc.createTextNode(s.t))));
      tracker.hidden = false;
    }

    let ticking = null, left = 0;
    const showLeft = () => {
      digits.textContent = String(left);
      heading.textContent = countdownText(left);
    };
    function startCountdown(seconds) {
      clearInterval(ticking);
      left = seconds;
      showLeft();
      countdown.hidden = false;
      // the zone ends the run at 0; until its "end" comes, 0 stays up
      ticking = setInterval(() => {
        left = Math.max(0, left - 1);
        showLeft();
        if (!left) { clearInterval(ticking); ticking = null; }
      }, 1000);
    }
    function stopCountdown() {
      clearInterval(ticking);
      ticking = null;
      countdown.hidden = true;
    }

    function nudgeSkip() {
      clearTimeout(nudge);
      skip.classList.add("nudge");
      nudge = setTimeout(() => skip.classList.remove("nudge"), NUDGE_MS);
    }

    function showChooser() {
      const render = () => {
        const rows = arenaChoices(win.foundationArenaRows?.());
        list.replaceChildren(...rows.map((a) => {
          const li = el("li");
          const b = button("tut-arena", "", () => { chooser.hidden = true; send(a.command); });
          b.append(el("span", "aname", a.name), el("span", "acount" + (a.players ? " live" : ""), String(a.players)));
          b.title = a.players === 1 ? "1 pilot here" : `${a.players} pilots here`;
          li.append(b);
          return li;
        }));
        if (!rows.length) list.replaceChildren(el("li", "tut-none", "No arena list just now: press Esc then A in the game."));
      };
      render();
      chooser.hidden = false;
      win.refreshFoundationArenas?.();
      setTimeout(() => { if (!chooser.hidden) render(); }, 1500);
    }

    function end(withList) {
      try { win.localStorage.setItem(DONE_KEY, "1"); } catch {}
      leftArena();
      if (withList) showChooser();
    }

    function leftArena() {
      stopTyping();
      clearTimeout(nudge);
      skip.classList.remove("nudge");
      box.hidden = true;
      offer.hidden = true;
      objective("");
      stopCountdown();
    }
    // back on the home page: nothing of the tutorial stays up
    new win.MutationObserver(() => {
      if (!doc.body.classList.contains("playing")) { leftArena(); chooser.hidden = true; }
    }).observe(doc.body, { attributes: true, attributeFilter: ["class"] });

    win.foundationTutorial = (raw) => {
      if (raw === "") { leftArena(); return; }
      const hint = parseHint(raw);
      if (!hint) return;
      if (training) {
        // the training's own: its end goes back to the page to fly (Leave in the box, or ?leave typed)
        if (hint.kind === "end") { void leaveTraining(hint.list ? flyUrl(win.foundationArenaRows?.()) : PLAY_URL); return; }
        if (hint.kind === "steps") { endCard.shade.hidden = true; showSteps(hint.step, hint.of, hint.act); return; }
        if (hint.kind === "keys") { stripActions = hint.actions; renderStrip(); return; }
        if (hint.kind === "finished") { finishTraining(); return; }
      } else if (hint.kind === "offline") {
        // online, ?tutorial: train offline instead (a fresh page; the game can't start twice in one)
        setItem("sessionStorage", TRAIN_KEY, "1");
        go(PLAY_URL);
        return;
      }
      if (hint.kind === "say") say(hint.text, hint.step, hint.of);
      else if (hint.kind === "prompt" && hint.prompt === "skip") nudgeSkip();
      else if (hint.kind === "prompt" && hint.prompt === "try") { chooser.hidden = true; offer.hidden = false; }
      else if (hint.kind === "end") end(hint.list);
      else if (hint.kind === "objective") objective(hint.text);
      else if (hint.kind === "countdown") startCountdown(hint.seconds);
      // reveal, point and waypoint: the game draws them itself
    };
  }

  return { MENTOR, CALL_SIGN, DONE_KEY, UNRECORDED_KEY, TRAIN_KEY, TRAINING_FILES, PLAY_URL, parseHint, keySegments, fillKeys,
    commandFor, countdownText, arenaChoices, isNewcomer, keycaps, stepDots, flyUrl, mount };
});
