# FH6 工具箱 · 全版本开发日志

- **最新版本**：V1.1.1
- **整理日期**：2027-01-01
- **平台**：Windows 10/11 x64 / .NET 10 / WPF + SkiaSharp + WebView2 (Three.js)
- **定位**：Forza Horizon 6 存档、涂装（含 3D 预览）、调校、备份、在线更新与遥测工具箱

---

## 1. 项目与技术架构

| 项目 | 作用 |
|---|---|
| FH6Manager.Core | 存档定位、容器解析、涂装/调校读取、备份、车型表、UDP 遥测、DRS 规则、双源在线更新 |
| FH6Manager.Render | 独立 3D 车模与涂装贴纸烘焙引擎（游戏目录发现、ModelBin/车模 ZIP 解析、轮毂/卡钳对齐、双平面贴纸烘焙、GLB 导出与磁盘缓存） |
| FH6Manager.App | WPF 桌面端：涂装库（含 WebView2/Three.js 3D 预览展厅）、调校库、备份、遥测 HUD、OBS 浏览器源、设置与原地热更新 |
| FH6Manager.Cli | 命令行：定位、扫描、导出、回放、车型表更新、在线检查更新与 3D 渲染探针 |
| FH6Manager.Core.Tests / Render.Tests / App.Tests | xUnit 自动化测试，V1.1.1 共 489 项（Core 265 + Render 94 + App 130） |

HUD 使用透明置顶 WPF 窗口 + SkiaSharp CPU 渲染；多个悬浮窗共享同一个 UDP 监听器。

---

## 2. 版本历史总览

| 版本 | 主要变化 |
|---|---|
| V0.1 | 涂装库导入/导出、调校库、多账号存档、单槽位 ZIP 备份 |
| V0.2 | BC7 / TXCB 缩略图解码，车辆筛选 |
| V0.3 | 下载时间、涂装层数、排序，在线车型表更新，游戏区分 |
| V0.4 | 左侧边栏、页面导航、深色/浅色主题、设置页 |
| V0.5 | 列表缩放 25%–150%，详情栏收窄，大图查看器缩放 |
| V0.6 | 详情栏宽度 350，卡片行居中，卡片级缩放 |
| V0.7 | 默认缩放 85%，详情操作按钮统一 2×2 |
| V0.8 | 调校列表改用居中换行面板 |
| V0.9 | 按车名首字母排序/筛选，忽略年份前缀 |
| V0.9.1 | 阶段发布与打包 |
| V0.9.2 | UDP 遥测解析，主 HUD「竞速经典」，HUD 预览与设置 |
| V0.9.3 | F1 经典预设、每预设独立设置、DRS、G 值表、四轮信息、悬挂信息、实时预览、品牌改名 |
| V1.0 | 首个正式版：三套仪表盘、三个副 HUD、品牌/图标、居中布局、输入框修复、发布打包 |
| V1.0.1 | EMA 手动输入、DRS 取消油门条件、自定义标题栏、底板透明度重绘修复、车型表新源、单文件精简打包 |
| V1.0.2 | 备份恢复安全加固：清单结构、路径与 ZIP 条目校验，账号/版本关联检查 |
| V1.0.3 | 发布方式改为多文件 + 根目录 exe 启动器；涂装导入路径边界校验；备份恢复事务化回滚 |
| V1.0.4 | 设置改回软件目录（不写 C 盘）；依赖版本集中管理；CI 与 Windows 发布校验 |
| V1.0.5 | 备份恢复实时检测与字节上限；遥测 NaN 防护/EMA 归一化/现代F1 改名；P0-P2 稳定性与性能打磨 |
| V1.0.6 | HUD 零拷贝直绘/静态图层缓存/帧值量化与副窗降频；备份单遍流式哈希与分级压缩；缩略图元数据热缓存与冷解码减拷贝 |
| V1.0.7 | 涂装导入审查：任意层外层目录/垃圾过滤/嵌套递归解包/ImportMany 单遍扫描；预览覆盖与重复项勾选；防重入与游戏进程复核 |
| V1.0.8 | 游戏内涂装定位与已喷涂检测（多账号分桶 + 正向锚点双 GUID）；OBS 浏览器源；便携化存储写回软件目录；全量安全与交互加固 |
| V1.0.9 | 首次启动缩略图限流、列表虚拟化与整机卡死综合治理；全局 UI 重构（可折叠侧边栏/品牌筛选/DWM 质感）；预设 04「流光弧影」重构回归；OBS 无损 PNG 与 1×/2×/3× 清晰度 |
| V1.1.0 | 独立 3D 涂装预览展厅（WebView2 + Three.js PBR/PMREM、轮毂卡钳物理对齐、宽体切换、双平面贴纸烘焙、热切换/渐进加载/封面抓拍）；双源在线检查与便携原地热更新（GitHub 主源 + Gitee 保底 + SHA-256 强制校验）；V1.0.10 级并发安全与性能深度加固；涂装卡片双击自定义与容器名快捷链接；发行包精简不再附带开发日志 |
| V1.1.1 | V1.1.0 全面审查与合并修复专项（Batch A–D）：P0 解析深度/溢出/OOM 防线、热更新 HTTPS 白名单/重定向校验与防变砖 `APPLYING` 事务标记、WebView2 沙盒锁死、更新与缩略图缓存并发竞态治理、`FH6Manager.Render` 全链路共享读、烘焙 `Alpha8` 省 4× 内存与 GLB 指纹升 `v13|`、巨型类 `CarArchiveReader`/`ModelBinParser` 拆分与句柄/死代码清理 |

