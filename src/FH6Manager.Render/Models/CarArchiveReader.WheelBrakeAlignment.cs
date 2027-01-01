using System.Globalization;
using System.IO.Compression;
using System.Numerics;
using System.Text.RegularExpressions;
using FH6Manager.Core.Cars;
using FH6Manager.Render.IO;

namespace FH6Manager.Render.Models;

public static partial class CarArchiveReader
{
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
                // 非均匀缩放下法线需按逆缩放 (1/width, 1/rFactor, 1/rFactor) 变换后再归一化
                var invW = MathF.Abs(width) > 1e-5f ? 1f / width : 1f;
                var invR = MathF.Abs(rFactor) > 1e-5f ? 1f / rFactor : 1f;
                var scaledNorm = new Vector3(v.Normal.X * invW, v.Normal.Y * invR, v.Normal.Z * invR);
                var nn = Vector3.TransformNormal(scaledNorm, matrix);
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
            using var tireZip = SharedFileAccess.OpenZipRead(tireZipPath);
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
                    using var tireZip = SharedFileAccess.OpenZipRead(tireZipPath);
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

}
