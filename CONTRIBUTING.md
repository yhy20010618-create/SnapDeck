# 贡献指南

请先按 [README](README.md#从源码构建) 恢复依赖并构建。提交问题时说明 SnapDeck 与 Windows 版本、来源应用、目标应用及最短复现步骤。跨机问题请注明复制方向。请使用虚构数据，不要附上个人剪贴板、凭据或未脱敏的日志。

## 不干扰桌面的回归检查

需要 Windows x64、Windows PowerShell 5.1 和 Python 3.13。以下测试在临时目录编译源码副本，使用进程内剪贴板和系统调用替身。

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tests\ClipIsolation\Run.ps1
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tests\ClipIsolation\Run.ps1 -ScaledPptLimit
python -B tests/run-resident-isolation.py
```

第二组使用较小的 PPT 测试阈值，便于覆盖上限。第三组检查常驻任务、剪贴板变化、界面提醒及取消行为。隔离测试不能证明真实双机同步或某一办公软件版本的兼容性。

> **请勿在日常桌面直接运行根目录的 `test.ps1`。** 原生测试可能清空或写入系统剪贴板、注册快捷键并模拟按键，只适合隔离虚拟机。不要将签名密钥放进测试环境。

## 提交修改

1. 从 `main` 创建分支，每次聚焦一个可验证的改动。修复问题时优先加入能在旧版复现的回归测试。
2. 说明修改前后的行为、已运行的检查和未验证的环境。涉及跨机复制时，同时验证重复内容和同名同大小的新内容。
3. 仅提交源文件和必要的合成测试数据。不要加入 DLL、模型、构建产物、用户配置或密钥。
4. 向项目提交代码前，请确认有权按项目的 [MPL 2.0](LICENSE) 许可提供该贡献。安全问题请按 [SECURITY.md](SECURITY.md) 私下报告。