---

## 3. 各版本开发摘要

### V0.1

- 建立 WPF 工程与核心解析层。
- 涂装库：导入、导出、预览。
- 调校库：只读查看。
- 多账号存档自动识别；备份为单槽位 ZIP。

### V0.2

- 实现 BC7 压缩纹理解码，生成涂装缩略图。
- 增加车辆筛选。

### V0.3

- 显示下载时间、涂装层数。
- 排序、在线车型表更新、游戏区分（FH5/FH6）。

### V0.4

- 左侧边栏与页面式导航。
- 深色/浅色主题。
- 设置页集中管理。

### V0.5

- 列表缩放 25%–150%。
- 详情栏收窄，大图查看器支持滚轮缩放。

### V0.6

- 详情栏固定 350。
- 卡片行居中，卡片级缩放。

### V0.7

- 默认缩放 85%。
- 详情操作按钮统一为 2×2。

### V0.8

- 调校列表使用居中换行面板。

### V0.9

- 车名首字母排序/筛选，忽略年份前缀。

### V0.9.1

- 阶段版本发布与打包。

### V0.9.2

- 实现 FH6 324 字节 UDP 遥测解析。
- 主 HUD「竞速经典」：速度、挡位、转速、踏板。
- HUD 预览、缩放、透明度、热键与设置。

### V0.9.3

- 「详实信息」预设：功率/扭矩/增压/踏板。
- 「F1经典」预设：圆形仪表、弧形油门/刹车、DRS。
- 每预设独立位置、缩放、透明度、底板透明度。
- G 值表、四轮信息、悬挂信息三个副 HUD。
- 实时预览模式与品牌改名。

### V1.0

- 首个正式版，版本号统一为 1.0.0。
- 品牌统一为「FH6 工具箱」，嵌入自定义图标。
- 三套仪表盘 + 三个副 HUD 完成。
- 预览模式、居中页面、输入框裁切修复。
- 发布软件包、源码包、开发日志。

### V1.0.1

- EMA 平滑改为手动输入 0–1，0 表示关闭平滑。
- F1 DRS 取消油门开度检测，仅保留车辆/速度/刹车规则。
- 自定义深色标题栏，统一最小化/最大化/关闭样式。
- 修复底板透明度调整后不重绘的问题。
- 在线车型表切换到 www.forzacardb.top。
- 单文件自包含发布，目录重组为 程序/数据/文档 + 根目录启动入口。

