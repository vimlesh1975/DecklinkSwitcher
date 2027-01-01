# DecklinkSwitcher — Operator Manual

## 1. Overview
**DecklinkSwitcher** is a live video & audio production switcher for Windows supporting Blackmagic DeckLink SDI/HDMI I/O, desktop/webcam capture, local media, YouTube Live, HTML/web pages, NDI, SRT, multi-box picture-in-picture scenes, overlays, and live streaming/recording.

---

## 2. Quick Start
1. **Launch** the latest `DecklinkSwitcher_*.exe` from `bin\Release\net10.0-windows\win-x64\`. A **`● LIVE PRODUCTION`** startup splash screen appears while hardware and sources initialize (and a **`● SHUTTING DOWN`** splash screen appears when closing).
2. **Automatic Startup & Collapsible `⚙ DECKLINK I/O` Panel**:
   - DecklinkSwitcher **auto-starts on launch** with your saved DeckLink I/O (or software-only `None`) so the switcher panel is live immediately without clicking a start button.
   - Click the **`⚙ DECKLINK I/O`** header (or `▾`/`▸`) to expand or collapse hardware port selectors:
     - Under **OUT**, choose your **DeckLink Output** device (or `None` for Software Mode), select **Output Video Format** (`1080i 50/59.94`, `1080p 25/29.97/30/50/59.94/60`, `720p 50/59.94`, `PAL`, `NTSC`), and optionally check **`SDI Fill + Key (CG Alpha)`**. The software frame clock, 48 kHz audio cadence (including exact 5-frame NTSC cadences), NDI/OMT/UDP/HLS frame rates, and FFmpeg recording profiles automatically adapt to the chosen format, with atomic A/V frame scheduling and non-blocking per-output workers.
     - Under **IN1 / IN2 / IN3**, map physical DeckLink inputs and formats (`Auto (Detect)`, `1080i50`, `1080p25`, etc.).
     - Click **Apply DeckLink Settings** only when you change SDI ports or formats.
3. **Customizable Collapsible Workspace**:
   - Collapse or expand **⚙ DECKLINK I/O**, the left **CG / LOGO OVERLAYS** tab group (`◂` / `▸ CG / LOGO`), the **Tools** strip (`◂` / `Tools ▸`), and the **✦ DSK OVERLAYS** 2-row bar (`▾` / `▸`).
   - Click **`✕`** on any input source tile or output card to hide unused items, and restore them individually or all at once from **`+ Add Source ▾`** or **`+ Add Output ▾`**. All panel states and hidden items persist across restarts.
4. Click any **Source Tile** (or use number keys **`1–0`** when **`1–0 Number Key Source Shortcuts`** is checked):
   - When **`Preview (PVW) Bus Mode`** is checked (default), clicking a source cues it to the green **PREVIEW (PVW)** monitor; press **`TAKE`**, **`AUTO`**, **`Spacebar`**, or double-click PVW to transition **PVW → PGM**.
   - Uncheck **`Preview (PVW) Bus Mode`** to switch sources directly to **Program (PGM)** on click. Offline or no-signal sources are protected and cannot be cut to PGM.

---

## 3. Preview (PVW), Program (PGM), DSK Preview & Transitions
- **Dual PVW | PGM Monitors (`360×202`)**:
  - **`● PVW`** (green border) shows the cued next source and its `#` number (matching visible source numbers `1, 2, 3...` across the App, Web Remote, Voice Commands, and Multiviewer), with green tally on the cued tile.
  - **`DSK→PVW` Confidence Preview & `⊞` Safe Guides**: Toggle **`DSK→PVW`** in the PVW header to stage any DSK or Local CG page onto PVW before hitting PGM. Clicking an **OFF** DSK stages it to go **ON** (**cyan** `PVW: ...`, previewed live over PVW); clicking an **ON AIR** DSK stages it to go **OFF** (**amber** `OUT: ...`). Press **`▶ TAKE DSK`** to apply all staged IN/OUT changes to PGM, **`CLR`** to cancel without touching PGM, or check **`TIE`** to execute staged DSKs automatically on your next **`TAKE`** / **`AUTO`** camera transition. Toggle **`⊞`** for Action-Safe (90%) and Title-Safe (80%) guides on PVW.
  - **`● PROGRAM (PGM)`** (red border) shows the live composited output with all active DSKs/overlays, L/R peak meters, and Master `VOL` fader.
  - **`TAKE`** performs an instant Cut from PVW → PGM; **`AUTO`** (or **`Spacebar`**) runs the currently selected transition (`Cut`, `Mix`, `Wipe`, `Box Out`, or `Stinger`). Both perform a broadcast A/B flip-flop, moving the previous PGM source into PVW.
- **Transition Selector** (below PGM preview, beside the duration box `0.1s` – `10.0s`):
  - **`Cut`**: Instant switch to the selected source.
  - **`Mix`**: Smooth cross-dissolve video transition + synchronized **AFV audio crossfade**.
  - **`Wipe L→R` / `Wipe R→L` / `Wipe T→B` / `Wipe B→T` / `Box Out`**: Directional and center-expanding broadcast wipes (rendered in both the in-app PGM preview and 1080p DeckLink, Fullscreen, Stream, Record, NDI, and SRT outputs).
  - **`Stinger`**: Plays an alpha-keyed PNG/image sequence folder (`📁`), an alpha-capable video stinger (`.mov`, `.webm`, `.gif`), or a procedurally generated stinger (**`✨ Generate Brand Wipe Stinger...`** — Diagonal Swish, Double Bar Wipe, or Center Split Burst with custom brand colors and center text). Configure **Cut-Point (`25%–75%`)** and optional **Audio Whoosh** SFX (`🔇 Remove Audio Whoosh`).
  - **`Merge (Fly)`**: Animated Multi-Box transition (ATEM SuperSource / vMix Merge style). Switching between **Multi-Box** scenes — or from any full-screen source into a **Multi-Box** — smoothly flies, resizes, and morphs matching sources into their new box slots while entering/exiting boxes glide cleanly from/to the nearest screen edge (falling back to a smooth Mix dissolve between non-Multi-Box sources).
