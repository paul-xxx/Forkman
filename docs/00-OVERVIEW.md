# 00. Обзор проекта (времён порта Walkman)

> Заметка написана до переименования в HODITMAN (v0.3.0): названия эффектов, пути и число тестов
> здесь старые. Как что называется теперь, см. [README.md](README.md).

Порт интерфейса и звуковой части плеера **Sony Walkman** на обычный Android-смартфон
и рабочий плеер для Windows. Данные для порта взяты не «по мотивам», а из самой
прошивки NW-A100 (Android 9) и из APK плеера NW-A300 v3.0.4: правила выбора кассеты,
геометрия экрана, анимация катушек, полосы эквалайзера, коэффициенты Vinyl Processor
и нейросетевая модель DSEE AI.

> **Дисклеймер.** Проект исследовательский, некоммерческий и не связан с Sony.
> Все товарные знаки принадлежат их владельцам. Код написан заново: из прошивки
> извлечены **данные и параметры** (коэффициенты, палитры, таблицы, модель), а также
> прочитанная по байткоду логика, но не скомпилированный код Sony. Порт не
> устанавливается на устройство Walkman и не подменяет его прошивку.

---

## 1. Состояние в двух словах

| Что | Состояние |
|---|---|
| Ядро (логика + DSP, без Android) | готово: `net8.0`, 107 проверок зелёные |
| Плеер для Windows (WPF) | готов и собран: кассета, Now Playing, Sound adjustments, очередь, сессия |
| Консольный плеер (эффекты, спектры, A/B) | готов: `WalkmanPort.exe` + `listen.cmd` |
| Android-приложение | код готов, **APK не собран**: на этой машине нет настоящего Android SDK |
| DSEE AI с моделью из прошивки | работает; анализ/синтез вокруг сети — свои (см. §8) |
| Экран кассеты | воспроизведён по байткоду 1:1 (геометрия, кадры, анимация) |
| Эквалайзер 10 полос | работает; числовые кривые пресетов в APK отсутствуют (см. [10-ROADMAP.md](10-ROADMAP.md)) |

---

## 2. Что перенесено

| Компонент | Что именно | Точность |
|---|---|---|
| **Экран кассеты** | 9 фотографий кассет 720×1280, 3×57 кадров катушек, рамки текста, кегли, поворот −90°, анимация 6.3158°/кадр | **точно** (числа из байткода, ресурсы побайтово из APK) |
| **Правило «качество → кассета»** | `isHires` → кодек → битрейт (пороги 128 000 / 160 000 / 256 000 бит/с) | **точно** (сверено на 216 комбинациях) |
| **Экран Now Playing** | по дизайн-системе A300: фон `#000000`, единственный акцент `#c0a565`, верхняя панель 56dp, Roboto 300/400/500/700 | **по токенам** A300 (`design_tokens.json`) |
| **Sound Adjustment** | пейджер эффектов, эквалайзер 10 полос с кривой, переключатели DSEE / Vinyl / DC Phase / Direct Source | **экраны и логика** из APK 3.0.2; числовые кривые пресетов EQ — свои |
| **DSP-эффекты** | EQ 10 полос ±20 дБ, Clear Bass, DC Phase (9 типов), Dynamic Normalizer, Vinyl Processor | Vinyl — по настоящему CSV; остальное частично эмуляция |
| **DSEE AI** | реальная сеть Sony из `DseeAi_ICX1293.bin`: 9 сетей, 12 свёрток, 24 полосы | **сеть настоящая**, анализ/синтез — свои |

Отдельно: перенесены **данные прошивки** — `vinylcoeff.csv`, контейнер модели DSEE,
палитры и строки интерфейса, кадры катушек и картинки кассет.

---

## 3. Карта репозитория

