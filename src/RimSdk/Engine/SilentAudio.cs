using System;
using System.IO;
using System.Numerics;
using Waylith.Audio;

namespace RimSdk.Engine
{
    /// <summary>
    /// An audio backend that plays nothing and doesn't decode, so that the game can look its sounds up (and
    /// complain about missing ones) without a sound device.
    /// </summary>
    internal sealed class SilentAudio : AudioBackend
    {
        public override string Name => "RimSdk (silent)";
        public override bool IsInitialized => true;
        public override int SampleRate => 44100;
        public override int OutputChannels => 2;
        public override int DriverChannels => 2;
        public override int DspBufferFrames => 1024;
        public override double DspTime => 0;
        public override int PlayingVoices => 0;

        public override void Initialize(bool noAudio) { }
        public override void Shutdown() { }
        public override void Update() { }
        public override void SetMasterVolume(float volume) { }
        public override void SetOutputPaused(bool paused) { }
        public override void SetListener(Vector3 position, Vector3 forward, Vector3 up) { }

        public override IAudioGroup CreateGroup(string name, IAudioGroup parent) => new Group();
        public override IAudioVoice Play(IAudioSound sound, IAudioGroup group, bool paused, bool autoRelease) => null;

        public override IAudioSound LoadSound(string path, bool streaming) =>
            TryGetSourceLength(path, out _, out _) ? new Sound() : throw new FileNotFoundException("Sound file not found", path);
        public override IAudioSound LoadSoundFromMemory(ReadOnlySpan<byte> data, bool streaming) => new Sound();
        public override IAudioSound LoadSoundFromPcm16(ReadOnlySpan<byte> pcm, int channels, int frequency) => new Sound { Channels = channels, Frequency = frequency };
        public override IAudioSound CreateStreamSound(int channels, int frequency, long lengthFrames, IAudioStreamSource source) =>
            new Sound { Channels = channels, Frequency = frequency, LengthFrames = lengthFrames, IsStream = true };

        private sealed class Group : IAudioGroup
        {
            public float Volume { set { } }
            public bool Muted { set { } }
            public bool Paused { set { } }
            public float Pitch { set { } }
        }

        /// <summary>One second of silence; the real length would need decoding.</summary>
        private sealed class Sound : IAudioSound
        {
            public long LengthFrames { get; init; } = 44100;
            public int Channels { get; init; } = 1;
            public int Frequency { get; init; } = 44100;
            public bool IsStream { get; init; }
            public long ResidentBytes => 0;
            public bool InstancePerVoice => false;

            public bool TryReadPcm(Span<float> samples, long offsetFrames)
            {
                samples.Clear();
                return true;
            }

            public bool TryWritePcm(ReadOnlySpan<float> samples, long offsetFrames) => false;
            public void Release() { }
        }
    }
}
