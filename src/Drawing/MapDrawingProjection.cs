namespace ImmersiveMapsAPI;

// The paper rotates around its centre. Use the same transform as Contains so
// that one canvas cell represents one block even on a rotated sheet.
internal sealed class MapDrawingProjection
{
    private readonly RecordedPaperMap map;
    private readonly double cos, sin, half;
    internal int Size => map.MapWidth;

    internal MapDrawingProjection(RecordedPaperMap map)
    {
        if (map.MapWidth is < 1 or > MapDrawingFaces.MaximumSide || !float.IsFinite(map.Rotation))
            throw new ArgumentOutOfRangeException(nameof(map));
        this.map = map;
        cos = Math.Cos(map.Rotation); sin = Math.Sin(map.Rotation); half = map.MapWidth / 2.0;
    }

    internal MapDrawingFaces.Point Cell(double x, double z)
    {
        if (!double.IsFinite(x) || !double.IsFinite(z) || !map.Contains(x, z))
            throw new ArgumentOutOfRangeException(nameof(x));
        double dx = x - map.CenterX, dz = z - map.CenterZ;
        return new(Math.Clamp((int)Math.Floor(cos * dx + sin * dz + half), 0, Size - 1),
            Math.Clamp((int)Math.Floor(-sin * dx + cos * dz + half), 0, Size - 1));
    }

    internal MapDrawingPoint World(MapDrawingFaces.Point cell)
    {
        if (cell.X < 0 || cell.X >= Size || cell.Z < 0 || cell.Z >= Size)
            throw new ArgumentOutOfRangeException(nameof(cell));
        double x = cell.X + .5 - half, z = cell.Z + .5 - half;
        return new() { X = map.CenterX + cos * x - sin * z, Z = map.CenterZ + sin * x + cos * z };
    }

    internal List<List<MapDrawingFaces.Point>> Faces(MapDrawingDocument document)
    {
        document.Validate(map);
        var lines = document.Lines.Select(line => (IReadOnlyList<MapDrawingFaces.Point>)line.Points
            .Select(point => Cell(point.X, point.Z)).ToArray());
        return MapDrawingFaces.Extract(Size, Size, lines);
    }

    // A cancelled naming dialog leaves a closed face with no persisted area entry.
    internal List<MapDrawingArea> ListAreas(MapDrawingDocument document, List<List<MapDrawingFaces.Point>> faces)
    {
        var result = document.Areas.ToList();
        var named = document.Areas.Select(a => Cell(a.Seed.X, a.Seed.Z)).ToHashSet();
        foreach (var face in faces)
        {
            if (face.Any(named.Contains)) continue;
            result.Add(new() { Seed = World(MapDrawingFaces.Center(face)), Color = unchecked((int)0xffd8a44a) });
        }
        return result;
    }

    internal MapDrawingDocument WithoutArea(MapDrawingDocument document, List<List<MapDrawingFaces.Point>> faces,
        MapDrawingArea area, out List<List<MapDrawingFaces.Point>> remaining)
    {
        var seed = Cell(area.Seed.X, area.Seed.Z);
        var selected = faces.FirstOrDefault(f => f.Contains(seed)) ?? throw new InvalidDataException("Area has no boundary.");
        // One padded grid distinguishes exterior, selected interior and adjacent interiors.
        int stride = Size + 2;
        var regions = new byte[stride * stride];
        int Offset(MapDrawingFaces.Point p) => (p.Z + 1) * stride + p.X + 1;
        foreach (var face in faces)
            foreach (var p in face) regions[Offset(p)] = face == selected ? (byte)1 : (byte)2;
        bool ExclusiveBoundary(MapDrawingFaces.Point p)
        {
            int offset = Offset(p);
            int near = 0;
            for (int z = -1; z <= 1; z++) for (int x = -1; x <= 1; x++)
                near |= regions[offset + z * stride + x];
            return near == 1;
        }
        var rebuilt = new List<MapDrawingLine>();
        foreach (var line in document.Lines)
        {
            var cells = line.Points.Select(p => Cell(p.X, p.Z)).ToArray();
            var run = new List<MapDrawingFaces.Point>();
            void Flush()
            {
                if (run.Count > 0)
                {
                    var simplified = MapDrawingFaces.Simplify(run);
                    if (simplified.Count == 1) simplified.Add(simplified[0]);
                    rebuilt.Add(new() { Points = simplified.Select(World).ToList() });
                }
                run = [];
            }
            for (int i = 1; i < cells.Length; i++)
            {
                var a = cells[i - 1]; var b = cells[i]; int x = a.X, z = a.Z, dx = Math.Abs(b.X - x), dz = Math.Abs(b.Z - z);
                int sx = x < b.X ? 1 : -1, sz = z < b.Z ? 1 : -1, error = dx - dz;
                while (true)
                {
                    var point = new MapDrawingFaces.Point(x, z);
                    if (ExclusiveBoundary(point)) Flush();
                    else if (run.Count == 0 || run[^1] != point) run.Add(point);
                    if (x == b.X && z == b.Z) break;
                    int twice = 2 * error;
                    if (twice > -dz) { error -= dz; x += sx; }
                    if (twice < dx) { error += dx; z += sz; }
                }
            }
            Flush();
        }
        var result = new MapDrawingDocument
        {
            Lines = rebuilt,
            Areas = document.Areas.Where(a => a != area).ToList(),
            TerritorySelected = document.TerritorySelected && rebuilt.Count > 0
        };
        remaining = Faces(result);
        if (remaining.Count != faces.Count - 1 || remaining.Any(f => f.Any(p => regions[Offset(p)] == 1)))
            throw new InvalidDataException("Area boundary cannot be removed without affecting adjacent areas.");
        ValidateAreas(result, remaining);
        return result;
    }

    // Names must refer to distinct enclosed faces, not arbitrary map positions.
    internal void ValidateAreas(MapDrawingDocument document) => ValidateAreas(document, null);

    private void ValidateAreas(MapDrawingDocument document, List<List<MapDrawingFaces.Point>>? knownFaces)
    {
        document.Validate(map);
        if (document.Areas.Count == 0) return;
        var seeds = document.Areas.Select(a => Cell(a.Seed.X, a.Seed.Z)).ToHashSet();
        if (seeds.Count != document.Areas.Count) throw new InvalidDataException("Duplicate seed.");
        foreach (var face in knownFaces ?? Faces(document))
        {
            int matches = 0;
            foreach (var p in face)
                if (seeds.Remove(p) && ++matches > 1) throw new InvalidDataException("Duplicate area.");
        }
        if (seeds.Count != 0) throw new InvalidDataException("Unbounded area.");
    }
}
