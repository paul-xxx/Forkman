using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Walkman.Player.Win;

/// <summary>
/// Регистрация плеера в Windows для текущего пользователя (HKCU, без прав администратора):
/// пункт «Открыть с помощью», список «Приложения по умолчанию».
/// Снятие удаляет ровно то, что добавили, и не трогает чужие ассоциации.
/// Windows 10/11 не позволяет программе самой стать плеером по умолчанию — это выбирает
/// пользователь в «Параметры → Приложения по умолчанию».
/// </summary>
public sealed class FileAssociation
{
    public const string ProgId = "WalkmanPlayer.Audio";
    public const string AppName = "Walkman Player";
    private const string ExeName = "WalkmanPlayer.exe";

    /// <summary>Те же типы, что открывает плеер (AudioExtensions).</summary>
    public static readonly string[] Extensions =
    {
        ".mp3", ".aac", ".m4a", ".wav", ".flac", ".dsf", ".dff", ".wma",
        ".aif", ".aiff", ".ogg", ".opus", ".ape"
    };

    private readonly string _root;          // "Software" — настоящая регистрация; иное — тестовая ветка
    private readonly bool _notifyShell;

    /// <param name="root">Корень внутри HKCU. Для автотеста — отдельная ветка, чтобы не трогать систему.</param>
    public FileAssociation(string root = "Software")
    {
        _root = root;
        _notifyShell = root == "Software";
    }

    private string Classes => _root + @"\Classes";
    private string Capabilities => _root + @"\WalkmanPlayer\Capabilities";
    private string RegisteredApplications => _root + @"\RegisteredApplications";

