// Regenerate the static, script-free artwork with node tools/render-readme-gallery.mjs.
// Each SVG is a self-contained image. README links lead to the live site demos.
import { mkdirSync, writeFileSync } from 'node:fs';

const out = new URL('../docs/images/shima/gallery/', import.meta.url);
const palette = {
  sand: ['#faf6ec', '#f3e3cb', '#4d372b', '#c78253', '#e8ac67'],
  mist: ['#f3f7f4', '#d9e9e4', '#28463f', '#509289', '#7ea99f'],
  peach: ['#fff6ef', '#f5dcd0', '#5e372b', '#c97654', '#e6936b'],
  night: ['#111a2b', '#2b3958', '#fff3dc', '#ffd09a', '#f6b281'],
  dusk: ['#241d33', '#4c3957', '#fff2e3', '#e3bde8', '#f6b1a7'],
  lake: ['#14252e', '#234048', '#e2f5ef', '#8edbcf', '#95dbcf'],
  iris: ['#f8f5fa', '#e5dff1', '#403352', '#9d80b4', '#ae8ebf'],
};
const paper = '#faf9f6',
  black = '#101013',
  gray = '#adaeb5',
  muted = '#63656d';
const green = '#53db8a',
  apricot = '#ffb67d',
  blue = '#82bcff';
const repeat = (n, fn) => Array.from({ length: n }, (_, i) => fn(i)).join('');
const box = (x, y, w, h, r, c, attr = '') =>
  `<rect x="${x}" y="${y}" width="${w}" height="${h}" rx="${r}" fill="${c}" ${attr}/>`;
const dot = (x, y, r, c, attr = '') => `<circle cx="${x}" cy="${y}" r="${r}" fill="${c}" ${attr}/>`;
const path = (d, c, attrs = '') => `<path d="${d}" fill="${c}" ${attrs}/>`;
const line = (d, c, w = 2, attrs = '') => path(d, 'none', `stroke="${c}" stroke-width="${w}" ${attrs}`);
const txt = (x, y, s, size, c = paper, weight = 400, anchor = 'start', attr = '') =>
  `<text x="${x}" y="${y}" font-size="${size}" fill="${c}" font-weight="${weight}" text-anchor="${anchor}" ${attr}>${s}</text>`;
const mid = (x, y, s, size, c, weight, attr) => txt(x, y, s, size, c, weight, 'middle', attr);
const group = (attr, body) => `<g ${attr}>${body}</g>`;
const at = (x, y, body, k = 1) => group(`transform="translate(${x} ${y}) scale(${k})"`, body);
const fade = (a, body) => group(`opacity="${a}"`, body);
const grad = (id, a, b, x = 0) =>
  `<linearGradient id="${id}" x2="${x}" y2="1"><stop stop-color="${a}"/><stop offset="1" stop-color="${b}"/></linearGradient>`;
const spark = (x, y, c, k = 1) => at(x, y, path('M0-9Q1-1 8 0Q1 1 0 9Q-1 1-8 0Q-1-1 0-9', c), k);
const panel = (x, y, w, h, r, white = false) =>
  box(x, y + 4, w, h, r, '#121420', 'opacity=".065"') +
  box(x, y, w, h, r, white ? '#f9f9fb' : black, `stroke="${white ? '#dcdce2' : '#29282c'}" stroke-width="1.3"`);
const styles = new Map();
function anim(name, seconds, frames, delay = 0, timing = 'ease-in-out') {
  styles.set(name, frames);
  return `style="animation:${name} ${seconds}s ${timing} ${delay}s infinite"`;
}
const move = (name, t, frames, body, delay = 0, timing) => group(anim(name, t, frames, delay, timing), body);
const shine = (t, body, d = 0) => move('glimmer', t, '0%,100%{opacity:1}50%{opacity:.22}', body, d);
const expand = (body, t = 7, d = 0) =>
  move('grow', t, '0%,68%,100%{transform:scaleX(1)}82%{transform:scaleX(.25)}', body, d);
