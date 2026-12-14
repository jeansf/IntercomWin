using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using NAudio.Wave;
using SIPSorcery.Media;
using SIPSorceryMedia.Abstractions;

namespace IntercomWin
{
    /// <summary>
    /// Microfone e alto-falante do Windows para a chamada (NAudio/WinMM), no lugar do SIPSorceryMedia.Windows
    /// (a versão nova só existe para .NET 10). Os porteiros falam G.711: só PCMU e PCMA, 8 kHz mono.
    /// </summary>
    internal static class AudioDevices
    {
        /// <summary>Formatos oferecidos na chamada (ordem = preferência).</summary>
        public static readonly AudioFormat[] Formats =
        {
            new AudioFormat(SDPWellKnownMediaFormatsEnum.PCMU),
            new AudioFormat(SDPWellKnownMediaFormatsEnum.PCMA),
        };

        public static List<string> Microphones()
        {
            var list = new List<string>();
            try { for (int i = 0; i < WaveInEvent.DeviceCount; i++) list.Add(WaveInEvent.GetCapabilities(i).ProductName); }
            catch (Exception ex) { Log.Error(ex); }
            return list;
        }

        public static List<string> Speakers()
        {
            var list = new List<string>();
            try
            {
                int n = waveOutGetNumDevs();
                for (int i = 0; i < n; i++)
                    list.Add(waveOutGetDevCapsW(new IntPtr(i), out var caps, System.Runtime.InteropServices.Marshal.SizeOf<WAVEOUTCAPSW>()) == 0 ? caps.szPname : "Saída " + (i + 1));
            }
            catch (Exception ex) { Log.Error(ex); }
            return list;
        }

        // o WaveOut (com nomes dos dispositivos) do NAudio fica no pacote WinForms; aqui basta o WinMM direto
        [System.Runtime.InteropServices.DllImport("winmm.dll")]
        static extern int waveOutGetNumDevs();

        [System.Runtime.InteropServices.DllImport("winmm.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern int waveOutGetDevCapsW(IntPtr uDeviceID, out WAVEOUTCAPSW caps, int size);

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        struct WAVEOUTCAPSW
        {
            public ushort wMid;
            public ushort wPid;
            public uint vDriverVersion;
            [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 32)]
            public string szPname;
            public uint dwFormats;
            public ushort wChannels;
            public ushort wReserved1;
            public uint dwSupport;
        }

        /// <summary>Número do dispositivo pelo nome salvo; -1 = padrão do Windows (ou o salvo sumiu).</summary>
        public static int MicNumber(string name) => string.IsNullOrEmpty(name) ? -1 : Microphones().IndexOf(name);
        public static int SpeakerNumber(string name) => string.IsNullOrEmpty(name) ? -1 : Speakers().IndexOf(name);
    }

    /// <summary>Microfone → G.711 → RTP. Com <see cref="Muted"/>, manda silêncio (o RTP continua fluindo).</summary>
    internal sealed class MicSource : IAudioSource, IDisposable
    {
        readonly int _device;
        readonly AudioEncoder _encoder = new(AudioDevices.Formats);
        List<AudioFormat> _formats = AudioDevices.Formats.ToList();
        AudioFormat _format = AudioDevices.Formats[0];
        bool _formatSet;
        WaveInEvent? _wave;
        bool _paused, _closed;

        public bool Muted { get; set; }
        /// <summary>Pacotes enviados (diagnóstico / --teste-chamada).</summary>
        public int PacketsSent;

        public MicSource(int device) { _device = device; }

        public event EncodedSampleDelegate? OnAudioSourceEncodedSample;
        public event Action<EncodedAudioFrame>? OnAudioSourceEncodedFrameReady;
        public event RawAudioSampleDelegate? OnAudioSourceRawSample { add { } remove { } }
        public event SourceErrorDelegate? OnAudioSourceError;

        public List<AudioFormat> GetAudioSourceFormats() => _formats;
        public void SetAudioSourceFormat(AudioFormat audioFormat) { _format = audioFormat; _formatSet = true; }
        public void RestrictFormats(Func<AudioFormat, bool> filter) => _formats = _formats.Where(filter).ToList();
        public bool HasEncodedAudioSubscribers() => OnAudioSourceEncodedSample != null || OnAudioSourceEncodedFrameReady != null;
        public bool IsAudioSourcePaused() => _paused;
        public void ExternalAudioSourceRawSample(AudioSamplingRatesEnum samplingRate, uint durationMilliseconds, short[] sample) { }

        public Task StartAudio()
        {
            if (_wave != null || _closed) return Task.CompletedTask;
            try
            {
                _wave = new WaveInEvent
                {
                    DeviceNumber = _device,
                    WaveFormat = new WaveFormat(8000, 16, 1),
                    BufferMilliseconds = 20,
                    NumberOfBuffers = 4
                };
                _wave.DataAvailable += OnData;
                _wave.StartRecording();
            }
            catch (Exception ex)
            {
                // sem microfone a chamada continua (só ouvindo); o porteiro recebe silêncio
                Log.Error(ex);
                OnAudioSourceError?.Invoke("Microfone indisponível: " + ex.Message);
                _wave?.Dispose();
                _wave = null;
            }
            return Task.CompletedTask;
        }

