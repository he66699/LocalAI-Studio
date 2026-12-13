# LocalAI Studio 桌面版

## 构建和运行

在 Windows x64 上准备 .NET Framework 4.8、WebView2 Runtime、Node.js 22 和 npm。使用 PowerShell 从仓库根目录执行以下命令。首次构建会从 NuGet 获取 WebView2 SDK 1.0.2903.40 并验证 SHA-256，前端依赖由锁文件固定。

~~~powershell
./Studio/build.ps1
./LocalAIStudio.exe
~~~

请在独立目录构建。保留根目录的 EXE、配置文件、WebView2 DLL、Studio 目录和 Basalt 环境。启动管理端需要 Basalt/python/python.exe（Python 3.12）。真实推理还需要完整 Basalt 环境，包括 engine/serve、engine/bin/basalt.exe、cuda 和 .venv/Lib/site-packages。仓库不包含引擎、权重或用户数据。

## 使用

1. 在「本地模型」选择现有配置，或通过「添加模型路径」引用本机 .basalt 文件。内置模板默认查找 Basalt/models，缺少文件时无法启动。新路径沿用普通版的可编辑参数，不共享内置专家分布。启动前请核对参数与引擎兼容性。
2. 保存参数后点击「启动模型」。进程启动后仍需等待加载。访问 http://127.0.0.1:18080/health 检查 loaded 为 true，使用引擎返回的模型 ID。
3. 在「上游渠道」填入 http://127.0.0.1:18080/v1 和模型 ID。添加 API 分组、允许的模型与提示词，再创建分组密钥。
4. 客户端统一使用 http://127.0.0.1:18089/v1 和对应的 Bearer Key。支持 GET /v1/models 与 POST /v1/chat/completions（含 SSE）。局域网访问需要另行启用并选择授权分组。HTTP 明文传输仅适合受信任的网络。
5. Studio/data 包含本机配置、密钥、缓存和日志，请勿上传。内置模板需按原始字节保留以通过校验。通过软件编辑的参数独立保存到 Studio/data/runtime。

## 本机验收

先运行桌面自检，结果写入 Studio/.cache/desktop-test/result.txt。网关测试使用自检生成的模拟数据，另会核对两个默认模型文件与引擎二进制是否存在。两项测试均不加载模型。

~~~powershell
Start-Process ./LocalAIStudio.exe -ArgumentList '--ui-test' -Wait
./Basalt/python/python.exe -B Studio/tests/gateway_test.py
~~~

界面使用 Open WebUI v0.6.43 的部分组件与资源。相关文件和许可见 [frontend/upstream](frontend/upstream)。旧版 Manager 和其发布流程单独保留。
