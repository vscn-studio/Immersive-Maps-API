using Newtonsoft.Json;
using Vintagestory.API.Common;

namespace ImmersiveMapsAPI;

internal static class MapMarkerScales
{
    private const string Attribute = "immersivemapsapi-marker-scales";
    private const string OldAttribute = "vsscsMarkerScales";

    internal static string Json(ItemStack stack) => stack.Attributes.GetString(
        stack.Attributes.HasAttribute(Attribute) ? Attribute : OldAttribute, "");

    internal static Dictionary<string, double> Read(ItemStack stack)
    {
        try
        {
            string json = Json(stack);
            if (json.Length is 0 or > 30000) return [];
            var data = JsonConvert.DeserializeObject<Dictionary<string, double>>(json, new JsonSerializerSettings { MaxDepth = 4, TypeNameHandling = TypeNameHandling.None, MetadataPropertyHandling = MetadataPropertyHandling.Ignore }) ?? [];
            return data.Where(p => p.Key.Length <= 128 && double.IsFinite(p.Value) && p.Value >= .5 && p.Value <= 3)
                .Take(512).ToDictionary();
        }
        catch (JsonException) { return []; }
    }
    internal static void Write(ItemStack stack, Dictionary<string, double> scales)
    {
        string json = JsonConvert.SerializeObject(scales);
        if (scales.Count > 512 || json.Length > 30000) throw new InvalidDataException("Too many marker sizes.");
        if (scales.Count == 0) stack.Attributes.RemoveAttribute(Attribute);
        else stack.Attributes.SetString(Attribute, json);
        stack.Attributes.RemoveAttribute(OldAttribute);
    }
}
