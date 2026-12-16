# DeckLink Switcher
![DeckLink Switcher](image.png)

A lightweight and efficient WPF application designed for Blackmagic DeckLink devices. It serves as an intuitive multi-input video switcher with built-in test signals, local media playback, independent screen and webcam multiview tiles, PC system audio loopback capture, and a fully featured software audio mixer.

## Features

*   **Live Video Routing, Output Format & SDI Fill + Key:** Connect to multiple DeckLink inputs and route them dynamically to a primary DeckLink output with active tally indicators. Choose your **Output Video Format** (`1080i 50/59.94`, `1080p 25/29.97/30/50/59.94/60`, `720p 50/59.94`, `PAL`, `NTSC`) next to `OUT`, and toggle **`SDI Fill + Key (CG Alpha)`** to output active DSK/CG overlays as synchronized External Keyer Fill + Key SDI signals (`bmdFormat8BitBGRA`) on supported DeckLink cards.
*   **Full Audio Mixer & PFL (Pre-Fader Listen):** Includes an integrated digital audio mixer with Green/Yellow/Red segmented VU meters allowing you to set independent levels, mix modes (AFV, ON, OFF), and **`PFL`** (amber toggle button) for all inputs, local media, webcams, YouTube Live, SRT, NDI, Remote Call, system audio, microphone, and test tones. Toggling **`PFL`** solos pre-fader unity audio to your PC monitor without affecting PGM output.
    *   **Selectable Microphone Input:** Dedicated **Microphone** tile next to System Audio featuring a live-refreshed Windows capture device dropdown (`None` + microphones / USB Audio 2.0 interfaces), dual L/R peak VU meters, gain fader, `ON`/`OFF` toggle, and native-format WASAPI capture (preventing webcam USB audio from hijacking the mic channel).
*   **Dual PVW | PGM Workflow & Tabbed Overlays:** Side-by-side **`360×202` PREVIEW (PVW)** (green border) and **PROGRAM (PGM)** (red border) monitors with **`TAKE`** (instant Cut) and **`AUTO`** (**`Spacebar`**, runs selected transition) controls, flanked by **Tabbed Overlays** (`NDI CG`, `HTML CG`, `LOGO` default). With **`Preview (PVW) Bus Mode`** enabled, clicking any source tile or pressing `1–0` cues it to PVW (green tile tally) while active PGM stays red, and `TAKE` / `AUTO` / `Spacebar` performs a broadcast A/B flip-flop. Uncheck PVW Bus Mode for direct 1-click switching.
*   **Independent Dedicated Webcam Tiles:**
    *   **Multi-Webcam Multiviewer:** Automatically detects **all** connected USB webcams, virtual cameras (e.g., OBS Virtual Camera), and HDMI USB capture dongles, creating an **independent switcher tile for every webcam**.
    *   **Live Monitoring & Dedicated Controls:** Each webcam tile features its own live preview thumbnail, dedicated Cut button, dual peak VU meters (L/R), volume fader, and an audio mode selector (AFV / ON / OFF).
    *   **Proportional 1080p Scaling & Letterboxing:** Automatically scales and letterboxes arbitrary webcam resolutions (e.g., 720p, 480p, 4:3, 16:9) cleanly into the 1080p broadcast frame.
    *   **Session Isolation & Anti-Flicker:** Built-in session tokens and device locks eliminate frame collisions, flickering, or cross-camera frame bleeding when switching.
    *   **Integrated Microphone Linking:** Automatically associates each webcam's built-in microphone with its respective tile.
*   **Dedicated Computer Screen Tiles:**
    *   **Independent Multiviewer Per Screen:** Discovers all connected computer monitors and creates a dedicated switcher tile for each screen (**Screen 1**, **Screen 2**, etc.).
    *   **Continuous Real-Time Previews:** Optimized background capture loops update every screen's preview thumbnail at 25 fps with zero UI stutter.
    *   **Proportional Letterboxing & Anti-Aliasing:** Preserves text crispness by intelligently letterboxing non-standard monitor resolutions into the 1080p broadcast frame with 4:2:2 chroma-smoothing.
