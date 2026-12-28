using HarmonyLib;
using ImmersiveMaps;
using ImmersiveMaps.Items;
using ImmersiveMaps.Network;
using ImmersiveMaps.Waypoints;
using ProtoBuf;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Server;

namespace ImmersiveMapsAPI;

[ProtoContract]
internal sealed class OptIn
{
    [ProtoMember(3)] public int Version { get; set; } = 1;
    [ProtoMember(1)] public bool Update { get; set; }
    [ProtoMember(2)] public bool Prospect { get; set; }
    // Field 4 is retired. Do not reuse its wire number.
}

internal sealed partial class MapServer
{
    private IServerNetworkChannel upstream = null!;
    private object? readings;
    internal void Start(Harmony harmony)
    {
        channel = api.Network.GetChannel(ImmersiveMapsApiSystem.Id);
        channel.SetMessageHandler<OptIn>(Options)
               .SetMessageHandler<MapMarkerClipboardRequest>(ClipboardRequest)
               .SetMessageHandler<MapMarkerScaleRequest>(Scale)
               .SetMessageHandler<MapDrawingSaveRequest>(Sketch);
        api.Event.PlayerJoin += Join;
        api.Event.PlayerDisconnect += Leave;
        tick = api.Event.RegisterGameTickListener(AutoUpdate, 2000);

        // Bind after Immersive Maps has registered the channel. All edits use the same policy and size checks.
        upstream = api.Network.GetChannel("immersivemaps");
        upstream.SetMessageHandler<MapRotationPacket>((p, r) => Native(p, null, new(EditKind.Rotate, Rotation: r.Rotation)))
            .SetMessageHandler<RenameMapPacket>((p, r) => Native(p, r.HotbarSlot, new(EditKind.Rename, Name: r.Name)))
            .SetMessageHandler<LockMapPacket>((p, r) => Native(p, r.HotbarSlot, new(r.Locked ? EditKind.Lock : EditKind.Unlock)))
            .SetMessageHandler<PinWaypointPacket>((p, r) => Native(p, r.HotbarSlot,
                new(EditKind.Pin, new("", 0, 0, Pinned: r.Pinned, Id: r.Id ?? ""))))
            .SetMessageHandler<RemoveWaypointPacket>((p, r) => Native(p, r.HotbarSlot,
                new(EditKind.Remove, new("", 0, 0, Id: r.Id ?? ""))))
            .SetMessageHandler<SaveNotesPacket>((p, r) => Native(p, r.HotbarSlot,
                new(EditKind.Notes, new("", 0, 0, Notes: r.Notes ?? "", Id: r.Id ?? ""))))
            .SetMessageHandler<SaveWaypointPacket>((p, r) =>
            {
                if (r.Waypoint is not { } w) return;
                Native(p, r.HotbarSlot, new(r.IsNew ? EditKind.Add : EditKind.Edit,
                    new(w.Name, w.X, w.Z, w.Icon, w.Color, w.Pinned, Id: w.Id)));
            })
            .SetMessageHandler<CopyWaypointsPacket>((p, _) => Error(p, EditStatus.Denied))
            .SetMessageHandler<AddReadingPacket>(Prospect);
        var original = api.ModLoader.GetModSystem<ImmersiveMapsModSystem>();
        readings = AccessTools.Property(typeof(ImmersiveMapsModSystem), "ProspectingReadings")?.GetValue(original);
        if (Policy.AllowAutoProspecting && readings != null)
            harmony.Patch(AccessTools.Method(readings.GetType(), "Remember"),
                postfix: new HarmonyMethod(typeof(MapServer), nameof(AutoReading)));
        // Bound network costs before protobuf allocates strings, arrays or nested messages.
        harmony.Patch(AccessTools.Method(typeof(Vintagestory.Server.NetworkChannel), "OnPacket"),
            prefix: new HarmonyMethod(typeof(MapServer), nameof(Filter)));
    }

