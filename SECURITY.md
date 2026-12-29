# 安全问题报告

请使用 [GitHub 私密漏洞报告](https://github.com/yhy20010618-create/SnapDeck/security/advisories/new) 联系维护者。优先检查最新正式版。普通使用问题请使用 Issues。

报告请附上受影响版本、Windows 版本、涉及的功能、预期行为和可复现的最小示例。请用模拟数据复现。不要上传真实剪贴板内容、敏感文件、完整日志、账户凭据或签名私钥。

## 下载和更新

- 从[正式发行仓库](https://github.com/yhy20010618-create/table-clip-img-releases/releases/latest)下载程序。源码仓库的工作流仅构建和测试，不持有发布密钥。
- 内置更新器使用公钥验证版本、文件大小和 SHA-256 构成的签名数据，随后检查下载文件。更新清单签名与 Windows Authenticode 文件签名是两种机制。
- 如果下载内容校验失败，请停止安装并报告版本号、下载来源和错误提示。不要通过关闭安全防护或跳过校验来安装。
- 有关数据留存、远程同步和联网行为，请参阅[隐私说明](docs/privacy.md)。