*   **System Audio as a Source (PC Audio Loopback):**
    *   **WASAPI Loopback Capture:** Captures desktop audio in real-time from Windows applications (browsers, YouTube, Zoom, media players, games) directly into the broadcast mix.
    *   **Dedicated Mixer Tile:** Features dual peak VU meters, a volume fader (0.0 to 1.5), and an on-tile audio output device selector (Default Audio Output, Headphones, Speakers).
    *   **AFV Support for Screens:** In **AFV** mode, System Audio automatically unmutes whenever any computer screen is switched to Program, and mutes when cutting away. In **ON** mode, it remains continuously mixed into Program for background music or alerts.
    *   **Universal Format Conversion:** Converts arbitrary system audio formats (32-bit float, 16/24/32-bit PCM, 44.1 kHz, 48 kHz, 96 kHz, surround) into broadcast-standard **48 kHz 16-bit stereo PCM**.
    *   **Decay & Silence Detection:** Meters smoothly decay and reset to zero when system audio pauses or is idle.
*   **YouTube Live Stream as a Source:**
    *   **Direct YouTube Live Ingestion:** Connect to any public YouTube Live broadcast URL (or direct HLS `.m3u8` link) and ingest it directly as an active broadcast source.
    *   **Dedicated Multiview Tile with Expandable URL Input:** Expandable stream URL input directly on the tile allows pasting live links on the fly, with one-click **Connect** / **Stop** controls and real-time status indicators (`OFFLINE`, `Resolving...`, `LIVE`, `Buffering...`).
    *   **Automatic PTS-Based A/V Sync:** Powered by `YoutubeExplode` and LibVLC, decoding full 1080p UYVY broadcast video and 48kHz 16-bit stereo PCM audio with automatic presentation-timestamp (`libvlc_clock`) pacing so audio stays locked in sync without manual delay tuning.
    *   **Full Switcher & Mixer Integration:** Switch between YouTube Live and other inputs via the "YouTube Live" button or preview click. Supports dedicated L/R VU meters, volume fader, and AFV / ON / OFF audio modes.
*   **HTML / Web as a Source:**
    *   **Live Web & Local HTML Ingestion:** Powered by **CefSharp.OffScreen** (`1920×1080` offscreen Chromium with D3D11 shared-texture accelerated rendering at 60 fps), load any web URL (`https://...`) or local `.html` file as a switcher source.
    *   **Smooth Frame Capture & 1080i Deflicker:** Applies a `1080i` vertical `1-2-1` broadcast deflicker filter for clean scrolling tickers and text on interlaced DeckLink outputs.
    *   **Audio & Transport Controls:** Includes Load, Reload (`↻`), Stop, and AFV / ON / OFF audio routing.
*   **Virtual Camera Output (`DeckLink Switcher Virtual Camera`):** Standalone DirectShow virtual camera (`DecklinkSwitcherVirtualCamera64.dll` / `32.dll`, completely independent of OBS Studio) located below **WEB REMOTE & TALLY**, exposing `1080p25` PGM video for Zoom, Microsoft Teams, Google Meet, and browsers, with a **`Mirror Horizontal (Flip L/R)`** toggle and Web Remote `VCAM` badge.
*   **Instant Replay & Slow-Motion Deck:** Located directly below **VIRTUAL CAMERA**, continuously records a 35-second rolling buffer from any persistent source (`ARM BUFFER`), triggers **`▶ -10s` / `-20s` / `-30s`** clips on air, plays back with smooth 25 fps interpolated slow-motion (**`1.0×`**, **`0.5×`**, **`0.25×`**), **`⏯`** Pause/Resume, **`■ LIVE`** immediate return, **`Auto-Return to Live`**, and **`Loop`**.
*   **Spout2, UDP/Multicast & HLS Browser Stream Outputs:**
    *   **Spout2 Output (GPU):** Zero-copy Direct3D11 shared texture sender (`DeckLink Switcher PGM`) for OBS (`obs-spout2-plugin`), Resolume, and TouchDesigner.
    *   **UDP / Multicast (MPEG-TS):** H.264 + AAC stream (`udp://239.255.0.1:5000?pkt_size=1316`) for IPTV, VLC, and hardware modulators.
    *   **HLS / Browser Stream:** Built-in HTTP + HLS server (default port `25100`) serving a live browser player (`http://<LAN-IP>:25100/`) and `/stream.m3u8` for VLC and Smart TVs.