```
nw_a100/
├─ _in/                       входные APK (то, что разбиралось)
│  ├─ musicplayer/HighResMediaPlayerApp.apk   43 440 311 Б — плеер NW-A300 v3.0.4
│  ├─ soundadjust/SoundEffectApp.apk          14 757 262 Б — звук NW-A300 v3.0.2
│  └─ walkman_proyect/                        справочный материал: 11 APK сторонних
│                                             сборок Walkman + 68 скриншотов UI
├─ system/                    распакованный system.img прошивки NW-A100 (Android 9, icx1293)
│  └─ system/                 priv-app/HighResMediaPlayerApp, app/SoundEffectApp,
│                             priv-app/IzmAudioManager, lib64/libspmedia_walkman.so,
│                             lib64/libaudioprocessing.so, framework/framework-res.apk
├─ vendor/                    распакованный vendor.img: DSP и данные эффектов
│  ├─ etc/                    DseeAi_ICX1293.bin/.dcfg, vinylcoeff.csv, Drangepara*.bin,
│  │                          ClearPhase_*.lps, audio_effects.xml, media_codecs.xml
│  └─ lib64/hw/               audio.primary.icx1293.so (2 728 968 Б), audio.a2dp.icx1293.so
├─ _out/                      РЕЗУЛЬТАТЫ разбора (см. §4)
│  ├─ CASSETTE.md, SOUNDADJUSTMENT.md, README.md
│  ├─ cassette/               картинки, кадры, геометрия, preview, demo (212 файлов)
│  ├─ soundadjust/            раскладки, значения, графика (517 файлов)
│  ├─ a300/                   DEX_INDEX.md, SCREENS_BEHAVIOR.md, DESIGN.md, RESOURCES.md,
│  │                          drawables.md/.tsv, assets_inventory.md, res/, smali/ (114 МБ)
│  └─ dsee/                   DSEE_AI.md, DSEE_IMPLEMENTATION.md, drange.md, clearphase.md,
│                             vinyl_mapping.md, coefficients.npz, *.json
├─ port/                      САМ ПОРТ
│  ├─ docs/                   этот набор документов
│  ├─ src/Walkman.Core/       логика и DSP без Android
│  ├─ src/Walkman.Core.SelfTest/  107 проверок
│  ├─ src/Walkman.Player.Win/     плеер Windows (WPF)
│  ├─ src/Walkman.Port.PC/        консольный плеер
│  ├─ src/WalkmanPort.Android/    Android-приложение
│  ├─ tools/prepare_assets.py     раскладка ассетов в Assets/
│  ├─ build.cmd, listen.cmd       сборка и запуск
│  ├─ demo_out/                   готовые WAV с эффектами (A/B)
│  └─ _shots/                     снимки экранов и тестовые файлы
├─ _work/                     ИНСТРУМЕНТЫ разбора (python-скрипты, дампы)
│  ├─ tools/                  DEX-парсер и дизассемблер, aapt2-обвязка, разбор кассеты
│  ├─ dsee/tools/             ELF-утилиты, разбор модели, Drange, ClearPhase, Vinyl
│  ├─ apk/                    распакованные APK (a100 и a300, плеер и звук)
│  └─ dump/                   текстовые дампы таблиц ресурсов (aapt2)
├─ z1000/NW_WM_FW.ZIP         OTA другой (более старой) модели серии Z1000 — не используется
├─ *.img                      образы прошивки: system 3 145 728 000 Б, vendor 209 715 200 Б
└─ *.zip                      исходные архивы APK (плеер 3.0.4, звук 3.0.2)
```

Прошивка, из которой всё взято: `ro.build.id=4.06.00`, `ro.build.version.release=9`
(SDK 28), `ro.product.device=icx1293`, `ro.product.model=NW-A100Series`,
дата сборки 2021-10-20.

---

## 4. Компонент → код → документация

