using System.IO.Compression;
using System.Reflection;
using HarmonyLib;
using ImmersiveMaps.Items;
using ImmersiveMaps.Waypoints;
using ImmersiveMapsAPI;
using ProtoBuf;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

if (Environment.GetEnvironmentVariable("IMMA_WRITE_EXAMPLES") is { } target)
{
    Directory.CreateDirectory(target);
    File.WriteAllText(Path.Combine(target, Configuration.Server), Newtonsoft.Json.JsonConvert.SerializeObject(new MapRules(), Newtonsoft.Json.Formatting.Indented));
    File.WriteAllText(Path.Combine(target, Configuration.Client), Newtonsoft.Json.JsonConvert.SerializeObject(new MapPreferences(), Newtonsoft.Json.Formatting.Indented));
}
int passed = 0;
void Check(bool condition, string name)
{
    if (!condition) throw new Exception("Failed: " + name);
    Console.WriteLine("OK " + name);
    passed++;
}
void Reject(Action action, string name)
{
    try { action(); }
    catch (InvalidDataException) { Check(true, name); return; }
    throw new Exception("Accepted: " + name);
}
var rules = new MapRules { HideCoordinates = false, AllowNavigation = false, MaxWaypoints = 1000000,
    EditIntervalMs = -1, ExtraWritingTools = ["*", "game:inkandquill", "game:inkandquill", null!] }.Normalize();
Check(rules.MaxWaypoints == 256 && rules.EditIntervalMs == 150 && rules.ExtraWritingTools.Length == 1, "policy bounds");
var adminRules = rules with { IsAdmin = true };
using (var stream = new MemoryStream())
{
    Serializer.Serialize(stream, adminRules);
    stream.Position = 0;
    var decoded = Serializer.Deserialize<MapRules>(stream).Normalize();
    Check(!decoded.HideCoordinates && !decoded.AllowNavigation && decoded.ExtraWritingTools.Length == 1 && decoded.IsAdmin,
        "protobuf false flags, arrays and session admin capability");
}
Check(!Newtonsoft.Json.Linq.JObject.Parse(Newtonsoft.Json.JsonConvert.SerializeObject(adminRules)).ContainsKey("IsAdmin"),
    "admin capability is not stored in server configuration JSON");
var previousAdminPreferences = new MapPreferences { HideCoordinates = true, AutoUpdate = true, AutoProspecting = true };
var attemptedPreferences = new MapPreferences { IconScale = 2, HideCoordinates = false, AutoUpdate = false, AutoProspecting = false };
var restrictedPreferences = MapPreferences.RestrictAdminOptions(attemptedPreferences, previousAdminPreferences, false);
var adminPreferences = MapPreferences.RestrictAdminOptions(attemptedPreferences, previousAdminPreferences, true);
Check(restrictedPreferences.IconScale == 2 && restrictedPreferences.HideCoordinates && restrictedPreferences.AutoUpdate
    && restrictedPreferences.AutoProspecting && !adminPreferences.HideCoordinates && !adminPreferences.AutoUpdate
    && !adminPreferences.AutoProspecting, "client save filters admin-only options for players");
Check(MapServer.ClientPacketLimit(true, 2) == 30512 && MapServer.ClientPacketLimit(true, 4) == 4096
    && new[] { -1, 0, 5, 6, 256 }.All(id => MapServer.ClientPacketLimit(true, id) == 0)
    && MapServer.ClientPacketLimit(false, 9) == 0, "block client rules, results, overlays and native sync");
var limits = new MapRules { MaxOverlayCells = int.MaxValue, OverlayIntervalMs = -1 }.Normalize();
Check(limits.MaxOverlayCells == 512 && limits.OverlayIntervalMs == 500, "overlay policy bounds");
long next = 0;
Check(MapServer.Take(ref next, 100, 300) && !MapServer.Take(ref next, 399, 300) && MapServer.Take(ref next, 400, 300), "rate gate");
var prefs = new MapPreferences { FontScale = double.NaN, PlayerScale = double.PositiveInfinity, HandZoom = 10 }.Normalize();
Check(prefs.FontScale == 1 && prefs.PlayerScale == 1 && prefs.HandZoom == 1.6, "invalid and nonfinite preferences");
var projection = Mat4d.Create();
projection[10] = -1;
projection[11] = -1;
projection[15] = 0;
var originalProjection = MatrixToolsd.Project(new Vec3d(10, 0, -20), projection, Mat4d.Create(), 1920, 1080);
Check(NavigationStrip.ProjectX(projection, 10, 0, -20, 1920, out double projectedX)
    && Math.Abs(projectedX - (500 + originalProjection.X * 920 / 1920)) < 1e-6
    && NavigationStrip.ProjectX(projection, 0, 0, -20, 800, out projectedX) && projectedX == 400,
    "HUD camera projection matches engine at wide and narrow widths");
Check(!NavigationStrip.ProjectX(projection, 0, 0, 20, 1920, out _)
    && !NavigationStrip.ProjectX(projection, 21, 0, -20, 1920, out _)
    && !NavigationStrip.ProjectX(projection, 0, 0, 0, 1920, out _), "HUD rejects rear, off-screen and zero-depth targets");
Check(NavigationStrip.Visible(200, new(), new()) && !NavigationStrip.Visible(201, new(), new())
    && !NavigationStrip.Visible(10, new() { AllowNavigation = false }, new())
    && !NavigationStrip.Visible(10, new(), new() { Navigation = false }), "navigation range and visibility controls");
