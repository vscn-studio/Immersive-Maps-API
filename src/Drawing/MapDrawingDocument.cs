using System.Text;
using System.IO.Compression;
using Newtonsoft.Json;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;

namespace ImmersiveMapsAPI;

// A document belongs to one physical sheet. Keep it below the engine's
// signed-Int16 byte-array limit and validate it before writing item attributes.
internal sealed class MapDrawingDocument
{
    private const string Attribute = "immersivemapsapi-drawing";
    private const string OldAttribute = "vsscsMapDrawing";

    internal static bool Has(ITreeAttribute data) => data.HasAttribute(Attribute) || data.HasAttribute(OldAttribute);
    internal static byte[]? Bytes(ITreeAttribute data)
        => data.GetBytes(data.HasAttribute(Attribute) ? Attribute : OldAttribute);

    internal static void Write(ITreeAttribute data, byte[]? bytes)
    {
        if (bytes is { Length: > 0 }) data.SetBytes(Attribute, bytes);
        else data.RemoveAttribute(Attribute);
        data.RemoveAttribute(OldAttribute);
    }

    internal const int MaxBytes = 30000;
    internal const int MaxLines = 128;
    internal const int MaxPoints = 4000;
    internal const int MaxAreas = 128;
    public int Version { get; set; } = 1;
    public bool TerritorySelected { get; set; }
    public List<MapDrawingLine> Lines { get; set; } = [];
    public List<MapDrawingArea> Areas { get; set; } = [];

    internal MapSketch Snapshot() => new(
        Lines.Select(l => (IReadOnlyList<MapPoint>)l.Points.Select(p => new MapPoint(p.X, p.Z)).ToArray()).ToArray(),
        Areas.Select(a => new MapArea(a.Name, a.Notes, a.Color, new(a.Seed.X, a.Seed.Z))).ToArray());

    internal static MapDrawingDocument From(MapSketch sketch)
    {
        if (sketch.Lines.Count > MaxLines || sketch.Areas.Count > MaxAreas || sketch.Lines.Sum(l => (long)l.Count) > MaxPoints)
            throw new InvalidDataException();
        return new()
        {
            Lines = sketch.Lines.Select(l => new MapDrawingLine { Points = l.Select(p => new MapDrawingPoint { X = p.X, Z = p.Z }).ToList() }).ToList(),
            Areas = sketch.Areas.Select(a => new MapDrawingArea { Name = a.Name, Notes = a.Notes, Color = a.Color,
                Seed = new() { X = a.Seed.X, Z = a.Seed.Z } }).ToList()
        };
    }

    internal void Validate(RecordedPaperMap map)
    {
        if (Version != 1 || Lines == null || Areas == null || Lines.Count > MaxLines || Areas.Count > MaxAreas)
            throw new InvalidDataException("Invalid map drawing document.");
        int points = 0;
        double length = 0;
        foreach (var line in Lines)
        {
            if (line?.Points == null || line.Points.Count < 2 || (points += line.Points.Count) > MaxPoints)
                throw new InvalidDataException("Invalid map drawing line.");
            foreach (var point in line.Points) ValidatePoint(map, point);
            for (int i = 1; i < line.Points.Count; i++)
            {
                var a = line.Points[i - 1]; var b = line.Points[i];
                length += Math.Abs(a.X - b.X) + Math.Abs(a.Z - b.Z);
                if (length > 16000) throw new InvalidDataException("Drawing path exceeds the raster budget.");
            }
        }
        foreach (var area in Areas)
        {
            if (area == null || string.IsNullOrWhiteSpace(area.Name) || area.Name.Length > 64
                || area.Name.Any(c => char.IsControl(c) || c is '<' or '>') || area.Seed == null || area.Notes == null || area.Notes.Length > 500
                || area.Notes.Any(c => c is '<' or '>' || char.IsControl(c) && c is not ('\n' or '\r' or '\t')))
                throw new InvalidDataException("Invalid map drawing area.");
            ValidatePoint(map, area.Seed);
        }
    }

    private static void ValidatePoint(RecordedPaperMap map, MapDrawingPoint? point)
    {
        if (point == null || !double.IsFinite(point.X) || !double.IsFinite(point.Z) || !map.Contains(point.X, point.Z))
            throw new InvalidDataException("Map drawing point is outside the sheet.");
    }

    internal byte[] Encode(RecordedPaperMap map)
    {
        Validate(map);
        using var output = new MemoryStream();
        using (var zip = new DeflateStream(output, CompressionLevel.Fastest, true))
        {
            byte[] json = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(this));
            zip.Write(json);
        }
        byte[] bytes = output.ToArray();
        if (bytes.Length > MaxBytes) throw new InvalidDataException("Map drawing document is too large.");
        return bytes;
    }

    internal static MapDrawingDocument Read(ItemStack stack, RecordedPaperMap map)
    {
        byte[]? bytes = Bytes(stack.Attributes);
        if (bytes == null || bytes.Length == 0) return new();
        return Decode(bytes, map);
    }

    internal static MapDrawingDocument Decode(byte[] bytes, RecordedPaperMap map)
    {
        if (bytes.Length > MaxBytes) throw new InvalidDataException("Map drawing document is too large.");
        try
        {
            if (bytes.Length == 0) throw new InvalidDataException("Empty map drawing.");
            // Accept the early uncompressed format, but bound decompression before JSON parsing.
            if (bytes[0] != (byte)'{')
            {
                using var zip = new DeflateStream(new MemoryStream(bytes), CompressionMode.Decompress);
                using var decoded = new MemoryStream();
                var buffer = new byte[4096];
                int read;
                while ((read = zip.Read(buffer)) > 0)
                {
                    if (decoded.Length + read > 600000) throw new InvalidDataException("Drawing expands beyond its limit.");
                    decoded.Write(buffer, 0, read);
                }
                bytes = decoded.ToArray();
            }
            var doc = JsonConvert.DeserializeObject<MapDrawingDocument>(Encoding.UTF8.GetString(bytes), new JsonSerializerSettings { MaxDepth = 16, TypeNameHandling = TypeNameHandling.None, MetadataPropertyHandling = MetadataPropertyHandling.Ignore })
                ?? throw new InvalidDataException("Missing map drawing document.");
            doc.Validate(map);
            return doc;
        }
        catch (JsonException e) { throw new InvalidDataException("Invalid map drawing document.", e); }
    }
}

internal sealed class MapDrawingLine
{
    public List<MapDrawingPoint> Points { get; set; } = [];
}

internal sealed class MapDrawingPoint
{
    [JsonProperty("x")] public double X { get; set; }
    [JsonProperty("z")] public double Z { get; set; }
}

internal sealed class MapDrawingArea
{
    public string Notes { get; set; } = "";
    public string Name { get; set; } = "";
    public int Color { get; set; }
    public MapDrawingPoint Seed { get; set; } = new();
}
