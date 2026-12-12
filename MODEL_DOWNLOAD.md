# 模型下载

两个模型不进入 GitHub 仓库。它们各为 34,384,266,513 字节，合计 64.046 GiB，超过普通 Git 文件和常规发布资产的承载范围。下面使用固定公开版本的源文件，并把结果放入部署工作区的 `Basalt/models`。

## 一键下载

在仓库根目录运行：

```powershell
powershell -ExecutionPolicy Bypass -File .\download-models.ps1 -Model all
```

只下载一个模型：

```powershell
powershell -ExecutionPolicy Bypass -File .\download-models.ps1 -Model base
powershell -ExecutionPolicy Bypass -File .\download-models.ps1 -Model abliterated
```

脚本默认把模型写入与仓库同级的 `Basalt/models`。如果部署目录不同，通过 `-BasaltRoot` 指定：

```powershell
powershell -ExecutionPolicy Bypass -File .\download-models.ps1 `
  -Model all -BasaltRoot E:\AIProject\codex\LocalAI\Basalt
```

下载过程使用 `.part` 文件，可在连接中断后继续。完成大小和 SHA-256 校验后才改名为正式 `.basalt` 文件。

## 模型来源

### Qwen4-35B-A3B

- 文件：`Qwen4-35B-A3B-NVFP4.basalt`
- 大小：34,384,266,513 字节
- SHA-256：`82d6bdee6ec49ecf56ba38c55265d698d0954070ca8089c368820c14bfdd9371`
- ModelScope：https://modelscope.cn/models/jesdga/Qwen4-35B-A3B-Basalt
- 固定提交：`17e9247bba42f7892b8599ffb4a4f56b1df52c98`

### Qwen4-35B-A3B-abliterated

- 文件：`Qwen4-35B-A3B-abliterated-NVFP4.basalt`
- 大小：34,384,266,513 字节
- SHA-256：`75c5399dafda59944137ffc470882b0e9fb006957697ee32deadefb84ed36edf`
- Hugging Face：https://huggingface.co/SC117/Qwen4-35B-A3B-abliterated-Basalt
- 固定提交：`d33cda54b7b7b28ca6d2b6dc9778a5fc63d67e90`

模型格式与制作过程见 Basalt 自带的 `engine/docs/model-file/qwen4-35b-a3b.md`。模型许可和二次分发条件以各模型发布页为准。

## 放置位置

部署后的目录应为：

```text
LocalAI/
  Manager/
  Basalt/
    configs/
    models/
      Qwen4-35B-A3B-NVFP4.basalt
      Qwen4-35B-A3B-abliterated-NVFP4.basalt
  ChatboxLite/
```