- **Fullscreen Preview**:
  - Click **`⛶ Fullscreen`**, **double-click** the PGM preview box, or press **`F11`** to send a crisp `1920×1080` program feed (including all overlays) to a secondary monitor (or the current display if only one monitor is connected).
  - Press **`ESC`**, **`F11`**, **double-click** the fullscreen window, or click **`✕ Exit Fullscreen`** to exit.
- **ATEM-Style Multiviewer (`☷ Multiview` / `F12`)**:
  - Click **`☷ Multiview`** (or press **`F12`**) to open a dedicated Multiviewer (borderless fullscreen on a secondary monitor if connected, or resizable window on single-display setups; double-click toggles fullscreen, `ESC`/`F12` closes).
  - Displays output status badges, live clock, large **PREVIEW (PVW)** (green border, double-click for `TAKE`) & **PROGRAM (PGM)** (red border, all overlays + L/R meters), and a clickable numbered source grid with Red/Green tally borders (`Spacebar` triggers `AUTO`).
- **● ON AIR (PGM) Indicator & Source Numbers** (below **LOGO OVERLAY**): Shows the currently active Program source name alongside a large source number digit on the right (matching the large source number badge `1`, `2`, ... on each tile). When a **Multi-Box** scene is on air, it also lists the enabled box sources underneath (`Boxes: ...`). Below the card, check **`1–0 Number Key Source Shortcuts`** to switch sources `1–10` using keyboard number keys.

---

## 4. Built-In Sources
| Source | Controls & Notes |
|---|---|
| **DeckLink Inputs** | Auto-detected SDI/HDMI inputs with live preview, L/R audio meters, gain slider, and `AFV / ON / OFF`. |
| **Screen Capture** | Captures connected monitors at 25 fps. Works both on PGM and inside Multi-Box scenes. |
| **Webcam** | USB / UVC cameras & HDMI capture dongles with live preview, per-webcam **Audio Device** dropdown (with smart auto-matching), L/R meters, gain slider, and `AFV / ON / OFF`. |
| **Local Video (Media)** | `Select File`, **`Playlist (N)`** multi-clip queue (`All Files (*.*)`, `▲`/`▼` reorder, `Auto-Advance`), `⏮` / `⏭` clip stepping, clip index badge (`1/N`), live `-mm:ss` remaining countdown (amber `<10s`, red `<5s`), 5-second image playback, `Cue`, unified `Pause / Resume`, `Stop`, `Loop`, seek slider, persistent play state/position, L/R meters, gain slider + `%` label, `AFV / ON / OFF`. |
| **Microphone** | Dedicated tile next to System Audio with a live-refreshed capture device dropdown (`None` + Windows mics / USB Audio 2.0 interfaces), L/R meters, gain slider, `ON / OFF`. |
| **YouTube Live / Video** | Paste YouTube URL, click `Connect` / `Stop`, gain slider + `%` label, `AFV / ON / OFF`. Automatic PTS-based A/V lip-sync (`libvlc_clock`), and auto-connects on startup if a URL is saved. |
| **SRT Input** | Full **SRT Settings** (**Mode** `Caller`/`Listener`, **Port**, **Host / IP**, **Latency (ms)**, **Stream ID**, **Passphrase**, auto-built **SRT URL**), `Connect` / `Stop`, L/R meters, gain slider + `%` label, `AFV / ON / OFF`. |
| **HTML / Web Source** | Enter URL or local `.html` file (runs at 60 fps by default), `Load` / `Stop`, `AFV / ON / OFF` mute control. |
| **NDI Source** | Scan network NDI sources (including local **NDI Out**), select & `Connect` / `Stop`, gain slider + `%` label, `AFV / ON / OFF`. |
| **Color Bars & Matte** | Built-in `1080p` SMPTE Color Bars (with `-20 dBFS` 1 kHz tone when audio is active) and **Matte Color** with a 2×5 **Color Swatch Grid** (9 presets + **`...`** custom RGB color picker). |

---