var withDistances = new MapPreferences { Distances = true };
Check(NavigationStrip.Label("Camp", NavigationStrip.DistanceMeters(12.7, new(), withDistances)) == "Camp [13m]"
    && NavigationStrip.Label("", 8) == "8m", "HUD name and distance, including unnamed waypoints");
Check(NavigationStrip.Label("Camp", NavigationStrip.DistanceMeters(12, new() { ShowDistances = false }, withDistances)) == "Camp"
    && NavigationStrip.DistanceMeters(12, new(), new()) == -1 && new MapPreferences().Navigation,
    "HUD distance hidden by default and server can veto opt-in");
Check(!new MapRules().ForWorld(true).AllowTemporalMaps && !new MapRules().ForWorld(false).AllowTemporalMaps,
    "temporal maps disabled by default regardless of world lore");
var lorePolicy = new MapRules { AllowTemporalMaps = true, RequireLoreForTemporalMaps = true };
Check(lorePolicy.ForWorld(true).AllowTemporalMaps && !lorePolicy.ForWorld(false).AllowTemporalMaps
    && !(lorePolicy with { AllowTemporalMaps = false }).ForWorld(true).AllowTemporalMaps, "world-specific temporal map rule");
foreach (bool allow in new[] { false, true })
{
    ItemMap[] temporal = [new ItemMap(), new ItemLargeMap()];
    string[] materials = ["papyrus", "parchment"];
    var recipes = new List<GridRecipe>();
    for (int i = 0; i < materials.Length; i++)
    {
        string code = "immersivemaps:map-" + materials[i];
        temporal[i].Code = new(code + "-temporal");
        temporal[i].Attributes = new JsonObject(new Newtonsoft.Json.Linq.JObject { ["temporal"] = true });
        temporal[i].CreativeInventoryTabs = ["general"];
        recipes.Add(new GridRecipe
        {
            Output = new() { Code = temporal[i].Code },
            Ingredients = new() { ["M"] = new() { Code = new(code) }, ["G"] = new() { Code = new("game:gear-temporal") } }
        });
    }
    var ordinary = new ItemMap { Code = new("immersivemaps:map-papyrus"), CreativeInventoryTabs = ["general"] };
    var paperRecipe = new GridRecipe { Output = new() { Code = ordinary.Code }, Ingredients = new() };
    var gearRecipe = new GridRecipe { Output = new() { Code = new("test:gear-tool") },
        ResolvedIngredients = [null, new() { Code = new("game:gear-temporal") }] };
    recipes.AddRange([paperRecipe, gearRecipe]);
    Item[] mapItems = [ordinary, .. temporal];
    var fixture = Stub.Make<IServerWorldAccessor>((m, _) => m switch
    {
        "get_Config" => new TreeAttribute(), "get_Items" => mapItems,
        "get_GridRecipes" => recipes, _ => null
    });
    var core = Stub.Make<ICoreServerAPI>((m, _) => m switch
    {
        "get_Side" => EnumAppSide.Server, "get_World" => fixture, "get_Logger" => Stub.Make<ILogger>((_, _) => null),
        "LoadModConfig" => allow ? new MapRules { AllowTemporalMaps = true } : null, _ => null
    });
    new ImmersiveMapsApiSystem().AssetsFinalize(core);
    Check(recipes.Count == (allow ? 4 : 2) && recipes.Contains(paperRecipe) && recipes.Contains(gearRecipe)
        && ordinary.CreativeInventoryTabs.Length == 1 && temporal.All(t => t.CreativeInventoryTabs.Length == (allow ? 1 : 0)
        && t.Attributes["handbook"]["exclude"].AsBool() == !allow),
        allow ? "server opt-in restores both temporal recipes" : "remove only temporal map recipes and entries before OnLoaded");
}
var item = new ItemMap { Code = new("immersivemaps:map-papyrus"), ItemId = 6 };
var sheet = new ItemStack(item);
Check(Sheets.IsBlank(sheet) && Sheets.Read(sheet) == null, "native blank has no position");
sheet.Attributes.SetBlockPos("mapPosition", new BlockPos(200, 20, 300, 0));
sheet.Attributes.SetFloat("mapRotation", .4f);
var snapshot = Sheets.Read(sheet)!;
Check(snapshot.Contains(200, 300) && !snapshot.Contains(900, 300) && snapshot.ToPaper(200, 300) == new MapPoint(.5, .5), "rotated projection");
Check(NavigationStrip.Usable(sheet, new()) && !NavigationStrip.Usable(new ItemStack(item), new()), "drawn map required for navigation");
var paper = RecordedPaperMap.Describe(sheet)!;
var grid = new MapDrawingProjection(paper);
var line = new MapDrawingLine { Points = new[] { (10, 10), (22, 10), (22, 20), (10, 20), (10, 10) }
    .Select(pair => grid.World(new(pair.Item1, pair.Item2))).ToList() };
var doc = new MapDrawingDocument { Lines = [line], Areas = [new() { Name = "Lake", Seed = grid.World(new(15, 15)) }] };
grid.ValidateAreas(doc);
var bytes = doc.Encode(paper);
Check(MapDrawingDocument.Decode(bytes, paper).Areas.Single().Name == "Lake", "drawing roundtrip");
var singleArea = MapDrawingDocument.Decode(bytes, paper);
singleArea.TerritorySelected = true;
var lastRemoved = grid.WithoutArea(singleArea, grid.Faces(singleArea), singleArea.Areas.Single(), out _);
Check(lastRemoved.Lines.Count == 0 && lastRemoved.Areas.Count == 0 && !lastRemoved.TerritorySelected
    && singleArea.Areas.Count == 1, "last area removal clears the sketch, leaves undo state and never requests empty territory");
