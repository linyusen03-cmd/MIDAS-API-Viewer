# MIDAS API 请求查看器 V2.1.1

用于查看转发到本机的 GEN NX API 请求，追踪模型变化和本机界面事件，核对分析与设计证据，生成可供其他 AI 复核的资料。V2.1.1 在首页标出可识别的手动编辑提交，优先回读有关表，按实际差异更新摘要。默认打开“关键”视图，滚动截面时经过的规格等细节可在“查看”或最右侧的“全部”中找到。列表筛选不改变采集和导出范围。

[只读接口](./只读接口.md) · [V2.1.1 验收](./验收/V2.1.1_首页编辑提示.md) · [V2.1.0 验收](./验收/V2.1.0_验证记录.md) · [使用说明](./MIDAS%20API%20请求查看器使用说明.md) · [V2.0.1 验收](./验收/V2.0.1_实机验证.md) · [V2.0 验证与已知限制](./验收/V2.0_验证与已知限制.md) · [独立盲测](./验收/V2.0_独立盲测.md)

## 运行

在 Windows 上使用 `artifacts\V2.1.1\MIDAS API 请求查看器 V2.1.1.exe`，默认仅监听本机 18765 端口。请先导出旧版未保存的会话并退出旧版。点击“开始监控”，核对通道、模型名和覆盖范围。客户端仍走 `http://127.0.0.1:18765/gen` 并携带 `X-MIDAS-Monitor: 1`。

仅在可信的本机运行。密钥由当前用户的 GEN NX 连接配置读取。不要把真实密钥、模型、报告、日志或转储文件提交到仓库。用户主动发送的 API 请求可能修改工程。分享复核包前检查模型、原始响应与附件。

## 构建及验证

要求 64 位 Windows、本机 .NET Framework 4.x 编译器、WinForms 和 Windows 自带的 UI Automation 程序集。在仓库根目录执行。

```powershell
.\build.ps1
# 编译并运行全部功能检查
.\build.ps1 -Test
# 加入 10 万单元合成数据测试
.\build.ps1 -Stress
```

`-Test` 包含内存测试、临时输出文件、仅限回环的 29188 / 29189 端口模拟转发及 29212 端口读取测试及独立进程的不可见窗口事件。测试不连接真实 MIDAS。若测试端口已被占用应先检查占用程序。每个测试入口单独编译，模拟服务的测试设置不会进入产品。构建产物写入 `artifacts`，构建前请退出相同路径的程序。不同构建的 EXE 哈希可能不同。

## 源码索引

| 文件 | 职责 |
|---|---|
| MidasApiMonitor、ManualRequestWindow | 主界面与 API 转发、日志及手写请求 |
| MidasLineNotes、MidasReferenceWindow | JSON / MGT 注释、格式与帮助 |
| ModelWatch、GenSnapshot、ViewHistory | 只读回读调度、身份确认与选择集降级 |
| ModelData、ModelSnapshot、Attribution | 数据表、荷载子项匹配、变化及写入归属 |
| ModelEditTracker | 手动编辑提示及回读后首页更新 |
| SignalBus、EventReducer | 有界队列、时间戳、消息增量、通知配对 |
| GenMode | 读取快速访问工具栏，识别前处理、后处理模式变化 |
| NativeSession、NativeBinding | 进程级订阅与模型分段、结果时效 |
| PanelReader、GenControls（同文件） | 控件编号、面板上下文、选择框和消息区 |
| ReadApi、read_viewer.py | 当前用户本机读取、会话游标、单表缓存与命令行客户端 |
| SegmentEvidence | 按已核实的路径追溯历史段，按当前段复演 |
| CoveragePlan、CoverageDialog | 轮询计划、全库巡检、覆盖范围 |
| MgtSnapshot、PressureCheck、SpectrumCheck、SupplementReport | 非注释段、设计选项和荷载核对 |
| ResultFiles | 同名结果文件过滤、写入稳定性和哈希 |
| WatchPanel、MonitorHealth、DiffPanel | 监控栏、延迟、筛选、差异和原始值 |
| ReviewCapture、ReviewExport | 最终核对、导出、取消 |
| MgtCheck、ReviewPackage、ReviewV2 | 原生文本对照、日志复演、分段复核包及附件 |

## 运行原则

监控使用 GET 以及 doc/EXPORTMXT 临时文本导出，不执行模型写入、保存、分析或设计验算。WinEvent 使用进程范围外部回调。界面状态、原生事件、文件变化和数据库回读相互补充。监控不截屏、不记录全局键盘和鼠标、不向 GEN NX 注入代码。

Windows 事件通知定义见 [Microsoft WinEvent 事件常量](https://learn.microsoft.com/en-us/windows/win32/winauto/event-constants) 和 [WinEventProc](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nc-winuser-wineventproc)。MIDAS 接口用途见 [官方 API 索引](https://support.midasuser.com/hc/en-us/articles/33016922742937-MIDAS-API-Online-Manual)。菜单文字和控件编号依赖本地版本。
