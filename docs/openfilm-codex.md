# OpenFilm 怎样连接 Codex，Framora 用了哪一层

**结论**　OpenFilm 把你电脑上的 Codex 当作一个本地程序来驱动。Codex 自己管理账号和模型请求。编辑器负责提供素材上下文、显示回复、处理权限，并把修改反映到同一个项目。Framora 首版直接调用本机 Codex 的 App Server，限制模型只能建议选段参数。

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

## Framora 当前实现

首版只需要一个智能体。C# 可以直接通过标准输入输出发送 JSON 消息，省去 Node 和 ACP 适配器。启动时通过 `codex login status` 的退出码检查本机登录，丢弃输出。选段时单独启动 App Server，握手后直接创建临时线程，不查询账户详情或用量。[Codex CLI 登录状态](https://developers.openai.com/codex/cli/reference/#codex-login) · [Codex App Server](https://developers.openai.com/codex/app-server/) · [Codex 登录方式](https://developers.openai.com/codex/auth/)

```text
窗口打开  →  codex login status → 检查退出码
点击生成  →  codex app-server → initialize → initialized
发送指令  →  临时只读线程 thread/start → turn/start + outputSchema
收到建议  →  item/completed → turn/completed → 范围和类型校验
本地处理  →  FFmpeg 生成预览 → 用户微调 → 确认参数 → 写入新目录
```

| 设计问题 | Framora 的做法 |
| --- | --- |
| 如何理解“往后移半秒” | 每次把当前起止毫秒、目标帧率和导出配置放进请求，使用临时会话 |
| 如何理解“狐狸跳起来” | 用户勾选参考画面后，附加全片 12 个时段的低分辨率拼图。动作边界仍需人工核对 |
| 模型能改什么 | 只接受选段、整数帧率、PNG 或 JPG、精灵图开关和列数。模型返回的文本不当作命令、路径或脚本 |
| 如何保护原素材 | Codex 在独立临时目录工作，使用只读沙箱，客户端拒绝工具授权。原片由本机 FFmpeg 处理，保存目录由用户选定 |
| 如何处理失败 | 请求可中止，网络或模型错误不会触发导出。保留旧画面并标注“上次预览”，重新预览后才可导出 |
| 如何判断已连接 | 登录状态只说明本地客户端有登录信息。模型或网络可能临时失败，成功返回合法选段才算端到端通过 |

关键实现见 [CodexConnection.cs](../Framora/Services/CodexConnection.cs)、[CodexService.cs](../Framora/Services/CodexService.cs)、[ICodexService.cs](../Framora/Services/ICodexService.cs) 和 [编辑器命令](../Framora/ViewModels/MainWindowViewModel.cs)。本轮没有安装全局技能、改写用户的 Codex 配置或开放本机网络端口。

### 继续向一站式工具演进

先把选区、帧序列、锚点和导出配置保存在同一个本地项目中，让用户手动调整和 AI 建议都能撤销、比较与重放。等模型需要调用更多能力时，先提供只读查询与可预览的操作，再把它们开放成外部 MCP 接口。如果新增第二种助手，再评估 ACP 适配层。拆分顺序见[更新计划](../ROADMAP.md)。