var split = MapDrawingDocument.Decode(bytes, paper);
split.Areas[0].Notes = "Keep me";
split.Lines.Add(new() { Points = [grid.World(new(19, 10)), grid.World(new(19, 20))] });
var splitFaces = grid.Faces(split);
var rows = grid.ListAreas(split, splitFaces);
Check(rows.Count == 2 && rows.Last().Name == "" && split.Areas.Count == 1, "cancelled naming still lists an editable anonymous area");
var kept = grid.WithoutArea(split, splitFaces, rows.Last(), out var keptFaces);
Check(keptFaces.Single().Count == 72 && kept.Areas.Single().Notes == "Keep me",
    "removing an unnamed adjacent area preserves the named area, notes and shared boundary");
Check(grid.WithoutArea(kept, keptFaces, kept.Areas.Single(), out _).Lines.Count == 0, "remove final split face");
Reject(() => grid.WithoutArea(split, splitFaces, new() { Seed = grid.World(new(40, 50)) }, out _), "stale delete target");
var older = sheet.Clone();
older.Attributes.SetBytes("vsscsMapDrawing", bytes);
older.Attributes.SetString("vsscsMarkerScales", """{"old":2}""");
Check(Sheets.Read(older)?.Sketch?.Areas.Single().Name == "Lake" && MapMarkerScales.Read(older)["old"] == 2, "read existing sheet attributes");
MapDrawingDocument.Write(older.Attributes, bytes);
MapMarkerScales.Write(older, new() { ["old"] = 1.5 });
Check(!older.Attributes.HasAttribute("vsscsMapDrawing") && !older.Attributes.HasAttribute("vsscsMarkerScales")
    && Sheets.Read(older)?.Sketch != null && MapMarkerScales.Read(older)["old"] == 1.5, "new independent sheet attributes");
older.Attributes.SetBytes("vsscsMapDrawing", bytes);
MapDrawingDocument.Write(older.Attributes, null);
MapMarkerScales.Write(older, []);
Check(!MapDrawingDocument.Has(older.Attributes) && MapMarkerScales.Read(older).Count == 0, "clear all drawing keys");
doc.Areas.Add(doc.Areas[0]);
Reject(() => grid.ValidateAreas(doc), "duplicate area");
doc.Areas.RemoveAt(1);
doc.Areas[0].Name = "<link>";
Reject(() => doc.Encode(paper), "markup");
doc.Areas[0].Name = "Lake";
doc.Areas[0].Seed.X = double.NaN;
Reject(() => doc.Encode(paper), "NaN");
Reject(() => MapDrawingDocument.Decode(new byte[30001], paper), "payload limit");
using (var expanded = new MemoryStream())
{
    using (var zip = new DeflateStream(expanded, CompressionLevel.Fastest, true)) zip.Write(new byte[610000]);
    Reject(() => MapDrawingDocument.Decode(expanded.ToArray(), paper), "expanded limit");
}
var points = Enumerable.Range(0, 200).Select(i => grid.World(new(i % 2 == 0 ? 0 : 250, 10))).ToList();
Reject(() => new MapDrawingDocument { Lines = [new() { Points = points }] }.Validate(paper), "path work budget");
var large = Enumerable.Range(0, 70).Select(i => new Waypoint(2, 3, 0, "circle", "v") { Notes = new string('x', 499) }).ToDictionary(p => p.Id);
Check(!MapServer.StageMarkers(sheet.Clone(), large, 128, false) && snapshot.Revision == Sheets.Revision(sheet), "atomic marker capacity");
var blank = new ItemStack(new Item { ItemId = 20, Code = new("game:inkandquill") });
Check(Tools.Matches(blank, rules) && !Tools.Matches(sheet, rules), "exact tool allowlist");
Check(MountedMap.At(BlockFacing.UP, new Vec3d(double.NaN, 0, 0), 0, 16) == null, "invalid mounting position");
var mounted = MountedMap.At(BlockFacing.NORTH, new Vec3d(.5, .5, 0), 0, 16)!;
Check(mounted.Cells(new BlockPos(0, 0, 0, 0)).Count() == 4, "multi-block sheet");
var clockTest = new TerrainRefresh();
Check(clockTest.Due(1, 0) && !clockTest.Due(1, 1499) && clockTest.Due(1, 1500)
    && !clockTest.Due(1, 3000) && clockTest.Due(1, 4500) && !clockTest.Due(1, 9999)
    && clockTest.Due(2, 10000), "terrain repaint after version change and bounded retries");
var indexBaseline = QuadMeshUtil.GetQuad().Indices.ToArray();
var uv = QuadMeshUtil.GetQuad().Uv;
var ink = new PaperPrint("test", "parchment", new TreeAttribute(), BlockFacing.NORTH, 0, 0);
var mesh = PrintMesh.Quad(ink, 16, 0, uv);
Check(QuadMeshUtil.GetQuad().Indices.SequenceEqual(indexBaseline) && !mesh.Indices.SequenceEqual(indexBaseline),
    "mounted map never reverses shared game indices");
