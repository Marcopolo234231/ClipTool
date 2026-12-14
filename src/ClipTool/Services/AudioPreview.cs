using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace ClipTool.Services;

/// <summary>
/// Spielt im Editor alle Tonspuren gleichzeitig ab, jede mit eigener Lautstärke.
/// Lautstärke kann über 100 % gehen (2.0 = doppelt so laut).
/// </summary>
public sealed class AudioPreview : IDisposable
{
    private readonly List<AudioFileReader> _readers = new();
    private readonly List<VolumeSampleProvider> _volumes = new();
    private readonly WaveOutEvent _output;

    public AudioPreview(IReadOnlyList<string> wavFiles)
    {
        var mixer = new MixingSampleProvider(WaveFormat.CreateIeeeFloatWaveFormat(48000, 2)) { ReadFully = true };
        foreach (var file in wavFiles)
        {
            var reader = new AudioFileReader(file);
            _readers.Add(reader);
            var vol = new VolumeSampleProvider(new EndlessProvider(reader)) { Volume = 1f };
            _volumes.Add(vol);
            mixer.AddMixerInput(vol);
        }
        _output = new WaveOutEvent { DesiredLatency = 120 };
        _output.Init(mixer);
    }

    /// <summary>Ungefähre Verzögerung zwischen "gelesen" und "gehört".</summary>
    public double LatencySeconds => 0.12;

    public void SetVolume(int track, double percent, bool muted)
    {
        if (track < 0 || track >= _volumes.Count) return;
        _volumes[track].Volume = muted ? 0f : (float)Math.Max(0, percent / 100.0);
    }

    public void Play() => _output.Play();
    public void Pause() => _output.Pause();
    public bool IsPlaying => _output.PlaybackState == PlaybackState.Playing;

    public double Position
    {
        get => _readers.Count > 0 ? _readers[0].CurrentTime.TotalSeconds : 0;
        set
        {
            foreach (var r in _readers)
            {
                var t = TimeSpan.FromSeconds(Math.Clamp(value, 0, r.TotalTime.TotalSeconds));
                r.CurrentTime = t;
            }
        }
    }

    public void Dispose()
    {
        try { _output.Stop(); } catch { }
        _output.Dispose();
        foreach (var r in _readers) r.Dispose();
    }

    /// <summary>
    /// Gibt am Ende Stille statt "fertig" zurück. Sonst wirft der Mixer die Spur raus
    /// und nach dem Zurückspulen wäre sie weg.
    /// </summary>
    private sealed class EndlessProvider : ISampleProvider
    {
        private readonly ISampleProvider _src;
        public EndlessProvider(ISampleProvider src) => _src = src;
        public WaveFormat WaveFormat => _src.WaveFormat;

        public int Read(float[] buffer, int offset, int count)
        {
            int n = _src.Read(buffer, offset, count);
            if (n < count) Array.Clear(buffer, offset + n, count - n);
            return count;
        }
    }
}