*   **Dynamic Source Panel (`+ Add Source ▾`):**
    *   **Add Extra Sources On the Fly:** Dynamically add independent **Remote Call (WebRTC)**, **Chroma Key (Green Screen)**, **Matte Color**, **HTML / Web Page**, **YouTube Live / Video** (auto-connects on startup when a URL is saved), **NDI Source**, **Virtual Camera (DirectShow)** (captures `OBS Virtual Camera` or any DirectShow virtual camera via FFmpeg), **SRT Stream** (with full Caller/Listener, Port, Host/IP, Latency, Stream ID, and Passphrase settings), **Media / Video File** (with unified Pause/Resume toggle and Playlist), and **Multi-Box Scene** tiles directly in the switcher panel. Every audio source displays a live gain percentage (`%`) label under its fader.
    *   **Rename & Remove:** Rename any dynamic source or Multi-Box scene via `✎` (or double-click), automatically updating Multi-Box layer references, or remove with `✕`.
*   **PGM Overlays & Full-Width DSK Bar (Live Compositing onto Program Output):**
    *   **Tabbed CG & Logo Overlays:** Switch between **NDI CG**, **HTML CG** (transparent Chromium, `60 fps` default), and **LOGO** (default tab — static images, animated videos/GIFs via `Logo...`, or PNG image sequences via `Seq...`, with presets, Size, Opacity, and X/Y sliders) in the left-side overlay tabs.
    *   **Full-Width Single-Row DSK Bar:** Six clearly separated bordered DSK controls (**TICKER**, **BREAKING NEWS**, **CLOCK**, **LOWER THIRD**, **SCOREBOARD**, **PiP**) each with **`Edit`** and green **`ON/OFF`** buttons:
        *   **Ticker (Horizontal Scroll):** DataGrid editor (`+ Add Row`, `▲`/`▼`, `✕`), Bar/Text colors, Speed, Font Size, Pos Y, and Opacity.
        *   **Breaking News:** DataGrid editor, customizable Badge label & color, Bar/Text colors, Hold duration, Font Size, Pos Y, Opacity, and wipe reveal.
        *   **Clock:** Cycling Time / Date / Day pill with custom formats, Hold duration, Font Size, Pos X/Y, and Opacity.
        *   **Lower Thirds (`Edit`):** Speaker presets (`+ Add`, `Save`, `▲`/`▼`, `✕`), live Title & Subtitle, Accent/Bg/Text colors, position presets, Pos X/Y, Scale, Opacity, and **Auto-Hide** timer (`Off` or `1–30s`).
        *   **Scoreboard & Game Clock (`Edit`):** Team A/B names & colors, `-1 / +1 / +2 / +3` score buttons, Swap Sides, Reset `0–0`, Period/Half label, Game Clock (`MM:SS`, Start/Pause, Reset, Count Down, Show), Bg/Text color pickers, position presets, Scale, and Opacity.
        *   **Quick PiP (`Edit`):** Overlay any live source as a corner Picture-in-Picture box over PGM with corner presets (**Bottom-Right / Bottom-Left / Top-Right / Top-Left**), **Size (`12–50%`)**, **Pos X/Y**, **Opacity (`20–100%`)**, **Border (`0–10px` + Color)**, and in-place **Crop `L / R / T / B` (`0–45%`)**.
*   **NDI Input & Output:**
    *   **NDI Source:** Discover and ingest local NDI video/audio streams directly as a switcher tile.
    *   **NDI Output & Alpha Fill + Key:** Zero-configuration Network Device Interface (NDI) Program feed output for local broadcast networks, with a **`Fill + Key (BGRA Alpha CG)`** switch to send active DSK/CG overlays with a transparent Alpha channel (`FourCC_BGRA`).
*   **Local Media Playback & Clip Player Playlist:** Powered by LibVLC with PTS-paced audio and ProRes playback tuning, load and play local video files (MP4, MKV, MOV, AVI, etc.) and images directly into the switcher's program output.
    *   **Multi-Clip Playlist (`Playlist (N)`):** Queue multiple videos and images (`All Files (*.*)` filter), reorder clips (`▲` / `▼`), toggle **Auto-Advance**, step with `⏮` / `⏭`, and view the clip index badge (`1/N`) plus a live remaining-time countdown (`-mm:ss`, turning amber `<10s` and red `<5s`).
    *   **Image Support (5s Auto-Advance):** Static images (JPG, PNG, BMP) play for 5 seconds before advancing to the next playlist item (unless single-clip Loop is enabled).
    *   **Loop & Persistent State:** Toggle gapless playback loop, and automatically restore your last play state (`Playing`/`Paused`/`Stopped`) and playback position on startup.
