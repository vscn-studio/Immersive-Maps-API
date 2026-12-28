# Immersive Maps API

HansJack · `immersivemapsapi` 1.0.0 · Vintage Story 1.22.7 · Immersive Maps 1.2.1

## 安装

将 `artifacts/immersivemapsapi_1.0.0.zip` 和原作者 Woeful_Wolf 的 `immersivemaps_1.2.1.zip` 分别放进服务端和客户端的 Mods 文件夹。单机只需放一次。原模组 DLL 和美术资源未打入扩展包。除游戏外只依赖 Immersive Maps。

在聊天框输入 **`.imma`** 打开快捷设置。左边调整图标、字体、玩家标记、手持缩放、高度、墙图显示距离和亮度，右边调整导航、朝北、位置提示和图层。服务器禁用的项目会隐藏。隐藏坐标、自动重绘和自动记录勘探结果只向管理员显示，服务器会再次校验管理员权限。点保存写入本地配置。底部可直接打开标记列表、范围绘制和快捷栏图册，跳转前请先保存要保留的设置。

## 用法

| 操作 | 结果 |
| --- | --- |
| 按原配方制作纸莎草或羊皮纸地图 | 默认得到空白纸图。主手持图、副手持书写工具，右键进行首次绘制 |
| 持已绘制的地图按原模组热键 P，或空副手右键 | 打开标记列表，可命名、锁定、添加标记、编辑备注、固定标记、调整单个标记大小 |
| 主手持普通地图、副手持笔右键 | 无手绘内容时，以玩家当前位置重绘。已有手绘内容时，在原中心和原角度刷新地形，保留范围和备注。锁定期间无法重绘 |
| R 或 Shift＋R | 按上游规则旋转地图。已锁定、已有手绘数据或开启朝北显示时，旋转受限 |
| 复制标记 → 切换主手地图 → 粘贴标记 | 保留原标记 ID，同 ID 不覆盖。源图需继续留在自己的物品栏且未锁定、未改动。剪贴板有效期 120 秒 |
| 绘制范围 | 左键绘制闭合区域，支持吸附、交叉分区、撤销、命名、颜色和备注。范围列表也列出未命名区域 |
| 删除范围 | 在标记列表点击删除会直接提交纸图修改，不变更领地。绘图窗口内删除后可撤销，点击保存才写入纸图 |
| Ctrl＋右键对准支撑面 | 贴附普通纸图或空白纸。沿已贴空白纸边缘可继续贴纸，允许跨格。纸莎草宽 12 体素，羊皮纸宽 16 体素 |
| Shift＋右键对准贴好的空白纸 | 主手持未锁定的原图，副手持工具，复制到相连的纸面。按实际覆盖的纸张数计费。取回时保留最近复制的地图数据 |
| Ctrl＋左键 | 取回有建造权限的贴图。背包满时掉落在脚边 |
| `.imma` → 图册 | 只读翻看快捷栏前十格中的已绘制普通地图。复用原模组地形缓存，不能获取未探索地形 |
| 固定标记 | 图外标记投影到纸边。主手或副手持已绘制的地图时，屏幕顶部显示视野内固定航点的图标和名称。主手优先，跟随视角移动，最多同时显示 12 个。距离默认隐藏，可在 `.imma` 开启“显示航点距离” |

## 配置

首次启动生成 `ModConfig/immersivemapsapi-server.json`，首次进入客户端生成 `ModConfig/immersivemapsapi-client.json`。样例在 [config](config) 中。服务器修改后重新启动，客户端快捷设置保存后生效。

| 服务端字段 | 作用 |
| --- | --- |
| `EnableNativeTools`、`ExtraWritingTools` | 启用原模组书写工具和完整物品 ID 白名单。默认增加 `game:inkandquill`，单次只支持一件工具，禁止通配符 |
| `ExtraToolUses` | 没有正常耐久的额外书写工具，默认可用 1000 次。剩余使用量按物品属性计算。已有耐久的工具走游戏原生扣耐久逻辑 |
| `AllowHotbarTools` | 默认关闭。开启后仅在副手为空时查找快捷栏前十格的工具 |
| `RequireFirstStroke` | 默认开启。关闭后，手持空白纸会自动初始化 |
| `AllowTemporalMaps` | 默认关闭。禁止使用时空齿轮升级纸莎草和羊皮纸地图，禁用已有时空图并隐藏其手册和创造栏条目。普通地图不受影响。已有配置保留原值，需手动改为 `false` 才会禁用 |
| `RequireLoreForTemporalMaps` | 默认关闭。仅在 `AllowTemporalMaps=true` 时生效。开启后，只有开启传说内容的世界允许时空地图 |
| `HideCoordinates`、`AllowRemoteWaypoints` | 默认隐藏坐标并限制位置。只有前者关闭且后者开启时允许手动指定坐标。普通新增标记采用服务端玩家位置，编辑保留原位置 |
| `AllowNavigation`、`NavigationRange`、`ShowDistances` | 顶部导航条、显示半径和距离显示权限。默认半径 200 格，范围 10–1024。服务器默认允许玩家自行开启距离，客户端 `Distances` 默认关闭 |
| `AllowPlayerMarker`、`AllowNorthUp`、`AllowMapZoom` | 玩家标记和出界提示、朝北显示、手持缩放和只读图册 |
| `AllowDrawings`、`AllowMounting`、`AllowMarkerScale` | 纸图手绘、新贴图和单个标记缩放。禁用新贴图仍可取回已有纸图 |
| `AllowCopy`、`PasteWear`、`PrintWearPerSheet` | 标记复制和实体拓印开关，粘贴耗费和每张纸拓印耗费均默认 1，范围 1–100 |
| `AllowPinWhenLocked` | 默认关闭。可单独允许在锁定地图上切换固定状态 |
| `AllowAutoUpdate`、`AutoUpdateDistance` | 自动重绘默认关闭。服务器允许且玩家开启后，每两秒检查一次，最短重绘间隔五秒。默认移动 96 格触发，允许 32–480 格 |
| `AllowProspecting`、`AllowAutoProspecting` | 允许通过原模组记录 ID 保存勘探结果，自动保存需要服务端和客户端同时启用。只接受该玩家实际产生的读数 |
| `AllowOverlays`、`MaxOverlayCells` | 允许纸图叠加层。每层最多 1–512 个矩形，默认 512。玩家可用 `ShowOverlays` 隐藏 |
| `OverlayIntervalMs` | 服务端同玩家同图层的最小推送间隔，默认 1000 毫秒，范围 500–60000 |
| `MaxWaypoints`、`EditIntervalMs` | 默认每图 128 点，范围 1–256。默认编辑间隔 300 毫秒，范围 150–5000 毫秒 |

