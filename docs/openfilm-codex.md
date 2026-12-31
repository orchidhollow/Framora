# OpenFilm 怎样连接 Codex，Framora 用了哪一层

**结论**　OpenFilm 把你电脑上的 Codex 当作一个本地程序来驱动。Codex 自己管理账号和模型请求。编辑器负责提供素材上下文、显示回复、处理权限，并把修改反映到同一个项目。Framora 直接连接本机 Codex 的 App Server，按用户勾选的素材提交选段和批量任务，也可以用参考图制作角色动作和修正帧。

核对范围为本机 OpenFilm 0.6.1、随附的 `@agentclientprotocol/codex-acp` 1.13.1，以及 [OpenFilm 公开仓库的固定版本](https://github.com/openfilm/openfilm/tree/4c6ba5e911aa3af95c530dd5bccb6973bcc432c2)。安装包和仓库的行号有差异，下面的链接指向公开源码。

## 有两个调用方向

| 用户从哪里开始 | 谁调用谁 | 用途 |
| --- | --- | --- |
| 在 OpenFilm 里聊天 | 桌面客户端 → ACP 适配器 → 本机 Codex App Server | 统一显示不同助手的会话、工具事件和权限请求 |
| 在外部 Codex 里工作 | Codex → OpenFilm 的命令、技能或 MCP 工具 | 让已有助手了解项目，读取、检查或导出作品 |

ACP 是编辑器和智能体之间的会话协议。MCP 是向智能体提供工具或数据的协议。OpenFilm 创建 ACP 会话时传入空的 `mcpServers`，并通过项目工作目录、命令和上下文提供能力。对接外部助手另有入口。[会话参数](https://github.com/openfilm/openfilm/blob/4c6ba5e911aa3af95c530dd5bccb6973bcc432c2/apps/desktop/src/agents.mjs#L1775-L1813) · [外部接入说明](https://github.com/openfilm/openfilm/blob/4c6ba5e911aa3af95c530dd5bccb6973bcc432c2/README.zh-CN.md#L61-L90)

### 从桌面输入框到 Codex

1. **找到已安装的 Codex。** 桌面端在候选程序中查找用户可用的 Codex，包括 macOS 的 Codex.app 和 ChatGPT.app。适配器通过 `CODEX_PATH` 接收启动路径。登录仍由 Codex 完成。[程序发现](https://github.com/openfilm/openfilm/blob/4c6ba5e911aa3af95c530dd5bccb6973bcc432c2/apps/desktop/src/agent-installation.mjs#L506-L522) · [适配器配置](https://github.com/openfilm/openfilm/blob/4c6ba5e911aa3af95c530dd5bccb6973bcc432c2/apps/desktop/src/agents.mjs#L86-L94) · [路径传递](https://github.com/openfilm/openfilm/blob/4c6ba5e911aa3af95c530dd5bccb6973bcc432c2/apps/desktop/src/agents.mjs#L311-L324)
2. **建立双向会话。** OpenFilm 通过 ACP 发起初始化、创建或恢复会话、提交提问并接收事件。适配器启动 `codex app-server`，通过标准输入输出连接。本地账户状态与用量也有单独的 App Server 查询。[ACP 客户端](https://github.com/openfilm/openfilm/blob/4c6ba5e911aa3af95c530dd5bccb6973bcc432c2/apps/desktop/src/agents.mjs#L1718-L1748) · [适配器启动逻辑](https://github.com/agentclientprotocol/codex-acp/blob/d595b1dac82bdd72432df64db27d70589d60985b/src/CodexJsonRpcConnection.ts#L36-L48) · [账户查询](https://github.com/openfilm/openfilm/blob/4c6ba5e911aa3af95c530dd5bccb6973bcc432c2/apps/desktop/src/agent-usage.mjs#L65-L94)
3. **让模型知道项目发生了什么。** OpenFilm 提供项目目录、素材引用、可用命令和技能，并在后续请求告知上下文变化。它能把“这一段”关联到编辑器当前的工作对象。这个共享状态是做一站式工具最值得借鉴的部分。[上下文组装](https://github.com/openfilm/openfilm/blob/4c6ba5e911aa3af95c530dd5bccb6973bcc432c2/apps/desktop/src/agent-context.mjs#L1-L31) · [会话指令](https://github.com/openfilm/openfilm/blob/4c6ba5e911aa3af95c530dd5bccb6973bcc432c2/apps/desktop/src/agents.mjs#L284-L290)

## Framora 如何复用这个思路

OpenFilm 的项目目录让编辑器与助手有共同的工作对象。Framora 把这一层做成本地项目清单。用户选择素材后，由程序把本次允许使用的上下文交给助手。每个视频独立处理，使用同一套选段、抠图、图集和 Unity 导出代码。[OpenFilm 项目路径](https://github.com/openfilm/openfilm/blob/4c6ba5e911aa3af95c530dd5bccb6973bcc432c2/packages/openfilm/studio/server/projects.mjs#L3-L20) · [Framora 项目实现](../Framora/Services/ProjectWorkspace.cs)

应用以 .NET 标准输入输出直接调用本机 Codex App Server。启动时用 `codex login status` 的退出码检查登录并丢弃输出，登录和模型请求仍由 Codex 处理。登录成功只表示客户端有有效的本地状态，模型或网络仍可能暂时不可用。[Codex CLI 登录状态](https://developers.openai.com/codex/cli/reference/#codex-login) · [App Server](https://developers.openai.com/codex/app-server/) · [登录方式](https://developers.openai.com/codex/auth/)

```text
用户点击请求
   ↓
codex app-server --listen stdio://
   ↓
initialize → initialized → thread/start → turn/start
   ↓
选段与批量建议    → 校验参数 → 本地预览 → 用户确认导出
角色图与修正图片  → 校验图片 → 对照检查 → 用户采纳或放弃
```

每次请求启用新的临时线程，工作目录为独立的临时文件夹。应用请求只读沙箱并禁用沙箱内网络，拒绝额外工具授权。模型服务本身仍需要联网。选段和批量规划关闭图片生成，只有制作或修正图像时才启用内置图像工具。Framora 通过进程参数提供本次配置，不修改全局配置，不开放监听端口。

### 各入口会提交什么

| 操作 | 请求数据 | 能改变的内容 |
| --- | --- | --- |
| 打开项目、本地预览、工坊搜索与直接导入、工作台编辑、导出 | 不请求模型 | 本机读取、预览及用户确认的写入 |
| 智能选段 | 用户指令、视频参数、当前选段和输出信息。勾选参考画面后另附一张 12 格分镜 | 建议时间、取帧率、序列格式和精灵图布局 |
| 批量处理 | 用户指令、默认参数、编号、勾选素材的名称及视频信息。示例同时带中文显示名和文件名。参考画面开启时每条另附一张分镜 | 每条是否使用、起止时间、取帧和播放速率、抠图预设、去重、找循环、色相、方形尺寸、列数、Unity 和附加输出 |
| 角色动画 | 选定的参考图，加动作指令 | 候选 3 × 3 动作原画。确认后本机合成无声 MOV，再取出透明序列 |
| 工坊姿势参考 | 点击生成时提交所选角色图、工坊姿势图和补充描述 | 按参考帧数拆分透明动作图。检查后保存透明 MOV |
| AI 修帧 | 暂停选中的预览帧及当前顺序下可用的前后两帧、修正要求和底色提示 | 对照一张候选，采纳后作为当前帧的非破坏性替换 |

分镜按时间顺序排列，短动作可能遗漏。原片、音轨和项目路径不会自动送给助手。发起请求前请确认输入文字、素材名称和所选图片可交给对应服务。批次中的单独调整在本机重算，无需再次请求模型。

### 结果校验与确认

- [CodexConnection](../Framora/Services/CodexConnection.cs) 按请求、线程和回合接收事件。图像结果读取工具事件提供的图像数据，或指定目录内的普通图片，校验路径和链接。回复文本中的路径不会触发读取。
- [SelectionProtocol](../Framora/Services/SelectionProtocol.cs) 与 [BatchProtocol](../Framora/Services/BatchProtocol.cs) 分别约束选段和多视频建议。每次批处理的编号重新分配，单次最多 16 条，响应不能包含可执行命令或写入路径。
- [批量编辑器](../Framora/ViewModels/MainWindowViewModel.Batch.cs) 先按原片生成逐条预览，允许单条覆盖或取消勾选。导出再次比对勾选项、源文件和目录，批次暂存成功后整体发布。
- [角色生成和修帧](../Framora/ViewModels/MainWindowViewModel.Art.cs) 只在用户采纳后把候选变成项目素材或替换帧。已接受的修正可撤销，保存进度时一起写入项目。模型调用可能消耗额度，拒绝候选不会取消已经发生的调用。

## 可选 API Key

默认关闭。保存已启用的设置后，文本和图片走指定 Base URL 的接口。单独配置选段模型与图像模型。切换供应商不会自动转发旧密钥，不自动重定向、重试或切回另一个服务。关闭并保存后重新使用本机 Codex。

| 接口 | 用途与兼容性 |
| --- | --- |
| `GET /models` | 用户主动测试连接。无法调用这个接口不一定代表生成接口不可用 |
| `POST /chat/completions` | OpenAI 官方使用 JSON Schema，兼容地址只发送基础字段和 JSON 示例。都要在本地做结果校验 |
| `POST /images/edits` | 支持一至三张 PNG 参考图，工坊套用动作时额外请求 `background=transparent`。要求返回 `data[0].b64_json`。不会自动访问服务返回的图片 URL |

远程地址限定 HTTPS。密钥与目标地址和随机标识关联，macOS 使用钥匙串，Windows 使用凭据管理器，其他平台使用会话内存。配置文件只记录开关、模型、地址和标识。设置对话框展示目标服务商，兼容接口的能力与费用由该服务商决定。[接口实现](../Framora/Services/Api/ApiKeyService.cs) · [设置与凭据](../Framora/Services/Api/ApiConfiguration.cs) · [OpenAI Chat Completions](https://developers.openai.com/api/reference/resources/chat/subresources/completions/methods/create/) · [OpenAI 图像编辑](https://developers.openai.com/api/reference/resources/images/methods/edit/)

## 验证范围

真实 Codex 已验证中文选段、分镜定位、一次角色动作图和一次单帧修正。批量请求用本机标准流模拟进程和 HTTP 测试处理器核对编号、画面授权、响应校验与权限拒绝。批量取帧、合成和 Unity 导入使用真实本机程序。没有为测试提交付费 API Key。详见[验证记录](../DESIGN.md)。