var half = PrintMesh.Quad(ink with { CenterX = 8 }, 16, 1, uv);
Check(half.Uv[0] == 0 && half.Uv[2] == .5f && half.xyz[2] > mesh.xyz[2], "print UV crop and depth separation");
foreach (var face in BlockFacing.ALLFACES)
{
    foreach (int size in new[] { 12, 16 })
    {
        var wall = MountedMap.At(face, new Vec3d(.5, .5, .5), 0, size)!;
        var mat = MountedMapRenderer.ModelMatrix(wall);
        Vec3f Vertex(int number)
        {
            int i = 3 * mesh.Indices[number];
            float Axis(int j) => mat[j] * mesh.xyz[i] + mat[j + 4] * mesh.xyz[i + 1] + mat[j + 8] * mesh.xyz[i + 2] + mat[j + 12];
            return new(Axis(0), Axis(1), Axis(2));
        }
        var a = Vertex(0); var b = Vertex(1); var c = Vertex(2);
        var cross = (b - a).Cross(c - a);
        var n = face.Normali;
        var box = wall.Bounds;
        float gap = (mat[12] - (box.X1 + box.X2) / 2) * n.X + (mat[13] - (box.Y1 + box.Y2) / 2) * n.Y
            + (mat[14] - (box.Z1 + box.Z2) / 2) * n.Z;
        Check(cross.X * n.X + cross.Y * n.Y + cross.Z * n.Z > 0 && gap > 1f / 128
            && Math.Abs((b - a).Length() - size / 16f) < 1e-5, "outward visible paper " + face.Code + " " + size);
    }
}
var native = typeof(ItemMap).Assembly;
var nativeQuad = (MeshData)AccessTools.Method(native.GetType("ImmersiveMaps.Rendering.MapPainter"), "CreateLayerQuad")
    .Invoke(null, [7, 0f, true])!;
Check(nativeQuad.Indices.SequenceEqual(mesh.Indices) && nativeQuad.Uv.SequenceEqual(uv)
    && AccessTools.Method(native.GetType("ImmersiveMaps.Rendering.MapRenderSystem"), "GetTemplate") != null
    && AccessTools.Method(native.GetType("ImmersiveMaps.Rendering.MapRenderState"), "RequestTerrainRepaint") != null,
    "native paper factory, UVs and refresh bindings");
double x = 300, z = 20;
Check(!MapDrawingRendering.PlaceMarker(ref x, ref z, 144, false) && MapDrawingRendering.PlaceMarker(ref x, ref z, 144, true) && x == 144, "pinned edge projection");

var harmony = new Harmony("imma.tests");
try
{
    ItemHooks.Acquire();
    ImmersiveMapCompatibility.Install(harmony);
    ViewHooks.Install(harmony);
    RenderChecks.Run(Check);
    var methods = harmony.GetPatchedMethods().ToArray();
    Check(methods.Any(m => m.DeclaringType?.Name == "GuiDialogEditWaypoint") &&
          methods.Any(m => m.DeclaringType?.Name == "GuiDialogMapWaypoints"), "both native dialogs");
    Check(methods.All(m => m.DeclaringType?.Assembly == typeof(ItemMap).Assembly), "only upstream client hooks");
    var bound = harmony.GetPatchedMethods().Select(m => m.Name).ToHashSet();

    Check(bound.IsSupersetOf(new[] { "PlaceMarker", "PaintWaypointLayer", "GetOrCreateState", "AddRows", "Compose", "Request", "OnBeforeRender" }), "Harmony bindings against actual 1.2.1 client and item classes");
}
finally { harmony.UnpatchAll(harmony.Id); ItemHooks.Release(); }

long clock = 100;
var actor = new EntityPlayer { Alive = true };
actor.Pos.SetPos(203, 20, 304);
var held = new DummySlot(sheet);
var offhand = new DummySlot(blank);
var bag = new Bag();
bag[0] = held;
var backpack = new Bag();
var inventory = Stub.Make<IPlayerInventoryManager>((m, args) => m switch
{
    "get_InventoriesOrdered" => throw new InvalidOperationException("Creative inventory is not initialized."),
    "GetOwnInventory" => (string)args![0]! switch { "hotbar" => bag, "backpack" => backpack, _ => null },
    "GetHotbarInventory" => bag,
    "get_ActiveHotbarSlot" => held, "get_OffhandHotbarSlot" => offhand, "get_ActiveHotbarSlotNumber" => 2, _ => null
});
var playerData = Stub.Make<IWorldPlayerData>((m, _) => m == "get_CurrentGameMode" ? EnumGameMode.Survival : null);
var player = (Player)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(Player));
player.LanguageCode = "en"; player.Actor = actor;
player.Data = playerData;
player.Inventory = inventory;
var blocks = Stub.Make<IBlockAccessor>((m, _) => m is "get_MapSizeX" or "get_MapSizeZ" ? 50000 : null);
var world = Stub.Make<IServerWorldAccessor>((m, _) => m switch
{
    "get_Side" => EnumAppSide.Server, "PlayerByUid" => player, "get_ElapsedMilliseconds" => clock, "get_BlockAccessor" => blocks, "get_Config" => new TreeAttribute(), _ => null
});
List<OverlayPacket> deliveries = [];
List<MapRules> policyDeliveries = [];
var network = Stub.Make<IServerNetworkChannel>((method, args) =>
{
    if (method == "SendPacket" && args?[0] is OverlayPacket update) deliveries.Add(update);
    if (method == "SendPacket" && args?[0] is MapRules policy) policyDeliveries.Add(policy);
    return null;
});
var netApi = Stub.Make<IServerNetworkAPI>((m, _) => m == "GetChannel" ? network : null);
var events = Stub.Make<IServerEventAPI>((_, _) => null);
int queried = 0;
var worldManager = Stub.Make<IWorldManagerAPI>((m, _) =>
{
    if (m == "HasChunk") queried++;
    return true;
});
var serverApi = Stub.Make<ICoreServerAPI>((m, _) => m switch
{
    "get_Side" => EnumAppSide.Server, "get_World" => world, "get_Network" => netApi, "get_Event" => events, "get_WorldManager" => worldManager, _ => null
});
using var server = new MapServer(serverApi, new MapRules
{ MaxWaypoints = 1, AllowAutoUpdate = true, AllowAutoProspecting = true, AllowProspecting = true });
AccessTools.Field(typeof(MapServer), "channel").SetValue(server, network);
AccessTools.Method(typeof(MapServer), "Join").Invoke(server, [player]);
Check(policyDeliveries.Last().IsAdmin == false, "join sends non-admin session capabilities");
var sessionTable = (System.Collections.IDictionary)AccessTools.Field(typeof(MapServer), "sessions").GetValue(server)!;
var session = sessionTable[((IServerPlayer)player).PlayerUID]!;
var optionsHandler = AccessTools.Method(typeof(MapServer), "Options");
optionsHandler.Invoke(server, [player, new OptIn { Update = true, Prospect = true }]);
bool SessionFlag(string name) => (bool)AccessTools.Field(session.GetType(), name).GetValue(session)!;
Check(!SessionFlag("AutoUpdate") && !SessionFlag("AutoProspecting"), "non-admin opt-in cannot enable gameplay options");
player.Admin = true;
clock += 500;
optionsHandler.Invoke(server, [player, new OptIn { Update = true, Prospect = true }]);
Check(policyDeliveries.Last().IsAdmin && SessionFlag("AutoUpdate") && SessionFlag("AutoProspecting"),
    "admin opt-in enables allowed gameplay options");
