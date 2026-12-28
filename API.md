# Immersive Maps API v1 接入

项目引用 `ImmersiveMapsAPI.dll`，设置 `Private="false"`，在调用方 modinfo.json 的 dependencies 加入 `"immersivemapsapi": "1.0.0"`。使用命名空间 `ImmersiveMapsAPI`。公开契约见 [Api.cs](src/Api.cs)，规则见 [Configuration.cs](src/Configuration.cs)。

模组执行顺序是 1.2。建议消费者的 `ExecuteOrder()` 返回 1.3 或更高，或者在世界准备好后读取系统。客户端使用 `Client`，服务端使用 `Server`。服务端入口只接受游戏主线程、当前在线且存活的真实玩家。异步回调请用 `api.Event.EnqueueMainThreadTask` 返回游戏线程，并重新获取玩家与地图。

## 自动标记示例

```csharp
using ImmersiveMapsAPI;
using Vintagestory.API.Server;

static EditStatus MarkCamp(ICoreServerAPI api, IServerPlayer player)
{
    var maps = api.ModLoader.GetModSystem<ImmersiveMapsApiSystem>()?.Server;
    if (maps?.ReadHeld(player) is not { } held) return EditStatus.Denied;
    var pos = player.Entity.Pos.AsBlockPos;
    var pin = new MapPin("营地", pos.X, pos.Z, Icon: "home", Pinned: true);
    return maps.Apply(player, held.Revision, new MapEdit(EditKind.Add, pin));
}
```

由服务器已确认的游戏事件触发该函数。客户端传入的玩家 UID、物品、世界坐标和勘探结果不能作为信任依据。默认会把普通新增标记锚定在玩家脚下，勘探通过原模组服务端持有的读数生成。颜色 0 取原模组默认值，其他颜色从 `Sheets.Palette(api.World)` 选择。图标用名称，例如 `circle`、`home`、`propick`，禁止传入路径。

## 读取和编辑

- `Sheets.IsBlank(stack)` 判断是否为原模组未绘制的普通纸图。可将 `Sheets.BlankRevision(stack)` 返回的非空版本传给 `Apply` 并指定 `EditKind.Recenter` 进行首次绘制，受工具、锁定和编辑频率约束。
- `Sheets.Read(stack)` 和 `Server.ReadHeld(player)` 返回与游戏对象分离的快照，空白纸、旧缝合图或无法解析的地图返回 null。坐标使用世界绝对方块坐标，旋转为弧度。纸莎草宽 288 格，羊皮纸宽 480 格。
- `MapSnapshot.Contains(x,z)` 判断点是否位于旋转后的纸面。用 `ToPaper(x,z)` 取得归一化坐标，中心是 (0.5, 0.5)。`Sheets.AtlasPages(player)` 只读前十个快捷栏槽位。
- `Revision` 是物品类型和属性的内容摘要，用于拒绝过期修改。同内容物品可能得到相同摘要。它既不证明身份也不授予权限。每次写入前重新读取，遇到 `Stale` 请刷新界面。
- `IServerMaps.Changed` 在编辑提交后通知玩家 UID、操作类型、版本和相关标记 ID。复制到剪贴板和其他模组直接改写物品不会触发它。首次落笔和原地刷新均触发 Recenter。在 `Dispose` 中取消订阅。不要在通知里递归提交或每帧解析地图。

| EditKind | MapEdit 参数及行为 |
| --- | --- |
| Add、Edit | 传完整 MapPin，新增 ID 由服务端生成。编辑保留原 ID，内容和备注从请求写入。缩放单独提交 |
| Notes、Pin、Scale、Remove | 用快照里的原始标记，通过 `pin with { Notes = "…" }`、`Pinned`、`Scale` 设置目标字段，移除仅使用 ID |
| Rename、Lock、Unlock | 传 Name 或只指定动作。只有锁定者能解锁 |
| Rotate、Recenter | 传 Rotation 或使用服务端当前位置，已有手绘时禁止改变纸图的基准。玩家手持笔右键可在原中心刷新地形，触发 Recenter 通知并更新版本 |
| Copy、Paste | 复制当前主手标记，切换目标后取新 Revision 再粘贴。只合并新 ID |
| Sketch | 写入完整 MapSketch。空 Lines 和 Areas 可清除绘图。设置 ApplyTerritory 时使用独立的领地回调 |
| Prospect | 仅供可信服务端模组提交已经核实的勘探点，位置需在世界内。此动作不作为客户端通用写接口 |

返回值为 `Saved`、`Unchanged`、`Stale`、`Busy`、`Locked`、`MissingTool`、`Denied`、`Invalid` 或 `Limit`。对 Busy 应等待下一次实际操作，避免循环重试。服务端规则通过 `Server.Rules` 读取，玩家偏好通过 `Client.Preferences` 读取。`MapRules.IsAdmin` 是服务器按玩家发送的界面能力标记，只用于客户端显示管理员选项，不代表服务端授权。服务端操作仍须通过玩家权限和请求内容校验。

## 闭合范围与部落领地

普通绘图只保存纸图内容。接入部落系统时在服务端注册唯一的 `RegisterTerritoryHandler`，保存返回的 IDisposable，停服或卸载时释放。建议在玩家加入前注册，服务端同步策略时才会显示领地选项。

