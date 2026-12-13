# 服务端插件指南

[返回首页](../README.md) · [共享实体与坐标](Entities.md) · [设计与边界](Design.md) · [路线图与验收](Roadmap.md)

本文介绍 SaberChat 的 C# 插件机制、公开接口和服主操作。客户端仍使用 `v0.8.0` 开发原型标识。请按同一次提交构建客户端、服务端和 API v2 插件。

## 架构与许可

- 公开接口位于 `API/SaberChat.API.csproj`（`net10.0`，命名空间 `SaberChat.API`，版本常量 `SaberChatApi.Version = 2`），独立采用 [MIT 许可](../API/LICENSE)。服务端发布产物中会附带 `SaberChat.API.LICENSE`，不会覆盖核心仓库的 GPL `LICENSE`。
- 独立示例位于 `Examples/Welcome`、`Examples/Access` 与 `Examples/LoungeLamp`（详见 [共享实体与坐标](Entities.md)），仅引用 `API/SaberChat.API.csproj`，采用 [MIT 许可](../Examples/LICENSE)。
- 服务端核心与共享协议仍采用 GPL-3.0-only 附带[独立插件额外许可](../PLUGIN_EXCEPTION)。使用当前已提供的服务端能力时，服主只需安装服务端插件，玩家无需额外安装插件。

## 目录约定与空服行为

服务端只在启动时扫描 `AppContext.BaseDirectory/plugins/` 下的**顶层子目录**，按目录名排序，加载与目录同名的程序集。下面列出相关文件。

```text
<服务端运行目录>/
  SaberChat.Server.dll
  SaberChat.API.dll
  SaberChat.API.LICENSE
  plugins/
    Welcome/
      Welcome.dll
      Welcome.deps.json
      LICENSE
    Access/
      Access.dll
      Access.deps.json
      LICENSE
```

- 如果 `plugins/` 目录不存在或为空，服务端照常启动，不会自动创建该目录。
- 每个插件在独立的可回收 `AssemblyLoadContext` 中加载，与宿主共用默认上下文中的 `SaberChat.API`。插件输出目录不应重复携带 `SaberChat.API.dll`。
- 如果入口 DLL 缺失、依赖清单损坏、入口类型不唯一、插件 ID 无效或重复、API 版本不匹配，宿主会跳过该插件。如果 `OnEnable` 抛出异常，宿主会清理插件注册的事件、命令及实体。**请检查启动日志**，确认准入插件成功启用后再开放服务。

## 构建、安装与运行

以下命令从仓库根目录执行（需要 .NET 10 SDK）。

### 1. 发布服务端与构建示例插件

```sh
dotnet publish Server/SaberChat.Server.csproj -c Release -o artifacts/server
dotnet build Examples/Welcome/Welcome.csproj -c Release
dotnet build Examples/Access/Access.csproj -c Release
```

将 `Examples/Welcome/bin/Release/net10.0/` 的内容复制到 `artifacts/server/plugins/Welcome/`。对 Access 重复同样的步骤，目标为 `artifacts/server/plugins/Access/`。确认每个目录内都有同名 DLL 和 `LICENSE`，且**不含** `SaberChat.API.dll`。

在仓库根目录启动服务端。

```sh
dotnet artifacts/server/SaberChat.Server.dll
```

### 2. Docker 挂载插件与交互式控制台

构建镜像时 `Deploy/Dockerfile` 会一并编译 `API/` 并将 `SaberChat.API.LICENSE` 随服务端发布到 `/app`。运行容器时将宿主机插件目录只读挂载到 `/app/plugins`，请先替换命令中的绝对路径。

```sh
docker build -f Deploy/Dockerfile -t saberchat-server:0.8.0 .
docker run --rm -i --name saberchat -p 127.0.0.1:38408:38408/udp \
  --mount type=bind,src=/absolute/path/plugins,dst=/app/plugins,readonly \
  saberchat-server:0.8.0
```