### V1.0.2

- 备份恢复前新增完整校验：schema、ProfileKey、VersionFolder、文件数、总大小、指纹与 SHA-256 格式。
- 拒绝绝对路径、空路径段、`.` / `..`、非法字符、保留设备名与重复规范化路径。
- 统一分隔符后用 `Path.GetFullPath` 解析目标，并以带分隔符的根做边界比较；ZIP 条目与清单逐一对应，拒绝重复、缺失、未声明与大小不一致的条目。
- 恢复前核对 ProfileKey、账号与存档格式版本，避免把其他账号/版本的备份写入当前存档。
- 新增 `BackupValidationTests` 44 项，测试总数 66 → 110。

### V1.0.3

- 软件发行包不再使用单文件发布：程序目录改为多文件自包含，根目录改为独立 exe 启动器（转发参数到 程序/FH6Manager.exe）。
- 涂装导入改为可回滚替换；归档条目路径改用 `Path.GetRelativePath` 判断包含关系，并拒绝符号链接/特殊条目。
- 备份恢复改为「暂存目录全量校验 → 事务式替换 → 失败回滚」，结果区分完全成功 / 已回滚 / 回滚失败。
- 测试总数 110 → 121。

### V1.0.4

- 设置文件从 %APPDATA% 迁回软件自身目录（与 FH6Manager.exe 同目录），遵守“不往 C 盘存储数据”的规则；旧设置首次启动自动迁回。
- 保存保持原子写入（临时文件 + Flush + 替换）、保留 .bak 与损坏文件 .corrupt 备份，失败原因显示在状态栏/设置页。
- 依赖版本集中到 `Directory.Packages.props`，App 与 CLI 的 SkiaSharp 统一为 3.119.0。
- 新增 `scripts/verify-windows.ps1` 与 Windows CI 工作流，覆盖构建、测试、CLI 冒烟、多文件发布与启动器发布。
- 测试：Core 124 + App 19。

### V1.0.5

- 涂装导入兼容流式 ZIP（data descriptor，本地头 Size=0）的文件大小校验。
- 备份恢复：入口/快照前/写盘前实时检测游戏进程（可注入探测）；Process 句柄释放；回滚救援目录不再被自动清理。
- 资源上限：涂装预览/导入单条目 32MB、累计 128MB；zlib 解压限流；备份按清单字节数限流解压。
- 遥测：非有限浮点归零；EMA 按 60Hz 基准用 dt 归一化；MAX G 仅比赛中有限且 <15G 时更新。
- HUD：Gear 0 比赛中显示 R；G 值轨迹静止可淡出；多显示器位置约束；统一单次快照采样并累加渲染耗时；DRS 查询缓存；Skia 渲染器可释放；监听器生命周期与热键定时器修复。
- 其它：RacingStrip 复用字体/颜色；ThumbnailCache 初始化顺序；车型表写入 LocalAppData 原子更新并优先加载；动态扫描所有固定磁盘；HttpClient 复用与 20MB 响应上限。
- 预设 03「F1经典」更名为「现代F1」。
- 测试：Core 149 + App 29。

### V1.0.6

- 修复 HUD 预乘 Alpha 显示错误：Skia Premul 输出对应 WPF Pbgra32（主/副 HUD、预览、缩略图全部统一）。
- 复审收尾：Stop 时不再误报 ListenFailed；HudRuntime.Dispose 先停渲染循环，HudPreset.DisposeAll 独立于局部 Dispose；LiveryArchive.Read 按动态剩余配额限流。
- HUD：HudSurface 直接绑定 WriteableBitmap.BackBuffer 零拷贝绘制；现代F1/详实信息/GForce 静态图层离屏缓存；帧值按显示精度量化（RPM/油门/刹车/G/胎温/滑移/悬挂）；四轮与悬挂副窗独立降频 30Hz。
- 备份：单遍流式读取同时写入 ZIP 并计算 SHA-256；C_livery/图片/归档 NoCompression，其余 Fastest。
- 缩略图：元数据键（路径哈希+大小+修改时间+maxWidth）+ BitmapImage 热加载；损坏缓存自动重建；BurG 解码复用 ThreadLocal<BcDecoder> 并用 SKImage.FromPixelCopy 减拷贝。
- 测试：Core 151 + App 33。

