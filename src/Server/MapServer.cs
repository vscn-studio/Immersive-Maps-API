using ImmersiveMaps.Items;
using ImmersiveMaps.Network;
using ImmersiveMaps.Utils;
using ImmersiveMaps.Waypoints;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.API.Server;

namespace ImmersiveMapsAPI;

internal sealed partial class MapServer(ICoreServerAPI api, MapRules rules) : IServerMaps, IDisposable
{
    internal readonly MapRules Policy = rules.Normalize();
    private long Now => api.World.ElapsedMilliseconds;
    public MapRules Rules => Policy with { TerritoryIntegration = territory != null, ExtraWritingTools = [.. Policy.ExtraWritingTools] };
    public event Action<MapChange>? Changed;
    private readonly int mainThread = Environment.CurrentManagedThreadId;
    private readonly Dictionary<string, Session> sessions = [];
    private IServerNetworkChannel channel = null!;
    private long tick;
    private System.Func<IServerPlayer, MapSnapshot, bool>? territory;
    private long nextSketch;
    private bool disposed;
    private sealed class Session
    {
        internal long NextEdit, NextRotation, NextSketch, NextOptions, NextError, NextRecenter;
        internal bool Admin, AutoUpdate, AutoProspecting, Editing;
        internal Clipboard? Copy;
        internal readonly Dictionary<string, (long Time, bool Removed)> OverlayUpdates = new();
        private int packets;
        private long reset;
        internal bool AcceptPacket(long now)
        {
            if (now >= reset) { packets = 0; reset = now + 1000; }
            if (packets >= 20) return false;
            packets++;
            return true;
        }
    }
    private sealed record Clipboard(ItemStack Sheet, string Revision, long Expires);

    private MapRules ClientRules(IServerPlayer player) => Policy with
    {
        TerritoryIntegration = territory != null,
        IsAdmin = player.HasPrivilege(Privilege.controlserver)
    };
    private sealed class Registration(Action close) : IDisposable
    {
        private Action? release = close;
        public void Dispose() => Interlocked.Exchange(ref release, null)?.Invoke();
    }

    IDisposable IServerMaps.RegisterPollutionProvider(System.Func<IServerPlayer, int, int, int, PollutionReading?> provider)
        => new Registration(static () => { });

    public IDisposable RegisterTerritoryHandler(System.Func<IServerPlayer, MapSnapshot, bool> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        if (territory != null || disposed || Environment.CurrentManagedThreadId != mainThread) throw new InvalidOperationException("Territory handler unavailable.");
        territory = handler;
        return new Registration(() => territory = null);
    }

    internal void Redraw(IServerPlayer player) => Error(player, Submit(player, new(EditKind.Recenter), native: true));

    private bool Active(IServerPlayer p) => !disposed && Environment.CurrentManagedThreadId == mainThread
        && p?.Entity?.Alive == true && p.ConnectionState == EnumClientState.Playing
        && api.World.PlayerByUid(p.PlayerUID) == p && p.WorldData.CurrentGameMode != EnumGameMode.Spectator;

    public MapSnapshot? ReadHeld(IServerPlayer player) => Active(player) ? Sheets.Read(player.InventoryManager.ActiveHotbarSlot?.Itemstack) : null;

    public EditStatus Apply(IServerPlayer player, string expectedRevision, MapEdit edit)
        => expectedRevision is not { Length: 64 } || edit == null ? EditStatus.Invalid
            : Submit(player, edit, expectedRevision);

    internal static bool Take(ref long next, long now, int interval)
    {
        if (now < next) return false;
        next = now + interval;
        return true;
    }

