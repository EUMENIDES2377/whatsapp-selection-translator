# WhatsApp 选区翻译

Windows 桌面小工具。选中 WhatsApp Desktop 聊天正文，再点击浮动面板上的「翻译选区」，即可在小窗中查看简体中文译文。可复制译文，按 Esc 关闭结果。应用支持托盘运行。

## 使用

1. 运行 `WhatsApp选区翻译.exe`，打开面板「设置」。
2. 填入 Chat Completions 兼容的 HTTPS 接口地址、模型 ID 和你自己的 API 密钥，再保存。密钥使用当前 Windows 用户的 DPAPI 加密。
3. 在 WhatsApp Desktop 拖选正文，点「翻译选区」。若该版本无法直接复制选区，先用 WhatsApp 的消息菜单复制，再点「翻译剪贴板」。

点击「翻译选区」时，工具会检查前台 WhatsApp Desktop，并尝试使用 Ctrl+C 复制选区。只有剪贴板收到来自 WhatsApp 的新文本时才会读取。选区复制会更新剪贴板。翻译只由面板点击触发，工具不会在聊天框输入或发送消息。在线翻译会把待译文字发往你配置的接口。

## 构建

在装有 .NET Framework 4.8 的 Windows 10 或 Windows 11 上，在仓库根目录运行：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\Build.ps1
```

生成的 EXE 位于仓库根目录。可选的离线回退需要自备兼容的便携 Python 运行库。在设置中选择该运行库的 `python.exe`。运行库需包含 `vendor` 依赖和 `models` 语言包。离线依赖和语言包需自行安装。
