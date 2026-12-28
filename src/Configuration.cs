using ProtoBuf;
using Vintagestory.API.Common;

namespace ImmersiveMapsAPI;

// Only sent server -> player. SkipConstructor preserves false/zero values omitted by protobuf.
[ProtoContract(SkipConstructor = true)]
public sealed record MapRules
{
    [ProtoMember(1)] public bool HideCoordinates { get; init; } = true;
    [ProtoMember(2)] public bool ShowDistances { get; init; } = true;
    [ProtoMember(3)] public bool AllowNavigation { get; init; } = true;
    [ProtoMember(4)] public bool AllowPlayerMarker { get; init; } = true;
    [ProtoMember(5)] public bool AllowTemporalMaps { get; init; }
    [ProtoMember(6)] public bool RequireFirstStroke { get; init; } = true;
    [ProtoMember(7)] public bool AllowCopy { get; init; } = true;
    [ProtoMember(8)] public bool AllowMounting { get; init; } = true;
    [ProtoMember(9)] public bool AllowDrawings { get; init; } = true;
    [ProtoMember(10)] public bool AllowPinWhenLocked { get; init; }
    [ProtoMember(11)] public bool AllowAutoUpdate { get; init; }
    [ProtoMember(12)] public int AutoUpdateDistance { get; init; } = 96;
    [ProtoMember(13)] public int MaxWaypoints { get; init; } = 128;
    [ProtoMember(14)] public int EditIntervalMs { get; init; } = 300;
    [ProtoMember(15)] public int NavigationRange { get; init; } = 200;
    [ProtoMember(16)] public int PrintWearPerSheet { get; init; } = 1;
    [ProtoMember(17)] public bool AllowOverlays { get; init; } = true;
    [ProtoMember(18)] public int MaxOverlayCells { get; init; } = 512;
    [ProtoMember(19)] public bool AllowHotbarTools { get; init; }
    [ProtoMember(20)] public bool AllowProspecting { get; init; } = true;
    [ProtoMember(21)] public bool AllowAutoProspecting { get; init; }
    [ProtoMember(22)] public bool AllowNorthUp { get; init; } = true;
    [ProtoMember(23)] public string[] ExtraWritingTools { get; init; } = ["game:inkandquill"];
    [ProtoMember(24)] public bool AllowMapZoom { get; init; } = true;
    [ProtoMember(25)] public bool AllowMarkerScale { get; init; } = true;
    [ProtoMember(26)] public int PasteWear { get; init; } = 1;
    [ProtoMember(27)] public bool AllowRemoteWaypoints { get; init; }
    [ProtoMember(28)] public bool EnableNativeTools { get; init; } = true;

    [Newtonsoft.Json.JsonIgnore]
    [ProtoMember(29)] public bool TerritoryIntegration { get; init; }

    [ProtoMember(30)] public int ExtraToolUses { get; init; } = 1000;
    [ProtoMember(31)] public int OverlayIntervalMs { get; init; } = 1000;

    // Fields 32 and 33 are retired. Keep the remaining wire numbers stable.
    [ProtoMember(34)] public bool RequireLoreForTemporalMaps { get; init; }

    // Session capability, never read from JSON or server configuration.
    [Newtonsoft.Json.JsonIgnore]
    [ProtoMember(35)] public bool IsAdmin { get; init; }

    internal MapRules ForWorld(bool loreEnabled) => this with
    {
        AllowTemporalMaps = AllowTemporalMaps && (!RequireLoreForTemporalMaps || loreEnabled)
    };

    internal MapRules Normalize() => this with
    {
        MaxOverlayCells = Math.Clamp(MaxOverlayCells, 1, 512),
        OverlayIntervalMs = Math.Clamp(OverlayIntervalMs, 500, 60000),
        MaxWaypoints = Math.Clamp(MaxWaypoints, 1, 256),
        EditIntervalMs = Math.Clamp(EditIntervalMs, 150, 5000),
        AutoUpdateDistance = Math.Clamp(AutoUpdateDistance, 32, 480),
        NavigationRange = Math.Clamp(NavigationRange, 10, 1024),
        ExtraToolUses = Math.Clamp(ExtraToolUses, 1, 10000),
        PrintWearPerSheet = Math.Clamp(PrintWearPerSheet, 1, 100),
        PasteWear = Math.Clamp(PasteWear, 1, 100),
        ExtraWritingTools = (ExtraWritingTools ?? []).Where(code => code is { Length: > 2 and <= 96 }
            && code.Contains(':') && code.All(c => char.IsAsciiLetterOrDigit(c) || c is ':' or '-' or '_' or '/'))
            .Distinct(StringComparer.Ordinal).Take(64).ToArray()
    };
}

public sealed record MapPreferences
{
    public double IconScale { get; init; } = 1;
    public double FontScale { get; init; } = 1;
    public double PlayerScale { get; init; } = 1.5;
    public double HandZoom { get; init; } = 1;
    public double HandHeight { get; init; }
    public bool Navigation { get; init; } = true;
    public bool Distances { get; init; }
    public bool PlayerMarker { get; init; } = true;
    public bool RightClickOpensList { get; init; } = true;
    public bool NorthUp { get; init; }
    public bool HideCoordinates { get; init; }
    public bool AutoUpdate { get; init; }
    public bool AutoProspecting { get; init; }
    public bool ShowOverlays { get; init; } = true;
    public int MountedRange { get; init; } = 48;
    public int MountedBrightness { get; init; } = 32;
    public bool OutsideWarning { get; init; } = true;

    internal static MapPreferences RestrictAdminOptions(MapPreferences value, MapPreferences current, bool isAdmin) => isAdmin
        ? value
        : value with
        {
            HideCoordinates = current.HideCoordinates,
            AutoUpdate = current.AutoUpdate,
            AutoProspecting = current.AutoProspecting
        };

    internal MapPreferences Normalize() => this with
    {
        MountedRange = Math.Clamp(MountedRange, 8, 64),
        MountedBrightness = Math.Clamp(MountedBrightness, 0, 96),
        IconScale = Scale(IconScale), FontScale = Scale(FontScale), PlayerScale = Scale(PlayerScale),
        HandZoom = double.IsFinite(HandZoom) ? Math.Clamp(HandZoom, .7, 1.6) : 1,
        HandHeight = double.IsFinite(HandHeight) ? Math.Clamp(HandHeight, -1, 1) : 0
    };
    private static double Scale(double value) => double.IsFinite(value) ? Math.Clamp(value, .5, 3) : 1;
}

internal static class Configuration
{
    internal const string Server = "immersivemapsapi-server.json";
    internal const string Client = "immersivemapsapi-client.json";

    internal static T Load<T>(ICoreAPI api, string file, Func<T> defaults) where T : class
    {
        var value = api.LoadModConfig<T>(file);
        if (value != null) return value;
        value = defaults();
        api.StoreModConfig(value, file);
        return value;
    }
}