### V1.0.7

- 涂装导入审查修复：CLI 导入失败不再恒返回 0；MainWindow 导入/导出增加防重入锁；Import 入口与写盘前复核游戏进程（可注入 probe）；预览窗关闭取消缩略图解码。
- 支持任意层外层目录（定位 Livery_* 段）、__MACOSX/.DS_Store/Thumbs.db/desktop.ini 静默过滤、根目录散落文件明确报错。
- 嵌套压缩包递归解包（zip/7z/rar/tar，最多 3 层 / 100 个子包），全局共享 256MB 配额；单子包损坏/加密/非法不影响兄弟子包；非法路径与符号链接仍拒绝。
- 新增 ImportMany：按 (ArchivePath, NestedArchiveChain) 分组，每归档单遍扫描分流到临时目录，逐项校验/复核/原子替换，失败隔离清理；UI/CLI 导入均接入。
- 预览：已有涂装显示“将覆盖已有涂装”，重复目录标记并默认每组仅选第一项；每项复选框、确认按钮动态显示数量与覆盖数；CLI 按 FolderName 去重并警告保留/跳过的来源。
- P2：LiveryWorkflow 按存档游戏版本加载车表；移除 Read 未用 catalog 参数；thumbRelative 判空后再查 blobs。
- 含 V1.0.6 发布后修复：现代F1 THROTTLE/BRAKE 改叠加上层修复被进度弧遮挡；ThumbnailLoader IgnoreImageCache；HudSurface 泛型状态静态 lambda 消除闭包。
- 测试：Core 165 + App 37。

### V1.0.8

- 阶段一 · 游戏内定位：InGameLiveryLayout（2/3 行、官赠偏移、首尾环绕最短路径、ScanQuick）；InGameNavigator（SendInput 扫描码 + 客户区停靠 + 重扫/UIPI 提权识别/前台/逐键焦点鼠标取消/节奏缓冲六护栏）；卡片位置角标、详情位置/路径、游戏内顺序排序。
- 阶段一 · 已喷涂检测：正向锚点（`01 02 ... u32 carId`）同时提取分享 GUID #1 与本地内容 GUID #2 → 26 位 Crockford Base32 候选 Token；共享读写锁解析 CacheThumbnails/.manifest（第一表 v2 物化表 + 第二表多账号 XUID 分桶注册表，按账号隔离分桶并严格隔离表 3 LRU）；三态 IsApplied + 仅已喷涂/仅未喷涂筛选 + 2.5s 签名轮询。
- 阶段二 · OBS 浏览器源：仅 127.0.0.1 的 TcpListener + 手写 HTTP/WebSocket（/hud /gforce /tire /suspension，无新依赖）；Ping-Pong 双缓冲后台节流 WebP 编码 + 隐藏清屏帧必达 + 前端单槽最新帧邮箱 + 单连接写锁 + Epoch 补发 + Origin 校验与连接上限。
- 阶段二 · 交互与存储加固：涂装库详情「定位到游戏」替换「复制名称」；在线车型表与默认备份目录统一写回软件目录（`数据/`、`备份/`，兼容旧版迁移）；F8 主副窗同步隐藏/恢复、F9 隐藏态防隐形挡鼠标、四轮渲染画笔污染修复、深色主题全局 CheckBox/ComboBox 修复与滑块防抖落盘；Core 编解码/备份重解析点/导入配额全面加固。
- 预设 04「流光弧影」前端入口暂已切断（保留 `AeroCurveRenderer` 源码待重构），发行版提供「竞速经典 / 详实信息 / 现代F1」三套主 HUD 预设。
- 测试：Core 192 + App 56。