const tiny = (w, h, c) => box(0, 0, w, h, h / 2, c);
function meter(x, y, width, ratio, c, t = 7, d = 0, base = '#38383d') {
  return at(x, y, tiny(width, 5, base) + expand(tiny(+(width * ratio).toFixed(1), 5, c), t, d));
}
const check = (x, y, c) => at(x, y, line('M-5 0l4 4 7-8', c, 2.4));
function bars(x, y, c = apricot) {
  return at(
    x,
    y,
    [15, 28, 21, 34, 24, 14]
      .map((h, i) =>
        at(
          i * 8,
          0,
          move(
            'beat',
            1.5,
            '0%,100%{transform:scaleY(.85)}23%{transform:scaleY(.35)}56%{transform:scaleY(1.1)}79%{transform:scaleY(.58)}',
            box(0, -h / 2, 5, h, 3, c),
            -i * 0.34,
          ),
        ),
      )
      .join(''),
  );
}

// The miniature landscape on the album is drawn at 64 × 64.
function album(x, y, k) {
  return at(
    x,
    y,
    `<defs>${grad('sky' + x, '#599bc3', '#ffe5bc', 0.3)}<clipPath id="cover${x}">${box(0, 0, 64, 64, 15, 'white')}</clipPath></defs>` +
      group(
        `clip-path="url(#cover${x})"`,
        box(0, 0, 64, 64, 0, `url(#sky${x})`) +
          dot(48, 24, 9, '#ffdc93') +
          path('M0 28Q6 17 9 25Q19 24 24 31H0Z', '#fffae6') +
          path('M0 42H64V64H0Z', '#439a9e') +
          path('M0 55Q36 58 64 48V64H0Z', '#e9bb95') +
          path('M8 43L20 38V23L23 6L27 23V28L32 22L37 28V23L41 6L44 23V38L55 43Z', '#624935') +
          path('M21 36V23H26V32L32 24L38 31V23H43V37Z', '#ffcf8c') +
          dot(32, 31, 3, '#925b38') +
          line('M15 47h32M25 51H43M21 54H31', '#fff4d2', 1.1),
      ),
    k,
  );
}
function landscape(tone, variant) {
  const [, , , ink, sun] = palette[tone];
  const dark = ['night', 'lake', 'dusk'].includes(tone);
  const left = variant % 2;
  const edge = left ? 80 : 424;
  let view = box(0, 0, 480, 250, 0, 'url(#back)');
  if (variant % 3 === 0) {
    view += fade(
      0.26,
      dot(edge, 154, 73, sun) +
        dot(edge, 154, 89, 'none', `stroke="${ink}"`) +
        dot(edge, 154, 96, 'none', `stroke="${ink}" stroke-dasharray="1 6"`),
    );
    view += fade(0.14, path('M0 207Q75 178 168 210T357 205Q408 181 480 190V250H0Z', ink));
    view += fade(0.16, path('M0 205Q49 209 83 218T225 226Q395 198 480 218V250H0Z', ink));
    view += fade(0.55, line('M0 228H189M375 224H480M115 236H322M286 243H434', paper, 1));
  } else if (variant % 3 === 1) {
    view += fade(
      0.24,
      repeat(7, (i) =>
        line(`M-15 ${169 + i * 10}C128 ${284 + i * 3} 267 ${104 + i * 22} 502 ${206 - i * 8}`, ink, 1),
      ),
    );
    view += fade(0.35, spark(44, 200, ink) + spark(414, 88, ink, 0.6));
  } else {
    view += fade(
      0.27,
      repeat(4, (i) =>
        dot(
          240,
          152,
          100 + i * 23,
          'none',
          `stroke="${ink}" stroke-width=".8" ${i % 2 ? 'stroke-dasharray="1 6"' : ''}`,
        ),
      ),
    );
    view += fade(0.55, spark(71, 152, ink) + spark(409, 152, ink) + spark(240, 52, ink, 0.65));
  }
  if (dark)
    view += fade(
      0.64,
      repeat(22, (i) => dot(10 + ((i * 109) % 462), 11 + ((i * i * 31) % 228), i % 3 === 2 ? 1.1 : 0.65, ink)),
    );
  return view;
}
function frame(title, tone, variant, body) {
  const [from, to, ink, accent] = palette[tone];
  const art = landscape(tone, variant);
  const text = txt(26, 42, title, 24, ink, 550, 'start', 'class="title"');
  const arrow = line('M438 42l14-14m-12 0h12v12', accent, 2.1);
  const css = [...styles.entries()].map(([key, f]) => '    @keyframes ' + key + '{' + f + '}').join('\n');
  styles.clear();
  return `<svg xmlns="http://www.w3.org/2000/svg" width="480" height="250" viewBox="0 0 480 250" role="img">
  <title>${title} · Shima</title>
  <style>
    text{font-family:"Segoe UI",Arial,"Microsoft YaHei",sans-serif;font-variant-numeric:tabular-nums}
    .title{font-family:Georgia,"Songti SC","Noto Serif CJK SC","SimSun",serif;font-weight:500}
${css}
    @media(prefers-reduced-motion:reduce){*{animation:none!important}}
  </style>
  <defs>${grad('back', from, to, 0.36)}<clipPath id="frame">${box(0, 0, 480, 250, 20, paper)}</clipPath></defs>
  <g clip-path="url(#frame)" stroke-linecap="round" stroke-linejoin="round">
    ${art}
    ${text + arrow}
    ${body}
  </g>
</svg>\n`;
}