    private static bool Filter(object __instance, Packet_CustomPacket __0, IServerPlayer __1)
    {
        var server = ImmersiveMapsApiSystem.Authority;
        if (server == null || (__instance != server.channel && __instance != server.upstream)) return true;
        if (__0?.Data == null || __1 == null || !server.sessions.TryGetValue(__1.PlayerUID, out var state)) return false;
        int cap = ClientPacketLimit(__instance == server.channel, __0.MessageId);
        return cap > 0 && __0.Data.Length <= cap && state.AcceptPacket(server.Now);
    }

    internal static int ClientPacketLimit(bool extension, int messageId)
    {
        // Channel registration order is zero based. Rules, results, layers and native sync are outbound only.
        if (!extension) return messageId is >= 0 and <= 8 ? 4096 : 0;
        return messageId switch
        {
            ImmersiveMapsApiSystem.SketchMessage => 30512,
            1 or 3 or 4 => 4096,
            _ => 0
        };
    }

    private void Join(IServerPlayer player)
    {
        bool admin = player.HasPrivilege(Privilege.controlserver);
        sessions[player.PlayerUID] = new() { Admin = admin };
        channel.SendPacket(ClientRules(player), player);
    }

    private void Leave(IServerPlayer player) => sessions.Remove(player.PlayerUID);

    private void RefreshAdmin(IServerPlayer player, Session session)
    {
        bool admin = player.HasPrivilege(Privilege.controlserver);
        if (session.Admin == admin) return;
        session.Admin = admin;
        if (!admin) session.AutoUpdate = session.AutoProspecting = false;
        channel.SendPacket(ClientRules(player), player);
    }

    private void Options(IServerPlayer player, OptIn options)
    {
        if (options?.Version != 1 || !sessions.TryGetValue(player.PlayerUID, out var session)
            || !Take(ref session.NextOptions, api.World.ElapsedMilliseconds, 500)) return;
        RefreshAdmin(player, session);
        session.AutoUpdate = session.Admin && Policy.AllowAutoUpdate && options.Update;
        session.AutoProspecting = session.Admin && Policy.AllowAutoProspecting && options.Prospect;
    }

    private void AutoUpdate(float dt)
    {
        long now = api.World.ElapsedMilliseconds;
        foreach (var (uid, session) in sessions)
        {
            if (session.Copy is { } clip && now >= clip.Expires) session.Copy = null;
            if (api.World.PlayerByUid(uid) is IServerPlayer connected && connected.ConnectionState == EnumClientState.Playing)
            {
                RefreshAdmin(connected, session);
            }
            if (!session.AutoUpdate || now < session.NextRecenter || api.World.PlayerByUid(uid) is not IServerPlayer player
                || !Active(player) || !player.HasPrivilege(Privilege.controlserver)
                || player.InventoryManager.ActiveHotbarSlot?.Itemstack is not { Item: ItemMap { IsTemporal: false } } stack
                || !Sheets.Ready(stack) || MapDrawingDocument.Has(stack.Attributes)
                || MapAttributes.IsLocked(stack.Attributes) || Tools.Resolve(player.InventoryManager.OffhandHotbarSlot, Policy) == null)
                continue;
            var pos = player.Entity.Pos;
            double dx = pos.X - stack.Attributes.GetInt("mapPositionX"), dz = pos.Z - stack.Attributes.GetInt("mapPositionZ");
            if (dx * dx + dz * dz < Policy.AutoUpdateDistance * Policy.AutoUpdateDistance) continue;
            session.NextRecenter = now + 5000;
            Submit(player, new(EditKind.Recenter));
        }
    }

    private static void AutoReading(IServerPlayer player, object? __result)
    {
        var server = ImmersiveMapsApiSystem.Authority;
        if (server == null || __result == null || !server.sessions.TryGetValue(player.PlayerUID, out var session)
            || !session.AutoProspecting || !player.HasPrivilege(Privilege.controlserver)) return;
        server.AddRecord(player, player.InventoryManager.ActiveHotbarSlotNumber, __result);
    }