### V1.0.9

- 首次启动卡顿与整机卡死深度治理：
  - 缩略图四层防线与零 WIC 管线：`ThumbnailLoader` 与 `BurGTexture` 强制 32 MB 体积上限与 `SKCodec`/burG 头尺寸校验（4096/16 MP，大图 8192/33 MP），全局统一限流（≤4 核 1 路、多核 2~3 路）；冷解码彻底取消主路径同步 PNG 编码与 WIC 重读，直接内存直出冻结 `BitmapSource` 并交由有界 64 容量单线程低优先级 `ThumbnailCacheWriter` 异步落盘（砍掉 65.9% 冷启动开销并消除多线程 `.tmp → Move` 杀软风暴）；热缓存亦走 `File.ReadAllBytes` + Skia 解码，全程零文件锁、零后台 WIC/COM 隐患；`ImageViewerWindow` 改为 `Loaded` 异步有界加载并在关闭时释放。
  - 列表虚拟化与单次刷新：新增固定槽位 `VirtualizingCenteredWrapPanel`（`VirtualizingPanel + IScrollInfo` + 容器回收），1200+ 涂装仅实例化 ~20 个可视容器；卡片模板消除 `LayoutTransform` 与全部 `RelativeSource` 向上遍历；新增 `BulkObservableCollection` 将涂装/调校启动挂载合并为 1 次 `Reset`，`.manifest` 2.5s 轮询在「喷涂: 全部」态不再触发 `View.Refresh()`；新增 `ThumbnailViewportLoader` 按真实 `View` 顺序视口优先按需解码并带大库软回收，`ThumbnailBatchLoader` 透传 `CancellationToken` 防阻塞挂起。
  - 渲染兼容与无崩溃诊断：新增 WPF 软渲染兼容模式（`--software` / `FH6_SOFTWARE_RENDER=1` / 设置页开关）与可选 `--native-chrome` 诊断回退，DWM 圆角/暗色属性按 OS Build 守卫；新增 `CrashLogger`（`logs/crash.log`，2 MB 轮转）与 `StartupDiagnostics`（`logs/startup.log`，256 KB 轮转 + 启动前 30s UI 卡死看门狗，不含个人路径与账号）。
  - 扫描与启动减负：`LiveryLibrary.Scan` 默认 `ParseHeader` 跳过段标签扫描（提速 2.65×，CLI 保留 `parseSections: true`）；`SettingsView` 延迟至首次可见再刷新并异步统计缓存；`SaveProfiles.Measure` 跳过重解析点并限制递归深度。
- UI 视觉与交互重构：新增可平滑折叠侧边栏与折叠态顶栏品牌徽标、Windows 11 DWM 原生圆角与暗色标题栏适配、深浅双主题配色与控件样式精修、搜索框一键清空按钮、紧凑涂装角标开关，以及 `CarNameKey.ExtractBrand` 规范化多词品牌分组筛选（涂装库与调校库同步支持）。
- 预设 04「流光弧影」重构完成并重新连通前端入口与 CLI `--preset 4/流光弧影/aero-curve`：620×124 超透挡风玻璃舱罩、38 格自适应转速弧轨（25 直轨 + 13 尾翼）、2.5D 错位阴影与克制微光层，嵌入 Barlow Condensed 字体与前导零车速槽。
- OBS 浏览器源画质升级：编码切换为极速无损 PNG（零 YUV 4:2:0 色度串扰），新增 `1× / 2× (默认超清) / 3× (4K)` 清晰度倍率（`ObsScale`）与 `minRenderScale` 直接高倍矢量渲染，页面与测试同步更新。
- 测试：Core 195 + App 110（共 305 项全部通过）。

