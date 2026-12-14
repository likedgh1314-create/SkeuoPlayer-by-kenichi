# <img src="icon.png" alt="SkeuoPlayer Icon" width="28" /> SkeuoPlayer-by-kenichi

A Walkman-inspired skeuomorphic desktop music player crafted in C# with Windows Forms and GDI+. Built for lightweight desktop playback, it pairs four switchable hardware stages with native Windows decoding, WASAPI output, loudness normalization, and mutually exclusive real-time PCM effects.

---

## Screenshots / 界面预览

| Preview 1 | Preview 2 | Preview 3 |
| :---: | :---: | :---: |
| ![Preview 1](1.png) | ![Preview 2](2.png) | ![Preview 3](3.png) |

| Preview 4 | Preview 5 |
| :---: | :---: |
| ![Preview 4](4.png) | ![Preview 5](5.png) |

---

## Key Features

* **Four Switchable Hardware Stages (`PlayerThemeMode`)**
  * **Default:** Displays album cover art (or a fallback disc graphic) alongside track metadata and a Hi-Res badge when applicable.
  * **Cassette Deck:** Renders a Walkman-style cassette shell with audio-grade tiers (`StandardJhf`, `CdUcx`, `HiResMetallic`), vertical track/artist labels, a center window, and dual spinning reels (`CassetteReelControl`) whose tape-pack radii conserve area based on playback progress.
  * **Portable CD (`R300` style):** Features a cream chassis with a decorative cable detail, concentric disc face with rotational sweep highlights, side indicator keys, and a seven-segment LED elapsed/total time display.
  * **Turntable (`PS-F5` inspired):** Features a vertical wood-grain plinth, four corner cross-head screws with distinct lighting/slot orientations (including subtle rust detail on the bottom-left screw), a rotating vinyl disc with center label and cover thumbnail, and a tonearm that tracks progress and lifts/lowers smoothly.
* **Native Windows Audio Pipeline (`MfPcmDecoder` & `WasapiPlayer`)**
  * Uses **Media Foundation** (`mfplat.dll` / `mfreadwrite.dll`) to open and decode audio files (including MP3, FLAC, WAV, M4A, AAC, WMA, and other formats supported by MF) with seeking and format negotiation.
  * Streams 16-bit PCM via **WASAPI** shared mode with automatic channel mapping, volume control, playback position tracking from device padding, and automatic re-initialization if the default audio endpoint changes.
* **Loudness Normalization (`AudioNormalizer`)**
  * Computes RMS loudness from decoded PCM samples to apply a clamped gain factor toward a target RMS level with a soft-knee compressor/limiter to reduce clipping.
* **Mutually Exclusive Real-Time Audio Effects (`MutualAudioEffectCoordinator` & `AudioEffectPipeline`)**
  * **Vinyl Effect (`VinylEffectProcessor`):** Applies low-frequency resonance, subtle low-frequency modulation bias, quadratic warm saturation, stereo crosstalk, and soft pink-filtered surface noise.
  * **Lossless Restore (`LosslessRestoreProcessor`):** Optionally targets lossy extensions (such as `.mp3`, `.aac`, `.m4a`, `.ogg`, `.opus`, `.wma`) with high-band air emphasis, harmonic saturation, transient shaping, and soft limiting.
  * Switches smoothly between modes with cross-faded mix weights (`_vinylMix` / `_restoreMix`) and resets processor filter states on mode transitions.
* **Theme Engine, Liquid Glass, Custom Controls & Persistence**
  * Supports dark/light themes, manual or cover-art accent extraction (`ThemeEngine.ExtractAccent`), an optional **Liquid Glass** overlay (`LiquidGlassEngine`), custom GDI+ buttons/sliders/playlist control (`SkeuoPlaylistList`), keyboard shortcuts (`Space`, `Left`, `Right`), trilingual UI (`zh-CN`, `en-US`, `ja-JP`), and settings/favorites persistence under `%AppData%\SkeuoPlayer\settings.txt`.

---

## How It Works (Principles)

* **Decoupled Audio Worker & UI Thread:** `PlaybackController` coordinates playlist state, modes (`RepeatAll`, `RepeatOne`, `Shuffle`), and UI timers on the UI thread, while `WasapiPlayer` runs a background MTA feed thread (`FeedLoop`) that pulls decoded PCM chunks from `MfPcmDecoder`, applies normalization and real-time DSP in place, and writes frames into the WASAPI render buffer.
* **Sample & Frame Carry Buffers:** `MfPcmDecoder` converts 8/16/24/32-bit PCM or 32-bit float samples into `short` PCM and maintains carry buffers for partial samples, partial multi-channel frames, and pending output samples so arbitrary chunk sizes and sample-rate/channel changes stay glitch-free.
* **Damped Inertia & Caching in GDI+:** `MainForm` uses double-buffered controls and a `33 ms` animation timer (`_reelTimer`) to advance reel and disc angular velocity with separate acceleration/deceleration damping, interpolate tonearm tracking and lift state, and cache static cassette shell rendering (`_cassetteCache`) to keep CPU and memory overhead low.

---

## Build Environment & Liquid Glass Note

* **Build Environment:** Target **.NET 11** on **Windows 11** (`net11.0-windows` / Windows Forms + GDI+ + COM interop for Media Foundation and WASAPI).
* **Liquid Glass on Windows 10:** While the player runs on Windows desktop targets, the **Liquid Glass** mode (`_glassEnabled` / `LiquidGlassEngine`) is tuned around Windows 11 compositing/backdrop behavior and **may deliver a suboptimal or degraded visual experience on Windows 10**. You can toggle Liquid Glass off anytime from the top toolbar or persist `GlassEnabled=false` in settings.

---

## Support / 赞助

If you enjoy **SkeuoPlayer-by-kenichi**, feel free to scan the QR code below to buy me a coffee (optional) ☕:

<details>
<summary>Show Payment QR Code / 展开收款码</summary>

<br/>

<img src="收款码.jpeg" alt="Payment QR Code" width="220" />

</details>