let en = false;
const tr = (zh, eng) => (en ? eng : zh);

// Sound and listening
function player() {
  const previous = path('M219 190l11-8v16ZM231 190l11-8v16Z', paper);
  return (
    panel(32, 69, 416, 155, 39) +
    album(53, 102, 1.44) +
    txt(165, 105, 'Cathedral of Light', 22, paper, 600) +
    txt(165, 128, 'Miruku Ensemble', 16, gray) +
    at(
      165,
      145,
      tiny(257, 5, '#444449') +
        move('play', 10, '0%,100%{transform:scaleX(1)}85%{transform:scaleX(1.1)}', tiny(113, 5, paper)),
    ) +
    dot(230, 190, 20, '#252529') +
    previous +
    dot(281, 190, 20, '#252529') +
    line('M277 183v14m8-14v14', paper, 3.4) +
    dot(332, 190, 20, '#252529') +
    group('transform="translate(563 0) scale(-1 1)"', previous) +
    bars(374, 190, apricot)
  );
}
function lyrics() {
  const phrase = 'Across the quiet harbor light';
  const headline = mid(241, 139, phrase, 19, paper, 500);
  const mask = box(111, 113, 258, 32, 0, 'white', anim('progress', 7, '0%,100%{width:0}80%,92%{width:258px}'));
  return (
    panel(38, 101, 404, 86, 43) +
    album(52, 119, 0.78) +
    `<defs><clipPath id="sing">${mask}</clipPath></defs>` +
    headline +
    group('clip-path="url(#sing)"', mid(241, 139, phrase, 19, apricot, 500)) +
    mid(241, 165, '穿过静谧海湾的微光', 16, gray) +
    bars(381, 144, blue)
  );
}
function rose() {
  const pattern = repeat(12, (i) => {
    const c = ['#e29cdc', '#ffaaaa', '#facb9b', '#adbcfb', '#9ad6ff', '#99a4ff'][i % 6];
    const glass =
      path('M0-8Q-15-28 0-54Q15-28 0-8Z', c, `fill-opacity=".36" stroke="${c}"`) +
      path('M0-17Q-7-30 0-46Q7-30 0-17Z', c) +
      line('M0-25V-39', '#fff4fd', 1.4);
    return group(
      `transform="rotate(${i * 30})"`,
      fade(0.22, glass) +
        move(
          'light',
          8,
          '0%,100%{opacity:.98}22%{opacity:.92}58%{opacity:.05}75%{opacity:.15}',
          glass,
          -8 + i * 0.64,
        ),
    );
  });
  const rays =
    line('M-185 0H185M-158 0Q-116-13-73 0Q-116 13-158 0M158 0Q116-13 73 0Q116 13 158 0', '#eec0ed', 1) +
    spark(-162, 0, '#ffdeb3') +
    spark(162, 0, '#ffdeb3');
  return at(
    240,
    144,
    shine(5, rays) +
      dot(0, 0, 79, '#181328') +
      dot(0, 0, 72, 'none', 'stroke="#e6c8f0" stroke-width="1.4"') +
      dot(0, 0, 66, 'none', 'stroke="#ffebf9" stroke-width="4" stroke-dasharray=".6 5.16"') +
      dot(0, 0, 59, 'none', 'stroke="#d7a3d4"') +
      pattern +
      dot(0, 0, 15, '#4d315b', 'stroke="#ffdac8" stroke-width="2"') +
      shine(3, spark(0, 0, '#fff5d2', 1.6)),
  );
}
function orb() {
  const body = dot(0, 0, 34, '#f8f8f8') + bars(-18, 0, '#e17d45');
  return (
    panel(67, 110, 263, 68, 34, true) +
    txt(94, 153, '10:42', 29, black, 500) +
    txt(182, 152, 'Thu, Dec 17', 21, muted) +
    at(
      378,
      144,
      move(
        'echo',
        2.6,
        '0%,100%{transform:scale(.96);opacity:.7}75%{transform:scale(1.42);opacity:0}',
        dot(0, 0, 34, 'none', 'stroke="#ffd6b2" stroke-width="1.7"'),
      ) + body,
    )
  );
}
function pods() {
  const ear =
    path('M-10-12C-4-16 7-14 10-8C12-3 10 2 8 4L13 15Q14 20 9 21Q5 21 4 17L0 6C-8 8-12 4-12-3Z', '#e9eaef') +
    dot(-7, -5, 3, '#37373a') +
    line('M4-9L8-6', '#515157', 2.5);
  const lid = move(
    'lid',
    6,
    '0%,57%,100%{transform:translateY(-5px)}69%,89%{transform:translateY(0)}',
    path('M-19-3V-6Q-19-14-11-14H11Q19-14 19-6V-3Z', '#f7f7f8'),
  );
  const icons = [
    ear,
    group('transform="scale(-1 1)"', ear),
    lid + path('M-19 0H19V7Q19 16 10 16H-10Q-19 16-19 7Z', '#e6e7ed') + dot(0, 6, 1.8, '#218856'),
  ];
  return (
    panel(33, 61, 414, 169, 37) +
    txt(58, 96, 'AirPods Pro', 22, paper, 600) +
    txt(417, 94, tr('双耳与充电盒', 'Buds &amp; case'), 15, gray, 400, 'end') +
    [92, 88, 74]
      .map((n, i) =>
        at(
          118 + i * 122,
          148,
          box(-56, -38, 112, 103, 17, '#232326') +
            icons[i] +
            mid(0, 41, n + '%', 19) +
            meter(-35, 50, 70, n / 100, green, 6, -i * 0.22),
        ),
      )
      .join('')
  );
}
function ruby() {
  const words = ['海', 'に', '光', 'が', '溶', 'け', 'る'];
  const ruby = ['うみ', '', 'ひかり', '', 'と', '', ''];
  return (
    panel(42, 99, 396, 92, 46) +
    album(56, 120, 0.78) +
    bars(376, 145, '#8de3b6') +
    words
      .map((w, i) =>
        at(
          139 + i * 34,
          0,
          mid(0, 168, w, 23, paper) +
            (ruby[i]
              ? move(
                  'kana',
                  7,
                  '0%,65%,100%{opacity:1;transform:translateY(0)}78%,87%{opacity:0;transform:translateY(5px)}',
                  mid(0, 136, ruby[i], 13, '#90e6bf'),
                  -0.12 * i,
                )
              : ''),
        ),
      )
      .join('')
  );
}

