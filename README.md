# SaberChat

在 Beat Saber 里和朋友见面、走动、聊天，随时进入一首歌，打完继续留在同一个房间。SaberChat 由 Windows PCVR 客户端 Mod 和独立的 .NET 私服组成。玩家保留本机的谱面、音频时钟和切块判定，服主自己运行服务器。

**当前版本为 v0.7.0 开发原型。** 只面向 Beat Saber `1.40.8_7379`。当前支持一个最多 8 人的房间。创建房间、切换世界、第三方玩法插件和 Lua 仍在设计中。

[设计与边界](Docs/Design.md) · [路线图与验收](Docs/Roadmap.md) · [参与开发](CONTRIBUTING.md) · [第三方组件](THIRD_PARTY_NOTICES.md)

## 现在可以做什么

| 能力 | 当前行为 |
| --- | --- |
| 入房 | 游戏内填写服务器 IPv4 和昵称，查看在线玩家，手动断开可停止重连 |
| 互动 | 远端玩家显示头部、双手和名牌，支持主菜单移动、转向与回位 |
| 语音 | 手动开麦，远端声音跟随头部，随距离衰减 |
| 打歌 | 切换到原生打歌场景时保持会话，回到主菜单恢复社交视图 |
| 歌曲状态预览 | 支持该功能的双方和服务器可同步曲名、难度、播放或暂停状态与进度。已做本机协议测试，仍需在游戏内验证实际读数与显示 |

当前没有观众谱面重放、同步开歌或歌曲文件传输。完整的双头显跨设备联调尚待验证。

## 启动私服

以下命令都从仓库根目录执行。服务端不依赖 Unity、游戏安装目录或显卡。先选一种启动方式。

### 使用 .NET 10 SDK

```sh
dotnet run --project Server/SaberChat.Server.csproj
```

默认监听本机 `127.0.0.1:38408/UDP`。同机测试时在菜单填写 `127.0.0.1`。要让朋友加入，请将下面的示例地址换成服务器实际拥有的可信网络 IPv4。

```sh
dotnet run --project Server/SaberChat.Server.csproj -- 192.168.1.20
```

### 可选的服务端配置

要给房间设定人数上限，可以把下面的内容保存为仓库外的 UTF-8 JSON 文件。启动时将示例路径替换为这个文件的绝对路径。

```json
{
  "bindAddress": "127.0.0.1",
  "maxPlayers": 4
}
```

```sh
dotnet run --project Server/SaberChat.Server.csproj -- --config "/absolute/path/server.json"
```

| 字段 | 默认值 | 含义 |
| --- | --- | --- |
| `bindAddress` | `"127.0.0.1"` | 服务端要绑定的点分十进制 IPv4 地址。`0.0.0.0` 会监听所有 IPv4 接口 |
| `maxPlayers` | `8` | 同时在线人数，取值为 1 到 8 的整数。满员后新客户端会继续等待空位 |

两项都可省略。配置只在启动时读取，字段名区分大小写。位置参数 IPv4 与 `--config` 二选一。指定的配置文件缺失、字段未知、字段重复或值无效时，服务器会报错退出。端口固定为 UDP 38408。重复心跳保留会话，离开或超时 5 秒后重新加入会获得新的内部会话 ID，显示的玩家编号可能被复用。

### 使用 Docker

```sh
docker build -f Deploy/Dockerfile -t saberchat-server:0.7.0 .
docker run --rm --name saberchat -p 127.0.0.1:38408:38408/udp saberchat-server:0.7.0
```

容器内监听所有接口，示例只向宿主机回环地址发布端口。局域网部署时将端口映射中的 `127.0.0.1` 换成宿主机实际的局域网地址。Mac 可使用 Colima 提供 Docker 运行环境。虚拟机、宿主机和客户端之间都需要能双向收发 UDP，容器运行状态无法证明远端能加入。建议从只包含受版本管理文件的干净检出构建镜像。

Docker 也可以挂载同一格式的配置文件。请先把文件中的 `bindAddress` 设为 `"0.0.0.0"`，使容器内的服务端能收到转发流量，再用 `-p` 指定允许访问的宿主机接口。将下例中的路径改为配置文件的实际绝对路径。

```sh
docker run --rm --name saberchat -p 127.0.0.1:38408:38408/udp \
  --mount type=bind,src=/absolute/path/server.json,dst=/app/server.json,readonly \
  saberchat-server:0.7.0 --config /app/server.json
```

## 编译并安装客户端

1. 准备独立的 Windows 游戏实例，核对 `BeatSaberVersion.txt` 为 `1.40.8_7379`。按各项目说明安装 BSIPA 和 BeatSaberMarkupLanguage（BSML）。本原型使用 BSIPA 4.3.6 和 BSML 1.12.5 验证。
2. 在 Visual Studio 2022 的开发者命令提示符中运行下列命令。将示例路径替换为包含 `Beat Saber.exe` 的目录。

```bat
MSBuild.exe Client\SaberChat.csproj /t:Build "/p:BeatSaberDir=D:\Games\Beat Saber"
```

3. 关闭目标游戏实例，将生成的 `Client\bin\SaberChat.dll` 复制到该实例的 `Plugins` 目录。无需复制其他 DLL。
4. 启动游戏，进入 **设置 → Mod Settings → SaberChat**。在 **Server IPv4** 填服务器地址，不附带端口。填写 **Nickname** 后选择 **Connect**。留空昵称时使用玩家编号。退出房间选择 **Disconnect**。

支持使用启动参数自动连接，例如 `--saberchat=127.0.0.1 --saberchat-name=Ayu`。不传服务器参数时默认离线。菜单输入仅在本次游戏会话内保留。

## VR 操作

| 操作 | 结果 |
| --- | --- |
| 联网后在主菜单按下左摇杆 | 开启移动，再按一次回位并关闭移动 |
| 推动左摇杆 | 面朝方向为前方，活动半径约 12 米 |
| 横拨右摇杆 | 每次转向 30° |
| 进入歌曲 | 关闭移动并恢复原生站位 |
| 在 SaberChat 设置页选择 **Toggle Mic** | 切换默认麦克风，确认状态显示为 `Mic ON` 或 `Mic off` |

## 使用边界

请仅在可信的小团体网络中测试。当前协议没有加密或账号认证，昵称只用于显示。联网后客户端会同步头手姿态，并在支持时发送歌曲状态。**麦克风默认关闭。** 开麦后，同房间所有支持语音的客户端都能收到音频。距离衰减由接收方计算，不能用于私密交谈。断开后会关麦。

## 许可证

除另有标记外，SaberChat 贡献者按 [GNU GPL 第 3 版，仅限该版本](LICENSE)（`GPL-3.0-only`）授予你使用、修改和再分发本项目自有代码及文档的权利，并附带[独立插件额外许可](PLUGIN_EXCEPTION)。项目按现状提供，不附带担保。符合条件的独立插件可采用作者选择的许可证，包括商业闭源许可。发布核心修改时仍须遵守 GPLv3。未来独立 API 和示例的 MIT 授权计划见[设计文档](Docs/Design.md#开源与生态)。

本仓库不包含 Beat Saber 本体、游戏程序集、第三方 Mod 二进制、音乐、曲库或第三方世界。
