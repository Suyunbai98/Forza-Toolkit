# FH6 工具箱 · 架构说明

- **版本**：V1.1.1
- **日期**：2027-01-01
- **目标平台**：Windows 10/11 x64 / .NET 10 / WPF + SkiaSharp + WebView2 (Three.js)
- **定位**：Forza Horizon 6 本地存档、涂装（含 3D 预览）、调校、备份、在线更新与遥测 HUD 工具箱

---

## 1. 系统定位

FH6 工具箱围绕两类数据工作：

1. **磁盘上的 FH6 存档**：只读扫描涂装/调校容器，按需导入/导出，提供整包备份与恢复。
2. **游戏实时遥测**：接收 Forza Data Out UDP 数据包，解析后在透明悬浮窗中渲染仪表盘与车辆信息。

系统采用“**无 UI 核心 + 多入口**”结构：WPF 桌面端、命令行、测试项目共享同一个 FH6Manager.Core。

---

## 2. 总体架构

![系统分层架构](arch/system-layers.png)

### 2.1 项目结构

| 项目 | 类型 | 目标框架 | 主要依赖 | 职责 |
|---|---|---|---|---|
| FH6Manager.Core | 类库 | net10.0 | BCnEncoder.Net 2.3.0、SharpCompress 0.50.9 | 存档、涂装、调校、备份、车型表、遥测解析、双源在线更新 |
| FH6Manager.Render | 类库 | net10.0 | SkiaSharp 3.119.0、Core | 3D 车模与涂装贴纸烘焙引擎（资产探测、ModelBin/ZIP 解析、轮毂卡钳对齐、双平面贴纸烘焙、GLB 导出与单飞缓存） |
| FH6Manager.App | WPF 应用 | net10.0-windows | SkiaSharp 3.119.0、WebView2 1.0.3240.44、Core、Render | 桌面 UI、WebView2/Three.js 3D 展厅、HUD 渲染、OBS 推流、主题、设置与热更新协调 |
| FH6Manager.Cli | 控制台 | net10.0 | SkiaSharp 3.119.0、Core、Render | 定位/扫描/导入导出/回放/备份/更新检查/3D 渲染探针运维 |
| FH6Launcher | 单文件启动器 | net10.0-windows | 无第三方依赖 | 发行包根目录启动入口 + 原地原子热更新执行器（`--apply-update`） |
| FH6Manager.Core.Tests | xUnit | net10.0 | xUnit 2.9.2 | Core 行为、格式、备份安全与更新协议回归测试（265 项） |
| FH6Manager.Render.Tests | xUnit | net10.0 | xUnit 2.9.2、Render | 3D 车模解析、轮毂卡钳对齐、GLB 导出与贴纸烘焙测试（94 项） |
| FH6Manager.App.Tests | xUnit | net10.0-windows | xUnit 2.9.2、App | HUD 遥测转换/预设/渲染/虚拟化/缩略图限流/3D 服务/更新协调/诊断日志/OBS/并发测试（130 项） |

### 2.2 依赖方向

~~~
FH6Manager.App ─┐
FH6Manager.Cli ─┼──> FH6Manager.Core
Core.Tests ─────┘
App.Tests ──────> FH6Manager.App

Core 不引用 WPF、System.Windows 或 App 类型。
~~~

Core 只处理文件、字节、记录类型和纯算法；UI 层负责线程调度、数据绑定和渲染。

---

## 3. 代码结构

~~~
src/FH6Manager.Core/
  Save/         SaveLocator, ContainerName, SaveContainer, SaveHeader, SaveFingerprint
  Scan/         SaveScanner
  Livery/       LiveryLibrary, LiveryItem, LiveryArchive, LiveryLayers
  Codecs/       LiveryCodec, TuningCodec
  Thumbnails/   BurGTexture
  Tuning/       TuningLibrary, TuningItem
  Backup/       SaveProfile, BackupManifest, BackupService
  Cars/         CarCatalog, CarTableUpdater, DrsCars, CarWheelSpecCatalog
  Telemetry/    ITelemetryParser、FH5/FH6 Parser 与 Offsets、TelemetryPacket、Listener/Hub、DrsEvaluator
  Updates/      AppVersion、GitHub/GiteeReleaseProvider、UpdateCheckService、UpdateDownloadService、UpdateHandoffBuilder

src/FH6Manager.Render/
  IO/           SharedFileAccess（全链路 FileShare.ReadWrite | Delete 共享只读）
  Discovery/    GameInstallLocator、CarAssetIndex
  Models/       ModelBinParser（+ MaterialClassifier）、CarArchiveReader（+ WheelBrakeAlignment / BadgeCompositor / XmlAndIo）、MeshExporters、CarModelCache
  Livery/       LiveryDetailParser、VinylMeshLibrary
  Baking/       LiveryPreviewBaker、CarZoneMaskCache

src/FH6Manager.App/
  MainWindow.xaml(.cs)        外壳、侧栏、页面导航、双击卡片快捷动作
  Livery3DViewerWindow.*      WebView2 + Three.js 独立 3D 涂装预览展厅窗口
  ViewModels/                 MainViewModel、TuningViewModel、卡片模型
  Views/                      Livery/Tuning/Backup/Telemetry/Settings 页面
  Services/                   SettingsStore、ThemeManager、ThumbnailLoader、ThumbnailBatchLoader、ThumbnailCache、ThumbnailCacheWriter、Livery3DService、UpdateCoordinator、CrashLogger、StartupDiagnostics、CarNameKey
  Hud/                        HudService（门面）、HudRuntime/TelemetryAdapter/WindowManager/RenderLoop/PresetManager/FrameRenderer、窗口、设置、帧、Rendering/
  Themes/                     Dark.xaml、Light.xaml
  Assets/                     图标、嵌入字体、Viewer3D（离线 Three.js/GLTFLoader/OrbitControls）

