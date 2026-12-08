# Builds

Здесь лежат файлы релиза — их и надо прикреплять во вкладке **Releases** на GitHub.

| Файл | Что это | Чем собирается |
|---|---|---|
| `WALKMAN-0.1.0-alpha.1-win-x64.zip` | плеер для Windows 10/11 x64, один самодостаточный `.exe` | `tools/make-release.ps1` (или job `windows` в CI) |
| `WALKMAN-0.1.0-alpha.1-android.apk` | APK для Android 11+ (API 30), подпись отладочным ключом | `build.cmd apk` локально или job `android` в CI |

## Почему APK здесь нет

APK собирается только там, где есть .NET 10 SDK, workload `.NET Android` **и** настоящий
Android SDK (platform 36 + Build-Tools). На машине, где собирался этот альфа-релиз, Android
SDK нет, поэтому APK собирает CI — см. `.github/workflows/build.yml`. Достаточно поставить
тег: job `release` сам прикрепит оба файла к релизу.

Собрать локально:

```bash
export ANDROID_HOME=/path/to/Android/Sdk      # Windows: set ANDROID_HOME=C:\Users\<you>\AppData\Local\Android\Sdk
dotnet workload install android
dotnet build src/Walkman.Player.Android/Walkman.Player.Android.csproj -c Release
# → src/Walkman.Player.Android/bin/Release/net10.0-android36.0/*-Signed.apk
```

## Windows-сборка целиком

```powershell
# из корня репозитория
dotnet publish src/Walkman.Player.Win/Walkman.Player.Win.csproj -c Release -r win-x64 `
  --self-contained true -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true `
  -p:DebugType=none -o out/win-x64
```

`tools/make-release.ps1` делает ровно это и пакует zip в этот каталог, добавляя внутрь
README/NOTICE/LICENSE — чтобы человек, скачавший архив, сразу видел, что это и как запускать.