图标、字体、玩家标记缩放范围为 0.5–3，手持缩放为 0.7–1.6，手持高度为 −1 到 1。具体字段见 [客户端配置](config/immersivemapsapi-client.json)。

## 接管和迁移

本项目独立管理地图编辑、导航条、纸图显示、贴附和拓印。没有对三个 Seraph 模组的运行时检测、专用补丁或配置依赖。迁移前请备份存档，先用旧版取下挂图、绘制旧空白物品、解锁并拆回缝合图。升级时同步替换所有旧包，避免重复扣费或重复显示。

已有普通纸图的旧手绘和标记缩放属性可读取。修改对应内容时写入当前项目的新键，清空也会删除原键。旧项目的专属物品、方块和领地存档不会自动转换。

- 自动标记可通过 `IServerMaps.Apply` 提交，并订阅 `Changed`。领地提交需要服务端注册 `RegisterTerritoryHandler`，由领地系统核实权限、检测重叠并保存。
- 其他模组可以通过 `SendOverlay` 向指定玩家推送已授权的图层，或用 `SetOverlay` 显示已有的本地数据。纸图默认没有附加图层。接入示例见 [API.md](API.md)。

## 纸图渲染

空白纸图与绘制后使用相同的原物品 ID、配方和持握动画。空白时用原模组的纸面、边框和背面，不创建地形或标记贴图。首次落笔由服务器写入中心和旋转角度。即使站在原地，成功重绘也会更新版本。客户端收到新版本时请求原模组刷新，并在约 1.5 秒、4.5 秒后各补绘一次，以等待地形贴图就绪。地图只显示原模组可用的数据，纸上不保存地形像素。

墙图始终保留实体纸底。正面在设定范围内显示地形和标记，超出范围或原模组数据尚未就绪时仍能看见纸面。客户端 `MountedRange` 默认 48 格，范围 8–64。`MountedBrightness` 默认 32，范围 0–96，设为 0 使用环境光。两项可在 `.imma` 调整。

## 构建和检查

使用 .NET 10 SDK。构建脚本默认查找相邻的 `vs_client_linux-x64_1.22.7/vintagestory` 游戏目录和用户下载文件夹中的上游 ZIP。可以传入 `-VintageStoryPath`、`-ImmersiveMapsZip`，也可以用环境变量 `VINTAGE_STORY`、`ImmersiveZip` 或 `ImmersiveDll` 指定其他路径。

```powershell
.\build.ps1 -RunTests
```

构建包和检查输出写入被 Git 忽略的 `artifacts/`。解决方案文件为 `ImmersiveMapsAPI.slnx`。单独构建时使用 `dotnet build ImmersiveMapsAPI.slnx -c Release`，单独测试可运行 `dotnet run --project tests/Checks.csproj -c Release`。

自动检查通过真实 1.2.1 的物品交互和渲染方法，模拟玩家、物品栏、网络和图形接口。覆盖首笔、同位置重绘、图层更新、挂图朝向、裁剪、权限和限流。实机复核时可在已探索区域分别制作两种纸图，短按右键后保持位置再次重绘，再将图贴到四面墙、地面和天花板，检查斜视、切换距离、区块重载与拓印接缝。图形接口模拟无法检验实际画面。

测试工程只在本地使用游戏和上游引用。打包目标只收录扩展 DLL、modinfo、更新日志和 assets。

参考 [Immersive Maps 评论区](https://mods.vintagestory.at/immersivemaps#comments)。纸图、挂图、绘图和导航实现改编自 HansJack 提供的 Seraph 项目。