src/FH6Manager.Cli/           Program（入口与分派）+ Commands/（locate/scan/dump/livery/cars/backup/check-update/render 等）
src/FH6Launcher/              根目录单文件启动器 + --apply-update 原地热更新器
tests/                        Core.Tests（265） / Render.Tests（94） / App.Tests（130）
data/                         车型表（car_ids/cars-gitee）、轮距规格表（car_wheel_specs）、DRS 名单
docs/                         设计文档、HUD 文档、使用说明、开发日志、架构图
~~~

---

## 4. 核心领域

### 4.1 存档发现与容器模型

FH6 的 Xbox 云存档位于 PGS 目录：

~~~
C:\\XboxGames\\GameSave\\pgs\\u_<xuid>_16D460\current\ContainersRoot
~~~

- current 是平台软链接，指向 v348、v350 等版本目录。
- SaveLocator.DiscoverAll() 枚举本机所有 u_*_16D460 配置，解析 current 目标和平台元数据（AUMID、同步状态、配额），并检测游戏进程 forzahorizon6 是否运行。
- 每个容器目录（Livery_*、Tuning_*、User_* 等）由 ContainerName 解析成 ContainerKind。
- SaveScanner 读取目录中的文件、载荷大小、可选 SHA-256，并解析 header。
- SaveHeader 是 best-effort 解析：格式号、名称、描述、作者、时间戳、GUID；解析失败时保留原始字节，不影响上层使用。
- SaveFingerprint 由 SaveVersion GUID + 容器名/大小集合计算，用于判断备份与写入是否兼容。

### 4.2 涂装

**扫描规则**

- 只接受目录名严格匹配 Livery_<4位车号>_<14位时间戳>。
- 排除 BaseLivery*、SoulBoundLivery*。
- 车号以 C_livery 内 vlrc 头为准；目录名车号只用于对照，不一致会在 UI 标记为 Mismatch。

**编解码**

- LiveryCodec 解析 vlrc 封装、压缩长度、解压载荷和标签。
- LiveryLayers 从 yrvl 统计表计算涂装层数。
- LiveryItem 汇集标题、作者、创建/下载时间、车号、层数、缩略图路径等展示字段。

**归档**

- LiveryArchive 支持 .zip、.7z、.rar、.tar（SharpCompress）。
- LiveryPackage 把落地目录 FolderName 与归档内 EntryPrefix 解耦；NestedArchiveChain 记录嵌套子包条目链，DisplaySource 显示来源。
- Read 递归支持任意层外层目录，定位第一个 Livery_* 目录段；静默过滤 __MACOSX、.DS_Store、Thumbs.db、desktop.ini；根目录散落 C_livery/header 给出明确错误。
- 嵌套压缩包递归解包（MaxNestingDepth=3、MaxNestedArchives=100），所有层级共享 MaxTotalBytes（256MB）配额；单个子包损坏/加密/非法仅记录错误，不中断同级兄弟子包。
- ImportMany 按 (ArchivePath, NestedArchiveChain) 分组，每个归档只扫描一遍并分流到各临时目录；逐项校验、车号复核、游戏进程复核与 ReplaceDirectory 原子替换，失败项隔离并清理。Import 是单项包装并重抛失败异常。
- 导入预览由 ImportPreviewBuilder 标注 WillOverwrite / IsDuplicateInBatch；默认只勾选重复组首项；确认按钮动态显示已选数/将覆盖数；DialogService 仅返回勾选项；CLI 按 FolderName 去重并警告来源。
- 导入/导出 = 把包内目录写回 ContainersRoot / 将单件涂装打包为 ZIP。
- 在线车型表更新直接写回软件自身 数据/ 目录（开发态写回仓库 data/，同目录临时文件 + 原子替换，绝不写 C 盘用户目录）；
  CarCatalog.TryResolveExistingDataDirectories 按 环境变量 → 软件 数据/data → 发行包上级 数据/ → 开发仓库 data/ 顺序只读加载（不创建目录，不向上无条件爬目录）。
- 预览与导入统一用 BoundedStreamCopier 限流：单条目 ≤ 32 MB、累计 ≤ 256 MB，超限立即抛 InvalidDataException；
  LiveryCodec 的 zlib 解压最多 Math.Min(解压长度, 32 MB)，防止伪造长度导致无限扩容。

**游戏内定位与已喷涂检测（V1.0.8）**

- InGameLiveryLayout：按 (ContainerCarId, ContainerName OrdinalIgnoreCase) 升序做 2/3 行网格映射，支持 ServerLiveriesOffset（0–50）；
  从 1行1列 出发先水平（右移或首尾环绕左移）再垂直，生成最短 NavStep 路径；ScanQuick 在发键前实时重扫 ContainersRoot。
- InGameNavigator：只读重扫 + Windows SendInput 硬件扫描码方向键（←0x4B →0x4D ↓0x50，EXTENDEDKEY+SCANCODE）；
  6 道护栏 = 实时重扫 / UIPI 提权检测 / AttachThreadInput+SetForegroundWindow 切前台 / 鼠标停靠窗口左上 8px /
  逐键检查取消·前台焦点·鼠标偏移 ≤12px / Hold·Interval·Wrap·Turn·Switch 独立节奏；返回 NavigationOutcome 枚举。
