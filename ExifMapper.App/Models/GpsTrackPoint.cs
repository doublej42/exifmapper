namespace ExifMapper.App.Models;

public sealed class GpsTrackPoint
{
    public int Index { get; init; }

    public DateTime TimestampUtc { get; init; }

    public double OffsetSeconds { get; init; }

    public double? Latitude { get; init; }

    public double? Longitude { get; init; }

    public double? Speed { get; init; }
}
