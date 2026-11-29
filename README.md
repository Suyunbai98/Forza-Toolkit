# FH6 工具箱 V1.0.1

Forza Horizon 6 存档 / UGC / 遥测管理器。

当前版本：**V1.0.1**（仪表盘三预设 · 更多车辆信息 · 涂装/调校/备份）

## 启动

- 桌面快捷方式：**FH6 工具箱 V1.0.1**
- 或直接运行：`E:\软件\FH6Manager\dist\FH6Manager-1.0.1\FH6Manager.exe`（自包含发布，无需安装 .NET）
- 开发调试：`dotnet run --project src/FH6Manager.App`

## 快速开始

```bash
dotnet build
dotnet run --project src/FH6Manager.Cli -- locate
dotnet run --project src/FH6Manager.Cli -- scan
dotnet run --project src/FH6Manager.Cli -- scan --json --out _scan/scan.json
dotnet run --project src/FH6Manager.Cli -- dump Tuning_4198_20261019051009
dotnet run --project src/FH6Manager.Cli -- roundtrip
```

## 结构

- `src/FH6Manager.Core` — 无 UI 内核：存档定位、容器模型、编解码器、扫描器
- `src/FH6Manager.Cli` — 逆向/回归/导出用命令行
- `tests/FH6Manager.Core.Tests` — 单元测试

## 涂装库

规则（实测 + 需求确认）：

- 只收录目录名严格匹配 `Livery_<四位数车号>_<14 位时间戳>` 的容器
- **排除** `BaseLivery_*`（车漆基础层）与 `SoulBoundLivery_*`（账号绑定涂装）
- **车号以 `C_livery` 内 vlrc 头的编号为准**；目录名编号只作对照，不一致时界面标黄警告
- 名称/作者/描述来自容器内明文 `header`；缩略图直接用游戏生成的 `bigThumb.webp`（WPF 不支持 WebP，由 SkiaSharp 解码）

```bash
dotnet run --project src/FH6Manager.App                 # 图形界面
dotnet run --project src/FH6Manager.Cli -- liveries     # 命令行列表
dotnet run --project src/FH6Manager.Cli -- export _export   # 批量导出 .fh6livery
```

导出包（zip，只含一个涂装目录）：

```
Livery_2175_20261018175530/
  C_livery
  header
  bigThumb.webp
```

## 涂装导入 / 导出

- **导出**：单个（详情页）或批量（列表多选 → 批量导出），每个 zip 只包含一个 `Livery_四位数编号_时间戳/` 目录及其文件，不含说明、清单等任何额外内容
- **导入**：支持 **zip / 7z / rar / tar**（导出统一为 zip）；选择一个或多个压缩包 → 先读取校验（目录名格式、`C_livery` 可解析、`header` 存在、车号可读）→ 弹预览框 → 确认后写入
  - 全部失败：提示「未读取到涂装」并列出原因
  - 部分失败：预览成功的涂装，红色面板列出失败文件，其余可正常导入
- **写入**：解压到临时目录 → 解析校验 → 原子替换到 `ContainersRoot/<涂装目录>`；同名覆盖；游戏运行中阻止导入
- **批量导出**：`Ctrl/Shift` 多选卡片 → 批量导出 → 选择目录，每个涂装一个 zip

```bash
dotnet run --project src/FH6Manager.Cli -- export _export          # 导出全部
dotnet run --project src/FH6Manager.Cli -- export _export --only 2175
dotnet run --project src/FH6Manager.Cli -- import a.zip b.7z c.rar d.tar --dry-run
dotnet run --project src/FH6Manager.Cli -- import a.zip
```
## 备份中心

- **单槽位压缩包**：每个存档配置只保留最近一次备份 `<存档键>.zip`，再次备份覆盖（不再生成目录副本）。
- 压缩包结构（与手动备份一致，打开即见存档名）：
  ```
  u_2535452395643360_16D460/            ← 存档名（PGS 账号目录）
    342/ContainersRoot/…                ← 整份存档
    current                              ← 软链接占位（空目录）
    342.json / extended-342-manifest.json  ← 平台元数据
  恢复说明.txt
  manifest.json
  ```
- 流程：读源文件算 SHA-256（第一遍）→ 写 zip（第二遍）→
  从 zip 重新读取并校验哈希 → 原子替换旧 zip。校验失败保留旧备份。
