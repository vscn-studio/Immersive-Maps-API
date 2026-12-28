using ProtoBuf;

namespace ImmersiveMapsAPI;

[ProtoContract]
internal sealed class MapMarkerClipboardRequest
{
    [ProtoMember(1)] public string Action { get; set; } = "";
    [ProtoMember(2)] public int HotbarSlot { get; set; }
    [ProtoMember(3)] public string MapFingerprint { get; set; } = "";
}

[ProtoContract]
internal sealed class MapDrawingSaveRequest
{
    [ProtoMember(1)] public int HotbarSlot { get; set; }
    [ProtoMember(2)] public string MapFingerprint { get; set; } = "";
    [ProtoMember(3)] public byte[] Document { get; set; } = [];
    [ProtoMember(4)] public bool SetTerritory { get; set; }
    [ProtoMember(5)] public string RequestId { get; set; } = "";
}
[ProtoContract]
internal sealed class MapEditResult
{
    [ProtoMember(1)] public string RequestId { get; set; } = "";
    [ProtoMember(2)] public bool Success { get; set; }
    [ProtoMember(3)] public string MessageKey { get; set; } = "map-draw-invalid";
}

[ProtoContract]
internal sealed class MapMarkerScaleRequest
{
    [ProtoMember(1)] public int HotbarSlot { get; set; }
    [ProtoMember(2)] public string MapFingerprint { get; set; } = "";
    [ProtoMember(3)] public string MarkerId { get; set; } = "";
    [ProtoMember(4)] public double Scale { get; set; } = 1;
    [ProtoMember(5)] public string RequestId { get; set; } = "";
}
