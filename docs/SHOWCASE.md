# Shima preview assets

The README and website share the files in `site/native/`. The island itself comes from the Windows client. The page uses the images as controls and switches between captured states. Volume, playback position, files, account data and times are fixed samples.

## Sources

- The capture baseline is Shima 2.0.1, commit `3c2a454`. Both public surfaces use the same client build.
- [ShowcaseShotsExporter](../tools/WeatherProbe/ShowcaseShotsExporter.cs) sets up a real WPF `IslandWindow` with demo providers and a temporary shelf. The gallery uses additional samples from the same setup. The standard `--showcase-shots` command exports the contact sheets and still images, not the entire set of animations.
- [PluginProbe](../tools/PluginProbe/IslandTests.cs) supplies the Codex card and compact view via `--shots`. Only the structured demo account is used.
- The cover's landscape is artwork. Its three island states are embedded PNGs from the same capture set.

## Handwritten greetings

Run `dotnet run --project tools/WeatherProbe -c Release -- --greeting-shots <output-directory>` on Windows. For the hero, package each surface's 150 numbered `intro-` frames into a one-play APNG at 30 fps. Use frame 140 for its still. This plays the client's hello and 你好 phases in five seconds before the existing tour starts. The numbered `boot-` frames sample the sign-in pen clock at 30 fps. The unnumbered files show the finished greetings.

## Checking size transitions

The two `surface-*.png` files are unmodified frame 000 of the dark and light welcome captures. The site slices this blank surface behind the recordings during a size change. Keep the transparent margin and the 572 × 132 canvas when refreshing these files. At rest only the destination capture remains.

Check the hero clock → player and the compact clock → weather → compact clock in the system demo. Sample the capture button's width and height on animation frames. Expect intermediate sizes in both directions, a small overshoot when space permits, then a stable size and a single image. Test fast reversals, mobile width, transparent gaps around detached controls and reduced motion. With reduced motion the destination should appear directly. Check the handwriting and automatic tour after a fresh load.

## Updating an island

Render the relevant client view at 192 DPI with synthetic data. For motion, step the client's rendering loop and save the frames, including both light and dark surfaces when supported. Keep individual frames at their captured aspect ratio. When packaging an APNG, pad to a common transparent canvas and retain the original pixels. Use the matching static PNG for reduced motion. Compare the decoded frames with the source captures.

The site controls are in [native-showcase.js](../site/native-showcase.js). The desktop wallpaper, controls outside the island and image placement belong to the page. Keep text, corners, icons, charts, lyrics and effects inside the island in the Windows render. Add a capture for a new state before exposing it as a control.

Update [the Chinese page](../site/zh/index.html) first. Run `node tools/sync-site-en.mjs` and `node tools/sync-site-en.mjs --check` to keep both English entry points in sync. Check both READMEs, the home demo, the six feature sections, all six rose designs and their exits on desktop and mobile.
