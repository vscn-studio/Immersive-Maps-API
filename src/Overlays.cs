using ProtoBuf;
using Vintagestory.API.Server;

namespace ImmersiveMapsAPI;

/// <summary>World-aligned rectangle in absolute blocks. Color is 0xAARRGGBB.</summary>
[ProtoContract(SkipConstructor = true)]
public readonly record struct OverlayCell(
    [property: ProtoMember(1)] int Dimension, [property: ProtoMember(2)] int X,
    [property: ProtoMember(3)] int Z, [property: ProtoMember(4)] int Width,
    [property: ProtoMember(5)] int Height, [property: ProtoMember(6)] int Argb)
{
    internal bool Intersects(RecordedPaperMap map) => Dimension == map.Dimension
        && X < map.Left + map.Size && Z < map.Top + map.Size
        && (long)X + Width > map.Left && (long)Z + Height > map.Top;

    internal bool Valid => Width is >= 1 and <= 512 && Height is >= 1 and <= 512
        && (long)X + Width <= int.MaxValue && (long)Z + Height <= int.MaxValue;
}

// This packet is only registered for receipt on clients. No player can query a column or upload a layer.
[ProtoContract]
internal sealed class OverlayPacket
{
    internal const int LayerLimit = 8;
    [ProtoMember(1)] public string Id { get; set; } = "";
    [ProtoMember(2)] public OverlayCell[] Cells { get; set; } = [];

    internal static int Lifetime(MapRules rules) => Math.Max(15000, 3 * rules.OverlayIntervalMs);
    internal static bool Valid(string id, IReadOnlyList<OverlayCell>? cells, MapRules rules)
        => id is { Length: > 0 and <= 64 } && id.All(c => char.IsAsciiLetterOrDigit(c) || c is ':' or '-' or '_' or '.')
        && id != "immersivemapsapi:pollution" // Discard the retired layer even from an older peer.
        && cells != null && cells.Count <= rules.MaxOverlayCells
        && (cells.Count == 0 || rules.AllowOverlays && cells.All(c => c.Valid));
}

internal sealed partial class MapServer
{
    public bool SendOverlay(IServerPlayer player, string id, IReadOnlyList<OverlayCell> cells)
    {
        if (!Active(player) || !sessions.TryGetValue(player.PlayerUID, out var user)
            || !OverlayPacket.Valid(id, cells, Policy)) return false;
        long now = Now;
        var updates = user.OverlayUpdates;
        if (cells.Count == 0)
        {
            if (!updates.TryGetValue(id, out var last) || last.Removed) return true;
            // Keep a tombstone so repeated remove/add calls cannot evade the per-layer interval.
            updates[id] = (now, true);
        }
        else
        {
            if (updates.TryGetValue(id, out var last) && now - last.Time < Policy.OverlayIntervalMs)
                return false;
            var stack = player.InventoryManager.ActiveHotbarSlot?.Itemstack;
            if (!Sheets.Ready(stack) || RecordedPaperMap.Describe(stack) is not { } paper
                || paper.Dimension != player.Entity.Pos.Dimension) return false;
            var world = api.World.BlockAccessor;
            foreach (var c in cells)
                if (!c.Intersects(paper) || c.X < 0 || c.Z < 0 || c.X + c.Width > world.MapSizeX
                    || c.Z + c.Height > world.MapSizeZ) return false;
            if (!updates.ContainsKey(id) && updates.Count >= OverlayPacket.LayerLimit)
            {
                foreach (var (key, time) in updates)
                    if (now - time.Time >= OverlayPacket.Lifetime(Policy)) updates.Remove(key);
                if (updates.Count >= OverlayPacket.LayerLimit) return false;
            }
            updates[id] = (now, false);
        }
        channel.SendPacket(new OverlayPacket { Id = id, Cells = cells.ToArray() }, player);
        return true;
    }
}

internal sealed partial class MapClient
{
    private readonly int mainThread = Environment.CurrentManagedThreadId;
    internal readonly Dictionary<(bool Remote, string Id), OverlayCell[]> Layers = new();
    private readonly Dictionary<string, long> expires = new();
    private long expiryTick;
    internal bool OverlaysVisible => Policy.AllowOverlays && Settings.ShowOverlays && Layers.Count > 0;
    internal int LayerVersion { get; private set; }

    public bool SetOverlay(string id, IReadOnlyList<OverlayCell> cells) => Replace(false, id, cells);

    private bool Replace(bool remote, string id, IReadOnlyList<OverlayCell> cells)
    {
        if (disposed || Environment.CurrentManagedThreadId != mainThread || !OverlayPacket.Valid(id, cells, Policy))
            return false;
        var key = (remote, id);
        if (cells.Count == 0)
        {
            if (Layers.Remove(key)) LayerVersion++;
            return true;
        }
        if (Layers.TryGetValue(key, out var current))
        {
            if (current.SequenceEqual(cells)) return true;
        }
        else if (Layers.Count >= OverlayPacket.LayerLimit) return false;
        Layers[key] = cells.ToArray();
        LayerVersion++;
        return true;
    }

    internal void ReceiveOverlay(OverlayPacket packet)
    {
        if (!Replace(true, packet.Id, packet.Cells)) return;
        if (packet.Cells.Length == 0) expires.Remove(packet.Id);
        else
        {
            expires[packet.Id] = Api.World.ElapsedMilliseconds + OverlayPacket.Lifetime(Policy);
            if (expiryTick == 0) expiryTick = Api.Event.RegisterGameTickListener(_ => ExpireLayers(), 1000);
        }
    }

    internal void ExpireLayers()
    {
        long now = Api.World.ElapsedMilliseconds;
        foreach (var (id, until) in expires)
        {
            if (now < until) continue;
            Replace(true, id, []);
            expires.Remove(id);
        }
        if (expires.Count == 0 && expiryTick != 0)
        {
            Api.Event.UnregisterGameTickListener(expiryTick);
            expiryTick = 0;
        }
    }

    private void ClearLayers()
    {
        if (expiryTick != 0) Api.Event.UnregisterGameTickListener(expiryTick);
        expiryTick = 0;
        expires.Clear();
        Layers.Clear();
        LayerVersion++;
    }
}
