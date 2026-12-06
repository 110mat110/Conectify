namespace Conectify.Services.Weather;

public static class SunCalculator
{
    /// <summary>
    /// Elevation of the sun's centre at the official sunrise and sunset: the upper edge is just on the
    /// horizon (radius 0.27°) and refraction lifts it by another 0.57°.
    /// </summary>
    public const double SunriseElevation = -0.833;

    private static readonly TimeSpan SearchStep = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan SearchLimit = TimeSpan.FromDays(2);

    public static (double Azimuth, double Elevation) GetSunPosition(DateTimeOffset time, double latitude, double longitude)
    {
        // NOAA solar position approximation, accurate to a fraction of a degree
        var d = time.UtcDateTime.ToOADate() + 2415018.5 - 2451545.0;
        var meanAnomaly = DegToRad((357.529 + 0.98560028 * d) % 360);
        var meanLongitude = (280.459 + 0.98564736 * d) % 360;
        var eclipticLongitude = DegToRad((meanLongitude + 1.915 * Math.Sin(meanAnomaly) + 0.020 * Math.Sin(2 * meanAnomaly)) % 360);
        var obliquity = DegToRad(23.439 - 0.00000036 * d);

        var rightAscension = Math.Atan2(Math.Cos(obliquity) * Math.Sin(eclipticLongitude), Math.Cos(eclipticLongitude));
        var declination = Math.Asin(Math.Sin(obliquity) * Math.Sin(eclipticLongitude));

        var siderealTime = ((18.697374558 + 24.06570982441908 * d) % 24) * 15 + longitude;
        var hourAngle = DegToRad(siderealTime) - rightAscension;

        var latRad = DegToRad(latitude);
        var elevation = Math.Asin(Math.Sin(latRad) * Math.Sin(declination) + Math.Cos(latRad) * Math.Cos(declination) * Math.Cos(hourAngle));
        var azimuth = Math.Atan2(Math.Sin(hourAngle), Math.Cos(hourAngle) * Math.Sin(latRad) - Math.Tan(declination) * Math.Cos(latRad));

        return ((RadToDeg(azimuth) + 180 + 360) % 360, RadToDeg(elevation));
    }

    public static bool IsDay(DateTimeOffset time, double latitude, double longitude)
        => GetSunPosition(time, latitude, longitude).Elevation > SunriseElevation;

    /// <summary>
    /// First minute after <paramref name="from"/> at which day turns into night or back. Null when it
    /// does not happen within two days, which is only the case for polar day or polar night.
    /// </summary>
    public static DateTimeOffset? GetNextTransition(DateTimeOffset from, double latitude, double longitude)
    {
        var isDay = IsDay(from, latitude, longitude);
        var start = new DateTimeOffset(from.UtcTicks - from.UtcTicks % SearchStep.Ticks, TimeSpan.Zero);

        for (var time = start + SearchStep; time - from <= SearchLimit; time += SearchStep)
        {
            if (IsDay(time, latitude, longitude) != isDay)
            {
                return time;
            }
        }

        return null;
    }

    private static double DegToRad(double degrees) => degrees * Math.PI / 180;
    private static double RadToDeg(double radians) => radians * 180 / Math.PI;
}
