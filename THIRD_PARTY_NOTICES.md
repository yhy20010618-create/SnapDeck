# 第三方组件

SnapDeck 的源码许可仅覆盖项目自身有权授权的部分。第三方软件、模型、字体和商标保留各自的权利及许可。仓库不随附 SDK 二进制文件、预训练模型或 OCR 运行库。分发自己的程序或 OCR 包前，请核对所用版本的许可及随附声明要求。

| 组件 | 用途和来源 |
| --- | --- |
| Microsoft.Web.WebView2 1.0.2903.40 | 可选网页渲染。[NuGet 包](https://www.nuget.org/packages/Microsoft.Web.WebView2/1.0.2903.40)中的 .NET Framework 组件和 x64 Loader 在构建时嵌入程序。恢复脚本同时提取原包的 `vendor/LICENSE.txt` 和 `vendor/NOTICE.txt`，再分发请遵守微软条款 |
| Microsoft .NET Framework、Windows Runtime 和 WebView2 Runtime | [Windows 桌面运行环境](https://learn.microsoft.com/microsoft-edge/webview2/concepts/distribution)，由系统或运行时安装包提供 |
| PP-OCRv5 中文检测和识别模型 | 可选 OCR 扩展包，来自 [PaddleOCR](https://github.com/PaddlePaddle/PaddleOCR) 及 [RapidOCR 模型分发](https://www.modelscope.cn/models/RapidAI/RapidOCR)。模型版本与校验值见 `tools/build-ocr-pack.ps1` |
| ONNX Runtime | 本机执行 OCR 模型，见[上游许可证](https://github.com/microsoft/onnxruntime/blob/main/LICENSE)及[第三方声明](https://github.com/microsoft/onnxruntime/blob/main/ThirdPartyNotices.txt) |
| Microsoft Visual C++ 运行库 | OCR 扩展包的运行依赖。请核对[微软再分发说明](https://learn.microsoft.com/cpp/windows/redistributing-visual-cpp-files)。微软数字签名用于确认文件来源，分发权限需另行确认 |

## ISRG Root X2

随程序附带 Internet Security Research Group 发布的 [ISRG Root X2 自签名公开根证书](https://letsencrypt.org/certs/isrg-root-x2.der)，用于独立文件传输的证书链验证。[证书详情和信任期限](https://letsencrypt.org/certificates/)由签发机构公布。文件 `assets/isrg-root-x2.der` 的 SHA-256 为 `69729B8E15A86EFC177A57AFB7171DFC64ADD28C2FCA8CF1507E34453CCB1470`。

## Sniplite 1.6.2

SnapDeck 开发时参考了 [Sniplite 1.6.2](https://github.com/MrTangLuyao/sniplite/tree/v1.6.2)。为保留上游署名和许可，仓库附有该版本的 [MIT 许可原文](docs/licenses/Sniplite-1.6.2-MIT.txt)。

Copyright (c) 2026 sniplite contributors

如分发内容包含 Sniplite 的 MIT 授权代码或其实质性部分，请随附该版权声明及完整许可。SnapDeck 自有代码的许可不取代上游许可。

Sniplite 桌面包中的运行库与模型有各自的权利人，详见[上游 OCR 组件说明](https://github.com/MrTangLuyao/sniplite/blob/v1.6.2/res/ocr-notice.txt)。SnapDeck 的 OCR 扩展包使用 ONNX Runtime 和 Microsoft Visual C++ 运行库，这些组件的分发需要分别核对许可。

## 分发时需要保留的材料

- 仓库附有 Microsoft.Web.WebView2 1.0.2903.40 原包中的[许可证](docs/licenses/WebView2-LICENSE.txt)和[第三方声明](docs/licenses/WebView2-NOTICE.txt)。分发内嵌该 SDK 的可执行程序时，请将所需声明随文档或其他分发材料一并提供。
- OCR 扩展包单独分发。当前版本含 `LICENSE-onnxruntime.txt`、`ThirdPartyNotices-onnxruntime.txt`、`LICENSE-PaddleOCR.txt`。重新打包时，请逐项核对模型、ONNX Runtime 和 VC++ 运行库的来源、许可及必要声明。不能仅凭其他应用中存在相同的 DLL 就推定有权再次分发。

应用图标及工作台示例图用于识别本项目。源码许可不赋予使用第三方商标或以官方名义发布衍生版本的权利。
