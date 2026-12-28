using Vintagestory.API.Datastructures;
using Vintagestory.API.Common;

namespace ImmersiveMapsAPI;

public sealed class RecordedPaperMap
{
    public const int VisibleSize = 288; // Immersive Maps 1.2.1: 96 * (5 - 2).
    public int MapWidth { get; init; } = VisibleSize;
    public int CenterX { get; init; }
    public int CenterZ { get; init; }
    public int Dimension { get; init; }
    public float Rotation { get; init; }
    public int HalfExtent => (int)Math.Ceiling(MapWidth / 2.0 * (Math.Abs(Math.Cos(Rotation)) + Math.Abs(Math.Sin(Rotation))));
    public int Size => HalfExtent * 2;
    public long Left => (long)CenterX - HalfExtent;
    public long Top => (long)CenterZ - HalfExtent;

    public static bool IsPaperMap(ItemStack? stack) => stack?.Collectible?.Code?.ToString() is "immersivemaps:map-papyrus" or "immersivemaps:map-parchment";

    public static RecordedPaperMap? Describe(ItemStack? stack)
        => Describe(stack, stack?.Collectible?.Code);

    internal static RecordedPaperMap? Describe(ItemStack? stack, AssetLocation? material)
    {
        if (material?.ToString() is not ("immersivemaps:map-papyrus" or "immersivemaps:map-parchment")
            || stack?.Attributes.HasAttribute("mapPositionX") != true || !stack.Attributes.HasAttribute("mapRotation")) return null;
        float rotation = stack.Attributes.GetFloat("mapRotation");
        if (!float.IsFinite(rotation)) return null;
        var position = stack.Attributes.GetBlockPos("mapPosition");
        return new RecordedPaperMap
        {
            MapWidth = material.Path == "map-parchment" ? 480 : VisibleSize,
            CenterX = stack.Attributes.GetInt("mapPositionX"), CenterZ = stack.Attributes.GetInt("mapPositionZ"),
            Dimension = position?.dimension ?? 0, Rotation = rotation % (2 * MathF.PI)
        };
    }

    public bool Contains(double x, double z)
    {
        double dx = x - CenterX, dz = z - CenterZ;
        double cos = Math.Cos(Rotation), sin = Math.Sin(Rotation);
        return Math.Abs(cos * dx + sin * dz) < MapWidth / 2.0 && Math.Abs(-sin * dx + cos * dz) < MapWidth / 2.0;
    }

}
