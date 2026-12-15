# NOTICE — legal information

Short and explicit. Read it before you fork, redistribute or build a product on top of this
repository.

## 1. What this is

**WALKMAN port** is an unofficial, non-commercial hobby/research project: a cassette-style
music player for Windows and Android, written from scratch in C#. It exists to explore how
the interface of a classic portable cassette player can be reproduced on modern hardware,
and how far a small CPU-only DSP chain can go at restoring the top end of lossy audio.

**It is not affiliated with, endorsed by, sponsored by, authorised by or in any way connected
to Sony Corporation or any other consumer-electronics manufacturer.** "Walkman" and any other
product names that appear in this repository are trademarks of their respective owners. They
are used only in their descriptive, nominative sense — to say *which device's behaviour was
studied* — never as a name, brand or designation of this software.

## 2. What this repository does not contain

* No vendor source code. Every `.cs`, `.xaml` and `.csproj` file in `src/` was written for
  this project.
* No decompiled or disassembled listings (no smali, no IDA/objdump output), no decompiled
  resource bundles, no APK/DEX files.
* No firmware images, no update packages, no OTA archives, no vendor applications.
* No DRM circumvention of any kind: the player plays files you already own and can already
  play in any other player, it does not decrypt or unlock anything.

The technical notes in `docs/` describe how the reference device behaves and how the
reimplementation was measured against it. They contain measurements, method descriptions
and conclusions, not vendor code.

## 3. The data files in `assets/firmware/`

| File | What it is |
|---|---|
| `DseeAi_ICX1293.bin`, `.dcfg` | int8 convolution weights plus a 20-byte configuration block of a 12-layer top-end restoration network |
| `vinylcoeff.csv` | IIR coefficients (type / order / cutoff / gain / Q) for 20 vinyl-simulation variants |
| `vpt_ir.bin` | three short stereo impulse responses used by the spatial modes |
| `ClearPhase_HP_NW510N_*.lps` | FIR correction curves for one reference in-ear model, six sample rates |

They were read out of a device **owned by the author of this project**, so that the player can
interoperate with it and so that the reimplementation can be compared against a reference.
They are numeric configuration/filter data, not program code.

Being honest about their status:

* They are **not licensed to this project**. No permission was granted, none is claimed.
* They are **not covered by the MIT licence** that applies to the source code. The MIT
  licence in `LICENSE` covers the code in `src/` and `tools/` only.
* Because of them, this repository is published **free of charge and non-commercially**. It
  may not be sold, bundled with hardware, or shipped in any paid product.
* If you are a rights holder and want any of these files removed, open an issue (or reach the
  maintainer another way). The file will be deleted as fast as humanly possible — the same
  day, no argument. The build degrades gracefully when a data file is missing: the matching
  effect reports "no data" and stays out of the chain.

## 4. Artwork

`assets/cassette/` and `assets/ui/` hold the graphics the player draws (cassette shells, reel
frames, transport icons, the application icon). They come from the same reference material
and carry the same status as the data files above: included as-is, not licensed to this
project, not covered by the MIT licence, removed on request.

## 5. Third-party components

* **.NET / WPF** — the Windows build is self-contained, so the .NET runtime is shipped inside
  `WalkmanPlayer.exe`. .NET is MIT-licensed; its own notices are inside the runtime.
* **.NET for Android** — same story for the APK (`Mono.Android` runtime libraries).
* **NuGet packages: none.** `NuGet.config` clears every package source, so a local build is
  fully offline; only the CI runners add nuget.org to fetch the .NET runtime packs.
* **FFmpeg (Windows release only).** The released `WalkmanPlayer.exe` carries an unmodified
  `ffmpeg.exe` — the **LGPL** build `ffmpeg-master-latest-win64-lgpl` from
  [BtbN/FFmpeg-Builds](https://github.com/BtbN/FFmpeg-Builds) — and unpacks it on first run
  to `%LOCALAPPDATA%\WalkmanPlayer\tools`. FFmpeg is licensed under the
  [GNU LGPL v2.1 or later](https://www.ffmpeg.org/legal.html); its source code is available at
  [ffmpeg.org](https://ffmpeg.org/download.html) and from the BtbN build recipes. The player
  runs it as a separate program, so it can be replaced: put your own `ffmpeg.exe` next to
  `WalkmanPlayer.exe` and that one is used instead. The Android app does not use FFmpeg.

## 6. Legal basis, briefly

This is interoperability research and a UI/audio reimplementation. It relies on the usual
limits that let people study and reimplement interfaces: reverse engineering for
interoperability (e.g. EU Directive 2009/24/EC art. 6), fair use / fair dealing for research
and commentary, and the fact that **functional ideas, file formats, filter mathematics and
user-interface behaviour are not protected by copyright** — only the specific expression of
them is, and no vendor expression is reproduced in the source code here.

This is a statement of the author's position, not legal advice. If you plan anything
commercial, talk to a lawyer in your jurisdiction.

## 7. No warranty

Provided "as is", without warranty of any kind. It is an alpha: it can crash, it can show
wrong metadata, and it can output loud audio. Mind your ears and your volume slider.