*   **Remote Call (WebRTC) with 2-Way Return Feed:** Ingest remote callers via VDO.Ninja / WebRTC (`📞 Remote Call (WebRTC)`) with an automatic return publisher. Independently choose **Return Video** (`PGM` or any input/source) and **Return Audio** (`Mix-Minus` [default], `PGM`, `Follow Return Video`, `None`, `Microphone`, `System Audio`, or any individual source).
*   **Chroma Key (Green Screen):** Add `🟩 Chroma Key (Green Screen)` tiles with an interactive **Edit Key...** editor featuring live Foreground/Background preview, color picker + `Pick Color from FG`, **Similarity**, **Smoothness**, **Spill**, **L/R/T/B Crop** sliders, and **Audio Follow (AFV)** (`Foreground` [default], `Background`, `Both`, `None`).
*   **Multi-Box / Composite Source:** Combine multiple live inputs (DeckLink, Screen, Webcam, Media, YouTube, HTML, NDI, Color Bars, and dynamically added sources) into one or more independent `1920×1080` switcher tiles. Editing a non-active Multi-Box scene does not disturb live PGM output.
    *   **Visual Layout & In-Place Crop Editor:** Open **Edit Layout...** to drag/resize boxes visually on a live `480×270` canvas, switch to **Crop Edges** mode to drag Left/Top/Right/Bottom crop handles (`0–98%`, in-place masking without stretching), dynamically **+ Add Box** or remove (`✕`) layers, reorder Z-order (`▲`/`▼`), adjust borders, pick a background color, or apply **Standard Presets** (**2-Up**, **PiP**, **3-Box**, **2×2 Quad**) and **Crop Presets** (**2-Split L/R**, **2-Split Top/Bot**, **2-Mid / 3-Mid Center Crop**, **3-Col / 4-Col Split**, **Center Box**).
    *   **Animated Multi-Caption Box Titles:** Add a **Title / Name** to any box to render a sleek lower-third pill inside that box; separate multiple captions with `$$` to cycle through them one by one in a 5-second left-to-right text wipe reveal loop while keeping the background pill steady.
*   **Fullscreen Preview & ATEM-Style Multiviewer:**
    *   **Fullscreen Preview:** Output a crisp `1920×1080` Full HD Program feed (including all overlays) to a secondary monitor or current display via **`⛶ Fullscreen`**, **double-clicking** the PGM preview, or pressing **`F11`** (exit with **`ESC`**, **`F11`**, or double-click).
    *   **ATEM-Style Multiviewer (`☷ Multiview` / `F12`):** Opens a dedicated Multiviewer window (fullscreen on secondary monitor if connected, or resizable window; double-click toggles fullscreen, `ESC`/`F12` closes) showing live output status badges, clock, large **PVW** (green border, double-click for `TAKE`) & **PGM** (red border, all overlays + L/R meters), and a numbered source grid with Red/Green tally borders (click any cell to cue/switch, `Spacebar` for `AUTO`).
*   **Transitions & Video Stingers (`Cut`, `Mix`, `Wipe`, `Box Out`, `Stinger`):** Use the transition selector and duration spinner (`0.1–10.0 s`) below Program Output to choose between instant **Cut**, smooth **Mix** dissolve, directional **Wipes** (`Wipe L→R`, `Wipe R→L`, `Wipe T→B`, `Wipe B→T`), **Box Out**, or **Stinger**. Stingers support both **alpha-channel PNG/image sequence folders (`📁`)** and **alpha-capable video files (`.mov`, `.webm`, `.gif`)** with configurable **Cut-Point (`25%–75%`)** and optional **Audio Whoosh** SFX (`🔊` / `🔇 Remove Audio Whoosh`). All non-Cut transitions include synchronized AFV audio crossfading across both the in-app preview and 1080p broadcast outputs.
*   **Audio-Reactive EQ / Spectrum & Waveform DSK:** Toggle the **`EQ`** box in the DSK bar (or click **`Edit`**) to overlay live FFT Spectrum Bars, Dual Mirror Bars, or Oscilloscope Waveform reacting in real time to PGM audio, with customizable style, bar count, colors, position, scale, and opacity.
*   **Synthetic Sources:**
    *   **Color Bars + Tone:** Generate an 8-stripe SMPTE-style UYVY color bar pattern with a perfectly synchronized, phase-continuous 1kHz sine wave audio tone for calibrating equipment.
    *   **Matte Color Generator:** Send a full-screen solid matte color directly to the output using the on-tile **Color Swatch Grid** (9 instant presets + **`...`** custom RGB color picker).
