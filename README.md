# FH6 Manager

Forza Horizon 6 存档 / UGC / 遥测管理器。

当前里程碑：**M2 — 涂装库 + 多存档选择 + 单槽位备份**。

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

导出包 `.fh6livery`（zip）：

```
meta.json       车号/标题/作者/时间/校验和/导出时间
C_livery.bin    原始信封字节（导入时直接复制，无需重编码）
header.bin      原始 header 字节
preview.webp    游戏缩略图（可选）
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
