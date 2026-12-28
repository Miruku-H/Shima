/* Sea passage — independent, small sprites over the hero sky. */
(() => {
  'use strict';
  const sky = document.getElementById('scr-in');
  const wall = document.getElementById('hero-wall');
  if (!sky || !wall || sky.querySelector('.sea-passage')) return;

  const reduced = matchMedia('(prefers-reduced-motion: reduce)');
  const flock = document.createElement('div');
  flock.className = 'sea-passage';
  flock.setAttribute('aria-hidden', 'true');
  flock.style.cssText =
    'position:absolute;inset:0;z-index:1;overflow:hidden;contain:strict;pointer-events:none;' +
    'opacity:calc(1 - var(--x-vm, 0) * .48)';
  wall.after(flock);

  const { sin, cos, PI } = Math;
  const circle = 2 * PI;
  // Direction, duration, initial phase, altitude, scale and staggered wingmen.
  const routes = [
    [1, 23, .778, .285, 1, [[0, 0], [-.048, -.035], [-.076, .028], [-.122, -.058], [-.153, -.016]]],
    [-1, 31, .651, .225, .74, [[0, 0], [-.037, .035], [-.093, .006], [-.118, .061]]],
    [-1, 26, .165, .416, .59, [[0, 0], [-.036, -.026], [-.058, .017]]],
  ];

  let width = 0, height = 0, visible = false, time = 0, last = 0, frame = 0;
  const birds = [];
  for (const [dir, period, phase, altitude, size, group] of routes) {
    group.forEach(([offset, lift], i) => {
      const sprite = document.createElement('canvas');
      const ctx = sprite.getContext('2d');
      if (!ctx) return;
      sprite.style.cssText = 'position:absolute;left:0;top:0;will-change:transform';
      flock.append(sprite);
      birds.push({
        sprite, ctx, dir, period, phase, altitude, offset, lift,
        size: size * (i ? .55 + .29 * sin(i * 2.6 + 1.9) ** 2 : 1),
        distant: size < .6, seed: birds.length * 2.39 + .7, dx: 0, dy: 0, vx: 0, vy: 0,
      });
    });
  }

  // Both wings share a shoulder, with the wrist leading the tips into each beat.
  // Tail and breast stay level while the gull banks into the turn.
  function wing(c, side, bend, tip, roll, reach) {
    const wristY = -4.2 - 4.5 * bend + side * roll * 2.8;
    const endY = wristY + 2.6 - 6.4 * tip + side * roll * 3.2;
    const endX = (17.4 - 2 * tip * tip) * reach;
    c.save();
    c.scale(side, 1);
    c.beginPath();
    c.moveTo(-1.2, -.25);
    c.bezierCurveTo(2, -1.9, 4.4, wristY, 8.8, wristY);
    c.quadraticCurveTo(12, wristY, endX, endY);
    c.bezierCurveTo(endX - 1.7, endY + .9, 11.1, wristY + 2.6, 8.9, wristY + 2.9);
    c.bezierCurveTo(6.4, wristY + 3, 5.6, .2, .75, 1.3);
    c.closePath();
    c.fillStyle = side < 0 ? '#fffdf4' : '#e1edf9';
    c.fill();
    c.clip();
    c.fillStyle = side < 0 ? '#647e9a' : '#4f708c';
    c.fillRect(endX - 2.2, -19, 4, 38);
    c.fillStyle = side < 0 ? '#b0cada' : '#98b8d3';
    c.beginPath();
    c.moveTo(.1, 1);
    c.bezierCurveTo(6.4, wristY + 2, 9.5, wristY + .05, endX, endY + 1.5);
    c.lineTo(14, 12);
    c.lineTo(.1, 10);
    c.fill();
    c.restore();
  }

  function paint(b, t, bank) {
    const c = b.ctx;
    // A short flurry of beats, then a glide. The downstroke is quicker than recovery.
    const effort = Math.max(0, Math.min(1, 1.8 * sin(t * 1.19 + b.seed) + .26));
    const phase = t * (12.3 + .9 * cos(b.seed)) + b.seed + .24 * sin(t * 12.3 + b.seed);
    const bend = .08 + effort * sin(phase);
    const tip = -.16 + effort * sin(phase - .62);
    c.clearRect(-20, -20, 40, 40);
    c.save();
    c.scale(b.dir, 1);
    c.rotate(bank * .19);
    c.translate(0, .52 * bend);
    wing(c, 1, bend, tip, bank, .87);
    c.fillStyle = '#cddfec';
    c.beginPath();
    c.moveTo(-1, -.6);
    c.lineTo(-5.1, 1);
    c.lineTo(-4.4, 2.6);
    c.lineTo(.2, 1.25);
    c.fill();
    c.fillStyle = '#fffef9';
    c.beginPath();
    c.ellipse(.35, .2, 4.05, 1.72, -.2, 0, circle);
    c.moveTo(5.27, -.72);
    c.ellipse(3.75, -.72, 1.52, 1.28, 0, 0, circle);
    c.fill();
    wing(c, -1, bend, tip, bank, 1);
    c.fillStyle = '#ffd088';
    c.beginPath();
    c.moveTo(4.9, -.95);
    c.lineTo(7.2, -.22);
    c.lineTo(4.6, -.02);
    c.fill();
    c.restore();
  }

  let cursor = null;
  function place(dt) {
    for (const b of birds) {
      const t = time + b.seed;
      const progress = (time / b.period + b.phase + b.offset) % 1;
      const track = (progress * 1.16 - .08) * width;
      const arc = progress * circle;
      const x = b.dir > 0 ? track : width - track;
      const y = height * (b.altitude + b.lift + .063 * sin(arc * 1.8) + .018 * sin(t * .92))
        + Math.max(0, 400 - height) * .156;
      const dx = cursor ? x - cursor.x : 0, dy = cursor ? y - cursor.y : 0;
      const distance = cursor ? Math.hypot(dx, dy) : Infinity;
      const steer = Math.max(0, 1 - distance / 128);
      b.vx += ((dx * steer * .52 - b.dx) * 18 - b.vx * 6) * dt;
      b.vy += (((dy - 45) * steer - b.dy) * 18 - b.vy * 6) * dt;
      b.dx += b.vx * dt;
      b.dy += b.vy * dt;
      const bank = .55 * cos(arc * 1.8) + .18 * sin(t * .82) + .2 * sin(b.seed);
      const scale = .9 + .15 * cos(arc + b.seed * .4);
      // Let the distant flock slip behind the towers.
      if (b.distant) {
        const edge = Math.abs((x + b.dx) / width - .512);
        b.sprite.style.opacity = Math.max(0, Math.min(1, (edge - .087) * 19)).toFixed(3);
      }
      b.sprite.style.transform = 'translate3d(' + (x + b.dx - b.span / 2).toFixed(2) + 'px,' +
        (y + b.dy - b.span / 2).toFixed(2) + 'px,0) scale(' + scale.toFixed(3) + ')';
      if (x > -b.span && x < width + b.span) paint(b, time, bank);
    }
  }

  function step(now) {
    const dt = last ? Math.min(.05, (now - last) / 1000) : 0;
    last = now;
    time += dt;
    place(dt);
    frame = requestAnimationFrame(step);
  }
  function sync() {
    cancelAnimationFrame(frame);
    last = 0;
    if (!visible || document.hidden || !width) return;
    if (reduced.matches) place(0);
    else frame = requestAnimationFrame(step);
  }
  function resize() {
    width = sky.clientWidth;
    height = sky.clientHeight;
    const dpr = Math.min(2.5, devicePixelRatio || 1.5);
    for (const b of birds) {
      b.span = Math.max(26, Math.min(63, width * .052)) * b.size;
      const pixels = Math.ceil(b.span * Math.max(1.5, dpr));
      b.sprite.width = b.sprite.height = pixels;
      b.sprite.style.width = b.sprite.style.height = b.span + 'px';
      b.ctx.setTransform(pixels / 40, 0, 0, pixels / 40, pixels / 2, pixels / 2);
    }
    sync();
  }
  sky.addEventListener('pointermove', (event) => {
    if (reduced.matches || event.pointerType !== 'mouse' || !visible) return;
    if (event.target !== sky) { cursor = null; return; }
    cursor = { x: event.offsetX, y: event.offsetY };
  }, { passive: true });
  sky.addEventListener('pointerleave', () => { cursor = null; });
  reduced.addEventListener('change', sync);
  document.addEventListener('visibilitychange', sync);
  if ('IntersectionObserver' in window) {
    new IntersectionObserver(([entry]) => {
      visible = entry.isIntersecting;
      sync();
    }).observe(sky);
  } else visible = true;
  if ('ResizeObserver' in window) new ResizeObserver(resize).observe(sky);
  else window.addEventListener('resize', resize, { passive: true });
  resize();
})();
