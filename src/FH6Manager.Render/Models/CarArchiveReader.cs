using System.Globalization;
using System.IO.Compression;
using System.Numerics;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using FH6Manager.Core.Cars;
using FH6Manager.Core.Thumbnails;
using SkiaSharp;

namespace FH6Manager.Render.Models;

public sealed record LiveryMaskZone(
    string Name,
    bool Valid,
    float OriginX,
    float OriginY,
    float Top,
    float Bottom,
    float Left,
    float Right,
    string XAxis,
    string YAxis,
    float XScale,
    float YScale,
    float Rotation);

public sealed record LiveryMasksDefinition(IReadOnlyDictionary<string, LiveryMaskZone> Zones)
{
    public bool TryGetZone(string name, out LiveryMaskZone zone) =>
        Zones.TryGetValue(name, out zone!);
}

public sealed class CarSceneModel
{
    public required string Slug { get; init; }
    public required string ZipPath { get; init; }
    public required IReadOnlyList<ParsedModelBin> Parts { get; init; }
    public required LiveryMasksDefinition? Masks { get; init; }
    public IReadOnlyDictionary<string, byte[]> EmbeddedTextures { get; init; } =
        new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
    public required long LoadElapsedMs { get; init; }

    public int TotalVertices => Parts.Sum(p => p.SubMeshes.Sum(m => m.Vertices.Length));
    public int TotalTriangles => Parts.Sum(p => p.SubMeshes.Sum(m => m.TriangleCount));
    public int SubMeshCount => Parts.Sum(p => p.SubMeshes.Count);
    public int MaxUvChannels => Parts.Count == 0 ? 0 : Parts.Max(p => p.SubMeshes.Count == 0 ? 0 : p.SubMeshes.Max(m => m.UvChannelCount));
}

/// <summary>
/// 只读解析 FH6 单车 ZIP 包（Store/Deflate），提取 LiveryMasks/Masks.xml、分区遮罩与 LOD0 外观网格。
/// </summary>
public static partial class CarArchiveReader
{
    private const string ExteriorSegment = "/exterior/";

