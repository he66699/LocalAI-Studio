param(
    [ValidateSet("all", "base", "abliterated")]
    [string]$Model = "all",
    [string]$BasaltRoot = (Join-Path (Split-Path $PSScriptRoot -Parent) "Basalt")
)

$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"

$models = @{
    base = [pscustomobject]@{
        File = "Qwen4-35B-A3B-NVFP4.basalt"
        Url = "https://modelscope.cn/models/jesdga/Qwen4-35B-A3B-Basalt/resolve/17e9247bba42f7892b8599ffb4a4f56b1df52c98/Qwen4-35B-A3B-NVFP4.basalt"
        Size = [int64]34384266513
        Sha256 = "82d6bdee6ec49ecf56ba38c55265d698d0954070ca8089c368820c14bfdd9371"
    }
    abliterated = [pscustomobject]@{
        File = "Qwen4-35B-A3B-abliterated-NVFP4.basalt"
        Url = "https://huggingface.co/SC117/Qwen4-35B-A3B-abliterated-Basalt/resolve/d33cda54b7b7b28ca6d2b6dc9778a5fc63d67e90/Qwen4-35B-A3B-abliterated-NVFP4.basalt"
        Size = [int64]34384266513
        Sha256 = "75c5399dafda59944137ffc470882b0e9fb006957697ee32deadefb84ed36edf"
    }
}

function Assert-Model($item) {
    if ((Get-Item -LiteralPath $item.Target).Length -ne $item.Size) {
        throw "$($item.File): size mismatch"
    }
    Write-Host "Verifying SHA-256 for $($item.File)"
    $actual = (Get-FileHash -LiteralPath $item.Target -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($actual -ne $item.Sha256) {
        throw "$($item.File): SHA-256 mismatch ($actual)"
    }
    Write-Host "$($item.File): verified"
}

$curl = Get-Command curl.exe -ErrorAction SilentlyContinue
if (-not $curl) {
    throw "curl.exe is required. Windows 10 and 11 normally include it."
}

$modelDirectory = Join-Path $BasaltRoot "models"
New-Item -ItemType Directory -Force $modelDirectory | Out-Null

$selected = if ($Model -eq "all") { @("base", "abliterated") } else { @($Model) }
foreach ($name in $selected) {
    $definition = $models[$name]
    $target = Join-Path $modelDirectory $definition.File
    $partial = "$target.part"
    $item = [pscustomobject]@{
        File = $definition.File
        Target = $target
        Size = $definition.Size
        Sha256 = $definition.Sha256
    }

    if (Test-Path -LiteralPath $target) {
        Assert-Model $item
        continue
    }

    Write-Host "Downloading $($definition.File) to $target"
    & curl.exe --fail --location --retry 20 --retry-delay 3 `
        --retry-all-errors --continue-at - --output $partial $definition.Url
    if ($LASTEXITCODE -ne 0) {
        throw "$($definition.File): curl exited with code $LASTEXITCODE"
    }

    Assert-Model ([pscustomobject]@{
        File = $definition.File
        Target = $partial
        Size = $definition.Size
        Sha256 = $definition.Sha256
    })
    Move-Item -LiteralPath $partial -Destination $target
    Write-Host "Downloaded $target"
}
