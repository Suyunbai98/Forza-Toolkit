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

- **单槽位**：每个存档配置只保留最近一次备份，新备份通过“暂存 → 全量 SHA-256 校验 → 原子替换”覆盖旧备份；
  新备份校验通过前旧备份不会被删除，失败自动回滚。
- 备份位置：`我的文档\FH6Manager\Backups\<存档键>\`（本机文档目录被重定向到 D 盘，实际为 `D:\严锴\FH6Manager\Backups`）。
- 内容：`files/`（ContainersRoot 全量镜像）+ `manifest.json`（逐文件哈希 + 指纹）+ `platform/`（平台 JSON 诊断副本）+ `README-恢复说明.txt`。
- **恢复**：游戏运行时拒绝执行；恢复前自动把当前状态快照到 `<存档键>.prerestore`（下次成功备份后清理）；
  恢复采用镜像模式（多余文件会被删除），完成后再逐文件校验。
- **多存档**：主界面右上角下拉框列出本机所有 Xbox 账号存档（存档版本 / 大小 / 容器数），切换后涂装库与备份目标同步切换。

```bash
dotnet run --project src/FH6Manager.Cli -- profiles
dotnet run --project src/FH6Manager.Cli -- backup --profile <存档键>
dotnet run --project src/FH6Manager.Cli -- backup verify --profile <存档键>
dotnet run --project src/FH6Manager.Cli -- backup restore --profile <存档键> --yes
```
