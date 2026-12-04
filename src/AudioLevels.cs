using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace Lyrio
{
    // The visualizer: listens to what the PC is playing (WASAPI loopback, built into Windows) and turns it into
    // band levels for the overlay's bars. Only the levels are kept; nothing is recorded or saved.
    // It runs while an overlay asks for levels and stops a few seconds after the last request.
    static class AudioLevels
    {
        public const int Bands = 28;
        static readonly float[] levels = new float[Bands];
        static readonly object gate = new object();
        static Thread worker;
        static long lastAsked;
        static int failedAt = int.MinValue / 2;
        static bool failed => Environment.TickCount - failedAt < 30000;   // after a failure, try again in 30 s

        // 0..1 per band, low to high. Starts listening on first use.
        public static string Json()
        {
            Interlocked.Exchange(ref lastAsked, Environment.TickCount);
            lock (gate)
            {
                if (worker == null && !failed)
                {
                    worker = new Thread(Run) { IsBackground = true, Name = "Lyrio audio levels" };
                    worker.Start();
                }
                return failed ? "{\"on\":false}" : "{\"on\":true,\"bands\":[" + string.Join(",", levels.Select(v => v.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture))) + "]}";
            }
        }

        static void Run()
        {
            try { Listen(); }
            catch (Exception) { failedAt = Environment.TickCount; }   // no audio device, or it changed: the bars keep their own animation
            finally { lock (gate) { worker = null; Array.Clear(levels, 0, Bands); } }
        }

        const int Fft = 1024;

        static void Listen()
        {
            var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            Check(enumerator.GetDefaultAudioEndpoint(0 /* render */, 1 /* multimedia */, out IMMDevice device));
            var iid = typeof(IAudioClient).GUID;
            Check(device.Activate(ref iid, 1 /* in-process */, IntPtr.Zero, out object o));
            var client = (IAudioClient)o;
            Check(client.GetMixFormat(out IntPtr format));
            int channels = Marshal.ReadInt16(format, 2), rate = Marshal.ReadInt32(format, 4), bits = Marshal.ReadInt16(format, 14);
            Check(client.Initialize(0 /* shared */, 0x00020000 /* loopback */, 2000000, 0, format, IntPtr.Zero));
            Marshal.FreeCoTaskMem(format);
            var ciid = typeof(IAudioCaptureClient).GUID;
            Check(client.GetService(ref ciid, out object c));
            var capture = (IAudioCaptureClient)c;
            Check(client.Start());

            var ring = new float[Fft];
            var samples = new float[4096];
            var shorts = new short[4096];
            int at = 0;
            var re = new float[Fft];
            var im = new float[Fft];
            var smooth = new float[Bands];
            float ceiling = -120;
            var edges = BandEdges(rate);
            try
            {
                while (Environment.TickCount - Interlocked.Read(ref lastAsked) < 5000)
                {
                    Thread.Sleep(30);
                    // Take everything Windows has for us, mixed down to mono.
                    while (true)
                    {
                        Check(capture.GetNextPacketSize(out uint packet));
                        if (packet == 0) break;
                        Check(capture.GetBuffer(out IntPtr data, out uint frames, out uint flags, out _, out _));
                        bool silent = (flags & 2) != 0;
                        int count = (int)frames * channels;
                        if (samples.Length < count) { samples = new float[count]; shorts = new short[count]; }
                        if (silent) Array.Clear(samples, 0, count);
                        else if (bits == 32) Marshal.Copy(data, samples, 0, count);   // Windows mixes in 32-bit float
                        else { Marshal.Copy(data, shorts, 0, count); for (int i = 0; i < count; i++) samples[i] = shorts[i] / 32768f; }
                        for (int f = 0; f < frames; f++)
                        {
                            float sum = 0;
                            for (int ch = 0; ch < channels; ch++) sum += samples[f * channels + ch];
                            ring[at] = sum / channels;
                            at = (at + 1) % Fft;
                        }
                        Check(capture.ReleaseBuffer(frames));
                    }
                    // Spectrum of the last 1024 samples, grouped into bands spaced like we hear them.
                    for (int i = 0; i < Fft; i++)
                    {
                        float hann = 0.5f - 0.5f * (float)Math.Cos(2 * Math.PI * i / (Fft - 1));
                        re[i] = ring[(at + i) % Fft] * hann;
                        im[i] = 0;
                    }
                    Transform(re, im);
                    // Energy per band, with the treble lifted 3 dB per octave (music has less up there), then
                    // shown against the loudest recent moment, so quiet and loud volume both fill the bars.
                    var db = new float[Bands];
                    float loudest = -120;
                    for (int b = 0; b < Bands; b++)
                    {
                        double power = 0;
                        for (int k = edges[b]; k < edges[b + 1]; k++) power += re[k] * re[k] + im[k] * im[k];
                        double hz = (edges[b] + edges[b + 1]) / 2.0 * rate / Fft;
                        db[b] = (float)(10 * Math.Log10(power + 1e-12) + 3 * Math.Log(hz / 1000, 2));
                        loudest = Math.Max(loudest, db[b]);
                    }
                    ceiling = Math.Max(loudest, ceiling - 0.12f);
                    lock (gate)
                    {
                        for (int b = 0; b < Bands; b++)
                        {
                            float v = ceiling < -70 ? 0 : Math.Max(0, Math.Min(1, (db[b] - (ceiling - 34)) / 34));
                            smooth[b] = v > smooth[b] ? v : smooth[b] * 0.8f + v * 0.2f;   // rise fast, fall slowly
                            levels[b] = smooth[b];
                        }
                    }
                }
            }
            finally
            {
                client.Stop();
                Marshal.ReleaseComObject(capture);
                Marshal.ReleaseComObject(client);
                Marshal.ReleaseComObject(device);
                Marshal.ReleaseComObject(enumerator);
            }
        }

        // FFT bin edges for bands from 50 Hz to 14 kHz on a log scale, at least one bin each.
        static int[] BandEdges(int rate)
        {
            var edges = new int[Bands + 1];
            double lo = 50, hi = Math.Min(14000, rate / 2.0);
            for (int b = 0; b <= Bands; b++)
            {
                double hz = lo * Math.Pow(hi / lo, (double)b / Bands);
                edges[b] = Math.Max(b == 0 ? 1 : edges[b - 1] + 1, (int)Math.Round(hz * Fft / rate));
            }
            return edges;
        }

        // In-place radix-2 FFT.
        static void Transform(float[] re, float[] im)
        {
            int n = re.Length;
            for (int i = 1, j = 0; i < n; i++)
            {
                int bit = n >> 1;
                for (; (j & bit) != 0; bit >>= 1) j ^= bit;
                j ^= bit;
                if (i < j) { (re[i], re[j]) = (re[j], re[i]); (im[i], im[j]) = (im[j], im[i]); }
            }
            for (int len = 2; len <= n; len <<= 1)
            {
                double ang = -2 * Math.PI / len;
                float wr = (float)Math.Cos(ang), wi = (float)Math.Sin(ang);
                for (int i = 0; i < n; i += len)
                {
                    float cr = 1, ci = 0;
                    for (int k = 0; k < len / 2; k++)
                    {
                        int a = i + k, b = a + len / 2;
                        float tr = re[b] * cr - im[b] * ci, ti = re[b] * ci + im[b] * cr;
                        re[b] = re[a] - tr; im[b] = im[a] - ti;
                        re[a] += tr; im[a] += ti;
                        float ncr = cr * wr - ci * wi;
                        ci = cr * wi + ci * wr;
                        cr = ncr;
                    }
                }
            }
        }

        static void Check(int hr) { if (hr < 0) Marshal.ThrowExceptionForHR(hr); }

        // ---- the few Windows audio (Core Audio) interfaces this needs ----
        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumerator { }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDeviceEnumerator
        {
            int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
            int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice endpoint);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDevice
        {
            int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
        }

        [ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioClient
        {
            int Initialize(int shareMode, int streamFlags, long bufferDuration, long periodicity, IntPtr format, IntPtr sessionGuid);
            int GetBufferSize(out uint frames);
            int GetStreamLatency(out long latency);
            int GetCurrentPadding(out uint padding);
            int IsFormatSupported(int shareMode, IntPtr format, out IntPtr closest);
            int GetMixFormat(out IntPtr format);
            int GetDevicePeriod(out long defaultPeriod, out long minimumPeriod);
            int Start();
            int Stop();
            int Reset();
            int SetEventHandle(IntPtr handle);
            int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
        }

        [ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioCaptureClient
        {
            int GetBuffer(out IntPtr data, out uint frames, out uint flags, out ulong devicePosition, out ulong qpcPosition);
            int ReleaseBuffer(uint frames);
            int GetNextPacketSize(out uint frames);
        }
    }
}