        void OnData(object? sender, WaveInEventArgs e)
        {
            if (_paused || _closed || !_formatSet || e.BytesRecorded < 2) return;
            var pcm = new short[e.BytesRecorded / 2];
            if (!Muted) Buffer.BlockCopy(e.Buffer, 0, pcm, 0, pcm.Length * 2);
            byte[] encoded = _encoder.EncodeAudio(pcm, _format);
            Interlocked.Increment(ref PacketsSent);
            // G.711: relógio RTP de 8 kHz = 1 unidade por amostra
            var frameReady = OnAudioSourceEncodedFrameReady;
            if (frameReady != null) frameReady(new EncodedAudioFrame(0, _format, (uint)(pcm.Length / 8), encoded));
            else OnAudioSourceEncodedSample?.Invoke((uint)pcm.Length, encoded);
        }

        public Task PauseAudio() { _paused = true; return Task.CompletedTask; }
        public Task ResumeAudio() { _paused = false; return Task.CompletedTask; }

        public Task CloseAudio()
        {
            _closed = true;
            var w = _wave;
            _wave = null;
            if (w != null)
            {
                try { w.DataAvailable -= OnData; w.StopRecording(); } catch { /* ignore */ }
                try { w.Dispose(); } catch { /* ignore */ }
            }
            return Task.CompletedTask;
        }

        public void Dispose() => CloseAudio();
    }

    /// <summary>RTP → G.711 → alto-falante.</summary>
    internal sealed class SpeakerSink : IAudioSink, IDisposable
    {
        readonly int _device;
        readonly AudioEncoder _encoder = new(AudioDevices.Formats);
        List<AudioFormat> _formats = AudioDevices.Formats.ToList();
        AudioFormat _format = AudioDevices.Formats[0];
        readonly BufferedWaveProvider _buffer;
        WaveOutEvent? _out;
        bool _paused, _closed;

        /// <summary>Pacotes recebidos e tocados (diagnóstico / --teste-chamada).</summary>
        public int PacketsReceived;
        /// <summary>Maior nível (0..32767) ouvido na chamada (o teste confere se chegou som de verdade).</summary>
        public int PeakLevel;

        public SpeakerSink(int device)
        {
            _device = device;
            _buffer = new BufferedWaveProvider(new WaveFormat(8000, 16, 1))
            {
                BufferDuration = TimeSpan.FromSeconds(2),
                DiscardOnBufferOverflow = true
            };
        }

        public event SourceErrorDelegate? OnAudioSinkError;

        public List<AudioFormat> GetAudioSinkFormats() => _formats;
        public void SetAudioSinkFormat(AudioFormat audioFormat) => _format = audioFormat;
        public void RestrictFormats(Func<AudioFormat, bool> filter) => _formats = _formats.Where(filter).ToList();

        public void GotAudioRtp(IPEndPoint remoteEndPoint, uint ssrc, uint seqnum, uint timestamp, int payloadID, bool marker, byte[] payload)
            => Play(payload);

        public void GotEncodedMediaFrame(EncodedAudioFrame frame) => Play(frame.EncodedAudio);

        void Play(byte[]? payload)
        {
            if (_paused || _closed || payload == null || payload.Length == 0) return;
            short[] pcm = _encoder.DecodeAudio(payload, _format);
            Interlocked.Increment(ref PacketsReceived);
            int peak = 0;
            foreach (short s in pcm) { int a = Math.Abs((int)s); if (a > peak) peak = a; }
            if (peak > PeakLevel) PeakLevel = peak;
            var bytes = new byte[pcm.Length * 2];
            Buffer.BlockCopy(pcm, 0, bytes, 0, bytes.Length);
            _buffer.AddSamples(bytes, 0, bytes.Length);
        }

        public Task StartAudioSink()
        {
            if (_out != null || _closed) return Task.CompletedTask;
            try
            {
                _out = new WaveOutEvent { DeviceNumber = _device, DesiredLatency = 120 };
                _out.Init(_buffer);
                _out.Play();
            }
            catch (Exception ex)
            {
                Log.Error(ex);
                OnAudioSinkError?.Invoke("Alto-falante indisponível: " + ex.Message);
                _out?.Dispose();
                _out = null;
            }
            return Task.CompletedTask;
        }

        public Task PauseAudioSink() { _paused = true; return Task.CompletedTask; }
        public Task ResumeAudioSink() { _paused = false; return Task.CompletedTask; }

        public Task CloseAudioSink()
        {
            _closed = true;
            var o = _out;
            _out = null;
            if (o != null)
            {
                try { o.Stop(); } catch { /* ignore */ }
                try { o.Dispose(); } catch { /* ignore */ }
            }
            return Task.CompletedTask;
        }

