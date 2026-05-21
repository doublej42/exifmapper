using System.Globalization;
using System.Text.RegularExpressions;
using ExifMapper.App.Models;

namespace ExifMapper.App.Services;

public static partial class GpsParser
{
    [GeneratedRegex("^\\[QuickTime\\]\\s+GPSDateTime\\s+:\\s+(?<value>.+)$", RegexOptions.Compiled)]
    private static partial Regex DateRegex();

    [GeneratedRegex("^\\[QuickTime\\]\\s+GPSLatitude\\s+:\\s+(?<value>.+)$", RegexOptions.Compiled)]
    private static partial Regex LatitudeRegex();

    [GeneratedRegex("^\\[QuickTime\\]\\s+GPSLongitude\\s+:\\s+(?<value>.+)$", RegexOptions.Compiled)]
    private static partial Regex LongitudeRegex();

    [GeneratedRegex("^\\[QuickTime\\]\\s+GPSSpeed\\s+:\\s+(?<value>.+)$", RegexOptions.Compiled)]
    private static partial Regex SpeedRegex();

    [GeneratedRegex("^(?<deg>-?\\d+(?:\\.\\d+)?)\\s+deg\\s+(?<min>\\d+(?:\\.\\d+)?)'\\s+(?<sec>\\d+(?:\\.\\d+)?)\"\\s+(?<hem>[NSEW])$", RegexOptions.Compiled | RegexOptions.IgnoreCase)]
    private static partial Regex DmsRegex();

    public static List<GpsTrackPoint> Parse(string exiftoolOutput)
    {
        if (string.IsNullOrWhiteSpace(exiftoolOutput))
        {
            return new List<GpsTrackPoint>();
        }

        var rawRecords = new List<RawRecord>();
        RawRecord? current = null;

        foreach (var line in exiftoolOutput.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmed = line.Trim();

            var dateMatch = DateRegex().Match(trimmed);
            if (dateMatch.Success)
            {
                if (current is not null)
                {
                    rawRecords.Add(current);
                }

                if (TryParseGpsDateTime(dateMatch.Groups["value"].Value, out var timestamp))
                {
                    current = new RawRecord { TimestampUtc = timestamp };
                }
                else
                {
                    current = null;
                }

                continue;
            }

            if (current is null)
            {
                continue;
            }

            var latMatch = LatitudeRegex().Match(trimmed);
            if (latMatch.Success)
            {
                current.Latitude = ParseDmsToDecimal(latMatch.Groups["value"].Value);
                continue;
            }

            var lonMatch = LongitudeRegex().Match(trimmed);
            if (lonMatch.Success)
            {
                current.Longitude = ParseDmsToDecimal(lonMatch.Groups["value"].Value);
                continue;
            }

            var speedMatch = SpeedRegex().Match(trimmed);
            if (speedMatch.Success)
            {
                current.Speed = ParseDoubleInvariant(speedMatch.Groups["value"].Value);
            }
        }

        if (current is not null)
        {
            rawRecords.Add(current);
        }

        if (rawRecords.Count == 0)
        {
            return new List<GpsTrackPoint>();
        }

        var first = rawRecords[0].TimestampUtc;
        var points = new List<GpsTrackPoint>(rawRecords.Count);
        for (var i = 0; i < rawRecords.Count; i++)
        {
            var record = rawRecords[i];
            points.Add(new GpsTrackPoint
            {
                Index = i,
                TimestampUtc = record.TimestampUtc,
                OffsetSeconds = (record.TimestampUtc - first).TotalSeconds,
                Latitude = record.Latitude,
                Longitude = record.Longitude,
                Speed = record.Speed,
            });
        }

        return points;
    }

    private static bool TryParseGpsDateTime(string text, out DateTime timestampUtc)
    {
        var formats = new[]
        {
            "yyyy:MM:dd HH:mm:ss'Z'",
            "yyyy:MM:dd HH:mm:ss",
        };

        if (DateTime.TryParseExact(
            text,
            formats,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out var parsed))
        {
            timestampUtc = DateTime.SpecifyKind(parsed, DateTimeKind.Utc);
            return true;
        }

        if (DateTime.TryParse(
            text,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out parsed))
        {
            timestampUtc = DateTime.SpecifyKind(parsed, DateTimeKind.Utc);
            return true;
        }

        timestampUtc = default;
        return false;
    }

    private static double? ParseDmsToDecimal(string text)
    {
        var match = DmsRegex().Match(text.Trim());
        if (!match.Success)
        {
            return ParseDoubleInvariant(text);
        }

        var degrees = ParseDoubleInvariant(match.Groups["deg"].Value);
        var minutes = ParseDoubleInvariant(match.Groups["min"].Value);
        var seconds = ParseDoubleInvariant(match.Groups["sec"].Value);
        if (degrees is null || minutes is null || seconds is null)
        {
            return null;
        }

        var decimalDegrees = Math.Abs(degrees.Value) + (minutes.Value / 60d) + (seconds.Value / 3600d);
        var hemisphere = match.Groups["hem"].Value.Trim().ToUpperInvariant();
        if (hemisphere is "S" or "W")
        {
            decimalDegrees *= -1;
        }

        if (degrees.Value < 0)
        {
            decimalDegrees *= -1;
        }

        return decimalDegrees;
    }

    private static double? ParseDoubleInvariant(string text)
    {
        if (double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
        {
            return value;
        }

        return null;
    }

    private sealed class RawRecord
    {
        public DateTime TimestampUtc { get; init; }

        public double? Latitude { get; set; }

        public double? Longitude { get; set; }

        public double? Speed { get; set; }
    }
}
