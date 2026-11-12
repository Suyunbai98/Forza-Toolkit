# FH6 存档格式笔记（实测）

> 环境：Windows 11 26200，Steam 版 Forza Horizon 6（appid 2483190），
> 存档位于 Xbox GameSave (PGS) 容器：`C:\XboxGames\GameSave\pgs\u_<账号>_<游戏ID>\`。
> 本文所有结论均来自本机只读采样，样本 103 个容器。

## 1. 目录结构

```
pgs/u_<uid>_<gameid>/
  18/                      # 版本目录（数字递增）
  current -> 18/           # 软链接，游戏读的是它
  18.json                  # 平台同步清单（Chunks / UploadProgress / Status）
  extended-18-manifest.json# 平台文件树（每个目录一个 GUID）
  <uid>_<gameid>.json      # Context：AUMID、SyncStatus、Quota(1 GiB)、UploadVersion
  current/ContainersRoot/  # ← 真正的存档数据
```

`ContainersRoot` 下每个子目录 = 一个“容器”（一件 UGC 或一份档案）：

| 前缀 | 示例 | 内容文件 |
|---|---|---|
| `Tuning_` | `Tuning_4198_20261019051009` | `Data`(598B) + `header` + `Thumb.png` |
| `Livery_` | `Livery_2175_20261018175530` | `C_livery` + `header` + `bigThumb.webp` |
| `BaseLivery_` | `BaseLivery_0295_m5_20261018152825` | `C_livery` + `header` |
| `SoulBoundLivery_` | `SoulBoundLivery_2544_20261020153934` | `C_livery` + `header` |
| `User_` | `User_901F5D2EBA854[_Backup]` | `C_ProfileData`、`C_ProfileBackup`、`VersionFlags`、`Meta`、`CampaignThumb_*`（加密） |
| `Estate_` | `Estate_<guid>` | `EstateData` + 加密 header |
| `SaveVersion` | — | 格式 GUID（当前 `6c2c047a-58d4-40df-b9ad-74eb3d6243d3`） |

命名规则：`类型_车号[_槽位]_yyyyMMddHHmmss`（`BaseLivery` 的槽位形如 `m5`）。

## 2. header（明文元数据）

前 8 字节之后的布局（Little Endian）：

```
u32  format = 7
u32  nameChars ; UTF-16LE 名称
u32  descChars ; UTF-16LE 描述（可为 0）
u16  year, month, ?, day, hour, minute, second, ms     // 第三个字段恒为 0
u32  ?
6B   摘要/盐
u16  标记（调校常见 0x0009，玩家涂装为任意值，不可用于校验）
u32  authorChars ; UTF-16LE 作者
…    其余按原样保留
16B  末尾 GUID（创建者/作品 ID）
```

解析覆盖：97/98 有 header 的容器（`Estate` 的 header 是加密的，按不透明处理）。

## 3. 调校载荷 `Data`（明文，598 字节）

```
u8   version = 3
u8   variant = 0 或 1
u32  carOrdinal（如 4198）
u32  a, b（多为 1）
…    定长记录：int32（部件/升级 ID，-1 = 无）+ float32（参数值）
```

`-1` 出现约 59 处，合理 float32 约 42 个。字段语义/单位表留待 M3 用受控扰动差分确定。

## 4. 涂装载荷 `C_livery`（明文 zlib）

```
文件： u32 压缩长度 | u32 解压长度 | zlib 流
载荷： 'vlrc' | u32 version(2) | u32 | u32 | u32 carOrdinal | u32 count | u16 0
       | section 标签流
```

section 标签实测：`yrvl` / `gyvl`。标签后跟 u32，但**该值不是简单的块长度**
（`yrvl` 记录实际跨度与 u32 值不符），语义留待 M4 通过“改一个图层→对比”确定。

## 4.1 容器名里的车号不可信

实测 10 个涂装目录名与文件内编号一致，但目录名由游戏写入、可能滞后或被替换；
**一律以 `C_livery` 内 vlrc 头 offset 16 的 u32 为准**，目录名编号只作对照。
`LiveryLibrary` 会在不一致时给出 `CarIdMismatch`（UI 标黄）。

## 4.2 导出包 `.fh6livery`

zip 内含 `meta.json` + `C_livery.bin`（原始信封，未重编码）+ `header.bin` + `preview.webp`。
导入时直接写回字节即可，避免“解压→重压缩”引入差异。

## 5. 加密边界

- **明文**：`Tuning/Data`、`Livery/C_livery`、`header`、`Thumb.png`、`bigThumb.webp`
- **加密**：`User_*/C_ProfileData`、`VersionFlags`、`Meta`、`Estate` header（平台级保护）

因此“涂装/调校查看与导出”不需要破解任何加密；车库总表在 profile 里，拿不到，
但容器名中的车号足以建立索引。

## 6. 写入注意

- `current` 是指向版本目录的软链接，恢复/写入必须操作目标目录而不是链接本身。
- 平台维护 `extended-*.json`（目录 GUID 树）与 `SyncStatus`，**新增容器是否会被游戏枚举尚未验证**。
- 云同步状态 `SyncStatus=2` 表示已同步；恢复存档必须断网/退出 Xbox 身份后再覆盖，否则可能被云端回滚。
