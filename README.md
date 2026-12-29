# Framora

把视频中的一段动作做成可循环预览的帧动画。可以用中文让本机 Codex 选段，也可以直接拖时间轴。确认后，Framora 在本地导出 PNG 或 JPG 序列，还能生成精灵图和逐帧坐标表。

![Framora 桌面工作区，已选中第 1 到 3 秒，预览 24 帧](docs/images/framora.png)

## 第一次使用

1. 打开 Framora，先试内置的 4 秒原创动画《暮色疾跑》。也可以点击 **导入视频**，或把本地视频拖进窗口。
2. 右侧显示 **已连接** 后，点 **6 列精灵图**，再点 **生成选段预览**。也可以自己输入“取中间 2 秒，每秒 12 帧，排成 6 列精灵图”。
3. 观看循环，拖时间轴两端微调。用左右方向键逐帧查看，空格切换播放。手改秒数或帧率后点 **更新预览**。
4. 选择保存位置，点 **导出** 查看参数和排版。点 **确认导出** 才会创建成品文件夹。

这条示例选取第 1 到 3 秒，得到 24 帧。每张原图 960 × 540 像素，6 列 × 4 行的精灵图为 5760 × 2160 像素。点 **打开文件夹** 查看结果。

### 按画面选段

勾选 **参考画面** 后试试“找出狐狸起跳到落地的片段”。Framora 把全片按时间等分为 12 份，用一张缩略图拼图帮助 Codex 估计动作范围。长视频里的短动作可能落在采样点之间。建议先看循环预览，再微调起止时间。

### 可选的 API Key 模式

默认关闭。点击 **设置 → 启用 API Key**，填写 Base URL、选段模型、图像模型和密钥，再点 **保存设置**。界面会标出目标主机和选段模型。关闭开关并保存即可切回本机 Codex。手动取帧始终可用。

- OpenAI 官方地址为 `https://api.openai.com/v1`。可改用兼容地址，需支持 [Chat Completions](https://developers.openai.com/api/reference/resources/chat/subresources/completions/methods/create/) 和 Bearer 鉴权。选段模型默认用 [gpt-5.4-mini](https://developers.openai.com/api/docs/models/gpt-5.4-mini)，可按服务商提供的名称修改。按画面选段需要支持图片输入。
- 应用向 Base URL 追加 `/chat/completions`。仅本机环回地址可用 HTTP。请使用可信任的服务。更换地址必须重新输入对应密钥。不会自动重定向、重试或切换服务。
- 保存设置只在本地操作。**测试连接** 仅请求 `/models`，部分兼容服务未开放此接口。生成内容时使用所选供应商的账户，可能另行计费。
- macOS 使用钥匙串，Windows 使用凭据管理器。其余系统目前只在本次运行中保存密钥。关闭开关后不会为请求读取旧密钥。如需删除，勾选 **保存时移除旧密钥** 并保存。请勿将密钥放入地址、描述、模型名、日志或 Git。

### 哪些数据会发送给所选助手

- 启动时检测本机 Codex 登录状态。只有点 **生成选段预览** 才请求模型，可能消耗当前 Codex 账号的可用额度。
- 默认发送指令、时长、原始帧率、当前选段和输出参数。勾选 **参考画面** 才额外附上 12 格低分辨率拼图。切换视频时复选框自动关闭。
- Framora 不将原视频、音轨、文件名或保存路径自动加入请求。请留意自己输入的文字。登录由 Codex 管理，Framora 不读取登录凭据文件。
- 每次请求使用临时会话。可以让它“把当前选段往后移 0.2 秒”，应用会提供当前参数。没有跨项目聊天记忆。
- 未安装 Codex、未登录或网络不可用时，仍可以手动预览和导出。在 Codex 登录后点击右上角的连接状态重试。

## 输出约定

| 文件 | 用途 |
| --- | --- |
| `frame_0001.png` 或 `frame_0001.jpg` 起 | 按播放顺序连续编号的原尺寸图片 |
| `sprite.png` | 开启精灵图后生成，按行从左到右排列，尾部空格透明 |
| `sprite.json` | 图集尺寸、帧率、选段毫秒数及每帧的文件名、左上角像素坐标和尺寸 |

默认保存到用户图片目录下的 `Framora` 文件夹，每次建立独立子目录。取消或失败会清理本次暂存文件。若用户中途替换了源视频，请重新导入并预览。

- 导入后先预览前 4 秒，短视频预览全片。点 **选取全片** 可恢复整个时间范围。
- 选段包含起点，不包含终点。目标帧率为 1–120 的整数。高于源帧率时可能出现重复帧。
- 预览最多解码成 96 张缩小的预览图片，超过时界面标注抽样。导出仍使用选定的帧率。完成提示取自实际文件数。
- 精灵图支持 1–32 列，单边上限 16384 像素，总面积上限 6400 万像素。超限时请缩短选段、调整列数或只导出序列。排版缩略图只在完整逐帧预览时显示。

## 从源码启动

当前开发目标为 .NET 9 和 Avalonia 12。需要对应 SDK，另需同一目录下的 `ffmpeg` 和 `ffprobe`。两者可以放在 PATH 中、用 `FRAMORA_FFMPEG_DIR` 指定，或放入 `Framora/FFmpeg/<运行时标识>/`。例如 Apple Silicon 使用 `osx-arm64`，Intel Mac 使用 `osx-x64`，Windows x64 使用 `win-x64`。FFmpeg 二进制不纳入 Git。

```sh
dotnet build Framora.sln -c Release
dotnet run --project Framora -c Release
```

也可在命令行传入视频路径，例如 `dotnet run --project Framora -c Release -- "/path/to/clip.mp4"`。

Codex 可选。应用会寻找 Mac 上 ChatGPT 或 Codex 随附的可执行程序以及 PATH 中的 Codex CLI。也可用 `FRAMORA_CODEX_PATH` 指向可执行文件的绝对路径。登录问题请参阅 [Codex 登录说明](https://developers.openai.com/codex/auth/)。

```sh
# 复用本机 FFmpeg 的离线测试。未找到工具时，媒体测试会列为跳过。
dotnet test Framora.sln -c Release

# 可选，会发起一次真实的纯文字模型请求
FRAMORA_TEST_CODEX=1 dotnet test Framora.sln -c Release

# macOS 本机生成可双击的自包含开发版
./packaging/macos/build.sh
open publish/Framora.app
```

打包脚本使用本地临时签名，未做 Apple 公证。打包前放好本机平台对应的 FFmpeg 工具及许可证，才能在没有系统 FFmpeg 的电脑上独立处理视频。当前实测平台为 macOS ARM64。公开发布前的运行时升级和跨平台验证在[更新计划](ROADMAP.md)中列出。

[项目设计与验证记录](DESIGN.md) · [OpenFilm 如何接入 Codex](docs/openfilm-codex.md) · [后续更新计划](ROADMAP.md)
