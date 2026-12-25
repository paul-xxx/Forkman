# HODITMAN

A cassette player for music files, for Windows and Android.

[Русский](README.ru.md) | [Қазақша](README.kk.md)

![The cassette screen](docs/screens/cassette.jpg)

The track plays on a cassette: the title and the artist are written on the label, the reels turn, and the quality of the file decides which tape you get. Under the hood there is an equalizer and a set of effects that can make a clean file sound like a worn tape, a vinyl record or a tube amplifier.

It is an alpha. It plays music fine, but there are no playlists yet.

## Download

Both files are on the [releases page](https://github.com/paul-xxx/Forkman/releases/latest).

- **Windows 10/11, 64-bit**: the `.exe`. One file, no installer.
- **Android 11 or newer**: the `.apk`. Open it on the phone and allow the installation.

## Screenshots

| Now playing | Library | Queue |
|---|---|---|
| ![Now playing](docs/screens/playing.jpg) | ![Library](docs/screens/library.jpg) | ![Queue](docs/screens/queue.jpg) |

| Lyrics | Headphone correction | Equalizer |
|---|---|---|
| ![Lyrics](docs/screens/lyrics.jpg) | ![Headphone correction](docs/screens/headphones.jpg) | ![Equalizer](docs/screens/equalizer.jpg) |

| Tape and tube | Room modes | Cassette showcase |
|---|---|---|
| ![Tape and tube](docs/screens/tape.jpg) | ![Room modes](docs/screens/rooms.jpg) | ![Cassette showcase](docs/screens/themes.jpg) |

![A see-through cassette: the tape runs from one reel to the other](docs/screens/cassette_open.jpg)

## Player

- Library by tracks, albums, artists, folders and favorites, with search.
- The Archive tab, after Favorites, keeps the tape history of each song: how many times it was played (counted while Track wear is on), how many times the tape snapped, how many times the tape was changed, and the old tapes. Tap a song to bring back one of its old tapes, press and hold to remove it from the archive. On Windows both are in the right-click menu.
- Albums follow the track numbers in the tags. Hold a track in the queue or in an album to lift it and drag it up or down; "By number" brings the album order back.
- Plays MP3, FLAC, WAV, M4A, AAC, OGG and Opus on both platforms. The Windows version also opens AIFF, WMA, APE and DSD (DSF, DFF).
- Drag the cover sideways to change the track, drag it down to go back to the library. Tap the cover to turn it into a cassette.
- Turn the phone sideways, or make the window wide, and the cassette fills the screen.
- Shows the lyrics stored in the file. If they have timestamps, the current line is highlighted (word by word where the file allows it), and tapping a line jumps to it. Otherwise it is plain text to read. The Windows version also reads an `.lrc` file next to the song.
- Plays without gaps: the next track is opened in advance and starts exactly where the current one ends. Or pick a crossfade of 1 to 15 seconds, or the old pause, in the settings.
- Remembers the queue, the track and the position.
- Internet radio: add a station link in the Streams tab, the last one in the library. MP3, AAC, OGG, Opus, FLAC, HLS and RTSP work, and so do playlist links. Song titles are shown if the station sends them. The player asks before it goes online for the first time and connects only to the station you play.
- Cassettes by SONY, BASF, ECP, Samsung, Pioneer and Kenwood: Settings → Themes. The file quality picks a tape from the series, or you can choose one cassette for every file. The accent color is there too. ECP, Samsung, Pioneer, Kenwood and some of the BASF cassettes are drawn after the [Project C-90](http://www.c-90.org/catalogue/tapes) catalogue, with thanks to its authors.
- 18 interface languages.

Windows only: direct output to the sound card that bypasses the system mixer (WASAPI exclusive), and the current track in your Discord profile. For Discord covers the player sends the artist and the album to iTunes and Deezer. Both the Discord status and the cover search can be turned off in the settings.

Android only: background playback with controls in the notification, on the lock screen and on the headset, a choice of which folders appear in the library, and a swipe left or right to move between the library pages. FLAC is played by the player's own decoder, because the system decoders on some phones cut off the end of a track.

## Sound

| Effect | What it does |
|---|---|
| Equalizer | 10 bands, 31 Hz to 16 kHz, ±20 dB |
| Deep Bass | Bass level, ±10 dB |
| Bass Phase | Shifts the bass phase the way an analog amplifier does |
| HFX | Restores the highs that MP3 and AAC cut off, using a small neural network |
| RXT (Room eXTension) | Room modes: studio, club, concert hall |
| Headphone correction | Evens out the sound of your own model: 6229 headphones from the open [OPRA](https://github.com/opra-project/OPRA) database |
| Vinyl | 20 turntable types, with live crackle |
| Worn tape | Speed drift, hiss, dropouts and saturated highs; depends on the cassette type |
| Romantik | A Soviet portable recorder: mono, motor hum, chewed tape |
| Track wear | The more you play a song, the more its tape wears out, always in the same places |
| Tube amplifier | A warm triode |
| Normalizer | Evens out the loudness between tracks |
| Direct | Turns all processing off |

Effects can be combined.

The settings also have an Experiments section:

- Shake the phone: a light shake slows the tape, a hard one chews it. On Windows, grab the cover or the cassette with the mouse and shake it from side to side. The chewed spot stays in that song until you put in a new tape.
- Hold a reel with a finger or the mouse and the tape slows down. Hold it long and hard and the tape snaps: you hear the snap, then silence, and one reel spins on its own. Splice the tape in Sound adjustment → Track wear; the splice leaves a small dip in the sound.

Both work only while a track is playing, and not in Direct.

## Which cassette you get

| File | Cassette |
|---|---|
| DSD | Metal Master |
| Hi-res FLAC, ALAC, WAV, APE (above 16 bits or 48 kHz) | Metallic |
| FLAC, ALAC, APE | UCX |
| AIFF | UCX-S |
| WAV | DUAD |
| MP3, AAC, WMA above 256 kbps | JHF |
| up to 256 kbps | AHF |
| up to 160 kbps | BHF |
| up to 128 kbps, and anything unknown | CHF |

## Building

You need the .NET 8 SDK. The Android app also needs the `android` workload, Android SDK 34 and JDK 17.

```
build.cmd test    sound core tests
build.cmd win     Windows player
build.cmd apk     Android app
```

A Windows player you build yourself needs `ffmpeg.exe` next to it or in `PATH`; the released one has it inside.

Every push to `main` is tested, built and released by GitHub Actions.

```
Core/      sound processing and cassette rules, shared by both apps, with tests
PC/        Windows player (WPF)
Android/   Android player (.NET for Android)
assets/    cassettes, icons, effect data, headphone profiles
tools/     scripts for builds and artwork
docs/      plans, in Russian, and screenshots
```

## Legal

The code is under the [MIT licence](LICENSE). Headphone profiles come from [OPRA](https://github.com/opra-project/OPRA) and are licensed under CC BY-SA 4.0; sources and authors are in [ATTRIBUTION.md](assets/opra/ATTRIBUTION.md).

The data for several other effects, the cassette pictures and most of the interface icons were not made for this project: they come from a commercial portable player. They are not covered by that licence, and nobody gave permission to use them. [NOTICE.md](NOTICE.md) lists them file by file.

This is a free hobby project. It is not affiliated with Sony.
