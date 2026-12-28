using HarmonyLib;
using ImmersiveMaps.Items;
using Newtonsoft.Json.Linq;
using Vintagestory.API.Datastructures;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace ImmersiveMapsAPI;

public sealed class ImmersiveMapsApiSystem : ModSystem
{
    public const string Id = "immersivemapsapi";
    public const int ApiVersion = 1;
    internal const int SketchMessage = 2;
    internal static MapServer? Authority { get; private set; }
    internal static MapClient? Local { get; private set; }
    private Harmony? harmony;
    private MapClient? client;
    private MapServer? server;
    private bool shared;
    public IServerMaps? Server => server;
    public IClientMaps? Client => client;
    public override double ExecuteOrder() => 1.2;

    public override void Start(ICoreAPI api)
    {
        api.RegisterBlockClass("ImmaMountedMap", typeof(BlockMountedMap));
        api.RegisterBlockEntityClass("ImmaMountedMap", typeof(BlockEntityMountedMap));
        api.Network.RegisterChannel(Id)
            .RegisterMessageType<MapRules>()
            .RegisterMessageType<OptIn>()
            .RegisterMessageType<MapDrawingSaveRequest>()
            .RegisterMessageType<MapMarkerScaleRequest>()
            .RegisterMessageType<MapMarkerClipboardRequest>()
            .RegisterMessageType<MapEditResult>()
            .RegisterMessageType<OverlayPacket>();
        harmony = new Harmony(Id + "." + api.Side);
        ItemHooks.Acquire();
        shared = true;
    }

    private MapRules? configured;
    private MapRules WorldRules(ICoreAPI api)
    {
        configured ??= Configuration.Load(api, Configuration.Server, () => new MapRules());
        return configured.ForWorld(api.World.Config.GetAsBool("loreContent", true));
    }

    public override void AssetsFinalize(ICoreAPI api)
    {
        if (api.Side != EnumAppSide.Server || WorldRules(api).AllowTemporalMaps) return;
        // Upstream caches the temporal attribute in OnLoaded, which can run after asset finalization.
        var temporal = api.World.Items.OfType<ItemMap>()
            .Where(item => item.IsTemporal || item.Attributes?["temporal"].AsBool() == true).ToArray();
        if (temporal.Length == 0) return;
        var codes = temporal.Select(item => item.Code).ToHashSet();
        bool Temporal(AssetLocation? code) => code != null && codes.Contains(code);
        int removed = api.World.GridRecipes.RemoveAll(r => Temporal(r.Output?.ResolvedItemStack?.Collectible.Code ?? r.Output?.Code)
            || (r.ResolvedIngredients != null || r.Ingredients != null)
            && r.RecipeIngredients.Any(i => Temporal(i.ResolvedItemStack?.Collectible.Code ?? i.Code)));
        api.Logger.Notification("[imma] Disabled {0} temporal map types and removed {1} grid recipes.", temporal.Length, removed);
        foreach (var item in temporal)
        {
            item.CreativeInventoryTabs = [];
            item.CreativeInventoryStacks = [];
            var attrs = item.Attributes?.Token?.DeepClone() as JObject ?? new JObject();
            var handbook = attrs["handbook"] as JObject ?? new JObject();
            handbook["exclude"] = true;
            attrs["handbook"] = handbook;
            item.Attributes = new JsonObject(attrs);
        }
    }

    public override void StartServerSide(ICoreServerAPI api)
    {
        var rules = WorldRules(api);
        Authority = server = new(api, rules);
        server.Start(harmony!);
        api.Logger.Notification("[imma] Server map policy loaded. Waypoint limit {0}.", server.Policy.MaxWaypoints);
    }

    public override void StartClientSide(ICoreClientAPI api)
    {
        Local = client = new MapClient(api);
        client.Start(harmony!);
    }

    public override void Dispose()
    {
        if (Local == client) Local = null;
        if (Authority == server) Authority = null;
        client?.Dispose();
        server?.Dispose();
        harmony?.UnpatchAll(harmony.Id);
        if (shared) ItemHooks.Release();
        shared = false;
        base.Dispose();
    }
}
