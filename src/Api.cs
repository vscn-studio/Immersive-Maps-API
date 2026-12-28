using Vintagestory.API.Datastructures;
using ImmersiveMaps.Items;
using ImmersiveMaps.Waypoints;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace ImmersiveMapsAPI;

public sealed record MapPin(string Name, int X, int Z, string Icon = "circle", int Color = 0,
    bool Pinned = false, string Notes = "", string Id = "", double Scale = 1);
public readonly record struct MapPoint(double X, double Z);
public sealed record MapArea(string Name, string Notes, int Color, MapPoint Seed);
public sealed record MapSketch(IReadOnlyList<IReadOnlyList<MapPoint>> Lines, IReadOnlyList<MapArea> Areas);
public sealed record MapSnapshot(string Code, string Revision, string Name, bool Locked, bool Temporal,
    int CenterX, int CenterZ, int Dimension, float Rotation, int Width, IReadOnlyList<MapPin> Pins, MapSketch? Sketch)
{
    public bool Contains(double x, double z) => Sheets.Contains(CenterX, CenterZ, Rotation, Width, x, z);
    public MapPoint ToPaper(double x, double z)
    {
        var dx = x - CenterX;
        var dz = z - CenterZ;
        return new(.5 + (Math.Cos(Rotation) * dx + Math.Sin(Rotation) * dz) / Width,
                   .5 + (-Math.Sin(Rotation) * dx + Math.Cos(Rotation) * dz) / Width);
    }
}

public readonly record struct TerritoryColumn(int X, int Z, int AreaIndex);

