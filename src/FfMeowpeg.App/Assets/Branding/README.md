# Branding

应用图标的源文件与导出件。**这些文件是专有美术资源，不随源代码以 Apache-2.0 授权**，详见同目录的 `LICENSE.txt`。

| 文件 | 用途 |
| --- | --- |
| `app.svg` | 矢量源文件（512×512，可任意放大） |
| `app-512.png` / `app-256.png` / `app-128.png` / `app-64.png` / `app-32.png` | 各尺寸位图导出，`app-512.png` 是生成 ico 的输入 |
| `app.ico` | 多尺寸 Windows 图标：exe 资源、窗口/任务栏、安装向导共用 |
| `make-app-ico.py` | 从 `app-512.png` 重新生成 `app.ico` |

## app.ico 内含尺寸

16 / 20 / 24 / 32 / 40 / 48 / 64 / 128 / 256，全部为 PNG 压缩条目。

上游素材包自带的 `favicon.ico` 只有 48/32/16 三档，任务栏小尺寸与资源管理器大图标预览会糊，因此不使用它，而是从 512 位图重新生成全尺寸。

## 重新生成

需要 Python 3 与 Pillow：

```sh
pip install pillow
cd src/FfMeowpeg.App/Assets/Branding
python3 make-app-ico.py          # 生成并列出条目
python3 make-app-ico.py --list   # 只检查现有 app.ico
```

脚本先把 512 位图逐级折半再落到目标尺寸（`LANCZOS`），避免一步 512→16 把两根墨绿竖瞳糊掉。

## 换图标

1. 用新的 512×512 RGBA 图替换 `app-512.png`，同时替换 `app.svg` 与各尺寸 PNG 导出；
2. 重新运行 `make-app-ico.py`；
3. 构建后目视确认 exe 图标、任务栏图标与安装向导图标。

`app.ico` 同时被 `FfMeowpeg.App.csproj`（`<ApplicationIcon>` 与运行时 Content 复制）和 `packaging/ffMeowpeg.iss`（`SetupIconFile`）引用，三处路径都指向本目录，不需要改其他地方。
