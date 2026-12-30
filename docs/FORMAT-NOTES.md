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

## UDP 遥测（FH6 / FH5）

实测：游戏内 Data Out 填 `127.0.0.1:5300`（`0.0.0.0` 不是合法目标地址，Windows 返回 10049），
监听本机 5300 即可收到。包长固定 **324 字节**，小端，频率跟随帧率（实测 60–95 Hz）。

FH5 与 FH6 都是 324 字节，但**布局不同**，不能共用偏移：

| 字段 | FH5 偏移 | FH6 偏移 |
|---|---|---|
| 车号 / 级别 / PI / 驱动 / 缸数 | 212–231 | 212–231 |
| CarGroup / 位置起点 | 无 CarGroup；位置 232–243 | CarGroup 232；位置 244–255 |
| 速度 / 功率 / 扭矩 | 244 / 248 / 252 | 256 / 260 / 264 |
| 四轮胎温 | 256–268 | 268–280 |
| 增压 / 油量 | 272 / 276 | 284 / 288 |
| 圈数 / 名次 / 踏板 / 挡位 / 转向 | 300–308 | 312–320 |

- FH6 的 148–211 是 64 字节新增数据（FH5 此处是滑移角、悬挂行程等），含义尚未逆向。
- FH5 末尾 309–323 是扩展字段，当前不解析。

解析边界：

- Core 通过 `ITelemetryParser` 按游戏分派：`FH5TelemetryParser` / `FH6TelemetryParser`，输出统一的 `TelemetryPacket`。
- 调用方必须先明确游戏：CLI 用 `--game fh5|fh6`，HUD 默认 FH6；未知游戏不会套用任一偏移。
- 长度小于 324 直接拒绝；长度大于 324 时仍解析，但标记为 `Incomplete` 并给出原因。

已验证字段（FH6 偏移）：

| 偏移 | 类型 | 字段 |
|---|---|---|
| 0 | s32 | IsRaceOn |
| 4 | u32 | 时间戳 ms |
| 8/12/16 | f32 | 最大/怠速/当前 RPM |
| 20–28 | f32×3 | 加速度 XYZ |
| 32–40 | f32×3 | 速度 XYZ（m/s） |
| 44–52 | f32×3 | 角速度 XYZ |
| 56–64 | f32×3 | Yaw/Pitch/Roll |
| 68–80 | f32×4 | 四轮悬挂（归一化） |
| 84–96 | f32×4 | 四轮滑移率 |
| 100–112 | f32×4 | 四轮轮速（rad/s） |
| 212 | s32 | 车号 CarOrdinal |
| 216 | s32 | 车级别 |
| 220 | s32 | 性能分 PI |
| 224 | s32 | 驱动形式（0 FWD / 1 RWD / 2 AWD） |
| 228 | s32 | 缸数 |
| 232 | s32 | CarGroup |
| 244/248/252 | f32×3 | 位置 XYZ（米） |
| 256 | f32 | 速度（m/s） |
| 260 | f32 | 功率（W） |
| 264 | f32 | 扭矩（Nm） |
| 268–280 | f32×4 | 四轮温度（°F） |
| 284 | f32 | 增压（psi） |
| 288 | f32 | 油量（0–1） |
| 292–304 | f32×4 | 里程 / 最佳圈 / 上圈 / 当前圈 |
| 308 | f32 | 比赛时间（秒） |
| 312 | u16 | 圈数 |
| 314 | u8 | 名次 |
| 315/316/317/318 | u8 | 油门 / 刹车 / 离合 / 手刹（0–255） |
| 319 | u8 | 挡位（0 非比赛，1–7 挡位，11 换挡中） |
| 320 | s8 | 转向（-127 左 … 127 右） |

验证工具：`dotnet run --project src/FH6Manager.Cli -- telemetry --game fh6 --port 5300 --seconds 10`

---

## 3D 车模资产与涂装图层树（Phase 0 实测，V1.1.0）

