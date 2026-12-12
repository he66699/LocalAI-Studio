# 运行数据参考

这里保存本机管理器的可公开部分，方便恢复初始结构：

- `settings.json`：界面、启动、关闭、切换和采样设置。
- `profiles/*.json`：两个 Qwen4 的运行参数。
- `control.example.json`：后台管理和远程管理结构。真实密钥已移除。
- `gateway.example.json`：两个 API 分类和提示词配置。真实 Key 已移除。

公开仓库不包含真实管理 Key、API Key、TLS 证书或私钥。推荐恢复正常数据后首次启动时让管理器生成新密钥，再把它填入各客户端。不要把生成的 `Manager/data` 原样提交到公开仓库。

`control.example.json` 和 `gateway.example.json` 是结构参考。复制运行时应先更换所有空 Key，避免启动后使用无保护凭据。