player.Admin = false;
clock += 2000;
AccessTools.Method(typeof(MapServer), "AutoUpdate").Invoke(server, [2f]);
Check(!policyDeliveries.Last().IsAdmin && !SessionFlag("AutoUpdate") && !SessionFlag("AutoProspecting"),
    "privilege revocation updates client policy and clears gameplay options");
var clientPlayer = (MapReader)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(MapReader));
clientPlayer.Inventory = inventory;
var clientWorld = Stub.Make<IClientWorldAccessor>((m, _) => m switch
{
    "get_ElapsedMilliseconds" => clock, "get_Player" or "PlayerByUid" => clientPlayer, "get_Side" => EnumAppSide.Client, _ => null
});
var clientEvents = Stub.Make<IClientEventAPI>((m, _) => m == "RegisterGameTickListener" ? 24L : null);
var clientApi = Stub.Make<ICoreClientAPI>((m, _) => m switch
{
    "get_World" => clientWorld, "get_Event" => clientEvents, "get_Side" => EnumAppSide.Client, _ => null
});
using var local = new MapClient(clientApi);
var sample = new OverlayCell(0, 192, 288, 32, 32, 0x4069b34c);
const string retiredLayer = "immersivemapsapi:pollution";
local.ReceiveOverlay(new OverlayPacket { Id = retiredLayer, Cells = [sample] });
Check(!local.OverlaysVisible && !local.SetOverlay(retiredLayer, [sample])
    && !server.SendOverlay(player, retiredLayer, [sample]) && deliveries.Count == 0, "retired layer ignored locally and on the wire");
if (Environment.GetEnvironmentVariable("IMMA_TEST_CAIRO") == "1")
    RenderChecks.OverlayPixels(Check);
OverlayCell[] layer = [sample];
Check(local.SetOverlay("test:area", layer) && local.OverlaysVisible, "local overlay visible");
layer[0] = sample with { Width = 0 };
Check(!local.SetOverlay("test:area", layer) && local.Layers[(false, "test:area")].Single() == sample, "overlay copies input and rejects malformed cells");
Check(!local.SetOverlay("../bad", [sample]) && !local.SetOverlay("other", [sample with { X = int.MaxValue }])
    && !local.SetOverlay("other", Enumerable.Repeat(sample, 513).ToArray()), "overlay id, overflow and count limits");
Check(!OverlayPacket.Valid("test", [sample], rules with { AllowOverlays = false }), "overlay disabled by server");
int version = local.LayerVersion;
Check(local.SetOverlay("test:area", [sample]) && version == local.LayerVersion, "unchanged overlay skips refresh");
Check(Enumerable.Range(1, 7).All(i => local.SetOverlay("test:" + i, [sample]))
    && !local.SetOverlay("test:8", [sample]), "layer capacity");
Check(Enumerable.Range(1, 7).All(i => local.SetOverlay("test:" + i, [])), "free overlay slots");
Check(!server.SendOverlay(player, "test:area", [sample with { Dimension = 1 }])
    && !server.SendOverlay(player, "test:area", [sample with { X = 46000 }])
    && deliveries.Count == 0, "server rejects wrong dimension and distant cells");
Check(server.SendOverlay(player, "test:area", [sample]) && !server.SendOverlay(player, "test:area", [sample])
    && deliveries.Count == 1, "server overlay rate limit");
using (var buffer = new MemoryStream())
{
    Serializer.Serialize(buffer, deliveries[0]);
    buffer.Position = 0;
    local.ReceiveOverlay(Serializer.Deserialize<OverlayPacket>(buffer));
}
Check(local.Layers.Count == 2 && local.Layers[(true, "test:area")].Single() == sample, "overlay wire format and isolated local keys");
Check(server.SendOverlay(player, "test:area", []) && !server.SendOverlay(player, "test:area", [sample])
    && deliveries.Count == 2, "revoke immediately, prevent remove-add burst");