// Work and tools
function shelf() {
  const sheet = line('M-10-12H3L10-5V13H-10ZM2-11V-4H9', '#cbdaf4') + line('M-4 1H4M-4 6H1', blue, 1.4);
  const incoming = move(
    'drop',
    6,
    '0%,60%,100%{transform:translate(0,0);opacity:1}72%{transform:translate(22px,10px);opacity:0}73%,83%{transform:translate(57px,36px);opacity:0}94%{transform:translate(-2px,-1px);opacity:1}',
    at(86, 190, sheet) + txt(115, 196, 'Shima-Design-Notes.pdf', 17) + check(397, 191, green),
  );
  return (
    panel(35, 65, 410, 159, 37) +
    txt(60, 100, tr('文件中转站', 'File shelf'), 22, paper, 600) +
    txt(415, 98, tr('暂存 5 小时', 'Keep for 5h'), 15, gray, 400, 'end') +
    album(69, 120, 0.51) +
    txt(115, 143, 'sunset-bay.png', 17) +
    check(397, 138, green) +
    line('M70 163H410', '#303034', 1) +
    incoming
  );
}
function clipboard() {
  const card =
    panel(35, 65, 410, 158, 37, true) +
    txt(60, 101, tr('剪贴板', 'Clipboard'), 22, black, 600) +
    txt(414, 99, tr('点击粘贴', 'Click to paste'), 15, muted, 400, 'end');
  const selected = move(
    'select',
    6,
    '0%,18%,94%,100%{transform:translateY(0)}38%,75%{transform:translateY(48px)}',
    box(53, 114, 372, 44, 12, '#dce7f6') + check(400, 136, '#3d70ac'),
  );
  return (
    card +
    selected +
    box(69, 124, 24, 24, 6, '#d97757') +
    txt(110, 142, '#D97757', 17, black, 500) +
    line('M74 175H87V191H74ZM79 170H92V186', '#585d72') +
    txt(110, 190, 'github.com/Miruku-H/Shima', 17, black)
  );
}
function quota(codex) {
  const light = !codex;
  const color = light ? black : paper,
    secondary = light ? muted : gray;
  const primary = light ? '#087f62' : green;
  const head = codex ? tr('Codex 额度', 'Codex quota') : 'Antigravity';
  const mark = codex
    ? line('M-10 0H-5L-2-7L2 7L6-1H10', green)
    : path('M-13 7Q-7 3-5-4Q0-15 5-4Q8 4 13 7Q7 6 0-2Q-6 6-13 7', '#4e79cb');
  return (
    panel(34, 62, 412, 166, 37, light) +
    box(56, 77, 34, 34, 10, light ? '#eaeaf0' : '#1f342b') +
    at(73, 94, mark) +
    txt(100, 101, head, 21, color, 600) +
    txt(416, 99, codex ? '14:10' : 'Gemini', 15, secondary, 400, 'end') +
    (codex ? [74, 61] : [59, 63])
      .map((n, i) =>
        at(
          54 + i * 191,
          118,
          box(0, 0, 181, 94, 18, light ? '#ebebef' : '#212124') +
            txt(14, 25, i ? tr('7 天', '7 days') : tr('5 小时', '5 hours'), 15, color, 500) +
            txt(14, 59, n + '%', 27, primary, 600) +
            txt(164, 57, i ? '5d 13h' : '2h 18m', 14, secondary, 400, 'end') +
            meter(14, 72, 152, n / 100, primary, 8, i ? -0.4 : 0, light ? '#ced0d4' : '#46464b'),
        ),
      )
      .join('')
  );
}
function context() {
  const counts = [0.61, 0.17, 0.12, 0.1],
    colors = [blue, '#ffbc77', '#77d8c7', '#c795ef'];
  const bar = counts
    .map((p, i) => box(300 * counts.slice(0, i).reduce((a, b) => a + b, 0), 0, 300 * p, 10, 2, colors[i]))
    .join('');
  return (
    panel(36, 68, 408, 150, 35) +
    txt(61, 104, tr('上下文窗口', 'Context window'), 21, paper, 600) +
    txt(412, 104, '84%', 22, '#fbd070', 600, 'end') +
    at(61, 123, tiny(358, 10, '#35353a') + expand(bar, 8)) +
    [tr('对话', 'Chat'), tr('工具', 'Tools'), tr('系统', 'System'), tr('其他', 'Other')]
      .map((s, i) => at(67 + i * 91, 157, dot(0, 0, 4, colors[i]) + txt(11, 5, s, 14, '#e1e0e5')))
      .join('') +
    txt(61, 197, tr('任务进度', 'Task progress'), 15, gray) +
    repeat(5, (i) =>
      box(
        255 + i * 32,
        187,
        26,
        7,
        3,
        i < 3 ? '#9ae4b8' : '#39393d',
        i === 2 ? anim('task', 3, '0%,100%{opacity:1}50%{opacity:.3}') : '',
      ),
    )
  );
}
function dock() {
  const icons = [
    'M-7 7V-7L8-10V5M-7-3L8-6M-7 7a4 3 0 1 0 0 .1M8 5a4 3 0 1 0 0 .1',
    'M-6 7A5 5 0 0 1-7-3A8 8 0 0 1 8-2A5 5 0 0 1 7 7Z',
    'M0-10a10 10 0 1 1-.1 0M0-6V0L5 3',
    'M-11-6H8V6H-11ZM11-2V2',
    'M-10 0H-6L-2-8L2 8L6 0H10',
    'M-9-5H3V9H-9ZM-4-10H8V4',
    'M-11-8H-3L0-5H11V8H-11Z',
  ];
  const row =
    panel(52, 147, 376, 65, 26, true) +
    move(
      'focus',
      10,
      '0%,100%{transform:translateX(0)}23%{transform:translateX(102px)}50%,60%{transform:translateX(306px)}80%{transform:translateX(204px)}',
      box(64, 157, 46, 45, 14, '#c8daef'),
    ) +
    icons.map((d, i) => at(87 + i * 51, 180, line(d, '#444854', 1.9))).join('');
  return panel(133, 76, 214, 56, 28, true) + mid(240, 111, '10:42   Thu, Dec 17', 19, black, 500) + row;
}

