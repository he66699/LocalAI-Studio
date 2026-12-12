# LocalAI Studio

Windows x64 便携版。将 Manager、Basalt 和 ChatboxLite 留在同一个 LocalAI 目录下，双击 **LocalAIStudio.exe**。Windows 自带的 .NET Framework 4.8 用于界面，后台使用现有 Basalt 便携 Python。双击 build.cmd 可重新编译并运行网关测试。命令行构建可执行 build.cmd --ci。

从 GitHub Release 下载的单文件 EXE 必须放入现有工作区的 `Manager` 文件夹，最终路径应形如 `LocalAI\Manager\LocalAIStudio.exe`。程序会从自身上一级目录读取 `Basalt\configs\qwen4-13g-direct.json`、`Basalt\python\python.exe`、模型目录和 `ChatboxLite`。如果从 Downloads、Release 解压目录或仓库根目录启动，就会提示找不到 Basalt 原始配置。

首次打开只创建本地配置。Manager/data 保存界面设置、预设、密钥、日志、索引和运行时临时文件。构建及自检文件放在 Manager/.build。原始启动脚本、模型、配置和专家分布文件保留在原位置。后台在 Manager/data 内为每个模型创建可写的专家分布缓存，并从预设指定的文件读取初始数据。

## 模型与 ChatboxLite

在「模型管理」选择预设，在「运行概览」启动。两个 Qwen4 分别从 Basalt/configs 中原有的 direct 配置派生。模型 ID 分别为 Qwen4-35B-A3B 和 Qwen4-35B-A3B-abliterated。在 ChatboxLite 或客户端里切换时，刷新模型列表并选择当前 ID。

- 「运行参数」提供基础、进阶和专家 JSON。更改保存后在下次模型启动时生效。「配置管理」支持导入、导出和复制。「恢复上一版」读取上一次成功保存前的配置。
- 第二引擎可在「配置管理」添加本地 OpenAI 兼容 EXE。填写 /v1/models 返回的模型 ID、工作目录和参数数组。引擎应监听 127.0.0.1:18080。以 llama.cpp 为例，参数数组包含 -m、模型路径、--host、127.0.0.1、--port、18080、--alias、所填的模型 ID。选择对应预设后按需启动。
- ChatboxLite 沿用现有应用和 127.0.0.1:18081。它连接当前的 18080 推理引擎。原 BasaltLan 可在系统设置单独启用。
- 系统设置可配置启动时运行的组件、关闭至托盘、退出并保留服务，以及等待空闲后切换或立即切换。启动失败可恢复前一个运行配置。独立后台继续管理其启动的进程。遇到外部启动的推理服务占用 18080 时，界面会报出端口冲突。

## 分类 API 与远程控制

分类网关默认使用 127.0.0.1:18089，支持 /v1/models 与 /v1/chat/completions，包含 SSE 流式响应。分类独立配置端口、前缀、Key、上游、注入顺序、模型和采样默认值。修改监听端口或范围后点「应用监听 / 启动」。分类局域网访问需要同时打开总开关和该分类的局域网选项。原 BasaltLan 使用自己的地址、密钥和提示词。

「添加默认组别」会恢复一个名称为“默认”、根路径为 `/v1` 的标准分类，已有同名分类时不会重复添加。「一键复制配置数据」把完整的 gateway 配置 JSON 放入剪贴板；每个分类还有独立的「复制分类 JSON」按钮。复制内容包含 API Key，只应粘贴到可信的本地工具或私密配置中。

远程管理默认关闭。在「远程管理」填写监听 IPv4、来源网段、HTTPS 端口、PEM 证书和私钥，单独设置管理 Key。客户端需信任该证书，使用 Authorization Bearer 管理 Key。可调用 GET /control/status 和 /control/profiles，以及 POST /control/start、/control/switch、/control/stop、/control/gateway、/control/chatbox。启停模型传 {"profile":"预设名称"}，网关和 ChatboxLite 传 {"enabled":true}，stop 传 {}。本机控制监听 127.0.0.1:18088。

## 提示词与知识库

提示词按「名称@版本」保存。全局模块及分类模块按所填顺序注入，将模块引用换回旧版本即可回滚。支持 {{date}}、{{time}}、{{api}}、{{model}}、{{knowledge}}、全局与分类自定义变量，以及 {{#if api=编程}}内容{{/if}} 等值条件。分类注入策略包含前置、后置、替换和关闭。

知识库从专用资料文件夹索引 UTF-8 文本。把知识库名填入分类，然后按需建立索引。默认用关键词检索。语义模式可连接现有本机 /v1/embeddings 服务，也可按需启动兼容的嵌入 EXE。点击「建立语义索引」后，在分类中选择 semantic。

~~~json
{
  "笔记": {
    "path": "<资料目录>",
    "embedding": {
      "model": "embed",
      "executable": "<嵌入引擎 EXE>",
      "arguments": [
        "-m", "<嵌入模型文件>",
        "--host", "127.0.0.1", "--port", "{port}",
        "--alias", "embed", "--embeddings", "--pooling", "mean"
      ]
    }
  }
}
~~~

已有嵌入服务可用 {"port":18092,"model":"embed"}。按需 EXE 使用临时本机端口，索引或查询结束后退出。语义读数不可用或没有索引时回退关键词。

## 监控与日志

硬件页按采样间隔读取 GPU 和物理磁盘速率。查询 SSD 健康信息时优先读取 NVMe SMART，其他设备使用 Windows 存储可靠性接口。资源阈值按 RAM、GPU 温度、显存和工作盘余量分别设置。低级提醒，中级限制启动，高级停止 Manager 管理的推理进程。

分类请求默认保存分类、状态、耗时及上游提供的 Token 用量。开启分类的正文选项才会记录请求内容。调用非分类端点的请求由各自服务记录。流式 Token 统计取决于上游是否返回 usage。使用统计支持按日和分类查看。后台操作和推理进程的日志保存在 Manager/data。

## 验收

build.cmd --ci 用于编译和自动测试。LocalAIStudio.exe --self-test <项目内空目录> 可自检界面、预设备份和托盘，并生成 ui-test.log 和 hardware-test.log。LocalAIStudio.exe --measure <项目内数据目录> tray|front|monitor 30 以秒为间隔采样界面和同一实例的后台服务。采样显示工作集、私有内存和累计 CPU 时间。
