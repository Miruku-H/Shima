/* ===== Shima island engine ===== */
(function () {
  var motion = window.matchMedia("(prefers-reduced-motion: reduce)");
  var RM = motion.matches;
  motion.addEventListener("change", function () {
    RM = motion.matches;
    if (RM) {
      Island.all.forEach(function (island) { if (island.views.music) island.views.music.pause(); });
      Loop.springs.forEach(function (spring) { spring.snap(spring.t); });
      Loop.wake();
    }
  });
  var SUB = 1 / 240;
  function utcOffset(d) {
    var offset = -d.getTimezoneOffset(), mins = Math.abs(offset);
    return "UTC" + (offset >= 0 ? "+" : "−") + pad2(Math.floor(mins / 60)) + ":" + pad2(mins % 60);
  }
  function lng() { return (document.documentElement.lang || "en").indexOf("zh") === 0 ? "zh" : "en"; }
  function h(tag, cls, html) { var e = document.createElement(tag); if (cls) e.className = cls; if (html != null) e.innerHTML = html; return e; }
  function clamp(v, a, b) { return Math.max(a, Math.min(b, v)); }
  function lerp(a, b, t) { return a + (b - a) * t; }
  /* ---------- shared loop ---------- */
  var Loop = { springs: [], clients: [], on: false, last: 0, acc: 0 };
  Loop.wake = function () { if (Loop.on) return; Loop.on = true; Loop.last = performance.now(); Loop.acc = 0; requestAnimationFrame(Loop.tick); };
  Loop.paint = function () { for (var i = 0; i < Loop.clients.length; i++) Loop.clients[i](); };
  Loop.tick = function (ts) {
    var dt = Math.min(0.064, Math.max(0, (ts - Loop.last) / 1000)), S = Loop.springs, i, n = 0, any = false;
    Loop.last = ts; Loop.acc += dt;
    while (Loop.acc >= SUB && n < 64) { for (i = 0; i < S.length; i++) if (!S[i].rest) S[i].step(SUB); Loop.acc -= SUB; n++; }
    for (i = 0; i < S.length; i++) if (!S[i].rest) { S[i].settle(); if (!S[i].rest) any = true; }
    Loop.paint();
    if (any) requestAnimationFrame(Loop.tick); else Loop.on = false;
  };
  /* ---------- spring: semi-implicit Euler, mass 1 ---------- */
  function Spring(x, k, d, restScale) { this.x = this.t = x; this.v = 0; this.k = k || 300; this.d = d || 25; this.rs = restScale || 1; this.rest = true; Loop.springs.push(this); }
  Spring.prototype.configure = function (k, d) { this.k = k; this.d = d; return this; };
  Spring.prototype.step = function (dt) { this.v += (this.k * (this.t - this.x) - this.d * this.v) * dt; this.x += this.v * dt; };
  Spring.prototype.settle = function () { if (Math.abs(this.x - this.t) < 0.01 * this.rs && Math.abs(this.v) < 0.05 * this.rs) { this.x = this.t; this.v = 0; this.rest = true; } };
  Spring.prototype.snap = function (t) { this.x = this.t = t; this.v = 0; this.rest = true; return this; };
  Spring.prototype.setTarget = function (t) {
    if (RM) { this.snap(t); Loop.wake(); return this; }
    if (this.v * (t - this.x) < 0) this.v *= 0.3;
    this.t = t; this.rest = false; Loop.wake(); return this;
  };
  Spring.prototype.impulse = function (v) { if (RM) return this; this.v += v; this.rest = false; Loop.wake(); return this; };
  /* ---------- Pulse: one shared spectrum simulator for every bar set (after AudioPulse.cs + SpectrumBars.cs) ----------
     6 bands (<=120, 300, 700, 1600, 4000, 10000 Hz), one update per 1024-sample FFT at 48 kHz (~21 ms, ~47 Hz):
     target = clamp(mag / bandPeak * 2.2, 0, 1) ^ 0.7, smoothed with rise 0.62 / fall 0.17. Rendered every rAF frame. */
  var Pulse = (function () {
    var DT = 1024 / 48000, BEAT0 = 60 / 112, NB = 6, HMIN = 3, HMAX = 16, RISE = 0.62, FALL = 0.17;
    var STATIC = [0.22, 0.34, 0.26, 0.3, 0.16, 0.2];
    var list = [], raf = 0, last = 0, acc = 0, seedN = 0, io = null;
    function rng(seed) { var s = (seed >>> 0) || 0x9e3779b9; return function () { s ^= s << 13; s >>>= 0; s ^= s >>> 17; s ^= s << 5; s >>>= 0; return s / 4294967296; }; }
    if ("IntersectionObserver" in window) {
      io = new IntersectionObserver(function (es) {
        es.forEach(function (e) { for (var i = 0; i < list.length; i++) if (list[i].box === e.target) list[i].seen = e.isIntersecting; });
        wake();
      });
    }
    function live(p) { return p.seen && (!p.active || p.active()) && (p.playing || !p.idle); }
    /* one synthetic FFT frame: kick, snare on 2 & 4, closed hats on 8ths, wandering melody, a little noise */
    function synth(p) {
      var r = p.r, t = p.t, B = p.beat, m = p.mag;
      var b = t / B, bi = Math.floor(b), ph = (b - bi) * B, bar = bi % 4;
      if (bi !== p.lastBeat) { p.lastBeat = bi; p.kickA = 0.85 + 0.3 * r(); p.snA = 0.8 + 0.35 * r(); p.ghost = r() < 0.18; }
      var e8 = Math.floor(t / (B / 2)), ph8 = t - e8 * (B / 2);
      if (e8 !== p.last8) { p.last8 = e8; p.hatA = r() < 0.08 ? 0 : (e8 % 2 ? 0.55 : 0.8) * (0.75 + 0.5 * r()); }
      var kick = p.kickA * Math.exp(-ph / 0.09);
      var snare = (bar === 1 || bar === 3) ? p.snA * Math.exp(-ph / 0.11) : 0;
      /* an occasional ghost kick on the "and" of 4 keeps it from looping exactly */
      if (p.ghost && bar === 3 && ph > B / 2) kick += 0.45 * Math.exp(-(ph - B / 2) / 0.07);
      var hat = p.hatA * Math.exp(-ph8 / 0.04);
      for (var k = 1; k <= 3; k++) {
        if (r() < 0.035) p.melT[k] = 0.05 + 0.32 * r() * r() + (r() < 0.25 ? 0.18 : 0);
        p.mel[k] += (p.melT[k] - p.mel[k]) * (p.melT[k] > p.mel[k] ? 0.35 : 0.06);
      }
      m[0] = kick * 1.0 + 0.06 + 0.05 * p.mel[1];
      m[1] = kick * 0.72 + snare * 0.22 + p.mel[1] * 0.9;
      m[2] = kick * 0.14 + snare * 0.8 + p.mel[2];
      m[3] = snare * 0.88 + p.mel[3] * 0.85 + hat * 0.12;
      m[4] = snare * 0.62 + hat * 0.66 + p.mel[3] * 0.15;
      m[5] = snare * 0.34 + hat * 0.95;
      for (var j = 0; j < NB; j++) m[j] = Math.max(0, m[j] + (r() - 0.5) * 0.06 + r() * 0.03);
    }
    function update(p) {
      var anyUp = false;
      if (p.playing) { p.t += DT; synth(p); }
      for (var i = 0; i < NB; i++) {
        var tgt = 0;
        if (p.playing) {
          p.peak[i] = Math.max(p.mag[i], p.peak[i] * 0.9985, 0.35);
          tgt = Math.pow(clamp(p.mag[i] / p.peak[i] * 2.2, 0, 1), 0.7);
        }
        p.v[i] += (tgt - p.v[i]) * (tgt > p.v[i] ? RISE : FALL);
        if (p.v[i] > 0.002) anyUp = true; else if (!p.playing) p.v[i] = 0;
      }
      p.idle = !p.playing && !anyUp;
    }
    function draw(p) {
      for (var i = 0; i < NB; i++) {
        var hh = HMIN + (HMAX - HMIN) * clamp(p.v[i], 0, 1), q = Math.round(hh * 4) / 4;
        if (q !== p.h[i]) { p.h[i] = q; p.bars[i].style.height = q + "px"; }
      }
    }
    function frame(ts) {
      raf = 0;
      var dt = Math.min(0.1, Math.max(0, (ts - last) / 1000)), any = false;
      last = ts; acc += dt;
      var n = 0;
      while (acc >= DT && n < 8) { list.forEach(function (p) { if (live(p)) update(p); }); acc -= DT; n++; }
      if (n === 8) acc = 0;
      list.forEach(function (p) { if (live(p)) { draw(p); any = true; } });
      if (!RM && any && !document.hidden) raf = requestAnimationFrame(frame);
    }
    function wake() {
      if (RM || raf || document.hidden) return;
      for (var i = 0; i < list.length; i++) if (live(list[i])) { last = performance.now(); acc = 0; raf = requestAnimationFrame(frame); return; }
    }
    document.addEventListener("visibilitychange", function () {
      if (document.hidden) { if (raf) cancelAnimationFrame(raf); raf = 0; } else wake();
    });
    return {
      /* bars: the six <i>; box: their container (watched for visibility); active: optional "is it on screen in its island" check */
      add: function (bars, box, active) {
        var r = rng((++seedN * 2654435761) ^ Math.floor(Math.random() * 4294967296));
        var p = { bars: bars.slice(0, NB), box: box, active: active || null, r: r, seen: !io, playing: false, idle: true,
          t: r() * BEAT0 * 8, beat: BEAT0 * (0.985 + 0.03 * r()), lastBeat: -1, last8: -1, kickA: 1, snA: 1, hatA: 0.6, ghost: false,
          mag: [0, 0, 0, 0, 0, 0], peak: [1.1, 1.1, 0.9, 0.9, 0.9, 0.9], v: [0, 0, 0, 0, 0, 0], h: [0, 0, 0, 0, 0, 0],
          mel: [0, 0.1, 0.1, 0.1], melT: [0, 0.1, 0.12, 0.08] };
        list.push(p);
        if (io && box) io.observe(box);
        draw(p);
        return {
          play: function (on) {
            p.playing = !!on;
            if (RM) { for (var i = 0; i < NB; i++) p.v[i] = on ? STATIC[i] : 0; draw(p); return; }
            if (on) p.idle = false;
            wake();
          },
          wake: wake
        };
      }
    };
  })();
  /* ---------- G3 squircle path ---------- */
  var X0 = 0.3, R0 = Math.sqrt(1 - X0 * X0);
  var BP = 1 - R0, BS = X0 * X0 / R0, BC = X0 * X0 / Math.pow(R0, 3), BQ = 3 * Math.pow(X0, 4) / Math.pow(R0, 5);
  var A4 = 35 * BP - 15 * BS + 2.5 * BC - BQ / 6, A5 = -84 * BP + 39 * BS - 7 * BC + BQ / 2,
      A6 = 70 * BP - 34 * BS + 6.5 * BC - BQ / 2, A7 = -20 * BP + 10 * BS - 2 * BC + BQ / 6;
  var BLEND = [];
  for (var bi = 1; bi <= 6; bi++) { var bt = bi / 6; BLEND.push([bt * X0, bt * bt * bt * bt * (A4 + A5 * bt + A6 * bt * bt + A7 * bt * bt * bt)]); }
  function f2(n) { return (Math.round(n * 100) / 100).toString(); }
  function g3Path(w, h, r) {
    w = Math.max(w, 1); h = Math.max(h, 1); r = clamp(r, 0, Math.min(w, h) / 2);
    if (r < 0.5) return "M0 0H" + f2(w) + "V" + f2(h) + "H0Z";
    var C = [ /* S, E, e1, n1 */
      [[w - r, 0], [w, r], [1, 0], [0, 1]], [[w, h - r], [w - r, h], [0, 1], [-1, 0]],
      [[r, h], [0, h - r], [-1, 0], [0, -1]], [[0, r], [r, 0], [0, -1], [1, 0]]
    ];
    var d = "M" + f2(r) + " 0", i, j, c, S, E, e, n, p;
    for (i = 0; i < 4; i++) {
      c = C[i]; S = c[0]; E = c[1]; e = c[2]; n = c[3];
      d += "L" + f2(S[0]) + " " + f2(S[1]);
      for (j = 0; j < 6; j++) { p = BLEND[j]; d += "L" + f2(S[0] + r * (p[0] * e[0] + p[1] * n[0])) + " " + f2(S[1] + r * (p[0] * e[1] + p[1] * n[1])); }
      p = BLEND[5];
      d += "A" + f2(r) + " " + f2(r) + " 0 0 1 " + f2(E[0] - r * (p[1] * e[0] + p[0] * n[0])) + " " + f2(E[1] - r * (p[1] * e[1] + p[0] * n[1]));
      for (j = 4; j >= 0; j--) { p = BLEND[j]; d += "L" + f2(E[0] - r * (p[1] * e[0] + p[0] * n[0])) + " " + f2(E[1] - r * (p[1] * e[1] + p[0] * n[1])); }
      d += "L" + f2(E[0]) + " " + f2(E[1]);
    }
    return d + "Z";
  }
  var CLIP = false;
  try { CLIP = !!(window.CSS && CSS.supports && (CSS.supports("clip-path", 'path("M0 0L1 0L1 1Z")') || CSS.supports("-webkit-clip-path", 'path("M0 0L1 0L1 1Z")'))); } catch (e) { CLIP = false; }
  /* web fonts may never arrive (blocked CDN): first render uses fallback fonts; re-measure when fonts land, or after 1.5s regardless */
  function onFonts(fn) {
    var run = function () { try { fn(); } catch (e) { console.error("Shima re-measure", e); } };
    setTimeout(run, 1500);
    try {
      if (document.fonts && document.fonts.ready && document.fonts.ready.then) document.fonts.ready.then(run, function () {});
      if (document.fonts && document.fonts.addEventListener) document.fonts.addEventListener("loadingdone", run);
    } catch (e) { /* FontFaceSet unsupported */ }
  }
  /* ---------- helpers: crossfade + rolling digits ---------- */
  function Fade(el, k, d) {
    var self = this; this.a = el.children[0]; this.b = el.children[1]; this.s = new Spring(1, k, d); this.pend = null;
    this.b.style.opacity = 0;
    Loop.clients.push(function () {
      if (!self.pend) return;
      var x = clamp(self.s.x, 0, 1); self.b.style.opacity = x; self.a.style.opacity = 1 - x;
      if (self.s.rest) { self.pend(self.a); self.a.style.opacity = 1; self.b.style.opacity = 0; self.pend = null; }
    });
  }
  Fade.prototype.set = function (apply, instant) {
    if (instant || RM) { apply(this.a); this.pend = null; this.a.style.opacity = 1; this.b.style.opacity = 0; return; }
    if (this.pend) this.pend(this.a);
    apply(this.b); this.pend = apply; this.s.snap(0); this.s.setTarget(1);
  };
  function Roll(el) { this.el = el; el.classList.add("xi-roll"); this.cells = []; this.str = ""; }
  Roll.prototype.set = function (str) {
    var self = this;
    if (str.length !== this.cells.length) {
      this.el.innerHTML = ""; this.cells = [];
      for (var i = 0; i < str.length; i++) {
        var sp = h("span"), a = h("i"), b = h("i"); a.textContent = str[i]; sp.appendChild(a); sp.appendChild(b); this.el.appendChild(sp);
        this.cells.push(makeCell(sp, a, b, str[i]));
      }
      this.str = str; return;
    }
    for (var j = 0; j < str.length; j++) if (str[j] !== this.cells[j].ch) this.cells[j].go(str[j]);
    this.str = str;
  };
  function makeCell(sp, a, b, ch) {
    var c = { ch: ch, s: new Spring(0, 360, 37.95), nx: null };
    b.style.opacity = 0;
    c.go = function (n) {
      c.ch = n;
      if (RM) { a.textContent = n; return; }
      if (c.nx != null) a.textContent = c.nx;
      c.nx = n; b.textContent = n; c.s.snap(0); c.s.setTarget(1);
    };
    Loop.clients.push(function () {
      if (c.nx == null) return;
      var p = clamp(c.s.x, 0, 1.2), T = 0.82;
      a.style.transform = "translateY(" + (-T * p * 100).toFixed(2) + "%)"; a.style.opacity = 1 - p;
      b.style.transform = "translateY(" + (T * (1 - p) * 100).toFixed(2) + "%)"; b.style.opacity = p;
      if (c.s.rest) { a.textContent = c.nx; a.style.transform = ""; a.style.opacity = 1; b.style.opacity = 0; c.nx = null; }
    });
    return c;
  }
  /* ---------- island ---------- */
  var PR = { /* W k/d, H k/d, R k/d */
    entry: [300, 19, 250, 19, 270, 20], grow: [260, 20, 190, 21, 215, 21], shrink: [200, 25, 270, 23, 240, 23],
    dot2pill: [300, 25, 260, 25, 280, 25], pill2dot: [230, 28, 290, 30, 260, 29], bounce: [260, 20, 220, 20, 220, 20],
    welcome: [68, 13.5, 64, 13.2, 66, 13.4], agy: [300, 31, 300, 31, 300, 31]
  };
  function vh(v) { return v.eh ? (typeof v.eh === "function" ? v.eh() : v.eh) : v.media ? 176 : 140; }
  var OP = { compact: [320, 30], expanded: [200, 28], swap: [480, 36] };
  var DOTW = 68, DOTH = 8;
  function Island(mount, opts) {
    opts = opts || {};
    var self = this;
    this.mount = mount; this.opts = opts; this.top = opts.top != null ? opts.top : 18;
    this.W = new Spring(DOTW, 300, 19, 25); this.H = new Spring(DOTH, 250, 19, 25); this.R = new Spring(4, 270, 20, 25);
    this.Hv = new Spring(1, 320, 26, 0.1); this.L = new Spring(0, 260, 32.25); this.X = new Spring(0, 320, 35.8);
    this.expanded = false; this.dot = !!opts.dot; this.hover = false; this.mode = "dot"; this.tbOn = false; this.visible = true;
    this.theme = opts.theme || "auto"; this.lastL = -1; this.lastD = ""; this.timers = {};
    this.mw = mount.clientWidth || 360;
    Island.all.push(this);
    var root = this.root = h("div", "xi");
    root.innerHTML = '<svg class="xi-svg" aria-hidden="true"><path class="xi-fillp"/><path class="xi-strk"/><path class="xi-ring"/></svg>';
    this.svg = root.firstChild; this.paths = [].slice.call(this.svg.childNodes);
    var hb = this.hb = h("div", "xi-hb"); hb.tabIndex = 0; hb.setAttribute("role", "group"); hb.setAttribute("aria-roledescription", "island");
    var clip = this.clip = h("div", "xi-clip"), inn = h("div", "xi-in");
    clip.appendChild(inn); hb.appendChild(clip); root.appendChild(hb);
    /* views */
    this.views = {}; this.order = [];
    (opts.views || ["music", "weather", "clock", "battery"]).forEach(function (id) {
      var make = Island.views[id]; if (!make) return;
      var cL = h("div", "xi-layer xi-pl"), eL = h("div", "xi-layer xi-cd");
      var v = make(self, cL, eL) || {};
      v.id = id; v.cL = cL; v.eL = eL; v.oc = new Spring(0, 320, 30); v.oe = new Spring(0, 200, 28); v.pw = 190;
      inn.appendChild(cL); inn.appendChild(eL); self.views[id] = v; self.order.push(v);
    });
    this.cur = this.views[opts.initial] || this.order[0];
    /* welcome */
    if (opts.welcome) {
      this.wL = h("div", "xi-layer");
      this.wL.innerHTML = '<div class="xi-wel"><div class="w1"><svg width="104" height="36" viewBox="0 0 104 36" aria-hidden="true"><path pathLength="1" d="M5 27C12 21 18 9 14 5C10 2 8 14 9 29C11 21 16 17 19 21C21 25 20 29 24 29C29 29 34 23 32 19C30 16 25 19 26 24C27 30 35 30 40 25C46 18 50 7 46 4C42 2 40 15 43 29C45 32 50 29 53 23C58 13 60 5 57 4C53 3 52 17 55 28C57 32 62 30 65 26C68 21 72 19 76 20C71 20 68 25 70 28C72 31 78 30 80 25C82 21 78 18 75 20"/><path pathLength="1" d="M80 25C84 27 89 27 97 22"/></svg></div><div class="w2">你好</div><div class="w3"><b>Shima</b><small>島</small></div></div>';
      this.wOn = new Spring(0, 320, 30); inn.appendChild(this.wL);
    }
    /* transient banner */
    this.banL = h("div", "xi-layer xi-pl");
    this.banL.innerHTML = '<span style="display:flex;flex-shrink:0"></span><span style="font-weight:600;font-size:14px;min-width:0;overflow:hidden;text-overflow:ellipsis;white-space:nowrap"></span><span class="xi-2" style="font-size:13px;min-width:0;overflow:hidden;text-overflow:ellipsis;white-space:nowrap"></span>';
    this.bo = new Spring(0, 320, 30); this.ban = null; this.banW = 190; inn.appendChild(this.banL);
    this.live = h("span", "xi-live"); this.live.setAttribute("role", "status"); root.appendChild(this.live);
    /* toolbar */
    var tb = this.tb = h("div", "xi-tb"), sh = this.sh = h("div", "xi-tb__s");
    sh.setAttribute("role", "toolbar"); this.ts = new Spring(0, 420, 32);
    this.order.forEach(function (v) {
      var b = h("button"); b.type = "button"; b.dataset.view = v.id;
      b.innerHTML = (v.icon || "") + '<span class="xi-tip-lab"></span>';
      v.tbBtn = b; v.bs = new Spring(0, 460, 26);
      b.addEventListener("click", function (e) { e.stopPropagation(); self.setView(v.id); self.toolbar(false); self.expand(true); self.hb.focus({ preventScroll: true }); });
      sh.appendChild(b);
    });
    tb.appendChild(sh); root.appendChild(tb);
    mount.appendChild(root);
    this.bind();
    this.relabel();
    this.setTheme(this.theme, true);
    Loop.clients.push(function () { self.render(); });
    if ("IntersectionObserver" in window) new IntersectionObserver(function (es) {
      self.visible = es[0].isIntersecting; self.order.forEach(function (v) { if (v.onVis) v.onVis(self.visible); });
    }).observe(mount);
    var onRs = function () { var w = mount.clientWidth; if (w && w !== self.mw) { self.mw = w; self.remeasure(); self.apply(); } };
    window.addEventListener("resize", onRs);
    if ("ResizeObserver" in window) new ResizeObserver(onRs).observe(mount);
    document.addEventListener("shima:lang", function () { self.relabel(); });
    this.remeasure();
    if (opts.welcome && !RM) {
      if (document.documentElement.classList.contains("x-booting")) {
        this.wOnFlag = true;
        this.wTimers = [];
        document.addEventListener("shima:revealed", function () {
          setTimeout(function () { if (self.wOnFlag) self.runWelcome(); }, 180);
        }, { once: true });
      } else {
        this.runWelcome();
      }
    } else { this.sync("entry"); if (this.cur.onShow) this.cur.onShow(this.mode); if (opts.onReady) opts.onReady(this); }
    Loop.paint();
  }
  Island.views = {};
  Island.all = [];
  window.__shimaIslands = Island.all;
  /* A dark desktop uses a light island and vice versa. */
  Island.lang = lng;
  var IP = Island.prototype;
  IP.timer = function (k, ms, fn) { clearTimeout(this.timers[k]); if (fn) this.timers[k] = setTimeout(fn, ms); };
  IP.resolve = function () {
    if (this.wOnFlag) return "welcome";
    if (this.expanded) return "expanded";
    if (this.ban) return "pill";
    if (this.dot && !this.hover && !this.tbOn) return "dot";
    return "pill";
  };
  IP.sync = function (kind) {
    var m = this.resolve(), from = this.mode;
    if (m === from && !kind) { this.apply(); return; }
    this.mode = m;
    if (!kind) {
      if (from === "dot" && m === "pill") kind = "dot2pill";
      else if (from === "pill" && m === "dot") kind = "pill2dot";
      else if (from === "welcome") kind = "entry";
    }
    this.apply(kind);
  };
  /* width left for the island: 12px each side, minus anything parked beside it (opts.reserve) */
  IP.avail = function () { return Math.max(120, this.mw - 24 - (this.opts.reserve ? this.opts.reserve() : 0)); };
  IP.size = function () {
    var mw = this.avail(), v = this.cur, m = this.mode;
    if (m === "welcome") return [Math.min(220, mw), 64, 32];
    if (m === "dot") return [DOTW, DOTH, 4];
    if (m === "pill" && this.ban) return [Math.min(clamp(this.banW, 190, 480), mw), 40, 20];
    if (m === "expanded") {
      if (v.eh) return [Math.min(clamp(v.w || 400, 380, 560), mw), vh(v), 26];
      if (v.media) return [Math.min(clamp(v.w || 440, 420, 480), mw), 176, 26];
      return [Math.min(clamp(v.w || 400, 380, 560), mw), 140, 26];
    }
    return [Math.min(clamp(v.pw, 190, 480), mw), 40, 20];
  };
  IP.apply = function (kind, swap) {
    var t = this.size(), p = PR[kind] || (this.mode === "expanded" && this.cur.pr) || (t[0] * t[1] >= this.W.t * this.H.t ? PR.grow : PR.shrink);
    this.W.configure(p[0], p[1]).setTarget(t[0]);
    this.H.configure(p[2], p[3]).setTarget(t[1]);
    this.R.configure(p[4], p[5]).setTarget(t[2]);
    this.Hv.setTarget(this.mode === "pill" && this.hover ? 1.06 : this.dropT || 1);
    var self = this, m = this.mode;
    this.order.forEach(function (v) {
      var c = OP[swap ? "swap" : "compact"], e = OP[swap ? "swap" : "expanded"];
      v.oc.configure(c[0], c[1]).setTarget(m === "pill" && v === self.cur && !self.ban ? 1 : 0);
      v.oe.configure(e[0], e[1]).setTarget(m === "expanded" && v === self.cur ? 1 : 0);
    });
    if (this.wOn) this.wOn.setTarget(m === "welcome" ? 1 : 0);
    this.bo.setTarget(m === "pill" && this.ban ? 1 : 0);
    if (this.opts.onApply) this.opts.onApply(this);
    var L = lng(), lab = this.cur.label ? this.cur.label[L] : "";
    this.hb.setAttribute("aria-label", "Shima · " + lab + " · " + (m === "expanded" ? (L === "zh" ? "已展开，Enter 收起" : "expanded, Enter to collapse") : (L === "zh" ? "Enter 展开，Shift+F10 切换视图" : "Enter to expand, Shift+F10 to switch view")));
    Loop.wake();
  };
  IP.remeasure = function () {
    this.order.forEach(function (v) {
      v.cL.style.width = "max-content";
      v.pw = Math.ceil(v.cL.offsetWidth) || v.pw;
      v.cL.style.width = clamp(v.pw, 190, 480) + "px";
    });
  };
  IP.relabel = function () {
    var L = lng(), self = this;
    this.sh.setAttribute("aria-label", L === "zh" ? "切换视图" : "Switch view");
    this.order.forEach(function (v) {
      if (v.onLang) v.onLang(L);
      var t = v.label ? v.label[L] : v.id; v.tbBtn.setAttribute("aria-label", t); v.tbBtn.lastChild.textContent = t;
    });
    if (this.ban) this.banText();
    this.remeasure(); this.apply();
  };
  /* transient banner: the pill grows to fit the text, then shrinks back */
  IP.banText = function () {
    var b = this.ban, L = lng(), z = L === "zh" ? 0 : 1, k = this.banL.children;
    k[0].innerHTML = b.icon || ""; k[0].style.display = b.icon ? "flex" : "none"; k[0].style.color = b.c || "";
    k[1].textContent = b.t[z]; k[2].textContent = b.s ? b.s[z] : ""; k[2].style.display = b.s ? "" : "none";
    this.banL.style.width = "max-content"; this.banW = Math.ceil(this.banL.offsetWidth) || this.banW;
    if (b.ts && this.banW > this.avail()) { /* too wide beside the bubble: the short label, then ellipsis */
      k[1].textContent = b.ts[z]; this.banW = Math.ceil(this.banL.offsetWidth) || this.banW;
    }
    this.live.textContent = b.t[z] + (b.s ? " · " + b.s[z] : "");
  };
  IP.banner = function (spec, ms, next) {
    var self = this;
    if (this.wOnFlag) this.finishWelcome();
    if (this.tbOn) this.toolbar(false);
    if (this.expanded) this.expand(false);
    this.ban = spec; this.banText(); this.sync("grow");
    this.timer("banner", ms || 2200, function () { if (next) next(); else self.unbanner(); });
  };
  IP.unbanner = function (after) {
    this.timer("banner"); if (!this.ban) return;
    this.ban = null; if (after) after(); this.sync("shrink");
  };
  IP.render = function () {
    var m = this.Hv.x, w = Math.max(1, this.W.x * m), hh = Math.max(1, this.H.x * m), r = Math.max(0, this.R.x * m);
    var left = (this.mw - w) / 2 + this.X.x, top = this.top - (hh - this.H.x) / 2;
    var d = g3Path(w, hh, r);
    if (d !== this.lastD) {
      this.lastD = d;
      for (var i = 0; i < 3; i++) this.paths[i].setAttribute("d", d);
      if (CLIP) { var cp = 'path("' + d + '")'; this.clip.style.webkitClipPath = cp; this.clip.style.clipPath = cp; } else { this.clip.style.borderRadius = r + "px"; this.clip.style.overflow = "hidden"; }
    }
    this.svg.setAttribute("width", w.toFixed(1)); this.svg.setAttribute("height", hh.toFixed(1));
    this.svg.style.transform = "translate(" + left.toFixed(2) + "px," + top.toFixed(2) + "px)";
    var padT = Math.max(0, (44 - hh) / 2), hs = this.hb.style, cs = this.clip.style;
    hs.left = left + "px"; hs.top = (top - padT) + "px"; hs.width = w + "px"; hs.height = (hh + 2 * padT) + "px";
    cs.top = padT + "px"; cs.width = w + "px"; cs.height = hh + "px";
    var self = this;
    this.order.forEach(function (v) {
      var oc = clamp(v.oc.x, 0, 1), oe = clamp(v.oe.x, 0, 1), cw = clamp(v.pw, 190, 480), s;
      s = v.cL.style;
      s.opacity = oc; s.visibility = oc > 0.002 ? "visible" : "hidden"; s.pointerEvents = v.oc.t === 1 ? "auto" : "none";
      s.height = "40px"; s.left = ((w - cw) / 2) + "px"; s.top = (hh <= 46 ? (hh - 40) / 2 : 0) + "px";
      s.transform = "scale(" + (m * (0.92 + 0.08 * oc)).toFixed(4) + ")";
      if (v.oe.t === 1 || oe > 0.002) {
        var ew = self.mode === "expanded" && v === self.cur ? self.W.t : (v.ew || self.W.t), eh = vh(v);
        v.ew = ew; s = v.eL.style;
        s.width = ew + "px"; s.height = eh + "px"; s.left = ((w - ew) / 2) + "px"; s.top = "0px";
        s.transform = "scale(" + (0.96 + 0.04 * oe).toFixed(4) + ")";
      }
      s = v.eL.style; s.opacity = oe; s.visibility = oe > 0.002 ? "visible" : "hidden"; s.pointerEvents = v.oe.t === 1 ? "auto" : "none";
      if (v.render) v.render(oc, oe);
    });
    if (this.wL) {
      var ow = clamp(this.wOn.x, 0, 1), ws = this.wL.style;
      ws.opacity = ow; ws.visibility = ow > 0.002 ? "visible" : "hidden";
      ws.width = "220px"; ws.height = "64px"; ws.left = ((w - 220) / 2) + "px"; ws.top = ((hh - 64) / 2) + "px";
    }
    var ob = clamp(this.bo.x, 0, 1), bls = this.banL.style, bw = Math.min(clamp(this.banW, 190, 480), this.avail());
    bls.opacity = ob; bls.visibility = ob > 0.002 ? "visible" : "hidden";
    if (ob > 0.002) {
      bls.width = bw + "px"; bls.height = "40px"; bls.left = ((w - bw) / 2) + "px"; bls.top = (hh <= 46 ? (hh - 40) / 2 : 0) + "px";
      bls.transform = "scale(" + (m * (0.92 + 0.08 * ob)).toFixed(4) + ")";
    }
    /* toolbar */
    var ts = clamp(this.ts.x, 0, 1.2), ss = this.sh.style;
    ss.visibility = ts > 0.002 ? "visible" : "hidden"; ss.display = ts > 0.002 || this.tbOn ? "flex" : "none"; ss.opacity = Math.min(1, ts);
    ss.left = (this.mw / 2 + this.X.x) + "px"; ss.top = (this.top + this.H.x + 8) + "px";
    ss.transform = "translateX(-50%) scale(" + (0.86 + 0.14 * ts).toFixed(4) + ")";
    this.order.forEach(function (v) { var b = clamp(v.bs.x, 0, 1.2); v.tbBtn.style.opacity = Math.min(1, b); v.tbBtn.style.transform = "scale(" + (0.6 + 0.4 * b).toFixed(4) + ")"; });
    /* lightness */
    var L = clamp(this.L.x, 0, 1);
    if (Math.abs(L - this.lastL) > 0.0005) {
      this.lastL = L;
      var rs = this.root.style, c = Math.round(lerp(0, 245, L)), c3 = Math.round(lerp(0, 247, L)), sc = Math.round(lerp(255, 0, L)), fg = Math.round(lerp(255, 17, L));
      rs.setProperty("--fill", "rgba(" + c + "," + c + "," + c3 + "," + lerp(0.98, 0.97, L).toFixed(3) + ")");
      rs.setProperty("--stroke", "rgba(" + sc + "," + sc + "," + sc + "," + lerp(0.19, 0.14, L).toFixed(3) + ")");
      rs.setProperty("--fg", fg + "," + fg + "," + fg);
      var tn = function (a, b) { var g = Math.round(lerp(a, b, L)); return g + "," + g + "," + g; };
      rs.setProperty("--tile", tn(20, 227)); rs.setProperty("--chipbg", tn(31, 218)); rs.setProperty("--segbg", tn(15, 231)); rs.setProperty("--knob", tn(46, 205));
      rs.setProperty("--tagbg", Math.round(lerp(41, 240, L)) + "," + Math.round(lerp(34, 226, L)) + "," + Math.round(lerp(2, 196, L)));
      rs.setProperty("--a2", lerp(0.6, 0.62, L).toFixed(3)); rs.setProperty("--a3", lerp(0.5, 0.55, L).toFixed(3));
      this.root.classList.toggle("is-light", L > 0.5);
    }
  };
  IP.expand = function (b) {
    if (this.wOnFlag) { this.finishWelcome(); return; }
    b = !!b; this.timer("leave");
    if (b === this.expanded) return;
    this.expanded = b; this.sync();
    if (!b && this.cur.onCollapse) this.cur.onCollapse();
    if (this.cur.onShow) this.cur.onShow(this.mode);
  };
  IP.setDot = function (b) { this.dot = !!b; this.sync(); };
  IP.setView = function (id) {
    var v = this.views[id]; if (!v || v === this.cur) return;
    var old = this.cur; this.cur = v;
    if (old.onHide) old.onHide();
    this.remeasure(); this.apply(null, this.mode === "pill" || this.mode === "expanded");
    if (v.onShow) v.onShow(this.mode);
    if (this.tbOn) this.markTb();
  };
  IP.bounce = function () {
    var p = PR.bounce;
    this.W.configure(p[0], p[1]).impulse(420); this.H.configure(p[2], p[3]).impulse(160); this.R.configure(p[4], p[5]).impulse(80);
  };
  IP.setTheme = function (t, instant) {
    this.theme = t;
    var light = t === "light" || (t === "auto" && this.opts.autoLight ? !!this.opts.autoLight() : false);
    if (instant) { this.L.snap(light ? 1 : 0); Loop.wake(); } else this.L.setTarget(light ? 1 : 0);
  };
  IP.markTb = function () { var c = this.cur; this.order.forEach(function (v) { v.tbBtn.setAttribute("aria-current", v === c ? "true" : "false"); }); };
  IP.toolbar = function (on) {
    var self = this; on = !!on;
    if (on && this.wOnFlag) this.finishWelcome();
    if (on && this.expanded) this.expand(false);
    this.tbOn = on; this.tb.classList.toggle("is-on", on); this.markTb();
    this.ts.setTarget(on ? 1 : 0);
    this.order.forEach(function (v, i) {
      clearTimeout(v.tbT);
      if (on) v.tbT = setTimeout(function () { v.bs.setTarget(1); }, RM ? 0 : i * 20);
      else v.bs.setTarget(0);
    });
    this.sync();
  };
  IP.runWelcome = function () {
    var self = this, wl = this.wL.firstChild.children, t = [];
    this.wOnFlag = true; this.wTimers = t;
    var wel = this.wL.firstChild;
    wel.classList.add("is-reset");
    for (var k = 0; k < 3; k++) wl[k].classList.remove("is-on");
    void wel.offsetWidth;
    wel.classList.remove("is-reset");
    var on = function (i) { for (var j = 0; j < 3; j++) wl[j].classList.toggle("is-on", j === i); };
    t.push(setTimeout(function () { self.mode = "welcome"; self.apply("welcome"); }, 160));
    t.push(setTimeout(function () { on(0); }, 520));
    t.push(setTimeout(function () { on(1); }, 2050));
    t.push(setTimeout(function () { on(2); }, 3250));
    t.push(setTimeout(function () { self.finishWelcome(); }, 4650));
  };
  IP.finishWelcome = function () {
    if (!this.wOnFlag) return;
    this.wTimers.forEach(clearTimeout); this.wOnFlag = false;
    this.mode = "welcome"; this.sync("entry");
    if (this.cur.onShow) this.cur.onShow(this.mode);
    if (this.opts.onReady) this.opts.onReady(this);
  };
  IP.bind = function () {
    var self = this, hb = this.hb, lp = null, sx = 0, sy = 0;
    hb.addEventListener("click", function (e) {
      if (self.suppress) { self.suppress = false; return; }
      if (self.wOnFlag) { self.finishWelcome(); return; }
      if (self.tbOn) { self.toolbar(false); return; }
      if (e.target.closest("button, .xi-prog, a, input, [data-nc]")) return;
      if (self.expanded) { if (e.target.closest("[data-act]")) self.bounce(); else self.expand(false); }
      else self.expand(true);
    });
    hb.addEventListener("contextmenu", function (e) { e.preventDefault(); self.toolbar(true); });
    hb.addEventListener("pointerdown", function (e) {
      self.suppress = false;
      if (e.pointerType === "mouse" || e.target.closest("button, .xi-prog, [data-nc]")) return;
      sx = e.clientX; sy = e.clientY; clearTimeout(lp);
      lp = setTimeout(function () { self.suppress = true; self.toolbar(true); if (navigator.vibrate) try { navigator.vibrate(8); } catch (x) { /* no haptics */ } }, 450);
    });
    hb.addEventListener("pointermove", function (e) { if (lp && Math.hypot(e.clientX - sx, e.clientY - sy) > 8) { clearTimeout(lp); lp = null; } });
    ["pointerup", "pointercancel"].forEach(function (n) { hb.addEventListener(n, function () { clearTimeout(lp); lp = null; }); });
    hb.addEventListener("pointerenter", function (e) { if (e.pointerType !== "mouse") return; self.hover = true; self.timer("leave"); self.sync(); });
    hb.addEventListener("pointerleave", function (e) {
      if (e.pointerType !== "mouse") return;
      self.hover = false; self.sync();
      if (self.expanded && !self.opts.sticky) self.timer("leave", 2500, function () { self.expand(false); });
    });
    hb.addEventListener("keydown", function (e) {
      if (e.target !== hb) return;
      if (e.key === "ContextMenu" || (e.shiftKey && e.key === "F10")) {
        e.preventDefault(); self.toolbar(true);
        requestAnimationFrame(function () { requestAnimationFrame(function () { self.cur.tbBtn.focus({ preventScroll: true }); }); });
        return;
      }
      if (e.key === "Enter" || e.key === " ") { e.preventDefault(); hb.click(); }
    });
    hb.addEventListener("focus", function () { self.root.classList.toggle("is-focus", hb.matches(":focus-visible")); });
    hb.addEventListener("blur", function () { self.root.classList.remove("is-focus"); });
    this.sh.addEventListener("keydown", function (e) {
      var bs = [].slice.call(self.sh.children), i = bs.indexOf(document.activeElement);
      if (e.key === "ArrowRight" || e.key === "ArrowLeft") { e.preventDefault(); bs[(i + (e.key === "ArrowRight" ? 1 : bs.length - 1)) % bs.length].focus(); }
    });
    document.addEventListener("pointerdown", function (e) {
      if (self.root.contains(e.target) && (hb.contains(e.target) || self.sh.contains(e.target))) return;
      if (self.tbOn) self.toolbar(false);
      if (self.expanded && e.pointerType !== "mouse" && !self.opts.sticky) self.expand(false);
    });
    document.addEventListener("keydown", function (e) {
      if (e.key === "Escape") {
        if (self.tbOn) { self.toolbar(false); if (self.sh.contains(document.activeElement)) hb.focus(); }
        else if (self.expanded && self.root.contains(document.activeElement)) self.expand(false);
        return;
      }
      if (!self.opts.hotkeys || !self.visible || !e.ctrlKey || !e.altKey) return;
      if (e.code === "KeyI") { e.preventDefault(); self.expand(!self.expanded); }
      else if (e.code === "KeyD") { e.preventDefault(); self.expand(false); self.setDot(!self.dot); }
    });
    var obs = new MutationObserver(function () { if (self.tbOn && document.activeElement === hb) { var c = self.cur.tbBtn; setTimeout(function () { c.focus({ preventScroll: true }); }, 30); } });
    obs.observe(this.tb, { attributes: true, attributeFilter: ["class"] });
  };
  /* ---------- views ---------- */
  var SV = function (w, inner, fill) { return '<svg width="' + w + '" height="' + w + '" viewBox="0 0 24 24" aria-hidden="true" fill="' + (fill ? "currentColor" : "none") + '" stroke="' + (fill ? "none" : "currentColor") + '" stroke-width="1.7" stroke-linecap="round" stroke-linejoin="round">' + inner + "</svg>"; };
  var IC = {
    music: '<path d="M9 18V5l11-2v13"/><circle cx="6" cy="18" r="3"/><circle cx="17" cy="16" r="3"/>',
    cloud: '<path d="M7 18.5h10a4 4 0 0 0 .4-8 6 6 0 0 0-11.6 1.6A3.3 3.3 0 0 0 7 18.5z"/>',
    clock: '<circle cx="12" cy="12" r="9"/><path d="M12 7v5l3.2 2"/>',
    battery: '<rect x="2" y="7" width="17" height="10" rx="2.6"/><path d="M22 10.5v3"/>',
    play: '<path d="M7.5 4.8v14.4L19 12z"/>', pause: '<rect x="6" y="4.8" width="4" height="14.4" rx="1.2"/><rect x="14" y="4.8" width="4" height="14.4" rx="1.2"/>',
    vol: '<path d="M4 9.5h3.2L12 5.6v12.8l-4.8-3.9H4z" fill="currentColor"/><path d="M15.4 9.2a4 4 0 0 1 0 5.6"/><path d="M18.2 6.6a7.6 7.6 0 0 1 0 10.8"/>',
    mute: '<path d="M4 9.5h3.2L12 5.6v12.8l-4.8-3.9H4z" fill="currentColor"/><path d="M16 9.5l5 5M21 9.5l-5 5"/>',
    prev: '<path d="M19 5.5v13L9 12z"/><rect x="5" y="5.5" width="2.6" height="13" rx="1.1"/>', next: '<path d="M5 5.5v13L15 12z"/><rect x="16.4" y="5.5" width="2.6" height="13" rx="1.1"/>'
  };
  function fmt(s) { s = Math.max(0, Math.floor(s)); return Math.floor(s / 60) + ":" + (s % 60 < 10 ? "0" : "") + (s % 60); }
  function pad2(n) { return (n < 10 ? "0" : "") + n; }
  function dateStr(L, d) {
    d = d || new Date();
    if (L === "zh") return "周" + "日一二三四五六"[d.getDay()] + " " + (d.getMonth() + 1) + "月" + d.getDate() + "日";
    return ["Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat"][d.getDay()] + ", " + ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"][d.getMonth()] + " " + d.getDate();
  }
  var TRACKS = [
    { t: "Midnight Drive", a: "Shima Radio", d: 228, c: ["#ed9f56", "#a4394f"], acc: "246,152,110", ly: [
      ["霓虹在车窗上慢慢流过", "Neon drifts slowly across the window"], ["城市还醒着，我也是", "The city is still awake, and so am I"],
      ["高架桥把夜色折成两半", "The overpass folds the night in two"], ["合成器像远处的潮声", "Synths like a tide far away"],
      ["我们沿着灯光一直开", "We keep driving where the lights lead"], ["天亮之前，不必回头", "No need to look back before dawn"]] },
    { t: "Moonlit Water", a: "Shima Radio", d: 312, c: ["#455ee6", "#9e7dd8"], acc: "251,146,60", ly: [
      ["月光落在安静的水面", "Moonlight settles on still water"], ["琴键很轻，像在低语", "The keys are light, almost a whisper"],
      ["一段旋律慢慢升起", "A melody rises, unhurried"], ["云散开，银色铺满庭院", "Clouds part over a silver garden"],
      ["和声在夜里轻轻摇晃", "Harmonies sway softly in the dark"], ["最后一个音，留在空气里", "The last note lingers in the air"]] },
    { t: "Sunday Waltz", a: "Shima Radio", d: 185, c: ["#14b8a6", "#22c55e"], acc: "45,212,191", ly: [
      ["三拍子，像缓慢的呼吸", "Three beats, like slow breathing"], ["午后的光斜照进房间", "Afternoon light slants into the room"],
      ["低音一步一步地走", "The bass walks, one step at a time"], ["旋律在上方独自漫游", "Above it, the melody wanders alone"],
      ["没有什么需要赶", "Nothing here needs to hurry"], ["安静本身就是答案", "The quiet is the answer"]] }
  ];
  function grad(c) { return "radial-gradient(circle at 52% 45%, #ffefce 0 12%, transparent 13%), repeating-radial-gradient(ellipse at 8% 166%, transparent 0 4%, #ffdfb05e 4.3% 4.5%), linear-gradient(155deg," + c[0] + " 10%," + c[1] + " 63%,#332140)"; }
  Island.views.music = function (isl, cL, eL) {
    var v = { media: true, w: 440, label: { zh: "音乐", en: "Music" }, icon: SV(15, IC.music) };
    var bars = ""; for (var i = 0; i < 6; i++) bars += "<i></i>";
    cL.innerHTML = '<span class="xi-cov xi-cov--s"><i></i><i></i></span><span class="xi-mq" style="max-width:132px"><span class="xi-mq__in"></span></span><span class="xi-spec" aria-hidden="true">' + bars + "</span>";
    eL.innerHTML = '<div class="xi-media"><span class="xi-cov xi-cov--l" data-act><i></i><i></i></span><div class="xi-mcol">' +
      '<div class="xi-mt"><span class="xi-swap"><span></span><span></span></span></div><div class="xi-ma"><span class="xi-swap"><span></span><span></span></span></div>' +
      '<div class="xi-prog" tabindex="0" role="slider" aria-valuemin="0"><div class="xi-trk"><i class="xi-ghost"></i><i class="xi-fil"></i></div><span class="xi-thumb"></span><span class="xi-tip"></span></div>' +
      '<div class="xi-ctl"><button type="button" class="xi-btn" data-k="prev">' + SV(14, IC.prev, 1) + '</button><button type="button" class="xi-btn" data-k="pp"><span class="xi-ic-pp">' + SV(14, IC.pause, 1).replace("<svg", '<svg class="p0"') + SV(14, IC.play, 1).replace("<svg", '<svg class="p1"') + '</span></button><button type="button" class="xi-btn" data-k="next">' + SV(14, IC.next, 1) + '</button><button type="button" class="xi-btn" data-k="vol" aria-pressed="false"><span class="xi-ic-pp xi-ic-vol">' + SV(14, IC.vol).replace("<svg", '<svg class="v0"') + SV(14, IC.mute).replace("<svg", '<svg class="v1"') + '</span></button><span class="xi-sp"></span><span class="xi-time"></span></div>' +
      '</div><div class="xi-lyr" aria-live="off"><div class="xi-swap"><div class="xi-ln"><b></b><span></span></div><div class="xi-ln"><b></b><span></span></div></div></div></div>';
    var q = function (s, r) { return (r || eL).querySelector(s); };
    var covS = new Fade(q(".xi-cov", cL), 620, 49.8), covL = new Fade(q(".xi-cov--l"), 620, 49.8);
    var tiF = new Fade(q(".xi-mt .xi-swap"), 680, 52.2), arF = new Fade(q(".xi-ma .xi-swap"), 680, 52.2);
    var mq = q(".xi-mq", cL), mqi = q(".xi-mq__in", cL), specI = [].slice.call(cL.querySelectorAll(".xi-spec i"));
    var prog = q(".xi-prog"), trk = q(".xi-trk"), ghost = q(".xi-ghost"), fil = q(".xi-fil"), thumb = q(".xi-thumb"), tip = q(".xi-tip"), time = q(".xi-time");
    var btnPrev = q('[data-k="prev"]'), btnPP = q('[data-k="pp"]'), btnNext = q('[data-k="next"]'), btnVol = q('[data-k="vol"]'), muted = false;
    ghost.style.transformOrigin = fil.style.transformOrigin = "0 50%";
    var ly = q(".xi-lyr .xi-swap"), lyA = ly.children[0], lyB = ly.children[1], lyS = new Spring(0, 320, 30), lyN = null, lyI = -1;
    var P = new Spring(0, 320, 35.8, 0.02), Hv = new Spring(0, 320, 26), Th = new Spring(0, 460, 26), hx = 0, hf = 0, drag = false, moved = false, dx = 0;
    /* spectrum: driven by the shared Pulse simulator, only while this pill is the one on screen */
    var pulse = Pulse.add(specI, q(".xi-spec", cL), function () { return isl.visible && isl.cur === v && isl.mode === "pill"; });
    var st = { i: 0, playing: false, base: 0, t0: 0 }, iv = null, L = lng();
    function el() { return st.playing ? st.base + (performance.now() - st.t0) / 1000 : st.base; }
    function tr() { return TRACKS[st.i]; }
    function seekTo(s) { st.base = clamp(s, 0, tr().d); st.t0 = performance.now(); }
    function setLine(i, instant) {
      var ln = tr().ly[clamp(i, 0, 5)], fill = function (n) { n.children[0].textContent = L === "zh" ? ln[0] : ln[1]; n.children[1].textContent = L === "zh" ? ln[1] : ln[0]; };
      lyI = i;
      if (instant || RM) { fill(lyA); lyN = null; lyA.style.transform = ""; lyA.style.opacity = 1; lyB.style.opacity = 0; return; }
      if (lyN) lyN(lyA);
      fill(lyB); lyN = fill; lyS.snap(0); lyS.setTarget(1);
    }
    function marquee() {
      var t = tr().t + " · " + tr().a;
      mq.classList.remove("is-run"); mqi.textContent = t;
      if (mqi.offsetWidth > 132) { mq.classList.add("is-run"); mqi.textContent = t + "\u2003\u2003" + t + "\u2003\u2003"; mq.style.setProperty("--d", (mqi.offsetWidth / 2 / 26).toFixed(1) + "s"); }
    }
    function load(fade) {
      var T = tr(), g = grad(T.c), inst = !fade;
      covS.set(function (n) { n.style.background = g; }, inst); covL.set(function (n) { n.style.background = g; }, inst);
      tiF.set(function (n) { n.textContent = T.t; }, inst); arF.set(function (n) { n.textContent = T.a; }, inst);
      cL.style.setProperty("--acc", T.acc); eL.style.setProperty("--acc", T.acc);
      q(".xi-cov--l").setAttribute("aria-label", T.t + " · " + T.a); q(".xi-cov--l").setAttribute("role", "img");
      prog.setAttribute("aria-valuemax", T.d);
      marquee(); setLine(Math.floor(el() / T.d * 6), !fade); update();
      if (isl.cur) { isl.remeasure(); isl.apply(); }
    }
    function update() {
      var e = el(), T = tr();
      time.textContent = fmt(e) + " / " + fmt(T.d);
      prog.setAttribute("aria-valuenow", Math.floor(e)); prog.setAttribute("aria-valuetext", fmt(e) + " / " + fmt(T.d));
      var li = Math.min(5, Math.floor(e / T.d * 6)); if (li !== lyI) setLine(li);
      if (!drag) { if (isl.visible && v.oe && v.oe.x > 0.01) P.configure(320, 35.8).setTarget(e / T.d); else { P.snap(e / T.d); } }
    }
    function tick() { if (el() >= tr().d) { skip(1); return; } update(); }
    function runTimers() {
      clearInterval(iv); iv = null;
      pulse.play(st.playing && !muted); /* paused or muted: bars fall to 3px on the 0.17 release */
      if (st.playing && isl.visible && isl.cur === v) iv = setInterval(tick, 250);
    }
    function play() { if (st.playing) return; st.t0 = performance.now(); st.playing = true; eL.classList.remove("is-paused"); isl.timer("fall"); label(); runTimers(); }
    function pause() { if (!st.playing) return; st.base = el(); st.playing = false; eL.classList.add("is-paused"); label(); runTimers(); fallback(); }
    function fallback() { isl.timer("fall", 1200, function () { if (!st.playing && isl.cur === v && !isl.expanded && isl.views.clock) isl.setView("clock"); }); }
    function skip(dir) {
      st.i = (st.i + dir + TRACKS.length) % TRACKS.length; seekTo(0); lyI = -1;
      P.configure(260, 24).setTarget(0); load(true);
    }
    function label() {
      var z = L === "zh";
      btnPP.setAttribute("aria-label", st.playing ? (z ? "暂停" : "Pause") : (z ? "播放" : "Play"));
      btnPrev.setAttribute("aria-label", z ? "上一首" : "Previous"); btnNext.setAttribute("aria-label", z ? "下一首" : "Next");
      prog.setAttribute("aria-label", z ? "播放进度" : "Playback position");
      btnVol.setAttribute("aria-pressed", muted ? "true" : "false");
      btnVol.setAttribute("aria-label", muted ? (z ? "取消静音" : "Unmute") : (z ? "静音" : "Mute"));
    }
    btnVol.addEventListener("click", function () {
      muted = !muted; btnVol.classList.toggle("is-muted", muted);
      label(); pulse.play(st.playing && !muted);
    });
    btnPP.addEventListener("click", function () { st.playing ? pause() : play(); });
    btnPrev.addEventListener("click", function () { if (el() > 3) { seekTo(0); P.configure(260, 24).setTarget(0); update(); } else skip(-1); });
    btnNext.addEventListener("click", function () { skip(1); });
    function frac(e) { var r = prog.getBoundingClientRect(); hx = clamp(e.clientX - r.left, 0, r.width); return r.width ? hx / r.width : 0; }
    prog.addEventListener("pointerenter", function (e) { if (e.pointerType === "mouse") { Hv.setTarget(1); Th.setTarget(1); } });
    prog.addEventListener("pointermove", function (e) {
      hf = frac(e); tip.textContent = fmt(hf * tr().d); Loop.wake();
      if (drag) { if (Math.abs(e.clientX - dx) > 3) moved = true; if (moved) P.configure(950, 58).setTarget(hf); }
    });
    prog.addEventListener("pointerleave", function (e) { if (!drag) { Hv.setTarget(0); Th.setTarget(0); } });
    prog.addEventListener("pointerdown", function (e) {
      if (e.button) return;
      drag = true; moved = false; dx = e.clientX; hf = frac(e); tip.textContent = fmt(hf * tr().d);
      try { prog.setPointerCapture(e.pointerId); } catch (x) { /* capture unsupported */ }
      Th.setTarget(1); if (e.pointerType !== "mouse") Hv.setTarget(1);
    });
    function endDrag(e) {
      if (!drag) return; drag = false;
      if (!moved) P.configure(260, 24).setTarget(hf);
      seekTo(hf * tr().d); update();
      if (e.pointerType !== "mouse" || e.type === "pointercancel") { Hv.setTarget(0); Th.setTarget(0); }
    }
    prog.addEventListener("pointerup", endDrag); prog.addEventListener("pointercancel", endDrag);
    prog.addEventListener("keydown", function (e) {
      var d = e.key === "ArrowRight" || e.key === "ArrowUp" ? 5 : e.key === "ArrowLeft" || e.key === "ArrowDown" ? -5 : 0;
      if (!d) return; e.preventDefault(); seekTo(el() + d); P.configure(260, 24).setTarget(el() / tr().d); update();
    });
    v.render = function (oc, oe) {
      if (oc > 0.002) pulse.wake();
      if (oe <= 0.002) return;
      var p = clamp(P.x, 0, 1), hv = clamp(Hv.x, 0, 1.2), th = clamp(Th.x, 0, 1.2), w = prog.clientWidth;
      fil.style.transform = "scaleX(" + p.toFixed(4) + ")";
      trk.style.transform = "scaleY(" + (0.5 + 0.5 * hv).toFixed(3) + ")";
      ghost.style.opacity = Math.min(1, hv); ghost.style.transform = "scaleX(" + hf.toFixed(4) + ")";
      thumb.style.left = (p * w).toFixed(1) + "px"; thumb.style.transform = "scale(" + th.toFixed(3) + ")";
      tip.style.left = clamp(hf * w, 16, w - 16).toFixed(1) + "px"; tip.style.opacity = Math.min(1, hv);
      if (lyN) {
        var s = clamp(lyS.x, 0, 1);
        lyA.style.transform = "translateY(" + (-100 * s).toFixed(1) + "%)"; lyA.style.opacity = 1 - s;
        lyB.style.transform = "translateY(" + (100 * (1 - s)).toFixed(1) + "%)"; lyB.style.opacity = s;
        if (lyS.rest) { lyN(lyA); lyA.style.transform = ""; lyA.style.opacity = 1; lyB.style.opacity = 0; lyN = null; }
      }
    };
    v.onLang = function (l) { L = l; label(); marquee(); setLine(lyI < 0 ? 0 : lyI, true); };
    v.onCollapse = function () { if (!st.playing) fallback(); };
    v.onShow = function () { tick(); runTimers(); };
    v.onHide = function () { clearInterval(iv); pulse.play(false); };
    v.onVis = function (on) { if (on && isl.cur === v) tick(); runTimers(); };
    st.base = 84; v.play = play; v.pause = pause; v.state = st;
    eL.classList.add("is-paused"); label(); load(false);
    if (!RM && isl.opts.autoplay !== false) setTimeout(play, 0);
    return v;
  };
  Island.views.clock = function (isl, cL, eL) {
    var v = { w: 380, label: { zh: "时钟", en: "Clock" }, icon: SV(15, IC.clock) };
    cL.innerHTML = '<span class="xi-2"></span><span class="xi-num" style="font-size:15px;font-weight:600"><span></span></span>';
    eL.innerHTML = '<div class="xi-row" style="height:100%;gap:16px"><div data-act><div class="xi-clk-l xi-num"><span></span></div><div class="xi-2" style="margin-top:2px"></div></div><span class="xi-sp"></span><div style="text-align:right;min-width:0"><div class="xi-3"></div><div class="xi-num" style="font-weight:500;white-space:nowrap;overflow:hidden;text-overflow:ellipsis"></div></div></div>';
    var cD = cL.children[0], cR = new Roll(cL.children[1].firstChild);
    var eR = new Roll(eL.querySelector(".xi-clk-l span")), eD = eL.querySelector(".xi-clk-l + div"), tzL = eL.querySelector(".xi-3"), tzV = tzL.nextSibling;
    var L = lng(), iv, lastMinute;
    function tick() {
      var now = new Date(), hm = hhmm(now);
      if (cR.str !== hm) cR.set(hm);
      if (isl.expanded && isl.cur === v) {
        var hms = hm + ":" + pad2(now.getSeconds());
        eR.set(hms);
        eL.querySelector(".xi-clk-l").setAttribute("aria-label", hms);
      }
      if (lastMinute === Math.floor(now.getTime() / 60000)) return;
      lastMinute = Math.floor(now.getTime() / 60000);
      cD.textContent = eD.textContent = dateStr(L, now);
      var zone = Intl.DateTimeFormat().resolvedOptions().timeZone || "UTC";
      tzL.textContent = utcOffset(now);
      tzV.textContent = zone.split("/").pop().replace(/_/g, " ");
      tzV.title = zone;
    }
    function run() {
      clearInterval(iv);
      if (isl.visible && isl.cur === v) { tick(); iv = setInterval(tick, 1000); }
    }
    v.onLang = function (l) { L = l; lastMinute = null; tick(); };
    v.onShow = v.onVis = run;
    v.onHide = function () { clearInterval(iv); };
    tick();
    return v;
  };
  Island.views.weather = function (isl, cL, eL) {
    var v = { w: 420, label: { zh: "天气", en: "Weather" }, icon: SV(15, IC.cloud) };
    var TEMPS = [24, 24, 25, 26, 27, 27, 26, 25, 23, 22, 20, 19], bars = "";
    for (var i = 0; i < 12; i++) bars += "<i></i>";
    cL.innerHTML = SV(18, IC.cloud) + '<span class="xi-num" style="font-weight:600;font-size:14px">24°</span><span class="xi-2"></span>';
    eL.innerHTML = '<div class="xi-wx"><div class="xi-ictile" data-act>' + SV(40, IC.cloud) + '</div><div style="flex:1;min-width:0">' +
      '<div class="xi-row"><span class="xi-h xi-num">24° <span></span></span><span class="xi-sp"></span><span class="xi-3 xi-num" style="font-size:12px">H 27° · L 19°</span></div>' +
      '<div class="xi-3" style="font-size:12px;margin-top:1px"></div><div class="xi-chart" role="img">' + bars + '</div>' +
      '<div class="xi-row xi-3 xi-num" style="justify-content:space-between;font-size:12px;margin-top:2px"><span></span><span>+6h</span><span>+12h</span></div></div></div>';
    var cT = cL.querySelector(".xi-2"), eT = eL.querySelector(".xi-h span"), sub = eL.querySelector(".xi-row + .xi-3"), chart = eL.querySelector(".xi-chart"), now = eL.querySelector(".xi-row.xi-3 span");
    var bi = [].slice.call(chart.children), bs = bi.map(function () { return new Spring(0, 260, 17, 0.5); });
    v.onLang = function (L) {
      var z = L === "zh"; cT.textContent = eT.textContent = z ? "多云" : "Cloudy"; sub.textContent = z ? "未来 12 小时" : "Next 12 hours"; now.textContent = z ? "现在" : "Now";
      chart.setAttribute("aria-label", (z ? "未来 12 小时气温：" : "Next 12 hours: ") + TEMPS.join("°, ") + "°");
    };
    v.onShow = function (mode) {
      if (mode !== "expanded") return;
      bs.forEach(function (s, i) { s.snap(0); setTimeout(function () { s.setTarget((TEMPS[i] - 14) / 13); }, RM ? 0 : 90 + i * 28); });
      Loop.wake();
    };
    v.onHide = function () { bs.forEach(function (s) { s.snap(0); }); };
    v.render = function (oc, oe) { if (oe > 0.002) for (var i = 0; i < 12; i++) bi[i].style.transform = "scaleY(" + Math.max(0, bs[i].x).toFixed(4) + ")"; };
    return v;
  };
  Island.views.battery = function (isl, cL, eL) {
    var v = { w: 380, label: { zh: "电池", en: "Battery" }, icon: SV(15, IC.battery) };
    var glyph = function (s) { return '<svg width="' + 25 * s + '" height="' + 12 * s + '" viewBox="0 0 25 12" aria-hidden="true"><rect x=".6" y=".6" width="20.8" height="10.8" rx="3.1" fill="none" stroke="currentColor" stroke-opacity=".5" stroke-width="1.2"/><rect class="xi-bf" x="2.2" y="2.2" width="15.4" height="7.6" rx="1.7"/><path d="M23.2 4.2v3.6" stroke="currentColor" stroke-opacity=".5" stroke-width="1.6" stroke-linecap="round"/></svg>'; };
    cL.innerHTML = glyph(1) + '<span class="xi-num" style="font-weight:600;font-size:14px">86%</span>';
    eL.innerHTML = '<div class="xi-row"><span data-act style="display:flex">' + glyph(2) + '</span><div><div class="xi-h xi-num">86%</div><div class="xi-3" style="font-size:12px"></div></div></div>' +
      '<div class="xi-bar" style="margin-top:12px;height:5px"><i></i></div>' +
      '<div class="xi-foot"><span style="font-size:13px"></span><span class="xi-3"></span><span class="xi-sp"></span><button type="button" class="xi-tg" role="switch" aria-checked="false"></button></div>';
    var bar = eL.querySelector(".xi-bar i"), tg = eL.querySelector(".xi-tg"), left = eL.querySelector(".xi-h + .xi-3"), lab = eL.querySelector(".xi-foot span"), desc = lab.nextSibling;
    var B = new Spring(0, 220, 24, 0.02), on = false, L = lng();
    function paint() {
      [].slice.call(cL.querySelectorAll(".xi-bf")).concat([].slice.call(eL.querySelectorAll(".xi-bf"))).forEach(function (r) { r.style.fill = on ? "#F5B82E" : "rgba(var(--fg),.95)"; });
      bar.style.background = on ? "#F5B82E" : "rgb(var(--green))";
      cL.querySelector(".xi-num").style.color = on ? "#F5B82E" : "";
      var z = L === "zh";
      left.textContent = on ? (z ? "剩余约 6 小时 40 分" : "About 6 h 40 min left") : (z ? "剩余约 5 小时 10 分" : "About 5 h 10 min left");
      lab.textContent = z ? "省电模式" : "Power saver"; desc.textContent = on ? (z ? "已开启" : "On") : (z ? "已关闭" : "Off");
      tg.setAttribute("aria-checked", on ? "true" : "false"); tg.setAttribute("aria-label", z ? "省电模式" : "Power saver");
    }
    tg.addEventListener("click", function () { on = !on; paint(); });
    v.onLang = function (l) { L = l; paint(); };
    v.onShow = function (mode) { if (mode === "expanded") { B.snap(0); B.setTarget(0.86); } };
    v.render = function (oc, oe) { if (oe > 0.002) bar.style.transform = "scaleX(" + clamp(B.x, 0, 1).toFixed(4) + ")"; };
    v.setSaver = function (b) { on = !!b; paint(); };
    paint();
    return v;
  };
  /* card height measured from content, cached per width */
  function fitH(v, isl, fb) {
    var w = Math.min(clamp(v.w || 400, 380, 560), Math.max(120, isl.mw - 24));
    if (v._hw !== w) {
      v.eL.style.width = w + "px";
      var hh = v.eL.firstChild ? v.eL.firstChild.offsetHeight : 0;
      if (!hh) return fb;
      v._hh = Math.ceil(hh) + 28; v._hw = w;
    }
    return v._hh;
  }
  function refit(isl, v) { v._hw = 0; isl.apply(); }
  var BUD = '<path d="M9 3.5A3.5 3.5 0 0 0 5.5 7v1.2A3.5 3.5 0 0 0 9 11.7h.6V19a1.6 1.6 0 0 0 3.2 0V7A3.5 3.5 0 0 0 9.3 3.5z"/>';
  var CASE = '<rect x="3.5" y="6" width="17" height="13" rx="4"/><path d="M3.5 10.5h17"/><circle cx="12" cy="13.6" r=".9" fill="currentColor"/>';
  var BOLT = '<svg width="10" height="14" viewBox="0 0 10 14" aria-hidden="true"><path d="M6 0L0 8h4l-1 6 7-9H6z" fill="currentColor"/></svg>';
  Island.views.airpods = function (isl, cL, eL) {
    var v = { w: 400, pr: [460, 31, 420, 30, 440, 30], label: { zh: "AirPods", en: "AirPods" }, icon: SV(15, BUD) };
    v.eh = function () { return fitH(v, isl, 166); };
    var LV = [0.9, 0.85, 0.68], names = ["L", "R", "Case"], icons = [SV(28, '<g transform="translate(24 0) scale(-1 1)">' + BUD + "</g>"), SV(28, BUD), SV(28, CASE)]; /* L cell: mirrored glyph, R cell: plain */
    cL.innerHTML = '<span style="display:flex">' + SV(18, BUD) + '</span><span style="font-weight:600;font-size:14px"></span><span class="xi-2" style="font-size:13px"></span>';
    var tiles = "";
    for (var i = 0; i < 3; i++) tiles += '<div class="xi-tile">' + icons[i].replace("<svg", '<svg class="ic"') + '<div class="xi-3 xi-lab">' + names[i] + '</div><b><span class="xi-num">0%</span>' + (i === 1 ? '<span class="xi-bolt">' + BOLT + "</span>" : "") + '</b><div class="xi-bar"><i></i></div></div>';
    eL.innerHTML = '<div><div class="xi-row"><span class="xi-h">AirPods Pro</span><span class="xi-sp"></span><span class="xi-3 xi-swapi r" style="font-size:12px"><span></span><span></span></span></div><div class="xi-pods">' + tiles + "</div></div>";
    var cT = cL.children[1], cS = cL.children[2], stF = new Fade(eL.querySelector(".xi-swapi"), 680, 52.2);
    var tEl = [].slice.call(eL.querySelectorAll(".xi-tile")), nums = tEl.map(function (t) { return t.querySelector("b .xi-num"); }), bars = tEl.map(function (t) { return t.querySelector(".xi-bar i"); });
    var bolt = eL.querySelector(".xi-bolt"), B = LV.map(function () { return new Spring(0, 280, 33.5, 0.02); }), Bo = new Spring(0, 320, 35.8, 0.02);
    var L = lng(), bk = null, inEar = true, ts = [];
    function status() { var z = L === "zh"; if (bk === "paused") return z ? "已暂停 · 左耳已摘下" : "Paused · left bud out"; if (bk === "resumed") return z ? "继续播放" : "Resumed"; return z ? "已打开" : "Lid Open"; }
    function texts() {
      var z = L === "zh";
      if (bk === "paused") { cT.textContent = z ? "已暂停" : "Paused"; cS.textContent = z ? "左耳已摘下" : "Left bud out"; }
      else if (bk === "resumed") { cT.textContent = z ? "继续播放" : "Resumed"; cS.textContent = z ? "左耳已戴回" : "Left bud back"; }
      else { cT.textContent = "AirPods Pro"; cS.textContent = "L 90% · R 85%"; }
      tEl[2].querySelector(".xi-lab").textContent = z ? "充电盒" : "Case";
      tEl.forEach(function (t, i) { t.setAttribute("aria-label", t.querySelector(".xi-lab").textContent + " " + Math.round(LV[i] * 100) + "%"); });
    }
    function grow() {
      ts.forEach(clearTimeout); ts = [];
      B.forEach(function (s, i) { s.snap(0); ts.push(setTimeout(function () { s.setTarget(LV[i]); }, RM ? 0 : 120 + i * 70)); });
      Bo.snap(0); ts.push(setTimeout(function () { Bo.setTarget(1); }, RM ? 0 : 520));
      Loop.wake();
    }
    v.onShow = function (mode) { if (mode !== "expanded") return; stF.set(function (n) { n.textContent = status(); }, true); grow(); if (v.onCase) v.onCase(true); };
    v.onCollapse = function () { if (v.onCase) v.onCase(false); };
    v.onLang = function (l) { L = l; texts(); stF.set(function (n) { n.textContent = status(); }, true); v._hw = 0; };
    v.render = function (oc, oe) {
      if (oe <= 0.002) return;
      for (var i = 0; i < 3; i++) { var x = clamp(B[i].x, 0, 1); bars[i].style.transform = "scaleX(" + x.toFixed(4) + ")"; nums[i].textContent = Math.round(x * 100) + "%"; }
      bolt.style.transform = "scale(" + clamp(Bo.x, 0, 1.3).toFixed(3) + ")";
    };
    v.bud = function (back) {
      inEar = !!back; tEl[0].classList.toggle("is-out", !inEar);
      bk = back ? "resumed" : "paused"; texts();
      if (isl.expanded && isl.cur === v) {
        stF.set(function (n) { n.textContent = status(); });
        isl.timer("ban", 2600, function () { bk = null; texts(); stF.set(function (n) { n.textContent = status(); }); });
        return;
      }
      if (isl.expanded) isl.expand(false);
      if (isl.cur !== v) isl.setView("airpods"); else { isl.remeasure(); isl.apply(); }
      isl.bounce();
      isl.timer("ban", 2600, function () { bk = null; texts(); if (!isl.expanded && isl.cur === v) isl.setView("clock"); else { isl.remeasure(); isl.apply(); } });
    };
    texts();
    return v;
  };
  var AGY = {
    /* cd per account: [Gemini 5h, Gemini 7d, Claude 5h, Claude 7d] seconds left; reset times derive from these */
    alt: { p: [58.9, 62.7, 8, 50], cd: [2520, 474000, 4320, 274320], mu: ["1,284", "642", "97"] },
    main: { p: [91.2, 77.4, 46.5, 71], cd: [5100, 525600, 14100, 241500], mu: ["2,906", "1,118", "254"] }
  };
  var AGY_PER = [18000, 604800, 18000, 604800];
  Island.views.agy = function (isl, cL, eL) {
    var v = { w: 440, label: { zh: "AGY 额度", en: "AGY Quota" }, icon: SV(15, '<path d="M4 19h16"/><path d="M7 16V10"/><path d="M12 16V5"/><path d="M17 16v-3"/>') };
    var sw = function (cls) { return '<span class="xi-swapi' + (cls ? " " + cls : "") + '"><span></span><span></span></span>'; };
    var pool = function (name, dot, models) {
      return '<div class="xi-tile xi-pool"><h4><i class="xi-dot" style="background:' + dot + '"></i>' + name + "</h4>" + '<p class="xi-pm">' + models + "</p>" +
        '<div class="xi-q"><span class="xi-3">5h</span><b>' + sw() + '</b><span class="xi-sp"></span><span class="xi-3 xi-num" data-cd></span></div>' +
        '<div class="xi-bar"><i></i></div><div class="xi-kv"><span class="xi-3">' + sw() + '</span><span class="xi-left">' + sw("r") + "</span></div>" +
        '<div class="xi-gap"></div><div class="xi-q"><span class="xi-3">7d</span><b>' + sw() + '</b><span class="xi-sp"></span><span class="xi-3 xi-num" data-cd></span></div><div class="xi-bar"><i></i></div></div>';
    };
    var MODELS = [["Gemini 4 Neon", "High", "rgb(var(--blue))"], ["Claude Opus 5.5", "Thinking", "rgb(var(--purple))"], ["Sonnet 5.5", "Thinking", "rgb(var(--purple))"]];
    var mu = MODELS.map(function (m) { return '<div><i class="xi-dot" style="background:' + m[2] + '"></i><span>' + m[0] + '</span><span class="xi-act">' + m[1] + '</span><span class="xi-num">' + sw("r") + "</span></div>"; }).join("");
    cL.innerHTML = '<i class="xi-dot" style="background:rgb(var(--yellow))"></i><span style="font-weight:600;font-size:14px">AGY</span><span class="xi-2 xi-num" style="font-size:13px"></span>';
    eL.innerHTML = '<div class="xi-agy"><div class="xi-row"><span class="xi-h">AGY Quota</span><span class="xi-tag" data-t="demo"></span><span class="xi-sp"></span><span class="xi-3 xi-num" style="font-size:12px" data-t="ago"></span></div>' +
      '<div class="xi-pools" style="margin-top:10px">' + pool("Gemini", "rgb(var(--blue))", "Gemini 4 Neon · Carbon · Hydrogen") + pool("Claude", "rgb(var(--purple))", "Claude Opus 5.5 · Sonnet 5.5") + "</div>" +
      '<div class="xi-mu"><div class="xi-3" style="font-size:12px" data-t="mu"></div>' + mu + "</div>" +
      '<div class="xi-3" style="font-size:12px;line-height:16px;padding-top:8px" data-t="ex"></div></div>' +
      '<div class="xi-foot xi-foot--abs"><span class="xi-3" data-t="acct"></span><span class="xi-sp"></span><div class="xi-seg" role="group"><span class="xi-seg__k"></span><button type="button" data-a="alt" aria-pressed="true">Alt</button><button type="button" data-a="main" aria-pressed="false">Main</button></div></div>';
    var q = function (s) { return [].slice.call(eL.querySelectorAll(s)); }, T = {};
    q("[data-t]").forEach(function (n) { T[n.dataset.t] = n; });
    var wrap = eL.firstChild, ex = T.ex, F = q(".xi-swapi").map(function (n) { return new Fade(n, 680, 52.2); });
    /* F order per pool: 5h %, reset label, ~left, 7d %; then 3 model counts */
    var cds = q("[data-cd]"), bars = q(".xi-pool .xi-bar i"), pcB = q(".xi-pool .xi-q b"), lefts = q(".xi-left");
    var BS = bars.map(function () { return new Spring(0, 240, 22, 0.02); }), EX = new Spring(0, 300, 31, 0.02);
    var K = new Spring(0, 420, 32), KW = new Spring(0, 420, 32), seg = eL.querySelector(".xi-seg"), knob = seg.firstChild, sb = [].slice.call(seg.querySelectorAll("button"));
    var acct = "alt", L = lng(), iv = null, hs = null, now0 = Date.now(), dl = {};
    Object.keys(AGY).forEach(function (k) { dl[k] = AGY[k].cd.map(function (s) { return now0 + s * 1000; }); });
    function col(p) { return p < 15 ? "rgb(var(--red))" : p < 65 ? "rgb(var(--yellow))" : "rgb(var(--green))"; }
    function left(i) { var d = dl[acct], per = AGY_PER[i], t = Date.now(); while (d[i] <= t) d[i] += per * 1000; return (d[i] - t) / 1000; }
    function cdf(s, long) {
      s = Math.max(0, Math.floor(s)); var dd = Math.floor(s / 86400), hh = Math.floor(s % 86400 / 3600), mm = Math.floor(s % 3600 / 60), ss = s % 60;
      if (long) return dd + (L === "zh" ? " 天 " : "d ") + pad2(hh) + ":" + pad2(mm) + ":" + pad2(ss);
      return (hh ? hh + ":" + pad2(mm) : mm) + ":" + pad2(ss);
    }
    function approx(s) { var m = Math.ceil(s / 60), hh = Math.floor(m / 60), mm = m % 60; return L === "zh" ? "约 " + (hh ? hh + " 小时 " + mm + " 分" : mm + " 分钟") : "~" + (hh ? hh + "h " + mm + "m" : mm + "m") + " left"; }
    function pct(p) { return (p % 1 ? p.toFixed(1) : String(p)) + "%"; }
    function rsT(t) { return L === "zh" ? t + " 重置" : "resets " + t; }
    function rsAt(i) { left(i); var d = new Date(dl[acct][i]); return rsT(pad2(d.getHours()) + ":" + pad2(d.getMinutes())); }
    function setTxt(f, t, inst) { if (inst) f.set(function (n) { n.textContent = t; }, true); else f.set(function (n) { n.textContent = t; }); }
    function paint(inst) {
      var D = AGY[acct];
      for (var p = 0; p < 2; p++) {
        var o = p * 4, p5 = D.p[p * 2], p7 = D.p[p * 2 + 1], c = col(p5);
        setTxt(F[o], pct(p5), inst); setTxt(F[o + 1], rsAt(p * 2), inst); setTxt(F[o + 2], approx(left(p * 2)), inst); setTxt(F[o + 3], p7 <= 0 ? (L === "zh" ? "已锁定" : "Locked") : pct(p7), inst);
        pcB[p * 2].style.color = c; lefts[p].style.color = c; bars[p * 2].style.background = c; bars[p * 2 + 1].style.background = "rgba(var(--fg),.85)";
      }
      for (var m = 0; m < 3; m++) setTxt(F[8 + m], D.mu[m] + (L === "zh" ? " 次" : " req"), inst);
      cL.children[2].textContent = "G " + pct(D.p[0]) + " · C " + pct(D.p[2]);
      sb.forEach(function (b) { b.setAttribute("aria-pressed", b.dataset.a === acct ? "true" : "false"); });
      EX.setTarget(acct === "main" ? 1 : 0); if (inst) EX.snap(acct === "main" ? 1 : 0);
      tick();
    }
    function tick() {
      T.ago.textContent = utcOffset(new Date());
      for (var i = 0; i < 4; i++) {
        var s = left(i); cds[i].textContent = cdf(s, i % 2 === 1);
        if (i % 2 === 0) {
          var f = F[(i / 2) * 4 + 2], g = F[(i / 2) * 4 + 1], rt = rsAt(i);
          if (!f.pend) f.a.textContent = approx(s);
          if (!g.pend && g.a.textContent !== rt) g.a.textContent = rt;
        }
      }
    }
    function bars0(fromZero) {
      var D = AGY[acct], vals = [D.p[0], D.p[1], D.p[2], D.p[3]];
      BS.forEach(function (s, i) { if (fromZero) { s.snap(0); setTimeout(function () { s.setTarget(vals[i] / 100); }, RM ? 0 : 140 + i * 60); } else s.setTarget(vals[i] / 100); });
      Loop.wake();
    }
    function texts() {
      var z = L === "zh";
      wrap.querySelector(".xi-h").textContent = v.label[L];
      sb[0].textContent = z ? "副账号" : "Alt";
      sb[1].textContent = z ? "主账号" : "Main";
      T.demo.textContent = z ? "演示数据" : "Demo data"; T.ago.textContent = utcOffset(new Date());
      T.mu.textContent = z ? "模型用量（7 天）" : "Model Usage (7d)"; T.acct.textContent = z ? "账号" : "Account";
      ex.textContent = z ? "主账号 · Pro 套餐 · 剩余 1,250 积分" : "Main · Pro plan · 1,250 credits left";
      seg.setAttribute("aria-label", z ? "切换账号" : "Switch account");
    }
    function measure() {
      var w = Math.min(440, Math.max(120, isl.mw - 24)); eL.style.width = w + "px";
      var full = wrap.offsetHeight; if (!full) return null;
      var foot = 10 + 41 + 10;
      return { w: w, alt: 14 + ex.offsetTop + foot, main: 14 + full + foot };
    }
    v.eh = function () {
      var w = Math.min(440, Math.max(120, isl.mw - 24));
      if (!hs || hs.w !== w) hs = measure();
      return hs ? hs[acct] : (acct === "main" ? 372 : 350);
    };
    function knobTo(inst) {
      var b = sb[acct === "main" ? 1 : 0]; if (!b.offsetWidth) return;
      if (inst || !KW.t) { K.snap(b.offsetLeft); KW.snap(b.offsetWidth); } else { K.setTarget(b.offsetLeft); KW.setTarget(b.offsetWidth); }
      Loop.wake();
    }
    sb.forEach(function (b) {
      b.addEventListener("click", function () {
        if (b.dataset.a === acct) return;
        acct = b.dataset.a; paint(false); bars0(false); knobTo(false);
        isl.remeasure(); isl.apply("agy");
      });
    });
    function run() { clearInterval(iv); iv = null; if (isl.visible && isl.cur === v && isl.expanded) { tick(); iv = setInterval(tick, 1000); } }
    v.onVis = run;
    v.onHide = function () { clearInterval(iv); };
    v.onShow = function (mode) { run(); if (mode === "expanded") { bars0(true); knobTo(true); } };
    v.onLang = function (l) { L = l; texts(); paint(true); hs = null; };
    v.render = function (oc, oe) {
      if (oe <= 0.002) return;
      for (var i = 0; i < 4; i++) bars[i].style.transform = "scaleX(" + clamp(BS[i].x, 0, 1).toFixed(4) + ")";
      ex.style.opacity = clamp(EX.x, 0, 1).toFixed(3);
      if (!KW.t) knobTo(true);
      knob.style.transform = "translateX(" + K.x.toFixed(2) + "px)"; knob.style.width = Math.max(0, KW.x).toFixed(2) + "px";
    };
    onFonts(function () { hs = null; v._hw = 0; isl.apply(); knobTo(true); });
    texts(); paint(true); run();
    return v;
  };
  /* ---------- clipboard + file shelf ---------- */
  var CI = {
    clip: '<rect x="5.5" y="4.5" width="13" height="16" rx="2.6"/><path d="M9.2 4.5V4a1.2 1.2 0 0 1 1.2-1.2h3.2A1.2 1.2 0 0 1 14.8 4v.5"/>',
    shelf: '<path d="M3.5 13 6.2 5.2A1.6 1.6 0 0 1 7.7 4h8.6a1.6 1.6 0 0 1 1.5 1.2L20.5 13v5a2 2 0 0 1-2 2h-13a2 2 0 0 1-2-2z"/><path d="M3.5 13h4.6l1.3 2.4h5.2l1.3-2.4h4.6"/>',
    link: '<path d="M10 14a4.3 4.3 0 0 0 6.1 0l3-3a4.3 4.3 0 0 0-6.1-6.1l-1 1"/><path d="M14 10a4.3 4.3 0 0 0-6.1 0l-3 3a4.3 4.3 0 0 0 6.1 6.1l1-1"/>',
    text: '<path d="M5 6.5h14"/><path d="M5 11.5h14"/><path d="M5 16.5h8.5"/>',
    img: '<rect x="3.5" y="4.5" width="17" height="15" rx="2.6"/><circle cx="9" cy="10" r="1.6"/><path d="m20.5 16-4.6-4.6L7 19.5"/>',
    doc: '<path d="M14 3.5H7.2a1.7 1.7 0 0 0-1.7 1.7v13.6a1.7 1.7 0 0 0 1.7 1.7h9.6a1.7 1.7 0 0 0 1.7-1.7V8z"/><path d="M14 3.5V8h4.5"/><path d="M9 13h6M9 16.5h4"/>',
    zip: '<path d="M14 3.5H7.2a1.7 1.7 0 0 0-1.7 1.7v13.6a1.7 1.7 0 0 0 1.7 1.7h9.6a1.7 1.7 0 0 0 1.7-1.7V8z"/><path d="M11 4v2M11 8v2M11 12v2"/><rect x="9.6" y="15" width="2.8" height="3" rx=".8"/>',
    media: '<rect x="3.5" y="5.5" width="17" height="13" rx="2.6"/><path d="M10.2 9.4v5.2l4.4-2.6z"/>',
    app: '<rect x="3.5" y="4.5" width="17" height="15" rx="2.6"/><path d="M3.5 8.5h17"/><path d="M6.4 6.5h.1M8.6 6.5h.1"/>'
  };
  var SHELF_PR = [300, 31, 300, 31, 300, 31];
  function hhmm(d) { return pad2(d.getHours()) + ":" + pad2(d.getMinutes()); }
  function clipKind(t) {
    if (/^https?:\/\/\S+$/i.test(t)) return "link";
    if (/^(#[0-9a-f]{3}([0-9a-f]{3})?([0-9a-f]{2})?|rgba?\([\d\s.,%]+\)|hsla?\([\d\s.,%deg]+\))$/i.test(t)) return "color";
    return "text";
  }
  Island.views.clipboard = function (isl, cL, eL) {
    var v = { w: 440, pr: SHELF_PR, label: { zh: "剪贴板", en: "Clipboard" }, icon: SV(15, CI.clip) };
    v.eh = function () { return fitH(v, isl, 180); };
    cL.innerHTML = '<span style="display:flex">' + SV(16, CI.clip) + '</span><span style="font-weight:600;font-size:14px"></span><span class="xi-2 xi-num" style="font-size:13px"></span>';
    eL.innerHTML = '<div><div class="xi-row"><span class="xi-h"></span><span class="xi-sp"></span><span class="xi-3" style="font-size:12px;white-space:nowrap"></span></div><div class="xi-list"></div></div>';
    var hT = eL.querySelector(".xi-h"), hS = eL.querySelector(".xi-row .xi-3"), list = eL.querySelector(".xi-list"), cT = cL.children[1], cN = cL.children[2];
    var rows = [], L = lng(), MAX = 6;
    function chars(t) { return Array.from ? Array.from(t).length : t.length; }
    function label(r) {
      var n = chars(r.t), z = L === "zh";
      r.s.textContent = (z ? n + " 字符" : n + (n === 1 ? " char" : " chars")) + " · " + r.hm;
      r.ok.textContent = z ? "已复制" : "Copied";
      r.el.setAttribute("aria-label", (z ? "复制：" : "Copy: ") + r.t.slice(0, 80));
    }
    function flash(r) {
      r.el.classList.add("is-copied"); clearTimeout(r.ft);
      r.ft = setTimeout(function () { r.el.classList.remove("is-copied"); }, 1300);
    }
    async function copyRow(r) {
      r.el.classList.remove("is-copied");
      if (await isl.opts.copyText(r.t)) flash(r);
    }
    function build(r) {
      var el = h("div", "xi-item"); el.dataset.nc = ""; el.draggable = true; el.tabIndex = 0; el.setAttribute("role", "button");
      var ib = h("span", "xi-ib");
      if (r.k === "color") { ib.classList.add("xi-ib--sw"); ib.style.background = r.t; } else ib.innerHTML = SV(14, CI[r.k]);
      var tx = h("span", "xi-tx"), b = h("b"), s = h("span"), ok = h("span", "xi-ok");
      var one = r.t.replace(/\s+/g, " "), cp = Array.from ? Array.from(one) : one.split("");
      b.textContent = cp.length > 48 ? cp.slice(0, 47).join("") + "…" : one; b.title = r.t; tx.appendChild(b); tx.appendChild(s);
      el.appendChild(ib); el.appendChild(tx); el.appendChild(ok);
      r.el = el; r.s = s; r.ok = ok;
      el.addEventListener("click", function (e) { e.stopPropagation(); copyRow(r); });
      el.addEventListener("keydown", function (e) { if (e.key === "Enter" || e.key === " ") { e.preventDefault(); e.stopPropagation(); copyRow(r); } });
      el.addEventListener("dragstart", function (e) { if (e.dataTransfer) { e.dataTransfer.setData("text/plain", r.t); e.dataTransfer.effectAllowed = "copy"; } });
      label(r);
      return el;
    }
    function counts() {
      cT.textContent = v.label[L]; cN.textContent = String(rows.length);
      if (v.eL && isl.cur) { isl.remeasure(); refit(isl, v); }
    }
    v.add = function (t, when, quiet) {
      t = String(t == null ? "" : t).trim(); if (!t) return;
      if (t.length > 4000) t = t.slice(0, 4000);
      for (var i = 0; i < rows.length; i++) if (rows[i].t === t) { list.removeChild(rows[i].el); rows.splice(i, 1); break; }
      var r = { t: t, k: clipKind(t), hm: hhmm(when || new Date()) };
      rows.unshift(r); list.insertBefore(build(r), list.firstChild);
      while (rows.length > MAX) list.removeChild(rows.pop().el);
      if (!quiet && !RM) r.el.classList.add("xi-new");
      counts();
    };
    function texts() {
      var z = L === "zh";
      hT.textContent = z ? "剪贴板" : "Clipboard";
      hS.textContent = z ? "点击复制 · 拖出投放" : "click to copy · drag out";
      rows.forEach(label);
    }
    v.onLang = function (l) { L = l; texts(); cT.textContent = v.label[L]; v._hw = 0; };
    var now = Date.now();
    v.add(L === "zh" ? "Ctrl + Alt + I  展开 / 收起灵动岛" : "Ctrl + Alt + I  Toggle Shima", new Date(now - 18 * 60000), true);
    v.add("https://github.com/Miruku-H/Shima/releases", new Date(now - 3 * 60000), true);
    texts();
    onFonts(function () { refit(isl, v); });
    return v;
  };
  Island.views.shelf = function (isl, cL, eL) {
    var v = { w: 440, pr: SHELF_PR, label: { zh: "中转站", en: "File Shelf" }, icon: SV(15, CI.shelf) };
    v.eh = function () { return fitH(v, isl, 150); };
    cL.innerHTML = '<span style="display:flex">' + SV(16, CI.shelf) + '</span><span style="font-weight:600;font-size:14px"></span><span class="xi-2 xi-num" style="font-size:13px"></span>';
    eL.innerHTML = '<div><div class="xi-row"><span class="xi-h"></span><span class="xi-sp"></span><span class="xi-3" style="font-size:12px;white-space:nowrap"></span></div>' +
      '<div class="xi-empty"></div><div class="xi-files"></div>' +
      '<div class="xi-foot"><span class="xi-3 xi-num"></span><span class="xi-sp"></span><button type="button" class="xi-clear" data-k="add"><span></span></button><button type="button" class="xi-clear" data-k="clr"><span></span></button></div></div>' +
      '<div class="xi-drop" aria-hidden="true"><span class="xi-drop__a"></span><span class="xi-drop__b"></span></div>';
    var hT = eL.querySelector(".xi-h"), hS = eL.querySelector(".xi-row .xi-3"), empty = eL.querySelector(".xi-empty"), grid = eL.querySelector(".xi-files");
    var cd = eL.querySelector(".xi-foot .xi-3"), addB = eL.querySelector('[data-k="add"]'), clrB = eL.querySelector('[data-k="clr"]'), drop = eL.querySelector(".xi-drop");
    var cT = cL.children[1], cN = cL.children[2];
    var files = [], L = lng(), MAX = 6, TTL = 5 * 3600 * 1000, until = 0, iv = null, armed = false, armT = null;
    function size(b) { return b >= 1048576 ? (b / 1048576).toFixed(1) + " MB" : Math.max(1, b / 1024).toFixed(b < 10240 ? 1 : 0) + " KB"; }
    function kind(f) {
      var n = (f.name || "").toLowerCase(), t = f.type || "";
      if (/^image\//.test(t) || /\.(png|jpe?g|gif|webp|svg|heic|bmp)$/.test(n)) return "img";
      if (/^(audio|video)\//.test(t) || /\.(mp3|wav|flac|m4a|mp4|mov|mkv|webm)$/.test(n)) return "media";
      if (/\.(zip|rar|7z|tar|gz|tgz)$/.test(n)) return "zip";
      if (/\.(exe|msi|dmg|appx|msix|apk)$/.test(n)) return "app";
      return "doc";
    }
    function hms(ms) { var s = Math.max(0, Math.ceil(ms / 1000)); return Math.floor(s / 3600) + ":" + pad2(Math.floor(s % 3600 / 60)) + ":" + pad2(s % 60); }
    function tick() {
      var z = L === "zh", base = z ? "5 小时后自动清理" : "auto-clears in 5h";
      if (!files.length) { cd.textContent = base; return; }
      var left = until - Date.now();
      if (left <= 0) { clearAll(); return; }
      cd.textContent = base + " · " + hms(left);
    }
    function run() { clearInterval(iv); iv = null; tick(); if (files.length && isl.visible && isl.cur === v && isl.expanded) iv = setInterval(tick, 1000); }
    function disarm() { armed = false; clearTimeout(armT); clrB.classList.remove("is-arm"); paintBtns(); }
    function paintBtns() {
      var z = L === "zh";
      addB.firstChild.textContent = z ? "添加示例文件" : "Add sample files";
      clrB.firstChild.textContent = armed ? (z ? "确认清空?" : "Confirm?") : (z ? "清空" : "Clear");
      clrB.disabled = !files.length;
    }
    /* new tiles pop in on the shared spring engine */
    var popS = new Spring(1, 340, 17), popEls = [];
    Loop.clients.push(function () {
      if (!popEls.length) return;
      var x = popS.x, tf = popS.rest ? "" : "translateY(" + ((1 - x) * -10).toFixed(2) + "px) scale(" + (0.82 + 0.18 * x).toFixed(4) + ")", op = popS.rest ? "" : clamp(x * 1.6, 0, 1).toFixed(3);
      popEls.forEach(function (el) { el.style.transform = tf; el.style.opacity = op; });
      if (popS.rest) popEls = [];
    });
    /* an entry leaving the shelf shrinks out on the engine's spring, then the rest reflow (FLIP) on another */
    var outS = new Spring(1, 360, 26), outEl = null, outRec = null, outOp = 1, flip = [], flipS = new Spring(0, 300, 26), hinting = false;
    Loop.clients.push(function () {
      if (outEl) {
        var x = clamp(outS.x, 0, 1);
        outEl.style.transform = "scale(" + (0.6 + 0.4 * x).toFixed(4) + ")"; outEl.style.opacity = (x * outOp).toFixed(3);
        if (outS.rest) finishOut();
      }
      if (flip.length) {
        var p = flipS.rest ? 0 : flipS.x;
        flip.forEach(function (f) { f.el.style.transform = p ? "translate(" + (f.dx * p).toFixed(2) + "px," + (f.dy * p).toFixed(2) + "px)" : ""; });
        if (flipS.rest) flip = [];
      }
    });
    function forget(r) { if (r && r.url) { try { URL.revokeObjectURL(r.url); } catch (x) { /* already gone */ } r.url = ""; } }
    function tileAria(el, f) {
      var z = L === "zh";
      el.setAttribute("aria-label", f.name + ", " + size(f.size) + (z ? "。拖出，或按 Enter 移出示例" : ". Drag out or press Enter to remove from this demo"));
    }
    function tile(f, fresh) {
      var el = h("div", "xi-tile xi-file"), b = h("b"), s = h("span");
      el.innerHTML = SV(22, CI[kind(f)]); b.textContent = f.name; b.title = f.name; s.textContent = size(f.size);
      el.appendChild(b); el.appendChild(s); tileAria(el, f);
      el._rec = f; el.dataset.nc = ""; el.tabIndex = 0; el.setAttribute("role", "button");
      el.draggable = !!f.file;
      if (f._lift) el.classList.add("is-lifted");
      if (fresh && !RM) { el.style.opacity = 0; popEls.push(el); }
      /* mouse on a real file uses HTML5 drag (so it can reach the OS); everything else uses the pointer drag */
      el.addEventListener("pointerdown", function (e) {
        e.stopPropagation();
        if (e.pointerType === "mouse" && (e.button !== 0 || f.file)) return;
        if (v.hooks && v.hooks.down) v.hooks.down(e, f, el);
      });
      el.addEventListener("keydown", function (e) {
        if (e.key !== "Enter" && e.key !== " " && e.key !== "Delete" && e.key !== "Backspace") return;
        e.preventDefault(); e.stopPropagation();
        if (v.hooks && v.hooks.key && !f._lift) v.hooks.key(f, el);
      });
      el.addEventListener("dragstart", function (e) {
        e.stopPropagation();
        if (f._lift || !f.file || !e.dataTransfer) { e.preventDefault(); return; }
        var dt = e.dataTransfer;
        dt.effectAllowed = "copyMove";
        dt.setData("text/plain", f.name);
        try {
          if (!f.url && window.URL && URL.createObjectURL) f.url = URL.createObjectURL(f.file);
          if (f.url) dt.setData("DownloadURL", (f.type || "application/octet-stream") + ":" + f.name.replace(/:/g, "_") + ":" + f.url);
        } catch (x) { /* DownloadURL unsupported */ }
        try { dt.setData("application/x-shima-shelf", f.name); } catch (x) { /* custom types unsupported */ }
        el.classList.add("is-lifted"); v.outHint(true);
        if (v.hooks && v.hooks.h5) v.hooks.h5(f);
      });
      el.addEventListener("dragend", function (e) {
        if (!f._lift) el.classList.remove("is-lifted");
        v.outHint(false);
        if (v.hooks && v.hooks.h5) v.hooks.h5(null, e);
      });
      return el;
    }
    function paint(fresh) {
      grid.textContent = ""; popEls = [];
      files.forEach(function (f, i) { grid.appendChild(tile(f, i < fresh)); });
      if (popEls.length) { popS.snap(0); popS.setTarget(1); }
      empty.style.display = files.length ? "none" : "";
      cT.textContent = v.label[L];
      cN.textContent = files.length ? String(files.length) : "";
      if (v.onCount) v.onCount(files.length);
      paintBtns(); run(); if (v.eL && isl.cur) { isl.remeasure(); refit(isl, v); }
    }
    v.addFiles = function (list) {
      var arr = [].slice.call(list || []).filter(function (f) { return f && f.name; });
      if (!arr.length) return;
      if (outEl) finishOut();
      if (!files.length) until = Date.now() + TTL;
      arr.forEach(function (f) {
        var real = typeof File !== "undefined" && f instanceof File;
        files.unshift(f._r ? f : { _r: 1, name: f.name, size: f.size || 0, type: f.type || "", file: real ? f : null, url: "" });
      });
      files.slice(MAX).forEach(forget);
      files = files.slice(0, MAX); disarm(); paint(Math.min(arr.length, MAX));
    };
    function clearAll() { if (outEl) finishOut(); files.forEach(forget); files = []; until = 0; disarm(); paint(0); }
    function finishOut() {
      var r = outRec; outEl = null; outRec = null;
      var before = [].slice.call(grid.children).map(function (el) { return { rec: el._rec, r: el.getBoundingClientRect() }; });
      var i = files.indexOf(r); if (i >= 0) files.splice(i, 1);
      forget(r);
      if (!files.length) until = 0;
      disarm(); paint(0); flip = [];
      [].slice.call(grid.children).forEach(function (el) {
        for (var j = 0; j < before.length; j++) if (before[j].rec === el._rec) {
          var n = el.getBoundingClientRect(), dx = before[j].r.left - n.left, dy = before[j].r.top - n.top;
          if (Math.abs(dx) + Math.abs(dy) > 0.5) flip.push({ el: el, dx: dx, dy: dy });
        }
      });
      if (flip.length) { flipS.snap(1); flipS.setTarget(0); Loop.paint(); }
    }
    /* drag-out API for the stage around the island */
    v.has = function (r) { return files.indexOf(r) >= 0 && r !== outRec; };
    v.tileOf = function (r) { var c = grid.children; for (var i = 0; i < c.length; i++) if (c[i]._rec === r) return c[i]; return null; };
    v.kindOf = kind; v.sizeOf = size; v.forget = forget;
    v.lift = function (r, on) { r._lift = !!on; var el = v.tileOf(r); if (el) el.classList.toggle("is-lifted", !!on); };
    v.take = function (r) {
      if (outEl) finishOut();
      var el = v.tileOf(r); r._lift = false;
      if (!el || RM) { outRec = r; finishOut(); return; }
      outOp = el.classList.contains("is-lifted") ? 0.35 : 1; el.classList.remove("is-lifted"); el.style.transition = "none";
      outEl = el; outRec = r; outS.snap(1); outS.setTarget(0);
    };
    v.outHint = function (on) {
      hinting = !!on; hS.classList.toggle("is-hint", hinting);
      var z = L === "zh"; hS.textContent = hinting ? (z ? "拖出以使用" : "Drag out to use") : (z ? "仅在你的浏览器内" : "stays in your browser");
    };
    addB.addEventListener("click", function () {
      v.addFiles([
        { name: "island-mockup.png", size: 2202010 },
        { name: "Shima-notes.pdf", size: 40265318 },
        { name: "release-notes.md", size: 4301 }
      ]);
    });
    clrB.addEventListener("click", function () {
      if (!files.length) return;
      if (!armed) { armed = true; clrB.classList.add("is-arm"); paintBtns(); clearTimeout(armT); armT = setTimeout(disarm, 3000); return; }
      clearAll();
    });
    function texts() {
      var z = L === "zh";
      hT.textContent = z ? "中转站" : "File Shelf";
      v.outHint(hinting);
      [].slice.call(grid.children).forEach(function (el) { if (el._rec) tileAria(el, el._rec); });
      empty.textContent = z ? "把文件拖到岛上暂存，或添加示例文件。" : "Drag files onto the island, or add sample files.";
      drop.children[0].textContent = z ? "拖到岛上暂存" : "Drag onto the island to shelve";
      drop.children[1].textContent = z ? "松手暂存" : "Drop to shelve";
      paintBtns(); tick();
    }
    v.onLang = function (l) { L = l; texts(); cT.textContent = v.label[L]; v._hw = 0; };
    v.onHide = function () { disarm(); clearInterval(iv); };
    v.onShow = v.onVis = run;
    texts(); cT.textContent = v.label[L];
    onFonts(function () { refit(isl, v); });
    return v;
  };
  Island.utcOffset = utcOffset;
  window.ShimaIsland = Island;
  window.ShimaSpring = Spring;
  window.ShimaG3 = g3Path;

  // The same engine powers both static homepages.
  const mount = document.getElementById("hero-isl");
  if (!mount) return;
  const scene = mount.parentElement;
  const root = document.documentElement;
  const t = (zh, en) => lng() === "zh" ? zh : en;
  const modes = [...document.querySelectorAll("[data-demo]")];
  const hint = document.getElementById("hint");
  const initialHint = hint.textContent;
  const manual = document.getElementById("manual-copy");
  const bud = document.getElementById("bud");
  const theme = document.getElementById("theme");
  const darkSystem = matchMedia("(prefers-color-scheme: dark)");
  const isDark = () => root.dataset.theme ? root.dataset.theme === "dark" : darkSystem.matches;
  const time = document.getElementById("local-time");
  const copy = document.getElementById("copy");
  const code = document.getElementById("code");
  const status = document.getElementById("copy-status");
  const copyLabel = copy.textContent;
  let currentView, copyTimer, demoCopyId = 0;

  async function writeClipboard(text) {
    try {
      if (!navigator.clipboard?.writeText) return false;
      await navigator.clipboard.writeText(text);
      return true;
    } catch {
      return false;
    }
  }

  copy.addEventListener("click", async () => {
    clearTimeout(copyTimer);
    copy.disabled = true;
    status.textContent = "";
    status.classList.remove("is-success");
    copy.textContent = copyLabel;
    const success = await writeClipboard(code.textContent);
    copy.disabled = false;
    if (success) {
      copy.textContent = t("已复制", "Copied");
      status.classList.add("is-success");
      status.textContent = t("构建命令已复制到剪贴板。", "Build commands copied to clipboard.");
      copyTimer = setTimeout(() => { copy.textContent = copyLabel; status.textContent = ""; }, 2000);
    } else {
      status.textContent = t("复制失败，请手动复制上方命令。", "Copy failed. Please copy the commands above manually.");
      const range = document.createRange();
      range.selectNodeContents(code);
      const selection = window.getSelection();
      selection?.removeAllRanges();
      selection?.addRange(range);
    }
  });

  async function copyDemo(text) {
    const id = ++demoCopyId;
    manual.hidden = true;
    hint.textContent = t("正在复制…", "Copying…");
    const success = await writeClipboard(text);
    if (id !== demoCopyId) return false;
    hint.textContent = success ? t("已复制到剪贴板。", "Copied to clipboard.") :
      t("复制失败，请手动复制下方文本。", "Copy failed. Please copy the text below manually.");
    if (!success) {
      manual.value = text;
      manual.hidden = false;
      manual.focus({ preventScroll: true });
      manual.select();
    }
    return success;
  }

  function updateClock() {
    const now = new Date();
    const label = time.querySelector("time");
    label.textContent = label.dateTime = hhmm(now);
    time.querySelector("span").textContent = utcOffset(now);
    clearTimeout(updateClock.timer);
    if (!document.hidden) updateClock.timer = setTimeout(updateClock, 60000 - now.getTime() % 60000);
  }
  updateClock();
  document.addEventListener("visibilitychange", updateClock);

  // Let the engine measure real container widths. Only very narrow screens need scaling.
  function fitScene() {
    const width = scene.clientWidth;
    if (!width) return;
    const scale = Math.min(1, width / 356);
    mount.style.width = width / scale + "px";
    mount.style.transform = "scale(" + scale + ")";
  }
  fitScene();
  if ("ResizeObserver" in window) new ResizeObserver(fitScene).observe(scene);
  window.addEventListener("resize", fitScene);

  function syncControls(isl) {
    isl.root.classList.toggle("is-exp", isl.expanded);
    scene.style.minHeight = Math.ceil(isl.top + isl.H.t + 66) + "px";
    if (currentView === isl.cur.id) return;
    currentView = isl.cur.id;
    ++demoCopyId;
    manual.hidden = true;
    manual.value = "";
    bud.hidden = currentView !== "airpods";
    for (const mode of modes) {
      const active = mode.dataset.demo === currentView;
      mode.setAttribute("aria-pressed", active);
      if (active) hint.textContent = mode.dataset.hint;
    }
  }

  const island = new Island(mount, {
    views: modes.map(button => button.dataset.demo),
    initial: "music", sticky: true, hotkeys: true, top: 24,
    autoLight: isDark, onApply: syncControls, copyText: copyDemo
  });
  island.expand(true);
  hint.textContent = initialHint;
  function show(id) {
    if (island.tbOn) island.toolbar(false);
    island.setView(id);
    island.expand(true);
  }
  for (const mode of modes) mode.addEventListener("click", () => {
    show(mode.dataset.demo);
    hint.textContent = mode.dataset.hint;
  });
  for (const link of document.querySelectorAll("[data-try]")) {
    link.addEventListener("click", () => show(link.dataset.try));
  }
  time.addEventListener("click", () => show("clock"));

  let inEar = true;
  bud.addEventListener("click", () => {
    show("airpods");
    inEar = !inEar;
    island.views.airpods.bud(inEar);
    if (inEar) island.views.music.play();
    else island.views.music.pause();
    bud.textContent = inEar ? t("摘下左耳", "Remove left bud") : t("戴回左耳", "Put it back");
  });

  function syncTheme() {
    theme.setAttribute("aria-pressed", isDark());
    island.setTheme("auto");
  }
  theme.addEventListener("click", () => {
    root.dataset.theme = isDark() ? "light" : "dark";
    try { localStorage.setItem("shima-theme", root.dataset.theme); } catch {}
    syncTheme();
  });
  darkSystem.addEventListener("change", syncTheme);
  syncTheme();

  // Samples and touch gestures use pointer capture. Real files retain native drag-out on desktop.
  const shelf = island.views.shelf;
  let nativeDrag = null;
  function outsideCard(event) {
    const box = island.hb.getBoundingClientRect();
    return event.clientX < box.left || event.clientX > box.right ||
      event.clientY < box.top || event.clientY > box.bottom;
  }

  function removeTile(file) {
    if (!shelf.has(file)) return;
    shelf.take(file);
    island.live.textContent = file.name + t(" 已从演示中移除。", " removed from the demo.");
  }

  shelf.hooks = {
    key(file) {
      island.hb.focus({ preventScroll: true });
      removeTile(file);
    },
    down(start, file, tile) {
      if (!start.isPrimary || start.button !== 0) return;
      const id = start.pointerId;
      tile.setPointerCapture(id);
      let ghost;
      function move(event) {
        if (event.pointerId !== id) return;
        if (!ghost) {
          if (Math.hypot(event.clientX - start.clientX, event.clientY - start.clientY) < 6) return;
          ghost = h("span", "drag-preview");
          ghost.textContent = file.name;
          ghost.setAttribute("aria-hidden", "true");
          document.body.appendChild(ghost);
          shelf.lift(file, true);
        }
        ghost.style.transform = "translate(" + event.clientX + "px," + event.clientY + "px)";
        shelf.outHint(outsideCard(event));
      }
      function finish(event) {
        if (event.pointerId !== id) return;
        tile.removeEventListener("pointermove", move);
        tile.removeEventListener("pointerup", finish);
        tile.removeEventListener("pointercancel", finish);
        tile.removeEventListener("lostpointercapture", finish);
        if (!ghost) return;
        ghost.remove();
        shelf.lift(file, false);
        shelf.outHint(false);
        if (event.type === "pointerup" && outsideCard(event)) removeTile(file);
      }
      tile.addEventListener("pointermove", move);
      tile.addEventListener("pointerup", finish);
      tile.addEventListener("pointercancel", finish);
      tile.addEventListener("lostpointercapture", finish);
    },
    h5(file, event) {
      if (nativeDrag && event?.dataTransfer?.dropEffect !== "none" && outsideCard(event)) removeTile(nativeDrag);
      nativeDrag = file;
    }
  };

  scene.addEventListener("dragover", event => {
    const data = event.dataTransfer;
    if (!data || ![...data.types].some(type => type === "Files" || type === "text/plain")) return;
    event.preventDefault();
    if (nativeDrag) {
      data.dropEffect = outsideCard(event) ? "move" : "none";
    } else {
      data.dropEffect = "copy";
      scene.classList.add("is-over");
    }
  });
  scene.addEventListener("dragleave", event => {
    if (!scene.contains(event.relatedTarget)) scene.classList.remove("is-over");
  });
  scene.addEventListener("drop", event => {
    event.preventDefault();
    scene.classList.remove("is-over");
    const data = event.dataTransfer;
    if (nativeDrag) {
      if (outsideCard(event)) removeTile(nativeDrag);
      nativeDrag = null;
    } else if (data?.files.length) {
      show("shelf");
      shelf.addFiles(data.files);
    } else {
      const text = data?.getData("text/plain");
      if (!text?.trim()) return;
      show("clipboard");
      island.views.clipboard.add(text);
      manual.hidden = true;
      hint.textContent = t("已添加到演示。点击条目即可复制。", "Added to the demo. Click an entry to copy it.");
    }
  });

  const preview = document.getElementById("preview");
  if (preview?.showModal) {
    document.querySelectorAll("[data-zoom]").forEach(link => {
      link.addEventListener("click", event => {
        if (event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return;
        event.preventDefault();
        preview.querySelector("img")?.remove();
        const image = link.querySelector("img").cloneNode();
        image.loading = "eager";
        preview.appendChild(image);
        preview.showModal();
      });
    });
    preview.addEventListener("click", event => { if (event.target === preview) preview.close(); });
  }

  // Keep the statically generated version and both download links when all sources fail.
  async function refreshRelease() {
    const paths = [
      "/update.json",
      "https://raw.githubusercontent.com/Miruku-H/Shima/main/site/update.json",
      "https://api.github.com/repos/Miruku-H/Shima/releases/latest"
    ];
    for (const path of paths) {
      const controller = new AbortController();
      const timeout = setTimeout(() => controller.abort(), 5000);
      try {
        const response = await fetch(path, { cache: "no-cache", signal: controller.signal });
        if (!response.ok) continue;
        const data = await response.json();
        const raw = data.tag || data.tag_name || data.version;
        if (typeof raw !== "string" || !/^v?\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$/.test(raw)) continue;
        const tag = raw.startsWith("v") ? raw : "v" + raw;
        const date = new Date(data.publishedAt || data.published_at);
        const stamp = document.querySelector("[data-date]");
        if (!Number.isFinite(date.getTime()) || date < new Date(stamp.dateTime)) continue;
        stamp.textContent = stamp.dateTime = date.toISOString().slice(0, 10);
        document.querySelectorAll("[data-ver]").forEach(node => { node.textContent = tag; });
        document.querySelectorAll("[data-dl]").forEach(link => { link.href = "/download/" + tag + "/Shima.exe"; });
        document.querySelectorAll("[data-dl-gh]").forEach(link => {
          link.href = "https://github.com/Miruku-H/Shima/releases/download/" + tag + "/Shima.exe";
        });
        return;
      } catch {
        // Offline, timed out, or invalid JSON. Try the next release source.
      } finally {
        clearTimeout(timeout);
      }
    }
  }
  if (window.fetch && location.protocol !== "file:") refreshRelease();
})();