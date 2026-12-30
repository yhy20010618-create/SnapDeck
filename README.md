<p align="center">
  <img alt="" src="assets/icon/128.png" width="88">
</p>
<h1 align="center">SnapDeck</h1>
<p align="center">Windows 截图、长截图、桌面贴图与离线文字识别</p>
<p align="center">
  <a href="https://github.com/yhy20010618-create/table-clip-img-releases/releases/latest/download/SnapDeck.exe"><strong>下载 SnapDeck.exe · Windows x64</strong></a> ·
  <a href="#从源码构建">从源码构建</a> ·
  <a href="docs/privacy.md">隐私与联网说明</a> ·
  <a href="SECURITY.md">报告安全问题</a>
</p>

<p align="center">
  <a href="https://github.com/yhy20010618-create/SnapDeck/actions/workflows/windows.yml"><img alt="Windows 构建与隔离测试" src="https://github.com/yhy20010618-create/SnapDeck/actions/workflows/windows.yml/badge.svg"></a>
  <a href="LICENSE"><img alt="Mozilla Public License 2.0" src="https://img.shields.io/badge/license-MPL--2.0-blue"></a>
</p>

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/workbench-dark.png">
  <img alt="SnapDeck 工作台，左侧是功能开关，右侧可修改快捷键" src="docs/images/workbench-light.png" width="852">
</picture>

## 第一次使用

1. 下载 [SnapDeck.exe](https://github.com/yhy20010618-create/table-clip-img-releases/releases/latest/download/SnapDeck.exe)，保存到固定目录后运行。已安装旧版的用户可以直接使用应用内更新，保留原有设置。旧版专用的兼容包无需另行下载。
2. 按 **Ctrl + 1** 框选屏幕。按 Enter 复制，Ctrl + S 保存，右键或 Esc 取消。需要截取整个页面时选择滚动截图，在预览里确认拼接结果。
3. 双击系统托盘图标打开工作台。可修改快捷键，选择浅色、深色或跟随系统，也可单独关闭表格转图、跨机直通等功能。

| 快捷键 | 操作 |
| --- | --- |
| Ctrl + 1 | 框选、标注或滚动截图 |
| F3 | 把剪贴板中的图片或文字贴在桌面上 |
| Shift + F3 | 隐藏或显示所有贴图 |
| F4 | 框选区域并在本机识别文字 |
| Shift + F4 | 识别后直接复制文字 |

首次使用高精度识别时需要下载模型，缓存后可离线使用。下载失败时会尝试系统 OCR，识别语言取决于本机语言包。

## 日常使用场景

- **核对资料**　贴图支持缩放、透明度和再次标注。长截图会在选区旁显示实时预览。
- **发送表格**　复制支持的网页或办公表格时，SnapDeck 会尝试为剪贴板补充图片，同时保留原有格式。颜色、删除线、合并单元格等效果取决于来源应用提供的数据。
- **远程办公**　进入受支持的远控窗口后，本机可以让出快捷键。跨机直通借助已有远控剪贴板传递原文件和 PPT 单页，实际效果取决于两端应用和远控设置。
- **微信附件**　两端升级至 v3.3.22 并打开跨机直通。在 Windows 微信中复制已下载的文件，到云电脑桌面或支持粘贴附件的聊天框按 Ctrl+V。也可以在本机网页直接粘贴。连续换文件或重复复制同一个文件都无需先复制其他内容。后台同步和切换窗口时鼠标旁不弹提示。如果按下粘贴时文件仍在传输，等就绪提示后检查目标窗口，尚未贴出时再按一次。批次上限为 100 MiB，目标网站仍可限制文件类型和大小。
- **独立文件传输**　建议两端使用 v3.4.3 或以上，开启跨机直通。先[配置自己的私有中继](relay/README.md)。在配置端右键托盘图标或在工作台点击「独立传输」。出现「复制邀请」时点一下，保持窗口打开。另一台电脑通过同一入口粘贴邀请，点「连接」。两屏的六位数字一致时，在配置端确认配对。安装包没有内置公用服务。
- **重新配对**　网络恢复后在原窗口重试。邀请过期时，在配置端点「换新邀请」，按 Ctrl+A、Ctrl+C 复制。另一端按 Ctrl+V 替换整段旧邀请，再点「连接」。请勿向他人转发邀请。
- **日常互传**　配对后自动重连，普通文件复制后自动发给对端。每批最多 128 项、100 MiB，整批核对 SHA-256 后可直接粘贴。支持微信附件、同名多文件。不发送剪切项、目录、占位文件或快捷方式。无需映射磁盘。未配对的兼容模式保留原有 uSmartView 共享盘和远控路径。
- **整份 PPT**　先保存演示文稿，在文件夹里复制文件。允许读取时可以保持打开。等待托盘显示已接收后粘贴。普通 PPTX 自动检查包内数据。远控软件自身的剪贴板同步独立运行，若有冲突可关闭其文件同步。
- **跨机截图**　两端使用 v3.3.19 或更高版本、启用跨机直通时，照常截图和粘贴即可。如果远控丢弃了 PNG，但保留了 SnapDeck 输出的单图富文本和位图，本地端会尝试取回校验通过的原图。若远控只送达已失真的位图，无法无损还原。

> 默认启用剪贴板相关功能。跨机文件可能暂存在磁盘上，日志可能包含文件名。处理敏感资料前，请先阅读[隐私与联网说明](docs/privacy.md)。

## 从源码构建

使用 Windows 10/11 x64、Windows PowerShell 5.1、.NET Framework 4.8 和系统自带的 `curl.exe`。构建脚本使用 `C:\Windows` 下的框架编译器、WPF 引用和 Windows 元数据。可选的网页渲染需要 WebView2 Runtime。

```powershell
git clone https://github.com/yhy20010618-create/SnapDeck.git
Set-Location SnapDeck
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tools\restore-webview2.ps1
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
```

输出为 `dist\SnapDeck.exe`。恢复脚本从 NuGet 下载固定版本的 Microsoft WebView2 SDK，并校验压缩包和三个 DLL 的 SHA-256。已有离线包时，可给恢复脚本传入 `-PackagePath` 指向相同版本的 `.nupkg` 文件。

自行构建无需私钥。自编译版和正式版使用同一套本机配置、单实例锁和默认更新源。测试修改版前建议使用隔离的 Windows 账户或虚拟机。制作独立发行版时，请更换更新来源、公钥、品牌和数据目录，避免用户混淆。

## 参与项目

- [开发及测试指南](CONTRIBUTING.md) · [提交问题](https://github.com/yhy20010618-create/SnapDeck/issues/new/choose) · [版本记录](CHANGELOG.md)
- `src/` 包含 WinForms 应用、截图工具、剪贴板处理、OCR 和更新器。测试代码仅加入带 `-WithTests` 的构建。
- [源码仓库](https://github.com/yhy20010618-create/SnapDeck)从 v3.3.17 开始整理。[程序发行仓库](https://github.com/yhy20010618-create/table-clip-img-releases)继续提供正式程序、签名更新清单和 OCR 扩展包。

## 许可

SnapDeck 自有源码采用 [Mozilla Public License 2.0](LICENSE)，版权声明见 [NOTICE](NOTICE)。可以使用、修改和商用。分发包含受许可代码的可执行程序时，请向接收者说明如何获取相应的 MPL 源码，包括你对这些文件的修改。

项目保留 [Sniplite 的 MIT 许可声明](docs/licenses/Sniplite-1.6.2-MIT.txt)。第三方代码、模型和运行库适用各自条款，详见[第三方说明](THIRD_PARTY_NOTICES.md)。
