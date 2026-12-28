using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;

namespace ImmersiveMapsAPI;

// A read-only viewing table over actual hotbar items. Native textures are shared with the held maps.
internal sealed class Atlas : GuiDialog
{
    private readonly IReadOnlyList<AtlasPage> pages;
    private int index;
    public override string ToggleKeyCombinationCode => null!;
    public override bool UnregisterOnClose => true;

    internal Atlas(ICoreClientAPI api, IReadOnlyList<AtlasPage> pages) : base(api)
    {
        this.pages = pages;
        index = Math.Max(0, pages.ToList().FindIndex(p => p.Slot == capi.World.Player.InventoryManager.ActiveHotbarSlotNumber));
        Compose();
    }

    private void Compose()
    {
        var page = pages[index];
        var stack = capi.World.Player.InventoryManager.GetHotbarItemstack(page.Slot);
        if (RecordedPaperMap.Describe(stack) is not { } paper || Sheets.Revision(stack!) != page.Map.Revision)
        { TryClose(); return; }
        double side = Math.Clamp(Math.Min(capi.Render.FrameWidth, capi.Render.FrameHeight) / Math.Max(.25, RuntimeEnv.GUIScale) - 170, 260, 790);
        const double buttonWidth = 96;
        var canvas = new MapDrawingCanvas(capi, ElementBounds.Fixed(16, 42, side, side), stack!, new(paper), null);
        var old = SingleComposer;
        var composer = capi.Gui.CreateCompo("imma-atlas", ElementBounds.Fixed(0, 0, side + 32, side + 104)
            .WithAlignment(EnumDialogArea.CenterMiddle))
            .AddShadedDialogBG(ElementBounds.Fill)
            .AddDialogTitleBar(stack!.GetName(), () => TryClose())
            .AddInteractiveElement(canvas, "page")
            .AddSmallButton(Lang.Get("immersivemapsapi:ui.map-draw-prev"), () => Move(-1),
                ElementBounds.Fixed(16, side + 55, buttonWidth, 30))
            .AddStaticText($"{index + 1}/{pages.Count}", CairoFont.WhiteSmallText(), EnumTextOrientation.Center,
                ElementBounds.Fixed(16 + buttonWidth, side + 60, side - 2 * buttonWidth, 30))
            .AddSmallButton(Lang.Get("immersivemapsapi:ui.map-draw-next"), () => Move(1),
                ElementBounds.Fixed(16 + side - buttonWidth, side + 55, buttonWidth, 30));
        SingleComposer = composer.Compose();
        old?.Dispose();
    }

    private bool Move(int by)
    {
        if (pages.Count > 1)
        {
            index = (index + by + pages.Count) % pages.Count;
            Compose();
        }
        return true;
    }
}
