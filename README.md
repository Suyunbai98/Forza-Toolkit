# FH6 Manager

Forza Horizon 6 存档 / UGC / 遥测管理器。

当前里程碑：**M0 — 只读扫描与格式验证**。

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