    private void Prospect(IServerPlayer player, AddReadingPacket packet)
    {
        if (readings == null || packet.Id is not { Length: > 0 and <= 64 } || !Policy.AllowProspecting
            || !player.HasPrivilege(Privilege.controlserver)) return;
        var record = ImmersiveMapCompatibility.Call(readings, "Get", player, packet.Id);
        if (record != null) AddRecord(player, packet.HotbarSlot, record);
        else Error(player, EditStatus.Stale);
    }

    private void AddRecord(IServerPlayer player, int slot, object record)
    {
        object? Get(string key) => ImmersiveMapCompatibility.Property(record, key);
        var pin = new MapPin((string)Get("Name")!, (int)Get("X")!, (int)Get("Z")!, "propick",
            WaypointPalette.OreColor(api.World, (string?)Get("OreCode")), Notes: (string)Get("Notes")!);
        Native(player, slot, new(EditKind.Prospect, pin));
    }

    private void Native(IServerPlayer player, int? slot, MapEdit edit)
        => Error(player, Submit(player, edit, slotNumber: slot, native: true));

    private void Error(IServerPlayer p, EditStatus status)
    {
        if (status is EditStatus.Saved or EditStatus.Unchanged || !sessions.TryGetValue(p.PlayerUID, out var session)
            || !Take(ref session.NextError, api.World.ElapsedMilliseconds, 1500)) return;
        Tell(p, Message(status));
    }

    private static string Message(EditStatus status) => status switch
    {
        EditStatus.Saved or EditStatus.Unchanged => "map-edit-saved",
        EditStatus.MissingTool => "map-marker-needs-tool",
        EditStatus.Stale => "map-edit-stale",
        EditStatus.Busy => "map-edit-busy",
        EditStatus.Limit => "map-draw-limit",
        EditStatus.Locked => "map-marker-locked",
        EditStatus.Denied => "denied",
        _ => "map-draw-invalid"
    };

    private void ClipboardRequest(IServerPlayer p, MapMarkerClipboardRequest r)
    {
        if (r.Action is not ("copy" or "paste") || r.MapFingerprint is not { Length: 64 }) return;
        Error(p, Submit(p, new(r.Action == "copy" ? EditKind.Copy : EditKind.Paste), r.MapFingerprint, r.HotbarSlot, native: true));
    }

    private void Scale(IServerPlayer p, MapMarkerScaleRequest r)
    {
        if (r.MapFingerprint is not { Length: 64 } || !Guid.TryParseExact(r.RequestId, "N", out _)) return;
        var pin = new MapPin("", 0, 0, Id: r.MarkerId, Scale: r.Scale);
        Reply(p, r.RequestId, Submit(p, new(EditKind.Scale, pin), r.MapFingerprint, r.HotbarSlot));
    }

    private void Sketch(IServerPlayer p, MapDrawingSaveRequest r)
    {
        if (r.MapFingerprint is not { Length: 64 } || !Guid.TryParseExact(r.RequestId, "N", out _)
            || r.Document is not { Length: > 0 and <= MapDrawingDocument.MaxBytes }) return;
        Reply(p, r.RequestId, Submit(p, new(EditKind.Sketch, ApplyTerritory: r.SetTerritory), r.MapFingerprint, r.HotbarSlot, r.Document));
    }

    private void Reply(IServerPlayer p, string request, EditStatus status)
    {
        if (!sessions.TryGetValue(p.PlayerUID, out var session) || status == EditStatus.Busy
            && !Take(ref session.NextError, api.World.ElapsedMilliseconds, 500)) return;
        channel.SendPacket(new MapEditResult { RequestId = request, MessageKey = Message(status),
            Success = status is EditStatus.Saved or EditStatus.Unchanged }, p);
    }

    public void Dispose()
    {
        disposed = true;
        api.Event.PlayerJoin -= Join;
        api.Event.PlayerDisconnect -= Leave;
        if (tick != 0) api.Event.UnregisterGameTickListener(tick);
        sessions.Clear();
        Changed = null;
        territory = null;
    }
}
