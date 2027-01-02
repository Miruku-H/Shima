/* Native WPF captures. The page animates their presentation, never redraws their contents. */
(() => {
  'use strict';
  const $ = (q, root = document) => root.querySelector(q);
  const all = (q, root = document) => Array.from(root.querySelectorAll(q));
  const desk = (name) => $('[data-demo="' + name + '"]');
  const lng = () => (document.documentElement.lang.startsWith('zh') ? 'zh' : 'en');
  const text = (zh, en) => (lng() === 'zh' ? zh : en);
  const rm = matchMedia('(prefers-reduced-motion: reduce)');
  const night = () => document.documentElement.classList.contains('x-night');
  const tone = () => (night() ? 'light' : 'dark');
  const demos = { seekDemo: 'seek', taskDemo: 'tasks', greeting: 'year' };
  const demoId = (mode, surface) => 'v210-' + demos[mode] + '-' + lng() + '-' + surface;
  const saveData = () => navigator.connection?.saveData === true;
  const url = (name, animated = false) => name.startsWith('v210-')
    ? '/v210/motion/' + name.slice(5) + (animated ? '' : '-still') + '.png'
    : '/native/' + name + (animated && !rm.matches ? '-motion' : '') + '.png';
  const press = (el, yes) => el.setAttribute('aria-pressed', String(yes));
  const group = (sel, key, value) => all(sel).forEach((el) => press(el, el.dataset[key] === String(value)));
  const scrIn = $('#scr-in'),
    heroImg = $('#hero-img'),
    pad2 = (n) => String(n).padStart(2, '0');
  /* taskbar tray: the visitor's real clock */
  var tbTime = document.getElementById('tb-time'),
    tbDate = document.getElementById('tb-date');
  var tray = function () {
    if (!tbTime) return;
    var d = new Date(),
      loc = lng() === 'zh' ? 'zh-CN' : 'en-US';
    try {
      tbTime.textContent = d.toLocaleTimeString(loc, { hour: 'numeric', minute: '2-digit' });
      if (tbDate)
        tbDate.textContent = d.toLocaleDateString(loc, { year: 'numeric', month: 'numeric', day: 'numeric' });
    } catch (e) {
      tbTime.textContent = pad2(d.getHours()) + ':' + pad2(d.getMinutes());
      if (tbDate) tbDate.textContent = d.getFullYear() + '/' + (d.getMonth() + 1) + '/' + d.getDate();
    }
  };
  tray();
  setInterval(tray, 10000);
  document.addEventListener('shima:lang', tray);

  /* wallpaper: the night layer joins only once night is needed or the page is idle; its drift pauses off-screen */
  (function () {
    var wall = document.getElementById('hero-wall'),
      root = document.documentElement;
    if (!wall) return;
    var nl = false,
      mo = null;
    var needNight = function () {
      if (nl) return;
      nl = true;
      wall.classList.add('x-nl');
      var ni = document.getElementById('hero-img-night');
      if (ni) ni.loading = 'eager'; /* the stages need it even when the hero is scrolled away */
      if (mo) {
        mo.disconnect();
        mo = null;
      }
    };
    if (root.classList.contains('x-night')) needNight();
    else {
      var dn = document.getElementById('dn');
      if (dn) {
        dn.addEventListener('pointerdown', needNight);
        dn.addEventListener('click', needNight);
      }
      if ('MutationObserver' in window) {
        mo = new MutationObserver(function () {
          if (parseFloat(root.style.getPropertyValue('--x-vm')) > 0) needNight();
        });
        mo.observe(root, { attributes: true, attributeFilter: ['style', 'class'] });
      }
      var idle = function () {
        if ('requestIdleCallback' in window) requestIdleCallback(needNight, { timeout: 4000 });
        else setTimeout(needNight, 2500);
      };
      if (document.readyState === 'complete') idle();
      else window.addEventListener('load', idle);
    }
    if ('IntersectionObserver' in window) {
      new IntersectionObserver(function (es) {
        scrIn.classList.toggle('x-off', !es[0].isIntersecting);
      }).observe(scrIn);
    }
    /* the demo stages reuse the hero's two wallpapers, already in the page: hand each loaded image to the stage backdrops */
    var stages = [].slice.call(document.querySelectorAll('.x-desk, .x-split-dark'));
    var feed = function (img, prop) {
      var put = function () {
        var src = img.currentSrc || img.src;
        if (!src || !img.naturalWidth) return;
        var v = 'url("' + src.replace(/"/g, '%22') + '")';
        stages.forEach(function (el) {
          el.style.setProperty(prop, v);
        });
      };
      if (img.complete && img.naturalWidth) put();
      else img.addEventListener('load', put);
    };
    if (heroImg) feed(heroImg, '--x-wp-d');
    var nightImg = document.getElementById('hero-img-night');
    if (nightImg) feed(nightImg, '--x-wp-n');
  })();
  // Keep the capture at its original aspect ratio. Only the empty WPF surface
  // behind the two recordings changes shape. Split islands keep their transparent gaps.
  // Spring physics mirror src/Shima.App/Core/SpringValue.cs & IslandWindow.ConfigureFeel.
  const separate = (id) => /^(dock|context|privacy|running|orb|rose|exit|usb|v210-tasks)-/.test(id);
  const topPinnedCard = (id) => /^(agy|alt|files|clipboard|swatch|keys|dock|context|v210-tasks|v210-seek)-/.test(id);
  function captureMotion(button) {
    let frame = 0, previous, current, goal, outgoing, elapsed, lastTick, startedAt;
    let params, outAlpha, outVel, inAlpha, inVel, inParams, outParams, outDir, inDir, pinTop;
    const velocity = [0, 0, 0];
    const prop = (name, value) => button.style.setProperty('--m-' + name, value);
    const clamp = (v) => Math.max(0, Math.min(1, v));
    const ease = (v) => {
      const x = clamp(v);
      return x * x * (3 - 2 * x);
    };
    function springProfile(from, to, opening) {
      if (opening) return [[300, 19], [250, 19], [270, 20]];
      const [fw, fh] = from.size;
      const [tw, th] = to.size;
      if (to.airpods && th > fh + 4) return [[460, 31], [420, 30], [440, 30]];
      if (Math.abs(tw - fw) < 2 && Math.abs(th - fh) > 1) return [[300, 31], [300, 31], [300, 31]];
      if (tw + th > fw + fh) return [[260, 20], [190, 21], [215, 21]];
      return [[200, 25], [270, 23], [240, 23]];
    }
    function stop() {
      if (!frame && !previous) return;
      cancelAnimationFrame(frame);
      frame = 0;
      previous?.remove();
      previous = null;
      button.classList.remove('morphing', 'morph-top');
      const incoming = button.firstElementChild;
      if (incoming) {
        incoming.style.removeProperty('width');
        incoming.style.removeProperty('height');
      }
      for (const key of ['w', 'h', 'cap', 'plate', 'ink', 'in-y', 'mask', 'shell', 'base'])
        button.style.removeProperty('--m-' + key);
    }
    function measure(img, id) {
      const width = img.offsetWidth, height = img.offsetHeight;
      const scale = width / (img.naturalWidth || img.videoWidth || img.width) * 2;
      const radius = height <= 66 * scale ? height / 2 : 26 * scale;
      return {
        size: [width, height, radius],
        split: separate(id),
        intro: id.startsWith('intro-'),
        airpods: id.startsWith('pods-'),
        topCard: topPinnedCard(id),
        light: id.endsWith('-light'),
      };
    }
    function draw() {
      const [w, h, r] = current;
      const radius = Math.min(h / 2, Math.max(2, r));
      prop('w', w + 'px');
      prop('h', h + 'px');
      prop('cap', (radius + 1) + 'px');
      // Hide the embedded rim until the spring settles. Keep native 1:1 content
      // size clipped inside the morphing shell, matching WPF IslandWindow.
      const split = outgoing.split || goal.split;
      const settle = ease((elapsed - .32) / .16);
      const ink = clamp(inAlpha);
      const plate = outgoing.split ? (goal.split ? 0 : ink) : (goal.split ? 1 - ink : 1);
      prop('plate', plate * (1 - settle));
      prop('ink', ink);
      prop('in-y', ((1 - ink) * inDir).toFixed(2) + 'px');
      if (!goal.split) {
        const [, , tr] = goal.size;
        const inset = (1 - settle) * (goal.intro ? 3 : 1.8);
        prop('mask', 'inset(' + inset + 'px round ' + Math.max(0, tr - inset) + 'px)');
      }
      if (previous) {
        const prevOp = clamp(outAlpha);
        previous.style.opacity = prevOp;
        const outY = (1 - prevOp) * outDir;
        previous.style.transform = pinTop
          ? 'translate(-50%, ' + outY.toFixed(2) + 'px)'
          : 'translate(-50%, calc(-50% + ' + outY.toFixed(2) + 'px))';
        if (outAlpha <= 0.005) {
          previous.remove();
          previous = null;
        }
      }
    }
    function tick(now) {
      if (rm.matches || document.hidden) return stop();
      const dt = Math.max(0, Math.min(.05, (now - lastTick) / 1000));
      lastTick = now;
      elapsed += dt;
      if (elapsed >= 1.2 || now - startedAt >= 1500) return stop();
      // Semi-implicit Euler with 1/240s substeps matching SpringValue.cs.
      const steps = Math.max(1, Math.ceil(dt * 240));
      const step = dt / steps;
      for (let n = 0; n < steps; ++n) {
        for (let i = 0; i < 3; ++i) {
          const [k, d] = params[i];
          velocity[i] += (k * (goal.size[i] - current[i]) - d * velocity[i]) * step;
          current[i] += velocity[i] * step;
        }
        inVel += (inParams[0] * (1 - inAlpha) - inParams[1] * inVel) * step;
        inAlpha += inVel * step;
        if (previous) {
          outVel += (outParams[0] * (0 - outAlpha) - outParams[1] * outVel) * step;
          outAlpha += outVel * step;
        }
      }
      draw();
      const geomAtRest =
        Math.abs(goal.size[0] - current[0]) < 0.25 && Math.abs(velocity[0]) < 1.25 &&
        Math.abs(goal.size[1] - current[1]) < 0.25 && Math.abs(velocity[1]) < 1.25 &&
        Math.abs(goal.size[2] - current[2]) < 0.25 && Math.abs(velocity[2]) < 1.25;
      const fadeAtRest = Math.abs(1 - inAlpha) < 0.01 && Math.abs(inVel) < 0.05 && !previous;
      if (geomAtRest && fadeAtRest && elapsed >= 0.48) return stop();
      frame = requestAnimationFrame(tick);
    }
    function swap(image, incoming, id, animate) {
      const from = button.dataset.frame;
      const opening = !from && id.startsWith('intro-');
      const play = animate && (opening || from) && from !== id && !rm.matches && !document.hidden;
      const moving = !!frame;
      const midSize = moving ? current.slice() : null;
      const prevAlpha = moving ? clamp(inAlpha) : 1;
      const start = play && !opening && measure(image, from);
      stop();
      image.replaceWith(incoming);
      button.dataset.frame = id;
      if (!play) return;
      const end = measure(incoming, id);
      if (!end.size[0] || (!opening && !start.size[0])) return;
      outgoing = opening
        ? { ...end, size: [54, 8, 4] }
        : midSize ? { ...start, size: midSize } : start;
      current = outgoing.size.slice();
      goal = end;
      if (moving) {
        // Reversal velocity retention (ReversalRetain = 0.3) matching SpringValue.SetTarget.
        for (let i = 0; i < 3; ++i) {
          if (velocity[i] * (goal.size[i] - current[i]) < 0) velocity[i] *= 0.3;
        }
      } else {
        velocity.fill(0);
      }
      const sameSize = Math.abs(current[0] - end.size[0]) < 0.5 && Math.abs(current[1] - end.size[1]) < 0.5;
      const sameCaptureSize = !opening && Math.abs(start.size[0] - end.size[0]) < 0.5 && Math.abs(start.size[1] - end.size[1]) < 0.5;
      // Leave seeking and volume scrubbing immediate.
      const scrub = /^(audio\/|seek-)/;
      if (sameSize) {
        if (opening || scrub.test(id) || scrub.test(from) || !sameCaptureSize || prevAlpha <= 0.02) return;
        previous = image;
        previous.className = 'capture-out';
        previous.setAttribute('aria-hidden', 'true');
        button.append(previous);
        const fade = image.animate([{ opacity: prevAlpha }, { opacity: 0 }], {
          duration: 155, fill: 'forwards',
        });
        fade.onfinish = () => {
          image.remove();
          if (previous === image) previous = null;
        };
        return;
      }
      if (!opening) {
        previous = image;
        previous.className = 'capture-out';
        previous.setAttribute('aria-hidden', 'true');
        button.append(previous);
        const [w, h, r] = start.size;
        previous.style.width = w + 'px';
        previous.style.height = h + 'px';
        if (!outgoing.split) {
          previous.style.clipPath = 'inset(' + (outgoing.intro ? 3 : 1.8) + 'px round ' + r + 'px)';
        }
      }
      params = springProfile(outgoing, goal, opening);
      const expanding = goal.size[0] + goal.size[1] > outgoing.size[0] + outgoing.size[1];
      const sameWidthCard = Math.abs(goal.size[0] - outgoing.size[0]) < 2 && Math.abs(goal.size[1] - outgoing.size[1]) > 1;
      pinTop = (sameWidthCard && (outgoing.topCard || goal.topCard)) || outgoing.topCard && outgoing.split || goal.topCard && goal.split;
      // Staggered opacity springs matching WPF _compactOpacity (320,30) / _expandedOpacity (200,28) / _shelfSwap (260,32.25)
      if (sameWidthCard) {
        outParams = [280, 33.5];
        inParams = [260, 32.25];
        outDir = -3;
        inDir = 4;
      } else if (goal.airpods && expanding) {
        outParams = [560, 47.3];
        inParams = [560, 47.3];
        outDir = -4;
        inDir = 2;
      } else if (expanding) {
        outParams = [320, 30];
        inParams = [200, 28];
        outDir = -6;
        inDir = 6;
      } else {
        outParams = [320, 30];
        inParams = [280, 30];
        outDir = 6;
        inDir = -6;
      }
      outAlpha = prevAlpha;
      outVel = 0;
      inAlpha = opening ? 1 : 0;
      inVel = 0;

      incoming.style.width = goal.size[0] + 'px';
      incoming.style.height = goal.size[1] + 'px';
      button.classList.add('morphing');
      if (pinTop) button.classList.add('morph-top');
      const light = (goal.split ? outgoing : goal).light;
      prop('base', light ? '#f4f4f6' : '#000');
      prop('shell', 'url("/native/surface-' + (light ? 'light' : 'dark') + '.png")');
      elapsed = 0;
      startedAt = lastTick = performance.now();
      draw();
      frame = requestAnimationFrame(tick);
    }
    return { swap, stop };
  }

  // Lossless 2x WPF recordings. For a spectrum only the 56 × 32 pixel
  // rectangle changes. Sample the 120 Hz source by timestamp, never by callback count.
  const flow = '/native/flow/';
  const strips = {
    lyrics: [500, 38, 56, 32, 21],
    jp: [646, 38, 56, 32, 21],
    orb: [408, 24, 50, 32, 22],
    clock: [277, 74, 36, 96, 33],
  };
  function bitmap(src) {
    const img = new Image();
    img.decoding = 'async';
    img.src = src;
    return img.decode().then(() => img);
  }
  async function recording(id, signal) {
    const [type, tone] = id.split('-');
    const intro = type === 'intro', player = type === 'player';
    const sheet = (name) => bitmap(flow + name + '.webp');
    const [base, strip, extra] = await Promise.all([
      player ? bitmap(url(id)) : sheet(id + '-base'),
      player ? sheet('time-' + tone + '-0') : sheet((type === 'jp' ? 'lyrics-' + tone : id) + (intro ? '-patch' : '-strip')),
      intro ? fetch(flow + id + '.json', { signal }).then((r) => r.json()) : player ? sheet('time-' + tone + '-1') : null,
    ]);
    const view = document.createElement('canvas');
    view.width = base.naturalWidth;
    view.height = base.naturalHeight;
    const ctx = view.getContext('2d');
    ctx.drawImage(base, 0, 0);
    let last = -1, start, request;
    function paint(now) {
      if (signal.aborted) return;
      start ??= now;
      const frame = Math.round((now - start) * .12);
      if (intro) {
        // Apply every missed pen delta before presenting the new frame.
        while (last < Math.min(frame, extra.length - 1)) {
          const rect = extra[++last];
          if (!rect) continue;
          const [x, y, w, h, a, b] = rect;
          ctx.clearRect(148 + a, 18 + b, w, h);
          ctx.drawImage(strip, x, y, w, h, 148 + a, 18 + b, w, h);
        }
        if (last === extra.length - 1) return;
      } else if (player) {
        const i = frame % 960;
        if (i !== last) {
          ctx.clearRect(450, 173, 30, 10);
          ctx.drawImage(strip, i % 24 * 30, Math.floor(i / 24) * 10, 30, 10, 450, 173, 30, 10);
          if (Math.floor(i / 120) !== Math.floor(last / 120)) {
            ctx.clearRect(280, 189, 521, 27);
            ctx.drawImage(extra, 0, Math.floor(i / 120) * 27, 521, 27, 280, 189, 521, 27);
          }
          last = i;
        }
      } else {
        // The clock moves for one third of each second, then rests on the digit.
        const digit = type === 'clock';
        const i = digit ? Math.floor(frame / 120) % 10 * 40 + Math.min(39, frame % 120) : frame % 720;
        if (last !== i) {
          const [x, y, w, h, cols] = strips[type];
          ctx.clearRect(x, y, w, h);
          ctx.drawImage(strip, i % cols * w, Math.floor(i / cols) * h, w, h, x, y, w, h);
          last = i;
        }
        if (digit && frame % 120 >= 39) {
          timer = setTimeout(schedule, Math.max(0, (119 - frame % 120) * 1000 / 120));
          return;
        }
      }
      schedule();
    }
    let timer;
    function schedule() { request = requestAnimationFrame(paint); }
    signal.addEventListener('abort', () => {
      clearTimeout(timer);
      cancelAnimationFrame(request);
    }, { once: true });
    return { view, play: schedule };
  }

  // One download per film, shared by the tour, music, gallery and prefetch.
  // A cancelled consumer must not abort a transfer that another view needs.
  const films = new Map();
  function filmSrc(name, signal) {
    let entry = films.get(name);
    if (!entry) {
      const controller = new AbortController();
      const timeout = setTimeout(() => controller.abort(), 45000);
      entry = { controller, users: 0 };
      films.set(name, entry);
      const movie = name.startsWith('rose-') && !navigator.connection?.saveData ? name + '-hd' : name;
      entry.promise = fetch(flow + movie + '.webm', { signal: controller.signal })
        .then((response) => {
          if (!response.ok) throw new Error('HTTP ' + response.status);
          return response.blob();
        })
        .then((blob) => {
          if (controller.signal.aborted) throw controller.signal.reason;
          entry.ready = true;
          return URL.createObjectURL(blob);
        })
        .catch((error) => {
          if (films.get(name) === entry) films.delete(name);
          throw error;
        })
        .finally(() => clearTimeout(timeout));
    }
    if (!entry.ready) {
      entry.users++;
      signal.addEventListener('abort', () => {
        entry.users--;
        // Allow a synchronous handoff to another consumer of this same file.
        queueMicrotask(() => {
          if (!entry.ready && !entry.users && films.get(name) === entry) {
            films.delete(name);
            entry.controller.abort();
          }
        });
      }, { once: true });
    }
    return entry.promise;
  }
  function film(name, src) {
    const video = document.createElement('video');
    video.muted = true;
    video.playsInline = true;
    video.disablePictureInPicture = true;
    video.preload = 'auto';
    video.src = src || flow + name + '.webm';
    video.setAttribute('aria-hidden', 'true');
    return video;
  }

  const screens = [];
  function screen(container, interact) {
    const button = document.createElement('button');
    const motion = captureMotion(button);
    let image = new Image();
    button.type = 'button';
    button.className = 'capture';
    button.append(image);
    container.append(button);
    image.alt = '';
    const stage = container.closest('.x-stage-item');
    let near = !('IntersectionObserver' in window), last, pending, active, stopped = true;
    const hero = container.id === 'hero-isl';
    // Preserve the transparent gap between the task island and its list. On small
    // screens the available height can constrain this capture before its width.
    function fitDemo(view) {
      const height = container.clientHeight - (hero ? 0 : 28);
      const width = Math.min(view.naturalWidth / 2, height * view.naturalWidth / view.naturalHeight);
      if (width > 0) view.style.setProperty('--recording-width', Math.floor(width) + 'px');
    }
    if ((hero || container.dataset.demo === 'agy') && 'ResizeObserver' in window)
      new ResizeObserver(() => {
        if (button.dataset.frame?.startsWith('v210-') && image.naturalWidth) fitDemo(image);
      }).observe(container);
    const visible = () => near && !document.hidden && !stage?.inert;
    function update() {
      if (!last) return;
      const [id, label, animate, scale] = last;
      button.setAttribute('aria-label', label);
      const live = visible();
      if (!live || rm.matches) motion.stop();
      if (!live) {
        pending?.abort();
        pending = null;
        active?.abort();
        stopped = true;
        api.onVisibility?.(false);
        return;
      }
      const demo = id.startsWith('v210-');
      const animated = animate && !rm.matches && !(demo && saveData());
      const key = id + (animated ? ':live' : ':still');
      if (pending?.key === key) return;
      pending?.abort();
      pending = null;
      if (active?.key === key && (!animated || (!stopped && !active.signal.aborted))) {
        stopped = false;
        api.onVisibility?.(true);
        return;
      }
      if (id.startsWith('intro-') && document.documentElement.classList.contains('x-booting')) return;
      const job = pending = new AbortController();
      job.key = key;
      const { signal } = job;
      function present(view, play, width, provisional = false) {
        if (signal.aborted) return;
        if (active !== job) active?.abort();
        active = job;
        pending = provisional ? job : null;
        stopped = false;
        view.setAttribute('aria-hidden', 'true');
        view.draggable = false;
        const natural = view.naturalWidth || view.videoWidth || view.width;
        view.style.setProperty('--recording-width', Math.round((width || natural / 2) * scale) + 'px');
        if (demo) fitDemo(view);
        motion.swap(image, view, id, live);
        image = view;
        play?.();
        api.onFrame?.();
        api.onVisibility?.(true);
      }
      function fallback() {
        if (signal.aborted) return;
        if (id.startsWith('intro-')) return api.skipIntro();
        bitmap(url(id)).then((still) => present(still)).catch(() => {
          if (!signal.aborted) {
            pending = null;
            console.warn('Preview unavailable', id);
          }
        });
      }
      if (demo && animated) {
        // Large APNGs can take a moment to decode. Keep each button responsive
        // without downloading both files on fast connections.
        let complete = false, poster;
        const preview = () => {
          if (signal.aborted || complete) return;
          poster ??= bitmap(url(id)).then(still => {
            if (!complete && !signal.aborted) present(still, null, null, true);
          }).catch(() => {});
          return poster;
        };
        const timer = setTimeout(preview, 240);
        const capture = new Image();
        capture.decoding = 'async';
        signal.addEventListener('abort', () => {
          clearTimeout(timer);
          if (!complete) capture.removeAttribute('src');
        }, { once: true });
        capture.src = url(id, true);
        capture.decode().then(() => {
          clearTimeout(timer);
          complete = true;
          present(capture);
        }, async () => {
          clearTimeout(timer);
          await preview();
          if (pending === job) pending = null;
        });
      } else if (animated && /^(player|clock|intro|lyrics|orb|jp)-/.test(id)) {
        recording(id, signal).then(({ view, play }) => present(view, play)).catch(fallback);
      } else if (animated && id.startsWith('rose-')) {
        // Give the compact demos the same immediate feedback as the gallery.
        // A late poster must never replace an already decoded movie.
        let presented = false;
        const poster = bitmap(flow + id + '-hd.webp');
        poster.then((still) => {
          if (!presented && !signal.aborted) present(still, null, 256);
        }).catch(() => {});
        filmSrc(id, signal)
          .then((src) => {
            if (signal.aborted) return;
            const video = film(id, src);
            signal.addEventListener('abort', () => video.pause(), { once: true });
            video.onerror = fallback;
            video.onloadeddata = () => {
              if (signal.aborted) return;
              video.onloadeddata = null;
              video.loop = true;
              presented = true;
              present(video, () => video.play().catch(fallback), 300);
            };
          })
          .catch(fallback);
      } else {
        bitmap(url(id)).then((still) => present(still)).catch(() => {
          if (!signal.aborted) pending = null;
        });
      }
    }
    const api = {
      button,
      get image() { return image; },
      container,
      visible,
      show(id, label, animate = false, scale = 1) {
        last = [id, label, animate, scale];
        update();
      },
      render() {},
      update,
    };
    if (interact)
      button.addEventListener('click', (e) => {
        const r = image.getBoundingClientRect();
        interact(
          e.detail ? (e.clientX - r.left) / r.width : 0.5,
          e.detail ? (e.clientY - r.top) / r.height : 0.5,
          e,
        );
      });
    else button.disabled = true;
    if ('IntersectionObserver' in window)
      new IntersectionObserver(([entry]) => {
        if (near === entry.isIntersecting) return;
        near = entry.isIntersecting;
        update();
      }, { rootMargin: '60px' }).observe(container);
    if (stage) new MutationObserver(update).observe(stage, { attributes: true, attributeFilter: ['inert'] });
    document.addEventListener('visibilitychange', update);
    if (!stage) document.addEventListener('shima:revealed', update, { once: true });
    screens.push(api);
    return api;
  }



  const views = {
    seekDemo: ['歌词预览', 'Lyric preview'],
    taskDemo: ['并行任务', 'Parallel tasks'],
    greeting: ['你好2027', 'Hello 2027'],
    idle: ['时钟', 'Clock'],
    clock: ['本地时间', 'Local time'],
    lyrics: ['双语歌词', 'Live lyrics'],
    jp: ['日语注音', 'Furigana'],
    orb: ['后台律动', 'Music orb'],
    player: ['音乐播放器', 'Player'],
    weather: ['降水预报', 'Rain forecast'],
    power: ['电池', 'Battery'],
    files: ['文件中转', 'File shelf'],
    clipboard: ['剪贴板', 'Clipboard'],
    pods: ['AirPods', 'AirPods'],
    agy: ['Antigravity', 'Antigravity'],
    running: ['任务进度', 'Task progress'],
    dock: ['工具栏', 'Toolbar'],
    rose: ['间奏彩窗', 'Interlude'],
    context: ['上下文', 'Context'],
  };
  function mediaScreen(container, hero) {
    let mode = hero && !rm.matches ? 'intro' : 'lyrics',
      theme = hero ? 'auto' : tone(),
      track = 0,
      vol = 68,
      muted = false,
      playing = true,
      buds = false;
    let manual = rm.matches ? 'music' : 'auto',
      hold = 0,
      suppress = false,
      pressTimer;
    const clip = screen(container, (x, y, e) => {
      if (suppress) {
        suppress = false;
        return;
      }
      if (mode === 'dock' && y > 0.41) {
        const action = ['player', 'weather', 'clock', 'power', 'agy', 'clipboard', 'files'][
          Math.min(6, Math.max(0, Math.floor(x * 7)))
        ];
        return select(action);
      }
      if (mode === 'player' && y > 0.59 && x > 0.29 && e.detail) {
        if (x < 0.39 || (x >= 0.49 && x < 0.59)) {
          track = 1 - track;
          playing = true;
        } else if (x < 0.49) playing = !playing;
        else if (x < 0.66) muted = !muted;
        else if (x < 0.88) {
          vol = level(x);
          muted = false;
        } else buds = !buds;
        return select('player');
      }
      const next = {
        intro: 'lyrics',
        seekDemo: 'player',
        taskDemo: 'context',
        greeting: 'lyrics',
        idle: 'clock',
        clock: 'idle',
        lyrics: 'player',
        jp: 'player',
        orb: 'player',
        rose: 'lyrics',
        player: 'lyrics',
        running: 'agy',
        agy: 'context',
        context: 'idle',
        dock: 'idle',
      };
      select(next[mode] || 'idle');
    });
    let seek = null,
      drag = null;
    function level(x) {
      const relative = (x - 0.666) / 0.12;
      return [0, 25, 50, 68, 100].reduce((a, b) =>
        Math.abs(b / 100 - relative) < Math.abs(a / 100 - relative) ? b : a,
      );
    }
    function adjust(e) {
      const r = clip.image.getBoundingClientRect(),
        x = (e.clientX - r.left) / r.width;
      if (drag === 'time') {
        seek = Math.max(0, Math.min(8, Math.round((x - 0.3) * 12)));
        track = 0;
        playing = true;
        muted = false;
        vol = 68;
        buds = false;
      } else {
        vol = level(x);
        muted = false;
        seek = null;
      }
      clearTimeout(hold);
      manual = 'music';
      draw();
    }
    clip.button.addEventListener('pointerdown', (e) => {
      suppress = false;
      if (mode !== 'player' || e.button) return;
      const r = clip.image.getBoundingClientRect(),
        y = (e.clientY - r.top) / r.height,
        x = (e.clientX - r.left) / r.width;
      if (y > 0.4 && y < 0.59 && x > 0.29) drag = 'time';
      else if (y > 0.59 && x > 0.66 && x < 0.8) drag = 'volume';
      if (drag) {
        clip.button.setPointerCapture(e.pointerId);
        adjust(e);
      }
    });
    clip.button.onpointermove = (e) => {
      if (drag) adjust(e);
    };
    clip.button.onpointerup = () => {
      if (drag) {
        suppress = true;
        drag = null;
      }
    };
    clip.button.onpointercancel = () => {
      drag = null;
    };
    function draw() {
      const t = theme === 'auto' ? tone() : theme,
        suffix = '-' + t;
      const label = mode === 'intro' ? text('你好，Shima', 'Hello, Shima') : text(...(views[mode] || views.player));
      if (mode === 'intro') clip.show('intro' + suffix, label, true);
      else if (Object.hasOwn(demos, mode)) clip.show(demoId(mode, t), label, true);
      else if (mode === 'player' && seek !== null) clip.show('seek-' + seek + suffix, label);
      else if (mode === 'player') {
        if (!track && playing && !muted && vol === 68 && !buds) clip.show('player' + suffix, label, true);
        else
          clip.show(
            'audio/' +
              (track ? 'harbor' : 'day') +
              (playing ? '-play' : '-pause') +
              (buds ? '-buds-' : '-pc-') +
              (muted ? 0 : vol) +
              suffix,
            label,
          );
      } else if (mode === 'rose') clip.show('rose-5', label, true);
      else if (mode === 'pods') clip.show('pods-0' + suffix, label);
      else clip.show(mode + suffix, label, ['clock', 'lyrics', 'jp', 'orb'].includes(mode));
      if (hero) {
        group('[data-show]', 'show', manual);
        group('[data-ht]', 'ht', theme);
        const task = $('#sim-agy');
        press(task, mode === 'running');
        task.textContent =
          mode === 'running' ? text('停止任务', 'Stop task') : text('模拟运行任务', 'Simulate a task');
        $('#cap-a').textContent = label;
        $('#cap-a').style.opacity = '1';
      } else {
        group('[data-mt]', 'mt', t);
        container.classList.toggle('paper', t === 'dark');
        container.classList.toggle('ink', t === 'light');
        $('#music-track').value = mode;
      }
      press($('[data-interlude="' + (hero ? 'hero' : 'music') + '"]'), mode === 'rose');
    }
    // Keep the return to lyrics independent of the tour timer. When a preview
    // leaves the viewport, commit the destination before the next visible frame.
    let exitFilm, exitTimer;
    function clearExit() {
      if (!exitFilm) return;
      clearTimeout(exitTimer);
      exitFilm.removeEventListener('ended', finishExit);
      exitFilm.loop = true;
      exitFilm = null;
    }
    function finishExit() {
      if (!exitFilm) return;
      clearExit();
      draw();
    }
    clip.onVisibility = (visible) => { if (!visible) finishExit(); };
    function select(next, rail) {
      clearExit();
      clearTimeout(hold);
      seek = null;
      const from = mode;
      manual =
        rail ||
        {
          player: 'music',
          jp: 'music',
          lyrics: 'music',
          orb: 'music',
          rose: 'music',
          pods: 'airpods',
          power: 'battery',
          idle: 'clock',
        }[next] ||
        next;
      mode = next;
      if (next === 'lyrics' && from === 'rose' && !rm.matches && clip.image instanceof HTMLVideoElement) {
        exitFilm = clip.image;
        exitFilm.currentTime = 4.5;
        exitFilm.loop = false;
        exitFilm.addEventListener('ended', finishExit, { once: true });
        exitTimer = setTimeout(finishExit, 1600);
        const returning = exitFilm;
        returning.play().catch(() => { if (exitFilm === returning) finishExit(); });
        return;
      }
      draw();
    }
    clip.render = draw;
    const swap = () => select(mode === 'dock' ? 'idle' : 'dock');
    if (hero) {
      clip.button.addEventListener('contextmenu', (e) => {
        e.preventDefault();
        swap();
      });
      clip.button.addEventListener('pointerdown', (e) => {
        if (e.pointerType === 'mouse' || drag) return;
        suppress = false;
        pressTimer = setTimeout(() => {
          suppress = true;
          swap();
        }, 550);
      });
      for (const e of ['pointerup', 'pointercancel', 'pointerleave'])
        clip.button.addEventListener(e, () => clearTimeout(pressTimer));
      const tour = [
        'lyrics',
        'seekDemo',
        'taskDemo',
        'greeting',
        'player',
        'orb',
        'rose',
        'idle',
        'clock',
        'pods',
        'weather',
        'power',
        'files',
        'running',
      ];
      const holds = { seekDemo: 7500, taskDemo: 6100, greeting: 4300, rose: 5300 };
      let index = 0;
      function auto() {
        clearTimeout(hold);
        if (mode === 'intro') {
          if (rm.matches) return select('lyrics', 'music');
          // Start the one-shot timer only once the animated capture is actually visible.
          if (!clip.button.dataset.frame?.startsWith('intro-')) return;
          hold = setTimeout(clip.skipIntro, 5000);
          return;
        }
        if (manual !== 'auto' || !clip.visible() || rm.matches) return;
        hold = setTimeout(
          () => {
            if (container.getBoundingClientRect().bottom > 0) mode = tour[++index % tour.length];
            draw();
            auto();
          },
          holds[mode] || 3800,
        );
      }
      clip.skipIntro = () => {
        if (mode !== 'intro') return;
        mode = 'lyrics';
        draw();
        auto();
      };
      clip.onVisibility = (visible) => {
        if (!visible) { clearTimeout(hold); finishExit(); }
        else if (manual === 'auto') auto();
      };
      rm.addEventListener('change', auto);
      all('[data-show]').forEach(
        (btn) =>
          (btn.onclick = () => {
            const key = btn.dataset.show;
            if (key === 'auto') {
              index = 0;
              select('lyrics', 'auto');
              auto();
              return;
            }
            select({ music: 'player', airpods: 'pods', battery: 'power' }[key] || key, key);
          }),
      );
      $('#sim-agy').onclick = () => select(mode === 'running' ? 'lyrics' : 'running');
      all('[data-ht]').forEach(
        (btn) =>
          (btn.onclick = () => {
            theme = btn.dataset.ht;
            draw();
          }),
      );
      auto();
    } else {
      all('[data-mt]').forEach(
        (btn) =>
          (btn.onclick = () => {
            theme = btn.dataset.mt;
            draw();
          }),
      );
      const picker = $('#music-track');
      const choices = () => {
        picker.replaceChildren(
          ...['lyrics', 'player', 'orb', 'jp', 'rose'].map((id) => new Option(text(...views[id]), id)),
        );
        picker.value = mode;
      };
      choices();
      document.addEventListener('shima:lang', choices);
      picker.onchange = () => select(picker.value);
    }
    $('[data-interlude="' + (hero ? 'hero' : 'music') + '"]').onclick = () =>
      select(mode === 'rose' ? 'lyrics' : 'rose');
    clip.select = select;
    draw();
  }
  mediaScreen($('#hero-isl'), true);
  mediaScreen(desk('music'), false);
  // Each combination below selects an entire capture, never a replacement glyph or label.
  {
    let open = true,
      left = false,
      charging = true;
    const lid = $('#pods-case'),
      pods = screen(desk('pods'), (x) => {
        if (x < 0.36) left = !left;
        else if (x < 0.66) charging = !charging;
        else open = !open;
        pods.render();
      });
    pods.render = () => {
      const variant = Number(left) + 2 * Number(!charging) + 4 * Number(!open);
      pods.show('pods-' + variant + '-' + tone(), text('切换耳机和充电盒状态', 'Change earbud or case status'));
      press(lid, open);
      $('span', lid).textContent = open ? text('合上充电盒', 'Close case') : text('打开充电盒', 'Open case');
      $('#pods-rm').disabled = left;
      $('#pods-back').disabled = !left;
    };
    lid.onclick = () => {
      open = !open;
      pods.render();
    };
    $('#pods-rm').onclick = () => {
      left = true;
      pods.render();
    };
    $('#pods-back').onclick = () => {
      left = false;
      pods.render();
    };
    pods.render();
  }
  {
    const stage = desk('clip'),
      board = $('#clip-board');
    let stored = false,
      view = 'clip',
      entry = 'clipboard',
      drag = null,
      skip = false;
    const shelf = screen(stage, (x, y) => {
      if (skip) {
        skip = false;
        return;
      }
      if (view === 'shelf') {
        stored = !stored;
      } else if (x > 0.8 && y < 0.37) entry = 'clipboard-empty';
      else entry = entry === 'clipboard' ? 'clipboard-one' : 'clipboard';
      shelf.render();
    });
    shelf.render = () => {
      const files = view === 'shelf';
      group('[data-cv]', 'cv', view);
      shelf.show(
        (files ? (stored ? 'files-one' : 'files-empty') : entry) + '-' + tone(),
        text(...views[files ? 'files' : 'clipboard']),
      );
      board.classList.toggle('is-gone', stored);
      $('#clip-board-o').hidden = !stored;
    };
    function moveFile() {
      view = 'shelf';
      stored = !stored;
      shelf.render();
    }
    board.onclick = () => {
      if (skip) {
        skip = false;
        return;
      }
      moveFile();
    };
    for (const element of [board, shelf.button]) {
      element.addEventListener('pointerdown', (e) => {
        skip = false;
        if (e.button !== 0 || (element !== board && (view !== 'shelf' || !stored))) return;
        element.setPointerCapture(e.pointerId);
        drag = { x: e.clientX, y: e.clientY, element };
      });
      element.addEventListener('pointermove', (e) => {
        if (!drag || drag.element !== element) return;
        const dx = e.clientX - drag.x,
          dy = e.clientY - drag.y;
        if (!skip && Math.hypot(dx, dy) < 6) return;
        skip = true;
        board.classList.add('is-lift');
        if (element === board) board.style.transform = 'translate(' + dx + 'px,' + dy + 'px)';
      });
      function release(e) {
        if (!drag) return;
        if (e.type === 'pointerup' && skip) moveFile();
        drag = null;
        board.classList.remove('is-lift');
        board.style.transform = '';
      }
      element.addEventListener('pointerup', release);
      element.addEventListener('pointercancel', release);
    }
    all('[data-cv]').forEach(
      (btn) =>
        (btn.onclick = () => {
          view = btn.dataset.cv;
          shelf.render();
        }),
    );
    all('[data-sample]').forEach(
      (btn, i) =>
        (btn.onclick = () => {
          view = 'clip';
          entry = ['clipboard-one', 'swatch', 'keys'][i];
          shelf.render();
        }),
    );
    shelf.render();
  }
  {
    const priv = all('[data-priv]'),
      save = $('#sys-saver'),
      weather = $('#sys-weather');
    let mode = 'idle',
      mask = 0,
      timer;
    const system = screen(desk('sys'), () => choose(mode === 'idle' ? 'clock' : 'idle'));
    system.render = () => {
      system.show(
        (mask ? 'privacy-' + mask : mode) + '-' + tone(),
        mask ? text('隐私提示', 'Privacy indicators') : text(...(views[mode] || ['系统', 'System'])),
        !mask && mode === 'clock',
      );
      priv.forEach((btn, i) => btn.setAttribute('aria-checked', String(Boolean(mask & (1 << i)))));
      save.setAttribute('aria-checked', String(mode === 'power'));
      press(weather, mode === 'weather');
    };
    function choose(next) {
      clearTimeout(timer);
      mask = 0;
      mode = next;
      system.render();
    }
    priv.forEach(
      (btn, i) =>
        (btn.onclick = () => {
          clearTimeout(timer);
          mode = 'idle';
          mask ^= 1 << i;
          system.render();
        }),
    );
    save.onclick = () => choose(mode === 'power' ? 'idle' : 'power');
    weather.onclick = () => choose(mode === 'weather' ? 'idle' : 'weather');
    $('#sys-usb').onclick = () => {
      choose('usb');
      timer = setTimeout(() => choose('idle'), 2900);
    };
    system.render();
  }
  {
    const box = desk('adapt'),
      split = $('#split-div'),
      bg = $('#split-dark');
    const preview = screen(box, () => {});
    let boundary = 0.5,
      position = 0.3;
    const clamp = (v, min, max) => Math.max(min, Math.min(max, v));
    const fraction = (e) => {
      const r = box.getBoundingClientRect();
      return (e.clientX - r.left) / r.width;
    };
    split.setAttribute('role', 'slider');
    split.setAttribute('aria-valuemin', '8');
    split.setAttribute('aria-valuemax', '92');
    function place() {
      boundary = clamp(boundary, 0.08, 0.92);
      split.style.left = bg.style.left = 100 * boundary + '%';
      split.setAttribute('aria-valuenow', Math.round(boundary * 100));
      const edge = Math.min(0.5, 103 / Math.max(1, box.clientWidth));
      const center = clamp(position, edge, 1 - edge);
      preview.button.style.left = 100 * center + '%';
      preview.show(
        'idle-' + (center > boundary ? 'light' : 'dark'),
        text('拖动查看深浅切换', 'Drag to switch contrast'),
      );
    }
    for (const control of [split, preview.button]) {
      control.style.touchAction = 'none';
      const adjust = (e) => {
        if (control === split) boundary = fraction(e);
        else position = fraction(e);
        place();
      };
      control.onpointerdown = (e) => {
        if (!e.button) {
          control.setPointerCapture(e.pointerId);
          adjust(e);
        }
      };
      control.onpointermove = (e) => {
        if (control.hasPointerCapture(e.pointerId)) adjust(e);
      };
      control.onkeydown = (e) => {
        const delta = { Home: -1, End: 1, ArrowLeft: -0.05, ArrowDown: -0.05, ArrowRight: 0.05, ArrowUp: 0.05 }[
          e.key
        ];
        if (!delta) return;
        e.preventDefault();
        if (control === split) boundary += delta;
        else position = clamp(position + delta, 0, 1);
        place();
      };
    }
    box.onclick = (e) => {
      if (e.target === box || e.target === bg) {
        position = fraction(e);
        place();
      }
    };
    if ('ResizeObserver' in window) new ResizeObserver(place).observe(box);
    else window.addEventListener('resize', place);
    preview.render = place;
    place();
  }
  {
    let state = 'main';
    const accounts = screen(desk('agy'), (x, y) => {
      if (y > 0.78 && x < 0.4) state = x < 0.13 ? 'alt' : 'main';
      else state = state === 'context' ? 'main' : 'context';
      accounts.render();
    });
    accounts.render = () => {
      group('#quota-views [data-a]', 'a', state);
      if (state === 'mixed')
        accounts.show(demoId('taskDemo', tone()), text(...views.taskDemo), true);
      else if (state === 'context')
        accounts.show('context-' + (lng() === 'zh' ? 'dark' : 'light'), text(...views.context));
      else accounts.show((state === 'alt' ? 'alt' : 'agy') + '-' + tone(), text(...views.agy));
    };
    all('#quota-views [data-a]').forEach(
      (btn) =>
        (btn.onclick = () => {
          state = btn.dataset.a;
          accounts.render();
        }),
    );
    accounts.render();
  }

  const descriptions = [
    [
      '四种颜色的尖拱围成花环。指针经过时，花瓣之间的圆珠依次点亮。',
      'Four colors alternate around the pointed arches. The beads light up as the dial reaches them.',
    ],
    [
      '星座连线从中心向外延伸，中央的月亮随进度由缺变圆。',
      'Constellations trace outward as the moon at the center fills in.',
    ],
    ['十二道金色光芒依次展开，中央的日轮逐渐显现。', 'Twelve golden rays extend as the eclipse clears.'],
    [
      '菱形玻璃沿紫色拱窗下移，花心逆时针旋转。',
      'Glass diamonds slide down violet arches as the center turns counterclockwise.',
    ],
    ['青绿色花瓣逐一展开，花心泛起两圈涟漪。', 'Teal petals open around two concentric ripples.'],
    [
      '最初的彩窗设计。四种颜色的花瓣从正上方开始，顺时针依次点亮，金色花心随之转动。',
      'The original design. Four colors repeat around a rotating gold center, lighting up clockwise from the top.',
    ],
  ];
  // One continuous native take per design, including the prism and lyric return.
  // Use the media clock rather than guessing when the next frame has decoded.
  {
    const slot = $('#native-rose'), cycle = $('#rose-auto-btn'), exit = $('#rose-exit-btn');
    const tabs = all('[data-rose]'), order = tabs.map((b) => Number(b.dataset.rose));
    const pause = document.createElement('button');
    pause.type = 'button';
    pause.className = 'x-mini';
    cycle.before(pause);
    const counter = document.createElement('span');
    counter.className = 'rose-index';
    counter.setAttribute('aria-hidden', 'true');
    slot.append(counter);
    // The first native still travels with the document, including on a cold visit.
    const firstPoster = $('img', slot)?.src || url('rose-5');
    const posterSrc = (id) => Number(id) === 5 ? firstPoster : flow + 'rose-' + id + '-hd.webp';
    for (const tab of tabs) {
      const thumb = new Image();
      thumb.loading = 'lazy';
      thumb.alt = '';
      thumb.src = posterSrc(tab.dataset.rose);
      tab.firstElementChild.replaceWith(thumb);
    }
    let variant = 5, auto = !rm.matches, paused = false, visible = !('IntersectionObserver' in window);
    const notice = document.createElement('span');
    notice.className = 'rose-loading';
    notice.setAttribute('role', 'status');
    const letters = document.createElement('span');
    letters.className = 'rose-flaps';
    letters.setAttribute('aria-hidden', 'true');
    for (const [i, c] of [...'LOADING'].entries()) {
      const letter = document.createElement('b');
      letter.style.setProperty('--i', i);
      letter.textContent = letter.dataset.c = c;
      letters.append(letter);
    }
    slot.append(notice, letters);
    let current = $('img', slot), loading, loadingAbort, timer, warm;
    let due = 0, remainder = 0, fallback = false, jumpPending = false;
    const busy = () => !!loadingAbort;
    function loadingState(on) {
      if (on) slot.setAttribute('aria-busy', 'true');
      else slot.removeAttribute('aria-busy');
      notice.textContent = on ? text('加载中…', 'Loading…') : '';
    }
    const canPlay = () => visible && !document.hidden && !paused && !rm.matches;
    function caption() {
      $('#rose-desc').textContent = text(...descriptions[variant]);
      $('#cathedral-door').hidden = variant !== 5;
      $('#rose-hint').hidden = variant === 5;
      group('[data-rose]', 'rose', variant);
      counter.textContent = '0' + (order.indexOf(variant) + 1) + '  /  06';
      press(cycle, auto);
      cycle.disabled = rm.matches;
      pause.hidden = rm.matches || fallback;
      pause.textContent = paused ? text('继续播放', 'Resume') : text('暂停', 'Pause');
    }
    function dispose(el) {
      if (!el) return;
      el.remove();
      if (el instanceof HTMLVideoElement) {
        el.onloadeddata = el.onerror = el.onended = null;
        el.pause();
        el.removeAttribute('src');
        el.load();
      }
    }
    function next() {
      timer = 0;
      remainder = 0;
      if (auto) variant = order[(order.indexOf(variant) + 1) % order.length];
      show();
    }
    function schedule(delay) {
      clearTimeout(timer);
      remainder = delay;
      if (!canPlay()) return;
      due = performance.now() + delay;
      timer = setTimeout(next, delay);
    }
    function sync() {
      if (!canPlay()) {
        current?.pause?.();
        if (timer) {
          clearTimeout(timer);
          timer = 0;
          remainder = Math.max(1, due - performance.now());
        }
      } else if (busy()) return;
      else if (remainder) schedule(remainder);
      else if (current instanceof HTMLVideoElement && !current.ended) {
        const clip = current;
        clip.play().catch((e) => {
          if (current === clip && e.name !== 'AbortError') still(false);
        });
      }
    }
    function reveal(el) {
      const old = current;
      current = el;
      slot.dataset.variant = variant;
      slot.append(el);
      if (!rm.matches && old) {
        old.pause?.();
        old.classList.add('leaving');
        const fade = old.animate([{ opacity: 1 }, { opacity: 0 }], { duration: 180, fill: 'forwards' });
        fade.onfinish = () => dispose(old);
        el.animate([{ opacity: 0 }, { opacity: 1 }], { duration: 180, easing: 'ease-out' });
      } else dispose(old);
      caption();
    }
    function poster(lyrics = false) {
      const src = lyrics ? url('lyrics-dark') : posterSrc(variant);
      if (current instanceof HTMLImageElement && current.getAttribute('src') === src) {
        slot.dataset.variant = variant;
        current.loading = 'eager';
        return;
      }
      const image = new Image();
      image.alt = '';
      image.dataset.id = variant;
      image.src = src;
      reveal(image);
    }
    function cancelLoad() {
      loadingAbort?.abort();
      loadingAbort = null;
      dispose(loading);
      loading = null;
      loadingState(false);
    }
    function still(lyrics) {
      cancelLoad();
      fallback = true;
      poster(lyrics);
      caption();
      if (auto && !rm.matches) schedule(4500);
    }
    function show(jump = false) {
      clearTimeout(timer);
      timer = remainder = 0;
      jumpPending = jump;
      if (busy() && current?.dataset.id === String(variant)) {
        // An exit click is a seek request for the pending movie, not a reload.
        caption();
        return;
      }
      if (rm.matches) return still(jump);
      cancelLoad();
      fallback = false;
      caption();
      if (current instanceof HTMLVideoElement && current.dataset.id === String(variant) && !current.error) {
        current.currentTime = jump ? 4.5 : 0;
        sync();
        return;
      }
      poster();
      if (!visible || document.hidden) return;
      const ctrl = loadingAbort = new AbortController();
      const targetVariant = variant;
      loadingState(true);
      filmSrc('rose-' + targetVariant, ctrl.signal)
        .then((src) => {
          if (ctrl.signal.aborted) return;
          const clip = loading = film('rose-' + targetVariant, src);
          clip.dataset.id = targetVariant;
          clip.onerror = () => {
            if (clip === current || clip === loading) still(jumpPending);
          };
          clip.onloadeddata = () => {
            if (ctrl.signal.aborted) return;
            clip.onloadeddata = null;
            loadingAbort = loading = null;
            loadingState(false);
            if (jumpPending) clip.currentTime = 4.5;
            reveal(clip);
            clip.onended = () => { if (current === clip && !busy()) schedule(1150); };
            sync();
          };
        })
        .catch(() => { if (ctrl === loadingAbort) still(jumpPending); });
    }
    for (const b of tabs) b.onclick = () => {
      auto = paused = false;
      variant = Number(b.dataset.rose);
      show();
    };
    cycle.onclick = () => {
      auto = !auto;
      paused = false;
      caption();
      if (fallback) {
        clearTimeout(timer);
        timer = remainder = 0;
        if (auto) schedule(4500);
      } else sync();
    };
    pause.onclick = () => {
      paused = !paused;
      caption();
      sync();
    };
    exit.onclick = () => {
      paused = false;
      show(true);
    };
    function resume() {
      if (visible && !document.hidden && !busy() && !fallback && !(current instanceof HTMLVideoElement))
        show(jumpPending);
      else sync();
    }
    document.addEventListener('visibilitychange', resume);
    document.addEventListener('shima:lang', () => { caption(); loadingState(busy()); });
    rm.addEventListener('change', () => {
      auto = !rm.matches;
      paused = false;
      warm?.abort();
      cancelLoad();
      show();
    });
    if ('IntersectionObserver' in window) {
      // Fetch near the gallery but keep the playhead stopped until it is visible.
      const preload = new IntersectionObserver(([entry]) => {
        if (!entry.isIntersecting || document.hidden || rm.matches || navigator.connection?.saveData) return;
        preload.disconnect();
        if (current instanceof HTMLVideoElement || busy() || fallback) return;
        warm = new AbortController();
        filmSrc('rose-' + variant, warm.signal).catch(() => {});
      }, { rootMargin: '1000px' });
      preload.observe(slot);
      new IntersectionObserver(([entry]) => {
        visible = entry.isIntersecting;
        resume();
        if (visible) warm?.abort();
      }).observe(slot);
    }
    caption();
    resume();
  }

  all('[data-corner]').forEach(
    (btn) =>
      (btn.onclick = () => {
        group('[data-corner]', 'corner', btn.dataset.corner);
        const image = $('#corner-shot');
        image.src = btn.dataset.corner === 'plain' ? '/g3-corner-4x.png' : url('player-' + tone());
        if (!rm.matches) image.animate([{ opacity: .35 }, { opacity: 1 }], { duration: 220 });
        image.alt = btn.textContent;
      }),
  );
  let replayAbort = null;
  $('#replay').onclick = () => {
    const el = $('#native-spring');
    if (rm.matches) {
      replayAbort?.abort();
      replayAbort = null;
      if (el instanceof HTMLVideoElement) {
        el.pause();
        const still = new Image();
        still.id = el.id;
        still.alt = el.getAttribute('aria-label');
        still.src = url('compact');
        el.replaceWith(still);
      } else el.src = el.src.endsWith('/compact.png') ? url('spring') : url('compact');
      return;
    }
    if (el instanceof HTMLVideoElement) {
      el.currentTime = 0;
      el.play().catch(() => {});
      return;
    }
    replayAbort?.abort();
    const ctrl = replayAbort = new AbortController();
    filmSrc('spring', ctrl.signal)
      .then((src) => {
        if (ctrl.signal.aborted || !el.isConnected || rm.matches) return;
        const clip = film('spring', src);
        clip.id = el.id;
        clip.removeAttribute('aria-hidden');
        clip.setAttribute('aria-label', el.alt);
        clip.onloadeddata = () => {
          if (ctrl.signal.aborted || !el.isConnected || rm.matches) return;
          replayAbort = null;
          el.replaceWith(clip);
          clip.play().catch(() => clip.replaceWith(el));
        };
        clip.onerror = () => { el.src = url('open-spring', true); };
      })
      .catch(() => {
        if (!ctrl.signal.aborted && el.isConnected && !rm.matches) el.src = url('open-spring', true);
      });
  };
  function refresh() {
    screens.forEach((s) => s.render());
  }
  // Gallery links select a capture without changing any user settings.
  const start = new URLSearchParams(location.search).get('preview');
  if (location.hash === '#music' && ['jp', 'lyrics', 'player', 'orb'].includes(start)) screens[1].select(start);
  if (location.hash === '#clipboard' && start === 'files') $('#clip-board').click();
  if (location.hash === '#system') {
    if (start === 'weather') $('#sys-weather').click();
    if (start === 'power') $('#sys-saver').click();
    if (start === 'privacy') all('[data-priv]').forEach((b) => b.click());
  }
  if (location.hash === '#antigravity' && ['context', 'mixed'].includes(start))
    $('#quota-views [data-a="' + start + '"]')?.click();
  if (location.hash === '#demo' && (['dock', 'clock'].includes(start) || Object.hasOwn(demos, start))) screens[0].select(start);
  let wasNight = night();
  new MutationObserver(() => {
    if (night() !== wasNight) {
      wasNight = night();
      refresh();
    }
  }).observe(document.documentElement, { attributes: true, attributeFilter: ['class'] });
  document.addEventListener('shima:lang', refresh);
  rm.addEventListener('change', refresh);
  navigator.connection?.addEventListener?.('change', refresh);
  document.dispatchEvent(new CustomEvent('shima:engine'));
})();
