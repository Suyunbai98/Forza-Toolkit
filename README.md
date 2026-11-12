# FH6 Manager

Forza Horizon 6 存档 / UGC / 遥测管理器。

当前里程碑：**M1 — 涂装库（查看 / 搜索 / 导出）**。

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
