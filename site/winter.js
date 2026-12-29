// Shima's December scene. Keep the page usable before this file arrives.
(function () {
  "use strict";

  if (document.readyState === "loading") document.addEventListener("DOMContentLoaded", start, { once: true });
  else start();

  function start() {
    const root = document.documentElement;
    const sky = document.createElement("canvas");
    const ctx = sky.getContext("2d");
    if (!ctx || !document.querySelector("#hero") || !window.IntersectionObserver) return;
    const pi = Math.PI;
    const tau = pi * 2;
    const clamp = (n, min, max) => Math.min(max, Math.max(min, n));
    const reduce = matchMedia("(prefers-reduced-motion: reduce)");
    const labels = [];
    const stars = [];
    const night = () => root.classList.contains("x-night");
    let enabled = true;
    const moving = () => enabled && !reduce.matches;
    const localized = () => labels.forEach((fn) => fn(root.lang.startsWith("zh")));
    function control(host, className, zh, en) {
      const el = document.createElement("button");
      el.type = "button";
      el.className = className;
      labels.push((chinese) => {
        const label = chinese ? zh : en;
        el.title = label;
        el.setAttribute("aria-label", label);
      });
      host.appendChild(el);
      return el;
    }
    function seed(n) {
      return () => (n = (Math.imul(n, 1664525) + 1013904223) >>> 0) / 4294967296;
    }
    function circle(c, x, y, radius, color) {
      c.fillStyle = color;
      c.beginPath();
      c.arc(x, y, radius, 0, tau);
      c.fill();
    }
    function shape(c, color, points) {
      c.fillStyle = color;
      c.beginPath();
      for (const p of points) c.lineTo(...p);
      c.closePath();
      c.fill();
    }
    function stroke(c, color, width, x, y, u, v) {
      c.lineWidth = width;
      c.strokeStyle = color;
      c.beginPath();
      c.moveTo(x, y);
      c.lineTo(u, v);
      c.stroke();
    }
    const toggle = control(
      document.querySelector(".x-nav__in"),
      "winter-switch",
      "圣诞装饰与飘雪",
      "Christmas decorations and snow",
    );
    document.querySelector("#lang-switch").before(toggle);
    toggle.setAttribute("aria-pressed", "true");
    const arm = "M0 0V-10 M-3-8L0-5 3-8 M-2-3L0-2 2-3";
    toggle.innerHTML =
      '<svg viewBox="-12 -12 24 24" fill="none" stroke="currentColor" stroke-width="1.35" stroke-linecap="round" aria-hidden="true">' +
      Array.from({ length: 6 }, (_, i) => '<path transform="rotate(' + i * 60 + ')" d="' + arm + '"/>').join("") +
      "</svg>";
    sky.className = "winter-sky";
    sky.setAttribute("aria-hidden", "true");
    document.body.appendChild(sky);

    // Each bough is painted once. Only the lights and folded paper stars move.
    function bough(right) {
      const holder = document.createElement("div");
      holder.className = "winter-sprig" + (right ? " is-right" : "");
      document.querySelector("#hero").appendChild(holder);
      const art = document.createElement("canvas");
      art.setAttribute("aria-hidden", "true");
      holder.appendChild(art);
      const c = art.getContext("2d");
      art.width = 800;
      art.height = 670;
      c.scale(2, 2);
      c.lineCap = "round";
      const rnd = seed(right ? 938 : 427);
      const needles = ["#123e3a", "#214c43", "#2d6252", "#366959", "#508070", "#6e9481"];
      function twig(x, y, angle, length, frost) {
        c.save();
        c.translate(x, y);
        c.rotate(angle);
        stroke(c, "#5e4b2e", 1.8, 0, 0, length, 0);
        for (let layer = 0; layer < 2; layer++) {
          for (let j = 0; j < 30; j++) {
            const p = j / 30;
            const u = length * p;
            const len = (12 + rnd() * 18) * (1 - p * 0.45);
            const dir = j % 2 ? 1 : -1;
            const v = len * (0.32 + rnd() * 0.52) * dir;
            const color = needles[Math.floor(rnd() * 4) + layer * 2];
            shape(c, color, [
              [u - 3, 0],
              [u + len, v],
              [u + 3, dir * 2],
            ]);
          }
        }
        if (frost) {
          for (let j = 0; j < 12; j++) {
            const u = rnd() * length;
            stroke(c, "#e5f4edba", 1 + rnd(), u, -2, u + 12 + rnd() * 9, -5 - rnd() * 8);
          }
        }
        c.restore();
      }
      function branch(x, y, angle, len, count) {
        c.save();
        c.translate(x, y);
        c.rotate(angle);
        stroke(c, "#423527", 6, 0, 0, len, 0);
        for (let i = 0; i < count; i++) {
          const t = i / count;
          const dir = i % 2 ? 1 : -1;
          twig(len * t, 0, dir * (0.46 + rnd() * 0.43), (51 + 60 * rnd()) * (1 - 0.52 * t), rnd() > 0.3);
        }
        twig(len, 0, 0.02, 41, true);
        c.restore();
      }
      branch(-28, -16, 1.25 + rnd() * 0.15, right ? 194 : 147, 24);
      branch(36, -48, 0.13, right ? 235 : 292, 40);
      branch(-28, -17, 0.53, right ? 176 : 214, 32);
      branch(78, -36, 0.28, right ? 200 : 142, 21);
      // Warm pin lights sit on a curved copper thread.
      const wire = right
        ? [
            [12, 140],
            [83, 41],
            [166, 84],
            [214, 38],
            [290, 0],
          ]
        : [
            [8, 104],
            [90, 72],
            [132, 29],
            [250, 47],
            [337, -3],
          ];
      c.strokeStyle = "#cfab6a";
      c.lineWidth = 1.25;
      c.beginPath();
      for (let i = 1; i < wire.length; i++) {
        const [x0, y0] = wire[i - 1],
          [x1, y1] = wire[i];
        for (let j = 0; j <= 12; j++) {
          const t = j / 12,
            x = x0 + (x1 - x0) * t,
            y = y0 + (y1 - y0) * t + 13 * Math.sin(pi * t);
          c.lineTo(x, y);
          if (j % 4 === 0 && j < 12) {
            const bulb = document.createElement("i");
            bulb.className = "winter-bulb";
            bulb.style.cssText =
              (right ? "right:" : "left:") + x / 4 + "%;top:" + y / 3.35 + "%;animation-delay:-" + rnd() * 7 + "s";
            holder.appendChild(bulb);
          }
        }
      }
      c.stroke();
      for (const [x, y] of [
        [57, 83],
        [142, 47],
        [229, 20],
        [23, 143],
      ]) {
        for (const [u, v] of [
          [0, 0],
          [9, -4],
          [6, 7],
        ]) {
          const r = 4 + rnd() * 2;
          circle(c, x + u, y + v, r, "#8d2833");
          circle(c, x + u - 1, y + v - 1, r * 0.72, "#c0443c");
          circle(c, x + u - 2, y + v - 3, r * 0.25, "#ffe6c6");
        }
      }

      // Downsample the fine needles once to avoid sparkling pixels on phones.
      if (innerWidth < 700) {
        const small = document.createElement("canvas");
        small.width = 320;
        small.height = 268;
        const brush = small.getContext("2d");
        brush.imageSmoothingQuality = "high";
        brush.drawImage(art, 0, 0, 320, 268);
        c.clearRect(0, 0, 400, 335);
        c.drawImage(small, 0, 0, 400, 335);
      }
      function hang(x, y, anchor, size) {
        const el = control(holder, "winter-star", "拨动星星，抖落松枝上的雪", "Swing the star and shake off the snow");
        if (size < 60) el.classList.add("is-small");
        const height = size * 1.23;
        el.style.cssText =
          (right ? "right:" : "left:") +
          (x - size / 2) / 4 +
          "%;top:" +
          (y - height / 2) / 3.35 +
          "%;width:" +
          size / 4 +
          "%;height:" +
          height / 3.35 +
          "%;--pivot:" +
          ((anchor - y + height / 2) / height) * 100 +
          "%";
        // Alternating facets and the pierced centre echo the rose window in the wallpaper.
        let facets = "";
        for (let j = 0; j < 8; j++) {
          const length = j % 2 ? 27 : j % 4 ? 40 : 48;
          facets +=
            '<g transform="rotate(' +
            j * 45 +
            ')"><path fill="#b5782c" d="M0 0L-6 -14L0 -' +
            length +
            'Z"/><path fill="#ffdf89" d="M0 0L6 -14L0 -' +
            length +
            'Z"/><path fill="#fff3c9" d="M0 -8L1.8 -14L0 -' +
            length +
            'Z"/></g>';
        }
        el.innerHTML =
          '<svg viewBox="-50 -60 100 120" aria-hidden="true">' +
          facets +
          '<circle r="10" fill="#925d26" stroke="#ffebbd" stroke-width="2"/><circle r="6.5" fill="#fff5cd"/><path d="M0 47V52" stroke="#ac7127"/><path fill="#f6c363" d="M0 51L3 55 0 60-3 55Z"/></svg>';
        const star = { el, phase: rnd() * tau, speed: 0, angle: 0 };
        stars.push(star);
        el.addEventListener("pointerenter", (e) => {
          if (moving() && e.pointerType === "mouse") star.speed = right ? -48 : 48;
        });
        el.addEventListener("click", () => {
          if (reduce.matches) {
            el.classList.toggle("is-lit");
            return;
          }
          const b = el.getBoundingClientRect();
          star.speed = (star.angle > 0 ? -1 : 1) * 175;
          scatter(b.left + b.width / 2, b.top + b.height / 2, 35, true);
          scatter(b.left + b.width / 2, b.top * 0.6, 22, false);
        });
      }
      hang(right ? 119 : 121, right ? 224 : 200, 60, right ? 79 : 92);
      hang(right ? 226 : 245, right ? 105 : 111, 28, 46);
      return holder;
    }
    const left = bough(false),
      right = bough(true);

    // A winter panorama drawn at the actual footer width. Lamps are real
    // buttons; changing the theme or viewport preserves each house's state.
    function villageScene() {
      const host = document.createElement("div");
      host.className = "winter-village";
      document.querySelector(".x-foot").appendChild(host);
      const art = document.createElement("canvas");
      art.setAttribute("aria-hidden", "true");
      host.appendChild(art);
      const c = art.getContext("2d");
      const houses = [0.18, 0.34, 0.65, 0.81].map((x, i) => {
        const el = control(host, "winter-cabin", "小屋 " + (i + 1) + " 的灯", "Cabin " + (i + 1) + " lights");
        const home = { el, x, lit: i !== 1 };
        el.addEventListener("click", () => {
          home.lit = !home.lit;
          draw();
          const b = el.getBoundingClientRect();
          scatter(b.left + b.width / 2, b.top + 10, 18, home.lit);
        });
        return home;
      });
      function draw() {
        const w = host.clientWidth,
          h = host.clientHeight;
        if (!w || !h) return;
        const ratio = Math.min(2, devicePixelRatio || 1);
        art.width = w * ratio;
        art.height = h * ratio;
        c.setTransform(ratio, 0, 0, ratio, 0, 0);
        const dark = night(),
          rand = seed(31225);
        const snow = dark ? "#9aafcd" : "#faffff",
          ice = dark ? "#566d90" : "#c0d6de";
        const fir = dark ? "#112638" : "#215455",
          pine = dark ? "#203a50" : "#497878";
        function halo(x, y, r) {
          const g = c.createRadialGradient(x, y, 0, x, y, r);
          g.addColorStop(0, "#ffcc6499");
          g.addColorStop(1, "#ffb43c00");
          circle(c, x, y, r, g);
        }
        function tree(x, y, size, tone, trim) {
          c.save();
          c.translate(x, y);
          c.scale(size / 100, size / 100);
          c.fillStyle = tone;
          c.fillRect(-2, -25, 4, 29);
          for (let i = 4; i >= 0; i--) {
            const yy = -100 + 14 * i,
              r = 11 + i * 3.3;
            shape(c, tone, [
              [0, yy],
              [-r, yy + 33],
              [-r * 0.53, yy + 31],
              [-r * 0.7, yy + 35],
              [0, yy + 32],
              [r * 0.68, yy + 35],
              [r * 0.55, yy + 31],
              [r, yy + 33],
            ]);
            if (trim) {
              shape(c, snow, [
                [0, yy],
                [-r * 0.8, yy + 26],
                [-r * 0.4, yy + 20],
                [0, yy + 24],
                [r * 0.32, yy + 18],
                [r * 0.84, yy + 27],
              ]);
              for (let j = 0; j <= i + 2; j++) {
                const u = j / (i + 2) - 0.5;
                circle(c, 1.52 * r * u, yy + 29 - 14 * u * u, 1.32, "#ffda76");
              }
            }
          }
          if (trim) {
            halo(0, -102, 17);
            const star = [];
            for (let i = 0; i < 10; i++) {
              const a = (i * tau) / 10,
                r = i % 2 ? 3.3 : 8;
              star.push([r * Math.sin(a), -103 - r * Math.cos(a)]);
            }
            shape(c, "#ffc04b", star);
            circle(c, 0, -103, 2.6, "#fff7d0");
          }
          c.restore();
        }
        function drift(y, amp, phase, color) {
          c.fillStyle = color;
          c.beginPath();
          c.moveTo(0, h);
          for (let x = 0; x <= w + 4; x += 4)
            c.lineTo(
              x,
              y + amp * Math.sin((x / w) * tau * 1.5 + phase) + amp * 0.3 * Math.sin((x / w) * tau * 3 + phase),
            );
          c.lineTo(w, h);
          c.fill();
        }
        drift(0.48 * h, 0.08 * h, 1, dark ? "#273753" : "#d4e3e6");
        for (let i = 0; i < w / 6; i++) {
          const x = rand() * w;
          tree(x, 0.7 * h, h * (0.1 + rand() * 0.3), dark ? "#344863" : "#93b7bd", false);
        }
        drift(0.6 * h, 0.06 * h, 3, ice);
        for (let i = 0; i < w / 13; i++) {
          const x = rand() * w;
          tree(x, 0.83 * h, h * (0.12 + rand() * 0.37), pine, false);
        }
        drift(0.76 * h, 0.022 * h, 0, snow);
        tree(w * 0.5, h * 0.83, Math.min(h * 0.72, w * 0.33), fir, true);
        houses.forEach(({ el, x, lit }, i) => {
          const cx = w * x,
            base = h * (i === 0 || i === 3 ? 0.79 : 0.74),
            size = Math.min(h * 0.45, w * 0.145) * (i === 1 || i === 2 ? 0.82 : 1);
          el.style.left = cx + "px";
          el.style.top = base + "px";
          el.style.width = size + "px";
          el.style.height = size + "px";
          el.setAttribute("aria-pressed", String(lit));
          c.save();
          c.translate(cx, base);
          c.scale(size / 100, size / 100);
          const wood = dark ? "#4c3440" : "#a55043";
          c.fillStyle = wood;
          c.fillRect(17, -82, 11, 37);
          c.fillStyle = snow;
          c.fillRect(15, -86, 15, 7);
          shape(c, wood, [
            [-39, 0],
            [-39, -52],
            [0, -91],
            [39, -52],
            [39, 0],
          ]);
          shape(c, dark ? "#251f2c" : "#703e37", [
            [0, -91],
            [39, -52],
            [39, 0],
            [0, 0],
          ]);
          shape(c, fir, [
            [-50, -46],
            [0, -98],
            [50, -46],
            [42, -42],
            [0, -84],
            [-42, -42],
          ]);
          shape(c, snow, [
            [-52, -49],
            [0, -102],
            [52, -49],
            [48, -43],
            [0, -90],
            [-48, -43],
          ]);
          c.fillStyle = fir;
          c.fillRect(-9, -34, 18, 34);
          for (const x of [-24, 24]) {
            if (lit) halo(x, -25, 30);
            c.fillStyle = lit ? "#ffdb83" : "#243748";
            c.fillRect(x - 7, -35, 14, 18);
            stroke(c, wood, 2, x, -35, x, -17);
            stroke(c, wood, 2, x - 7, -26, x + 7, -26);
            stroke(c, snow, 3, x - 9, -16, x + 9, -16);
          }
          circle(c, 0, -60, 9, fir);
          circle(c, 0, -60, 6, lit ? "#ffdf96" : "#243748");
          if (lit) halo(0, -60, 18);
          c.restore();
        });
        for (const u of [0.015, 0.07, 0.105, 0.9, 0.934, 0.99])
          tree(w * u, h * 0.87, h * (0.43 + rand() * 0.36), fir, false);
        drift(0.827 * h, 0.042 * h, 2.7, ice);
        drift(0.89 * h, 0.046 * h, 0.6, snow);
        drift(0.98 * h, 0.038 * h, 4, dark ? "#849dbd" : "#e1eff4");
      }
      return { host, draw };
    }
    const village = villageScene();

    // Keep one viewport of weather, even on very long pages. Snow depth belongs
    // to the actual ledge, so it survives scrolling, sticky panels and relayout.
    let width = 0,
      height = 0,
      lastY = scrollY,
      wind = 0,
      lift = 0;
    const flakes = [],
      sparks = [];
    const pointer = { x: -1000, y: -1000, time: 0 };
    const banks = new Map(),
      visible = new Set();
    const ledges = new IntersectionObserver(
      (entries) => {
        for (const entry of entries) {
          if (entry.isIntersecting) visible.add(entry.target);
          else visible.delete(entry.target);
        }
        remeasure();
      },
      { rootMargin: "40px" },
    );

    function register(selector, max, radius = 15) {
      for (const el of document.querySelectorAll(selector)) {
        // Attach snow to the actual moving surface. A viewport canvas can lag
        // compositor scrolling, sticky positioning or a reveal transform by one frame.
        let host = el;
        if (el.classList.contains('x-desk')) {
          // Keep the desk's own clipping intact for its contents and wallpaper.
          host = document.createElement('div');
          host.className = 'winter-mount';
          el.before(host);
          host.append(el);
        }
        const cap = document.createElement('canvas');
        cap.className = 'winter-cap';
        cap.setAttribute('aria-hidden', 'true');
        host.classList.add('winter-ledge');
        host.append(cap);
        const pen = cap.getContext('2d');
        const shade = pen.createLinearGradient(0, -6, 0, 4);
        shade.addColorStop(0, '#ffffff');
        shade.addColorStop(.6, '#f1faff');
        shade.addColorStop(1, '#aec9db');
        banks.set(el, { el, host, cap, pen, shade, max, radius, depth: [], limit: [], stage: el.closest(".x-stage-item") });
        ledges.observe(el);
      }
    }
    register("#scr", 18, 24);
    register("#figs, .x-index, .x-table-wrap, .x-priv > .x-rev", 9, 0);
    register(".x-desk, #craft .x-shot, #tilt .x-shot", 11);
    register("#privacy, .x-foot, #craft", 18, 0);
    register("#faq .x-narrow", 13, 24);

    function prep(bank, w) {
      const old = bank.depth;
      const n = Math.ceil(w / 3);
      const depth = [], limit = [], edgeDrop = [], lipShape = [];
      const hero = bank.el.id === "scr";
      for (let i = 0; i <= n; i++) {
        const t = i / n,
          x = t * w,
          edge = Math.min(t, 1 - t);
        let cap = bank.max;
        if (hero) cap = width < 650 ? 7 : 10 + 8 * clamp((0.29 - edge) * 9, 0, 1);
        const ridge = 0.7 + 0.15 * Math.sin(0.034 * x) + 0.11 * Math.cos(0.107 * x) + 0.06 * Math.sin(0.214 * x);
        // Let snow collect in patches on hairline rules, and cover the full
        // width only where there is a solid window frame or a page boundary.
        const soft = bank.max === 9;
        const coverage = soft
          ? clamp((0.22 + Math.sin(x / 65) * 0.83 + Math.cos(x / 26) * 0.37) * Math.min(1, edge * 18), 0, 1)
          : 1;
        // These curves only depend on ledge geometry, not the current snow depth.
        edgeDrop.push(bank.radius ? .52 * bank.radius * Math.exp(-edge * w / (.43 * bank.radius)) : 0);
        lipShape.push(2.5 + Math.cos(x / 16) + 2.8 * Math.pow(Math.max(0, Math.sin(x / 23)), 12));
        const size = cap * ridge * coverage;
        limit.push(size);
        depth.push(old.length ? Math.min(size, old[Math.round(t * (old.length - 1))]) : size * 0.48);
      }
      bank.depth = depth;
      bank.limit = limit;
      bank.width = w;
      bank.lip = lipShape;
      bank.drop = edgeDrop;
      bank.shape = null;
      const capHeight = bank.el.id === 'privacy' ? 94 : 46;
      bank.cap.width = Math.ceil(w * Math.min(2, devicePixelRatio || 1));
      bank.cap.height = Math.round(capHeight * Math.min(2, devicePixelRatio || 1));
      bank.cap.style.height = capHeight + 'px';
      bank.pen.setTransform(bank.cap.width / w, 0, 0, bank.cap.height / capHeight, 0, 0);
    }
    function inView(list) {
      list.length = 0;
      for (const el of visible) {
        const bank = banks.get(el);
        if (bank.stage?.inert) continue;
        const b = el.getBoundingClientRect();
        if (b.width < 12) continue;

        const localWidth = bank.host.offsetWidth;
        if (localWidth < 1) continue;
        if (bank.width !== localWidth) prep(bank, localWidth);
        bank.x = b.left;
        bank.y = b.top;
        list.push(bank);
      }
    }
    function ridge(b, t) {
      const bulbs = b.el.id === 'privacy';
      if (b.shape && b.reduced === reduce.matches && !bulbs) return;
      // Geometry changes only when snow lands, is swept away, or the ledge
      // resizes. Draw the same local path on smooth and sticky scroll frames.
      if (!b.shape || b.reduced !== reduce.matches) {
        const { width: w, depth, limit } = b;
        const n = depth.length - 1, cap = reduce.matches ? limit : depth;
        const path = new Path2D();
        let start = 0;
        while (start <= n) {
          if (cap[start] < .12) { start++; continue; }
          let end = start;
          while (end < n && cap[end + 1] >= .12) end++;
          path.moveTo(w * start / n, b.drop[start] - cap[start]);
          for (let i = start + 1; i <= end; i++)
            path.lineTo(w * i / n, b.drop[i] - cap[i]);
          for (let i = end; i >= start; i--) {
            const lip = b.lip[i] * Math.min(1, cap[i] / 4);
            path.lineTo(w * i / n, b.drop[i] + lip);
          }
          path.closePath();
          start = end + 1;
        }
        b.shape = path;
        b.reduced = reduce.matches;
      }
      const ctx = b.pen;
      ctx.clearRect(0, 0, b.width, 94);
      ctx.save();
      ctx.translate(0, 24);
      if (bulbs) garland(b, t, ctx);
      ctx.fillStyle = b.shade;
      ctx.strokeStyle = "#7693ae50";
      ctx.lineWidth = .8;
      ctx.fill(b.shape);
      ctx.stroke(b.shape);
      ctx.restore();
    }

    function scatter(x, y, count, gold) {
      if (!moving()) return;
      while (count-- > 0 && sparks.length < 155) {
        const a = Math.random() * tau,
          speed = 32 + Math.random() * 142;
        sparks.push({
          x,
          y,
          vx: Math.cos(a) * speed,
          vy: Math.sin(a) * speed - 80,
          size: 1 + Math.random() * (gold ? 5 : 2.6),
          age: 0,
          life: 0.55 + Math.random() * 0.65,
          gold,
        });
      }
      schedule();
    }
    function sweep(e) {
      if (!moving() || !e.isPrimary) return;
      const now = performance.now();
      const x = e.clientX,
        y = e.clientY;
      const prev = now - pointer.time < 95 && e.type !== "pointerdown";
      const dx = prev ? x - pointer.x : 0;
      pointer.x = x;
      pointer.y = y;
      pointer.time = now;
      const span = e.pointerType === "touch" ? 47 : 34;
      for (const b of surfaces) {
        if (Math.abs(y - b.y) > 23 || x < b.x - 6 || x > b.x + b.width + 6) continue;
        let amount = 0;
        const lo = x - b.x - Math.max(0, dx),
          hi = x - b.x - Math.min(0, dx);
        for (let i = 0; i < b.depth.length; i++) {
          const u = (b.width * i) / (b.depth.length - 1);
          const d = Math.max(0, lo - u, u - hi);
          if (d >= span) continue;
          const cleared = b.depth[i] * Math.min(1, (1 - d / span) * 2.2);
          b.depth[i] -= cleared;
          amount += cleared;
        }
        if (amount > 0) b.shape = null;
        if (amount > 1) scatter(x, b.y - 3, Math.min(24, Math.ceil(amount / 5)), false);
      }
    }
    function flake(initial) {
      const z = Math.random();
      return {
        x: Math.random() * width,
        y: initial ? Math.random() * height : -10,
        z,
        r: 0.85 + z * z * 2.15,
        phase: Math.random() * tau,
        vx: 0,
        vy: 0,
        crystal: z > 0.94,
      };
    }
    function land(f, oldY) {
      for (const b of surfaces) {
        const u = (f.x - b.x) / b.width;
        if (u < 0 || u > 1 || f.y < b.y - 23 || oldY > b.y + 3) continue;
        const i = Math.round(u * (b.depth.length - 1));
        if (b.limit[i] < 0.12 || f.y < b.y - b.depth[i]) continue;
        b.shape = null;
        for (let j = Math.max(0, i - 10); j <= Math.min(b.depth.length - 1, i + 10); j++) {
          const dist = (j - i) / 5;
          b.depth[j] = Math.min(b.limit[j], b.depth[j] + f.r * 1.15 * Math.exp(-dist * dist));
        }
        return true;
      }
      return false;
    }
    const crystal = new Path2D();
    for (let i = 0; i < 6; i++) {
      const a = (i * tau) / 6,
        c = Math.cos(a),
        s = Math.sin(a);
      crystal.addPath(new Path2D(arm), new DOMMatrix([c, s, -s, c, 0, 0]));
    }
    function glint(x, y, size, brush = ctx) {
      brush.save();
      brush.translate(x, y);
      brush.scale(size, size);
      brush.fillStyle = "#ffdc8a";
      brush.beginPath();
      brush.moveTo(0, -1.5);
      brush.quadraticCurveTo(0.1, -0.08, 1, 0);
      brush.quadraticCurveTo(0.1, 0.08, 0, 1.5);
      brush.quadraticCurveTo(-0.1, 0.08, -1, 0);
      brush.quadraticCurveTo(-0.1, -0.08, 0, -1.5);
      brush.fill();
      brush.restore();
    }
    // Rasterize the two tiny snow textures once. Reuse the same backing store
    // for the whole spray rather than tessellating hundreds of circles per frame.
    const snow = document.createElement("canvas");
    snow.width = 48;
    snow.height = 16;
    const snowCtx = snow.getContext("2d");
    circle(snowCtx, 8, 8, 6, "#fff");
    circle(snowCtx, 24, 9.4, 7.4, "#92adc566");
    circle(snowCtx, 24, 8, 6, "#fff");
    circle(snowCtx, 40, 8, 6, "#f4fbff");
    function snowfall(t, dt) {
      const dark = night(),
        recent = t - pointer.time < 320;
      const drag = Math.exp(-dt * 3.8);
      for (const f of flakes) {
        const last = f.y,
          dx = f.x - pointer.x,
          dy = f.y - pointer.y;
        if (recent && dx * dx + dy * dy < 88 * 88) {
          const force = Math.max(0, 1 - Math.hypot(dx, dy) / 88) * dt * 27;
          f.vx += dx * force;
          f.vy += dy * force;
        }
        f.vx *= drag;
        f.vy *= drag;
        f.x += dt * (f.vx + Math.sin(t * 0.00088 + f.phase) * 16 + wind * (0.4 + f.z));
        f.y += dt * (f.vy + 24 + 52 * f.z - lift * (0.12 + 0.31 * f.z));
        if (f.x < -10) f.x += width + 20;
        if (f.x > width + 10) f.x -= width + 20;
        if (f.y > height + 10 || land(f, last)) {
          Object.assign(f, flake(false));
          continue;
        }
        if (f.y < -12) f.y = height + 8;
        const margin = Math.abs(f.x / width - 0.5) * 2;
        const alpha = (0.46 + 0.42 * f.z) * (0.24 + 0.76 * clamp((margin - 0.47) * 2.4, 0, 1));
        ctx.globalAlpha = alpha;
        if (f.crystal && margin > 0.73) {
          ctx.save();
          ctx.translate(f.x, f.y);
          ctx.rotate(f.phase + t * 0.00023);
          ctx.scale(0.64, 0.64);
          ctx.strokeStyle = dark ? "#e4f3ff" : "#8fabba";
          ctx.lineWidth = 1.35;
          ctx.stroke(crystal);
          ctx.restore();
        } else {
          const r = f.r * 4 / 3;
          ctx.drawImage(snow, dark ? 32 : f.z > .5 ? 16 : 0, 0, 16, 16, f.x - r, f.y - r, r * 2, r * 2);
        }
      }
      ctx.globalAlpha = 1;
    }
    function powder(dt) {
      for (let i = sparks.length - 1; i >= 0; i--) {
        const p = sparks[i];
        p.age += dt;
        if (p.age >= p.life) {
          sparks.splice(i, 1);
          continue;
        }
        p.vy += 265 * dt;
        p.vx *= Math.exp(-1.9 * dt);
        p.x += p.vx * dt;
        p.y += p.vy * dt;
        ctx.globalAlpha = 1 - p.age / p.life;
        if (p.gold) glint(p.x, p.y, p.size);
        else circle(ctx, p.x, p.y, p.size, "#f1faff");
      }
      ctx.globalAlpha = 1;
    }

    // A small light follows the visitor through the garland. Cache the halo
    // once instead of building gradients in the scrolling render loop.
    const glow = document.createElement("canvas");
    glow.width = glow.height = 64;
    const glowCtx = glow.getContext("2d");
    const light = glowCtx.createRadialGradient(32, 32, 0, 32, 32, 32);
    light.addColorStop(0, "#ffce72d9");
    light.addColorStop(0.28, "#ffbd4f61");
    light.addColorStop(1, "#ffa33100");
    circle(glowCtx, 32, 32, 32, light);
    function garland(b, t, ctx) {
      const w = b.width,
        y = 0;
      const pitch = w / Math.max(2, Math.round(w / 230));
      const offset = (u) => y + 2 + Math.abs(Math.sin((pi * u) / pitch)) * (w < 620 ? 17 : 30);
      ctx.strokeStyle = "#ab865e";
      ctx.lineWidth = 0.94;
      ctx.beginPath();
      for (let x = 0; x <= w; x += 3) ctx.lineTo(x, offset(x));
      ctx.stroke();
      for (let x = pitch / 10; x < w; x += pitch / 5) {
        const v = offset(x) + 5;
        const near = clamp(1 - Math.hypot(x + b.x - pointer.x, v + b.y - pointer.y) / 108, 0, 1);
        const strength = reduce.matches ? 0.7 : 0.63 + 0.21 * Math.sin(x * 0.06 + t * 0.0019) + near * 0.85;
        const radius = 20 * strength;
        stroke(ctx, "#b49263", 1.4, x, v - 6, x, v);
        ctx.drawImage(glow, x - radius, v - radius, radius * 2, radius * 2);
        if (near > 0.1 && !reduce.matches) glint(x, v, near * 11, ctx);
        circle(ctx, x, v, 2 + strength, "#fff0be");
      }
    }

    function scrollStars(t) {
      // Keep the scroll feedback in the outer gutters, clear of the content.
      if (Math.abs(wind) < 6 || lastY < height * 0.3) return;
      const pulse = Math.min(1, Math.abs(wind) / 95);
      const margin = clamp((width - 1072) * 0.21, 9, 78);
      for (let j = 0; j < 2; j++) {
        for (let i = 0; i < 6; i++) {
          const u = lastY * 0.38 + (i * height) / 6 + j * height * 0.37;
          const y = height - (u % height),
            v = y / height;
          const x = margin * (1 + 0.36 * Math.sin(u / 160 + j));
          const size = (2.8 + Math.sin(i * 5 + t * 0.002) * 1.1) * pulse;
          ctx.globalAlpha = Math.sin(pi * v) * pulse;
          glint(j ? width - x : x, y, size);
        }
      }
      ctx.globalAlpha = 1;
    }

    const surfaces = [];
    let pixelBudget = 1000000, frames = 0, cost = 0;
    function fitCanvas() {
      const ratio = Math.min(devicePixelRatio || 1, 1.25,
        Math.max(.55, Math.sqrt(pixelBudget / (width * height))));
      const w = Math.round(width * ratio), h = Math.round(height * ratio);
      if (sky.width !== w) sky.width = w;
      if (sky.height !== h) sky.height = h;
      ctx.setTransform(ratio, 0, 0, ratio, 0, 0);
    }
    function adaptSnow(elapsed) {
      // Reduce particle fill cost before sacrificing refresh rate. A long tab
      // suspension or a single slow paint must not bias the next sample.
      if (elapsed <= 0 || elapsed > 100) return;
      cost += elapsed;
      if (++frames < 48) return;
      const avg = cost / frames;
      const next = avg > 13 ? Math.max(350000, pixelBudget * .72)
        : avg < 10 ? Math.min(1000000, pixelBudget * 1.1) : pixelBudget;
      frames = cost = 0;
      if (next !== pixelBudget) { pixelBudget = next; fitCanvas(); }
    }
    let geometryDirty = true,
      task = 0,
      previous = 0;
    function frame(t) {
      task = 0;
      if (document.hidden || !enabled) return;
      // Follow the display cadence. Background time never advances the physics.
      const elapsed = previous ? Math.max(0, t - previous) : 0;
      const delta = scrollY - lastY;
      const dt = Math.min(0.055, elapsed / 1000);
      if (moving()) adaptSnow(elapsed);
      previous = t;
      lastY = scrollY;
      const speed = clamp(delta / Math.max(0.004, dt), -1600, 1600);
      wind += (speed * 0.09 - wind) * Math.min(1, dt * 4);
      lift += (speed - lift) * Math.min(1, dt * 7);
      if (geometryDirty) {
        geometryDirty = false;
        inView(surfaces);
      } else if (delta) {
        // Snow is attached to the panels. Only collision coordinates need updating.
        for (const b of surfaces) {
          if (b.stage) b.y = b.el.getBoundingClientRect().top;
          else b.y -= delta;
        }
      }
      ctx.clearRect(0, 0, width, height);
      for (const b of surfaces) if (b.y >= -90 && b.y < height + 30) ridge(b, t);
      if (moving()) {
        snowfall(t, dt);
        scrollStars(t);
        powder(dt);
        if (lastY < 500)
          for (const s of stars) {
            s.speed += (-s.angle * 26 - s.speed * 2.7 + Math.sin(t * 0.0016 + s.phase) * 43 + wind * 0.55) * dt;
            s.angle = clamp(s.angle + s.speed * dt, -27, 27);
            s.el.style.transform = "rotate(" + s.angle.toFixed(2) + "deg)";
          }
        schedule();
      }
    }
    function remeasure() {
      geometryDirty = true;
      schedule();
    }
    function schedule() {
      if (enabled && !document.hidden && !task) task = requestAnimationFrame(frame);
    }
    function resize() {
      width = document.documentElement.clientWidth;
      height = innerHeight;
      frames = cost = 0;
      for (const bank of banks.values()) bank.width = 0;
      fitCanvas();
      flakes.length = 0;
      for (let i = 0; i < clamp((width * height) / 9400, 60, 205); i++) flakes.push(flake(true));
      invalidateVillage();
      remeasure();
    }
    const villageObserver = new IntersectionObserver(([entry]) => {
      villageVisible = entry.isIntersecting;
      if (enabled && villageVisible && villageDirty) invalidateVillage();
    }, { rootMargin: "180px" });
    let villageDirty = true, villageVisible = false;
    villageObserver.observe(village.host);
    function invalidateVillage() {
      villageDirty = !enabled || !villageVisible;
      if (!villageDirty) village.draw();
    }
    function refresh() {
      previous = 0;
      root.classList.toggle("winter-active", enabled);
      for (const el of [sky, left, right, village.host]) el.hidden = !enabled;
      toggle.setAttribute("aria-pressed", String(enabled));
      sparks.length = 0;
      for (const s of stars) {
        s.speed = 0;
        s.angle = 0;
        s.el.style.transform = "";
      }
      if (enabled) resize();
    }
    toggle.addEventListener("click", () => {
      enabled = !enabled;
      refresh();
    });
    window.addEventListener("pointermove", sweep, { passive: true });
    window.addEventListener("pointerdown", sweep, { passive: true });
    document.addEventListener("click", (e) => {
      if (e.target.closest("button,a,summary,input,dialog,video,[role=button],.x-desk,#scr,.x-shot")) return;
      if (e.detail && !window.getSelection()?.toString()) scatter(e.clientX, e.clientY, 14, true);
    });
    window.addEventListener("resize", resize);
    window.addEventListener("scroll", schedule, { passive: true });
    document.addEventListener("transitionend", remeasure, true);
    document.addEventListener("shima:lang", remeasure);
    const stages = new MutationObserver(remeasure);
    for (const bank of banks.values()) if (bank.stage) stages.observe(bank.stage, { attributes: true, attributeFilter: ["inert"] });
    document.addEventListener("visibilitychange", () => {
      previous = 0;
      if (document.hidden) {
        cancelAnimationFrame(task);
        task = 0;
      } else schedule();
    });
    if (reduce.addEventListener) reduce.addEventListener("change", refresh);
    new MutationObserver(localized).observe(root, { attributes: true, attributeFilter: ["lang"] });
    let dark = night();
    new MutationObserver(() => {
      if (dark !== night()) {
        dark = night();
        invalidateVillage();
        schedule();
      }
    }).observe(root, { attributes: true, attributeFilter: ["class"] });
    if (window.ResizeObserver) {
      const observer = new ResizeObserver(remeasure);
      observer.observe(document.body);
      for (const el of banks.keys()) observer.observe(el);
    }
    localized();
    refresh();
  }
})();
