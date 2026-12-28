using HarmonyLib;
using ImmersiveMaps.Items;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.API.Server;

namespace ImmersiveMapsAPI;

internal static class Tools
{
    internal static bool Matches(ItemStack? stack, MapRules rules) => stack?.Item is { } item && item is not ItemMap && stack.StackSize == 1
        && ((rules.EnableNativeTools && item is ItemDrawingTool)
            || rules.ExtraWritingTools.Contains(item.Code.ToString(), StringComparer.Ordinal));

    internal static ItemSlot? Resolve(ItemSlot? offhand, MapRules rules)
    {
        if (Matches(offhand?.Itemstack, rules)) return offhand;
        if (!rules.AllowHotbarTools || offhand is not { Empty: true, Inventory: InventoryBasePlayer owner }
            || owner.Player?.InventoryManager is not { } manager || manager.OffhandHotbarSlot != offhand
            || manager.GetHotbarInventory() is not { } hotbar) return null;
        for (int i = 0; i < Math.Min(10, hotbar.Count); i++)
            if (i != manager.ActiveHotbarSlotNumber && Matches(hotbar[i]?.Itemstack, rules)) return hotbar[i];
        return null;
    }

    private const string UsedInk = "immersivemapsapi-uses";
    internal static bool CanPay(ItemSlot? slot, int cost, MapRules rules) => slot?.Itemstack is { StackSize: 1 } stack
        && (stack.Collectible.GetMaxDurability(stack) <= 1
            ? Math.Max(0, stack.Attributes.GetInt(UsedInk)) <= rules.ExtraToolUses - cost
            : stack.Collectible.GetRemainingDurability(stack) >= cost);

    internal static void Wear(IServerPlayer player, ItemSlot slot, int amount, MapRules rules)
    {
        var stack = slot.Itemstack!;
        if (stack.Collectible.GetMaxDurability(stack) > 1)
        {
            stack.Collectible.DamageItem(player.Entity.World, player.Entity, slot, amount);
            return;
        }
        if (player.WorldData.CurrentGameMode == EnumGameMode.Creative) return;
        int used = Math.Max(0, stack.Attributes.GetInt(UsedInk)) + amount;
        if (used >= rules.ExtraToolUses) slot.TakeOut(1);
        else stack.Attributes.SetInt(UsedInk, used);
        slot.MarkDirty();
    }
}

// A single-player game shares ItemMap methods between two sides in the same process.
internal static class ItemHooks
{
    private const string PatchId = ImmersiveMapsApiSystem.Id + ".items";
    private static readonly object Sync = new();
    private static int users;
    internal static MapRules ServerRules => ImmersiveMapsApiSystem.Authority?.Policy ?? new MapRules();
    internal static MapRules Rules(EnumAppSide side) => side == EnumAppSide.Server ? ServerRules : MapClient.Policy;

    internal static void Acquire()
    {
        lock (Sync)
        {
            if (users++ > 0) return;
            var harmony = new Harmony(PatchId);
            void Hook(string method, string prefix) => harmony.Patch(AccessTools.Method(typeof(ItemMap), method),
                prefix: new HarmonyMethod(typeof(ItemHooks), prefix));
            try
            {
                Hook(nameof(ItemMap.CanDraw), nameof(CanDraw));
                Hook(nameof(ItemMap.OnHeldIdle), nameof(Idle));
                Hook(nameof(ItemMap.OnHeldInteractStart), nameof(Interact));
                Hook("CanRedraw", nameof(Redraw));
                Hook("DrawStroke", nameof(Stroke));
            }
            catch { users = 0; harmony.UnpatchAll(PatchId); throw; }
        }
    }

    internal static void Release()
    {
        lock (Sync) if (--users == 0) new Harmony(PatchId).UnpatchAll(PatchId);
    }

    private static bool CanDraw(ICoreAPI ___api, ItemSlot? offhandSlot, ref bool __result)
    {
        var policy = Rules(___api.Side);
        __result = Tools.Resolve(offhandSlot, policy) != null;
        return false;
    }

