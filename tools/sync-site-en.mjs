#!/usr/bin/env node
/**
 * Deterministically builds the default English root page (site/index.html) and compatibility
 * English mirror (site/en/index.html) from the Chinese single source of truth (site/zh/index.html).
 * Pre-renders static English HTML, <head> SEO/OG/canonical/hreflang, English JSON-LD,
 * and embeds the captured ZH dictionary so in-page English/Chinese switching works seamlessly.
 */
import fs from "node:fs";
import path from "node:path";
import vm from "node:vm";
import { fileURLToPath } from "node:url";

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const repoRoot = path.resolve(__dirname, "..");
const zhPath = path.join(repoRoot, "site", "zh", "index.html");
const rootEnPath = path.join(repoRoot, "site", "index.html");
const enDir = path.join(repoRoot, "site", "en");
const enCompatPath = path.join(enDir, "index.html");

const rawSrc = fs.readFileSync(zhPath, "utf8");
const eol = rawSrc.includes("\r\n") ? "\r\n" : "\n";
const src = rawSrc.replace(/\r\n/g, "\n");

// 1. Extract the EN dictionary from site/index.html
const enMatch = src.match(/var EN = (\{[\s\S]*?\n        \});/);
if (!enMatch) throw new Error("Failed to locate `var EN = { ... };` in site/index.html");
const EN = vm.runInNewContext("(" + enMatch[1] + ")");

// 2. Capture all ZH [data-i="key"] innerHTML values and replace with EN[key]
const ZH = {};
// Note: some elements have nested <span> tags inside data-i (e.g. dl1, herofine, b7).
// Parse balanced tags safely for elements carrying data-i="..."
function replaceDataI(html) {
  let out = "";
  let pos = 0;
  const openRe = /<([a-zA-Z0-9-]+)([^>]*\bdata-i="([^"]+)"[^>]*)>/g;

  while (true) {
    openRe.lastIndex = pos;
    const m = openRe.exec(html);
    if (!m) {
      out += html.slice(pos);
      break;
    }
    const [fullOpen, tagName, attrs, key] = m;
    const tagStart = m.index;
    const contentStart = tagStart + fullOpen.length;

    // Find matching closing tag accounting for nested tags of the same tagName
    let depth = 1;
    let cursor = contentStart;
    const tokenRe = new RegExp(`<(\\/?)${tagName}\\b[^>]*>`, "gi");
    tokenRe.lastIndex = cursor;
    let closeStart = -1;
    let closeEnd = -1;
    while (depth > 0) {
      const tm = tokenRe.exec(html);
      if (!tm) throw new Error(`Unclosed <${tagName} data-i="${key}">`);
      if (tm[1] === "/") {
        depth--;
        if (depth === 0) {
          closeStart = tm.index;
          closeEnd = tm.index + tm[0].length;
        }
      } else if (!tm[0].endsWith("/>")) {
        depth++;
      }
    }

    const innerZh = html.slice(contentStart, closeStart);
    if (!(key in ZH)) ZH[key] = innerZh;
    const innerEn = EN[key] != null ? EN[key] : innerZh;

    out += html.slice(pos, contentStart) + innerEn + html.slice(closeStart, closeEnd);
    pos = closeEnd;
  }
  return out;
}

// Capture #statement-text ZH text
const stRe = /(<p class="x-statement" id="statement-text" data-i-words="statement">)([\s\S]*?)(<\/p>)/;
const stMatch = src.match(stRe);
if (!stMatch) throw new Error("Failed to locate #statement-text");
ZH.statement = stMatch[2];

let enHtml = replaceDataI(src);
enHtml = enHtml.replace(stRe, `$1${EN.statement}$3`);

// 3. Switch html lang, page-lang, and language toggle state
function mustReplace(str, target, replacement, label) {
  if (!str.includes(target)) throw new Error(`Missing expected target for ${label}`);
  return str.replace(target, replacement);
}

enHtml = mustReplace(
  enHtml,
  '<html lang="zh-CN" data-page-lang="zh">',
  '<html lang="en" data-page-lang="en">',
  "html lang"
);

enHtml = mustReplace(
  enHtml,
  '<title>Shima 島 — Windows 上的开源灵动岛</title>',
  '<title>Shima — An open-source Dynamic Island for Windows</title>',
  "title"
);

enHtml = mustReplace(
  enHtml,
  '<meta name="description" content="Shima 是 Windows 10 和 11 上的免费开源灵动岛。拖动进度条预览双语歌词，查看蓝牙电量、Antigravity 和 Codex 并行任务，闲置时自动贴边。" />',
  '<meta name="description" content="Shima is a free, open-source Dynamic Island for Windows 10 and 11. Preview lyrics as you scrub, see Bluetooth alerts and track Antigravity and Codex tasks side by side." />',
  "meta description"
);

