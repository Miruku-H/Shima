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
  const url = (name, animated = false) =>
    '/native/' + name + (animated && !rm.matches ? '-motion' : '') + '.png';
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
  const separate = (id) => /^(dock|context|privacy|running|orb|rose|exit)-/.test(id);
  function captureMotion(button) {
    let frame = 0, previous, current, goal, outgoing, elapsed, lastTick, departureOpacity;
    const velocity = [0, 0, 0];
    const prop = (name, value) => button.style.setProperty('--m-' + name, value);
    const clamp = (v) => Math.max(0, Math.min(1, v));
    const ease = (v) => {
      const x = clamp(v);
      return x * x * (3 - 2 * x);
    };
    function stop() {
      if (!frame && !previous) return;
      cancelAnimationFrame(frame);
      frame = 0;
      previous?.remove();
      previous = null;
      button.classList.remove('morphing');
      for (const key of ['w', 'h', 'cap', 'plate', 'ink', 'mask', 'shell', 'base'])
        button.style.removeProperty('--m-' + key);
    }
    function measure(img, id) {
      const width = img.offsetWidth, height = img.offsetHeight;
      const scale = width / img.naturalWidth * 2;
      const radius = height <= 66 * scale ? height / 2 : 26 * scale;
      return { size: [width, height, radius], split: separate(id), intro: id.startsWith('intro-'), light: id.endsWith('-light') };
    }
    function draw() {
      const [w, h, r] = current;
      const radius = Math.min(h / 2, r);
      prop('w', w + 'px');
      prop('h', h + 'px');
      prop('cap', (radius + 1) + 'px');
      // Hide the embedded rim until the spring settles. Do not stretch glyphs,
      // album covers or controls when going between compact and expanded views.
      const split = outgoing.split || goal.split;
      const fade = split ? ease(elapsed / .19) : ease((elapsed - .08) / .125);
      const settle = ease((elapsed - .26) / .13);
      const plate = outgoing.split ? (goal.split ? 0 : fade) : (goal.split ? 1 - fade : 1);
      prop('plate', plate * (1 - settle));
      prop('ink', fade);
      if (!goal.split) {
        const [tw, th, tr] = goal.size;
        const fit = Math.min(w / tw, h / th);
        const inset = (1 - settle) * (goal.intro ? 3 : 1.8);
        const y = (h - th * fit) / 2 + inset, x = (w - tw * fit) / 2 + inset;
        prop('mask', 'inset(' + y + 'px ' + x + 'px round ' + tr * fit + 'px)');
      }
      if (previous) {
        const leave = split ? .19 : .115;
        previous.style.opacity = departureOpacity * (1 - ease(elapsed / leave));
        if (elapsed >= leave) {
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
      if (elapsed >= .52) return stop();
      // Integrate the width, height and corner springs in small steps, retaining
      // their velocity when a second click reverses a running transition.
      const steps = Math.max(1, Math.ceil(dt * 180));
      const step = dt / steps;
      for (let n = 0; n < steps; ++n) {
        for (let i = 0; i < 3; ++i) {
          const k = i === 0 ? 300 : i === 1 ? 250 : 270;
          velocity[i] += (k * (goal.size[i] - current[i]) - 21 * velocity[i]) * step;
          current[i] += velocity[i] * step;
        }
      }
      draw();
      frame = requestAnimationFrame(tick);
    }
    function swap(image, incoming, id, animate) {
      const from = button.dataset.frame;
      const opening = !from && id.startsWith('intro-');
      const play = animate && (opening || from) && from !== id && !rm.matches && !document.hidden;
      const start = play && !opening && measure(image, from);
      const moving = !!frame;
      // A rapid reversal must not flash the unfinished destination at full opacity.
      departureOpacity = moving ? Number(button.style.getPropertyValue('--m-ink')) : 1;
      stop();
      image.replaceWith(incoming);
      button.dataset.frame = id;
      if (!play) return;
      const end = measure(incoming, id);
      if (!end.size[0] || (!opening && !start.size[0])) return;
      if (!moving) velocity.fill(0);
      outgoing = opening ? { ...end, size: [54, 8, 4] } : start;
      current = outgoing.size.slice();
      goal = end;
      const sameSize = current[0] === end.size[0] && current[1] === end.size[1];
      // Leave seeking and volume scrubbing immediate.
      const scrub = /^(audio\/|seek-)/;
      if (sameSize && (scrub.test(id) || scrub.test(from))) return;
      if (!opening) {
        previous = image;
        previous.className = 'capture-out';
        previous.setAttribute('aria-hidden', 'true');
        button.append(previous);
        if (sameSize) {
          const fade = image.animate([{ opacity: departureOpacity }, { opacity: 0 }], {
            duration: 155, fill: 'forwards',
          });
          fade.onfinish = () => {
            image.remove();
            if (previous === image) previous = null;
          };
          return;
        }
        if (!outgoing.split) {
          const [w, h, r] = outgoing.size;
          previous.style.width = w + 'px';
          previous.style.height = h + 'px';
          previous.style.clipPath = 'inset(' + (outgoing.intro ? 3 : 1.8) + 'px round ' + r + 'px)';
        }
      }
      button.classList.add('morphing');
      const light = (goal.split ? outgoing : goal).light;
      prop('base', light ? '#f4f4f6' : '#000');
      prop('shell', 'url("/native/surface-' + (light ? 'light' : 'dark') + '.png")');
      elapsed = 0;
      lastTick = performance.now();
      draw();
      frame = requestAnimationFrame(tick);
    }
    return { swap, stop };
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
    image.draggable = false;
    let visible = !('IntersectionObserver' in window),
      last,
      request = 0;
    function update() {
      if (!last) return;
      if (rm.matches || !visible) motion.stop();
      const [id, label, animate, scale] = last;
      // A one-shot greeting must start on its first frame, even below the fold on phones.
      if (id.startsWith('intro-') && !visible) {
        request++;
        return;
      }
      const target = url(id, visible && animate);
      button.setAttribute('aria-label', label);
      if (image.getAttribute('src') === target) {
        request++;
        return;
      }
      const version = ++request;
      const incoming = new Image();
      incoming.onload = () => {
        if (version !== request) return;
        incoming.onload = incoming.onerror = null;
        incoming.alt = '';
        incoming.draggable = false;
        incoming.width = Math.round((incoming.naturalWidth / 2) * scale);
        motion.swap(image, incoming, id, visible);
        image = incoming;
        api.onFrame?.();
      };
      incoming.onerror = () => {
        if (version !== request) return;
        if (id.startsWith('intro-')) {
          api.skipIntro();
          return;
        }
        if (animate && !rm.matches && visible) {
          last[2] = false;
          update();
        } else console.warn('Preview unavailable', id);
      };
      incoming.src = target;
    }
    const api = {
      button,
      get image() { return image; },
      container,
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
      new IntersectionObserver(
        ([entry]) => {
          if (visible === entry.isIntersecting) return;
          visible = entry.isIntersecting;
          if (!visible) motion.stop();
          if (last?.[2]) update();
        },
        { rootMargin: '80px' },
      ).observe(container);
    screens.push(api);
    return api;
  }

  const views = {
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
    function select(next, rail) {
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
      if (next === 'lyrics' && from === 'rose' && !rm.matches) {
        clip.show('exit-5', text(...views.rose), true);
        hold = setTimeout(draw, 1000);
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
      let index = 0;
      function auto() {
        clearTimeout(hold);
        if (mode === 'intro') {
          if (rm.matches) return select('lyrics', 'music');
          // Start the one-shot timer only once the animated capture is actually visible.
          if (!clip.image.getAttribute('src')?.endsWith('-motion.png')) return;
          hold = setTimeout(clip.skipIntro, 5000);
          return;
        }
        if (manual !== 'auto' || document.hidden || rm.matches) return;
        hold = setTimeout(
          () => {
            if (container.getBoundingClientRect().bottom > 0) mode = tour[++index % tour.length];
            draw();
            auto();
          },
          mode === 'rose' ? 4500 : 3800,
        );
      }
      clip.skipIntro = () => {
        if (mode !== 'intro') return;
        mode = 'lyrics';
        draw();
        auto();
      };
      clip.onFrame = () => {
        if (mode === 'intro') auto();
      };
      document.addEventListener('visibilitychange', () => {
        if (mode !== 'intro') auto();
      });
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
      if (state === 'context')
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
  {
    const slot = $('#native-rose'),
      image = new Image(),
      cycle = $('#rose-auto-btn');
    let variant = 5,
      auto = !rm.matches,
      visible = false,
      timer,
      phase = 'rose',
      ticket = 0;
    image.alt = '';
    slot.append(image);
    function caption() {
      $('#rose-desc').textContent = descriptions[variant][lng() === 'zh' ? 0 : 1];
      $('#cathedral-door').hidden = variant !== 5;
      $('#rose-hint').hidden = variant === 5;
      group('[data-rose]', 'rose', variant);
      press(cycle, auto);
    }
    function play(kind) {
      clearTimeout(timer);
      phase = kind;
      caption();
      const version = ++ticket;
      if (!visible || document.hidden) return;
      const n = variant;
      image.onload = () => {
        if (version !== ticket || rm.matches || !auto) return;
        timer = setTimeout(
          () => {
            if (kind === 'rose') play('exit');
            else {
              variant = (n + 1) % 6;
              play('rose');
            }
          },
          kind === 'rose' ? 4470 : 2420,
        );
      };
      image.onerror = () => {
        if (version === ticket) {
          image.onerror = null;
          image.src = url('rose-' + n);
        }
      };
      image.src = url(kind + '-' + n, true);
    }
    all('[data-rose]').forEach(
      (b) =>
        (b.onclick = () => {
          auto = false;
          variant = Number(b.dataset.rose);
          play('rose');
        }),
    );
    cycle.onclick = () => {
      auto = !auto;
      play('rose');
    };
    cycle.disabled = rm.matches;
    $('#rose-exit-btn').onclick = () => play('exit');
    function sync() {
      play(phase);
    }
    document.addEventListener('visibilitychange', sync);
    document.addEventListener('shima:lang', caption);
    rm.addEventListener('change', () => {
      cycle.disabled = rm.matches;
      auto = !rm.matches;
      sync();
    });
    if ('IntersectionObserver' in window)
      new IntersectionObserver(
        ([e]) => {
          visible = e.isIntersecting;
          sync();
        },
        { rootMargin: '160px' },
      ).observe(slot);
    else {
      visible = true;
      sync();
    }
    caption();
  }
  all('[data-corner]').forEach(
    (btn) =>
      (btn.onclick = () => {
        group('[data-corner]', 'corner', btn.dataset.corner);
        const image = $('#corner-shot');
        image.src = btn.dataset.corner === 'plain' ? '/g3-corner-4x.png' : url('player-' + tone());
        image.alt = btn.textContent;
      }),
  );
  $('#replay').onclick = () => {
    const el = $('#native-spring');
    if (rm.matches) {
      el.src = el.src.endsWith('/compact.png') ? url('spring') : url('compact');
      return;
    }
    el.src = url('open-spring', true);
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
  if (location.hash === '#antigravity' && start === 'context') $('[data-a=context]').click();
  if (location.hash === '#demo' && ['dock', 'clock'].includes(start)) screens[0].select(start);
  let wasNight = night();
  new MutationObserver(() => {
    if (night() !== wasNight) {
      wasNight = night();
      refresh();
    }
  }).observe(document.documentElement, { attributes: true, attributeFilter: ['class'] });
  document.addEventListener('shima:lang', refresh);
  rm.addEventListener('change', refresh);
  document.dispatchEvent(new CustomEvent('shima:engine'));
})();
