using ImmersiveMaps.Items;
using ImmersiveMaps.Waypoints;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;

namespace ImmersiveMapsAPI;

internal sealed partial class ImmersiveMapCompatibility
{
    internal static Action<object>? OpenDrawingDialog;
    internal static Action<int, string, int, string>? OpenAreaAction;
    internal static Action<object>? OpenSettingsDialog;
    internal static Action<object, ItemStack, int, string>? OpenMarkerScaleDialog;
    internal static Type MapType => typeof(ItemMap);
    private static Type Type(string name) => AccessTools.TypeByName("ImmersiveMaps." + name)
        ?? throw new TypeLoadException("ImmersiveMaps." + name);
    private static object? Field(object owner, string name) => AccessTools.Field(owner.GetType(), name).GetValue(owner);
    internal static object? Property(object owner, string name) => AccessTools.Property(owner.GetType(), name).GetValue(owner);
    internal static object? Call(object owner, string name, params object?[] args)
        => AccessTools.Method(owner.GetType(), name).Invoke(owner, args);
    private static object? Static(string type, string name, params object?[] args)
        => AccessTools.Method(Type(type), name).Invoke(null, args);
    internal static bool Locked(ItemStack stack) => !string.IsNullOrEmpty(stack.Attributes.GetString("mapLockedBy"));
    private static bool CanDraw(ItemStack map, ItemSlot? offhand) => map.Item is ItemMap item && item.CanDraw(offhand);
    private static string L(string key, params object[] args) => Lang.Get("immersivemapsapi:ui." + key, args);
    private static ICoreClientAPI Client(object dialog) => (ICoreClientAPI)Field(dialog, "capi")!;
    private static bool Request(object dialog, string action)
    {
        var api = Client(dialog);
        var manager = api.World.Player.InventoryManager;
        int hotbarSlot = (int)Field(dialog, "_hotbarSlot")!;
        if (manager.ActiveHotbarSlotNumber != hotbarSlot || manager.ActiveHotbarSlot?.Itemstack is not { } stack
            || !MapType.IsInstanceOfType(stack.Item) || Locked(stack) || !CanDraw(stack, manager.OffhandHotbarSlot)) return false;
        api.Network.GetChannel(ImmersiveMapsApiSystem.Id).SendPacket(new MapMarkerClipboardRequest
        { Action = action, HotbarSlot = hotbarSlot, MapFingerprint = Sheets.Revision(stack) });
        return true;
    }

    // Keep native editing, naming and lock dialogs. Add a toolbar above the marker list.
    internal static void Install(Harmony harmony)
    {
        void Hook(string type, string method, string prefix)
            => harmony.Patch(AccessTools.Method(Type("Gui." + type), method), new HarmonyMethod(typeof(ImmersiveMapCompatibility), prefix));
        harmony.Patch(AccessTools.DeclaredMethod(Type("Gui.GuiDialogMapWaypoints"), "TryOpen", [typeof(bool)]),
            new HarmonyMethod(typeof(ImmersiveMapCompatibility), nameof(CanOpen)));
        Hook("GuiDialogMapWaypoints", "Compose", nameof(Compose));
        Hook("GuiDialogMapWaypoints", "AddRows", nameof(AddRows));
        Hook("GuiDialogEditWaypoint", "Compose", nameof(ComposeMarkerEditor));
        MapDrawingRendering.Install(harmony);
    }

    private static bool CanOpen(object __instance)
    {
        var paper = Client(__instance).World.Player?.InventoryManager.ActiveHotbarSlot?.Itemstack;
        return Sheets.Ready(paper) && (paper!.Item is not ItemMap { IsTemporal: true } || MapClient.Policy.AllowTemporalMaps);
    }

