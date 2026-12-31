# FH6 工具箱（Forza Toolkit）

[![Version](https://img.shields.io/badge/Version-V1.1.0-e11d48?style=flat)](https://github.com/Suyunbai98/Forza-Toolkit/releases)
[![Platform](https://img.shields.io/badge/Platform-Windows%2010%2F11%20x64-0078d6?style=flat&logo=windows)](https://github.com/Suyunbai98/Forza-Toolkit)
[![.NET](https://img.shields.io/badge/.NET-10.0-512bd4?style=flat&logo=dotnet)](https://dotnet.microsoft.com/download/dotnet/10.0)
[![Stack](https://img.shields.io/badge/Stack-WPF%20%7C%20SkiaSharp%20%7C%20Three.js-0ea5e9?style=flat)](docs/ARCHITECTURE.md)
[![Tests](https://img.shields.io/badge/Tests-456%20Passed-22c55e?style=flat)](scripts/verify-windows.ps1)
[![License](https://img.shields.io/badge/License-MIT-f59e0b?style=flat)](LICENSE)
[![GitHub](https://img.shields.io/github/v/tag/Suyunbai98/Forza-Toolkit?style=flat&logo=github&label=GitHub&color=24292f)](https://github.com/Suyunbai98/Forza-Toolkit)
[![GitHub Stars](https://img.shields.io/github/stars/Suyunbai98/Forza-Toolkit?style=flat&logo=github&color=eab308)](https://github.com/Suyunbai98/Forza-Toolkit/stargazers)
[![Gitee](https://img.shields.io/badge/Gitee-Forza--Toolkit-c71d23?style=flat&logo=gitee)](https://gitee.com/suyunbai/Forza-Toolkit)

**FH6 工具箱**是一款面向 *Forza Horizon 6*（部分协议与存档模型兼顾 FH5 边界隔离）的本地存档管理、涂装/调校浏览、**3D 涂装预览展厅**、事务级备份恢复、**双源在线热更新**与实时遥测 HUD / OBS 推流桌面工具。

项目采用**「无 UI 核心库 + 3D 渲染烘焙引擎 + WPF 桌面端 + CLI 命令行」**分层架构，坚持**只读优先、非侵入安全**（不注入游戏进程、不读写游戏内存）与**纯便携化存储**（配置、缓存、车表、更新暂存、备份与诊断日志全部保存在软件自身目录内，不污染系统盘用户目录）。

---

## 目录

- [V1.1.0 核心更新](#v110-核心更新)
- [核心特性](#核心特性)
- [HUD 预设与副窗预览](#hud-预设与副窗预览)
- [快速开始（发行包用户）](#快速开始发行包用户)
- [功能使用指南](#功能使用指南)
- [命令行工具（CLI）](#命令行工具cli)
- [工程架构与目录结构](#工程架构与目录结构)
- [从源码构建、测试与发布](#从源码构建测试与发布)
- [文档索引](#文档索引)
- [常见问题与故障排查](#常见问题与故障排查)
- [已知限制与安全声明](#已知限制与安全声明)
- [许可证](#许可证)

---

## V1.1.0 核心更新

- **全新 3D 涂装预览展厅**：内置独立 `FH6Manager.Render` 引擎与 WebView2 + Three.js 离线展厅，只读解析本机 FH6 游戏车模、原厂/宽体套件与贴纸矢量库，支持 PBR/PMREM 棚拍光照、轮毂/制动盘/卡钳物理对齐、双平面贴纸实时烘焙（`1024 / 2048 / 4096`）、同车型热切换、两阶段渐进加载、0 FPS 空闲按需渲染与 670×376 PNG 一键封面抓拍。
- **双源在线检查与纯便携热更新**：支持 GitHub Releases 主源 + Gitee 保底检查更新（带 ETag 增量缓存），强制校验 `SHA256SUMS.txt` 与 ZIP 安全边界，通过单文件启动器 `启动 FH6 工具箱.exe` 实现原地原子替换与失败自动回滚（绝不写 C 盘、不弹 UAC）。
- **并发安全与性能深度加固**：全面修复设置并发写入、OBS 断连与看门狗竞态、重解析点备份边界、涂装归档条目上限、`AeroCurveRenderer` 原生句柄释放、`ThumbnailLoader` 降采样直出与空闲零唤醒等高优先级工程隐患。
- **交互细节与发行包精简**：新增涂装卡片双击快捷行为设置（「查看大图」/「3D 预览」）、详情栏容器名点击直达文件夹链接；自 V1.1.0 起发行包统一命名为 `Forza-Toolkit-v1.1.0-win-x64.zip` 且**包内不再附带开发日志**（仅附带面向用户的使用说明）。

---

## 核心特性

### 1. 涂装库与 3D 涂装预览展厅（Livery Library & 3D Viewer）
- **多账号自动发现与权威车号解析**：自动扫描本机固定磁盘上的 Xbox GameSave（PGS）存档容器，基于 `C_livery` 内 `vlrc` 头部权威车号匹配车型（目录名与文件内车号不一致时自动高亮提示），并从 `yrvl` 统计表解析涂装层数。
- **独立 3D 涂装预览展厅**：
  - 自动探测 Steam / Xbox *Forza Horizon 6* 游戏安装目录（支持设置页手动指定），纯只读解析本地车模 ZIP、`ModelBin` 网格材质、轮距规格表（`car_wheel_specs.json`）与贴纸矢量库。
  - **高还原 PBR 与机械装配**：支持暗底高反差棚拍 PMREM 光照、轮毂物理材质与径向 AO、制动盘程序化拉丝纹理、卡钳清漆与轮胎光泽；轮毂、刹车盘与卡钳按真实车轮坐标与轮辐内缩约束物理对齐，兼容低趴超跑与高底盘越野车，支持原厂车身与宽体套件实时切换。
  - **极速渲染与零泄漏体验**：支持同车型贴纸热切换（保留当前相机视角）、两阶段渐进式加载（秒出底漆车模再叠涂装）、静态网格按材质合并、单飞锁 GLB 磁盘缓存、`1024 极速 / 2048 默认 / 4096 高清` 分辨率、多角度视角预设与车型视角记忆、670×376 PNG 一键抓拍封面，以及 0 FPS 空闲按需渲染与关窗显存延迟回收。
- **千级卡片虚拟化与零 WIC 缩略图管线**：采用固定槽位虚拟化居中网格 `VirtualizingCenteredWrapPanel` 与视口优先按需解码器 `ThumbnailViewportLoader`（空闲零唤醒）；原生支持 WebP、PNG 与 Forza `burG`（BC1–BC7）压缩纹理，经 `SKCodec` 降采样直出与单线程低优先级异步缓存落盘 `ThumbnailCacheWriter`，冷热启动流畅不锁文件。
- **游戏内网格映射与一键方向键定位**：按游戏「我的设计」排序规则计算精确行列位置（支持 2 行原版 / 3 行 Mod 与官赠涂装偏移），通过 `SendInput` 硬件扫描码发送含首尾环绕的最短按键序列，内置发键前异步重扫、UIPI 提权检测、Fail-Closed 鼠标安全停靠及焦点/鼠标偏移中止等 6 道护栏。
- **已喷涂状态三态识别与快捷交互**：只读共享锁解析游戏 `CacheThumbnails/.manifest`（支持多账号 XUID 分桶隔离与正向双 GUID 锚点提取），卡片与详情实时标记「已喷涂 / 未喷涂 / 待检测」；支持**双击涂装卡片**快速查看大图或启动 3D 预览，详情栏底部容器名支持一键点击打开文件夹。
- **嵌套归档导入与批量导出**：支持 `.zip` / `.7z` / `.rar` / `.tar` 及最多 3 层嵌套压缩包递归解包（256 MB 体积与 5000 条目安全配额），提供覆盖提示与同批重复项勾选预览，写盘前复核游戏运行状态并采用原子目录替换。

### 2. 调校库（Tuning Library）
- 只读扫描 `Tuning_*` 容器并解析 `Data` 头信息、车型、作者与下载时间，底部容器名支持一键点击打开所在文件夹。
- 与涂装库共享规范化多词品牌分组筛选、关键词一键清空搜索、多维排序与虚拟化卡片缩放体验。

### 3. 事务级存档备份与恢复（Backup & Restore）
- **单槽位流式归档**：每个存档账号独立维护单槽位备份包（默认位于软件根目录 `备份/<profileKey>.zip`），单遍流式分级压缩并生成逐文件 SHA-256 校验清单（`fh6.backup/2`）；创建与恢复均内置游戏运行态强校验与 4 MB 平台元数据上限保护。
- **严格校验与自动回滚**：恢复前强制核对清单结构、路径边界、`ContainersRoot` 自身及子路径重解析点、账号与存档格式版本，并在入口、快照前、写盘前三次实时检测游戏进程；采用「恢复前快照 → 暂存区全量哈希校验 → 事务替换 → 逐字节复核 → 失败自动回滚」流程，若存在历史未清理的回滚救援目录会在备份页主动提示。

### 4. 实时遥测 HUD 悬浮窗 & OBS 无损浏览器源
- **低开销透明悬浮窗**：后台监听 Forza Data Out 324 字节 UDP 数据包（默认 `127.0.0.1:5300`），`HudSurface` 直绘 `WriteableBitmap.BackBuffer` + 静态图层离屏烘焙 + 帧值量化跳帧；窗口透明置顶、点击穿透、支持多显示器虚拟桌面边界保护与 60Hz 归一化 EMA 平滑。
- **4 套主仪表盘预设 + 3 个车辆信息副窗**：独立保存每套预设与副窗的位置、缩放、窗口透明度及底板透明度；支持无游戏数据时的**预览模式**实时摆位。
- **OBS 浏览器源无损推流**：仅绑定本机回环 `127.0.0.1`（默认端口 `18560`，无需管理员权限），内置 `/hud`、`/gforce`、`/tire`、`/suspension` 四路透明频道，支持 `1× / 2× (默认超清) / 3× (4K)` 高倍矢量渲染与极速无损 PNG 编码，关闭桌面悬浮窗后仍可按 OBS 帧率独立离屏推流。

### 5. 双源在线更新、桌面体验与可观测性
- **纯便携无锁热更新**：启动延迟自动检查与设置页一键手动检查（GitHub Releases 主源 + Gitee 保底），下载流强制核验 `SHA256SUMS.txt`、ZIP 魔数与 Zip-Slip/符号链接边界，点击「重启并更新」由根目录单文件启动器原子替换并自动重启（无写权限时直接提示不回退 C 盘、不弹 UAC）。
- **精修深/浅双主题**：支持 Windows 11 DWM 原生圆角与暗色框架（带 OS Build 版本守卫）、平滑折叠侧边栏、内嵌 `Noto Sans CJK SC` UI 子集字体与 `Rajdhani` / `Saira Stencil One` / `Barlow Condensed` 仪表字体（跨环境零缺字），支持从 `www.forzacardb.top` 一键更新车型表。
- **软渲染兼容与诊断日志**：提供 WPF 软渲染兼容模式（设置页开关、`--software` 参数或环境变量 `FH6_SOFTWARE_RENDER=1`）规避特定显卡驱动 / Win11 MPO / G-SYNC 引发的桌面或鼠标卡顿；内置 `logs/crash.log`、`logs/startup.log`（含 30 秒 UI 卡顿看门狗，不含个人路径/账号隐私）与 `logs/update.log`。

---

## HUD 预设与副窗预览

### 主仪表盘预设

| 预设 | 设计尺寸 | 核心要素 | 预览 |
|---|---|---|---|
| **竞速经典**<br/>`racing-classic` | `450 × 140` | 车速、挡位、分段彩色转速条、油门/刹车踏板条 | ![竞速经典](docs/hud/preset-01.png) |
| **详实信息**<br/>`detailed-info` | `580 × 210` | 科幻单轨转速条、实时功率（kW/PS/HP）、扭矩、增压、踏板开度 | ![详实信息](docs/hud/preset-02.png) |
| **现代F1**<br/>`f1-classic` | `520 × 520` | 依据现代F1遥测仿制、油门/刹车双弧轨、挡位、转速与规则推断 DRS 指示灯 | ![现代F1](docs/hud/preset-03.png) |
| **流光弧影**<br/>`aero-curve` | `620 × 124` | 失速狂飙！NTE保时捷918仪表盘复刻 | ![流光弧影](docs/hud/preset-04.png) |

### 车辆信息副 HUD（可按需勾选跟随主 HUD）

| 副窗模块 | 设计尺寸 | 显示内容 | 预览 |
|---|---|---|---|
| **G 值表** | `220 × 290` | 横向/纵向实时 G 值、比赛峰值 MAX G（`F10` 复位）、可调时长动态淡出轨迹与配色 | ![G 值表](docs/hud/gforce.png) |
| **四轮信息** | `220 × 230` | 四轮胎温（`°C` / `°F`）与纵向滑移率百分比（30Hz 独立降频） | ![四轮信息](docs/hud/tire-info.png) |
| **悬挂信息** | `190 × 160` | 四轮归一化悬挂压缩行程百分比（30Hz 独立降频） | ![悬挂信息](docs/hud/suspension.png) |

---

## 快速开始（发行包用户）

1. 将发行压缩包 `Forza-Toolkit-v1.1.0-win-x64.zip` 完整解压到任意常规可写目录（支持中文路径；建议避开 OneDrive 与 `Program Files` 等受限目录）。
2. 双击根目录的 **`启动 FH6 工具箱.exe`** 即可运行（已自带 .NET 10 运行时，无需额外安装环境）。
3. 首次启动会在软件目录内自动初始化设置与缩略图缓存；后续版本可直接在「设置 → 软件信息」中一键检查并原地更新。

### 发行包目录结构

```text
Forza-Toolkit-v1.1.0/
├── 启动 FH6 工具箱.exe      # 根目录唯一启动入口（轻量启动器 + 原地热更新执行器）
├── 程序/                    # 主程序与自包含运行时（运行后生成 settings.json、cache/thumbs/、cache/render/、cache/webview2/）
├── 数据/                    # 车型表（car_ids.json、cars-gitee.json）、轮距规格表（car_wheel_specs.json）、DRS 车辆表
├── 备份/                    # 运行后按需生成的存档单槽位备份包（<profileKey>.zip）
├── logs/                    # 按需生成的启动诊断（startup.log）、崩溃日志（crash.log）与更新日志（update.log）
└── 文档/                    # 面向用户的使用说明（使用说明.md）
```

---

## 功能使用指南

### 1. 3D 涂装预览展厅
1. 确保本机已安装 *Forza Horizon 6*（工具箱会自动探测 Steam / Xbox 安装目录，也可在「设置 → 游戏目录 (3D)」手动指定）。
2. 在「涂装库」选中目标涂装，点击详情栏 **「3D 预览」**（或在设置页将「双击涂装卡片」设为「3D 预览」后直接双击卡片）。
3. 在展厅窗口中可左键旋转、右键平移、滚轮缩放，顶部工具栏支持切换视角预设（展厅 3/4 / 前 / 后 / 左 / 右 / 顶）、原厂/宽体套件、贴纸分辨率（`1024 / 2048 / 4096`）以及 **「抓拍封面」** 另存为 `670 × 376` PNG。

### 2. 游戏内涂装一键定位
1. 在 *Forza Horizon 6* 游戏内打开 **「我的设计」**，并将光标停在左上角 **`1行1列`**。
2. 在工具箱「涂装库」选中目标涂装，确认详情栏显示的行列位置（若装有 3 行网格 Mod 或账号内有官方赠送服务器端涂装，可先在「设置 → 游戏内定位」校准行数与官赠偏移）。
3. 点击 **「定位到游戏」**：工具箱会自动激活游戏窗口并按最短方向键序列导航到位。发送期间再次点击按钮、切换窗口或移动鼠标超过 `12 px` 均会立即安全中止。

### 3. 开启游戏实时遥测 HUD
1. 进入游戏 **「设置 → HUD 与游戏内容 → 遥测（Data Out）」**：
   - **Data Out**：开启
   - **目标 IP 地址**：`127.0.0.1`
   - **目标端口**：`5300`（可自定义，需与工具箱设置页保持一致）
2. 在工具箱「遥测」页选择预设并勾选需要的副 HUD，点击 **「启动仪表盘」**（无游戏数据时可点击 **「预览模式」** 直接拉起真实悬浮窗调整布局）。
3. 默认全局热键（均可在设置页自定义）：
   - `F8`：同步显示 / 隐藏主 HUD 与所有已开启副 HUD
   - `F9`：进入位置编辑模式（默认长按 350 ms 拖动摆位，可在设置页改为点击切换）
   - `F10`：复位 G 值表峰值 `MAX G`

### 4. 接入 OBS 浏览器源（直播 / 录屏透明叠加）
1. 在工具箱「遥测 → OBS 浏览器源」勾选 **「开启 OBS 浏览器源」**（默认端口 `18560`，选择帧率 `30/60 FPS` 与清晰度 `1×/2×/3×`）。
2. 在 OBS Studio 中新建 **「浏览器（Browser Source）」**，按需粘贴对应频道链接，并将宽高设为界面提示的推荐像素值：
   - 主 HUD：`http://127.0.0.1:18560/hud`
   - G 值表：`http://127.0.0.1:18560/gforce`
   - 四轮信息：`http://127.0.0.1:18560/tire`
   - 悬挂信息：`http://127.0.0.1:18560/suspension`
3. 接入后即使关闭桌面悬浮窗，工具箱仍会在后台为已连接的 OBS 源离屏渲染无损透明 PNG。

### 5. 桌面端常用启动参数

参数可直接传给 `启动 FH6 工具箱.exe` 或 `程序\FH6Manager.exe`：

| 参数 | 说明 |
|---|---|
| `--software` | 强制启用 WPF 纯软件渲染（等效于设置环境变量 `FH6_SOFTWARE_RENDER=1`），规避显卡驱动 / MPO / G-SYNC 冲突 |
| `--native-chrome` | 诊断回退：使用系统原生标准窗口边框替代自定义 `WindowChrome` |
| `--root <目录>` | 手动指定 `ContainersRoot` 存档容器根目录 |
| `--page <livery\|tuning\|backup\|telemetry\|settings>` | 启动后直接跳转到指定功能页 |
| `--theme <Dark\|Light>` | 临时覆盖启动主题（不改写 `settings.json`） |
| `--hud` / `--preview` / `--preset <1..4>` | 启动时直接开启仪表盘 / 预览模式 / 切换指定预设 |

---

## 命令行工具（CLI）

仓库内置跨模块共享核心的控制台工具 `FH6Manager.Cli`，适用于批量核验、自动化脚本、在线版本检查与离线资产/格式分析：

```powershell
dotnet run --project src/FH6Manager.Cli -- <command> [options]
```

| 子命令 | 用途说明 |
|---|---|
| `locate` | 自动探测本机 FH6 存档位置、版本号、配额与云同步状态 |
| `scan [--json] [--no-hash] [--out <file>] [--root <dir>]` | 扫描全部容器头信息、体积与可选 SHA-256 |
| `dump <容器名或前缀>` | 查看单个容器的 `header` 解析字段、载荷结构与十六进制摘要 |
| `roundtrip [--type Livery\|Tuning\|All]` | 执行「解压 → 重压缩 → 字节比对」，无损验证编解码器 |
| `liveries [--json] [--out <file>] [--root <dir>]` | 列出玩家涂装清单（自动排除 `BaseLivery` / `SoulBoundLivery`） |
| `export <目标目录> [--only <容器名>] [--root <dir>]` | 批量或单件导出标准涂装 ZIP 包 |
| `import <压缩包…> [--dry-run]` | 导入或预演校验涂装归档（支持 `zip / 7z / rar / tar` 及嵌套包） |
| `thumb <输入文件> <输出.png>` | 将 `burG/BCXT` 压缩纹理缩略图解码转换为 PNG |
| `cars [--update]` | 查看本地车型表覆盖率，或从 `forzacardb.top` 拉取更新写回 `数据/` |
| `telemetry [--game fh5\|fh6] [--port 5300] [--seconds 6]` | 监听 UDP 遥测流并打印实时解析指标 |
| `profiles` | 列出本机识别到的全部存档账号配置与备份状态 |
| `backup [verify\|restore\|export] [--profile <key>] [--yes]` | 创建、校验、恢复或导出单槽位存档备份 |
| `check-update [--force]` | 双源在线检查新版本（GitHub 主源 + Gitee 保底） |
| `render <locate-game\|inspect-car\|export-model\|dump-livery\|bake>` | 3D 车模与涂装烘焙命令行探针与诊断工具 |

---

## 工程架构与目录结构

![系统分层架构](docs/arch/system-layers.png)

### 解决方案组成（`FH6Manager.slnx`）

| 项目 | 目标框架 | 核心依赖 | 职责 |
|---|---|---|---|
| `src/FH6Manager.Core` | `net10.0` | `BCnEncoder.Net 2.3.0`<br/>`SharpCompress 0.50.9` | 纯净领域核心（零 UI 依赖）：存档定位、容器/涂装/调校编解码、网格布局、`.manifest` 解析、事务备份、车型/轮距表、UDP 遥测、DRS 规则与双源在线更新协议 |
| `src/FH6Manager.Render` | `net10.0` | `SkiaSharp 3.119.0` | 独立 3D 渲染与贴纸烘焙引擎：游戏目录发现、车模 ZIP / `ModelBin` 解析、轮毂与制动卡钳物理对齐、宽体装配、GLB 合并导出与双平面贴纸烘焙 |
| `src/FH6Manager.App` | `net10.0-windows` | `SkiaSharp 3.119.0`<br/>`Microsoft.Web.WebView2 1.0.3240.44` | WPF 桌面端：虚拟化列表、零 WIC 缩略图管线、WebView2 + Three.js 3D 展厅、一键定位、Skia HUD 渲染器、OBS 推流、主题、热更新协调与崩溃/启动诊断 |
| `src/FH6Manager.Cli` | `net10.0` | `SkiaSharp 3.119.0` | 命令行运维、批量导入导出、格式转储、版本检查与 3D 资产探针 |
| `src/FH6Launcher` | `net10.0-windows` | 无第三方依赖 | 发行包根目录单文件裁剪启动器（转发参数拉起 `程序/FH6Manager.exe` 并承担 `--apply-update` 原地原子热更新） |
| `tests/FH6Manager.Core.Tests` | `net10.0` | `xUnit 2.9.2` | 核心库格式、安全边界、归档限流、备份事务回滚、在线更新协议、遥测与清单解析单元测试（**246 项**） |
| `tests/FH6Manager.Render.Tests` | `net10.0` | `xUnit 2.9.2` | 3D 车模解析、材质分类、轮毂/卡钳对齐、GLB 导出缓存与双平面贴纸烘焙单元测试（**89 项**） |
| `tests/FH6Manager.App.Tests` | `net10.0-windows` | `xUnit 2.9.2` | 桌面端 HUD 预设渲染、OBS 推流、虚拟化与缩略图调度、3D 服务租借、设置与诊断日志单元测试（**121 项**） |

```text
Forza-Toolkit/
├── FH6Manager.slnx              # .NET 10 解决方案
├── Directory.Build.props        # 统一版本号唯一来源（当前 1.1.0）
├── Directory.Packages.props     # NuGet 依赖版本唯一集中管理入口
├── data/                        # 基础车型表（car_ids / cars-gitee）、轮距规格表（car_wheel_specs）与 DRS 名单
├── docs/                        # 架构说明、存档格式笔记、HUD 设计规范、使用说明与开发日志
├── scripts/
│   ├── verify-windows.ps1       # 一键还原、构建、三套测试集（456 项）、CLI 冒烟与双端发布校验脚本
│   └── md2docx.py               # 发行文档生成脚本
├── src/                         # Core / Render / App / Cli / FH6Launcher 源码
└── tests/                       # Core.Tests / Render.Tests / App.Tests 自动化测试及最小化 Fixtures
```

---

## 从源码构建、测试与发布

### 环境要求
- Windows 10（19041+）或 Windows 11 x64
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)

### 常用开发命令

```powershell
# 1. 还原并构建全解决方案
dotnet build FH6Manager.slnx -c Release

# 2. 运行全部单元测试（Core 246 + Render 89 + App 121 = 456 项）
dotnet test FH6Manager.slnx -c Release

# 3. 执行完整 Windows 构建 + 测试 + CLI 冒烟 + 发布产物校验
powershell -ExecutionPolicy Bypass -File scripts/verify-windows.ps1

# 4. 本地启动桌面端（开发态）
dotnet run --project src/FH6Manager.App -c Release
```

### 自包含发布（多文件主程序 + 单文件根目录启动器）

```powershell
# 发布主程序到输出目录的 程序/ 子目录
dotnet publish src/FH6Manager.App/FH6Manager.App.csproj -c Release -r win-x64 `
  --self-contained true -o artifacts/publish/程序

# 发布根目录单文件裁剪启动器（兼任原地热更新执行器）
dotnet publish src/FH6Launcher/FH6Launcher.csproj -c Release -r win-x64 `
  --self-contained true -p:PublishSingleFile=true -p:PublishTrimmed=true `
  -o artifacts/publish/launcher
```

---

## 文档索引

| 文档 | 内容概要 |
|---|---|
| [docs/使用说明.md](docs/使用说明.md) | 面向玩家的图文功能说明、3D 预览、自动更新、游戏设置步骤与常见问答 |
| [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) | 系统分层、核心领域模型、3D 烘焙与渲染、热更新、HUD/OBS 管线与关键类职责表 |
| [docs/FORMAT-NOTES.md](docs/FORMAT-NOTES.md) | FH6 Xbox PGS 存档目录、`header`、`C_livery`（`vlrc`）与 `Tuning` 实测格式笔记 |
| [docs/HUD-DESIGN.md](docs/HUD-DESIGN.md) | HUD 透明窗口机制与渲染架构（附预设细则：[01 竞速经典](docs/HUD-PRESET-01.md) · [02 详实信息](docs/HUD-PRESET-02.md) · [03 现代F1](docs/HUD-PRESET-03.md) · [G 值](docs/HUD-GFORCE.md) · [四轮](docs/HUD-TIRE.md) · [悬挂](docs/HUD-SUSPENSION.md)） |
| [docs/DEPENDENCIES.md](docs/DEPENDENCIES.md) | NuGet 集中版本管理策略、SkiaSharp / WebView2 版本一致性约束与 CI 说明 |
| [docs/PACKAGING.md](docs/PACKAGING.md) | 仓库洁净度规则、测试 Fixtures 体积约束与正式版打包流程（含 `SHA256SUMS.txt` 规范） |
| [docs/DEVLOG-ALL.md](docs/DEVLOG-ALL.md) | V0.1 → V1.1.0 全版本演进记录与技术变更摘要（仅保留在源码仓库内） |

---

## 常见问题与故障排查

- **3D 预览提示未找到游戏目录或无法打开视口？**
  3D 预览需要读取本机 *Forza Horizon 6* 安装目录中的车模与贴纸资产（纯只读），可在「设置 → 游戏目录 (3D)」手动指定；视口依赖系统内置 Microsoft Edge WebView2 运行时，若系统精简移除可按界面提示安装。
- **在线热更新提示无写入权限或下载源需登录？**
  工具箱严格遵守纯便携约定（不回退 C 盘、不弹 UAC）。若解压在 `Program Files` 等受限目录，请移至常规目录；若网络环境触发下载源登录墙，可点击界面内「前往浏览器手动下载」跳转官方 Release 页面。
- **解压打开后界面严重卡顿，甚至桌面/鼠标指针卡死？**
  部分显卡驱动在 Windows 11 MPO（多平面叠加）、窗口化 G-SYNC/FreeSync 或第三方游戏叠加层（RTSS/微星小飞机等）环境下与 WPF D3D9 硬件加速存在合成冲突。请通过命令行执行 `启动 FH6 工具箱.exe --software` 启动，或在「设置 → 外观」勾选 **「渲染兼容模式」** 后重启即可彻底规避。
- **HUD 悬浮窗不显示，或预览模式可见但比赛时不显示？**
  请确认游戏内已开启 Data Out 且 IP/端口（默认 `127.0.0.1:5300`）与设置页一致；游戏需处于**窗口化或无边框全屏**（独占全屏会遮挡桌面置顶窗口）；若希望在自由漫游/菜单调试，可勾选「非比赛时也显示」。
- **点击「定位到游戏」无响应或提示权限不足？**
  请确认游戏已停在「我的设计」`1行1列`；若游戏以管理员身份运行，Windows UIPI 会拦截普通权限进程的模拟按键，此时请同样以管理员身份启动工具箱。
- **喷涂状态全部显示「待检测」且筛选框灰显？**
  工具箱通过只读解析游戏本地缩略图清单 `CacheThumbnails/.manifest` 判断喷涂状态；当清单尚未由游戏生成或版本不匹配时，工具箱会安全降级为「待检测」，绝不会误判为「未喷涂」。
- **提交 Bug 时需要附带哪些日志？**
  请附上软件根目录 `logs/startup.log`（记录各启动阶段耗时与 UI 卡顿看门狗，**不含任何个人路径或账号信息**）以及（若存在）`logs/crash.log` / `logs/update.log`。

---

## 已知限制与安全声明

1. **只读为主**：日常浏览涂装/调校、3D 涂装预览、游戏内定位、已喷涂检测与遥测 HUD 均为纯只读或非侵入操作；**涂装导入**与**存档恢复**会修改本地存档目录，操作前请务必**退出游戏并先行创建备份**。
2. **遥测推断字段**：现代 F1 预设的 `DRS` 指示灯、四轮滑移百分比（取自 `TireSlipRatio`）与归一化悬挂行程均为基于 Forza Data Out 公开遥测包的规则推断，不代表游戏引擎内部私有状态。
3. **游戏版本演进**：存档容器头、车模结构与贴纸二进制格式基于实测样本整理，若后续游戏大版本更新调整了底层结构，可通过 `FH6Manager.Cli roundtrip` / `render` 与单元测试集先行验证兼容性。

---

## 许可证

本项目基于 [MIT License](LICENSE) 开源（Copyright © 2026 Suyunbai）。  
项目内嵌的 Three.js（[MIT License](src/FH6Manager.App/Assets/Viewer3D/vendor/LICENSE-THREE.txt)）、HUD 仪表字体（Rajdhani、Saira Stencil One、Barlow Condensed）与 UI 子集字体（Noto Sans CJK SC）均遵循各自开源协议（[SIL Open Font License 1.1](src/FH6Manager.App/Assets/Fonts/Ui/OFL-NotoSansCJKsc.txt)）。
