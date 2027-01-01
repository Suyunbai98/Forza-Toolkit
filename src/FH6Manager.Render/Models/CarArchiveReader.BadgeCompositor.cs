using System.IO.Compression;
using FH6Manager.Core.Thumbnails;
using FH6Manager.Render.IO;
using SkiaSharp;

namespace FH6Manager.Render.Models;

public static partial class CarArchiveReader
{
    private static readonly object LibraryTexGate = new();
    private static string? _cachedLibraryTexZipPath;
    private static long _cachedLibraryTexLength;
    private static long _cachedLibraryTexMtimeTicks;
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
                libZip = SharedFileAccess.OpenZipRead(libTexZipPath);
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

        static bool HasValidBgra(DecodedTexture? t)
        {
            if (t is null) return true;
            if (t.Width <= 0 || t.Height <= 0 || t.Bgra is null) return false;
            try { return t.Bgra.Length >= checked(t.Width * t.Height * 4); }
            catch (OverflowException) { return false; }
        }

        if (!HasValidBgra(baseTex) || !HasValidBgra(alphaTex) || !HasValidBgra(rmaoTex) || !HasValidBgra(normalTex))
            return null;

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
        var fi = new FileInfo(full);
        var len = fi.Exists ? fi.Length : 0L;
        var mtime = fi.Exists ? fi.LastWriteTimeUtc.Ticks : 0L;
        lock (LibraryTexGate)
        {
            if (_cachedLibraryTexEntryMap is not null
                && string.Equals(_cachedLibraryTexZipPath, full, StringComparison.OrdinalIgnoreCase)
                && _cachedLibraryTexLength == len
                && _cachedLibraryTexMtimeTicks == mtime)
            {
                return _cachedLibraryTexEntryMap;
            }

            var map = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            using var zip = SharedFileAccess.OpenZipRead(full);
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
            _cachedLibraryTexLength = len;
            _cachedLibraryTexMtimeTicks = mtime;
            _cachedLibraryTexEntryMap = map;
            return map;
        }
    }

}
