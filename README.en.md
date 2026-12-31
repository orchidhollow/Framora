# Framora

[简体中文](README.md) · **English** · [Changelog](CHANGELOG.md)

Framora is a desktop editor for turning video clips, character artwork and visual effects into looping 2D sprites. Pick frames, remove backgrounds, check the loop and export a sprite sheet or a Unity animation. The core editing workflow runs locally. Codex and image APIs are optional.

**0.3.0 development build** · [Run from source](#run-from-source) · [First animation](#first-animation) · [Sprite Action Studio](#sprite-action-studio) · [Export formats](#export-formats)

![A green-screen fox with the background removed, a frame strip and export controls](docs/images/framora.png)

The interface is in Simplified Chinese. This guide includes the Chinese button labels so you can follow along.

## Run from source

Install the **.NET 9 SDK** and put **FFmpeg** and **FFprobe** in the same directory on your PATH. You can also set `FRAMORA_FFMPEG_DIR` to that directory's absolute path, or put both executables under `Framora/FFmpeg/<runtime-id>/` before building. Examples include `osx-arm64`, `osx-x64` and `win-x64`. The repository excludes the FFmpeg binaries. WebM export requires libvpx-vp9 and MP4 requires libx264.

```sh
git clone https://github.com/orchidhollow/Framora.git
cd Framora
dotnet build Framora.sln -c Release -warnaserror
dotnet run --project Framora -c Release
```

The app uses Avalonia 12. Apple Silicon macOS is the tested platform. To open an existing project on launch, pass the project directory or manifest after `--`. You can also pass several local media paths.

```sh
dotnet run --project Framora -c Release -- "/path/to/project.framora"
```

## First animation

1. Click **创建示例** (Create sample). Choose a location for a project with four original videos and a character image.
2. Select **绿幕 · 跳跃** (Green-screen jump) and click **一键抠图** (Remove background). The checkerboard shows transparency. Open **序列帧** (Frames) to select individual frames or reverse the order.
3. Go to **帧工作台 → 检查** (Frame Studio → Inspect). Preview a suggested loop. Choose **只保留循环区间** to keep just that range, or leave all 24 frames intact. Click **完成编辑** to return.
4. Enable **精灵图 + JSON** and **Unity 动画包**, set the column count to 6 and click **导出** (Export). Review the layout, then click **确认导出**. The untrimmed clip runs for two seconds at 12 fps and produces a 6 × 4 sheet.
5. In Unity, choose **Assets → Import Package → Custom Package** and select `Animation.unitypackage`. Look under `Assets/Framora/` for the individual sprites and looping `.anim` clip. Drag the clip onto an object with a SpriteRenderer or use it in an Animator Controller.

Try **星环 · 光效** to inspect translucent light on a black background, or **风刃 · 角色与光效** to keep the character opaque while preserving a glowing trail. Each sample starts with its own keying preset. Compare the result with the source frame in Frame Studio.

## Projects and batches

Drag videos, GIFs, APNGs or images into a project. Framora copies imported files into the project directory. Press **⌘S / Ctrl+S** to save the current clip. Returning home or quitting normally saves applied edits for each clip. Removing a library entry leaves its file on disk. Copy the entire project folder to move your work. Content checks let saved edits survive archive timestamp changes.

![Project creation, recent projects and the sample project](docs/images/projects.png)

Select videos using the checkboxes on their cards and open **批量处理** (Batch). With no explicit selection, all available videos are selected. Try this instruction on the sample project.

> Take the last two seconds of each video at 12 fps. Keep the background in 暮色疾跑, remove the green screen in 跳跃, preserve the translucent glow in 星环 and keep both the character and effects in 风刃. Use a 256-pixel canvas and export six-column sheets and Unity packages.

![Four previews with distinct background and effects settings](docs/images/batch.png)

- **用 Codex 生成预览** asks the configured assistant to plan up to 16 videos. Unspecified settings use the panel defaults. **本地预览** (Local preview) uses the settings without sending a prompt or media.
- **单独调整** (Adjust individually) changes one clip's range, sampling rate, playback speed, hue, background removal or outputs. Use **更新此预览 → 应用到批次** to update the preview and apply it locally.
- **检查导出** (Review export) lets you check the list before confirming. Each clip gets a separate folder. Batches start from the project originals and preserve individual edits. Closing the batch panel or changing shared settings clears its previews.

![Local adjustments for one clip in a batch](docs/images/adjust.png)

## Find an action in a video

Ordinary videos initially show the first four seconds. Drag on the timeline or enter start time, end time and sampling rate, then click **更新预览**. Press Space to play or pause and use the arrow keys to step through frames. Changing the playback rate keeps your frame selection and repairs intact.

In **智能选段** (Smart selection), try “Take the middle two seconds at 12 fps and arrange the frames in six columns.” For **暮色疾跑**, expect 24 frames from seconds 1 to 3. Enable **参考画面** to send one low-resolution 4 × 3 storyboard per video for visual matching. Brief actions may fall between samples, so check the preview.

## Animate a character

Open **角色动画** (Character animation), choose or paste a character image, describe the motion and click **生成动作预览** (Generate preview). The default workflow generates nine poses in a 3 × 3 grid. Check the poses and transparent loop, then click **生成视频并取帧** to create a silent, lossless one-second MOV at 9 fps. If you already have a 3 × 3 sheet, use **离线切分九宫格** to split it locally.

![Character reference and action prompt](docs/images/character.png)

For a bad pose, pause on that frame, open **AI 修帧** (Repair frame) and describe the correction. Compare the candidate with the original before accepting it. You can undo the replacement or supply a local image.

### Sprite Action Studio

Framora reads the local data from [Sprite Action Studio](https://github.com/hunmer/sprite-action-studio) and its optional [extension library](https://github.com/hunmer/sprite-action-library). The tested revisions contain **281 actions across 11 skeletons**. The data is installed separately. [Watch the original demonstration](https://www.bilibili.com/video/BV1nsU4zDEmA/).

On macOS or Linux, run the installer from the repository root. It uses Git to fetch the tested revisions and leaves existing directories intact.

```sh
./tools/workshop/install.sh
```

If you already have a checkout, click **选择工坊目录** and select the `sprite-action-studio` directory containing `presets/` and `resources/`. Place `sprite-action-library` beside it for extra actions. You can also set `FRAMORA_SPRITE_STUDIO` to the studio root. Framora reads the data directly without Python, LibTV or a preview server.

1. Open **角色动画 → 精灵动作工坊**. Entering a description first ranks matching action names higher. Search by Chinese name, ID or alias, such as `run_left`, and filter by skeleton. Click a thumbnail or drag the slider to inspect a pose.
2. Choose **用作姿势参考** (Use as pose guide) to apply the motion to your own character. Clicking **生成动作预览** sends the character, guide and optional direction to the configured assistant. Review the result before saving the transparent MOV.
3. Alternatively, **直接导入帧序列** (Import frames directly) saves the mannequin animation under `Generated/` locally. You can edit and export it without a model or character image.

Choose one action at a time. The importer supports horizontal PNG strips of 1–36 square frames and rounds fractional frame rates to the nearest integer. Guided generation needs a model that accepts multiple images and returns transparent PNGs. Verify the poses and grid before accepting. Check permissions for third-party assets before using them in a game. Saved MOV files travel with the project.

## Export formats

Every export creates a new subfolder under the project's `Exports/` directory by default. Cancellation or failure removes the current staging files.

| Output | What you get |
| --- | --- |
| `frame_0001.png` onward | Numbered frames in playback order with alpha. JPG is available for ordinary opaque clips. |
| `sprite.png` and `sprite.json` | A uniform grid in row-major order, with playback and sampling rates, coordinates, source indices and repair flags. |
| `Animation.unitypackage` | Individual sprites and a looping SpriteRenderer clip at 100 pixels per unit. Pixel-art canvas mode selects Point filtering. |
| `frames.zip` and `svg/` | An image sequence archive or SVG paths made from runs of matching pixels, suited to small pixel art. |
| `animation.apng` and `animation.mov` | RGBA animation or lossless PNG video for translucent effects. |
| `animation.webm` | VP9 video with alpha, for compatible players. |
| `animation.gif` and `animation.mp4` | GIF with binary transparency or MP4 on black. |

![Reviewing sheet layout, rate and destination before export](docs/images/export.png)

Use **导入序列 / 精灵图** (Import sequence / sheet) to reimport images, ZIPs or uniform sheets. A matching `sprite.json` next to `sprite.png` restores rows, columns, frame count and playback rate. You can also drop both files into the project. Static SVG import supports basic shapes and paths and skips scripts and external resources.

Ranges include the start and exclude the end. Sampling and playback rates are integers from 1 to 120 fps. Beyond 240 frames, previews are sampled and exports use the full requested rate. Keep clips within 240 frames for individual edits, loop checks and deduplication. Sheets support 1–32 columns, up to 16,384 pixels on either side and 64 million pixels in total.

## Optional AI and privacy

Framora checks the local Codex login on startup. Codex manages its own credentials. You can use import, preview, keying, editing and export offline. The app looks for Codex in the macOS ChatGPT or Codex app, on PATH or at `FRAMORA_CODEX_PATH`. See [Codex authentication](https://developers.openai.com/codex/auth/).

**API key mode is off by default.** Open **设置 → 启用 API Key** and save the base URL, text model, image model and key to enable it. Disable and save to return to local Codex.

![Optional API configuration showing the endpoint and model fields](docs/images/api-settings.png)

- Selection and batch planning use [Chat Completions](https://developers.openai.com/api/reference/resources/chat/subresources/completions/methods/create/). Visual matching requires image input. Generation and repair use [image edits](https://developers.openai.com/api/reference/resources/images/methods/edit/) with `b64_json` responses. The connection test only calls `/models`.
- Remote endpoints require HTTPS. Loopback addresses may use HTTP. Changing the endpoint requires a new key. Framora uses macOS Keychain, Windows Credential Manager or session memory on other systems.
- Planning sends instructions and settings. Batch planning includes media names and video metadata. Storyboards are opt-in. Generation sends the selected character and any chosen pose guide. Repair sends the target and available neighbors. Original videos, audio, project paths and keys stay out of model prompts. Model calls may incur charges.

## Tests and macOS packaging

```sh
dotnet test Framora.sln -c Release
# Optional integration check against an installed action library
FRAMORA_TEST_STUDIO="/path/to/sprite-action-studio" dotnet test Framora.sln -c Release
```

Default tests use simulated model responses. Media tests skip when FFmpeg or FFprobe is unavailable. Set `FRAMORA_TEST_CODEX=1` only to opt into a live text request.

```sh
./packaging/macos/build.sh
open publish/Framora.app
ditto -c -k --sequesterRsrc --keepParent publish/Framora.app publish/Framora.app.zip
```

The development bundle is ad hoc signed and has no Apple notarization. Use Archive Utility or `ditto -x -k` to extract it. For a self-contained build, place the platform's FFmpeg tools and licenses under the matching runtime directory before packaging.

Further reading in Chinese · [Frame Studio walkthrough](docs/framepacker.md) · [Codex integration](docs/openfilm-codex.md) · [Design and verification](DESIGN.md) · [Roadmap](ROADMAP.md)
