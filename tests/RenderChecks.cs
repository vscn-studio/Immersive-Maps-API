using System.Collections;
using HarmonyLib;
using ImmersiveMaps.Items;
using ImmersiveMaps.Rendering;
using ImmersiveMapsAPI;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Datastructures;

internal static class RenderChecks
{
    internal static void OverlayPixels(Action<bool, string> check)
    {
        using var surface = new Cairo.ImageSurface(Cairo.Format.Argb32, 32, 32);
        using var context = new Cairo.Context(surface);
        var cell = new OverlayCell(0, 0, 0, 32, 32, 0x4269b34c);
        MapDrawingRendering.PaintCell(context, cell with { Argb = 0 }, 0, 0);
        surface.Flush();
        check(surface.Data.All(b => b == 0), "transparent overlay has no tinted pixels");
        MapDrawingRendering.PaintCell(context, cell, 0, 0);
        surface.Flush();
        var pixels = surface.Data;
        byte Alpha(int x, int y) => pixels[y * surface.Stride + x * 4 + 3];
        check(Alpha(0, 0) == 66 && Alpha(31, 31) == 66 && Alpha(16, 16) == 66, "third-party rectangle coverage unchanged");
    }

    private sealed class Buffer : MeshRef
    {
        public override bool Initialized => !Disposed;
    }

    // Use the actual 1.2.1 item/render path without creating a GL context.
    internal static void Run(Action<bool, string> check)
    {
        var native = new MapRenderSystem();
        var item = new ItemMap { Code = new("immersivemaps:map-papyrus"), ItemId = 6 };
        var stack = new ItemStack(item);
        var world = Stub.Make<IClientWorldAccessor>((m, _) => m == "get_ElapsedMilliseconds" ? 100L : null);
        var events = Stub.Make<IClientEventAPI>((_, _) => null);
        var loader = Stub.Make<IModLoader>((m, _) => m == "GetModSystem" ? native : null);
        var gui = Stub.Make<IGuiAPI>((_, _) => null);
        var render = Stub.Make<IRenderAPI>((m, _) => m == "UploadMesh" ? new Buffer() : null);
        var api = Stub.Make<ICoreClientAPI>((m, _) => m switch
        {
            "get_World" => world, "get_Event" => events, "get_ModLoader" => loader,
            "get_Render" => render, "get_Gui" => gui, "get_Side" => EnumAppSide.Client, _ => null
        });
        using var local = new MapClient(api);
        AccessTools.Field(typeof(MapRenderSystem), "_capi").SetValue(native, api);
        AccessTools.Field(typeof(ItemMap), "_renderSystem").SetValue(item, native);
        var templates = (IDictionary)AccessTools.Field(typeof(MapRenderSystem), "_templates").GetValue(native)!;
        var types = templates.GetType().GenericTypeArguments;
        var key = Activator.CreateInstance(types[0], item.MapBorderTexture, item.MapBackTexture, item.MapSize)!;
        var template = Activator.CreateInstance(types[1])!;
        var back = new Buffer();
        void Set(string name, object value) => AccessTools.Property(types[1], name).SetValue(template, value);
        Set("BackMesh", back);
        Set("BlankTerrainTexture", new LoadedTexture(api, 11, 480, 480));
        Set("BorderTexture", new LoadedTexture(api, 12, 1024, 1024));
        Set("BackTexture", new LoadedTexture(api, 13, 32, 32));
        templates.Add(key, template);
        var instance = AccessTools.Property(typeof(ImmersiveMapsApiSystem), "Local");
        instance.SetValue(null, local);
        try
        {
            var states = (IDictionary)AccessTools.Field(typeof(MapRenderSystem), "_states").GetValue(native)!;
            var info = new ItemRenderInfo();
            void Draw() => item.OnBeforeRender(api, stack, EnumItemRenderTarget.HandTp, ref info);
            Draw();
            var blank = info.ModelRef;
            check(states.Count == 0 && blank.textureids.SequenceEqual(new[] { 11, 12, 13 }) && blank.meshrefs[2] == back,
                "native blank template without terrain request");
            Draw();
            check(info.ModelRef == blank, "blank paper reuses template");
            stack.Attributes.SetBlockPos("mapPosition", new BlockPos(112, 43, 108, 0));
            stack.Attributes.SetFloat("mapRotation", .2f);
            stack.Attributes.SetInt(Sheets.TerrainVersion, 1);
            info = new ItemRenderInfo();
            Draw();
            var state = states.Values.Cast<object>().Single();
            check(info.ModelRef != blank && ImmersiveMapCompatibility.Property(state, "RequestedX") is 112
                && ImmersiveMapCompatibility.Property(state, "RequestedZ") is 108, "initialized paper switches to native terrain");
            var dirty = AccessTools.Field(state.GetType(), "_terrainDirty");
            dirty.SetValue(state, false);
            Draw();
            check(dirty.GetValue(state) is false, "stable terrain stays clean");
            stack.Attributes.SetInt(Sheets.TerrainVersion, 2);
            Draw();
            check(dirty.GetValue(state) is true && states.Count == 1, "right-click at same coordinates requests native repaint");
            local.Blanks.Dispose();
            check(blank.meshrefs[0].Disposed && blank.meshrefs[1].Disposed && !back.Disposed, "blank cleanup preserves native shared back");
        }
        finally { instance.SetValue(null, null); native.Dispose(); }
    }
}