    private static bool Idle(ItemMap __instance, ItemSlot slot, EntityAgent byEntity)
    {
        if (byEntity.World.Side != EnumAppSide.Server) return true;
        if (__instance.IsTemporal) return ServerRules.AllowTemporalMaps;
        return !ServerRules.RequireFirstStroke || slot.Itemstack is { } sheet && Sheets.Ready(sheet);
    }

    private static bool Redraw(ItemStack map, ref bool __result)
    {
        if (!Sheets.IsStitched(map) && !map.TempAttributes.GetBool("immaHandling")
            && !MapDrawingDocument.Has(map.Attributes)) return true;
        __result = false;
        return false;
    }

    private static bool Interact(ItemMap __instance, ItemSlot slot, EntityAgent byEntity, BlockSelection? blockSel,
        bool firstEvent, ref EnumHandHandling handling)
    {
        if (slot.Itemstack is not { } sheet || byEntity is not EntityPlayer player) return true;
        var policy = Rules(byEntity.World.Side);
        if (__instance.IsTemporal && !policy.AllowTemporalMaps)
        {
            handling = EnumHandHandling.PreventDefaultAction;
            return false;
        }
        if (Sheets.IsStitched(sheet)) return true;
        if (firstEvent) sheet.TempAttributes.RemoveAttribute("immaHandling");
        bool blank = Sheets.IsBlank(sheet);
        if (!__instance.IsTemporal && (blank || RecordedPaperMap.IsPaperMap(sheet) && Sheets.Ready(sheet))
            && (player.Controls.CtrlKey || !blank && player.Controls.ShiftKey && blockSel?.Position != null
                && byEntity.World.BlockAccessor.GetBlockEntity(blockSel.Position) is BlockEntityMountedMap))
        {
            sheet.TempAttributes.SetBool("immaHandling", true);
            handling = EnumHandHandling.PreventDefault;
            if (policy.AllowMounting && firstEvent && player.Player is IServerPlayer server && server.InventoryManager.ActiveHotbarSlot == slot)
            {
                if (player.Controls.CtrlKey) PaperPlacement.Attach(slot, byEntity, blockSel);
                else if (policy.AllowCopy && blockSel != null) PaperPrint.Copy(server, slot, blockSel);
            }
            return false;
        }
        // A short click and a held stroke both use the same server edit. The native step starts at
        // 0.1s and would otherwise charge again for stroke #1 or miss a short click entirely.
        var offhand = player.Player?.InventoryManager.OffhandHotbarSlot ?? player.LeftHandItemSlot;
        if (!__instance.IsTemporal && (blank || Sheets.Ready(sheet)) && !MapAttributes.IsLocked(sheet.Attributes)
            && __instance.CanDraw(offhand))
        {
            handling = EnumHandHandling.PreventDefault;
            if (firstEvent)
            {
                sheet.TempAttributes.SetInt("immersivemaps-strokes", 1);
                Stroke(sheet, byEntity);
            }
            return false;
        }
        if (blank)
        {
            handling = EnumHandHandling.PreventDefault;
            if (firstEvent && player.Player is IServerPlayer user)
                user.SendIngameError("imma-blank", Vintagestory.API.Config.Lang.GetL(user.LanguageCode, "immersivemapsapi:ui.blank-map-help"));
            return false;
        }
        if (Sheets.Ready(sheet) && offhand is { Empty: true }
            && player.Player is IClientPlayer client && client == ImmersiveMapsApiSystem.Local?.Api.World.Player
            && MapClient.Settings.RightClickOpensList && !player.Controls.ShiftKey && !player.Controls.CtrlKey)
        {
            if (firstEvent) ImmersiveMapsApiSystem.Local.OpenWaypoints();
            handling = EnumHandHandling.PreventDefault;
            return false;
        }
        return true;
    }

    private static bool Stroke(ItemStack map, EntityAgent byEntity)
    {
        if (byEntity is not EntityPlayer { Player: IServerPlayer player, Alive: true }
            || byEntity.World.Side != EnumAppSide.Server || MapAttributes.IsLocked(map.Attributes)
            || Sheets.IsStitched(map)) return false;
        if (player.InventoryManager.ActiveHotbarSlot?.Itemstack == map)
            ImmersiveMapsApiSystem.Authority?.Redraw(player);
        return false;
    }
}
