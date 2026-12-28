using ImmersiveMaps.Items;
using ImmersiveMaps.Waypoints;
using Vintagestory.API.Config;
using System.Text.RegularExpressions;
using Cairo;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace ImmersiveMapsAPI;

/// <summary>
/// Draws the waypoints stored in an Immersive Maps item at the top of the game view.
/// </summary>
internal sealed class NavigationStrip : IRenderer, IDisposable
{
    private const double RenderZ = 970;
    private const double StripTop = 6;
    private const double IconSize = 24;
    private readonly ICoreClientAPI api;
    private readonly double[] camera = new double[16];
    private readonly Dictionary<(string, int), LoadedTexture> iconTextures = new();
    private readonly Dictionary<(string, int), LoadedTexture> labelTextures = new();
    private readonly Dictionary<string, AssetLocation> iconLocations = new(StringComparer.OrdinalIgnoreCase);
    private byte[]? lastBytes;
    private Waypoint[] pinned = [];
    private bool disposed;
    private bool failed;
    public NavigationStrip(ICoreClientAPI api)
    {
        this.api = api;
        LoadIconLocations();
    }

    public double RenderOrder => 0.95;
    public int RenderRange => 0;

    public void OnRenderFrame(float deltaTime, EnumRenderStage stage)
    {
        if (disposed || failed || api.HideGuis) return;
        try
        {
            RenderWaypoints();
        }
        catch (Exception exception)
        {
            failed = true;
            api.Logger.Warning("[imma] Immersive Maps waypoint strip disabled after a compatibility error: {0}", exception.Message);
        }
    }

    private void RenderWaypoints()
    {
        IClientPlayer? clientPlayer = api.World.Player;
        EntityPlayer? player = clientPlayer?.Entity;
        if (clientPlayer == null || player == null) return;
        ItemStack? map = player.RightHandItemSlot?.Itemstack;
        if (!Usable(map, MapClient.Policy)) map = player.LeftHandItemSlot?.Itemstack;
        if (map?.Item is not ItemMap item || !Usable(map, MapClient.Policy)) return;
        var policy = MapClient.Policy;
        var prefs = MapClient.Settings;
        if (policy.AllowPlayerMarker && prefs.OutsideWarning && !item.IsTemporal
            && !Sheets.Contains(map.Attributes.GetInt("mapPositionX"), map.Attributes.GetInt("mapPositionZ"),
                map.Attributes.GetFloat("mapRotation"), 96 * (item.MapSize - 2), player.Pos.X, player.Pos.Z))
        {
            var message = GetLabel(Lang.Get("immersivemapsapi:ui.outside-hint"), -1);
            Draw(message, (api.Render.FrameWidth - message.Width) / 2, 66, message.Width, message.Height, RenderZ);
        }
        if (!policy.AllowNavigation || !prefs.Navigation) return;
        var bytes = map.Attributes.GetBytes(MapWaypoints.AttributeKey);
        if (!ReferenceEquals(bytes, lastBytes))
        {
            lastBytes = bytes;
            pinned = [];
            if (bytes is { Length: > 0 and <= 32767 })
            {
                try
                {
                    pinned = Sheets.ReadMarkers(map).Values
                        .Where(p => p is { Pinned: true, Name.Length: <= 128, Icon.Length: <= 96 })
                        .Take(256).ToArray();
                }
                catch (Exception e) when (e is InvalidDataException or ArgumentException or ProtoBuf.ProtoException or IOException)
                {
                    // A corrupt sheet must not disable navigation for subsequent maps.
                    return;
                }
            }
        }
        if (pinned.Length == 0) return;
        int width = api.Render.FrameWidth;
        if (width <= 0) return;
        Mat4d.Mul(camera, api.Render.PerspectiveProjectionMat, api.Render.PerspectiveViewMat);
        int shown = 0;
        foreach (var waypoint in pinned)
        {
            if (shown >= 12) break;
            double x = waypoint.X, z = waypoint.Z;
            double dx = x - player.Pos.X, dz = z - player.Pos.Z;
            double distance = Math.Sqrt(dx * dx + dz * dz);
            if (!Visible(distance, policy, prefs)) continue;
            if (!ProjectX(camera, x, player.Pos.Y + 1.6, z, width, out double screenX)) continue;
            shown++;
            string icon = waypoint.Icon;
            string name = waypoint.Name;
            int color = waypoint.Color;
            LoadedTexture iconTexture = GetIcon(icon, color);
            Draw(iconTexture, screenX - IconSize / 2, StripTop, IconSize, IconSize, RenderZ + 1);
            int meters = DistanceMeters(distance, policy, prefs);
            if (name.Length == 0 && meters < 0) continue;
            LoadedTexture label = GetLabel(name, meters);
            double labelWidth = Math.Min(label.Width, 180);
            Draw(label, screenX - labelWidth / 2, StripTop + IconSize + 7,
                labelWidth, label.Height * (labelWidth / label.Width), RenderZ + 2);
        }
    }