    private EditStatus Submit(IServerPlayer player, MapEdit edit, string? revision = null, int? slotNumber = null,
        byte[]? drawing = null, bool native = false)
    {
        if (!Active(player) || !sessions.TryGetValue(player.PlayerUID, out var user)) return EditStatus.Denied;
        long now = api.World.ElapsedMilliseconds;
        if (user.Editing || !(edit.Kind == EditKind.Rotate ? Take(ref user.NextRotation, now, 100)
            : Take(ref user.NextEdit, now, Policy.EditIntervalMs))) return EditStatus.Busy;
        var manager = player.InventoryManager;
        if (slotNumber != null && slotNumber != manager.ActiveHotbarSlotNumber
            || manager.ActiveHotbarSlot is not { Itemstack: { Item: ItemMap item } stack } slot
            || !Sheets.Ready(stack) && !(edit.Kind == EditKind.Recenter && Sheets.IsBlank(stack)))
            return EditStatus.Stale;
        if (item.IsTemporal && !Policy.AllowTemporalMaps) return EditStatus.Denied;
        if (MapAttributes.IsLocked(stack.Attributes) && edit.Kind != EditKind.Unlock
            && !(edit.Kind == EditKind.Pin && Policy.AllowPinWhenLocked)) return EditStatus.Locked;
        if (edit.Kind == EditKind.Sketch && (!Take(ref user.NextSketch, now, 1500) || !Take(ref nextSketch, now, 100)))
            return EditStatus.Busy;
        user.Editing = true;
        try
        {
            if (revision != null && (revision.Length != 64 || revision != Sheets.Revision(stack))) return EditStatus.Stale;
            return Commit(player, user, slot, stack, item, edit, drawing, native, now);
        }
        catch (Exception e) when (e is InvalidDataException or ArgumentException or OverflowException or IOException or ProtoBuf.ProtoException)
        { return EditStatus.Invalid; }
        finally { user.Editing = false; }
    }