    private static bool Compose(object __instance, bool keepScroll)
    {
        var dialog = (GuiDialog)__instance;
        var api = Client(dialog);
        if (Field(dialog, "_mapSlot") is not ItemSlot { Itemstack: { } stack } || !MapType.IsInstanceOfType(stack.Item))
        { dialog.TryClose(); return false; }
        float scroll = keepScroll ? dialog.SingleComposer?.GetScrollbar("scrollbar")?.CurrentYPosition ?? 0 : 0;
        bool locked = Locked(stack), owner = stack.Attributes.GetString("mapLockedBy") == api.World.Player.PlayerUID;
        AccessTools.Field(dialog.GetType(), "_locked").SetValue(dialog, locked);
        var offhand = api.World.Player.InventoryManager.OffhandHotbarSlot;
        bool canDraw = !locked && CanDraw(stack, offhand);
        string? reason = locked ? L("map-marker-locked") : null;
        var list = ElementBounds.Fixed(0, GuiStyle.TitleBarHeight + 42, 650, 400);
        var clip = list.ForkContainingChild(GuiStyle.HalfPadding, GuiStyle.HalfPadding, GuiStyle.HalfPadding, GuiStyle.HalfPadding);
        var content = list.ForkContainingChild(GuiStyle.HalfPadding, GuiStyle.HalfPadding, GuiStyle.HalfPadding, GuiStyle.HalfPadding);
        var scrollbar = list.RightCopy().WithFixedWidth(20);
        var copy = ElementBounds.Fixed(0, GuiStyle.TitleBarHeight + 4, 145, 30);
        var paste = ElementBounds.Fixed(150, GuiStyle.TitleBarHeight + 4, 145, 30);
        var draw = ElementBounds.Fixed(300, GuiStyle.TitleBarHeight + 4, 145, 30);
        var settings = ElementBounds.Fixed(450, GuiStyle.TitleBarHeight + 4, 100, 30);
        string lockLabel = Lang.Get("immersivemaps:" + (!locked ? "waypoints-lock" : owner ? "waypoints-unlock" : "locked-by"), stack.Attributes.GetString("mapLockedByName", ""));
        double lockWidth = Math.Clamp(CairoFont.SmallButtonText().GetTextExtents(lockLabel).Width / Math.Max(.25, RuntimeEnv.GUIScale) + 40, 140, 320);
        var add = ElementBounds.Fixed(0, list.fixedY + 410, 640 - lockWidth, 30);
        var toggleLock = ElementBounds.Fixed(650 - lockWidth, add.fixedY, lockWidth, 30);
        var background = ElementBounds.Fill.WithFixedPadding(GuiStyle.ElementToDialogPadding).WithSizing(ElementSizing.FitToChildren)
            .WithChildren(copy, paste, draw, settings, list, scrollbar, add, toggleLock);
        var previous = dialog.SingleComposer;
        var composer = api.Gui.CreateCompo("mapwaypointsgui", ElementStdBounds.AutosizedMainDialog.WithAlignment(EnumDialogArea.RightMiddle))
            .AddShadedDialogBG(background).AddDialogTitleBar(stack.GetName(), () => dialog.TryClose())
            .BeginChildElements()
            .AddSmallButton(L("map-marker-copy"), () => Request(dialog, "copy"), copy, key: "imma-copy-markers")
            .AddSmallButton(L("map-marker-paste"), () => Request(dialog, "paste"), paste, key: "imma-paste-markers")
            .AddSmallButton(L("map-draw-range"), () => { OpenDrawingDialog?.Invoke(dialog); return true; }, draw, key: "imma-draw-range")
            .AddSmallButton(L("map-settings"), () => { OpenSettingsDialog?.Invoke(dialog); return true; }, settings, key: "imma-map-settings")
            .AddInset(list, 3).BeginClip(clip).AddContainer(content, "scroll-content").EndClip()
            .AddVerticalScrollbar(value => Call(dialog, "OnScroll", value), scrollbar, "scrollbar")
            .AddSmallButton(Lang.Get("immersivemaps:waypoints-add"), () => (bool)Call(dialog, "OnAddWaypoint")!, add, key: "addButton")
            .AddSmallButton(lockLabel, () => (bool)Call(dialog, "OnToggleLock")!, toggleLock, key: "lockButton")
            .EndChildElements();
        dialog.SingleComposer = composer;
        Call(dialog, "AddRenameButton", composer, stack.GetName(), canDraw ? null : reason ?? Lang.Get("immersivemaps:tooltip-needs-tool"));
        double rowsHeight = (double)Call(dialog, "AddRows", composer.GetContainer("scroll-content"), stack, reason)!;
        composer.Compose();
        composer.GetScrollbar("scrollbar").SetHeights((float)clip.fixedHeight, (float)rowsHeight);
        composer.GetScrollbar("scrollbar").CurrentYPosition = Math.Clamp(scroll, 0, (float)Math.Max(0, rowsHeight - clip.fixedHeight));
        composer.GetScrollbar("scrollbar").TriggerChanged();
        composer.GetButton("imma-copy-markers").Enabled = canDraw && MapClient.Policy.AllowCopy;
        composer.GetButton("imma-paste-markers").Enabled = canDraw && MapClient.Policy.AllowCopy;
        composer.GetButton("imma-draw-range").Enabled = canDraw && MapClient.Policy.AllowDrawings && !Sheets.IsStitched(stack) && RecordedPaperMap.Describe(stack) != null;
        composer.GetButton("imma-map-settings").Enabled = true;
        composer.GetButton("addButton").Enabled = canDraw;
        composer.GetButton("lockButton").Enabled = !locked || owner;
        previous?.Dispose();
        return false;
    }