local.ReceiveOverlay(deliveries[1]);
Check(local.Layers.Count == 1 && local.SetOverlay("test:area", []) && !local.OverlaysVisible, "independent local and remote removal");
clock += 1000;
Check(server.SendOverlay(player, "test:area", [sample]), "publish again after interval");
local.ReceiveOverlay(deliveries.Last());
clock += 15000;
local.ExpireLayers();
Check(!local.OverlaysVisible, "expire stale remote data");
Check(!Task.Run(() => local.SetOverlay("test:area", [sample])).GetAwaiter().GetResult(), "off-thread client change denied");
// An older v1 provider can still start. Even the retired opt-in bit must not trigger sampling.
int readings = 0;
int sendsBefore = deliveries.Count;
#pragma warning disable CS0618
using (var retired = ((IServerMaps)server).RegisterPollutionProvider((_, _, _, _) => { readings++; return new(1, 1); }))
#pragma warning restore CS0618
{
    using var oldOptions = new MemoryStream([0x18, 0x01, 0x20, 0x01]);
    var options = Serializer.Deserialize<OptIn>(oldOptions);
    AccessTools.Method(typeof(MapServer), "Options").Invoke(server, [player, options]);
    for (int i = 0; i < 5; i++)
    {
        clock += 6000;
        AccessTools.Method(typeof(MapServer), "AutoUpdate").Invoke(server, [2f]);
    }
    Check(queried == 0 && readings == 0 && deliveries.Count == sendsBefore,
        "legacy registration and opt-in cannot trigger chunk queries, provider reads or overlay packets");
}
var oldRules = Newtonsoft.Json.JsonConvert.DeserializeObject<MapRules>(
    """{"AllowPollutionOverlay":true,"PollutionRadiusChunks":5,"RequireLoreForTemporalMaps":true,"AllowOverlays":true}""")!;
Check(oldRules.RequireLoreForTemporalMaps && oldRules.AllowOverlays
    && !Newtonsoft.Json.JsonConvert.SerializeObject(oldRules).Contains("Pollution", StringComparison.Ordinal),
    "retired settings discarded without changing other rules");
var originalInk = offhand.Itemstack!;
var toolForDrawing = originalInk.Clone();
var originalPosition = actor.Pos.AsBlockPos;
actor.World = world;
bag[11] = offhand;
ItemHooks.Acquire();
var authority = AccessTools.Property(typeof(ImmersiveMapsApiSystem), "Authority");
authority.SetValue(null, server);
void Click(ItemMap nativeItem)
{
    AccessTools.Field(typeof(CollectibleObject), "api").SetValue(nativeItem, serverApi);
    var handling = EnumHandHandling.NotHandled;
    nativeItem.OnHeldInteractStart(held, actor, null!, null!, true, ref handling);
    Check(handling == EnumHandHandling.PreventDefault && held.Itemstack!.TempAttributes.GetInt("immersivemaps-strokes") == 1,
        "native right-click reaches the server stroke");
    nativeItem.OnHeldInteractStep(.15f, held, actor, null!, null!);
}
foreach (ItemMap nativeItem in new ItemMap[] { item, new ItemLargeMap { Code = new("immersivemaps:map-parchment"), ItemId = 7 } })
{
    clock += 2000;
    var unmarked = new ItemStack(nativeItem);
    held.Itemstack = unmarked;
    offhand.Itemstack = null;
    var initial = Sheets.BlankRevision(unmarked)!;
    Check(server.Apply(player, initial, new(EditKind.Recenter)) == EditStatus.MissingTool && Sheets.IsBlank(unmarked),
        "blank remains blank without authorized tool");
    clock += 2000;
    offhand.Itemstack = toolForDrawing;
    int used = toolForDrawing.Attributes.GetInt("immersivemapsapi-uses");
    Click(nativeItem);
    var first = server.ReadHeld(player)!;
    Check(unmarked == held.Itemstack && !Sheets.IsBlank(unmarked) && first.Code == nativeItem.Code.ToString()
        && first.CenterX == originalPosition.X && first.CenterZ == originalPosition.Z
        && first.Width == (nativeItem.MapSize - 2) * 96
        && toolForDrawing.Attributes.GetInt("immersivemapsapi-uses") == used + 1, "first stroke preserves native item " + first.Code);
    clock += 2000;
    Click(nativeItem);
    var second = server.ReadHeld(player)!;
    Check(second.Revision != first.Revision && second.Rotation == first.Rotation && second.CenterX == first.CenterX
        && unmarked.Attributes.GetInt(Sheets.TerrainVersion) == 2, "same-position right-click invalidates terrain " + second.Code);
    var pencil = new ItemDrawingTool { Code = new("immersivemaps:charcoal-pencil"), Durability = 500, ItemId = 21 };
    offhand.Itemstack = new ItemStack(pencil);
    var drawnPaper = RecordedPaperMap.Describe(unmarked)!;
    var drawnGrid = new MapDrawingProjection(drawnPaper);
    var inked = new MapDrawingDocument
    {
        Lines = [new() { Points = line.Points.Select(p => drawnGrid.World(grid.Cell(p.X, p.Z))).ToList() }],
        Areas = [new() { Name = "Camp", Notes = "Keep", Seed = drawnGrid.World(new(15, 15)) }]
    };
    var sketchBytes = inked.Encode(drawnPaper);
    MapDrawingDocument.Write(unmarked.Attributes, sketchBytes);
    var localSystem = AccessTools.Property(typeof(ImmersiveMapsApiSystem), "Local");
    localSystem.SetValue(null, local);
    actor.World = clientWorld;
    AccessTools.Field(typeof(CollectibleObject), "api").SetValue(nativeItem, clientApi);
    try
    {
        unmarked.TempAttributes.RemoveAttribute("immersivemaps-strokes");
        var handling = EnumHandHandling.NotHandled;
        nativeItem.OnHeldInteractStart(held, actor, null!, null!, true, ref handling);
        Check(handling == EnumHandHandling.PreventDefault && unmarked.TempAttributes.GetInt("immersivemaps-strokes") == 1
            && pencil.GetRemainingDurability(offhand.Itemstack) == 500, "client pencil click chooses redraw without opening UI or consuming a use");
    }
    finally { actor.World = world; localSystem.SetValue(null, null); }
    actor.Pos.SetPos(231, 21, 338);
    clock += 2000;
    Click(nativeItem);
    var refreshed = server.ReadHeld(player)!;
    Check(refreshed.CenterX == second.CenterX && refreshed.CenterZ == second.CenterZ && refreshed.Rotation == second.Rotation
        && unmarked.Attributes.GetInt(Sheets.TerrainVersion) == 3 && refreshed.Sketch!.Areas.Single().Notes == "Keep"
        && MapDrawingDocument.Bytes(unmarked.Attributes)!.SequenceEqual(sketchBytes)
        && pencil.GetRemainingDurability(offhand.Itemstack) == 499, "charcoal redraw preserves anchored drawing and spends one use " + second.Code);
    actor.Pos.SetPos(originalPosition.X, originalPosition.Y, originalPosition.Z);
}
authority.SetValue(null, null);
ItemHooks.Release();
held.Itemstack = sheet;
offhand.Itemstack = originalInk;
int notifications = 0;
server.Changed += _ => notifications++;
EditStatus Send(MapEdit edit)
{
    clock += 2000;
    return server.Apply(player, Sheets.Revision(sheet), edit);
}
var add = new MapEdit(EditKind.Add, new("Mine", 4900, 7100));
Check(Send(add) == EditStatus.Saved && notifications == 1, "server API write and notification");
Check(blank.Attributes.GetInt("immersivemapsapi-uses") == 1 && offhand.Itemstack == blank, "quill is not destroyed after one mark");
var pin = server.ReadHeld(player)!.Pins.Single();
Check(pin.X == 203 && pin.Z == 304, "server position replaces remote input");
Check(server.Apply(player, Sheets.Revision(sheet), add) == EditStatus.Busy, "burst rejected");
clock += 2000;
Check(server.Apply(player, snapshot.Revision, add) == EditStatus.Stale, "stale revision rejected");
Check(Send(add) == EditStatus.Limit && notifications == 1, "waypoint cap");
Check(Send(new(EditKind.Scale, pin with { Scale = double.NaN })) == EditStatus.Invalid, "invalid marker size");
Check(Send(new(EditKind.Lock)) == EditStatus.Saved && Send(new(EditKind.Remove, pin)) == EditStatus.Locked, "locked map protected");
MapAttributes.SetLock(sheet.Attributes, new MapLock("bob", "Bob"));
Check(Send(new(EditKind.Unlock)) == EditStatus.Denied, "non-owner unlock rejected");
MapAttributes.SetLock(sheet.Attributes, null);
offhand.Itemstack = null;
Check(Send(new(EditKind.Rename, Name: "hello")) == EditStatus.MissingTool, "offhand checked");
offhand.Itemstack = blank;
var sketch = MapDrawingDocument.Decode(bytes, paper).Snapshot();
var projected = Sheets.ProjectTerritory(snapshot with { Sketch = sketch });
Check(projected.Any(c => c.AreaIndex == 0) && projected.Any(c => c.AreaIndex == -1)
    && projected.All(c => c.AreaIndex is 0 or -1) && projected.DistinctBy(c => (c.X, c.Z)).Count() == projected.Count,
    "rotated named face and unassigned boundary");