enHtml = mustReplace(
  enHtml,
  '<meta name="keywords" content="Shima, Windows 灵动岛, 歌词预览, AirPods 电量, 蓝牙提醒, Antigravity 额度, Codex 并行任务, 闲置贴边" />',
  '<meta name="keywords" content="Shima, Dynamic Island for Windows, lyric previews, AirPods battery, Bluetooth alerts, Antigravity quota, Codex tasks, auto-hide" />',
  "meta keywords"
);

enHtml = mustReplace(
  enHtml,
  '<link rel="canonical" href="https://shima.miruku.tech/zh/" />',
  '<link rel="canonical" href="https://shima.miruku.tech/" />',
  "canonical"
);

enHtml = mustReplace(
  enHtml,
  '<meta property="og:locale" content="zh_CN" />\n    <meta property="og:locale:alternate" content="en_US" />',
  '<meta property="og:locale" content="en_US" />\n    <meta property="og:locale:alternate" content="zh_CN" />',
  "og:locale"
);

enHtml = mustReplace(
  enHtml,
  '<meta property="og:title" content="Shima 島 — Windows 上的开源灵动岛" />',
  '<meta property="og:title" content="Shima — An open-source Dynamic Island for Windows" />',
  "og:title"
);

enHtml = mustReplace(
  enHtml,
  '<meta property="og:description" content="Shima 是 Windows 10 和 11 上的免费开源灵动岛。拖动进度条预览双语歌词，查看蓝牙电量、Antigravity 和 Codex 并行任务，闲置时自动贴边。" />',
  '<meta property="og:description" content="Shima is a free, open-source Dynamic Island for Windows 10 and 11. Preview lyrics as you scrub, see Bluetooth alerts and track Antigravity and Codex tasks side by side." />',
  "og:description"
);

enHtml = mustReplace(
  enHtml,
  '<meta property="og:url" content="https://shima.miruku.tech/zh/" />',
  '<meta property="og:url" content="https://shima.miruku.tech/" />',
  "og:url"
);

enHtml = mustReplace(
  enHtml,
  '<meta property="og:image:alt" content="Shima 2.1.0 的进度条歌词预览与 Codex 任务完成提示" />',
  '<meta property="og:image:alt" content="Shima 2.1.0 showing a lyric preview and a Codex task completion alert" />',
  "og:image:alt"
);

enHtml = mustReplace(
  enHtml,
  '<meta name="twitter:title" content="Shima 島 — Windows 上的开源灵动岛" />',
  '<meta name="twitter:title" content="Shima — An open-source Dynamic Island for Windows" />',
  "twitter:title"
);

enHtml = mustReplace(
  enHtml,
  '<meta name="twitter:description" content="Shima 是 Windows 10 和 11 上的免费开源灵动岛。拖动进度条预览双语歌词，查看蓝牙电量、Antigravity 和 Codex 并行任务，闲置时自动贴边。" />',
  '<meta name="twitter:description" content="Shima is a free, open-source Dynamic Island for Windows 10 and 11. Preview lyrics as you scrub, see Bluetooth alerts and track Antigravity and Codex tasks side by side." />',
  "twitter:description"
);

// 4. Replace JSON-LD block with English version
const enJsonLd = {
  "@context": "https://schema.org",
  "@graph": [
    {
      "@type": "SoftwareApplication",
      name: "Shima 島",
      alternateName: ["Shima", "Shima Dynamic Island"],
      description: "Shima is a free, open-source Dynamic Island for Windows 10 and 11. Preview lyrics as you scrub, see Bluetooth alerts and track Antigravity and Codex tasks side by side.",
      applicationCategory: "UtilitiesApplication",
      operatingSystem: "Windows 10 (1809+), Windows 11 (x64)",
      softwareVersion: JSON.parse(fs.readFileSync(path.join(repoRoot, "site", "update.json"), "utf8")).version,
      license: "https://opensource.org/licenses/MIT",
      isAccessibleForFree: true,
      inLanguage: ["en", "zh-CN"],
      url: "https://shima.miruku.tech/",
      downloadUrl: "https://shima.miruku.tech/download/latest/Shima-Setup.exe",
      codeRepository: "https://github.com/Miruku-H/Shima",
      image: "https://shima.miruku.tech/v210/og-card-en.png?v=210",
      author: {
        "@type": "Person",
        name: "Miruku-H",
        url: "https://github.com/Miruku-H",
      },
      offers: {
        "@type": "Offer",
        price: "0",
        priceCurrency: "USD",
      },
      featureList: [
        "Lyric previews, per-player timing, bilingual lyrics and six stained-glass interludes",
        "AirPods battery levels and playback that pauses when you take an earbud out",
        "Antigravity and Codex quota, context usage, parallel tasks and alerts",
        "Encrypted clipboard text and a temporary file shelf",
        "Auto-hide, Bluetooth alerts, scheduled chimes and handwritten greetings",
        "Adaptive themes, multiple displays, and full-screen settings",
      ],
    },
    {
      "@type": "FAQPage",
      mainEntity: Object.keys(ZH).filter(key => /^fq\d+$/.test(key)).map(key => key.slice(2)).map((index) => ({
        "@type": "Question",
        name: EN[`fq${index}`],
        acceptedAnswer: {
          "@type": "Answer",
          text: EN[`fa${index}`].replaceAll("&amp;", "&"),
        },
      })),
    },
  ],
};

