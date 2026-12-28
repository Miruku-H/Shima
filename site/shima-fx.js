/* Shima · six crossfades. The owner's Cathedral of Light v189 engine (cathedral-v189-engine.js),
   with only these adaptations, each marked "Shima:" where it sits:
     - the plate is the day / night photo (shima-hero-day.jpg / shima-hero-night.jpg, cover-fit under the page's
       paper veil) in place of the plate's gradient; the plate's stars and rings are drawn over it as before
     - one scene per page load (sessionStorage "shima-fx", ?fx=1..6) instead of the duration slider; every scene runs 3 s
     - the switch is Shima's header toggle (#dn, via window.ShimaFX.go); theme state is html.x-night and the page
       tokens, written through window.ShimaTheme.apply (index.html), which also keeps "shima-theme" storage
     - the wipe surfaces and the scene CSS use Shima's day and night colours
     - split text near the viewport, cache static WebGL layers, use browser snapshots on software renderers
   Wrapped in one function so U, UI and SCENE stay out of the page's globals. */
(function () {
"use strict";

/* Shared scene engine. A scene is a pure function of --x-vm (0 day .. 1 night) plus wall time
   for ambient life (twinkle, flicker, drift). Because the choreography reads only vm, any fade
   length works and a reversal mid-fade simply plays the same film backwards. */
const U = (() => {
  const clamp = (x, a = 0, b = 1) => Math.min(b, Math.max(a, x));
  const smooth = (t) => t * t * (3 - 2 * t);
  const seg = (v, a, b) => smooth(clamp((v - a) / (b - a)));
  const lin = (v, a, b) => clamp((v - a) / (b - a));
  const lerp = (a, b, t) => a + (b - a) * t;
  const bell = (v, a, b) => { const q = lin(v, a, b); return Math.sin(q * Math.PI); };
  const hex = (h) => { h = h.replace("#", ""); return [parseInt(h.slice(0, 2), 16), parseInt(h.slice(2, 4), 16), parseInt(h.slice(4, 6), 16)]; };
  const mix = (a, b, t) => [lerp(a[0], b[0], t), lerp(a[1], b[1], t), lerp(a[2], b[2], t)];
  const css = (c, a = 1) => `rgba(${c[0] | 0},${c[1] | 0},${c[2] | 0},${a})`;
  /* keyframed colour: stops = [[pos, "#hex"], ...] */
  const kf = (stops, v) => {
    const s = stops.map(([p, c]) => [p, typeof c === "string" ? hex(c) : c]);
    if (v <= s[0][0]) return s[0][1];
    for (let i = 1; i < s.length; i++) if (v <= s[i][0]) return mix(s[i - 1][1], s[i][1], smooth((v - s[i - 1][0]) / (s[i][0] - s[i - 1][0])));
    return s[s.length - 1][1];
  };
  const kn = (stops, v) => { /* keyframed number */
    if (v <= stops[0][0]) return stops[0][1];
    for (let i = 1; i < stops.length; i++) if (v <= stops[i][0]) return lerp(stops[i - 1][1], stops[i][1], smooth((v - stops[i - 1][0]) / (stops[i][0] - stops[i - 1][0])));
    return stops[stops.length - 1][1];
  };
  const rng = (seed) => () => { seed |= 0; seed = (seed + 0x6d2b79f5) | 0; let t = Math.imul(seed ^ (seed >>> 15), 1 | seed); t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t; return ((t ^ (t >>> 14)) >>> 0) / 4294967296; };
  /* glows are pre-rendered sprites: a radial gradient rasterised every frame is the single most
     expensive thing a 2D canvas does, a scaled sprite is nearly free */
  const glowCache = new Map();
  const glowSprite = (c) => {
    const k = c.join(","); let s = glowCache.get(k); if (s) return s;
    s = document.createElement("canvas"); s.width = s.height = 256; const x = s.getContext("2d");
    const g = x.createRadialGradient(128, 128, 0, 128, 128, 128);
    g.addColorStop(0, css(c, 1)); g.addColorStop(0.35, css(c, 0.45)); g.addColorStop(1, css(c, 0));
    x.fillStyle = g; x.fillRect(0, 0, 256, 256); glowCache.set(k, s); return s;
  };
  const glow = (ctx, x, y, r, c, a) => {
    if (a <= 0.002 || r <= 0) return;
    const pa = ctx.globalAlpha; ctx.globalAlpha = pa * Math.min(1, a);
    ctx.drawImage(glowSprite(c), x - r, y - r, r * 2, r * 2); ctx.globalAlpha = pa;
  };
  const easeOutBack = (t) => { const c1 = 1.9, c3 = c1 + 1; return 1 + c3 * Math.pow(t - 1, 3) + c1 * Math.pow(t - 1, 2); };
  /* pointed (gothic) arch path, base at y, width w, height h */
  const lancet = (ctx, x, y, w, h) => {
    const r = w * 0.5, sh = Math.min(h, w * 0.9);
    ctx.moveTo(x - r, y); ctx.lineTo(x - r, y - h + sh);
    ctx.quadraticCurveTo(x - r, y - h + sh * 0.15, x, y - h);
    ctx.quadraticCurveTo(x + r, y - h + sh * 0.15, x + r, y - h + sh);
    ctx.lineTo(x + r, y); ctx.closePath();
  };
  const star4 = (ctx, x, y, r) => {
    ctx.moveTo(x, y - r); ctx.lineTo(x + r * 0.22, y - r * 0.22); ctx.lineTo(x + r, y); ctx.lineTo(x + r * 0.22, y + r * 0.22);
    ctx.lineTo(x, y + r); ctx.lineTo(x - r * 0.22, y + r * 0.22); ctx.lineTo(x - r, y); ctx.lineTo(x - r * 0.22, y - r * 0.22); ctx.closePath();
  };
  return { clamp, smooth, seg, lin, lerp, bell, hex, mix, css, kf, kn, rng, glow, easeOutBack, lancet, star4 };
})();

function runScene(SCENE) {
  const root = document.documentElement;
  const cv = document.getElementById("scene"), ctx = cv.getContext("2d");
  const reduce = matchMedia("(prefers-reduced-motion: reduce)");
  let W = 0, H = 0, prev = null;
  function resize() {
    const dpr = Math.min(2, window.devicePixelRatio || 1);
    W = innerWidth; H = innerHeight;
    cv.width = Math.round(W * dpr); cv.height = Math.round(H * dpr);
    ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
    SCENE.init(W, H);
  }
  addEventListener("resize", resize);
  function frame(now) {
    requestAnimationFrame(frame);
    if (document.hidden) return;
    const v = U.clamp(parseFloat(root.style.getPropertyValue("--x-vm")) || 0);
    const t = reduce.matches ? 0 : now / 1000;
    ctx.save(); SCENE.draw(ctx, v, t, W, H, prev == null ? v : prev); ctx.restore();
    prev = v;
  }
  resize(); requestAnimationFrame(frame);
}

/* Interface for the six crossfades.
   Every letter, chip and button knows WHEN the night reaches it: each scene gives a field, the
   moment (0..1 of the fade) at which a point of the screen turns to night, and a leaf turns over
   as that moment passes. The turn is a flat 2D squash (scale), never a 3D transform: a 3D
   transform promotes the element to its own compositor layer, and creating and dropping dozens
   of layers a second was a real source of the stutter. Positions are measured once (load, resize,
   fonts) in page coordinates, so scrolling costs nothing: no layout reads, no texture rebuilds. */
const UI = (() => {
  const TAU = Math.PI * 2;
  let units = [], allUnits = [], wipes = [], table = null, knob = null, built = false, leaf = 0.02, sx0 = 0, sy0 = 0;
  /* Shima: Chinese and Japanese have no spaces, so in "word" mode each CJK character is its own word (a whole
     paragraph as one inline-block would not wrap); in "char" mode a Latin word's letters sit in one .x-uw group,
     so an English heading never wraps mid-word. Otherwise the cathedral's split. */
  const CJK = "\u2e80-\u9fff\uf900-\ufaff\uff00-\uffef";
  const WORDS = new RegExp(`[${CJK}]|[^\\s${CJK}]+|\\s+`, "g"), RUNS = new RegExp(`[^\\s${CJK}]{2,}|\\s+|[\\s\\S]`, "gu");
  function split(el, mode, cls) {
    if (!el) return;
    for (const ch of [...el.childNodes]) {
      if (ch.nodeType !== 3) continue;
      const parts = mode === "char" ? ch.textContent.match(RUNS) || [] : ch.textContent.match(WORDS) || [];
      const frag = document.createDocumentFragment();
      const unit = (p) => { const s = document.createElement("span"); s.className = `u fl ${cls}`; s.textContent = p; return s; };
      for (const p of parts) {
        if (!p) continue;
        if (/^\s+$/.test(p)) { frag.appendChild(document.createTextNode(p)); continue; }
        const cs = [...p];
        if (mode === "char" && cs.length > 1) { const g = document.createElement("span"); g.className = "x-uw"; for (const c of cs) g.appendChild(unit(c)); frag.appendChild(g); continue; }
        frag.appendChild(unit(p));
      }
      ch.replaceWith(frag);
    }
  }
  const mark = (el, cls) => el && el.classList.add("u", ...cls.split(" "));
  const faces = (el, role) => { if (!el) return; el.classList.add("wipe", role); wipes.push({ el, role }); };
  /* Shima: the cathedral registered its demo's own elements here (.eyebrow, h1, .lede, .pt, .lab, .ctl label,
     #durOut, .k, .time, .chords li, .mix, .tag, .play, .knob, #dur, .panel, .sw, .bar). Step 2 registers Shima's
     text and components in this function, with the same split / mark / faces calls. */
  /* Shima: never inside the live island demos (they follow the theme by themselves), the Windows screen and its
     taskbar, the code block (dark in both themes) or the lightbox */
  const SKIP = ".x-desk, .x-scr, .x-tbar, .xi-mount, .x-code, .x-lb, .x-tour-cap";
  const LEAF = ".u, .x-uw, svg, kbd, button, a, br, [data-ver], .x-key, .x-sw-dot";
  /* everything inside root (root included) that is not in a skipped part */
  const within = (root, s) => [...(root.matches && root.matches(s) ? [root] : []), ...root.querySelectorAll(s)].filter((e) => !e.closest(SKIP));
  /* the cathedral's split, carried into nested inline text (a <b>, a <span data-i>), never into controls or marked units */
  function deep(el, mode, cls) {
    if (!el || el.classList.contains("u") || el.closest(SKIP)) return;
    split(el, mode, cls);
    for (const c of [...el.children]) if (!c.matches(LEAF)) deep(c, mode, cls);
  }
  function regText(root) {
    // Batch geometry reads before touching the DOM. Never split the whole page to
    // animate one screen. Existing spans are retained for later direction changes.
    const near = RULES.map(([s]) => within(root, s).filter((el) => {
      const r = el.getBoundingClientRect();
      return r.width && r.bottom >= -120 && r.top <= innerHeight + 120 && !el.closest("[inert]");
    }));
    /* controls first: a marked control turns whole, its label is not split */
    within(root, ".x-pill-btn:not(.x-pill-btn--ghost)").forEach((e) => mark(e, "coin"));
    within(root, ".x-pill-btn--ghost, .x-mini, .x-case, .x-sw, .x-thumb").forEach((e) => mark(e, "t1"));
    within(root, ".x-seg button, .x-toggle button, .x-lang button").forEach((e) => mark(e, "t2"));
    within(root, ".x-navlinks a, .x-footlinks a, .x-scr-visit a").forEach((e) => mark(e, "fl t2"));
    within(root, "a.x-ul").forEach((e) => mark(e, "fl t1"));
    within(root, ".x-chip, .x-key").forEach((e) => mark(e, "chipu"));
    /* text a script rewrites (count-up figures, the release tag, the statement's scroll words) turns whole */
    within(root, ".x-fig__n, .x-word").forEach((e) => mark(e, "t1"));
    within(root, "[data-ver]").forEach((e) => { if (!e.closest(".coin")) mark(e, "fl t2"); });
    RULES.forEach(([, m, c], i) => near[i].forEach((e) => deep(e, m, c)));
  }
  /* headings and short labels by letter, paragraphs, captions, cells and the footer by word (in this order) */
  const RULES = [
    ["h1, .x-h2, .x-h3, .x-brand", "char", "t1"],
    [".x-eyebrow, .x-step > .x-mono, .x-barrow__v, .x-thumbs > span", "char", "t2"],
    ["p, td, li, .x-dhint, .x-keys > span, .x-barrow > span:first-child, .x-credit > span", "word", "t2"],
  ];
  /* Shima: setLang (index.html) rewrites every [data-i] element's innerHTML, then fires "shima:lang"; the new text
     is split again by the same rules, the units are rebuilt and measured, and each takes the side the page is on */
  let lastField = null, lastPV = null;
  function relang() {
    if (!built) return;
    measure();
    if (lastField) apply(lastField);
    if (lastPV) update(lastPV[0], lastPV[1]);
  }
  function register(q, qa) {

    ["#cap-a", "#cap-b"].forEach((s) => mark(q(s), "t2")); /* the tour caption: rewritten as it plays, so it turns whole */
    /* surfaces the shader draws day / night with the field */
    [".x-nav", ".x-shot", ".x-demo", ".x-foot"] /* #privacy stays the page's always-dark band (owner, 2026-12-06: readability) */.forEach((s) => qa(s).forEach((e) => { if (!e.closest(SKIP)) faces(e, "mat"); }));
    qa(".x-barrow__track").forEach((e) => faces(e, "bartrack"));
  }
  function build() {
    const q = (s) => document.querySelector(s), qa = (s) => document.querySelectorAll(s);
    regText(document.body);
    if (!built) register(q, qa);
    const kEl = q(".knobu"); /* Shima: no knob until one is registered */
    knob = kEl ? { el: kEl, s: kEl.querySelector(".s"), m: kEl.querySelector(".m"), key: "" } : null;
    allUnits = [...qa(".u")].map((el) => {
      const c = el.classList;
      /* Shima: the fixed header (.x-nav) stands where the cathedral's fixed .tag stood */
      return { el, f: 0, n: c.contains("nt"), s: 1, kind: c.contains("coin") || c.contains("knobu") ? "Y" : "X", isKnob: c.contains("knobu"), rng: c.contains("rng"), fixed: !!el.closest(".tag, .x-nav") };
    });
    built = true;
  }
  /* one layout read, at load / resize / font swap only */
  function measure() {
    build();
    sx0 = scrollX; sy0 = scrollY;
    units = [];
    for (const u of allUnits) {
      const r = u.el.getBoundingClientRect();
      if (!r.width || r.bottom < -120 || r.top > innerHeight + 120) continue;
      units.push(u);
      u.x = r.left + r.width / 2 + (u.fixed ? 0 : sx0); u.y = r.top + r.height / 2 + (u.fixed ? 0 : sy0);
    }
    for (const w of wipes) { w.rect = w.el.getBoundingClientRect(); w.radius = parseFloat(getComputedStyle(w.el).borderTopLeftRadius) || 0; }
  }
  /* field(x, y) in viewport pixels -> the moment that point turns */
  function apply(field) {
    lastField = field; /* Shima: kept for relang */
    const lo = 0.001, hi = 1 - leaf - 0.001;
    for (const u of units) {
      const x = u.fixed ? u.x : u.x - sx0, y = u.fixed ? u.y : u.y - sy0;
      u.f = Math.min(hi, Math.max(lo, field(x, y)));
      u.s = NaN;
    }
  }
  /* HOROLOGIUM only: a gentle time warp, the hand eases a little while it crosses the interface */
  function warp(on) {
    if (!on) { table = null; return; }
    const sm = (x) => (x <= 0 ? 0 : x >= 1 ? 1 : x * x * (3 - 2 * x));
    const fs = units.filter((u) => !u.rng).map((u) => u.f).sort((a, b) => a - b);
    if (!fs.length) { table = null; return; } /* Shima: no units registered yet, no warp */
    const fa = fs[Math.floor(fs.length * 0.03)] - 0.02, fb = fs[Math.ceil(fs.length * 0.97) - 1] + 0.02, D = Math.max(0.05, fb - fa);
    const k = Math.min(0.7, Math.max(0, (0.5 - D) / (D * 0.5)));
    const N = 1200, C = new Float32Array(N + 1); let acc = 0;
    for (let i = 1; i <= N; i++) { const f = (i - 0.5) / N; acc += 1 + k * sm((f - fa + 0.08) / 0.08) * (1 - sm((f - fb) / 0.08)); C[i] = acc; }
    for (let i = 1; i <= N; i++) C[i] /= acc;
    table = C;
  }
  function wipe(v) {
    if (!table) return v;
    const C = table, N = C.length - 1; let lo = 0, hi = N;
    while (hi - lo > 1) { const m = (lo + hi) >> 1; if (C[m] < v) lo = m; else hi = m; }
    const k = C[hi] === C[lo] ? 0 : (v - C[lo]) / (C[hi] - C[lo]);
    return (lo + k) / N;
  }
  /* p: where the fade is in field time; v: the fade itself (drives the knob) */
  function update(p, v) {
    lastPV = [p, v]; /* Shima: kept for relang */
    let ks = 1;
    for (const u of units) {
      const e = (p - u.f) / leaf;
      let s = 1, n;
      if (e <= 0) n = false; else if (e >= 1) n = true;
      else { n = e >= 0.5; s = Math.round(Math.abs(Math.cos(Math.PI * e)) * 40) / 40; }
      if (n !== u.n) { u.n = n; u.el.classList.toggle("nt", n); }
      if (u.isKnob) { ks = s; continue; }
      if (s !== u.s) { u.s = s; u.el.style.transform = s === 1 ? "" : u.kind === "X" ? `scale(1,${s})` : `scale(${s},1)`; }
    }
    if (knob) {
      const key = v.toFixed(4) + "|" + ks;
      if (key !== knob.key) {
        knob.key = key;
        knob.el.style.transform = `translate3d(${(v * 88).toFixed(2)}px,0,0)` + (ks !== 1 ? ` scale(${ks},1)` : "");
        knob.s.style.opacity = (1 - v).toFixed(3); knob.s.style.transform = `rotate(${(v * 90).toFixed(1)}deg) scale(${(1 - v * 0.35).toFixed(3)})`;
        knob.m.style.opacity = v.toFixed(3); knob.m.style.transform = `rotate(${((v - 1) * 90).toFixed(1)}deg) scale(${(0.65 + v * 0.35).toFixed(3)})`;
      }
    }
  }
  function wipesNight(n) {
    for (const w of wipes) w.el.classList.toggle("nt", n);
    // Off-screen elements follow the final palette without participating in the loop.
    for (const u of allUnits) {
      if (u.n !== n) { u.n = n; u.el.classList.toggle("nt", n); }
      if (u.s !== 1) { u.s = 1; u.el.style.transform = ""; }
    }
  }
  const center = (role) => { const w = wipes.find((q) => q.role === role); if (!w) return null; return { x: w.rect.left + w.rect.width / 2 + sx0 - scrollX, y: w.rect.top + w.rect.height / 2 + sy0 - scrollY }; };
  return { measure, relang, apply, warp, wipe, update, wipesNight, center, setLeaf: (x) => (leaf = x), surfaces: () => wipes, shift: () => [sx0 - scrollX, sy0 - scrollY] };
})();

/* CATHEDRAL OF LIGHT · six crossfades, one for each length on the slider.
   ---------------------------------------------------------------------------------------------
     1 s  I    CAMPANA    a bell is struck at the switch: night rings out from it as one wave,
                          the picture ripples under the ring and a gold rim leads it
     2 s  II   VITRUM     the page becomes leaded glass; pane by pane it turns over like a
                          leaf of stained glass, catching colour as it turns, night on its back
     3 s  III  HOROLOGIUM the astronomical clock: the hand sweeps night in, with the bell, the
                          gold dust, the constellations, the rose, the meteors and the orbits
     4 s  IV   NAVIS      a nave of lancet windows: night falls through the glass from the
                          apex down, the tracery glows, shafts of light fade from the floor
     5 s  V    INCENSUM   night rises like incense smoke from the floor, curling, warm-edged,
                          embers drifting in its lining
     6 s  VI   ECLIPSIS   the moon crosses the sun on the dial: the light thins, the diamond
                          ring flashes, the corona opens and the shadow of night races outward

   Engine. The whole scene is WebGL. Every picture is painted once into a texture. HOROLOGIUM
   draws straight to the screen and cuts day from night with one line of maths per pixel. The
   other five draw the day picture and the night picture into two offscreen buffers and blend
   them in one full-screen pass, which is what lets a pane flip, a ripple bend the image, or
   smoke eat into it. Idle, nothing draws at all. One requestAnimationFrame drives the fade, the
   picture and the interface. Render scale adapts: if a fade drops frames on this machine, the
   next one renders a little lighter.
   Shima: one scene per page load, each running 3 s (see pickScene and secs below).            */
const SCENE = (() => {
  const { clamp, rng, star4, hex, css } = U;
  const TAU = Math.PI * 2, A0 = -Math.PI / 2;
  const GOLD = hex("#d9b25e"), GOLD_D = hex("#a8803a");
  const ROMAN = ["XII", "I", "II", "III", "IIII", "V", "VI", "VII", "VIII", "IX", "X", "XI"];
  const MOTTO = "HORA · FVGIT · LVX · MANET · SOL · ET · LVNA · LAVDATE · ";
  const SERIF = '"Cormorant Garamond", "Cormorant", "EB Garamond", Garamond, "Times New Roman", serif';
  const SHOW_CLOCK = false;
  const NAMES = ["", "Campana", "Vitrum", "Horologium", "Navis", "Incensum", "Eclipsis"];
  const sm = (x) => (x <= 0 ? 0 : x >= 1 ? 1 : x * x * (3 - 2 * x));
  const ease = (p) => 0.5 - 0.5 * Math.cos(Math.PI * clamp(p));

  const F = { v: 0, from: 0, to: 0, t0: 0, dur: 3000, active: false, dir: 1, level: 6, scene: 3, ring: -1e9, xf: false };

  let S = {}, DPR = 1, RS = 1, RSF = 1, TD = 1, W = 0, H = 0, RSMAX = 1;
  let gl, fgl, cvB, cvF, PB, PS, PF, PP, quadB, quadF, ptsBuf, T = {}, maxTex = 4096;
  let wantAdapt = false, parts = [], meteors = [], lastF = 0, lastNow = 0, omega = 0, dirty = true, fxDirty = true, lastFxDrawn = false;
  let FB = [], CP = {}, SC = {}, dts = [];
  let platesDirty = true;
  const reduced = matchMedia("(prefers-reduced-motion: reduce)");
  let imgD = null, imgN = null, ready = false, fxReady = false, rafId = 0; /* Shima: the two photos, base plate ready, full crossfade shaders ready, on-demand rAF */
  /* the music lives in the picture's own pieces (user, 2026-11-15: no separate visualiser layer): while it plays the
     gears turn with the mid band, the pendulum swings once per beat, the 24-hour ring and the motto drift, the zodiac
     band glows with the low end and the beat, the motto lights with the melody. live eases in/out over ~1 s */
  const AU = { on: false, live: 0, bass: 0, mid: 0, high: 0, hit: 0, beats: 0, level: 0, gear: 0, spin: 0, orb: 0, calm: false, spec: new Float32Array(72) };

  /* ------------------------------------------------------------------ 2D painting helpers */
  function mk(w, h) {
    const c = document.createElement("canvas"), d = TD;
    c.width = Math.max(1, Math.ceil(w * d)); c.height = Math.max(1, Math.ceil(h * d));
    const x = c.getContext("2d"); x.setTransform(d, 0, 0, d, 0, 0); c.w = w; c.h = h; return [c, x];
  }
  function gear(ctx, x, y, R, n, col, alpha) {
    ctx.save(); ctx.translate(x, y); ctx.beginPath();
    const tooth = R * 0.12;
    for (let i = 0; i < n; i++) {
      const a0 = (i / n) * TAU, a1 = a0 + (TAU / n) * 0.25, a2 = a0 + (TAU / n) * 0.5, a3 = a0 + (TAU / n) * 0.75;
      ctx.lineTo(Math.cos(a0) * R, Math.sin(a0) * R); ctx.lineTo(Math.cos(a1) * (R + tooth), Math.sin(a1) * (R + tooth));
      ctx.lineTo(Math.cos(a2) * (R + tooth), Math.sin(a2) * (R + tooth)); ctx.lineTo(Math.cos(a3) * R, Math.sin(a3) * R);
    }
    ctx.closePath(); ctx.moveTo(R * 0.78, 0); ctx.arc(0, 0, R * 0.78, 0, TAU, true);
    ctx.fillStyle = css(col, alpha); ctx.fill("evenodd");
    ctx.beginPath();
    for (let i = 0; i < 6; i++) { const b = (i / 6) * TAU; ctx.moveTo(Math.cos(b) * R * 0.16, Math.sin(b) * R * 0.16); ctx.lineTo(Math.cos(b) * R * 0.8, Math.sin(b) * R * 0.8); }
    ctx.lineWidth = R * 0.07; ctx.strokeStyle = css(col, alpha); ctx.stroke();
    ctx.beginPath(); ctx.arc(0, 0, R * 0.17, 0, TAU); ctx.fillStyle = css(col, alpha); ctx.fill();
    ctx.beginPath(); ctx.arc(0, 0, R * 0.06, 0, TAU); ctx.fillStyle = css([0, 0, 0], alpha * 0.4); ctx.fill();
    ctx.restore();
  }
  function plate(nt) {
    const { R, cx, cy } = S, [c, x] = mk(W, H);
    /* Shima: the day or night photo, cover-fit, under the page's paper veil, in place of the gradient */
    const img = nt ? imgN : imgD, iw = img.naturalWidth || 1, ih = img.naturalHeight || 1, k = Math.max(W / iw, H / ih), dw = iw * k, dh = ih * k;
    x.drawImage(img, (W - dw) / 2, (H - dh) / 2, dw, dh);
    x.fillStyle = nt ? "rgba(20,18,15,.62)" : "rgba(246,244,236,.8)"; x.fillRect(0, 0, W, H);
    if (nt) for (const st of S.stars) { x.fillStyle = `rgba(236,240,255,${0.45 + 0.45 * ((st.ph * 7) % 1)})`; if (st.z > 1.5) { x.beginPath(); star4(x, st.x, st.y, 4); x.fill(); } else x.fillRect(st.x, st.y, st.z, st.z); }
    if (!SHOW_CLOCK) return c; /* Shima: photo only, no dial rings or rays */
    x.lineWidth = 1; x.strokeStyle = nt ? "rgba(214,176,102,.2)" : "rgba(138,106,58,.14)";
    x.beginPath();
    for (let i = 1; i <= 9; i++) { const rr = R * (1.25 + i * 0.42); x.moveTo(cx + rr, cy); x.arc(cx, cy, rr, 0, TAU); }
    for (let i = 0; i < 24; i++) { const an = (i / 24) * TAU; x.moveTo(cx + Math.cos(an) * R * 1.15, cy + Math.sin(an) * R * 1.15); x.lineTo(cx + Math.cos(an) * R * 5, cy + Math.sin(an) * R * 5); }
    x.stroke();
    return c;
  }
  function surfaces(nt) {
    /* Shima: the page's surfaces run its whole height, so only those within half a screen of the view are drawn
       (one texture for the full page would pass the GPU's size limit); a fade re-measures them as it starts */
    const sf = UI.surfaces().filter((w) => w.rect && w.rect.width && w.rect.bottom > -H * 0.5 && w.rect.top < H * 1.5);
    if (!sf.length) return null;
    let l = 1e9, t = 1e9, r = -1e9, b = -1e9;
    for (const w of sf) { l = Math.min(l, w.rect.left); t = Math.min(t, w.rect.top); r = Math.max(r, w.rect.right); b = Math.max(b, w.rect.bottom); }
    const P = 70; l -= P; t -= P; r += P; b += P;
    const [c, x] = mk(r - l, b - t); x.translate(-l, -t); c.ox = l; c.oy = t;
    const rr = (q, rad) => { x.beginPath(); x.roundRect ? x.roundRect(q.left, q.top, q.width, q.height, rad) : x.rect(q.left, q.top, q.width, q.height); };
    const bt = (sf.find((q) => q.role === "bartrack") || {}).rect;
    /* Shima: the surfaces take Shima's day and night colours (the same as the .wipe rules in index.html) */
    for (const w of sf) {
      const q = w.rect;
      if (w.role === "mat") {
        x.save(); x.shadowColor = "rgba(0,0,0,.18)"; x.shadowBlur = 40; x.shadowOffsetY = 18; rr(q, w.radius); x.fillStyle = nt ? "rgba(43,38,33,.9)" : "rgba(247,243,230,.9)"; x.fill(); x.restore();
        rr(q, w.radius); x.lineWidth = 1; x.strokeStyle = nt ? "rgba(243,237,226,.16)" : "rgba(20,20,19,.12)"; x.stroke();
      } else if (w.role === "track") {
        rr(q, w.radius); x.fillStyle = nt ? "#24201b" : "#edece2"; x.fill(); x.lineWidth = 1; x.strokeStyle = nt ? "rgba(243,237,226,.16)" : "rgba(20,20,19,.12)"; x.stroke();
      } else if (w.role === "bartrack") {
        rr(q, q.height / 2); x.fillStyle = nt ? "rgba(243,237,226,.16)" : "rgba(20,20,19,.12)"; x.fill();
      } else if (w.role === "barfill" && bt) {
        x.save(); rr(bt, bt.height / 2); x.clip(); rr(q, 0); x.fillStyle = nt ? "#f3ede2" : "#141413"; x.fill(); x.restore();
      }
    }
    return c;
  }
  /* constellation sheet for STELLAE: drawn once, revealed by the hand in the shader */
  function constellations() {
    const [c, x] = mk(W, H), r = rng(97), { cx, cy, R } = S;
    x.lineCap = "round"; x.lineJoin = "round";
    for (let k = 0; k < 11; k++) {
      let px, py, tries = 0;
      do { px = r() * W; py = r() * H; tries++; } while (Math.hypot(px - cx, py - cy) < R * 1.25 && tries < 20);
      const n = 4 + Math.floor(r() * 4), pts = [[px, py]];
      let a = r() * TAU;
      for (let i = 1; i < n; i++) { a += (r() - 0.5) * 1.9; const d = 40 + r() * 70; pts.push([pts[i - 1][0] + Math.cos(a) * d, pts[i - 1][1] + Math.sin(a) * d]); }
      x.beginPath(); x.moveTo(pts[0][0], pts[0][1]); for (const p of pts.slice(1)) x.lineTo(p[0], p[1]);
      if (n > 5 && r() < 0.5) x.lineTo(pts[2][0], pts[2][1]);
      x.strokeStyle = "rgba(232,204,140,.85)"; x.lineWidth = 1; x.stroke();
      for (const p of pts) { x.beginPath(); star4(x, p[0], p[1], 4.5 + r() * 2.5); x.fillStyle = "rgba(255,248,230,1)"; x.fill(); x.beginPath(); x.arc(p[0], p[1], 1.6, 0, TAU); x.fill(); }
    }
    return c;
  }


  /* ------------------------------------------------------------------ the five composite scenes */
  const CHEAD = `precision highp float;
    uniform sampler2D uDay, uNight; uniform vec2 uRes, uCv, uO; uniform float uDpr, uP, uT, uRmax;
    const float PI = 3.14159265, TAU = 6.2831853;
    const vec3 GOLD = vec3(.85, .70, .37), PALE = vec3(1., .95, .84);
    vec2 px() { return vec2(gl_FragCoord.x, uCv.y - gl_FragCoord.y) / uDpr; }
    vec2 tuv(vec2 P) { return clamp(vec2(P.x * uDpr / uCv.x, 1. - P.y * uDpr / uCv.y), vec2(0.), vec2(1.)); }
    vec3 D(vec2 P) { return texture2D(uDay, tuv(P)).rgb; }
    vec3 N(vec2 P) { return texture2D(uNight, tuv(P)).rgb; }
    float h21(vec2 p) { p = fract(p * vec2(123.34, 456.21)); p += dot(p, p + 45.32); return fract(p.x * p.y); }
    float vnoise(vec2 p) { vec2 i = floor(p), f = fract(p); f = f * f * (3. - 2. * f);
      return mix(mix(h21(i), h21(i + vec2(1., 0.)), f.x), mix(h21(i + vec2(0., 1.)), h21(i + vec2(1., 1.)), f.x), f.y); }
    float fbm(vec2 p) { float s = 0., a = .5; for (int i = 0; i < 4; i++) { s += a * vnoise(p); p = p * 2.03 + vec2(17.1, 9.2); a *= .5; } return s; }
  `;

  /* I · CAMPANA — the bell. Night is a disc struck out from the switch. */
  const FS_CAMPANA = CHEAD + `
    void main() {
      vec2 P = px(), d = P - uO; float r = length(d); vec2 n = d / max(r, 1.);
      float env = sin(PI * uP), rf = uP * uRmax * 1.02, x = r - rf, x2 = r - rf * .8;
      float amp = 15. * env;
      float disp = amp * sin(x / 9.) * exp(-x * x / 1300.) + amp * .45 * sin(x2 / 7.) * exp(-x2 * x2 / 600.);
      vec2 Q = P - n * disp;
      float m = clamp(.5 - x / 1.4, 0., 1.);
      vec3 col = mix(D(Q), N(Q), m);
      float live = smoothstep(0., .04, uP) * (1. - smoothstep(.95, 1., uP));
      float rim = (exp(-x * x / 18.) + .35 * exp(-x * x / 500.)) * live;
      col += mix(PALE, GOLD, smoothstep(-8., 8., x)) * rim * .85;
      col += PALE * exp(-x2 * x2 / 8.) * .32 * env;
      float x3 = r - rf * .62; col += GOLD * exp(-x3 * x3 / 6.) * .18 * env;
      col += PALE * exp(-r * r / 3200.) * (1. - smoothstep(0., .3, uP)) * smoothstep(0., .02, uP) * .7;
      gl_FragColor = vec4(col, 1.);
    }`;

  /* II · VITRUM — leaded glass. Voronoi panes, each turning over on its own axis. */
  const FS_VITRUM = CHEAD + `
    uniform sampler2D uSites; uniform vec2 uGrid; uniform float uCS, uW;
    vec4 sd(vec2 c) { return texture2D(uSites, (c + .5) / uGrid); }
    vec2 spos(vec2 c, vec4 s) { return (c + .15 + .7 * s.xy) * uCS; }
    void near(vec2 P, out vec2 bc, out vec2 bp) {
      vec2 c0 = floor(P / uCS); float bd = 1e12; bc = c0; bp = P;
      for (int j = -1; j <= 1; j++) for (int i = -1; i <= 1; i++) {
        vec2 c = c0 + vec2(float(i), float(j));
        if (c.x < 0. || c.y < 0. || c.x >= uGrid.x || c.y >= uGrid.y) continue;
        vec2 p = spos(c, sd(c)); vec2 q = P - p; float dd = dot(q, q);
        if (dd < bd) { bd = dd; bc = c; bp = p; }
      }
    }
    float edge(vec2 P, vec2 bc, vec2 bp) {
      float e = 1e9;
      for (int j = -1; j <= 1; j++) for (int i = -1; i <= 1; i++) {
        if (i == 0 && j == 0) continue;
        vec2 c = bc + vec2(float(i), float(j));
        if (c.x < 0. || c.y < 0. || c.x >= uGrid.x || c.y >= uGrid.y) continue;
        vec2 p = spos(c, sd(c)); e = min(e, dot((bp + p) * .5 - P, normalize(p - bp)));
      }
      return e;
    }
    void main() {
      vec2 P = px(), bc, bp; near(P, bc, bp); vec4 s = sd(bc);
      float Tc = clamp(length(bp - uO) / uRmax, 0., 1.) * .74 + s.z * .26;
      float q = clamp((uP - Tc * (1. - uW)) / uW, 0., 1.);
      vec2 u = normalize(bp - uO + vec2(.01)), v = vec2(-u.y, u.x), d = P - bp;
      float a = dot(d, u), b = dot(d, v), cs = cos(PI * q), as = max(abs(cs), .002);
      vec2 src = bp + v * b + u * (a / as);
      float inside = 1.;
      if (q > 0. && q < 1.) { vec2 c2, p2; near(src, c2, p2); inside = (c2 == bc) ? 1. : 0.; }
      float act = sin(PI * q);
      vec3 jewel = s.w < .25 ? vec3(.16, .30, .80) : s.w < .5 ? vec3(.64, .10, .20) : s.w < .75 ? vec3(.86, .66, .26) : vec3(.10, .46, .38);
      vec3 face = q < .5 ? D(src) : N(src);
      face = mix(face, face * .55 + jewel * .5, act * .42);
      face *= .6 + .4 * as;
      face += PALE * exp(-pow(a / as / (uCS * .45) - (q * 2. - 1.) * 1.3, 2.) * 6.) * act * .38;
      vec3 lead = vec3(.075, .065, .07);
      vec3 col = inside > .5 ? face : lead + jewel * .12 * act;
      float e = edge(P, bc, bp);
      float la = sin(PI * clamp((uP - Tc * (1. - uW) + .12) / (uW + .24), 0., 1.));
      float ln = 1. - smoothstep(.6, 1.9, e);
      col = mix(col, lead, ln * la * .85);
      col += GOLD * (1. - smoothstep(0., 1.1, abs(e - 1.6))) * la * .3;
      gl_FragColor = vec4(col, 1.);
    }`;

  /* IV · NAVIS — a nave of lancet windows; night falls through the glass first, then the stone. */
  const FS_NAVIS = CHEAD + `
    uniform float uCols, uCW, uYA, uArchH, uHW, uYO, uRO;
    void main() {
      vec2 P = px();
      float ci = clamp(floor(P.x / uCW), 0., uCols - 1.), xc = (ci + .5) * uCW;
      float hw = uHW * uCW * .5, ax = abs(P.x - xc), oc = abs(xc - uRes.x * .5) / (uRes.x * .5);
      float t = clamp(ax / hw, 0., 1.), ya = uYA + uArchH * (1. - pow(1. - t, .55));
      float inW = (ax < hw && P.y > ya) ? 1. : 0.;
      float dB = min(hw - ax, (P.y - ya) * .55);
      float yn = clamp((P.y - uYA) / (uRes.y - uYA), 0., 1.);
      float Tw = oc * .32 + yn * .46 + (vnoise(vec2(P.x * .03, uT * .6)) - .5) * .02;
      float Ts = abs(P.x - uRes.x * .5) / (uRes.x * .5) * .32 + .5 + clamp(P.y / uRes.y, 0., 1.) * .12;
      float Tz = mix(Ts, Tw, inW);
      float m = clamp((uP - Tz) / .02 + .5, 0., 1.);
      vec3 col = mix(D(P), N(P), m);
      float env = sin(PI * uP);
      float lo = 1. - smoothstep(.5, 1.6, abs(dB - 2.5));
      float ring = 1. - smoothstep(.5, 1.5, abs(length(P - vec2(xc, uYO)) - uRO));
      float mull = (P.y > uYO + uRO) ? 1. - smoothstep(.5, 1.5, abs(P.x - xc)) : 0.;
      float tr = max(lo, max(ring, mull) * inW);
      col = mix(col, mix(GOLD * .95, PALE, m), tr * env * .8);
      col += mix(GOLD, PALE, .5) * exp(-pow((uP - Tw) / .0045, 2.)) * .75 * inW;
      col += GOLD * exp(-pow((uP - Ts) / .015, 2.)) * .22 * (1. - inW);
      col += vec3(.22, .32, .72) * .12 * m * env * inW;
      float bx = P.x - (P.y - uYA) * .34, bcx = (floor(bx / uCW) + .5) * uCW, bd = (bx - bcx) / hw;
      col += vec3(1., .96, .86) * exp(-bd * bd * 9.) * smoothstep(uYA, uRes.y * .95, P.y) * (1. - m) * env * .09;
      gl_FragColor = vec4(col, 1.);
    }`;

  /* V · INCENSUM — night rises as smoke from the floor. */
  const FS_INCENSUM = CHEAD + `
    uniform sampler2D uMap;
    void main() {
      vec2 P = px();
      float Tz = texture2D(uMap, P / uRes).r + (fbm(P / 70. + vec2(0., uT * .35)) - .5) * .075;
      float x = uP - Tz, m = clamp(x / .035 + .5, 0., 1.), band = exp(-x * x / .0018);
      vec2 Q = P + vec2(sin(P.y / 13. + uT * 5.) * 2.4, sin(P.x / 17. + uT * 4.) * 1.3) * band;
      vec3 col = mix(D(Q), N(Q), m);
      col = mix(col, col * .7 + vec3(.93, .90, .86) * .3, band * .5 * (1. - m * .5));
      col += vec3(1., .9, .68) * pow(band, 3.) * .2;
      vec2 g = floor(P / 24.); float hh = h21(g);
      if (hh > .9) {
        vec2 c = (g + .2 + .6 * vec2(h21(g + 3.1), h21(g + 7.7))) * 24.; vec2 dd = P - c;
        col += vec3(1., .82, .5) * exp(-dot(dd, dd) / 3.) * band * (.5 + .5 * sin(uT * 7. + hh * 40.)) * 1.3;
      }
      gl_FragColor = vec4(col, 1.);
    }`;

  /* VI · ECLIPSIS — the moon crosses the sun on the dial, and the shadow runs outward. */
  const FS_ECLIPSIS = CHEAD + `
    uniform vec2 uC, uM0; uniform float uRs;
    void main() {
      vec2 P = px(), dC = P - uC; float r = length(dC), p = uP;
      float x = p - (.47 + .4 * r / uRmax), m = clamp(x / .03 + .5, 0., 1.);
      float mv = smoothstep(.05, .46, p); vec2 mp = mix(uM0, uC, mv);
      float cov = 1. - clamp(length(mp - uC) / (2. * uRs), 0., 1.);
      vec3 day = D(P) * (1. - .5 * cov * cov); day = mix(day, day * vec3(.78, .84, 1.), cov * .45);
      vec3 col = mix(day, N(P), m);
      col += vec3(.8, .86, 1.) * exp(-x * x / .0003) * .22;
      float sunV = smoothstep(0., .1, p) * (1. - smoothstep(.47, .5, p));
      /* the dark disc is part of the whole picture (user, 2026-11-15): it is not faded in or out. Coming in, threads of
         shadow are drawn in from the far edges of the day, curling inward, and the disc condenses out of them as it
         travels; after totality it breaks up from within, and its dark runs back out in the same threads into the night */
      vec2 pD = P - mp; float dm = length(pD), lr = log(max(dm, 1.) / uRs);
      vec2 sd = pD / max(dm, 1.); float cw = cos(lr * .9), sw = sin(lr * .9); sd = vec2(cw * sd.x - sw * sd.y, sw * sd.x + cw * sd.y);
      float g = smoothstep(0., .34, p), Rf = mix(uRmax * .95, uRs * .85, g * g * (3. - 2. * g));
      float nIn = fbm(sd * 2.6 + vec2((lr + g * 2.6) * 1.8, (lr + g * 2.6) * 1.1));
      float bandIn = exp(-max(dm - Rf, 0.) / (Rf * .55 + 1.)) * smoothstep(Rf * .6, Rf * 1.02, dm);
      float tIn = smoothstep(.5, .74, nIn) * bandIn * smoothstep(0., .06, p) * (1. - smoothstep(.3, .42, p));
      float out_ = smoothstep(.55, 1., p), Ro = mix(uRs * .9, uRs * 6., out_);
      float nOut = fbm(sd * 2.6 + vec2((lr - out_ * 2.6) * 1.8 + 5.3, (lr - out_ * 2.6) * 1.1 + 2.1));
      float bandOut = (1. - smoothstep(Ro * .55, Ro * 1.02, dm)) * smoothstep(uRs * .85, uRs * 1.15, dm);
      float tOut = smoothstep(.48, .72, nOut) * bandOut * sin(3.14159 * clamp(out_ * 1.15, 0., 1.));
      vec3 shade = vec3(.03, .035, .06);
      col = mix(col, shade, tIn * .78 * (1. - m));
      col = mix(col, mix(shade, N(P) * .55, m), tOut * .7);
      float fill = smoothstep(.1, .33, p), nd = fbm(pD / uRs * 2.2 + 3.1), nd2 = fbm(pD / uRs * 2.8 + 7.7);
      float body = smoothstep(nd - .07, nd + .07, fill * 1.3 - .15) * smoothstep(nd2 - .07, nd2 + .07, 1.12 - out_ * 1.3);
      float moonM = (1. - smoothstep(uRs - 1.5, uRs + 1.5, dm)) * body;
      vec3 sunC = vec3(1., .95, .8);
      col = mix(col, sunC, (1. - smoothstep(uRs - 1., uRs + 1., r)) * sunV);
      col += sunC * exp(-max(r - uRs, 0.) / (uRs * .9)) * .45 * sunV * (1. - cov);
      float tot = smoothstep(.4, .47, p) * (1. - smoothstep(.58, .95, p));
      float an = atan(dC.y, dC.x); vec2 dir = vec2(cos(an), sin(an));
      float streak = .5 + .5 * fbm(dir * 6. + vec2(r / (uRs * 5.), uT * .03));
      float cor = exp(-max(r - uRs, 0.) / (uRs * .55)) * streak + exp(-max(r - uRs, 0.) / (uRs * 2.2)) * .25;
      col += vec3(.92, .94, 1.) * cor * tot * step(uRs - 1., r);
      col = mix(col, vec3(.035, .04, .07) + vec3(.05, .06, .1) * (1. - dm / uRs), moonM);
      vec2 bead = uC + normalize(uC - uM0) * uRs * .98, db = P - bead; float bd = length(db);
      float fl = exp(-pow((p - .458) / .014, 2.));
      float ring = exp(-bd * bd / 32.) * 1.6 + exp(-bd / 18.) * .5
        + (exp(-abs(db.x) / 1.5) * exp(-abs(db.y) / (uRs * .9)) + exp(-abs(db.y) / 1.5) * exp(-abs(db.x) / (uRs * .9))) * .6;
      col += vec3(1., .97, .9) * ring * fl;
      gl_FragColor = vec4(col, 1.);
    }`;

  const VS = `attribute vec2 aC; uniform vec2 uRes, uCen, uSize; uniform float uRot;
    void main() { vec2 l = (aC - .5) * uSize; float c = cos(uRot), s = sin(uRot);
      vec2 p = uCen + vec2(c * l.x - s * l.y, s * l.x + c * l.y); vec2 q = p / uRes * 2. - 1.; gl_Position = vec4(q.x, -q.y, 0., 1.); }`;
  const COMMON = `precision highp float;
    uniform vec2 uRes, uPiv; uniform float uDpr, uTh, uR;
    const float TAU = 6.2831853, PI = 3.14159265;
    vec2 px() { return vec2(gl_FragCoord.x, uRes.y * uDpr - gl_FragCoord.y) / uDpr; }
    float ang(vec2 P) { vec2 d = P - uPiv; return mod(atan(d.y, d.x) + PI * .5, TAU); }
    /* how much of this pixel the night wedge covers, anti-aliased on both edges */
    float wedge(vec2 P) {
      if (uTh <= 0.0) return 0.; if (uTh >= TAU - 1e-4) return 1.;
      float r = max(length(P - uPiv), 1.), a = ang(P);
      return clamp((uTh - a) * r + .5, 0., 1.) * clamp(a * r + .5, 0., 1.);
    }`;
  /* sprite quad: samples the day picture and the night picture and cuts between them */
  const FS_Q = COMMON + `
    uniform sampler2D uA, uB; uniform float uSplit, uRot, uOp; uniform vec2 uCen, uSize; uniform vec4 uRing;
    vec2 disp(vec2 P) {
      if (uRing.y <= 0.) return vec2(0.);
      vec2 d = P - uPiv; float r = length(d); float x = (r - uRing.x) / uRing.z;
      return d / max(r, 1.) * uRing.y * x * exp(-x * x);
    }
    void main() {
      vec2 P = px(), Q = P - disp(P), l = Q - uCen; float c = cos(uRot), s = sin(uRot);
      vec2 uv = vec2(c * l.x + s * l.y, -s * l.x + c * l.y) / uSize + .5;
      if (uv.x < 0. || uv.y < 0. || uv.x > 1. || uv.y > 1.) discard;
      vec4 col = texture2D(uA, uv);
      if (uSplit > .5) col = mix(col, texture2D(uB, uv), wedge(P));
      gl_FragColor = col * uOp;
    }`;
  /* sky effects pass, behind gears, dial and panels */
  const FS_SKY = COMMON + `
    uniform sampler2D uCon; uniform float uLvl, uEnv, uF, uRoseR, uRoseRot, uRoseOn, uConOn, uOrbOn;
    uniform vec4 uMet[14]; uniform vec2 uMetDir;
    float lineAA(float d) { return 1. - smoothstep(.45, 1.5, d); }
    void main() {
      vec2 P = px(); vec2 d = P - uPiv; float r = length(d), a = ang(P), w = wedge(P);
      float behind = max(uTh - a, 0.);
      vec3 col = vec3(0.); float al = 0.;
      vec3 gold = vec3(.85, .70, .37), pale = vec3(1., .93, .78);
      /* STELLAE: constellations, drawn in right behind the hand, then settling */
      if (uConOn > 0.) {
        vec4 cs = texture2D(uCon, P / uRes);
        float glow = .18 + .9 * exp(-behind * 2.2);
        float k = cs.a * w * glow * uConOn;
        col += pale * k; al += k * .35;
      }
      /* ROSA: a rose window of tracery and glass */
      if (uRoseOn > 0. && r < uRoseR * 1.04) {
        float rn = r / uRoseR, sec = TAU / 12.;
        float ra = atan(d.y, d.x) - uRoseRot;
        float aa = mod(ra + sec * .5, sec) - sec * .5, idx = floor((ra + sec * .5) / sec);
        vec2 p = rn * vec2(cos(aa), sin(aa));
        float dFoil = abs(length(p - vec2(.70, 0.)) - .2);
        float dSm = abs(length(p - vec2(.40, 0.)) - .085);
        float dRing = min(min(abs(rn - 1.), abs(rn - .955)), min(abs(rn - .49), abs(rn - .27)));
        float dSp = (rn > .27 && rn < .955) ? rn * abs(sin(abs(aa) - sec * .5)) : 9.;
        float dl = min(min(dFoil, dSm), min(dRing, dSp)) * uRoseR;
        float ln = (1. - smoothstep(.3, 1.1, dl)) * (rn < 1.01 ? 1. : 0.);
        float inF = 1. - smoothstep(.185, .2, length(p - vec2(.70, 0.)));
        float inS = 1. - smoothstep(.075, .085, length(p - vec2(.40, 0.)));
        float inC = 1. - smoothstep(.255, .27, rn);
        vec3 glass = mod(idx, 2.) < .5 ? vec3(.10, .22, .62) : vec3(.58, .08, .16);
        float lightG = .02 + .13 * w;
        vec3 gcol = glass * (inF * lightG) + vec3(.95, .74, .30) * (inS * lightG) + vec3(.12, .20, .55) * (inC * lightG * .8);
        float ga = (inF + inS + inC * .8) * lightG;
        float lk = ln * (.45 + .45 * w);
        col += (gcol + gold * lk) * uRoseOn; al += (ga + lk) * uRoseOn;
      }
      /* METEORA: shooting stars, only inside the night */
      if (uLvl >= 5. && w > 0.) {
        for (int i = 0; i < 14; i++) {
          vec4 m = uMet[i]; if (m.w <= 0.) continue;
          vec2 v = P - m.xy; float along = -dot(v, uMetDir), perp = abs(v.x * uMetDir.y - v.y * uMetDir.x);
          if (along < -3. || along > m.z) continue;
          float t = clamp(1. - along / m.z, 0., 1.);
          float k = (t * t * (1. - smoothstep(.5, 1.6 + 1.8 * t, perp)) + exp(-dot(v, v) / 14.) * 1.5) * m.w * w;
          col += pale * k; al += k * .6;
        }
      }
      /* ORBIS: orbits traced by the hand, planets racing it */
      if (uOrbOn > 0.) {
        for (int i = 0; i < 5; i++) {
          float fi = float(i), Rk = uR * (1.38 + fi * .55);
          float ring = lineAA(abs(r - Rk)) * w * (.22 + .9 * exp(-behind * 1.8));
          float pa = fi * 1.7 + uF * TAU * (1.6 - fi * .22) - PI * .5;
          vec2 pp = uPiv + Rk * vec2(cos(pa), sin(pa));
          float dd = length(P - pp), bead = (1. - smoothstep(2.5, 4., dd)) + exp(-dd * dd / 90.) * .6;
          float k = (ring * .7 + bead) * uOrbOn;
          col += mix(gold, pale, bead) * k; al += k * .7;
        }
      }
      gl_FragColor = vec4(col, clamp(al, 0., 1.));
    }`;
  /* overlay above the interface: the hand's ray, its motion trail, and the bell ring */
  const FS_FX = COMMON + `
    uniform float uOn, uTrail, uTrailA, uDir, uTravel; uniform vec3 uRing;
    void main() {
      vec2 P = px(); vec2 d = P - uPiv; float r = length(d);
      vec3 gold = vec3(.85, .70, .37), pale = vec3(1., .94, .80);
      float a = 0.; vec3 col = vec3(0.);
      if (uOn > 0.) {
        float t = uTh - PI * .5; vec2 u = vec2(cos(t), sin(t));
        float along = dot(d, u), perp = abs(d.x * u.y - d.y * u.x);
        float m = smoothstep(uR * 1.06, uR * 1.14, along);
        float core = (1. - smoothstep(.35, 1.25, perp)) * m;
        float halo = exp(-perp / 7.) * .28 * m;
        float behind = mod((uTh - ang(P)) * uDir, TAU);
        float trail = behind <= uTravel ? exp(-behind / max(uTrail, 1e-3)) * uTrailA * smoothstep(uR * 1.0, uR * 1.4, r) : 0.;
        float k = (core + halo + trail) * uOn;
        col += gold * k; a += k;
      }
      if (uRing.y > 0.) {
        float x = (r - uRing.x) / uRing.z, x2 = (r - uRing.x * .82) / (uRing.z * .6);
        float k = (exp(-x * x) + .45 * exp(-x2 * x2)) * uRing.y;
        col += mix(gold, pale, .5) * k; a += k;
      }
      vec3 c = col / max(a, 1e-4); a = clamp(a, 0., 1.); gl_FragColor = vec4(c * a, a);
    }`;

  const VS_P = `attribute vec4 aP; uniform vec2 uRes; uniform float uDpr; varying float vA;
    void main() { vec2 q = aP.xy / uRes * 2. - 1.; gl_Position = vec4(q.x, -q.y, 0., 1.); gl_PointSize = aP.z * uDpr; vA = aP.w; }`;
  const FS_P = `precision mediump float; varying float vA;
    void main() { vec2 c = gl_PointCoord - .5; float q = length(c); float k = ((1. - smoothstep(.08, .18, q)) + .35 * (1. - smoothstep(.1, .5, q))) * vA; gl_FragColor = vec4(vec3(.93, .80, .50) * k, k); }`;


  function program(g, vs, fs) {
    const sh = (type, src) => { const s = g.createShader(type); g.shaderSource(s, src); g.compileShader(s); if (!g.getShaderParameter(s, g.COMPILE_STATUS)) throw new Error(g.getShaderInfoLog(s)); return s; };
    const p = g.createProgram(); g.attachShader(p, sh(g.VERTEX_SHADER, vs)); g.attachShader(p, sh(g.FRAGMENT_SHADER, fs)); g.linkProgram(p);
    if (!g.getProgramParameter(p, g.LINK_STATUS)) throw new Error(g.getProgramInfoLog(p));
    const loc = {}; p.u = (n) => (n in loc ? loc[n] : (loc[n] = g.getUniformLocation(p, n)));
    p.aC = g.getAttribLocation(p, "aC");
    p.g = g; return p;
  }
  function quad(g) { const b = g.createBuffer(); g.bindBuffer(g.ARRAY_BUFFER, b); g.bufferData(g.ARRAY_BUFFER, new Float32Array([0, 0, 1, 0, 0, 1, 1, 1]), g.STATIC_DRAW); return b; }
  function texParams(filter) { for (const [k, v] of [[gl.TEXTURE_MIN_FILTER, filter], [gl.TEXTURE_MAG_FILTER, filter], [gl.TEXTURE_WRAP_S, gl.CLAMP_TO_EDGE], [gl.TEXTURE_WRAP_T, gl.CLAMP_TO_EDGE]]) gl.texParameteri(gl.TEXTURE_2D, k, v); }
  function texture(c) {
    const t = gl.createTexture(); gl.bindTexture(gl.TEXTURE_2D, t);
    gl.pixelStorei(gl.UNPACK_PREMULTIPLY_ALPHA_WEBGL, true);
    gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, gl.RGBA, gl.UNSIGNED_BYTE, c);
    texParams(gl.LINEAR); t.w = c.w; t.h = c.h; return t;
  }
  function dataTex(w, h, fmt, bytes, filter) {
    const t = gl.createTexture(); gl.bindTexture(gl.TEXTURE_2D, t);
    gl.pixelStorei(gl.UNPACK_PREMULTIPLY_ALPHA_WEBGL, false); gl.pixelStorei(gl.UNPACK_ALIGNMENT, 1);
    gl.texImage2D(gl.TEXTURE_2D, 0, fmt, w, h, 0, fmt, gl.UNSIGNED_BYTE, bytes);
    texParams(filter); return t;
  }
  function fbo(w, h) {
    const t = gl.createTexture(); gl.bindTexture(gl.TEXTURE_2D, t);
    gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, w, h, 0, gl.RGBA, gl.UNSIGNED_BYTE, null); texParams(gl.LINEAR);
    const fb = gl.createFramebuffer(); gl.bindFramebuffer(gl.FRAMEBUFFER, fb);
    gl.framebufferTexture2D(gl.FRAMEBUFFER, gl.COLOR_ATTACHMENT0, gl.TEXTURE_2D, t, 0);
    gl.bindFramebuffer(gl.FRAMEBUFFER, null);
    return { fb, t };
  }

  /* ------------------------------------------------------------------ sizes and render scale */
  function sizeBase() {
    const w = Math.max(1, Math.round(W * RS)), h = Math.max(1, Math.round(H * RS));
    if (cvB.width !== w) cvB.width = w;
    if (cvB.height !== h) cvB.height = h;
    dirty = true;
  }
  function sizeCanvases() {
    sizeBase();
    if (!fxReady) return;
    if (F.scene === 3) {
      cvF.width = Math.max(1, Math.round(W * RSF));
      cvF.height = Math.max(1, Math.round(H * RSF));
      fxDirty = true;
      return;
    }
    platesDirty = true;
    for (const b of FB) { gl.deleteFramebuffer(b.fb); gl.deleteTexture(b.t); }
    FB = [fbo(cvB.width, cvB.height), fbo(cvB.width, cvB.height)];
    dirty = fxDirty = true;
  }
  function initMetrics() {
    W = innerWidth; H = innerHeight; DPR = window.devicePixelRatio || 1;
    RSMAX = Math.min(2, DPR, Math.sqrt(2600000 / (W * H)));
    if (!RS || RS > RSMAX || !initMetrics.done) RS = Math.min(RSMAX, 1.5, Math.sqrt(1750000 / (W * H)));
    RSF = Math.min(RS, 1.25);
    TD = Math.min(RSMAX, maxTex / Math.max(W, H));
    const r = rng(41), R = Math.min(W * 0.23, H * 0.37);
    S = { W, H, R, cx: Math.round(W * 0.8), cy: Math.round(H * 0.43) };
    S.stars = Array.from({ length: 200 }, () => ({ x: r() * W, y: r() * H, z: r() < 0.07 ? 1.8 : 0.5 + r() * 0.9, ph: r() * 6.28 }));
    const g = Math.min(W, H);
    S.gears = [
      { x: W * 0.985, y: H * 1.02, r: g * 0.2, n: 30, dir: 1 },
      { x: W * 0.985 - g * 0.2 * 1.5, y: H * 1.02 - g * 0.035, r: g * 0.1, n: 15, dir: -1 },
      { x: W * 0.53, y: -g * 0.03, r: g * 0.13, n: 20, dir: 1 },
      { x: W * 0.53 + g * 0.13 * 1.78, y: -g * 0.01, r: g * 0.09, n: 14, dir: -1 },
    ];
    initMetrics.done = true;
  }
  function buildActivePlate(nt) {
    const key = nt ? "nightPlate" : "dayPlate";
    if (T[key]) { gl.deleteTexture(T[key]); T[key] = null; }
    T[key] = texture(plate(nt));
  }
  function initBase(nt) {
    initMetrics();
    sizeBase();
    buildActivePlate(nt);
    dirty = true;
  }
  function init() {
    initMetrics();
    sizeCanvases();
    /* the intro line stops short of the dial instead of running under it (user, 2026-11-15) */
    { const le = document.querySelector(".lede");
      if (le) { le.style.maxWidth = ""; if (W > 800) { const rc = le.getBoundingClientRect(), edge = S.cx - S.R * 1.34 - 24;
        if (rc.right > edge) le.style.maxWidth = Math.max(260, Math.round(edge - rc.left)) + "px"; } } }
    UI.measure();
    build();
    sceneData();
    init.done = true;
    dirty = fxDirty = true;
  }
  function freeTextures() { for (const k in T) { const v = T[k]; [v].flat(3).forEach((t) => t && t instanceof WebGLTexture && gl.deleteTexture(t)); } T = {}; }

  function build() {
    freeTextures();
    const { R, cx, cy } = S;
    T.dayPlate = texture(plate(false)); T.nightPlate = texture(plate(true));
    if (F.scene === 3) T.con = texture(constellations());
    { const [c] = mk(1, 1); T.empty = texture(c); }
    if (SHOW_CLOCK) {
    T.gears = S.gears.map((gg) => { const sz = 2 * (gg.r * 1.14 + 2); const mkG = (nt) => { const [c, x] = mk(sz, sz); gear(x, sz / 2, sz / 2, gg.r, gg.n, nt ? GOLD : hex("#b89a62"), nt ? 0.55 : 0.28); return texture(c); }; return [mkG(false), mkG(true)]; });
    { const [c, x] = mk(R * 0.3, R * 1.25); x.strokeStyle = css(GOLD, 0.85); x.lineWidth = 2; x.beginPath(); x.moveTo(R * 0.15, 0); x.lineTo(R * 0.15, R * 0.95); x.stroke(); x.beginPath(); x.arc(R * 0.15, R * 1.04, R * 0.09, 0, TAU); x.fillStyle = css(GOLD, 0.9); x.fill(); T.pend = texture(c); }
    { const sz = R * 2.3, [c, x] = mk(sz, sz); x.translate(sz / 2, sz / 2);
      x.beginPath(); x.arc(0, 0, R * 1.08, 0, TAU); x.fillStyle = "#1f1a1c"; x.fill();
      x.lineWidth = R * 0.025; x.strokeStyle = css(GOLD_D); x.stroke();
      x.beginPath(); x.arc(0, 0, R * 0.93, 0, TAU); x.fillStyle = "#0e0f18"; x.fill();
      x.fillStyle = css(GOLD); x.font = `600 ${R * 0.085}px ${SERIF}`; x.textAlign = "center"; x.textBaseline = "middle";
      for (let i = 0; i < 12; i++) { x.save(); x.rotate((i / 12) * TAU); x.fillText(ROMAN[i], 0, -R * 0.84); x.restore(); }
      x.beginPath(); x.arc(0, 0, R * 0.93, 0, TAU); x.lineWidth = R * 0.018; x.strokeStyle = css(GOLD); x.stroke();
      T.dial = texture(c); }
    { const sz = R * 2.2, [c, x] = mk(sz, sz); x.translate(sz / 2, sz / 2);
      x.fillStyle = css(GOLD); x.font = `600 ${R * 0.075}px ${SERIF}`; x.textAlign = "center"; x.textBaseline = "middle";
      for (let i = 0; i < 24; i++) { x.save(); x.rotate((i / 24) * TAU); x.fillText(String(((i + 12) % 24) + 1), 0, -R * 1.0); x.restore(); }
      T.ring24 = texture(c); }
    for (const lit of [0, 1]) {
      const zr = R * 0.6, zw = R * 0.09, sz = 2 * (zr + zw), [c, x] = mk(sz, sz); x.translate(sz / 2, sz / 2);
      if (!lit) { x.beginPath(); x.arc(0, 0, zr + zw / 2, 0, TAU); x.moveTo(zr - zw / 2, 0); x.arc(0, 0, zr - zw / 2, 0, TAU); x.fillStyle = "rgba(20,16,10,.55)"; x.fill("evenodd"); }
      else { x.beginPath(); x.arc(0, 0, zr + zw / 2, 0, TAU); x.moveTo(zr - zw / 2, 0); x.arc(0, 0, zr - zw / 2, 0, TAU); x.fillStyle = "rgba(255,214,140,.22)"; x.fill("evenodd"); }
      x.lineWidth = R * 0.01; x.strokeStyle = lit ? "rgb(255,232,170)" : css(GOLD);
      if (lit) { x.shadowColor = "rgba(255,210,120,.9)"; x.shadowBlur = R * 0.04; }
      x.beginPath(); x.arc(0, 0, zr + zw / 2, 0, TAU); x.moveTo(zr - zw / 2, 0); x.arc(0, 0, zr - zw / 2, 0, TAU);
      for (let i = 0; i < 12; i++) { const an = (i / 12) * TAU; x.moveTo(Math.cos(an) * (zr - zw / 2), Math.sin(an) * (zr - zw / 2)); x.lineTo(Math.cos(an) * (zr + zw / 2), Math.sin(an) * (zr + zw / 2)); }
      x.stroke(); x.fillStyle = lit ? "rgb(255,240,200)" : css(GOLD);
      for (let i = 0; i < 12; i++) { const an = ((i + 0.5) / 12) * TAU; x.beginPath(); star4(x, Math.cos(an) * zr, Math.sin(an) * zr, zw * (lit ? 0.4 : 0.32)); x.fill();
        for (let k = 1; k < 4; k++) { const bb = an + (k - 2) * 0.12; x.fillRect(Math.cos(bb) * (zr + zw * 0.28) - 1, Math.sin(bb) * (zr + zw * 0.28) - 1, 2, 2); } }
      T[lit ? "zodL" : "zod"] = texture(c);
    }
    for (const lit of [0, 1]) { const sz = R * 2.6, [c, x] = mk(sz, sz); x.translate(sz / 2, sz / 2);
      x.font = `600 ${R * 0.07}px ${SERIF}`; x.textAlign = "center"; x.textBaseline = "middle";
      x.fillStyle = lit ? "rgb(226,196,128)" : "rgba(156,122,68,.6)";
      const N = MOTTO.length;
      for (let i = 0; i < N; i++) { x.save(); x.rotate((i / N) * TAU); x.fillText(MOTTO[i], 0, -R * 1.2); x.restore(); }
      T[lit ? "mottoL" : "mottoU"] = texture(c); }
    // the canvas is padded past the disc's rim stroke: drawn edge to edge, the stroke was cut flat at its four extremes (a dent on the round, user 2026-11-15)
    { const dr = R * 0.8, pad = R * 0.03, [c, x] = mk((dr + pad) * 2, (dr + pad) * 2); x.translate(dr + pad, dr + pad);
      x.save(); x.beginPath(); x.arc(0, 0, dr, 0, TAU); x.clip();
      x.fillStyle = "#cfdcec"; x.fillRect(-dr, -dr, dr * 2, dr);
      x.fillStyle = "#0d1330"; x.fillRect(-dr, 0, dr * 2, dr);
      const rr = rng(7); x.fillStyle = "rgba(236,240,255,.85)";
      for (let k = 0; k < 46; k++) { const a = rr() * Math.PI, d = dr * (0.12 + 0.82 * Math.sqrt(rr())), z = rr() < 0.15 ? 2.2 : 1; x.fillRect(Math.cos(a) * d, Math.sin(a) * d, z, z); }
      x.save(); x.translate(0, -dr * 0.5); x.fillStyle = css(GOLD); x.beginPath();
      for (let k = 0; k < 24; k++) { const a = (k / 24) * TAU, q = k % 2 ? R * 0.07 : R * 0.115; x.lineTo(Math.cos(a) * q, Math.sin(a) * q); }
      x.closePath(); x.fill(); x.beginPath(); x.arc(0, 0, R * 0.06, 0, TAU); x.fillStyle = "#f3d58a"; x.fill(); x.restore();
      x.save(); x.translate(0, dr * 0.5); x.rotate(Math.PI); x.beginPath(); x.arc(0, 0, R * 0.09, 0, TAU); x.fillStyle = "#e6e9f2"; x.fill(); x.clip(); x.beginPath(); x.arc(R * 0.05, -R * 0.04, R * 0.08, 0, TAU); x.fillStyle = "#0d1330"; x.fill(); x.restore();
      x.restore();
      x.beginPath(); x.moveTo(-dr, 0); x.lineTo(dr, 0); x.lineWidth = R * 0.012; x.strokeStyle = css(GOLD); x.stroke();
      x.beginPath(); x.arc(0, 0, dr, 0, TAU); x.lineWidth = R * 0.014; x.stroke();
      T.disc = texture(c); }
    { const [c, x] = mk(R * 2.3, R * 0.2); x.translate(R * 1.15, R * 0.1); x.lineWidth = R * 0.02; x.strokeStyle = css(GOLD); x.lineCap = "round";
      x.beginPath(); x.moveTo(-R * 0.16, 0); x.lineTo(R * 0.84, 0); x.stroke();
      x.beginPath(); x.moveTo(R * 0.8, -R * 0.035); x.lineTo(R * 0.95, 0); x.lineTo(R * 0.8, R * 0.035); x.closePath(); x.fillStyle = css(GOLD); x.fill();
      T.hand = texture(c); }
    { const [c, x] = mk(R * 0.12, R * 0.12); x.beginPath(); x.arc(R * 0.06, R * 0.06, R * 0.05, 0, TAU); x.fillStyle = css(GOLD); x.fill(); T.hub = texture(c); }
    /* the music's pieces (2026-11-15): a brass tick for the spectrum ring */
    { const [c, x] = mk(64, 6); const g = x.createLinearGradient(0, 0, 64, 0); g.addColorStop(0, css(GOLD_D, 0.9)); g.addColorStop(1, css(GOLD, 0.95));
      x.fillStyle = g; x.beginPath(); x.roundRect ? x.roundRect(0, 1, 64, 4, 2) : x.rect(0, 1, 64, 4); x.fill(); T.tick = texture(c); }
    }
    buildSurfaces();
  }

  function buildSurfaces() {
    platesDirty = true;
    if (T.sDay) { gl.deleteTexture(T.sDay); gl.deleteTexture(T.sNight); T.sDay = T.sNight = null; }
    const d = surfaces(false), n = surfaces(true);
    if (d) { T.sDay = texture(d); T.sNight = texture(n); T.sDay.ox = d.ox; T.sDay.oy = d.oy; }
  }

  /* ------------------------------------------------------------------ per-size scene data */
  function sceneData() {
    const r = rng(1234);
    /* VITRUM: jittered grid of pane centres; byte-exact copy kept for the interface field */
    if (F.scene === 2 || F.scene === 5) { const CS = Math.round(clamp(Math.min(W, H) / 6, 110, 170)), gx = Math.ceil(W / CS) + 1, gy = Math.ceil(H / CS) + 1;
      const b = new Uint8Array(gx * gy * 4); for (let i = 0; i < b.length; i++) b[i] = Math.floor(r() * 256);
      if (SC.vitTex) gl.deleteTexture(SC.vitTex);
      SC.vit = { CS, gx, gy, b, w: 0.3 }; SC.vitTex = dataTex(gx, gy, gl.RGBA, b, gl.NEAREST); }
    /* NAVIS: the bays of the nave */
    { const cols = Math.round(clamp(W / 200, 5, 12)), CW = W / cols, HW = 0.64, hw = HW * CW * 0.5, YA = H * 0.07, AH = hw * 1.7;
      SC.nav = { cols, CW, HW, YA, AH, YO: YA + AH * 1.0, RO: hw * 0.55 }; }
    /* INCENSUM: the smoke field, rising from the floor, with plumes running ahead */
    if (F.scene === 5) { const gw = Math.ceil(W / 8), gh = Math.ceil(H / 8), m = new Float32Array(gw * gh);
      const hs = (x, y) => { const s = Math.sin(x * 127.1 + y * 311.7) * 43758.5453; return s - Math.floor(s); };
      const vn = (x, y) => { const ix = Math.floor(x), iy = Math.floor(y); let fx = x - ix, fy = y - iy; fx = fx * fx * (3 - 2 * fx); fy = fy * fy * (3 - 2 * fy);
        const a = hs(ix, iy), b2 = hs(ix + 1, iy), c = hs(ix, iy + 1), d = hs(ix + 1, iy + 1); return a + (b2 - a) * fx + (c - a) * fy + (a - b2 - c + d) * fx * fy; };
      const fbm = (x, y) => { let s = 0, a = 0.5; for (let i = 0; i < 4; i++) { s += a * vn(x, y); x = x * 2.03 + 17.1; y = y * 2.03 + 9.2; a *= 0.5; } return s; };
      const plumes = Array.from({ length: 4 }, (_, i) => ({ x: W * (0.12 + 0.25 * i + (r() - 0.5) * 0.12), k: r() * 6, a: 0.16 + r() * 0.1 }));
      let lo = 1e9, hi = -1e9;
      for (let j = 0; j < gh; j++) for (let i = 0; i < gw; i++) {
        const x = ((i + 0.5) / gw) * W, y = ((j + 0.5) / gh) * H, yn = y / H, nx = x / 280, ny = y / 280;
        const q = fbm(nx + 5.2, ny + 1.3), q2 = fbm(nx + 1.7, ny + 9.2);
        let t = 0.56 * (1 - yn) + 0.44 * fbm(nx + 1.8 * q, ny + 1.8 * q2);
        for (const p of plumes) { const px = p.x + Math.sin(yn * 5 + p.k) * W * 0.035, e = (x - px) / (W * 0.055); t -= p.a * Math.exp(-e * e) * (0.35 + 0.65 * yn); }
        m[j * gw + i] = t; lo = Math.min(lo, t); hi = Math.max(hi, t);
      }
      const b = new Uint8Array(gw * gh);
      for (let i = 0; i < m.length; i++) { m[i] = 0.03 + 0.9 * (m[i] - lo) / (hi - lo); b[i] = Math.round(m[i] * 255); m[i] = b[i] / 255; }
      if (SC.incTex) gl.deleteTexture(SC.incTex);
      SC.inc = { gw, gh, m }; SC.incTex = dataTex(gw, gh, gl.LUMINANCE, b, gl.LINEAR); }
  }

  const farthest = (o) => Math.max(Math.hypot(o.x, o.y), Math.hypot(W - o.x, o.y), Math.hypot(o.x, H - o.y), Math.hypot(W - o.x, H - o.y));
  /* each scene's field: the moment (0..1) a point of the screen turns to night. The shaders use
     the same formulas, so a letter turns exactly as the night reaches it. */
  function setupScene(sc) {
    /* Shima: until a track surface is registered, the bell and the glass start from the header toggle */
    const dn = document.getElementById("dn"), dr = dn && dn.getBoundingClientRect();
    const sw = UI.center("track") || (dr && dr.width ? { x: dr.left + dr.width / 2, y: dr.top + dr.height / 2 } : null) || { x: W * 0.25, y: H * 0.55 };
    let field;
    if (sc === 1 || sc === 2) { SC.O = sw; SC.Rmax = farthest(sw); }
    if (sc === 1) field = (x, y) => Math.hypot(x - SC.O.x, y - SC.O.y) / (SC.Rmax * 1.02);
    else if (sc === 2) {
      const { CS, gx, gy, b, w } = SC.vit;
      field = (x, y) => {
        const c0x = Math.floor(x / CS), c0y = Math.floor(y / CS); let bd = 1e12, bi = -1, bx = 0, by = 0;
        for (let j = -1; j <= 1; j++) for (let i = -1; i <= 1; i++) {
          const cx = c0x + i, cy = c0y + j; if (cx < 0 || cy < 0 || cx >= gx || cy >= gy) continue;
          const k = (cy * gx + cx) * 4, px = (cx + 0.15 + 0.7 * b[k] / 255) * CS, py = (cy + 0.15 + 0.7 * b[k + 1] / 255) * CS, dd = (x - px) ** 2 + (y - py) ** 2;
          if (dd < bd) { bd = dd; bi = k; bx = px; by = py; }
        }
        if (bi < 0) return 0.5;
        const Tc = clamp(Math.hypot(bx - SC.O.x, by - SC.O.y) / SC.Rmax) * 0.74 + (b[bi + 2] / 255) * 0.26;
        return Tc * (1 - w) + w * 0.5;
      };
    } else if (sc === 3) {
      field = (x, y) => { let a = Math.atan2(y - S.cy, x - S.cx) - A0; a = ((a % TAU) + TAU) % TAU; return a / TAU; };
    } else if (sc === 4) {
      const { cols, CW, HW, YA, AH } = SC.nav;
      field = (x, y) => {
        const ci = clamp(Math.floor(x / CW), 0, cols - 1), xc = (ci + 0.5) * CW, hw = HW * CW * 0.5, ax = Math.abs(x - xc), oc = Math.abs(xc - W / 2) / (W / 2);
        const t = clamp(ax / hw), ya = YA + AH * (1 - Math.pow(1 - t, 0.55));
        if (ax < hw && y > ya) return oc * 0.32 + clamp((y - YA) / (H - YA)) * 0.46 + 0.01;
        return Math.abs(x - W / 2) / (W / 2) * 0.32 + 0.5 + clamp(y / H) * 0.12 + 0.01;
      };
    } else if (sc === 5) {
      const { gw, gh, m } = SC.inc;
      field = (x, y) => {
        const fx = clamp((x / W) * gw - 0.5, 0, gw - 1), fy = clamp((y / H) * gh - 0.5, 0, gh - 1), ix = Math.floor(fx), iy = Math.floor(fy);
        const ix1 = Math.min(gw - 1, ix + 1), iy1 = Math.min(gh - 1, iy + 1), ax = fx - ix, ay = fy - iy;
        const a = m[iy * gw + ix], b2 = m[iy * gw + ix1], c = m[iy1 * gw + ix], d = m[iy1 * gw + ix1];
        return (a * (1 - ax) + b2 * ax) * (1 - ay) + (c * (1 - ax) + d * ax) * ay;
      };
    } else {
      SC.C = { x: S.cx, y: S.cy }; SC.Rs = S.R * 0.34; SC.Rmax = farthest(SC.C);
      const dir = [-0.857, -0.514]; SC.M0 = { x: S.cx + dir[0] * SC.Rs * 2.6, y: S.cy + dir[1] * SC.Rs * 2.6 };
      field = (x, y) => 0.47 + 0.4 * Math.hypot(x - SC.C.x, y - SC.C.y) / SC.Rmax;
    }
    UI.setLeaf(sc === 3 ? 0.02 : clamp(0.16 / sc, 0.03, 0.14));
    UI.apply(field);
    UI.warp(sc === 3);
  }

  /* ------------------------------------------------------------------ drawing */
  function useProg(p, g) {
    const cv = g === gl ? cvB : cvF;
    g.useProgram(p); g.uniform2f(p.u("uRes"), W, H); g.uniform1f(p.u("uDpr"), cv.width / W);
    g.uniform2f(p.u("uPiv"), S.cx, S.cy); g.uniform1f(p.u("uR"), S.R); g.uniform1f(p.u("uTh"), S.th);
  }
  function attrib(p, g, buf) { g.bindBuffer(g.ARRAY_BUFFER, buf); g.enableVertexAttribArray(p.aC); g.vertexAttribPointer(p.aC, 2, g.FLOAT, false, 0, 0); }
  function sprite(tA, tB, cx, cy, rot, op = 1) {
    const p = PB, ref = tA === T.empty ? tB : tA;
    gl.uniform2f(p.u("uCen"), cx, cy); gl.uniform2f(p.u("uSize"), ref.w, ref.h); gl.uniform1f(p.u("uRot"), rot);
    gl.uniform1f(p.u("uOp"), op); gl.uniform1f(p.u("uSplit"), tB ? 1 : 0);
    gl.activeTexture(gl.TEXTURE0); gl.bindTexture(gl.TEXTURE_2D, tA);
    gl.activeTexture(gl.TEXTURE1); gl.bindTexture(gl.TEXTURE_2D, tB || tA);
    gl.drawArrays(gl.TRIANGLE_STRIP, 0, 4);
  }
  function spriteWH(t, cx, cy, rot, w, h, op) {
    const p = PB; gl.uniform2f(p.u("uCen"), cx, cy); gl.uniform2f(p.u("uSize"), w, h); gl.uniform1f(p.u("uRot"), rot);
    gl.uniform1f(p.u("uOp"), op); gl.uniform1f(p.u("uSplit"), 0);
    gl.activeTexture(gl.TEXTURE0); gl.bindTexture(gl.TEXTURE_2D, t); gl.activeTexture(gl.TEXTURE1); gl.bindTexture(gl.TEXTURE_2D, t);
    gl.drawArrays(gl.TRIANGLE_STRIP, 0, 4);
  }
  function spriteProg(ring) {
    useProg(PB, gl); attrib(PB, gl, quadB);
    gl.uniform1i(PB.u("uA"), 0); gl.uniform1i(PB.u("uB"), 1);
    if (ring) gl.uniform4f(PB.u("uRing"), S.ringR, S.ringAmp, S.ringW, 0); else gl.uniform4f(PB.u("uRing"), 0, 0, 1, 0);
  }
  /* mode 0: the day picture, 1: the night picture, 2: HOROLOGIUM's cut along the hand */
  function drawSprites(v, f, now, mode) {
    const { R, cx, cy } = S, L = (pair) => (mode === 2 ? pair : [pair[mode], null]);
    gl.enable(gl.BLEND); gl.blendFunc(gl.ONE, gl.ONE_MINUS_SRC_ALPHA);
    spriteProg(mode === 2);
    sprite(...L([T.dayPlate, T.nightPlate]), W / 2, H / 2, 0);
    const env = Math.sin(Math.PI * clamp(f)), live = mode === 2 && (F.active || (v > 0 && v < 1)), lvl = F.level;
    if (live) {
      useProg(PS, gl); attrib(PS, gl, quadB);
      gl.uniform2f(PS.u("uCen"), W / 2, H / 2); gl.uniform2f(PS.u("uSize"), W, H); gl.uniform1f(PS.u("uRot"), 0);
      gl.uniform1f(PS.u("uLvl"), lvl); gl.uniform1f(PS.u("uEnv"), env); gl.uniform1f(PS.u("uF"), f);
      gl.uniform1f(PS.u("uConOn"), Math.pow(env, 0.5));
      gl.uniform1f(PS.u("uRoseOn"), lvl >= 4 ? sm(env * 1.6) * 0.95 : 0);
      gl.uniform1f(PS.u("uRoseR"), R * (1.25 + 0.9 * sm(f))); gl.uniform1f(PS.u("uRoseRot"), -f * 1.3);
      gl.uniform1f(PS.u("uOrbOn"), lvl >= 6 ? Math.pow(env, 0.6) : 0);
      const md = [-Math.cos(0.5), Math.sin(0.5)]; gl.uniform2f(PS.u("uMetDir"), md[0], md[1]);
      const arr = METB; arr.fill(0);
      if (lvl >= 5) meteors.forEach((m, i) => { if (i >= 14) return; const age = (now - m.t) / 1000; if (age < 0 || age > m.life) return; const p = age / m.life;
        arr.set([m.x + md[0] * m.sp * age, m.y + md[1] * m.sp * age, m.len * Math.min(1, p * 3), Math.sin(Math.PI * p)], i * 4); });
      gl.uniform4fv(PS.u("uMet[0]"), arr);
      gl.activeTexture(gl.TEXTURE0); gl.bindTexture(gl.TEXTURE_2D, T.con); gl.uniform1i(PS.u("uCon"), 0);
      gl.drawArrays(gl.TRIANGLE_STRIP, 0, 4);
      spriteProg(true);
    }
    /* Shima (owner, 2026-12-06): no clock behind the page, only the photo. Gears, pendulum, dial, rings, hand and motto are not drawn. */
    if (SHOW_CLOCK) {
    S.gears.forEach((gg, i) => sprite(...L(T.gears[i]), gg.x, gg.y, gg.dir * (v * TAU * 1.5 + AU.gear) * (30 / gg.n)));
    { const a = Math.sin(v * Math.PI * 16) * 0.22 * sm(v / 0.05) * (1 - sm((v - 0.95) / 0.05)) + (AU.calm ? 0 : AU.live * (0.1 + 0.06 * AU.bass) * Math.sin(Math.PI * AU.beats)), top = cy + R * 1.06, h = R * 1.25;
      sprite(T.pend, null, cx - Math.sin(a) * h / 2, top + Math.cos(a) * h / 2, a); }
    sprite(T.dial, null, cx, cy, 0);
    sprite(T.ring24, null, cx, cy, -v * Math.PI - AU.spin);
    sprite(T.disc, null, cx, cy, f * Math.PI);
    const zr = v * Math.PI * 0.75, zx = cx, zy = cy - R * 0.16;
    sprite(T.zod, null, zx, zy, zr);
    if (live) sprite(T.empty, T.zodL, zx, zy, zr, env);
    sprite(T.hand, null, cx, cy, A0 + f * TAU);
    sprite(T.hub, null, cx, cy, 0);
    const mr = v * Math.PI / 3 + AU.spin * 0.6;
    sprite(T.mottoU, null, cx, cy, mr);
    const lit = mode === 2 ? clamp((v - 0.53) / 0.35) : mode;
    if (lit > 0) sprite(T.mottoL, null, cx, cy, mr, lit);
    /* the music as things, not light (user, 2026-11-15): no glow, no flashing. A ring of brass ticks round the motto
       grows and settles with the spectrum, (the planets were tried and taken out, user 2026-11-15).
       Opacity only eases with play / pause; the music changes lengths and positions, never brightness */
    if (AU.live > 0.003 && T.tick) {
      const q = AU.live, r0 = R * 1.29;
      for (let i = 0; i < 72; i++) {
        const a = -Math.PI / 2 + AU.spin * 0.6 + (i / 72) * TAU, len = R * (0.018 + 0.12 * AU.spec[i]), rr = r0 + len / 2;
        spriteWH(T.tick, cx + Math.cos(a) * rr, cy + Math.sin(a) * rr, a, len, Math.max(1.5, R * 0.007), q * 0.85);
      }
    }
    }
    if (F.xf && T.sDay) { const [dx, dy] = UI.shift(); sprite(...L([T.sDay, T.sNight]), T.sDay.ox + T.sDay.w / 2 + dx, T.sDay.oy + T.sDay.h / 2 + dy, 0); }
  }
  function toScreen() { gl.bindFramebuffer(gl.FRAMEBUFFER, null); gl.viewport(0, 0, cvB.width, cvB.height); }
  function drawHoro(v, f, now) { toScreen(); drawSprites(v, f, now, 2); }
  function drawSingle(v, mode) { toScreen(); drawSprites(v, v, 0, mode); }
  function drawComposite(v, now) {
    // The photographs and mapped surfaces do not move during these five
    // transitions. Only the composite shader needs to run at display cadence.
    if (platesDirty || SHOW_CLOCK) {
      for (const k of [0, 1]) {
        gl.bindFramebuffer(gl.FRAMEBUFFER, FB[k].fb);
        gl.viewport(0, 0, cvB.width, cvB.height);
        drawSprites(v, v, now, k);
      }
      platesDirty = false;
    }
    toScreen(); gl.disable(gl.BLEND);
    const sc = F.scene, p = CP[sc];
    gl.useProgram(p); attrib(p, gl, quadB);
    gl.uniform2f(p.u("uCen"), W / 2, H / 2); gl.uniform2f(p.u("uSize"), W, H); gl.uniform1f(p.u("uRot"), 0);
    gl.uniform2f(p.u("uRes"), W, H); gl.uniform2f(p.u("uCv"), cvB.width, cvB.height); gl.uniform1f(p.u("uDpr"), cvB.width / W);
    gl.uniform1f(p.u("uP"), v); gl.uniform1f(p.u("uT"), (now / 1000) % 1000);
    gl.activeTexture(gl.TEXTURE0); gl.bindTexture(gl.TEXTURE_2D, FB[0].t); gl.uniform1i(p.u("uDay"), 0);
    gl.activeTexture(gl.TEXTURE1); gl.bindTexture(gl.TEXTURE_2D, FB[1].t); gl.uniform1i(p.u("uNight"), 1);
    if (sc === 1 || sc === 2) { gl.uniform2f(p.u("uO"), SC.O.x, SC.O.y); gl.uniform1f(p.u("uRmax"), SC.Rmax); }
    if (sc === 2) {
      gl.activeTexture(gl.TEXTURE2); gl.bindTexture(gl.TEXTURE_2D, SC.vitTex); gl.uniform1i(p.u("uSites"), 2);
      gl.uniform2f(p.u("uGrid"), SC.vit.gx, SC.vit.gy); gl.uniform1f(p.u("uCS"), SC.vit.CS); gl.uniform1f(p.u("uW"), SC.vit.w);
    } else if (sc === 4) {
      const n = SC.nav; gl.uniform1f(p.u("uCols"), n.cols); gl.uniform1f(p.u("uCW"), n.CW); gl.uniform1f(p.u("uYA"), n.YA);
      gl.uniform1f(p.u("uArchH"), n.AH); gl.uniform1f(p.u("uHW"), n.HW); gl.uniform1f(p.u("uYO"), n.YO); gl.uniform1f(p.u("uRO"), n.RO);
    } else if (sc === 5) {
      gl.activeTexture(gl.TEXTURE2); gl.bindTexture(gl.TEXTURE_2D, SC.incTex); gl.uniform1i(p.u("uMap"), 2);
    } else if (sc === 6) {
      gl.uniform2f(p.u("uC"), SC.C.x, SC.C.y); gl.uniform2f(p.u("uM0"), SC.M0.x, SC.M0.y); gl.uniform1f(p.u("uRs"), SC.Rs); gl.uniform1f(p.u("uRmax"), SC.Rmax);
    }
    gl.drawArrays(gl.TRIANGLE_STRIP, 0, 4);
  }
  const METB = new Float32Array(56);

  function drawFx(f, now, on) {
    fgl.viewport(0, 0, cvF.width, cvF.height);
    fgl.clearColor(0, 0, 0, 0); fgl.clear(fgl.COLOR_BUFFER_BIT);
    if (!on) return;
    fgl.enable(fgl.BLEND); fgl.blendFunc(fgl.ONE, fgl.ONE_MINUS_SRC_ALPHA);
    fgl.bindBuffer(fgl.ARRAY_BUFFER, quadF);
    useProg(PF, fgl);
    const l = fgl.getAttribLocation(PF, "aC"); fgl.enableVertexAttribArray(l); fgl.vertexAttribPointer(l, 2, fgl.FLOAT, false, 0, 0);
    fgl.uniform2f(PF.u("uCen"), W / 2, H / 2); fgl.uniform2f(PF.u("uSize"), W, H); fgl.uniform1f(PF.u("uRot"), 0);
    const rayOn = f > 0.0005 && f < 0.9995 ? 1 : 0, lvl = F.level;
    fgl.uniform1f(PF.u("uOn"), rayOn);
    /* motion trail: as long as the hand travels in ~70 ms (a comet's tail from 2 s up) */
    const trail = clamp(Math.abs(omega) * (lvl >= 2 ? 0.07 : 0.045), 0.01, lvl >= 2 ? 0.3 : 0.18);
    fgl.uniform1f(PF.u("uTrail"), trail); fgl.uniform1f(PF.u("uTrailA"), lvl >= 2 ? 0.2 : 0.14);
    fgl.uniform1f(PF.u("uDir"), F.dir); fgl.uniform1f(PF.u("uTravel"), F.dir > 0 ? f * TAU : (1 - f) * TAU);
    fgl.uniform3f(PF.u("uRing"), S.ringR, S.ringA, S.ringW);
    fgl.drawArrays(fgl.TRIANGLE_STRIP, 0, 4);
    if (parts.length) {
      fgl.useProgram(PP); fgl.uniform2f(PP.u("uRes"), W, H); fgl.uniform1f(PP.u("uDpr"), cvF.width / W);
      const buf = new Float32Array(parts.length * 4);
      parts.forEach((p, i) => { const k = 1 - p.age / p.life; buf.set([p.x, p.y, p.s, k * k * 0.9], i * 4); });
      fgl.bindBuffer(fgl.ARRAY_BUFFER, ptsBuf); fgl.bufferData(fgl.ARRAY_BUFFER, buf, fgl.DYNAMIC_DRAW);
      const lp = fgl.getAttribLocation(PP, "aP"); fgl.enableVertexAttribArray(lp); fgl.vertexAttribPointer(lp, 4, fgl.FLOAT, false, 0, 0);
      fgl.drawArrays(fgl.POINTS, 0, parts.length);
    }
  }


  /* ------------------------------------------------------------------ particles and meteors */
  const R1 = rng(5);
  function emit(f, df, dt) {
    if (F.level < 2 || !F.active) return;
    const n = Math.min(40, Math.round(Math.abs(df) * TAU * 220 + R1() * 0.6));
    const a = A0 + f * TAU, ux = Math.cos(a), uy = Math.sin(a);
    /* only along the part of the ray that is on screen */
    const tx = ux > 1e-6 ? (W - S.cx) / ux : ux < -1e-6 ? -S.cx / ux : 1e9, ty = uy > 1e-6 ? (H - S.cy) / uy : uy < -1e-6 ? -S.cy / uy : 1e9;
    const maxR = Math.max(0, Math.min(tx, ty) - S.R * 1.15);
    if (maxR < 10) return;
    for (let i = 0; i < n && parts.length < 900; i++) {
      const r = S.R * 1.15 + Math.pow(R1(), 0.9) * maxR, sp = 25 + R1() * 110;
      parts.push({ x: S.cx + ux * r, y: S.cy + uy * r, vx: -uy * sp * F.dir + ux * (R1() - 0.3) * 30, vy: ux * sp * F.dir + uy * (R1() - 0.3) * 30, age: 0, life: 0.5 + R1() * 0.9, s: 3 + R1() * 5 });
    }
  }
  function stepParts(dt) {
    for (const p of parts) { p.age += dt; p.x += p.vx * dt; p.y += p.vy * dt; p.vy += 30 * dt; p.vx *= 1 - 1.2 * dt; p.vy *= 1 - 1.2 * dt; }
    parts = parts.filter((p) => p.age < p.life && p.x > -20 && p.y > -20 && p.x < W + 20 && p.y < H + 20);
  }
  function planMeteors(now) {
    meteors = [];
    if (F.level < 5) return;
    const r = rng((now | 0) + 3), n = 14;
    for (let i = 0; i < n; i++) meteors.push({ t: now + F.dur * (0.08 + 0.8 * (i + r() * 0.8) / n), x: W * (0.25 + r() * 0.85), y: -30 + r() * H * 0.6, sp: 480 + r() * 380, len: 170 + r() * 150, life: 0.8 + r() * 0.5 });
  }


  /* ------------------------------------------------------------------ the loop */
  const root = document.documentElement;
  const TH = () => window.ShimaTheme || null; /* Shima: the page's theme (index.html) */
  let mixEl, mixD = -1;
  const mixTargets = new Set();
  function observeMixTargets() {
    const candidates = document.querySelectorAll("#dn, #hero-wall, .x-tbar, .x-desk");
    if (!window.IntersectionObserver) {
      candidates.forEach((el) => mixTargets.add(el));
      return;
    }
    const observer = new IntersectionObserver((entries) => {
      for (const { target, isIntersecting } of entries) {
        if (isIntersecting) mixTargets.add(target);
        else { mixTargets.delete(target); target.style.removeProperty("--x-vm"); }
      }
    }, { rootMargin: "160px" });
    candidates.forEach((el) => observer.observe(el));
  }
  function setV(v, p) {
    UI.update(p, v);
    const d = Math.round(Math.pow(Math.cos(v * Math.PI / 2), 2) * 100);
    if (d !== mixD && mixEl) { mixD = d; mixEl.textContent = `Day ${d}% / Night ${100 - d}%`; }
    // Inherited root tokens invalidate every descendant. Advance the wall and
    // toggle locally every frame, changing the global palette only at handoff.
    const th = TH();
    if (th && (F.frozen || !F.active || root.classList.contains("x-night") !== (v >= .5)))
      th.apply(F.frozen || !F.active ? v : Number(v >= .5));
    for (const el of mixTargets) {
      if (F.active || F.frozen) el.style.setProperty("--x-vm", v.toFixed(4));
      else el.style.removeProperty("--x-vm");
    }
  }
  /* render scale follows this machine: a fade that dropped frames makes the next one lighter */
  function adapt() {
    if (dts.length < 12) { dts = []; return; }
    const s = dts.slice().sort((a, b) => a - b), p90 = s[Math.floor(s.length * 0.9)];
    dts = [];
    let n = RS;
    const floor = Math.min(.72, RSMAX);
    if (p90 > 19 && RS > floor) n = Math.max(floor, RS - 0.25);
    else if (p90 < 10 && RS < RSMAX) n = Math.min(RSMAX, RS + 0.125);
    if (n !== RS) { RS = n; RSF = Math.min(RS, 1.25); sizeCanvases(); }
  }
  function kick() {
    if (!rafId && ready) rafId = requestAnimationFrame(frame);
  }
  function frame(now) {
    rafId = 0;
    if (F.hold != null) { now = F.hold; lastNow = now - 16; }
    if (document.hidden) { lastNow = now; return; }
    const dt = Math.min(0.05, Math.max(0.001, (now - (lastNow || now)) / 1000)); lastNow = now;
    let moved = false, ended = false;
    if (wantAdapt) { wantAdapt = false; if (!F.active) adapt(); } /* resize before drawing: no empty frame */
    AU.live += ((AU.on ? 1 : 0) - AU.live) * (1 - Math.exp(-dt / 0.45));
    if (!AU.on) { AU.bass *= 0.9; AU.mid *= 0.9; AU.high *= 0.9; }
    AU.hit *= Math.exp(-dt / 0.32);
    if (AU.live > 0.002) {
      if (!AU.calm) { AU.gear += dt * AU.live * (0.35 + AU.mid * 1.8); AU.spin += dt * AU.live * (0.025 + AU.mid * 0.05); AU.orb += dt * AU.live * (0.12 + AU.level * 0.5); }
      if (!AU.on) for (let i = 0; i < 72; i++) AU.spec[i] *= 0.94;
      dirty = true;
    } else AU.live = 0;
    if (F.active) {
      const p = (now - F.t0) / F.dur;
      F.v = F.from + (F.to - F.from) * ease(p);
      moved = true; dts.push(dt * 1000);
      if (p >= 1) { F.v = F.to; F.active = false; ended = true; } /* no outgoing ring after III (user, 2026-11-15) */
    }
    const horo = F.scene === 3, v = F.v, f = horo ? UI.wipe(v) : v;
    if (horo) {
      const df = f - lastF; if (!F.frozen) omega = moved ? df * TAU / dt : omega * 0.8;
      if (moved) emit(f, df, dt);
    }
    lastF = f;
    stepParts(dt);
    const rp = (now - F.ring) / 1700, ringOn = horo && rp >= 0 && rp < 1;
    if (ringOn) { const e = 1 - Math.pow(1 - rp, 2); S.ringR = S.R * 1.08 + e * Math.hypot(W, H) * 0.95; S.ringA = 0.7 * Math.pow(1 - rp, 1.3) * Math.min(1, rp * 12); S.ringW = 3 + 22 * rp; S.ringAmp = 8 * Math.pow(1 - rp, 2); }
    else { S.ringR = 0; S.ringA = 0; S.ringW = 1; S.ringAmp = 0; }
    S.th = f * TAU;
    /* while a fade runs the panels are painted in WebGL so the night can cut through them;
       idle, the page's own panels show, so scrolling never waits on the canvas */
    const xf = F.active || ringOn || !!F.frozen;
    if (xf !== F.xf) {
      F.xf = xf; root.classList.toggle("xf", xf); if (!xf) UI.wipesNight(F.v >= 0.5); dirty = true;
      /* Shima: the page's star twinkle runs while a fade does; at the end the page theme takes the final mix */
      root.classList.toggle("x-fading", xf);
      if (!xf) { const th = TH(); if (th) { th.apply(F.v); if (th.sync) th.sync(F.v); } }
    }
    if (moved || dirty) setV(v, f);
    let meteorOn = false;
    if (F.xf && fxReady) {
      if (horo) {
        meteorOn = meteors.some((m) => now >= m.t && now - m.t < m.life * 1000);
        if (moved || ringOn || dirty || meteorOn || ringOn !== S.wasRing) drawHoro(v, f, now);
      } else if (moved || dirty) drawComposite(v, now);
      dirty = false;
    } else if (dirty) { drawSingle(v, v >= 0.5 ? 1 : 0); dirty = false; }
    S.wasRing = ringOn;
    const fxOn = fxReady && horo && ((f > 0.0005 && f < 0.9995 && F.active) || ringOn || parts.length > 0 || (F.frozen && f > 0 && f < 1));
    if (horo && fxReady && (fxOn || lastFxDrawn || fxDirty)) { drawFx(f, now, fxOn); lastFxDrawn = fxOn; fxDirty = false; }
    if (ended && !ringOn) wantAdapt = true; else if (ended) setTimeout(() => { wantAdapt = true; kick(); }, 1800);
    if (F.active || ringOn || dirty || fxOn || meteorOn || AU.live > 0.002 || parts.length > 0 || wantAdapt) kick();
  }
  /* Shima: every scene runs 3 s; the scene is picked once per page load, not by the slider */
  function secs() { return 3; }
  function pickScene() {
    let last = 0, sc = 0;
    try { last = parseInt(sessionStorage.getItem("shima-fx"), 10) || 0; } catch (e) { last = 0; }
    const q = parseInt(new URLSearchParams(location.search).get("fx"), 10);
    if (q >= 1 && q <= 6) sc = q;
    else do { sc = 1 + Math.floor(Math.random() * 6); } while (sc === last);
    try { sessionStorage.setItem("shima-fx", String(sc)); } catch (e) { /* storage blocked: still random */ }
    return sc;
  }
  function ensureFx() {
    if (fxReady) return true;
    if (!ready || !imgD.complete || !imgD.naturalWidth || !imgN.complete || !imgN.naturalWidth) {
      if (imgN) imgN.loading = "eager";
      return false;
    }
    try {
      if (F.scene === 3) {
        fgl = cvF.getContext("webgl", { alpha: true, antialias: false, depth: false, stencil: false, premultipliedAlpha: true });
        if (!fgl) return false;
        PS = program(gl, VS, FS_SKY); PF = program(fgl, VS, FS_FX); PP = program(fgl, VS_P, FS_P);
        quadF = quad(fgl); ptsBuf = fgl.createBuffer();
      } else {
        const fragments = { 1: FS_CAMPANA, 2: FS_VITRUM, 4: FS_NAVIS, 5: FS_INCENSUM, 6: FS_ECLIPSIS };
        CP[F.scene] = program(gl, VS, fragments[F.scene]);
      }
      fxReady = true;
      init();
      setupScene(F.scene);
      return true;
    } catch (e) {
      fxReady = false;
      return false;
    }
  }
  // Software WebGL can spend an entire frame on one full-screen pass. Keep
  // the photographic plate and use composited browser snapshots for the reveal.
  let simple = false, transition = null, revision = 0;
  function simpleTheme(night) {
    const th = TH(), v = Number(night), ticket = ++revision;
    transition?.skipTransition();
    const apply = () => {
      if (ticket !== revision) return;
      F.v = v;
      const img = night ? imgN : imgD;
      img.loading = "eager";
      const veil = night ? "rgba(20,18,15,.62)" : "rgba(246,244,236,.8)";
      const backdrop = document.querySelector(".x-nightbg");
      if (backdrop) backdrop.style.background = "linear-gradient(" + veil + "," + veil + "), url(" + JSON.stringify(img.currentSrc || img.src) + ") center / cover";
      root.classList.remove("x-fx");
      if (th) { th.apply(v); th.sync(v); }
    };
    if (!th || !document.startViewTransition || reduced.matches || document.hidden || !ready) apply();
    else {
      const vt = transition = document.startViewTransition(apply);
      vt.ready.then(() => {
        if (ticket !== revision) return;
        const origin = document.getElementById("dn")?.getBoundingClientRect();
        const x = origin ? origin.left + origin.width / 2 : innerWidth;
        const y = origin ? origin.top + origin.height / 2 : 0;
        const radius = Math.ceil(Math.hypot(innerWidth, innerHeight));
        const reveal = [
          null,
          ["circle(0px at " + x + "px " + y + "px)", "circle(" + radius + "px at " + x + "px " + y + "px)"],
          ["inset(50% 50% round 24px)", "inset(0% 0% round 0px)"],
          ["ellipse(0% 0% at 80% 37%)", "ellipse(140% 140% at 80% 37%)"],
          ["inset(0% 0% 100% round 40%)", "inset(0% 0% 0% round 0%)"],
          ["inset(100% 0% 0%)", "inset(0% 0% 0%)"],
          ["circle(0% at 65% 35%)", "circle(130% at 65% 35%)"],
        ][F.scene];
        // Overlay the old page until the new snapshot covers the viewport.
        const timing = { duration: 710, easing: "cubic-bezier(.25,.72,.32,1)", fill: "both" };
        root.animate({ opacity: [1, 1] }, { ...timing, pseudoElement: "::view-transition-old(root)" });
        root.animate({ clipPath: reveal, opacity: [1, 1], transform: ["none", "none"] },
          { ...timing, pseudoElement: "::view-transition-new(root)" });
      }).catch(() => { /* Interrupted snapshots still run the update callback. */ });
      vt.finished.finally(() => { if (transition === vt) transition = null; });
    }
    return true;
  }
  function toggle(night) {
    if (simple) return simpleTheme(night);
    if (reduced.matches && !fxReady) { F.v = Number(night); root.classList.remove("x-fx"); return false; }
    const prepared = fxReady;
    if (!ready || !ensureFx()) { F.v = Number(night); root.classList.remove("x-fx"); return false; } /* Shima: tells the header toggle to keep its plain fade */
    const to = night ? 1 : 0;
    root.classList.add("x-fx");
    if (prepared && !F.active) { UI.measure(); buildSurfaces(); setupScene(F.scene); } /* Shima: measured where the page stands now (sticky stage, scroll, language) */
    // reduced motion: a cut, and the panels' surfaces follow the text's ink at once (the night text on day panels was unreadable)
    if (reduced.matches) { F.v = to; F.active = false; UI.wipesNight(to >= 0.5); dirty = true; const th = TH(); if (th) { th.apply(to); if (th.sync) th.sync(to); } kick(); return true; }
    const now = performance.now();
    F.from = F.v; F.to = to; F.dir = to > F.from ? 1 : -1; F.level = 6;
    F.dur = secs() * 1000 * Math.max(0.3, Math.abs(to - F.from)); F.t0 = now; F.active = true; F.ring = -1e9;
    if (F.scene === 3) planMeteors(now);
    kick();
    return true;
  }
  const loaded = (img) => (img.complete && img.naturalWidth ? Promise.resolve() : new Promise((res, rej) => {
    img.addEventListener("load", res, { once: true }); img.addEventListener("error", rej, { once: true });
  }));
  function signalReady() {
    if (window.__shimaFxDone) return;
    window.__shimaFxDone = true;
    document.dispatchEvent(new CustomEvent("shima:fx-ready"));
  }

  function run() {
    cvB = document.getElementById("gl"); cvF = document.getElementById("glfx");
    /* Shima: the two photos are the page's own hero images */
    imgD = document.getElementById("hero-img"); imgN = document.getElementById("hero-img-night");
    if (!cvB || !cvF || !imgD || !imgN) { signalReady(); return; }
    F.scene = pickScene();
    const qs = new URLSearchParams(location.search);
    const freezeStill = qs.has("fx") && qs.has("p");
    const startSimple = () => {
      simple = true;
      simpleTheme(root.classList.contains("x-night"));
      ready = true;
      signalReady();
    };
    /* The still-frame test path always exercises the actual shader when available. */
    try {
      gl = cvB.getContext("webgl", { alpha: false, antialias: false, depth: false, stencil: false, premultipliedAlpha: true, powerPreference: "high-performance" });
      if (!gl) return startSimple();
      const debug = gl.getExtension("WEBGL_debug_renderer_info");
      if (!freezeStill && debug && /swiftshader|llvmpipe|software rasterizer|basic render driver/i.test(gl.getParameter(debug.UNMASKED_RENDERER_WEBGL)))
        return startSimple();
      maxTex = Math.min(8192, gl.getParameter(gl.MAX_TEXTURE_SIZE));
      PB = program(gl, VS, FS_Q);
      quadB = quad(gl);
    } catch (e) { return startSimple(); }
    mixEl = document.getElementById("mixText");
    observeMixTargets();
    const th0 = TH();
    const initNight = (th0 && th0.mix ? clamp(th0.mix()) : (root.classList.contains("x-night") ? 1 : 0)) >= 0.5;
    const activeImg = initNight ? imgN : imgD;
    if (initNight) imgN.loading = "eager";
    if (freezeStill) imgN.loading = "eager";
    const bootImgs = freezeStill ? [imgD, imgN] : [activeImg];
    Promise.all(bootImgs.map(loaded)).then(() => {
      /* Shima: start from the page's theme (html.x-night, or wherever its plain fade stands) */
      const th = TH();
      F.v = th && th.mix ? clamp(th.mix()) : root.classList.contains("x-night") ? 1 : 0;
      if (th && th.sync) th.sync(F.v);
      try { initBase(F.v >= 0.5); } catch (e) { signalReady(); return; }
      ready = true;
      drawSingle(F.v, F.v >= 0.5 ? 1 : 0);
      dirty = false;
      root.classList.add("x-fx");
      /* ?fx=4&p=0.5 freezes scene 4 at point p of its fade, for stills (the cathedral's ?d=&p=) */
      if (freezeStill && ensureFx()) {
        const now = performance.now(); F.hold = now; F.frozen = true; F.dir = 1; F.dur = secs() * 1000;
        F.v = clamp(parseFloat(qs.get("p"))); const dn = document.getElementById("dn"); if (dn) dn.setAttribute("aria-checked", String(F.v >= 0.5));
        F.active = true; F.t0 = 1e15; F.from = F.to = F.v;
        if (F.scene === 3) {
          const f = UI.wipe(F.v); S.th = f * TAU; omega = 4; lastF = f; planMeteors(now - parseFloat(qs.get("t") || "1.5") * 1000);
          for (let i = 0; i < 40; i++) { emit(f - i * 0.004, 0.004, 1 / 60); stepParts(1 / 60); }
        }
        dirty = true;
        kick();
      }
      signalReady();
      let rt = 0;
      addEventListener("resize", () => {
        clearTimeout(rt);
        rt = setTimeout(() => {
          if (fxReady) { init(); if (!F.active) setupScene(F.scene); }
          else { initBase(F.v >= 0.5); }
          kick();
        }, 150);
      });
      addEventListener("scroll", () => { if (F.xf) { platesDirty = dirty = true; kick(); } }, { passive: true });
      document.addEventListener("visibilitychange", () => {
        if (!document.hidden && (F.active || F.xf)) { lastNow = 0; kick(); }
      });
      if (document.fonts && document.fonts.ready) {
        document.fonts.ready.then(() => {
          if (!fxReady) return;
          UI.measure();
          if (SHOW_CLOCK) build();
          if (!F.active) setupScene(F.scene);
          dirty = true;
          kick();
        });
      }
      /* Shima: a language switch rewrites the [data-i] text; split it again and measure only if transition UI was registered */
      document.addEventListener("shima:lang", () => {
        if (!fxReady) return;
        UI.relang();
        if (!F.active) setupScene(F.scene);
        dirty = true;
        kick();
      });
    }).catch(() => { signalReady(); /* Shima: a photo failed to load: keep the plain fade */ });
  }
  return { run, toggle, F, S: () => S, AU, name: () => ["", "I", "II", "III", "IV", "V", "VI"][F.scene] + " " + NAMES[F.scene] };
})();

/* Shima: the header toggle (index.html) calls go(night); it returns false until the engine runs */
window.ShimaFX = { go: SCENE.toggle, scene: SCENE.name };
SCENE.run();
})();
