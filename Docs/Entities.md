# 共享实体与房间坐标（F4）

[返回首页](../README.md) · [服务端插件](Plugins.md) · [设计与边界](Design.md) · [路线图与验收](Roadmap.md)

在同一个 Lounge 里，两人可以从不同方向瞄准同一盏灯。任一人按下 Grip 切换开关，同房玩家和后来加入的人都能看到灯的当前颜色与文字。另一个 Lounge 有自己独立的灯。

## 运行共享灯示例

[LoungeLamp](../Examples/LoungeLamp/LoungeLamp.cs) 是一个独立的 [MIT 示例](../Examples/LICENSE)。它只引用 API v2。首个稳定版发布前，请按同一份源码编译客户端、服务端与插件。

在仓库根目录使用 .NET 10 SDK 构建。

```sh
dotnet publish Server/SaberChat.Server.csproj -c Release -o artifacts/server
dotnet build Examples/LoungeLamp/LoungeLamp.csproj -c Release
```

将 `Examples/LoungeLamp/bin/Release/net10.0/` 的内容复制到 `artifacts/server/plugins/LoungeLamp/`。目录内应有 `LoungeLamp.dll`、`LoungeLamp.deps.json` 和 `LICENSE`，不用复制 `SaberChat.API.dll`。首次测试建议只装这个插件，避免 Access 示例限制加入房间 #2。

```sh
dotnet artifacts/server/SaberChat.Server.dll
```

1. 在控制台输入 `plugins`，确认 `saberchat.lounge.lamp` 已启用。
2. 玩家甲创建一个 Lounge，玩家乙加入同一房间。灯球直径为 0.36 米，位于槽位 1 的右前方和槽位 2 的左前方。站得较远时请先在游戏里移动到灯附近。
3. 关闭 SaberChat 面板和轮盘。用任一手柄指向灯球，看到高亮后按一下 Grip。灯球在灰蓝色的“休息室灯 · 关”和暖黄色的“休息室灯 · 开”之间切换。示例只改变球体颜色和标签，不改变场景光照。
4. 玩家丙晚加入时应看到当前状态。丙再创建另一个 Lounge，新灯应为关，原房间的操作不会影响它。Lobby 和 Practice 没有灯。
5. 控制台运行 `disable saberchat.lounge.lamp`，所有灯都应消失。运行 `enable saberchat.lounge.lamp`，插件会为已有 Lounge 创建新灯。运行 `unload saberchat.lounge.lamp` 卸载插件，`stop` 停服。

## 房间坐标

每个房间独立使用以米为单位、Y 轴向上的坐标系。服务端在快照里下发本机出生点。头手姿态已由 `LobbyMovement.ToRoom` 计入本地移动和转向。客户端按下表换算位置，不为出生点额外移动原生场景或追踪原点。

| 对象 | 位置计算 |
|---|---|
| 玩家出生点 | `Spawn(slot) = ((slot - 1) * 2, 0, 0)` |
| 玩家在房间里的位置 | `pose + Spawn(slot)` |
| 远端玩家在本机场景里的位置 | `pose + Spawn(remoteSlot) - localSpawn` |
| 实体在本机场景里的位置 | `entity.Position - localSpawn` |

灯的房间坐标为 `(1, 1.3, 1.8)`。在槽位 1 看来，它的 X 坐标是 1 米，在槽位 2 看来是 −1 米。名牌和空间语音跟随对应的玩家位置。

## 插件 API v2

[实体类型](../API/Entities.cs)包括形状、变换、颜色、标签和交互标记。插件用 `EntitySpec` 指定属性，用房间 ID 和实体 ID 一起定位物体。实体 ID 只在所属房间内唯一。

| 接口 | 用途 |
|---|---|
| `GetRoomEntities`、`TryGetEntity` | 获取房间实体的只读快照 |
| `SpawnEntity`、`UpdateEntity`、`RemoveEntity` | 创建、更新、删除实体。宿主绑定所有者，只有创建插件能修改或删除 |
| `EntityInteracted` | 交互通过服务端校验后，只有所有者插件收到会话、房间和实体快照 |
| `RoomDestroyed` | 空房回收后清理插件自己的房间状态 |

插件启用失败、停用、卸载或正常停服时，宿主移除该插件创建的实体并广播删除。示例在启用时扫描现有房间，也监听后续的 `RoomCreated` 事件。

## 同步和限制

[空间协议](../Shared/SpaceProtocol.cs)使用 `Ready`、`Snapshot`、`Delta`、`Interact` 四种包（15～18）。每次换房都会更新成员标识 `membership`。客户端拒绝旧房消息，换房、断线或超时时清除本地实体。

- 客户端每秒报告已应用的房间修订号，初始为 0。应用快照或增量后立即再次报告。仅差一版时，服务端补发最近一次增量。差距更大时发送完整快照。客户端忽略过期或重复更新，发现缺口后最多每 0.25 秒主动请求一次恢复。
- 每房最多 10 个实体，满快照最多 1006 字节。支持球体和方块，坐标各轴范围为 −100 至 100，旋转使用单位四元数，各轴尺寸范围为 0.05 至 10。标签最多 24 个 UTF-16 代码单元、48 个 UTF-8 字节，禁止控制字符、行分隔符和尖括号。
- 客户端只在主菜单显示实体，进歌时隐藏。射线检测不启用物理碰撞器。按下 Grip 时选择射线命中的最近可交互物体，距离上限为 3.3 米加最大尺寸的一半。手柄失追或 SaberChat 面板、轮盘占用输入时阻止交互。
- 服务器检查房间归属、已同步的修订号、请求序号和目标状态。同一会话的有效交互至少间隔 200 毫秒。最近 2 秒内的有效头手姿态中，至少有一个追踪点距物体中心不超过 3.5 米加最大尺寸的一半。瞄准判定在客户端进行。
- 交互请求走 UDP，丢失的按键请求不会自动重放。状态同步可以修复漏掉的实体更新。

本机模拟验证覆盖消息和插件行为。头显中的位置、瞄准手感和容器联机仍需实测。