## 5. Dynamic Sources (`+ Add Source ▾`)
Click **`+ Add Source ▾`** at the top-right of the Source Panel to add extra independent sources at any time:
- **`🎨 Matte Color`**: Pick any custom solid color via the color swatch or **Pick Color** button.
- **`🌐 HTML / Web Page`**: Independent offscreen browser source (60 fps) with URL bar, `Load / Stop`, and `AFV / ON / OFF` audio control.
- **`▶ YouTube Live / Video`**: Independent YouTube player with L/R meters, gain slider, `Connect / Stop`, automatic PTS-based A/V sync, `AFV / ON / OFF`, and automatic startup reconnect when a URL is saved.
- **`📡 NDI Source`**: Independent NDI receiver with `🔍` network scan, `Connect / Stop`, gain slider + `%` label, and `AFV / ON / OFF`.
- **`🪟 Window Capture (WGC)`**: Captures a single application window (PowerPoint, browser, etc.) via Windows Graphics Capture — continues capturing cleanly even when other windows cover it, with an optional **Capture Mouse Cursor** toggle.
- **`✂ Screen Region (Desktop ROI)`**: Click **✂ Select Area** to drag a rubber-band rectangle across any monitor (`ESC` to cancel) and capture just that region at 1080p25, with **Cursor** and **Keep Aspect** toggles.
- **`🔍 Input / Camera ROI (Digital Zoom)`**: Click **🔍 Edit ROI / Zoom** to pick any existing source (wide camera, NDI, Screen, Window Capture, etc.) and drag/resize a live crop box with **Lock 16:9 Aspect Ratio**, sliders, and quick presets (`Full 1×`, `Center 2×`, `Center 3×`, `Left/Right Half`, quadrants). Add multiple ROI tiles from the same wide camera for independent tight shots.
- **`⚡ Spout2 Source` / `🌐 OMT Source`**: Receive local GPU Spout2 textures or LAN Open Media Transport (OMT) streams with audio and BT.709 color conversion.
- **`📷 Virtual Camera (DirectShow)`**: Captures any installed DirectShow virtual camera (such as `OBS Virtual Camera` or `DeckLink Switcher Virtual Camera`) via FFmpeg `dshow`, with device dropdown, refresh (`↻`), and `Connect / Disconnect`.
- **`📶 SRT Stream`**: Independent SRT receiver with full **SRT Settings** (Caller/Listener, Port, Host/IP, Latency, Stream ID, Passphrase, auto-built URL), `Connect / Stop`, L/R meters, gain slider + `%` label, `AFV / ON / OFF`, and auto-connect on startup.
- **`🎬 Media / Video File`**: Independent VLC media player with `Select File`, **`Playlist (N)`** multi-clip queue (`Auto-Advance`, `⏮`/`⏭`, `1/N` badge, `-mm:ss` countdown, 5s image playback), `Cue`, unified `Pause / Resume` toggle, `Stop`, `Loop`, seek slider, persistent play state/position, L/R meters, gain slider + `%` label, and `AFV / ON / OFF`.
- **`📑 Slide Deck (PPTX / PDF / Images)`**: Built-in presentation source supporting **PowerPoint (`.pptx`, `.ppt`, `.ppsx`, `.odp`)** via supersampled slide export (Microsoft PowerPoint or LibreOffice fallback, cached for instant reload), multi-page **`.pdf`** files (rendered natively via `Windows.Data.Pdf`), and **image folders / image sets** (`.png`, `.jpg`, `.bmp`, `.webp`, `.gif`). Features on-tile `◀` / `▶` controls, **`📄 PDF/PPTX`** quick load with live conversion progress, and **`📑 Slides...`** to open the Presenter Window (Current + Next slide monitors, clickable thumbnail grid, keyboard navigation, **Fit / Fill**, **BG Color**, **Loop**, and **Auto-Advance** timer). Also controllable from a phone via the Web Remote **`📑 Slides`** clicker tab.
- **`⏳ Countdown Slate (Starting Soon)`**: Built-in branded countdown slate supporting **Duration** or **Target Wall-Clock Time (`HH:mm`)**, custom Heading/Subtitle, BG/Accent colors, optional Logo PNG, on-tile `⏸/▶` and `↺` reset controls, and optional **Auto-Take at `00:00`** to automatically switch to a target source when the countdown finishes.
- **`📞 Remote Call (WebRTC)`**: Ingests a remote guest via VDO.Ninja / WebRTC with an automatic 2-way return feed. Select **Return Video** (`PGM` or any input/source) and **Return Audio** (`Mix-Minus` [default], `PGM`, `Follow Return Video`, `None`, `Microphone`, `System Audio`, or any individual source).
- **`🟩 Chroma Key (Green Screen)`**: Live 3-layer green-screen keyer. Click **Edit Key...** to choose Foreground/Background sources on a live preview, pick the key color (or **Pick Color from FG**), tune **Similarity**, **Smoothness**, **Spill**, **Edge Light-Wrap**, optionally layer a transparent **Foreground Desk PNG** in front of keyed talent, adjust **L/R/T/B Crop** sliders, and choose **Audio Follow (AFV)** (`Foreground` [default], `Background`, `Both`, `None`).
- **`▦ Multi-Box Scene`**: Creates an additional Multi-Box scene tile with its own independent layout and **Edit Layout...** window.

### Managing Tiles (Dynamic & Built-In)
- **Rename**: Click **`✎`** (or double-click the title on extra source tiles). Renaming a source automatically updates any Multi-Box layer referencing it.
- **Remove & Restore**: Click **`✕`** on any tile to remove it. Built-in/hardware sources removed with `✕` can be restored individually or all at once under **`— RESTORE REMOVED —`** inside **`+ Add Source ▾`**.
- **Persistence**: All dynamic sources, hidden/restored items, URLs, colors, audio states, and Multi-Box layouts are saved automatically to `%AppData%\DecklinkSwitcher\decklink_switcher_settings.json`.

---

## 6. Multi-Box / Composite Layout Editor
Click **Edit Layout...** on any Multi-Box tile to open the visual layout editor. Editing a Multi-Box scene that is *not* currently on PGM will not disturb the live PGM output.

### Canvas Tools
- **Move / Resize**: Drag any box to reposition it; drag the bottom-right corner handle to resize.
- **Crop Edges**: Switch to **Crop Edges** and drag the yellow `L / T / R / B` handles (up to `98%` per edge). Cropping masks the frame **in-place without stretching** and leaves cropped-out areas blank. Click **Reset** on a row (or **Clear All Crops**) to reset crops to `0%`.

### Layer Controls
- **On**: Enable/disable the box.
- **Z (`▲ / ▼`)**: Reorder layer stacking (front/back).
- **Source**: Choose any DeckLink input, Screen, Webcam, Media, YouTube, HTML, NDI, OMT, Spout2, Color Bars, or dynamically added source. Any per-source **Color Grade** / `.cube` LUT applied to a source automatically carries into Multi-Box layers.
- **Title / Name (use `$$` for loop)**: Enter a participant name/title (or multiple captions separated by `$$`, e.g. `Alex Rivera$$Host & Producer`) to display a lower-third badge inside the bottom-left of that box. The background pill stays visible while only the text wipes in/out left-to-right every **5 seconds** in a continuous loop. Leave blank for no badge.
- **Border & Crop Reset**: Adjust box border thickness (`0–12 px`) or click **Reset** to clear crop edges; all positioning, resizing, and cropping are done visually on the canvas.
- **`+ Add Box` / `✕`**: Dynamically add or remove boxes.
- **Background**: Set the canvas background color (Black, Navy, Broadcast Blue, Slate, Chroma Green, or Custom).

