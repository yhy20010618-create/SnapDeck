# 第三方组件

SnapDeck 的源码许可仅覆盖项目自身有权授权的部分。第三方软件、模型、字体和商标保留各自的权利及许可。仓库不随附 SDK 二进制文件、预训练模型或 OCR 运行库。分发自己的程序或 OCR 包前，请核对所用版本的许可及随附声明要求。

| 组件 | 用途和来源 |
| --- | --- |
| Microsoft.Web.WebView2 1.0.2903.40 | 可选网页渲染。[NuGet 包](https://www.nuget.org/packages/Microsoft.Web.WebView2/1.0.2903.40)中的 .NET Framework 组件和 x64 Loader 在构建时嵌入程序。恢复脚本同时提取原包的 `vendor/LICENSE.txt` 和 `vendor/NOTICE.txt`，再分发请遵守微软条款 |
| Microsoft .NET Framework、Windows Runtime 和 WebView2 Runtime | [Windows 桌面运行环境](https://learn.microsoft.com/microsoft-edge/webview2/concepts/distribution)，由系统或运行时安装包提供 |
| PP-OCRv5 中文检测和识别模型 | 可选 OCR 扩展包，来自 [PaddleOCR](https://github.com/PaddlePaddle/PaddleOCR) 及 [RapidOCR 模型分发](https://www.modelscope.cn/models/RapidAI/RapidOCR)。模型版本与校验值见 `tools/build-ocr-pack.ps1` |
| ONNX Runtime | 本机执行 OCR 模型，见[上游许可证](https://github.com/microsoft/onnxruntime/blob/main/LICENSE)及[第三方声明](https://github.com/microsoft/onnxruntime/blob/main/ThirdPartyNotices.txt) |
| Microsoft Visual C++ 运行库 | OCR 扩展包的运行依赖。请核对[微软再分发说明](https://learn.microsoft.com/cpp/windows/redistributing-visual-cpp-files)。微软数字签名用于确认文件来源，分发权限需另行确认 |

应用图标及工作台示例图用于识别本项目。源码许可不赋予使用第三方商标或以官方名义发布衍生版本的权利。
