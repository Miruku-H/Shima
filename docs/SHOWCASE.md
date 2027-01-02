# Shima preview assets

The README and website share the recordings in `site/native/` and [site/v210](../site/v210). The island itself comes from the Windows client. The page uses the images as controls and switches between captured states. Volume, playback position, files, account data and times are fixed samples.

## Sources

- Shima 2.1.0 supplies the release tour, localized screenshots and settings details. The existing 2.0.1 playback and stained-glass recordings remain available. The high-refresh recordings and expand/collapse animations use the real WPF `IslandWindow` springs and views with synthetic inputs.
- [ShowcaseShotsExporter](../tools/WeatherProbe/ShowcaseShotsExporter.cs) and [ShowcaseMotionExporter](../tools/WeatherProbe/ShowcaseMotionExporter.cs) set up a real WPF `IslandWindow` with demo providers and a temporary shelf. Run `dotnet run --project tools/WeatherProbe -c Release -- --showcase-motion <output-directory> <repo-root>` on Windows to deterministically capture top-anchored 120 Hz / 60 Hz expand, collapse, resize and popover sequences directly from WPF (`ConfigureFeel` asymmetric springs, `BackEase` toolbar and context preview).
- [PluginProbe](../tools/PluginProbe/IslandTests.cs) supplies the Codex card and compact view via `--shots`. Only the structured demo account is used.
- The cover's landscape is artwork. The two language versions cycle through a handwritten greeting, lyrics, stained glass, the clock and a mixed task capsule. The APNGs under [motion](../site/v210/motion) have a still for each language and surface.

## Handwritten greetings

Run `dotnet run --project tools/WeatherProbe -c Release -- --greeting-shots <output-directory>` on Windows. For a static reference use frame 140. For high-refresh playback, sample the same welcome path at 600 evenly spaced positions, starting at 1.15 s with a 0.0125 s step. This plays the client's hello and 你好 phases in five seconds before the existing tour starts. The numbered `boot-` frames sample the sign-in pen clock at 30 fps. The unnumbered files show the finished greetings.

## High-refresh previews

The site plays the 120 Hz recordings in `site/native/flow/` for visible demos. The gallery can prefetch its first WebM near the viewport unless reduced motion or data saving is enabled. Each small WebP strip holds the changed area of consecutive WPF frames. The matching base sets the final dimensions. Sample by elapsed time and copy pixels without stretching. Keep the 6-band, 6-second spectrum loop and the 36-band stained-glass inputs separate. The silent transparent WebM clips use one continuous take per design, with the lyric return starting at 4.5 seconds. Verify the end frame of every design and the static fallback.

Test the gallery with a delayed WebM. A still should be visible while loading. Repeated exit clicks must share the pending download and seek to the lyric transition once it decodes. Block the video, manually select a design, enable cycling and check that the next poster appears. In the hero, scroll away during the exit and return. Both the lyrics and the inactive interlude button should be visible.

The two READMEs use looping APNGs with 60 Hz motion samples, longer holds for readability, and separate reduced-motion posters. Transition frames between recorded states are composited from those captures. The SVG cover uses the same spectrum samples. Test actual motion, dimensions and alpha after encoding. Check both language pages at desktop and phone widths and ensure the rose buttons stay inside the viewport.

The local WOFF2 files include Latin fonts and Chinese subsets. Refresh the Noto Serif SC and Noto Sans SC subsets when new characters appear. Keep the matching license notices under `site/fonts/`.

## Checking size transitions

The two `surface-*.png` files are unmodified frame 000 of the dark and light welcome captures. The site slices this blank surface behind the recordings during a size change. Keep the transparent margin and the 572 × 132 canvas when refreshing these files. At rest only the destination capture remains.

Check the hero clock → player and the compact clock → weather → compact clock in the system demo. Sample the capture button's width and height on animation frames. Expect intermediate sizes in both directions, a small overshoot when space permits, then a stable size and a single image. Test fast reversals, mobile width, transparent gaps around detached controls and reduced motion. With reduced motion the destination should appear directly. Check the handwriting and automatic tour after a fresh load.

## Release tour

[showcase.js](../site/v210/showcase.js) selects a real client frame for each control. Use the links in both READMEs to check every scene on a cold load. Check all eight slider stops, six mixed tasks (three Antigravity and three Codex), four separate Codex rows, the compact pair, the cross-view music-reactive task orb (`music-orb`), the hidden account privacy card (`codex-hidden`), both player icons (`apple-seek` / `netease-seek`), the NetEase lyric candidate picker (`lyric-versions`), long-intro water ripples (`intro-ripple`), the edge handle, all five AI alert states (Codex input, done, interrupted, error, plus Antigravity run ended), chime options and redesigned USB / Wi-Fi alerts (`system-alerts`, `usb-in`, `usb-out`, `wifi-on`, `wifi-off`), greetings, welcome pages and new-install choices. Check the settings detail selector (including `lyric-versions`, `detail-codex-hidden` and `detail-diagnostics`) and zoom with the keyboard. Switch language and theme while a scene is open. Make sure the active controls and screenshots agree. Use only synthetic data.

Refreshed `site/native/` captures include the 2.1.0 USB right-split capsule (`usb-dark.png` / `usb-light.png`), weather cards and rain forecast with bottom Open-Meteo · OpenStreetMap attribution (`weather-dark.png`, `weather-light.png`, `rain.png`, `rain-motion.png`), and the English-UI Antigravity context/task progress recording for `README.en.md`.

## Updating an island

Render the relevant client view at 192 DPI with synthetic data. For motion, step the client's rendering loop and save the frames, including both light and dark surfaces when supported. Keep individual frames at their captured aspect ratio. When packaging an APNG, pad to a common transparent canvas and retain the original pixels. Use the matching static PNG for reduced motion. Compare the decoded frames with the source captures.

The site controls are in [native-showcase.js](../site/native-showcase.js). The desktop wallpaper, controls outside the island and image placement belong to the page. Keep text, corners, icons, charts, lyrics and effects inside the island in the Windows render. Add a capture for a new state before exposing it as a control.

Update [the Chinese page](../site/zh/index.html) first. Run `node tools/sync-site-en.mjs` and `node tools/sync-site-en.mjs --check` to keep both English entry points in sync. Check both READMEs, the home demo, the six feature sections, all six rose designs and their exits on desktop and mobile.
