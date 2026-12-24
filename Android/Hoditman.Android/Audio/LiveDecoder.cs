using System;
using System.Threading;
using Android.Media;
using Hoditman.Core.Streams;

namespace Hoditman.Droid.Audio;

/// <summary>Поток глазами движка: обычный декодер, только без длины и перемотки.</summary>
public sealed class LiveDecoder : IAudioDecoder
{
    public LiveRadio Radio { get; }
    public LiveDecoder(string url) => Radio = new LiveRadio(url, 48_000, (radio, stop) => new LiveSound(radio, stop));

    public int SampleRate => Radio.Rate;
    public int Channels => 2;
    public int BitDepth => 0;
    public double DurationSeconds => 0;
    public bool Seekable => false;
    public string CodecName => Radio.Codec.ToLowerInvariant();
    public int Read(float[] buffer, int frames) => Radio.Read(buffer, 0, frames);
    public bool Seek(double seconds) { Radio.Restart(); return true; }
    public void Dispose() => Radio.Dispose();

    /// <summary>Одно соединение: пакеты из ядра → MediaCodec. Новая песня в Ogg может прийти в другом формате.</summary>
    private sealed class LiveSound : ILiveSound
    {
        private readonly LiveRadio _radio;
        private readonly RadioConnection _link;
        private readonly IPacketSource _packets;
        private MediaCodecDecoder? _codec;
        private PacketFormat? _format;
        private ArraySegment<byte>? _next;

        public LiveSound(LiveRadio radio, CancellationToken stop)
        {
            _radio = radio;
            _link = RadioConnection.Open(radio.Url, radio.SetSong, stop);
            try
            {
                _packets = _link.Packets(radio.SetSong, stop);
                _next = _packets.Next() ?? throw new System.IO.IOException("поток пуст");
                Reopen();
            }
            catch { Dispose(); throw; }
        }

        public int Rate => _codec!.OutputRate;
        public bool Finite => _link.Finite;

        private void Reopen()
        {
            _codec?.Dispose();
            _codec = null;
            _format = _packets.Format!;
            _codec = new MediaCodecDecoder(_format, Feed);
            _radio.Describe(_link.Name, _format.Codec, _link.Kbps > 0 ? _link.Kbps : _format.Kbps);
        }

        private int Feed(Java.Nio.ByteBuffer to)
        {
            _next ??= _packets.Next();
            if (_next is not { } packet || !ReferenceEquals(_packets.Format, _format)) return -1;
            to.Clear();
            if (packet.Count > to.Remaining()) throw new System.IO.IOException("слишком большой пакет");
            to.Put(packet.Array!, packet.Offset, packet.Count);
            _next = null;
            return packet.Count;
        }

        public int Read(float[] buffer, int frames)
        {
            while (true)
            {
                int n = _codec!.ReadSome(buffer, frames);
                if (n > 0) return n;
                if (_next is null || ReferenceEquals(_packets.Format, _format)) return 0;
                Reopen();
            }
        }

        public void Dispose()
        {
            _codec?.Dispose();
            _packets?.Dispose();
            _link.Dispose();
        }
    }
}
