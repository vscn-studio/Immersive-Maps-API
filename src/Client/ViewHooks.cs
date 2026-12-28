using System.Runtime.CompilerServices;
using HarmonyLib;
using ImmersiveMaps.Items;
using ImmersiveMaps.Rendering;
using ImmersiveMaps.Utils;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;

namespace ImmersiveMapsAPI;

internal static class ViewHooks
{
    private sealed class View
    {
        internal ItemStack? Stack;
        internal readonly TerrainRefresh Terrain = new();
        internal int Generation = -1;
        internal MeshData? Mesh;
        internal MeshRef? Buffer;
    }
    private static readonly ConditionalWeakTable<object, View> Views = new();

    internal static void Install(Harmony harmony)
    {
        void Hook(Type type, string method, string patch, bool after = false)
        {
            var handler = new HarmonyMethod(typeof(ViewHooks), patch);
            harmony.Patch(AccessTools.Method(type, method), after ? null : handler, after ? handler : null);
        }
        Type Native(string name) => typeof(MapRenderSystem).Assembly.GetType("ImmersiveMaps.Rendering." + name, true)!;
        Hook(typeof(ItemMap), nameof(ItemMap.OnBeforeRender), nameof(Visible));
        Hook(typeof(ItemMap), nameof(ItemMap.OnBeforeRender), nameof(Transform), true);
        Hook(typeof(ItemMap), nameof(ItemMap.GetHeldItemName), nameof(BlankName), true);
        Hook(typeof(ItemMap), nameof(ItemMap.GetHeldItemInfo), nameof(DebugInfo));
        Hook(typeof(ItemMap), nameof(ItemMap.GetHeldItemInfo), nameof(Help), true);
        Hook(typeof(MapCoordinates), nameof(MapCoordinates.Describe), nameof(Describe));
        Hook(typeof(MapRenderSystem), "GetOrCreateState", nameof(Track), true);
        Hook(Native("MapRenderState"), "Request", nameof(North));
        Hook(Native("MapRenderState"), "MovePlayerMarker", nameof(RefreshMarker), true);
        Hook(Native("MapPainter"), "PlaceMarker", nameof(AdjustMarker), true);
        Hook(typeof(ImmersiveMaps.ImmersiveMapsModSystem), "RotateHeldMap", nameof(Rotate));
    }

    private static bool Visible(ItemMap __instance) => !__instance.IsTemporal || MapClient.Policy.AllowTemporalMaps;
    private static void DebugInfo(ref bool withDebugInfo)
    {
        if (MapClient.HideCoordinates) withDebugInfo = false;
    }
    private static bool Describe(IWorldAccessor world, ref string __result)
    {
        if (world.Side != EnumAppSide.Client || !MapClient.HideCoordinates) return true;
        __result = "";
        return false;
    }
    private static void BlankName(ItemStack itemStack, ref string __result)
    {
        if (Sheets.IsBlank(itemStack) && MapAttributes.GetName(itemStack.Attributes) == null)
            __result = Lang.Get("immersivemapsapi:item-blankmap-" + itemStack.Item.LastCodePart());
    }

    private static void Help(ItemSlot inSlot, System.Text.StringBuilder dsc, IWorldAccessor world)
    {
        if (world.Side != EnumAppSide.Client) return;
        if (Sheets.IsBlank(inSlot?.Itemstack)) dsc.AppendLine(Lang.Get("immersivemapsapi:ui.blank-map-help"));
        else if (MapClient.Policy.AllowMounting && RecordedPaperMap.Describe(inSlot?.Itemstack) != null)
            dsc.AppendLine(Lang.Get("immersivemapsapi:ui.map-mount-help"));
    }

    private static bool Rotate()
    {
        var stack = ImmersiveMapsApiSystem.Local?.Api.World.Player?.InventoryManager.ActiveHotbarSlot?.Itemstack;
        return stack?.Item is not ItemMap || (!MapAttributes.IsLocked(stack.Attributes)
            && !MapDrawingDocument.Has(stack.Attributes)
            && !(MapClient.Policy.AllowNorthUp && MapClient.Settings.NorthUp));
    }

    private static bool Held(ItemStack? stack)
    {
        var manager = ImmersiveMapsApiSystem.Local?.Api.World.Player?.InventoryManager;
        return stack != null && (manager?.ActiveHotbarSlot?.Itemstack == stack || manager?.OffhandHotbarSlot?.Itemstack == stack);
    }

    private static void Transform(ItemStack itemstack, EnumItemRenderTarget target, ref ItemRenderInfo renderinfo)
    {
        if (target != EnumItemRenderTarget.Gui && ImmersiveMapsApiSystem.Local is { } local && Sheets.IsBlank(itemstack))
            local.Blanks.Show(local.Api, (ItemMap)itemstack.Item, ref renderinfo);
        var settings = MapClient.Settings;
        if (!MapClient.Policy.AllowMapZoom || (settings.HandZoom == 1 && settings.HandHeight == 0)
            || target is EnumItemRenderTarget.Gui or EnumItemRenderTarget.Ground || renderinfo.Transform == null || !Held(itemstack)) return;
        var tf = renderinfo.Transform.Clone();
        tf.Translation.Y += (float)settings.HandHeight;
        float zoom = (float)settings.HandZoom;
        tf.ScaleXYZ.X *= zoom;
        tf.ScaleXYZ.Y *= zoom;
        tf.ScaleXYZ.Z *= zoom;
        renderinfo.Transform = tf;
    }

    private static void Track(ItemStack stack, object __result)
    {
        var view = Views.GetOrCreateValue(__result);
        view.Stack = stack;
        if (stack.Item is ItemMap { IsTemporal: false } && ImmersiveMapsApiSystem.Local is { } local
            && view.Terrain.Due(stack.Attributes.GetInt(Sheets.TerrainVersion), local.Api.World.ElapsedMilliseconds))
            ImmersiveMapCompatibility.Call(__result, "RequestTerrainRepaint");
        PrintMesh.Observe(stack, __result);
    }
    private static void North(object __instance, ref float rotation)
    {
        if (MapClient.Policy.AllowNorthUp && MapClient.Settings.NorthUp
            && Views.TryGetValue(__instance, out var view) && Held(view.Stack)) rotation = 0;
    }

    private static void RefreshMarker(object __instance, ref bool __result)
    {
        if (!Views.TryGetValue(__instance, out var view)) return;
        int generation = ImmersiveMapsApiSystem.Local?.Generation ?? 0;
        if (view.Generation == generation) return;
        view.Generation = generation;
        __result = true;
    }

    private static void AdjustMarker(object state)
    {
        if (ImmersiveMapsApiSystem.Local is not { } client || !Views.TryGetValue(state, out var view)) return;
        bool show = MapClient.Policy.AllowPlayerMarker && MapClient.Settings.PlayerMarker;
        double scale = MapClient.Settings.PlayerScale;
        if (show && scale == 1) return;
        view.Mesh ??= (MeshData?)ImmersiveMapCompatibility.Property(state, "MarkerMesh");
        view.Buffer ??= (MeshRef?)ImmersiveMapCompatibility.Property(state, "MarkerMeshRef");
        if (view.Mesh == null || view.Buffer == null) return;
        var uv = view.Mesh.Uv;
        if (uv[0] == -1 && uv.All(u => u == -1)) return;
        if (!show) Array.Fill(uv, -1f);
        else for (int i = 0; i < uv.Length; i++) uv[i] = (float)(.5 + (uv[i] - .5) / scale);
        client.Api.Render.UpdateMesh(view.Buffer, view.Mesh);
    }
}
