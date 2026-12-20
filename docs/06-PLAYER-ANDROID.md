# 06. Android-порт — `WalkmanPort.Android`, теперь `Android/Hoditman.Android`

> Заметка написана до переименования в HODITMAN (v0.3.0): названия эффектов, пути и число тестов
> здесь старые. Как что называется теперь, см. [README.md](README.md).

Нативное Android-приложение на C#/.NET 8: экран кассеты, транспорт, выбор файла из
`MediaStore`, окно Sound Adjustment и **собственный тракт воспроизведения**
(`MediaExtractor` + `MediaCodec` → float PCM → DSP-цепочка порта → `AudioTrack`).
Смысл своей цепочки: системный эквалайзер Android не даёт ни DSEE, ни Vinyl, ни DC Phase,
поэтому эффекты считаются в нашем коде — ровно теми же классами `Walkman.Core`, что и на
Windows.

Статус: **код написан, APK не собран** — на этой машине нет настоящего Android SDK
(см. §6). Всё, что можно проверить без SDK, проверено: восстановление пакетов без
интернета, привязка версии SDK, наличие ассетов.

Смежные документы: [00-OVERVIEW.md](00-OVERVIEW.md), [01-CASSETTE-UI.md](01-CASSETTE-UI.md)
(общая геометрия кассеты), [04-DSP-CHAIN.md](04-DSP-CHAIN.md),
[05-PLAYER-WINDOWS.md](05-PLAYER-WINDOWS.md) (тот же плеер на Windows),
[09-TESTING.md](09-TESTING.md), [10-ROADMAP.md](10-ROADMAP.md).

## Оглавление