// Keep the v1 signature loadable for already compiled providers.
[System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
public readonly record struct PollutionReading(double Water, double Air);

public sealed record AtlasPage(int Slot, MapSnapshot Map);

public enum EditStatus { Saved, Invalid, Denied, Stale, Busy, Limit, MissingTool, Locked, Unchanged }
public enum EditKind { Add, Edit, Notes, Pin, Remove, Rename, Scale, Sketch, Recenter, Copy, Paste, Lock, Unlock, Rotate, Prospect }
public sealed record MapEdit(EditKind Kind, MapPin? Pin = null, string? Name = null, MapSketch? Sketch = null,
    bool ApplyTerritory = false, float Rotation = 0);
public sealed record MapChange(string PlayerUid, EditKind Kind, string Revision, string? MarkerId);

/// <summary>Call on the server game thread. Re-read the held map after each successful change.</summary>
public interface IServerMaps
{
    MapRules Rules { get; }
    MapSnapshot? ReadHeld(IServerPlayer player);
    EditStatus Apply(IServerPlayer player, string expectedRevision, MapEdit edit);
    event Action<MapChange> Changed;
    /// <summary>Retired v1 entry point. The callback is neither stored nor invoked.</summary>
    [Obsolete("The built-in pollution layer was removed. This registration has no effect.")]
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    IDisposable RegisterPollutionProvider(System.Func<IServerPlayer, int, int, int, PollutionReading?> provider);
    /// <summary>Push authorized cells to one player's held paper. Pass an empty list to revoke a layer.</summary>
    bool SendOverlay(IServerPlayer player, string id, IReadOnlyList<OverlayCell> cells);
    /// <summary>One optional owner. Must check membership, claims and bounds, and persist atomically before returning true.</summary>
    IDisposable RegisterTerritoryHandler(System.Func<IServerPlayer, MapSnapshot, bool> handler);
}

public interface IClientMaps
{
    MapRules Rules { get; }
    MapPreferences Preferences { get; }
    void OpenSettings();
    bool OpenWaypoints();
    bool OpenDrawing();
    bool OpenAtlas();
    /// <summary>Replace a transient, local-only layer. An empty list removes it. Coordinates are absolute blocks.</summary>
    bool SetOverlay(string id, IReadOnlyList<OverlayCell> cells);
}

public static class Sheets
{
    /// <summary>Already mapped physical sheets in the hotbar. Never loads terrain or opens a storage container.</summary>
    public static IReadOnlyList<AtlasPage> AtlasPages(IPlayer player)
    {
        List<AtlasPage> pages = [];
        if (player.InventoryManager?.GetHotbarInventory() is not { } bar) return pages;
        for (int i = 0; i < Math.Min(bar.Count, 10); i++)
        {
            var item = bar[i]?.Itemstack;
            if (RecordedPaperMap.IsPaperMap(item) && Read(item) is { } map) pages.Add(new(i, map));
        }
        return pages;
    }

    /// <summary>World-space centres of cells enclosed by the sketch, including the adjacent drawn boundary.
    /// Compute once on submission, never on a render or movement tick. This does not grant build rights.</summary>
    public static IReadOnlyList<MapPoint> EnclosedCells(MapSnapshot view) =>
        ProjectTerritory(view).Select(p => new MapPoint(p.X + .5, p.Z + .5)).ToArray();

    /// <summary>Block columns with their zero-based sketch area index, or -1 for a boundary or unnamed face.</summary>
    public static IReadOnlyList<TerritoryColumn> ProjectTerritory(MapSnapshot view)
    {
        if (view.Sketch == null) return [];
        var paper = new RecordedPaperMap { CenterX = view.CenterX, CenterZ = view.CenterZ, Dimension = view.Dimension,
            MapWidth = view.Width, Rotation = view.Rotation };
        var projection = new MapDrawingProjection(paper);
        var doc = MapDrawingDocument.From(view.Sketch);
        doc.Validate(paper);
        var lines = doc.Lines.Select(l => (IReadOnlyList<MapDrawingFaces.Point>)l.Points.Select(p => projection.Cell(p.X, p.Z)).ToArray()).ToArray();
        var faces = MapDrawingFaces.Extract(view.Width, view.Width, lines);
        var cells = MapDrawingFaces.EnclosedWithBoundary(view.Width, view.Width, lines, faces);
        var seeds = new Dictionary<MapDrawingFaces.Point, int>();
        for (int i = 0; i < doc.Areas.Count; i++)
        {
            var seed = doc.Areas[i].Seed;
            if (!seeds.TryAdd(projection.Cell(seed.X, seed.Z), i)) throw new InvalidDataException("Duplicate area seed.");
        }
        int[] indices = new int[view.Width * view.Width];
        foreach (var face in faces)
        {
            int index = -1;
            foreach (var p in face)
                if (seeds.Remove(p, out int id))
                {
                    if (index >= 0) throw new InvalidDataException("Duplicate area.");
                    index = id;
                }
            if (index >= 0) foreach (var p in face) indices[p.Z * view.Width + p.X] = index + 1;
        }
        if (seeds.Count != 0) throw new InvalidDataException("Unbounded area.");
        List<TerritoryColumn> result = new(cells.Count);
        for (long z = paper.Top; z < paper.Top + paper.Size; z++)
            for (long x = paper.Left; x < paper.Left + paper.Size; x++)
            {
                if (!paper.Contains(x + .5, z + .5)) continue;
                var p = projection.Cell(x + .5, z + .5);
                if (cells.Contains(p)) result.Add(new(checked((int)x), checked((int)z), indices[p.Z * view.Width + p.X] - 1));
            }
        return result;
    }

    /// <summary>Native map palette, including ore colors, as a detached array.</summary>
    public static int[] Palette(IWorldAccessor world) => WaypointPalette.Colors(world).ToArray();

    /// <summary>Ordinary, uninitialized Immersive Maps paper. Its item ID never changes when drawn.</summary>
    public static bool IsBlank(ItemStack? stack) => stack is { Item: ItemMap { IsTemporal: false }, StackSize: 1 }
        && !stack.Attributes.HasAttribute("mapPositionX") && RecordedPaperMap.IsPaperMap(stack)
        && !IsStitched(stack) && !MapDrawingDocument.Has(stack.Attributes);

    /// <summary>Use only with EditKind.Recenter for the first stroke.</summary>
    public static string? BlankRevision(ItemStack? stack) => IsBlank(stack) ? Revision(stack!) : null;

    internal const string TerrainVersion = "immersivemapsapi-terrain-version";
    internal const int ByteLimit = 30000;
    internal static bool IsStitched(ItemStack stack) => stack.Attributes.GetTreeAttribute("vscncsAtlas")?.GetInt("version") == 1;
    internal static bool Ready(ItemStack? stack) => stack is { Item: ItemMap, StackSize: 1 } && !IsStitched(stack)
        && MapAttributes.IsInitialized(stack.Attributes) && stack.Attributes.HasAttribute("mapPositionZ")
        && float.IsFinite(stack.Attributes.GetFloat("mapRotation"));

    internal static bool Contains(int cx, int cz, float angle, int width, double x, double z)
    {
        double dx = x - cx, dz = z - cz, c = Math.Cos(angle), s = Math.Sin(angle);
        return Math.Abs(c * dx + s * dz) < width / 2d && Math.Abs(-s * dx + c * dz) < width / 2d;
    }

    /// <summary>Returns a detached view. No stacks, inventories, attribute trees or native markers are shared.</summary>
    public static MapSnapshot? Read(ItemStack? sheet)
    {
        if (sheet?.Item is not ItemMap item || !Ready(sheet)) return null;
        try
        {
            var a = sheet.Attributes;
            var markers = ReadMarkers(sheet);
            var scales = MapMarkerScales.Read(sheet);
            var pins = markers.Values.Select(p => new MapPin(p.Name, p.X, p.Z, p.Icon, p.Color, p.Pinned, p.Notes,
                p.Id, scales.GetValueOrDefault(p.Id, 1))).ToArray();
            var sketch = RecordedPaperMap.Describe(sheet) is { } paper && MapDrawingDocument.Has(a)
                ? MapDrawingDocument.Read(sheet, paper).Snapshot() : null;
            return new(item.Code.ToString(), Revision(sheet), MapAttributes.GetName(a) ?? "", MapAttributes.IsLocked(a),
                item.IsTemporal, a.GetInt("mapPositionX"), a.GetInt("mapPositionZ"), a.GetBlockPos("mapPosition")?.dimension ?? 0,
                a.GetFloat("mapRotation"), 96 * (item.MapSize - 2), pins, sketch);
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException) { return null; }
    }

    internal static Dictionary<string, Waypoint> ReadMarkers(ItemStack stack)
    {
        var bytes = stack.Attributes.GetBytes(MapWaypoints.AttributeKey);
        if (bytes?.Length > short.MaxValue) throw new InvalidDataException();
        var markers = MapWaypoints.Deserialize(bytes);
        if (markers.Count > 512 || bytes is { Length: > 0 } && markers.Count == 0
            || markers.Any(p => p.Value == null || p.Value.Id != p.Key || p.Key.Length is 0 or > 64))
            throw new InvalidDataException("Invalid waypoint data");
        return markers;
    }

    internal static string Revision(ItemStack stack)
    {
        // Include the item type so matching attributes on different paper sizes never match.
        using var bytes = new MemoryStream();
        using (var writer = new BinaryWriter(bytes, System.Text.Encoding.UTF8, true)) { writer.Write(stack.Id); stack.Attributes.ToBytes(writer); }
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes.ToArray()));
    }
}
