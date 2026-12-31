# Framora 0.3 设计与验证记录

[运行说明](README.md) · [更新计划](ROADMAP.md) · [工作台与参考视频](docs/framepacker.md) · [OpenFilm 接入分析](docs/openfilm-codex.md) · [初始设计](https://github.com/orchidhollow/Framora/blob/f6a6b1ad9e63e0b60847f73df2d14137d6f0c00b/DESIGN.md)

Framora 是中文桌面帧动画工具。一个本地项目共享多份素材，每个视频有自己的取帧范围和编辑状态。单片精修、AI 建议和批量处理都使用相同的本地取帧与输出代码。

## 本地项目

[ProjectWorkspace](Framora/Services/ProjectWorkspace.cs) 管理素材清单和项目内目录。[MediaCatalog](Framora/Services/MediaCatalog.cs) 在应用数据目录记录最近项目，兼容旧版素材列表的手动迁移。

| 位置 | 责任 |
| --- | --- |
| `project.framora` | 版本、项目名、是否为示例、素材相对路径、上次活动视频。写入前比对原清单，避免静默覆盖别处的更新 |
| `Media/` | 外部素材的项目内副本。同名且内容相同的文件复用，同名不同内容则自动编号 |
| `Pictures/`、`Generated/`、`Sequences/` | 粘贴的角色图、确认后合成的九姿势 MOV 或工坊透明 MOV、序列或图集导入后的透明 MOV |
| `Drafts/` | [ClipStore](Framora/Services/ClipStore.cs) 以项目内相对路径的摘要命名文件，保存已应用参数、修正帧和笔迹。单份进度上限 256 MiB |
| `Exports/` | 默认输出位置。只有确认最终导出才会写入成品。可单独选择其他目录 |

导入时先检查文件和缩略图，再复制到项目，最后更新清单。项目路径限制为已知目录下的直接子文件，拒绝目录回退及素材符号链接。移出列表不会删除实际文件。重新打开时核对视频参数和素材的 SHA-256 摘要。即使 ZIP 解压后时间精度变化，只要内容和参数一致也能恢复。旧版进度保留原来的时间校验，重新保存后升级。检查不符时保留旧进度并提示。

选择其他素材时把当前已应用编辑保留在内存里。手动保存写入当前视频，返回项目页或正常退出时保存所有发生变化的进度。退出前若仍有任务，会先请求取消并等待结束。保存失败提供继续编辑、重试和放弃本次更改三个选项。未采纳的 AI 候选、批量预览、提示词、API 凭据和撤销历史不会进入进度文件。

## 取帧、精修和导出

1. [FrameExtractorService](Framora/Services/FrameExtractorService.cs) 用 FFprobe 读取视频轨道、旋转和 Alpha 信息。初次探测最多等待 30 秒，完整解码与导出可由用户取消。普通视频跳到入点，动画图片按时间轴裁切。区间为 `[startMs, endMs)`，预览与成品共享时间戳归零和帧率过滤规则。[FFmpeg fps](https://ffmpeg.org/ffmpeg-filters.html#fps-1) · [trim](https://ffmpeg.org/ffmpeg-filters.html#trim)
2. [FrameRange](Framora/Models/ExtractionSettings.cs) 用估算数量控制预算。完整预览最多 240 帧，超过时均匀抽样。最终文件数取自实际输出。预览使用缩小的 PNG，按输入宽高比保留奇数像素。长片分点定位生成 4 × 3 分镜，减少为定位动作进行的全片解码。
3. [FrameEdits](Framora/Models/ExtractionSettings.cs) 以源采样编号记录当前播放顺序、抠图、替换帧、局部调整和画布。删除、倒序或移动帧时，笔迹与补帧仍指向原采样。保留最近 12 次帧编辑用于撤销。改变选区后只沿用整段参数，可恢复上个选段。播放帧率独立于取样帧率。
4. [FrameProcessor](Framora/Services/FrameProcessor.Render.cs) 按替换、抠图、局部擦除或恢复、调色、统一画布的顺序处理。单帧覆盖优先于整段设置。笔迹以相对位置保存，最终导出在目标分辨率重新渲染。统一裁边取整段可见像素范围的并集，避免给每帧单独裁边产生抖动。
5. [FrameAnalyzer](Framora/Services/FrameAnalyzer.cs) 在 32 × 32 预乘透明度的 RGBA 图上计算像素均方根差。结合相邻运动幅度和接缝前后帧推荐至多 6 个候选，避免把静帧直接判为循环。候选末端与首帧匹配的下一周期首帧会被排除。跳变与重复先标记，单片编辑需用户确认移除。
6. [抠图](Framora/Services/FrameProcessor.cs) 从多个时间点的画面边缘估计统一底色。纯色模式用容差和过渡区求遮罩。特效模式利用固定底色的合成关系求满足 RGB 范围的最小前景不透明度，角色混合模式对差异较大的主体提高不透明度。支持去污、去溢色、保护色和边缘连通限制。算法依赖干净背景。
7. [SequenceImporter](Framora/Services/SequenceImporter.cs) 对连续图片按文件名中的数字排序。ZIP 在内存中读取各图，拒绝超额数据，不使用归档路径落盘。同目录 `sprite.json` 只用于建议网格和速率，坐标与尺寸需要完全对应。[SVG](Framora/Services/SvgFrame.cs) 静态形状按白名单栅格化，导出时将同色水平像素段合并成路径。
8. [AnimationWriter](Framora/Services/AnimationWriter.cs) 从最终编号的图片生成附加格式，使用播放帧率。[UnityPackageWriter](Framora/Services/UnityPackageWriter.cs) 写入独立 Sprite 元数据和循环动画，绑定 `SpriteRenderer.m_Sprite`。关闭 mipmap，中心锚点，100 pixels per unit，像素画用 Point，其他用 Bilinear。
9. 写入前再次核对参数快照、源文件和目录。输出先进入同盘独立暂存目录，再整体移动到新的成品目录。[LocalProcess](Framora/Services/LocalProcess.cs) 使用参数列表并异步消费标准流。取消时停止进程树再清理本轮文件。批次中任一导出失败或取消，整批不发布。

## 助手与批量处理

[主窗口](Framora/Views/MainWindow.axaml) 提供素材库、播放器、助手、输出与确认入口。[帧工作台](Framora/Views/FrameStudio.axaml) 和 [批量处理](Framora/Views/BatchPanel.axaml) 共用编辑器的任务、取消和错误反馈。

- [CodexService](Framora/Services/CodexService.cs) 连接本机 Codex。[API 服务](Framora/Services/Api/ApiKeyService.cs) 只在开启并保存设置后使用。模型仅返回允许的参数或候选图片，不能指定导出路径或触发写入。
- [批量协议](Framora/Services/BatchProtocol.cs) 将勾选的视频映射到本次请求的编号。每条必须恰好出现一次，缺失、重复、越界或未知字段都会拒绝。视觉参考按编号依次提供，默认关闭。
- [BatchProcessor](Framora/Services/BatchProcessor.cs) 为每条生成独立预览。批量列表有单独的缩略图采样预算，卡片会注明抽样情况。[单条调整](Framora/ViewModels/BatchAdjustment.cs) 只在本地生成独立候选，参数变化后须重新预览才能采纳。单条失败可单独改参数，勾选或目标改变会使之前的确认失效。
- [AnimationComposer](Framora/Services/AnimationComposer.cs) 沿低前景密度区切开 3 × 3 原画，检查空格，保持各格统一尺寸。用户确认后合成九帧视频。AI 修帧使用当前顺序下的目标帧及前后参考，提供候选对照和拒绝入口。

- [精灵动作工坊](Framora/Services/SpriteWorkshop.cs) 读取本地预设与同级扩展库中的 JSON 和 PNG，合成坐骑、主体、前景三层。预览、直接导入和姿势参考使用同一份内存快照。按帧数向上开方取列数，按行排版，末尾补透明格。生成后检查有效格、透明度和尾格，以动作的整数帧率合成透明 MOV。

## 可复现的验收

本机验证环境为 Apple Silicon Mac、.NET SDK 9.0.301、FFmpeg / FFprobe 8.1.2、Unity 6000.2.15f1。以下结果来自开发分支。Windows、Intel Mac 和 Linux 尚未实机验收。

| 场景 | 已验证的结果 |
| --- | --- |
| 初始版本回归 | 与 [f6a6b1a](https://github.com/orchidhollow/Framora/commit/f6a6b1ad9e63e0b60847f73df2d14137d6f0c00b) 比较，原有 2 秒导出 26 张、实际数量与进度不同、JPEG 流文件和重复覆盖问题已修复。现为 12 fps × 2 秒得到 24 张，JPG 也逐帧编号 |
| [媒体测试](Framora.Tests/ExtractionTests.cs) | 中文路径、旋转竖屏、变帧率、透明尾格、无视频轨、真实编码中止、超时和文件变更 |
| [编辑器测试](Framora.Tests/EditorTests.cs) | Avalonia Headless 加 Skia 渲染、真实 FFmpeg、模拟模型响应。覆盖窗口按钮、鼠标笔刷、变速、切换项目、关闭保存、批量调整和过期确认 |
| [工作台](Framora.Tests/FrameStudioTests.cs) 与 [格式](Framora.Tests/AnimationFormatTests.cs) | 透明度、前景保色、偏色幕布、半透明特效与实体、网格顺序、笔迹与镜像、动画重新导入。PNG、ZIP、SVG 和图集有独立回读测试 |
| [工坊接入](Framora.Tests/SpriteWorkshopTests.cs) | 将 `FRAMORA_TEST_STUDIO` 设为安装脚本下载的工坊绝对路径可复测。检查 11 套骨架、281 条帧条，模拟角色套用，验证本地导入、透明 MOV 与精灵图回读 |
| Codex 实机 | 4 秒样片的中文“中间 2 秒”得到 1–3 秒、12 fps、24 帧和 5760 × 2160 图集。画面定位存在边界误差。另以原创狐狸各验证一次九宫格生成和中间帧修正 |
| 批量与 API | [标准输入输出模拟服务](Framora.Tests/BatchConnectionTests.cs) 检查临时线程、工具请求拒绝、所选素材和分镜。[批量协议与 HTTP 测试](Framora.Tests/BatchTests.cs) 使用固定响应，未用真实 API Key 计费。四条样例经实际 FFmpeg 处理并逐条导出 |
| macOS | 项目清单在冷启动和已运行时均可经系统文件打开事件传递。Debug 与 Release 各 96 项离线测试通过，在线模型测试单独关闭。应用通过本机临时签名校验。无活动屏幕时预检显示时钟，短时重试后退出并记录提示，避免 [Avalonia 在显示器休眠时的启动异常](https://github.com/AvaloniaUI/Avalonia/issues/18895) |
| Unity | 干净项目逐帧采样了像素跳跃与风刃。均为 24 帧、2 秒、12 fps，纹理含 Alpha，循环生效。像素跳跃为 Point，风刃为 Bilinear。另已检查九帧 AI 动画和变速样例 |
| 项目迁移 | 用 macOS 的 `ditto` 打包并解压到新目录，应用通过 `codesign --verify --deep --strict`。重新打开示例项目，6 份素材与 4 份进度均可用。将风刃的精灵图和 JSON 一起导回工作台，导出的 24 帧与初次导出的 RGBA 像素逐一相同，新 Unity 包也通过了逐帧采样 |
| 从 GitHub 重新克隆 | 在含空格和中文的目录构建 Release，零警告、零错误。没有 FFmpeg 时 75 项通过，跳过 21 项媒体测试与 1 项在线测试。将 `FRAMORA_FFMPEG_DIR` 指向解压后的工具目录后，96 项通过，在线测试保持关闭 |

```sh
dotnet build Framora.sln -c Release -warnaserror
dotnet test Framora.sln -c Release --no-build
# 任选一个自己导出的包含 sprite.json 和 Animation.unitypackage 的目录
UNITY_EDITOR="/path/to/Unity" ./tools/unity/verify.sh "/path/to/framora-export"
```

[Unity 检查脚本](tools/unity/verify.sh) 使用已安装的 Unity Editor 在临时目录创建空项目，导入所给动画包，执行 [逐帧验证](tools/unity/FramoraClipSmoke.cs) 后清理。只传入自己生成且信任的动画包。成品包本身不含该测试脚本。