| Компонент | Где код | Где документация |
|---|---|---|
| Правило «качество → кассета» | `port/src/Walkman.Core/Cassette/CassetteChoice.cs` | [01-CASSETTE-UI.md](01-CASSETTE-UI.md) |
| Геометрия кассеты, текст на наклейке | `port/src/Walkman.Core/Cassette/CassetteLayout.cs` | [01-CASSETTE-UI.md](01-CASSETTE-UI.md) |
| Отрисовка кассеты на Android | `port/src/WalkmanPort.Android/CassetteView.cs` | [01-CASSETTE-UI.md](01-CASSETTE-UI.md), [06-PLAYER-ANDROID.md](06-PLAYER-ANDROID.md) |
| Кассета в Windows-плеере | `port/src/Walkman.Player.Win/CassetteControl.cs` | [05-PLAYER-WINDOWS.md](05-PLAYER-WINDOWS.md) |
| Эквалайзер 10 полос, пресеты | `port/src/Walkman.Core/Sound/Equalizer.cs` | [02-SOUND-ADJUSTMENT.md](02-SOUND-ADJUSTMENT.md), [04-DSP-CHAIN.md](04-DSP-CHAIN.md) |
| Экраны Sound Adjustment | `port/src/WalkmanPort.Android/SoundAdjustActivity.cs`, `SoundWindow.xaml.cs` | [02-SOUND-ADJUSTMENT.md](02-SOUND-ADJUSTMENT.md) |
| Vinyl Processor по настоящему CSV | `port/src/Walkman.Core/Sound/VinylProcessor.cs` | [04-DSP-CHAIN.md](04-DSP-CHAIN.md), [08-DATA-FILES.md](08-DATA-FILES.md) |
| DC Phase Linearizer (9 типов) | `port/src/Walkman.Core/Sound/DcPhaseLinearizer.cs` | [04-DSP-CHAIN.md](04-DSP-CHAIN.md) |
| Dynamic Normalizer | `port/src/Walkman.Core/Sound/DynamicNormalizer.cs` | [04-DSP-CHAIN.md](04-DSP-CHAIN.md), [08-DATA-FILES.md](08-DATA-FILES.md) |
| DSEE AI: контейнер модели, сеть | `port/src/Walkman.Core/Sound/Dsee/DseeAiContainer.cs` | [03-DSEE-HX-AI.md](03-DSEE-HX-AI.md), [08-DATA-FILES.md](08-DATA-FILES.md) |
| DSEE AI: анализ и синтез | `port/src/Walkman.Core/Sound/Dsee/DseeBandExtender.cs` | [03-DSEE-HX-AI.md](03-DSEE-HX-AI.md) |
| Порядок эффектов в тракте | `port/src/Walkman.Core/Sound/DspChain.cs` | [04-DSP-CHAIN.md](04-DSP-CHAIN.md) |
| Настройки эффектов и JSON | `port/src/Walkman.Core/Sound/SoundSettings.cs` | [04-DSP-CHAIN.md](04-DSP-CHAIN.md) |
| Разбор заголовков файлов (FLAC/WAV/AIFF/DSF/MP3) | `port/src/Walkman.Core/Library/StreamInfo.cs` | [08-DATA-FILES.md](08-DATA-FILES.md) |
| Now Playing, очередь, сессия (Windows) | `MainWindow.xaml.cs`, `PlayerEngine.cs`, `WaveOut.cs` | [05-PLAYER-WINDOWS.md](05-PLAYER-WINDOWS.md) |
| Android-плеер: Activity, звук, библиотека | `MainActivity.cs`, `Audio/AudioEngine.cs`, `Library/MediaLibrary.cs` | [06-PLAYER-ANDROID.md](06-PLAYER-ANDROID.md) |
| 107 проверок ядра | `port/src/Walkman.Core.SelfTest/Program.cs` | [09-TESTING.md](09-TESTING.md) |
| Разбор прошивки и APK | `_work/tools/`, `_work/dsee/tools/` | [07-FIRMWARE-REVERSE.md](07-FIRMWARE-REVERSE.md) |
| Что осталось сделать | — | [10-ROADMAP.md](10-ROADMAP.md) |

---

## 5. Быстрый старт

### 5.1 Ядро и тесты (работает без Android SDK)

```powershell
cd port
dotnet build src\Walkman.Core\Walkman.Core.csproj
dotnet run   --project src\Walkman.Core.SelfTest
```

Ожидаемый итог: `ИТОГО: 107 из 107 проверок пройдено — всё зелёное`.
Сборка офлайн (`NuGet.config` очищает список источников), SDK зафиксирован
`global.json` (8.0.410, `rollForward: latestFeature` — проверено на .NET 10.0.101).

### 5.2 Плеер для Windows

```powershell
build.cmd win
src\Walkman.Player.Win\bin\Release\net8.0-windows\WalkmanPlayer.exe
WalkmanPlayer.exe "D:\music\track.flac"     :: сразу открыть файл
```

Самопроверки и снимки экрана — без ручного тыканья:

```powershell
WalkmanPlayer.exe --selftest     :: 107 проверок ядра, отчёт в %TEMP%\walkman-player-selftest.txt
WalkmanPlayer.exe --playtest     :: реальный вывод звука
WalkmanPlayer.exe --uitest       :: прогон меню и экранов
WalkmanPlayer.exe --shot out.png [--cassette|--queue] [файл.flac]
```

### 5.3 Консольный плеер (послушать эффекты)

```powershell
build.cmd pc
listen.cmd                                            :: демо-сигнал со всеми эффектами
listen.cmd --demo --dsee --ab                         :: сравнение «оригинал / обработка»
listen.cmd --in "D:\music\track.flac" --dsee --vinyl surface --eq bright --play --ab
```

