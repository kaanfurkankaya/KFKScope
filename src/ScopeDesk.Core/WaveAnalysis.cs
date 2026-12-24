namespace ScopeDesk.Core;

public sealed record WaveStatistics(double? PeakToPeak, double? Rms, double? Frequency, double? DutyCycle);
public sealed record WaveDifference(double Peak, double Rms, int Count);

public static class WaveAnalysis
{
    public static WaveStatistics Measure(Waveform wave, double from, double to)
    {
        var (start, end) = Range(wave.X, from, to);
        if (start >= end) return new(null, null, null, null);
        double min = wave.Y[start], max = min;
        double energy = 0;
        for (int i = start; i < end; i++)
        {
            double value = wave.Y[i];
            min = Math.Min(min, value);
            max = Math.Max(max, value);
            if (i == start || wave.Format == "ENV") continue;
            double previous = wave.Y[i - 1];
            // Integrate the square of a linear segment, including nonuniform sample intervals.
            energy += (wave.X[i] - wave.X[i - 1]) * (previous * previous + previous * value + value * value) / 3;
        }
        double elapsed = wave.X[end - 1] - wave.X[start];
        double? rms = elapsed > 0 && wave.Format == "Y" ? Math.Sqrt(energy / elapsed) : null;
        if (wave.Format != "Y" || wave.XUnit != "s" || max <= min || end - start < 5)
            return new(max - min, rms, null, null);
        var edges = Edges(wave, start, end, min, max);
        var rising = edges.Where(edge => edge.Rising).Select(edge => edge.Time).ToArray();
        if (rising.Length < 2) return new(max - min, rms, null, null);
        double cyclesTime = rising[^1] - rising[0];
        double highTime = 0;
        var falling = edges.Where(edge => !edge.Rising && edge.Time > rising[0] && edge.Time < rising[^1]).ToArray();
        if (falling.Length == rising.Length - 1)
            for (int i = 0; i < falling.Length; i++) highTime += falling[i].Time - rising[i];
        return new(max - min, rms, cyclesTime > 0 ? (rising.Length - 1) / cyclesTime : null,
            cyclesTime > 0 && highTime > 0 && highTime < cyclesTime ? highTime / cyclesTime * 100 : null);
    }

    public static double? Delay(Waveform first, Waveform second, double from, double to)
    {
        if (first.XUnit != "s" || second.XUnit != "s" || first.Format != "Y" || second.Format != "Y") return null;
        double start = Math.Max(from, Math.Max(first.X[0], second.X[0]));
        double end = Math.Min(to, Math.Min(first.X[^1], second.X[^1]));
        double? a = FirstRise(first, start, end);
        double? b = FirstRise(second, start, end);
        return b - a;
    }

    private static double? FirstRise(Waveform wave, double from, double to)
    {
        var (start, end) = Range(wave.X, from, to);
        if (end - start < 3) return null;
        var values = wave.Y.AsSpan(start, end - start);
        double min = values[0], max = values[0];
        foreach (double value in values) { min = Math.Min(min, value); max = Math.Max(max, value); }
        if (max <= min) return null;
        foreach (var edge in Edges(wave, start, end, min, max))
            if (edge.Rising) return edge.Time;
        return null;
    }

    private static List<(double Time, bool Rising)> Edges(Waveform wave, int start, int end, double min, double max)
    {
        double middle = min + (max - min) * .5;
        double hysteresis = (max - min) * .1;
        List<(double, bool)> edges = [];
        bool? high = wave.Y[start] >= middle + hysteresis ? true : wave.Y[start] <= middle - hysteresis ? false : null;
        double? crossing = null;
        for (int i = start + 1; i < end; i++)
        {
            double previous = wave.Y[i - 1], value = wave.Y[i];
            if ((high == false && previous < middle && value >= middle) ||
                (high == true && previous > middle && value <= middle))
                crossing = wave.X[i - 1] + (wave.X[i] - wave.X[i - 1]) * (middle - previous) / (value - previous);
            bool? next = value >= middle + hysteresis ? true : value <= middle - hysteresis ? false : null;
            if (next is not bool state) continue;
            if (high != state && crossing is double time) edges.Add((time, state));
            high = state;
            crossing = null;
        }
        return edges;
    }

    public static WaveDifference? Compare(Waveform wave, Waveform reference, double offset, double from, double to)
    {
        if (wave.XUnit != "s" || reference.XUnit != "s" || wave.YUnit == "?" ||
            wave.YUnit != reference.YUnit || wave.Format != "Y" || reference.Format != "Y" || reference.X.Length < 2)
            return null;
        var (start, end) = Range(wave.X, from, to);
        double squareSum = 0, peak = 0;
        int left = 0, count = 0;
        for (int i = start; i < end; i++)
        {
            double time = wave.X[i] - offset;
            if (time < reference.X[0] || time > reference.X[^1]) continue;
            while (left + 1 < reference.X.Length - 1 && reference.X[left + 1] < time) left++;
            double span = reference.X[left + 1] - reference.X[left];
            if (span <= 0) return null;
            double fraction = (time - reference.X[left]) / span;
            double value = reference.Y[left] + (reference.Y[left + 1] - reference.Y[left]) * fraction;
            double error = Math.Abs(wave.Y[i] - value);
            peak = Math.Max(peak, error);
            squareSum += error * error;
            count++;
        }
        return count >= 2 ? new(peak, Math.Sqrt(squareSum / count), count) : null;
    }

    public static (int Start, int End) Range(double[] time, double from, double to) =>
        (Bound(time, from, false), Bound(time, to, true));

    private static int Bound(double[] time, double point, bool after)
    {
        int low = 0, high = time.Length;
        while (low < high)
        {
            int middle = low + (high - low) / 2;
            if (time[middle] < point || (after && time[middle] == point)) low = middle + 1;
            else high = middle;
        }
        return low;
    }
}