*   **System Audio Monitor:** Listen to the active PGM audio output directly through your PC's speakers or headphones, even if no DeckLink output hardware is present.
*   **SRT Input & Output:**
    *   **SRT Input Source (Built-in & Dynamic):** Receive live `srt://` feeds (Caller or Listener) via bundled FFmpeg with full **SRT Settings** (Mode, Port, Host/IP, Latency, Stream ID, Passphrase, auto-built URL), L/R meters, gain slider + `%` label, and `AFV / ON / OFF`.
    *   **SRT Streaming Output:** Low-latency live broadcast streaming via Secure Reliable Transport (SRT) over MPEG-TS with `Stopwatch`-paced CFR delivery and live status badge + `fps • kbps • speed` telemetry. Supports both **Caller** mode and **Listener** mode, configurable latency buffer, optional Stream ID, and AES encryption passphrase.
*   **YouTube (1 & 2) & Facebook Live Streaming:** Simultaneous direct streaming to **YouTube Streaming**, **YouTube Streaming 2**, and **Facebook Streaming** (`rtmps://live-api-s.facebook.com:443/rtmp/`), each with configurable Server URL & Stream Key, `Stopwatch`-paced CFR 1080p25 delivery (`4500k` / `9000k` VBV) to prevent buffering, elapsed timers, status badges (`● OFFLINE`, `● CONNECTING`, `● LIVE`, `● ERROR`), and live FFmpeg `fps • kbps • speed` telemetry.
*   **Local & ISO Recording:** High-quality local recording of the program output directly to disk using bundled FFmpeg with `Stopwatch`-paced CFR delivery and live status badge (`● OFFLINE` / `● STARTING` / `● REC` / `● ERROR`) + `fps • kbps • speed • file size` telemetry. Supports **Infinite Record** (continuous single file) and **Interval Record** (automatic time-segmented files) with configurable encoding profiles (MP4 H.264, XDCAM HD422, **XDCAM Sony Compatible** `.mxf` with 2 discrete 24-bit 48 kHz mono `pcm_s24le` audio tracks, TS, ProRes) tuned for broadcast and post-production.
    *   **ISO Recording:** Dedicated **ISO RECORDING** card below **RECORDING PROFILES** lets you record a clean, un-switched feed of any individual source (`ISO_<SourceName>_...`) simultaneously alongside PGM recording, with selectable Video Source, Audio Source (`Follow Video Source`, `PGM Audio`, `Microphone`, `System Audio`, `None`, or any source), Profile, and Directory.
*   **Web Remote & Camera Tally:** Built-in **WEB REMOTE & TALLY** server (positioned right above **OUTPUTS**, default port `25000`) accessible from any PC, tablet, or phone browser on your LAN:
    *   **Switcher Tab:** Sticky live composite PGM preview (stays pinned at the top while scrolling on mobile), live 48 kHz stereo PGM audio via Web Audio API with L/R meters, clickable output Start/Stop controls (`REC`, `ISO: <Source>`, `YT1`, `YT2`, `FB`, `NDI`, `SRT` with confirmation before stopping live outputs), overlay quick toggles (`HTML CG`, `NDI CG`, `LOGO`, `TICKER`, `BREAKING`, `CLOCK`, `L3RD`, `SCORE`, `PiP`), numbered source grid, and **`⇅ Rearrange Sources`** mode (mouse + touch drag-and-drop and `◀` / `▶` reorder buttons).
    *   **Tally Tab:** Full-screen **ON AIR** (red) / **STANDBY** (dark) camera operator tally screen.