1. [Структура проекта](#1-структура-проекта)
2. [Классы и что каждый делает](#2-классы-и-что-каждый-делает)
3. [Что реализовано и что нет](#3-что-реализовано-и-что-нет)
4. [Ассеты](#4-ассеты)
5. [Как собрать APK](#5-как-собрать-apk)
6. [Почему здесь не собирается](#6-почему-здесь-не-собирается)
7. [План проверки на телефоне](#7-план-проверки-на-телефоне)
8. [Ограничения](#8-ограничения)

---

## 1. Структура проекта

```
port/src/WalkmanPort.Android/
  WalkmanPort.Android.csproj       26 строк: net8.0-android33.0, минимум API 24
  Properties/AndroidManifest.xml   23 строки: разрешения, две Activity
  MainActivity.cs                 195 строк: кассета + транспорт + выбор файла
  CassetteView.cs                 168 строк: отрисовка кассеты (720×1280)
  SoundAdjustActivity.cs          175 строк: экран Sound Adjustment
  PlayerHub.cs                     63 строки: единая точка доступа к движку и настройкам
  Audio/AudioEngine.cs            196 строк: MediaExtractor/MediaCodec → DSP → AudioTrack
  Library/MediaLibrary.cs         116 строк: MediaStore + разбор заголовков
  Assets/                          239 файлов, 9,4 МБ (см. §4)
```

Параметры сборки (`WalkmanPort.Android.csproj`):

| Свойство | Значение | Комментарий |
|---|---|---|
| `TargetFramework` | `net8.0-android33.0` | Android 13 (API 33) |
| `SupportedOSPlatformVersion` | `24` | минимум Android 7.0 |
| `TargetSdkVersion` | `33` | — |
| `OutputType` | `Exe` | — |
| `RootNamespace` / `AssemblyName` | `Walkman.Port` / `WalkmanPort` | — |
| `ApplicationId` | `org.walkman.port` | — |
| `ApplicationVersion` / `DisplayVersion` | `1` / `1.0` | — |
| `AndroidPackageFormat` | `apk` | не AAB |
| `AndroidUseLatestPlatformSdk` | `false` | фиксируем API 33 |
| `RunAOTCompilation`, `AndroidEnableProfiledAot` | `false` | быстрая сборка |
| `TrimMode` / `EnableTrimAnalyzer` | `partial` / `false` | чтобы не срезать нужное отражению |
| Ссылки | `..\Walkman.Core\Walkman.Core.csproj` | внешних NuGet-пакетов **нет** |

Манифест (`Properties/AndroidManifest.xml`):

| Разрешение | Зачем |
|---|---|
| `READ_MEDIA_AUDIO` | доступ к музыке на Android 13+ |
| `READ_EXTERNAL_STORAGE` (`maxSdkVersion=32`) | то же на Android 7–12 |
| `POST_NOTIFICATIONS` | объявлено заранее под будущий foreground-сервис |
| `FOREGROUND_SERVICE`, `FOREGROUND_SERVICE_MEDIA_PLAYBACK` | то же (сейчас не используется) |
| `WAKE_LOCK` | то же |

`application`: `label="Walkman"`, `theme=@android:style/Theme.Material.NoActionBar`,
`hardwareAccelerated="true"`, иконка — системная `ic_media_play` (своего drawable нет).
`MainActivity` — `exported=true` с `MAIN`/`LAUNCHER`; `SoundAdjustActivity` —
`exported=false`. У обеих `configChanges=orientation|screenSize`, поэтому поворот экрана
не пересоздаёт Activity.

## 2. Классы и что каждый делает

| Класс | Что делает |
|---|---|
| `PlayerHub` (static) | Одна точка доступа: `Engine` (`AudioEngine`), `Settings` (`SoundSettings`), `CurrentPath`. В `Init` читает настройки из `SharedPreferences` (`walkman-port` / `sound-settings`, JSON), **грузит настоящую модель DSEE из `Assets/firmware/DseeAi_ICX1293.bin` + `.dcfg`**, применяет настройки к цепочке и сохраняет строку `DseeInfo`. `Save` пишет JSON обратно, `ApplySettings` пересобирает цепочку |
| `AudioEngine` | Свой тракт: `MediaExtractor` выбирает первую аудио-дорожку → `MediaCodec.CreateDecoderByType(mime)` → выход декодера читается как PCM 16 бит → перевод в float (`/32768`) → `Chain.ProcessInterleaved` → `AudioTrack` (`Encoding.PcmFloat`, `AudioTrackMode.Stream`). Отдельный поток `walkman-audio` (`ThreadPriority.AboveNormal`). `DurationMs` — из `MediaFormat.KeyDuration`, `PositionMs` — из `info.PresentationTimeUs`. Умеет `Pause`/`Resume`/`Seek` (через `extractor.SeekTo` + `codec.Flush`) |
| `CassetteView` | `View`, рисует кассету в системе координат 720×1280 и масштабирует на себя: корпус из `Assets/cassette/pictures/<кассета>.jpg` → текст на наклейке (`rotate(−90°)`, `Typeface "sans-serif-medium"`, обрезка «…») → катушки `Assets/cassette/reels/<стиль>/frame_NN.jpg`. Кадры двигает `ReelAnimator` через `PostOnAnimation` |
| `MainActivity` | Главный экран строится кодом: кассета (вес 1), блок текста (название/исполнитель/строка с кассетой и параметрами), транспорт `⏪ ⏮ ▶ ⏭ ⏩`, нижний ряд `Файл` / `Библиотека` / `Звук`. Выбор файла — `ACTION_OPEN_DOCUMENT` (`audio/*`), содержимое копируется в `CacheDir`, затем `MediaLibrary.Enrich` и `PlayerHub.Engine.Play(path)` |
| `SoundAdjustActivity` | Экран Sound Adjustment в стиле прошивки: `Spinner` пресетов EQ, 10 `SeekBar` (шаг 1 дБ, ±20 дБ) с подписями «31 Гц … 16 кГц», Clear Bass (−10…+10), переключатели DSEE AI / DC Phase / Vinyl / Dynamic Normalizer / Direct Source и два `Spinner` для типов DC Phase (9) и Vinyl (4). Любое изменение — `ApplyTo(chain)` + сохранение в `SharedPreferences`, без перезапуска воспроизведения |
| `MediaLibrary` | `ScanAudio` — запрос к `MediaStore.Audio.Media` (`is_music != 0`; у метода лимит по умолчанию 500, `MainActivity` запрашивает 200): путь, название, исполнитель, альбом, длительность. `Enrich` — `MediaMetadataRetriever` (битрейт, частота, теги). `ProbeBitDepth` — разрядность прямо из заголовка: FLAC (STREAMINFO) или WAV (`fmt `) |

## 3. Что реализовано и что нет

### Реализовано

| Возможность | Где | Подробность |
|---|---|---|
| Экран кассеты по геометрии прошивки | `CassetteView` + `Walkman.Core.Cassette.CassetteLayout` | 720×1280, катушки 175×792 в (240,286), `−90°`, 57 кадров |
| Выбор кассеты по качеству файла | `TrackInfo`/`CassetteChoice` | те же 9 кассет и то же правило, что на Windows |
| Анимация катушек | `ReelAnimator` + `PostOnAnimation` | игра 3000 мс/оборот, перемотка 1000 мс и реверс |
| Декодирование без сторонних библиотек | `AudioEngine` | `MediaExtractor` + `MediaCodec`, всё, что умеет платформа |
| Эффекты в реальном времени | `AudioEngine` + `DspChain` | DSEE AI, EQ 10 полос, Clear Bass, DC Phase, Vinyl, Normalizer |
| Модель DSEE из прошивки | `PlayerHub.LoadDseeModel` | `Assets/firmware/DseeAi_ICX1293.bin` + `.dcfg`, сеть 8+1 моделей |
| Настройки между запусками | `PlayerHub` + `SharedPreferences` | JSON `SoundSettings` |
| Библиотека телефона | `MediaLibrary` | `MediaStore`, лимит 200 треков на диалог |
| Разрядность из заголовка | `MediaLibrary.ProbeBitDepth` | FLAC STREAMINFO и WAV `fmt ` |
| Окно Sound Adjustment | `SoundAdjustActivity` | EQ, пресеты, 4 типа Vinyl, 9 типов DC Phase, Direct Source |
| Перемотка ±10 с | `MainActivity.SetCassetteState` | `Engine.Seek(PositionMs ± 10 000)`, катушки крутятся 800 мс |

### Не реализовано (и почему)

| Чего нет | Причина / что нужно |
|---|---|
| Экран **Now Playing** как в A300 (обложка, полоса перемотки, очередь) | не написан; UI собирается кодом, готового макета нет. Нужны обложка (`MediaMetadataRetriever.GetEmbeddedPicture`), `SeekBar` позиции, панель очереди — см. [10-ROADMAP.md](10-ROADMAP.md) |
| Переключение треков `⏮` / `⏭` | сейчас только `Toast` («следующий трек»): в движке нет списка воспроизведения |
| Фоновое воспроизведение, уведомление, управление с экрана блокировки | нужен `MediaSession` + foreground-сервис; разрешения в манифесте уже объявлены, сервиса нет |
| Сохранение позиции и восстановление сессии | нет аналога `session.json` из Windows-плеера |
| Отображение позиции и длительности на экране | `AudioEngine.PositionMs` обновляется, но в UI не выводится |
| Громкость, повтор, перемешивание | не реализованы |
| Кривая АЧХ эквалайзера, график | в `SoundAdjustActivity` только ползунки |
| Обложка альбома | не извлекается |
| DSD, APE, WavPack | платформенные кодеки их не декодируют; нужен свой декодер или `ffmpeg` через JNI |
| Ресемплинг в 48 кГц | цепочка настраивается на частоту файла (`Chain.Configure(sampleRate)`), `AudioTrack` играет float в этой же частоте; единого 48 кГц, как в Windows-плеере, нет |
| Потоковое чтение через SAF | выбранный документ копируется целиком в `CacheDir` (`CopyToCache`), только потом играет |
| Кэш библиотеки | каждый вызов `ScanAudio` — новый запрос к `MediaStore` |
| Показ ошибок пользователю | все сбои идут в `Console.WriteLine` (видно только в `adb logcat`) |
| Своя иконка и строковые ресурсы | строки вписаны в код по-русски, иконка системная |

## 4. Ассеты

`port/src/WalkmanPort.Android/Assets/` — **239 файлов, 9,37 МБ**.

| Группа | Файлов | Размер | Что это |
|---|---|---|---|
| `cassette/pictures/` | 9 | — | 9 корпусов: `ahf, bhf, chf, duad, jhf, metal, metal_master, ucx, ucx_s` (`.jpg`) |
| `cassette/reels/` | 171 | — | три набора кадров по 57: `chf`, `metal_master`, `other` |
| `firmware/` | 3 | 0,22 МБ | `DseeAi_ICX1293.bin` (60 000 Б), `DseeAi_ICX1293.dcfg` (20 Б), `vinylcoeff.csv` (173 515 Б) |
| `sound/` | 55 | 1,36 МБ | картинки Sound Adjustment из `_out/soundadjust`: варианты `a100` и `a300` (equalizer 6 + 22, presets 6, sourcedirect 6, dcphase 1 + 2, dsee 1 + 2, vinyl 1 + 2, dynamicnormalizer 1 + 2, dsd 1, clearaudioplus 1 + 1) — PNG/WebP |
| `inventory.json` | 1 | — | список того, что разложил скрипт |

Откуда берутся: `port/tools/prepare_assets.py` (Python, запуск из корня рабочей папки —
`python port/tools/prepare_assets.py`). Скрипт копирует:

* `../_out/cassette/pictures/*.jpg` → `Assets/cassette/pictures/`;
* `../_out/cassette/reels/{chf,metal_master,other}/*.jpg` → `Assets/cassette/reels/<стиль>/`;
* `../vendor/etc/{vinylcoeff.csv, DseeAi_ICX1293.bin, DseeAi_ICX1293.dcfg}` → `Assets/firmware/`;
* `../_out/soundadjust/<группа>/<вариант>/*.png|*.webp` → `Assets/sound/<группа>/<вариант>/`;
* пишет `Assets/inventory.json` и печатает счётчики по группам.

Пересборка ассетов нужна только если менялись исходники в `_out/` или `vendor/`.
Про форматы файлов данных — [08-DATA-FILES.md](08-DATA-FILES.md).

## 5. Как собрать APK

Нужен **настоящий Android SDK**, а не только .NET-паки:

| Что | Требование |
|---|---|
| `ANDROID_HOME` | каталог SDK, например `C:\Users\<вы>\AppData\Local\Android\Sdk` |
| Platform | Android 13 / **API 33** (`platforms\android-33`) |
| Build-Tools | `aapt`/`aapt2`, `zipalign`, `apksigner` (например 34.0.0) |
| JDK | 17 (в этой системе есть: `C:\Program Files\Microsoft\jdk-17.0.10.7-hotspot`) |
| .NET SDK | 8.0.410 (`global.json`, `rollForward: latestFeature`) |

Проще всего поставить через Android Studio → SDK Manager. Дальше:

```
set ANDROID_HOME=C:\Users\<вы>\AppData\Local\Android\Sdk
cd port
build.cmd apk
:: или
dotnet build src\WalkmanPort.Android\WalkmanPort.Android.csproj -c Release -p:NuGetAudit=false
```

Результат: `port/src/WalkmanPort.Android/bin/Release/net8.0-android33.0/` (по подсказке
`build.cmd`); при `dotnet build` путь тот же — `bin\Release\net8.0-android33.0\`, файл
`org.walkman.port-Signed.apk` (**требует проверки** — фактическое имя зависит от версии
паков). Установка: `adb install -r <apk>`.

## 6. Почему здесь не собирается

Признаки отсутствия SDK на этой машине:

| Проверка | Результат |
|---|---|
| `$env:ANDROID_HOME`, `$env:ANDROID_SDK_ROOT` | пусто |
| `%LOCALAPPDATA%\Android\Sdk` | нет такого каталога |
| `C:\Program Files\Android` | каталог есть, но пустой |
| `platforms\android-33`, `build-tools\` | отсутствуют (нечего указать в `AndroidSdkDirectory`) |

Фактическая попытка сборки (`dotnet build … -c Release`, всё промежуточное вынесено во
временный каталог, чтобы не трогать проект):

```
Восстановлен …\WalkmanPort.Android.csproj (за 187 мс).
error XA5300: Не удалось найти каталог пакета SDK для Android. Установите пакет SDK…
error XA5300: Чтобы использовать настраиваемый путь SDK для сборки командной строки,
              установите для свойства MSBuild "AndroidSdkDirectory" настраиваемый путь.
Прошло времени 00:00:01,35 — Ошибок: 1
```

Что при этом **есть** на машине:

| Есть | Версия / состояние |
|---|---|
| .NET-паки Android | `Microsoft.Android.Sdk.Windows` 33.0.95, 34.0.154, 35.0.105, 36.1.53; `Microsoft.Android.Ref` — только 34.0.154 и 36.1.53 |
| Что выбралось в сборке | паки `…\Microsoft.Android.Sdk.Windows\34.0.154\tools\Xamarin.Android.Tooling.targets` |
| .NET SDK | 8.0.410, 9.0.301, 10.0.101 (берётся 8.0.410 по `global.json`) |
| JDK | 17.0.10.7 |

То есть `aapt2` из .NET-паков в комплекте есть, но **`aapt`, `zipalign` и `apksigner` из
Build-Tools обязательны** — без них APK не собрать и не подписать. Поэтому SDK в
репозиторий не вложен (это гигабайты), а проект остаётся «готов к сборке на машине с SDK».

Проверено без SDK:

| Проверка | Результат |
|---|---|
| Восстановление пакетов **без интернета** | проходит: `NuGet.config` очищает список источников (`<clear />`), внешних пакетов у проекта нет — только ссылка на `Walkman.Core`; restore занимает ≈0,2 с |
| Привязка версии SDK | `global.json` → 8.0.410, `rollForward: latestFeature` |
| Состав ассетов | 239 файлов, 9,37 МБ, все три набора катушек по 57 кадров |
| Зависимость по коду | проект ссылается только на `Walkman.Core`, а он собирается и проходит 107 проверок (см. [09-TESTING.md](09-TESTING.md)); сам `WalkmanPort.Android` без SDK не компилируется |

## 7. План проверки на телефоне

| № | Шаг | Что должно получиться |
|---|---|---|
| 1 | `adb install -r org.walkman.port-Signed.apk`, запустить | чёрный экран, кассета CHF в центре, внизу транспорт, «выберите файл» |
| 2 | Разрешить доступ к музыке при первом запросе | без разрешения `MediaStore` вернёт пусто — «Музыка не найдена» |
| 3 | **Файл** → выбрать FLAC 24/96 | кассета меняется на `METAL`, строка `METAL • hi-res + Flac • 24/96 кГц`, звук играет |
| 4 | **Файл** → MP3 128 кбит/с | кассета `CHF`, строка `CHF • Mp3 ≤ 128 кбит/с • 128 кбит/с` |
| 5 | **Библиотека** | диалог «Найдено N треков» (лимит 200), выбор играет трек |
| 6 | `⏪` / `⏩` | позиция уезжает на 10 с, катушки крутятся 800 мс и возвращаются в состояние play/pause |
| 7 | `▶`/`⏸` | пауза останавливает катушки, повторное нажатие продолжает с того же места |
| 8 | **Звук** → DSEE AI выключить/включить | разница в верхах слышна на MP3/AAC; внизу окна строка `DSEE AI: моделей 8+1, свёрток 12, полос 24, предсказывает 8, режим stdres` |
| 9 | EQ: пресет `Bright`, потом сдвинуть одну полосу | звук меняется без перезапуска; пресет становится `Custom 1` |
| 10 | Vinyl: тип `Surface noise`, включить | появляется шум/гармоники −50…−60 дБFS, как в консольной версии |
| 11 | Поворот экрана | Activity не пересоздаётся (`configChanges`), кассета перерисовывается без потери трека |
| 12 | Свернуть приложение во время игры | ожидается, что звук продолжается, пока жив процесс; foreground-сервиса нет, поэтому после выгрузки процесса воспроизведение прекращается (**требует проверки** на устройстве) |
| 13 | `adb logcat | findstr "audio:"` | сюда попадают исключения движка (в UI их не видно) |

Дополнительно: `adb shell dumpsys media.audio_flinger` покажет, что вывод идёт через
`AudioTrack` в float с частотой файла, а не 48 кГц — это ожидаемо для текущей реализации.

## 8. Ограничения

* **APK не собран и не проверен на устройстве.** Всё, что описано в §3, — это код,
  проверенный компиляцией ядра и чтением, но не запуском на телефоне.
* Тракт не делает ресемплинг: DSP работает на частоте файла (44,1 / 48 / 96 кГц), поэтому
  поведение фильтров и DSEE зависит от файла, а на Windows-плеере — всегда 48 кГц.
* Выход декодера читается как PCM 16 бит; 24-битные FLAC обрабатываются после усечения
  платформой до 16 бит (**требует проверки** на конкретном устройстве: ключ `pcm-encoding`
  не запрашивается).
* Позиция берётся из `PresentationTimeUs`, то есть отстаёт на задержку `AudioTrack`; в UI
  она всё равно не показывается.
* Нет обработки ошибок в интерфейсе: сбой виден только в `adb logcat` (`Console.WriteLine`).
* Нет своего экрана Now Playing, обложек, плейлистов, фонового сервиса и уведомления —
  приложение по возможностям заметно беднее Windows-версии.
* Только платформенные кодеки: DSD, APE, WavPack не откроются (у Windows-плеера это
  закрывает `ffmpeg`).
* UI целиком на русском и собирается кодом: строковых ресурсов, тем A300 и локализаций нет.
