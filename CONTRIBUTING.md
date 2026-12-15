# 参与 SaberChat 开发

从 [项目现状与编译说明](README.md)、[设计与边界](Docs/Design.md)、[路线图](Docs/Roadmap.md) 和 [服务端插件](Docs/Plugins.md) 开始。当前只支持 Windows PCVR 的 Beat Saber `1.40.8_7379`。

## 第一次参与开发

只开发服务端、共享协议或插件时，准备 [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) 即可。无需游戏、Unity、头显或私服凭据。在仓库根目录用 `dotnet --version` 确认选中了 10.0.x。与 CI 对齐可用 10.0.405。首次运行需能还原 NuGet 依赖。请留出本机回环地址的 UDP 和 TCP 38408 端口，然后执行

```sh
dotnet run --file Tests/Verify.cs
```

[统一入口](Tests/Verify.cs) 构建 API、服务端、三个示例和测试插件，再运行[无头测试](Tests/SaberChat.Tests.csproj)。测试会在独占的临时目录加载 Access、Welcome、LoungeLamp 和故障模拟插件，启动并回收本机服务端。不要并行运行多份。若报告端口冲突，请保留其他服务，换到空闲环境复现。

成功时会输出 `Verify PASSED`、各组实际通过数、耗时和 `R0_SAMPLE`。失败时请保留命令、退出码、用例名、期望与实际结果，以及脱敏后的事件顺序。可按 [R0 验收记录](Docs/R0.md) 单跑一组定位问题，提交前再运行统一入口。

第一条[会话回归](Tests/SessionTableTests.cs)模拟同一玩家重发加入请求。阅读时从 [ServerRuntime.Receive](Server/ServerRuntime.cs) 跟到 [SessionTable.Join](Server/SessionTable.cs)，再对照重试前后的会话、房间和活跃时间。新增测试时直接调用生产实现，使用独立状态和合成数据。提交前按 [R0 评审与交接说明](Docs/R0.md) 写清失败场景、复现命令和未覆盖项。

## 先判断改动放在哪里

- 玩家追踪、渲染、原生打歌接口和本地麦克风控制放在 `Client/`。
- 连接归属、实例隔离与运行规则的执行放在 `Server/`。服务端不能依赖游戏安装目录或 Unity 程序集。
- 双方共同使用的消息格式和校验放在 `Shared/`。首个稳定版发布前，按同一份源码构建客户端、服务端和插件，不维护旧开发版的兼容分支。
- 账号、权限、商业模式和具体游戏规则优先设计成插件。服务端 C# 插件宿主、独立 MIT 接口（`API/`）与示例（`Examples/`）已按 F3 阶段提供，详见[服务端插件文档](Docs/Plugins.md)。
- 部署入口放在 `Deploy/`，只提交不含真实密钥或个人地址的示例。

公开 API、协议、配置格式和许可证变化请先在 [Issues](https://github.com/Cocklebur-flowery/SaberChat/issues) 讨论使用场景、兼容影响和验收办法。修复问题时提供可复现步骤、游戏版本、Mod 列表和最小日志片段。公开前删除个人路径、地址、令牌和玩家身份信息。

## 本地开发

客户端按 README 构建，允许用本机 `Client/Paths.local.props` 指定游戏位置。该文件由 Git 忽略。

```xml
<Project>
  <PropertyGroup>
    <BeatSaberDir>D:\Games\Beat Saber</BeatSaberDir>
  </PropertyGroup>
</Project>
```

使用独立的测试实例。不要提交游戏或 Mod 二进制、玩家配置、歌曲、账号数据、密钥、录音和构建产物。自有 Unity 资源与其原有 `.meta` 一同管理。引入第三方内容前确认再分发许可并补充 [第三方说明](THIRD_PARTY_NOTICES.md)。

## 提交前验证

| 改动 | 建议核对 |
| --- | --- |
| 客户端 | 编译、加载、菜单、入房、进歌及回位，确认关麦和断开有效 |
| 服务端与协议 | 两个独立客户端、异常包、重复加入、超时回收、快照和增量恢复 |
| 房间与玩法 | 迟加入、拒绝切换、离开清理和跨房间数据隔离 |
| 部署 | 从仓库根构建，确认宿主机发布了预期的 UDP 端口 |
| 文档 | 相对链接、命令、文件名、原型现状与未来计划是否清楚 |

在拉取请求中说明用户可见变化、实际做过的验证、未覆盖项和兼容风险。模拟客户端结果与双人 VR 实测分别列出。

## 贡献许可

除另有明确标记的文件外，提交到本仓库的原创贡献按 [GPL-3.0-only](LICENSE) 和 [SaberChat 独立插件额外许可](PLUGIN_EXCEPTION) 一并提供。提交贡献表示你有权按这两份条款授权相关内容。你保留自己贡献的著作权。若无法授权其中某部分，请在提交前提出，并标明第三方内容的来源和条款。

独立插件作者无需将自己的项目贡献给核心仓库。通过项目公开的扩展接口开发符合例外条款的独立插件时，可以自行决定是否开源和收费。修改核心代码后再分发，仍应履行 GPLv3 对核心部分的要求。独立接口（[API/LICENSE](API/LICENSE)）与示例（[Examples/LICENSE](Examples/LICENSE)）已按 MIT 许可单独标记，向这两个目录提交的贡献按 MIT 提供。