Reject(() => Sheets.ProjectTerritory(snapshot with { Sketch = new(sketch.Lines, [sketch.Areas[0], sketch.Areas[0]]) }),
    "duplicate projected area");
Check(Sheets.EnclosedCells(snapshot with { Sketch = sketch }).Count is > 100 and < 180, "territory projection on rotated sheet");
Check(Send(new(EditKind.Sketch, Sketch: sketch, ApplyTerritory: true)) == EditStatus.Denied, "no implicit land claims");
Check(Send(new(EditKind.Sketch, Sketch: sketch)) == EditStatus.Saved && Send(new(EditKind.Recenter)) == EditStatus.Denied, "sketch holds its origin");
Check(Send(new(EditKind.Rotate, Rotation: .2f)) == EditStatus.Denied, "drawing cannot be rotated out of scope");
Check(Send(new(EditKind.Sketch, Sketch: new([], []))) == EditStatus.Saved && server.ReadHeld(player)!.Sketch == null, "clear drawing");
Check(Send(new(EditKind.Remove, pin)) == EditStatus.Saved && server.ReadHeld(player)!.Pins.Count == 0, "remove last marker");
Check(Send(new(EditKind.Paste)) == EditStatus.Stale, "empty clipboard rejected");
var source = sheet.Clone();
var sourcePin = new Waypoint(10, 12, 0, "circle", "A");
MapWaypoints.Write(source, new() { [sourcePin.Id] = sourcePin });
bag[1] = new DummySlot(source);
Check(Sheets.AtlasPages(player).Count == 2, "atlas hotbar pages");
held.Itemstack = source;
clock += 2000;
Check(server.Apply(player, Sheets.Revision(source), new(EditKind.Copy)) == EditStatus.Saved, "clipboard stores server source");
held.Itemstack = sheet;
MapAttributes.SetLock(source.Attributes, new MapLock("bob", "Bob"));
Check(Send(new(EditKind.Paste)) == EditStatus.Stale && server.ReadHeld(player)!.Pins.Count == 0, "source locked after copy");
MapAttributes.SetLock(source.Attributes, null);
bag[1].Itemstack = null;
Check(Send(new(EditKind.Paste)) == EditStatus.Stale, "source no longer carried");
backpack[2].Itemstack = source;
Check(Send(new(EditKind.Paste)) == EditStatus.Saved && server.ReadHeld(player)!.Pins.Single().Id == sourcePin.Id, "paste from backpack without touching creative inventory and preserve source ID");
clock += 121000;
Check(Send(new(EditKind.Paste)) == EditStatus.Stale, "clipboard expiry");
Check(Send(new(EditKind.Remove, new("", 0, 0, Id: sourcePin.Id))) == EditStatus.Saved, "clear copied marker");
Check(Send(new(EditKind.Add, new MapPin("a", 1, 2, "../file"))) == EditStatus.Invalid, "invalid icon");
Check(Send(new(EditKind.Add, new MapPin("a", 1, 2, Color: 42))) == EditStatus.Invalid, "arbitrary color blocked");
var submitted = new MapEdit(EditKind.Sketch, Sketch: sketch, ApplyTerritory: true);
using (server.RegisterTerritoryHandler((_, _) => false))
    Check(Send(submitted) == EditStatus.Denied && server.ReadHeld(player)!.Sketch == null, "territory veto does not write");