- ThumbnailCacheManifest：通过 author 后正向锚点（`01 02 ... u32 carId`）同时提取分享 GUID #1 与本地内容 GUID #2 → 26 位 Crockford Base32 候选 Token 集合（免疫 0/2/12/14B 尾部长度变化，兜底兼容旧格式）；只读共享读写锁解析 %LOCALAPPDATA% 下 CacheThumbnails/.manifest（第一表 v2 物化缓存表 + 第二表多账号 XUID 分桶注册表，严格隔离表 3 LRU，支持按当前存档账号 XUID 精准隔离分桶）；不存在/损坏/版本不符 → Available=false。
- 卡片显示游戏内位置角标与琥珀色已喷涂角标；详情显示位置（含总列数）、最短按键路径、三态喷涂状态与「定位到游戏」按钮；
  排序新增「游戏内顺序」；筛选「全部/仅已喷涂/仅未喷涂」在清单不可用时禁用（三态 null 永不当作未喷涂）。
- MainViewModel 每 2.5s 仅 stat .manifest 的 (Length, LastWriteTimeUtc) 签名，变化才重读解析并刷新卡片与已喷涂计数。
- 涂装库详情按钮为 查看大图 / 打开文件夹 / 定位到游戏 / 导出涂装包（已删除复制名称）。

**缩略图、虚拟化与冷启动卡顿治理（V1.0.9）**

- LiveryLibrary.Scan 默认调用 `LiveryCodec.ParseHeader` 跳过全段 tag 扫描（扫描提速 ~2.65×，CLI `liveries` 保留 `parseSections: true` 确保 JSON 输出兼容）；SaveProfiles.Measure 跳过目录重解析点并限制递归深度（≤ 4）。
- BurGTexture 解析 burG + TXCB + TXCH 纹理，默认强制校验单边 ≤ 4096、总像素 ≤ 16 MP（大图查看器 8192 / 33 MP），超限在头解析阶段直接拒绝。
- ThumbnailLoader 四层防线 + 全程零 WIC 后台解码：
  1. 体积上限：读取前先按 `FileInfo.Length` 拒绝超过 32 MB 的异常源文件；
  2. 头尺寸校验：普通 PNG/WebP 先走 `SKCodec.Create` 校验头宽高与总像素，超限不分配像素缓冲；
  3. 全局统一限流：共享 `DecodeGate`（≤4 线程 1 路，多核 2~3 路）；
  4. 冷解码内存直出 + 单线程异步落盘：冷解码直接以托管像素构造 `BitmapSource.Create` + `Freeze()` 返回 UI，再把像素拷贝提交给有界 64 容量（`DropOldest`）低优先级单线程写盘器 `ThumbnailCacheWriter`（极速 PNG 原子落盘，消除多线程 `.tmp → Move` 杀软风暴）；热缓存亦经 `File.ReadAllBytes`（≤8 MB，零文件锁）+ Skia 解码，全程零后台 WIC/COM 竞争。
- VirtualizingCenteredWrapPanel + ThumbnailViewportLoader：涂装与调校列表采用固定槽位虚拟化居中面板（实现 `VirtualizingPanel + IScrollInfo`，1200+ 卡片仅实例化 ~20 个可见容器），卡片模板彻底消除 `LayoutTransform` 与 `RelativeSource` 树遍历；配合视口优先按需缩略图加载器（仅优先解码可见及邻近缓冲卡片，大库超过 240 张自动软回收远处不可见位图，保留当前选中项）；`ThumbnailBatchLoader` 向 `Dispatcher.InvokeAsync` 透传 `CancellationToken` 并限时收尾，消除取消挂起。
- BulkObservableCollection 批量替换：涂装/调校扫描、游戏内网格布局与品牌分组全部在后台完成，回 UI 线程一次性 `ReplaceAll` 只触发 1 次 `Reset`；2.5s `.manifest` 轮询在「喷涂: 全部」态仅更新单卡属性，不再触发全量 `View.Refresh()`。
- ImageViewerWindow：构造函数不再同步读盘，改为 `Loaded` 异步调用 `ThumbnailLoader.Load`（`maxWidth: 2400`、`ViewerMaxEdge: 8192`、`ViewerMaxPixels: 33 MP`、`useCache: false`），`Closed` 时取消解码并置空 `Picture.Source`。
- 缓存位于 `cache/thumbs`，上限 256 MB，只读热命中不再修改文件访问时间；不可写时自动禁用，损坏 PNG 自动冷解码并异步覆盖重建。

### 4.3 调校

- TuningLibrary 扫描 Tuning_* 容器。
- TuningCodec 解析 Data 载荷：版本 3，14 字节头，仅只读展示。
- 项目不实现调校导入/导出，也不尝试逆向调校数值。

### 4.4 备份

BackupService 以“每个存档配置一个 ZIP 槽位”工作：