### Quick Layout Presets
- **`✨ Animate Presets (Fly)` & `🎙 Speaker Glow`**: Both checked by default in the Canvas Tool bar — clicking any Standard or Crop preset while live smoothly flies and morphs the boxes into the new layout, and **Speaker Glow** highlights the border (+ live VU strip) of whichever Multi-Box panel's audio source is actively speaking.
- **Standard Presets**: `2-Up Side-by-Side`, `PiP (Main + Corner)`, `3-Box (1 + 2 Side)`, `2×2 Quad`.
- **Crop Presets**:
  - `2-Split (L/R)` / `2-Split (Top/Bot)`: 50/50 split without stretching.
  - `2-Mid (Center Crop)` / `3-Mid (Center Crop)`: Takes the **middle portion** of each camera/source and places them side-by-side with zero distortion.
  - `3-Col Split` / `4-Col Split`: 3 or 4 equal vertical strips across the frame.
  - `Center Box`: Displays only the center portion of a single source.
  - `Clear All Crops`: Resets all crop values to `0%`.

---

## 7. Overlays (Downstream Keyers)
All active overlays composite onto PGM, Fullscreen Preview, DeckLink SDI, Stream, Record, NDI, SRT, and Web Remote:
- **Tabbed CG, Logo & Fill+Key Overlays (Left of PVW/PGM) + DSK Layer Order (`⇅ Order`)**: Switch between **NDI CG**, **OMT CG**, **`R3 CG`**, **HTML CG**, **LOGO**, **`CG`**, and **`FILL+KEY`** (your active overlay tab is automatically remembered across restarts). Click **`⇅ Order`** in the `CG / LOGO OVERLAYS` header to open the live **DSK Layer Order / Priority** window — drag-and-drop all **21 individual DSK layers** (including `FsCg` for wTVision R3 FrameServer plus every widget such as `Breaking`, `Ticker`, `Clock`, `LowerThird`, `Scoreboard`, `Live`, `Location`, `Captions`, `Qr`, `Credits`, `Teleprompter`, `PiP`, `Visualizer`, `NdiCg`, `OmtCg`, `HtmlCg`, `FillKey`, `Logo`, `LocalCg`, `Telestrator`) or use `⤒ Top / ▲ Up / ▼ Down / ⤓ Bottom` and quick presets (`★ Logo Always Top`, `★ Fill+Key On Top`, `★ Local CG On Top`) to control exact stacking priority across **DeckLink SDI**, **BGRA**, **PGM**, and **`DSK→PVW`** with smooth in-place `● ON AIR` indicators.
  - **wTVision R3 FrameServer (`R3 CG`, Input Source & Output)**: Zero-latency, lossless 32-bit BGRA+Alpha local shared-memory integration (`FrameServer R3 output (1)–(4)` or custom channel). Use **`R3 CG`** to composite R3 / Studio CG directly onto PGM (with Connect/Stop, `CG: ON/OFF`, live preview, opacity, and persisted settings), add **`📡 FrameServer (wTVision R3)`** via **`+ Add Source ▾`** as a live switcher tile, and publish 1080p **PGM**, **Clean Feed (No DSK)**, or **Fill + Key (BGRA Alpha CG)** via the **`FRAMESERVER OUTPUT (wTVision R3)`** card in **OUTPUTS** (with live FPS/frame telemetry and persisted settings).
  - **External Fill + Key DSK (`FILL+KEY`)**: ATEM-style dual-SDI Downstream Keyer accepting live **Fill** and **Key** feeds directly from **DeckLink card inputs** (choose active Switcher DeckLink inputs `Input 1..N`, dedicated unassigned physical DeckLink card ports `DeckLink: <Model> (Port N)` with auto-format detection, or `(Same as Fill — Luma Key)` for single-cable Luma Key). Features **3 live monitors** (**KEYED** checkerboard output, separate **FILL** color monitor, and separate **KEY** grayscale alpha matte monitor with `NO SIGNAL` detection that drops cleanly to transparent if the Key cable is unplugged), **Pre-Multiplied** vs **Linear/Straight Key** (`Clip`, `Gain`, `Invert Key`, `Opacity`), instant **`ON AIR` (CUT)** & **`AUTO ON/OFF`** (450 ms fade), full **`DSK→PVW` & `TIE`** support, and **Web Remote** (`FILL+KEY` / `F+K AUTO`) controls.
  - **Logo Overlay**: Supports static images (`.png`, `.jpg`, etc.), animated videos/GIFs (`Logo...`), and PNG image sequences (`Seq...`), with Position Presets, `Seq FPS`, Size, Opacity, and X/Y controls.
  - **HTML Overlay**: Transparent browser layer (`CefSharp` OSR, `60 fps` by default) for scoreboards, tickers, or alerts with opacity control.
  - **NDI / OMT Overlay**: Alpha-keyed NDI or OMT source overlay with opacity control.
  - **CG Designer (`CG`)**: Full broadcast `1920×1080` visual CG Designer with fixed top-left **`PAGE: ON/OFF`** & **`✕ All Off`** buttons, **16 Animated Keyframe Templates** under **`+ New Page ▾`**, **Reusable Custom Templates (`⭐ Save Template` + `+ New Page ▾ → ⭐ My Saved Templates`)** persisted permanently across all show files, **CasparCG HTML5 Template Export (`🌐 Export HTML`)** generating a single self-contained `.html` file (`play()`, `stop()`, `next()`, `update(data)` XML/JSON, stretch-to-fill replacement images, embedded base64 images, Multi-Page `next()` support, full timeline/Hold-Loop & standard animations), a collapsible **`✨ Styled Boxes & Text`** 1-click swatch shelf (8 pre-styled boxes + 8 broadcast text styles), tooltips on every button, **Text** (multiline + horizontal/vertical align + **All Installed Windows Fonts** + **Bold / Italic / `ALL CAPS` auto upper-case** + **Text Outline** + **Shadow Offset X/Y & Blur** + **`Letter Spacing:`** + **Shrink-to-Fit** with Min Size + **Auto-Sizing Backgrounds** with `Bg Pad X/Y`), **Rect / Ellipse / Line / Triangle / Star / Custom Click-to-Draw & Editable-Vertex Polygon (`✏ Draw Shape`) / Badge / ProgressBar** shapes, **Transparent Images & Animated GIFs** (local file, animated `.gif`, HTTP/HTTPS URL, `{{Photo}}`, or `Brand Logo` token), **Live Clock** and **Countdown Timer** elements, **Rotation** with mouse-drag numeric scrubbing, **Shape & Custom PNG Masking**, and **8 Broadcast Flare / Glow Effects** (`Sheen`, `DualSheen`, `EdgeGlint`, `CornerSparkle`, `PulseGlow`, `OuterGlow`, `NeonBorder`, `ShimmerWave`), plus **Action/Title Safe Guides**, **`📺 Live PGM`** composited PGM+DSK backdrop, **Screen Eyedropper (`💧`)**, **Brand Kit with Theme Tokens** (`🎨 Brand Kit`), **SVG Import** (`📐 Import SVG`), **Native Multi-Layer Photoshop `.psd` Import** (`🖼 Import PSD` — decodes 8/16-bit RGB/Grayscale layers into transparent PNGs + editable Photoshop `TySh` text layers with exact positions, sizes, Unicode names, opacity, and visibility), **Multi-Select, Element Grouping (`Ctrl+G` / `Ctrl+Shift+G`) & Drag-and-Drop Layer Z-Order**, **Smart Snap Guides**, **Align / Distribute**, **1px/10px Arrow-Key Nudge**, **Undo / Redo**, **Copy / Paste** (with automatic unique copy names), and atomic `.bak`-protected show files.
    - **Multi-Page CG Type (`+ New Multi-Page` / `Type: MultiPage`)**: Create a dedicated multi-step graphic with **2–10 numbered reveal steps** (`Step 1`, `Step 2`, `Step 3`, ...). Pin backgrounds, logos, or titles to **`📌 All Steps (Shared / Persistent)`** so they remain rock-steady on air while step-specific elements animate cleanly IN/OUT. On the main switcher `CG` tab, the blue **`📑 MULTI-PAGE STEPS`** bar (`◀ 1 2 3 ▶`) lets operators step forward/backward or jump directly to any step out of order without ever accidentally taking the graphic off air; in exported CasparCG HTML5 templates, `CG NEXT` (`window.next()`) advances steps seamlessly.
    - **Multi-Page Simultaneous CG, Rundown Sequencer & Draggable Thumbnails**: Multiple CG pages can be **ON AIR** simultaneously, each with independent animations and a live **`● ON AIR (N)`** pill bar + **`All Off`** button. Expand **`🎬 CG Rundown Sequencer`** in the main `CG` tab to queue pages (`+ Queue`, `▲`/`▼`/`✕`), step cleanly through the show with **`▶ Take Next`** (auto-clearing the previous step), or enable **`Auto`** with `Hold(s)` and `Loop`. Both the Designer bottom strip and the main **`🖼 Page Thumbnails`** grid let you single-click to select, double-click to toggle ON/OFF AIR, and **drag-and-drop thumbnails to rearrange page order**.
    - **Per-Element Animation, Easing, Looping & Pro Keyframe Timeline (`🎬 Timeline`)**: Configure separate **In** and **Out** animation types, **Easing Curves** (`EaseOutCubic`, `Linear`, `EaseInCubic`, `EaseInOutCubic`, `EaseOutBack`, `EaseOutBounce`), **Stagger Delay (`Delay ms`)**, **Dur ms**, and **Loop (s)** (`---` headline cycling). For multi-step choreography, expand the opt-in **`🎬 Timeline`** dock (collapsed by default) to animate `X, Y, W, H, Rotation, Opacity` live across PGM Preview and SDI/OMT/NDI/Fill+Key outputs with **zero per-frame allocations**:
      - **Independent Per-Parameter Timing**: Expand any element to view color-coded parameter sub-tracks (`↳ Position`, `↳ Size`, `↳ Rotation`, `↳ Opacity`). Drag a sub-track's span bar or keyframe diamond to shift **only that parameter** independently in time (or drag the main element row to shift all parameters together); select a sub-track and press `Delete` (or click `✕`) to remove only that parameter's animation.
      - **Hold-Loop Region (`🔁 LoopIn` + `📍 Hold`)**: Play **IN** once (`0 → LoopIn`), loop the idle section (`LoopIn → Hold`, shaded green with draggable `LOOP` and `HOLD` ruler flags) continuously while ON AIR (e.g., pulsing LIVE dot or breathing glow), and play **OUT** (`Hold → End`) smoothly on OFF AIR.
      - **Adaptive Sub-Frame Motion Blur (`💨 Blur`)**: 180° shutter-angle (20 ms) speed-thresholded 3/5-sample motion blur on fast slides, wipes, and keyframe moves (zero extra CPU cost when slow or static).
      - **Timeline Controls**: `◀K`/`K▶` keyframe jump, `-1f`/`+1f` frame step, `✨ Preset ▾` (including `Slide In → Pulse Loop → Slide Out`), `⚡ Stagger`, `● Auto-Key`, `🧲 Snap`, `🔍 1×/2×/4×` zoom, resizable height, `📋 Copy` / `📌 Paste`, `◀ -100` / `▶ +100` ms shift, and `🗑 Clear`.
    - **Vertical End-Credits Roller & Horizontal Crawl (`+ New Roller` / `Type: Roller` / `Type: Crawl`)**: Vertical Rollers auto-expand multiline credit lists with **custom roller page height** (up to 12,000 px), **static pinned elements** (logos/headers that stay fixed while credits scroll), **Speed (`20–400 px/s`)**, **Loop**, **`⏸ Pause / ▶ Resume`**, **`↺ Restart`**, and live **`▶ Test`** preview; **Horizontal Crawl** pages scroll continuous ticker-style CG strips smoothly across the frame.
    - **Async CSV / Google Sheet / Live JSON URL Data Binding & Live Row Control**: Expand **`✎ Quick Live Text`** in the main tab to edit on-air text directly, or click **`📊 Data...`** to bind placeholders to a **CSV file**, **Google Sheet**, or **any live JSON API URL** (weather, exchange rates, election counts — supporting nested dot/bracket paths like `{{current.temperature_2m}}`, `{{rates.INR}}`, `{{candidates[0].votes}}`, and defaults `{{Col|default}}`). Supports image/color binding, conditional visibility (`Show If`), **Auto-Refresh Interval** (`Off`, `5s`, `10s`, `30s`, `60s`), 30s offline retry backoff with cached rows, animated out-then-in row transitions, **Jump to Row** dropdown, **Auto-Advance** timer, incremental per-element re-rendering, and Companion / Web Remote HTTP API routes (`/api/localcg/pages`, `/api/localcg/toggle`, `/api/localcg/row`).
