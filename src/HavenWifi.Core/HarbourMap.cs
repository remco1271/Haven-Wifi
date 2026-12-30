using System.Text.Json;

namespace HavenWifi.Core;

public sealed record MapShape(string Kind, bool Closed, string? Name, Pt[] Points);

/// <summary>The offline map: OpenStreetMap shapes plus the survey area drawn by the harbour.</summary>
public sealed class HarbourMap
{
    private sealed record RawShape(string K, bool C, string? N, double[] P);
    private sealed record Raw(string Attribution, double[] Bounds, double[][] SurveyArea, RawShape[] Shapes);

    public required string Attribution { get; init; }
    public required LocalProjection Projection { get; init; }
    public required IReadOnlyList<Pt> SurveyArea { get; init; }
    public required IReadOnlyList<MapShape> Shapes { get; init; }
    public required Pt Min { get; init; }
    public required Pt Max { get; init; }

    public static HarbourMap Load(Stream s)
    {
        var raw = JsonSerializer.Deserialize<Raw>(s, SurveyStore.Json) ?? throw new InvalidDataException("Map file is empty");
        var proj = new LocalProjection((raw.Bounds[0] + raw.Bounds[2]) / 2, (raw.Bounds[1] + raw.Bounds[3]) / 2);
        return new HarbourMap
        {
            Attribution = raw.Attribution,
            Projection = proj,
            SurveyArea = [.. raw.SurveyArea.Select(p => proj.ToLocal(p[0], p[1]))],
            Shapes = [.. raw.Shapes.Select(r => new MapShape(r.K, r.C, r.N,
                [.. Enumerable.Range(0, r.P.Length / 2).Select(i => proj.ToLocal(r.P[2 * i], r.P[2 * i + 1]))]))],
            Min = proj.ToLocal(raw.Bounds[0], raw.Bounds[1]),
            Max = proj.ToLocal(raw.Bounds[2], raw.Bounds[3])
        };
    }
}
