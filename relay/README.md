# 自建独立文件中继

此目录提供一对设备使用的私有转发服务，不提供公用入口、账号注册或发现其他人的设备。两端均通过出站 WebSocket 连接自己的服务。中继不解析文件内容，不写文件，不缓存离线消息。

## 准备服务

1. 在自己的 Linux 服务器上准备 Python 3.10 以上版本和 `websockets==15.0.1`，把依赖和 `relay.py` 安装到 `/opt/snapdeck-relay`。例如使用 `python3 -m pip install --target /opt/snapdeck-relay websockets==15.0.1`。
2. 配置自己的 HTTPS 反向代理，只将为 SnapDeck 分配的一个精确路径改写成 `/v1` 并反代到 `127.0.0.1:17864`。保留升级请求头和授权头。使用有效的 TLS 证书，不重定向，不记录授权头，不向公网开放后端端口。
3. 在作为配置端的 Windows 电脑上退出 SnapDeck，运行 `relay/provision.ps1 -Endpoint 'wss://your-host.example/your-path'`，替换为自己的入口。此脚本在当前 Windows 用户下生成并保护访问凭据，输出一行服务端校验值。把这一行写入服务器仅 root 可读的 `/etc/snapdeck-relay.env`，不要公开。
4. 将 `snapdeck-relay.service` 安装到 `/etc/systemd/system` 后运行 `systemctl daemon-reload` 和 `systemctl enable --now snapdeck-relay`。服务只在回环地址接收请求。无授权访问应返回 HTTP 403。启动配置端 SnapDeck。
5. 两端右键托盘图标选择「独立文件传输」。配置端发起邀请，另一端粘贴并连接。核对两台电脑上的数字，在配置端确认。已配对时再次打开此菜单可解除配对。

## 运行与验证

- 服务按配置端凭据和当前指定的另一端凭据鉴权。未授权的请求在 WebSocket 升级前被拒绝。只允许一对设备同时在线，配置端离线后关闭配对通道。更换设备时先在配置端解除旧配对。
- 每次连接生成临时 P-256 密钥，结合邀请秘密或配对密钥导出独立的双向 AES-GCM 会话密钥。邀请成功后替换为新配对密钥。消息按连接序号认证，收件核验整批文件后还需来源端确认本次复制仍有效。
- 在安装构建依赖和上述 Python 依赖的 Windows 电脑上运行 `python -B tests/wire-loopback.py test`。测试生成临时凭据，使用本机回环地址和合成文件，不接触正式服务或桌面剪贴板。
