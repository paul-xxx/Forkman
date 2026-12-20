# Технические заметки / Technical notes

Рабочие заметки, по которым собран HODITMAN. Они на русском: это инженерные логи, а не
документация для пользователя, и переводить 450 КБ заметок по DSP пока не самое полезное дело.
Всё, что нужно, чтобы собрать и запустить плеер, есть в трёх README в корне репозитория:
[`README.md`](../README.md) (английский), [`README.ru.md`](../README.ru.md),
[`README.kk.md`](../README.kk.md).

These are the engineering notes HODITMAN was built from, in Russian. Everything you need to
build and run the app is in the three README files in the repository root.

- [`ROADMAP.md`](ROADMAP.md) — текущие планы.
- [`INDEX.md`](INDEX.md) — оглавление заметок 00–10.
- [`NOTICE.md`](../NOTICE.md) — правовая часть.

## Старые названия

Заметки 00–10 написаны, когда проект был портом плеера Sony Walkman и ещё не назывался
HODITMAN (переименован в v0.3.0). Поэтому в них старые названия эффектов, старые пути и старое
число тестов. Где речь о самой прошивке Sony, названия Sony остаются: так эффекты называются
там. Для кода этого репозитория соответствие такое:

The notes 00–10 predate the rename and use the old names and paths. The table maps them to
the current ones.

| В заметках | Сейчас |
|---|---|
| WALKMAN, порт Walkman (как имя плеера) | HODITMAN |
| `src/Walkman.Core/` | `Core/Hoditman.Core/` |
| `src/Walkman.Core.SelfTest/` | `Core/Hoditman.Core.SelfTest/` |
| `src/Walkman.Player.Win/`, `WalkmanPlayer.exe` | `PC/Hoditman.PC/`, `HoditmanPlayer.exe` |
| `src/WalkmanPort.Android/`, `src/Walkman.Player.Android/` | `Android/Hoditman.Android/` |
| `src/Walkman.Port.PC/` (консольный плеер) | в этом репозитории нет |
| `assets/firmware/` | `assets/data/` |
| DSEE HX AI (`DseeProcessor`, `Sound/Dsee/*`) | HFX (`HfxProcessor`, `Sound/Hfx/*`), данные `hfx_net.bin`, `hfx_net.cfg` |
| VPT (`Vpt.cs`, `vpt_ir.bin`) | RXT (`Rxt.cs`, `rxt_rooms.bin`) |
| Clear Bass | Deep Bass |
| DC Phase Linearizer | Bass Phase (`BassPhaseLinearizer.cs`) |
| Dynamic Normalizer | Normalizer |
| Vinyl Processor (`vinylcoeff.csv`) | Vinyl (`vinyl_types.csv`) |
| ClearPhase (позже FlatPhase) | удалён в v0.4.0; вместо него коррекция наушников по профилям OPRA |
