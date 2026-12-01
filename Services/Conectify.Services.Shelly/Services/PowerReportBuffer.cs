namespace Conectify.Services.Shelly.Services;

/// <summary>
/// Decides which readings of one power sensor go to the server. A meter notifies on nearly every change, so a load
/// that keeps wobbling produces a reading every second or two. What goes out instead:
/// <list type="bullet">
/// <item>at once - a drop below <see cref="IdleThreshold"/> (the load was switched off), and a clear jump: a reading
/// that leaves everything the load did during the last minute by at least <see cref="JumpMinimum"/> watts and at least
/// <see cref="JumpRatio"/> of that level,</item>
/// <item>otherwise the average of the last minute - time weighted, a reading counts for as long as it held - and only
/// when it differs from what was reported last.</item>
/// </list>
/// A load swinging between two levels stops counting as jumping after its first swing, because from then on both
/// levels are part of its last minute.
/// </summary>
public sealed class PowerReportBuffer
{
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    /// <summary>Below this the load counts as switched off (W).</summary>
    public const float IdleThreshold = 1f;

    /// <summary>A jump has to be at least this big (W)...</summary>
    public const float JumpMinimum = 10f;

    /// <summary>...and at least this share of the level it leaves.</summary>
    public const float JumpRatio = 0.5f;

    /// <summary>Averages are rounded to this, and one that rounds to the last reported value is not sent again.</summary>
    private const int AverageDecimals = 1;

    private readonly object gate = new();

    /// <summary>Readings of the last <see cref="Window"/> - the range a new reading has to leave to count as a jump.</summary>
    private readonly Queue<(DateTime At, float Value)> recent = new();

    private bool baselineKnown;
    private float? lastReported;

    private float? current;
    private DateTime currentSince;
    private DateTime windowStart;

    /// <summary>Watt-seconds since <see cref="windowStart"/>, counted up to <see cref="currentSince"/>.</summary>
    private double energy;

    /// <summary>True until the first reading - the moment to tell the buffer what the server already holds.</summary>
    public bool NeedsBaseline
    {
        get
        {
            lock (gate)
            {
                return !baselineKnown && current is null;
            }
        }
    }

    /// <summary>
    /// The value the server holds from before this service started (null when it holds none). With it the first
    /// reading after a restart is judged like any other - a meter that has been idle all along does not announce
    /// "switched off" again.
    /// </summary>
    public void SetBaseline(float? value)
    {
        lock (gate)
        {
            if (baselineKnown)
            {
                return;
            }

            baselineKnown = true;
            lastReported ??= value;
        }
    }

    /// <summary>
    /// Takes a reading - or, with null, only the passing of time (any message of the meter that carries no reading) -
    /// and returns the value to report now, or null when there is nothing to report.
    /// </summary>
    public float? Process(float? reading, DateTime now)
    {
        lock (gate)
        {
            if (current is not float previous)
            {
                return reading is float first ? Start(first, now) : null;
            }

            if (now > currentSince)
            {
                energy += previous * (now - currentSince).TotalSeconds;
                currentSince = now;
            }

            if (reading is not float value)
            {
                return WindowElapsed(now) ? ReportAverage(now) : null;
            }

            Prune(now);
            var (low, high) = Range(previous);
            recent.Enqueue((now, value));
            current = value;

            if (IsSwitchOff(value) || IsJump(value, low, high))
            {
                RestartWindow(now);
                return Report(value);
            }

            return WindowElapsed(now) ? ReportAverage(now) : null;
        }
    }

    private float? Start(float value, DateTime now)
    {
        baselineKnown = true;
        current = value;
        currentSince = now;
        recent.Enqueue((now, value));
        RestartWindow(now);

        // Nothing known about this sensor - whatever it reads is news.
        if (lastReported is not float known)
        {
            return Report(value);
        }

        return IsSwitchOff(value) || IsJump(value, known, known) ? Report(value) : null;
    }

    private bool IsSwitchOff(float value) => value < IdleThreshold && lastReported >= IdleThreshold;

    private static bool IsJump(float value, float low, float high) =>
        value > high + Math.Max(JumpMinimum, JumpRatio * high) ||
        value < low - Math.Max(JumpMinimum, JumpRatio * low);

    private (float Low, float High) Range(float currentLevel)
    {
        var low = currentLevel;
        var high = currentLevel;
        foreach (var (_, value) in recent)
        {
            low = Math.Min(low, value);
            high = Math.Max(high, value);
        }

        return (low, high);
    }

    private void Prune(DateTime now)
    {
        while (recent.Count > 0 && now - recent.Peek().At > Window)
        {
            recent.Dequeue();
        }
    }

    private bool WindowElapsed(DateTime now) => now - windowStart >= Window;

    private float? ReportAverage(DateTime now)
    {
        var seconds = (now - windowStart).TotalSeconds;
        var average = MathF.Round((float)(energy / seconds), AverageDecimals);
        RestartWindow(now);

        // A load that holds still has nothing new to say, and one that stays off would otherwise
        // announce "below 1 W" every minute - and set off every rule waiting for that.
        if (lastReported is float last && (average == MathF.Round(last, AverageDecimals) || (average < IdleThreshold && last < IdleThreshold)))
        {
            return null;
        }

        return Report(average);
    }

    private void RestartWindow(DateTime now)
    {
        windowStart = now;
        energy = 0;
    }

    private float Report(float value)
    {
        lastReported = value;
        return value;
    }
}