- **Full-Width DSK Bar (Below PVW/PGM) & Side-by-Side Live PGM Editors**: Twelve separated bordered DSK boxes, each with an **`Edit`** (or `Pad`) button and **`ON/OFF`** toggle. Every DSK editor opens in a resizable side-by-side layout with a large 16:9 **Live PGM + Draft DSK** preview on the left (showing live PGM + active DSKs underneath your off-air draft graphic, fixed top-left **ON/OFF** button, and **Safe Guides**) separated by a draggable splitter from the editor controls on the right:
  - **`TICKER`**: Built-in horizontal scrolling ticker bar (`Edit` opens DataGrid editor, **Live RSS / Atom / JSON Feed** auto-fetcher with `Auto 60s` refresh, Bar/Text colors, Speed `40–360 px/s`, Font Size `20–60 px`, Pos Y, Opacity).
  - **`BREAKING NEWS`**: Broadcast wipe banner cycling through checked headlines (`Edit` opens DataGrid editor, **Live RSS / Atom / JSON Feed** auto-fetcher, Badge label & color, Bar/Text colors, Hold `2–20 s`, Font Size, Pos Y, Opacity).
  - **`CLOCK`**: Cycling Time / Date / Day pill plus **Count-Up** and **Count-Down** timer modes (`Edit` configures formats, timer mode/duration, Hold duration, Font Size, Pos X/Y, Opacity).
  - **`LOWER THIRD`**: Speaker/guest lower-third DSK with smooth slide+fade entrance animation (`Edit` opens separate **2-Line Presets** and **1-Line Presets** tabs with `+ Add`, `Save`, `▲`/`▼`, `✕`, **🔗 Link Source** + **`Auto-Fire on Cut`** with 15s cooldown, live Title & Subtitle, Accent/Bg/Text colors, Bottom-Left/Center/Right presets, Scale, Opacity, and **Auto-Hide** `Off` or `1–30s`).
  - **`SCOREBOARD`**: Sports scoreboard & game clock DSK (`Edit` opens Team A/B names & colors, `-1 / +1 / +2 / +3` score buttons, Swap Sides, Reset `0–0`, Period/Half label, Game Clock `MM:SS` Start/Pause/Reset/Count Down/Show, Bg/Text colors, position presets, Scale, and Opacity).
  - **`PiP`**: Quick Picture-in-Picture corner overlay (`Edit` selects any live source, corner presets `Bottom-Right` / `Bottom-Left` / `Top-Right` / `Top-Left`, Size `12–50%`, Pos X/Y, Opacity `20–100%`, Border `0–10px` + Color, and in-place Crop `L / R / T / B` `0–45%`).
  - **`EQ`**: Audio-reactive Spectrum & Waveform visualizer DSK (`Edit` chooses Style: Spectrum Bars / Dual Mirror Bars / Waveform, Bar Count, Primary/Peak/Bg colors, Pos X/Y, Scale, and Opacity) reacting live to PGM audio.
  - **`DRAW` (Telestrator & Spotlight/Zoom)**: Draw circles, arrows, and underlines on PGM with mouse, pen, touch, or Web Remote (with auto-fade), or click-and-hold on PGM for **Spotlight, Magnifier, or Smooth Zoom-In**.
  - **`QR`**: Generates a scannable QR code DSK from any URL or text (default `https://github.com/vimlesh1975/DecklinkSwitcher`) with custom label, Pos X/Y, Scale, and Opacity.
  - **`CREDITS`**: Vertical scrolling end-credits / crew captions DSK with **`⏸`** Pause/Resume button, font/background colors, width, speed, alignment, and loop.
  - **`LIVE`**: Standalone **`LIVE`** indicator badge DSK (`Edit` configures badge text/presets, `●` dot toggle, Pos X/Y, Size/Scale `50–250%`, Opacity, and colors).
  - **`LOCATION`**: Standalone **`LOCATION`** band DSK (`Edit` configures location text/presets, `📍` pin toggle, Pos X/Y, Size/Scale `50–250%`, Opacity, and Background/Accent/Text colors).

