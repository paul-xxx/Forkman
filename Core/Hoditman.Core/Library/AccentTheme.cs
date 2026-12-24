using System;
using System.Linq;

namespace Hoditman.Core.Library;

/// <summary>Цвет акцента плеера: кнопки, вкладки, играющий трек. Первый — родной золотой.</summary>
public static class AccentTheme
{
    public static readonly (string Key, uint Rgb)[] All =
    {
        ("gold", 0xC0A565), ("orange", 0xE2762A), ("red", 0xD9574D), ("silver", 0xAEB6BF), ("blue", 0x6C9BD6), ("green", 0x79B083)
    };

    public static uint Rgb(string? key) => All.FirstOrDefault(a => a.Key == key) is { Key: not null } found ? found.Rgb : All[0].Rgb;
}
