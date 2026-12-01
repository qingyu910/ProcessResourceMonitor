# 资源监视器（Process Resource Monitor）

Windows 桌面端系统与进程资源监视工具（WPF / .NET 10）。上半区为系统总览，下半区按进程呈现实时占用与历史趋势，类似系统自带任务管理器 / 资源监视器的整合视图。

![界面截图](docs/screenshot.png)

## 功能

### 系统总览（上半区）

- **CPU**：总利用率趋势、每逻辑核迷你曲线网格（按利用率冷→暖着色）、当前/基准频率、内核时间
- **内存**：使用率趋势、使用中 / 已修改 / 备用 / 可用四段组成条与图例、提交量
- **GPU**：多适配器支持——每张显卡一条利用率曲线，逐卡显示利用率、显存占用条、引擎明细（3D / 解码 / 复制）
- **网络**：下载 / 上传双线速率趋势，自动选择物理网卡（排除 Hyper-V 等虚拟适配器）
- **磁盘**：活动时间趋势、读写速率、系统盘占用
- 时间窗 60 秒 / 5 分钟 / 15 分钟；鼠标悬停查看具体时刻数值

### 进程监视（下半区）

- 每秒采样：CPU 使用率、私有工作集、提交内存、线程数、句柄数
- 名称 / PID 搜索，按 CPU / 内存 / 名称排序
- 选中进程详情：指标卡（含峰值/均值/窗口范围）+ CPU 与内存双趋势图，支持滚轮缩放、拖拽平移、双击回到实时
- 进程图标使用可执行文件自身的图标（按路径缓存，取不到时回退首字母占位）
- 暂停采样、结束进程（二次确认）
- 历史按天写入 DuckDB，默认保留 7 天，可回溯浏览

### 界面与交互

- 上下分区可用中缝拖拽调整高度；两区可分别折叠，折叠后标题条保留关键速览
- 分栏高度、折叠状态、主题记忆到 `settings.json`
- 浅色 / 深色主题，可跟随系统
- 托盘常驻，最小化自动收进通知区域，单击恢复

## 运行

环境要求：Windows 10 1809+ 或 Windows 11（x64），[.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0)（发布为非自包含）。

```bat
:: 调试构建
build.bat

:: 发布到 publish\（Release, win-x64）
publish.bat
```

直接运行：`src\ProcessResourceMonitor\bin\Debug\net10.0-windows\ProcessResourceMonitor.exe` 或 `publish\ProcessResourceMonitor.exe`。

## 数据来源

| 指标 | 来源 |
|---|---|
| CPU 总量 / 每核 / 内核时间 | PDH `\Processor(*)\% Processor Time`、`% Privileged Time` |
| CPU 当前频率 | PDH `\Processor Information(_Total)\% Processor Performance` × 基准频率 |
| 内存组成 | GlobalMemoryStatusEx + PDH 备用缓存 / 已修改页列表 |
| GPU 适配器、利用率、显存 | DXGI 枚举 + PDH `\GPU Engine(*)\Utilization Percentage`、`\GPU Adapter Memory(*)` |
| 网络吞吐 | NetworkInterface 计数器差分（按接口） |
| 磁盘活动 / 读写 | PDH `\PhysicalDisk(_Total)\% Idle Time`、`Disk Read/Write Bytes/sec` |
| 进程指标 | System.Diagnostics.Process + GetProcessMemoryInfo |
| 进程图标 | Shell `SHGetFileInfo`，按 exe 路径缓存 |

说明：PDH 计数器通过 `PdhAddEnglishCounterW` 使用英文名添加，不受系统语言影响；计数器不可用时对应区块降级显示 `—`，不影响其它功能。受权限保护的系统进程可能拿不到可执行文件路径与图标，此时回退为首字母占位。

## 数据存储

均位于程序目录（可通过 `settings.json` 的 `DataDirectory` 重定向）：

- `data/history/yyyy-MM-dd.duckdb`：按天一个 DuckDB 文件，实例表 + 每秒样本表；查询时跨天合并并在内存中降采样
- `settings.json`：主题、历史保留天数、数据目录、分栏高度与折叠状态

## 项目结构

```
src/
  ProcessResourceMonitor.Core/     # 无 UI 依赖：数据模型、DuckDB 存储、系统采样（PDH/DXGI）
  ProcessResourceMonitor/          # WPF 应用：总览面板、进程监视、自绘图表控件
design/                            # HTML 界面设计稿
docs/                              # 截图
```

## 已知限制

- 部分系统进程（如 `System`、受保护服务）无法读取路径与图标，显示首字母占位
- GPU 温度未提供（Windows 无通用 API，需厂商 SDK）
- 仅支持 Windows
