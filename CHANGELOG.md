# 更新日志 / Changelog

## 1.0.0 — 2026-12-29

**中文**
- `.imma` 隐藏坐标、自动重绘和自动记录勘探结果仅管理员可见和可改。服务器验证权限，客户端保存时也会过滤非管理员对这些项目的修改。
- 整理仓库构建入口和忽略规则，增加解决方案与统一构建脚本，包和检查输出统一写入 `artifacts/`。
- 修复删除范围时弹出空列表的问题。标记列表直接提交删除，绘图窗口中可撤销删除并管理未命名范围。
- 副手持木炭笔等书写工具时，已有手绘的地图右键原地刷新并保留范围。仅空副手右键打开标记列表。
- 移除内置污染图层、区块采样和相关配置。保留其他模组可用的通用图层接口。
- 顶部导航默认隐藏距离，可在 `.imma` 开启。
- 图册底部改用游戏默认字体显示“上一页”和“下一页”，修复箭头显示为方框的问题。
- 默认禁用时空齿轮升级的纸莎草和羊皮纸地图。服务器可通过 `AllowTemporalMaps` 重新开启。
- 粘贴标记时只验证快捷栏、背包和副手中的源图，避开未初始化的创造栏。
- 恢复屏幕顶部固定航点图标和名称，默认显示 200 格内的目标。
- 统一管理原生纸图的首次绘制、重绘、航点、坐标显示、手绘、挂图与拓印。使用 `.imma` 调整显示。
- 增加带区域编号的领地投影，服务端校验修改权限并限制操作频率。

**English**
- Hide Coordinates, Automatic Map Update and Automatic Prospecting are visible and editable only by administrators in `.imma`. The server verifies privileges, and client saves filter changes to these options for non-admins.
- Organized repository build files and ignore rules, added a solution and unified build script, and moved package and check output to `artifacts/`.
- Fixed the empty dialog after area deletion. The waypoint list submits deletions directly. The drawing editor supports undo and unnamed areas.
- Right-clicking with a writing tool refreshes terrain in place on annotated maps. Only an empty offhand opens the waypoint list on right-click.
- Removed the built-in pollution layer, chunk sampling and related settings. Other mods can still use the general overlay API.
- Navigation distances are hidden by default and can be enabled in `.imma`.
- Replaced missing atlas arrow glyphs with localized Previous and Next buttons using the default game font.
- Disabled temporal gear upgrades for papyrus and parchment maps by default. Servers can re-enable them with `AllowTemporalMaps`.
- Check clipboard ownership only in the hotbar, backpack and offhand, avoiding uninitialized creative slots.
- Restored pinned waypoint icons and names at the top of the screen, enabled within 200 blocks by default.
- Centralized native paper map drawing, redraws, waypoints, coordinate display, sketches, mounting and printing. Use `.imma` for display settings.
- Added indexed territory projection with server-side authorization and rate limits.
