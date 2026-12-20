# Как разбиралась прошивка Walkman (обратная разработка)

> Заметка написана до переименования в HODITMAN (v0.3.0): названия эффектов, пути и число тестов
> здесь старые. Как что называется теперь, см. [README.md](README.md).

Документ описывает **методику**: какими инструментами и приёмами из прошивки NW-A100
и из APK плеера NW-A300 извлекались данные, что получилось на выходе, где что лежит
и на каких граблях пришлось постоять.

Разбор — это не одна «декомпиляция», а четыре независимых потока работ:

| Поток | Что разбиралось | Инструмент | Результат |
|---|---|---|---|
| **DEX** | байткод приложений (плеер, звук, сервис) | **свой** парсер и дизассемблер на Python | `_out/a300/smali/*.smali` (114 МБ), `_out/a300/DEX_INDEX.md` |
| **Ресурсы** | layout'ы, values, растры | `aapt2` из .NET Android SDK + обвязка | `_out/a300/res/**`, `RESOURCES.md`, `drawables.md` |
| **Нативная часть** | `audio.primary.icx1293.so`, `libspmedia_walkman.so` | `llvm-objdump` / `llvm-nm` + свои ELF-утилиты | `_out/dsee/*.md`, `coefficients.npz`, `*.json` |
| **Данные эффектов** | CSV, `.bin`, `.lps`, модели | свои парсеры (формат восстановлен по дизассемблеру) | `_out/dsee/`, `port/src/.../Sound/` |

Связанные документы: [03-DSEE-HX-AI.md](03-DSEE-HX-AI.md) (что такое DSEE и как он
устроен), [08-DATA-FILES.md](08-DATA-FILES.md) (форматы файлов данных построчно),
[01-CASSETTE-UI.md](01-CASSETTE-UI.md) и [02-SOUND-ADJUSTMENT.md](02-SOUND-ADJUSTMENT.md)
(что из этого получилось в UI), [09-TESTING.md](09-TESTING.md) (чем проверено).

## Содержание