Готовые файлы для A/B лежат в `port/demo_out/` — 48 кГц / 16 бит / стерео, встроенный
тест-сигнал (намеренно ограничен 7 кГц, как MP3 128 кбит/с): `1-original.wav`,
`2-dsee.wav`, `4-vinyl-surface.wav`, `6-all.wav` — по 30 с, `3-vinyl-standard.wav` и
`5-eq-bass-dc.wav` — по 24 с, `5-mp3-dsee.wav` — 8 с; `all-effects.wav` (20 с)
собирает `listen.cmd` без аргументов.

### 5.4 APK (нужен настоящий Android SDK)

```powershell
set ANDROID_HOME=C:\Users\<вы>\AppData\Local\Android\Sdk
dotnet build src\WalkmanPort.Android\WalkmanPort.Android.csproj -c Release
:: или: build.cmd apk
```

Нужны Android 13 / API 33 + Build-Tools. Проверено: без настоящего SDK сборка
не проходит даже с вручную собранным каталогом (`aapt2` из .NET-паков есть,
а `aapt`/`zipalign`/`apksigner` из Build-Tools обязательны). Поэтому SDK в
репозиторий не вложен, а APK на этой машине не собран — это задача роадмапа.

Ассеты Android-версии (238 файлов) раскладываются скриптом:

```powershell
python port/tools/prepare_assets.py
```

---

## 6. Что проверено и какими числами

Коротко (подробности и методика — [09-TESTING.md](09-TESTING.md)):

| Проверка | Результат |
|---|---|
| SelfTest ядра | **107 из 107** зелёные |
| Правило выбора кассеты | 18 комбинаций «hi-res × контейнер × кодек × битрейт» дают ту же кассету, что в прошивке; Python/JS-реализация сверена на 216 комбинациях |
| Геометрия кассеты | полотно 720×1280, катушки 175×792 в (240, 286), рамки текста и кегли 40 / 31.5 |
| Анимация катушек | 57 кадров, 6.3158°/кадр, play 3000 мс/оборот, перемотка 1000 мс с реверсом |
| DSEE AI | сеть из прошивки даёт 24 конечных значения; на синусе 400 Гц добавляет **+2.4 дБ выше 10 кГц**; 5.7 мс на блок 2048 при бюджете 42.7 мс |
| DSEE: стыки блоков | максимальный шаг сигнала на стыке **0.0327** против 0.0327 внутри блока (было 0.2313 — в 7 раз хуже) |
| Vinyl | 20 типов, 5 блоков CSV, коэффициенты считаются из `type/order/fc/gain/qval` |
| STFT/ISTFT «сквозной» | коэффициент передачи 0.999, NaN нет |

---

## 7. Ключевые факты о технологии

* **Кассета выбирается по качеству файла, а не по вкусу.** Сначала флаг hi-res из
  медиатеки, затем кодек, затем битрейт. Всего **9 кассет**: `metal_master`, `metal`,
  `ucx`, `ucx_s`, `duad`, `jhf`, `ahf`, `bhf`, `chf`. AIFF проверяется до кодека.
  у `MP3/AAC/WMA` — по битрейту: до 128 000 включительно → `chf`, свыше 128 000 до
  160 000 → `bhf`, свыше 160 000 до 256 000 → `ahf`, свыше 256 000 → `jhf`.
* **Эквалайзер — 10 полос**: 31 / 62 / 125 / 250 / 500 Гц, 1 / 2 / 4 / 8 / 16 кГц,
  диапазон ±20 дБ, шаг API 1 дБ. Пресеты `Off, Bright, Excited, Mellow, Relaxed,
  Vocal, Custom 1, Custom 2` — но **числовых кривых в APK нет**, их строит сервис.
* **Vinyl Processor работает по настоящему `vendor/etc/vinylcoeff.csv`**: файл 173 515 Б,
  24 строки × 1043 колонки, четыре строки заголовка, ключи `0…19`; пять блоков —
  `vinyl_vib`, `arm_resonance`, `stylus_scratch`, `surface_noise`, `cartridge`.
  Тип из UI (Standard / Arm resonance / Turntable / Surface noise → 1…4) — это
  номер строки CSV. Биквады считаются в рантайме, колонки `iir2_a0/a1/a2` — не
  коэффициенты (во всех строках 1.0).