- 体积实测：10 MB 存档 → 9.1 MB zip；71 MB 存档 → 57.2 MB zip。
- **恢复**：幂等镜像（备份里没有的容器会被删除），解压后逐文件比对哈希，必须与备份**逐字节一致**才报告成功；
  游戏运行时拒绝；恢复前自动生成 `<存档键>.prerestore.zip` 快照（下次成功备份后清理）。
- **导出**：`导出备份包` 按钮或 CLI 把 zip 复制到网盘/移动硬盘。

```bash
dotnet run --project src/FH6Manager.Cli -- profiles
dotnet run --project src/FH6Manager.Cli -- backup --profile <存档键>
dotnet run --project src/FH6Manager.Cli -- backup verify --profile <存档键>
dotnet run --project src/FH6Manager.Cli -- backup restore --profile <存档键> --yes
dotnet run --project src/FH6Manager.Cli -- backup export --profile <存档键> --out D:\backup\fh6.zip
```

## 调校库

顶栏「涂装 / 调校」切换模块，逻辑与涂装一致，**只读、不提供导入导出**。

- 收录规则：目录名严格匹配 `Tuning_<四位数车号>_<14 位时间戳>`
- **车号以 `Data` 文件内编号为准**（offset 2 的 int32），目录名编号只作对照，不一致标黄
- 名称 / 作者 / 描述 / 创建时间来自容器内明文 `header`
- 详情展示：作者、创建时间、下载时间、车号、数据版本
- 顶栏「车型」下拉框按车型筛选（显示该车型的涂装/调校数量）
- 缩略图用容器内 `Thumb.png`

缩略图：75% 是 WebP，25% 是游戏内部的 `burG` 纹理（`TXCB` + `TXCH` 头，BC7 编码 670×376）。
已实现解码（BC1-BC7 与部分未压缩格式），全部缩略图都能显示。调校参数的字段语义（弹簧/齿比/胎压等）
尚未逆向，当前只展示结构与原始字节。

## 车型表

两份数据源自动合并：**命名统一为「年份 车名」**（在线表来自 www.forzacardb.top，优先），本地表负责提供 model / version 字段；
本地独有车名会自动转成前缀年份（如 `Toyota 2000GT 69` → `1969 Toyota 2000GT`）。

| 文件 | 结构 | 条目 |
|---|---|---|
| `data/car_ids.json` | `{ "247": { model, name, version } }` | 968 |
| `data/cars-gitee.json` | `{ "_updated": …, "fh6": { "247": "1969 Toyota 2000GT" } }` | 690 |

合并后按游戏过滤：FH6 存档只用带 `FH6` 的条目（691 条），FH5 存档只用带 `FH5` 的条目。
`version` 字段是“游戏”列表（如 `FH5, FH6`），不是版本号。
界面上「更新车型」按钮会从 Gitee → GitHub → jsDelivr 依次尝试下载（校验 fh6 条目数 ≥ 600）。

在线更新（Gitee，自动跟随重定向）：

```bash
dotnet run --project src/FH6Manager.Cli -- cars            # 查看覆盖情况
dotnet run --project src/FH6Manager.Cli -- cars --update   # 下载最新 cars.json 到 data/
```

## 展示与排序（V0.3）

- 涂装详情：作者 / 创建时间 / **下载时间** / 车号 / **涂装层数**（不再显示载荷 section 信息）
- 调校详情：作者 / 创建时间 / **下载时间** / 车号 / 数据版本（不再显示结构统计和 Data 原始字节）
- 下载时间 = 容器目录名里的时间戳（≈ 游戏内下载/保存的本地时间）
- 两个板块都支持排序：**车型（默认）** / 下载时间（新→旧）/ 下载时间（旧→新）/ 标题 / 作者
- 车型排序与车型下拉筛选按**车名首字母**（忽略前缀年份），如 `1982 Lancia` 与 `1990 SUBARU` 按 L/S 比较
- 涂装层数：解压 `C_livery`，在 `gyvl` 体节后找到 `yrvl` 统计表，对最多 11 个截面计数求和

## 缩略图缓存

