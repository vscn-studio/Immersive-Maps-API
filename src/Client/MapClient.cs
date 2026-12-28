using HarmonyLib;
using ImmersiveMaps;
using ImmersiveMaps.Gui;
using ImmersiveMaps.Items;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;

namespace ImmersiveMapsAPI;

internal sealed partial class MapClient(ICoreClientAPI api) : IClientMaps, IDisposable
{
    internal readonly ICoreClientAPI Api = api;
    internal static MapPreferences Settings { get; private set; } = new();
    internal static MapRules Policy { get; private set; } = new();
    internal static bool HideCoordinates => Policy.HideCoordinates || Policy.IsAdmin && Settings.HideCoordinates;
    public MapRules Rules => Policy with { ExtraWritingTools = [.. Policy.ExtraWritingTools] };
    public MapPreferences Preferences => Settings;
    internal int Generation { get; private set; }
    internal readonly NativePaper Blanks = new();
    private GuiDialogMapDrawing? drawing;
    private GuiDialogMapSettings? scale;
    private QuickSettings? dialog;
    private Atlas? atlas;
    private NavigationStrip? strip;
    private IClientNetworkChannel channel = null!;
    private bool connected, received;
    private long pending;
    private string? deletionId;
    private long deletionTimeout;
    private bool disposed;

    internal void Start(Harmony harmony)
    {
        Settings = Configuration.Load(Api, Configuration.Client, () => new MapPreferences()).Normalize();
        Policy = new();
        channel = Api.Network.GetChannel(ImmersiveMapsApiSystem.Id)
            .SetMessageHandler<MapRules>(rules =>
            {
                bool adminChanged = Policy.IsAdmin != rules.IsAdmin;
                bool firstRules = !received;
                Policy = rules.Normalize();
                if (adminChanged || firstRules)
                {
                    dialog?.TryClose();
                    dialog?.Dispose();
                    dialog = null;
                }
                if (!Policy.AllowOverlays) ClearLayers();
                received = true;
                Generation++;
                SendOptions();
            })
            .SetMessageHandler<OverlayPacket>(ReceiveOverlay)
            .SetMessageHandler<MapEditResult>(r =>
            {
                if (deletionId != null && r.RequestId == deletionId)
                {
                    Api.Event.UnregisterCallback(deletionTimeout);
                    deletionId = null;
                    Api.ShowChatMessage(Lang.Get("immersivemapsapi:ui." + r.MessageKey));
                    return;
                }
                if (drawing?.IsOpened() == true) drawing.Receive(r);
                if (scale?.IsOpened() == true) scale.Receive(r);
            });
        Api.Event.LevelFinalize += Ready;
        Api.ChatCommands.Create("imma").WithDescription(Lang.Get("immersivemapsapi:ui.quick"))
            .HandleWith(_ => { OpenSettings(); return TextCommandResult.Success(); });
        ImmersiveMapCompatibility.Install(harmony);
        ImmersiveMapCompatibility.OpenDrawingDialog = _ => OpenDrawing();
        ImmersiveMapCompatibility.OpenAreaAction = AreaAction;
        ImmersiveMapCompatibility.OpenSettingsDialog = _ => OpenSettings();
        ImmersiveMapCompatibility.OpenMarkerScaleDialog = (_, stack, slot, id) =>
        {
            scale?.TryClose();
            scale?.Dispose();
            scale = new GuiDialogMapSettings(Api, stack, slot, id);
        };
        ViewHooks.Install(harmony);
        strip = new NavigationStrip(Api);
        Api.Event.RegisterRenderer(strip, EnumRenderStage.Ortho, "imma-navigation");
    }

    private void Ready() { connected = true; SendOptions(); }
    private void SendOptions()
    {
        if (connected && received && !disposed)
            channel.SendPacket(new OptIn
            {
                Update = Policy.IsAdmin && Settings.AutoUpdate,
                Prospect = Policy.IsAdmin && Settings.AutoProspecting
            });
    }

    internal void Save(MapPreferences value)
    {
        value = MapPreferences.RestrictAdminOptions(value, Settings, Policy.IsAdmin).Normalize();
        Api.StoreModConfig(value, Configuration.Client);
        Settings = value;
        Generation++;
        if (pending != 0) Api.Event.UnregisterCallback(pending);
        pending = Api.Event.RegisterCallback(_ => { pending = 0; SendOptions(); }, 600);
    }

    public void OpenSettings()
    {
        if (disposed || dialog?.IsOpened() == true) return;
        dialog?.Dispose();
        dialog = new QuickSettings(this);
        dialog.TryOpen();
    }