using (server.RegisterTerritoryHandler((_, view) => view.Sketch!.Areas.Single().Name == "Lake"))
    Check(Send(submitted) == EditStatus.Saved, "explicit territory handler");
MapDrawingSaveRequest? deletion = null;
var clientChannel = Stub.Make<IClientNetworkChannel>((m, args) =>
{
    if (m == "SendPacket" && args?[0] is MapDrawingSaveRequest packet) deletion = packet;
    return null;
});
AccessTools.Field(typeof(MapClient), "channel").SetValue(local, clientChannel);
var action = AccessTools.Method(typeof(MapClient), "AreaAction");
Lang.AvailableLanguages["en"] = Stub.Make<ITranslationService>((method, args) => method switch
{
    "HasTranslation" => true, "Get" => args![0], _ => null
});
Lang.ChangeLanguage("en");
ItemHooks.Acquire();
try
{
    action.Invoke(local, [2, snapshot.Revision, 0, "delete"]);
    Check(deletion == null, "stale area row cannot target replacement sheet");
    action.Invoke(local, [2, Sheets.Revision(sheet), 0, "delete"]);
    Check(deletion is { SetTerritory: false, HotbarSlot: 2 } && deletion.MapFingerprint == Sheets.Revision(sheet)
        && MapDrawingDocument.Decode(deletion.Document, paper).Lines.Count == 0, "waypoint deletion submits without a dialog or territory edit");
    clock += 2000;
    AccessTools.Method(typeof(MapServer), "Sketch").Invoke(server, [player, deletion]);
    Check(server.ReadHeld(player)!.Sketch == null, "last area deletion persists after server validation");
}
finally { ItemHooks.Release(); }
var rev = Sheets.Revision(sheet);
Check(Task.Run(() => server.Apply(player, rev, add)).GetAwaiter().GetResult() == EditStatus.Denied, "off-thread write denied");
actor.Alive = false;
Check(Send(new(EditKind.Remove, pin)) == EditStatus.Denied, "dead player denied");
Console.WriteLine($"{passed} checks passed.");

public class Stub : DispatchProxy
{
    private System.Func<string, object?[]?, object?> call = null!;
    public static T Make<T>(System.Func<string, object?[]?, object?> resolve) where T : class
    {
        var value = Create<T, Stub>();
        ((Stub)(object)value).call = resolve;
        return value;
    }
    protected override object? Invoke(MethodInfo? m, object?[]? args)
    {
        var result = call(m!.Name, args);
        return result ?? (m.ReturnType != typeof(void) && m.ReturnType.IsValueType ? Activator.CreateInstance(m.ReturnType) : null);
    }
}

public sealed class MapReader() : Vintagestory.Client.NoObf.ClientPlayer(null!), IClientPlayer
{
    public IPlayerInventoryManager Inventory = null!;
    IPlayerInventoryManager IPlayer.InventoryManager => Inventory;
}

public sealed class Player() : Vintagestory.Server.ServerPlayer(null!, null!), IServerPlayer
{
    public EntityPlayer Actor = null!;
    public IPlayerInventoryManager Inventory = null!;
    public IWorldPlayerData Data = null!;
    public bool Admin;
    EntityPlayer IPlayer.Entity => Actor;
    string IPlayer.PlayerUID => "alice";
    string IPlayer.PlayerName => "Alice";
    IWorldPlayerData IPlayer.WorldData => Data;
    IPlayerInventoryManager IPlayer.InventoryManager => Inventory;
    void IServerPlayer.SendMessage(int groupId, string message, EnumChatType chatType, string? data) { }
    public override EnumClientState ConnectionState => EnumClientState.Playing;
    public override bool HasPrivilege(string privilegeCode) => Admin && privilegeCode == Privilege.controlserver;
}

public sealed class Bag() : InventoryBasePlayer("hotbar", "alice", null!)
{
    private readonly ItemSlot[] slots = Enumerable.Range(0, 12).Select(_ => (ItemSlot)new DummySlot()).ToArray();
    public override int Count => slots.Length;
    public override ItemSlot this[int slotId] { get => slots[slotId]; set => slots[slotId] = value; }
    public override void FromTreeAttributes(ITreeAttribute tree) { }
    public override void ToTreeAttributes(ITreeAttribute tree) { }
}
