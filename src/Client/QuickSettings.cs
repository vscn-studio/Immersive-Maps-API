using Vintagestory.API.Client;
using Vintagestory.API.Config;

namespace ImmersiveMapsAPI;

internal sealed class QuickSettings : GuiDialog
{
    public override string ToggleKeyCombinationCode => null!;
    public override bool UnregisterOnClose => true;
    private static string L(string key) => Lang.Get("immersivemapsapi:ui." + key);

    internal QuickSettings(MapClient owner) : base(owner.Api)
    {
        var p = owner.Preferences;
        var r = owner.Rules;
        var gui = capi.Gui.CreateCompo("imma-quick", ElementBounds.Fixed(0, 0, 602, 456).WithAlignment(EnumDialogArea.CenterMiddle))
            .AddShadedDialogBG(ElementBounds.Fill).AddDialogTitleBar(L("quick"), () => TryClose());
        var inputs = new List<(string Key, double Value)>();
        int numberRow = 0;
        void Number(string id, double initial, bool available = true)
        {
            if (!available) return;
            double y = 50 + numberRow++ * 38;
            gui.AddStaticText(L(id), CairoFont.WhiteSmallText(), ElementBounds.Fixed(18, y + 4, 177, 30))
                .AddTextInput(ElementBounds.Fixed(197, y, 72, 29), _ => { }, CairoFont.TextInput(), id);
            inputs.Add((id, initial));
        }
        int toggleRow = 0;
        void Toggle(string id, bool value, bool available)
        {
            if (!available) return;
            double y = 50 + toggleRow++ * 33;
            gui.AddInteractiveElement(new GuiElementSwitch(capi, _ => { }, ElementBounds.Fixed(306, y, 24, 24), 24) { On = value }, id);
            gui.AddStaticText(L(id), CairoFont.WhiteSmallText(), ElementBounds.Fixed(340, y + 1, 250, 28));
        }
        bool On(string key, bool fallback) => (SingleComposer.GetElement(key) as GuiElementSwitch)?.On ?? fallback;
        bool Value(string key, double min, double max, out double value)
            => double.TryParse(SingleComposer.GetTextInput(key).GetText(), out value) && double.IsFinite(value) && value >= min && value <= max;

        Number("map-scale", p.IconScale);
        Number("map-font-scale", p.FontScale);
        Number("player-scale", p.PlayerScale, r.AllowPlayerMarker);
        Number("zoom", p.HandZoom, r.AllowMapZoom);
        Number("height", p.HandHeight, r.AllowMapZoom);
        Number("mounted-range", p.MountedRange, r.AllowMounting);
        Number("mounted-brightness", p.MountedBrightness, r.AllowMounting);
        Toggle("strip", p.Navigation, r.AllowNavigation);
        Toggle("distance", p.Distances, r.ShowDistances && r.AllowNavigation);
        Toggle("player", p.PlayerMarker, r.AllowPlayerMarker);
        Toggle("outside", p.OutsideWarning, r.AllowPlayerMarker);
        Toggle("right", p.RightClickOpensList, true);
        Toggle("north", p.NorthUp, r.AllowNorthUp);
        Toggle("hide", p.HideCoordinates, r.IsAdmin && !r.HideCoordinates);
        Toggle("auto", p.AutoUpdate, r.IsAdmin && r.AllowAutoUpdate);
        Toggle("prospect", p.AutoProspecting, r.IsAdmin && r.AllowAutoProspecting && r.AllowProspecting);
        Toggle("overlays", p.ShowOverlays, r.AllowOverlays);

        bool Save()
        {
            double marker = p.PlayerScale, zoom = p.HandZoom, height = p.HandHeight;
            int range = p.MountedRange, brightness = p.MountedBrightness;
            if (!Value("map-scale", .5, 3, out double icon) || !Value("map-font-scale", .5, 3, out double font)
                || r.AllowPlayerMarker && !Value("player-scale", .5, 3, out marker)
                || r.AllowMapZoom && (!Value("zoom", .7, 1.6, out zoom) || !Value("height", -1, 1, out height))
                || r.AllowMounting && (!int.TryParse(SingleComposer.GetTextInput("mounted-range").GetText(), out range)
                    || range is < 8 or > 64)
                || r.AllowMounting && (!int.TryParse(SingleComposer.GetTextInput("mounted-brightness").GetText(), out brightness)
                    || brightness is < 0 or > 96))
            { capi.ShowChatMessage(L("limits")); return false; }
            owner.Save(p with
            {
                IconScale = icon, FontScale = font, PlayerScale = marker, HandZoom = zoom, HandHeight = height,
                MountedRange = range, MountedBrightness = brightness,
                Navigation = On("strip", p.Navigation), Distances = On("distance", p.Distances),
                PlayerMarker = On("player", p.PlayerMarker), OutsideWarning = On("outside", p.OutsideWarning),
                RightClickOpensList = On("right", p.RightClickOpensList), NorthUp = On("north", p.NorthUp),
                HideCoordinates = On("hide", p.HideCoordinates), AutoUpdate = On("auto", p.AutoUpdate),
                AutoProspecting = On("prospect", p.AutoProspecting), ShowOverlays = On("overlays", p.ShowOverlays)
            });
            return TryClose();
        }

        gui.AddStaticText(L("limits"), CairoFont.WhiteSmallText(), ElementBounds.Fixed(18, 313, 280, 64))
            .AddStaticText(L("locked"), CairoFont.WhiteSmallText(), ElementBounds.Fixed(18, 380, 565, 26))
            .AddSmallButton(L("list"), () => { if (owner.OpenWaypoints()) return TryClose(); capi.ShowChatMessage(L("held")); return false; }, ElementBounds.Fixed(14, 410, 99, 30))
            .AddSmallButton(L("map-draw-range"), () => { if (owner.OpenDrawing()) return TryClose(); capi.ShowChatMessage(L("draw-help")); return false; }, ElementBounds.Fixed(119, 410, 126, 30))
            .AddSmallButton(L("atlas"), () => { if (owner.OpenAtlas()) return TryClose(); capi.ShowChatMessage(L("atlas-help")); return false; }, ElementBounds.Fixed(251, 410, 100, 30))
            .AddSmallButton(Lang.Get("Cancel"), () => TryClose(), ElementBounds.Fixed(361, 410, 105, 30))
            .AddSmallButton(Lang.Get("Save"), Save, ElementBounds.Fixed(476, 410, 107, 30));
        SingleComposer = gui.Compose();
        foreach (var (key, value) in inputs) SingleComposer.GetTextInput(key).SetValue(value.ToString("0.##"));
    }
}
