using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Server;

namespace ImmersiveMapsAPI;

internal static class PaperPlacement
{
    internal static void Attach(ItemSlot slot, EntityAgent byEntity, BlockSelection? blockSel)
    {
        if (!ItemHooks.ServerRules.AllowMounting || byEntity is not EntityPlayer { Alive: true, Player: IServerPlayer player }
            || slot != player.InventoryManager.ActiveHotbarSlot || !byEntity.Controls.CtrlKey
            || byEntity.World.Side != EnumAppSide.Server || slot.Itemstack is not { StackSize: 1 } paper) return;
        var world = byEntity.World;
        string material = paper.Item.LastCodePart();
        if (blockSel?.Position == null || blockSel.Face == null || blockSel.HitPosition == null)
        {
            player.SendIngameError("blankmap", Lang.GetL(player.LanguageCode, "immersivemapsapi:ui.blank-map-help"));
            return;
        }
        var placement = blockSel.Clone();
        if (Sheets.IsBlank(paper) && MountedPaper.Find(world.BlockAccessor, blockSel) is { Drawing: null } neighbor)
            placement = neighbor.Extend(blockSel, material == "papyrus" ? 12 : 16);
        else if (!placement.DidOffset) placement.Position.Add(placement.Face);
        placement.DidOffset = true;
        string failure = "";
        if (world.GetBlock(new AssetLocation("immersivemapsapi", "mountedmap-" + material)) is not BlockMountedMap block
            || !block.TryPlaceBlock(world, player, paper, placement, ref failure))
        {
            player.SendIngameError("blankmap-place", Lang.GetL(player.LanguageCode, "immersivemapsapi:ui.blank-map-place-failed"));
            return;
        }
        if (player.WorldData.CurrentGameMode != EnumGameMode.Creative)
        {
            slot.TakeOut(1);
            slot.MarkDirty();
        }
    }
}
