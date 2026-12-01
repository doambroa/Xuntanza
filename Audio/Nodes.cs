using System;
using System.Collections.Generic;
using System.Linq;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace Xuntanza.Audio
{
    /// <summary>Algo que produce sonido: micro, aplicación o "todo lo que suena" en un dispositivo.</summary>
    public abstract class AudioSource : IDisposable
    {
        public volatile float Gain = 1f;
        public volatile bool Muted;
        private float _peak;
        public string Status { get; protected set; } = "";
        public bool Ok { get; protected set; }

        private RingBuffer[] _outs = new RingBuffer[0];
        private StereoConverter _conv;
        private readonly object _lk = new object();

        public void AddOutput(RingBuffer rb) { lock (_lk) _outs = _outs.Concat(new[] { rb }).ToArray(); }
        public void RemoveOutput(RingBuffer rb) { lock (_lk) _outs = _outs.Where(x => x != rb).ToArray(); }

        public float TakePeak() { float p = _peak; _peak = 0; return p; }

        protected void Deliver(byte[] data, int bytes, WaveFormat fmt)
        {
            lock (_lk)
            {
                if (_conv == null || !_conv.Matches(fmt)) _conv = new StereoConverter(fmt);
                float[] s = _conv.Process(data, bytes, out int n);
                float g = Muted ? 0f : Gain;
                float peak = 0;
                for (int i = 0; i < n; i++)
                {
                    float v = s[i] * g;
                    if (float.IsNaN(v) || float.IsInfinity(v)) v = 0f;
                    s[i] = v;
                    float a = v < 0 ? -v : v;
                    if (a > peak) peak = a;
                }
                if (peak > _peak) _peak = peak;
                foreach (var o in _outs) o.Write(s, n);
            }
        }

        /// <summary>Se llama cada ~2 s para (re)arrancar lo que haga falta.</summary>
        public abstract void Reconcile();
        public abstract void Dispose();
    }

    /// <summary>Micrófono u otra entrada de grabación.</summary>
    public sealed class DeviceCaptureSource : AudioSource
    {
        private readonly string _deviceId;
        private readonly bool _loopback;
        private WasapiCapture _cap;
        private bool _disposed;

        public DeviceCaptureSource(string deviceId, bool loopback) { _deviceId = deviceId; _loopback = loopback; }

        public override void Reconcile()
        {
            if (_disposed || _cap != null) return;
            try
            {
                var dev = Devices.Get(_deviceId);
                if (dev == null) { Ok = false; Status = "Desconectado. Esperando a que vuelva…"; return; }
                var cap = _loopback ? new WasapiLoopbackCapture(dev) : new WasapiCapture(dev, true, 20);
                cap.DataAvailable += (s, e) => { if (e.BytesRecorded > 0) Deliver(e.Buffer, e.BytesRecorded, cap.WaveFormat); };
                cap.RecordingStopped += (s, e) =>
                {
                    Ok = false;
                    Status = e.Exception != null ? "Se cortó: " + e.Exception.Message : "Parado";
                    try { cap.Dispose(); } catch { }
                    if (_cap == cap) _cap = null;
                };
                cap.StartRecording();
                _cap = cap;
                Ok = true;
                Status = _loopback ? "Capturando todo lo que suena aquí" : "Escuchando";
            }
            catch (Exception ex)
            {
                Ok = false;
                Status = "Error: " + ex.Message;
                _cap = null;
            }
        }

        public override void Dispose()
        {
            _disposed = true;
            var c = _cap; _cap = null;
            if (c != null) { try { c.StopRecording(); c.Dispose(); } catch { } }
        }
    }

    /// <summary>El sonido de una aplicación concreta (por nombre de ejecutable, se reengancha sola si la reabres).</summary>
    public sealed class AppSource : AudioSource
    {
        private readonly string _exe;
        private readonly Dictionary<int, ProcessCapture> _caps = new Dictionary<int, ProcessCapture>();
        private bool _disposed;

        public AppSource(string exeName) { _exe = exeName; }

        public override void Reconcile()
        {
            if (_disposed) return;
            if (!ProcessTools.ProcessLoopbackSupported)
            {
                Ok = false; Status = "Necesita Windows 10 (2004) o Windows 11"; return;
            }
            var roots = ProcessTools.RootProcessesOf(_exe);
            // Quitar capturas de procesos que ya no existen o que fallaron
            foreach (var pid in _caps.Keys.ToList())
            {
                var c = _caps[pid];
                if (!roots.Contains(pid) || (!c.Running && c.Error != null))
                {
                    c.Dispose();
                    _caps.Remove(pid);
                }
            }
            foreach (var pid in roots.Take(6))
            {
                if (_caps.ContainsKey(pid)) continue;
                var c = new ProcessCapture(pid, Deliver);
                _caps[pid] = c;
                c.Start();
            }
            if (roots.Count == 0) { Ok = false; Status = "Cerrada. Se conecta sola al abrirla"; }
            else
            {
                var err = _caps.Values.Select(c => c.Error).FirstOrDefault(e => e != null);
                Ok = err == null;
                Status = err != null ? "Error: " + err : "Capturando";
            }
        }

        public override void Dispose()
        {
            _disposed = true;
            foreach (var c in _caps.Values) c.Dispose();
            _caps.Clear();
        }
    }

    /// <summary>Un destino: el micro virtual (CABLE Input) o unos cascos/altavoces.</summary>
    public sealed class AudioSink : ISampleProvider, IDisposable
    {
        public WaveFormat WaveFormat => Fmt.Internal;
        public volatile float Gain = 1f;
        public volatile bool Muted;
        public string Status { get; private set; } = "";
        public bool Ok { get; private set; }
        private float _peak;
        private RingBuffer[] _ins = new RingBuffer[0];
        private readonly object _lk = new object();
        private readonly string _deviceId;
        private WasapiOut _out;
        private bool _disposed;

        public AudioSink(string deviceId) { _deviceId = deviceId; }

        public void AddInput(RingBuffer rb) { lock (_lk) _ins = _ins.Concat(new[] { rb }).ToArray(); }
        public void RemoveInput(RingBuffer rb) { lock (_lk) _ins = _ins.Where(x => x != rb).ToArray(); }
        public float TakePeak() { float p = _peak; _peak = 0; return p; }

        public int Read(float[] buffer, int offset, int count)
        {
            // OJO: no usar Array.Clear. NAudio nos pasa un byte[] disfrazado de float[] (WaveBuffer),
            // y Array.Clear solo borraría count BYTES: el resto acumulaba audio viejo → ruido a tope.
            for (int i = offset; i < offset + count; i++) buffer[i] = 0f;
            foreach (var rb in _ins) rb.ReadAdd(buffer, offset, count);
            float g = Muted ? 0f : Gain;
            float peak = 0;
            for (int i = offset; i < offset + count; i++)
            {
                float v = buffer[i] * g;
                if (float.IsNaN(v) || float.IsInfinity(v)) v = 0f;
                // Limitador suave: por encima de 0,9 comprime en vez de distorsionar a lo bruto
                float a = v < 0 ? -v : v;
                if (a > 0.9f)
                {
                    float over = a - 0.9f;
                    a = 0.9f + 0.1f * (over / (over + 0.1f));
                    v = v < 0 ? -a : a;
                }
                buffer[i] = v;
                if (a > peak) peak = a;
            }
            if (peak > _peak) _peak = peak;
            return count;
        }

        public void Reconcile()
        {
            if (_disposed || _out != null) return;
            try
            {
                var dev = Devices.Get(_deviceId);
                if (dev == null) { Ok = false; Status = "Desconectado. Esperando a que vuelva…"; return; }
                var mix = dev.AudioClient.MixFormat;
                ISampleProvider p = this;
                if (mix.SampleRate != Fmt.Rate) p = new WdlResamplingSampleProvider(p, mix.SampleRate);
                if (mix.Channels != 2) p = new StereoToMulti(p, mix.Channels);
                var o = new WasapiOut(dev, AudioClientShareMode.Shared, true, 30);
                o.Init(new SampleToWaveProvider(p));
                o.PlaybackStopped += (s, e) =>
                {
                    Ok = false;
                    Status = e.Exception != null ? "Se cortó: " + e.Exception.Message : "Parado";
                    try { o.Dispose(); } catch { }
                    if (_out == o) _out = null;
                };
                o.Play();
                _out = o;
                Ok = true;
                Status = "Sonando";
            }
            catch (Exception ex)
            {
                Ok = false;
                Status = "Error: " + ex.Message;
                _out = null;
            }
        }

        public void Dispose()
        {
            _disposed = true;
            var o = _out; _out = null;
            if (o != null) { try { o.Stop(); o.Dispose(); } catch { } }
        }
    }

    /// <summary>Adapta estéreo a 1 o más de 2 canales.</summary>
    internal sealed class StereoToMulti : ISampleProvider
    {
        private readonly ISampleProvider _src;
        private float[] _tmp = new float[0];
        public WaveFormat WaveFormat { get; }
        public StereoToMulti(ISampleProvider src, int channels)
        {
            _src = src;
            WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(src.WaveFormat.SampleRate, channels);
        }
        public int Read(float[] buffer, int offset, int count)
        {
            int ch = WaveFormat.Channels;
            int frames = count / ch;
            if (_tmp.Length < frames * 2) _tmp = new float[frames * 2];
            int got = _src.Read(_tmp, 0, frames * 2) / 2;
            for (int f = 0; f < got; f++)
            {
                float l = _tmp[f * 2], r = _tmp[f * 2 + 1];
                int b = offset + f * ch;
                if (ch == 1) { buffer[b] = (l + r) * 0.5f; continue; }
                buffer[b] = l; buffer[b + 1] = r;
                for (int c = 2; c < ch; c++) buffer[b + c] = 0;
            }
            return got * ch;
        }
    }
}