> 采样环境：`E:\Steam\steamapps\common\ForzaHorizon6`（Steam 版，705 个车包 + 4 个拉花/贴花包）与 10 份真实 `C_livery` 样本。

### 1. 压缩算法与目录层级
- 扫描 `media\Cars\*.zip`（705 个）与 `media\Livery\*.zip`（4 个），共 141,439 条目：
  - `Method 8 (Deflate)`: 140,039
  - `Method 0 (Store)`: 1,400
  - **LZX (method 21): 0**（`.NET ZipArchive` 可直接零依赖读取）。
- 权威 `CarOrdinal` 位于车包内 `<slug>.carbin` 偏移 `0x14`（`u32` LE），与 `data/car_ids.json` 精确匹配。

### 2. `burG v1.1` 与 `.modelbin` 块版本
- 3D 车模网格与 `media\Livery\Vinyls.zip`（1,480 个 2D 图元）均为 `burG v1.1` 容器，Chunk 版本：
  `Modl v1.4 / Mesh v1.12 / VLay v1.1 / VerB v1.1 / IndB v1.0 / MatI v1.0`。
- 元数据项偏移基准：**`payloadOffset = metaEntryOffset + relOffset`**，长度 `size = packed >> 4`。
- `Mesh v1.12` 关键偏移：`+0x02 i16 materialId`、`+0x0C u8 lodStart`、`+0x1C u32 vlayId`、`+0x22 u32 startIndex`、`+0x26 i32 baseVertex`（可为负）、`+0x2A u32 indexCount`、`+0x36 u32 vertexCount`、`+0x3A u32 morphIndexCount`；跳过 `morphIndexCount * 4` 后为 `ibId + vbBindCount + 绑定表`；末尾固定 `112B`（`5 × uvBounds[f32×4]` + `posScale[f32×4]` + `posTranslate[f32×4]`）。
- `POSITION`（DXGI 13, `R16G16B16A16_SNORM`）解量化公式：`snorm * posScale + posTranslate`；`TEXCOORD`（DXGI 35, `R16G16_UNORM`）按对应 `uvBounds` 线性映射；`NORMAL`（DXGI 37, `R16G16_SNORM`）为 2 分量八面体编码。

### 3. `LiveryMasks/Masks.xml` 与双平面投影
- 车包内置明文 `LiveryMasks/Masks.xml`，给出 11 个分区的 `valid / xorigin / yorigin / top / bottom / left / right / xAxis / yAxis / xScale / yScale / rotation`。
- 实测 Plane 0（车身 6 区）落在 `x ∈ [-1024, 0]`，Plane 1（车窗 5 区）落在 `x ∈ [0, +1024]`，`y ∈ [-512, +512]`；`LiveryMasks/*.swatchbin` 为 `burG` 2048×1024 BC4。

### 4. `C_livery` `gyvl` 递归树（10/10 实机样本 0 字节误差，共 89,752 层）
- `gyvl` 后连续顺序存放 **11 个分区根组**：
  - 组头：`f32 posX, posY, scaleX, rotDeg`、`u8 flags`；若 `(flags & 0x10) != 0` 附 `f32 scaleY`；若 `(flags & 0x08) != 0` 附 `f32 skew`；`u16 childCount`、`u32 bitsetLen`、`byte[bitsetLen]`；若 `(flags & 0x20) != 0` 附 `u8 extraFlag`。
  - Bitset 逐位判定子节点：`1 = 子组`，`0 = 32B 叶子`。
  - 叶子（32B）：`u8 type(0x02)`、`u16 shapeId`、`f32 rotDeg, posX, posY, scaleX, scaleY, skew`、`u8 r, g, b, a`、`u8 flags`（`bit0 = isMask`）。
- 紧随 `gyvl + artworkSize` 为第一个 `yrvl`（11 分区层数 `u32[11]`），其后为第二个 `yrvl`（车漆材质槽表）。
