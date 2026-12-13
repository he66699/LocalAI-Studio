# LocalAI Studio

## 新版 Windows 桌面工作台

[Studio 源码与安装说明](Studio/README.md) · [模型配置](Studio/models) · [Open WebUI 许可证](Studio/frontend/upstream/LICENSE)

新版使用 WebView2 和 Svelte，支持本地模型路径与参数管理、流式聊天、上游渠道、按 Key 分组的提示词注入、局域网关与请求日志。模型需要手动启动。请按新版说明构建并保留配套目录。

## 旧版 Manager

以下下载和操作说明适用于旧版 v1.1.0。新版使用独立的数据目录。


LocalAI Studio 是一个面向 Windows x64 的便携式本地智能工作台。它复用现有的 Basalt 和 ChatboxLite 工作区，提供模型启动、串行切换、参数优化、预设与回滚、分类 API、提示词版本、知识库、硬件监控、资源保护、后台服务和独立远程管理。

## 下载

- [LocalAIStudio.exe](https://github.com/he66699/LocalAI-Studio/releases/latest/download/LocalAIStudio.exe)
- [LocalAIStudio-windows-x64.zip](https://github.com/he66699/LocalAI-Studio/releases/latest/download/LocalAIStudio-windows-x64.zip)
- Release 同时提供 `checksums.txt`，列出实际下载资产的 SHA-256
- 本机验证构建 EXE SHA-256：`2A0B3CC46A8D9C69F9C200C81ADC434F6A4022FC7E66D9AF040220265498C2C4`
- Qwen4 模型下载方式：[MODEL_DOWNLOAD.md](MODEL_DOWNLOAD.md)
- 无密钥运行数据参考：[runtime-data](runtime-data)

## 安装到现有工作区

Release 中的 `LocalAIStudio.exe` 是管理器组件，不包含 Basalt、ChatboxLite 或模型权重。它必须放回现有 LocalAI 工作区再启动。

1. 下载 `LocalAIStudio.exe`。
2. 放入现有工作区的 `Manager` 文件夹，路径形如 `LocalAI\Manager\LocalAIStudio.exe`。
3. 确认同级仍存在 `Basalt\configs\qwen4-13g-direct.json`、`Basalt\python\python.exe` 和 `ChatboxLite`。
4. 从 `LocalAI\Manager\LocalAIStudio.exe` 启动。

正确结构：

```text
LocalAI/
  Manager/
    LocalAIStudio.exe
  Basalt/
    configs/
      qwen4-13g-direct.json
      qwen4-13g-direct-abliterated.json
    models/
    python/
  ChatboxLite/
```

不要直接从 Downloads、Release 解压目录或仓库根目录运行 EXE。出现“找不到 Basalt 原始配置”表示程序不在现有工作区的 `Manager` 文件夹内，或者 `Basalt` 不在它的上一级目录。

## 特点

- 极简 WinForms 管理器，使用系统自带 .NET Framework 4.8，不安装运行库。
- NVIDIA 控制台风格，纯黑背景、亮绿色强调色、左侧导航和中英文参数对照。
- 两个 Qwen4 模型按需串行加载，保留原有 Basalt 性能配置。
- 支持本地 OpenAI 兼容 EXE 作为额外推理引擎。
- 基础、进阶、专家三级参数，预设支持新建、复制、导入、导出、备份和恢复。
- 分类 API 支持独立 Key、路径、端口、限流、提示词模块和局域网开关。
- API 页面支持添加默认组别、一键复制完整配置，并可单独复制每个分类的 JSON。
- 提示词支持动态变量、自定义变量、条件判断、版本组合、历史版本与回滚。
- 本地知识库默认关键词检索，语义检索按需启动。
- 低频 GPU、磁盘、SSD 健康、分类请求与 Token 使用统计。
- 系统托盘、独立后台服务，管理器退出后模型仍可继续运行。
- 分级资源保护和默认仅记录元数据的简洁日志。
- 远程管理使用独立 HTTPS 与认证，默认关闭。
- 启动、退出、模型切换和失败回滚行为均可配置。

## 环境与启动

目录结构应保持以下关系：

```text
LocalAI/
  Manager/
    LocalAIStudio.exe
    ...
  Basalt/
    configs/
    python/
  ChatboxLite/
```

双击 `Manager/LocalAIStudio.exe`。首次启动只在 `Manager/data` 内创建本地配置。模型、原始 Basalt 配置、专家分布文件、API Key、TLS 私钥、日志和索引都不应提交到 Git。

## 编译与测试

在 `Manager` 目录运行：

```bat
build.cmd --ci
```

构建需要 Windows 自带的 .NET Framework C# 编译器和工作区中的 `Basalt/python/python.exe`。构建脚本通过后会把编译临时目录和 Python 缓存放在 E 盘项目目录内。

界面自检：

```bat
LocalAIStudio.exe --self-test <项目内空目录>
```

资源采样：

```bat
LocalAIStudio.exe --measure <项目内数据目录> tray|front|monitor 60
```

两个模型的 64K 串行对照测试使用：

```bat
Basalt\.venv\Scripts\python.exe -B tests\serial_bench.py 9
```

测试要求测试时没有其他进程占用 `18080`，脚本通过管理器控制接口依次启动和停止两个模型。本机实测数据见 [TEST_RESULTS.md](TEST_RESULTS.md)，原始 CSV 和 JSON 位于 `results/`。

## 项目文档

- [安装与功能说明](Manager/README.md)
- [模型下载方式](MODEL_DOWNLOAD.md)
- [本机测试成绩](TEST_RESULTS.md)
- [项目经验](PROJECT_EXPERIENCE.md)
- [串行模型测试](tests/serial_bench.py)
- [长上下文测验](tests/long_context_iq.py)

## 仓库范围

仓库包含管理器源码、构建脚本、图标、最终管理器 EXE、模型下载脚本、测试脚本、测试成绩、项目经验，以及去除真实密钥后的运行数据参考。两个模型权重合计 64.046 GiB，继续保存在公开模型仓库中并由固定下载脚本获取。仓库不包含 Basalt 运行时、ChatboxLite、真实 API Key、证书或 TLS 私钥。