### V1.1.0

- **3D 涂装预览展厅（`FH6Manager.Render` + WebView2 / Three.js）**：
  - 新增纯只读游戏资产发现与解析引擎：自动探测 Steam/Xbox *Forza Horizon 6* 安装目录（支持设置页手动指定），解析本地车模 ZIP、`ModelBin` 网格材质与贴纸矢量库（`VinylMeshLibrary`），新增 `data/car_wheel_specs.json` 轮距与姿态规格表。
  - **轮毂、刹车盘与卡钳物理对齐**：先装配四角轮毂再复用单角 `(SignX, Dx, Dy)` 同步对齐制动盘与卡钳，新增轮辐内缩防穿模约束（`ClampCaliperInsideRimSpokes`）、底盘基准高度防护（兼顾低趴超跑与高底盘越野车）、轮拱顶部最小间隙保护与轴底找平；支持原厂车身与宽体套件实时切换。
  - **PBR 材质与展厅光照升级**：细分 `RimLip` / `RimInner` / `BrakeRotor` / `BrakeCaliper` 材质角色并保护 `BodyPaint` / `BodyLivery` / `Badge` 不被误覆写；升级暗底高反差棚拍 PMREM 环境贴图、轮毂物理材质与径向外向 AO 着色器、全局共享程序化制动盘拉丝纹理、卡钳清漆与轮胎光泽。
  - **高性能双平面贴纸烘焙与 GLB 管线**：支持 `1024 极速 / 2048 默认 / 4096 高清` 分辨率、多角度视角预设（展厅 3/4 / 前 / 后 / 左 / 右 / 顶）与车型视角记忆、670×376 PNG 一键抓拍封面；引入同车型热切换（跳过 GLB 重载与相机重置）、两阶段渐进式首显（先亮底漆车模再热替换贴纸）、静态子网格按材质合并、单飞锁 `CarModelCache`（指纹升级至 `v13|`）、空平面短路、区域遮罩 LRU 缓存与零拷贝写入（带 `RowBytes` 步幅对齐与 `NotifyPixelsChanged`）、Skia `SKPath` 串行烘焙线程安全保障、引用计数资源租借、WebGL 全槽位显存释放及 0 FPS 空闲按需渲染。
- **双源在线检查与纯便携无锁热更新（`FH6Manager.Core.Updates` + `UpdateCoordinator` + `FH6Launcher`）**：
  - 支持启动延迟自动检查与设置页手动检查（GitHub Releases 主源 + Gitee 保底，ETag 增量缓存与限流容错），新增 CLI `check-update` 与 `render` 子命令。
  - 强安全三道防线：强制校验 `SHA256SUMS.txt`、校验 ZIP 魔数与停滞超时、拦截登录墙与 Zip-Slip / 符号链接；暂存与更新器严格留在软件根目录 `.update/`（绝不回退 C 盘、不弹 UAC）。
  - 根目录轻量单文件启动器 `启动 FH6 工具箱.exe` 升级支持 `--apply-update` 原地原子替换，等待主进程退出后替换文件并自动拉起新版本，失败自动回滚并保留救援快照。
- **核心稳定性、并发安全与性能深度加固（整合原 V1.0.10 工程方案）**：
  - **并发与崩溃治理**：`SettingsFile.Save` 增加排他写入锁；`ObsStreamServer` / `ObsFramePusher` 消除断开取消竞态与同步原语释放竞态；`ThumbnailViewportLoader` 缓存令牌并加锁保护 worker 启动；补齐 `MainWindow` 与 `SettingsView` 所有 `async void` 异常兜底；`BackupService` 增补 `ContainersRoot` 自身重解析点校验与游戏运行态守护（`allowWhileRunning`）；`InGameNavigator` 实现鼠标停靠 Fail-Closed 与非 UI 线程重扫；`LiveryArchive` 新增总条目上限 `MaxTotalEntries = 5000`。
  - **内存、渲染与 IO 优化**：`AeroCurveRenderer` 修复 5 处 `SKMaskFilter` 泄漏并拆分为主文件 / 静态层 / 几何三文件；`ThumbnailViewportLoader` 引入 `_flushSignal` 实现空闲零唤醒；`ThumbnailLoader` 改用 `SKCodec.Create` + `GetScaledDimensions` 降采样直出；`HudSurface` 离屏跳过 `AddDirtyRect`；`ObsFramePusher` 复用编码流缓冲区；`BackupService` 限制顶层 JSON 复制 4 MB 并在 `BackupView` 增加 `.fh6restore-*.rollback` 残余回滚提醒横幅；所有 `explorer.exe` 调用统一改为 `UseShellExecute = false` + `ArgumentList`。