// Everyday details
function clock() {
  const motion =
    '0%,12%{transform:translateY(0)}16%,29%{transform:translateY(-48px)}33%,46%{transform:translateY(-96px)}50%,63%{transform:translateY(-144px)}67%,80%{transform:translateY(-192px)}84%,96%{transform:translateY(-240px)}100%{transform:translateY(-288px)}';
  const reel = repeat(7, (i) => mid(224, 148 + i * 48, 3 + (i % 6), 41, paper, 300));
  return (
    panel(38, 78, 404, 133, 36) +
    txt(64, 148, '10:42:3', 41, paper, 300, 'start', 'textLength="145" lengthAdjust="spacingAndGlyphs"') +
    `<defs><clipPath id="seconds">${box(209, 110, 31, 47, 0, 'white')}</clipPath></defs>` +
    group('clip-path="url(#seconds)"', move('tick', 6, motion, reel)) +
    txt(65, 182, tr('12 月 17 日 · 周四', 'Thu, Dec 17'), 16, gray) +
    txt(414, 135, 'UTC +08:00', 16, gray, 400, 'end') +
    txt(414, 166, tr('上海', 'Shanghai'), 23, paper, 500, 'end')
  );
}
function weather() {
  const rain = repeat(4, (i) =>
    at(
      -21 + i * 13,
      8,
      move(
        'rain',
        1.9,
        '0%{opacity:0;transform:translate(2px,-6px)}35%{opacity:1}100%{opacity:0;transform:translate(-5px,10px)}',
        line('M0 0l-4 10', blue, 3),
        -i * 0.48,
      ),
    ),
  );
  return (
    panel(32, 71, 416, 151, 37) +
    box(54, 101, 91, 91, 24, '#192532') +
    at(100, 144, rain + line('M-20 0A12 12 0 0 1-18-24A18 18 0 0 1 17-26A13 13 0 0 1 16 0Z', '#deefff', 3)) +
    txt(162, 110, tr('18° · 小雨', '18° · Light rain'), 22, paper, 600) +
    txt(162, 135, tr('未来 3 小时降水', 'Rain in the next 3 hours'), 15, gray) +
    [7, 12, 18, 29, 39, 34, 26, 18, 11, 6, 4, 3]
      .map((v, i) =>
        at(
          163 + i * 22,
          193,
          move(
            'forecast',
            6,
            '0%,68%,100%{transform:scaleY(1)}82%{transform:scaleY(.48)}',
            box(0, -v, 15, v, 3, i < 6 ? blue : '#dcecff'),
            -0.27 * i,
          ),
        ),
      )
      .join('')
  );
}
function battery() {
  const bolt = path('M1-15L-10 2H-2L-4 16L9-4H1Z', '#ffed9d');
  return (
    panel(39, 76, 402, 136, 37) +
    box(60, 98, 92, 92, 23, '#262522') +
    at(
      105,
      144,
      line('M-19-12H16Q20-12 20-8V8Q20 12 16 12H-19Q-23 12-23 8V-8Q-23-12-19-12ZM25-4V4', '#eebb48', 3) +
        box(-18, -8, 31, 16, 4, '#c78b23') +
        shine(2.4, bolt),
    ) +
    txt(173, 125, tr('电池 92%', 'Battery 92%'), 23, paper, 600) +
    txt(173, 153, tr('充电中 · 节能模式', 'Charging · Energy saver'), 16, gray) +
    meter(173, 172, 235, 0.92, '#ffca45', 9)
  );
}
function privacy() {
  return (
    panel(58, 112, 226, 62, 31) +
    mid(171, 150, '10:42   Thu, Dec 17', 20, paper, 500) +
    panel(293, 112, 129, 62, 31) +
    ['#36d77c', '#ffab32', '#2795ff']
      .map((c, i) =>
        at(
          325 + i * 32,
          143,
          move(
            'sensor',
            6,
            '0%,45%,100%{opacity:1}60%,80%{opacity:.1}',
            dot(0, 0, 14, c, 'opacity=".14"') + dot(0, 0, 8, c),
            -i * 1.5,
          ),
        ),
      )
      .join('')
  );
}
function contrast() {
  const state = (night) =>
    panel(92, 110, 296, 68, 34, night) +
    txt(123, 153, '10:42', 28, night ? black : paper, 500) +
    txt(219, 151, 'Thu, Dec 17', 21, night ? muted : gray);
  const night =
    box(0, 63, 480, 187, 0, 'url(#blue)') +
    dot(397, 104, 21, '#f7e3ba') +
    dot(389, 97, 19, '#21314a') +
    spark(348, 87, '#ffdead', 0.7) +
    spark(437, 144, '#ffdead', 0.7) +
    path('M0 217Q74 176 142 208T293 222Q382 196 480 186V250H0Z', '#172333') +
    state(true);
  const slide = '0%,17%,100%{transform:translateX(0)}50%,67%{transform:translateX(-310px)}';
  return (
    state(false) +
    `<defs>${grad('blue', '#19263d', '#364e68')}<clipPath id="swipe">${box(395, 63, 480, 187, 0, paper, anim('day', 10, slide))}</clipPath></defs>` +
    group('clip-path="url(#swipe)"', night) +
    move(
      'day',
      10,
      slide,
      line('M395 63V250', '#f7efdd', 2) + dot(395, 145, 14, paper) + line('M392 140V150M398 140V150', muted, 1.7),
    )
  );
}
function spring() {
  const form =
    '0%,22%,93%,100%{x:115px;y:114px;width:250px;height:60px;rx:30px}34%{x:27px;y:75px;width:426px;height:138px;rx:39px}42%,71%{x:37px;y:70px;width:406px;height:148px;rx:36px}85%{x:123px;y:117px;width:234px;height:54px;rx:27px}';
  const small =
    album(127, 123, 0.66) + mid(245, 150, 'Miruku Ensemble', 15, paper, 500) + at(310, 144, bars(0, 0), 0.83);
  const large =
    album(61, 102, 1.35) +
    txt(169, 120, 'Cathedral of Light', 22, paper, 600) +
    txt(169, 148, 'Miruku Ensemble', 17, gray) +
    at(169, 172, tiny(244, 5, '#48484c') + tiny(97, 5, paper));
  return (
    box(115, 114, 250, 60, 30, black, anim('morph', 8, form, 0, 'cubic-bezier(.34,0,.18,1)')) +
    move('compact', 8, '0%,19%,94%,100%{opacity:1}25%,86%{opacity:0}', small) +
    group('opacity="0" ' + anim('expanded', 8, '0%,34%,76%,100%{opacity:0}43%,69%{opacity:1}'), large)
  );
}