    public bool OpenWaypoints()
    {
        if (disposed || !Sheets.Ready(Api.World.Player?.InventoryManager.ActiveHotbarSlot?.Itemstack)) return false;
        var system = Api.ModLoader.GetModSystem<ImmersiveMapsModSystem>();
        var window = AccessTools.Field(typeof(ImmersiveMapsModSystem), "_waypointsDialog").GetValue(system) as GuiDialogMapWaypoints;
        return window != null && (window.IsOpened() || window.TryOpen());
    }

    public bool OpenAtlas()
    {
        if (disposed || !Policy.AllowMapZoom || Api.World.Player == null) return false;
        if (atlas?.IsOpened() == true) return true;
        var pages = Sheets.AtlasPages(Api.World.Player);
        if (pages.Count == 0) return false;
        atlas?.Dispose();
        atlas = new Atlas(Api, pages);
        return atlas.TryOpen();
    }

    private void AreaAction(int slot, string revision, int index, string action)
    {
        if (disposed || deletionId != null || !Policy.AllowDrawings) return;
        if (Api.World.Player?.InventoryManager is not { } manager || manager.ActiveHotbarSlotNumber != slot
            || manager.ActiveHotbarSlot?.Itemstack is not { Item: ItemMap item } stack
            || Sheets.Revision(stack) != revision || RecordedPaperMap.Describe(stack) is not { } map)
        { Api.ShowChatMessage(Lang.Get("immersivemapsapi:ui.map-edit-stale")); return; }
        if (action != "delete")
        {
            if (OpenDrawing()) drawing!.OpenAreaAction(index, action);
            return;
        }
        if (MapAttributes.IsLocked(stack.Attributes) || !item.CanDraw(manager.OffhandHotbarSlot))
        { Api.ShowChatMessage(Lang.Get("immersivemapsapi:ui.draw-help")); return; }
        // The waypoint window tracks slot updates. Submit the paper edit without opening another dialog
        // or implicitly applying a territory change.
        try
        {
            var doc = MapDrawingDocument.Read(stack, map);
            if ((uint)index >= doc.Areas.Count) return;
            var projection = new MapDrawingProjection(map);
            var next = projection.WithoutArea(doc, projection.Faces(doc), doc.Areas[index], out _);
            next.TerritorySelected = false;
            byte[] bytes = next.Encode(map);
            deletionId = Guid.NewGuid().ToString("N");
            deletionTimeout = Api.Event.RegisterCallback(_ =>
            {
                deletionId = null;
                Api.ShowChatMessage(Lang.Get("immersivemapsapi:ui.map-edit-timeout"));
            }, 15000);
            channel.SendPacket(new MapDrawingSaveRequest
            { RequestId = deletionId, HotbarSlot = slot, MapFingerprint = revision, Document = bytes });
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentOutOfRangeException)
        { Api.ShowChatMessage(Lang.Get("immersivemapsapi:ui.map-draw-delete-failed")); }
    }

    public bool OpenDrawing()
    {
        if (disposed || !Policy.AllowDrawings || Api.World.Player?.InventoryManager is not { } manager
            || manager.ActiveHotbarSlot?.Itemstack is not { Item: ItemMap item } stack
            || RecordedPaperMap.Describe(stack) == null || Sheets.IsStitched(stack)
            || MapAttributes.IsLocked(stack.Attributes) || !item.CanDraw(manager.OffhandHotbarSlot)) return false;
        try
        {
            drawing?.TryClose();
            drawing?.Dispose();
            drawing = new GuiDialogMapDrawing(Api, stack, manager.ActiveHotbarSlotNumber, Policy.TerritoryIntegration);
            return drawing.IsOpened();
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentOutOfRangeException)
        { Api.ShowChatMessage(Lang.Get("immersivemapsapi:ui.map-draw-invalid")); return false; }
    }

    public void Dispose()
    {
        disposed = true;
        if (deletionId != null) Api.Event.UnregisterCallback(deletionTimeout);
        Api.Event.LevelFinalize -= Ready;
        if (pending != 0) Api.Event.UnregisterCallback(pending);
        strip?.Dispose();
        Blanks.Dispose();
        atlas?.TryClose(); atlas?.Dispose();
        drawing?.Dispose();
        scale?.TryClose(); scale?.Dispose();
        dialog?.TryClose(); dialog?.Dispose();
        ClearLayers();
        ImmersiveMapCompatibility.OpenDrawingDialog = null;
        ImmersiveMapCompatibility.OpenAreaAction = null;
        ImmersiveMapCompatibility.OpenSettingsDialog = null;
        ImmersiveMapCompatibility.OpenMarkerScaleDialog = null;
    }
}