    [GeneratedRegex(@"<Locator\b[^>]*>.*?</Locator>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex LocatorBlockRegex();

    [GeneratedRegex(@"<Name\s+value=""carLocator_wheel(LF|RF|LR|RR)""\s*/>", RegexOptions.IgnoreCase)]
    private static partial Regex WheelNameRegex();

    [GeneratedRegex(@"value\._4([123])=""([^""]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex TransformTranslationRegex();

    public static IReadOnlyList<CarBinBodyVariant> GetBodyVariants(string zipPath)
    {
        try
        {
            using var archive = ZipFile.OpenRead(zipPath);
            var carbinEntry = archive.Entries.FirstOrDefault(e =>
                e.FullName.EndsWith(".carbin", StringComparison.OrdinalIgnoreCase));
            if (carbinEntry is not null && CarBinParser.TryParse(ReadEntryBytes(carbinEntry), out var carbin) && carbin is not null)
                return carbin.GetBodyVariants();
        }
        catch (Exception)
        {
            // 回退单车身
        }

        return [new CarBinBodyVariant(0, 0u, null, true, "原厂车身")];
    }

    public static CarSceneModel LoadExterior(
        string zipPath,
        bool includeAllExterior = true,
        bool includeWheels = true,
        bool includeInterior = true,
        int bodyVariantIndex = 0)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var slug = Path.GetFileNameWithoutExtension(zipPath);

        using var archive = ZipFile.OpenRead(zipPath);
        EnsureSupportedCompression(archive);

        var masks = TryReadMasksXml(archive);
        var parts = new List<ParsedModelBin>();

        // 优先走 .carbin 权威装配管线（覆盖车身、座舱、刹车、悬架摆臂与四轮精确位姿）
        var carbinEntry = archive.Entries.FirstOrDefault(e =>
            e.FullName.EndsWith(".carbin", StringComparison.OrdinalIgnoreCase));

        if (carbinEntry is not null && CarBinParser.TryParse(ReadEntryBytes(carbinEntry), out var carbin) && carbin is not null)
        {
            CarWheelSpecCatalog.LoadDefault().TryGetByMediaName(slug, out var wheelSpec);
            LoadFromCarBin(archive, zipPath, carbin, parts, includeAllExterior, includeWheels, includeInterior, bodyVariantIndex, wheelSpec);
        }
        else
        {
            LoadFromPathFallback(archive, zipPath, slug, parts, includeAllExterior, includeWheels);
        }

        var embeddedTextures = LoadBadgeTextures(archive, zipPath, parts);
        sw.Stop();
        return new CarSceneModel
        {
            Slug = slug,
            ZipPath = zipPath,
            Parts = parts,
            Masks = masks,
            EmbeddedTextures = embeddedTextures,
            LoadElapsedMs = sw.ElapsedMilliseconds,
        };
    }

    private static void LoadFromCarBin(
        ZipArchive archive,
        string zipPath,
        CarBinDocument carbin,
        List<ParsedModelBin> parts,
        bool includeAllExterior,
        bool includeWheels,
        bool includeInterior,
        int bodyVariantIndex,
        CarWheelSpec? wheelSpec)
    {
        // 建立不区分大小写的 ZIP 路径索引
        var entryByNorm = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        var allEntries = new List<(string Norm, ZipArchiveEntry Entry)>(archive.Entries.Count);
        foreach (var e in archive.Entries)
        {
            var norm = e.FullName.Replace('\\', '/').TrimStart('/');
            entryByNorm.TryAdd(norm, e);
            allEntries.Add((norm, e));
        }

        ZipArchiveEntry? ResolveEntry(string rawCarbinPath)
        {
            var norm = rawCarbinPath.Replace('\\', '/');
            var sceneIdx = norm.IndexOf("/scene/", StringComparison.OrdinalIgnoreCase);
            if (sceneIdx >= 0)
            {
                var rel = norm[(sceneIdx + 1)..];
                if (entryByNorm.TryGetValue(rel, out var exact))
                    return exact;

                // 最长后缀回退匹配
                var suffix = "/" + rel;
                ZipArchiveEntry? best = null;
                foreach (var (eNorm, entry) in allEntries)
                {
                    if (eNorm.Equals(rel, StringComparison.OrdinalIgnoreCase))
                        return entry;
                    if (eNorm.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) &&
                        (best is null || eNorm.Length < best.FullName.Length))
                    {
                        best = entry;
                    }
                }
                if (best is not null)
                    return best;
            }

            var fileName = Path.GetFileName(norm);
            return allEntries.FirstOrDefault(x =>
                Path.GetFileName(x.Norm).Equals(fileName, StringComparison.OrdinalIgnoreCase)).Entry;
        }

        // 读取整车骨架用于挂接 controlArm 等仅靠骨骼名称定位的部件
        IReadOnlyDictionary<string, Matrix4x4> skelBones = new Dictionary<string, Matrix4x4>(StringComparer.OrdinalIgnoreCase);
        var skelEntry = (!string.IsNullOrWhiteSpace(carbin.SkeletonPath) ? ResolveEntry(carbin.SkeletonPath) : null)
            ?? archive.Entries.FirstOrDefault(e => e.FullName.EndsWith("_skeleton.modelbin", StringComparison.OrdinalIgnoreCase));
        if (skelEntry is not null)
        {
            try
            {
                skelBones = ModelBinParser.ParseSkeletonBoneMap(ReadEntryBytes(skelEntry));
            }
            catch (Exception) { /* 骨架缺失不阻断 */ }
        }

        var exteriorParts = new List<ParsedModelBin>();
        var interiorParts = new List<ParsedModelBin>();
        var interiorLodFallback = new List<(ZipArchiveEntry Entry, CarBinModelRef Model)>();
        var brakeRefs = new List<(ZipArchiveEntry Entry, CarBinModelRef Model, bool IsRotor)>();
        var wheelRefs = new List<(ZipArchiveEntry Entry, CarBinModelRef Model)>();

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (partType, model) in carbin.GetModelsForBodyVariant(bodyVariantIndex))
        {
            var entry = ResolveEntry(model.Path);
            if (entry is null) continue;

            var norm = entry.FullName.Replace('\\', '/');
            if (norm.EndsWith("_skeleton.modelbin", StringComparison.OrdinalIgnoreCase)) continue;
            if (norm.EndsWith("ProxyLOD.modelbin", StringComparison.OrdinalIgnoreCase)) continue;
            if (norm.EndsWith("__SLOD.modelbin", StringComparison.OrdinalIgnoreCase)) continue;
            if (norm.Contains("/interiorwindows/", StringComparison.OrdinalIgnoreCase)) continue;

            if (includeAllExterior)
            {
                // 跳过原厂赛车条纹/挡风横幅叠片（*Livery*.modelbin），避免与 carPaint 表面 z-fighting 产生黑斑
                if (Path.GetFileNameWithoutExtension(norm).Contains("Livery", StringComparison.OrdinalIgnoreCase))
                    continue;
            }
            else if (!norm.Contains("Livery", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var t = model.Transform;
            var dedupKey = $"{norm}|{model.ParentBoneName}|{t.M41:F3},{t.M42:F3},{t.M43:F3}";
            if (!seen.Add(dedupKey)) continue;

            var isWheel = partType is 43 or 44 || norm.Contains("/wheels/", StringComparison.OrdinalIgnoreCase);
            var isBrake = partType == 4 || norm.Contains("/brakes/", StringComparison.OrdinalIgnoreCase);
            var isInterior = norm.Contains("/interior/", StringComparison.OrdinalIgnoreCase);

            if (isWheel)
            {
                if (includeWheels && (model.LodMask == 0 || (model.LodMask & 0x02) != 0))
                    wheelRefs.Add((entry, model));
                continue;
            }

            if (isBrake)
            {
                if (includeWheels && (model.LodMask == 0 || (model.LodMask & 0x02) != 0))
                    brakeRefs.Add((entry, model, norm.Contains("/rotors/", StringComparison.OrdinalIgnoreCase)));
                continue;
            }

            if (isInterior)
            {
                if (!includeInterior) continue;
                if (norm.Contains("/interiorlod/", StringComparison.OrdinalIgnoreCase))
                {
                    interiorLodFallback.Add((entry, model));
                    continue;
                }
                if (model.LodMask != 0 && (model.LodMask & 0x02) == 0)
                    continue;
            }
            else if (model.LodMask != 0 && (model.LodMask & 0x02) == 0)
            {
                continue;
            }

            try
            {
                var parsed = ModelBinParser.Parse(ReadEntryBytes(entry), norm, lod0Only: true);
                if (parsed.SubMeshes.Count == 0) continue;

                var extraMatrix = ResolveExtraTransform(model, skelBones);
                if (extraMatrix.HasValue)
                    parsed = TransformModelByMatrix(parsed, parsed.SourceName, extraMatrix.Value);

                if (isInterior)
                {
                    parsed = OverrideRoleIfOther(parsed, MaterialRole.Interior);
                    interiorParts.Add(parsed);
                }
                else
                {
                    exteriorParts.Add(parsed);
                }
            }
            catch (Exception)
            {
                // 单个非关键附件解析异常不阻断整车装配
            }
        }

        // 若没有独立 LOD0 座舱部件，回退使用 InteriorLOD/interior_a.modelbin 的最低可用 LOD
        if (includeInterior && interiorParts.Count == 0 && interiorLodFallback.Count > 0)
        {
            foreach (var (entry, model) in interiorLodFallback)
            {
                try
                {
                    var norm = entry.FullName.Replace('\\', '/');
                    var parsed = ModelBinParser.ParseLowestLod(ReadEntryBytes(entry), norm);
                    if (parsed.SubMeshes.Count == 0) continue;

                    var extraMatrix = ResolveExtraTransform(model, skelBones);
                    if (extraMatrix.HasValue)
                        parsed = TransformModelByMatrix(parsed, parsed.SourceName, extraMatrix.Value);

                    parsed = OverrideRoleIfOther(parsed, MaterialRole.Interior);
                    interiorParts.Add(parsed);
                }
                catch (Exception) { /* 忽略 */ }
            }
        }

        parts.AddRange(exteriorParts);
        parts.AddRange(interiorParts);

        if (!includeWheels) return;

        // 先解析刹车盘与刹车卡钳（暂不加入 parts），待轮拱轮廓校准计算出每角 (dx, dy) 后与车轮同步平移
        var brakeParsedList = new List<(string Corner, ParsedModelBin Model, Matrix4x4? ExtraMatrix, bool IsRotor, float Radius)>();
        var rotorInfo = new List<(string Corner, Vector3 Pos, float Radius)>();
        foreach (var (entry, model, isRotor) in brakeRefs)
        {
            try
            {
                var norm = entry.FullName.Replace('\\', '/');
                var parsed = ModelBinParser.Parse(ReadEntryBytes(entry), norm, lod0Only: true);
                if (parsed.SubMeshes.Count == 0) continue;

                var radius = isRotor ? MeasureMaxRadialYz(parsed) : 0f;
                var extraMatrix = ResolveExtraTransform(model, skelBones);

                parsed = isRotor
                    ? OverrideAllRoles(parsed, MaterialRole.BrakeRotor)
                    : OverrideAllRoles(parsed, MaterialRole.BrakeCaliper);

                var corner = ExtractCornerToken(model.ParentBoneName) ?? ExtractCornerToken(norm) ?? string.Empty;
                brakeParsedList.Add((corner, parsed, extraMatrix, isRotor, radius));

                if (isRotor)
                {
                    var pos = extraMatrix?.Translation ?? model.Transform.Translation;
                    rotorInfo.Add((corner, pos, radius));
                }
            }
            catch (Exception) { /* 忽略单个刹车件 */ }
        }

        if (wheelRefs.Count == 0)
        {
            foreach (var b in brakeParsedList)
                parts.Add(b.ExtraMatrix.HasValue ? TransformModelByMatrix(b.Model, b.Model.SourceName, b.ExtraMatrix.Value) : b.Model);
            return;
        }

        // 缓存轮毂模型（过滤 blur 动态盘；若 LOD0 完全缺失中心盖与徽标则回退捞取最低 LOD 的 Badge 子网格）
        var rimCache = new Dictionary<string, (ParsedModelBin Model, float BaseRadius)>(StringComparer.OrdinalIgnoreCase);
        foreach (var (entry, _) in wheelRefs)
        {
            if (rimCache.ContainsKey(entry.FullName)) continue;
            try
            {
                var clean = ParseWheelModelWithBadgeFallback(ReadEntryBytes(entry), entry.FullName);
                if (clean is null) continue;
                rimCache[entry.FullName] = (clean, MeasureMaxRadialYz(clean));
            }
            catch (Exception) { /* 忽略 */ }
        }

        var tireModel = TryLoadSharedTire(zipPath);
        var (tireInnerR, tireOuterR) = tireModel is not null ? MeasureMinMaxRadialYz(tireModel) : (0.140f, 0.225f);

        if (rimCache.Count == 0 && tireModel is null)
        {
            foreach (var b in brakeParsedList)
                parts.Add(b.ExtraMatrix.HasValue ? TransformModelByMatrix(b.Model, b.Model.SourceName, b.ExtraMatrix.Value) : b.Model);
            return;
        }

        // 基于权威 GameDB 轮胎规格表（优先）与 1D 轮拱轮廓（回退），精确校准胎宽、轮径、轮毂直径、轮距 ΔX 与悬架下垂 ΔY
        // 按物理 Z 坐标直接确定前后轴，免疫个别车型 CarBin 中错误标注的 ParentBoneName（如 MAZ_00_MX5Cup_17）
        var frontRef = wheelRefs.OrderByDescending(w => w.Model.Transform.M43).First();
        var rearRef = wheelRefs.OrderBy(w => w.Model.Transform.M43).First();

        var frontPos = frontRef.Model.Transform.Translation;
        var rearPos = rearRef.Model.Transform.Translation;
        var midWheelZ = 0.5f * (frontPos.Z + rearPos.Z);
        var hasMidAxle = wheelRefs.Any(w => MathF.Abs(w.Model.Transform.M43 - midWheelZ) < 0.35f)
                         && MathF.Abs(frontPos.Z - rearPos.Z) > 1.2f;
        var wheelbase = MathF.Abs(frontPos.Z - rearPos.Z);
        if (wheelbase < 1.0f) wheelbase = 2.6f;

        var frontRotor = rotorInfo.Where(r => r.Pos.Z >= midWheelZ).ToList();
        var rearRotor = rotorInfo.Where(r => r.Pos.Z < midWheelZ).ToList();
        var frontRotorR = frontRotor.Count > 0 ? frontRotor.Max(r => r.Radius) : 0.17f;
        var rearRotorR = rearRotor.Count > 0 ? rearRotor.Max(r => r.Radius) : 0.16f;

        var (bodyMinY, bodyMaxY, bodyHeight) = AnalyzeBodyEnvelope(exteriorParts, wheelbase);
        var isTallOrOffroad = bodyHeight >= 1.40f || bodyMaxY >= 1.50f || bodyMinY >= 0.14f;
        var frontArch = AnalyzeAxleArch(exteriorParts, frontPos, bodyMinY, bodyHeight, isTallOrOffroad);
        var rearArch = AnalyzeAxleArch(exteriorParts, rearPos, bodyMinY, bodyHeight, isTallOrOffroad);

        var hasValidSpecRadii = wheelSpec is not null &&
                                wheelSpec.FrontOuterRadiusMeters is >= 0.14f and <= 0.75f &&
                                wheelSpec.RearOuterRadiusMeters is >= 0.14f and <= 0.75f;

        var rFront = hasValidSpecRadii
            ? wheelSpec!.FrontOuterRadiusMeters
            : (frontArch.HasArchCurve
                ? Math.Clamp(frontArch.RArch * 0.91f, Math.Max(0.30f, frontRotorR * 1.45f), 0.58f)
                : EstimateWheelOuterRadius(exteriorParts, frontPos, wheelbase, frontRotorR, frontArch.HasFenderX ? frontArch.FenderOuterX : 0f));
        var rRear = hasValidSpecRadii
            ? wheelSpec!.RearOuterRadiusMeters
            : (rearArch.HasArchCurve
                ? Math.Clamp(rearArch.RArch * 0.91f, Math.Max(0.30f, rearRotorR * 1.45f), 0.58f)
                : EstimateWheelOuterRadius(exteriorParts, rearPos, wheelbase, rearRotorR, rearArch.HasFenderX ? rearArch.FenderOuterX : 0f));

        // 宽体套件官方外轮距与宽体胎宽增量
        CarWidebodyWheelSpec? activeKitSpec = null;
        if (bodyVariantIndex >= 1 && wheelSpec is not null && bodyVariantIndex - 1 < wheelSpec.Kits.Count)
            activeKitSpec = wheelSpec.Kits[bodyVariantIndex - 1];

        // 轮距外移 Δ|X|：宽体优先用 GameDB 官方外轮距；开放式/外露车轮保持原厂轮距；普通车型按外翼子板边沿修正内凹
        float deltaAbsXFront;
        float deltaAbsXRear;
        if (activeKitSpec is not null && activeKitSpec.FrontTrackOuter > 0.5f)
            deltaAbsXFront = Math.Clamp(activeKitSpec.FrontTrackOuter * 0.5f - MathF.Abs(frontPos.X), 0f, 0.30f);
        else if (wheelSpec?.IsOpenWheel == true)
            deltaAbsXFront = 0f;
        else
            deltaAbsXFront = ComputeTrackOutset(frontArch, frontPos);

        if (activeKitSpec is not null && activeKitSpec.RearTrackOuter > 0.5f)
            deltaAbsXRear = Math.Clamp(activeKitSpec.RearTrackOuter * 0.5f - MathF.Abs(rearPos.X), 0f, 0.30f);
        else if (wheelSpec?.IsOpenWheel == true)
            deltaAbsXRear = 0f;
        else
            deltaAbsXRear = ComputeTrackOutset(rearArch, rearPos);

        // 悬架下垂抬升 ΔY：有权威 GameDB 规格时用物理公式 + 整车联合判定，取消前后轴独立 > 0.10f 硬台阶
        float dyFront;
        float dyRear;
        if (hasValidSpecRadii && wheelSpec is not null)
        {
            // 仅当可见底盘低于 Y=0 时以 bodyMinY 修正基准面，防止 bodyMinY > 0 的高底盘越野车被误抬升
            var refFloorY = MathF.Min(0f, bodyMinY);
            var expFrontY = refFloorY + rFront - wheelSpec.FrontStockRideHeight;
            var expRearY = refFloorY + rRear - wheelSpec.RearStockRideHeight;
            var droopF = expFrontY - frontPos.Y;
            var droopR = expRearY - rearPos.Y;

            // 整车联合判定：
            // 1) 任一轴明显悬架下垂（> 0.045m）时前后轴同步参与抬升对齐；
            // 2) 车轮在 CarBin 中严重高位穿入轮拱（droop < -0.09m 且实测离地间隙远低于原厂值且 < 4cm）时允许下放至原厂高度。
            if (MathF.Max(droopF, droopR) > 0.045f)
            {
                dyFront = Math.Clamp(droopF, 0f, 0.42f);
                dyRear = Math.Clamp(droopR, 0f, 0.42f);
            }
            else
            {
                dyFront = 0f;
                dyRear = 0f;
                var rawClearF = bodyMinY - (frontPos.Y - rFront);
                var rawClearR = bodyMinY - (rearPos.Y - rRear);
                if (droopF < -0.09f && rawClearF < wheelSpec.FrontStockRideHeight - 0.08f && rawClearF < 0.04f)
                    dyFront = Math.Clamp(droopF, -0.26f, 0f);
                if (droopR < -0.09f && rawClearR < wheelSpec.RearStockRideHeight - 0.08f && rawClearR < 0.04f)
                    dyRear = Math.Clamp(droopR, -0.26f, 0f);
            }
        }
        else
        {
            dyFront = (frontPos.Y < 0f || HasSuspensionNearWheelY(exteriorParts, frontPos))
                ? 0f
                : ComputeDroopLift(frontArch, frontPos, rFront, bodyMinY, isTallOrOffroad);
            dyRear = (rearPos.Y < 0f || HasSuspensionNearWheelY(exteriorParts, rearPos))
                ? 0f
                : ComputeDroopLift(rearArch, rearPos, rRear, bodyMinY, isTallOrOffroad);
        }

        // 仅在无 GameDB 权威规格时，使用水平接地平面约束平滑估算半径（绝不篡改官方前后异径轮胎规格）
        if (!hasValidSpecRadii)
        {
            var frontY = frontPos.Y + dyFront;
            var rearY = rearPos.Y + dyRear;
            var liftedAny = dyFront > 0.005f || dyRear > 0.005f;
            if (liftedAny || MathF.Abs((frontY - rFront) - (rearY - rRear)) > 0.02f)
            {
                var yGround = 0.5f * ((frontY - rFront) + (rearY - rRear));
                rFront = Math.Clamp(frontY - yGround, 0.30f, 0.58f);
                rRear = Math.Clamp(rearY - yGround, 0.30f, 0.58f);
                if (MathF.Abs(rRear - rFront) > 0.06f)
                {
                    if (dyFront > 0.005f && dyRear <= 0.005f)
                    {
                        rFront = Math.Clamp(rRear, 0.30f, 0.58f);
                        dyFront = Math.Clamp(rearPos.Y - rRear + rFront - frontPos.Y, 0f, 0.40f);
                    }
                    else if (dyRear > 0.005f && dyFront <= 0.005f)
                    {
                        rRear = Math.Clamp(rFront, 0.30f, 0.58f);
                        dyRear = Math.Clamp(frontPos.Y - rFront + rRear - rearPos.Y, 0f, 0.40f);
                    }
                    else
                    {
                        var avg = 0.5f * (rFront + rRear);
                        rFront = avg + (rFront > rRear ? 0.03f : -0.03f);
                        rRear = avg + (rRear > rFront ? 0.03f : -0.03f);
                    }
                }
            }
        }

        // 所有车型强制加装轮拱顶防穿模上限（无论是否有 GameDB 规格）
        const float minArchClearance = 0.015f; // 至少保留 1.5 cm 轮拱间隙，禁止胎顶穿入翼子板
        var maxDyFront = frontArch.HasArchCurve
            ? MathF.Max(0f, frontArch.YApex - rFront - minArchClearance - frontPos.Y)
            : 0.42f;
        var maxDyRear = rearArch.HasArchCurve
            ? MathF.Max(0f, rearArch.YApex - rRear - minArchClearance - rearPos.Y)
            : 0.42f;

        if (frontArch.HasArchCurve) dyFront = MathF.Min(dyFront, maxDyFront);
        if (rearArch.HasArchCurve) dyRear = MathF.Min(dyRear, maxDyRear);

        // 钳制后执行前后轮接地齐平微调：绝不突破任何一轴的轮拱顶上限，确保整车水平落地
        var bottomFront = frontPos.Y + dyFront - rFront;
        var bottomRear = rearPos.Y + dyRear - rRear;
        var bottomDiff = bottomFront - bottomRear;
        if (MathF.Abs(bottomDiff) > 0.02f)
        {
            if (bottomDiff > 0f)
            {
                // 前轮底面高于后轮：优先将偏高的前轮下调，剩余落差在后轮轮拱允许范围内补齐，仍不齐时允许前轮微幅负向回落
                var dropFront = MathF.Min(MathF.Max(0f, dyFront), bottomDiff);
                dyFront -= dropFront;
                var remain = bottomDiff - dropFront;
                if (remain > 0.02f && maxDyRear > dyRear)
                {
                    var liftRear = MathF.Min(maxDyRear - dyRear, remain);
                    dyRear += liftRear;
                    remain -= liftRear;
                }
                if (remain > 0.02f)
                    dyFront = MathF.Max(dyFront - remain, -0.10f);
            }
            else
            {
                // 后轮底面高于前轮：优先将偏高的后轮下调，剩余落差在前轮轮拱允许范围内补齐，仍不齐时允许后轮微幅负向回落
                var absDiff = -bottomDiff;
                var dropRear = MathF.Min(MathF.Max(0f, dyRear), absDiff);
                dyRear -= dropRear;
                var remain = absDiff - dropRear;
                if (remain > 0.02f && maxDyFront > dyFront)
                {
                    var liftFront = MathF.Min(maxDyFront - dyFront, remain);
                    dyFront += liftFront;
                    remain -= liftFront;
                }
                if (remain > 0.02f)
                    dyRear = MathF.Max(dyRear - remain, -0.10f);
            }
        }

        // 前后轮胎宽度：优先使用 GameDB 精确规格表（宽体仅在胎宽维度适度加宽，不改变外径）
        float frontWidth;
        float rearWidth;
        if (wheelSpec is not null && wheelSpec.FrontTireWidthMm > 0 && wheelSpec.RearTireWidthMm > 0)
        {
            frontWidth = wheelSpec.FrontTireWidthMeters;
            rearWidth = wheelSpec.RearTireWidthMeters;
            if (activeKitSpec is not null)
            {
                if (wheelSpec.StockMaxFrontWidthMm > 0 && activeKitSpec.MaxFrontWidthMm > wheelSpec.StockMaxFrontWidthMm)
                    frontWidth += Math.Clamp(activeKitSpec.MaxFrontWidthMm - wheelSpec.StockMaxFrontWidthMm, 0, 60) / 1000f;
                if (wheelSpec.StockMaxRearWidthMm > 0 && activeKitSpec.MaxRearWidthMm > wheelSpec.StockMaxRearWidthMm)
                    rearWidth += Math.Clamp(activeKitSpec.MaxRearWidthMm - wheelSpec.StockMaxRearWidthMm, 0, 60) / 1000f;
            }
        }
        else
        {
            frontWidth = EstimateTireWidth(frontPos, frontRotor, rFront, isRear: false);
            rearWidth = EstimateTireWidth(rearPos, rearRotor, rRear, isRear: true);
        }

        // 1.1 先装配车轮，记录每角最终世界空间几何信息（signX/dx/dy/wheelCenter/width/rimOuterAbsX/OriginalCenter）
        var assembledWheels = new List<AssembledWheelCorner>(wheelRefs.Count);
        var wheelByCorner = new Dictionary<string, AssembledWheelCorner>(StringComparer.OrdinalIgnoreCase);

        foreach (var (entry, model) in wheelRefs)
        {
            var rawCenter = model.Transform.Translation;
            var corner = DetermineGeometricWheelCorner(rawCenter, midWheelZ, hasMidAxle, model.ParentBoneName, entry.FullName);
            var isRear = corner is "LR" or "RR" or "LM" or "RM";
            var signX = rawCenter.X >= 0f ? 1f : -1f;
            var dx = (isRear ? deltaAbsXRear : deltaAbsXFront) * signX;
            var dy = isRear ? dyRear : dyFront;
            var rOuter = isRear ? rRear : rFront;
            var axleRotorR = isRear ? rearRotorR : frontRotorR;
            var width = isRear ? rearWidth : frontWidth;

            var wheelMatrix = model.Transform;
            wheelMatrix.M41 += dx;
            wheelMatrix.M42 += dy;

            float rRim;
            if (hasValidSpecRadii && wheelSpec is not null)
            {
                var specRimR = isRear ? wheelSpec.RearRimRadiusMeters : wheelSpec.FrontRimRadiusMeters;
                rRim = Math.Clamp(Math.Max(specRimR, axleRotorR * 1.08f), 0.08f, rOuter * 0.88f);
            }
            else
            {
                var baseRatio = rOuter > 0.40f ? 0.56f : 0.68f;
                rRim = Math.Clamp(Math.Max(rOuter * baseRatio, axleRotorR * 1.20f), rOuter * 0.52f, rOuter * 0.78f);
            }

            var wheelCenter = wheelMatrix.Translation;
            var rimOuterAbsX = MathF.Abs(wheelCenter.X);

            if (rimCache.TryGetValue(entry.FullName, out var rimEntry) && rimEntry.BaseRadius > 0.01f)
            {
                var rimScale = rRim / rimEntry.BaseRadius;
                var assembledRim = TransformRimWithCarbinMatrix(rimEntry.Model, $"wheel_{corner}", wheelMatrix, width, rimScale);
                rimOuterAbsX = MeasureRimSpokeOuterAbsX(assembledRim, wheelCenter, rRim, signX);
                parts.Add(assembledRim);
            }

            if (tireModel is not null && tireOuterR > tireInnerR + 0.01f)
            {
                parts.Add(TransformTireWithCarbinMatrix(tireModel, $"tire_{corner}", wheelMatrix, width, tireInnerR, tireOuterR, rRim, rOuter));
            }

            var cornerInfo = new AssembledWheelCorner(corner, signX, dx, dy, wheelCenter, width, rRim, rimOuterAbsX, rawCenter);
            assembledWheels.Add(cornerInfo);
            wheelByCorner[corner] = cornerInfo;
        }

        // 1.2 按空间最近车轮角将刹车盘与刹车卡钳编组为刚性制动总成，先同步应用同角 (dx, dy)，
        //     再整体沿 -signX 内移至轮辐安全边界后方，确保卡钳始终夹紧刹车盘且两者均不穿出轮辐。
        var rotorsByWheelIdx = new Dictionary<int, List<ParsedModelBin>>();
        var calipersByWheelIdx = new Dictionary<int, List<ParsedModelBin>>();
        for (var i = 0; i < assembledWheels.Count; i++)
        {
            rotorsByWheelIdx[i] = [];
            calipersByWheelIdx[i] = [];
        }

        foreach (var b in brakeParsedList)
        {
            var baseModel = b.ExtraMatrix.HasValue
                ? TransformModelByMatrix(b.Model, b.Model.SourceName, b.ExtraMatrix.Value)
                : b.Model;
            var matchedIdx = MatchWheelCornerIndex(b.Corner, baseModel, assembledWheels, wheelByCorner);
            var matched = assembledWheels[matchedIdx];
            var shifted = ApplyTranslationIfNeeded(baseModel, matched.Dx, matched.Dy);
            if (b.IsRotor)
                rotorsByWheelIdx[matchedIdx].Add(shifted);
            else
                calipersByWheelIdx[matchedIdx].Add(shifted);
        }

        for (var i = 0; i < assembledWheels.Count; i++)
        {
            var wheel = assembledWheels[i];
            var cornerRotors = rotorsByWheelIdx[i];
            var cornerCalipers = calipersByWheelIdx[i];
            if (cornerRotors.Count == 0 && cornerCalipers.Count == 0) continue;

            var (clampedRotors, clampedCalipers) = ClampBrakeAssemblyInsideRimSpokes(cornerRotors, cornerCalipers, wheel);
            parts.AddRange(clampedRotors);
            parts.AddRange(clampedCalipers);
        }
    }

    internal readonly record struct AssembledWheelCorner(
        string Corner,
        float SignX,
        float Dx,
        float Dy,
        Vector3 Center,
        float Width,
        float RimRadius,
        float RimOuterAbsX,
        Vector3 OriginalCenter = default);

    internal static string DetermineGeometricWheelCorner(
        Vector3 rawCenter,
        float midWheelZ,
        bool hasMidAxle,
        string? parentBoneName,
        string? entryPath)
    {
        if (MathF.Abs(rawCenter.X) > 0.05f || MathF.Abs(rawCenter.Z) > 0.05f)
        {
            var side = rawCenter.X >= 0f ? "R" : "L";
            if (hasMidAxle && MathF.Abs(rawCenter.Z - midWheelZ) < 0.35f)
                return side + "M";
            return rawCenter.Z >= midWheelZ ? side + "F" : side + "R";
        }

        return ExtractCornerToken(parentBoneName ?? string.Empty)
               ?? ExtractCornerToken(entryPath ?? string.Empty)
               ?? "LF";
    }

    private static int MatchWheelCornerIndex(
        string cornerToken,
        ParsedModelBin baseBrakeModel,
        IReadOnlyList<AssembledWheelCorner> wheels,
        Dictionary<string, AssembledWheelCorner> byCorner)
    {
        // 优先使用刹车件原始顶点中心与车轮原始中心 (X, Z) 的空间最近匹配，免疫 CarBin 错误骨骼名或共享 rotorLF 文件名
        if (TryMeasureModelCenterAndOuterAbsX(baseBrakeModel, 1f, out var bCenter, out _))
        {
            var bestIdx = 0;
            var bestDistSq = float.MaxValue;
            for (var i = 0; i < wheels.Count; i++)
            {
                var wRef = wheels[i].OriginalCenter != default ? wheels[i].OriginalCenter : wheels[i].Center;
                var dx = wRef.X - bCenter.X;
                var dz = wRef.Z - bCenter.Z;
                var distSq = dx * dx + dz * dz;
                if (distSq < bestDistSq)
                {
                    bestDistSq = distSq;
                    bestIdx = i;
                }
            }
            return bestIdx;
        }

        if (!string.IsNullOrEmpty(cornerToken) && byCorner.TryGetValue(cornerToken, out var direct))
        {
            for (var i = 0; i < wheels.Count; i++)
            {
                if (wheels[i].Corner.Equals(direct.Corner, StringComparison.OrdinalIgnoreCase))
                    return i;
            }
        }

        return 0;
    }

    /// <summary>
    /// 刚性制动总成（刹车盘 + 刹车卡钳）X 轴联合内移保护：
    /// 保证刹车盘与卡钳均退至轮辐外表面安全边界内侧，同时维持卡钳与刹车盘的相对 X 夹紧位置不脱节。
    /// </summary>
    internal static (List<ParsedModelBin> Rotors, List<ParsedModelBin> Calipers) ClampBrakeAssemblyInsideRimSpokes(
        IReadOnlyList<ParsedModelBin> rotors,
        IReadOnlyList<ParsedModelBin> calipers,
        AssembledWheelCorner wheel)
    {
        var maxRotorOuter = float.NegativeInfinity;
        var hasRotor = false;
        foreach (var r in rotors)
        {
            if (TryMeasureModelCenterAndOuterAbsX(r, wheel.SignX, out _, out var rOut))
            {
                hasRotor = true;
                if (rOut > maxRotorOuter) maxRotorOuter = rOut;
            }
        }

        var maxCaliperOuter = float.NegativeInfinity;
        var hasCaliper = false;
        foreach (var c in calipers)
        {
            if (TryMeasureModelCenterAndOuterAbsX(c, wheel.SignX, out _, out var cOut))
            {
                hasCaliper = true;
                if (cOut > maxCaliperOuter) maxCaliperOuter = cOut;
            }
        }

        var safeRotorMax = wheel.RimOuterAbsX - MathF.Max(0.030f, wheel.Width * 0.12f);
        var safeCaliperMax = wheel.RimOuterAbsX - MathF.Max(0.038f, wheel.Width * 0.15f);

        var pushForRotor = hasRotor ? MathF.Max(0f, maxRotorOuter - safeRotorMax) : 0f;
        var pushForCaliper = hasCaliper ? MathF.Max(0f, maxCaliperOuter - safeCaliperMax) : 0f;
        var assemblyPush = MathF.Max(pushForRotor, pushForCaliper);

        var maxAllowedPush = MathF.Max(0.12f, wheel.Width * 0.60f);
        assemblyPush = Math.Clamp(assemblyPush, 0f, maxAllowedPush);

        var shiftX = assemblyPush > 1e-4f ? -wheel.SignX * assemblyPush : 0f;
        var outRotors = new List<ParsedModelBin>(rotors.Count);
        foreach (var r in rotors)
            outRotors.Add(ApplyTranslationIfNeeded(r, shiftX, 0f));

        var outCalipers = new List<ParsedModelBin>(calipers.Count);
        foreach (var c in calipers)
            outCalipers.Add(ApplyTranslationIfNeeded(c, shiftX, 0f));

        return (outRotors, outCalipers);
    }

    private static ParsedModelBin ApplyTranslationIfNeeded(ParsedModelBin model, float dx, float dy)
    {
        if (MathF.Abs(dx) <= 1e-4f && MathF.Abs(dy) <= 1e-4f)
            return model;
        return TransformModelByMatrix(model, model.SourceName, Matrix4x4.CreateTranslation(dx, dy, 0f));
    }

    internal static float MeasureRimSpokeOuterAbsX(ParsedModelBin rimModel, Vector3 wheelCenter, float rRim, float signX)
    {
        var minRadialSq = (0.35f * rRim) * (0.35f * rRim);
        var spokeMax = float.NegativeInfinity;
        var allMax = float.NegativeInfinity;

        foreach (var sm in rimModel.SubMeshes)
        {
            foreach (var v in sm.Vertices)
            {
                var p = v.Position;
                if (!float.IsFinite(p.X) || !float.IsFinite(p.Y) || !float.IsFinite(p.Z)) continue;

                var outer = signX >= 0f ? p.X : -p.X;
                if (outer > allMax) allMax = outer;

                var dy = p.Y - wheelCenter.Y;
                var dz = p.Z - wheelCenter.Z;
                if (dy * dy + dz * dz >= minRadialSq && outer > spokeMax)
                    spokeMax = outer;
            }
        }

        if (float.IsFinite(spokeMax)) return spokeMax;
        return float.IsFinite(allMax) ? allMax : MathF.Abs(wheelCenter.X);
    }

    private static bool TryMeasureModelCenterAndOuterAbsX(
        ParsedModelBin model,
        float signX,
        out Vector3 center,
        out float outerAbsX)
    {
        var minX = float.PositiveInfinity;
        var maxX = float.NegativeInfinity;
        var minY = float.PositiveInfinity;
        var maxY = float.NegativeInfinity;
        var minZ = float.PositiveInfinity;
        var maxZ = float.NegativeInfinity;
        var maxOuter = float.NegativeInfinity;
        var any = false;

        foreach (var sm in model.SubMeshes)
        {
            foreach (var v in sm.Vertices)
            {
                var p = v.Position;
                if (!float.IsFinite(p.X) || !float.IsFinite(p.Y) || !float.IsFinite(p.Z)) continue;
                any = true;
                if (p.X < minX) minX = p.X;
                if (p.X > maxX) maxX = p.X;
                if (p.Y < minY) minY = p.Y;
                if (p.Y > maxY) maxY = p.Y;
                if (p.Z < minZ) minZ = p.Z;
                if (p.Z > maxZ) maxZ = p.Z;

                var outer = signX >= 0f ? p.X : -p.X;
                if (outer > maxOuter) maxOuter = outer;
            }
        }

        if (!any)
        {
            center = Vector3.Zero;
            outerAbsX = 0f;
            return false;
        }

        center = new Vector3(0.5f * (minX + maxX), 0.5f * (minY + maxY), 0.5f * (minZ + maxZ));
        outerAbsX = maxOuter;
        return true;
    }

    /// <summary>
    /// 防止刹车卡钳在 X 轴穿出同角轮毂轮辐外表面：
    /// 当卡钳最外侧 |X| 超出轮辐内侧安全边界时，沿 -signX 将卡钳内移至轮辐后方。
    /// </summary>
    internal static ParsedModelBin ClampCaliperInsideRimSpokes(
        ParsedModelBin caliperModel,
        AssembledWheelCorner wheel,
        float? rotorCenterX)
    {
        if (!TryMeasureModelCenterAndOuterAbsX(caliperModel, wheel.SignX, out var caliperCenter, out var caliperOuterAbsX))
            return caliperModel;

        var safeMaxAbsX = wheel.RimOuterAbsX - MathF.Max(0.035f, wheel.Width * 0.14f);
        if (caliperOuterAbsX <= safeMaxAbsX)
            return caliperModel;

        var pushIn = caliperOuterAbsX - safeMaxAbsX;
        if (rotorCenterX.HasValue)
        {
            var maxPush = MathF.Max(0.08f, MathF.Abs(caliperCenter.X - rotorCenterX.Value) + 0.04f);
            pushIn = Math.Clamp(pushIn, 0f, maxPush);
        }

        if (pushIn <= 1e-4f)
            return caliperModel;

        var shiftX = -wheel.SignX * pushIn;
        return TransformModelByMatrix(caliperModel, caliperModel.SourceName, Matrix4x4.CreateTranslation(shiftX, 0f, 0f));
    }

    private static bool HasSuspensionNearWheelY(IReadOnlyList<ParsedModelBin> exteriorParts, Vector3 wheelPos)
    {
        foreach (var part in exteriorParts)
        {
            var src = part.SourceName.ToLowerInvariant();
            if (!src.Contains("controlarm") && !src.Contains("suspension"))
                continue;

            foreach (var sm in part.SubMeshes)
            {
                foreach (var v in sm.Vertices)
                {
                    var p = v.Position;
                    if (!float.IsFinite(p.X) || !float.IsFinite(p.Y) || !float.IsFinite(p.Z)) continue;
                    if (MathF.Abs(p.Z - wheelPos.Z) <= 0.45f && p.Y <= wheelPos.Y + 0.06f)
                        return true;
                }
            }
        }

        return false;
    }

    private readonly record struct AxleArchInfo(
        bool HasFenderX,
        bool HasArchCurve,
        float FenderOuterX,
        float YApex,
        float RArch,
        float YArchCenter);

    private static bool IsBodyShellForArch(ParsedModelBin part, ParsedSubMesh sm)
    {
        var src = part.SourceName.ToLowerInvariant();
        if (src.Contains("mirror") || src.Contains("wing") || src.Contains("spoiler") ||
            src.Contains("undercarriage") || src.Contains("exhaust") || src.Contains("controlarm") ||
            src.Contains("suspension") || src.Contains("wheel") || src.Contains("rotor") ||
            src.Contains("caliper") || src.Contains("interior") || src.Contains("glass") ||
            src.Contains("plate") || src.Contains("antenna") || src.Contains("wiper"))
            return false;

        if (sm.MaterialRole is MaterialRole.Glass or MaterialRole.Light or MaterialRole.Interior or MaterialRole.Rim or MaterialRole.Tire)
            return false;

        var mat = sm.MaterialName.ToLowerInvariant();
        if (mat.Contains("undercarriage") || mat.Contains("backfac") || mat.Contains("frame") || mat.Contains("liner"))
            return false;

        return true;
    }

    private static (float BodyMinY, float BodyMaxY, float BodyHeight) AnalyzeBodyEnvelope(
        IReadOnlyList<ParsedModelBin> exteriorParts,
        float wheelbase)
    {
        var minY = float.MaxValue;
        var maxY = float.MinValue;
        var midMinY = float.MaxValue;
        var midLimit = wheelbase * 0.45f;

        void Scan(bool paintOnly)
        {
            foreach (var part in exteriorParts)
            {
                foreach (var sm in part.SubMeshes)
                {
                    if (!IsBodyShellForArch(part, sm)) continue;
                    if (paintOnly && sm.MaterialRole is not (MaterialRole.BodyPaint or MaterialRole.BodyLivery))
                        continue;

                    foreach (var v in sm.Vertices)
                    {
                        var p = v.Position;
                        if (!float.IsFinite(p.X) || !float.IsFinite(p.Y) || !float.IsFinite(p.Z)) continue;
                        if (p.Y < minY) minY = p.Y;
                        if (p.Y > maxY) maxY = p.Y;
                        if (MathF.Abs(p.Z) < midLimit && p.Y < midMinY)
                            midMinY = p.Y;
                    }
                }
            }
        }

        Scan(paintOnly: true);
        if (minY == float.MaxValue || maxY <= minY)
            Scan(paintOnly: false);

        if (minY == float.MaxValue || maxY <= minY)
            return (0f, 1.3f, 1.3f);

        var bodyMin = midMinY < float.MaxValue ? midMinY : minY;
        var bodyHeight = MathF.Max(0.8f, maxY - minY);
        return (bodyMin, maxY, bodyHeight);
    }

    private static AxleArchInfo AnalyzeAxleArch(
        IReadOnlyList<ParsedModelBin> exteriorParts,
        Vector3 wheelPos,
        float bodyMinY,
        float bodyHeight,
        bool isTallOrOffroad)
    {
        var maxFenderY = bodyMinY + MathF.Min(0.85f, bodyHeight * 0.72f);
        var minFenderY = bodyMinY + 0.04f;
        var absXs = new List<float>(2048);

        void CollectOuterX(bool paintOnly)
        {
            absXs.Clear();
            foreach (var part in exteriorParts)
            {
                foreach (var sm in part.SubMeshes)
                {
                    if (!IsBodyShellForArch(part, sm)) continue;
                    if (paintOnly && sm.MaterialRole is not (MaterialRole.BodyPaint or MaterialRole.BodyLivery))
                        continue;
                    if (!paintOnly && sm.MaterialRole is not (MaterialRole.BodyPaint or MaterialRole.BodyLivery or MaterialRole.Trim))
                        continue;

                    foreach (var v in sm.Vertices)
                    {
                        var p = v.Position;
                        if (!float.IsFinite(p.X) || !float.IsFinite(p.Y) || !float.IsFinite(p.Z)) continue;
                        if (MathF.Abs(p.Z - wheelPos.Z) > 0.55f) continue;
                        if (p.Y < minFenderY || p.Y > maxFenderY) continue;
                        absXs.Add(MathF.Abs(p.X));
                    }
                }
            }
        }

        CollectOuterX(paintOnly: true);
        if (absXs.Count < 20)
            CollectOuterX(paintOnly: false);

        if (absXs.Count < 20)
            return default;

        absXs.Sort();
        var fenderOuterX = absXs[Math.Clamp((int)(absXs.Count * 0.98), 0, absXs.Count - 1)];
        if (fenderOuterX <= 0.50f)
            return default;

        const float halfWindow = 0.68f;
        const float binSize = 0.04f;
        const int binCount = 34;
        var axleBin = binCount / 2;
        var zStart = wheelPos.Z - halfWindow;
        var binMinY = new float[binCount];
        Array.Fill(binMinY, float.MaxValue);

        var xThreshold = fenderOuterX - 0.18f;
        var yLow = bodyMinY - 0.05f;
        var yHigh = bodyMinY + bodyHeight * 0.85f;

        foreach (var part in exteriorParts)
        {
            foreach (var sm in part.SubMeshes)
            {
                if (!IsBodyShellForArch(part, sm)) continue;
                if (sm.MaterialRole is not (MaterialRole.BodyPaint or MaterialRole.BodyLivery or MaterialRole.Trim))
                    continue;

                foreach (var v in sm.Vertices)
                {
                    var p = v.Position;
                    if (!float.IsFinite(p.X) || !float.IsFinite(p.Y) || !float.IsFinite(p.Z)) continue;
                    if (MathF.Abs(p.X) < xThreshold) continue;
                    if (p.Y < yLow || p.Y > yHigh) continue;

                    var relZ = p.Z - zStart;
                    if (relZ < 0f || relZ >= halfWindow * 2f) continue;
                    var b = Math.Clamp((int)(relZ / binSize), 0, binCount - 1);
                    if (p.Y < binMinY[b])
                        binMinY[b] = p.Y;
                }
            }
        }

        // 线性插值填补孤立空桶
        for (var i = 1; i < binCount - 1; i++)
        {
            if (binMinY[i] != float.MaxValue) continue;
            var left = i - 1;
            while (left >= 0 && binMinY[left] == float.MaxValue) left--;
            var right = i + 1;
            while (right < binCount && binMinY[right] == float.MaxValue) right++;
            if (left >= 0 && right < binCount)
            {
                var t = (i - left) / (float)(right - left);
                binMinY[i] = binMinY[left] + t * (binMinY[right] - binMinY[left]);
            }
        }

        // 抗尖峰 yApex：取 |z - wheelPos.Z| <= 0.12m 内有效桶的 25% 分位值并加 +0.012m 弧顶补偿
        var apexSamples = new List<float>(8);
        for (var i = 0; i < binCount; i++)
        {
            if (binMinY[i] == float.MaxValue) continue;
            var bz = zStart + (i + 0.5f) * binSize;
            if (MathF.Abs(bz - wheelPos.Z) <= 0.12f)
                apexSamples.Add(binMinY[i]);
        }

        if (apexSamples.Count == 0)
            return new AxleArchInfo(true, false, fenderOuterX, 0f, 0f, 0f);

        apexSamples.Sort();
        var yApex = apexSamples[apexSamples.Count / 4] + 0.012f;
        if (yApex <= bodyMinY + 0.24f)
            return new AxleArchInfo(true, false, fenderOuterX, 0f, 0f, 0f);

        // 1. 直接赤道半宽 rDirect（以精确轴心桶 axleBin 为中心）
        var yEq = MathF.Max(wheelPos.Y + 0.08f, yApex - 0.34f);
        var hNeg = -1f;
        for (var b = axleBin - 1; b >= 0; b--)
        {
            if (binMinY[b] != float.MaxValue && binMinY[b] <= yEq)
            {
                hNeg = (axleBin - b) * binSize;
                break;
            }
        }

        var hPos = -1f;
        for (var b = axleBin + 1; b < binCount; b++)
        {
            if (binMinY[b] != float.MaxValue && binMinY[b] <= yEq)
            {
                hPos = (b - axleBin) * binSize;
                break;
            }
        }

        var rDirect = 0f;
        var validNeg = hNeg is >= 0.22f and <= 0.64f;
        var validPos = hPos is >= 0.22f and <= 0.64f;
        if (validNeg && validPos && MathF.Max(hNeg, hPos) <= MathF.Min(hNeg, hPos) * 1.45f)
            rDirect = 0.5f * (hNeg + hPos);
        else if (validNeg && hNeg is >= 0.30f and <= 0.56f)
            rDirect = hNeg;
        else if (validPos && hPos is >= 0.30f and <= 0.56f)
            rDirect = hPos;

        // 2. 圆弦方程 r = (w² + d²) / (2d)（从精确 axleBin 出发）
        var chordCandidates = new List<float>(4);
        ReadOnlySpan<float> depths = [0.16f, 0.22f, 0.28f, 0.34f];
        foreach (var d in depths)
        {
            var yCut = yApex - d;
            if (yCut < bodyMinY + 0.02f) continue;

            var dzNeg = -1f;
            for (var b = axleBin - 1; b >= 0; b--)
            {
                if (binMinY[b] != float.MaxValue && binMinY[b] <= yCut)
                {
                    dzNeg = (axleBin - b) * binSize;
                    break;
                }
            }

            var dzPos = -1f;
            for (var b = axleBin + 1; b < binCount; b++)
            {
                if (binMinY[b] != float.MaxValue && binMinY[b] <= yCut)
                {
                    dzPos = (b - axleBin) * binSize;
                    break;
                }
            }

            if (dzNeg is < 0.16f or > 0.64f || dzPos is < 0.16f or > 0.64f)
                continue;

            var maxDz = MathF.Max(dzNeg, dzPos);
            var minDz = MathF.Min(dzNeg, dzPos);
            var w = maxDz > minDz * 1.35f ? minDz : 0.5f * (dzNeg + dzPos);
            var r = (w * w + d * d) / (2f * d);
            if (r is >= 0.30f and <= 0.62f)
                chordCandidates.Add(r);
        }

        var rChord = 0f;
        if (chordCandidates.Count > 0)
        {
            chordCandidates.Sort();
            rChord = chordCandidates[chordCandidates.Count / 2];
        }

        float rArch;
        if (rDirect > 0f && rChord > 0f)
            rArch = (isTallOrOffroad || rDirect > rChord + 0.05f) ? rDirect : 0.5f * (rDirect + rChord);
        else if (rDirect > 0f)
            rArch = rDirect;
        else if (rChord > 0f)
            rArch = rChord;
        else
            return new AxleArchInfo(true, false, fenderOuterX, yApex, 0f, 0f);

        rArch = Math.Clamp(rArch, 0.32f, 0.60f);
        return new AxleArchInfo(true, true, fenderOuterX, yApex, rArch, yApex - rArch);
    }

    private static float ComputeTrackOutset(AxleArchInfo arch, Vector3 wheelPos)
    {
        if (!arch.HasFenderX) return 0f;
        var absWx = MathF.Abs(wheelPos.X);
        var inset = arch.FenderOuterX - absWx;
        if (inset <= 0.065f) return 0f;
        return Math.Clamp(arch.FenderOuterX - 0.028f - absWx, 0f, 0.30f);
    }

    private static float ComputeDroopLift(
        AxleArchInfo arch,
        Vector3 wheelPos,
        float rEst,
        float bodyMinY,
        bool isTallOrOffroad)
    {
        if (!arch.HasArchCurve) return 0f;
        var currentGap = arch.YApex - (wheelPos.Y + rEst);
        var maxAllowedGap = isTallOrOffroad ? 0.28f : 0.11f;
        if (currentGap <= maxAllowedGap) return 0f;

        var targetY = isTallOrOffroad ? arch.YArchCenter - 0.06f : arch.YArchCenter;
        targetY = MathF.Min(targetY, bodyMinY + rEst - 0.035f);
        return Math.Clamp(targetY - wheelPos.Y, 0f, 0.40f);
    }

    private static float EstimateWheelOuterRadius(
        IReadOnlyList<ParsedModelBin> exteriorParts,
        Vector3 wheelPos,
        float wheelbase,
        float rotorR,
        float fenderOuterX = 0f)
    {
        var absWx = MathF.Abs(wheelPos.X);
        var signWx = wheelPos.X >= 0f ? 1f : -1f;
        var xMin = fenderOuterX > 0.50f ? fenderOuterX - 0.16f : absWx * 0.86f;
        var hArch = float.MaxValue;
        var vArch = float.MaxValue;

        foreach (var part in exteriorParts)
        {
            foreach (var sm in part.SubMeshes)
            {
                if (!IsBodyShellForArch(part, sm)) continue;
                foreach (var v in sm.Vertices)
                {
                    var p = v.Position;
                    if (!float.IsFinite(p.X) || !float.IsFinite(p.Y) || !float.IsFinite(p.Z)) continue;
                    if (fenderOuterX > 0.50f)
                    {
                        if (MathF.Abs(p.X) < xMin) continue;
                    }
                    else if (p.X * signWx < xMin)
                    {
                        continue;
                    }

                    var dz = MathF.Abs(p.Z - wheelPos.Z);
                    var dy = p.Y - wheelPos.Y;

                    if (MathF.Abs(dy) <= 0.10f && dz >= 0.22f && dz <= 0.78f && dz < hArch)
                        hArch = dz;

                    if (dz <= 0.14f && dy >= 0.22f && dy <= 0.85f && dy < vArch)
                        vArch = dy;
                }
            }
        }

        if (hArch < 50f)
        {
            var r = hArch * 0.93f;
            if (vArch < 50f && vArch < r)
                r = Math.Max(vArch * 0.96f, rotorR * 1.35f);
            return Math.Clamp(r, 0.30f, 0.58f);
        }

        if (vArch < 50f)
            return Math.Clamp(vArch * 0.78f, 0.30f, 0.56f);

        return Math.Clamp(Math.Max(wheelbase * 0.135f, rotorR * 1.65f), 0.31f, 0.48f);
    }

    private static float EstimateTireWidth(
        Vector3 wheelPos,
        List<(string Corner, Vector3 Pos, float Radius)> axleRotors,
        float rOuter,
        bool isRear)
    {
        var minW = isRear ? rOuter * 0.76f : rOuter * 0.68f;
        var maxW = rOuter * 1.00f;
        if (axleRotors.Count > 0)
        {
            var dx = axleRotors.Average(r => MathF.Abs(wheelPos.X - r.Pos.X));
            if (dx >= 0.055f)
                return Math.Clamp(dx * 2.4f, minW, maxW);
        }

        return isRear
            ? Math.Clamp(rOuter * 0.80f, 0.22f, 0.46f)
            : Math.Clamp(rOuter * 0.72f, 0.20f, 0.42f);
    }

    private static Matrix4x4? ResolveExtraTransform(CarBinModelRef model, IReadOnlyDictionary<string, Matrix4x4> skelBones)
    {
        if (!IsNearIdentity(model.Transform))
            return model.Transform;

        if (!string.IsNullOrWhiteSpace(model.ParentBoneName) &&
            !model.ParentBoneName.Equals("<root>", StringComparison.OrdinalIgnoreCase) &&
            !model.ParentBoneName.Equals("root", StringComparison.OrdinalIgnoreCase) &&
            skelBones.TryGetValue(model.ParentBoneName, out var boneWorld) &&
            !IsNearIdentity(boneWorld))
        {
            return boneWorld;
        }

        return null;
    }

    private static bool IsNearIdentity(Matrix4x4 m)
    {
        const float eps = 1e-4f;
        return MathF.Abs(m.M11 - 1f) < eps && MathF.Abs(m.M22 - 1f) < eps && MathF.Abs(m.M33 - 1f) < eps &&
               MathF.Abs(m.M12) < eps && MathF.Abs(m.M13) < eps && MathF.Abs(m.M21) < eps &&
               MathF.Abs(m.M23) < eps && MathF.Abs(m.M31) < eps && MathF.Abs(m.M32) < eps &&
               MathF.Abs(m.M41) < eps && MathF.Abs(m.M42) < eps && MathF.Abs(m.M43) < eps;
    }

    private static float Determinant3x3(Matrix4x4 m) =>
        m.M11 * (m.M22 * m.M33 - m.M23 * m.M32) -
        m.M12 * (m.M21 * m.M33 - m.M23 * m.M31) +
        m.M13 * (m.M21 * m.M32 - m.M22 * m.M31);

    private static uint[] MaybeFlipWinding(uint[] indices, bool flip)
    {
        if (!flip) return indices;
        var outIdx = new uint[indices.Length];
        Array.Copy(indices, outIdx, indices.Length);
        for (var i = 0; i + 2 < outIdx.Length; i += 3)
            (outIdx[i + 1], outIdx[i + 2]) = (outIdx[i + 2], outIdx[i + 1]);
        return outIdx;
    }

    private static ParsedModelBin TransformModelByMatrix(ParsedModelBin src, string instanceName, Matrix4x4 matrix)
    {
        var flip = Determinant3x3(matrix) < 0f;
        var subMeshes = new List<ParsedSubMesh>(src.SubMeshes.Count);
        foreach (var sm in src.SubMeshes)
        {
            var verts = new DecodedVertex[sm.Vertices.Length];
            for (var i = 0; i < sm.Vertices.Length; i++)
            {
                var v = sm.Vertices[i];
                var np = Vector3.Transform(v.Position, matrix);
                var nn = Vector3.TransformNormal(v.Normal, matrix);
                var lenSq = nn.LengthSquared();
                nn = float.IsFinite(lenSq) && lenSq > 1e-8f ? nn / MathF.Sqrt(lenSq) : Vector3.UnitY;
                verts[i] = new DecodedVertex(np, nn, v.Uvs);
            }

            subMeshes.Add(new ParsedSubMesh
            {
                Name = sm.Name,
                MaterialId = sm.MaterialId,
                MaterialName = sm.MaterialName,
                MaterialRole = sm.MaterialRole,
                BadgeTextureName = sm.BadgeTextureName,
                BadgeAlphaTextureName = sm.BadgeAlphaTextureName,
                BadgeTexturePath = sm.BadgeTexturePath,
                BadgeAlphaTexturePath = sm.BadgeAlphaTexturePath,
                BadgeRmaoTexturePath = sm.BadgeRmaoTexturePath,
                BadgeNormalTexturePath = sm.BadgeNormalTexturePath,
                BadgeTintRgb = sm.BadgeTintRgb,
                LodStart = sm.LodStart,
                LodEnd = sm.LodEnd,
                UvChannelCount = sm.UvChannelCount,
                Vertices = verts,
                Indices = MaybeFlipWinding(sm.Indices, flip),
            });
        }

        return new ParsedModelBin
        {
            SourceName = instanceName,
            GrubVersion = src.GrubVersion,
            ChunkVersions = src.ChunkVersions,
            Materials = src.Materials,
            SubMeshes = subMeshes,
        };
    }

    private static ParsedModelBin TransformRimWithCarbinMatrix(
        ParsedModelBin src,
        string instanceName,
        Matrix4x4 matrix,
        float width,
        float rimScale)
    {
        var invW = width > 1e-5f ? 1f / width : 1f;
        var invR = rimScale > 1e-5f ? 1f / rimScale : 1f;
        var flip = Determinant3x3(matrix) < 0f;
        var subMeshes = new List<ParsedSubMesh>(src.SubMeshes.Count);

        foreach (var sm in src.SubMeshes)
        {
            var verts = new DecodedVertex[sm.Vertices.Length];
            for (var i = 0; i < sm.Vertices.Length; i++)
            {
                var v = sm.Vertices[i];
                var lp = new Vector3(v.Position.X * width, v.Position.Y * rimScale, v.Position.Z * rimScale);
                var ln = new Vector3(v.Normal.X * invW, v.Normal.Y * invR, v.Normal.Z * invR);
                var np = Vector3.Transform(lp, matrix);
                var nn = Vector3.TransformNormal(ln, matrix);
                var lenSq = nn.LengthSquared();
                nn = float.IsFinite(lenSq) && lenSq > 1e-8f ? nn / MathF.Sqrt(lenSq) : Vector3.UnitX;
                verts[i] = new DecodedVertex(np, nn, v.Uvs);
            }

            var role = sm.MaterialRole == MaterialRole.Other ? MaterialRole.Rim : sm.MaterialRole;
            if (role == MaterialRole.Badge)
            {
                for (var i = 0; i < verts.Length; i++)
                    verts[i] = verts[i] with { Position = verts[i].Position + verts[i].Normal * 0.0005f };
            }
            subMeshes.Add(new ParsedSubMesh
            {
                Name = $"{instanceName}_{sm.Name}",
                MaterialId = sm.MaterialId,
                MaterialName = sm.MaterialName,
                MaterialRole = role,
                BadgeTextureName = sm.BadgeTextureName,
                BadgeAlphaTextureName = sm.BadgeAlphaTextureName,
                BadgeTexturePath = sm.BadgeTexturePath,
                BadgeAlphaTexturePath = sm.BadgeAlphaTexturePath,
                BadgeRmaoTexturePath = sm.BadgeRmaoTexturePath,
                BadgeNormalTexturePath = sm.BadgeNormalTexturePath,
                BadgeTintRgb = sm.BadgeTintRgb,
                LodStart = sm.LodStart,
                LodEnd = sm.LodEnd,
                UvChannelCount = sm.UvChannelCount,
                Vertices = verts,
                Indices = MaybeFlipWinding(sm.Indices, flip),
            });
        }

        return new ParsedModelBin
        {
            SourceName = instanceName,
            GrubVersion = src.GrubVersion,
            ChunkVersions = src.ChunkVersions,
            Materials = src.Materials,
            SubMeshes = subMeshes,
        };
    }

    private static ParsedModelBin TransformTireWithCarbinMatrix(
        ParsedModelBin src,
        string instanceName,
        Matrix4x4 matrix,
        float width,
        float tireInnerR,
        float tireOuterR,
        float targetRimR,
        float targetOuterR)
    {
        var srcSpan = tireOuterR - tireInnerR;
        var dstSpan = targetOuterR - targetRimR;
        var flip = Determinant3x3(matrix) < 0f;
        var subMeshes = new List<ParsedSubMesh>(src.SubMeshes.Count);

        foreach (var sm in src.SubMeshes)
        {
            var verts = new DecodedVertex[sm.Vertices.Length];
            for (var i = 0; i < sm.Vertices.Length; i++)
            {
                var v = sm.Vertices[i];
                var p = v.Position;
                var r = MathF.Sqrt(p.Y * p.Y + p.Z * p.Z);
                var t = srcSpan > 1e-5f ? Math.Clamp((r - tireInnerR) / srcSpan, 0f, 1f) : 0f;
                var newR = targetRimR + t * dstSpan;
                var rFactor = r > 1e-5f ? newR / r : 1f;

                var lp = new Vector3(p.X * width, p.Y * rFactor, p.Z * rFactor);
                var np = Vector3.Transform(lp, matrix);
                var nn = Vector3.TransformNormal(v.Normal, matrix);
                var lenSq = nn.LengthSquared();
                nn = float.IsFinite(lenSq) && lenSq > 1e-8f ? nn / MathF.Sqrt(lenSq) : Vector3.UnitY;
                verts[i] = new DecodedVertex(np, nn, v.Uvs);
            }

            subMeshes.Add(new ParsedSubMesh
            {
                Name = $"{instanceName}_{sm.Name}",
                MaterialId = sm.MaterialId,
                MaterialName = sm.MaterialName,
                MaterialRole = MaterialRole.Tire,
                LodStart = sm.LodStart,
                LodEnd = sm.LodEnd,
                UvChannelCount = sm.UvChannelCount,
                Vertices = verts,
                Indices = MaybeFlipWinding(sm.Indices, flip),
            });
        }

        return new ParsedModelBin
        {
            SourceName = instanceName,
            GrubVersion = src.GrubVersion,
            ChunkVersions = src.ChunkVersions,
            Materials = src.Materials,
            SubMeshes = subMeshes,
        };
    }

    private static ParsedModelBin OverrideRoleIfOther(ParsedModelBin src, MaterialRole fallbackRole) =>
        new()
        {
            SourceName = src.SourceName,
            GrubVersion = src.GrubVersion,
            ChunkVersions = src.ChunkVersions,
            Materials = src.Materials,
            SubMeshes = src.SubMeshes.Select(sm => sm.MaterialRole != MaterialRole.Other ? sm : new ParsedSubMesh
            {
                Name = sm.Name,
                MaterialId = sm.MaterialId,
                MaterialName = sm.MaterialName,
                MaterialRole = fallbackRole,
                LodStart = sm.LodStart,
                LodEnd = sm.LodEnd,
                UvChannelCount = sm.UvChannelCount,
                Vertices = sm.Vertices,
                Indices = sm.Indices,
            }).ToList(),
        };

    private static ParsedModelBin OverrideAllRoles(ParsedModelBin src, MaterialRole role) =>
        new()
        {
            SourceName = src.SourceName,
            GrubVersion = src.GrubVersion,
            ChunkVersions = src.ChunkVersions,
            Materials = src.Materials,
            SubMeshes = src.SubMeshes.Select(sm => new ParsedSubMesh
            {
                Name = sm.Name,
                MaterialId = sm.MaterialId,
                MaterialName = sm.MaterialName,
                MaterialRole = sm.MaterialRole == MaterialRole.Badge ? MaterialRole.Badge : role,
                BadgeTextureName = sm.BadgeTextureName,
                BadgeAlphaTextureName = sm.BadgeAlphaTextureName,
                BadgeTexturePath = sm.BadgeTexturePath,
                BadgeAlphaTexturePath = sm.BadgeAlphaTexturePath,
                BadgeRmaoTexturePath = sm.BadgeRmaoTexturePath,
                BadgeNormalTexturePath = sm.BadgeNormalTexturePath,
                BadgeTintRgb = sm.BadgeTintRgb,
                LodStart = sm.LodStart,
                LodEnd = sm.LodEnd,
                UvChannelCount = sm.UvChannelCount,
                Vertices = sm.Vertices,
                Indices = sm.Indices,
            }).ToList(),
        };

    private static ParsedModelBin? TryLoadSharedTire(string zipPath)
    {
        var carsDir = Path.GetDirectoryName(zipPath);
        if (string.IsNullOrWhiteSpace(carsDir)) return null;
        var tireZipPath = Path.Combine(carsDir, "_library", "scene", "tires", "tire_a.zip");
        if (!File.Exists(tireZipPath)) return null;

        try
        {
            using var tireZip = ZipFile.OpenRead(tireZipPath);
            var tireEntry = tireZip.Entries.FirstOrDefault(e =>
                    e.Name.Equals("tireL_a.modelbin", StringComparison.OrdinalIgnoreCase))
                ?? tireZip.Entries.FirstOrDefault(e =>
                    e.FullName.EndsWith(".modelbin", StringComparison.OrdinalIgnoreCase));
            return tireEntry is not null
                ? ModelBinParser.Parse(ReadEntryBytes(tireEntry), tireEntry.FullName, lod0Only: true)
                : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static (float MinR, float MaxR) MeasureMinMaxRadialYz(ParsedModelBin model)
    {
        var minR = float.MaxValue;
        var maxR = 0f;
        foreach (var sm in model.SubMeshes)
        {
            foreach (var v in sm.Vertices)
            {
                var r = MathF.Sqrt(v.Position.Y * v.Position.Y + v.Position.Z * v.Position.Z);
                if (!float.IsFinite(r)) continue;
                if (r < minR) minR = r;
                if (r > maxR) maxR = r;
            }
        }
        return minR == float.MaxValue ? (0.140f, 0.225f) : (minR, maxR);
    }

    internal static string? ExtractCornerToken(string text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        if (text.Contains("LF", StringComparison.OrdinalIgnoreCase)) return "LF";
        if (text.Contains("RF", StringComparison.OrdinalIgnoreCase)) return "RF";
        if (text.Contains("LM", StringComparison.OrdinalIgnoreCase)) return "LM";
        if (text.Contains("RM", StringComparison.OrdinalIgnoreCase)) return "RM";
        if (text.Contains("LR", StringComparison.OrdinalIgnoreCase)) return "LR";
        if (text.Contains("RR", StringComparison.OrdinalIgnoreCase)) return "RR";
        return null;
    }

    private static void LoadFromPathFallback(
        ZipArchive archive,
        string zipPath,
        string slug,
        List<ParsedModelBin> parts,
        bool includeAllExterior,
        bool includeWheels)
    {
        var slugParts = slug.Split('_', StringSplitOptions.RemoveEmptyEntries);
        var slugPrefix = slugParts.Length >= 2 ? $"{slugParts[0]}_{slugParts[1]}" : slug;

        // 收集所有外观候选（同时支持 Scene/Exterior/... 与共享平台 Scene/_library/Scene/<platform>/Scene/Exterior/...）
        var candidates = new List<(ZipArchiveEntry Entry, string Norm, string RelKey, int Priority, bool IsStock)>();
        foreach (var entry in archive.Entries)
        {
            if (!entry.FullName.EndsWith(".modelbin", StringComparison.OrdinalIgnoreCase)) continue;
            var norm = entry.FullName.Replace('\\', '/');

            if (norm.EndsWith("_skeleton.modelbin", StringComparison.OrdinalIgnoreCase)) continue;
            if (norm.EndsWith("ProxyLOD.modelbin", StringComparison.OrdinalIgnoreCase)) continue;
            if (norm.EndsWith("__SLOD.modelbin", StringComparison.OrdinalIgnoreCase)) continue;
            if (norm.EndsWith("_race.modelbin", StringComparison.OrdinalIgnoreCase)) continue;
            if (norm.Contains("_rally", StringComparison.OrdinalIgnoreCase)) continue;
            if (norm.Contains("/interior/", StringComparison.OrdinalIgnoreCase)) continue;
            if (norm.Contains("mudflaps", StringComparison.OrdinalIgnoreCase)) continue;
            if (norm.Contains("roofvent_", StringComparison.OrdinalIgnoreCase)) continue;
            if (norm.Contains("rollcage", StringComparison.OrdinalIgnoreCase)) continue;

            if (!includeAllExterior && !norm.Contains("Livery", StringComparison.OrdinalIgnoreCase))
                continue;

            var extIdx = norm.IndexOf(ExteriorSegment, StringComparison.OrdinalIgnoreCase);
            if (extIdx < 0) continue;

            var relKey = norm[(extIdx + ExteriorSegment.Length)..].ToLowerInvariant();
            var stem = Path.GetFileNameWithoutExtension(norm);
            var hasVariantSuffix = stem.Length >= 3 && stem[^2] == '_' && char.IsLetter(stem[^1]);
            var isStock = !hasVariantSuffix || char.ToLowerInvariant(stem[^1]) == 'a';

            var priority = norm.StartsWith("Scene/exterior/", StringComparison.OrdinalIgnoreCase)
                ? 0
                : (norm.Contains(slug, StringComparison.OrdinalIgnoreCase) ||
                   norm.Contains(slugPrefix, StringComparison.OrdinalIgnoreCase)
                    ? 1
                    : 2);

            candidates.Add((entry, norm, relKey, priority, isStock));
        }

        // 第一轮优先原厂 _a 变体，按相对路径去重并选优先级最高的路径
        var selected = new Dictionary<string, (ZipArchiveEntry Entry, string Norm, int Priority)>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in candidates.Where(c => c.IsStock))
        {
            if (!selected.TryGetValue(c.RelKey, out var existing) || c.Priority < existing.Priority)
                selected[c.RelKey] = (c.Entry, c.Norm, c.Priority);
        }

        // 兜底：若赛车包内没有任何 _a 变体，按 (目录/基础名) 取首个变体
        if (selected.Count == 0 && candidates.Count > 0)
        {
            foreach (var c in candidates)
            {
                var dir = Path.GetDirectoryName(c.RelKey)?.Replace('\\', '/') ?? string.Empty;
                var stem = Path.GetFileNameWithoutExtension(c.RelKey);
                var baseStem = stem.Length >= 3 && stem[^2] == '_' && char.IsLetter(stem[^1]) ? stem[..^2] : stem;
                var baseKey = $"{dir}/{baseStem}";
                if (!selected.TryGetValue(baseKey, out var existing) || c.Priority < existing.Priority)
                    selected[baseKey] = (c.Entry, c.Norm, c.Priority);
            }
        }

        foreach (var (_, item) in selected.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            var bytes = ReadEntryBytes(item.Entry);
            try
            {
                var parsed = ModelBinParser.Parse(bytes, item.Norm, lod0Only: true);
                if (parsed.SubMeshes.Count > 0)
                    parts.Add(parsed);
            }
            catch (Exception)
            {
                // 单个非关键附件解析异常不阻断整车摸底
            }
        }

        if (includeWheels)
            TryAppendWheels(archive, zipPath, parts);
    }

    public static IReadOnlyDictionary<string, Vector3> TryReadWheelLocators(ZipArchive archive)
    {
        var entry = archive.Entries.FirstOrDefault(e =>
            e.FullName.EndsWith("Locators.xml", StringComparison.OrdinalIgnoreCase));
        if (entry is null) return new Dictionary<string, Vector3>(StringComparer.OrdinalIgnoreCase);

        try
        {
            using var stream = entry.Open();
            using var reader = new StreamReader(stream);
            return TryReadWheelLocators(reader.ReadToEnd());
        }
        catch (Exception)
        {
            return new Dictionary<string, Vector3>(StringComparer.OrdinalIgnoreCase);
        }
    }

    public static IReadOnlyDictionary<string, Vector3> TryReadWheelLocators(string xmlText)
    {
        var result = new Dictionary<string, Vector3>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(xmlText)) return result;

        foreach (Match block in LocatorBlockRegex().Matches(xmlText))
        {
            var nameMatch = WheelNameRegex().Match(block.Value);
            if (!nameMatch.Success) continue;

            var corner = nameMatch.Groups[1].Value.ToUpperInvariant();
            float x = 0f, y = 0f, z = 0f;
            var found = 0;

            foreach (Match tm in TransformTranslationRegex().Matches(block.Value))
            {
                if (!float.TryParse(tm.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) || !float.IsFinite(v))
                    continue;

                switch (tm.Groups[1].Value)
                {
                    case "1": x = v; found |= 1; break;
                    case "2": y = v; found |= 2; break;
                    case "3": z = v; found |= 4; break;
                }
            }

            if (found == 7)
                result[corner] = new Vector3(x, y, z);
        }

        return result;
    }

    private static void TryAppendWheels(ZipArchive archive, string zipPath, List<ParsedModelBin> parts)
    {
        var locators = TryReadWheelLocators(archive);
        if (locators.Count == 0) return;

        // 寻找原厂轮毂（优先 wheelLF）
        var wheelEntry = archive.Entries
            .Where(e => e.FullName.EndsWith(".modelbin", StringComparison.OrdinalIgnoreCase))
            .Where(e => e.FullName.Replace('\\', '/').Contains("/wheels/", StringComparison.OrdinalIgnoreCase))
            .Where(e => !e.FullName.EndsWith("__SLOD.modelbin", StringComparison.OrdinalIgnoreCase) &&
                        !e.FullName.EndsWith("ProxyLOD.modelbin", StringComparison.OrdinalIgnoreCase) &&
                        !e.FullName.EndsWith("_skeleton.modelbin", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(e => e.FullName.Contains("wheelLF", StringComparison.OrdinalIgnoreCase))
            .FirstOrDefault();

        ParsedModelBin? rimModel = null;
        if (wheelEntry is not null)
        {
            try
            {
                rimModel = ParseWheelModelWithBadgeFallback(ReadEntryBytes(wheelEntry), wheelEntry.FullName);
            }
            catch (Exception) { /* 轮毂异常不阻断车身 */ }
        }

        // 读取共享轮胎 tire_a.zip
        ParsedModelBin? tireModel = null;
        var carsDir = Path.GetDirectoryName(zipPath);
        if (!string.IsNullOrWhiteSpace(carsDir))
        {
            var tireZipPath = Path.Combine(carsDir, "_library", "scene", "tires", "tire_a.zip");
            if (File.Exists(tireZipPath))
            {
                try
                {
                    using var tireZip = ZipFile.OpenRead(tireZipPath);
                    var tireEntry = tireZip.Entries.FirstOrDefault(e =>
                            e.Name.Equals("tireL_a.modelbin", StringComparison.OrdinalIgnoreCase))
                        ?? tireZip.Entries.FirstOrDefault(e =>
                            e.FullName.EndsWith(".modelbin", StringComparison.OrdinalIgnoreCase));
                    if (tireEntry is not null)
                        tireModel = ModelBinParser.Parse(ReadEntryBytes(tireEntry), tireEntry.FullName, lod0Only: true);
                }
                catch (Exception) { /* 轮胎缺失不阻断 */ }
            }
        }

        // 读取刹车盘（如存在，已是真实米制）
        var rotors = new Dictionary<string, ParsedModelBin>(StringComparer.OrdinalIgnoreCase);
        var rotorMaxR = 0f;
        foreach (var corner in new[] { "LF", "RF", "LR", "RR" })
        {
            var token = $"rotor{corner}";
            var re = archive.Entries.FirstOrDefault(e =>
                e.FullName.EndsWith(".modelbin", StringComparison.OrdinalIgnoreCase) &&
                e.FullName.Replace('\\', '/').Contains("/brakes/rotors/", StringComparison.OrdinalIgnoreCase) &&
                e.FullName.Contains(token, StringComparison.OrdinalIgnoreCase) &&
                !e.FullName.EndsWith("__SLOD.modelbin", StringComparison.OrdinalIgnoreCase));
            if (re is null) continue;

            try
            {
                var rm = ModelBinParser.Parse(ReadEntryBytes(re), re.FullName, lod0Only: true);
                if (rm.SubMeshes.Count > 0)
                {
                    rotors[corner] = rm;
                    rotorMaxR = Math.Max(rotorMaxR, MeasureMaxRadialYz(rm));
                }
            }
            catch (Exception) { /* 忽略单个刹车盘 */ }
        }

        if (rimModel is null && tireModel is null && rotors.Count == 0) return;

        // 估算轮胎外径（根据车身最低 Y 与轮轴定位点 Y 差值）
        var bodyMinY = float.MaxValue;
        foreach (var part in parts)
        {
            foreach (var sm in part.SubMeshes)
            {
                foreach (var v in sm.Vertices)
                {
                    if (float.IsFinite(v.Position.Y) && v.Position.Y < bodyMinY)
                        bodyMinY = v.Position.Y;
                }
            }
        }
        if (bodyMinY == float.MaxValue) bodyMinY = 0f;

        var avgWheelY = locators.Values.Average(v => v.Y);
        var estimatedOuterR = Math.Clamp(avgWheelY - bodyMinY + 0.075f, 0.29f, 0.44f);
        var rimMaxR = rimModel is not null ? MeasureMaxRadialYz(rimModel) : 0f;
        var tireMaxR = tireModel is not null ? MeasureMaxRadialYz(tireModel) : 0f;

        var radScale = tireMaxR > 0.01f
            ? estimatedOuterR / tireMaxR
            : (rimMaxR > 0.01f ? (estimatedOuterR * 0.622f) / rimMaxR : 1f);

        if (rimMaxR > 0.01f && rotorMaxR > 0.01f)
            radScale = Math.Max(radScale, (rotorMaxR * 1.08f) / rimMaxR);

        var frontWidth = Math.Clamp(estimatedOuterR * 0.72f, 0.19f, 0.34f);
        var rearWidth = Math.Clamp(estimatedOuterR * 0.78f, 0.20f, 0.38f);

        foreach (var (corner, loc) in locators)
        {
            var isRight = loc.X > 0f;
            var isRear = corner is "LR" or "RR";
            var width = isRear ? rearWidth : frontWidth;

            if (rimModel is not null)
                parts.Add(TransformWheelModel(rimModel, $"wheel_{corner}", loc, width, radScale, isRight, fallbackOtherTo: MaterialRole.Rim));

            if (tireModel is not null)
                parts.Add(TransformWheelModel(tireModel, $"tire_{corner}", loc, width, radScale, isRight, overrideAllRole: MaterialRole.Tire));

            if (rotors.TryGetValue(corner, out var rotor))
                parts.Add(TranslateModel(rotor, $"rotor_{corner}", new Vector3(isRight ? loc.X - 0.06f : loc.X + 0.06f, loc.Y, loc.Z), MaterialRole.Rim));
        }
    }

    private static float MeasureMaxRadialYz(ParsedModelBin model)
    {
        var maxR = 0f;
        foreach (var sm in model.SubMeshes)
        {
            foreach (var v in sm.Vertices)
            {
                var r = MathF.Sqrt(v.Position.Y * v.Position.Y + v.Position.Z * v.Position.Z);
                if (float.IsFinite(r) && r > maxR) maxR = r;
            }
        }
        return maxR;
    }

    private static ParsedModelBin TransformWheelModel(
        ParsedModelBin src,
        string instanceName,
        Vector3 loc,
        float width,
        float radScale,
        bool flipRight,
        MaterialRole? overrideAllRole = null,
        MaterialRole? fallbackOtherTo = null)
    {
        var invW = width > 1e-5f ? 1f / width : 1f;
        var invR = radScale > 1e-5f ? 1f / radScale : 1f;
        var subMeshes = new List<ParsedSubMesh>(src.SubMeshes.Count);

        foreach (var sm in src.SubMeshes)
        {
            var verts = new DecodedVertex[sm.Vertices.Length];
            for (var i = 0; i < sm.Vertices.Length; i++)
            {
                var v = sm.Vertices[i];
                var p = v.Position;
                var n = v.Normal;

                Vector3 np, nn;
                if (!flipRight)
                {
                    np = new Vector3(loc.X + p.X * width, loc.Y + p.Y * radScale, loc.Z + p.Z * radScale);
                    nn = new Vector3(n.X * invW, n.Y * invR, n.Z * invR);
                }
                else
                {
                    // 绕 Y 轴旋转 180°（det=+1，保持三角形正面朝外绕序）
                    np = new Vector3(loc.X - p.X * width, loc.Y + p.Y * radScale, loc.Z - p.Z * radScale);
                    nn = new Vector3(-n.X * invW, n.Y * invR, -n.Z * invR);
                }

                var nLenSq = nn.LengthSquared();
                nn = float.IsFinite(nLenSq) && nLenSq > 1e-8f ? nn / MathF.Sqrt(nLenSq) : Vector3.UnitX;
                verts[i] = new DecodedVertex(np, nn, v.Uvs);
            }

            var role = sm.MaterialRole == MaterialRole.Badge
                ? MaterialRole.Badge
                : (overrideAllRole ?? (sm.MaterialRole == MaterialRole.Other && fallbackOtherTo.HasValue
                    ? fallbackOtherTo.Value
                    : sm.MaterialRole));

            if (role == MaterialRole.Badge)
            {
                for (var i = 0; i < verts.Length; i++)
                    verts[i] = verts[i] with { Position = verts[i].Position + verts[i].Normal * 0.0005f };
            }

            subMeshes.Add(new ParsedSubMesh
            {
                Name = $"{instanceName}_{sm.Name}",
                MaterialId = sm.MaterialId,
                MaterialName = sm.MaterialName,
                MaterialRole = role,
                BadgeTextureName = sm.BadgeTextureName,
                BadgeAlphaTextureName = sm.BadgeAlphaTextureName,
                BadgeTexturePath = sm.BadgeTexturePath,
                BadgeAlphaTexturePath = sm.BadgeAlphaTexturePath,
                BadgeRmaoTexturePath = sm.BadgeRmaoTexturePath,
                BadgeNormalTexturePath = sm.BadgeNormalTexturePath,
                BadgeTintRgb = sm.BadgeTintRgb,
                LodStart = sm.LodStart,
                LodEnd = sm.LodEnd,
                UvChannelCount = sm.UvChannelCount,
                Vertices = verts,
                Indices = sm.Indices,
            });
        }

        return new ParsedModelBin
        {
            SourceName = instanceName,
            GrubVersion = src.GrubVersion,
            ChunkVersions = src.ChunkVersions,
            Materials = src.Materials,
            SubMeshes = subMeshes,
        };
    }

    private static ParsedModelBin TranslateModel(ParsedModelBin src, string instanceName, Vector3 offset, MaterialRole overrideAllRole)
    {
        var subMeshes = new List<ParsedSubMesh>(src.SubMeshes.Count);
        foreach (var sm in src.SubMeshes)
        {
            var verts = new DecodedVertex[sm.Vertices.Length];
            for (var i = 0; i < sm.Vertices.Length; i++)
            {
                var v = sm.Vertices[i];
                verts[i] = new DecodedVertex(v.Position + offset, v.Normal, v.Uvs);
            }

            subMeshes.Add(new ParsedSubMesh
            {
                Name = $"{instanceName}_{sm.Name}",
                MaterialId = sm.MaterialId,
                MaterialName = sm.MaterialName,
                MaterialRole = sm.MaterialRole == MaterialRole.Badge ? MaterialRole.Badge : overrideAllRole,
                BadgeTextureName = sm.BadgeTextureName,
                BadgeAlphaTextureName = sm.BadgeAlphaTextureName,
                BadgeTexturePath = sm.BadgeTexturePath,
                BadgeAlphaTexturePath = sm.BadgeAlphaTexturePath,
                BadgeRmaoTexturePath = sm.BadgeRmaoTexturePath,
                BadgeNormalTexturePath = sm.BadgeNormalTexturePath,
                BadgeTintRgb = sm.BadgeTintRgb,
                LodStart = sm.LodStart,
                LodEnd = sm.LodEnd,
                UvChannelCount = sm.UvChannelCount,
                Vertices = verts,
                Indices = sm.Indices,
            });
        }

        return new ParsedModelBin
        {
            SourceName = instanceName,
            GrubVersion = src.GrubVersion,
            ChunkVersions = src.ChunkVersions,
            Materials = src.Materials,
            SubMeshes = subMeshes,
        };
    }

    public static LiveryMasksDefinition? TryReadMasksXml(ZipArchive archive)
    {
        var entry = archive.Entries.FirstOrDefault(e =>
            string.Equals(e.FullName.Replace('\\', '/'), "LiveryMasks/Masks.xml", StringComparison.OrdinalIgnoreCase));
        if (entry is null) return null;

        try
        {
            using var stream = entry.Open();
            var doc = XDocument.Load(stream);
            var root = doc.Root;
            if (root is null) return null;

            var zones = new Dictionary<string, LiveryMaskZone>(StringComparer.OrdinalIgnoreCase);
            foreach (var el in root.Elements())
            {
                var name = el.Name.LocalName;
                var valid = bool.TryParse(el.Attribute("valid")?.Value, out var v) && v;
                zones[name] = new LiveryMaskZone(
                    name,
                    valid,
                    AttrF(el, "xorigin"),
                    AttrF(el, "yorigin"),
                    AttrF(el, "top"),
                    AttrF(el, "bottom"),
                    AttrF(el, "left"),
                    AttrF(el, "right"),
                    el.Attribute("xAxis")?.Value ?? "+x",
                    el.Attribute("yAxis")?.Value ?? "+y",
                    AttrF(el, "xScale", 1f),
                    AttrF(el, "yScale", 1f),
                    AttrF(el, "rotation"));
            }

            return new LiveryMasksDefinition(zones);
        }
        catch (Exception)
        {
            return null;
        }
    }

    public static DecodedTexture? TryDecodeMaskTexture(string zipPath, string zoneName)
    {
        using var archive = ZipFile.OpenRead(zipPath);
        var entry = archive.Entries.FirstOrDefault(e =>
            string.Equals(e.FullName.Replace('\\', '/'), $"LiveryMasks/{zoneName}.swatchbin", StringComparison.OrdinalIgnoreCase));
        if (entry is null) return null;

        var bytes = ReadEntryBytes(entry);
        return BurGTexture.TryDecode(bytes, out var tex, out _) ? tex : null;
    }

    public static void EnsureSupportedCompression(ZipArchive archive)
    {
        foreach (var entry in archive.Entries)
        {
            if (entry.Length == 0) continue;
            // 验证压缩方法是否可被 .NET ZipArchive 读取（Store/Deflate）
            using var _ = entry.Open();
            break;
        }
    }

    public static byte[] ReadEntryBytes(ZipArchiveEntry entry)
    {
        using var s = entry.Open();
        using var ms = new MemoryStream((int)Math.Clamp(entry.Length, 0, 64 * 1024 * 1024));
        s.CopyTo(ms);
        return ms.ToArray();
    }

    private static readonly object LibraryTexGate = new();
    private static string? _cachedLibraryTexZipPath;
    private static Dictionary<string, List<string>>? _cachedLibraryTexEntryMap;

    private static ParsedModelBin? ParseWheelModelWithBadgeFallback(byte[] bytes, string entryName)
    {
        var rawRim = ModelBinParser.Parse(bytes, entryName, lod0Only: true);
        var filtered = rawRim.SubMeshes
            .Where(m => !m.Name.Contains("blur", StringComparison.OrdinalIgnoreCase) &&
                        !m.MaterialName.Contains("blur", StringComparison.OrdinalIgnoreCase))
            .ToList();

        var hasBadge = filtered.Any(m => m.MaterialRole == MaterialRole.Badge);
        var hasCapMesh = filtered.Any(m =>
            m.MaterialName.Contains("wheel_badge", StringComparison.OrdinalIgnoreCase)
            || m.MaterialName.Contains("wheel_emblem", StringComparison.OrdinalIgnoreCase)
            || m.MaterialName.Contains("center_cap", StringComparison.OrdinalIgnoreCase)
            || m.MaterialName.Contains("centercap", StringComparison.OrdinalIgnoreCase));

        if (!hasBadge && !hasCapMesh)
        {
            var allLods = ModelBinParser.Parse(bytes, entryName, lod0Only: false);
            var fallbackBadges = allLods.SubMeshes
                .Where(m => m.MaterialRole == MaterialRole.Badge &&
                            !m.Name.Contains("blur", StringComparison.OrdinalIgnoreCase) &&
                            !m.MaterialName.Contains("blur", StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (fallbackBadges.Count > 0)
            {
                var minLod = fallbackBadges.Min(m => m.LodStart);
                filtered.AddRange(fallbackBadges.Where(m => m.LodStart == minLod));
            }
        }

        if (filtered.Count == 0) return null;
        return new ParsedModelBin
        {
            SourceName = rawRim.SourceName,
            GrubVersion = rawRim.GrubVersion,
            ChunkVersions = rawRim.ChunkVersions,
            Materials = rawRim.Materials,
            SubMeshes = filtered,
        };
    }

    private static IReadOnlyDictionary<string, byte[]> LoadBadgeTextures(
        ZipArchive carZip,
        string carZipPath,
        IReadOnlyList<ParsedModelBin> parts)
    {
        var specs = parts
            .SelectMany(p => p.SubMeshes)
            .Where(sm => sm.MaterialRole == MaterialRole.Badge)
            .Select(sm => (
                Base: !string.IsNullOrWhiteSpace(sm.BadgeTexturePath) ? sm.BadgeTexturePath : sm.BadgeTextureName,
                Alpha: !string.IsNullOrWhiteSpace(sm.BadgeAlphaTexturePath) ? sm.BadgeAlphaTexturePath : sm.BadgeAlphaTextureName,
                Rmao: sm.BadgeRmaoTexturePath,
                Normal: sm.BadgeNormalTexturePath,
                TintRgb: sm.BadgeTintRgb,
                Key: ModelBinParser.BuildBadgeTextureKey(sm)))
            .Where(s => !string.IsNullOrWhiteSpace(s.Key))
            .GroupBy(s => s.Key!, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .ToList();

        if (specs.Count == 0)
            return new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);

        var carTexMap = new Dictionary<string, List<ZipArchiveEntry>>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in carZip.Entries)
        {
            if (!e.Name.EndsWith(".swatchbin", StringComparison.OrdinalIgnoreCase)) continue;
            if (!carTexMap.TryGetValue(e.Name, out var list))
            {
                list = [];
                carTexMap[e.Name] = list;
            }
            list.Add(e);
        }

        var libTexZipPath = Path.Combine(Path.GetDirectoryName(carZipPath) ?? string.Empty, "_library", "Textures.zip");
        var allPaths = specs
            .SelectMany(s => new[] { s.Base, s.Alpha, s.Rmao, s.Normal })
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Cast<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var needLibrary = allPaths.Any(p => !carTexMap.ContainsKey(Path.GetFileName(p.Replace('\\', '/')))) && File.Exists(libTexZipPath);

        ZipArchive? libZip = null;
        Dictionary<string, List<string>>? libIndex = null;
        try
        {
            if (needLibrary)
            {
                libIndex = GetOrBuildLibraryTextureIndex(libTexZipPath);
                libZip = ZipFile.OpenRead(libTexZipPath);
            }

            var decodedCache = new Dictionary<string, DecodedTexture?>(StringComparer.OrdinalIgnoreCase);
            DecodedTexture? GetDecoded(string? pathOrName)
            {
                if (string.IsNullOrWhiteSpace(pathOrName)) return null;
                if (decodedCache.TryGetValue(pathOrName, out var cached)) return cached;

                var entry = ResolveTextureEntry(pathOrName, carTexMap, libIndex, libZip);
                if (entry is null)
                {
                    System.Diagnostics.Debug.WriteLine($"[BadgeTex] Missing swatchbin: {pathOrName} ({Path.GetFileName(carZipPath)})");
                    decodedCache[pathOrName] = null;
                    return null;
                }

                var rawBytes = ReadEntryBytes(entry);
                if (!BurGTexture.TryDecode(rawBytes, out var tex, out var err) || tex is null || tex.Width <= 0 || tex.Height <= 0)
                {
                    System.Diagnostics.Debug.WriteLine($"[BadgeTex] Decode failed: {entry.FullName} -> {err}");
                    decodedCache[pathOrName] = null;
                    return null;
                }

                decodedCache[pathOrName] = tex;
                return tex;
            }

            var result = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            foreach (var spec in specs)
            {
                try
                {
                    var baseTex = GetDecoded(spec.Base);
                    var alphaTex = GetDecoded(spec.Alpha);
                    var rmaoTex = GetDecoded(spec.Rmao);
                    var normalTex = GetDecoded(spec.Normal);
                    var outBgra = CompositeBadgeBgra(baseTex, alphaTex, rmaoTex, normalTex, spec.TintRgb, out var outW, out var outH);
                    if (outBgra is null || outW <= 0 || outH <= 0)
                    {
                        System.Diagnostics.Debug.WriteLine($"[BadgeTex] Empty composite for key: {spec.Key}");
                        continue;
                    }

                    using var bmp = new SKBitmap(new SKImageInfo(outW, outH, SKColorType.Bgra8888, SKAlphaType.Unpremul));
                    System.Runtime.InteropServices.Marshal.Copy(outBgra, 0, bmp.GetPixels(), outBgra.Length);
                    using var img = SKImage.FromBitmap(bmp);
                    using var pngData = img.Encode(SKEncodedImageFormat.Png, 90);
                    if (pngData is not null)
                        result[spec.Key!] = pngData.ToArray();
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[BadgeTex] Error compositing {spec.Key}: {ex.Message}");
                }
            }

            return result;
        }
        finally
        {
            libZip?.Dispose();
        }
    }

    internal static byte[]? CompositeBadgeBgra(
        DecodedTexture? baseTex,
        DecodedTexture? alphaTex,
        DecodedTexture? rmaoTex,
        DecodedTexture? normalTex,
        uint? tintRgb,
        out int outW,
        out int outH)
    {
        outW = Math.Max(Math.Max(baseTex?.Width ?? 0, alphaTex?.Width ?? 0), Math.Max(rmaoTex?.Width ?? 0, normalTex?.Width ?? 0));
        outH = Math.Max(Math.Max(baseTex?.Height ?? 0, alphaTex?.Height ?? 0), Math.Max(rmaoTex?.Height ?? 0, normalTex?.Height ?? 0));
        if (outW <= 0 || outH <= 0) return null;

        var alphaChannelOffset = alphaTex is not null ? DetectAlphaMaskChannelOffset(alphaTex) : 2;

        // 1. 检测 baseTex 是否为单色/纯白底图
        var isFlatBase = baseTex is null;
        if (baseTex is not null)
        {
            var n = baseTex.Width * baseTex.Height;
            var step = Math.Max(1, n / 4096);
            byte minR = 255, maxR = 0, minG = 255, maxG = 0, minB = 255, maxB = 0;
            var sampled = 0;
            for (var i = 0; i < n; i += step)
            {
                var idx = i * 4;
                if (baseTex.Bgra[idx + 3] <= 16) continue;
                var b = baseTex.Bgra[idx + 0];
                var g = baseTex.Bgra[idx + 1];
                var r = baseTex.Bgra[idx + 2];
                if (r < minR) minR = r; if (r > maxR) maxR = r;
                if (g < minG) minG = g; if (g > maxG) maxG = g;
                if (b < minB) minB = b; if (b > maxB) maxB = b;
                sampled++;
            }
            isFlatBase = sampled == 0 || (maxR - minR < 24 && maxG - minG < 24 && maxB - minB < 24);
        }

        // 2. 分支 1：完整彩色贴图（如 abarth_003 / hon_badge_001 / BMW / Ferrari 彩标）
        if (baseTex is not null && !isFlatBase)
        {
            if (alphaTex is null)
            {
                outW = baseTex.Width;
                outH = baseTex.Height;
                return baseTex.Bgra;
            }

            var colorOutW = Math.Max(baseTex.Width, alphaTex.Width);
            var colorOutH = Math.Max(baseTex.Height, alphaTex.Height);
            outW = colorOutW;
            outH = colorOutH;
            var colorOut = new byte[colorOutW * colorOutH * 4];
            for (var y = 0; y < colorOutH; y++)
            {
                var by = Math.Min(baseTex.Height - 1, (int)((long)y * baseTex.Height / colorOutH));
                var ay = Math.Min(alphaTex.Height - 1, (int)((long)y * alphaTex.Height / colorOutH));
                for (var x = 0; x < colorOutW; x++)
                {
                    var bx = Math.Min(baseTex.Width - 1, (int)((long)x * baseTex.Width / colorOutW));
                    var ax = Math.Min(alphaTex.Width - 1, (int)((long)x * alphaTex.Width / colorOutW));
                    var sIdx = (by * baseTex.Width + bx) * 4;
                    var aIdx = (ay * alphaTex.Width + ax) * 4;
                    var dIdx = (y * colorOutW + x) * 4;
                    var maskA = alphaTex.Bgra[aIdx + alphaChannelOffset];
                    colorOut[dIdx + 0] = baseTex.Bgra[sIdx + 0];
                    colorOut[dIdx + 1] = baseTex.Bgra[sIdx + 1];
                    colorOut[dIdx + 2] = baseTex.Bgra[sIdx + 2];
                    colorOut[dIdx + 3] = (byte)((baseTex.Bgra[sIdx + 3] * maskA + 127) / 255);
                }
            }
            return colorOut;
        }

        // 3. 检测 rmaoTex 对比度（R=Roughness, G=Metalness）
        byte rmaoMinR = 255, rmaoMaxR = 0, rmaoMinG = 255, rmaoMaxG = 0;
        var hasRmaoMetalContrast = false;
        var hasRmaoRoughContrast = false;
        if (rmaoTex is not null)
        {
            var n = rmaoTex.Width * rmaoTex.Height;
            var step = Math.Max(1, n / 4096);
            for (var i = 0; i < n; i += step)
            {
                var idx = i * 4;
                var g = rmaoTex.Bgra[idx + 1];
                var r = rmaoTex.Bgra[idx + 2];
                if (g < rmaoMinG) rmaoMinG = g; if (g > rmaoMaxG) rmaoMaxG = g;
                if (r < rmaoMinR) rmaoMinR = r; if (r > rmaoMaxR) rmaoMaxR = r;
            }
            hasRmaoMetalContrast = (rmaoMaxG - rmaoMinG) > 30;
            hasRmaoRoughContrast = (rmaoMaxR - rmaoMinR) > 30;
        }

        var tR = tintRgb.HasValue ? (byte)((tintRgb.Value >> 16) & 0xFF) : (byte)0;
        var tG = tintRgb.HasValue ? (byte)((tintRgb.Value >> 8) & 0xFF) : (byte)0;
        var tB = tintRgb.HasValue ? (byte)(tintRgb.Value & 0xFF) : (byte)0;

        // 4. 分支 2：纯白/单色底图 + RMAO 图案（覆盖 FIA_695Abarth_16 / HON_CivicTypeR_23 及全部 E 类车型）
        if (isFlatBase && rmaoTex is not null && (hasRmaoMetalContrast || hasRmaoRoughContrast))
        {
            var outBgra = new byte[outW * outH * 4];
            var roughSpan = MathF.Max(1f, rmaoMaxR - rmaoMinR);

            // 预估金属前景色与底板对比度（用于银上印银保底对比度）
            float sampleMetalR = 236f, sampleMetalG = 238f, sampleMetalB = 242f;
            if (baseTex is not null)
            {
                var midIdx = ((baseTex.Height / 2) * baseTex.Width + (baseTex.Width / 2)) * 4;
                sampleMetalB = baseTex.Bgra[midIdx + 0];
                sampleMetalG = baseTex.Bgra[midIdx + 1];
                sampleMetalR = baseTex.Bgra[midIdx + 2];
            }

            float sampleDielR, sampleDielG, sampleDielB;
            if (tintRgb.HasValue)
            {
                sampleDielR = baseTex is not null ? sampleMetalR * tR / 255f : tR;
                sampleDielG = baseTex is not null ? sampleMetalG * tG / 255f : tG;
                sampleDielB = baseTex is not null ? sampleMetalB * tB / 255f : tB;
            }
            else
            {
                sampleDielR = sampleMetalR * 0.24f;
                sampleDielG = sampleMetalG * 0.24f;
                sampleDielB = sampleMetalB * 0.24f;
            }

            var metalLuma = 0.2126f * sampleMetalR + 0.7152f * sampleMetalG + 0.0722f * sampleMetalB;
            var dielLuma = 0.2126f * sampleDielR + 0.7152f * sampleDielG + 0.0722f * sampleDielB;
            var dielSat = MathF.Max(sampleDielR, MathF.Max(sampleDielG, sampleDielB)) - MathF.Min(sampleDielR, MathF.Min(sampleDielG, sampleDielB));
            var darkenSilverDiel = MathF.Abs(dielLuma - metalLuma) < 55f && dielSat < 20f;

            for (var y = 0; y < outH; y++)
            {
                var by = baseTex is not null ? Math.Min(baseTex.Height - 1, (int)((long)y * baseTex.Height / outH)) : 0;
                var ay = alphaTex is not null ? Math.Min(alphaTex.Height - 1, (int)((long)y * alphaTex.Height / outH)) : 0;
                var ry = Math.Min(rmaoTex.Height - 1, (int)((long)y * rmaoTex.Height / outH));
                var ny = normalTex is not null ? Math.Min(normalTex.Height - 1, (int)((long)y * normalTex.Height / outH)) : 0;
                for (var x = 0; x < outW; x++)
                {
                    var rx = Math.Min(rmaoTex.Width - 1, (int)((long)x * rmaoTex.Width / outW));
                    var rIdx = (ry * rmaoTex.Width + rx) * 4;
                    var metalWeight = hasRmaoMetalContrast
                        ? rmaoTex.Bgra[rIdx + 1] / 255f
                        : Math.Clamp((rmaoMaxR - rmaoTex.Bgra[rIdx + 2]) / roughSpan, 0f, 1f);

                    float mR = 236f, mG = 238f, mB = 242f;
                    byte baseA = 255;
                    if (baseTex is not null)
                    {
                        var bx = Math.Min(baseTex.Width - 1, (int)((long)x * baseTex.Width / outW));
                        var bIdx = (by * baseTex.Width + bx) * 4;
                        mB = baseTex.Bgra[bIdx + 0];
                        mG = baseTex.Bgra[bIdx + 1];
                        mR = baseTex.Bgra[bIdx + 2];
                        baseA = baseTex.Bgra[bIdx + 3];
                    }

                    float dR, dG, dB;
                    if (tintRgb.HasValue)
                    {
                        dR = baseTex is not null ? mR * tR / 255f : tR;
                        dG = baseTex is not null ? mG * tG / 255f : tG;
                        dB = baseTex is not null ? mB * tB / 255f : tB;
                    }
                    else
                    {
                        dR = mR * 0.24f;
                        dG = mG * 0.24f;
                        dB = mB * 0.24f;
                    }

                    if (darkenSilverDiel)
                    {
                        dR *= 0.48f;
                        dG *= 0.48f;
                        dB *= 0.48f;
                    }

                    var outR = dR + (mR - dR) * metalWeight;
                    var outG = dG + (mG - dG) * metalWeight;
                    var outB = dB + (mB - dB) * metalWeight;

                    if (normalTex is not null)
                    {
                        var nx = Math.Min(normalTex.Width - 1, (int)((long)x * normalTex.Width / outW));
                        var nIdx = (ny * normalTex.Width + nx) * 4;
                        var nrmX = normalTex.Bgra[nIdx + 2] / 255f - 0.5f;
                        var nrmY = normalTex.Bgra[nIdx + 1] / 255f - 0.5f;
                        var shade = Math.Clamp(1f - (nrmX + nrmY) * 0.32f, 0.78f, 1.18f);
                        outR *= shade;
                        outG *= shade;
                        outB *= shade;
                    }

                    byte outA = baseA;
                    if (alphaTex is not null)
                    {
                        var ax = Math.Min(alphaTex.Width - 1, (int)((long)x * alphaTex.Width / outW));
                        var maskA = alphaTex.Bgra[(ay * alphaTex.Width + ax) * 4 + alphaChannelOffset];
                        outA = baseTex is not null ? (byte)((baseA * maskA + 127) / 255) : maskA;
                    }

                    var dIdx = (y * outW + x) * 4;
                    outBgra[dIdx + 0] = (byte)Math.Clamp((int)MathF.Round(outB), 0, 255);
                    outBgra[dIdx + 1] = (byte)Math.Clamp((int)MathF.Round(outG), 0, 255);
                    outBgra[dIdx + 2] = (byte)Math.Clamp((int)MathF.Round(outR), 0, 255);
                    outBgra[dIdx + 3] = outA;
                }
            }
            return outBgra;
        }

        // 5. 分支 3：纯法线浮雕盖（无 baseTex 与 alphaTex，如 DOD_RamSRT10_06 / DAT_46_1600WTA_71）
        if (baseTex is null && alphaTex is null && normalTex is not null)
        {
            outW = normalTex.Width;
            outH = normalTex.Height;
            var useTint = tintRgb.HasValue && Math.Max(tR, Math.Max(tG, tB)) > 40;
            float baseR = useTint ? tR : 192f;
            float baseG = useTint ? tG : 196f;
            float baseB = useTint ? tB : 204f;
            var outBgra = new byte[outW * outH * 4];
            for (var i = 0; i < outW * outH; i++)
            {
                var idx = i * 4;
                var nrmX = normalTex.Bgra[idx + 2] / 255f - 0.5f;
                var nrmY = normalTex.Bgra[idx + 1] / 255f - 0.5f;
                var shade = Math.Clamp(1f - (nrmX + nrmY) * 0.75f, 0.45f, 1.35f);
                outBgra[idx + 0] = (byte)Math.Clamp((int)MathF.Round(baseB * shade), 0, 255);
                outBgra[idx + 1] = (byte)Math.Clamp((int)MathF.Round(baseG * shade), 0, 255);
                outBgra[idx + 2] = (byte)Math.Clamp((int)MathF.Round(baseR * shade), 0, 255);
                outBgra[idx + 3] = 255;
            }
            return outBgra;
        }

        // 6. 分支 4：纯遮罩镂空徽标（如 oz_racing_001_opac / symbols_embossed_alpha）
        if (baseTex is null && alphaTex is not null)
        {
            outW = alphaTex.Width;
            outH = alphaTex.Height;
            var useTint = tintRgb.HasValue && Math.Max(tR, Math.Max(tG, tB)) > 25;
            var fR = useTint ? tR : (byte)224;
            var fG = useTint ? tG : (byte)228;
            var fB = useTint ? tB : (byte)232;
            var outBgra = new byte[outW * outH * 4];
            for (var i = 0; i < outW * outH; i++)
            {
                var idx = i * 4;
                outBgra[idx + 0] = fB;
                outBgra[idx + 1] = fG;
                outBgra[idx + 2] = fR;
                outBgra[idx + 3] = alphaTex.Bgra[idx + alphaChannelOffset];
            }
            return outBgra;
        }

        // 7. 分支 5：单色 baseTex（无 rmao/nrml），可选 tint 与 alphaTex
        if (baseTex is not null)
        {
            outW = alphaTex is not null ? Math.Max(baseTex.Width, alphaTex.Width) : baseTex.Width;
            outH = alphaTex is not null ? Math.Max(baseTex.Height, alphaTex.Height) : baseTex.Height;
            var outBgra = new byte[outW * outH * 4];
            var applyTint = tintRgb.HasValue;
            for (var y = 0; y < outH; y++)
            {
                var by = Math.Min(baseTex.Height - 1, (int)((long)y * baseTex.Height / outH));
                var ay = alphaTex is not null ? Math.Min(alphaTex.Height - 1, (int)((long)y * alphaTex.Height / outH)) : 0;
                for (var x = 0; x < outW; x++)
                {
                    var bx = Math.Min(baseTex.Width - 1, (int)((long)x * baseTex.Width / outW));
                    var sIdx = (by * baseTex.Width + bx) * 4;
                    var dIdx = (y * outW + x) * 4;
                    var b = baseTex.Bgra[sIdx + 0];
                    var g = baseTex.Bgra[sIdx + 1];
                    var r = baseTex.Bgra[sIdx + 2];
                    var a = baseTex.Bgra[sIdx + 3];
                    if (applyTint)
                    {
                        b = (byte)((b * tB + 127) / 255);
                        g = (byte)((g * tG + 127) / 255);
                        r = (byte)((r * tR + 127) / 255);
                    }
                    if (alphaTex is not null)
                    {
                        var ax = Math.Min(alphaTex.Width - 1, (int)((long)x * alphaTex.Width / outW));
                        var maskA = alphaTex.Bgra[(ay * alphaTex.Width + ax) * 4 + alphaChannelOffset];
                        a = (byte)((a * maskA + 127) / 255);
                    }
                    outBgra[dIdx + 0] = b;
                    outBgra[dIdx + 1] = g;
                    outBgra[dIdx + 2] = r;
                    outBgra[dIdx + 3] = a;
                }
            }
            return outBgra;
        }

        return null;
    }

    private static int DetectAlphaMaskChannelOffset(DecodedTexture alphaTex)
    {
        var n = alphaTex.Width * alphaTex.Height;
        var step = Math.Max(1, n / 4096);
        byte minR = 255, maxR = 0, minA = 255;
        for (var i = 0; i < n; i += step)
        {
            var idx = i * 4;
            var r = alphaTex.Bgra[idx + 2];
            var a = alphaTex.Bgra[idx + 3];
            if (r < minR) minR = r;
            if (r > maxR) maxR = r;
            if (a < minA) minA = a;
        }

        // 若 A 通道有真实透明变化而 R 通道几乎常量，说明遮罩在 A 通道（+3）；否则沿用 BC4 的 R 通道（+2）。
        return minA < 250 && (maxR - minR) <= 5 ? 3 : 2;
    }

    private static ZipArchiveEntry? ResolveTextureEntry(
        string pathOrName,
        Dictionary<string, List<ZipArchiveEntry>> carTexMap,
        Dictionary<string, List<string>>? libIndex,
        ZipArchive? libZip)
    {
        var normReq = pathOrName.Replace('\\', '/').TrimStart('/');
        var fileName = Path.GetFileName(normReq);
        if (string.IsNullOrWhiteSpace(fileName)) return null;

        if (carTexMap.TryGetValue(fileName, out var carCandidates) && carCandidates.Count > 0)
        {
            if (carCandidates.Count == 1) return carCandidates[0];
            return carCandidates.OrderByDescending(e => LongestCommonSuffixLength(e.FullName.Replace('\\', '/'), normReq)).First();
        }

        if (libZip is not null && libIndex is not null && libIndex.TryGetValue(fileName, out var libCandidates) && libCandidates.Count > 0)
        {
            var bestFullName = libCandidates.Count == 1
                ? libCandidates[0]
                : libCandidates.OrderByDescending(p => LongestCommonSuffixLength(p.Replace('\\', '/'), normReq)).First();
            return libZip.GetEntry(bestFullName);
        }

        return null;
    }

    private static int LongestCommonSuffixLength(string a, string b)
    {
        var ia = a.Length - 1;
        var ib = b.Length - 1;
        var matched = 0;
        while (ia >= 0 && ib >= 0)
        {
            if (char.ToLowerInvariant(a[ia]) != char.ToLowerInvariant(b[ib])) break;
            matched++;
            ia--;
            ib--;
        }
        return matched;
    }

    private static Dictionary<string, List<string>> GetOrBuildLibraryTextureIndex(string libTexZipPath)
    {
        var full = Path.GetFullPath(libTexZipPath);
        lock (LibraryTexGate)
        {
            if (_cachedLibraryTexEntryMap is not null
                && string.Equals(_cachedLibraryTexZipPath, full, StringComparison.OrdinalIgnoreCase))
            {
                return _cachedLibraryTexEntryMap;
            }

            var map = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            using var zip = ZipFile.OpenRead(full);
            foreach (var e in zip.Entries)
            {
                if (!e.Name.EndsWith(".swatchbin", StringComparison.OrdinalIgnoreCase)) continue;
                if (!map.TryGetValue(e.Name, out var list))
                {
                    list = [];
                    map[e.Name] = list;
                }
                list.Add(e.FullName);
            }

            _cachedLibraryTexZipPath = full;
            _cachedLibraryTexEntryMap = map;
            return map;
        }
    }

    private static float AttrF(XElement el, string attr, float fallback = 0f) =>
        float.TryParse(el.Attribute(attr)?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) && float.IsFinite(f)
            ? f
            : fallback;
}