- 需要输入本机控制台命令时请附加 `-i`（或 `-it`）。
- 后台无交互运行或 stdin 遇到 EOF 时，控制台读取线程会自动退出，**服务端继续运行，不会停服**。

## 本机控制台命令

命令仅从服务端本机标准输入（stdin）后台读取，在主循环中串行限量执行（每轮最多 8 条），**不向 UDP 暴露**，也不提供远程管理命令或插件热重载。新增或替换插件 DLL 需重启服务端。

| 命令 | 说明 |
| --- | --- |
| `help` | 列出内置命令及当前已启用插件注册的命令 |
| `plugins` | 列出已加载插件的 ID、名称、版本与启停状态 |
| `enable <id>` | 启用已加载但处于停用状态的插件 |
| `disable <id>` | 停用插件，调用 `OnDisable` 并强制清理其事件、命令、实体与上下文 |
| `unload <id>` | 停用并卸载插件及其可回收 `AssemblyLoadContext` |
| `sessions` | 列出当前在线会话的临时 `Guid`、槽位、所在房间与昵称（不输出网络地址） |
| `rooms` | 列出当前房间编号、世界名与人数 |
| `stop` | 正常停服，按加载逆序停用并卸载全部插件 |

- 命令名与内置命令或其他已注册插件命令冲突时会被宿主拒绝。
- 停用、卸载或正常停服后，该插件之前拿到的 `IPluginContext` 会永久失效，不能再注册命令、订阅事件、查询状态或发送通知。

## 开发者接口与事件语义

插件项目只需引用 `API/SaberChat.API.csproj`。以下设置让插件与宿主共用 API 程序集。

```xml
<PropertyGroup>
  <TargetFramework>net10.0</TargetFramework>
  <ImplicitUsings>disable</ImplicitUsings>
  <EnableDynamicLoading>true</EnableDynamicLoading>
</PropertyGroup>
<ItemGroup>
  <ProjectReference Include="../../API/SaberChat.API.csproj">
    <Private>false</Private>
    <ExcludeAssets>runtime</ExcludeAssets>
  </ProjectReference>
</ItemGroup>
```

入口类须为 `public` 非抽象且带无参构造函数，实现 `IServerPlugin`。宿主在服务端主线程同步调用所有回调，并向插件提供只读快照 `SessionSnapshot`（临时 `Guid`、槽位、昵称、当前房间 ID）、`RoomSnapshot`（房间 ID、世界 ID、世界名、人数、是否默认大厅）与 `EntitySnapshot`（实体增改删查见 [共享实体与坐标](Entities.md)）。只在宿主回调中使用上下文。耗时操作会阻塞同一线程上的网络收发。

### 事件与执行顺序

| 事件 | 触发时机与语义 |
| --- | --- |
| `SessionJoined` | 每个新会话只触发一次，心跳不会重复触发。此时昵称通常尚未到达 |
| `SessionLeft` | 玩家主动离开或超时移除后触发，`TimedOut` 区分离开原因，快照保留离服前房间与昵称 |
| `BeforeCreateRoom` | 核心校验建房合法后、创建房间前触发，可调用 `Cancel(reason)` 拒绝 |
| `RoomCreateRejected` | 建房被核心或插件拒绝后触发，`CancelledByPlugin` 区分来源 |
| `RoomCreated` | 建房并移动成功、**旧房通知状态已清理**且目录快照已发出后触发 |
| `BeforeJoinRoom` | 目标房间存在且不同于当前房间时，在移动前触发，可调用 `Cancel(reason)` 拒绝 |
| `RoomJoinRejected` | 加入被核心（如房间不存在）或插件拒绝后触发 |
| `RoomJoined` | 换房成功、**旧房通知状态已清理**且目录快照已发出后触发 |
| `RoomDestroyed` | 空房回收清空实体并移除后触发，供插件清理房间状态 |
| `EntityInteracted` | 服务端完成交互校验后仅派发给实体所有者插件 |

