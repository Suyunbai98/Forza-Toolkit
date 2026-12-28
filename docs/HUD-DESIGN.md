# HUD 悬浮窗与渲染器设计

> 状态：已实现（V1.0）
> 范围：WPF 透明窗 + Skia CPU 渲染 + UDP 遥测驱动
> 关联：[HUD 预设 01](HUD-PRESET-01.md) · [FORMAT-NOTES](FORMAT-NOTES.md)

## 1. 目标与约束

- 置顶悬浮窗，覆盖在**无边框窗口化**的游戏画面上
- 点击穿透、默认不抢焦点、不显示在任务栏
- 资源目标：CPU 增量 **< 1%**（游戏+HUD），内存增量 **< 40 MB**，渲染一帧 **< 1 ms**
- 复用现有 FH6TelemetryParser（通过 ITelemetryParser 按游戏选择），不重复解析逻辑
- 渲染层抽象，未来可替换为 D3D11/DComp，不影响业务代码

## 2. 总体结构

```
FH6 游戏  --UDP 5300-->  TelemetryListener (Core, 后台线程)
                              |
                              v
                        TelemetryHub (最新快照 + 统计)
                              | 30 Hz 轮询
                              v
                        HudController (整形/平滑/可见性)
                              | HudFrame
                              v
                        IHudRenderer (Skia)
                              | SKBitmap -> WriteableBitmap
                              v
                        HudWindow (透明置顶 WPF 窗口)
```

## 3. 模块与文件

| 文件 | 职责 |
|---|---|
| Core/Telemetry/TelemetryListener.cs | UDP 监听、解析、统计（后台 Task） |
| Core/Telemetry/TelemetryStats.cs | 包率、包长分布、最后收包时间、无效包计数 |
| App/Hud/HudWindow.xaml(.cs) | 透明置顶窗口 + 点击穿透 + 热键 |
| App/Hud/HudController.cs | 监听生命周期、数值整形、平滑、渲染循环 |
| App/Hud/HudFrame.cs | 一帧的显示数据（速度/挡位/RPM 比例/踏板/状态） |
| App/Hud/HudSettings.cs | 配置模型 + 持久化 |
| App/Hud/Native/WindowInterop.cs | WS_EX_*、SetWindowPos、SHQueryUserNotificationState |
| App/Hud/Native/HotKey.cs | RegisterHotKey 封装 |
| App/Hud/Rendering/IHudRenderer.cs | 渲染接口 |
| App/Hud/Rendering/RacingStripRenderer.cs | 预设 01 实现 |
| App/Hud/Rendering/HudFonts.cs | Rajdhani 字体加载 |
| App/Hud/Rendering/SkiaBlitter.cs | SKBitmap -> WriteableBitmap |

## 4. 数据层

### TelemetryListener（Core）

- 绑定 0.0.0.0:<port>（默认 5300），只收不发
- 后台循环：Receive -> TryParse -> Hub.Publish
- 统计：最近 1 秒包数、平均包率、最后收包时间、包长集合、无效包数
- 停止：CancellationToken + 关闭 socket；绑定失败返回错误码
- 不抛事件、不做 UI 调度，保持 Core 纯净

### TelemetryHub

- 保存最新一包（struct，锁保护）
- 维护 LastPacketAt、HasSignal
- 提供 Snapshot() 给 UI 线程轮询，避免每包触发 UI 更新

## 5. 窗口设计

### 属性

| 属性 | 值 |
|---|---|
| WindowStyle | None |
| AllowsTransparency | True |
| Background | Transparent |
| Topmost | True |
| ShowInTaskbar | False |
| ShowActivated | False |
| ResizeMode | NoResize |
| 尺寸 | 450x140 x 用户缩放（DIP） |

### 扩展样式

WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE

- 编辑模式（热键切换）：移除 WS_EX_TRANSPARENT，允许 DragMove；退出时恢复
- 置顶维持：显示后 SetWindowPos(HWND_TOPMOST)；每 2 秒检查一次
- 独占全屏检测：SHQueryUserNotificationState() == QUNS_RUNNING_D3D_FULL_SCREEN 时提示切到无边框窗口化

### 位置与缩放

- 默认：主显示器工作区**底部居中**，距底边 24 px（可在遥测页重置）
- 保存：显示器设备名 + 相对工作区偏移 + 缩放 + 透明度
- 显示器断开/分辨率变化：位置夹紧到工作区内
- DPI：按所在显示器 DpiScale 渲染，保证文字清晰

### 热键（默认）

| 热键 | 行为 |
|---|---|
| F8 | 显示 / 隐藏 HUD |
| F9 | 编辑模式（可拖动；退出后恢复点击穿透） |
| F10 | 切换预设（预留） |

热键可在设置页自定义（点击后按键录制）；注册失败时提示，不静默失败。

## 6. 渲染循环

```
DispatcherTimer (60 Hz 默认，可切 30)
  - 取 Hub 快照
  - 计算 HudFrame（含平滑）
  - 若数值无变化且无动画 -> 跳过绘制
  - 有变化 -> Renderer.Render(SKCanvas, frame)
  - Blit 到 WriteableBitmap（复用实例）
```

- 跳过绘制条件：速度/转速/踏板/挡位/闪烁状态均未变化
- 闪烁（超转/换挡）按 500 ms 周期切换高亮
- 断流 > 1 s：整体 alpha 降至 0.35 或淡出
- 非比赛（IsRaceOn=0）：默认淡出隐藏（可配置常显）

### 渲染器接口

```csharp
public interface IHudRenderer
{
    string Name { get; }
    SKSize DesignSize { get; }
    void Render(SKCanvas canvas, in HudFrame frame, float scale);
}
```