const cards = [
  ['player', '音乐控制', 'Now playing', 'sand', 0, player],
  ['lyrics', '双语歌词', 'Live lyrics', 'mist', 1, lyrics],
  ['rose', '间奏彩窗', 'Interlude', 'dusk', 2, rose],
  ['orb', '后台律动', 'Music orb', 'night', 3, orb],
  ['airpods', 'AirPods 电量', 'AirPods battery', 'mist', 4, pods],
  ['ruby', '日语注音', 'Furigana', 'peach', 0, ruby],
  ['files', '文件中转', 'File shelf', 'sand', 1, shelf],
  ['clipboard', '剪贴板历史', 'Clipboard history', 'lake', 2, clipboard],
  ['codex', 'Codex 额度', 'Codex limits', 'mist', 3, () => quota(true)],
  ['agy', 'Antigravity 额度', 'Antigravity limits', 'night', 4, () => quota(false)],
  ['context', '上下文与任务', 'Context and tasks', 'iris', 2, context],
  ['toolbar', '快捷工具栏', 'Toolbar', 'dusk', 0, dock],
  ['clock', '时钟与时区', 'Local time', 'peach', 3, clock],
  ['weather', '降水预报', 'Rain forecast', 'mist', 1, weather],
  ['power', '电池与节能', 'Energy saver', 'sand', 4, battery],
  ['privacy', '隐私提示', 'Privacy indicators', 'iris', 2, privacy],
  ['theme', '明暗自适应', 'Adaptive contrast', 'sand', 0, contrast],
  ['spring', '轻点展开', 'Tap to expand', 'peach', 1, spring],
];
for (const lang of ['zh', 'en']) {
  en = lang === 'en';
  const dir = new URL(lang + '/', out);
  mkdirSync(dir, { recursive: true });
  for (const [id, zh, eng, tone, variant, draw] of cards) {
    writeFileSync(new URL(id + '.svg', dir), frame(tr(zh, eng), tone, variant, draw()));
  }
}
