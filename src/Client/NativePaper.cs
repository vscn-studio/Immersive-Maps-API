using HarmonyLib;
using ImmersiveMaps.Items;
using ImmersiveMaps.Rendering;
using Vintagestory.API.Client;
using Vintagestory.API.Common;

namespace ImmersiveMapsAPI;

// Reuse the upstream paper template and layer factory. No per-sheet GPU allocation,
// custom shape, terrain UVs, chunk requests, markers or player dots on blank paper.
internal sealed class NativePaper : IDisposable
{
    private readonly Dictionary<ItemMap, MultiTextureMeshRef> blanks = new();

    internal void Show(ICoreClientAPI api, ItemMap item, ref ItemRenderInfo info)
    {
        if (!blanks.TryGetValue(item, out var model))
        {
            var system = api.ModLoader.GetModSystem<MapRenderSystem>();
            if (system == null) return;
            var template = ImmersiveMapCompatibility.Call(system, "GetTemplate", item)!;
            int Texture(string key) => ((LoadedTexture)ImmersiveMapCompatibility.Property(template, key)!).TextureId;
            int paper = Texture("BlankTerrainTexture"), border = Texture("BorderTexture");
            var factory = AccessTools.Method(typeof(MapRenderSystem).Assembly.GetType("ImmersiveMaps.Rendering.MapPainter"), "CreateLayerQuad");
            MeshRef Layer(int texture, float z) => api.Render.UploadMesh((MeshData)factory.Invoke(null, [texture, z, true])!);
            var back = (MeshRef)ImmersiveMapCompatibility.Property(template, "BackMesh")!;
            model = new MultiTextureMeshRef([Layer(paper, 0), Layer(border, .01f), back],
                [paper, border, Texture("BackTexture")]);
            blanks.Add(item, model);
        }
        info.ModelRef = model;
        info.CullFaces = true;
        info.NormalShaded = false;
    }

    public void Dispose()
    {
        foreach (var model in blanks.Values)
        {
            // The template owns the third mesh and all three textures.
            model.meshrefs[0].Dispose();
            model.meshrefs[1].Dispose();
        }
        blanks.Clear();
    }
}

// A loaded map piece can exist before all its columns have pixels. Schedule two
// bounded follow-up paints after a stroke, using the native render budget.
internal sealed class TerrainRefresh
{
    private int? version;
    private int attempts;
    private long next;
    internal bool Due(int current, long now)
    {
        if (version != current)
        {
            version = current;
            attempts = 2;
            next = now + 1500;
            return true;
        }
        if (attempts == 0 || now < next) return false;
        attempts--;
        next = now + 3000;
        return true;
    }
}
