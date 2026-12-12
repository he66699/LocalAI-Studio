# LocalAI Manager

LocalAI Manager 是一个面向 Windows x64 的便携式本地模型管理器。它复用现有的 Basalt 和 ChatboxLite 工作区，提供模型启动、串行切换、预设与回滚、分类 API、提示词版本、知识库、硬件监控、资源保护、后台服务和独立远程管理。

## 特点

- 极简 WinForms 管理器，使用系统自带 .NET Framework 4.8，不安装运行库。
- NVIDIA 控制台风格，纯黑背景、亮绿色强调色、左侧导航和中英文参数对照。
- 两个 Qwen4 模型按需串行加载，保留原有 Basalt 性能配置。
- 支持本地 OpenAI 兼容 EXE 作为额外推理引擎。
- 基础、进阶、专家三级参数，预设支持新建、复制、导入、导出、备份和恢复。
- 分类 API 支持独立 Key、路径、端口、限流、提示词模块和局域网开关。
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
    LocalAIManager.exe
    ...
  Basalt/
    configs/
    python/
  ChatboxLite/
```

双击 `Manager/LocalAIManager.exe`。首次启动只在 `Manager/data` 内创建本地配置。模型、原始 Basalt 配置、专家分布文件、API Key、TLS 私钥、日志和索引都不应提交到 Git。

## 编译与测试

在 `Manager` 目录运行：

```bat
build.cmd --ci
```

构建需要 Windows 自带的 .NET Framework C# 编译器和工作区中的 `Basalt/python/python.exe`。构建脚本通过后会把编译临时目录和 Python 缓存放在 E 盘项目目录内。

界面自检：

```bat
LocalAIManager.exe --self-test <项目内空目录>
```

资源采样：

```bat
LocalAIManager.exe --measure <项目内数据目录> tray|front|monitor 60
```

两个模型的 64K 串行对照测试使用：

```bat
Basalt\.venv\Scripts\python.exe -B tests\serial_bench.py 9
```

测试要求测试时没有其他进程占用 `18080`，脚本通过管理器控制接口依次启动和停止两个模型。本机实测数据见 [TEST_RESULTS.md](TEST_RESULTS.md)，原始 CSV 和 JSON 位于 `results/`。

## 项目文档

- [安装与功能说明](Manager/README.md)
- [本机测试成绩](TEST_RESULTS.md)
- [项目经验](PROJECT_EXPERIENCE.md)
- [串行模型测试](tests/serial_bench.py)
- [长上下文测验](tests/long_context_iq.py)

## 仓库范围

仓库包含管理器源码、构建脚本、图标、测试脚本、测试成绩和项目经验。仓库不包含模型权重、Basalt 运行时、ChatboxLite、编译后的 EXE、`Manager/data`、API Key、证书、TLS 私钥或本机用户配置。
