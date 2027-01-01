using System.Globalization;
using System.IO.Compression;
using System.Numerics;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using FH6Manager.Core.Cars;
using FH6Manager.Core.IO;
using FH6Manager.Core.Thumbnails;
using FH6Manager.Render.IO;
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
            using var archive = SharedFileAccess.OpenZipRead(zipPath);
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

        using var archive = SharedFileAccess.OpenZipRead(zipPath);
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
                ? Math.Clamp(frontArch.RArch * 0.91f, Math.Min(0.58f, Math.Max(0.30f, frontRotorR * 1.45f)), 0.58f)
                : EstimateWheelOuterRadius(exteriorParts, frontPos, wheelbase, frontRotorR, frontArch.HasFenderX ? frontArch.FenderOuterX : 0f));
        var rRear = hasValidSpecRadii
            ? wheelSpec!.RearOuterRadiusMeters
            : (rearArch.HasArchCurve
                ? Math.Clamp(rearArch.RArch * 0.91f, Math.Min(0.58f, Math.Max(0.30f, rearRotorR * 1.45f)), 0.58f)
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

            var wheelMatrix = ResolveExtraTransform(model, skelBones) ?? model.Transform;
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

}