~~~
<BackupRoot>/<profileKey>.zip
  manifest.json                 # fh6.backup/2
  恢复说明.txt
  <profileKey>/<version>/ContainersRoot/...
  <profileKey>/<version>/current/          # 空目录占位，不跟随链接
  <profileKey>/*.json                       # 平台元数据
~~~

- manifest.json 记录 Schema、账号、SaveVersion、版本目录、文件列表、每文件 SHA-256、总大小、创建时间、指纹。
- 创建流程：扫描 → 单遍流式写入临时 ZIP，同时 IncrementalHash 算每文件 SHA-256 → 尾推 manifest/说明 → 全量校验 → 原子替换。
  分级压缩：C_livery / webp / png / jpg / jpeg / zip 用 NoCompression，其余 Fastest。
- Verify 先做结构校验，再逐文件比对大小与 SHA-256。
- 恢复前 BackupValidation 强制校验：
  - 清单：schema、ProfileKey、VersionFolder、文件数、总大小、指纹、SHA-256 格式；
  - 路径：拒绝绝对路径、空段、`.`/`..`、非法字符、保留设备名与重复规范化路径；
  - 目标路径：统一分隔符后 `Path.GetFullPath`，用带分隔符的根做边界比较；
  - ZIP：条目与清单一对应，拒绝重复、缺失、未声明、大小不一致与反斜杠条目；
  - 关联：ProfileKey / 账号 / 存档格式版本必须与目标一致，否则拒绝恢复。
- Restore 先做 pre-restore 备份，再把备份解压到独立暂存目录并逐文件校验哈希；
  应用阶段把多余文件与被覆盖的旧文件移入回滚目录，再把暂存文件移入正式位置，最后逐文件比对。
  任一步失败自动按相反顺序回滚，结果区分「完全成功 / 已回滚 / 回滚失败（需用快照人工恢复）」。
- Restore 不信任 SaveProfile.GameRunning 快照：入口、创建 pre-restore 快照前、ApplyStaged 写盘前各实时检测一次
  （BackupService 可注入 Func<bool>，默认 SaveLocator.IsGameRunning）；UI 提示只是提前告知，Core 才是最终保护。
- SaveLocator.IsGameRunning 遍历 Process 后逐一 Dispose，避免句柄泄漏。
- ExtractToStaging 按清单 file.Bytes 限流写入（不信任 ZIP 中央目录的 entry.Length），超限立即中断。
- CleanupStaleRestoreArtifacts 只自动回收超时的 .fh6restore-*.staging；.rollback 是回滚失败时的救援目录，
  不参与自动清理，只在恢复成功或回滚成功时主动删除。
- Export 将已有槽位复制为独立的恢复包。
- 默认根目录为软件根目录下的 `备份/`（发行包为 `启动 FH6 工具箱.exe` 同级的 `备份/`，兼容量级迁移/回退读取旧版 `Documents/FH6Manager/Backups`），可用环境变量 `FH6_BACKUP_ROOT` 覆盖。

### 4.5 车型表与 DRS

**车型表**

- car_ids.json：本地表，含 model/name/version。
- cars-gitee.json：在线表，结构 { "fh6": { "247": "1969 Toyota 2000GT" } }。
- CarCatalog 合并两份数据；在线表名称统一为“年份 车名”，本地表补充 model/version，并按游戏过滤。
- CarTableUpdater 从 https://www.forzacardb.top/output/zh-hans.html 提取页面内的 `const DATA = {...}` 对象，校验 HTTPS 且读取受 20 MB 限流，转为本地 `{fh6:{id:name}}` 后原子写回软件自身 `数据/` 目录（开发态 `data/`）。
- 数据目录：只读查找优先 `FH6_CAR_IDS` / `FH6_DATA_DIR`，之后是软件 `数据`/`data`、发行包上级 `数据/` 与开发仓库根目录（`FH6Manager.slnx` 同级 `data/`）；绝不写 C 盘 `%LocalAppData%`。

**DRS**

- DrsCars 从 drs-cars.json 读取名单：车号、车名、触发速度（McLaren W1 250 km/h，其余 200 km/h）。
- DrsEvaluator 规则：
  - 车号 + 车名双核对（忽略年份/标点差异）
  - 速度达到阈值（亮灯后 2 km/h 回差）
  - 刹车开度 ≤ 0.01
  - 刹车 >25% 持续 >0.5 秒 → 锁灭，松开刹车复位
  - 不检测油门开度
- 仅 F1 预设绘制 DRS 灯；DRS 是遥测推断，不是游戏内部标志。

### 4.6 遥测

- Forza Data Out：UDP 小端，324 字节。
- 解析边界：`ITelemetryParser` 由 `FH5TelemetryParser` / `FH6TelemetryParser` 实现，各自只使用本游戏的偏移，
  统一输出 `TelemetryPacket`（含 Game / Status）。
- `TelemetryParsers` 按明确的游戏类型选择解析器；未知游戏（FH4/Unknown）不提供解析器，不会静默套用偏移。
- 长度不足 324 的包直接拒绝；长度大于 324 时仍解析，但 `Status=Incomplete` 并带 `ParseWarning`。
- 解析器把非有限浮点（NaN / ±Infinity）归零；HudTelemetryAdapter.Smooth 对 target/current 做 IsFinite 保护，G 峰值只接受有限 instantG，避免单帧异常包永久污染 EMA 状态。
- TelemetryListener 在后台任务中接收 UDP，绑定 IP/端口（默认 127.0.0.1:5300），异常写入 LastError。
- TelemetryHub 保存最新包、包计数、无效计数和年龄；TryGetSnapshot 加锁读取。
- 多个 HUD 窗口共享同一个 listener/hub，避免端口冲突。

---

## 5. 桌面端架构

### 5.1 启动与外壳

- App.xaml.cs 在 `OnStartup` 最顶部注册全局未捕获异常监听（`DispatcherUnhandledException` / `AppDomain.UnhandledException` / `TaskScheduler.UnobservedTaskException`），经 `CrashLogger` 写入软件根目录 `logs/crash.log`（2 MB 自动轮转 `.1`，只读目录静默忽略不抛二次异常，UI 异常弹出友好提示）；在窗口创建前按 `--software` / `FH6_SOFTWARE_RENDER=1` / `AppSettings.SoftwareRendering` 设置 `RenderMode.SoftwareOnly` 兼容模式，并启动 `StartupDiagnostics`（写入软件根目录 `logs/startup.log`，256 KB 轮转，不含个人路径与账号，内置启动前 30 秒 UI 卡死看门狗）。
- MainWindow 只保留外壳、绑定与 UI 生命周期（自定义深色标题栏、按 OS Build 守卫的 Windows 11 DWM 原生圆角与暗色框架、可选 `--native-chrome` 诊断回退、可折叠侧边栏动效、页面容器、状态栏）；SettingsView 延迟至首次可见再刷新并异步统计缓存/车表。
- 业务职责已移出窗口代码：
  - StartupCoordinator：启动覆盖项、页面导航、HUD 启动与截图验证流程；
  - DialogService：文件/目录选择、导入预览窗口与提示框；
  - LiveryWorkflow：涂装读取、导入、单个/批量导出编排；
  - CarTableWorkflow：车型表更新与重新加载；
  - ScreenshotService：WPF 可视元素 → PNG。
- 自定义深色标题栏（V1.0.1）：拖动、双击最大化、边缘缩放，最小化/最大化/关闭按钮与主题统一。

### 5.2 MVVM 与页面

| 页面 | 主要类型 | 职责 |
|---|---|---|
| 涂装库 | MainViewModel + LiveryCard | 存档配置、扫描、搜索/筛选/排序、缩略图异步加载 |
| 调校库 | TuningViewModel + TuningCard | 调校列表与只读详情 |
| 备份 | BackupView + BackupService | 创建/校验/恢复/导出 |
| 遥测 | TelemetryView + HudService | 仪表盘/副 HUD 开关、预设、预览、HUD 设置 |
| 设置 | SettingsView + SettingsStore/ThemeManager | 主题、车型表、缓存、HUD 全局参数、EMA、热键 |

MainViewModel 与 TuningViewModel 的扫描、网格布局与品牌分组全部在后台 `Task.Run` 中完成，经 `BulkObservableCollection.ReplaceAll` 单次 `Reset` 挂载到虚拟化列表；缩略图由 `ThumbnailViewportLoader` 按当前可视区优先解码并经 `ThumbnailCacheWriter` 单线程低优先级异步落盘。

### 5.3 设置与主题

- settings.json 位于软件自身目录（与 FH6Manager.exe 同目录），Schema 为 AppSettings { theme, hud }。
  按项目规则不往 C 盘用户目录写数据；若软件解压到 C 盘，设置会跟随软件目录。
- 写入方式：同目录临时文件 → Flush(true) → File.Replace（保留 .bak）；解析失败的文件改名保存为
  .corrupt-<时间戳> 后使用默认设置；保存失败通过 SettingsStore.SaveFailed 通知状态栏与设置页。
- V1.0.3 的 %APPDATA%\FH6Manager\settings.json 会在首次启动时自动迁回软件目录。
- HUD 设置包含：监听地址/端口、FPS、速度/功率单位、热键、编辑触发方式、预设、每个预设的位置/缩放/透明度/底板透明度、副 HUD 设置、EMA。
- NumberHandling 允许位置 NaN 持久化。
- ThemeManager 在 Dark.xaml / Light.xaml 之间切换并立即应用。

### 5.4 HUD 子系统

![HUD 数据管线](arch/hud-pipeline.png)

**组件拆分**

| 组件 | 职责 |
|---|---|
| HudService | 单例门面，保持既有公开 API（供页面/窗口调用） |
| HudRuntime | 生命周期与启动/停止协调、帧可见性判定、渲染触发 |
| HudTelemetryAdapter | UDP 包 → HudFrame/GForceFrame/TireFrame/SuspensionFrame（含平滑、DRS、G 峰值） |
| HudWindowManager | 主/副悬浮窗创建、显示状态、位置保存与置顶 |
| HudRenderLoop | CompositionTarget.Rendering 节拍、帧率节流 |
| HudPresetManager | 预设解析、切换与持久化 |
| HudFrameRenderer | HudSurface（WriteableBitmap.BackBuffer 零拷贝直绘）与各渲染器调度（Renderer 保持独立） |

**生命周期**

- HudService 是单例门面；实际编排由 HudRuntime 完成。
- Start()：确保 UDP listener → 创建主 HudWindow → 启动渲染循环 → 按勾选创建 G/四轮/悬挂副窗口。
- Stop()：关闭全部 HUD 窗口和 listener，释放位图。
- 副 HUD 跟随主 HUD：勾选只决定“主 HUD 运行时是否显示”，不单独占用端口。
- 预览模式：TogglePreview() 强制显示真实悬浮窗，即使没有遥测数据；退出时恢复实际运行状态。

**帧管线**

~~~
UDP → TelemetryListener → TelemetryHub → HudRuntime.OnTick
    → HudTelemetryAdapter → HudFrame / GForceFrame / TireFrame / SuspensionFrame
    → Renderer → HudSurface（SKSurface 直绘 WriteableBitmap.BackBuffer）→ WPF Image
~~~

- 主 HUD 使用 HudFrame（速度、转速、挡位、踏板、功率、扭矩、增压、DRS、stale、blink）。
- 挡位显示：比赛中 Gear == 0 为倒挡 `R`（1–7 前进挡，11 换挡中保持上一挡）；非比赛或无数据时显示 `N`。
- 副 HUD 使用各自的帧记录。
- 帧值按显示精度量化（RpmRatio 1/500、Throttle/Brake 1/200、G 0.01、胎温 0.5、滑移/悬挂 0.01），帧相等则跳过绘制；
  CompositionTarget.Rendering 负责帧节拍，按 60/30 fps 节流；四轮/悬挂副窗独立降频至 30Hz。
- F1 经典 / 详实信息 / GForce 渲染器维护离屏静态图层（按透明度、单位、DPI 缩放失效），每帧 DrawImage 后仅绘制动态部分。
  G 值窗口例外：轨迹开启且 HasActiveGForceTrail 为真时，即使 G 帧不变也继续重绘，直到轨迹点按时间淡出清空。
- EMA 对油门/刹车、转速、G 值分别平滑；值 0 表示关闭平滑。按帧间隔 dt 以 60Hz 为基准归一化：
  effectiveAlpha = 1 - (1 - alpha)^(dt × 60)，30/60/120fps 下手感一致；首帧按 1/60s。
- MAX G 仅在比赛中（IsRaceOn != 0）、instantG 有限且 < 15G 时更新，忽略非比赛/菜单与碰撞尖峰。

**预设与渲染器**

| 预设 ID | 名称 | 设计尺寸 | Renderer |
|---|---|---|---|
| racing-classic | 竞速经典 | 450×140 | RacingStripRenderer |
| detailed-info | 详实信息 | 580×210 | DetailedInfoRenderer |
| f1-classic | 现代F1 | 520×520 | F1ClassicRenderer |
| aero-curve | 流光弧影 | 620×124 | AeroCurveRenderer |

- HudPreset 是注册表，HudPresetSettings 保存每预设独立的位置/缩放/透明度/底板。
- HudFonts 从嵌入资源加载 Rajdhani / Saira Stencil One / Barlow Condensed。
- 渲染器复用字体、画笔、渐变、模糊对象，避免每帧分配。
- AeroCurveRenderer（流光弧影）：620×124 设计尺寸；_staticLayer（超透挡风玻璃舱罩/2×2 曲面窗格反光/四重银白顶弧/SPEED 水印/电光蓝激光线/1 格静态锚定条 + #1..#31 错位 2.5D 静态阴影与 #32..#38 严格零影/38 格幽灵底槽，按 backdrop 或 DPI 缩放重建）；_litGlowLayer（#1..#27 克制微光层一次烘焙，硬裁剪不渗染 #28..#38）；动态层按归一化 RpmRatio 自适应点亮 38 格（25 直轨 + 13 尾翼），主读数采用 Barlow Condensed 字体与 3 位固定等宽槽（前导零暗显，>999 钳位于 999），Stale 层 alpha 55%。

**OBS 浏览器源（V1.0.8）**

- 遥测页可开启仅回环服务（默认 127.0.0.1:18560；HudSettings.ObsEnabled/ObsPort/ObsFps/ObsScale，清晰度倍率支持 1×/2×/3×，默认 2× 超清），独立于桌面 HUD 生命周期；关闭桌面窗仍可推流。
- ObsStreamServer：TcpListener 仅 Loopback；内嵌 4 个透明 HTML 页面（/hud /gforce /tire /suspension，画布启用高质量抗锯齿缩放），手写 RFC6455 握手与 /ws/{channel} 广播，客户端断开自动清理；端口冲突行内提示、退出释放端口。
- ObsFramePusher：每频道后台编码线程，Ping-Pong 双缓冲 + 复用发送缓冲 + 无订阅早退 + 目标 FPS 节流 + 单槽最新帧；极速无损 PNG（`FilterFlags.None`, `zLibLevel=1`），100% 精确还原 RGB 与 Alpha（零 YUV 4:2:0 色度串扰）。
- HudSurface 在 BackBuffer Lock 内把像素拷入 Pusher，并支持 `minRenderScale`（有 OBS 订阅时按 `max(桌面缩放×DPI, ObsScale)` 直接矢量渲染，桌面窗通过 `HighQuality` 缩放与同步 DPI 元数据保持原 DIP 尺寸；无订阅时零额外开销）；HudFrameRenderer 绑定 4 个 Pusher 并支持无窗口离屏渲染；Tick* 在各频道有订阅时即使窗口隐藏/关闭也继续渲染，新订阅或清晰度变更立即补发当前帧。
- OBS 推荐宽高 = 当前预设 DesignSize × max(桌面缩放, ObsScale)；UI 展示连接数、清晰度倍率、4 个 URL 与复制按钮。

**窗口层**

- 主窗口 HudWindow：AllowsTransparency + WS_EX_LAYERED / TRANSPARENT / TOOLWINDOW / NOACTIVATE，点击穿透。
- 副窗口：GForceWindow（220×290）、TireWindow（220×230）、SuspensionWindow（190×160）。
- HUD 位置越界保护使用虚拟桌面 SystemParameters.VirtualScreen*（覆盖所有显示器），
  多显示器下副屏位置不会被夹回主屏；首次默认位置仍落在主屏 WorkArea。
- F8 同步显示/隐藏主 HUD 与所有已开启副 HUD；F9 编辑位置（主窗口与副窗口同步，隐藏态下拦截 F9 保持鼠标穿透）；F10 复位 G 值最大值。
- 热键由主窗口 RegisterHotKey 注册，可配置。

**性能策略**

- 缓存 SKFont/SKPaint/SKShader/MaskFilter。
- WriteableBitmap 只在尺寸变化时重建，Image.Source 不重复赋值。
- 低质量缩放 + 帧相等跳过。
- 遥测页显示最近一次渲染耗时。

---

## 6. 数据与存储

| 路径 | 内容 | 写入方 |
|---|---|---|
| 程序目录 settings.json | 主题、3D/双击偏好、更新偏好与 HUD 配置（排他锁 + 原子写入 + 防抖落盘，保留 .bak / .corrupt 备份；不写 C 盘用户目录） | SettingsStore |
| 程序目录 cache/thumbs | 缩略图缓存（≤256 MB） | ThumbnailCache |
| 程序目录 cache/render & cache/webview2 | 3D 车模 GLB 缓存（指纹 `v13|`）、实时烘焙贴图、车型视角记忆与 WebView2 便携数据目录 | Livery3DService / CarModelCache |
| 软件根目录 .update/ | 在线更新临时下载、解压暂存与原地热更新器（成功重启后自动清理，回滚失败时保留救援目录） | UpdateDownloadService / UpdateHandoffBuilder |
| 软件根目录 数据/（开发态 data/） | car_ids.json、cars-gitee.json、car_wheel_specs.json、drs-cars.json（在线更新直接写回，不写 C 盘） | 安装包 / CarTableUpdater |
| 软件根目录 备份/ 或 FH6_BACKUP_ROOT | 每配置单槽位备份 ZIP（兼容读取/迁移旧版 Documents/FH6Manager/Backups） | BackupService |
| 软件根目录 logs/ | 启动诊断 `startup.log`（256 KB 轮转）、崩溃日志 `crash.log`（2 MB 轮转）、更新诊断 `update.log` | StartupDiagnostics / CrashLogger / UpdateCoordinator |
| C:\\XboxGames\\GameSave\\pgs\\...\\ContainersRoot | 游戏存档（只读为主） | 游戏/用户 |

发布包（V1.1.1）目录：

~~~
Forza-Toolkit-v1.1.1/
  启动 FH6 工具箱.exe        # 启动器 + 原地热更新器（自包含单文件裁剪）
  程序/                      # 多文件自包含发布（FH6Manager.exe + dll/运行时 + WebView2/Three.js 离线资源）
  数据/*.json                # 车型表、轮距规格表、DRS 车辆表
  文档/使用说明.md           # 仅附带面向用户的使用说明（不再附带开发日志）
~~~

CarCatalog 会向上查找 data/数据，因此程序放在 程序/ 时仍能读取同级 数据/。

---

## 7. 关键运行时流程

### 7.1 涂装浏览

~~~
启动
  → SaveLocator.DiscoverAll()
  → 选择 SaveProfile
  → Task.Run: CarCatalog.LoadDefault + LiveryLibrary.Scan
  → MainViewModel.Items（LiveryCard）
  → BulkObservableCollection 单次 Reset 挂载到 VirtualizingCenteredWrapPanel
  → ThumbnailViewportLoader（视口优先按需解码 + 内存直出 + 单线程异步落盘缓存 + Background 批次回填）
  → 搜索/按品牌筛选/排序（CarNameKey、CarFilterOption、SortOption）
~~~

### 7.2 备份

~~~
用户点击“备份”
  → SaveScanner 扫描当前 ContainersRoot
  → BackupService.Create：清单 + 临时 ZIP + 逐文件 SHA-256
  → VerifyArchive
  → 原子替换 <profileKey>.zip
~~~

恢复时先写 pre-restore 备份，再按清单复制/删除并校验。

### 7.3 遥测 HUD

~~~
游戏 Data Out
  → TelemetryListener（后台 UDP）
  → TelemetryHub（最新包）
  → HudRuntime.OnTick（UI 线程，HudRenderLoop 由 CompositionTarget.Rendering 驱动）
  → 帧构造 + EMA + DRS 状态机
  → Renderer（SkiaSharp）
  → SKBitmap → WriteableBitmap → WPF 透明窗口
~~~

---

## 8. CLI

命令行入口为 dotnet run --project src/FH6Manager.Cli -- <command>。
Program.cs 只负责参数入口、命令分派与帮助；各命令处理器在 src/FH6Manager.Cli/Commands/，
共享的存档定位与参数/格式化逻辑在 Commands/CliSupport.cs：

| 命令 | 用途 |
|---|---|
| locate | 显示存档定位、版本、云同步状态 |
| scan | 扫描全部容器（可输出 JSON） |
| dump | 查看单容器 header/载荷/十六进制 |
| roundtrip | 解压→重压缩→比对，验证无损 |
| liveries | 列出玩家涂装 |
| export / import | 涂装包导出/导入 |
| thumb | 解码 burG/BCXT 纹理为 PNG |
| cars [--update] | 查看车型覆盖 / 从 forzacardb.top 更新 |
| telemetry | 监听 UDP，打印实时解析结果 |
| profiles | 列出存档配置与备份状态 |
| backup | 单槽位备份的创建/校验/恢复/导出 |
| check-update [--force] | 双源在线检查新版本（GitHub 主源 + Gitee 保底） |
| render <subcmd> | 3D 预览资产探测、车模导出、涂装解析与贴纸烘焙探针 |

---

## 9. 构建、测试与发布

~~~
dotnet build
dotnet test
dotnet publish src/FH6Manager.App/FH6Manager.App.csproj -c Release -r win-x64 \
  --self-contained true \
  -o "E:\软件\打包区\软件发行包\_构建输出\FH6Manager-1.1.1"
dotnet publish src/FH6Launcher/FH6Launcher.csproj -c Release -r win-x64 \
  --self-contained true -p:PublishSingleFile=true -p:PublishTrimmed=true \
  -o "E:\软件\打包区\软件发行包\_构建输出\launcher-1.1.1"
~~~

- 测试：265/265（Core）+ 94/94（Render）+ 130/130（App），共 489 项全部通过。
- 发布：程序为多文件自包含发布；根目录启动器是独立单文件裁剪 exe，负责启动 `程序/FH6Manager.exe`、转发参数并承担 `--apply-update` 原地热更新。
- 版本：1.1.1（正式发行版，由 `Directory.Build.props` 单一版本源控制）。
- 发布包结构见第 6 节；包内仅附带 `使用说明`，不再附带开发日志。

---

## 10. 扩展点

1. **新增 HUD 预设**：实现 IHudRenderer，在 HudPreset 注册，补一个设计尺寸与设置卡片。
2. **新增副 HUD**：新增 Settings/Frame/Renderer/Window 四件套，并在 HudService 生命周期中接入。
3. **新增 DRS 车辆**：编辑 data/drs-cars.json，无需改代码。
4. **新增车型数据字段**：扩展 CarCatalog/CarInfo，同步更新在线解析。
5. **新增存档格式**：在 Codecs/ 添加编解码器，保持 Core 无 UI 依赖。

---

## 11. 约束、风险与技术债

- **格式为实测 best-effort**：FH6 更新可能改变存档偏移或 ULID/头结构；需要重新校验。
- **HUD 在 WPF UI 线程渲染**：主窗口大量加载时可能影响 HUD 帧率；V1.0.1 已用缓存/帧跳过/合成节拍缓解，但未拆分独立 HUD 线程。
- **DRS 为推断**：不是游戏内部状态；名单/阈值变化需更新 JSON。
- **单文件启动成本**：首次启动解压运行时；exe 未签名，可能触发 SmartScreen。
- **写操作**：导入涂装、恢复备份会修改存档，操作前应关闭游戏并备份。
- **无云端账号系统**：只处理本机 PGS 存档与本地备份。

---

## 12. 关键文件责任表

| 文件 | 责任 |
|---|---|
| SaveLocator.cs / SaveScanner.cs | 存档发现、容器扫描、指纹依据 |
| ContainerName.cs / SaveContainer.cs | 容器命名解析与模型 |
| SaveHeader.cs | header best-effort 解析 |
| LiveryLibrary.cs / LiveryItem.cs | 涂装扫描与视图模型字段 |
| LiveryCodec.cs / LiveryLayers.cs | vlrc 编解码与层数 |
| LiveryArchive.cs | 涂装包读取/导入/导出 |
| TuningCodec.cs / TuningLibrary.cs | 调校只读解析 |
| BurGTexture.cs | burG/BC7 纹理解码 |
| BackupService.cs / BackupManifest.cs | 备份创建/校验/恢复 |
| CarCatalog.cs / CarTableUpdater.cs | 车型表合并与在线更新 |
| DrsCars.cs / DrsEvaluator.cs | DRS 名单与状态机 |
| TelemetryParser.cs / TelemetryListener.cs / TelemetryHub.cs | UDP 遥测 |
| HudService.cs | HUD 单例门面（转发到 HudRuntime） |
| HudRuntime.cs | 生命周期、启动/停止、帧判定与渲染触发 |
| HudTelemetryAdapter.cs | 遥测包 → HUD 帧（平滑 / DRS / G 值） |
| HudWindowManager.cs | 主/副窗口创建、显示、位置与置顶 |
| HudRenderLoop.cs | 渲染节拍与帧率节流 |
| HudPresetManager.cs | 预设切换与持久化 |
| HudFrameRenderer.cs | 位图复用与 Skia 绘制入口 |
| HudPreset.cs / Rendering/* | 预设注册与绘制 |
| HudWindow / 副窗口 | 透明置顶交互窗口 |
| MainWindow.xaml / Views/* | 外壳、页面与交互（窗口代码仅绑定与 UI 生命周期） |
| StartupCoordinator / DialogService | 启动流程、对话框与提示集中管理 |
| LiveryWorkflow / CarTableWorkflow | 涂装导入导出、车型表更新的应用服务 |
| ThumbnailLoader / ThumbnailBatchLoader / ThumbnailCacheWriter | 缩略图四层限流、零 WIC 解码、视口优先按需加载、单线程异步写盘 |
| CrashLogger / StartupDiagnostics | 全局崩溃日志落盘、启动阶段耗时与 30s UI 卡顿看门狗 |
| VirtualizingCenteredWrapPanel | 固定槽位虚拟化居中卡片面板（IScrollInfo + 容器回收） |
| SettingsStore.cs / ThemeManager.cs | 设置持久化与主题 |
| Livery3DService / Livery3DViewerWindow | 3D 涂装预览展厅生命周期、WebView2 宿主、引用计数缓存与视角记忆 |
| CarArchiveReader / ModelBinParser / LiveryPreviewBaker / CarModelCache | FH6 车模与宽体解析、轮毂卡钳对齐、GLB 合并导出、双平面贴纸烘焙 |
| UpdateCoordinator / UpdateCheckService / UpdateDownloadService / UpdateHandoffBuilder | GitHub/Gitee 双源在线检查、SHA-256 强校验下载与便携原地热更新 |

---

_文档随 V1.1.1 代码更新，架构图位于 docs/arch/。_
