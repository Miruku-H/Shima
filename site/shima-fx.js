/* Shima · six crossfades. Adapted from the owner's Cathedral of Light v189 engine.
   Each scene renders a day picture (shima-hero-day.jpg) and a night picture (shima-hero-night.jpg),
   cover-fit to the viewport on a fixed #gl canvas behind the page. A switch is a view transition:
   the whole old page is a snapshot on top, the new theme renders live beneath it, and each frame
   the snapshot is cut along a per-scene field (the moment, 0..1, each point turns), contoured on
   a viewport grid, with a gold seam on the contour. Every switch runs 3 s. Field maths and easing
   are the owner's. Without View Transitions, WebGL or motion, the page keeps its plain fade. */
(function () {
  "use strict";
  const root = document.documentElement;
  const clamp = (x, a = 0, b = 1) => Math.min(b, Math.max(a, x));
  const rng = (seed) => () => { seed |= 0; seed = (seed + 0x6d2b79f5) | 0; let t = Math.imul(seed ^ (seed >>> 15), 1 | seed); t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t; return ((t ^ (t >>> 14)) >>> 0) / 4294967296; };
  const TH = () => window.ShimaTheme || null;

  /* ------------------------------------------------------------------ the interface
     Only HOROLOGIUM reads it now: where the text blocks sit, so its hand can ease through them
     (the time warp). The page itself turns per pixel inside the view transition. */
  const UI = (() => {
    const UNIT = "h1, h2, h3, h4, p, li, dt, dd, th, td, figcaption, pre, kbd, .x-chip, .x-pill-btn, .x-mini, .x-seg, .x-toggle, .x-sw, .x-lang, .x-brand, .x-navlinks a, .x-footlinks a, .x-credit, .x-copy";
    /* the nav itself stays on the page mix, so the switch's knob slides with the fade as in the original */
    const WIPE = "main > section, .x-foot, #craft, .x-scr, .x-desk, .x-shot, .x-case, .x-code, .x-demo, .x-thumb";
    const SKIP = ".xi, .x-scr, .x-desk, #dn, dialog, svg, .x-stars, [aria-hidden='true']";
    const TOK = ["ink", "gray", "x-gold", "x-card-sub", "x-card-acc", "cream", "cream-2"];
    let units = [], built = false, leaf = 0.02, table = null;
    function build(state) {
      const qa = (s) => Array.prototype.slice.call(document.querySelectorAll(s));
      const cand = new Set(qa(UNIT).filter((el) => !el.closest(SKIP)));
      const outer = [...cand].filter((el) => { for (let p = el.parentElement; p; p = p.parentElement) if (cand.has(p)) return false; return true; });
      const seen = new Set();
      const add = (el, wipe) => {
        if (seen.has(el)) return; seen.add(el);
        const c = el.classList;
        units.push({ el, f: 0, n: false, s: 1, wipe, kind: c.contains("x-pill-btn") || c.contains("x-mini") || c.contains("x-copy") ? "Y" : "X", fixed: !!el.closest(".x-nav") });
      };
      qa(WIPE).forEach((el) => add(el, true));
      outer.forEach((el) => add(el, false));
      built = true;
    }
    /* text that only inherits its colour from the page gets that token set on itself, so it turns
       with its own element: read once in each theme, tagged only where it matches a token in both */
    function tagInk(state) {
      const th = TH(); if (!th || !document.body) return;
      const probe = document.createElement("span");
      probe.style.cssText = "position:absolute;visibility:hidden;pointer-events:none";
      document.body.appendChild(probe);
      const read = () => {
        const tok = TOK.map((t) => { probe.style.color = "var(--" + t + ")"; return getComputedStyle(probe).color; });
        const els = units.map((u) => { const p = u.el.parentElement; return [getComputedStyle(u.el).color, p ? getComputedStyle(p).color : ""]; });
        return { tok, els };
      };
      const a = read(); th.apply(state ? 0 : 1); const b = read(); th.apply(state);
      probe.remove();
      units.forEach((u, i) => {
        const [c1, p1] = a.els[i], [c2, p2] = b.els[i];
        if (c1 !== p1 || c2 !== p2) return;
        for (let k = 0; k < TOK.length; k++) if (c1 === a.tok[k] && c2 === b.tok[k]) { u.el.setAttribute("data-xc", TOK[k]); break; }
      });
    }
    /* one layout read per fade, at its start */
    function measure(state) {
      if (!built) build(state);
      const sx0 = scrollX, sy0 = scrollY;
      for (const u of units) {
        const r = u.el.getBoundingClientRect();
        u.x = r.left + r.width / 2 + (u.fixed ? 0 : sx0); u.y = r.top + r.height / 2 + (u.fixed ? 0 : sy0);
      }
    }
    /* field(x, y) in viewport pixels -> the moment that point turns */
    function apply(field) {
      const lo = 0.001, hi = 1 - leaf - 0.001;
      for (const u of units) {
        const x = u.fixed ? u.x : u.x - scrollX, y = u.fixed ? u.y : u.y - scrollY;
        u.f = Math.min(hi, Math.max(lo, field(x, y)));
        u.s = NaN;
      }
    }
    /* HOROLOGIUM only: a gentle time warp, the hand eases a little while it crosses the interface */
    function warp(on) {
      if (!on) { table = null; return; }
      const sm = (x) => (x <= 0 ? 0 : x >= 1 ? 1 : x * x * (3 - 2 * x));
      const fs = units.filter((u) => !u.wipe).map((u) => u.f).sort((a, b) => a - b);
      if (!fs.length) { table = null; return; }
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
    return { measure, apply, warp, wipe, setLeaf: (x) => (leaf = x) };
  })();

  /* SHIMA · six crossfades, one per page load (never the same twice running in a tab).
     ---------------------------------------------------------------------------------------------
       1 s  I    CAMPANA    a bell is struck at the switch: night rings out from it as one wave
       2 s  II   VITRUM     leaded glass; pane by pane it turns over, night on its back
       3 s  III  HOROLOGIUM the clock hand sweeps night in, with its ray, trail and meteors
       4 s  IV   NAVIS      lancet windows: night falls through the glass first, then the stone
       5 s  V    INCENSUM   night rises like incense smoke from the floor
       6 s  VI   ECLIPSIS   the moon crosses the sun, and the shadow of night races outward     */
  const SCENE = (() => {
    const TAU = Math.PI * 2, A0 = -Math.PI / 2;
    const NAMES = ["", "Campana", "Vitrum", "Horologium", "Navis", "Incensum", "Eclipsis"];
    const ROMANS = ["", "I", "II", "III", "IV", "V", "VI"];
    /* the photos sit under a veil of the page's own paper, so body text stays readable over them */
    const VEIL = { day: [[246, 244, 236], 0.8], night: [[20, 18, 15], 0.62] };
    const sm = (x) => (x <= 0 ? 0 : x >= 1 ? 1 : x * x * (3 - 2 * x));
    const ease = (p) => 0.5 - 0.5 * Math.cos(Math.PI * clamp(p));

    const F = { v: 0, from: 0, to: 0, t0: 0, dur: 3000, active: false, dir: 1, level: 6, scene: 3, ring: -1e9, xf: false };

    let S = { th: 0 }, DPR = 1, RS = 1, RSF = 1, TD = 1, W = 0, H = 0, RSMAX = 1;
    let gl, fgl, cvB, cvF, PB, PS, PF, PP, quadB, quadF, ptsBuf, T = {}, maxTex = 4096;
    let wantAdapt = false, parts = [], meteors = [], lastF = 0, lastNow = 0, omega = 0, dirty = true, fxDirty = true, lastFxDrawn = false, fxHas = false;
    let FB = [], CP = {}, SC = {}, dts = [];
    let imgD = null, imgN = null, raf = 0, ready = false, inited = false;

    /* ------------------------------------------------------------------ 2D painting */
    function mk(w, h) {
      const c = document.createElement("canvas"), d = TD;
      c.width = Math.max(1, Math.ceil(w * d)); c.height = Math.max(1, Math.ceil(h * d));
      const x = c.getContext("2d"); x.setTransform(d, 0, 0, d, 0, 0); c.w = w; c.h = h; return [c, x];
    }
    /* the day or night photo, cover-fit to the viewport, under the page's veil */
    function picture(img, nt) {
      const [c, x] = mk(W, H);
      const iw = img.naturalWidth || 1, ih = img.naturalHeight || 1, k = Math.max(W / iw, H / ih), dw = iw * k, dh = ih * k;
      x.drawImage(img, (W - dw) / 2, (H - dh) / 2, dw, dh);
      const [col, a] = nt ? VEIL.night : VEIL.day;
      x.fillStyle = `rgba(${col[0]},${col[1]},${col[2]},${a})`; x.fillRect(0, 0, W, H);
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

    /* VI · ECLIPSIS — the moon crosses the sun, and the shadow runs outward. */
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
    /* sky effects pass (the constellation sheet is not painted here: uConOn stays 0) */
    const FS_SKY = COMMON + `
    uniform sampler2D uCon; uniform float uLvl, uEnv, uF, uRoseR, uRoseRot, uRoseOn, uConOn, uOrbOn;
    uniform vec4 uMet[14]; uniform vec2 uMetDir;
    float lineAA(float d) { return 1. - smoothstep(.45, 1.5, d); }
    void main() {
      vec2 P = px(); vec2 d = P - uPiv; float r = length(d), a = ang(P), w = wedge(P);
      float behind = max(uTh - a, 0.);
      vec3 col = vec3(0.); float al = 0.;
      vec3 gold = vec3(.85, .70, .37), pale = vec3(1., .93, .78);
      if (uConOn > 0.) {
        vec4 cs = texture2D(uCon, P / uRes);
        float glow = .18 + .9 * exp(-behind * 2.2);
        float k = cs.a * w * glow * uConOn;
        col += pale * k; al += k * .35;
      }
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
    function sizeCanvases() {
      cvB.width = Math.max(1, Math.round(W * RS)); cvB.height = Math.max(1, Math.round(H * RS));
      const rf = Math.min(2, RSF); /* #glfx never above 2x device pixels */
      cvF.width = Math.max(1, Math.round(W * rf)); cvF.height = Math.max(1, Math.round(H * rf));
      fxHas = false; /* resizing cleared it */
      dirty = fxDirty = true;
    }
    function init() {
      W = innerWidth; H = innerHeight; DPR = window.devicePixelRatio || 1;
      RSMAX = Math.min(2, DPR);
      if (!RS || RS > RSMAX || !inited) RS = Math.min(RSMAX, 1.5);
      RSF = Math.min(RS, 1.25);
      TD = Math.min(RSMAX, maxTex / Math.max(W, H));
      const R = Math.min(W * 0.23, H * 0.37);
      S = { W, H, R, cx: Math.round(W * 0.8), cy: Math.round(H * 0.43), th: S.th || 0 };
      sizeCanvases();
      build();
      sceneData();
      inited = true;
      dirty = fxDirty = true;
    }
    function freeTextures() { for (const k in T) { const t = T[k]; if (t && t instanceof WebGLTexture) gl.deleteTexture(t); } T = {}; }
    function build() {
      freeTextures();
      T.day = texture(picture(imgD, false)); T.night = texture(picture(imgN, true));
      { const [c] = mk(1, 1); T.empty = texture(c); }
    }

    /* ------------------------------------------------------------------ per-size scene data */
    function sceneData() {
      const r = rng(1234);
      /* VITRUM: jittered grid of pane centres; byte-exact copy kept for the interface field */
      { const CS = Math.round(clamp(Math.min(W, H) / 6, 110, 170)), gx = Math.ceil(W / CS) + 1, gy = Math.ceil(H / CS) + 1;
        const b = new Uint8Array(gx * gy * 4); for (let i = 0; i < b.length; i++) b[i] = Math.floor(r() * 256);
        if (SC.vitTex) gl.deleteTexture(SC.vitTex);
        SC.vit = { CS, gx, gy, b, w: 0.3 }; SC.vitTex = dataTex(gx, gy, gl.RGBA, b, gl.NEAREST); }
      /* NAVIS: the bays of the nave */
      { const cols = Math.round(clamp(W / 200, 5, 12)), CW = W / cols, HW = 0.64, hw = HW * CW * 0.5, YA = H * 0.07, AH = hw * 1.7;
        SC.nav = { cols, CW, HW, YA, AH, YO: YA + AH * 1.0, RO: hw * 0.55 }; }
      /* INCENSUM: the smoke field, rising from the floor, with plumes running ahead */
      { const gw = Math.ceil(W / 8), gh = Math.ceil(H / 8), m = new Float32Array(gw * gh);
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
       the same formulas, so a block turns exactly as the night reaches it. */
    function setupScene(sc) {
      const dn = document.getElementById("dn"), dr = dn && dn.getBoundingClientRect();
      const sw = dr && dr.width ? { x: dr.left + dr.width / 2, y: dr.top + dr.height / 2 } : { x: W * 0.25, y: H * 0.55 };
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
      if (sc === 3) { UI.measure(0); UI.apply(field); UI.warp(true); } else UI.warp(false);
      if (sc === 2) vitPanes(field);
      SC.field = field;
    }
    /* VITRUM: each pane as its own polygon (true Voronoi cell of its site, clipped to the viewport);
       every edge remembers the neighbouring pane it borders, so the seam runs only between day and night */
    function vitPanes(field) {
      const { CS, gx, gy, b } = SC.vit, sites = [];
      for (let cy = 0; cy < gy; cy++) for (let cx = 0; cx < gx; cx++) {
        const k = (cy * gx + cx) * 4;
        sites.push({ cx, cy, x: (cx + 0.15 + 0.7 * b[k] / 255) * CS, y: (cy + 0.15 + 0.7 * b[k + 1] / 255) * CS });
      }
      const panes = [];
      sites.forEach((s, si) => {
        let poly = [{ x: 0, y: 0, l: -1 }, { x: W, y: 0, l: -1 }, { x: W, y: H, l: -1 }, { x: 0, y: H, l: -1 }];
        for (let j = -2; j <= 2 && poly.length; j++) for (let i = -2; i <= 2 && poly.length; i++) {
          const cx = s.cx + i, cy = s.cy + j; if ((!i && !j) || cx < 0 || cy < 0 || cx >= gx || cy >= gy) continue;
          const ni = cy * gx + cx, o = sites[ni], nx = o.x - s.x, ny = o.y - s.y, mx = (o.x + s.x) / 2, my = (o.y + s.y) / 2;
          const d = (P) => (P.x - mx) * nx + (P.y - my) * ny, out = [];
          for (let k = 0; k < poly.length; k++) {
            const A = poly[k], B = poly[(k + 1) % poly.length], da = d(A), db = d(B);
            if (da <= 0) out.push(A);
            if ((da <= 0) !== (db <= 0)) {
              const t = da / (da - db), I = { x: A.x + (B.x - A.x) * t, y: A.y + (B.y - A.y) * t };
              I.l = da <= 0 ? ni : A.l; out.push(I);
            }
          }
          poly = out;
        }
        if (poly.length < 3) return;
        const r = r1;
        panes[si] = { t: field(s.x, s.y), poly, d: "M" + poly.map((P) => r(P.x) + " " + r(P.y)).join("L") + "Z" };
      });
      SC.panes = panes;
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
    function spriteProg(ring) {
      useProg(PB, gl); attrib(PB, gl, quadB);
      gl.uniform1i(PB.u("uA"), 0); gl.uniform1i(PB.u("uB"), 1);
      if (ring) gl.uniform4f(PB.u("uRing"), S.ringR, S.ringAmp, S.ringW, 0); else gl.uniform4f(PB.u("uRing"), 0, 0, 1, 0);
    }
    /* mode 0: the day picture, 1: the night picture, 2: HOROLOGIUM's cut along the hand */
    function drawSprites(v, f, now, mode) {
      const L = (pair) => (mode === 2 ? pair : [pair[mode], null]);
      gl.enable(gl.BLEND); gl.blendFunc(gl.ONE, gl.ONE_MINUS_SRC_ALPHA);
      spriteProg(mode === 2);
      sprite(...L([T.day, T.night]), W / 2, H / 2, 0);
      const env = Math.sin(Math.PI * clamp(f)), live = mode === 2 && (F.active || (v > 0 && v < 1)), lvl = F.level;
      if (live) {
        const R = S.R;
        useProg(PS, gl); attrib(PS, gl, quadB);
        gl.uniform2f(PS.u("uCen"), W / 2, H / 2); gl.uniform2f(PS.u("uSize"), W, H); gl.uniform1f(PS.u("uRot"), 0);
        gl.uniform1f(PS.u("uLvl"), lvl); gl.uniform1f(PS.u("uEnv"), env); gl.uniform1f(PS.u("uF"), f);
        gl.uniform1f(PS.u("uConOn"), 0);
        gl.uniform1f(PS.u("uRoseOn"), lvl >= 4 ? sm(env * 1.6) * 0.95 : 0);
        gl.uniform1f(PS.u("uRoseR"), R * (1.25 + 0.9 * sm(f))); gl.uniform1f(PS.u("uRoseRot"), -f * 1.3);
        gl.uniform1f(PS.u("uOrbOn"), lvl >= 6 ? Math.pow(env, 0.6) : 0);
        const md = [-Math.cos(0.5), Math.sin(0.5)]; gl.uniform2f(PS.u("uMetDir"), md[0], md[1]);
        const arr = METB; arr.fill(0);
        if (lvl >= 5) meteors.forEach((m, i) => { if (i >= 14) return; const age = (now - m.t) / 1000; if (age < 0 || age > m.life) return; const p = age / m.life;
          arr.set([m.x + md[0] * m.sp * age, m.y + md[1] * m.sp * age, m.len * Math.min(1, p * 3), Math.sin(Math.PI * p)], i * 4); });
        gl.uniform4fv(PS.u("uMet[0]"), arr);
        gl.activeTexture(gl.TEXTURE0); gl.bindTexture(gl.TEXTURE_2D, T.empty); gl.uniform1i(PS.u("uCon"), 0);
        gl.drawArrays(gl.TRIANGLE_STRIP, 0, 4);
      }
    }
    function toScreen() { gl.bindFramebuffer(gl.FRAMEBUFFER, null); gl.viewport(0, 0, cvB.width, cvB.height); }
    function drawHoro(v, f, now) { toScreen(); drawSprites(v, f, now, 2); }
    function drawSingle(v, mode) { toScreen(); drawSprites(v, v, 0, mode); }
    /* ------------------------------------------------------------------ the cut, as a view transition
       The browser snapshots the page as it was (::view-transition-old(root), on top) and renders the new
       theme live beneath it. Each frame the old snapshot keeps only the region the night (or the day)
       has not reached yet: the scene's field, sampled on a viewport grid, contoured at the threshold. */
    const VT = { vt: null, u: 0, u0: 0, ut: 1, newNight: true, hold: null, G: null, nx: 0, ny: 0, xs: null, ys: null, style: null, seam: null, safety: 0 };
    const r1 = (v) => Math.round(v * 2) / 2; /* half-pixel coordinates: shorter strings, same edge */
    /* the seam as polylines: a segment starting where the last ended continues it, and one that runs on
       in the same line (within 0.35 px) replaces the last point instead of adding one */
    function seamer() {
      const out = []; let sx = 0, sy = 0, ex = NaN, ey = NaN, last = -1;
      const seg = (ax, ay, bx, by) => {
        if (ax === bx && ay === by) return;
        if (last >= 0 && ax === ex && ay === ey) {
          const dx = bx - sx, dy = by - sy, L = Math.hypot(dx, dy), ux = ex - sx, uy = ey - sy;
          if (L > 0 && Math.abs(ux * dy - uy * dx) <= 0.35 * L && ux * dx + uy * dy > 0) out[last] = "L" + bx + " " + by;
          else { out.push("L" + bx + " " + by); last = out.length - 1; sx = ax; sy = ay; }
        } else { out.push("M" + ax + " " + ay, "L" + bx + " " + by); last = out.length - 1; sx = ax; sy = ay; }
        ex = bx; ey = by;
      };
      return { seg, out };
    }
    function grid() {
      const cs = Math.max(W < 700 ? 8 : 6, W / 120, H / 220), nx = Math.ceil(W / cs), ny = Math.ceil(H / cs);
      const xs = new Float32Array(nx + 1), ys = new Float32Array(ny + 1);
      for (let i = 0; i <= nx; i++) xs[i] = Math.min(W, i * cs);
      for (let j = 0; j <= ny; j++) ys[j] = Math.min(H, j * cs);
      const G = new Float32Array((nx + 1) * (ny + 1)), f = SC.field;
      for (let j = 0; j <= ny; j++) for (let i = 0; i <= nx; i++) G[j * (nx + 1) + i] = f(xs[i], ys[j]);
      /* remap to 0..1 over the grid, so every scene starts cutting on the first frame and ends on the last */
      let lo = Infinity, hi = -Infinity;
      for (let k = 0; k < G.length; k++) { const g = G[k]; if (g < lo) lo = g; if (g > hi) hi = g; }
      if (hi - lo > 1e-6) { const s = 1 / (hi - lo); for (let k = 0; k < G.length; k++) G[k] = (G[k] - lo) * s; }
      /* once per switch: each cell's and each row's corner min/max, and the rounded grid lines */
      const n1 = nx + 1, CMIN = new Float32Array(nx * ny), CMAX = new Float32Array(nx * ny), RMIN = new Float32Array(ny), RMAX = new Float32Array(ny);
      for (let j = 0; j < ny; j++) {
        let rmn = Infinity, rmx = -Infinity;
        for (let i = 0; i < nx; i++) {
          const a = G[j * n1 + i], b = G[j * n1 + i + 1], c = G[(j + 1) * n1 + i + 1], d = G[(j + 1) * n1 + i];
          const mn = Math.min(a, b, c, d), mx = Math.max(a, b, c, d), k = j * nx + i;
          CMIN[k] = mn; CMAX[k] = mx; if (mn < rmn) rmn = mn; if (mx > rmx) rmx = mx;
        }
        RMIN[j] = rmn; RMAX[j] = rmx;
      }
      const xr = new Float32Array(nx + 1), yr = new Float32Array(ny + 1);
      for (let i = 0; i <= nx; i++) xr[i] = r1(xs[i]);
      for (let j = 0; j <= ny; j++) yr[j] = r1(ys[j]);
      Object.assign(VT, { G, nx, ny, xs, ys, xr, yr, lo, hi, CMIN, CMAX, RMIN, RMAX });
    }
    /* marching squares: the still-old region as row runs of whole cells plus the partial cells along
       the contour (all clockwise, so they union under nonzero); the seam is the contour itself */
    function contour(q, sg) {
      const { G, nx, ny, xs, ys, xr, yr, CMIN, CMAX, RMIN, RMAX } = VT, n1 = nx + 1, clip = [], P = [[0, 0, 0], [0, 0, 0], [0, 0, 0], [0, 0, 0]], pts = [];
      const sm = seamer(), seg = sm.seg, up = sg > 0;
      for (let j = 0; j < ny; j++) {
        const y0 = ys[j], y1 = ys[j + 1], ry0 = yr[j], ry1 = yr[j + 1]; let run = -1;
        /* a row wholly past or wholly before the threshold: skip it, or one rectangle */
        if (up ? RMAX[j] <= q : RMIN[j] >= q) continue;
        if (up ? RMIN[j] > q : RMAX[j] < q) { clip.push("M" + xr[0] + " " + ry0 + "H" + xr[nx] + "V" + ry1 + "H" + xr[0] + "Z"); continue; }
        const flush = (i) => { if (run >= 0) { clip.push("M" + xr[run] + " " + ry0 + "H" + xr[i] + "V" + ry1 + "H" + xr[run] + "Z"); run = -1; } };
        for (let i = 0; i < nx; i++) {
          const kc = j * nx + i;
          /* only cells whose corners straddle the threshold are marched */
          if (up ? CMIN[kc] > q : CMAX[kc] < q) { if (run < 0) run = i; continue; }
          flush(i);
          if (up ? CMAX[kc] <= q : CMIN[kc] >= q) continue;
          const a = sg * (G[j * n1 + i] - q), b = sg * (G[j * n1 + i + 1] - q), c = sg * (G[(j + 1) * n1 + i + 1] - q), d = sg * (G[(j + 1) * n1 + i] - q);
          const code = (a > 0) | ((b > 0) << 1) | ((c > 0) << 2) | ((d > 0) << 3);
          if (code === 15) { if (run < 0) run = i; continue; }
          if (!code) continue;
          const x0 = xs[i], x1 = xs[i + 1];
          P[0][0] = x0; P[0][1] = y0; P[0][2] = a; P[1][0] = x1; P[1][1] = y0; P[1][2] = b;
          P[2][0] = x1; P[2][1] = y1; P[2][2] = c; P[3][0] = x0; P[3][1] = y1; P[3][2] = d;
          pts.length = 0;
          for (let k = 0; k < 4; k++) {
            const A = P[k], B = P[(k + 1) & 3], ia = A[2] > 0;
            if (ia) pts.push(A[0], A[1], 0);
            if (ia !== B[2] > 0) { const t = A[2] / (A[2] - B[2]); pts.push(A[0] + (B[0] - A[0]) * t, A[1] + (B[1] - A[1]) * t, 1); }
          }
          const m = pts.length / 3;
          for (let k = 0; k < m; k++) {
            const k2 = (k + 1) % m, ax = r1(pts[k * 3]), ay = r1(pts[k * 3 + 1]);
            clip.push((k ? "L" : "M") + ax + " " + ay);
            if (pts[k * 3 + 2] && pts[k2 * 3 + 2]) seg(ax, ay, r1(pts[k2 * 3]), r1(pts[k2 * 3 + 1]));
          }
          clip.push("Z");
        }
        flush(nx);
      }
      return { clip: clip.join(""), seam: sm.out.join("") };
    }
    /* VITRUM: whole panes, each by its own time */
    function panesPath(q, sg) {
      const P = SC.panes, old = (p) => !!p && sg * (p.t - q) > 0, clip = [], sm = seamer();
      for (const p of P) {
        if (!old(p)) continue;
        clip.push(p.d);
        const n = p.poly.length;
        for (let k = 0; k < n; k++) {
          const A = p.poly[k]; if (A.l < 0 || old(P[A.l])) continue;
          const B = p.poly[(k + 1) % n]; sm.seg(r1(A.x), r1(A.y), r1(B.x), r1(B.y));
        }
      }
      return { clip: clip.join(""), seam: sm.out.join("") };
    }
    function paintCut(q) {
      let o;
      if (VT.u <= 0) o = null;
      else if (VT.u >= 1) o = { clip: "", seam: "" };
      else { const sg = VT.newNight ? 1 : -1; o = F.scene === 2 && SC.panes ? panesPath(q, sg) : contour(q, sg); }
      /* clip and seam from the same strings, in the same frame; each written only when it changed */
      VT.o = o; vtCss();
      setD(VT.line, o ? o.seam : "");
      const u = VT.u, env = u > 0 && u < 1 ? 0.9 * clamp(Math.min(u / 0.15, (1 - u) / 0.15)) : 0;
      /* V INCENSUM: a soft blurred stroke under the seam, the edge as smoke */
      if (VT.smoke) {
        const a = F.scene === 5 ? env : 0;
        setOp(VT.smoke, a / 0.9 * 0.25);
        setD(VT.smoke, a > 0 && o ? o.seam : "");
      }
      if (VT.nav) {
        const a = F.scene === 4 ? env : 0;
        setOp(VT.nav, a);
        setD(VT.nav, a > 0 ? navFrames() : "");
      }
      /* VI ECLIPSIS: the sun at C, the moon sliding from M0 onto it over the first half */
      if (VT.ecl) {
        const a = F.scene === 6 && SC.C ? env : 0;
        setOp(VT.ecl, a);
        if (a > 0) {
          const k = clamp(u / 0.5), mx = SC.M0.x + (SC.C.x - SC.M0.x) * k, my = SC.M0.y + (SC.C.y - SC.M0.y) * k;
          setD(VT.sun, circ(SC.C.x, SC.C.y, SC.Rs));
          setD(VT.moon, circ(mx, my, SC.Rs));
        } else { setD(VT.sun, ""); setD(VT.moon, ""); }
      }
      /* I CAMPANA: two rings trailing just inside the contour, a struck bell */
      if (VT.bell) {
        const a = F.scene === 1 && SC.O ? env : 0, R = (VT.lo + q * (VT.hi - VT.lo)) * SC.Rmax * 1.02;
        VT.bell.forEach((p, i) => {
          setOp(p, a * (i ? 0.3 : 0.55));
          setD(p, a > 0 ? circ(SC.O.x, SC.O.y, R - (i ? 14 : 6)) : "");
        });
      }
    }
    const setD = (el, d) => { if (el._d !== d) { el._d = d; el.setAttribute("d", d); } };
    const setOp = (el, a) => { const s = String(Math.round(a * 1000) / 1000); if (el._o !== s) { el._o = s; el.style.opacity = s; } };
    const circ = (x, y, r) => r > 0 ? `M${r1(x - r)} ${r1(y)}a${r1(r)} ${r1(r)} 0 1 0 ${r1(2 * r)} 0a${r1(r)} ${r1(r)} 0 1 0 ${r1(-2 * r)} 0Z` : "";
    /* each bay: a pointed arch (two arcs meeting at the apex) with its column edges to the floor,
       and the oculus under the apex */
    function navFrames() {
      if (VT.navD) return VT.navD;
      const { cols, CW, HW, YA, AH, YO, RO } = SC.nav, hw = HW * CW * 0.5, YS = YA + AH, R = (hw * hw + AH * AH) / (2 * hw), d = [];
      for (let c = 0; c < cols; c++) {
        const xc = (c + 0.5) * CW, xl = xc - hw, xr = xc + hw;
        d.push(`M${r1(xl)} ${r1(H)}L${r1(xl)} ${r1(YS)}A${r1(R)} ${r1(R)} 0 0 1 ${r1(xc)} ${r1(YA)}A${r1(R)} ${r1(R)} 0 0 1 ${r1(xr)} ${r1(YS)}L${r1(xr)} ${r1(H)}`);
        d.push(`M${r1(xc - RO)} ${r1(YO)}a${r1(RO)} ${r1(RO)} 0 1 0 ${r1(2 * RO)} 0a${r1(RO)} ${r1(RO)} 0 1 0 ${r1(-2 * RO)} 0`);
      }
      return (VT.navD = d.join(""));
    }
    const METB = new Float32Array(56);

    /* nothing to draw this frame: clear once if it holds something, otherwise leave it alone */
    function drawFx(f, now, on) {
      if (!on && !fxHas) return;
      fgl.viewport(0, 0, cvF.width, cvF.height);
      fgl.clearColor(0, 0, 0, 0); fgl.clear(fgl.COLOR_BUFFER_BIT);
      fxHas = on;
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
    function emit(f, df) {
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

    /* ------------------------------------------------------------------ the loop
       It runs only while something moves: a fade, the hand's dust, a meteor, or one frame to settle. */
    /* render scale follows this machine: a fade that dropped frames makes the next one lighter */
    function adapt() {
      if (dts.length < 12) { dts = []; return; }
      const s = dts.slice().sort((a, b) => a - b), p90 = s[Math.floor(s.length * 0.9)];
      dts = [];
      let n = RS;
      if (p90 > 21 && RS > 1) n = Math.max(1, RS - 0.25);
      else if (p90 < 12.5 && RS < RSMAX) n = Math.min(RSMAX, RS + 0.25);
      if (n !== RS) { RS = n; RSF = Math.min(RS, 1.25); sizeCanvases(); }
    }
    function kick() { if (!raf && ready && !document.hidden) raf = requestAnimationFrame(frame); }
    /* one clock for everything: performance.now(), the same one aim() starts the switch on, so a full
       switch takes exactly DUR whatever the display rate */
    function frame() {
      const now = performance.now();
      raf = 0;
      if (!ready || document.hidden) { lastNow = 0; return; }
      const dt = Math.min(0.05, Math.max(0.001, (now - (lastNow || now)) / 1000)); lastNow = now;
      let moved = false, ended = false;
      if (wantAdapt) { wantAdapt = false; if (!F.active) adapt(); } /* resize before drawing: no empty frame */
      if (F.active && VT.vt) {
        const p = (now - F.t0) / F.dur;
        VT.u = VT.u0 + (VT.ut - VT.u0) * ease(p);
        moved = true; dts.push(dt * 1000);
        if (p >= 1) { VT.u = VT.ut; F.active = false; ended = true; }
        F.v = VT.newNight ? VT.u : 1 - VT.u;
      } else if (F.active) F.active = false;
      const horo = F.scene === 3, v = F.v, f = horo ? UI.wipe(v) : v, inVT = !!VT.vt;
      if (horo) {
        const df = f - lastF; omega = moved ? df * TAU / dt : omega * 0.8;
        if (moved) emit(f, df);
      }
      lastF = f;
      stepParts(dt);
      const rp = (now - F.ring) / 1700, ringOn = horo && rp >= 0 && rp < 1;
      if (ringOn) { const e = 1 - Math.pow(1 - rp, 2); S.ringR = S.R * 1.08 + e * Math.hypot(W, H) * 0.95; S.ringA = 0.7 * Math.pow(1 - rp, 1.3) * Math.min(1, rp * 12); S.ringW = 3 + 22 * rp; S.ringAmp = 8 * Math.pow(1 - rp, 2); }
      else { S.ringR = 0; S.ringA = 0; S.ringW = 1; S.ringAmp = 0; }
      S.th = f * TAU;
      if (inVT && (moved || dirty)) paintCut(f);
      let meteorOn = false;
      if (inVT && horo) {
        meteorOn = meteors.some((m) => now >= m.t && now - m.t < m.life * 1000);
        if (moved || ringOn || dirty || meteorOn || ringOn !== S.wasRing) drawHoro(v, f, now);
        dirty = false;
      } else if (dirty) { const n = inVT ? (VT.newNight ? 1 : 0) : v >= 0.5 ? 1 : 0; drawSingle(n, n); dirty = false; }
      S.wasRing = ringOn;
      const fxOn = horo && ((f > 0.0005 && f < 0.9995 && (F.active || (inVT && VT.hold !== null))) || ringOn || parts.length > 0);
      if (fxOn || lastFxDrawn || fxDirty) { drawFx(f, now, fxOn); lastFxDrawn = fxOn; fxDirty = false; }
      if (ended) endVT();
      if (ended && !ringOn) wantAdapt = true; else if (ended) setTimeout(() => { wantAdapt = true; kick(); }, 1800);
      if (F.active || ringOn || meteorOn || parts.length || lastFxDrawn || fxDirty || dirty || wantAdapt) kick();
    }
    const DUR = 3000; /* every scene runs 3 s for a full switch */
    const reduced = () => matchMedia("(prefers-reduced-motion: reduce)").matches;
    /* run (or turn around) the switch toward u target; u: 0 = all old snapshot, 1 = all new page */
    function aim(ut) {
      const now = performance.now();
      VT.u0 = VT.u; VT.ut = ut;
      F.dir = (ut > VT.u0 ? 1 : -1) * (VT.newNight ? 1 : -1); F.level = 6; F.ring = -1e9;
      F.dur = DUR * Math.max(0.3, Math.abs(ut - VT.u0)); F.t0 = now; F.active = true;
      if (F.scene === 3) planMeteors(now);
      kick();
    }
    function endVT() {
      const vt = VT.vt; if (!vt) return;
      if (VT.ut === 0) {
        /* turned back before it finished: the page returns to the old theme under the whole old snapshot */
        const old = VT.newNight ? 0 : 1, th = TH();
        if (th) { th.apply(old); if (th.sync) th.sync(old); }
        F.v = old; try { drawSingle(old, old); } catch (e) { /* the snapshot still covers it */ }
      }
      try { vt.skipTransition(); } catch (e) { cleanVT(); }
    }
    /* the page scrolls during a switch: the old snapshot, its clip (local to it), the seam and the fx canvas ride up by dy */
    VT.dy = 0; VT.o = null;
    function vtCss() {
      if (!VT.style) return;
      const o = VT.o, t = `transform:translateY(${-VT.dy}px)`;
      const css = `html.x-vt::view-transition-old(root){${t}${o ? `;clip-path:${o.clip ? `path("${o.clip}")` : "inset(0 0 100% 0)"}` : ""}}`;
      if (css !== VT.css) { VT.css = css; VT.style.textContent = css; }
      const tr = VT.dy ? `translateY(${-VT.dy}px)` : "";
      if (tr !== VT.tf) {
        VT.tf = tr;
        if (VT.seam) VT.seam.style.transform = tr;
        if (cvF) cvF.style.transform = tr;
      }
    }
    function onVTScroll() { if (!VT.vt) return; VT.dy = window.scrollY - VT.y0; vtCss(); }
    /* a press on the switch mid-transition turns it around from where it is */
    function reverseVT() { if (!VT.vt || VT.hold !== null) return; aim(VT.ut === 1 ? 0 : 1); }
    function onVTDown(e) {
      const r = VT.tr; if (!VT.vt || !r) return;
      if (e.clientX >= r.left && e.clientX <= r.right && e.clientY >= r.top && e.clientY <= r.bottom) {
        VT.swallow = true; reverseVT();
      }
    }
    function onVTClick(e) { if (!VT.swallow) return; VT.swallow = false; e.preventDefault(); e.stopPropagation(); }
    function lockScroll() {
      VT.y0 = window.scrollY; VT.dy = 0; VT.swallow = false;
      const dn = document.getElementById("dn"); VT.tr = dn ? dn.getBoundingClientRect() : null;
      addEventListener("scroll", onVTScroll, { passive: true });
      document.addEventListener("pointerdown", onVTDown, true);
    }
    function unlockScroll() {
      removeEventListener("scroll", onVTScroll, { passive: true });
      document.removeEventListener("pointerdown", onVTDown, true);
      VT.dy = 0; VT.o = null;
      if (VT.seam) VT.seam.style.transform = "";
      if (cvF) cvF.style.transform = "";
      VT.tf = "";
    }
    function cleanVT() {
      clearTimeout(VT.safety);
      unlockScroll();
      VT.vt = null; VT.hold = null; F.active = false;
      root.classList.remove("x-vt");
      F.v = root.classList.contains("x-night") ? 1 : 0;
      if (VT.style) { VT.style.textContent = ""; VT.css = ""; }
      if (VT.line) setD(VT.line, "");
      if (VT.smoke) { setD(VT.smoke, ""); setOp(VT.smoke, 0); }
      if (VT.nav) { setD(VT.nav, ""); setOp(VT.nav, 0); }
      if (VT.ecl) { setD(VT.sun, ""); setD(VT.moon, ""); setOp(VT.ecl, 0); }
      if (VT.bell) VT.bell.forEach((p) => { setD(p, ""); setOp(p, 0); });
      const th = TH(); if (th && th.sync) th.sync(F.v >= 0.5 ? 1 : 0);
      dirty = fxDirty = true; kick();
    }
    function toggle(night, hold) {
      const th = TH();
      if (!ready || !th) return false;
      if (VT.vt) {
        if (VT.hold !== null) return false;
        aim(night === VT.newNight ? 1 : 0);
        return true;
      }
      const to = night ? 1 : 0;
      /* reduced motion: a cut; the photo follows here, the page through its own (instant) path */
      if (reduced() && hold == null) { F.v = to; dirty = true; kick(); return false; }
      const cur = root.classList.contains("x-night") ? 1 : 0;
      if (cur === to && hold == null) { if (th.sync) th.sync(to); F.v = to; return true; }
      try {
        setupScene(F.scene); grid();
        VT.newNight = !!night; VT.u = 0; VT.u0 = 0; VT.ut = 1; VT.hold = hold == null ? null : clamp(hold);
        VT.style.textContent = ""; VT.css = ""; setD(VT.line, ""); VT.navD = "";
        F.v = cur; parts = []; meteors = [];
        root.classList.add("x-vt");
        lockScroll();
        const vt = document.startViewTransition(() => {
          th.apply(to); if (th.sync) th.sync(to);
          if (F.scene !== 3) drawSingle(to, to);
        });
        VT.vt = vt;
        vt.ready.then(() => {
          if (VT.vt !== vt) return;
          if (VT.hold !== null) {
            VT.u = VT.hold; F.v = VT.newNight ? VT.u : 1 - VT.u; F.active = false; F.dir = VT.newNight ? 1 : -1;
            if (F.scene === 3) planMeteors(performance.now() - DUR * VT.u);
            dirty = fxDirty = true; kick();
          } else aim(1);
          VT.safety = setTimeout(function check() { if (VT.vt !== vt || VT.hold !== null) return; if (performance.now() - F.t0 > F.dur + 2000) endVT(); else VT.safety = setTimeout(check, 1000); }, DUR + 2000);
        }, () => { if (VT.vt === vt) { th.apply(to); if (th.sync) th.sync(to); cleanVT(); } });
        vt.finished.then(() => { if (VT.vt === vt) cleanVT(); }, () => { if (VT.vt === vt) cleanVT(); });
        return true;
      } catch (e) {
        unlockScroll();
        root.classList.remove("x-vt"); VT.vt = null; VT.hold = null;
        F.v = to; dirty = true; kick();
        return false;
      }
    }
    /* one scene per page load, never the same as the last load in this tab (?fx=1..6 picks one) */
    function pickScene() {
      let last = 0, sc = 0;
      try { last = parseInt(sessionStorage.getItem("shima-fx"), 10) || 0; } catch (e) { last = 0; }
      const q = parseInt(new URLSearchParams(location.search).get("fx"), 10);
      if (q >= 1 && q <= 6) sc = q;
      else do { sc = 1 + Math.floor(Math.random() * 6); } while (sc === last);
      try { sessionStorage.setItem("shima-fx", String(sc)); } catch (e) { /* storage blocked: still random */ }
      return sc;
    }
    const loaded = (img) => (img.complete && img.naturalWidth ? Promise.resolve() : new Promise((res, rej) => {
      img.addEventListener("load", res, { once: true }); img.addEventListener("error", rej, { once: true });
    }));
    function off() {
      ready = false; if (raf) cancelAnimationFrame(raf); raf = 0;
      if (VT.vt) { const vt = VT.vt; VT.ut = 1; try { vt.skipTransition(); } catch (e) { /* already done */ } cleanVT(); }
      F.active = false;
      root.classList.remove("x-fx", "x-vt");
    }

    function run() {
      cvB = document.getElementById("gl"); cvF = document.getElementById("glfx");
      imgD = document.getElementById("hero-img"); imgN = document.getElementById("hero-img-night");
      if (!cvB || !cvF || !imgD || !imgN) return;
      /* no View Transitions (Safari before 18, older browsers): the page keeps its plain fade */
      if (typeof document.startViewTransition !== "function") return;
      /* no WebGL, or a shader that will not build: say nothing, the page keeps its plain fade */
      try {
        gl = cvB.getContext("webgl", { alpha: false, antialias: false, depth: false, stencil: false, premultipliedAlpha: true, powerPreference: "high-performance" });
        fgl = cvF.getContext("webgl", { alpha: true, antialias: false, depth: false, stencil: false, premultipliedAlpha: true });
        if (!gl || !fgl) return;
        maxTex = Math.min(8192, gl.getParameter(gl.MAX_TEXTURE_SIZE));
        PB = program(gl, VS, FS_Q); PS = program(gl, VS, FS_SKY); PF = program(fgl, VS, FS_FX); PP = program(fgl, VS_P, FS_P);
        quadB = quad(gl); quadF = quad(fgl); ptsBuf = fgl.createBuffer();
      } catch (e) { return; }
      F.scene = pickScene();
      /* the clip rule, rewritten each frame, and the gold seam that rides on the contour */
      VT.style = document.createElement("style"); VT.style.id = "vtclip"; document.head.appendChild(VT.style);
      /* the transition's pseudo-elements never take a press, so the switch stays live mid-transition */
      const vtpe = document.createElement("style"); vtpe.id = "vtpe";
      vtpe.textContent = "::view-transition, ::view-transition-group(*), ::view-transition-image-pair(*), ::view-transition-old(*), ::view-transition-new(*) { pointer-events: none; }";
      document.head.appendChild(vtpe);
      document.addEventListener("click", onVTClick, true);
      const NS = "http://www.w3.org/2000/svg";
      VT.seam = document.createElementNS(NS, "svg"); VT.seam.id = "x-seam"; VT.seam.setAttribute("aria-hidden", "true");
      /* V INCENSUM: the blur, and the smoke path first so it sits under the seam */
      const defs = document.createElementNS(NS, "defs"), flt = document.createElementNS(NS, "filter"), blur = document.createElementNS(NS, "feGaussianBlur");
      flt.id = "x-smoke"; flt.setAttribute("x", "-20%"); flt.setAttribute("y", "-20%"); flt.setAttribute("width", "140%"); flt.setAttribute("height", "140%");
      blur.setAttribute("stdDeviation", "4"); flt.appendChild(blur); defs.appendChild(flt); VT.seam.appendChild(defs);
      VT.smoke = document.createElementNS(NS, "path");
      VT.smoke.style.cssText = "stroke:#e0b25a;stroke-width:10px;opacity:0;filter:url(#x-smoke)";
      VT.seam.appendChild(VT.smoke);
      VT.line = document.createElementNS(NS, "path"); VT.seam.appendChild(VT.line);
      /* IV NAVIS: the lancet frames, drawn over the cut while Navis runs */
      VT.nav = document.createElementNS(NS, "path");
      VT.nav.style.cssText = "stroke:#e0b25a;stroke-width:1.5px;opacity:0";
      VT.seam.appendChild(VT.nav);
      /* VI ECLIPSIS: sun ring and dark moon disc with a gold rim */
      VT.ecl = document.createElementNS(NS, "g"); VT.ecl.style.opacity = "0";
      VT.sun = document.createElementNS(NS, "path"); VT.sun.style.cssText = "stroke:#e0b25a;stroke-width:1.5px";
      VT.moon = document.createElementNS(NS, "path"); VT.moon.style.cssText = "fill:#14120f;fill-opacity:.85;stroke:#e0b25a;stroke-width:1.5px";
      VT.ecl.appendChild(VT.sun); VT.ecl.appendChild(VT.moon);
      VT.seam.appendChild(VT.ecl);
      /* I CAMPANA: two thin concentric rings behind the edge */
      VT.bell = [6, 14].map(() => { const p = document.createElementNS(NS, "path"); p.style.cssText = "stroke:#e0b25a;stroke-width:1px;opacity:0"; VT.seam.appendChild(p); return p; });
      document.body.appendChild(VT.seam);
      imgN.loading = "eager";
      Promise.all([imgD, imgN].map(loaded)).then(() => {
        F.v = root.classList.contains("x-night") ? 1 : 0;
        try { init(); toScreen(); drawSprites(F.v, F.v, 0, F.v >= 0.5 ? 1 : 0); dirty = false; } catch (e) { return; }
        ready = true;
        root.classList.add("x-fx");
        /* ?fx=N&p=0..1 : a still of the switch toward the other theme, held at p */
        const qs = new URLSearchParams(location.search), hp = parseFloat(qs.get("p"));
        if (qs.get("p") !== null && hp >= 0 && hp <= 1) requestAnimationFrame(() => toggle(F.v < 0.5, hp));
        /* the scene's name rides on the switch, for screen readers and as its tooltip */
        const dn = document.getElementById("dn"), name = ROMANS[F.scene] + " " + NAMES[F.scene];
        const put = () => { if (!dn) return; dn.title = name; dn.setAttribute("aria-description", name); };
        put(); document.addEventListener("shima:lang", put);
        let rt = 0;
        addEventListener("resize", () => { clearTimeout(rt); rt = setTimeout(() => { if (!ready) return; if (innerWidth === W && innerHeight === H) return; init(); kick(); }, 150); });
        document.addEventListener("visibilitychange", () => { if (document.hidden) { if (raf) cancelAnimationFrame(raf); raf = 0; lastNow = 0; } else kick(); });
        cvB.addEventListener("webglcontextlost", (e) => { e.preventDefault(); off(); });
      }).catch(() => { /* a picture failed: keep the plain fade */ });
    }
    return { run, toggle, F };
  })();

  window.ShimaFX = { go: SCENE.toggle };
  SCENE.run();
})();