---

## 8. Audio Mixer
Each audio-capable source has an audio state selector:
- **`AFV` (Audio-Follow-Video)**: Automatically unmutes when that source is on PGM (and crossfades during Mix transitions), and mutes when off-air.
- **`ON`**: Always mixed into Program audio regardless of which video source is on air.
- **`OFF`**: Always muted.

Use each channel's vertical gain slider (`0.0` – `1.5`) and the **Master PGM** slider to balance levels while monitoring the L/R peak meters, or click **`🎚 Audio`** in the Tools strip to open the dedicated **ATEM-Style Audio Mixer Console** (vertical channel strips for every input, dynamic source, Mic, System Audio, and BGM Bed with stereo peak-hold VU meters, `CLIP` LEDs, dB faders, illuminated `ON`/`AFV`/`OFF`/`PFL SOLO` buttons, and a pinned **MASTER PGM** strip with `DIM -15 dB`, `PC MONITOR`, `Auto-Ducking`, and `Clear PFL`).

- **`PFL` (Pre-Fader Listen)**: Toggle the amber **`PFL`** button next to any channel's `AFV/ON/OFF` selector to solo that channel's pre-fader unity audio to your PC speakers/headphones without affecting PGM output (even if the PGM Speaker Monitor checkbox is off). Turn off all `PFL` buttons to return to normal monitoring.
- **Soundboard, BGM Bed Player (`🎵 BGM`) & Instant Still-Store (`📸 Still`)**: Open **Soundboard** to trigger 12 built-in synth/SFX pads or custom `.wav`/`.mp3` clips with 20 ms de-click fade-out and **Auto-Ducking** (`-40/-48 dB` mic hysteresis, `400 ms` hold). Open **`🎵 BGM`** for a dedicated persistent background-music folder playlist with Loop, non-repeating Shuffle, background next-track preloading (zero audio-thread stalls), seamless 1.5s track & single-track loop crossfades, 150 ms soft pause fade-out, smooth 2-second **Fade In / Fade Out** buttons, volume slider, and mic Auto-Ducking. Open **`📸 Still`** to grab instant `1920×1080` PNG frames from live PGM into a thumbnail bank with 1-click **Open Stills in Slide Deck**.
- **Color Correction & `.cube` 3D LUTs**: Click **Color Grade** to adjust Lift, Gamma, Gain, Saturation, Temperature, and load `.cube` 3D LUTs (with Intensity mix) per input source or on the **`PGM (Master)`** stage (with a toggle to apply **After DSK Overlays** or **Before DSK Overlays**). Grades apply in real time to each source's preview tile, the **PGM** preview monitor, **Multi-Box / Composite** layers (and other composite sources such as PiP, Chroma Key, and ROI), and all 1080p broadcast outputs.
- **Live Captions (`💬 CC`) & Real-Time Translation**: Real-time Speech-to-Text from **Microphone** or **PGM Audio** using bundled **Offline Whisper** (`whisper/ggml-base.bin` for Marathi, Hindi, English & 90+ languages), **Browser Web Speech API** (`/captions` via Web Remote), or **Windows Speech**. Supports **Translate To** (with 3-tier automatic online failover + offline Whisper translate-to-English) and **Bilingual Mode**.
- **Spreadsheet-Driven Graphics (`📊 Data`)**: Load a local CSV file (bundled `sample_graphics.csv`) or Google Sheets URL to drive **Lower Thirds**, **Tickers**, **Breaking News**, and **Full-Screen Lists** with **Next / Previous** stepping, auto-refresh, and **■ Hide L3RD / ■ Stop All** controls.
- **Operator Teleprompter (`📜 Prompter`), Voice Commands (`🎤 Voice`) & As-Run Log**: Use the **Teleprompter** window (mirror mode, speed/font/width/colors/alignment, optional **Show on PGM**, Web Remote sync), toggle **Voice Commands** (`take`, `cut`, `mix`, `dissolve`, `fade`, `wipe`, `stinger`, `auto`, `take preview`, `fade to black`, `start/stop recording`), and inspect/export the automatic **As-Run Log** (CSV).

