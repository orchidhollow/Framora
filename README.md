# Framora

**简体中文** · [English](README.en.md) · [更新日志](CHANGELOG.md)

Framora 是一款制作 2D 帧动画的桌面工具。把视频、角色图和特效导入同一个本地项目，挑帧、抠图、检查循环，再导出透明序列、精灵图或 Unity 动画包。基础编辑可离线完成，Codex 和图像 API 按需启用。

**0.3.0 开发版** · [从源码启动](#从源码启动) · [示例教程](#用示例做出第一段透明动画) · [精灵动作工坊](#套用精灵动作工坊的动作) · [导出格式](#选择导出格式)

![在项目中检查绿幕狐狸的透明序列，右侧可选择精灵图和 Unity 包](docs/images/framora.png)

## 从源码启动

项目使用 Avalonia 12，已在 Apple Silicon Mac 上验证。请先安装 **.NET 9 SDK**，并将 **FFmpeg** 与 **FFprobe** 放在同一目录。将这个目录加入 PATH、用 `FRAMORA_FFMPEG_DIR` 指定其绝对路径，或将两个程序放进 `Framora/FFmpeg/<运行时标识>/`。例如 `osx-arm64`、`osx-x64`、`win-x64`。FFmpeg 二进制不纳入 Git。导出 WebM 需要 libvpx-vp9，MP4 需要 libx264。

```sh
git clone https://github.com/orchidhollow/Framora.git
cd Framora
dotnet build Framora.sln -c Release -warnaserror
dotnet run --project Framora -c Release
```

启动时也可以传入项目目录、`project.framora` 或多个本机素材路径。

```sh
dotnet run --project Framora -c Release -- "/path/to/project.framora"
```

## 用示例做出第一段透明动画

1. 打开 Framora，点击 **创建示例**。程序会在选定位置新建一个项目，里面有 4 段原创视频和 1 张角色图。
2. 在左侧选 **绿幕 · 跳跃**，点击右侧 **一键抠图**。棋盘格代表透明区域。打开 **序列帧**，可以逐帧挑选、隔帧选择或倒序播放。
3. 进入 **帧工作台 → 检查**，试播循环候选。满意后点 **只保留循环区间**，也可以保留原来的 24 帧。点 **完成编辑** 回到导出设置。
4. 勾选 **精灵图 + JSON** 和 **Unity 动画包**，填 6 列。点击 **导出** 检查排版，再点 **确认导出**。未经裁剪的示例为 2 秒、12 fps，图集为 6 列 × 4 行。
5. 在 Unity 中用 **Assets → Import Package → Custom Package** 选择 `Animation.unitypackage`。导入后在 `Assets/Framora/` 下找到按顺序设置好的 Sprite 和循环 `.anim`。将动画拖到有 SpriteRenderer 的对象上，或加入现有 Animator Controller。

有光效时，点 **星环 · 光效** 看黑底半透明光晕，点 **风刃 · 角色与光效** 看实色主体和发光轨迹。两个示例第一次打开时会自动应用不同的抠图参数。可以在工作台对照原帧。

## 一个项目处理多个视频

创建项目后，多选文件或把视频、GIF、APNG、图片拖入窗口。导入的原文件会复制到项目里。选择左侧素材可切换视频，按 **⌘S / Ctrl+S** 保存当前视频的进度。返回首页或正常退出会保存各视频已应用的编辑。移出素材库会保留磁盘上的文件。迁移时请复制整个项目文件夹。新保存的进度会核对内容摘要，ZIP 解压造成的文件时间变化不会丢掉相同素材的编辑。macOS 打包版也支持用 Framora 打开 `project.framora`。

![新建项目、打开项目和创建狐狸示例](docs/images/projects.png)

在素材卡片左上角勾选视频，打开 **批量处理**。未勾选时默认列出并选中所有可用视频。下面这句话可以直接在示例项目里试。

> 每个视频取最后 2 秒，每秒 12 帧。暮色疾跑保留背景，跳跃去绿幕，星环保留半透明光晕，风刃按角色加特效抠图。统一 256 像素，排 6 列精灵图并生成 Unity 动画包。

![四条素材分别预览背景、光效和角色处理结果](docs/images/batch.png)

- **用 Codex 生成预览** 会请求所选助手，最多一次 16 个视频。指令中未指定的参数沿用右侧默认值。**本地预览** 只用参数，不发送指令或素材。
- 点 **单独调整** 修改任意一条的起止时间、取帧率、播放速度、色相、抠图和输出选项。点击 **更新此预览 → 应用到批次**。这一步只在本机处理，不消耗模型额度。
- 点击 **检查导出**，逐项核对后再确认。每条视频单独生成文件夹。批次从项目里的原片开始，保留单片工作台编辑。批量方案只在当前批量窗口有效，修改公共参数或离开会清空预览。

![单独调整星环颜色、播放帧率和附加格式](docs/images/adjust.png)

## 按时间或动作选段

普通视频初次打开预览前 4 秒。直接拖动时间轴，或输入起止秒数和帧率并点 **更新预览**。空格控制播放，左右键逐帧检查。取帧率决定抽取哪些帧，播放帧率决定成品的节奏。改变播放帧率能保留已经挑好的帧和修正。

在 **智能选段** 输入“取中间 2 秒，每秒 12 帧，排成 6 列精灵图”。《暮色疾跑》的结果应为 1–3 秒、24 帧。按画面找动作时先勾选 **参考画面**。每个视频只发送一张 4 × 3 低分辨率分镜图，短动作可能落在采样点之间，需要结合预览微调。

## 从 2D 形象制作动画

在 **角色动画** 选择或粘贴角色图，输入动作描述，点击 **生成动作预览**。模型会以角色图为参考生成一张含 9 个姿势的动作图。检查每个姿势和透明循环，点击 **生成视频并取帧** 后，本机合成 1 秒、9 fps 的无声无损 MOV，加入项目素材库并打开透明序列。已有 3 × 3 动作图时可直接 **离线切分九宫格**。

![用小狐狸参考图和中文动作描述制作动画](docs/images/character.png)

这条流程用九张原画合成短动画。动作一致性、姿势间距和画面边界受图像模型影响。遇到错帧，暂停并选中该帧，打开 **AI 修帧**，描述要修的部位。只有接受对比图后才会替换当前帧，支持撤销和从本机图片替换。

### 套用精灵动作工坊的动作

Framora 可直接读取本地动作库。安装脚本指定的版本包含 **11 套骨架、281 条动作**。初次使用请先按本节说明安装或选择已有目录。

1. 进入 **角色动画 → 精灵动作工坊**。可以先在动作描述写“让小人拿枪射击”，打开工坊时会按名称里的相同词组排序。也可以在工坊搜“手枪”、动作 ID 或别名，按骨架筛选。点缩略图或拖动进度条逐帧检查。
2. **用作姿势参考** 会把动作带回角色动画。选好自己的角色图后，点击 **生成动作预览** 才会向当前助手发送角色图、姿势图和动作描述。确认后生成透明 MOV，可在帧工作台继续编辑。未选工坊动作时，仍使用原来的九宫格。
3. **直接导入帧序列** 会把当前素体动作保存到项目的 `Generated/`，无需角色图或模型。两种方式都能继续挑帧、修帧，导出透明精灵图、JSON 和 Unity 包。

**安装与数据位置**　有本地工坊时点 **选择工坊目录**，选含 `presets/` 和 `resources/` 的 `sprite-action-studio`。同级的 `sprite-action-library` 可选。也可以通过 `FRAMORA_SPRITE_STUDIO` 指定工坊根目录。macOS 和 Linux 可以运行以下脚本，用 Git 将两个已验证版本装到本机的 Framora 数据目录。已有同名目录会保留。运行应用无需 Python、LibTV 或本地网页服务。

```sh
./tools/workshop/install.sh
```

[视频介绍](https://www.bilibili.com/video/BV1nsU4zDEmA/) · [工坊源码](https://github.com/hunmer/sprite-action-studio) · [扩展动作库](https://github.com/hunmer/sprite-action-library)

当前每次选择一条动作，支持 1–36 帧的方格 PNG 横条。工坊的非整数帧率四舍五入为 Framora 的整数帧率。图像接口需要支持多图输入和透明 PNG，返回的格数与内容仍需人工检查。游戏内使用外部素材前请确认授权。动作库独立安装，移动项目时已保存的 MOV 可以单独使用。

## 选择导出格式

默认输出到项目的 `Exports/`。每次使用新的子目录，取消或失败会清理本次暂存结果。

| 文件 | 适用场景 |
| --- | --- |
| `frame_0001.png` 起 | 按播放顺序连续编号，保留透明通道。无透明处理的普通视频也可选 JPG |
| `sprite.png` 与 `sprite.json` | 等尺寸网格，按行从左到右排列。JSON 保存播放与取帧速率、坐标、原采样编号及修帧标记 |
| `Animation.unitypackage` | 每帧独立 Sprite，附带绑定 SpriteRenderer 的循环动画。默认 100 pixels per unit，画布选择「像素画」后使用 Point 过滤 |
| `frames.zip`、`svg/` | ZIP 打包图片序列。SVG 用闭合矩形路径表示同色像素段，适合小型像素画 |
| `animation.apng`、`animation.mov` | RGBA 动图或 PNG 编码的无损透明视频，适合光晕和烟雾 |
| `animation.webm` | VP9 透明视频，播放端需要支持 Alpha |
| `animation.gif`、`animation.mp4` | GIF 透明只有两级，MP4 使用黑底，适合快速分享 |

![确认导出前检查图集、帧率和目标文件夹](docs/images/export.png)

点 **导入序列 / 精灵图** 可重新导入图片序列、ZIP 或等格图集。选择 `sprite.png` 时可以从同目录的 `sprite.json` 恢复列数、行数、有效帧数和播放帧率。也可把这两个文件一起拖入项目。静态 SVG 支持基础图形和路径，不加载脚本和外部资源。

**范围与限制**　取帧区间包含起点、不包含终点。取帧和播放速度均为 1–120 的整数。超过 240 帧会抽样预览，导出使用完整取帧率。逐帧编辑、找循环和去重需控制在 240 帧内。精灵图支持 1–32 列，单边上限 16384 像素，总面积上限 6400 万像素。纯色抠图适合背景统一的素材，复杂实景需要人工精修。

## Codex 与可选的 API Key

启动时会检查本机 Codex 登录状态。没有 Codex 也能导入、预览、抠图、编辑和导出。登录由 Codex 管理，Framora 不读取其登录凭据。手动编辑和本地预览都不请求模型。应用会查找 Mac 上随 ChatGPT 或 Codex 安装的程序，以及 PATH 中的 Codex CLI。也可设置 `FRAMORA_CODEX_PATH` 指向可执行文件。参阅 [Codex 登录说明](https://developers.openai.com/codex/auth/)。

**API Key 默认关闭。** 打开 **设置 → 启用 API Key** 后，填写 Base URL、选段模型、图像模型和密钥，保存才会切换服务。可用 `https://api.openai.com/v1` 或兼容接口。关闭并保存会切回本机 Codex。

![默认关闭的 API Key 模式，截图展示开启后的配置字段](docs/images/api-settings.png)

- 选段和批量任务使用 [Chat Completions](https://developers.openai.com/api/reference/resources/chat/subresources/completions/methods/create/)，按画面定位需要支持图片输入。角色生成和修帧需要支持 [Images edits](https://developers.openai.com/api/reference/resources/images/methods/edit/) 和 `b64_json` 返回值。**测试连接** 仅请求 `/models`，部分兼容服务未开放该接口。
- 远程地址必须用 HTTPS。本机环回地址允许 HTTP。更换地址须重新输入密钥。macOS 使用钥匙串，Windows 使用凭据管理器，其他系统使用会话内存。可勾选 **保存时移除旧密钥**。原视频、音轨、项目绝对路径和密钥均不写入模型提示。
- 单片选段会发送指令和当前参数。批量额外发送所选素材名及视频参数。勾选 **参考画面** 才附分镜。角色生成会提交选中的角色图，选用工坊时另附一张姿势图，修帧会提交目标帧和可用的相邻帧。使用 AI 可能消耗账号额度或产生服务商费用。详见[请求与数据边界](docs/openfilm-codex.md)。

## 测试与 macOS 打包

```sh
dotnet test Framora.sln -c Release
# 可选，验证已安装的工坊和扩展动作库
FRAMORA_TEST_STUDIO="/path/to/sprite-action-studio" dotnet test Framora.sln -c Release
```

默认测试不访问模型，缺少编解码工具时，媒体测试会跳过。仅在需要一次真实纯文字请求时使用 `FRAMORA_TEST_CODEX=1 dotnet test Framora.sln -c Release`。

```sh
# macOS 本机打包并启动
./packaging/macos/build.sh
open publish/Framora.app

# 如果要压缩 Mac 应用，保留签名使用的扩展属性
ditto -c -k --sequesterRsrc --keepParent publish/Framora.app publish/Framora.app.zip
```

本地开发包使用临时签名，未做 Apple 公证。请用 macOS 自带的归档实用工具或 `ditto -x -k` 解压。要在没有系统 FFmpeg 的机器上运行，打包前需要放好本机平台的 FFmpeg 工具和许可证。文档截图由示例项目渲染，批量助手使用固定的测试方案以便复现。

更多资料 · [工作台与视频演示对照](docs/framepacker.md) · [OpenFilm 和 Codex 接入分析](docs/openfilm-codex.md) · [设计与验证](DESIGN.md) · [更新计划](ROADMAP.md)
