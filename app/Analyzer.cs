using NAudio.Dsp;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;

namespace BeatBridge;

sealed class Analyzer
{
    const int N = 2048;
    public const int Bands = 48;
    readonly float[] ring = new float[N * 2];
    readonly Complex[] work = new Complex[N];
    readonly float[] samples = new float[N * 2];
    int cursor;
    float left, right;
    public void Push(byte[] bytes)
    {
        var data = MemoryMarshal.Cast<byte, float>(bytes.AsSpan());
        lock (ring)
        {
            for (int i = 0; i < data.Length; i += 2)
            {
                float a = data[i], b = data[i + 1];
                ring[cursor++] = a; ring[cursor++] = b;
                cursor %= ring.Length;
                left = Math.Max(left, Math.Abs(a)); right = Math.Max(right, Math.Abs(b));
            }
            Last = Environment.TickCount64;
        }
    }
    public long Last { get; private set; }
    public (float L, float R) Snapshot(double[] bands)
    {
        float l, r;
        lock (ring)
        {
            Array.Copy(ring, cursor, samples, 0, ring.Length - cursor);
            Array.Copy(ring, 0, samples, ring.Length - cursor, cursor);
            l = left; r = right; left = right = 0;
        }
        Array.Clear(bands);
        for (int c = 0; c < 2; c++)
        {
            for (int i = 0; i < N; i++)
            {
                work[i].X = samples[i * 2 + c] * (float)FastFourierTransform.HannWindow(i, N);
                work[i].Y = 0;
            }
            FastFourierTransform.FFT(true, 11, work);
            for (int k = 1; k < N / 2; k++)
            {
                int band = (int)(Math.Log(k * 48000d / N / 24) / Math.Log(20000d / 24) * Bands);
                if (band < 0 || band >= Bands) continue;
                var v = work[k];
                double db = 10 * Math.Log10(1e-12 + 16 * (v.X * v.X + v.Y * v.Y));
                bands[band] = Math.Max(bands[band], Math.Clamp(1 + db / 72, 0, 1));
            }
        }
        return (l, r);
    }
}

public sealed class SpectrumView : FrameworkElement
{
    readonly double[] values = new double[Analyzer.Bands], next = new double[Analyzer.Bands];
    static readonly Brush background = new SolidColorBrush(Color.FromRgb(19, 20, 32));
    static readonly Brush gradient = new LinearGradientBrush(Colors.MediumPurple, Colors.Aquamarine, 0);
    internal void Update(Analyzer? analyzer)
    {
        if (analyzer == null) Array.Clear(next);
        else
        {
            var levels = analyzer.Snapshot(next);
            L = levels.L; R = levels.R;
        }
        if (analyzer == null) L = R = 0;
        for (int i = 0; i < values.Length; i++) values[i] = Math.Max(values[i] * .76, next[i]);
        InvalidateVisual();
    }
    internal float L, R;
    protected override void OnRender(DrawingContext dc)
    {
        double step = ActualWidth / values.Length;
        dc.DrawRoundedRectangle(background, null, new Rect(RenderSize), 5, 5);
        for (int i = 0; i < values.Length; i++)
        {
            double h = Math.Max(2, values[i] * (ActualHeight - 6));
            dc.DrawRoundedRectangle(gradient, null, new Rect(i * step + 2, Math.Max(0, ActualHeight - h - 2), Math.Max(0, step - 4), h), 2, 2);
        }
    }
}