---

## 9. Web Remote & Camera Tally
Located in the **WEB REMOTE & TALLY** panel directly above **OUTPUTS**:
1. Set the **Port** (default `25000`) and click **START REMOTE**.
2. Click **Open** (or open the displayed LAN URL on a phone, tablet, or another PC on the same network).
3. **Switcher Tab & Transition API**: View the sticky live composited PGM preview (stays pinned at the top while scrolling on mobile), monitor live 48 kHz stereo PGM audio + L/R meters, trigger **`✂ CUT`**, **`▶ AUTO`**, **`■ FTB`**, and change the transition type right from the Switcher tab (also exposed via HTTP API routes `/api/take`, `/api/auto`, `/api/ftb`, `/api/transition` for Companion / Stream Deck / external controllers), click output badges (`REC`, `ISO`, `YT1`, `YT2`, `FB`, `NDI`, `VCAM`, `SRT`, `FS OUT`) to start or stop outputs (active outputs prompt for confirmation), toggle overlays (`HTML CG`, `NDI CG`, `OMT CG`, `R3 CG`, `LOGO`, `TICKER`, `BREAKING`, `CLOCK`, `L3RD`, `SCORE`, `PiP`, `FILL+KEY`, `F+K AUTO`), tap numbered source tiles to switch PGM, or click **`⇅ Rearrange Sources`** to reorder tiles via drag-and-drop (mouse/touch) or `◀` / `▶` buttons.
4. **CG Tab (`🎨 CG`)**: Producer remote for all CG pages — 1-tap **`TAKE ON AIR` / `● ON AIR`** toggles, **`🗑 CLEAR ALL CG`**, data-bound row stepping (`◀` / `▶`), and inline live text-element editing (`Set`).
5. **Audio Mixer Tab (`🎚 Audio`)**: Remote audio console with a pinned **MASTER PGM BUS** (live VU bar, gain fader, `100%`, `Mute`) and per-channel strips with live level bars, gain sliders, and illuminated **`ON`** / **`AFV`** / **`OFF`** switches.
6. **Slides Tab (`📑 Slides`)**: Phone/tablet presenter clicker synced to any active **Slide Deck** source, displaying Current Slide and Next Slide previews, slide counter, **Auto-Advance** toggle, and large **`◀ PREV`** / **`NEXT ▶`** buttons (plus keyboard arrow/Space navigation).
7. **Tally Tab**: Displays a full-screen **ON AIR** (red) or **STANDBY** (dark) camera operator tally indicator synced to the live switcher.

---

## 10. Virtual Camera & Instant Replay
Located directly below **WEB REMOTE & TALLY**:
- **VIRTUAL CAMERA (`START VIRTUAL CAM`)**:
  - Exposes DecklinkSwitcher's `1080p25` composited PGM feed as **`DeckLink Switcher Virtual Camera`** using bundled standalone DLLs (`DecklinkSwitcherVirtualCamera64.dll` / `32.dll`, completely independent of OBS Studio — both can run at the same time).
  - Check **`Mirror Horizontal (Flip L/R)`** to flip the output if needed.
  - Video-only DirectShow device; pair with a virtual audio cable (e.g. **VB-CABLE**) if you also want PGM audio in Zoom/Teams/Meet.