- **交互细节打磨与打包精简**：
  - 涂装卡片支持左键双击快捷操作，设置页新增「双击涂装卡片」偏好（默认「查看大图」，可切换「3D 预览」）。
  - 涂装库与调校库右侧详情栏底部容器名改为可点击的文件夹快捷链接，涂装操作按钮精简为整齐的 2×2 布局（「查看大图 / 3D 预览 / 定位到游戏 / 导出涂装包」）。
  - 3D 预览窗口顶栏简化标题显示并修正俯视图朝向。
  - 版本号集中由根目录 `Directory.Build.props` 统一管理为 `1.1.0`；发行包改用规范英文包名 `Forza-Toolkit-v1.1.0-win-x64.zip` 并随包生成 UTF-8 无 BOM `SHA256SUMS.txt`；**自 V1.1.0 起发行包内不再附带开发日志**（仅保留面向用户的使用说明）。
- 测试：Core 246 + Render 89 + App 121（共 456 项全部通过）。

### V1.1.1

- **Batch A（P0 崩溃/OOM 封堵与安全防变砖红线）**：
  - `LiveryDetailParser` 增加最大嵌套深度 `MaxGroupDepth = 64`、64 位 `artworkSize` 偏移防溢出与非有限变换节点安全跳过；`GrubContainer.Parse` 增加单 blob（512）与全局（500,000）元数据总量上限防 OOM。
  - 在线更新加固：`UpdateHandoffBuilder.IsAllowedExternalUrl` / `IsAllowedDownloadUrl` 强校验 HTTPS 白名单与路径边界，`UpdateDownloadService` 禁用自动重定向并逐跳重检（防降级与 SSRF），`ExtractZipSafely` 还原 ZIP 条目时间戳；`UpdateApplier` 新增 `.update\APPLYING` 持久化事务标记、`程序/FH6Manager.exe` 入口校验、软链接跳过、`WaitForProcessExit` Fail-Closed、`WaitForFileUnlock` 纳入 `UnauthorizedAccessException` 重试、`Rollback` 退避重试，同时保留较新的用户 `cars-gitee.json` 与 `car_wheel_specs.json`。
  - `BackupService.Restore` 隔离 `progress` 回调异常确保事务回滚必达；`BackupView.AppendLog` 改用 `BeginInvoke` + 关闭态守卫；WebView2 沙盒锁死外部导航/拖拽/弹窗/快捷键与非 HTTPS 请求，封面抓拍 dataUrl 限流 16 MB。