1. [Что было на входе](#1-что-было-на-входе)
2. [Разбор DEX: свой парсер и дизассемблер](#2-разбор-dex-свой-парсер-и-дизассемблер)
3. [Разбор ресурсов через aapt2](#3-разбор-ресурсов-через-aapt2)
4. [Индексация кода: DEX_INDEX, экраны, дизайн](#4-индексация-кода-dex_index-экраны-дизайн)
5. [Нативная часть: HAL и медиабиблиотеки](#5-нативная-часть-hal-и-медиабиблиотеки)
6. [Извлечение данных эффектов](#6-извлечение-данных-эффектов)
7. [Приёмы и грабли](#7-приёмы-и-грабли)
8. [Что осталось неразобранным](#8-что-осталось-неразобранным)
9. [Как воспроизвести](#9-как-воспроизвести)
10. [Инструментарий: сводная таблица](#10-инструментарий-сводная-таблица)

## 1. Что было на входе

### 1.1 Прошивка NW-A100

| Параметр | Значение |
|---|---|
| образы | `system.img` 3 145 728 000 Б, `vendor.img` 209 715 200 Б (распакованы в `system/` и `vendor/`) |
| сборка | `ro.build.id=4.06.00`, `ro.build.version.incremental=316` |
| система | Android 9, `ro.build.version.release=9`, `ro.build.version.sdk=28` |
| плата / модель | `ro.product.device=icx1293`, `ro.product.model=NW-A100Series` |
| дата сборки | 2021-10-20 |
| рядом | `boot.img`, `bootloader.img`, `dtbo.img`, `vbmeta.img`, `m4_os.img` |

Ключевые пути внутри прошивки (то, что реально понадобилось):

| Путь | Размер | Зачем |
|---|---|---|
| `system/system/priv-app/HighResMediaPlayerApp/HighResMediaPlayerApp.apk` | 25 683 911 Б | стоковый плеер A100, **5 dex внутри APK** — эталон для сверки логики кассеты |
| `system/system/app/SoundEffectApp/SoundEffectApp.apk` | 1 040 023 Б | стоковый «звук» A100; **dex в APK нет** — код в `oat/arm64/SoundEffectApp.vdex` (CompactDex `cdex001` внутри контейнера `vdex019`) + `.odex` |
| `system/system/priv-app/IzmAudioManager/IzmAudioManager.apk` | — | бэкенд эффектов, AIDL `com.sony.walkman.izmaudiomanager.IIzmAudioManager` |
| `system/system/lib64/libspmedia_walkman.so` | 2 579 848 Б | хост ClearPhase (`ClearPhaseEffect::loadCoef`), читает `.lps` |
| `system/system/lib64/libaudioprocessing.so` | 727 016 Б | перепатченный хост, внутри `izm::android::dseeprocessor` |
| `system/system/lib64/libwmmediaplayer_walkman.so` | 3 662 696 Б | медиаплеер Sony (декодеры; детально не разбирался) |
| `system/system/framework/framework-res.apk` | — | нужен, чтобы резолвить `android:`-ресурсы (`0x01xxxxxx`) в layout'ах |
| `vendor/etc/` | — | данные эффектов: `DseeAi_ICX1293.bin/.dcfg`, `vinylcoeff.csv`, `Drangepara*.bin`, `ClearPhase_*.lps`, `audio_effects.xml`, `media_codecs.xml` |
| `vendor/lib64/hw/audio.primary.icx1293.so` | 2 728 968 Б | **главный объект**: DSP всех эффектов |
| `vendor/lib64/hw/audio.a2dp.icx1293.so` | 1 994 864 Б | тот же код Vinyl/Drange для Bluetooth-ветки (кросс-проверка) |
| `vendor/lib64/libizmproperties.so`, `vendor/bin/hw/izm.android.properties@1.0-service` | — | таблица NVP-свойств (`ro.effect.*`) |

### 1.2 APK от NW-A300

| Пакет | Файл | Размер | Версия | Код |
|---|---|---|---|---|
| `com.sony.walkman.highresmediaplayer` | `_in/musicplayer/HighResMediaPlayerApp.apk` | 43 440 311 Б | versionName **3.0.4**, versionCode 30004, minSdk 34 | 6 dex, 20 189 140 Б |
| `com.sony.walkman.soundeffectapp` | `_in/soundadjust/SoundEffectApp.apk` | 14 757 262 Б | versionName **3.0.2**, versionCode 30002, minSdk 34 | 3 dex, 89 540 строк дампа, 9 911 классов |

Исходные архивы лежат в корне: `SONY Music Player v3.0.4 APK - NW-300A.zip` (28 157 922 Б)
и `SONY Sound Adjustment v3.0.2 APK.zip` (6 150 652 Б); распаковка —
`_work/tools/unzip_apks.py` → `_work/apk/musicplayer_a300/`, `_work/apk/soundadj_a300/`,
`_work/apk/musicplayer_a100/`, `_work/apk/soundadj_a100/`.

Почему выбраны именно эти сборки: у A300 свежий UI (Android 14, Material) и полный код
в APK, а у A100 — «железные» DSP и данные эффектов. Логика кассеты в обеих сборках
совпадает по именам классов и по числам, ресурсы взаимозаменяемы (проверено по SHA-256).

### 1.3 Что в разборе не участвовало

`z1000/NW_WM_FW.ZIP` (257 604 143 Б) — OTA-архив **другой**, более старой модели серии
Z1000 (внутри `META-INF/com/google/android/updater-script`, `region.zip`, `hidden.img`,
`system/` с `com.sony.walkman.z1000series.jar`, Tegra-библиотеками, `libstlport`).
1018 записей, к порту отношения не имеет.

`_in/walkman_proyect/` — справочный материал сообщества: 11 APK сторонних сборок
(`Walkman Hi-Res`, `VeryOldWalkman`, `EmbyWALKMAN`, `sony-equializer`, `Visualizer`,
`edit_music_info`, `widgets`) и 68 скриншотов интерфейса. Использовалось только для
сверки внешнего вида и поиска графики (`_work/tools/scan_port_eq.py`).

## 2. Разбор DEX: свой парсер и дизассемблер

### 2.1 Зачем свой

Готовые декомпиляторы либо требуют JVM/сеть, либо не дают контроля над печатью:
нужны были **точные номера ресурсов, строки, константы и разрешённые switch-payload'ы**
в предсказуемом текстовом виде, чтобы потом искать по ним грепом. Поэтому написан
минимальный парсер без внешних зависимостей — `_work/tools/dexlib.py` (431 строка).

Что умеет `dexlib.py`:

| Часть | Реализация |
|---|---|
| заголовок DEX | `struct.unpack_from("<12I", b, 0x38)` — пулы `string_ids`, `type_ids`, `proto_ids`, `field_ids`, `method_ids`, `class_defs` |
| пулы | строки (uleb128 + UTF-8), типы, прототипы, поля, методы; `method_full()` собирает `class->name(proto)ret` |
| `class_data_item` | uleb-поля static/instance fields и direct/virtual methods + `code_off` |
| `code_item` | `insns_size`, `insns_off`, регистры, tries |
| **таблица размеров** | `_RANGES` — все 256 значений опкода; `assert all(SIZE)` не даёт забыть ни один |
| **payload-инструкции** | `payload_len()` распознаёт псевдоопкоды `0x0100` (packed-switch), `0x0200` (sparse-switch), `0x0300` (fill-array-data) и возвращает длину **в code units**; `insn_size()` = payload-длина либо `SIZE[opcode]` |
| имена опкодов | `OPNAME[op] = (name, format)`, формат определяет, как печатать операнды |
| печать | `_fmt()` для форматов 1..5, включая 35c/3rc регистры, 22c/21c/31c/21t/31t/51l, `invoke-custom`/`invoke-polymorphic` |
| switch-таблицы | `packed-switch`/`sparse-switch` цели пересчитываются в **индекс code unit**, payload печатается рядом с кодом |

Зачем именно payload-обработка: `packed-switch` — это **не инструкция**, а данные,
лежащие в потоке кода. Если считать их обычной инструкцией, дизассемблер после первого
`switch` «съезжает» и всё дальнейшее — мусор. Поэтому размер считается по `ident`
(`units[i] >> 8`) и по количеству элементов, а не по таблице опкодов.

### 2.2 Проверка парсера

`_work/tools/validate_dex.py` проходит каждый метод от `0` до `insns_size`,
суммируя `insn_size()`, и падает, если очередная инструкция вылезает за границу:

```
ok 111348  fail 0
```

То есть на **111 348 методах** обеих сборок плеера (A100 и A300) раскладка инструкций
сошлась полностью — значит дизасм не «съезжает» ни на switch, ни на `fill-array-data`.

### 2.3 Две ошибки, которые пришлось исправить

| Ошибка | В чём была проблема | Как исправлено |
|---|---|---|
| **раскладка 35c** | в DEX первый code unit формата 35c — это `A \| G \| op`: `A` = **биты 15–12** (число аргументов), `G` = **биты 8–11** (5-й регистр). Изначально они были перепутаны, из-за чего `invoke-*` печатали неверный набор регистров (и, например, `filled-new-array` получал не то число элементов) | в `_fmt()` раздельно: `a = (u >> 8) & 0xF` — это `G`, `bb = (u >> 12) & 0xF` — это `A`; для 35c `cnt = bb`, `g = a` |
| **таблица имён бинарных операций** | диапазон `0x90…0xAF` — это ровно 32 операции в строгом порядке: 11 int (`add/sub/mul/div/rem/and/or/xor/shl/shr/ushr`), затем 11 long, затем 5 float, затем 5 double; `/2addr` (`0xB0…0xCF`) — те же имена. При «на глазок» собранной таблице `add-float` подписывался как `add-int` и наоборот | таблица генерируется программно (`_COUNT_OPS` + `_BINOP_ORDER`, `assert len(_BINOP_ORDER) == 32`), `/2addr` — тем же списком |

Обе ошибки ловились тем, что распечатка переставала соответствовать ожидаемой картине:
в `invoke` были видны регистры, которых нет в методе, а в float-коде — целочисленные
операции. Отдельно помогли точечные пробы (`hexprobe.py`, `payload_raw.py`) и сверка
с `dexdump` из самой прошивки (`system/xbin/dexdump` в образе есть).

### 2.4 Что получилось

| Файл | Содержимое |
|---|---|
| `_out/a300/smali/classes.smali` … `classes6.smali` | полный байткод 6 dex: **11 757 классов**, **82 387 методов** (78 208 с кодом), **322 636** `.field`; **117 970 670 Б** (114.2 MiB) текста, без обрезки |
| `_work/tools/a300dex/dump_smali.py` | генератор дампа (streaming, никогда не обрезает) |
| `_work/tools/a300dex/verify.py` | сверяет дамп с ground truth из `dexlib` и пишет sha256 dex'ов в заголовок каждого файла |

Формат дампа (он же — «как читать», §5 `DEX_INDEX.md`):

```
.method public calculateCassetteTapeImage(Lcom/sony/songpal/localplayer/playbackservice/PlayItemInfo;)I
    # regs=9 ins=2 outs=2 tries=0 units=57 code_off=0x1a2b3c
    0x0000: iget-object v0, v3, com.sony...->context:Landroid/content/Context;
    0x0003: const v1, #0x7f0800df (2131230943)
    ...
.packed-switch-payload count=17 first_key=1 (targets relative to 0x0008)
    key 1 -> 0x006d
```

Внутри операндов дескрипторы печатаются по-человечески (`com.foo.Bar` вместо
`Lcom/foo/Bar;`), payload'ы встроены рядом с кодом с уже разрешёнными целями, а
`$SwitchMap`-массивы в `<clinit>` дают ту самую нумерацию констант enum, по которой
и восстанавливаются соответствия «кодек → картинка» и «тип → строка CSV».

## 3. Разбор ресурсов через aapt2

Бинарные XML и `resources.arsc` разбирались **`aapt2` из .NET Android SDK**:

```
C:\Program Files\dotnet\packs\Microsoft.Android.Sdk.Windows\36.1.53\tools\aapt2.exe
```

| Шаг | Команда | Результат |
|---|---|---|
| таблицы ресурсов | `aapt2 dump resources <apk>` | `_work/dump/music_a300.txt`, `soundadj_a300.txt`, `soundadj_a100.txt`, `framework_res.txt` (из `system/system/framework/framework-res.apk` — нужен для резолва `0x01xxxxxx`) |
| деревья XML | `aapt2 dump xmltree <apk> --file <path>` | **959** дампов в `_out/a300/res/**/xmltree/`, обвязка — `_work/tools/a300/10_dump_xml.py` |
| «чистый» XML | своя сборка по xmltree | **452** декодированных файла, из них **332** своих layout'а (база `default` + `sw320dp/sw338dp/sw360dp/sw423dp` + `ja*`); остальные 507 — библиотечные (`abc_*`, `mtrl_*`, `m3_*`, `material_*`, `exo_*`) |
| values | `_work/tools/a300/30_values.py` | `res/values/*.tsv`, `colors.md`, `themes.md`, `fonts.md`, `strings_ui.md` |
| растры | `_work/tools/a300/50_drawables.py` | `drawables.md` (89 201 Б) + `drawables.tsv` (236 958 Б): 970 растров, размер, плотность, **dp = px·160/dpi**, палитра, экран |
| инвентарь assets | `_work/tools/a300/40_assets.py` | `assets_inventory.md`: 11 файлов (словари `MRPDIC`, SQLite-пиньинь, `jieba`, `dsx_param_file.bin` 512 Б, `silence.mp3`); **шрифтов в APK нет** |
| отчёты | `_work/tools/a300/60_reports.py`, `screens.py` | `RESOURCES.md` (407 строк), `DESIGN.md`, `design_tokens.json`, привязка «ресурс → экран» |

Цифры, которые пригодились дальше: цветов 633 (своих 29), dimens 639 (своих 20),
стилей 1070, строк 526 (своих 413, локализаций 88), своих drawable-XML 72,
градиентов — **ноль**, `<vector>` у Sony — **ноль**, своего шрифта — **нет**
(только Roboto с числовым `textFontWeight` 300/400/500/700).

Отдельный конвейер — Sound Adjustment: `_work/tools/01_parse_dump.py … 11_verify.py`,
порядок запуска `01 → 02 → 06 → 07 → 10 → 03 → 04 → 05 → 09 → 11`
(разбор `aapt2 dump` → строки DEX → константы → vdex A100 → AIDL → layout'ы →
values → ассеты → палитры PNG → проверка целостности поставки).

## 4. Индексация кода: DEX_INDEX, экраны, дизайн

`_out/a300/DEX_INDEX.md` (513 730 Б) — индекс всего, что нашлось в 6 dex:

| Раздел | Что внутри |
|---|---|
| §1 | таблица по каждому dex: классы, методы (всего и с кодом), `field ids`/`field defs`, строки, размер, sha256 |
| §2 | дерево пакетов: свои (`walkman/highresmediaplayer` 1345 классов, `soundeffectapp` 265, `izmaudiomanager` 123, `songpal/localplayer` 805) и библиотечные схлопнутые (9212 классов) |
| §3 | таблица классов приложения: имя, число методов, суперкласс, назначение |
| §4 | «кто есть кто»: Activity/Service/Receiver, все Fragment'ы, презентеры, адаптеры |
| §5 | как читать дамп (пример + правила) |

Ключевые цифры: **11 757** классов, **82 387** методов, **325 319** слотов `field_ids`,
**169 194** строки в пулах, **20 189 140 Б** суммарно по dex.

`_out/a300/SCREENS_BEHAVIOR.md` (67 951 Б) — поведение, а не только вид: один
`MainActivity` и **семь слоёв** (`cruciform_layer`, `contents_browse_layer`, `frame_layer`,
`dac_layer`, `settings_layer`, `setting_modal_layer`, `help_guide_layer`,
`operation_guard_layer`), два перечисления маршрутизации `ScreenId`/`LayerId`,
таблица `ScreenId → Fragment` (17 записей из `packed-switch` в
`ScreenFragmentFactory.createScreen`), разделы 1–13 по экранам (плеер, «крестообразный»
пейджер, action item area, мини-плеер, библиотека, обзор содержимого, очередь,
настройки, DAC, звук, диалоги, help-guide, виджеты), §14 — справочник
«resource-id → экран», §15 — «verified gaps». Каждое утверждение подписано
`Class.method`.

`_out/a300/DESIGN.md` (11 080 Б) + `_out/a300/design_tokens.json` (5 323 Б) —
дизайн-система в двух видах: человекочитаемая «библия» (палитра, типографика, сетка,
разбор экранов, «как воспроизвести») и машиночитаемые токены, которые читают оба порта.

## 5. Нативная часть: HAL и медиабиблиотеки

### 5.1 Чем смотрели

| Инструмент | Что даёт |
|---|---|
| `llvm-objdump -d --no-show-raw-insn` (LLVM-MinGW) | полный дизасм: `_work/dsee/disasm_primary.txt` (12 203 785 Б) и `disasm_spmedia.txt` (7 206 854 Б) |
| `llvm-nm -D -S --defined-only --numeric-sort` | `.dynsym` с размерами: ~2350 символов, включая **все** интересующие DSP-функции |
| `llvm-objdump --dwarf=frames` | карта функций по `.eh_frame` (границы, даже без символов) |
| `.gnu_debugdata` (mini debug info) | **1027** локальных имён; распаковка — `_work/dsee/tools/extract_debugdata.py` |
| свои утилиты | `elfutil.py` (секции/релокации), `funcmap.py` (имя+адрес+размер), `find_strings.py` (vaddr строк), `xref.py`/`xref2.py` (перекрёстные ссылки `ADRP+ADD`/`LDR`), `jump_tables.py` (таблицы типов слоёв) |

`audio.primary.icx1293.so` stripped, но `.dynsym` не вырезан — поэтому имена вроде
`dsx_process` и `dsx_v2_FIR_2band_filtering` видны напрямую, а по `.eh_frame`
восстанавливаются границы безымянных локальных функций.

### 5.2 Что нашли в HAL (2 728 968 Б, ELF64 AArch64)

| Найдено | Адрес (vaddr) | Что это |
|---|---|---|
| `EffectInitDPFDSX` / `EffectExecuteDPFDSX` | `0x1188b4` / `0x118904` | вход эффекта **DSX** — это и есть DSEE AI (не `DPFVPT`, тот отвечает за HRTF/upmix) |
| `dsx_process` | `0x114b2c` | покадровый DSP-конвейер |
| `dsx_init` / `dsx_set_config` / `dsx_make_config_v2` | `0x113be8` / `0x1161f0` / `0x1159d8` | разбор контейнера, выбор модели, конфигурация |
| `get_ai_cfg` / `SequentialModel::init` | `0x117334` / `0x11d9e8` | секция ИИ-моделей и её формат |
| `ine_proc` | `0x1198f4` | вызов сети внутри конвейера |
| `dsx_v2_IIR_filtering`, `dsx_v2_maximally_decimated_filtering*` | `0x12c974`, `0x12cc28`, `0x12cb20`, `0x12b3bc` | анализ на 24 полосы |
| `dsx_v2_envelope_extrapolation` | `0x129654` | продление огибающей |
| `dsx_v2_FIR_2band_filtering` | `0x12d094` | 2-полосный синтез |
| `dsx_v2_FIR_filtering_upcon` | `0x12a288` | апсемплинг ×1/×2/×4 |
| `dsx_v2_generate_up_conversion_filter` / `..._down_...` | `0x12b73c` / `0x12c44c` | FIR считаются **в рантайме**, в файлах их нет |
| `dsxai_ditfft` | `0x13110c` | БПФ по основанию 2 для ИИ-части |
| `DPFdc_phase_linearizer_init` | `0x10f4c4` | DC Phase Linearizer (это **не** ClearPhase) |
| `DrxParam::ResolveCoef` | `0xf56c8` | эффект **DRX** (Dynamic Normalizer), читает `Drangepara*.bin` |
| `VinylProcessor::SetParamsLib` / `ParseTo` / `EffectCalcCoefVinyl` | `0xfa3e8` / `0xfac48` / `0x1268e4` | Vinyl: выбор строки CSV и расчёт биквадов |
| `srdn1st_conv_sub`, `dense_conv_sub`, `dense1st_conv_sub`, `srdnout_conv_sub` | `0x11241c`, `0x112f6c`, `0x1125bc`, `0x113970` | ядра свёрток сети |
| `check_dsx_param` | `0x118540` | валидация конфига: `out Fs ∈ {in, 2·in, 4·in}`, 16 допустимых `Fs`, `channels ≤ 24` |

### 5.3 Почему Sony-эффекты нельзя просто «включить» на другом телефоне

| Факт | Следствие |
|---|---|
| DSP живёт в `audio.primary.icx1293.so` и работает с ALSA/DSP конкретной платы | на чужом телефоне этот HAL не загрузится |
| `vendor/etc/audio_effects.xml` содержит **только** AOSP-библиотеки (`bundle`, `reverb`, `visualizer`, `downmix`, `loudness_enhancer`, `dynamics_processing`) | через `AudioEffect` Sony-эффекты не выставляются: их нет в конфигурации |
| хост — перепатченный `libaudioprocessing.so` (`izm::android::dseeprocessor`), плюс `libspmedia_walkman.so` для ClearPhase | вне прошивки эта связка не работает |
| параметры идут через NVP-свойства (`ro.effect.*`, `/dev/icx_nvp/*`) и AIDL `IIzmAudioManager` | на обычном Android такого сервиса нет |

Вывод, который определил весь порт: переносить нужно **данные и параметры**, а
обработку писать свою. Именно поэтому разбор нативной части был не самоцелью, а
способом понять формат файлов и порядок эффектов (см. [04-DSP-CHAIN.md](04-DSP-CHAIN.md)).

## 6. Извлечение данных эффектов

| Данные | Файл / размер | Формат (восстановлен) | Инструменты | Результат |
|---|---|---|---|---|
| **Модель DSEE AI** | `vendor/etc/DseeAi_ICX1293.bin`, 60 000 Б | 512-байтовый заголовок (XOR-гамма 64-битного LCG, seed `0x000163FB`) + секция моделей (`mode`, `nChunks`, длина каждой) + ASCII-хвост 5923 Б | `dewhiten_full.py`, `parse_model.py`, `parse_aicfg.py`, `parse_seqmodel.py`, `extract_coefficients.py`, `verify_model.py`, `forward_smoke.py` | `_out/dsee/dsee_ai_params.json` (126 796 Б), `coefficients.npz` (230 037 Б, 363 массива) |
| **Конфиг DSEE** | `DseeAi_ICX1293.dcfg`, 20 Б | 5 × u32 = `{0,0,0,1,1}`; назначение полей — только диапазоны из `check_dsx_param` | `parse_aicfg.py` | `dcfg_fields.md` |
| **Vinyl** | `vendor/etc/vinylcoeff.csv`, 173 515 Б | 24 строки × **1043** колонки, 4 строки заголовка, ключ строки — первый столбец `0…19`; блоки `vinyl_vib`, `arm_resonance`, `stylus_scratch`, `surface_noise`, `cartridge` | `vinyl_parseto.py`, `vinyl_row_lookup.py`, `vinyl_parse_indices.py`, `vinyl_csv_rows.py` | `vinyl_mapping.md` (44 024 Б) |
| **Dynamic Normalizer** | `vendor/etc/Drangepara{AAC64,AAC128,AAC256,MP3_128,MP3_160,MP3_192}.bin`, 6 × 426 576 Б | плоский `float32` LE, 106 644 слова, **без заголовка** (размер зашит константой `0x68250`) | `drange_struct.py`, `drange_period.py`, `drange_grid.py`, `drange_final.py` | `drange.md` (34 295 Б), `drange_map.json`, `drange_mp3_128.npz` |
| **ClearPhase** | `vendor/etc/ClearPhase_HP_NW500N/NW510N_{44100,48000,88200,96000,176400,192000}.lps`, 8 356 / 16 548 / 32 932 Б | спектр КИХ в формате CCS, int16 Q12, XOR-шифрование с seed = `data[0x0d]` (он же контрольная сумма) | `clearphase_ext.py`, `clearphase_decode.py`, `clearphase_analyze.py`, `clearphase_callers.py` | `clearphase.md` (32 167 Б), `clearphase_*.npz` + PNG АЧХ |
| **Картинки кассеты** | внутри APK: 9 JPEG 720×1280 + 171 кадр катушек 175×792 | ресурсы `ic_audio_play_cassette_*_picture`, `ic_audio_play_tape_reel_{chf,metal_master,other}_00..56`, `level-list` XML | `extract_cassette.py`, `check_levelmap.py`, `cmp_a100_assets.py` | `_out/cassette/` (212 файлов, 24.9 МБ) |
| **Графика звука** | внутри APK | PNG + shape/ripple XML | `05_collect_assets.py`, `09_png_probe.py` | `_out/soundadjust/` (517 файлов) |

Три вывода, которые дались не сразу:

1. `.bin` DSEE — **не** FIR-таблица и не «просто float32», а контейнер с девятью
   сетями `libnn`; веса `int8`, смещения `float32`, масштаб слоя — `2^G`.
2. `Drangepara*.bin` — плоский массив без заголовка: загрузчик копирует файл
   байт-в-байт и ничего в нём не разбирает. Отсюда 100 % конечных `float32` и
   «нет сетки» как таковой.
3. `vinylcoeff.csv` содержит **не** готовые коэффициенты: колонки `iir2_a0/a1/a2`
   во всех 20 строках равны 1.0, а биквады считает `EffectCalcCoefVinyl` из
   `type/order/fc/gain/qval`.

Подробный разбор форматов, полей и проверок — [08-DATA-FILES.md](08-DATA-FILES.md);
что именно делает DSEE и как это перенесено — [03-DSEE-HX-AI.md](03-DSEE-HX-AI.md).

## 7. Приёмы и грабли

### 7.1 Как отличить «данные» от «кода»

| Приём | Как выглядит на практике |
|---|---|
| искать **путь к файлу** в `.rodata` и xref на него | `find_strings.py` даёт vaddr строки, `xref2.py` — функцию, которая её берёт (`ADRP+ADD`/`ADRP+LDR`) |
| смотреть, **кто и сколько читает** | `FileUtils::ReadBin(path, dst, &size)`: константа в регистре (`0x14` = 20 Б для `.dcfg`, `0xEA60` = 60 000 для `.bin`, `0x68250` для `Drangepara`) сразу говорит размер и то, что разбора нет |
| проверить, **читаются ли поля вообще** | если файл копируется байт-в-байт (`memcpy`) — формат плоский; если поля читаются по одному — есть структура |
| статистика вместо догадок | 106 644 из 106 644 слов — конечные `float32` (вероятность случайного совпадения ≈ 2⁻⁸⁵³²⁰⁰) доказывает интерпретацию лучше любого «похоже на» |
| искать **magic/сигнатуру** | `MRPDIC`, `dex\n`, `cdex`, `vdex`, `ID3` — определяют формат без дизассемблера |
| искать **таблицы в коде**, а не в файле | int16-пары `(число полос, частота среза)` нашлись в `.data.rel.ro` HAL: `(13,256) (12,224) (11,128) …` |

### 7.2 Как проверялись гипотезы

| Гипотеза | Как проверяли | Итог |
|---|---|---|
| геометрия кассеты | рендер превью строго по спецификации (`preview_cassette.py`) + контактный лист 9 кассет + bbox-проверка текста (`check_text_geom.py`) | катушки попадают в гнёзда фотографии, текст ложится на наклейку |
| поворот катушек | регистрация кадров (`scipy.ndimage.rotate` по кольцу вокруг втулки), `frame_reg.py`/`frame_symmetry.py` | 57 кадров, шаг 6.25–6.30°, против часовой |
| «качество → кассета» | дубли реализации на Python и JS + прогон 216 комбинаций | расхождений нет |
| DSEE добавляет верх | суммы по полосам до/после, спектры, A/B с выравниванием громкости | +12.3 дБ в полосе 7–10 кГц на демо-сигнале, низ не тронут |
| разбор модели верен | прямой проход сети (`forward_smoke.py`) против независимого Python-разбора и C#-порта | 24 конечных значения, веса совпадают побитово |
| ресурсы A100 и A300 одинаковы | SHA-256 всех 9 картинок и 171 кадра | побайтово идентичны |
| одна и та же логика в двух сборках | сравнение дизасма классов кассеты A100 и A300 | числа совпадают (`Rect(240,286,415,1078)`, кегли 40/31.5, пороги 128000/160000/256000) |

### 7.3 Ошибки и как их ловили

| Ошибка | Симптом | Как поймали и чем исправили |
|---|---|---|
| **неверный порядок аргументов `Rect`** | текст кассеты уезжал за пределы наклейки / обрезался в ноль: рамка читается как `(left, top, right, bottom)`, а при подстановке в порядке `(left, bottom, right, top)` «длина» рамки становится отрицательной | рендер превью и проверка bbox: `check_text_geom.py` печатает фактические границы и ожидаемые диапазоны по X (`≈125…165` для заголовка, `≈179…219` для исполнителя) |
| **неверный столбец коэффициента Vinyl** | эффект звучал «никак»: вместо фильтров брались колонки `f_…_iir2_a0/a1/a2`, а там во всех 20 строках `1.0` | разбор `ParseTo` показал позиционное чтение (`offset = 4*(col-1)`, 703 поля из 1043); коэффициенты считаются из `type/order/fc/qval/gain` — `EffectCalcCoefVinyl` |
| **DSEE-«песок»** | шипение и «рупор» на верхах | три причины: копия спектра **с исходной фазой**, округление гармоники до целого бина, домножение уже существующих бинов. Лечение: фаза `h·φ`, кладка между двумя бинами с весами `(1−frac)/frac`, синтез только «вверх» |
| **DSEE вызывал не сеть** | звук «песочил», хотя модель загружена | `SoundSettings.ApplyTo` включал `Mode.Emulated` вместо `Mode.FirmwareModel`; после переключения пошла настоящая сеть |
| **треск на стыках блоков** | 23 щелчка в секунду | STFT считался внутри блока 2048 отдельно, терялся «хвост» перекрытия; ступенька 0.2313 против 0.0327 внутри блока. STFT сделан потоковым, задержка фиксирована (1023 отсчёта) |
| **PowerShell 5.1 и `>`** | дамп дизасма оказывался в UTF-16LE и парсился как мусор | вывод только через `cmd /c "... > file"`; это записано в инструкции по воспроизведению |
| **CompactDex у A100** | у `SoundEffectApp.apk` A100 нет `dex` внутри | код в `vdex` (`cdex001` в `vdex019`); структурный парсер не писался — вытащен только пул строк (`07_a100_vdex.py`), поэтому часть констант A100 помечена «требует проверки» |
| **`aapt2` без Build-Tools** | `dotnet build` APK не проходит | `make_fake_sdk.py` собрал каталог SDK вручную — не помогло: нужны `aapt`/`zipalign`/`apksigner` из настоящих Build-Tools |

## 8. Что осталось неразобранным

| Что | Почему не разобрано | Что нужно, чтобы закрыть |
|---|---|---|
| Коэффициенты FIR синтеза DSEE | `dsx_v2_generate_up_conversion_filter` (3344 Б) и `..._down_...` (992 Б) считают фильтры **в рантайме**, в файлах их нет | пошаговый разбор этих двух функций (окно, число ответвлений, интерполяция) |
| Точная раскладка 24 полос (`dsx_v2_lpf_to_bpf`) | вызывается 5 раз в `dsx_process`, матрица преобразования не восстановлена | разбор тела `dsx_v2_lpf_to_bpf` + таблиц в `.data.rel.ro` |
| `dsx_v2_envelope_extrapolation`, `dsx_v2_FIR_2band_filtering`, `dsx_v2_FIR_filtering_upcon` | функции большие (2360–4404 Б), тела по шагам не разобраны | тот же подход, что и с контейнером модели: дизасм + проверка на синтетическом сигнале |
| Семантика 512-байтового заголовка | известен порядок чтения и куда попадают значения (`handle+0x8d4…0x90c`), но не смысл полей | проход по `dsx_process`/`dsx_make_config_v2` |
| `ine_params` (скаляры ИИ) | начало (~20 значений) разобрано, полный список полей — нет | разбор `ine_proc` (928 Б) |
| ASCII-хвост `.bin` (5923 Б) | похоже на подпись (в этой же библиотеке есть MQA-подпись), обращений из DSX-кода нет | поиск верификатора подписи |
| `ConvolutionLayer::process` (2796 Б) | не восстановлен порядок обхода каналов и роль `[layer+0x14c]` | дизасм + сверка на одном слое с numpy |
| **Точные кривые пресетов EQ** | в APK значений нет: UI отправляет номер (`setEq10BandPreset(int)`), кривые строит сервис (таблицы **DPFHEQ** в HAL) | разбор таблиц DPFHEQ в `audio.primary.icx1293.so` либо замер `getEq10BandGain(i)` на живом устройстве |
| Параметры Drange | массив `float32` прочитан, сетка записей не восстановлена (есть только две границы: float 512 и ≈72 650) | связь `DrxParam::ResolveCoef` с DSP-функцией компрессора |
| Параметры ClearPhase | спектр КИХ разобран (int16 Q12 + XOR), но не восстановлено, как эффект применяется (каналы, частота, фаза) | разбор `clearphase_update_coef` в `libspmedia_walkman.so` |
| UI пейджера Sound Adjustment | `PAGE_COUNT = 8`, страницы 0 и 6 выбираются динамически | `<clinit>`/`getFragmentClass` в `SoundEffectScreenFragmentFactory` |
| VPT / Clear Bass | в этих сборках UI отсутствует вовсе (только сервисные ключи `izm_vpt`, `izm_eq_tone_band_bass`) | другие прошивки/приложения Walkman |

## 9. Как воспроизвести

Из корня рабочей папки (Windows, Python 3 с `pillow`/`numpy`/`scipy`, LLVM из WinGet):

```powershell
# 1) распаковать APK
python _work\tools\unzip_apks.py

# 2) дамп таблиц ресурсов и деревьев XML (aapt2 из .NET SDK)
powershell _work\tools\00_dump_framework.ps1
python _work\tools\01_parse_dump.py
python _work\tools\a300\10_dump_xml.py

# 3) проверить парсер DEX и выгрузить байткод
python _work\tools\validate_dex.py            # ожидается: ok 111348  fail 0
python _work\tools\a300dex\survey.py
python _work\tools\a300dex\dump_smali.py      # _out\a300\smali\*.smali, ~114 МБ
python _work\tools\a300dex\verify.py

# 4) собрать индексы
python _work\tools\a300dex\gen_index_data.py
python _work\tools\a300dex\gen_index_md.py    # DEX_INDEX.md
python _work\tools\a300dex\gen_screens.py     # SCREENS_BEHAVIOR.md

# 5) нативная часть (см. _out\dsee\DSEE_AI.md §7 — там точные адреса)
$LLVM="C:\Users\<вы>\AppData\Local\Microsoft\WinGet\Packages\MartinStorsjo.LLVM-MinGW.UCRT_*\llvm-mingw-*\bin"
cmd /c "`"$LLVM\llvm-objdump.exe`" -d --no-show-raw-insn `"vendor\lib64\hw\audio.primary.icx1293.so`" > `"_work\dsee\disasm_primary.txt`""
python _work\dsee\tools\extract_debugdata.py
python _work\dsee\tools\funcmap.py _work\dsee\frames_primary.txt _work\dsee\dynsym_nm.txt _work\dsee\debugsym_nm.txt 0x110000 0x11a000

# 6) данные эффектов; 7) кассета (те же tools/)
python _work\dsee\tools\parse_model.py
python _work\dsee\tools\parse_aicfg.py
python _work\dsee\tools\parse_seqmodel.py
python _work\dsee\tools\extract_coefficients.py   # _out\dsee\coefficients.npz
python _work\dsee\tools\verify_model.py
python _work\tools\extract_cassette.py
python _work\tools\preview_cassette.py
python _work\tools\verify_out.py
```

Проверка целостности поставки: `_work/tools/11_verify.py` (все пути из `ASSETS.txt`
существуют и непусты, XML парсится, JSON валиден) и `_work/tools/a300dex/verify.py`.

## 10. Инструментарий: сводная таблица

### Ядро разбора DEX (`_work/tools/`)

| Скрипт | Назначение |
|---|---|
| `dexlib.py` | парсер DEX + дизассемблер: пулы, `class_data`, `code_item`, таблица размеров всех 256 опкодов, `payload_len`/`insn_size`, `OPNAME`, печать 35c/3rc |
| `validate_dex.py` | сквозная проверка раскладки инструкций (111 348 методов, 0 ошибок) |
| `payloads.py`, `payload_raw.py` | switch-payload'ы, разрешение целей в индексы code unit |
| `xref.py` | перекрёстные ссылки по байткоду (поле / строка / число) |
| `dex_str.py` | быстрый пул строк без дизассемблирования |
| `06_dex_constants.py` | константы из `static_values` выбранных классов (без дизасма) |
| `07_a100_vdex.py` | пул строк A100 из `vdex` (CompactDex) |
| `10_izm_aidl.py` | сигнатуры методов AIDL-сервиса `IIzmAudioManager` |
| `hexprobe.py`, `hexprobe2.py` | точечные пробы неясных мест |
| `crosscheck_logic.py` | сверка логики кассеты на 216 комбинациях |

### Дамп и индексы A300 (`_work/tools/a300dex/`)

`survey.py` (статистика по dex + sha256) → `dump_smali.py` (дамп) → `verify.py`
(сверка) → `gen_index_data.py` → `gen_index_md.py` (`DEX_INDEX.md`) → `gen_res_map.py`
(id → имя → класс) → `gen_screens.py` (`SCREENS_BEHAVIOR.md`) → `digest.py`
(компактные дайджесты для написания отчётов); общий загрузчик — `an.py`.

### Ресурсы (`_work/tools/a300/`, `_work/tools/`)

| Скрипт | Назначение |
|---|---|
| `a300/10_dump_xml.py` | декодирование всех 959 бинарных XML → 452 чистых XML |
| `a300/30_values.py` | все values-ресурсы → TSV/MD |
| `a300/40_assets.py` | инвентарь `assets/` (11 файлов) |
| `a300/50_drawables.py` | 970 растров: размер, плотность, dp, палитра, экран |
| `a300/60_reports.py`, `a300/screens.py` | отчёты (`RESOURCES.md`, `DESIGN.md`, `design_tokens.json`) и привязка к экранам |
| `a300/mpcommon.py`, `a300/probe1..9.py` | общие хелперы и разведочные пробы |
| `00_dump_framework.ps1` … `11_verify.py` | конвейер Sound Adjustment (11 шагов, см. §3) |
| **кассета**: `extract_cassette.py`, `list_cassette.py`, `check_levelmap.py` (level N → файл NN), `contact_sheet.py` (лист всех 9 кассет), `preview_cassette.py` (рендер по спецификации), `check_text_geom.py`/`check_text_geom2.py` (bbox текста), `compare_a100_geom.py` (сверка чисел A100 против A300), `dump_cassette.py`/`_all`, `find_cassette_refs.py`, `cassette_strings.py` (+`_tsv`), `frame_dir.py`, `frame_reg.py`, `frame_symmetry.py`, `reel_rotation.py`, `webp_pictures.py` | ассеты, полосы кадров, проверка геометрии |

### Нативные данные (`_work/dsee/tools/`)

| Группа | Скрипты |
|---|---|
| ELF | `elfutil.py`, `extract_debugdata.py`, `funcmap.py`, `symmap.py`, `sym_gaps.py`, `frames.py`, `find_strings.py`, `xref.py`, `xref2.py`, `jump_tables.py`, `dump_tables.py` |
| Модель DSEE | `dewhiten_full.py`, `dewhiten_test.py`, `parse_model.py`, `parse_aicfg.py`, `parse_seqmodel.py`, `extract_coefficients.py`, `verify_model.py`, `verify_bands.py`, `forward_smoke.py`, `npz_manifest.py`, `bin_structure.py` |
| Drange (DRX) | `drange_probe.py`, `drange_struct.py`, `drange_period.py`, `drange_grid.py`, `drange_floats.py`, `drange_dwords.py`, `drange_regions.py`, `drange_rodata.py`, `drange_strings.py`, `drange_sym.py`, `drange_z48.py`, `drange_zfull.py`, `drange_checks.py`, `drange_npz.py`, `drange_final.py`, `drange_fixmd.py`, `drange_cp.py`, `drange_prologue.py`, `drange_extract.py` |
| ClearPhase | `clearphase_ext.py`, `clearphase_decode.py`, `clearphase_analyze.py`, `clearphase_callers.py`, `clearphase_probe.py`, `clearphase_probe2.py`, `clearphase_relocs.py`, `clearphase_stats.py`, `clearphase_strings.py`, `clearphase_grepbin.py` |
| Vinyl | `vinyl_scan_all.py`, `vinyl_scan_apk.py`, `vinyl_scan_full.py`, `vinyl_row_lookup.py`, `vinyl_rows_table.py`, `vinyl_parse_indices.py`, `vinyl_parseto.py`, `vinyl_parsesurface.py`, `vinyl_csv_rows.py`, `vinyl_csv_shape.py`, `vinyl_csv_patterns.py`, `vinyl_consts.py`, `vinyl_apk_strings.py`(+`2`), `vinyl_apk_resources.py`, `vinyl_prop_table.py`, `vinyl_props_strings.py`, `vinyl_a2dp_*`, `vinyl_default_paths.py`, `vinyl_onvalue.py`, `vinyl_regdata_strings.py`, `vinyl_rodata_dump.py`, `vinyl_find_str_all.py` |
| Прочее | `scan_native.py`, `grep_vendor_strings.py`, `find_eq_curves.py`, `find_preset_names.py`, `find_vinyltype.py`, `find_vinyl_callers.py`, `dump_misc.py`, `dump_units.py`, `dump_trackinfo.py`, `dump_trackutil.py`, `dump_colortheme.py`, `make_fake_sdk.py`, `unzip_apks.py`, `verify_out.py` |

---

Дальше: что из этого сделано в порте — [03-DSEE-HX-AI.md](03-DSEE-HX-AI.md),
[04-DSP-CHAIN.md](04-DSP-CHAIN.md), [01-CASSETTE-UI.md](01-CASSETTE-UI.md),
[02-SOUND-ADJUSTMENT.md](02-SOUND-ADJUSTMENT.md); что осталось — [10-ROADMAP.md](10-ROADMAP.md).