    private EditStatus Commit(IServerPlayer player, Session user, ItemSlot slot, ItemStack sheet, ItemMap item,
        MapEdit edit, byte[]? drawing, bool native, long now)
    {
        var manager = player.InventoryManager;
        var action = edit.Kind;
        var tool = Tools.Resolve(manager.OffhandHotbarSlot, Policy);
        int wear = action switch
        {
            EditKind.Pin or EditKind.Lock or EditKind.Unlock or EditKind.Rotate or EditKind.Copy or EditKind.Remove => 0,
            EditKind.Paste => Policy.PasteWear,
            _ => 1
        };
        if ((wear > 0 || action == EditKind.Copy) && !Tools.CanPay(tool, wear, Policy)) return EditStatus.MissingTool;
        if (action is EditKind.Copy or EditKind.Paste && !Policy.AllowCopy) return EditStatus.Denied;
        var attributes = sheet.Attributes;
        var pin = edit.Pin;
        string? id = pin?.Id;
        if (action == EditKind.Rotate)
        {
            if (!float.IsFinite(edit.Rotation) || MapDrawingDocument.Has(attributes)) return EditStatus.Denied;
            var angle = MapAttributes.NormalizeRotation(edit.Rotation);
            if (attributes.GetFloat("mapRotation") == angle) return EditStatus.Unchanged;
            attributes.SetFloat("mapRotation", angle);
            slot.MarkDirty();
            Notify(player, action, sheet, null);
            return EditStatus.Saved;
        }
        var markers = Sheets.ReadMarkers(sheet);
        int previousCount = markers.Count;
        var draft = sheet.Clone();
        var data = draft.Attributes;
        var pos = player.Entity.Pos;
        var origin = attributes.GetBlockPos("mapPosition")!;
        bool writePins = false;
        switch (action)
        {
            case EditKind.Lock:
                MapAttributes.SetLock(data, new MapLock(player.PlayerUID, player.PlayerName));
                break;
            case EditKind.Unlock:
                if (MapAttributes.GetLock(attributes)?.PlayerUid != player.PlayerUID) return EditStatus.Denied;
                MapAttributes.SetLock(data, null);
                break;
            case EditKind.Rename:
                if (edit.Name is not { Length: <= 40 }) return EditStatus.Invalid;
                var name = PlayerText.Sanitize(edit.Name, 40);
                if (name == (MapAttributes.GetName(attributes) ?? "")) return EditStatus.Unchanged;
                MapAttributes.SetName(data, name);
                break;
            case EditKind.Recenter:
                if (item.IsTemporal) return EditStatus.Denied;
                if (MapDrawingDocument.Has(attributes))
                {
                    // Manual strokes refresh terrain in place. Drawings are anchored to the original sheet.
                    if (!native || origin == null || origin.dimension != pos.Dimension) return EditStatus.Denied;
                }
                else
                {
                    if (Sheets.IsBlank(sheet)) data.SetFloat("mapRotation", Random.Shared.Next(19) * MapAttributes.RotationStep);
                    data.SetBlockPos("mapPosition", pos.AsBlockPos);
                }
                // Even at the same position force the inventory delta and a client-side terrain repaint.
                data.SetInt(Sheets.TerrainVersion, unchecked(attributes.GetInt(Sheets.TerrainVersion) + 1));
                break;
            case EditKind.Copy:
                user.Copy = new(sheet, Sheets.Revision(sheet), now + 120000);
                if (native) Tell(player, "map-marker-copied", markers.Count);
                return EditStatus.Saved;
            case EditKind.Paste:
                if (user.Copy is not { } copy || now >= copy.Expires || ReferenceEquals(copy.Sheet, sheet)
                    || !Owns(manager, copy.Sheet) || MapAttributes.IsLocked(copy.Sheet.Attributes)
                    || copy.Revision != Sheets.Revision(copy.Sheet)) return EditStatus.Stale;
                int count = markers.Count;
                foreach (var pair in Sheets.ReadMarkers(copy.Sheet)) markers.TryAdd(pair.Key, pair.Value);
                if (count == markers.Count) return EditStatus.Unchanged;
                writePins = true;
                break;
            case EditKind.Add:
            case EditKind.Prospect:
            case EditKind.Edit:
                if (pin == null || !ValidPin(pin, api.World)) return EditStatus.Invalid;
                if (action == EditKind.Prospect && !Policy.AllowProspecting) return EditStatus.Denied;
                if (action == EditKind.Edit && (id == null || !markers.ContainsKey(id))) return EditStatus.Stale;
                int x = pin.X, z = pin.Z;
                if (action != EditKind.Prospect && (Policy.HideCoordinates || !Policy.AllowRemoteWaypoints))
                {
                    if (action == EditKind.Edit) { x = markers[id!].X; z = markers[id!].Z; }
                    else { x = pos.AsBlockPos.X; z = pos.AsBlockPos.Z; }
                }
                if (origin.dimension != pos.Dimension || (uint)x >= api.World.BlockAccessor.MapSizeX
                    || (uint)z >= api.World.BlockAccessor.MapSizeZ) return EditStatus.Denied;
                var point = new Waypoint(x, z, pin.Color == 0 ? WaypointPalette.DefaultColor(api.World) : pin.Color,
                    pin.Icon, PlayerText.Sanitize(pin.Name, 64)) { Pinned = pin.Pinned };
                if (action == EditKind.Edit) point.Id = id!;
                if (action == EditKind.Prospect && markers.Values.Any(p => p.X == x && p.Z == z && p.Name == point.Name))
                    return EditStatus.Unchanged;
                point.Notes = native && action == EditKind.Edit ? markers[id!].Notes : PlayerText.Sanitize(pin.Notes, 500, true);
                id = point.Id;
                markers[id] = point;
                writePins = true;
                break;
            case EditKind.Scale:
            case EditKind.Pin:
            case EditKind.Notes:
            case EditKind.Remove:
                if (pin == null || id is not { Length: > 0 and <= 64 } || !markers.TryGetValue(id, out var existing))
                    return EditStatus.Stale;
                if (action == EditKind.Scale)
                {
                    if (!Policy.AllowMarkerScale || !double.IsFinite(pin.Scale) || pin.Scale is < .5 or > 3)
                        return EditStatus.Invalid;
                    var scales = MapMarkerScales.Read(sheet).Where(p => markers.ContainsKey(p.Key)).ToDictionary();
                    scales[id] = pin.Scale;
                    MapMarkerScales.Write(draft, scales);
                    break;
                }
                if (action == EditKind.Remove)
                {
                    markers.Remove(id);
                    var scales = MapMarkerScales.Read(sheet);
                    if (scales.Remove(id)) MapMarkerScales.Write(draft, scales);
                }
                if (action == EditKind.Pin)
                {
                    if (pin.Pinned == existing.Pinned) return EditStatus.Unchanged;
                    existing.Pinned = pin.Pinned;
                }
                if (action == EditKind.Notes)
                {
                    if (pin.Notes is not { Length: <= 500 }) return EditStatus.Invalid;
                    var notes = PlayerText.Sanitize(pin.Notes, 500, true);
                    if (existing.Notes == notes) return EditStatus.Unchanged;
                    existing.Notes = notes;
                }
                writePins = true;
                break;
            case EditKind.Sketch:
                if (!Policy.AllowDrawings || RecordedPaperMap.Describe(sheet) is not { } paper
                    || (edit.Sketch == null && drawing == null) || paper.Dimension != pos.Dimension) return EditStatus.Denied;
                var doc = drawing == null ? MapDrawingDocument.From(edit.Sketch!) : MapDrawingDocument.Decode(drawing, paper);
                doc.TerritorySelected = edit.ApplyTerritory;
                new MapDrawingProjection(paper).ValidateAreas(doc);
                MapDrawingDocument.Write(data, doc.Lines.Count == 0 ? null : doc.Encode(paper));
                if (edit.ApplyTerritory)
                {
                    if (Sheets.Revision(sheet) == Sheets.Revision(draft)) return EditStatus.Unchanged;
                    if (!AuthorizeTerritory(player, draft)) return EditStatus.Denied;
                }
                break;
            default: return EditStatus.Invalid;
        }
        if (writePins)
        {
            if (!StageMarkers(draft, markers, Policy.MaxWaypoints, action == EditKind.Remove)) return EditStatus.Limit;
        }
        if (action != EditKind.Recenter && Sheets.Revision(sheet) == Sheets.Revision(draft)) return EditStatus.Unchanged;
        if (wear > 0) Tools.Wear(player, tool!, wear, Policy);
        sheet.Attributes = data;
        slot.MarkDirty();
        if (action is not (EditKind.Rotate or EditKind.Recenter or EditKind.Sketch or EditKind.Scale))
        {
            var mapLock = MapAttributes.GetLock(data);
            api.Network.GetChannel("immersivemaps").SendPacket(new MapSyncPacket
            {
                HotbarSlot = manager.ActiveHotbarSlotNumber, Waypoints = markers, Name = MapAttributes.GetName(data),
                LockedByUid = mapLock?.PlayerUid, LockedByName = mapLock?.PlayerName
            }, player);
        }
        if (native && action == EditKind.Paste) Tell(player, "map-marker-pasted", markers.Count - previousCount);
        if (wear > 0) api.World.PlaySoundAt(new AssetLocation("sounds/player/chalkdraw"), player.Entity, null, true, 16, .35f);
        Notify(player, action, sheet, id);
        return EditStatus.Saved;
    }