    private static bool AddRows(object __instance, GuiElementContainer container, ItemStack stack, string? lockReason, ref double __result)
    {
        var api = Client(__instance);
        double y = 0;
        foreach (var marker in MapWaypoints.Read(stack).Values.OrderByDescending(m => m.Pinned).ThenBy(m => m.Name).Take(512))
        {
            Call(__instance, "AddIcon", container, marker, y);
            var label = marker.Name;
            if (!MapClient.HideCoordinates)
                label += "  " + ImmersiveMaps.Utils.MapCoordinates.Describe(api.World, marker.X, marker.Z);
            container.Add(new GuiElementDynamicText(api, label, CairoFont.WhiteSmallText(), ElementBounds.Fixed(50, y + 15, 400, 30)));
            var pinBounds = ElementBounds.Fixed(460, y + 10, 30, 30);
            var toggle = new GuiElementSwitch(api, pinned =>
                Call(Field(__instance, "_requests")!, "SetPinned", (int)Field(__instance, "_hotbarSlot")!, marker.Id, pinned),
                pinBounds, 30, 4);
            toggle.SetValue(marker.Pinned);
            if (lockReason == null || MapClient.Policy.AllowPinWhenLocked) container.Add(toggle);
            else toggle.Dispose();
            var tooltips = new List<GuiElement>
            {
                (GuiElement)Static("Gui.Tooltips", "Create", api, Lang.Get("immersivemaps:tooltip-pin"), pinBounds)!
            };
            void Button(double x, string icon, string method, bool enabled, string tooltip)
            {
                var bounds = ElementBounds.Fixed(x, y + 10, 30, 30);
                Static("Gui.GuiElementButtonIcon", "AddIconButton", container, api, icon,
                    (ActionConsumable)(() => (bool)Call(__instance, method, marker)!), bounds, enabled, 18d);
                tooltips.Add((GuiElement)Static("Gui.Tooltips", "Create", api, tooltip, bounds)!);
            }
            var scaleBounds = ElementBounds.Fixed(500, y + 10, 30, 30);
            Static("Gui.GuiElementButtonIcon", "AddIconButton", container, api, "immersivemaps-pencil",
                (ActionConsumable)(() => { OpenMarkerScaleDialog?.Invoke(__instance, stack, (int)Field(__instance, "_hotbarSlot")!, marker.Id); return true; }), scaleBounds, MapClient.Policy.AllowMarkerScale && lockReason == null, 14d);
            tooltips.Add((GuiElement)Static("Gui.Tooltips", "Create", api, L("map-marker-scale"), scaleBounds)!);
            string notes = marker.Notes;
            Button(535, notes.Length > 0 ? "immersivemaps-notes" : "immersivemaps-notes-empty", "OnOpenNotes", notes.Length > 0 || lockReason == null,
                notes.Length > 0 ? (string)Static("Gui.GuiDialogMapWaypoints", "NotesPreview", notes)! : Lang.Get("immersivemaps:tooltip-notes-add"));
            Button(570, "immersivemaps-pencil", "OnEditWaypoint", lockReason == null, Lang.Get("immersivemaps:tooltip-edit"));
            Button(605, "immersivemaps-remove", "OnRemoveWaypoint", lockReason == null, Lang.Get("immersivemaps:tooltip-remove"));
            foreach (var tooltip in tooltips) container.Add(tooltip);
            y += 40;
        }
        if (!Sheets.IsStitched(stack) && RecordedPaperMap.Describe(stack) is { } map)
        {
            try
            {
                var areas = MapDrawingDocument.Read(stack, map).Areas;
                int slot = (int)Field(__instance, "_hotbarSlot")!;
                string revision = areas.Count > 0 ? Sheets.Revision(stack) : "";
                foreach (var entry in areas.Select((area, index) => (area, index)).OrderBy(e => e.area.Name))
                {
                    var areaMarker = new Waypoint(
                        (int)Math.Round(entry.area.Seed.X), (int)Math.Round(entry.area.Seed.Z), entry.area.Color, "home", entry.area.Name);
                    Call(__instance, "AddIcon", container, areaMarker, y);
                    container.Add(new GuiElementDynamicText(api, L("map-draw-list") + ": " + entry.area.Name,
                        CairoFont.WhiteSmallText(), ElementBounds.Fixed(50, y + 15, 440, 30)));
                    bool enabled = MapClient.Policy.AllowDrawings && lockReason == null && CanDraw(stack, api.World.Player.InventoryManager.OffhandHotbarSlot);
                    void AreaButton(double x, string icon, string action, string tip)
                    {
                        var bounds = ElementBounds.Fixed(x, y + 10, 30, 30);
                        Static("Gui.GuiElementButtonIcon", "AddIconButton", container, api, icon,
                            (ActionConsumable)(() => { OpenAreaAction?.Invoke(slot, revision, entry.index, action); return true; }), bounds, enabled, 18d);
                        container.Add((GuiElement)Static("Gui.Tooltips", "Create", api, tip, bounds)!);
                    }
                    AreaButton(535, entry.area.Notes.Length > 0 ? "immersivemaps-notes" : "immersivemaps-notes-empty", "notes", Lang.Get("immersivemaps:tooltip-notes-add"));
                    AreaButton(570, "immersivemaps-pencil", "edit", Lang.Get("immersivemaps:tooltip-edit"));
                    AreaButton(605, "immersivemaps-remove", "delete", Lang.Get("immersivemaps:tooltip-remove"));
                    y += 40;
                }
            }
            catch (Exception ex) when (ex is InvalidDataException or ArgumentOutOfRangeException)
            { api.Logger.Warning("Invalid map areas ignored: {0}", ex.Message); }
        }
        __result = y;
        return false;
    }

}
