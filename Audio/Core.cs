using System;
using NAudio.Dsp;
using NAudio.Wave;

namespace Xuntanza.Audio
{
    /// <summary>Formato interno de toda la mezcla: float, 48 kHz, estéreo.</summary>
    public static class Fmt
    {
        public const int Rate = 48000;
        public const int Channels = 2;
        public static readonly WaveFormat Internal = WaveFormat.CreateIeeeFloatWaveFormat(Rate, Channels);
    }

    /// <summary>Buffer circular (thread-safe) que une una fuente con una salida: es el "cable".</summary>
    public sealed class RingBuffer
    {
        private readonly float[] _buf;
        private int _read, _write, _count;
        private bool _primed;
        private readonly object _lk = new object();

        // Muestras (no frames). 48000*2 = 1 s.
        private const int Capacity = Fmt.Rate * Fmt.Channels;
        private const int PrimeSamples = Fmt.Rate * Fmt.Channels * 15 / 1000;   // 15 ms antes de empezar a sonar
        private const int MaxLatency = Fmt.Rate * Fmt.Channels * 120 / 1000;    // si se acumula más de 120 ms...
        private const int TrimTo = Fmt.Rate * Fmt.Channels * 40 / 1000;         // ...se recorta a 40 ms

        public RingBuffer() { _buf = new float[Capacity]; }

        public void Write(float[] src, int count)
        {
            lock (_lk)
            {
                int offset = 0;
                if (count > Capacity) { offset = count - Capacity; count = Capacity; }
                int overflow = _count + count - Capacity;
                if (overflow > 0) { _read = (_read + overflow) % Capacity; _count -= overflow; }
                for (int i = 0; i < count; i++)
                {
                    _buf[_write] = src[offset + i];
                    _write++; if (_write == Capacity) _write = 0;
                }
                _count += count;
            }
        }

        /// <summary>Suma (mezcla) en dst lo disponible. Devuelve muestras sumadas.</summary>
        public int ReadAdd(float[] dst, int offset, int count)
        {
            lock (_lk)
            {
                if (!_primed)
                {
                    if (_count < PrimeSamples) return 0;
                    _primed = true;
                }
                if (_count > MaxLatency)
                {
                    int drop = _count - TrimTo;
                    drop -= drop % Fmt.Channels;
                    _read = (_read + drop) % Capacity; _count -= drop;
                }
                int n = Math.Min(count, _count);
                n -= n % Fmt.Channels;
                for (int i = 0; i < n; i++)
                {
                    dst[offset + i] += _buf[_read];
                    _read++; if (_read == Capacity) _read = 0;
                }
                _count -= n;
                if (n < count) _primed = false; // se vació: volvemos a esperar un poco
                return n;
            }
        }

        public void Clear() { lock (_lk) { _read = _write = _count = 0; _primed = false; } }
    }

    /// <summary>Convierte cualquier formato de captura a float 48 kHz estéreo.</summary>
    public sealed class StereoConverter
    {
        private static readonly Guid SubPcm = new Guid("00000001-0000-0010-8000-00aa00389b71");
        private static readonly Guid SubFloat = new Guid("00000003-0000-0010-8000-00aa00389b71");

        public WaveFormat Source { get; }
        private readonly bool _isFloat;
        private readonly int _bits, _ch, _blockAlign;
        private readonly WdlResampler _rs;
        private float[] _stereo = new float[0];
        private float[] _out = new float[0];

        public StereoConverter(WaveFormat f)
        {
            Source = f;
            _ch = Math.Max(1, f.Channels);
            _bits = f.BitsPerSample;
            _blockAlign = f.BlockAlign > 0 ? f.BlockAlign : _ch * _bits / 8;
            if (f is WaveFormatExtensible ext) _isFloat = ext.SubFormat == SubFloat;
            else _isFloat = f.Encoding == WaveFormatEncoding.IeeeFloat;
            if (f.Encoding == WaveFormatEncoding.Extensible && !(f is WaveFormatExtensible))
                _isFloat = _bits == 32; // mejor suposición
            if (f.SampleRate != Fmt.Rate)
            {
                _rs = new WdlResampler();
                _rs.SetMode(true, 2, false);
                _rs.SetFilterParms();
                _rs.SetFeedMode(true);
                _rs.SetRates(f.SampleRate, Fmt.Rate);
            }
        }

        public bool Matches(WaveFormat f) => ReferenceEquals(f, Source) || f.Equals(Source);

        /// <summary>Devuelve buffer con muestras estéreo a 48 kHz y su número de muestras.</summary>
        public float[] Process(byte[] data, int bytes, out int samples)
        {
            int frames = bytes / _blockAlign;
            if (_stereo.Length < frames * 2) _stereo = new float[frames * 2];
            int bps = _bits / 8;
            for (int fr = 0; fr < frames; fr++)
            {
                int baseIdx = fr * _blockAlign;
                float l = ReadSample(data, baseIdx, bps);
                float r = _ch > 1 ? ReadSample(data, baseIdx + bps, bps) : l;
                _stereo[fr * 2] = l;
                _stereo[fr * 2 + 1] = r;
            }
            if (_rs == null) { samples = frames * 2; return _stereo; }

            int n = _rs.ResamplePrepare(frames, 2, out float[] inBuf, out int inOff);
            Array.Copy(_stereo, 0, inBuf, inOff, n * 2);
            int maxOut = (int)((long)frames * Fmt.Rate / Source.SampleRate) + 64;
            if (_out.Length < maxOut * 2) _out = new float[maxOut * 2];
            int outFrames = _rs.ResampleOut(_out, 0, n, maxOut, 2);
            samples = outFrames * 2;
            return _out;
        }

        private float ReadSample(byte[] d, int i, int bps)
        {
            if (_isFloat)
            {
                if (bps == 4) return BitConverter.ToSingle(d, i);
                if (bps == 8) return (float)BitConverter.ToDouble(d, i);
            }
            switch (bps)
            {
                case 2: return BitConverter.ToInt16(d, i) / 32768f;
                case 3: return ((d[i] << 8) | (d[i + 1] << 16) | (d[i + 2] << 24)) / 2147483648f;
                case 4: return BitConverter.ToInt32(d, i) / 2147483648f;
                case 1: return (d[i] - 128) / 128f;
                default: return 0f;
            }
        }
    }
}
