# 底层复用调研与选型建议

[设计与边界](Design.md) · [阶段与验收](Roadmap.md) · [当前分发协议](ContentProtocol.md) · [第三方分发边界](../THIRD_PARTY_NOTICES.md)

调研于 2026-12-15，代码基线为 `25089c0`。本文记录候选与验证顺序。除明确列出的现有组件外，尚未引入、编译或运行这些候选。文中的版本指向所查上游源码，项目尚未锁定依赖。

## 优先结论

最值得省掉的维护工作是 HTTP 服务、证书处理、可靠传输、缓存文件管理和编辑器构建流程。最重要的自有逻辑是决定谁可以进房、哪一版资源属于哪个实例、谁能改变实体，以及打歌时哪些工作必须暂停。

| 优先级 | 先做什么 | 成功后能减少的维护 |
| --- | --- | --- |
| 第一批 | 用 NUnit 固化现有回归，给现有目录增加稳定世界 ID | 停止反复重写临时测试。世界新增与改名无需修改客户端常量 |
| 第一批 | 在服务端对比 Kestrel 与现有 SCC1，验证一份密文从直连和 CDN 两条路径取得 | 替换自定义请求帧与 TCP 监听循环，避免另写断点续传协议 |
| 第一批 | 在实际 Mod 内验证动态目录隔离和加密流，先试已有 Addressables，再按缺口试 YooAsset | 尽量交给一个资源管理器维护依赖、下载、引用和卸载 |
| 并行设计 | 先确定会话、消息语义与资源授权边界，再测一个实时传输库 | 减少各功能重复实现的通道、排序、重试和分片 |
| 按需验证 | 慢插件、组件数量、多人姿态和语音先采样 | 有明确瓶颈再增加 ECS、异步库、数据库或额外服务 |

**接入规则**

每个候选要写明能删除的旧实现、必须留下的适配代码、运行时与传递依赖、许可证和退出办法。一个能力只保留一个主实现。若需长期维护上游分支或覆盖游戏 DLL，先比较适配成本和保留现有代码的成本。

## 1. 目标环境与已发现的冲突

在 Windows 开发实例 `1.40.8_7379` 只读检查了程序集元数据、引用及部分 IL。用 [Client 工程](../Client/SaberChat.csproj)、[服务端工程](../Server/SaberChat.Server.csproj) 和 [Dockerfile](../Deploy/Dockerfile) 区分游戏已带、项目已引用和未来需要安装的组件。游戏自带的 DLL 不能据此认定可随 Mod 重新分发。