*   **Customizable UI, Source Numbering & Shortcuts:** Drag-and-drop source tile reordering, large source number badges (`1`, `2`, ...) on every tile, Dark/Light mode toggle, real-time CPU usage readout, and an **● ON AIR (PGM)** card showing the active Program source name alongside a large active source number digit on the right (plus enabled Multi-Box layer sources when Multi-Box is live). Enable **`1–0 Number Key Source Shortcuts`** below the ON AIR card to cut/transition sources `1–10` from the keyboard, with built-in protection that blocks switching to offline or no-signal sources.
*   **Startup & Shutdown Splash Screens:** Displays a `● LIVE PRODUCTION` splash screen during startup initialization and a `● SHUTTING DOWN` splash screen while cleanly releasing streams and hardware on exit.
*   **Persistent Settings & Active State:** Your hardware routing, source order, active PGM source, media play state/position, audio mixer states, levels, overlay settings, stream keys, recording profile, and preferences are automatically saved to `%APPDATA%\DecklinkSwitcher\decklink_switcher_settings.json` and restored on startup.
*   **Robust COM Handling & Desktop Video 14.2.1–16.4+ Compatibility:** Interfaces with the Blackmagic DeckLink SDK using Multithreaded Apartment (MTA) threading, automatically falls back across `v16.x`, `v15.3.1`, and `v14.2.1` COM interfaces (supporting Desktop Video `15.0` and `14.x` drivers natively), and safely falls back to **Software Mode** if no hardware output is selected.

## Prerequisites

*   Windows operating system (Windows 10 / 11 64-bit)
*   .NET 10.0 SDK (or higher)
*   Blackmagic Desktop Video software installed (provides the required `DeckLinkAPI.dll` COM interfaces)
*   NDI Runtime (`Processing.NDI.Lib.x64.dll`, required for NDI input, NDI output, and `PGM NDI CG Overlay`)
*   Supported Blackmagic DeckLink hardware (e.g., DeckLink Duo 2, Quad 2, 4K Extreme). *Note: The switcher can still function fully as a software switcher, screen capture tool, media player, and audio mixer using your PC monitor even without physical DeckLink hardware.*

## Building the Application

To build the application locally:

1. Clone this repository.
2. Ensure you have the .NET SDK installed.
3. Run the build script in the project directory:

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