```csharp
IDisposable registration = maps.RegisterTerritoryHandler((player, proposed) =>
{
    if (!tribes.IsLeader(player.PlayerUID, proposed.Dimension)) return false;
    var cells = Sheets.EnclosedCells(proposed);
    return cells.Count > 0 && tribes.TryReplaceClaim(player, proposed.Dimension, cells);
});
```

示例中的 `tribes` 是接入方的领地服务。`Sheets.EnclosedCells` 根据纸面旋转返回包含闭合边界的方块中心。请在提交时计算一次。接入方需检查首领身份、核心、连通性、领地额度、已有领地重叠、原版领地权限，再原子保存。回调失败或缺失时拒绝操作。若需要跨模组事务恢复，应由接入方记录并协调持久化，回调与游戏存档之间没有分布式事务。

需要保留区域名称时，改用 `Sheets.ProjectTerritory(proposed)`。结果中的 `X`、`Z` 是世界方块列坐标，`AreaIndex` 是 `proposed.Sketch.Areas` 的零基索引。边界和未命名区域为 -1。请在核实身份后再投影，避免每帧重复计算。

## 导航条

设置 `MapPin.Pinned = true` 或使用 `EditKind.Pin` 固定航点。玩家主手或副手持该图时，顶部 HUD 根据相机方向显示范围内的航点。服务端通过 `AllowNavigation`、`NavigationRange` 和 `ShowDistances` 控制，玩家用 `.imma` 调整 `Navigation` 和 `Distances`。距离按 X、Z 水平距离取整，显示单位为 m。使用已有物品属性，无需额外请求坐标。

## 纸图图层

客户端可以调用 `OpenSettings()`、`OpenWaypoints()`、`OpenDrawing()` 和 `OpenAtlas()`。在游戏主线程更新已授权的本地数据，参数中的 X、Z 是矩形最小端的绝对方块坐标。颜色格式为 `0xAARRGGBB`，绘制时透明度上限为 65%。

```csharp
var client = capi.ModLoader.GetModSystem<ImmersiveMapsApiSystem>()?.Client;
client?.SetOverlay("example:survey", new[] { new OverlayCell(dimension, x, z, 32, 32, 0x4069b34c) });
// 在数据失效或卸载的回调中另行调用下行代码
// client?.SetOverlay("example:survey", Array.Empty<OverlayCell>());
```

服务端也可以单向推送。下面示例使用玩家有权查看的测绘区域。批量提交时一次传入整个图层的矩形列表。

```csharp
var server = api.ModLoader.GetModSystem<ImmersiveMapsApiSystem>()?.Server;
var cell = new OverlayCell(dimension, x, z, 32, 32, 0x4069b34c);
bool sent = server?.SendOverlay(player, "example:survey", new[] { cell }) == true;
// 在权限撤销或数据失效的回调中另行调用下行代码
// server?.SendOverlay(player, "example:survey", Array.Empty<OverlayCell>());
```

- `SendOverlay` 要求玩家在线、存活、主手持已绘制的普通纸图，矩形与该图的外接框相交、位于世界范围内且维度相符。数据提供方必须事先检查探索记录和读取权限。重叠检查无法证明玩家有查看权。
- 服务器按玩家和图层限制推送频率，允许立即撤销。超过 15 秒或三个推送间隔中的较大值未更新时，客户端自动清除远程图层。相同内容刷新有效期不会重绘。客户端关闭显示后，提供方仍需自行控制发送。
- 本机和服务端的同名图层彼此独立。客户端合计最多 8 层，每层默认最多 512 个矩形，单边 1–512 格。图层 ID 长度 1–64，允许 ASCII 字母、数字及 `:.-_` 中的半角符号。使用类似 `modid:layer` 的名字。空列表删除，非空列表整体替换。拒绝时返回 false，服务端返回 true 表示发出或已撤销，客户端容量不足时会忽略新图层。
- 只在当前主手普通纸图上绘制，数据不会写入物品、复制品或挂图。避免逐帧更新。扩展没有供玩家请求任意区域的网络入口。

## 安全和维护

扩展没有远程修改服务器配置、发送整张地图、任意读取背包或按客户端指定坐标请求地形的接口。原模组 1.2.1 的九种服务端请求由扩展接管，旧副手整表合并入口关闭。普通编辑包限制 4096 字节，绘图包 30512 字节，两个频道共享每玩家每秒 20 包的前置限制。绘图保存额外限制每人 1500 毫秒一次、全服 100 毫秒一次。压缩数据最多 30000 字节，解压最多 600000 字节，最多 128 条线、4000 个点、128 个区域。图形路径总长度另有限制。

服务端分别校验身份、手持槽、锁、书写工具、世界范围、数量与序列化容量。原版协议没有 Revision 字段，原版操作按到达时的主手和槽位校验。扩展的绘图、缩放和剪贴板请求额外比对 Revision。服务端模组与游戏同进程运行，不能隔离已安装的恶意 DLL。坐标与玩家点的显示限制用于正常客户端，无法阻止修改过的客户端读取已经同步的数据。

使用 Harmony 对接上游内部方法。升级原模组前请重跑检查并验证实际窗口、贴图和多人同步。建议在测试存档用两名玩家确认锁定图拒绝修改、切换槽后旧请求失效、领地内禁止越权贴图和拓印，以及退出重连后剪贴板清空。
