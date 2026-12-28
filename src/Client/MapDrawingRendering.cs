using Cairo;
using HarmonyLib;
using System.Collections;
using System.Runtime.CompilerServices;
using Vintagestory.API.Client;
using Vintagestory.API.Common;

namespace ImmersiveMapsAPI;

// State belongs to the native renderer. Its normal expiry also releases our GPU overlay.
internal static class MapDrawingRendering
{
    private sealed class DrawingState
    {
        internal ItemStack Stack = null!;
        internal byte[] Drawing = [];
        internal string MarkerScales = "";
        internal double IconScale, FontScale;
        internal int LayerVersion = -1;
        internal long NextLayerRefresh;
        internal bool Layers;
    }
    private static readonly ConditionalWeakTable<object, DrawingState> States = new();
    internal static void Install(Harmony harmony)
    {
        void Patch(string type, string method, string patch, bool prefix = false)
        {
            var target = AccessTools.Method(AccessTools.TypeByName("ImmersiveMaps.Rendering." + type), method);
            var hook = new HarmonyMethod(typeof(MapDrawingRendering), patch);
            harmony.Patch(target, prefix: prefix ? hook : null, postfix: prefix ? null : hook);
        }
        Patch("MapRenderSystem", "GetOrCreateState", nameof(Attach));
        Patch("MapRenderState", "SetWaypointData", nameof(Changed));
        Patch("MapPainter", "PaintWaypointLayer", nameof(Paint), true);
    }
    private static void Attach(ItemStack stack, object __result)
    {
        States.GetOrCreateValue(__result).Stack = stack;
    }
    private static void Changed(object __instance, ref bool __result)
    {
        if (!States.TryGetValue(__instance, out var info)) return;
        var drawing = MapDrawingDocument.Bytes(info.Stack.Attributes) ?? [];
        string scales = MapMarkerScales.Json(info.Stack);
        var settings = MapClient.Settings;
        var client = ImmersiveMapsApiSystem.Local;
        bool layers = client != null && client.OverlaysVisible
            && ReferenceEquals(info.Stack, client.Api.World.Player?.InventoryManager.ActiveHotbarSlot?.Itemstack)
            && info.Stack.Item is ImmersiveMaps.Items.ItemMap { IsTemporal: false };
        long now = layers ? client!.Api.World.ElapsedMilliseconds : 0;
        bool refresh = layers && info.LayerVersion != client!.LayerVersion && now >= info.NextLayerRefresh;
        if (!refresh && info.Layers == layers && info.IconScale == settings.IconScale && info.FontScale == settings.FontScale
            && info.MarkerScales == scales && (drawing == info.Drawing || drawing.AsSpan().SequenceEqual(info.Drawing))) return;
        info.LayerVersion = client?.LayerVersion ?? 0;
        info.NextLayerRefresh = now + 250;
        info.Layers = layers;
        info.Drawing = drawing;
        info.MarkerScales = scales;
        info.IconScale = settings.IconScale;
        info.FontScale = settings.FontScale;
        __result = true;
    }

    // Project off-sheet pins onto the paper edge along their rotated bearing.
    internal static bool PlaceMarker(ref double x, ref double z, double half, bool pinned)
    {
        double distance = Math.Max(Math.Abs(x), Math.Abs(z));
        if (distance <= half) return true;
        if (!pinned) return false;
        double scale = half / distance;
        x *= scale;
        z *= scale;
        return true;
    }

