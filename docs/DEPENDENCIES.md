# 依赖版本治理

## 1. 唯一版本来源

所有 NuGet 版本集中在仓库根目录的 `Directory.Packages.props`，项目里的 `PackageReference` 不再写
`Version`。新增依赖时：

1. 在 `Directory.Packages.props` 添加 `PackageVersion`；
2. 项目里只写 `PackageReference Include="..."`；
3. 运行 `scripts/verify-windows.ps1` 验证。

| 包 | 版本 | 使用方 | 说明 |
|---|---|---|---|
| SkiaSharp | 3.119.0 | App、Render、CLI | HUD 渲染、3D 贴纸双平面烘焙与 CLI `thumb` 的 PNG 编码；版本必须一致 |
| Microsoft.Web.WebView2 | 1.0.3240.44 | App | 3D 涂装预览展厅视口（内嵌 Three.js 本地离线资源） |
| BCnEncoder.Net | 2.3.0 | Core | BC7 纹理解码 |
| SharpCompress | 0.50.9 | Core | 涂装包读取（zip/7z/rar/tar） |
| xunit / runner / Test.Sdk | 2.9.2 / 2.8.2 / 17.12.0 | 测试 | 仅测试项目（Core / Render / App 三套测试集） |

## 2. 为什么 CLI 需要 SkiaSharp

CLI 的 `thumb` 命令要把解码后的 BGRA 位图编码为 PNG，直接使用 `SKBitmap` / `SKImage` /
`SKEncodedImageFormat`，因此 CLI 对 SkiaSharp 是**直接依赖**，不是从 App 传递进来的；版本必须与 App
一致，避免两个发布物使用不同原生库。

历史上 App 为 3.119.0、CLI 为 4.156.0；现已统一为 3.119.0（App 的主渲染链路保持不变）。

## 3. 升级流程

1. 修改 `Directory.Packages.props` 中的版本；
2. `dotnet restore`；
3. 运行 `scripts/verify-windows.ps1`（restore / build / 三套测试 / CLI 冒烟 / 多文件发布 /
   启动器发布 / SkiaSharp 版本断言）；
4. 若升级 SkiaSharp，另用 HUD 截图回归（`--screenshot-preview`、`--test-backdrop`）确认渲染无变化；
5. 提交 `Directory.Packages.props` 与必要代码改动。

## 4. CI

- `.github/workflows/windows-ci.yml`：Windows runner 执行 `scripts/verify-windows.ps1`，覆盖构建、
  两套测试、CLI 冒烟与 Windows 多文件发布/启动器发布，并上传发布产物。
- 仓库主站为 Gitee；若启用 Gitee Go，可直接把 `scripts/verify-windows.ps1` 作为流水线脚本，
  无需另写构建逻辑。