const jsonLdBlockRe = /<!-- __JSONLD_START__ -->[\s\S]*?<!-- __JSONLD_END__ -->/;
if (!jsonLdBlockRe.test(enHtml)) throw new Error("Missing JSON-LD markers");
enHtml = enHtml.replace(
  jsonLdBlockRe,
  `<!-- __JSONLD_START__ -->\n    <script type="application/ld+json">\n${JSON.stringify(enJsonLd, null, 2)
    .split("\n")
    .map((l) => "      " + l)
    .join("\n")}\n    </script>\n    <!-- __JSONLD_END__ -->`
);

// 5. Language switch button initial pressed state
enHtml = mustReplace(
  enHtml,
  `<div class="x-lang" id="lang-switch" data-l="zh" role="group" aria-label="Language">\n            <span class="x-lang__thumb" aria-hidden="true"></span>\n            <button type="button" id="lang-en" aria-pressed="false">EN</button>\n            <button type="button" id="lang-zh" aria-pressed="true">中文</button>\n          </div>`,
  `<div class="x-lang" id="lang-switch" data-l="en" role="group" aria-label="Language">\n            <span class="x-lang__thumb" aria-hidden="true"></span>\n            <button type="button" id="lang-en" aria-pressed="true">EN</button>\n            <button type="button" id="lang-zh" aria-pressed="false">中文</button>\n          </div>`,
  "lang-switch toggle"
);

// 6. Localize static image alt texts and sim-agy button
const altPairs = [
  ['src="/v210/seek16-zh-dark.png"', 'src="/v210/seek16-en-dark.png"'],
  ['alt="预览第 16 秒的歌词"', 'alt="Lyric preview at 16 seconds"'],
  ['aria-label="上一个功能"', 'aria-label="Previous feature"'],
  ['aria-label="下一个功能"', 'aria-label="Next feature"'],
  ['aria-label="更多设置"', 'aria-label="Explore more settings"'],
  ['src="/codex-dark-zh.png?v=210"', 'src="/codex-dark-en.png?v=210"'],
  ['alt="Codex 额度与重置时间"', 'alt="Codex quota and reset times"'],
  [
    'alt="海岛上的双塔教堂，白昼映在清澈浅滩，夜晚银河横过海面"',
    'alt="A twin-spired island cathedral above sunlit shallows by day and beneath the Milky Way at night"',
  ],
  ['alt="深色音乐岛的播放、音量与输出切换"', 'alt="Dark music island with playback, volume and output controls"'],
  ['alt="浅色音乐岛的播放、音量与输出切换"', 'alt="Light music island with playback, volume and output controls"'],
  ['alt="收起态实时双语歌词与光学居中"', 'alt="Optically centered compact pill with live bilingual lyrics"'],
  ['alt="浅色岛双语歌词与六段频谱"', 'alt="Light island with bilingual lyrics and a six-band spectrum"'],
  ['alt="间奏等待时的十二瓣玫瑰彩窗"', 'alt="Twelve-petal stained-glass rose window during song interludes"'],
  ['alt="从间奏彩窗返回歌词的过渡动画"', 'alt="Transition from the stained-glass dial back to lyrics"'],
  ['alt="后台听歌右侧 32×32 律动小球"', 'alt="Detached 32x32 background music spectrum orb beside adaptive white clock"'],
  ['alt="AirPods 开盖弹窗，左右耳与充电盒电量"', 'alt="AirPods open-case popup showing left, right and case battery"'],
  ['alt="Antigravity 双池额度卡片"', 'alt="Antigravity dual-pool quota card"'],
  ['alt="Antigravity 上下文窗口与任务清单进度（深色岛）"', 'alt="Antigravity context window usage &amp; task checklist progress (dark island)"'],
  ['alt="Antigravity 上下文窗口与任务清单进度（浅色岛）"', 'alt="Antigravity context window usage &amp; task checklist progress (light island)"'],
  ['src="/settings-general-zh.png?v=210"', 'src="/settings-general-en.png?v=210"'],
  ['alt="剪贴板历史卡片"', 'alt="Clipboard history card"'],
  ['alt="文件中转站"', 'alt="Temporary file shelf"'],
  ['alt="分体隐私指示点"', 'alt="Separate camera, microphone and location privacy dots"'],
  ['alt="展开时钟，秒数与本地 UTC 系统时区"', 'alt="Expanded clock showing live seconds and Windows UTC time zone"'],
  ['alt="一键省电"', 'alt="One-tap battery power saver"'],
  ['alt="天气与降水图表"', 'alt="Weather and rain forecast chart"'],
  ['alt="深色背景上的白色胶囊"', 'alt="White capsule adapting to a dark desktop background"'],
  ['alt="G3 圆角曲率构成示意"', 'alt="G3 continuous-curvature corner geometry diagram"'],
  ['alt="胶囊展开为卡片的逐帧形变"', 'alt="Frame-by-frame morphing from capsule to expanded card"'],
  ['alt="Shima 设置中心，常规页"', 'alt="Shima Settings center general tab"'],
  ['aria-label="六款间奏彩窗动画"', 'aria-label="Six stained-glass interlude animations"'],
  ['id="sim-agy">模拟运行任务</button>', 'id="sim-agy">Simulate a task</button>'],
];
for (const [a, b] of altPairs) {
  enHtml = mustReplace(enHtml, a, b, `alt/label ${a.slice(0, 30)}`);
}