    private void Notify(IServerPlayer player, EditKind action, ItemStack sheet, string? id)
    {
        if (Changed != null)
        {
            var change = new MapChange(player.PlayerUID, action, Sheets.Revision(sheet), id);
            foreach (Action<MapChange> subscriber in Changed.GetInvocationList())
                try { subscriber(change); } catch (Exception ex) { api.Logger.Error("[imma] Map observer failed: {0}", ex); }
        }
    }

    private static bool Owns(IPlayerInventoryManager manager, ItemStack sheet)
    {
        // Only physical carried slots count. Creative catalogs and open containers are not ownership.
        static bool Contains(IInventory? inventory, ItemStack expected)
        {
            if (inventory == null) return false;
            for (int i = 0; i < inventory.Count; i++)
                if (ReferenceEquals(inventory[i]?.Itemstack, expected)) return true;
            return false;
        }
        return Contains(manager.GetOwnInventory("hotbar"), sheet)
            || Contains(manager.GetOwnInventory("backpack"), sheet)
            || ReferenceEquals(manager.OffhandHotbarSlot?.Itemstack, sheet);
    }

    private bool AuthorizeTerritory(IServerPlayer player, ItemStack draft)
    {
        try { return territory != null && Sheets.Read(draft) is { Sketch.Lines.Count: > 0 } snapshot && territory(player, snapshot); }
        catch (Exception ex) { api.Logger.Error("[imma] Territory handler failed: {0}", ex); return false; }
    }

    internal static bool StageMarkers(ItemStack draft, Dictionary<string, Waypoint> markers, int limit, bool removing)
    {
        if (markers.Count > limit && !removing) return false;
        MapWaypoints.Write(draft, markers);
        return draft.Attributes.GetBytes(MapWaypoints.AttributeKey).Length <= (removing ? short.MaxValue : Sheets.ByteLimit);
    }

    private static bool ValidPin(MapPin p, IWorldAccessor world) => p.Name is { Length: > 0 and <= 64 }
        && !string.IsNullOrEmpty(PlayerText.Sanitize(p.Name, 64)) && p.Notes is { Length: <= 500 }
        && p.Icon is { Length: > 0 and <= 64 } && p.Icon.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')
        && (p.Color == 0 || WaypointPalette.Colors(world).Contains(p.Color));

    private static void Tell(IServerPlayer player, string key, params object[] args) => player.SendMessage(
        GlobalConstants.GeneralChatGroup, Lang.GetL(player.LanguageCode, "immersivemapsapi:ui." + key, args), EnumChatType.Notification);
}