    private static bool Paint(object __instance, object state, object template, int mapSize, int mapX, int mapZ, float rotation, long nowMs)
    {
        if (!States.TryGetValue(state, out var info)) return true;
        // Keep the native painter for unmodified sheets, including its pin handling.
        if (!info.Layers && info.Drawing.Length == 0 && string.IsNullOrEmpty(info.MarkerScales) && info.IconScale == 1 && info.FontScale == 1) return true;
        var api = (ICoreClientAPI)__instance.GetType().GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Single(f => typeof(ICoreClientAPI).IsAssignableFrom(f.FieldType)).GetValue(__instance)!;
        var glyphs = __instance.GetType().GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Single(f => f.FieldType.Name == "WaypointGlyphCache").GetValue(__instance);
        var target = (FrameBufferRef)ImmersiveMapCompatibility.Property(state, "WaypointFramebuffer")!;
        var texture = (LoadedTexture)ImmersiveMapCompatibility.Property(state, "WaypointTexture")!;
        var border = (LoadedTexture)ImmersiveMapCompatibility.Property(template, "BorderTexture")!;
        api.Render.RenderTextureIntoFrameBuffer(0, border, 0, 0, border.Width, border.Height, target, 0, 0, -1);
        api.Render.GlToggleBlend(true);
        double blocks = 96 * (mapSize - 2), ratio = texture.Width / blocks;
        double cos = Math.Cos(rotation), sin = Math.Sin(rotation);
        var scales = MapMarkerScales.Read(info.Stack);
        var getIcon = glyphs == null ? null : AccessTools.Method(glyphs.GetType(), "GetIcon", [typeof(string), typeof(int)]);
        var getLabel = glyphs == null ? null : AccessTools.Method(glyphs.GetType(), "GetLabel");
        foreach (ImmersiveMaps.Waypoints.Waypoint marker in ((IDictionary)ImmersiveMapCompatibility.Property(state, "Waypoints")!).Values)
        {
            double dx = (double)marker.X - mapX, dz = (double)marker.Z - mapZ;
            double x = cos * dx + sin * dz;
            double z = -sin * dx + cos * dz;
            if (!PlaceMarker(ref x, ref z, blocks / 2, marker.Pinned)) continue;
            if (glyphs == null) continue;
            var icon = (LoadedTexture?)getIcon!.Invoke(glyphs, [marker.Icon, marker.Color]);
            if (icon == null) continue;
            double scale = MapClient.Settings.IconScale * scales.GetValueOrDefault(marker.Id, 1);
            double width = icon.Width * scale, height = icon.Height * scale;
            double px = texture.Width / 2d + x * ratio, py = texture.Height / 2d + z * ratio;
            Blit(api, icon, target, px - width / 2, py - height / 2, scale);
            if (!string.IsNullOrWhiteSpace(marker.Name))
            {
                var label = (LoadedTexture)getLabel!.Invoke(glyphs, [marker.Name, nowMs])!;
                double font = MapClient.Settings.FontScale;
                Blit(api, label, target, px - label.Width * font / 2, py + height / 6, font);
            }
        }
        if ((info.Layers || info.Drawing.Length != 0) && RecordedPaperMap.Describe(info.Stack) is { } map)
        {
            try
            {
                using var surface = new ImageSurface(Format.Argb32, texture.Width, texture.Height);
                using (var ctx = new Context(surface))
                {
                    ctx.Translate(texture.Width / 2d, texture.Height / 2d);
                    ctx.Scale(ratio, ratio);
                    ctx.Rotate(-rotation);
                    ctx.Translate(map.CenterX - mapX, map.CenterZ - mapZ);
                    if (info.Layers && ImmersiveMapsApiSystem.Local is { } local)
                    {
                        foreach (var cells in local.Layers.Values)
                        {
                            foreach (var cell in cells)
                            {
                                if (!cell.Intersects(map)) continue;
                                PaintCell(ctx, cell, cell.X - (double)map.CenterX, cell.Z - (double)map.CenterZ);
                            }
                        }
                    }
                    if (info.Drawing.Length > 0)
                    {
                        var doc = MapDrawingDocument.Read(info.Stack, map);
                        ctx.Rotate(map.Rotation);
                        ctx.Translate(-map.MapWidth / 2d, -map.MapWidth / 2d);
                        Draw(ctx, doc, new(map), map.MapWidth, map.MapWidth);
                    }
                }
                var overlay = new LoadedTexture(api);
                try
                {
                    api.Gui.LoadOrUpdateCairoTexture(surface, false, ref overlay);
                    overlay.Width = texture.Width; overlay.Height = texture.Height;
                    Blit(api, overlay, target, 0, 0, 1);
                }
                finally { overlay.Dispose(); }
            }
            catch (Exception ex) when (ex is InvalidDataException or ArgumentOutOfRangeException)
            { api.Logger.Warning("Invalid paper drawing ignored: {0}", ex.Message); }
        }
        api.Render.BindTexture2d(texture.TextureId); api.Render.GlGenerateTex2DMipmaps();
        return false;
    }
    internal static void PaintCell(Context ctx, OverlayCell cell, double x, double z)
    {
        uint c = (uint)cell.Argb;
        double alpha = Math.Min(.65, (c >> 24) / 255d);
        if (alpha == 0) return;
        double r = ((c >> 16) & 255) / 255d, g = ((c >> 8) & 255) / 255d, b = (c & 255) / 255d;
        ctx.SetSourceRGBA(r, g, b, alpha);
        ctx.Rectangle(x, z, cell.Width, cell.Height);
        ctx.Fill();
    }

