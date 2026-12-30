# Reminders for Windows website

[remindersforwindows.paulsavvas.com](https://remindersforwindows.paulsavvas.com/)
uses Astro, Bun, and the Vercel adapter. The site and the Windows application
build independently from the same checkout.

## Develop locally

Use [Bun](https://bun.sh/) 1.4.x. The exact version used in CI is pinned in
[package.json](package.json). From the repository root, run

```sh
cd website
bun install --frozen-lockfile
bun run dev
```

Open the local URL printed by Astro. Run the following checks from `website/`
before submitting a change.

```sh
bun run check
bun run build
```

The [Website workflow](../.github/workflows/website.yml) runs these checks for
changes to the site or its shared files. The build produces a Vercel function
for the homepage and changelog and static files under `.vercel/output/static/`.

## Deploy on Vercel

Use the existing Vercel project to keep its domains and deployment history.
Connect it to `Psavvas/Reminders-for-Windows` with production branch `main`.
Set **Root Directory** to `website`, enable **Include source files outside of
the Root Directory in the Build Step**, and select the **Astro** preset.
[vercel.json](vercel.json) configures the install command, build command, and Bun
runtime. Make sure builds also run when the shared files below change.

No environment variables are required. Set `SITE_URL` to the public HTTPS URL
to override Vercel's production URL for canonical links. If anonymous GitHub API
limits become a problem, set `GITHUB_TOKEN` on the server with read access to
public release metadata.

## Shared files

- The build renders [PRIVACY.md](../PRIVACY.md) at `/privacy/` and
  [LEGAL.md](../LEGAL.md) at `/legal/`. Both pages work without a GitHub request.
- The build serves the [WinUI icon](../src/Reminders.WinUI/Assets/icon-v2.png)
  at `/reminders-icon.png`.

Edit these originals and rebuild the site to publish changes.

## Release updates

Publish a stable [GitHub release](https://github.com/Psavvas/Reminders-for-Windows/releases)
with the [expected asset names](../docs/ci.md). The homepage links to the latest
x64 and ARM64 installers and portable ZIPs. The changelog lists up to 12 recent
stable releases. Drafts and prereleases are excluded.

Vercel caches successful responses for 10 minutes and refreshes them in the
background on subsequent visits. Publishing a release requires no site rebuild.
If the GitHub API is unavailable, both pages link to GitHub Releases.

## Screenshots and assets

The gallery shows [v1.6.0](https://github.com/Psavvas/Reminders-for-Windows/releases/tag/v1.6.0)
in demo mode with custom sample data for a trip to Lisbon, work, and home.
To refresh it on Windows, run `Reminders.exe --demo`, dismiss the demo banner,
and set up sample reminders with subtasks, tags, and recurring due dates.
Capture Today, Calendar, Upcoming, Task details, and New reminder in the Windows
layout in light mode. Use the Apple-style layout in dark mode for All.

Save the app windows as PNGs in [public/previews/](public/previews/) at
1406 × 813 and 536 × 728, using the `-compact` suffix for narrow windows.
Keep the window title bar and leave out the desktop. Check the dimensions and alt text in
[ReminderPreview.astro](src/components/ReminderPreview.astro).

The Microsoft Store badge comes from the
[Microsoft PowerToys repository](https://github.com/microsoft/PowerToys/blob/5978d89540f19caa708bf30a3c0511e7a1c88d34/doc/images/readme/StoreBadge-dark.png).
