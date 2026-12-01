using System;
using System.Runtime.InteropServices;
using System.Threading;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Xuntanza.Audio
{
    // ---- Interop para capturar el audio de UN proceso (Windows 10 2004+ / Windows 11) ----

    [ComImport, Guid("41D949AB-9862-444A-80F6-C261334DA5EB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IActivateAudioInterfaceCompletionHandler
    {
        void ActivateCompleted(IActivateAudioInterfaceAsyncOperation op);
    }

    [ComImport, Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IActivateAudioInterfaceAsyncOperation
    {
        void GetActivateResult(out int hr, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
    }

    [ComImport, Guid("94ea2b94-e9cc-49e0-c0ff-ee64ca8f5b90"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAgileObject { }

    internal sealed class ActivationHandler : IActivateAudioInterfaceCompletionHandler, IAgileObject
    {
        public readonly ManualResetEventSlim Done = new ManualResetEventSlim(false);
        public int Hr = -1;
        public object Result;
        public void ActivateCompleted(IActivateAudioInterfaceAsyncOperation op)
        {
            try { op.GetActivateResult(out Hr, out Result); }
            catch (Exception ex) { Hr = ex.HResult; }
            Done.Set();
        }
    }

    internal static class Native
    {
        [DllImport("Mmdevapi.dll", ExactSpelling = true, PreserveSig = false)]
        public static extern void ActivateAudioInterfaceAsync(
            [MarshalAs(UnmanagedType.LPWStr)] string deviceInterfacePath,
            [MarshalAs(UnmanagedType.LPStruct)] Guid riid,
            IntPtr activationParams,
            IActivateAudioInterfaceCompletionHandler completionHandler,
            out IActivateAudioInterfaceAsyncOperation activationOperation);
    }

    /// <summary>Captura el audio de un proceso (y sus hijos) en un hilo propio.</summary>
    public sealed class ProcessCapture : IDisposable
    {
        private static readonly Guid IID_IAudioClient = new Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2");

        public int ProcessId { get; }
        public string Error { get; private set; }
        public bool Running { get; private set; }
        private readonly Action<byte[], int, WaveFormat> _onData;
        private Thread _thread;
        private volatile bool _stop;

        public ProcessCapture(int pid, Action<byte[], int, WaveFormat> onData)
        {
            ProcessId = pid;
            _onData = onData;
        }

        public void Start()
        {
            _stop = false;
            _thread = new Thread(Run) { IsBackground = true, Name = "Xuntanza proc " + ProcessId, Priority = ThreadPriority.AboveNormal };
            _thread.SetApartmentState(ApartmentState.MTA);
            _thread.Start();
        }

        private AudioClient Activate()
        {
            IntPtr pParams = Marshal.AllocHGlobal(12);
            IntPtr pVariant = Marshal.AllocHGlobal(24);
            try
            {
                // AUDIOCLIENT_ACTIVATION_PARAMS { PROCESS_LOOPBACK=1, pid, INCLUDE_TARGET_PROCESS_TREE=0 }
                Marshal.WriteInt32(pParams, 0, 1);
                Marshal.WriteInt32(pParams, 4, ProcessId);
                Marshal.WriteInt32(pParams, 8, 0);
                // PROPVARIANT { vt = VT_BLOB, blob { cbSize = 12, pBlobData } }
                for (int i = 0; i < 24; i += 4) Marshal.WriteInt32(pVariant, i, 0);
                Marshal.WriteInt16(pVariant, 0, 65);
                Marshal.WriteInt32(pVariant, 8, 12);
                Marshal.WriteIntPtr(pVariant, 16, pParams);

                var handler = new ActivationHandler();
                Native.ActivateAudioInterfaceAsync("VAD\\Process_Loopback", IID_IAudioClient, pVariant, handler, out var op);
                if (!handler.Done.Wait(5000)) throw new TimeoutException("Windows no respondió al activar la captura");
                GC.KeepAlive(op);
                if (handler.Hr != 0 || handler.Result == null)
                    throw new COMException("No se pudo activar la captura del proceso", handler.Hr);
                return new AudioClient((NAudio.CoreAudioApi.Interfaces.IAudioClient)handler.Result);
            }
            finally
            {
                Marshal.FreeHGlobal(pVariant);
                Marshal.FreeHGlobal(pParams);
            }
        }

        private void Run()
        {
            AudioClient client = null;
            try
            {
                WaveFormat format = null;
                foreach (var rate in new[] { 48000, 44100 })
                {
                    try
                    {
                        client?.Dispose();
                        client = Activate();
                        var f = new WaveFormat(rate, 16, 2);
                        client.Initialize(AudioClientShareMode.Shared, AudioClientStreamFlags.Loopback, 2_000_000, 0, f, Guid.Empty);
                        format = f;
                        break;
                    }
                    catch when (rate != 44100) { }
                }
                var cc = client.AudioCaptureClient;
                client.Start();
                Running = true;
                Error = null;
                byte[] buf = new byte[48000 * 4];
                int blockAlign = format.BlockAlign;
                while (!_stop)
                {
                    Thread.Sleep(8);
                    int packet = cc.GetNextPacketSize();
                    while (packet > 0 && !_stop)
                    {
                        IntPtr p = cc.GetBuffer(out int frames, out AudioClientBufferFlags flags);
                        int bytes = frames * blockAlign;
                        if (buf.Length < bytes) buf = new byte[bytes];
                        if ((flags & AudioClientBufferFlags.Silent) != 0) Array.Clear(buf, 0, bytes);
                        else Marshal.Copy(p, buf, 0, bytes);
                        cc.ReleaseBuffer(frames);
                        if (bytes > 0) _onData(buf, bytes, format);
                        packet = cc.GetNextPacketSize();
                    }
                }
                client.Stop();
            }
            catch (Exception ex)
            {
                Error = ex.Message;
            }
            finally
            {
                Running = false;
                try { client?.Dispose(); } catch { }
            }
        }

        public void Dispose()
        {
            _stop = true;
            _thread?.Join(500);
        }
    }
}