| 现场证据 | 对选型的影响 |
| --- | --- |
| 游戏 Unity Player 为 `2022.3.33f1`，本机可用编辑器为 `2022.3.22f1`。客户端由 MSBuild 指向游戏托管程序集编译 | 包在 Unity 空工程可运行，只能算第一步。还要在 BSIPA 加载后的游戏中验证生命周期、依赖解析和双眼渲染 |
| `LiteNetLib.dll` 程序集版本显示 `0.0.0.0`。本机 `NetManager.DataReceived` 对协议号比较的是 **11**。BGNetCore、Networking 等游戏程序集已引用它 | 上游 [2.1.5 的常量](https://github.com/RevenantX/LiteNetLib/blob/2.1.5/LiteNetLib/NetConstants.cs#L77) 为 **13**，[握手代码](https://github.com/RevenantX/LiteNetLib/blob/2.1.5/LiteNetLib/LiteNetManager.cs#L801)拒绝不匹配。不能让客户端直接用游戏版、服务端用 2.1.5。此处比较的是 LiteNetLib 自身协议，与 SaberChat 协议号无关 |
| `Unity.Addressables`、`Unity.ResourceManager` 已由 Main、GameInit 等引用。游戏版有 `LoadContentCatalogAsync` 与 `RemoveResourceLocator` | 可先测独立目录。不能假定可重置全局定位器、清空游戏缓存或跨版本读取任意目录 |
| 游戏 `mscorlib` 中 `AesGcm` 的两个构造函数均直接抛出 `PlatformNotSupportedException`。BGNetCore 引用 `BouncyCastle.Crypto 1.8.7.0` | 在服务端通过的加密代码可能在客户端启动即失败。禁止以覆盖游戏程序集的方式解决版本冲突 |
| 当前服务端目标为 `net10.0`，部署基础镜像是 `dotnet/runtime:10.0`。本机有 .NET 10 运行时，未发现 .NET SDK 或 ASP.NET Core 共享运行时 | Kestrel 方案须补齐构建与运行环境。Mac mini 的实际目标为 Colima 内的 Linux ARM64，还要检查原生库和镜像架构 |

复核网络库时可比对本机 `LiteNetLib.dll` 的 SHA-256。此次样本为 `91199c1d278695cd514f3485662a880e2ff2e293d936deed102caa54431bcd94`。若样本变化，重新核对实际握手代码。没有做跨版本联机，也没有加载第三方 DLL。

## 2. 优先替换文件分发，保留业务规则

### 最接近的开源项目

[Basis](https://github.com/BasisVR/Basis) 的 [BEE 文件说明](https://docs.basisvr.org/en/docs/advanced/bee-files)值得先读。世界、道具、Avatar 共用容器，客户端先取描述和区段表，再通过 HTTP Range 获取目标平台的数据。它说明普通静态源站也能承担大文件分发。

建议复用“先描述、再按需取件、授权独立”的思路。Basis 的[世界工具链](https://docs.basisvr.org/en/docs/world)面向 Unity 6，当前游戏是 Unity 2022.3。不要直接导入其运行时或照搬密码格式。项目[根许可](https://github.com/BasisVR/Basis/blob/developer/LICENSE)为 MIT，另有第三方条款。若要提取代码，逐目录核对。

### 直连、对象存储与 CDN

| 能力 | 优先验证 | SaberChat 仍负责什么 |
| --- | --- | --- |
| 内置资源源站 | [ASP.NET Core](https://github.com/dotnet/aspnetcore)（MIT）的 [Kestrel](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/servers/kestrel/endpoints?view=aspnetcore-10.0) 和 [Results.File](https://learn.microsoft.com/en-us/dotnet/api/microsoft.aspnetcore.http.results.file?view=aspnetcore-10.0) | 仅从已发布索引按摘要取件，明确启用范围处理。保留清单校验、资源授权和大小限制，不能把整个服主目录开放为静态站点 |
| 服主已有域名、证书或外部代理 | 可选 [Caddy](https://github.com/caddyserver/caddy)（Apache-2.0），使用[自动 HTTPS](https://caddyserver.com/docs/automatic-https)或服主已有反向代理 | 公开域名、证书和回源策略由服主配置。普通私服不强制另装代理 |
| 向对象存储发布密文 | 发布端可用 [rclone](https://github.com/rclone/rclone/blob/master/COPYING)（MIT）的 [S3 后端](https://rclone.org/s3/)及 [copy](https://rclone.org/commands/rclone_copy/) | 先上传资源，核对成功再发布清单。对象存储凭据只留在发布端，无需把各云厂商 SDK 带进游戏 |
| 客户端下载 | 先验证游戏已有的 [DownloadHandlerFile](https://docs.unity3d.com/2022.3/Documentation/ScriptReference/Networking.DownloadHandlerFile.html) 或 [HttpClient 的流式读取](https://learn.microsoft.com/en-us/dotnet/api/system.net.http.httpcompletionoption?view=net-10.0) | 按实际证书校验能力选一个。验证取消、正文超时、续传响应、摘要、原子替换和临时文件清理 |

**切换条件**

直连和 CDN 必须得到相同密文，验证完整请求、部分响应 `206`、越界 `416`、服务端忽略 Range 返回 `200` 时不会盲目追加，以及旧缓存损坏后的恢复。用实际 CDN 测缓存命中和单对象上限。[Cloudflare 的说明](https://developers.cloudflare.com/cache/how-to/cache-rules/settings/)指出范围请求仍受完整对象大小限制。需要规避上限时，发布独立可缓存的对象。分发对象、认证加密记录和 Unity 压缩块各自选择粒度。

验证通过后再替换 [ContentServer](../Server/ContentServer.cs) 与 [SCC1 帧](../Shared/ContentProtocol.cs)。保留依赖校验和摘要索引。若用框架依赖方式发布 Kestrel，要调整[容器镜像](https://learn.microsoft.com/en-us/dotnet/core/docker/container-images)，验证安装成本及无内容空服启动。

### 身份、保密与加密缓存

- 服务器**身份验证**可采用 [.NET 自签证书](https://learn.microsoft.com/en-us/dotnet/api/system.security.cryptography.x509certificates.certificaterequest.createselfsigned?view=net-10.0)配合首次记录服务端公钥，或使用受信任证书和标准地址校验。首次信任有[首次连接风险](https://www.rfc-editor.org/rfc/rfc7435.html)，更换公钥必须有明确处理。正式证书的域名与 IP 校验遵循 [RFC 9525](https://www.rfc-editor.org/rfc/rfc9525.html)。HTTPS 只覆盖内容和控制请求，实时 UDP 的保护需独立验证。
- **加密互通**优先测试服务端 [.NET AesGcm](https://learn.microsoft.com/en-us/dotnet/api/system.security.cryptography.aesgcm?view=net-10.0) 与客户端 [Windows CNG](https://learn.microsoft.com/en-us/windows/win32/seccng/cng-features) 的互通。CNG 是 Windows 系统能力，需评估托管绑定与维护成本。托管备选为 [Bouncy Castle C#](https://github.com/bcgit/bc-csharp/blob/master/LICENSE.md)（MIT），需验证与游戏已有版本共存。不要自行实现密码算法。
- 选择**文件格式**时先评估 [Tink Streaming AEAD](https://developers.google.com/tink/streaming-aead) 的分段认证模型。官方[支持矩阵](https://developers.google.com/tink/primitives-by-language)未列 C#。[TinkStreamingAead 1.0.1](https://www.nuget.org/packages/TinkStreamingAead/1.0.1) 是第三方移植，.NET Standard 路径要求 Portable.BouncyCastle ≥ 1.9.0。必须先核对程序集、随机读取、测试向量与维护情况。此处尚未选定文件格式。
- **验收**时在两端使用相同测试向量。验证正常读取成功，错误密钥、错序、跨包替换、截断和篡改均被拒绝。测试跳读、倒读、跨块读取、同一密文命中缓存但本次无授权、撤销后重新进房。密钥与身份私钥不得进入 URL、CDN、明文日志或内容包。下载上限和解压后内存预算分开制定。

### Unity 资源管理只选一条主路径

用同一个小样包做比较。两个场景共用一份材质，另有一个可独立卸载的 Prefab。验证冷启动、第二次入房、跨服同名资源、取消、断线、坏缓存和多次进歌返回。

| 顺序 | 候选 | 通过条件与停止条件 |
| --- | --- | --- |
| 1 | [Unity Addressables 外部目录](https://docs.unity3d.com/kr/Packages/com.unity.addressables%401.21/api/UnityEngine.AddressableAssets.Addressables.LoadContentCatalogAsync.html) | 利用游戏已有实现。先确认目录版本、资源键、提供器和缓存能独立管理。若退出时需清理 Beat Saber 全局状态或无法接入密文读取，停止接入 |
| 2 | [YooAsset 3.0.7](https://github.com/tuyoogame/YooAsset/releases/tag/3.0.7)（[Apache-2.0](https://github.com/tuyoogame/YooAsset/blob/3.0.7/LICENSE)） | 重点验证[文件系统与续传](https://www.yooasset.com/docs/guide-runtime/FileSystem)、[流式解密接入点](https://www.yooasset.com/docs/guide-editor/AssetBundleBuilder)、[加载](https://www.yooasset.com/docs/guide-runtime/ResourceLoad)和[卸载](https://www.yooasset.com/docs/guide-runtime/ResourceUnload)。若需要改宿主工程、同时手工维护两套依赖图或长期分叉运行时，放弃 |
| 3 | 游戏现有的 AssetBundle API | 如果两个框架都不适合 Mod，保留 Unity 原生加载，项目只补最小的下载、引用和取消管理。不要从头开发编辑器打包管线 |

无论采用哪一条，世界 ID、资源授权、内容摘要和房间提交都由 SaberChat 管理。如果选用资源框架，以构建产物生成发布索引，避免作者手填两份清单。不得因为启用框架就允许自动执行下载的 DLL。

本机游戏包含 `AssetBundle.LoadFromStreamAsync`。按 [Unity 流接口要求](https://docs.unity3d.com/ja/current/ScriptReference/AssetBundle.LoadFromStream.html)，读取流须支持读取、定位和长度查询，允许 Unity 工作线程访问，并保持到包卸载后。不能用整包常驻内存掩盖随机访问问题。也要验证 [Unity 的场景激活队列](https://docs.unity3d.com/cn/2022.3/ScriptReference/AsyncOperation-allowSceneActivation.html)，避免等待服务器确认时长期挂起场景激活、堵塞进歌和卸载。

## 3. 实时联机与服务器

### 实时传输库

| 候选 | 能接管什么 | 本项目的取舍 |
| --- | --- | --- |
| [LiteNetLib 2.1.5](https://github.com/RevenantX/LiteNetLib/releases/tag/2.1.5)（[MIT](https://github.com/RevenantX/LiteNetLib/blob/2.1.5/LICENSE.txt)） | [多通道、可靠有序、仅保留新消息等模式](https://github.com/RevenantX/LiteNetLib/blob/2.1.5/README.md)，上游提供 [.NET Standard 2.1 目标](https://github.com/RevenantX/LiteNetLib/blob/2.1.5/LiteNetLib/LiteNetLib.csproj) | 托管方案优先验证。先证实同一发布版能在两端独立运行且不影响原生联机。若必须替换游戏库或长期维护改名分支，淘汰。可靠传输和身份认证分开验收 |
| [Valve GameNetworkingSockets](https://github.com/ValveSoftware/GameNetworkingSockets)（[BSD-3-Clause](https://github.com/ValveSoftware/GameNetworkingSockets/blob/master/LICENSE)） | 可靠与不可靠消息、分片、重传、数据包加密 | 当实时加密需要与传输一起解决时评估。先验证可维护的 C# 绑定、[原生构建链](https://github.com/ValveSoftware/GameNetworkingSockets/blob/master/BUILDING.md)、Windows x64 与 Linux ARM64 部署。若需长期自行维护原生移植则不采用 |
| [Mirror](https://github.com/MirrorNetworking/Mirror)（[MIT](https://github.com/MirrorNetworking/Mirror/blob/master/LICENSE)） | [快照插值](https://mirror-networking.gitbook.io/docs/manual/components/network-transform/snapshot-interpolation)与测试思路 | 优先参考处理抖动、乱序和缓冲深度的方法。保持纯 .NET 服务端，避免接管原生 Unity 游戏对象生命周期 |

**验收分两步**

先在 1.40.8 Dev 与纯 .NET 服务间建立连接，检查依赖解析、原生联机入口、丢包及重连。再用相同负载比较 RTT、姿态到达年龄、每秒分配和帧时间。候选必须能独立传递关键控制事件和可丢帧姿态，且不影响现有语音。

即使传输库保证顺序和重传，也要保留请求 ID、当前房间成员标识和提交结果。测试一次准入被拒后旧请求迟到，停用准入插件也不能重新执行该旧请求。[现有房间处理](../Server/Program.cs)与[客户端浏览器](../Client/RoomBrowser.cs)是回归依据。

### 应继续使用的基础库

| 问题 | 优先复用 | 何时再评估外部框架 |
| --- | --- | --- |
| 插件装载 | [现有宿主](../Server/PluginHost.cs)已使用 [.NET 的 AssemblyLoadContext 与 AssemblyDependencyResolver](https://learn.microsoft.com/en-us/dotnet/core/tutorials/creating-app-with-plugin-support) | 先保留。插件 API、取消语义、停用清理和实体所有权均是产品行为，换加载库不能代替它们 |
| 慢插件 | 服务端用 [.NET 有界 Channel](https://learn.microsoft.com/en-us/dotnet/core/extensions/channels)限制后台工作及完成队列，明确队满时拒绝、等待或合并的策略 | 阻塞的同步回调仍会卡住 UDP。记录回调耗时，先验证“后台计算、主线程复核提交”，不要直接跨线程操作会话 |
| 世界注册与存储 | 现有 `System.Text.Json`、字典、文件和清单索引。先由服务器下发稳定 ID、显示名和内容版本 | 需要跨重启索引或事务后再试 [Microsoft.Data.Sqlite](https://learn.microsoft.com/en-us/dotnet/standard/data/sqlite/)，计入[原生 SQLite 依赖](https://learn.microsoft.com/en-us/dotnet/standard/data/sqlite/custom-versions)。账号和好友仍由插件负责 |
| 数据包分配 | 测量 [SendPose](../Client/RoomClient.cs)、[语音帧](../Client/RoomVoice.cs)与[房间封包](../Shared/RoomProtocol.cs)后，按需采用预分配或 [ArrayPool](https://learn.microsoft.com/en-us/dotnet/api/system.buffers.arraypool-1) | 先明确缓冲区归还时机及有效字节数。没有测到序列化瓶颈前不整体更换线上格式 |
| 语音 | 沿用游戏已有 UnityOpus 和 [Opus](https://github.com/xiph/opus/blob/main/COPYING) | 固定队列的抖动、丢包恢复与距离订阅单独评估。先记录端到端延迟、欠载次数和主线程编解码耗时 |
| 实体与空间 | 保留 F4 的实体归属和房间修订。静态网格留在场景中，动态对象按需要同步 | 当实际剖析表明实体遍历或组件组合成为瓶颈时，再测 [Arch](https://github.com/genaray/Arch)（Apache-2.0）。ECS 无法解决单个 UDP 快照的容量上限 |

## 4. Unity、Avatar 和脚本

| 领域 | 优先评估 | 保留给项目的工作 |
| --- | --- | --- |
| 场景和输入 | 先用 Unity 事件及协程。状态转换复杂后再评估 [Stateless](https://github.com/dotnet-state-machine/stateless)（[Apache-2.0](https://github.com/dotnet-state-machine/stateless/blob/dev/LICENSE)）。需要统一异步取消时再评估 [UniTask](https://github.com/Cysharp/UniTask)（MIT） | 分开表示房间成员、资源准备和游戏阶段。验证打歌时仍在原房、加载可取消、退出后无悬挂任务。UniTask 涉及 PlayerLoop，需检查与其他 Mod 共存 |
| 世界转换 | 利用 Unity 编辑器和作者有权迁移的源工程，识别 [UdonSharp 源码](https://creators.vrchat.com/worlds/udon/udonsharp/) | 把可识别的交互映射为组件。涉及 [VRChat 对象所有权](https://creators.vrchat.com/worlds/udon/networking/ownership/)的逻辑逐项核对。没有验证可直接运行已发布的 VRC 世界包 |
| Avatar 构建 | 编辑器端先测 [NDMF](https://ndmf.nadena.dev/)（[MIT](https://github.com/bdunderscore/ndmf/blob/main/COPYING.md)），参考其[包声明](https://github.com/bdunderscore/ndmf/blob/main/package.json)。如要支持 VRM，再测 [UniVRM](https://github.com/vrm-c/UniVRM)（[MIT](https://github.com/vrm-c/UniVRM/blob/master/LICENSE.txt)） | NDMF 处理构建插件，UniVRM 面向 VRM。单独验收动画层、表情、口型、骨骼物理、材质、IK 和降级。两者都不能保证 VRC Avatar 完整兼容 |
| Avatar 运行时 | 将头手位置、声源与网格分离，优先使用 Unity Animator。先测三点 IK 的误差和开销 | [RemotePlayer](../Client/RemotePlayer.cs) 隐藏模型时跳过变换更新，[RoomVoice](../Client/RoomVoice.cs) 仍取网格 `Head` 位置。先复现隐藏时声源和名牌滞留，再验证换装与低精度模型 |
| F9 Lua | 候选 [Lua-CSharp](https://github.com/nuskey8/Lua-CSharp)（[MIT](https://github.com/nuskey8/Lua-CSharp/blob/main/LICENSE)）。另可参考 [MoonSharp 的沙盒说明](https://www.moonsharp.org/sandbox.html) | 不写解释器。先用同一测试脚本检查两端 API、指令和内存预算、回调撤销、禁用文件和网络访问及房间卸载。解释器本身不等于安全隔离 |

## 5. 先固化的回归与维护检查

建议先建一个不依赖游戏安装的服务端测试项目。用 [NUnit](https://learn.microsoft.com/en-us/dotnet/core/testing/unit-testing-csharp-with-nunit)（[MIT](https://github.com/nunit/nunit/blob/main/LICENSE.txt)）组织用例，用 [FakeTimeProvider](https://learn.microsoft.com/en-us/dotnet/core/extensions/timeprovider-testing) 推进可控时钟。当前循环直接读 `Environment.TickCount64`，测试要先把时间作为输入传给核心逻辑。可选 [FsCheck](https://fscheck.github.io/FsCheck/)（[BSD-3-Clause](https://github.com/fscheck/FsCheck/blob/master/License.txt)）生成乱序和边界用例，测试依赖留在测试项目内。

| 首批用例 | 通过条件 |
| --- | --- |
| 两客户端并发换房、重复建房、迟到请求、槽位复用 | 精确记录事件次数，拒绝和过期不能改变房间或触发重复插件逻辑 |
| 插件启动失败、停用后任务返回、重新启用 | 无残留订阅、命令、实体，过期上下文不能写入 |
| 清单和内容 | 缺依赖、环、同长度篡改、短读、密钥错误时拒绝加载，原有可用缓存不丢失 |
| 真实客户端 | 模型隐藏时名牌与声音跟随。进歌、换房、断线、重载后无重复菜单和残留世界。记录 CPU、GPU 帧时间和 GC，不能用无头吞吐量代替 VR 手感 |

### 维护信号与接入记录

初筛查看了仓库许可、归档状态和发布记录。调研时 LiteNetLib 已发布 2.1.5，YooAsset 已发布 3.0.7。两者都有可定位的发布标签。前者与宿主的握手版本冲突已经可以从代码确认，后者的 [Unity 包声明](https://github.com/tuyoogame/YooAsset/blob/3.0.7/Assets/YooAsset/package.json)没有验证 BSIPA 加载场景。即使上游持续发布，也要把这两项集成成本算进去。

- 核对 [LiteNetLib 2.1.5 发布记录](https://github.com/RevenantX/LiteNetLib/releases/tag/2.1.5)等带版本的证据。指向主分支的链接可能随时变化。选型时要复核候选版本的发布节奏、维护者响应、已知问题及原生平台包。
- 接入前记录版本或提交、目标框架、直接和传递依赖、许可证及分发通知、需要修改的宿主状态、可删代码、回退路径和实测结果。复核发布标签内的许可，注意仓库子目录和附带资源可能不同。
- 只在实际引入后更新[第三方清单](../THIRD_PARTY_NOTICES.md)。Unity API、Windows 系统接口和商业 CDN 是平台能力或外部服务，不能因本文引用就视为可随插件分发的开源代码。