        public void Dispose() => CloseAudioSink();
    }

    /// <summary>
    /// Toque de campainha ("dim-dom" sintetizado, sem arquivo) em laço até <see cref="Stop"/>.
    /// Também usado para o "bip" curto de porta aberta.
    /// </summary>
    internal sealed class Ringer : IDisposable
    {
        const int Rate = 16000;
        static byte[]? _ring, _beep;
        WaveOutEvent? _out;

        public bool IsRinging => _out != null;

        public void Start(int device, int volume)
        {
            Stop();
            try
            {
                _ring ??= BuildRing();
                var loop = new LoopStream(new RawSourceWaveStream(new MemoryStream(_ring), new WaveFormat(Rate, 16, 1)));
                _out = new WaveOutEvent { DeviceNumber = device, DesiredLatency = 150 };
                _out.Init(loop);
                _out.Volume = Math.Clamp(volume, 0, 100) / 100f;
                _out.Play();
            }
            catch (Exception ex)
            {
                Log.Error(ex);
                Stop();
            }
        }

        public void Stop()
        {
            var o = _out;
            _out = null;
            if (o == null) return;
            try { o.Stop(); } catch { /* ignore */ }
            try { o.Dispose(); } catch { /* ignore */ }
        }

        /// <summary>Bip curto de confirmação (porta aberta), sem laço.</summary>
        public static void Beep(int device, int volume)
        {
            try
            {
                _beep ??= BuildTones(new[] { (1320.0, 0.09), (0.0, 0.04), (1760.0, 0.14) }, 0.012);
                var o = new WaveOutEvent { DeviceNumber = device, DesiredLatency = 120 };
                o.Init(new RawSourceWaveStream(new MemoryStream(_beep), new WaveFormat(Rate, 16, 1)));
                o.Volume = Math.Clamp(volume, 0, 100) / 100f;
                o.PlaybackStopped += (_, _) => o.Dispose();
                o.Play();
            }
            catch (Exception ex) { Log.Error(ex); }
        }

        /// <summary>Dim (Mi5) - dom (Dó5) com decaimento, depois pausa; total 2,6 s.</summary>
        static byte[] BuildRing()
        {
            int total = (int)(Rate * 2.6);
            var pcm = new short[total];
            AddChime(pcm, 0, 659.25, 1.1);
            AddChime(pcm, (int)(Rate * 0.55), 523.25, 1.6);
            var bytes = new byte[pcm.Length * 2];
            Buffer.BlockCopy(pcm, 0, bytes, 0, bytes.Length);
            return bytes;
        }

        static void AddChime(short[] pcm, int start, double freq, double seconds)
        {
            int n = (int)(Rate * seconds);
            for (int i = 0; i < n && start + i < pcm.Length; i++)
            {
                double t = (double)i / Rate;
                double env = Math.Exp(-3.2 * t) * Math.Min(1, t / 0.006); // ataque curto, decaimento de sino
                double v = Math.Sin(2 * Math.PI * freq * t) + 0.35 * Math.Sin(2 * Math.PI * freq * 2 * t) + 0.12 * Math.Sin(2 * Math.PI * freq * 3 * t);
                int mixed = pcm[start + i] + (int)(v * env * 9000);
                pcm[start + i] = (short)Math.Clamp(mixed, short.MinValue, short.MaxValue);
            }
        }

        static byte[] BuildTones((double freq, double seconds)[] parts, double fade)
        {
            var list = new List<short>();
            foreach (var (freq, seconds) in parts)
            {
                int n = (int)(Rate * seconds);
                for (int i = 0; i < n; i++)
                {
                    double t = (double)i / Rate;
                    double env = Math.Min(1, Math.Min(t, seconds - t) / fade);
                    list.Add(freq <= 0 ? (short)0 : (short)(Math.Sin(2 * Math.PI * freq * t) * env * 9000));
                }
            }
            var bytes = new byte[list.Count * 2];
            Buffer.BlockCopy(list.ToArray(), 0, bytes, 0, bytes.Length);
            return bytes;
        }

        public void Dispose() => Stop();

        /// <summary>Repete o áudio sem fim.</summary>
        sealed class LoopStream : WaveStream
        {
            readonly WaveStream _src;
            public LoopStream(WaveStream src) { _src = src; }
            public override WaveFormat WaveFormat => _src.WaveFormat;
            public override long Length => long.MaxValue;
            public override long Position { get => _src.Position; set => _src.Position = value; }

            public override int Read(byte[] buffer, int offset, int count)
            {
                int read = 0;
                while (read < count)
                {
                    int r = _src.Read(buffer, offset + read, count - read);
                    if (r == 0) { _src.Position = 0; continue; }
                    read += r;
                }
                return read;
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing) _src.Dispose();
                base.Dispose(disposing);
            }
        }
    }
}
