# Framora 设计与验证记录

Framora 0.1.0 是一个中文帧动画桌面工作区。用户和 Codex 都能提出时间范围，最终取帧、预览、图集排版与保存由本地程序执行。

[运行说明](README.md) · [更新计划](ROADMAP.md) · [OpenFilm 接入分析](docs/openfilm-codex.md) · [原始概要设计](https://github.com/orchidhollow/Framora/blob/f6a6b1ad9e63e0b60847f73df2d14137d6f0c00b/DESIGN.md)

## 结构

| 组件 | 责任 |
| --- | --- |
| [App](Framora/App.axaml.cs) 和 [窗口](Framora/Views/MainWindow.axaml) | Avalonia 12.0.3，Fluent 暗色主题，依赖注入，文件选择、拖放与快捷键 |
| [主窗口状态](Framora/ViewModels/MainWindowViewModel.cs) | CommunityToolkit.Mvvm 8.4.1，串行化导入、选段、预览和导出，管理确认和取消 |
| [时间轴](Framora/Controls/FrameTimeline.cs)、[播放](Framora/ViewModels/MainWindowViewModel.Playback.cs)、[图集预览](Framora/ViewModels/MainWindowViewModel.Sheet.cs) | 共享源视频时钟、选区和预览帧，在内存里展示循环及图集排版 |
| [Codex 客户端](Framora/Services/CodexConnection.cs) 和 [选段服务](Framora/Services/CodexService.cs) | 本地子进程、账号检查、临时会话、结构化输出、参数校验，拒绝工具请求 |
| [提取服务](Framora/Services/FrameExtractorService.cs) 和 [进程管理](Framora/Services/LocalProcess.cs) | FFprobe 元数据、FFmpeg 取帧、实时进度和图集，使用 .NET 的参数列表直接启动程序 |
| [运行时发现](Framora/Services/FFmpegService.cs) 和 [日志](Framora/Utilities/Logger.cs) | 解析可执行程序路径，日志位于用户本地应用数据目录的 Framora/Logs 中 |

## 处理规则

1. **选择输入。** 用 FFprobe 读取主视频轨道，检查时长、分辨率和旋转信息。记录文件长度和最后写入时间。只读安装目录无需创建输入或输出文件夹。
2. **预览。** 时间统一用毫秒，区间为 `[startMs, endMs)`。输出目标是固定帧率。使用相同的裁切、时间戳归零与帧率过滤，预览额外进行抽样和缩放。小于等于 96 帧的预览逐帧展示，长选段按步长抽样。预览 JPG 存于本次任务的临时目录，读取后释放，内存图像在替换或关窗后释放。[FFmpeg fps](https://ffmpeg.org/ffmpeg-filters.html#fps-1) · [trim](https://ffmpeg.org/ffmpeg-filters.html#trim)
3. **可选 AI。** 根据当前参数发起结构化请求，视觉输入由用户选定。收到建议后先生成预览再更新参数。失败保留旧预览，要求重试或手动重新预览。模型无权设置文件路径或触发保存。
4. **明确确认。** 只有预览与当前选段一致时，才允许打开确认窗口。保存时再次比对确认快照和实际参数。抽样预览显示估计数量，完整预览可展示实际帧排版。
5. **隔离写入。** 新建独立暂存目录，使用 `image2` 写入连续文件，JPG 使用 `mjpeg` 编码和 `.jpg` 扩展名。启用图集时按实际文件数生成 `sprite.png` 与 `sprite.json`。成功后将目录改名发布，同名目录追加编号。[FFmpeg image2](https://ffmpeg.org/ffmpeg-formats.html#image2_002c-image2pipe) · [tile](https://ffmpeg.org/ffmpeg-filters.html#tile-1)
6. **结束任务。** 通过 `-progress pipe:1` 获取中间进度。取消时停止进程树，再清理本任务的暂存内容。最终状态使用实际生成的文件数，已结束任务的延迟进度回调会被忽略。

## 从初始版本到当前版本

初始仓库为 [orchidhollow/Framora 的 f6a6b1a](https://github.com/orchidhollow/Framora/commit/f6a6b1ad9e63e0b60847f73df2d14137d6f0c00b)。以下是本机使用 macOS ARM64、.NET SDK 9.0.301、FFmpeg / FFprobe 8.1.2 的观察值。初始问题使用合成测试片，当前回归测试使用仓库内的《暮色疾跑》和独立临时目录。

| 检查 | 初始版本实测 | 当前验证 |
| --- | --- | --- |
| 构建依赖 | NuGet 无法解析指定的 FFMpegCore 5.1.1，改用 5.2.0 并发出 NU1603 | 直接使用进程参数列表，移除该依赖，Debug 和 Release 均可构建 |
| 2 秒、24 fps 源，目标 12 fps | 26 张 PNG，进度报告 24，窗口显示 0 帧 | 2 秒选段生成 24 张，完成提示显示 24 帧 |
| JPEG 图像 | 生成一个名为 `frame_%04d.mjpeg` 的视频流文件 | 逐张编号的 JPG，已检查文件数和像素尺寸 |
| 连续写入 | 先长后短时覆盖了 14 张，还留下 12 张旧图 | 两次操作独立保存，旧文件保持原状 |
| 取消 | 发出取消后仍写完 384 帧 | 真实编码开始后中止，检查旧文件存在且本次暂存目录清空 |
| 启动和输入 | 只读安装目录中创建 VideoInput 失败。无视频轨道时元数据为 0 × 0 | 应用不向安装目录写数据。音频文件在导入时被拒绝 |

## 验证口径

- [选段和连接测试](Framora.Tests/SelectionTests.cs)覆盖区间、图集预算、结构化结果、缺少 Codex 和显式启用的真实模型请求。
- [媒体测试](Framora.Tests/ExtractionTests.cs)使用实际 FFmpeg，检查中文路径、连续编号、图集像素、透明尾格、重复导出、取消和文件变更。46 秒的旋转视频验证了长片时间轴、竖屏预览和图集坐标。6 fps 切换至 24 fps 的变帧率视频，在 12 fps 的两秒选段中预览和导出均于第 13 帧变色。
- [窗口测试](Framora.Tests/EditorTests.cs)在 Avalonia Headless 中运行，使用可控的助手响应和真实媒体。覆盖播放、拖动、画面授权、导入失败后保留选段、取消请求、预览失效、返回调整、确认期间参数变化和最终导出。
- Debug 与 Release 使用 `-warnaserror` 构建，均无警告或错误。两个配置各通过 19 项离线测试。Release 另外启用真实 Codex 测试，20 项全部通过。
- 另用真实 Codex 验证中文时间指令和参考画面。4 秒样片“中间 2 秒”得到 1–3 秒、12 fps、24 帧，6 列图集为 5760 × 2160。模型对“狐狸跳跃”两次估计的结束时间分别为 3.000 和 3.333 秒。画面识别只用于初步定位。
- 早期版本偶尔未能完成在线请求，其中一次定位到重复查询 `account/read` 返回 `-32603`。已移除这项查询，改用 `codex login status` 的退出码做本地检查，选段时直接握手并创建临时线程。登录成功不保证网络或模型随时可用。
- Windows、Intel Mac 和 Linux 尚未实机验收。