    public static string CurrentExe => Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, ExeName);

    private static string Command(string exe) => $"\"{exe}\" \"%1\"";

    /// <summary>Какой exe сейчас зарегистрирован (null — не зарегистрирован).</summary>
    public string? RegisteredExe()
    {
        using var key = Registry.CurrentUser.OpenSubKey($@"{Classes}\{ProgId}\shell\open\command");
        if (key?.GetValue(null) is not string command) return null;
        // "C:\...\WalkmanPlayer.exe" "%1"
        int end = command.IndexOf('"', 1);
        return command.StartsWith('"') && end > 1 ? command[1..end] : command;
    }

    public bool IsRegistered => RegisteredExe() is not null;

    public void Register(string exe)
    {
        var cu = Registry.CurrentUser;

        // ProgID: как открывать, иконка, название типа
        using (var prog = cu.CreateSubKey($@"{Classes}\{ProgId}"))
        {
            prog.SetValue(null, "Аудиофайл (Walkman Player)");
            using (var icon = prog.CreateSubKey("DefaultIcon")) icon.SetValue(null, $"\"{exe}\",0");
            using (var cmd = prog.CreateSubKey(@"shell\open\command")) cmd.SetValue(null, Command(exe));
        }

        // «Открыть с помощью»: ProgID в OpenWithProgids каждого расширения
        foreach (var ext in Extensions)
        {
            using var owp = cu.CreateSubKey($@"{Classes}\{ext}\OpenWithProgids");
            owp.SetValue(ProgId, Array.Empty<byte>(), RegistryValueKind.None);
        }

        // Applications\WalkmanPlayer.exe — имя в списке и поддерживаемые типы
        using (var app = cu.CreateSubKey($@"{Classes}\Applications\{ExeName}"))
        {
            app.SetValue("FriendlyAppName", AppName);
            using (var cmd = app.CreateSubKey(@"shell\open\command")) cmd.SetValue(null, Command(exe));
            using var types = app.CreateSubKey("SupportedTypes");
            foreach (var ext in Extensions) types.SetValue(ext, "");
        }

        // «Приложения по умолчанию»: Capabilities + RegisteredApplications
        using (var caps = cu.CreateSubKey(Capabilities))
        {
            caps.SetValue("ApplicationName", AppName);
            caps.SetValue("ApplicationDescription", "Плеер в стиле Sony Walkman: DSEE, Vinyl Processor, кассета");
            caps.SetValue("ApplicationIcon", $"\"{exe}\",0");
            using var fa = caps.CreateSubKey("FileAssociations");
            foreach (var ext in Extensions) fa.SetValue(ext, ProgId);
        }
        using (var reg = cu.CreateSubKey(RegisteredApplications))
            reg.SetValue(AppName, Capabilities);   // путь относительно HKCU

        Notify();
    }

    public void Unregister()
    {
        var cu = Registry.CurrentUser;
        cu.DeleteSubKeyTree($@"{Classes}\{ProgId}", throwOnMissingSubKey: false);
        cu.DeleteSubKeyTree($@"{Classes}\Applications\{ExeName}", throwOnMissingSubKey: false);

        foreach (var ext in Extensions)
        {
            using (var owp = cu.OpenSubKey($@"{Classes}\{ext}\OpenWithProgids", writable: true))
                owp?.DeleteValue(ProgId, throwOnMissingValue: false);
            // пустые ключи, которые создали мы, убираем; чужие значения не трогаем
            DeleteIfEmpty(cu, $@"{Classes}\{ext}\OpenWithProgids");
            DeleteIfEmpty(cu, $@"{Classes}\{ext}");
        }

        cu.DeleteSubKeyTree(Capabilities, throwOnMissingSubKey: false);
        DeleteIfEmpty(cu, _root + @"\WalkmanPlayer");
        using (var reg = cu.OpenSubKey(RegisteredApplications, writable: true))
            reg?.DeleteValue(AppName, throwOnMissingValue: false);

        Notify();
    }

    private static void DeleteIfEmpty(RegistryKey parent, string path)
    {
        using (var key = parent.OpenSubKey(path))
        {
            if (key is null || key.SubKeyCount > 0 || key.ValueCount > 0) return;
        }
        try { parent.DeleteSubKey(path, throwOnMissingSubKey: false); } catch (Exception) { }
    }

    private void Notify()
    {
        if (_notifyShell) SHChangeNotify(0x08000000 /* SHCNE_ASSOCCHANGED */, 0, IntPtr.Zero, IntPtr.Zero);
    }

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int eventId, int flags, IntPtr item1, IntPtr item2);

    /// <summary>
    /// Автотест в отдельной ветке HKCU\Software\WalkmanPlayerAssocTest: регистрирует, проверяет
    /// ключи, снимает, проверяет, что не осталось ничего своего и уцелело чужое.
    /// </summary>
    public static string SelfTest()
    {
        const string testRoot = @"Software\WalkmanPlayerAssocTest";
        var cu = Registry.CurrentUser;
        var report = new List<string>();
        try
        {
            cu.DeleteSubKeyTree(testRoot, throwOnMissingSubKey: false);
            // «чужая» ассоциация, которая должна уцелеть
            using (var foreign = cu.CreateSubKey($@"{testRoot}\Classes\.mp3\OpenWithProgids"))
                foreign.SetValue("OtherPlayer.mp3", Array.Empty<byte>(), RegistryValueKind.None);

            var fa = new FileAssociation(testRoot);
            fa.Register(@"C:\Test Folder\WalkmanPlayer.exe");
            report.Add($"после регистрации: exe='{fa.RegisteredExe()}'");
            using (var owp = cu.OpenSubKey($@"{testRoot}\Classes\.flac\OpenWithProgids"))
                report.Add(".flac → OpenWithProgids содержит наш ProgID = " + (owp?.GetValueNames().Contains(ProgId) == true));
            using (var caps = cu.OpenSubKey($@"{testRoot}\WalkmanPlayer\Capabilities\FileAssociations"))
                report.Add($"Capabilities: {caps?.ValueCount ?? 0} расширений из {Extensions.Length}");
            using (var reg = cu.OpenSubKey($@"{testRoot}\RegisteredApplications"))
                report.Add("RegisteredApplications → " + reg?.GetValue(AppName));

            fa.Unregister();
            report.Add($"после снятия: зарегистрирован = {fa.IsRegistered}");
            using (var owp = cu.OpenSubKey($@"{testRoot}\Classes\.mp3\OpenWithProgids"))
                report.Add(".mp3: чужая ассоциация уцелела = " + (owp?.GetValueNames().Contains("OtherPlayer.mp3") == true) +
                           ", наша убрана = " + (owp?.GetValueNames().Contains(ProgId) != true));
            report.Add(".flac: ключ убран целиком = " + (cu.OpenSubKey($@"{testRoot}\Classes\.flac") is null));
            report.Add("Applications\\WalkmanPlayer.exe убран = " + (cu.OpenSubKey($@"{testRoot}\Classes\Applications\{ExeName}") is null));
            report.Add("Capabilities убраны = " + (cu.OpenSubKey($@"{testRoot}\WalkmanPlayer") is null));
        }
        catch (Exception ex)
        {
            report.Add("ОШИБКА: " + ex.GetType().Name + ": " + ex.Message);
        }
        finally
        {
            cu.DeleteSubKeyTree(testRoot, throwOnMissingSubKey: false);
        }
        return string.Join(Environment.NewLine, report);
    }
}