This stops any running instance of the app, compiles the project in **Release** mode (pass `-Configuration Debug` for Debug), removes previous builds, and outputs a timestamped executable (`DecklinkSwitcher_dd-MM-yyyy_HH-mm-ss.exe`) in `bin\Release\net10.0-windows\win-x64\`.

## Usage

1. Open the generated `DecklinkSwitcher_dd-MM-yyyy_HH-mm-ss.exe` from `bin\Release\net10.0-windows\win-x64\`.
2. Select your designated **Output Device** (`OUT`) and **Output Video Format** (`1080i 50`, `1080p 25/50`, `720p 50`, etc.) from the right-side **SETTINGS** panel (or select "None" to operate in software-only mode). Optionally enable **`SDI Fill + Key (CG Alpha)`** for hardware External Keyer output.
3. Map your physical DeckLink inputs to **IN1**, **IN2**, **IN3**, etc., and select each input's **Video Format** (`Auto (Detect)` or a specific format).
4. Click **Apply Settings & Start**. The switcher initializes hardware feeds and activates the multiview panel.
5. **Switching Sources, PVW/PGM & Transitions:** With **`Preview (PVW) Bus Mode`** enabled, click any source tile or press **`1–0`** to cue it into the green **PREVIEW (PVW)** monitor (offline/no-signal sources are blocked), then click **`TAKE`** (instant Cut), **`AUTO`**, or press **`Spacebar`** to transition **PVW → PGM** with A/B flip-flop. Uncheck PVW Bus Mode for direct 1-click switching. Choose **Cut**, **Mix**, **Wipe L→R / R→L / T→B / B→T**, **Box Out**, or **Stinger** (`📁` PNG folder or `.mov`/`.webm`/`.gif` video stinger with Cut-Point and Audio Whoosh) and adjust duration (`0.1–10.0 s`). Drag tiles to reorder them.
6. **Multi-Box Layout:** On any **Multi-Box** tile, click **Edit Layout...** to add/remove boxes, pick sources, enter **Title / Name** captions (use `$$` to cycle multiple captions), choose presets/background color, or drag boxes and **Crop Edges** handles directly on the live preview.
7. **Dynamic Sources (`+ Add Source ▾`):** Add extra **Remote Call (WebRTC)**, **Chroma Key (Green Screen)**, **Matte**, **HTML**, **YouTube**, **NDI**, **SRT**, **Media**, or **Multi-Box** tiles directly in the source panel, rename them via `✎`, and remove them with `✕`.
8. **Remote Call & Chroma Key:** On a **Remote Call (WebRTC)** tile, select your **Return Video** (`PGM` or any source) and **Return Audio** (`Mix-Minus` default, `PGM`, `Follow Return Video`, `None`, or any audio source). On a **Chroma Key** tile, click **Edit Key...** to pick Foreground/Background sources, sample the key color, tune Similarity/Smoothness/Spill/Crop, and set **Audio Follow (AFV)**.
9. **Screen Capture & Webcams:** Each detected monitor (**Screen 1**, **Screen 2**, ...) and webcam has its own dedicated tile with live video, VU meters, volume fader, and AFV/ON/OFF audio control.
10. **Microphone & System Audio:** Use the **Microphone** tile to select a Windows audio capture device (`None` or any mic/USB audio interface) and adjust its level. Use **System Audio** to capture PC playback (YouTube, Zoom, music) in **AFV** (follows screen capture) or **ON** mode.
11. **Audio Mixer & PFL:** Adjust volume faders (with live `%` labels), set audio modes (**AFV**, **ON**, **OFF**), and toggle **`PFL`** on any audio channel to monitor it pre-fader on your PC speakers/headphones without affecting PGM.
12. **Local Video & Clip Playlist:** Load media files with **Select File** or open **`Playlist (N)`** to queue multiple videos/images (`Auto-Advance`, `▲`/`▼` reorder), step with `⏮`/`⏭`, monitor the `-mm:ss` countdown, use **Cue** / **Pause / Resume**, and toggle **Loop**.
13. **YouTube, SRT & HTML Sources:** On **YouTube** or **SRT** tiles, paste a URL (or configure SRT Caller/Listener settings) and click **Connect**. On **HTML / Web** tiles, enter a URL or local `.html` file and click **Load**.
14. **PGM Overlays & DSK Bar:** Use the left-side overlay tabs (**LOGO** default, **HTML CG**, **NDI CG**) to configure and toggle CG/logo layers, and use the full-width 6-box DSK bar below the monitors (**TICKER**, **BREAKING NEWS**, **CLOCK**, **LOWER THIRD**, **SCOREBOARD**, **PiP**) to open each **`Edit`** window or toggle it **`ON/OFF`**.
15. **Web Remote & Camera Tally:** In **WEB REMOTE & TALLY** (above **OUTPUTS**), click **START REMOTE** (default port `25000`) and open the LAN URL on a phone/PC browser to switch sources (with sticky live PGM preview + audio), click `REC`/`ISO`/`YT1`/`YT2`/`FB`/`NDI`/`VCAM`/`SRT` badges to start/stop outputs, toggle overlays, rearrange tiles (`⇅ Rearrange Sources`), or open the **Tally** tab.
16. **Virtual Camera & Instant Replay:** Below **WEB REMOTE & TALLY**, click **START VIRTUAL CAM** to expose `DeckLink Switcher Virtual Camera` to Zoom/Teams/Meet (toggle **Mirror Horizontal** if needed). In **INSTANT REPLAY**, choose a source, click **ARM BUFFER**, and trigger **`▶ -10s` / `-20s` / `-30s`** at **`1.0×` / `0.5×` / `0.25×`** slow-motion.
17. **Streaming, Fullscreen, Multiviewer, NDI, Spout2, UDP & HLS:** Click **`⛶ Fullscreen`** (`F11`) for 1080p monitor output, or **`☷ Multiview`** (`F12`) for the ATEM-style PVW/PGM + numbered source Multiviewer; configure **YouTube Streaming 1 & 2**, **Facebook Streaming**, **SRT Output**, **NDI Output**, **Spout2 Output (GPU)**, **UDP / Multicast**, or **HLS / Browser Stream** (port `25100`).
18. **PGM & ISO Recording:** Choose a recording profile (MP4, ProRes, XDCAM HD422, **XDCAM Sony Compatible** `.mxf`) and destination folder, then click **START RECORDING**. To simultaneously record a clean individual source, configure Source, Audio, Profile, and Folder in **ISO RECORDING** and click **START ISO REC**.

## Documentation

*   [Operator Manual (Markdown)](OPERATOR_MANUAL.md)
*   [Operator Manual (PDF)](OPERATOR_MANUAL.pdf)
