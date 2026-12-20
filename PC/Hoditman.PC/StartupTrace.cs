using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;

namespace Hoditman.PC;

/// <summary>
/// Замер запуска: при переменной окружения HODITMAN_TRACE=1 пишет в %TEMP%\hoditman-startup.txt,
/// сколько миллисекунд прошло от старта процесса до каждого этапа.
/// </summary>
public static class StartupTrace
{
    private static readonly bool On = Environment.GetEnvironmentVariable("HODITMAN_TRACE") == "1";
    private static readonly List<string> Lines = new();

    public static void Mark(string stage)
    {
        if (!On) return;
        double ms = (DateTime.Now - Process.GetCurrentProcess().StartTime).TotalMilliseconds;
        lock (Lines) Lines.Add($"{ms,7:F0} мс  {stage}");
    }

    public static void Flush()
    {
        if (!On) return;
        lock (Lines) File.WriteAllLines(Path.Combine(Path.GetTempPath(), "hoditman-startup.txt"), Lines);
    }
}
