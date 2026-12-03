using System;
using System.IO;
using System.Text;
using FMOD;

namespace AlfaSubMod.Testing
{
    // Attach to the game's own mixer only during the launch regression.
    internal sealed class LaunchAudioCapture : IDisposable
    {
        private static readonly DSP_READCALLBACK ReadCallback = CopyMix;
        private static volatile LaunchAudioCapture _active;
        private DSP _tap;
        private ChannelGroup _master;
        private readonly int _sampleRate;
        private readonly float[] _mono;
        private readonly System.Diagnostics.Stopwatch _elapsed = System.Diagnostics.Stopwatch.StartNew();
        private volatile int _samples;
        private bool _attached;

        private LaunchAudioCapture(int rate)
        {
            _sampleRate = rate;
            _mono = new float[rate * 2];
        }

        internal static LaunchAudioCapture Start() => Start(FMODUnity.RuntimeManager.CoreSystem);

        internal static LaunchAudioCapture Start(FMOD.System system)
        {
            if (_active != null || system.getSoftwareFormat(out int rate, out _, out _) != RESULT.OK || rate <= 0)
                return null;
            var recording = new LaunchAudioCapture(rate);
            var description = new DSP_DESCRIPTION
            {
                pluginsdkversion = 110, version = 1, name = new byte[32],
                numinputbuffers = 1, numoutputbuffers = 1, read = ReadCallback
            };
            Encoding.ASCII.GetBytes("AlfaLaunchCapture").CopyTo(description.name, 0);
            if (system.getMasterChannelGroup(out recording._master) != RESULT.OK ||
                system.createDSP(ref description, out recording._tap) != RESULT.OK) return null;
            if (recording._master.addDSP(CHANNELCONTROL_DSP_INDEX.TAIL, recording._tap) != RESULT.OK)
            {
                recording._tap.release();
                return null;
            }
            _active = recording;
            recording._attached = true;
            return recording;
        }

        private static unsafe RESULT CopyMix(ref DSP_STATE state, IntPtr input, IntPtr output, uint length,
            int channels, ref int outputChannels)
        {
            outputChannels = channels;
            int frames = (int)length;
            float* source = (float*)input, destination = (float*)output;
            if (input != output)
                Buffer.MemoryCopy(source, destination, (long)frames * channels * sizeof(float), (long)frames * channels * sizeof(float));
            var recording = _active;
            if (recording == null || channels < 1) return RESULT.OK;
            int offset = recording._samples;
            int count = Math.Min(frames, recording._mono.Length - offset);
            for (int i = 0; i < count; i++)
            {
                float total = 0f;
                for (int channel = 0; channel < channels; channel++) total += source[i * channels + channel];
                recording._mono[offset + i] = total / channels;
            }
            recording._samples = offset + count;
            return RESULT.OK;
        }

        internal bool Save(string path)
        {
            Dispose();
            int count = _samples;
            if (count < _sampleRate / 2) return false;
            using var stream = new BinaryWriter(File.Create(path));
            stream.Write(Encoding.ASCII.GetBytes("RIFF"));
            stream.Write(36 + count * 2);
            stream.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
            stream.Write(16);
            stream.Write((short)1);
            stream.Write((short)1);
            stream.Write(_sampleRate);
            stream.Write(_sampleRate * 2);
            stream.Write((short)2);
            stream.Write((short)16);
            stream.Write(Encoding.ASCII.GetBytes("data"));
            stream.Write(count * 2);
            float peak = 0;
            for (int i = 0; i < count; i++)
            {
                peak = Math.Max(peak, Math.Abs(_mono[i]));
                stream.Write((short)(Math.Max(-1f, Math.Min(1f, _mono[i])) * short.MaxValue));
            }
            return peak > 0.0001f;
        }

        public void Dispose()
        {
            if (!_attached) return;
            if (_active == this) _active = null;
            _master.removeDSP(_tap);
            _tap.release();
            _attached = false;
        }

        internal static void StopActive() => _active?.Dispose();

        internal static void StopExpired()
        {
            var recording = _active;
            if (recording != null && (recording._samples >= recording._mono.Length || recording._elapsed.ElapsedMilliseconds > 2500))
                recording.Dispose();
        }
    }
}
