using System;
using System.Collections.Generic;
using System.Threading;
using Android.Graphics;
using Android.OS;
using Android.Widget;

namespace Walkman.Player.Droid.Ui;

/// <summary>
/// Обложки: декодирование в фоне с уменьшением до нужного размера (строки списка — 46 dp,
/// а файл обложки бывает 1500×1500) и небольшой кэш. Без этого прокрутка библиотеки дёргается.
/// </summary>
public static class Images
{
    private const int CacheLimit = 160;
    private static readonly Dictionary<string, Bitmap?> Cache = new(StringComparer.Ordinal);
    private static readonly LinkedList<string> Order = new();
    private static readonly object Gate = new();
    private static readonly Handler Main = new(Looper.MainLooper!);

    /// <summary>Синхронно (обложка «сейчас играет» — нужна сразу).</summary>
    public static Bitmap? Load(string? path, int maxPx)
    {
        if (string.IsNullOrEmpty(path)) return null;
        string key = path + "@" + maxPx;
        lock (Gate)
        {
            if (Cache.TryGetValue(key, out var hit)) return hit;
        }
        var bmp = Decode(path, maxPx);
        Put(key, bmp);
        return bmp;
    }

    /// <summary>В фоне: картинка ставится, только если ImageView всё ещё показывает тот же путь.</summary>
    public static void LoadInto(ImageView view, string? path, int maxPx, Bitmap? fallback)
    {
        if (string.IsNullOrEmpty(path))
        {
            view.Tag = null;
            view.SetImageBitmap(fallback);
            return;
        }
        string key = path + "@" + maxPx;
        lock (Gate)
        {
            if (Cache.TryGetValue(key, out var hit))
            {
                view.Tag = key;
                view.SetImageBitmap(hit ?? fallback);
                return;
            }
        }
        view.Tag = key;
        view.SetImageBitmap(fallback);
        ThreadPool.QueueUserWorkItem(_ =>
        {
            var bmp = Decode(path, maxPx);
            Put(key, bmp);
            Main.Post(() =>
            {
                if (view.Tag?.ToString() == key) view.SetImageBitmap(bmp ?? fallback);
            });
        });
    }

    private static void Put(string key, Bitmap? bmp)
    {
        if (bmp is null) return;              // неудачу не запоминаем: в следующий раз файл может быть готов
        lock (Gate)
        {
            if (Cache.ContainsKey(key)) return;
            Cache[key] = bmp;
            Order.AddLast(key);
            while (Order.Count > CacheLimit)
            {
                Cache.Remove(Order.First!.Value);
                Order.RemoveFirst();
            }
        }
    }

    private static Bitmap? Decode(string path, int maxPx)
    {
        try
        {
            if (!System.IO.File.Exists(path)) return null;
            var bounds = new BitmapFactory.Options { InJustDecodeBounds = true };
            BitmapFactory.DecodeFile(path, bounds);
            int sample = 1;
            int side = Math.Max(bounds.OutWidth, bounds.OutHeight);
            while (side / (sample * 2) >= maxPx) sample *= 2;
            return BitmapFactory.DecodeFile(path, new BitmapFactory.Options { InSampleSize = sample });
        }
        catch (Exception) { return null; }
    }

    /// <summary>
    /// «Размытая» копия для фона плеера: обложка ужимается до 24 px, а ImageView растягивает её
    /// с фильтрацией — получается мягкое пятно цвета, как BlurEffect Radius=90 на Windows.
    /// </summary>
    public static Bitmap? Blurred(Bitmap? source)
    {
        if (source is null) return null;
        try
        {
            int w = 24, h = Math.Max(1, (int)(24.0 * source.Height / Math.Max(1, source.Width)));
            var tiny = Bitmap.CreateScaledBitmap(source, w, h, true);
            return Bitmap.CreateScaledBitmap(tiny, w * 4, h * 4, true);
        }
        catch (Exception) { return null; }
    }
}
