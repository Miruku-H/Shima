/* All frames come from the Windows app with sample data. Load only the selected state. */
(() => {
  'use strict';
  const section = document.getElementById('whatsnew');
  const choices = [...section.querySelectorAll('[data-scene]')];
  const stage = section.querySelector('.new-art');
  const zoom = stage.querySelector('.new-shot');
  const image = zoom.querySelector('img');
  const controls = stage.querySelector('.new-controls');
  const arrows = stage.querySelectorAll('.new-arrow');
  const motion = matchMedia('(prefers-reduced-motion: reduce)');
  const en = () => document.documentElement.lang === 'en';
  const label = (zh, english) => en() ? english : zh;
  const light = () => document.documentElement.classList.contains('x-night');
  const times = [5, 11, 16, 26, 33, 41, 49, 55];
  const variants = {
    tasks: [
      ['mixed', '混合 ×6', 'Mixed ×6'],
      ['four', 'Codex ×4'],
      ['duo', 'Codex ×2'],
      ['music-orb', '律动球', 'Music orb'],
      ['codex-hidden', '隐藏账号', 'Hidden'],
    ],
    timing: [
      ['detail-timing', '校时', 'Timing'],
      ['apple-seek', 'Apple Music'],
      ['netease-seek', '网易云', 'NetEase'],
      ['lyric-versions', '换歌词', 'Matches'],
      ['intro-ripple', '前奏水纹', 'Ripples'],
    ],
    edge: [['edge', '贴边', 'Hide'], ['rest', '唤回', 'Reveal'], ['player', '展开', 'Expand']],
    alerts: [
      ['input', '等待确认', 'Input'],
      ['done', '任务完成', 'Done'],
      ['alert-codex-interrupted', '已中断', 'Interrupted'],
      ['alert-codex-error', '异常', 'Error'],
      ['finished', '运行结束', 'Run ended'],
    ],
    bluetooth: [['connected', '已连接', 'Connected'], ['low', '低电量', 'Low battery'], ['disconnected', '已断开', 'Offline']],
    chime: [
      ['chime', '报时', 'Chime'],
      ['detail-chime', '生效时段', 'Schedule'],
      ['system-alerts', 'U 盘·Wi-Fi', 'USB & Wi-Fi'],
      ['usb-out', '弹出', 'Eject'],
      ['wifi-off', '断网', 'No Wi-Fi'],
    ],
    greeting: [['year', '2027'], ['morning', '早晨', 'Morning'], ['afternoon', '午后', 'Noon'], ['evening', '傍晚', 'Evening'], ['night', '深夜', 'Night']],
    update: [['update', '提示', 'Notice'], ['page1', '01'], ['page2', '02'], ['page3', '03'], ['onboarding', '新装', 'First run']],
  };
  const noLang = new Set(['intro-ripple', 'system-alerts', 'usb-in', 'usb-out', 'wifi-on', 'wifi-off']);
  const motionFrames = new Set(['year', 'intro-ripple', 'music-orb', 'system-alerts']);
  const motionStill = new Set(['system-alerts']);
  const position = { lyrics: 2 };
  let current = 0;
  const scene = () => choices[current].dataset.scene;
  const play = () => !motion.matches && !navigator.connection?.saveData;
  function renderFrame() {
    const key = scene();
    const i = position[key] || 0;
    let file, state;
    if (key === 'lyrics') {
      file = 'seek' + times[i];
      state = '00:' + String(times[i]).padStart(2, '0');
      controls.querySelector('output').textContent = state;
      controls.querySelector('input').setAttribute('aria-valuetext', state);
    } else {
      const [name, zh, english = zh] = variants[key][i];
      file = name;
      state = label(zh, english);
      [...controls.children].forEach((b, n) => b.setAttribute('aria-pressed', String(n === i)));
    }
    const tone = light() ? '-light' : '-dark';
    const lang = noLang.has(file) ? '' : (en() ? '-en' : '-zh');
    const settings = file.startsWith('detail-') || file === 'onboarding' || file === 'lyric-versions';
    const animated = motionFrames.has(file);
    const useMotion = animated && play();
    const useStill = animated && !useMotion && motionStill.has(file);
    const folder = (useMotion || useStill) ? 'motion/' : '';
    const suffix = useStill ? '-still.png' : '.png';
    const path = '/v210/' + folder + file + lang + (settings ? '' : tone) + suffix;
    stage.dataset.frame = file;
    stage.classList.toggle('new-page', settings || file.startsWith('page'));
    image.alt = choices[current].textContent + ' · ' + state;
    if (image.getAttribute('src') !== path) image.src = path;
    zoom.title = label('点击放大', 'Zoom in');
    section.querySelector('.new-count').textContent = [current + 1, choices.length].map(n => String(n).padStart(2, '0')).join(' / ');
    const handle = file === 'edge' || file === 'rest';
    zoom.setAttribute('aria-haspopup', handle ? 'false' : 'dialog');
    if (handle) zoom.title = label('点击展开', 'Click to expand');
  }
  // If an animated APNG is unavailable, keep its static frame visible.
  image.addEventListener('error', () => {
    const path = image.getAttribute('src');
    if (!path?.startsWith('/v210/motion/')) return;
    if (motionStill.has(stage.dataset.frame) && !path.endsWith('-still.png')) {
      image.src = path.replace(/\.png$/, '-still.png');
    } else if (!path.endsWith('-still.png')) {
      image.src = path.replace('/motion/', '/');
    }
  });
  function change(index) {
    position[scene()] = index;
    renderFrame();
  }
  function render() {
    const key = scene();
    choices.forEach((button, i) => {
      button.setAttribute('aria-pressed', String(i === current));
      document.getElementById('copy-' + button.dataset.scene).hidden = i !== current;
    });
    arrows[0].setAttribute('aria-label', label('上一个功能', 'Previous feature'));
    arrows[1].setAttribute('aria-label', label('下一个功能', 'Next feature'));
    controls.replaceChildren();
    if (key === 'lyrics') {
      const slider = document.createElement('input');
      slider.type = 'range';
      slider.min = 0;
      slider.max = times.length - 1;
      slider.value = position.lyrics;
      slider.setAttribute('aria-label', label('拖动预览歌词', 'Scrub to preview lyrics'));
      slider.addEventListener('input', () => change(slider.valueAsNumber));
      const scrub = document.createElement('label');
      scrub.className = 'new-scrub';
      scrub.append(label('拖动试试', 'Scrub'), slider, document.createElement('output'));
      controls.append(scrub);
    } else {
      variants[key].forEach(([, zh, english = zh], i) => {
        const btn = document.createElement('button');
        btn.type = 'button';
        btn.textContent = label(zh, english);
        btn.addEventListener('click', () => change(i));
        controls.append(btn);
      });
    }
    renderFrame();
  }
  function choose(index) {
    current = (index + choices.length) % choices.length;
    render();
    history.replaceState(history.state, '', '#whatsnew-' + scene());
  }
  choices.forEach((b, i) => b.addEventListener('click', () => choose(i)));
  arrows.forEach((b, i) => b.addEventListener('click', () => choose(current + (i ? 1 : -1))));

  // The handle stays reachable by touch and keyboard, too.
  zoom.addEventListener('pointerenter', e => {
    if (e.pointerType === 'mouse' && stage.dataset.frame === 'edge') change(1);
  });
  zoom.addEventListener('click', e => {
    if (['edge', 'rest'].includes(stage.dataset.frame)) {
      e.stopImmediatePropagation();
      change(2);
    }
  }, true);
  document.addEventListener('shima:lang', render);
  let previous = light();
  new MutationObserver(() => {
    if (light() !== previous) {
      previous = light();
      renderFrame();
    }
  }).observe(document.documentElement, { attributes: true, attributeFilter: ['class'] });
  motion.addEventListener('change', renderFrame);
  navigator.connection?.addEventListener?.('change', renderFrame);
  function followLink() {
    const index = choices.findIndex(b => location.hash === '#whatsnew-' + b.dataset.scene);
    if (index < 0) return;
    current = index;
    render();
    section.scrollIntoView({ block: 'start', behavior: 'instant' });
  }
  render();
  followLink();
  window.addEventListener('hashchange', followLink);
})();
