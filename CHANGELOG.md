# se-aurora changelog

## 1.3.7 — 2026-12-28

- Fix the plugin failing to compile on Pulsar 2.5, which now compiles plugins against Anomaly's assembly: the settings color helpers were found twice.

## 1.3.6 — 2026-12-23

- Fix a freeze on Vulkan when the aurora is enabled, disabled or recolored. The game thread and Anomaly's pass callback both pushed textures, uniforms and the pass switch; since SE-Vulkan submits frames on its own thread, the two could wait on each other's locks forever. Only the pass callback pushes now, as on DX11.

## 1.3.5 — 2026-12-09

- Declare Anomaly owned-product demand (velocity, depth, Hi-Z, history, reactive mask) while enabled and release it on disposal, so Anomaly can skip producers nobody needs; older Anomaly hosts keep their existing behavior.

## 1.3.4 — 2026-10-24

- Read animation time from Anomaly RenderClock.FrameSeconds on both renderers.
- Retain the previous fallback for older hosts without consulting DX11 renderer state on Vulkan.

## 1.3.3 — 2026-10-23

- Prepare renderer uniforms through portable Anomaly callbacks.
- Skip DX11 clock discovery on pending/Vulkan routes; keep guest animation static pending a neutral host clock and extend route-isolation regressions.

## 1.3.2 — 2026-10-15

- Report settings-disabled, missing atmospheric planet, daylight, distance fade, pending noise, and submitted states instead of a generic snapshot message.
- Update catalog fixtures to the CPU-image publication contract and exercise visibility gates, upload-failure recovery, device-end cleanup, and nested device-loss classification on both runtimes.

## 1.3.1 — 2026-10-14

- Add a renderer-aware status dialog and independently retried Status page shared by Pulsar configuration and Rich HUD.
- Expose renderer and terminal-registration health in aurora diagnostics.
- Normalize deployment paths and pass the configured Pulsar directory to deployment; replace empty Publicizer access grants with declared game assembly names.

## 1.3.0 — previous release

Release 1.3.0 guest scene and shared textures

Version: 1.2.2 -> 1.3.0 (minor).

Changelog:
- Read camera, sun, and frame time from Anomaly's scene view on the guest bus, and from the Keen render assembly on DX11.
- Drop the DX11-only texture owner from the core plugin so aurora art publishes through the shared catalog.
- Keep the AfterAtmosphere program on the shared bus for both renderers.

Co-authored-by: Cursor <cursoragent@cursor.com>
