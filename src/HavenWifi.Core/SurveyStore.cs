using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace HavenWifi.Core;

/// <summary>A survey on disk: survey.json (stations, settings) and measurements.jsonl (one line per
/// measurement, only ever appended, so a flat battery costs at most the last line).</summary>
public sealed class SurveyStore
{
    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };
    private static readonly JsonSerializerOptions Indented = new(Json) { WriteIndented = true };

    private sealed record Line(string? Delete, Measurement? M);

    private readonly object _lock = new();
    private readonly List<Measurement> _measurements = [];
    public string Folder { get; }
    public SurveyInfo Info { get; }
    /// <summary>Lines that could not be read when the survey was opened.</summary>
    public int DamagedLines { get; private set; }
    private string InfoPath => Path.Combine(Folder, "survey.json");
    private string DataPath => Path.Combine(Folder, "measurements.jsonl");

    private SurveyStore(string folder, SurveyInfo info) { Folder = folder; Info = info; }

    public static SurveyStore Create(string folder, SurveyInfo info)
    {
        if (File.Exists(Path.Combine(folder, "survey.json"))) throw new IOException("A survey already exists in " + folder);
        Directory.CreateDirectory(folder);
        var s = new SurveyStore(folder, info);
        s.SaveInfo();
        return s;
    }

    public static SurveyStore Open(string folder)
    {
        var info = JsonSerializer.Deserialize<SurveyInfo>(File.ReadAllText(Path.Combine(folder, "survey.json")), Json)
                   ?? throw new InvalidDataException("survey.json is empty");
        var s = new SurveyStore(folder, info);
        if (!File.Exists(s.DataPath)) return s;
        foreach (var line in File.ReadLines(s.DataPath))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            try
            {
                var l = JsonSerializer.Deserialize<Line>(line, Json);
                if (l?.Delete is { } id) s._measurements.RemoveAll(m => m.Id == id);
                else if (l?.M is { } m) s._measurements.Add(m);
                else s.DamagedLines++;
            }
            catch (JsonException) { s.DamagedLines++; }
        }
        return s;
    }

    public IReadOnlyList<Measurement> Measurements { get { lock (_lock) return [.. _measurements]; } }
    public int Count { get { lock (_lock) return _measurements.Count; } }

    public void Add(Measurement m) => AddRange([m]);

    public void AddRange(IReadOnlyCollection<Measurement> list)
    {
        lock (_lock) { Append([.. list.Select(m => new Line(null, m))]); _measurements.AddRange(list); }
    }

    public void Delete(string id)
    {
        lock (_lock) { Append([new Line(id, null)]); _measurements.RemoveAll(m => m.Id == id); }
    }

    public void SaveInfo()
    {
        lock (_lock)
        {
            var tmp = InfoPath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(Info, Indented));
            File.Move(tmp, InfoPath, true);
        }
    }

    private void Append(Line[] lines)
    {
        using var f = new FileStream(DataPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
        // A line cut off by a power loss must not swallow the next one.
        var needsBreak = false;
        if (f.Length > 0) { f.Seek(-1, SeekOrigin.End); needsBreak = f.ReadByte() != '\n'; }
        f.Seek(0, SeekOrigin.End);
        f.Write(Encoding.UTF8.GetBytes((needsBreak ? "\n" : "") + string.Concat(lines.Select(l => JsonSerializer.Serialize(l, Json) + "\n"))));
        f.Flush(true); // past the disk cache, so a flat battery cannot lose it
    }

    public static string ToIndentedJson<T>(T value) => JsonSerializer.Serialize(value, Indented);
}
