namespace HavenWifi.Core;

/// <summary>Position in metres east (X) and north (Y) of the projection origin.</summary>
public readonly record struct Pt(double X, double Y)
{
    public double DistanceTo(Pt o) => Math.Sqrt((X - o.X) * (X - o.X) + (Y - o.Y) * (Y - o.Y));
}

/// <summary>Flat local projection; error is well below a centimetre over the size of a harbour.</summary>
public sealed class LocalProjection
{
    public double Lat0 { get; }
    public double Lon0 { get; }
    private readonly double _mPerLat, _mPerLon;

    public LocalProjection(double lat0, double lon0)
    {
        Lat0 = lat0; Lon0 = lon0;
        var phi = lat0 * Math.PI / 180;
        _mPerLat = 111132.92 - 559.82 * Math.Cos(2 * phi) + 1.175 * Math.Cos(4 * phi);
        _mPerLon = 111412.84 * Math.Cos(phi) - 93.5 * Math.Cos(3 * phi);
    }

    public Pt ToLocal(double lat, double lon) => new((lon - Lon0) * _mPerLon, (lat - Lat0) * _mPerLat);
    public (double Lat, double Lon) ToGeo(Pt p) => (Lat0 + p.Y / _mPerLat, Lon0 + p.X / _mPerLon);
}

public static class Polygon
{
    public static bool Contains(IReadOnlyList<Pt> poly, Pt p)
    {
        var inside = false;
        for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
            if (poly[i].Y > p.Y != poly[j].Y > p.Y &&
                p.X < (poly[j].X - poly[i].X) * (p.Y - poly[i].Y) / (poly[j].Y - poly[i].Y) + poly[i].X)
                inside = !inside;
        return inside;
    }
}