- RacingStripRenderer 按「竞速经典」坐标绘制
- canvas.Scale(scale) 统一缩放，几何常量保持 1x
- 字体：SKTypeface.FromStream(资源流)，数字 SemiBold，单位 Medium
- 文字测量用 SKFont.MeasureText，保证左右对称

## 7. 数值映射

| 显示 | 来源 | 规则 |
|---|---|---|
| 速度 | Speed m/s | x3.6 取整；mph 时 x2.23694 |
| 转速比例 | CurrentEngineRpm / EngineMaxRpm | 夹紧 0-1 |
| 挡位 | Gear | 1-10 显示；11 保持上一挡；0 隐藏 |
| 油门/刹车 | Throttle/Brake 0-255 | /255x100 取整 |
| 超转 | 转速比例 | >=95% 高亮/闪烁 |

平滑策略：

- 转速、踏板：EMA（alpha 约 0.35），避免跳变
- 速度：直接取整（变化本身平滑）
- 换挡瞬间：挡位切换加 100 ms 保持，避免闪 11

## 8. 配置模型

settings.json 中新增 hud 节点（合并现有 theme）：

| 字段 | 默认 | 说明 |
|---|---|---|
| enabled | false | 是否启用 HUD |
| port | 5300 | UDP 端口 |


| presets | - | 每个预设独立：x / y / scale / opacity / backdropOpacity |

| fps | 60 | 60（默认）/ 30 |
| units | kmh | kmh / mph |
| showWhenNotRacing | true | 非比赛是否显示（设置项，玩家自选） |
| clickThrough | true | 点击穿透 |
| ip | 127.0.0.1 | 监听地址（游戏 Data Out 填相同值） |
| powerUnit | kW | kW / PS / HP |
| toggleHotkey | F8 | 显示/隐藏（可自定义） |
| editHotkey | F9 | 编辑模式（可自定义） |
| editModeTrigger | Hold | 长按 / 点击切换 |

写入失败（程序目录只读）时静默降级为内存配置。

## 9. 生命周期

- 主程序启动后不自动创建 HUD；在“遥测”页面点“启动 HUD”或热键创建
- HUD 隐藏时停止渲染计时器，但监听可保持
- 关闭主程序（含关闭主窗口）：直接退出，停止监听并关闭 HUD（不做托盘常驻）
- 停止 HUD：销毁窗口、取消热键注册
- 不引入托盘；主窗口关闭即退出

## 10. 性能与验证

| 指标 | 目标 | 测量方式 |
|---|---|---|
| 渲染一帧 | < 1 ms | Stopwatch，每 60 帧统计 |
| HUD CPU（空闲） | < 0.3% | 任务管理器 |
| HUD CPU（游戏中） | < 1% | 同上 |
| 工作集增量 | < 40 MB | Process.WorkingSet64 |
| GC | 每帧 0 分配 | GC.GetAllocatedBytesForCurrentThread |

发布前用回放数据跑 10 分钟，确认无泄漏。

## 11. 测试方案

1. 单元测试：数值映射、挡位 11 保持、速度单位、配置序列化、位置夹紧
2. 渲染快照：固定 HudFrame 渲染 PNG，和基准图比较（逐像素/感知哈希）
3. 回放驱动：抓包文件按原始节奏喂给 Listener 的测试替身，验证端到端
4. 手动验证：游戏内无边框全屏，检查置顶、点击穿透、拖动、DPI、多显示器

## 12. 风险与处理

| 风险 | 处理 |
|---|---|
| 游戏独占全屏不可见 | 启动时检测并提示切窗口化 |
| 点击穿透后无法调整 | 热键进编辑模式；设置页也可调 |
| 热键被占用 | 注册失败提示，可改键 |
| WPF 透明窗合成开销 | 30 Hz + 跳过绘制；实测超标再换 D3D11/DComp |
| 多显示器 DPI 变化 | 监听 DpiChanged，重算像素尺寸 |
| HDR / 色彩 | 暂不处理，HUD 用 sRGB |
| 反作弊 | 不做注入，仅置顶窗口 |

## 13. 里程碑

| 阶段 | 内容 |
|---|---|
| M0 | 渲染器 + 回放驱动 + 快照测试（无窗口） |
| M1 | HudWindow：透明置顶、点击穿透、热键、拖动 |
| M2 | 实时监听 + 配置持久化 + 设置页“遥测/HUD”分区 |
| M3 | 淡出、超转闪烁、断流提示、性能调优 |

## 副 HUD

- G 值表（220×290）：独立悬浮窗，实时/最大 G + 轨迹，颜色/轨迹/透明度可调
- 四轮信息（220×230）：四轮胎温 + 打滑百分比，°C/°F 可切换
- 悬挂信息（190×160）：四轮悬挂行程百分比

## 预设

每个预设的**位置 / 缩放 / 透明度 / 底板透明度**独立保存（`presets` 字典，键为预设 ID），全局设置（端口、帧率、单位、热键等）共用。

- 竞速经典（450×140）：速度/挡位/转速/踏板
- 详实信息（580×210）：功率/扭矩/增压/踏板，底板透明度可调
- 现代F1（520×520）：圆形仪表，速度/油门/刹车弧 + 挡位/转速
- 流光弧影（620×124）：超透弧翼、38 格自适应转速、前导零车速与 2.5D 错位重影

## 14. 已确认决策

- 帧率：默认 **60 Hz**，设置里可切 30
- 非比赛显示：**设置项**，默认常驻显示
- 热键：默认 **F8 / F9**，允许自定义；编辑模式支持长按或点击切换
- 主窗口关闭：**直接退出**，不做托盘
- 预设 02：待设计
