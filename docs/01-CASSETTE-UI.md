# 01 — Экран кассеты (Cassette UI)

> Заметка написана до переименования в HODITMAN (v0.3.0): названия эффектов, пути и число тестов
> здесь старые. Как что называется теперь, см. [README.md](README.md).

Документ описывает экран «кассета» плеера Sony Walkman (NW-A100 из прошивки и NW-A300
v3.0.4): как прошивка выбирает одну из девяти кассет по качеству файла, какая у экрана
геометрия, как рисуется рукописный текст на наклейке и как анимируются катушки. Затем —
как это повторено в порте (`port/src/`), что проверено и чего не хватает.

Все пути ниже — от корня рабочей папки `nw_a100`. Первичный разбор прошивки —
`_out/CASSETTE.md`, машиночитаемая спецификация — `_out/cassette/geometry.json`.

## Содержание

1. [Кратко](#1-кратко)
2. [Откуда взято](#2-откуда-взято)
3. [Правило выбора кассеты](#3-правило-выбора-кассеты)
4. [Откуда в порте берётся hi-res](#4-откуда-в-порте-берётся-hi-res)
5. [Девять кассет: файлы и что на них нарисовано](#5-девять-кассет-файлы-и-что-на-них-нарисовано)
6. [Геометрия экрана](#6-геометрия-экрана)
7. [Анимация катушек](#7-анимация-катушек)
8. [Как это повторено в порте](#8-как-это-повторено-в-порте)
9. [Как проверить и отладить](#9-как-проверить-и-отладить)
10. [Ограничения и что не проверено](#10-ограничения-и-что-не-проверено)
11. [Связанные документы](#11-связанные-документы)

## 1. Кратко

* Экран кассеты — это **не видео и не GIF**. Это `SurfaceView` размером 720×1280, на
  который каждый кадр рисуются три слоя: фотография кассеты, рукописный текст на наклейке
  и кадр с катушками. Пока катушки крутятся, поток отрисовки перезапускает себя каждые
  **30 мс**.
* Какая из **9 кассет** показывается — решает
  `CassetteTapeParts.calculateCassetteTapeImage(PlayItemInfo)` по трём вещам: флаг
  «hi-res» из медиатеки, кодек и (для сжатых) битрейт. Контейнер AIFF проверяется
  отдельно и **до** кодека.
* Геометрия (рамки текста, кегли, baselines), поворот текста −90°, обрезка «…» по высоте
  рамки, 57 кадров катушек и формулы их вращения восстановлены из байткода и совпадают
  в обеих сборках.
* В порте экран повторён 1:1 по числам (`CassetteLayout`, `CassetteChoice`,
  `ReelAnimator`) и по порядку отрисовки (`CassetteControl`). Отличия: шрифт (Segoe UI
  вместо Roboto), цвет «чернил» зафиксирован `#141414`, обрезка строки считается вручную
  по ширине `FormattedText`, а не `TextUtils.ellipsize`.

## 2. Откуда взято

| Что | Где |
|---|---|
| Код экрана | `system/priv-app/HighResMediaPlayerApp.apk` (прошивка NW-A100, пакет `com.sony.walkman.highresmediaplayer`) и `_in/musicplayer/HighResMediaPlayerApp.apk` v3.0.4 (NW-A300, Android 14) — имена классов и логика совпадают |
| Картинки кассет | `res/drawable/ic_audio_play_cassette_*_picture.jpg`, 720×1280 |
| Катушки | `res/drawable/ic_audio_play_tape_reel_{chf,metal_master,other}_00..56.jpg`, 175×792 |
| «Плёнка» (level-list) | `res/drawable/cassette_tape_{chf,metal_master,other}_axis_drawables.xml` — 57 `item`, level N → кадр NN |
| Разметка | `res/layout/fragment_cassette_tape.xml` — `FrameLayout` → `SurfaceView @id/cassette_tape` |
| Классы | `presenter/musicplayer/CassetteTape{Parts,BodyParts,MetaDataParts,TitleDataParts,TitleAndArtistDataParts,Axis,AxisAnimator,Presenter,ThreadHolder,Fragment}.java` |
| Порт | `port/src/Walkman.Core/Cassette/CassetteChoice.cs`, `CassetteLayout.cs`, `port/src/Walkman.Player.Win/CassetteControl.cs`, `port/src/WalkmanPort.Android/CassetteView.cs` |

Все 9 картинок и все 171 кадр катушек в двух сборках **побайтово одинаковы** (сверено по
SHA-256), отличаются только скомпилированные XML из-за другой таблицы ресурсов. Значит
вытащенный набор — это ровно то, что рисует NW-A100.

### 2.1 Что лежит в `_out/cassette/`

```text
pictures/             9 JPEG 720×1280: ahf, bhf, chf, duad, jhf, metal, metal_master, ucx, ucx_s
pictures/webp/        те же девять в WebP (легче по весу)
reels/chf/            frame_00..56.jpg (175×792) — «плёнка» для кассеты CHF
reels/metal_master/   frame_00..56.jpg — для Metal Master
reels/other/          frame_00..56.jpg — для всех остальных кассет
reels/strip/          chf_57x175x792.jpg/.webp и такие же полосы metal_master / other:
                      те же 57 кадров одной горизонтальной лентой (шаг 175 px)
drawables/            xmltree трёх level-list'ов — видно, какой level какой кадр
preview/              chf, ucx, metal, metal_master, duad .png + all_9.png (контактный лист)
logic/                cassette_choice.py / .js — та же логика выбора кассеты, готовая к вставке
demo/index.html       живая реконструкция экрана: кодек/битрейт/hi-res, текст, play/pause/FF/REW
assets.json           инвентарь: файлы, размеры, байты; первый (шумный) проход измерений
geometry.json         вся спецификация из §3–§7 машиночитаемо
reel_rotation.json    измерения поворота катушек по кадрам (стиль chf)
strings_cassette.tsv  строки интерфейса про кассету, EN + RU
```

## 3. Правило выбора кассеты

Метод `CassetteTapeParts.calculateCassetteTapeImage(PlayItemInfo)`:

1. спрашивается флаг hi-res: `TrackUtil.isHiresContent()` → `TrackInfo.mIsHires`
   (выставляется сканером медиатеки при индексации, **на месте не вычисляется**);
2. для hi-res — только кодек;
3. для не-hi-res — сначала контейнер (`AIFF`), затем кодек, затем (для сжатых) битрейт.

### 3.1 Полная таблица правил

| hi-res | Условие | Кассета | Примечание |
|---|---|---|---|
| да | `FLAC`, `MQA_FLAC`, `ALAC`, `PCM`, `APE` | `metal` | |
| да | `DSD` | `metal_master` | единственная кассета без исполнителя |
| да | `UNKNOWN` | `chf` | |
| да | `MP3`, `AACLC`, `HEAAC`, `WMA` | `chf` | в лог: `Error: music is high res, but illegal codec in cassette tape` |
| нет | контейнер `AIFF` (**проверяется до кодека**) | `ucx_s` | |
| нет | `FLAC`, `MQA_FLAC`, `ALAC`, `APE` | `ucx` | |
| нет | `PCM` | `duad` | |
| нет | `DSD` | `chf` | в лог: `Error: music is low res, but illegal codec in cassette tape` |
| нет | `UNKNOWN` | `chf` | |
| нет | `MP3`/`AACLC`/`HEAAC`/`WMA`, битрейт ≤ 128 000 бит/с | `chf` | |
| нет | то же, 128 000 < битрейт ≤ 160 000 | `bhf` | |
| нет | то же, 160 000 < битрейт ≤ 256 000 | `ahf` | |
| нет | то же, битрейт > 256 000 | `jhf` | |

Границы сравниваются с `PlayItemInfo.mBitRate` (бит/с) и **включительные сверху**: ровно
128 000 → `chf`, ровно 160 000 → `bhf`, ровно 256 000 → `ahf`. В байткоде это поля
`MAX_BIT_RATE_OF_{AHF,BHF,CHF}` класса `CassetteTapeParts`. Соответствие «кодек → кассета»
вытащено из таблиц `switch` и `$SwitchMap` в `<clinit>` (порядок констант `Codec`,
`Format`, `PlayState`), поэтому это не догадка.

### 3.2 Порт правила

`port/src/Walkman.Core/Cassette/CassetteChoice.cs`:

```csharp
public static CassetteDecision Choose(bool isHires, Codec codec,
                                      Container container = Container.Other, int bitrate = 0)
```

* Возвращает `CassetteDecision(Kind, Reason, Log?)` — `Reason` нужен для отладки и
  подсказок в интерфейсе, `Log` — то самое сообщение про «illegal codec».
* Та же логика продублирована на Python и JS (`_out/cassette/logic/cassette_choice.py`,
  `.js`) и сверена на 216 комбинациях «hi-res × контейнер × кодек × битрейт» — расхождений
  с прошивкой нет.
* В self-test (`port/src/Walkman.Core.SelfTest/Program.cs`) зафиксированы 18 граничных
  комбинаций, включая 128 000 / 128 001 / 160 000 / 160 001 / 256 000 / 256 001.

## 4. Откуда в порте берётся hi-res

В прошивке флаг приходит из медиатеки. В порте медиатеки нет, поэтому признак
вычисляется по параметрам потока (`CassetteChoice.IsHiresByStream`, `TrackInfo.IsHires`):

```csharp
codec == Codec.Dsd || bitDepth > 16 || sampleRate > 48_000
```

Источник параметров зависит от платформы:

| Платформа | Откуда `sampleRate` / `bitDepth` / `bitRate` |
|---|---|
| Android-порт | `MediaStore` (длительность, теги) → `MediaMetadataRetriever` (`BITRATE`, `SAMPLERATE`) → `MediaLibrary.ProbeBitDepth()` (FLAC STREAMINFO, WAV `fmt `) → при необходимости `StreamInfo` |
| Windows-плеер | `ffprobe` (`stream=codec_name,sample_rate,bits_per_raw_sample,bits_per_sample,bits_per_coded_sample,bit_rate`) в `MediaProbe.Probe()`; если ffprobe недоступен — `StreamInfo` |
| Тесты и ядро | `StreamInfo.TryRead(path, out rate, out depth, out bitRate)` |

`port/src/Walkman.Core/Library/StreamInfo.cs` читает только первые 16 КБ файла, без
декодирования и внешних утилит:

| Контейнер | Признак | Что и где читается |
|---|---|---|
| FLAC | `fLaC` | цепочка блоков метаданных; блок `STREAMINFO` (тип 0): 8 упакованных байт → `sampleRate = (packed >> 44) & 0xFFFFF`, `bitDepth = ((packed >> 36) & 0x1F) + 1` |
| WAV | `RIFF`…`WAVE` | чанк `fmt `: `sampleRate` (+4), `byteRate * 8` → битрейт (+8), `bitsPerSample` (+14); если ≤ 0 → 16 |
| AIFF / AIFC | `FORM`…`AIFF`/`AIFC` | чанк `COMM`: `bitDepth` (+6, big-endian), `sampleRate` из 80-битного IEEE 754 extended (+8) |
| DSF | `DSD ` | чанк `fmt ` по смещению 28: `sampleRate` (+56), `bitsPerSample` (+60); по умолчанию 1 бит |
| MP3 | `0xFF 0xEx` | пропуск ID3v2 (`10 + syncsafe size`), поиск синхрослова: версия, слой, индекс битрейта и частоты; биты считаются 16 |

Отсюда практические следствия:

| Файл | Параметры | hi-res | Кассета |
|---|---|---|---|
| `.flac` 24 бит / 96 кГц | из STREAMINFO | да | `METAL` |
| `.flac` 16 бит / 44.1 кГц | из STREAMINFO | нет | `UCX` |
| `.wav` 24/96 | из `fmt ` | да | `METAL` |
| `.wav` 16/44.1 | из `fmt ` | нет | `DUAD` |
| `.mp3` 320 кбит/с | из первого кадра | нет | `JHF` |
| `.mp3` 128 кбит/с | из первого кадра | нет | `CHF` |
| `.dsf` | из `fmt ` | да (кодек DSD) | `METAL MASTER` |
| `.aiff` | из `COMM` | нет | `UCX-S` |
| `.m4a` (ALAC) | **парсера MP4-атомов нет** | не определяется | `UCX` — требует доработки, см. §10 |

## 5. Девять кассет: файлы и что на них нарисовано

Все картинки — JPEG **720×1280** без плотностного квалификатора (Sony положила их в
`drawable/`, Android масштабирует из базовой 160 dpi). В порте — `assets/cassette/pictures/<имя>.jpg`.

| Файл | Ресурс в APK | Что нарисовано | Когда выбирается | Набор катушек |
|---|---|---|---|---|
| `chf.jpg` | `ic_audio_play_cassette_chf_picture` (`0x7f0800df`) | прозрачный корпус в сборе, **оранжевая** полоса, надпись «SONY CHF 46», `TYPE I / NORMAL POSITION`, шкала счётчика | MP3/AAC/WMA ≤ 128 кбит/с; неизвестный кодек; DSD в не-hi-res; hi-res с «незаконным» кодеком | `chf` |
| `bhf.jpg` | `…_bhf_picture` (`0x7f0800de`) | то же, **зелёная** полоса, «SONY BHF 46» | 128 < битрейт ≤ 160 кбит/с | `other` |
| `ahf.jpg` | `…_ahf_picture` (`0x7f0800dd`) | то же, **синяя** полоса, «SONY AHF 46» | 160 < битрейт ≤ 256 кбит/с | `other` |
| `jhf.jpg` | `…_jhf_picture` (`0x7f0800e1`) | то же, **светло-серая (серебристая)** полоса, «SONY JHF 46» | битрейт > 256 кбит/с | `other` |
| `ucx.jpg` | `…_ucx_picture` (`0x7f0800e4`) | то же, **фиолетовая** полоса, «SONY UCX 46», `TYPE II / HIGH POSITION` | не-hi-res FLAC / MQA / ALAC / APE | `other` |
| `ucx_s.jpg` | `…_ucx_s_picture` (`0x7f0800e5`) | то же, **тёмно-красная (бордовая)** полоса, «SONY UCX-S 46» | не-hi-res, контейнер AIFF (проверяется до кодека) | `other` |
| `duad.jpg` | `…_duad_picture` (`0x7f0800e0`) | то же, **бежевая** полоса, «SONY DUAD 46» | не-hi-res PCM (WAV) | `other` |
| `metal.jpg` | `…_metal_picture` (`0x7f0800e3`) | **чёрный** корпус, золотая накатка: «METALLIC 46», `TYPE IV (METAL) POSITION`, `46 MINUTES (23 MIN. EACH SIDE)`, золотая стрелка и логотип SONY | hi-res FLAC / MQA / ALAC / PCM / APE | `other` |
| `metal_master.jpg` | `…_metal_master_picture` (`0x7f0800e2`) | **белый керамический** корпус другой конструкции: без прозрачного окна и винтов, «Metal Master 46», `CERAMIC COMPOSITE`, круглая шкала сбоку | hi-res DSD | `metal_master` |

Номера id в прошивке NW-A100 другие (`0x7f08009d`…`0x7f0800a5`), сами файлы совпадают.

Важно: **Metal Master — единственная кассета без строки исполнителя** (на ней есть только
название) и единственная со своим набором кадров катушек.

## 6. Геометрия экрана

### 6.1 Система координат и порядок отрисовки

Полотно — 720×1280 (родное разрешение NW-A100/A300), рисование идёт **без масштаба**:
`lockHardwareCanvas()` → `drawColor(0, CLEAR)` → все части → `unlockCanvasAndPost()`.
Порядок частей задаётся списком в `CassetteTapePresenter.<init>`:

| № | Часть | Что | Рамка |
|---|---|---|---|
| 1 | `CassetteTapeBodyParts` | фотография кассеты | `Rect(0, 0, 720, 1280)` — `drawBitmap(photo, null, FRAME, null)` |
| 2 | `CassetteTapeTitleAndArtistDataParts` (или `…TitleDataParts`) | рукописный текст на наклейке | см. §6.2 |
| 3 | `CassetteTapeAxis` | кадр с катушками — **поверх текста** | `Rect(240, 286, 415, 1078)`, картинка 175×792 |

### 6.2 Рамки текста, кегли, baselines

| Группа | Кассеты | Рамка `(left, top, right, bottom)` | baseline названия | baseline исполнителя | Кегль | Доступная длина строки |
|---|---|---|---|---|---|---|
| `metal` | metal | `(66, 211, 174, 1091)` | 41 | 97 | 40 | 880 px |
| `other` | ahf, bhf, chf, duad, jhf | `(114, 201, 222, 1161)` | 41 | 95 | 40 | 960 px |
| `ucx` | ucx, ucx_s | `(120, 216, 206, 1148)` | 33 | 81 | 31.5 | 932 px |
| `metal_master` | metal_master | `(108, 558, 159, 1170)` | 41 | — | 40 | 612 px |

Доступная длина строки — это `frame.bottom − frame.top`, потому что после поворота на
−90° длина строки идёт по вертикали.

### 6.3 Как рисуется текст (`CassetteTapeMetaDataParts.drawMetaData`)

1. `text.toUpperCase(Locale.getDefault())`
2. `TextUtils.ellipsize(text, paint, frame.height(), TruncateAt.END)` — текст обрезается
   «…» **по высоте рамки** (не по ширине вида);
3. `canvas.save(); canvas.translate(frame.left, frame.bottom); canvas.rotate(-90);
   canvas.drawText(text, x = 0, y = baseline, paint); canvas.restore();`

После `rotate(-90°)` локальная ось X смотрит вверх экрана, локальная Y — вправо. Значит:

* строка начинается в точке `(frame.left + baseline, frame.bottom)` и идёт **вверх**;
* `baseline` — отступ **вправо** от левой границы рамки: у группы `other` две строки
  стоят на `x = 114 + 41 = 155` и `x = 114 + 95 = 209`; у `metal` — `107` и `163`;
* у `ucx` — `153` и `201`; у `metal_master` — одна строка на `149`.

Свойства шрифта:

| Свойство | Значение |
|---|---|
| Антиалиас | включён |
| Выравнивание | `Align.LEFT` |
| Вес | `@integer/font_weight_Me` = **500** (Medium) |
| Цвет | `ColorTheme.getColor(context, android.R.attr.textColorPrimaryInverse)` — берётся из темы, токен `@color/C5` = **`#de000000`** (чёрный 87 %) |
| Подстановка вместо пустого названия | `@string/ID500008` = `"Unknown"` (RU: «Нет данных») |
| Пустой исполнитель | пустая строка (рамка исполнителя остаётся) |

Шрифт в APK свой не подключается: это системный Roboto с числовым весом, поэтому
«правильный» вид — Roboto Medium 40 px (31.5 px для UCX), а не какой-то Sony-шрифт.

## 7. Анимация катушек

### 7.1 Кадры

| Параметр | Значение |
|---|---|
| Кадров на полный оборот | **57** |
| Номинальный шаг | `360 / 57` ≈ **6.3158°** на кадр |
| Размер кадра | 175×792 |
| Позиция в кадре | `(240, 286)` |
| Направление при росте `level` | **против часовой стрелки** |
| Визуальный период | **19 кадров** (`57 / 3`), потому что у втулки три спицы |

Измерения по самим картинкам (`_out/cassette/reel_rotation.json`, стиль `chf`): средний
шаг **5.838°** на кадр, суммарно 326.9° за 56 шагов; фазовая проверка «кадр 0 → кадр 19 =
120.0°, кадр 0 → кадр 38 = 240.0°». Разница с номинальными 6.3158° — шум регистрации
(катушка мелкая, со спицами), а не другая скорость. В `_out/cassette/assets.json` лежит
**первый, более шумный** проход измерений (`mean_step_deg` = −8.412 для `chf`) — его
использовать не нужно.

Набор кадров выбирается только по картинке кассеты:

| Картинка кассеты | Набор |
|---|---|
| `metal_master` | `cassette_tape_metal_master_axis_drawables` |
| `chf` | `cassette_tape_chf_axis_drawables` |
| всё остальное (metal, ucx, ucx_s, duad, ahf, bhf, jhf) | `cassette_tape_other_axis_drawables` |

### 7.2 Длительности по состояниям

| Состояние | мс на оборот | мс на кадр | Реверс |
|---|---|---|---|
| `PLAYING` | **3000** | ≈ 52.63 | нет |
| `FF`, `PAUSED_FF` | **1000** | ≈ 17.54 | нет |
| `REW`, `PAUSED_REW` | **1000** | ≈ 17.54 | **да** (`level` уменьшается) |
| `PAUSED` | — | — | `stopAnimation()`, кадр замирает |

### 7.3 Формулы (`CassetteTapeAxisAnimator` → `ReelAnimator`)

```text
durationMillisPerFrame = длительность / 57.0
n = (int)((uptimeMillis - previousFrameTimeMillis) / durationMillisPerFrame)
если n > 0:
    level = reversed ? (level - n + 57) % 57 : (level + n) % 57
    drawable.setLevel(level)
    previousFrameTimeMillis += n * durationMillisPerFrame
```

Ключевое: кадры **пропускаются по времени**, а не «+1 за тик». Пока идёт анимация, цикл
перерисовки перезапускает себя через `ANIMATION_LOOP_DELAY_MILLIS = 30` мс.

Тот же код в порте (`port/src/Walkman.Core/Cassette/CassetteLayout.cs`):

```csharp
public void SetState(PlayState state)      // Playing → 3000; FF/PausedFF → 1000; Rew/Rewind → 1000 с реверсом
public bool Advance(double nowMillis)      // возвращает true, если кадр изменился
public static int FrameAfter(int level, int frames, bool reversed)
public const double DegreesPerFrame = 360.0 / FrameCount;   // ≈ 6.3158
public const int FramesPerVisiblePeriod = FrameCount / 3;    // 19
```

## 8. Как это повторено в порте

### 8.1 Файлы и роли

| Файл | Роль |
|---|---|
| `port/src/Walkman.Core/Cassette/CassetteChoice.cs` | 9 кассет (`CassetteKind`), кодек/контейнер, правило выбора, `IsHiresByStream`, `ReelStyle`, `TextStyle`, `FileName` |
| `port/src/Walkman.Core/Cassette/CassetteLayout.cs` | полотно 720×1280, катушки `(240,286,415,1078)`, 4 текстовые модели, `UnknownTitle`, `PlayState`, `ReelAnimator` |
| `port/src/Walkman.Core/Library/StreamInfo.cs` | разбор заголовков FLAC/WAV/AIFF/DSF/MP3 |
| `port/src/Walkman.Core/Library/TrackInfo.cs` | кодек/контейнер по расширению, `IsHires`, `Decision` |
| `port/src/Walkman.Player.Win/CassetteControl.cs` | отрисовка экрана в WPF (`FrameworkElement.OnRender`), кэш картинок и кадров, `DispatcherTimer` 30 мс |
| `port/src/WalkmanPort.Android/CassetteView.cs` | то же на Android (`View.OnDraw`), `PostOnAnimation` |
| `port/src/WalkmanPort.Android/Assets/cassette/{pictures,reels}/` | 9 картинок и 171 кадр (3 набора по 57); раскладываются скриптом `port/tools/prepare_assets.py` |

### 8.2 Порядок отрисовки и масштабирование канвы в элемент

`CassetteControl.OnRender`:

1. заливается чёрным (`Brushes.Black`) — на случай, если ассеты не загрузились;
2. считается **равномерный** масштаб `scale = min(w / 720, h / 1280)` и центрирующие
   сдвиги `ox = (w − 720·scale) / 2`, `oy = (h − 1280·scale) / 2`;
3. накладываются `TranslateTransform(ox, oy)` → `ScaleTransform(scale, scale)` →
   `PushClip(Rect(0, 0, 720, 1280))`;
4. **1)** корпус в `Rect(0, 0, 720, 1280)` → **2)** название и исполнитель →
   **3)** кадр катушек в `Rect(240, 286, 415, 1078)`;
5. три `Pop()` — снимаются clip и обе трансформации.

Android-версия отличается: там `canvas.Scale(sx, sy)` по осям независимо (растяжение на
всю вьюху), без сохранения пропорций и без центрирования — как `SurfaceView` во весь экран
в прошивке.

### 8.3 Кэширование

* `Dictionary<string, BitmapSource?> _pictures` — картинка кассеты декодируется один раз
  на имя; при смене трека берётся из кэша.
* `Dictionary<string, BitmapSource?[]> _reels` — при первом обращении к стилю грузятся
  **все 57 кадров** (`assets/cassette/reels/<стиль>/frame_NN.jpg`), дальше только выборка
  по индексу.
* `BitmapImage` создаётся с `CacheOption = OnLoad` и **`Freeze()`** — это обязательно для
  отрисовки из UI-потока и заметно дешевле при повторных кадрах.
* Перерисовка вызывается только когда кадр реально изменился: `Tick()` дёргает
  `InvalidateVisual()` лишь при `Advance(...) == true`. Таймер (`DispatcherTimer`,
  `DispatcherPriority.Render`, 30 мс) стартует на `Playing`/`FF`/`REW` и останавливается
  на паузе.

### 8.4 Текст: отличия от прошивки

```csharp
string upper = string.IsNullOrWhiteSpace(text) ? CassetteLayout.UnknownTitle : text.ToUpperInvariant();
double available = model.Frame.Height;
// …обрезка: пока ширина FormattedText больше available, отрезаем по символу и добавляем «…»
dc.PushTransform(new TranslateTransform(model.Frame.Left, model.Frame.Bottom));
dc.PushTransform(new RotateTransform(-90));
dc.DrawText(formatted, new Point(0, baseline - formatted.Baseline));
```

| Что | Прошивка | Порт |
|---|---|---|
| Шрифт | Roboto, вес 500 | `Segoe UI`, `FontWeights.Medium` (`Typeface`) |
| Цвет | `textColorPrimaryInverse` = `#de000000` из темы | зафиксирован `#141414` (`Color.FromRgb(20, 20, 20)`) |
| Обрезка | `TextUtils.ellipsize(..., frame.height(), END)` | цикл по символам с пересчётом `FormattedText` |
| Верхний регистр | `toUpperCase(Locale.getDefault())` | `ToUpperInvariant()` |
| Поворот/сдвиг | `translate(left, bottom)` → `rotate(−90)` | те же две трансформации |

Цвет расходится сознательно: значение темы на устройстве берётся из активной темы
приложения, а в порте темы нет. `#141414` визуально соответствует `#de000000` на светлой
наклейке.

## 9. Как проверить и отладить

### 9.1 Эталонные рендеры и снимки

| Файл | Что показывает |
|---|---|
| `_out/cassette/preview/all_9.png` | контактный лист всех девяти кассет с подписями («CHF (MP3/AAC ≤ 128)», «METAL (hi-res lossless)», «METAL MASTER (DSD)» и т. д.) — самый быстрый способ свериться, «та ли кассета» |
| `_out/cassette/preview/{chf,ucx,metal,metal_master,duad}.png` | эталонные рендеры по спецификации 720×1280: по ним сверялись координаты. Для `ahf`, `bhf`, `jhf`, `ucx_s` рендеров нет — рамка у них общая с группой `other`, но отдельного подтверждения нет |
| `port/_shots/cassette.png` | экран кассеты Windows-плеера целиком (с транспортной плашкой) |
| `port/_shots/mp3_320_cassette.png` | MP3 320 кбит/с → кассета **JHF** |
| `port/_shots/hires_cassette.png` | FLAC hi-res → **METALLIC 46**, текст «TAPE TEST / SONY WALKMAN» снизу вверх, катушки `other` |

### 9.2 Автопроверки

`dotnet run --project port/src/Walkman.Core.SelfTest` — 107 проверок, из них по кассете:

* 18 комбинаций «hi-res × контейнер × кодек × битрейт» дают ту же кассету, что прошивка;
* геометрия: полотно `720×1280`, катушки `(240,286,415,1078)`, рамки `metal`
  `(66,211,174,1091)`, `other` `(114,201,222,1161)`, `ucx` `(120,216,206,1148)`,
  `metal_master` `(108,558,159,1170)`;
* кегли `40` / `31.5`, `Metal Master` — единственная без исполнителя;
* катушки: 57 кадров, `DegreesPerFrame == 360/57`, `FramesPerVisiblePeriod == 19`,
  play 3000 мс/оборот, перемотка 1000 мс и реверс, `FrameAfter(0,2,true) == 55`,
  `FrameAfter(56,2,false) == 1`;
* чтение параметров из реальных файлов `port/_shots/media/` (`flac_44100_24`,
  `flac_44k_16`, `flac_88200_24`, `hires_test`, `mp3_64…mp3_320`, `pcm_44k_16`) и
  правильная кассета из этих параметров.

`WalkmanPlayer.exe --selftest` дополнительно проверяет, что картинка кассеты для текущего
трека действительно существует на диске, и прогоняет `ReelAnimator`.

### 9.3 Быстрая диагностика

* «Не та кассета» → распечатать `TrackInfo.Decision` (`Kind` + `Reason` + `Log`): там
  написано, какой кодек, какой контейнер и какой битрейт увидел порт.
* «Кассета правильная, но пустая наклейка» → проверить `TitleText`/`ArtistText` в
  `CassetteControl`: при пустом названии печатается `Unknown`, при пустом исполнителе —
  пустая строка.
* «Катушки стоят» → `SetPlayState` должен получить `PlayState.Playing` (а не `Paused`);
  при `Paused` таймер останавливается, и это правильное поведение.
* «Текст не влезает / обрезан раньше» → сравнить с `model.Frame.Height` (880/960/932/612)
  и с §6.2; доступная длина — это высота рамки, а не ширина.

## 10. Ограничения и что не проверено

| Ограничение | Подробности |
|---|---|
| Нет медиатеки | Флага `TrackInfo.mIsHires` в порте нет: hi-res считается по потоку (`>16 бит` или `>48 кГц` или DSD). Для обычных PCM-файлов это совпадает с логикой Sony, но правило самой Sony формально не задокументировано — **требует проверки на устройстве** |
| ALAC в `.m4a` | Парсера MP4-атомов в `StreamInfo` нет; на Android битрейт/частота берутся из `MediaMetadataRetriever`, глубины там нет, поэтому hi-res ALAC может показаться как `UCX` вместо `METAL` — **требует доработки** |
| APE | Ни Android, ни Windows-плеер APE не декодируют (`TrackInfo.IsPlayableByPlatform`); кассета при этом выбирается корректно — проверено только на уровне правила, не на живом файле |
| WMA / MQA | Кассета по правилу выбирается, но живых файлов в наборе нет — **не проверено** |
| Свои шрифты и локаль | Шрифт системный (в прошивке Roboto, в Windows — Segoe UI); верхний регистр считается `ToUpperInvariant`, а не `toUpperCase(Locale)` — на турецкой локали поведение разойдётся |
| Цвет «чернил» | В прошивке из темы (`#de000000`), в порте жёстко `#141414` — точное значение темы не переносилось |
| Плёнка не перетекает | Количество плёнки на катушках в прошивке не меняется: картинки статичны и только вращаются. «Перетекания» из бобины в бобину нет ни там, ни в порте |
| Точные кривые | Кривизны/сглаживания нет: кадры катушек — растровые JPEG, интерполяции между ними в прошивке тоже нет |
| Рендеры не для всех | Эталонные превью есть для 5 из 9 кассет (`chf`, `ucx`, `metal`, `metal_master`, `duad`) |
| Android-порт | `CassetteView.cs` в строке 41 присваивает `_animator.Level = 0` при закрытом сеттере `Level` — сборка Android-проекта на этом месте не пройдёт; в этой сессии Android-проект не собирался (нужен SDK), поэтому помечено как **требует проверки** |

## 11. Связанные документы

* `01-CASSETTE-UI.md` — этот документ.
* `02-SOUND-ADJUSTMENT.md` — экраны Sound Adjustment: эквалайзер, Clear Bass, DSEE,
  Vinyl, DC Phase, Dynamic Normalizer, Direct Source, токены A300.
* `03-DSEE-HX-AI.md` — DSEE HX / DSEE AI: модель из прошивки, разбор контейнера,
  синтез верхних полос.
* `04-DSP-CHAIN.md` — порядок эффектов и весь DSP-тракт порта.
* `_out/CASSETTE.md` — первичный разбор кассеты (байткод, ресурсы, проверки).
* `_out/cassette/geometry.json` — та же спецификация машиночитаемо.