- **Batch B（并发竞态、共享读与显存防漏）**：
  - `UpdateCoordinator` 消除 CTS 跨线程 `Dispose` 竞态（由任务 `finally` 单一回收），新增检查互斥锁与状态代数防慢返回覆盖；`SettingsView` 更新/清空按钮补齐异常日志兜底。
  - `ThumbnailCache` 增加 60 秒节流持续容量裁剪与逐文件容错；`ThumbnailCacheWriter` 引入代际号与 `ClearAsync()` 串行清空，彻底消除边滚动边清空缓存竞态。
  - 新增 `SharedFileAccess` 统一 `FH6Manager.Render` / CLI / 3D 窗全链路共享只读（`FileShare.ReadWrite | FileShare.Delete`）；`CarAssetIndex` 线程安全化；`ModelBinParser` 补齐索引 stride/越界/重复 `MatI` 防线与多 `.materialbin` 优先级判定（`carpaint_secondary` 排除 `badge/emblem/grille`）；`CarArchiveReader` 增补 96 MB Zip-Bomb 限流、大刹车盘 `Math.Clamp` 防崩溃与 XML DTD 禁用；`VinylMeshLibrary` 移除冗余 `SKBitmap` 砍半非托管显存并防构造异常句柄泄漏；3D 窗补齐 WebView2 失败短路、进程级渲染代数与 `?v=` 缓存穿透及 `viewer.js` GLB 失败纹理回收。
- **Batch C（正确性、内存治理与细节收口）**：
  - 更新源 Provider 增加 2 MB 限流、HTTPS 终态校验、标签预发布过滤；`AppVersion` 严格遵循 SemVer 2.0.0（拒前导零与非法 `BuildMetadata`）；`UpdateCheckService` 防时钟回拨永久禁检。
  - `LiveryPreviewBaker` 遮罩改用 `Alpha8`（省 4× 内存）并预扁平化 11 分区；`MeshExporters` 校验负 UV / 空场景、零拷贝写入 BIN 并为玻璃补齐 `alphaMode = "BLEND"`；`CarModelCache` 指纹升级至 `v13|` 并增加 1.5 GB 磁盘 LRU 上限；`Livery3DService` 锁外打开贴纸库、相机记忆防抖落盘与 `InvalidateCarCatalog()` 联动；`viewer.js` 补齐 `webglcontextrestored`、空包围盒、`resize` 与 `captureCover` `try/finally`；`MainWindow.xaml` 长容器名 `ToolTip` 补齐完整路径提示；`ThumbnailLoader` 修正 `burG` 直通 Alpha 预乘。
- **Batch D（架构重构与技术债清理）**：
  - `CarArchiveReader` 按职责拆分为 4 个局部类文件（核心装配 / `WheelBrakeAlignment` / `BadgeCompositor` / `XmlAndIo`），`ModelBinParser` 拆分为 2 个局部类文件（结构解析 / `MaterialClassifier`）；删除死方法 `ClampCaliperInsideRimSpokes` 与 `CarAssetIndex.BuildOrLoadCache`；全仓 `Process.Start` 统一 `using` 释放进程句柄。
- 测试：Core 265 + Render 94 + App 130（共 489 项全部通过）。

---

## 4. V1.0.1 打包结构

```text
FH6工具箱-V1.0.1/
  启动 FH6 工具箱.bat
  程序/
    FH6Manager.exe
  数据/
    car_ids.json
    cars-gitee.json
    drs-cars.json
  文档/
    使用说明 + 开发日志
```

- 程序为单文件自包含，已包含 .NET 运行库，文件数量大幅减少。
- 数据与文档分类存放，根目录只保留一个启动入口。

---

## 5. 验证与已知限制

- 单元测试：V1.1.1 Core 265/265、Render 94/94、App 130/130（共 489 项全部通过）。
- 单文件发布在「程序/数据」分离结构下实测可启动，车型表 691 条。
- 已知限制：
  1. DRS 为遥测推断，不是游戏内部标志。
  2. 打滑百分比取 TireSlipRatio，不代表磨损。
  3. 悬挂为归一化行程百分比。
  4. 遥测需游戏开启 Data Out。
  5. 备份/恢复建议关闭游戏。

---

## 6. V1.0.1 发布物

- 软件本体：FH6工具箱-V1.0.1-win-x64.zip
- 源码：FH6工具箱-V1.0.1-source.zip
- 使用说明：FH6工具箱-使用说明-V1.0.1.md / .docx
- 开发日志：FH6工具箱-开发日志-全版本-V1.0.1.md / .docx
