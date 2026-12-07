# Project Website

[PowerShell Analyzer on GitHub Pages](https://klumsy.github.io/PowerShellAnalyzer26/) serves `index.html`, `site.css`, and `screenshots/` from the `docs/` directory on `main`. It uses no site generator or JavaScript dependencies. The `.nojekyll` file tells Pages to serve the files as-is.

- The site and the repository README share the same gallery files. The current results, XML, and chart captures come from `ReleaseGalleryUiTests` using the Fleet Briefing demo; `AboutWindowUiTests` captures the About screen. Both render the app offscreen and save PNGs under `Agentworking/UiSnapshots/`.
- For a new release, update the version and download links in `index.html`, the README, and the new release guide. Keep older release guides pinned to their release tags.
- Package and verify the ZIPs using the [release verification guide](release-verification.md). Download links are pinned to the tag so the site never silently redirects to a different version.

To preview locally without GitHub, serve this directory with any static HTTP server and open its root page. Check the gallery at both desktop and narrow widths and make sure the links resolve under the repository's Pages subpath.