- 位置：**程序目录下** `cache\thumbs\`（例如 `dist\FH6Manager-0.3\cache\thumbs`）
- 键：源文件内容的 SHA-256 + 显示宽度；值为该尺寸的 PNG
- 程序目录不可写时**自动禁用**缓存，不会写到其它位置
- 上限 256 MB，超出后按最后访问时间清理到 200 MB
- 清空：直接删除 `cache` 文件夹即可（删了只会重新解码）
- 效果：348 张缩略图冷启动解码约 10s → 热启动约 6s（含界面与扫描），界面本身约 3s 可用，缩略图后台补齐

## 界面（V0.4）

- **左侧栏**：涂装库 / 调校库 / 备份 / 遥测（占位）/ 设置，版本号在左上角
- **中间**：UGC 卡片列表（搜索、车型筛选、排序）；右侧：选中条目的详情与操作
- **设置页**：主题（深色/浅色，立即生效并记忆到 `settings.json`）、更新车型表、缩略图缓存管理（查看/打开/清空）、备份目录、版本与路径信息
- 主题通过 `Themes/Dark.xaml` / `Themes/Light.xaml` 资源字典切换，全部颜色走 `DynamicResource`

## 列表缩放与大图（V0.5）

- 涂装库 / 调校库工具栏有缩放滑杆：**25% – 150%**（默认 **85%**，一屏三列），只影响卡片列表，详情栏固定
- 详情栏宽度收窄到 **350**，中间列表按行**整体居中**（自定义 CenteredWrapPanel），100% 两列、75% 三列时左右留白对称
- 涂装详情新增「查看大图」：支持**滚轮缩放**（5% – 800%）、拖拽平移、适应窗口、1:1、Esc 关闭

## HUD 悬浮窗（V0.9.2）

- 置顶、透明、点击穿透的独立窗口，仅覆盖无边框窗口化游戏
- 数据源：游戏 Data Out UDP（默认 5300），解析器在 Core，60 Hz 渲染（可切 30）
- 主 HUD 预设「竞速经典」：450 × 140，转速刻度白→红渐变，详见 [docs/HUD-PRESET-01.md](docs/HUD-PRESET-01.md)
- 主 HUD 预设「详实信息」：580 × 210，单一科幻转速条 + 功率/扭矩/增压/踏板，底板透明度可调，详见 [docs/HUD-PRESET-02.md](docs/HUD-PRESET-02.md)
- 主 HUD 预设「F1经典」：520 × 520，圆形仪表 + 规则推断 DRS 灯，详见 [docs/HUD-PRESET-03.md](docs/HUD-PRESET-03.md)
- 副 HUD「G 值表」：220 × 290 独立悬浮窗（跟随主 HUD），实时/最大 G、可调颜色/轨迹/透明度
- 副 HUD「四轮信息」：220 × 230，四轮胎温 + 打滑百分比，°C/°F 可切换
- 副 HUD「悬挂信息」：190 × 160，四轮悬挂行程百分比，详见 [docs/HUD-GFORCE.md](docs/HUD-GFORCE.md)
- 每个预设**独立保存位置、缩放、透明度、底板透明度**，切换预设时自动套用
- EMA 平滑可调：油门/刹车、转速、G 值三项独立设置，直接输入 0–1（0 关闭平滑）
- 预览模式：直接拉起真实悬浮窗调整，**无遥测数据时也会显示**（便于摆位/缩放）
- 遥测页：启动/停止、缩放、底板透明度、HUD 效果预览、主 HUD 预设卡片（可点击切换）、副 HUD 占位
- 设置 → HUD：IP、端口、帧率、功率单位、速度单位、透明度、非比赛常驻、热键、编辑触发（长按/点击切换）
- 默认热键：F8 显示/隐藏、F9 编辑模式（长按进入，松手退出；可改为点击切换），均可自定义
- 默认位置：屏幕底部居中
- 渲染：WPF 透明窗 + SkiaSharp CPU 绘制到 WriteableBitmap；数值无变化时跳过绘制
- 独占全屏模式下无法覆盖（需要切到无边框窗口化）


## 发布包结构（V1.0.1）

```text
FH6工具箱-V1.0.1/
  启动 FH6 工具箱.bat      # 唯一入口
  程序/FH6Manager.exe      # 单文件自包含，无需安装 .NET
  数据/                    # 车型表 + DRS 名单
  文档/                    # 使用说明 + 全版本开发日志
```

单文件发布已包含 .NET 运行库，整体文件数量大幅精简。