- 普通事件和自定义命令抛出异常时，宿主记录错误，继续运行。**可取消事件的回调抛错时，宿主拒绝变更**，保持原房间、归属与人数不变，返回 `Unavailable` 并尝试通知玩家。
- 重试最近一次建房或加入请求时，相同 `(origin, request)` 返回缓存结果。更早的请求或已过期的 `origin` 返回 `Stale`，不会再次触发插件事件或意外切房。

## 可选文字通知与开发期升级说明

协议 v1 支持向单个会话发送文字通知。

- 客户端取得 `Browser.Membership` 且位于 `MainMenu`（主相机可用）后，每秒发送 `NoticeReady`（kind 13，携带 `membership`）。
- 插件通过 `IPluginContext.SendNotice(sessionId, message)` 按临时 `Guid` 发送通知。文本必须是有效 UTF-8，长度不超过 120 个 UTF-16 代码单元且编码后不超过 360 字节，禁止控制字符、行分隔符及 `<` / `>`。返回 `true` 表示已排队或尝试发送，客户端不回执。服务端拒绝任何来自客户端的 kind 14 通知包。
- 客户端首次对当前 `membership` 声明就绪前，服务端每会话最多缓存 4 条通知，收到匹配的 `NoticeReady` 后发出并清空。切房或离服时立即清空旧房通知。
- 客户端收到 `Notice`（kind 14）时校验 `slot` 与当前 `membership`，按 `sequence` 去重后写入日志并复用现有 `Notify` 在主菜单显示。
- 通知使用 UDP，可能丢失。玩家在打歌时暂停声明就绪且不显示主菜单提示。
- 首次稳定发布前不维护旧开发版兼容性。完成同步升级后，服主可以独立增删使用现有 API 的服务端插件。

## 可信代码边界

进程内 C# 插件与服务端共享进程权限，没有硬性线程、文件或网络沙盒，无法阻止恶意代码或非托管崩溃。服主应只部署来源可信且经审查的插件。插件内若自行启动后台线程或保留外部强引用，也会阻碍 `unload` 后的程序集回收。

## 内置示例与验证步骤

### 示例说明

- [Welcome](../Examples/Welcome/Welcome.cs) 使用 ID `saberchat.welcome`，订阅 `SessionJoined`，对每条新会话发送一次中文欢迎通知。
- [Access](../Examples/Access/Access.cs) 使用 ID `saberchat.access`，仅限制加入房间 `#2`，不限制建房者创建并进入该房间。服主通过 `allow <session-guid>` 临时放行在线会话。会话离开或插件停用后放行失效。
- [LoungeLamp](../Examples/LoungeLamp/LoungeLamp.cs) 使用 ID `saberchat.lounge.lamp`，在每个 `Lounge` 房间生成可交互共享灯球，构建与验证见 [共享实体与坐标](Entities.md)。

### 独立示例验证步骤

1. 在没有 `plugins/` 目录的情况下开服，确认正常启动且未自动生成 `plugins/`。
2. 放入 `plugins/Welcome/` 后重启，运行 `plugins` 确认 `saberchat.welcome` 处于启用状态。连接客户端进入主菜单后应收到一次中文欢迎提示，心跳不会重复触发。
3. 放入 `plugins/Access/` 后重启，玩家甲创建房间 `#2`。玩家乙尝试加入 `#2` 应被拒绝并留在原房间，支持通知的客户端能看到中文原因。
4. 在控制台运行 `sessions` 查看玩家乙的临时 `Guid`，执行 `allow <session-guid>`。乙再次加入 `#2` 应成功。乙断开重连后会获得新会话 `Guid`，再加入 `#2` 应重新被拒。
5. 执行 `disable saberchat.access` 或 `unload saberchat.access`，确认 `allow` 命令与拦截规则已清除，未放行的玩家乙可直接加入 `#2`。最后执行 `stop` 确认服务端正常退出。

> 本机协议模拟可以验证插件宿主、通知收发、实体同步和延迟请求。真实 VR 客户端显示、交互手感与容器联机仍需另行实测。
