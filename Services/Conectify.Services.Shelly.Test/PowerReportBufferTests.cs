using Conectify.Services.Shelly.Services;

namespace Conectify.Services.Shelly.Test;

public class PowerReportBufferTests
{
    private static readonly DateTime T0 = new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

    private static DateTime At(double seconds) => T0.AddSeconds(seconds);

    [Fact]
    public void FirstReading_WithNothingKnown_IsReported()
    {
        var buffer = new PowerReportBuffer();

        Assert.Equal(42f, buffer.Process(42f, At(0)));
    }

    [Fact]
    public void FirstReading_ThatMatchesWhatTheServerHolds_IsNotReportedAgain()
    {
        var buffer = new PowerReportBuffer();
        buffer.SetBaseline(0f);

        Assert.Null(buffer.Process(0f, At(0)));
    }

    [Fact]
    public void FirstReading_BelowOneWatt_AfterTheServerHeldALoad_IsReportedAtOnce()
    {
        var buffer = new PowerReportBuffer();
        buffer.SetBaseline(850f);

        Assert.Equal(0.3f, buffer.Process(0.3f, At(0)));
    }

    [Fact]
    public void DropBelowOneWatt_IsReportedAtOnce()
    {
        var buffer = new PowerReportBuffer();
        buffer.Process(35f, At(0));
        buffer.Process(33f, At(5));

        Assert.Equal(0.4f, buffer.Process(0.4f, At(7)));
    }

    [Fact]
    public void ClearJump_IsReportedAtOnce()
    {
        var buffer = new PowerReportBuffer();
        buffer.Process(30f, At(0));

        Assert.Equal(2000f, buffer.Process(2000f, At(10)));
    }

    [Fact]
    public void ClearDrop_FromALevelHeldForOverAMinute_IsReportedAtOnce()
    {
        var buffer = new PowerReportBuffer();
        buffer.Process(30f, At(0));
        buffer.Process(2000f, At(10));
        buffer.Process(2010f, At(80));

        Assert.Equal(30f, buffer.Process(30f, At(150)));
    }

    [Fact]
    public void WobblingLoad_IsReportedAsOneTimeWeightedAveragePerMinute()
    {
        var buffer = new PowerReportBuffer();
        Assert.Equal(100f, buffer.Process(100f, At(0)));

        // 100 W for 45 s, then 130 W (not a jump) for 15 s: 107.5 W over the minute - not the 115 W of the plain mean.
        Assert.Null(buffer.Process(130f, At(45)));
        Assert.Equal(107.5f, buffer.Process(120f, At(60)));
    }

    [Fact]
    public void MessageWithoutReading_LetsADueAverageOut()
    {
        var buffer = new PowerReportBuffer();
        buffer.Process(100f, At(0));
        buffer.Process(120f, At(10));

        Assert.Null(buffer.Process(null, At(30)));

        // (100 W x 10 s + 120 W x 51 s) / 61 s
        Assert.Equal(116.7f, buffer.Process(null, At(61)));
    }

    [Fact]
    public void ContinuouslyWobblingLoad_SendsAboutOneValuePerMinute()
    {
        var buffer = new PowerReportBuffer();
        var reports = new List<float>();
        var random = new Random(7);

        for (var second = 0; second < 600; second += 2)
        {
            if (buffer.Process(480f + (float)random.NextDouble() * 80f, At(second)) is float value)
            {
                reports.Add(value);
            }
        }

        // The first reading plus one average per minute.
        Assert.InRange(reports.Count, 9, 11);
        Assert.All(reports.Skip(1), value => Assert.InRange(value, 480f, 560f));
    }

    [Fact]
    public void LoadSwingingBetweenTwoLevels_StopsCountingAsJumpingAfterTheFirstSwing()
    {
        var buffer = new PowerReportBuffer();
        var reports = new List<float>();

        // An induction hob on a low setting: 500 W base, the coil pulsing to 2500 W every few seconds.
        for (var second = 0; second < 300; second += 3)
        {
            var reading = second / 3 % 2 == 0 ? 500f : 2500f;
            if (buffer.Process(reading, At(second)) is float value)
            {
                reports.Add(value);
            }
        }

        // 500 (first), 2500 (the first swing), then the minute average - sent once, as it holds at 1500 W.
        Assert.Equal([500f, 2500f, 1500f], reports);
    }

    [Fact]
    public void LoadHoveringAroundOneWatt_DoesNotFlood()
    {
        var buffer = new PowerReportBuffer();
        var reports = 0;

        for (var second = 0; second < 300; second += 2)
        {
            var reading = second / 2 % 2 == 0 ? 0.8f : 1.2f;
            if (buffer.Process(reading, At(second)) is not null)
            {
                reports++;
            }
        }

        // The old buffer sent every other reading (75). At most a switch-off and an average per minute now.
        Assert.InRange(reports, 1, 11);
    }

    [Fact]
    public void SteadyLoad_IsNotReportedAgainEveryMinute()
    {
        var buffer = new PowerReportBuffer();
        Assert.Equal(300f, buffer.Process(300f, At(0)));

        for (var minute = 1; minute <= 10; minute++)
        {
            Assert.Null(buffer.Process(null, At(minute * 60)));
            Assert.Null(buffer.Process(300f, At(minute * 60 + 1)));
        }
    }

    [Fact]
    public void LoadThatStaysOff_NeverAnnouncesBelowOneWattAgain()
    {
        var buffer = new PowerReportBuffer();
        buffer.SetBaseline(0f);

        for (var second = 0; second < 600; second += 5)
        {
            Assert.Null(buffer.Process(second % 10 == 0 ? 0f : 0.4f, At(second)));
        }
    }

    [Fact]
    public void MessageWithoutReading_BeforeAnyReading_KeepsWaitingForTheBaseline()
    {
        var buffer = new PowerReportBuffer();

        Assert.Null(buffer.Process(null, At(0)));
        Assert.True(buffer.NeedsBaseline);
    }
}
