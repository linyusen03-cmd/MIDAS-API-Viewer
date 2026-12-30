# MIDAS API 请求查看器

用于 MIDAS GEN NX 的 Windows 桌面工具。将脚本或 Apifox 的请求发给本机查看器，即可在同一个窗口查看请求参数、响应正文、状态码和耗时。也可以直接手写请求，查看 MGT 文件内容和字段注释。

[下载 Windows 程序](https://github.com/linyusen03-cmd/MIDAS-API-Viewer/raw/refs/heads/main/MIDAS%20API%20%E8%AF%B7%E6%B1%82%E6%9F%A5%E7%9C%8B%E5%99%A8.exe) · [下载完整仓库 ZIP](https://github.com/linyusen03-cmd/MIDAS-API-Viewer/archive/refs/heads/main.zip) · [使用说明](MIDAS%20API%20请求查看器使用说明.md)

## AI 复核测试版

当前源码支持查看事件、模型快照、字段差异、写入核对和导出 AI 复核包。按下方构建说明运行 `artifacts\MIDAS API 请求查看器-AI复核测试版.exe`。仓库根目录的 EXE 仍为原版，两者共用端口。详见[AI 复核测试版使用说明](MIDAS%20API%20请求查看器使用说明.md#ai-复核测试版)。

点击“开始监控”，等基线完成后再操作。后台只使用 GET 和原生窗口只读信号。查看事件与已观测的数据变化分开记录。监控期间导出日志或 AI 复核包时，会核对当前分段，在整轮 GET 前后分别导出原生 MGT。程序不会主动保存模型或执行分析。报告明确列出缺项、冲突和已比对字段。

## 快速开始

1. 在 Windows 上打开 MIDAS GEN NX，并完成 API 连接配置。
2. 下载并启动 `MIDAS API 请求查看器.exe`，确认状态为“正在监听”。窗口打开期间，本机转发地址为 `http://127.0.0.1:18765/gen`。
3. 点击“手写请求”，选择 `GET`，使用 `/gen/db/UNIT` 读取当前模型单位。返回主窗口查看记录。
4. 接入现有脚本时，将目标改为本机转发地址，保留 `/gen/…` 路径，并添加 `X-MIDAS-Monitor: 1` 请求头。直接发往 MIDAS 服务器的请求不会显示在查看器里。

也可以在 PowerShell 中发起同一个只读请求。

```powershell
Invoke-RestMethod -Uri 'http://127.0.0.1:18765/gen/db/UNIT' -Headers @{ 'X-MIDAS-Monitor' = '1' }
```

## 功能

- 按请求查看用途、方法、路径、参数、响应和耗时，可单独筛选失败记录。
- 查看导入、导出文件的内容，切换原文和中文注释，按需显示完整文件路径。
- 手写 GET、POST、PUT 和 DELETE 请求，查阅节点、模型导入导出及 MGT 格式示例。
- 按需导出当前会话日志。关闭窗口后，内存中的记录清空。

## 数据和权限

查看器在当前 Windows 用户的 GEN NX 连接配置中读取服务器地址和 `MAPI-Key`，转发时再添加密钥。不要把个人密钥写入脚本示例、截图或 Git 提交。仅在可信的本机环境运行，不要将监听端口暴露到公网。

**发送请求会访问实际连接的 MIDAS 服务。** POST、PUT 和 DELETE 可能修改模型。请先确认当前模型及操作范围。导出的日志可能包含模型数据、文件内容和本机路径，分享前请检查。

## 从源码构建

项目使用 C#、Windows Forms 和 .NET Framework。需要 Windows 和支持这些程序集的 .NET Framework 4.x 编译器。使用 Windows 自带的 64 位 .NET Framework 工具链时，可在仓库根目录运行以下 PowerShell 命令。生成的 EXE 放在 `artifacts`，不会覆盖根目录的原程序。

```powershell
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) { throw '未找到 .NET Framework 编译器' }
[void][IO.Directory]::CreateDirectory((Join-Path $PWD 'artifacts'))
$sources = (Get-ChildItem -LiteralPath '.\源码' -File -Filter '*.cs').FullName
& $compiler /nologo /target:winexe /codepage:65001 /platform:anycpu /optimize+ `
    /reference:System.Net.Http.dll /reference:System.Web.Extensions.dll /reference:System.IO.Compression.dll `
    '/out:artifacts\MIDAS API 请求查看器-AI复核测试版.exe' $sources
if ($LASTEXITCODE -ne 0) { throw '编译失败' }
```

| 文件 | 用途 |
|---|---|
| `源码/MidasApiMonitor.cs` | 主窗口、监听和转发、记录展示与会话导出 |
| `源码/ManualRequestWindow.cs` | 手写请求与发送 |
| `源码/MidasLineNotes.cs` | 内容解析及中文注释 |
| `源码/MidasReferenceWindow.cs` | 格式示例和手册入口 |
| `源码/WatchPanel.cs` | 监控栏、只读 GET、记录和核对结果显示 |
| `源码/GenSnapshot.cs` | 本机窗口识别、模型绑定和采样 |
| `源码/ModelWatch.cs` | 后台调度、会话分段与写入期间的采样隔离 |
| `源码/ModelData.cs` | 表结构、数量检查与字段差异 |
| `源码/Attribution.cs` | 请求范围、实际读数与变化来源核对 |
| `源码/ModelSnapshot.cs` | 快照合并、覆盖范围和会话日志 |
| `源码/ViewHistory.cs` | 选择状态及窗口观察记录 |
| `源码/DiffPanel.cs` | 差异表格、筛选、复制和原始对象查看 |
| `源码/ReviewCapture.cs` | 导出期间的模型确认、整轮回读和两次 MGT 抽取 |
| `源码/MgtCheck.cs` | 对照原生文本和数据库中的已支持字段 |
| `源码/ReviewPackage.cs` | 按日志还原对象、核对快照及打包 |
| `源码/ReviewExport.cs` | 导出入口、进度、取消和文件结果 |

### 运行离线检查

在上述构建步骤后执行。使用内存测试数据，不连接 MIDAS。

```powershell
& $compiler /nologo /target:exe /codepage:65001 /platform:anycpu /optimize+ `
    /reference:System.Net.Http.dll /reference:System.Web.Extensions.dll /reference:System.IO.Compression.dll `
    /main:WatchChecks '/out:artifacts\WatchChecks.exe' $sources '测试\WatchChecks.cs'
if ($LASTEXITCODE -ne 0) { throw '检查程序编译失败' }
& '.\artifacts\WatchChecks.exe'
if ($LASTEXITCODE -ne 0) { throw '离线检查未通过' }
& $compiler /nologo /target:exe /codepage:65001 /platform:anycpu /optimize+ `
    /reference:System.Net.Http.dll /reference:System.Web.Extensions.dll /reference:System.IO.Compression.dll `
    /main:ReviewChecks '/out:artifacts\ReviewChecks.exe' $sources '测试\ReviewChecks.cs'
if ($LASTEXITCODE -ne 0) { throw '复核测试编译失败' }
& '.\artifacts\ReviewChecks.exe'
if ($LASTEXITCODE -ne 0) { throw '复核测试未通过' }
```

### 原版程序校验

随仓库提供的 EXE 大小为 66,048 字节。可用 `Get-FileHash -LiteralPath '.\MIDAS API 请求查看器.exe' -Algorithm SHA256` 核对下载的文件。重新构建时，编译时间和模块标识可能不同。

```text
E449CBDFF2446828A4B6DAE29D5EFC6942DC90E85B4F5D9D5678E306555787A9
```
