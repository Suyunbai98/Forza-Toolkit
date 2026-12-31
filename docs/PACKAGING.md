# 仓库与打包约定

> 自 2026-12-09 起执行。四类产物严格分开，仓库只保留源码与可复现的测试资产。

## 1. 四类产物的位置

| 类别 | 位置 | 是否进 Git | 说明 |
|---|---|---|---|
| ① 开发测试数据 | `E:\软件\打包区\开发测试数据\` | 否 | 真实存档样本、涂装导出、人工测试留下的目录 |
| ② 自动化测试 Fixtures | `tests/FH6Manager.Core.Tests/Fixtures/` | 是 | 测试用最小样本；超过 100 KB 的放打包区，测试改为运行时生成 |
| ③ 正式源码发布包 | `E:\软件\打包区\源码发布包\V<版本>\` | 否 | 与版本标签对应的源码 ZIP |
| ④ 软件发行包 | `E:\软件\打包区\软件发行包\V<版本>\` | 否 | 可执行程序 ZIP（不含开发日志）、使用说明、SHA256SUMS |

辅助目录：

- `E:\软件\打包区\软件发行包\_构建输出\`：`dotnet publish` 的中间输出（可再生，可随时删除）。
- 仓库内的 `dist/` 仅作本地临时输出，已被忽略；打包过程产生的发行物一律输出到打包区。

## 2. 仓库里允许出现什么

- 源码：`src/`、`tests/`（含 Fixtures）、`FH6Manager.slnx`
- 文档源：`docs/*.md`、`docs/arch/*.png`、`docs/hud/*.png`
- 数据表：`data/*.json`
- 根目录：`README.md`、`LICENSE`、`.gitignore`

明确**不允许**入库：

- `AGENTS.md`（本地代理约定文件，仅本地保留，已列入 `.gitignore`，不提交也不推送到远端仓库）
- 任何发布物（`*.zip` 安装包/源码包）、`dist/`、`releases/`
- 开发测试数据（`_restore-test/`、`_export*/`、`_backup/` 等）
- 文档成品 `docs/*.docx`（`.md` 是唯一源，`.docx` 只在发行包里生成）

## 3. 自动化测试 Fixtures 规则

- 目录：`tests/FH6Manager.Core.Tests/Fixtures/`，由 csproj 复制到输出目录，测试通过
  `Path.Combine(AppContext.BaseDirectory, "Fixtures", ...)` 访问。
- 单个文件 ≤ 100 KB、总数 ≤ 2 MB；内容必须可确定、可复现，不依赖本机存档。
- 需要真实大样本时：样本放打包区，测试用代码生成最小等价样本。
- 命名：`<用途>-<格式>-<序号>.<扩展名>`，如 `livery-vlrc-01.bin`。

## 4. 发版打包流程（仅在用户明确指定版本号后执行）

版本号由用户决定。流程：

1. 改版本：统一修改根目录 `Directory.Build.props` 中的 `<Version>`（`FH6Manager.App`、`FH6Manager.Cli` 与 `FH6Launcher` 自动共享单一版本源），以及 `README.md`、`docs/使用说明.md` 与 `docs/ARCHITECTURE.md` 版本行。
2. 构建与测试：`dotnet build FH6Manager.slnx -c Release`、`dotnet test`。
3. 发布多文件程序（不再单文件）：

   ```powershell
   dotnet publish src/FH6Manager.App/FH6Manager.App.csproj -c Release -r win-x64 `
     --self-contained true `
     -o "E:\软件\打包区\软件发行包\_构建输出\FH6Manager-<版本>"
   ```

4. 发布根目录启动器（单个 exe，自包含 + 裁剪，只负责启动 `程序/FH6Manager.exe` 并转发参数）：

   ```powershell
   dotnet publish src/FH6Launcher/FH6Launcher.csproj -c Release -r win-x64 `
     --self-contained true -p:PublishSingleFile=true -p:PublishTrimmed=true `
     -o "E:\软件\打包区\软件发行包\_构建输出\launcher-<版本>"
   ```

   把输出中的 `FH6Launcher.exe` 复制并重命名为发行目录根部的 `启动 FH6 工具箱.exe`。

5. 组装发行目录：根目录 `启动 FH6 工具箱.exe` + `程序/`（第 3 步全部输出，严禁混入开发态 `settings.json` / `cache/` / `logs/` / `备份/` / `AGENTS.md`）+ `数据/`（`car_ids.json`、`cars-gitee.json`、`car_wheel_specs.json`、`drs-cars.json`）+ `文档/`（**仅附带 `使用说明.md`（及可选 `.docx`），自 V1.1.0 起发行包内不再附带任何开发日志 `DEVLOG*.md`**），
   压缩为 `E:\软件\打包区\软件发行包\V<版本>\Forza-Toolkit-v<版本>-win-x64.zip`（英文文件名规避跨平台编码与 URL 转义问题；客户端同时向后兼容历史 `FH6工具箱-*-win-x64.zip`）。
6. 源码包：

   ```powershell
   git archive --format=zip --prefix="FH6工具箱-V<版本>-源码/" `
     -o "E:\软件\打包区\源码发布包\V<版本>\FH6工具箱-V<版本>-source.zip" <标签>
   ```

   `git archive` 只包含已跟踪文件；仓库已不含测试数据、发行物与 `AGENTS.md`，因此源码包天然干净。
7. 文档成品：发行包 `文档/` 目录仅收录面向用户的 `使用说明.md`（如环境具备 `python-docx` 可同时生成 `使用说明.docx`），**不再附带开发日志**（开发日志仅保留在源码仓库 `docs/DEVLOG-ALL.md` 中查阅）。
8. 生成 UTF-8 无 BOM 的 `SHA256SUMS.txt`（供客户端在线热更新强校验使用），提交代码并打标签，推送至 GitHub 与 Gitee Release：

   ```powershell
   $pkg = "Forza-Toolkit-v<版本>-win-x64.zip"
   $hash = (Get-FileHash -Algorithm SHA256 $pkg).Hash.ToLowerInvariant()
   [System.IO.File]::WriteAllText("SHA256SUMS.txt", "$hash  $pkg`n", [System.Text.UTF8Encoding]::new($false))
   ```

## 5. 清理检查

提交前自检：

```bash
git ls-files | grep -E '^(dist|releases|_restore|_export|_backup)/' && echo "有残留，需清理"
git ls-files | xargs -I{} du -k "{}" 2>/dev/null | sort -rn | head
```