* **DSEE AI — настоящая нейросеть Sony.** `DseeAi_ICX1293.bin` (60 000 Б) состоит из
  512-байтового заголовка, зашифрованного XOR-гаммой 64-битного LCG, секции моделей
  и ASCII-хвоста. Внутри **9 сетей** формата `libnn`/`SequentialModel`: 8 для stdres
  и 1 для highres, по 12 свёрток, int8-веса и float32-смещения, 24 полосы,
  предсказываемое число полос `A = 8,7,6,5,4,3,2,2`. Сеть предсказывает **огибающие**
  отсутствующих верхних полос, а не «дорисовывает» звук.
* **DSEE ничего не делает с низом.** Полосы, где сигнал уже есть, проходят насквозь;
  синтезируется только отрезанный верх — по уровню предсказанной огибающей.
* **DSEE умеет апсемплинг ×1 / ×2 / ×4** (проверка `out == in`, `out == 2·in`,
  `out == 4·in` в `check_dsx_param`); в порте это пока не воспроизведено.
* **Оформление — три правила Sony**: фон `#000000`, единственный акцент — золото
  `#c0a565`, шрифт только Roboto с числовым весом 300/400/500/700. Градиентов и
  декоративных теней в ресурсах **нет вообще**.

---

## 8. Что не является точной копией

| Что | Как сделано в порте | Где разбор |
|---|---|---|
| Анализ/синтез DSEE | свой потоковый STFT с потоковым перекрытием, привязка гармоник по фазе, уровень по огибающей; в прошивке — банк IIR + `dsx_v2_FIR_2band_filtering` + `dsx_v2_FIR_filtering_upcon` | [03-DSEE-HX-AI.md](03-DSEE-HX-AI.md) |
| Кривые пресетов EQ | свои (в APK только имена пресетов и номер, значения строит сервис) | [02-SOUND-ADJUSTMENT.md](02-SOUND-ADJUSTMENT.md) |
| Clear Bass | своя полка 62 Гц ±10 дБ: регулятора в этих APK нет вовсе, есть только сервисный ключ `izm_eq_tone_band_bass` | [04-DSP-CHAIN.md](04-DSP-CHAIN.md) |
| DC Phase Linearizer | аппроксимация allpass-цепочкой для 9 типов | [04-DSP-CHAIN.md](04-DSP-CHAIN.md) |
| Dynamic Normalizer | AGC-заготовка; таблицы `Drangepara*.bin` разобраны как массив `float32`, но не восстановлены в параметры | [04-DSP-CHAIN.md](04-DSP-CHAIN.md) |
| Vinyl: порядок и уровень | порядок блоков и мастер-уровень «мокрой» части — свои (в HAL их задаёт DSP) | [04-DSP-CHAIN.md](04-DSP-CHAIN.md) |
| Порядок эффектов в тракте | свой: DSEE → EQ → Clear Bass → DC Phase → Vinyl → Normalizer; в прошивке порядок задаёт HAL | [04-DSP-CHAIN.md](04-DSP-CHAIN.md) |
| ClearPhase | данные `.lps` разобраны (спектр КИХ, int16 Q12, XOR по LCG), в тракт не включены | [08-DATA-FILES.md](08-DATA-FILES.md) |

Принципиальная причина: DSP живёт внутри `vendor/lib64/hw/audio.primary.icx1293.so`
(AArch64, привязка к ALSA/DSP платы `icx1293`), а хост — перепатченный
`libaudioprocessing.so` с `izm::android::dseeprocessor`. На чужом телефоне этот HAL
не загрузится, а `vendor/etc/audio_effects.xml` содержит только стоковые
AOSP-библиотеки (`bundle`, `reverb`, `visualizer`, `downmix`, `loudness_enhancer`,
`dynamics_processing`), то есть Sony-эффекты через `AudioEffect` не выставляются.
Поэтому переносятся **данные и параметры**, а обработка написана своя — она работает
на любом устройстве.

---

## 9. Куда дальше

Порядок работ, сложность и критерии готовности — в [10-ROADMAP.md](10-ROADMAP.md).
Главное «на слух»: точная раскладка 24 полос и фильтры синтеза DSEE, точные кривые
пресетов EQ, Drange → Dynamic Normalizer и ClearPhase в тракте. Главное для
мобильного плеера: сборка APK на машине с Android SDK, тест на телефоне,
MediaSession с foreground-сервисом, плейлисты и DSD-декодер.