    // Same clip coordinates as MatrixToolsd.Project, using one matrix per frame.
    internal static bool ProjectX(double[] m, double x, double y, double z, int width, out double screenX)
    {
        screenX = 0;
        double depth = m[2] * x + m[6] * y + m[10] * z + m[14];
        double w = m[3] * x + m[7] * y + m[11] * z + m[15];
        if (depth < 0 || w <= 0) return false;
        double horizontal = (m[0] * x + m[4] * y + m[8] * z + m[12]) / w;
        double half = Math.Min(width, 920) * .5;
        double offset = horizontal * half;
        if (!double.IsFinite(offset) || Math.Abs(offset) > half - IconSize * .5) return false;
        screenX = width * .5 + offset;
        return true;
    }

    internal static bool Usable(ItemStack? map, MapRules policy) =>
        map?.Item is ItemMap item && (!item.IsTemporal || policy.AllowTemporalMaps) && Sheets.Ready(map);

    internal static bool Visible(double distance, MapRules policy, MapPreferences prefs) =>
        policy.AllowNavigation && prefs.Navigation && distance >= 0 && distance <= policy.NavigationRange;

    internal static int DistanceMeters(double distance, MapRules policy, MapPreferences prefs) =>
        Visible(distance, policy, prefs) && policy.ShowDistances && prefs.Distances ? (int)Math.Round(distance) : -1;

    internal static string Label(string name, int meters) => meters < 0 ? name
        : name.Length == 0 ? $"{meters}m" : $"{name} [{meters}m]";

    private static void Trim<TKey>(Dictionary<TKey, LoadedTexture> cache) where TKey : notnull
    {
        if (cache.Count < 128) return;
        foreach (var key in cache.Keys.Take(32).ToArray()) { cache[key].Dispose(); cache.Remove(key); }
    }

    private LoadedTexture GetIcon(string name, int color)
    {
        var key = (name, color);
        if (iconTextures.TryGetValue(key, out LoadedTexture? texture)) return texture;
        if (!iconLocations.TryGetValue(name, out AssetLocation? location)
            && !iconLocations.TryGetValue("circle", out location))
        {
            return GetFallbackIcon();
        }
        texture = api.Gui.LoadSvg(location, (int)IconSize, (int)IconSize, (int)IconSize, (int)IconSize,
            color == 0 ? -1 : color);
        Trim(iconTextures);
        iconTextures[key] = texture;
        return texture;
    }

    private LoadedTexture GetFallbackIcon()
    {
        var key = ("__fallback", 0);
        if (iconTextures.TryGetValue(key, out LoadedTexture? texture)) return texture;
        texture = api.Gui.LoadSvg(new AssetLocation("textures/icons/circle.svg"), 24, 24, 24, 24, -1);
        Trim(iconTextures);
        iconTextures[key] = texture;
        return texture;
    }

    private LoadedTexture GetLabel(string name, int meters)
    {
        var key = (name, meters);
        if (labelTextures.TryGetValue(key, out LoadedTexture? texture)) return texture;
        CairoFont font = CairoFont.WhiteSmallText().WithFontSize(14).WithWeight(FontWeight.Bold)
            .WithStroke([0, 0, 0, 1], 3);
        texture = api.Gui.TextTexture.GenUnscaledTextTexture(Label(name, meters), font, new TextBackground
        {
            Padding = 2,
            FillColor = [0, 0, 0, 0],
            BorderColor = [0, 0, 0, 0],
            BorderWidth = 0,
            Radius = 0
        });
        Trim(labelTextures);
        labelTextures[key] = texture;
        return texture;
    }

    private void Draw(LoadedTexture texture, double x, double y, double width, double height, double z)
        => api.Render.Render2DTexturePremultipliedAlpha(texture.TextureId, (float)x, (float)y,
            (float)width, (float)height, (float)z, null);

    private void LoadIconLocations()
    {
        try
        {
            foreach (IAsset asset in api.Assets.GetMany("textures/icons/worldmap/", null, false))
            {
                string file = System.IO.Path.GetFileNameWithoutExtension(asset.Name);
                file = Regex.Replace(file, "^\\d+-", string.Empty);
                if (!iconLocations.ContainsKey(file)) iconLocations[file] = asset.Location;
            }
        }
        catch (Exception exception)
        {
            api.Logger.Debug("[imma] Immersive Maps icon discovery skipped: {0}", exception.Message);
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        api.Event.UnregisterRenderer(this, EnumRenderStage.Ortho);
        foreach (LoadedTexture texture in iconTextures.Values) texture.Dispose();
        foreach (LoadedTexture texture in labelTextures.Values) texture.Dispose();
        iconTextures.Clear();
        labelTextures.Clear();
        iconLocations.Clear();
    }
}
