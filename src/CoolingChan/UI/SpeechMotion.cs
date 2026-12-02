using System.Diagnostics;

namespace CoolingChan.UI;

/// <summary>Small nods timed to the displayed words, with rests at punctuation.</summary>
internal sealed class SpeechMotion
{
    private readonly Stopwatch _clock = new();
    private readonly List<(float Start, float Length)> _beats = new();
    private float _end;

    public void Start(string text)
    {
        _beats.Clear();
        _end = 0;
        foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            float length = Math.Clamp(word.Length * 0.038f, 0.14f, 0.34f);
            _beats.Add((_end, length));
            _end += length + (char.IsPunctuation(word[^1]) ? 0.20f : 0.045f);
        }
        _clock.Restart();
    }

    public bool Active => _clock.Elapsed.TotalSeconds < _end;

    public float Nod()
    {
        float time = (float)_clock.Elapsed.TotalSeconds;
        foreach (var (start, length) in _beats)
        {
            if (time < start) break;
            if (time < start + length)
            {
                float wave = MathF.Sin(MathF.PI * (time - start) / length);
                return wave * wave;
            }
        }
        return 0;
    }
}
