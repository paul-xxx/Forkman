<div align="center">

# WALKMAN port

### Cassette player for Windows and Android — **alpha**

A player that recreates the look and the sound of a classic portable cassette player:
a cassette screen that changes with the quality of the file being played, a 10-band
equalizer, top-end restoration, vinyl simulation, spatial modes — on one shared C# DSP core,
for both a Windows desktop and Android.

**Русский:** [README.ru.md](README.ru.md) · **Қазақша:** [README.kk.md](README.kk.md)

`0.1.0-alpha.1` · Windows 10/11 x64 · Android 11+ (API 30) · C# / .NET

</div>

---

> ## ⚠️ This is an ALPHA
>
> Everything here is `0.1.0-alpha.1`. It plays music, but expect rough edges: no playlist
> editing, no gapless, no background playback on Android yet, and the settings format may
> still change. Issue reports and patches are welcome — that is what an alpha is for.

> ## 🌍 The interface is **not translated yet**
>
> The player UI is **Russian only** at the moment. English and Kazakh interface
> localisation is in progress and is the first item on the [roadmap](#roadmap). Numbers,
> icons, file names and the transport buttons do not depend on the language, so the player
> is perfectly usable today even if you do not read Russian.

---

## Screenshots

| Now playing | Cassette visualizer |
|---|---|
| ![Now playing](docs/screens/Playing.jpg) | ![Cassette](docs/screens/Visualizer.jpg) |

| Library | Play queue |
|---|---|
| ![Library](docs/screens/Lib.jpg) | ![Queue](docs/screens/Queue.jpg) |

| Sound adjustment — equalizer and effects | Sound adjustment — spatial modes |
|---|---|
| ![Effects](docs/screens/Effects.jpg) | ![Spatial](docs/screens/Effects2.jpg) |

The cassette screen picks one of nine shells by the quality of the file: hi-res PCM gets a
metal tape, DSD gets metal master, FLAC gets chrome, MP3 gets ferro by bitrate. The title
and the artist are printed on the label, the reels turn at 3 s per revolution during
playback and 1 s while seeking.

---

## What it does

**Player**
- Folder library: tracks / albums / artists / folders / favourites, scanned in the
  background; drag a file or a folder onto the window to play it right away.
- Queue with "+ file", "+ folder", "Clear"; remembers the last folder, track, position,
  repeat and shuffle between runs.
- One running copy: dropping a file on `WalkmanPlayer.exe` hands it to the open window.
- Reads the real stream parameters out of the file headers (FLAC `STREAMINFO`, WAV `fmt `,
  AIFF `COMM`, DSF, the first MP3 frame) — those decide the cassette and the "hi-res" badge.
- Own decoders and DSP: the Windows build is a single self-contained `.exe`, nothing to install.
- **Discord Rich Presence**: the track, artist, album, format and playback progress in your
  Discord profile, with the album cover looked up online. Both can be switched off in Settings.

**Sound**
- 10-band equalizer, 31 Hz … 16 kHz, ±20 dB, presets.
- Bass shelf (±10 dB), phase linearizer (9 types), loudness normalizer, headphone
  correction, direct-source bypass.
- **Top-end restoration** for lossy files: an int8 convolutional network (12 convolutions,
  CReLU, per-band regression) running on the CPU, with a streaming STFT analysis/synthesis
  pair and a fixed, known latency (1023 samples).
- **Vinyl simulation**: 20 types from IIR sections plus surface noise and stylus harmonics.
- **Spatial modes**: studio / club / hall, 2×2 convolution with active upmix.

How each block works, what is measured and what is an approximation is written up in
[`docs/`](docs/README.md).

## Discord Rich Presence (Windows)

The player talks to the Discord desktop client directly, over its local IPC pipe - no
third-party library, no bot account, nothing extra to install. With it on, your Discord
profile shows **"Listening to ..."**, the track title, the artist, the album as the big
cover, a play/pause badge and the playback progress bar.

- Switch: **Settings → "Показывать в Discord"**. On by default in the alpha.
- The cover is looked up by artist and album on iTunes, then Deezer; only those two strings
  leave your machine, and that lookup has its own switch.
- Presence is reported as the **WALKMAN** application from the Discord Developer Portal. Want
  another name or other images? Create your own Discord application and paste its
  **Application ID** into *Settings → Дополнительно → Application ID*; clear the field to go
  back to the bundled one.
- It needs the **Discord desktop client** running - the web version has no IPC socket. If
  Discord is not running, the player retries quietly every 15 s and says so in Settings.

---

## Download

| Platform | File | Notes |
|---|---|---|
| Windows 10/11 x64 | [`Build/WALKMAN-0.1.0-alpha.1-win-x64.zip`](Build/) | unzip anywhere, run `WalkmanPlayer.exe`. No .NET install needed. |
| Android 11+ | [`Build/WALKMAN-0.1.0-alpha.1-android.apk`](Build/) | Android 11 (API 30) minimum, compiled against API 34; `adb install` or copy to the phone and tap. **Same screens as the Windows build** |

The APK is signed with a throwaway debug key, which is normal for an alpha: you cannot
update over it from any store, and there is no store build.

---

## Build from source

What you need:

* **.NET SDK 8.0** for the Windows player, the core and the self-tests (`global.json` pins
  8.0.410 with `rollForward: latestFeature`, any 8.0.4xx works).
* **.NET SDK 8.0** + the **.NET Android workload** + **Android SDK platform 34** and
  **Build-Tools** for the APK (Android Studio → SDK Manager is the easy way).
* **JDK 17** for the Android build.
* No NuGet packages at all: `NuGet.config` clears the package sources, so the whole build
  works offline.

### 1. Core and self-tests (any OS, no Android SDK needed)

```bash
dotnet build src/Walkman.Core/Walkman.Core.csproj -c Release
dotnet run   --project src/Walkman.Core.SelfTest -c Release
```

The self-test runs 129 checks: cassette choice for 18 codec/quality combinations, cassette
geometry, reel animation timing, equalizer response, the restoration network on a sine,
the vinyl coefficients against the data file, an STFT round trip, and so on. If it ends with
`ВСЕ ПРОВЕРКИ ПРОЙДЕНЫ` ("all checks passed"), the DSP core is behaving.

### 2. Windows player

```bash
dotnet build src/Walkman.Player.Win/Walkman.Player.Win.csproj -c Release
# → src/Walkman.Player.Win/bin/Release/net8.0-windows/WalkmanPlayer.exe
```

The single-file self-contained build (what the release zip contains):

```bash
dotnet publish src/Walkman.Player.Win/Walkman.Player.Win.csproj -c Release -r win-x64 \
  --self-contained true -p:PublishSingleFile=true \
  -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true \
  -p:DebugType=none -o out/win-x64
```

Or just run `tools/make-release.ps1`, which does exactly that and packs the zip into `Build/`.

Useful switches of the built player:

```
WalkmanPlayer.exe "track.flac"      open a file right away
WalkmanPlayer.exe --selftest        DSP self-test, report in %TEMP%
WalkmanPlayer.exe --playtest        real audio output test
WalkmanPlayer.exe --uitest          walk the menus and the screens
WalkmanPlayer.exe --shot out.png [--cassette|--queue] [file]   screenshot of the window
```

### 3. Android APK

```bash
# point the build at your SDK
export ANDROID_HOME="$HOME/Android/Sdk"     # Windows: set ANDROID_HOME=C:\Users\<you>\AppData\Local\Android\Sdk

dotnet workload install android     # once: installs the .NET Android pack for SDK 8
dotnet build src/Walkman.Player.Android/Walkman.Player.Android.csproj -c Release
# → src/Walkman.Player.Android/bin/Release/net8.0-android34.0/*-Signed.apk
```

If `dotnet build` complains about the Android SDK although Android Studio is installed, open
Android Studio → **SDK Manager** and install *Android 14 (API 34)* **and** *Android SDK
Build-Tools*: the workload needs `aapt2`, `zipalign` and `apksigner` from Build-Tools, the
platform alone is not enough.

### 4. Continuous integration

`.github/workflows/build.yml` builds both artefacts on a tag:

* job `windows` — `dotnet publish` single file, zipped, uploaded as an artifact;
* job `android` — installs the .NET Android workload and the Android SDK, builds the APK,
  uploads it;
* job `release` — on a `v*` tag, attaches both files to the GitHub release.

So a release is: `git tag v0.1.0-alpha.1 && git push --tags`.

---

## Repository layout

```
src/Walkman.Core/            DSP + cassette rules + stream parsing (net8.0, no UI)
  Cassette/                  9 cassettes, quality → cassette rule, label geometry, reel animator
  Audio/                     RBJ biquads, WAV writing
  Library/                   codec/container detection, FLAC/WAV/AIFF/DSF/MP3 header parsing
  Sound/                     equalizer, bass, vinyl, phase, normalizer, top-end restoration, chain
src/Walkman.Core.SelfTest/   129 checks, console runner
src/Walkman.Player.Win/      Windows player (WPF)
src/Walkman.Player.Android/  Android player (.NET Android)
src/Walkman.Tools/           helpers shared by the Windows build
assets/                      cassette art, screen icons, DSP data (see NOTICE.md)
docs/                        technical write-up of every block
tools/assemble.ps1           maintainer script: rebuilds src/ and assets/ from the working trees
tools/make-release.ps1       publishes the Windows build and packs Build/*.zip
build.cmd                    one entry point: build.cmd test | win | apk | release
```

---

## Roadmap

1. **Interface localisation** — English first, then Kazakh; the strings are being moved into
   resources so a translation never touches the DSP.
2. Background playback on Android (MediaSession + foreground service), lock-screen controls.
3. Playlists, search, gapless playback.
4. DSD → PCM decoder so DSD files play on both platforms.
5. Deeper sound chain work: exact preset curves, normalizer tables, headphone profiles.
6. Exact parity with the reference for the top-end synthesis filters.

---

## Legal and credits

**This is an unofficial, non-commercial hobby project. It is not affiliated with, endorsed
by, sponsored by or connected to Sony or any other consumer-electronics manufacturer.**
Product names and trademarks that appear in this repository belong to their owners and are
used only to describe *which device behaviour* was studied.

* The code in `src/` is written from scratch in C#; no vendor source code, no decompiled
  listings and no firmware images are redistributed.
* `assets/firmware/` contains small numeric data files (filter coefficients, an int8 network,
  impulse responses) that were read out of a device owned by the author, to be able to
  interoperate with it. They are **not** licensed to this project and are **not** covered by
  the MIT licence. If you are a rights holder and want a file removed, open an issue — it
  will be deleted the same day, and the build degrades gracefully when a data file is absent.
* No DRM is bypassed, no firmware is modified, no vendor application is redistributed.

Read [`NOTICE.md`](NOTICE.md) for the full text. Code is MIT ([`LICENSE`](LICENSE)).