// Localized Windows captures are served in the right language even without JavaScript.
enHtml = enHtml.replace(/data-capture="([\w-]+)" src="\/\1\.png\?v=210"/g,
  'data-capture="$1" src="/v210/en-$1.png?v=210"');
enHtml = enHtml.replaceAll("https://shima.miruku.tech/og-card.png?v=210", "https://shima.miruku.tech/v210/og-card-en.png?v=210");

for (const [, name] of src.matchAll(/data-capture="([\w-]+)"/g)) {
  for (const [page, file] of [[src, name], [enHtml, "v210/en-" + name]]) {
    if (!page.includes('data-capture="' + name + '" src="/' + file + '.png?') ||
        !fs.existsSync(path.join(repoRoot, "site", file + ".png"))) {
      throw new Error("Missing localized screenshot: " + file);
    }
  }
}

// 6b. Convert static Chinese release date(s) inside <span data-date> to English for crawlers
const EN_MONTHS = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"];
let dateConverted = 0;
enHtml = enHtml.replace(
  /<span data-date>(\d{4})\s*年\s*(\d{1,2})\s*月\s*(\d{1,2})\s*日<\/span>/g,
  (_, year, month, day) => {
    const mIdx = Number(month) - 1;
    if (mIdx < 0 || mIdx > 11) throw new Error(`Invalid Chinese month in data-date: ${month}`);
    dateConverted++;
    return `<span data-date>${EN_MONTHS[mIdx]} ${Number(day)}, ${year}</span>`;
  }
);
if (dateConverted === 0) {
  throw new Error("Missing expected Chinese <span data-date>YYYY 年 M 月 D 日</span> to localize for English");
}

// 7. Embed pre-captured ZH dictionary so clicking 中文 on /en/ restores Chinese verbatim
const zhInitRe = /\/\* __ZH_INIT_START__ \*\/[\s\S]*?\/\* __ZH_INIT_END__ \*\//;
if (!zhInitRe.test(enHtml)) throw new Error("Missing __ZH_INIT__ markers");
const safeZhJson = JSON.stringify(ZH).replace(/<\/script>/gi, "<\\/script>");
enHtml = enHtml.replace(
  zhInitRe,
  `/* __ZH_INIT_START__ */\n        var ZH = ${safeZhJson};\n        var stEl = $("#statement-text");\n        /* __ZH_INIT_END__ */`
);

fs.mkdirSync(enDir, { recursive: true });
const outHtml = eol === "\r\n" ? enHtml.replace(/\n/g, "\r\n") : enHtml;
const outNorm = outHtml.replace(/\r\n/g, "\n");
if (process.argv.includes("--check")) {
  for (const target of [rootEnPath, enCompatPath]) {
    if (!fs.existsSync(target) || fs.readFileSync(target, "utf8").replace(/\r\n/g, "\n") !== outNorm) {
      throw new Error(`English page is out of date: ${target}`);
    }
  }
} else {
  fs.writeFileSync(rootEnPath, outHtml, "utf8");
  fs.writeFileSync(enCompatPath, outHtml, "utf8");
}
console.log(
  `Generated ${rootEnPath} & ${enCompatPath} (${Buffer.byteLength(outHtml, "utf8")} bytes, ${Object.keys(ZH).length} i18n keys synced).`
);