    private static void Blit(ICoreClientAPI api, LoadedTexture source, FrameBufferRef target, double x, double y, double scale)
    {
        // The native blitter uses texture dimensions for both UVs and destination size.
        // Temporarily changing only metadata scales the complete texture, without copying GPU data.
        int w = source.Width, h = source.Height;
        try
        {
            source.Width = Math.Max(1, (int)Math.Round(w * scale)); source.Height = Math.Max(1, (int)Math.Round(h * scale));
            api.Render.RenderTextureIntoFrameBuffer(0, source, 0, 0, source.Width, source.Height, target, (float)x, (float)y);
        }
        finally { source.Width = w; source.Height = h; }
    }
    internal static void Draw(Context ctx, MapDrawingDocument doc, MapDrawingProjection projection, double width, double height,
        IReadOnlyList<MapDrawingFaces.Point>? stroke = null, List<List<MapDrawingFaces.Point>>? knownFaces = null)
    {
        double sx = width / projection.Size, sy = height / projection.Size;
        var faces = knownFaces ?? projection.Faces(doc);
        var named = doc.Areas.GroupBy(a => projection.Cell(a.Seed.X, a.Seed.Z)).ToDictionary(g => g.Key, g => g.First());
        void Line(IReadOnlyList<MapDrawingFaces.Point> pts, bool live, int color = unchecked((int)0xffd8a44a))
        {
            if (pts.Count < 2) return;
            uint rgb = (uint)color; ctx.SetSourceRGBA(live ? 1 : ((rgb >> 16) & 255) / 255d, live ? 1 : ((rgb >> 8) & 255) / 255d, live ? 1 : (rgb & 255) / 255d, 1); ctx.LineWidth = Math.Max(1.3, width / projection.Size);
            ctx.MoveTo((pts[0].X + .5) * sx, (pts[0].Z + .5) * sy);
            foreach (var p in pts.Skip(1)) ctx.LineTo((p.X + .5) * sx, (p.Z + .5) * sy);
            ctx.Stroke();
        }
        // Walk each enclosed cell once. Only look up neighbours for cells on the actual stroke.
        int stride = projection.Size;
        var colors = new int[stride * stride];
        var labels = new List<(MapDrawingArea Area, MapDrawingFaces.Point Center)>();
        foreach (var face in faces)
        {
            MapDrawingArea? area = null;
            foreach (var cell in face) if (named.TryGetValue(cell, out area)) break;
            if (area == null) continue;
            labels.Add((area, MapDrawingFaces.Center(face)));
            foreach (var cell in face) colors[cell.Z * stride + cell.X] = area.Color;
        }
        int Color(MapDrawingFaces.Point cell)
        {
            for (int dz = -1; dz <= 1; dz++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    int x = cell.X + dx, z = cell.Z + dz;
                    if ((uint)x >= stride || (uint)z >= stride) continue;
                    int color = colors[z * stride + x];
                    if (color != 0) return color;
                }
            return unchecked((int)0xffd8a44a);
        }
        foreach (var line in doc.Lines)
        {
            var pts = line.Points.Select(p => projection.Cell(p.X, p.Z)).ToArray();
            for (int i = 1; i < pts.Length; i++)
            {
                var a = pts[i - 1]; var b = pts[i]; int steps = Math.Max(Math.Abs(b.X - a.X), Math.Abs(b.Z - a.Z));
                if (steps == 0) continue;
                var previous = a;
                for (int n = 1; n <= steps; n++)
                {
                    var next = new MapDrawingFaces.Point(a.X + (b.X - a.X) * n / steps, a.Z + (b.Z - a.Z) * n / steps);
                    Line([previous, next], false, Color(next)); previous = next;
                }
            }
        }
        if (stroke != null) Line(stroke, true);
        foreach (var (area, center) in labels)
        {
            CairoFont.WhiteSmallText().SetupContext(ctx);
            ctx.SetFontSize(14 * MapClient.Settings.FontScale * width / 410d);
            var ext = ctx.TextExtents(area.Name);
            double x = Math.Clamp((center.X + .5) * sx - ext.Width / 2 - ext.XBearing, 0, Math.Max(0, width - ext.Width));
            double y = Math.Clamp((center.Z + .5) * sy - ext.Height / 2 - ext.YBearing, ext.Height, height);
            ctx.MoveTo(x, y); ctx.TextPath(area.Name); ctx.SetSourceRGBA(0, 0, 0, .9); ctx.LineWidth = 3; ctx.StrokePreserve();
            uint rgb = (uint)area.Color; ctx.SetSourceRGB(((rgb >> 16) & 255) / 255d, ((rgb >> 8) & 255) / 255d, (rgb & 255) / 255d); ctx.Fill();
        }
    }
}
