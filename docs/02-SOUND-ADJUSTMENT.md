# 02 — Экраны Sound Adjustment

> Заметка написана до переименования в HODITMAN (v0.3.0): названия эффектов, пути и число тестов
> здесь старые. Как что называется теперь, см. [README.md](README.md).

Приложение «Sound adjustment» (регулировка звука) плеера Sony Walkman: какие в нём экраны и
чем они подписаны, как устроен 10-полосный эквалайзер, и как в порте повторены эквалайзер,
Clear Bass, DSEE, Vinyl Processor, DC Phase Linearizer, Dynamic Normalizer и Direct Source,
вместе с дизайн-токенами A300.

Пути — от корня рабочей папки `nw_a100`. Первичный разбор: `_out/SOUNDADJUSTMENT.md`;
декодированные layout'ы: `_out/soundadjust/layouts/`; дизайн: `_out/a300/DESIGN.md`,
`_out/a300/RESOURCES.md`, `_out/a300/SCREENS_BEHAVIOR.md`.

## Содержание

[1. Кратко](#1-кратко) · [2. Приложение и экраны](#2-приложение-и-экраны) ·
[3. Рамка интерфейса](#3-рамка-интерфейса) · [4. Строки и подписи](#4-строки-и-подписи) ·
[5. Эквалайзер](#5-эквалайзер) · [6. Clear Bass](#6-clear-bass) ·
[7. DSEE AI](#7-dsee-ai--dsee-ultimate) · [8. Vinyl Processor](#8-vinyl-processor) ·
[9. DC Phase Linearizer](#9-dc-phase-linearizer) · [10. Dynamic Normalizer](#10-dynamic-normalizer) ·
[11. Direct Source](#11-direct-source) · [12. Дизайн-токены A300](#12-дизайн-токены-a300) ·
[13. Окно в порте](#13-окно-sound-adjustment-в-порте) ·
[14. Скриншоты](#14-скриншоты-и-как-проверять) ·
[15. Ограничения](#15-ограничения-и-что-требует-проверки) ·
[16. Связанные документы](#16-связанные-документы)

## 1. Кратко

* «Sound adjustment» — отдельное приложение `com.sony.walkman.soundeffectapp`: одна Activity
  в портрете и **горизонтальный пейджер из 8 страниц**
  (`SoundEffectScreenFragmentFactory.PAGE_COUNT = 8`) плюс экраны «Saved sound settings» и
  «Settings»/«Operation guide». Эффекты в UI: **Equalizer (10 полос)**, **ClearAudio+**,
  **DC Phase Linearizer**, **DSEE Ultimate™** (в коде `DseeAi`), **Dynamic Normalizer**,
  **Vinyl Processor**, **DSD Remastering** (только A300), **Direct Source (DIRECT)**.
* Эквалайзер: 10 полос 31 / 62 / 125 / 250 / 500 Гц / 1 / 2 / 4 / 8 / 16 кГц, ±20 дБ, шаг на
  уровне API 1 дБ, пресеты `Off … Custom 2`. **Числовых кривых пресетов в APK нет** — их
  считает сервис по номеру пресета.
* **VPT и Clear Bass в этих сборках отсутствуют** (ни строк, ни layout'ов, ни картинок) —
  в порте сделаны по сервисным ключам, см. §6. Оформление — по токенам A300: фон
  `#000000`, акцент `#c0a565`, Roboto, скругление 4dp, градиентов и теней нет.

## 2. Приложение и экраны

| Параметр | A300 (новый UI) | A100 (из прошивки) |
|---|---|---|
| versionName / разметка | 3.0.2 (minSdk 34, Android 14); 26 базовых layout'ов + 108 вариантов (`sw320/338/360/423dp`, `ja`) | 1.1.3 (minSdk 28); 17 базовых + 27 вариантов |
| дампы | `_out/soundadjust/layouts/a300/{xmltree,clean}/` | `_out/soundadjust/layouts/a100/…` |
| фон страниц эффектов | картинка `ic_se_setting_frame_backpanel` (720×1024 @xhdpi) | фон темы, без картинки |
| переключатель ON/OFF | `layout_sound_effect_switch` (`<include>`) | встроен в каждый экран |

Порядок страниц пейджера (`SoundEffectScreenFragmentFactory.createScreen`):

| page | Fragment | page | Fragment |
|---|---|---|---|
| 0 | `DummyClearAudioPlus` / null / `DummyDsdRemastering` / `DummyVinylProcessor` (по возможностям устройства) | 4 | `DynamicNormalizerFragment` |
| 1 | `EqualizerFragment` | 5 | `VinylProcessorFragment` |
| 2 | `DseeAiFragment` | 6 | `ClearAudioPlusFragment` / `DsdRemasteringFragment` |
| 3 | `DcPhaseLinearizerFragment` | 7 | `DummyEqualizerFragment` |

Экраны и их layout'ы (A300):

| Layout | Что на экране |
|---|---|
| `sound_effect_main_fragment` | рамка: пейджер, индикатор страниц, DIRECT-переключатель, кнопка «Параметры» |
| `layout_sound_effect_switch` | строка «OFF — переключатель — ON», вставляется в каждый экран |
| `fragment_equalizer` | заголовок, переключатель, график 10 полос, подписи частот, блок пресета, «+/−», текущий уровень, «Flat», «Done» |
| `fragment_clear_audio_plus` / `fragment_dsee_ai` / `fragment_dynamic_normalizer` | заголовок, переключатель, туториал, пояснение, состояние |
| `fragment_dc_phase_linearizer` / `fragment_vinyl_processor` | то же + блок «Type» (60dp) с выбранным типом; `fragment_dsd_remastering` (только A300) — заголовок 20sp, переключатель 56dp |
| `fragment_source_direct` | вместо пейджера: «Direct Source: On», иконка, разделитель, пояснение |
| `fragment_usb_output`, `sound_effect_bt_output` | заглушки «звук не применяется к USB / Bluetooth» |
| `fragment_user_preset{,_item,_load,_detail_info}`, `layout_user_preset_list_row`, `user_preset_*_dialog` | «Saved sound settings»: список, сохранение, загрузка, детали, диалоги |
| `fragment_sound_effect_setting`, `setting_list_item`, `fragment_sound_setting_guide`, `sound_level_alert_dialog`, `layout_sound_effect_dialog_message` | «Settings», обучающий оверлей и диалоги (уровень сигнала, сообщения) |

## 3. Рамка интерфейса

`sound_effect_main_fragment` (A300):

| Элемент | id | Размер | Примечание |
|---|---|---|---|
| `FrameLayout` ×2 | `usb_output_fragment`, `source_direct_fragment` | match/match | контейнеры экранов USB и DIRECT |
| `ViewPager2` / индикатор | `pager` / `indicator` | match/match / match×16dp, отступ снизу 16dp | сам пейджер (в A100 — `SoundEffectViewPager`); точки 16×16 |
| `ImageButton` | `sound_effect_option_menu` | 48×48dp | «Параметры», `btn_option_normal` |
| `SourceDirectSwitch` | `src_direct_switch` | A300 160×30dp, A100 120×36dp | текст `ID550044` «DIRECT» |
| `ImageButton` | `custom_user_preset_button` | 48×48dp | только A300: `ic_se_setting_saved_sound_settings` |

Строка-переключатель `layout_sound_effect_switch`: `ConstraintLayout` `sound_settings_switch_area`
(match×40dp, фон `ic_se_setting_switch_area_backpanel`), `TextView sound_effect_off_text`
(`ID500109` «OFF», 14sp, allCaps), `MasherCountermeasureSwitch sound_effect_switch`
(**84×30dp**), `TextView sound_effect_on_text` (`ID500108` «ON», 14sp). В A100 переключатель
встроен в каждый экран со стилем `ListSwitchStyle` (высота 64dp, `textOn/textOff = null`) и
разделителем 1dp над ним.

## 4. Строки и подписи

Полные таблицы — `_out/soundadjust/values/strings_se_a300.tsv` (15 локалей — в `.json`).

| id | EN | RU | Где |
|---|---|---|---|
| `ID550001` | Sound adjustment | Регулировка звука | метка приложения |
| `ID550015` / `ID550016` | Equalizer / Adjust equalizer | Эквалайзер / Рег. эквалайзера | заголовок и доступность |
| `ID550017` / `ID550018` | Preset / Select preset | Предустановка / Выбор предустановки | блок пресета |
| `ID500072` / `ID500017` | Adjust / Done | Регулировка / Готово | кнопки редактирования |
| `ID500121`…`ID500130`, `ID500133/134` | 31, 62, 125, 250, 500, 1K, 2K, 4K, 8K, 16K, Hz, dB | (без перевода) / Гц / dB | подписи полос и единицы |
| `ID550019`…`ID550027` | Off, Flat, Vocal, Mellow, Excited, Bright, Relaxed, Custom 1, Custom 2 | Выкл., Нейтральные, Вокал, Невозмутим, Взволнован, Яркий, Расслаблен, Польз. 1, Польз. 2 | пресеты и кнопка обнуления |
| `ID550513` | The setting values of all frequency bands will return to 0. Do you want to continue? | … будут соответствовать 0. Продолжить? | диалог Flat |
| `ID550013` / `ID550037` / `ID550038` / `ID550046` | ClearAudio+ / Dynamic Normalizer / DSEE Ultimate™ / DSD Remastering | ClearAudio+ / Динам. нормализ. / DSEE Ultimate™ / DSD Remastering | заголовки экранов (DSD — только A300) |
| `ID550028`…`ID550036` | DC Phase Linearizer, Type, Select type, Type A LOW … Type B HIGH | Лин-тор фаз. х-ки, Тип, Выбор типа, Тип A LOW … Тип B HIGH | экран DC Phase |
| `ID550039`…`ID550043` | Vinyl Processor, Type, Standard, Turntable, Arm resonance, Surface noise | Имитация пластинки, Тип, Стандартный, Резонанс проигр., Рез. тонарма, Поверхн. шум | экран Vinyl |
| `ID550009` / `ID550011` / `ID550044` | Direct Source / Direct Source: On / DIRECT | Непосредственно с источника / … : вкл. / DIRECT | DIRECT |
| `ID550500`…`ID550505` | пояснения эффектов (ClearAudio+, DC Phase, Dynamic Normalizer, DSEE, Vinyl) | — | подписи 12sp |
| `ID550506` / `ID550507` / `ID550519` | … is disabled, turn off Direct Source / … do not apply when ClearAudio+ / DSD Remastering is on | … | недоступность |
| `ID550508` / `ID550516` | … does not apply to USB / Bluetooth audio output. | … | заглушки вывода |
| `ID550002`…`ID550005`, `ID500105` | About / Reset / Operation guide / Saved sound settings / Don't show again | О регулировке / Сброс / Руководство / Сохранённые настр. / Больше не показывать | «Settings» и диалог уровня |

## 5. Эквалайзер

### 5.1 Полосы, диапазон, шаг

| индекс | частота | подпись (A300) | константа в DEX | | индекс | частота | подпись | константа |
|---|---|---|---|---|---|---|---|---|
| 0 | 31 Гц | `ID500121` "31" | `EQ10BAND_FREQ_31HZ = 0` | | 5 | 1 кГц | `ID500126` "1K" | `…_1KHZ = 5` |
| 1 | 62 Гц | `ID500122` "62" | `…_62HZ = 1` | | 6 | 2 кГц | `ID500127` "2K" | `…_2KHZ = 6` |
| 2 | 125 Гц | `ID500123` "125" | `…_125HZ = 2` | | 7 | 4 кГц | `ID500128` "4K" | `…_4KHZ = 7` |
| 3 | 250 Гц | `ID500124` "250" | `…_250HZ = 3` | | 8 | 8 кГц | `ID500129` "8K" | `…_8KHZ = 8` |
| 4 | 500 Гц | `ID500125` "500" | `…_500HZ = 4` | | 9 | 16 кГц | `ID500130` "16K" | `…_16KHZ = 9` |

`MIN_EQ10_GAIN = −20`, `MAX_EQ10_GAIN = +20`, `EQ10BAND_INITIAL_VALUE = 0`. AIDL —
`setEq10BandGain(int freqIndex, int gainDb)` / `getEq10BandGain(int) → int`, то есть **на
уровне API значение целое в дБ, шаг 1 дБ**. Шаг именно для drag и кнопок «+/−» в самом UI
**не установлен** (смотреть `defs.Equalizer.getEqGainFromY`/`getYFromGain`).

### 5.2 Экран `fragment_equalizer` (A300)

| Элемент | id | Размер | Детали |
|---|---|---|---|
| заголовок / разделитель / переключатель | `equalizer_screen_title` / `equalizer_action_bar_divider` / `switch_area` | wrap×56dp / match×1dp / match×40dp | 16sp (`text_size_M`), отступ слева 16dp, maxLines 2; `<include layout_sound_effect_switch>` |
| кнопка «Done» | `equalizer_done_button` | 104dp×wrap, minHeight 36dp | `ID500017`, `TextButtonStyle` |
| **кастомный View** | `equalizer` | match×**128dp** (sw320/360 — 165dp, sw423 — 205dp), marginTop 44dp (68/96/126), padding 6/7/8/10dp | `…defs.Equalizer`, `app:stroke_color=?android:attr/textColorPrimary` |
| подписи полос | `band_description_area` → `band1`…`band10` | по 24dp, 12sp | 10 `TextView` |
| блок пресета | `equalizer_preset_area` (50dp) → `…_explain_text` (12sp), `…_text` (16sp), `equalizer_edit_button` («Adjust») | 12sp / 16sp / кнопка | `?attr/selectableItemBackground` |
| «+» / «−» / уровень / «Flat» | `equalizer_plus_button` / `equalizer_minus_button` / `equalizer_current_gain_label` / `equalizer_flat_button` | 36×36dp (между ними 24dp) / 36dp×wrap / 120×30dp (marginTop 94dp) | значение 14dp цветом `@color/C4` = `#c0a565`; «Flat» — `ID550020`, `CustomButtonStyle` |

В A100 тот же экран без подписей частот (они «вшиты» в картинку сетки) и без строки
переключателя; View графика — **720×405 px** с фоном `ic_se_setting_equalizer_10_coordinate_graph`,
кнопки «+/−» растровые 108×108 px.

### 5.3 Сетка графика

A300 — на каждую полосу своя растровая полоска `ic_se_setting_equalizer_10_bands_{on,off}_<ширина>`, только горизонтальные линии:

| набор | файл | размер px | dp | линии |
|---|---|---|---|---|
| 288 / 338 | `…_{288,338}@xxhdpi` | 72×384 / 87×384 | 24×128 / 29×128 | 21 линия: 0 дБ по центру (α 0xb3), каждые 2 дБ (α 0x4d), каждые 10 дБ (α 0x80) |
| 320 / 360 | `…_{320,360}@xhdpi` | 56×330 / 60×330 | 28×165 / 30×165 | 21 линия, шаг 16 px |
| 423 | `…_423@xhdpi` | 68×410 | 34×205 | 21 линия, шаг 20 px |

Ширина полоски = `@dimen/equalizer_pointer_width` (24 / 28 / 29 / 30 / 34dp; база 24dp),
высота = высоте View. Набор `off` отличается только альфой линий — выключенный эквалайзер
просто тусклее. A100 — одна картинка 720×405 px: 21 горизонтальная линия (шаг 16 px,
y = 18…340), 10 вертикальных (шаг 68 px, x = 52…666), подписи частот внизу (y = 366…389),
область графика задана паддингами View 52/53 по X и 18/64 по Y → 615×323 px.

### 5.4 Как рисуется кривая

Сетка — растровая, кривая и маркеры — **кастомный `View`**
`com.sony.walkman.soundeffectapp.defs.Equalizer`: `NUMBER_OF_BANDS = 10`,
`DEFAULT_STROKE_WIDTH = 3.0f`, `NEAR_VALUE = 32.5f`; поля `eqGains`, `equalizerBand`,
`pointer`, `equalizerRect[]`, `pointerRect[]`, `xDistance`, `yDistance`, `yFlatValue`,
`isEditMode`/`isEnabledMode`; методы `onDraw`, `onTouchEvent`, `getEqBandFromX`,
`getEqGainFromY`, `getYFromGain`, `updatePointerRect`, `setGain`, `setEditMode`. Практический
вывод: ломаная по центрам 10 полос цветом основного текста толщиной ~3 px, поверх — маркер
уровня (`ic_se_setting_equalizer_pointer_*`).

### 5.5 Пресеты

`array/equalizer_preset_array` (индекс = позиция в UI):

| индекс | строка | EN / RU | константа | | индекс | строка | EN / RU | константа |
|---|---|---|---|---|---|---|---|---|
| 0 | `ID550019` | Off / Выкл. | `…_OFF = 0` | | 4 | `ID550025` | Relaxed / Расслаблен | `…_RELAXED = 4` |
| 1 | `ID550024` | Bright / Яркий | `…_BRIGHT = 1` | | 5 | `ID550021` | Vocal / Вокал | `…_VOCAL = 5` |
| 2 | `ID550023` | Excited / Взволнован | `…_EXCITED = 2` | | 6 | `ID550026` | Custom 1 / Польз. 1 | `…_CUSTOM1 = 6` |
| 3 | `ID550022` | Mellow / Невозмутим | `…_MELLOW = 3` | | 7 | `ID550027` | Custom 2 / Польз. 2 | `…_CUSTOM2 = 7` |

`EQ10BAND_PRESET_UNIQUE = 8` есть в константах, но в UI и строках отсутствует.
**Значений gain для пресетов в APK нет**: UI отправляет только номер
(`setEq10BandPreset(int)`), кривую строит сервис `com.sony.walkman.izmaudiomanager` — чтобы
получить настоящие кривые, нужны `getEq10BandGain(i)` с устройства после
`setEq10BandPreset(p)` либо дизассемблирование `IzmAudioManager`. «Flat» — не пресет, а
кнопка обнуления полос (диалог `ID550513`, задача `FlattenEq10BandTask`). Два разных
механизма «своих» настроек: **Custom 1 / Custom 2** — две ячейки внутри эквалайзера (ручная
правка переводит пресет в Custom; вывод по `EQ10BAND_CUSTOM1/2` и ключу
`PREF_KEY_EQ10BAND_PRESET`); **Saved sound settings** — снимки всех настроек
(`saveEffectUserPreset(id)` / `loadEffectUserPreset(id)`, id 1…10, имя ≤ 30 символов,
`USER_PRESET_MAX_SIZE = 10`), в UI A300 список высотой 168dp = 3 строки по 56dp, строки
имён есть только для 1–3 → фактически 3 слота.

### 5.6 Как это сделано в порте

`port/src/Walkman.Core/Sound/Equalizer.cs`, класс `Equalizer10`:

| Что | Реализация |
|---|---|
| Полосы, диапазон, шаг | `Frequencies = { 31, 62, 125, 250, 500, 1000, 2000, 4000, 8000, 16000 }`; `MinGain = −20`, `MaxGain = +20`, `Math.Clamp` в `SetGain`, значения целые (1 дБ) |
| Фильтры | по бикваду на полосу: `FilterDesign.Peaking(sr, f, Q = 1.41, gainDb)` — RBJ Audio EQ Cookbook; Q ≈ 1.41 потому, что соседние полосы отстоят на октаву и сумма полок ровная |
| Обход и пресеты | выключено или gain = 0 → прозрачный биквад; `ApplyPreset`: `Off` выключает, 1–5 берут кривую `EqPresets`, `Custom 1/2` — своё; `SetGain` переводит пресет в `Custom 1` |
| Замер АЧХ | `ResponseDb(frequency)` — произведение модулей биквадов в дБ (тесты и отрисовка) |

Кривые пресетов **в порте свои** (`EqPresets`), потому что в APK их нет:

| Пресет | 31 | 62 | 125 | 250 | 500 | 1k | 2k | 4k | 8k | 16k |
|---|---|---|---|---|---|---|---|---|---|---|
| Bright | 2 | 3 | 3 | 2 | 0 | 0 | 1 | 2 | 3 | 3 |
| Excited | 4 | 4 | 2 | 0 | −1 | −1 | 1 | 3 | 4 | 4 |
| Mellow | 2 | 2 | 1 | 0 | 0 | −1 | −2 | −3 | −3 | −2 |
| Relaxed | 0 | −1 | −1 | 0 | 0 | 0 | −1 | −2 | −2 | −1 |
| Vocal | −2 | −1 | 0 | 2 | 4 | 4 | 2 | 0 | −1 | −2 |
| Off / Custom | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |

Это **не Sony-кривые**: подобраны по смыслу названий. Когда разберём таблицы `DPFHEQ` из
`audio.primary.icx1293.so`, их нужно подставить — форма класса не изменится.

## 6. Clear Bass

* В этих сборках регулятора Clear Bass **нет**: ни layout'а, ни строки, ни картинки. В DEX
  есть только сервисные ключи пакета `izmaudiomanager`: **`izm_eq_tone_band_bass`** (а также
  `izm_vpt`, `izm_vpt_mode`, `VPT_MODE_OFF/STUDIO` и методы `setEnabledToneControl` /
  `setToneValue` / `setEnabledClearPhase`, которые UI не использует).
* В порте — свой регулятор `ClearBass` (`Equalizer.cs`): полка низких частот
  `FilterDesign.LowShelf(sampleRate, 62 Гц, Q = 0.9, level)`, диапазон **±10 дБ**,
  `Enabled => Level != 0`. Тест подтверждает: +10 дБ поднимает низ (20 Гц > 8 дБ,
  62 Гц > 3 дБ) и не трогает 4 кГц. «Настоящего» Clear Bass Sony в порте нет — есть похожий
  по смыслу регулятор; точная кривая (`izm_eq_tone_band_bass`) в доступных файлах
  **не установлена**.

## 7. DSEE AI / DSEE Ultimate

* В UI — **только включение/выключение**, без параметров: `fragment_dsee_ai` с заголовком
  `ID550038` «DSEE Ultimate™», переключателем, туториалом `ic_se_setting_dsee_ai_tutorial` и
  пояснением `ID550504` (12sp). Бэкенд — один метод `setEnabledDseeAi(boolean)`.
* В порте: `Sound/DseeProcessor.cs` + `Dsee/DseeAiContainer.cs` и `Dsee/DseeBandExtender.cs`.
  Настоящая сеть Sony из `DseeAi_ICX1293.bin` + `.dcfg` (8 моделей stdres + 1 highres, по
  12 свёрток, 24 полосы) перенесена и работает; анализ и синтез полос — наши. Полный разбор —
  `03-DSEE-HX-AI.md`. Отличие одно: у порта есть **два** параметра (`DseeAmountDb`,
  `DseeStrength`), которых в UI Sony нет — см. §13.

## 8. Vinyl Processor

Экран `fragment_vinyl_processor`: заголовок `ID550039`, переключатель, туториал
`ic_se_setting_vinyl_processor`, пояснение `ID550505` (12sp), блок «Type» (60dp) с
`vinyl_filter_type_tag` (`ID550029` Type/Тип) и `vinyl_filter_type_text`.
**4 типа в UI** (`array/vinyl_processor_type_array`; порядок = индекс):

| индекс | строка | EN / RU | AIDL | | индекс | строка | EN / RU | AIDL |
|---|---|---|---|---|---|---|---|---|
| 0 | `ID550040` | Standard / Стандартный | `VINYL_FILTER_STANDARD = 1` | | 2 | `ID550041` | Turntable / Резонанс проигр. | `…_TURNTABLE_RESONANCE = 3` |
| 1 | `ID550042` | Arm resonance / Рез. тонарма | `…_ARM_RESONANCE = 2` | | 3 | `ID550043` | Surface noise / Поверхн. шум | `…_SURFACE_NOISE = 4` |

Порядок в массиве UI — `Standard`, `Arm resonance`, `Turntable`, `Surface noise`, а не по
номерам констант. Коэффициенты — **настоящие**, из `vendor/etc/vinylcoeff.csv`: **20 строк
данных** (первый столбец — тип `0…19`) и **5 блоков** параметров (`vinyl_vib`,
`arm_resonance`, `stylus_scratch`, `surface_noise`, `cartridge`), по 10–16 IIR-секций на
канал, MLS-генератор шума и гармоники стилуса. В порте это `Sound/VinylProcessor.cs`
(парсер CSV, 20 профилей) и `Audio/Filters.cs` (`FilterDesign.FromVinylType`: 1002 — полка НЧ,
1007 — пик, 1008 — полка ВЧ, 1009 — ФВЧ, 1010 — ФНЧ). Тип из UI → строка CSV:
`Standard → 1`, `Arm resonance → 2`, `Turntable → 3`, `Surface noise → 4`
(`VinylProcessor.RowFor(type) = (int)type`). Порядок применения блоков и мастер-уровень
«мокрой» части в порте **свои** (в HAL их задаёт DSP) — подробно `04-DSP-CHAIN.md`,
первичный разбор — `_out/dsee/vinyl_mapping.md`.

## 9. DC Phase Linearizer

* Экран `fragment_dc_phase_linearizer`: заголовок `ID550028`, переключатель, туториал
  `ic_se_setting_dc_phase_linearizer_tutorial`, пояснение `ID550501`, блок «Type» (60dp).
  Что делает (подпись `ID550501`): «приближает характеристики низких частот к традиционному
  аналоговому усилителю» — фазо-частотная коррекция НЧ.
* **Девять типов** в AIDL/прошивке: `DC_PHASE_FILTER_A_LOW = 0`, `A_STANDARD = 1`,
  `A_HIGH = 2`, `B_LOW = 3`, `B_STANDARD = 4`, `B_HIGH = 5`, `C_LOW = 6`,
  `C_STANDARD = 7`, `C_HIGH = 8`. **В UI A300 выводятся только шесть** — `Type A LOW …
  Type B HIGH` (`array/dc_phase_linearizer_filter_type_array`, строки `ID550031`…`ID550036`);
  типы `C_*` в интерфейсе отсутствуют. Хранение — свойства
  `ro.effect.dc_phase_linearizer.enabled` и `ro.effect.dc_phase_linearizer.type`
  (`setEnabledDcPhaseLinearizer` / `setDcPhaseFilterType`).
* Чем аппроксимировано в порте (`Sound/DcPhaseLinearizer.cs`): до трёх allpass-биквадов
  (`FilterDesign.AllPass`, Q = 0.6) плюс полка НЧ `LowShelf`; `family = type / 3` (A/B/C)
  задаёт глубину (1/2/3 секции) и уровень полки, `position = type % 3` — базовую частоту
  32 / 48 / 68 Гц. **Точные коэффициенты Sony не разобраны**; в UI порта в списке все
  9 типов (см. §13, §15).

## 10. Dynamic Normalizer

* Экран `fragment_dynamic_normalizer`: заголовок `ID550037`, переключатель, туториал
  `ic_se_setting_dynamic_normalizer_tutorial`, пояснение `ID550503` («уменьшение различия
  уровня громкости разных песен»). Только on/off, бэкенд —
  `setEnabledDynamicNormalizer(boolean)`; в прошивке работает по свойству
  **`ro.effect.dynamic_normalizer.enabled`** и таблицам `vendor/etc/Drangepara*.bin`, которые
  подбираются под кодек и битрейт (MP3 128/160/192, AAC 64/128/256).
* В порте сейчас **AGC с упреждением** (`Sound/DynamicNormalizer.cs`): цель
  `TargetDb = −18`, пределы `MaxBoostDb = +12` / `MaxCutDb = −12`, скорости
  `AttackDbPerSec = 6` и `ReleaseDbPerSec = 1.5`. Параметры из таблиц Drange подставляются
  на место без изменения интерфейса класса. Данные — `_out/dsee/drange.md`,
  `drange_map.json`, `drange_mp3_128.npz`; место в цепочке — `04-DSP-CHAIN.md`.

## 11. Direct Source

При включённом DIRECT вместо пейджера показывается отдельный экран `fragment_source_direct`:
`source_direct_text` (`ID550011` «Direct Source: On», 16sp), иконка
`ic_se_setting_direct_icon` (720×288 @xhdpi / 1080×432 @xxhdpi), разделитель 1dp
`#b3d8d8d8` и пояснение `ID550506` («Sound adjustment is disabled. To enable it, turn off
Direct Source.»). Включается переключателем `src_direct_switch` в рамке; двойной тап по нему
включает/выключает всё разом (`ID550510`, `ID550514`).

Что выключает в порте (`SoundSettings.ApplyTo`) — и сразу выходит, не применяя остальное:

```csharp
if (DirectSource) {
    chain.Equalizer.SetEnabled(false);  chain.ClearBass.SetLevel(0);
    chain.DcPhase.SetEnabled(false);    chain.Vinyl.SetEnabled(false);
    chain.Dsee.SetMode(DseeProcessor.Mode.Off);
    chain.Normalizer.SetEnabled(false);  return;
}
```

В прошивке состав «выключенного» задаёт `setEnabledSourceDirect(boolean)` в сервисе; по
смыслу список тот же — остальные настройки звука не действуют.

## 12. Дизайн-токены A300

Источник — `_out/a300/DESIGN.md`, `_out/a300/RESOURCES.md`, `_out/a300/design_tokens.json`
(его читают оба порта).

### 12.1 Палитра

| Роль | Токен | Значение | | Роль | Токен | Значение |
|---|---|---|---|---|---|---|
| Фон приложения | `B0` | `#000000` | | Тёмный текст на светлом (наклейка) | `C5` | `#de000000` (87 %) |
| Поверхность диалога / попапа | `B1` | `#282828` | | Нажатие (ripple) | `R1` | `#52ffffff` (32 %) |
| Фон строки списка | `B2` | `#2a2a2a` | | Разделители | `White1/2/3` | `#33ffffff` / `#3dffffff` / `#99ffffff` |
| **Акцент (золото Walkman)** | `A1` = `C4` = `R2` | **`#c0a565`** | | Ползунок seekbar / подсветка полосы EQ | `LightGray` + `White0` / `EqualizerSelectBandColor` | thumb `#fafafa`, прогресс `#ffffff` / `#31ffffff` |
| Текст основной | `C1` | `#ffffff` | | Текст вторичный / подсказка | `C2` / `C3` | `#99ffffff` (60 %) / `#61ffffff` (38 %) |

Правила: ничего цветного, кроме золота; градиентов в своих drawable — ноль файлов; теней
нет, кроме `elevation = 8dp` у всплывающих слоёв.

### 12.2 Типографика

| Роль | sp | Вес | | Роль | sp | Вес |
|---|---|---|---|---|---|---|
| Заголовок экрана | 20 (`text_size_L`) | 500 | | Вторичный текст | 14 (`text_size_S`) | 400 |
| Крупный заголовок | 24 (`text_size_LL`) | 500 | | Подпись | 12 (`text_size_SS`) | 400 |
| Подзаголовок | 18 (`text_size_LM`) | 400 | | Микро | 10 (`text_size_SSS`) | 400 |
| Основной текст / строка списка | 16 (`text_size_M`) | 400 | | Крупные цифры (таймер, DAC) | 34 / 48 | 300 / 500 |

Своего шрифта в APK **нет**: Roboto, начертание задаётся числовым весом
`android:textFontWeight` = 300 / 400 / 500 / 700 (`@integer/font_weight_{Li,Re,Me,Bo}`).

### 12.3 Сетка и компоненты

| Что | Значение |
|---|---|
| Боковой отступ экрана | **16dp** (82 использования `marginStart`, 49 — `marginEnd`); шаг сетки 4dp (16 / 8 / 12 / 24 / 4) |
| Верхняя панель экрана | **56dp** (42 layout'а), кнопка в ней 104×36dp |
| Строка списка с переключателем / кнопка | **64dp** (`ListSwitchStyle`; обычная строка — `wrap_content` + 16dp по краям) / мин. 64×36dp (`WmButtonStyle`), текст 14sp |
| Скругление | **4dp** (`@dimen/round_radius`) |
| Рамка диалога / риппл | `inset` 12dp по бокам, 40dp сверху, 16dp снизу + `#282828` + радиус 4dp / по всей строке `#52ffffff` |
| Полоса EQ (A300) | `equalizer_pointer_width` 24dp (28 / 29 / 30 / 34dp по ширине экрана), высота 128 / 165 / 205dp |

### 12.4 Светлое меню и списки, тёмные полосы прокрутки

Оригинал тёмный, но **выпадающие списки и контекстные меню у Sony светлые с чёрным
текстом**; в Windows-порте это воспроизведено намеренно (`App.xaml`):

| Элемент | В порте | Почему |
|---|---|---|
| `ContextMenu` / `MenuItem` | фон `#F6F6F6`, рамка `#40000000`, радиус 2, текст `#FF000000`, отступы 16,8 | системный шаблон WPF на чёрном фоне нечитаем; чёрный цвет задан у самого окна, иначе неявный стиль `TextBlock` перебивал наследование |
| Полосы прокрутки | чёрный жёлоб, белый ползунок («точка» захвата) | светлый системный шаблон со стрелками выглядел инородно на чёрном экране |
| Заголовки секций / подсказки | 12sp, вес 500, акцент `#c0a565`, отступ `0,16,0,4` / 12sp `#61ffffff` (токен `C3`) | как группы настроек в прошивке |

## 13. Окно «Sound adjustment» в порте

Открывается из меню ⋮ главного окна: пункт **Sound adjustments** (`MainWindow.xaml`) →
`SoundWindow(_engine)`; второй пункт меню — **Visualizer** (переход на экран кассеты).
`port/src/Walkman.Player.Win/SoundWindow.xaml` — окно 560×700, фон `#000000`, заголовок
«Sound adjustment», содержимое в `ScrollViewer` с padding 16:

| Блок | Элемент | Что делает |
|---|---|---|
| Эквалайзер | `ComboBox PresetBox` | 8 пресетов `Off … Custom 2`, пересчитывает все полосы |
| | `Border` `#282828` + рамка `#33FFFFFF` + радиус 4 + padding 8 → `Canvas EqCanvas` (h 150) + `ContentControl BandHost` | график АЧХ и ползунки |
| | 10 вертикальных `Slider` (−20…+20, шаг 1, `IsSnapToTickEnabled`, h 110) + подпись частоты (10 кегль, `#99FFFFFF`) + значение (10 кегль, `#C0A565`); ниже подпись «Полосы: 31 · 62 · 125 · 250 · 500 Гц · 1 · 2 · 4 · 8 · 16 кГц (шаг 1 дБ, ±20 дБ)» | ручная правка (переводит пресет в `Custom 1`); подпись — 11 кегль, `#61FFFFFF` |
| Clear Bass | `Slider BassSlider` (−10…+10, шаг 1) + метка «N дБ» | `ClearBassLevel` |
| DSEE AI | `CheckBox DseeBox` «Включить DSEE AI (сеть из прошивки)» + `Slider DseeAmount` (−6…+30 дБ, шаг 1) с меткой | `DseeEnabled` и **ручка порта** — насколько громко добавлять синтезированный верх (`DseeAmountDb`, по умолчанию +8 дБ) |
| | `TextBlock DseeInfo` | сколько моделей/свёрток загружено и сколько полос предсказывается, либо «модель не загружена (нет assets/firmware/DseeAi_ICX1293.bin)» |
| Vinyl Processor | `CheckBox VinylBox` + `ComboBox VinylTypeBox` (4 типа) | `VinylEnabled`, `VinylType` |
| DC Phase | `CheckBox DcBox` + `ComboBox DcTypeBox` (**9** типов, `Type A LOW … Type C HIGH`) | `DcPhaseEnabled`, `DcPhaseType` |
| Dynamic Normalizer / Direct Source | `CheckBox NormalizerBox` / `CheckBox DirectBox` «Выключить все эффекты» | `NormalizerEnabled` / `DirectSource` |
| Подсказка | `TextBlock Hint` + `HintText` | что считается по настоящим коэффициентам, а что аппроксимировано |

Ручки DSEE — ровно две: `DseeAmountDb` (ползунок) и `DseeStrength` (в окне **нет** элемента,
значение по умолчанию 0.8). В `DseeProcessor` используются `Strength` — доверие предсказанию
сети, `OutputTrimDb` — уровень добавленного верха, `HarmonicsAmount = 0.25` и
`TransientAmount = 0.15` — только для режима `Emulated`. Кривая эквалайзера рисуется в
`SoundWindow.xaml.cs::DrawCurve`: **21 горизонтальная линия** (каждая 5-я ярче, `#5AFFFFFF`
против `#33FFFFFF`), 10 вертикальных по центрам полос, ломаная цветом `#C0A565` толщиной 2 и
точки-маркеры 6×6; `y = h/2 − gain/40 · h` (полная высота — 40 дБ).

Где сохраняются настройки (текущее состояние эффектов видно строкой статуса главного окна:
`DSEE AI · Vinyl Standard · EQ · CB +4 · DC · DN · repeat all · shuffle`):

| Платформа | Механизм |
|---|---|
| Android-порт | `PlayerHub`: `SharedPreferences("walkman-port")`, ключ `sound-settings`, JSON из `SoundSettings.ToJson()`; `PlayerHub.Save(context)` — после каждого изменения в `SoundAdjustActivity` |
| Windows-плеер | `SoundSettings` живёт в памяти (`PlayerEngine.Settings`). В `session.json` (`%LOCALAPPDATA%\WalkmanPlayer\session.json`) хранятся только папка, трек, позиция, повтор, перемешивание — **настройки звука между запусками не сохраняются**, после перезапуска действуют значения по умолчанию (в Debug-сборке демо-трек включает DSEE и выключает Vinyl) |
| Ядро и тесты | `SoundSettings.ToJson()` / `FromJson()` — покрыто self-test |

## 14. Скриншоты и как проверять

| Файл | Что показывает |
|---|---|
| `port/_shots/sound_crop.png` | окно «Sound adjustment» с **раскрытым списком пресетов**: светлый список с чёрным текстом (`Off`, `Bright`, `Excited`, `Mellow`, `Relaxed`, `Vocal`, `Custom 1`, `Custom 2`), золотые заголовки секций, 10 полос с подписями `31 … 16k` и значениями, ниже `Clear Bass`, `DSEE AI`, белый ползунок на чёрном жёлобе прокрутки |
| `port/_shots/menu_crop.png` | меню ⋮ главного окна: `Sound adjustments`, `Visualizer` — светлая плашка `#F6F6F6` с чёрным текстом (§12.4) |

Автопроверки звука: `dotnet run --project port/src/Walkman.Core.SelfTest` — среди 107
проверок есть «10 полос, клип ±20 дБ, пресеты, АЧХ», «Clear Bass +10 дБ поднимает низ и не
трогает 4 кГц», «DC Phase: ненулевая групповая задержка на 40 Гц», «DSEE ×2 апсемплинг, не
NaN, добавляет энергию выше 10 кГц, успевает в реальном времени», сериализация настроек.

## 15. Ограничения и что требует проверки

| Ограничение | Подробности |
|---|---|
| **Числовых кривых пресетов EQ нет; шаг gain в UI не установлен** | В APK кривых нет (UI отправляет только номер, кривые строит сервис); кривые в порте подобраны по смыслу названий, настоящие — только через `getEq10BandGain(i)` на устройстве или дизассемблирование `IzmAudioManager`. API целочисленный (1 дБ), но квантование самого экрана (`getEqGainFromY`) не установлено; в порте шаг 1 дБ |
| **Clear Bass в APK отсутствует** | Только сервисный ключ `izm_eq_tone_band_bass`; регулятор в порте — своя полка 62 Гц ±10 дБ |
| VPT отсутствует | Ключи `izm_vpt`, `izm_vpt_mode` в DEX есть, UI и графики нет — в порте не реализовано |
| DC Phase | Точные коэффициенты Sony не разобраны, в порте allpass-аппроксимация. В UI A300 — 6 типов, в порте в списке 9 (включая `Type C *`): осознанное расширение, требует решения |
| Dynamic Normalizer / DSD Remastering | AGC, таблицы `Drangepara*.bin` ещё не подставлены / в порте **не реализовано** (только A300, нужен свой DSD-декодер) |
| Сохранение настроек | Android — да (SharedPreferences); Windows — **нет** (только память). Если нужно — писать `SoundSettings.ToJson()` в `session.json` |
| `DseeStrength` без ручки | Параметр есть в модели, но элемента в окне нет — меняется только из кода |
| Порядок эффектов и пунктов | В прошивке порядок эффектов задаёт HAL, точный порядок DPF-эффектов **не установлен**; в порте порядок свой и вынесен в одно место (`DspChain`): DSEE → EQ → Clear Bass → DC Phase → Vinyl → Dynamic Normalizer (см. `04-DSP-CHAIN.md`). Порядок пунктов «Settings» задаётся кодом — тоже не установлен |
| Расхождение источников по Vinyl | В `SCREENS_BEHAVIOR.md` упомянут «vinyl type + gain», но в дампах layout'ов регулятора уровня нет — **требует проверки**; в порте есть только тип (плюс свой `WetBoostDb` в коде) |
| Цвета в Android-порте | `SoundAdjustActivity` рисует заголовки `#FFD479`, подписи `#C8C8D2` вместо токенов `#c0a565` / `#99ffffff` — расхождение с §12 |
| Кодировка комментариев | В `Core/Audio/Filters.cs` и `Core/Sound/DcPhaseLinearizer.cs` часть XML-комментариев записана в неверной кодировке (mojibake) — на работу не влияет, читать невозможно |

## 16. Связанные документы

* `01-CASSETTE-UI.md` — экран кассеты: правило выбора кассеты по качеству файла, геометрия,
  текст на наклейке, анимация катушек.
* `03-DSEE-HX-AI.md` — DSEE HX / DSEE AI: модель из прошивки, контейнер, синтез верхних
  полос, ручки и замеры; `04-DSP-CHAIN.md` — порядок эффектов и весь DSP-тракт порта.
* `_out/SOUNDADJUSTMENT.md` — первичный разбор приложения (экраны, AIDL, ключи
  SharedPreferences, ассеты); `_out/soundadjust/layouts/INDEX.md` — индекс всех 135 дампов
  layout'ов; `_out/a300/DESIGN.md`, `_out/a300/RESOURCES.md` — дизайн-токены и ресурсы A300.
