# 更新日志 · Changelog

[中文使用说明](README.md) · [English guide](README.en.md) · [全部提交 · Commit history](https://github.com/orchidhollow/Framora/commits/main/)

以下日期对应开发提交。当前版本为 **0.3.0 开发版**。

Dates refer to development commits. The current build is **0.3.0 in development**.

## 2026-12-31 · 精灵动作工坊 / Sprite Action Studio

[查看实现 · View commit](https://github.com/orchidhollow/Framora/commit/8d63dbea60fe10b8024c8ad17bc63c4707c0fa36)

- 在 **角色动画** 里按骨架、名称、ID 或别名筛选动作，逐帧查看姿势。已验证的工坊和扩展库包含 11 套骨架、281 条动作。
- 可离线导入素体动作，或用所选动作引导角色生成。确认后保存透明 MOV，按动作帧数和整数帧率进入工作台。
- 新增[安装脚本](tools/workshop/install.sh)和本地测试，覆盖透明通道、帧序、图集回读与 Unity 包导出。

**English**

- Browse 281 actions across 11 skeletons in the tested library revisions. Filter by skeleton, search by name, ID or alias, and inspect poses frame by frame.
- Import a mannequin sequence offline or use it to guide character generation. Accepted animations enter Frame Studio as transparent MOVs with the action's frame count and rounded playback rate.
- Added a [data installer](tools/workshop/install.sh) and tests for transparency, frame order, sheet reimport and Unity package export.

## 2026-12-30 · 项目和帧工作台 / Projects and Frame Studio

[查看改动 · Compare changes](https://github.com/orchidhollow/Framora/compare/7cf480deacd30201c8e1fac8a9fa4e18ba1e5fb4...5a43822ac137484f8e8881acc9047398cb3bba16)

- 项目集中保存素材和逐片编辑进度。重新打开时核对文件内容，迁移或解压后可恢复相同素材的编辑。
- 工作台加入循环候选、重复与跳变检查、半透明特效抠图、局部笔刷、调色和画布调整。播放帧率可以单独修改。
- 支持角色九宫格、单帧修复和多视频批量预览。批次中可单独调整每条视频，再统一确认导出。
- 新增精灵图与 JSON 回读、图片序列、ZIP、SVG、透明动图和视频导出。Unity 动画包保留像素画的 Point 过滤设置。

**English**

- Portable projects retain media and per-clip edits. Content checks restore edits when copies or archives change file timestamps.
- Frame Studio adds loop suggestions, duplicate and jump detection, translucent keying, local brushes, color controls, canvas transforms and independent playback speed.
- Preview nine-pose character sheets, repair individual frames and adjust each video in a batch before confirming export.
- Reimport sprite sheets with JSON and work with image sequences, ZIP, SVG, animated images and transparent video. Unity packages preserve Point filtering for pixel art.

## 2026-12-29 · 视频选段和导出 / Clip selection and export

[查看改动 · Compare changes](https://github.com/orchidhollow/Framora/compare/f6a6b1ad9e63e0b60847f73df2d14137d6f0c00b...7cf480deacd30201c8e1fac8a9fa4e18ba1e5fb4)

- 统一预览和导出的时间范围与采样规则，加入精灵图排版和导出确认，避免覆盖旧结果。
- 支持本机 Codex 选段，以及默认关闭的兼容 API 配置。

**English**

- Aligned preview and export sampling, added sprite sheet layout and export confirmation, and protected previous exports from overwrites.
- Added clip selection with local Codex and an optional API configuration that starts disabled.

## 2026-05-20 – 2026-07-07 · 桌面原型 / Desktop prototype

[初始提交 · Initial commit](https://github.com/orchidhollow/Framora/commit/018148113805a59ac354359cab4d311647313e9f) · [早期界面 · Early UI](https://github.com/orchidhollow/Framora/commit/f6a6b1ad9e63e0b60847f73df2d14137d6f0c00b)

建立 Avalonia 桌面项目，加入 FFmpeg 工具查找、日志、界面与设计说明。

The first Avalonia desktop prototype introduced FFmpeg discovery, logging, the editor interface and design notes.
