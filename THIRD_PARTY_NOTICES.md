# 第三方组件与分发边界

当前仓库通过本机路径引用游戏和 Mod 程序集，不随源码提供它们的二进制文件。下表用于识别依赖和来源，不能代替各组件的原始许可。

| 组件 | 在项目中的用途 | 获取或核对位置 |
| --- | --- | --- |
| Beat Saber 1.40.8_7379 | 客户端的场景、游戏状态、谱面数据和 VR 控制器接口 | 玩家自己的合法游戏安装目录 |
| Unity 运行时、TextMeshPro、Zenject | 场景、UI、渲染、XR、音频和游戏对象类型 | 目标实例的 `Beat Saber_Data/Managed/` |
| UnityOpus 与 Opus | 语音编解码 | 游戏自带的 `Library.UnityOpus.dll` 和原生运行库 |
| BSIPA | 插件加载与生命周期 | 本机安装的 `IPA.Loader.dll`，版本要求见 [manifest.json](Client/manifest.json) |
| BeatSaberMarkupLanguage | Mod 设置菜单 | 本机安装的 `Plugins/BSML.dll`，版本要求见 [manifest.json](Client/manifest.json) |
| .NET 10 SDK、运行时和微软容器基础镜像 | 构建或运行服务端 | [服务端工程](Server/SaberChat.Server.csproj) 和 [Dockerfile](Deploy/Dockerfile) |

客户端编译时的具体引用以 [SaberChat.csproj](Client/SaberChat.csproj) 为准。服务端只使用 .NET 和本项目的共享代码。部署镜像可能包含独立授权的操作系统组件及运行时，发布镜像前应核对相应条款和通知。

## 无头测试工具

以下 NuGet 包只由[测试项目](Tests/SaberChat.Tests.csproj)直接引用，均设置 `PrivateAssets="all"`。游戏客户端、服务端、公开 API 和示例插件不引用测试项目。

| 直接依赖 | 用途 | 包声明的许可 |
| --- | --- | --- |
| [NUnit 4.6.1](https://www.nuget.org/packages/NUnit/4.6.1) | 组织测试与断言 | MIT |
| [NUnit3TestAdapter 6.4.0](https://www.nuget.org/packages/NUnit3TestAdapter/6.4.0) | 让测试运行器发现和执行 NUnit 用例 | MIT |
| [Microsoft.NET.Test.Sdk 18.13.0](https://www.nuget.org/packages/Microsoft.NET.Test.Sdk/18.13.0) | 提供测试宿主与构建集成 | MIT |

升级时在仓库根目录运行 `dotnet list Tests/SaberChat.Tests.csproj package --include-transitive` 检查间接依赖，例如测试平台、覆盖率和遥测组件。分别复核各包许可并检查服务端发布目录，避免将测试工具一起分发。

## 发布前检查

1. 核心仓库中的 [插件例外](PLUGIN_EXCEPTION) 只覆盖有权授予该例外的 SaberChat 代码。它不授予复制、链接或分发第三方作品的额外权利。
2. 发布客户端二进制之前，单独核对游戏、专有程序集和 Mod 依赖的组合及分发许可。源码基线不包含针对专有游戏的额外链接许可，也不承诺二进制组合已获授权。
3. 内容作者和服主分别确认模型、材质、字体、动画、音效、音乐、谱面等资源的使用与再分发权限。其他平台上能访问的世界不一定允许移植或再次分发。
4. 若今后在仓库内包含第三方代码或资源，记录版本、来源、版权声明和许可证文本，明确与自有代码的边界。

Beat Saber、VRChat、Minecraft、Garry's Mod 及其他项目名仅用于说明兼容目标和设计参照。SaberChat 是独立社区项目。