- **INSTANT REPLAY (`ARM BUFFER`)**:
  - Select a persistent **Source** (e.g., `Input 1`) and click **ARM BUFFER** to continuously record a 35-second rolling buffer (`● REC Xs`).
  - Click **`▶ -2s`**, **`▶ -5s`**, **`▶ -10s`**, **`▶ -20s`**, or **`▶ -30s`** to immediately cue and take the replay onto PGM.
  - Switch speeds live (**`1.0×`**, **`0.75×`**, **`0.5×`**, **`0.25×`** smooth motion-compensated interpolated slow-motion), pause/resume (**`⏯`**), or return immediately (**`■ LIVE`**).
  - Toggle **`Auto-Return to Live`** (automatically switches back to your previous live source when the clip ends) and **`Loop`**.

---

## 11. Outputs (Aux SDI/HDMI, Stream, Record, Media Browser, NDI, OMT, SRT, Spout2, UDP, HLS)
Click **`✕`** on any output card to hide unused outputs, and restore them anytime from **`+ Add Output ▾`** in the **OUTPUTS** header.
- **Aux Outputs to Spare SDI/HDMI Ports (`AUX 1` & `AUX 2`)**: Route **PGM**, **Clean Feed (PGM No DSK)**, a live **1920×1080 ATEM-Style Multiviewer HUD** (PVW + PGM with live L/R audio meters, output status badges, clock, and a dynamically numbered 2×4 tally source grid), or **any individual source/scene** independently to a second or third DeckLink output port (live-switchable on air without restarting, independent output formats, embedded 48 kHz stereo audio, and isolated MTA threads for confidence monitors, stage returns, projectors, or LED walls).
- **Local Recording (`START RECORDING`)**: Records 1080p PGM video (or **Clean Feed (No DSK Overlays)**) + mixed audio in **Infinite Record** or **Interval Record** mode (MP4, **MP4 Low Bitrate** with `_{kbps}k` filename suffix, TS, ProRes, XDCAM HD422, and **XDCAM Sony Compatible** `.mxf`).
- **ISO Recording (`START ISO REC`)**: Select any individual **Source** (including `Clean Feed (PGM No DSK)`), **Audio**, **Profile**, **Directory**, and **Mode** (**Infinite Record** or **Interval Record** with configurable seconds) to record a clean `ISO_<SourceName>_...` file simultaneously alongside PGM recording.
- **LAN Recorded Files Browser (`📁 Browse Recordings (Web :25200)`)**: Built-in **Media Catalog** web server on port `25200` showing live PGM/ISO recording pills, a 10-column table (`Thumb`, `File`, `Source`, `Profile`, `Recorded`, `Duration`, `Video`, `Audio`, `Size`, `Actions`) with cached thumbnails & `MediaInfo` metadata, search/source/profile/date/sort filters, pagination, **MediaInfo** modal (`Sheet` & `Text` views + Copy), direct downloads, and browser playback with a **Live transcode jump-to-time seek bar** for `.mxf`/`.ts`/`.mkv`.
- **YouTube Streaming 1 & 2, Facebook & SRT Output (with ABR & Auto-Reconnect)**: Independent RTMP/RTMPS/SRT outputs with live `fps • kbps • speed` telemetry, **Auto-Reconnect** (unlimited retries with `1→2→5→10→15s` backoff on SRT, never killing live SRT for mid-show ABR steps; exact fractional NTSC `29.97`/`59.94` fps + 4-slot ingress / 16-slot queue-owned zero-tear frame ring), and **Adaptive Bitrate (ABR)** (rapid step-down on drops, 25s-hysteresis step-up recovery on RTMP, logged to As-Run without interrupting local recording). The `Auto-Reconnect` / `Adaptive Bitrate (ABR)` checkboxes automatically hide when no RTMP/SRT cards are visible.
- **NDI & OMT Output (`START NDI` / `START OMT`)**: Publish PGM over LAN via NDI or Open Media Transport (OMT, with dedicated video/audio threads, pre-allocated ring buffers, BT.709 color, and shared 100 ns sync timestamps). Both outputs support a persisted **`Clean Feed (No DSK Overlays)`** option (switched PGM video without DSK overlays) and a mutually exclusive **`Fill + Key (BGRA Alpha)`** mode for transparent CG/DSK alpha output. OMT Input also features 48 kHz audio resampling and a 3-second no-frame watchdog with automatic reconnect.
- **Spout2 Output (`START SPOUT2`)**: Shares PGM as a zero-copy GPU texture (`DeckLink Switcher PGM`) via Direct3D11 for OBS (`obs-spout2-plugin`), Resolume, or TouchDesigner on the same PC.
- **UDP / Multicast (`START UDP`)**: Streams H.264 + AAC MPEG-TS to any `udp://` address (default `udp://239.255.0.1:5000?pkt_size=1316`) for IPTV, VLC, or hardware modulators.
- **HLS / Browser Stream (`START HLS STREAM`)**: Built-in HTTP + HLS server (default port `25100`, audio-locked lip-sync, Android/LAN compatible) displaying the full LAN URL (`http://<LAN-IP>:25100/stream.m3u8`) for browsers, VLC, Smart TVs, and mobile devices.

---

## 12. Troubleshooting
- **A YouTube / Media / NDI box is black in Multi-Box**: Ensure you clicked **Connect** / **Play** on that source's tile first; Multi-Box renders live frames once the source starts decoding.
- **Clicking an offline source does not switch PGM**: Offline or no-signal sources are intentionally blocked from taking PGM to prevent freezing the live output.
- **DeckLink driver compatibility (`Desktop Video 14.2.1 – 16.4+`)**: DecklinkSwitcher automatically falls back across `v16.x`, `v15.3.1`, and `v14.2.1` COM interfaces (supporting Desktop Video `15.0` and `14.x` natively), and falls back to **Software Mode** if no compatible output hardware is present.
- **Audio keeps playing when off-air**: Check that the source's dropdown is set to **`AFV`** (not `ON`).
- **Source not updating when renamed**: Use the **`✎`** button on the dynamic tile so Multi-Box references update automatically.
- **Settings Reset**: Close the app and delete or back up `%AppData%\DecklinkSwitcher\decklink_switcher_settings.json`.

