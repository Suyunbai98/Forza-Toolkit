using System.Buffers.Binary;
using System.Text;
using System.Text.RegularExpressions;
using FH6Manager.Render.Containers;

namespace FH6Manager.Render.Models;

public static partial class ModelBinParser
{
    public static string? BuildBadgeTextureKey(string? baseTex, string? alphaTex)
    {
        var hasBase = !string.IsNullOrWhiteSpace(baseTex);
        var hasAlpha = !string.IsNullOrWhiteSpace(alphaTex);
        if (!hasBase && !hasAlpha) return null;
        if (!hasAlpha) return baseTex;
        return $"{(hasBase ? baseTex : "chrome")}|{alphaTex}";
    }

    public static string? BuildBadgeTextureKey(ParsedSubMesh mesh)
    {
        var baseKey = !string.IsNullOrWhiteSpace(mesh.BadgeTexturePath) ? mesh.BadgeTexturePath : mesh.BadgeTextureName;
        var alphaKey = !string.IsNullOrWhiteSpace(mesh.BadgeAlphaTexturePath) ? mesh.BadgeAlphaTexturePath : mesh.BadgeAlphaTextureName;
        var rmaoKey = mesh.BadgeRmaoTexturePath;
        var nrmlKey = mesh.BadgeNormalTexturePath;
        var hasBase = !string.IsNullOrWhiteSpace(baseKey);
        var hasAlpha = !string.IsNullOrWhiteSpace(alphaKey);
        var hasRmao = !string.IsNullOrWhiteSpace(rmaoKey);
        var hasNrml = !string.IsNullOrWhiteSpace(nrmlKey);
        var hasTint = mesh.BadgeTintRgb.HasValue;

        if (!hasBase && !hasAlpha && !hasRmao && !hasNrml)
            return null;

        if (hasBase && !hasAlpha && !hasRmao && !hasNrml && !hasTint)
            return baseKey;

        var parts = new List<string>(5);
        parts.Add(hasBase ? baseKey! : "chrome");
        if (hasAlpha) parts.Add($"a:{alphaKey}");
        if (hasRmao) parts.Add($"r:{rmaoKey}");
        if (hasNrml) parts.Add($"n:{nrmlKey}");
        if (hasTint) parts.Add($"t:{mesh.BadgeTintRgb!.Value:X6}");
        return string.Join('|', parts);
    }

    internal static uint? TryExtractMtprTintRgb(ReadOnlySpan<byte> matIBytes)
    {
        ReadOnlySpan<byte> scan = matIBytes;
        if (GrubContainer.IsGrub(matIBytes))
        {
            try
            {
                var inner = GrubContainer.Parse(matIBytes.ToArray());
                var mtpr = inner.GetBlobs("MTPR").FirstOrDefault();
                if (mtpr is not null)
                    scan = mtpr.GetDataSpan(inner.RawData);
            }
            catch
            {
                // 回退直接扫描原始 MatI 字节
            }
        }

        ReadOnlySpan<byte> sig = [0x03, 0x04, 0xB6, 0x46, 0xA9, 0x53];
        var idx = scan.IndexOf(sig);
        while (idx >= 0)
        {
            var floatOff = idx + 28;
            if (floatOff + 16 <= scan.Length)
            {
                var r = BinaryPrimitives.ReadSingleLittleEndian(scan[floatOff..]);
                var g = BinaryPrimitives.ReadSingleLittleEndian(scan[(floatOff + 4)..]);
                var b = BinaryPrimitives.ReadSingleLittleEndian(scan[(floatOff + 8)..]);
                var a = BinaryPrimitives.ReadSingleLittleEndian(scan[(floatOff + 12)..]);
                if (float.IsFinite(r) && float.IsFinite(g) && float.IsFinite(b) && float.IsFinite(a)
                    && r >= 0f && r <= 1.5f && g >= 0f && g <= 1.5f && b >= 0f && b <= 1.5f && a >= 0.01f)
                {
                    return ((uint)LinearToSrgbByte(r) << 16)
                           | ((uint)LinearToSrgbByte(g) << 8)
                           | LinearToSrgbByte(b);
                }
            }

            var nextStart = idx + sig.Length;
            if (nextStart >= scan.Length) break;
            var rel = scan[nextStart..].IndexOf(sig);
            idx = rel < 0 ? -1 : nextStart + rel;
        }

        return null;
    }

    private static byte LinearToSrgbByte(float v)
    {
        var c = Math.Clamp(v, 0f, 1f);
        var s = c <= 0.0031308f ? 12.92f * c : 1.055f * MathF.Pow(c, 1f / 2.4f) - 0.055f;
        return (byte)Math.Clamp((int)MathF.Round(s * 255f), 0, 255);
    }

    private static string NormalizeRelativeTexturePath(string pathWithBackslashes)
    {
        var p = pathWithBackslashes.Replace('\\', '/').TrimStart('/');
        string[] prefixes =
        [
            "game:/media/cars/_library/textures/",
            "media/cars/_library/textures/",
            "game:/media/cars/",
            "media/cars/",
            "_library/textures/",
        ];
        foreach (var prefix in prefixes)
        {
            var idx = p.IndexOf(prefix, StringComparison.OrdinalIgnoreCase);
            if (idx >= 0)
            {
                p = p[(idx + prefix.Length)..];
                break;
            }
        }
        return p.TrimStart('/');
    }

    private static bool IsBadgeFolderPath(string pathWithBackslashes) =>
        pathWithBackslashes.Contains(@"\mfr\swatches\", StringComparison.OrdinalIgnoreCase)
        || pathWithBackslashes.Contains(@"\mfr_model\swatches\", StringComparison.OrdinalIgnoreCase)
        || pathWithBackslashes.Contains(@"\mfr_plates\swatches\", StringComparison.OrdinalIgnoreCase)
        || pathWithBackslashes.Contains(@"\mfr_trimlevel\swatches\", StringComparison.OrdinalIgnoreCase)
        || pathWithBackslashes.Contains(@"\mfr_partsbrands\swatches\", StringComparison.OrdinalIgnoreCase)
        || pathWithBackslashes.Contains(@"\amw_badges\swatches\", StringComparison.OrdinalIgnoreCase);

    private static bool IsSymbolsFolderPath(string pathWithBackslashes) =>
        pathWithBackslashes.Contains(@"\symbols\swatches\", StringComparison.OrdinalIgnoreCase);

    private static bool IsExcludedDetailFolderPath(string pathWithBackslashes) =>
        pathWithBackslashes.Contains(@"\screws\swatches\", StringComparison.OrdinalIgnoreCase)
        || pathWithBackslashes.Contains(@"\geometricpatterns\swatches\", StringComparison.OrdinalIgnoreCase)
        || pathWithBackslashes.Contains(@"\plastic\swatches\", StringComparison.OrdinalIgnoreCase)
        || pathWithBackslashes.Contains(@"\grilles\swatches\", StringComparison.OrdinalIgnoreCase)
        || pathWithBackslashes.Contains(@"\fabric\swatches\", StringComparison.OrdinalIgnoreCase);

    private static bool IsBadgeNamedMaterial(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        var n = name.ToLowerInvariant();
        if (n.Contains("valve_cap") || n.Contains("valvecap")) return false;
        return n.Contains("centercap")
               || n.Contains("center_cap")
               || n.Contains("hubcap")
               || n.Contains("wheel_cap")
               || n.Contains("wheel_logo")
               || n.Contains("wheel_badge")
               || n.Contains("wheel_emblem")
               || n.Contains("car_badge")
               || n.Contains("emblem")
               || n.Contains("mfr_logo");
    }

    private static bool IsNonBodySecondaryPaintPart(string sourceName, string materialName)
    {
        var file = Path.GetFileName(sourceName ?? string.Empty).ToLowerInvariant();
        if (file.Contains("suspension")
            || file.Contains("controlarm")
            || file.Contains("spring")
            || file.Contains("strut")
            || file.Contains("undercarriage")
            || file.Contains("chassis")
            || file.Contains("engine")
            || file.Contains("wheel")
            || file.Contains("rotor")
            || file.Contains("caliper")
            || file.Contains("interior")
            || file.Contains("trunkbay")
            || file.Contains("enginebay")
            || file.Contains("hoodliner")
            || file.Contains("trunkliner")
            || file.Contains("doorsill")
            || file.Contains("doorjamb"))
        {
            return true;
        }

        var mat = (materialName ?? string.Empty).ToLowerInvariant();
        return mat.Contains("hood_pin")
               || mat.Contains("blackglass")
               || mat.Contains("badge")
               || mat.Contains("emblem")
               || mat.Contains("grille")
               || mat.Contains("grill");
    }

    private static MaterialRole RefineRoleByShader(
        string ascii,
        string sourceName,
        string materialName,
        MaterialRole nameRole)
    {
        var matches = MaterialBinPathRegex.Matches(ascii);
        if (matches.Count == 0)
            return nameRole;

        var hasPrimaryPaint = false;
        var hasGlass = false;
        var hasSecondaryPaint = false;

        foreach (Match match in matches)
        {
            var shader = match.Groups[1].Value.Replace('\\', '/').ToLowerInvariant();

            if (shader.EndsWith("/carpaint.materialbin", StringComparison.Ordinal)
                || shader.Equals("carpaint.materialbin", StringComparison.Ordinal)
                || shader.EndsWith("/trafficcarpaint.materialbin", StringComparison.Ordinal)
                || shader.EndsWith("_baselivery.materialbin", StringComparison.Ordinal))
            {
                hasPrimaryPaint = true;
            }
            else if (shader.EndsWith("/glass_windshield.materialbin", StringComparison.Ordinal)
                     || shader.EndsWith("/glass_window_side.materialbin", StringComparison.Ordinal)
                     || shader.EndsWith("/glass_window_rear.materialbin", StringComparison.Ordinal)
                     || shader.EndsWith("/glass_window_limotint.materialbin", StringComparison.Ordinal))
            {
                hasGlass = true;
            }
            else if (shader.EndsWith("/carpaint_secondary.materialbin", StringComparison.Ordinal)
                     || shader.Equals("carpaint_secondary.materialbin", StringComparison.Ordinal))
            {
                hasSecondaryPaint = true;
            }
        }

        // 优先级：主车身漆 > 车窗玻璃 > 第二漆组（排除非外板件）
        if (hasPrimaryPaint)
            return nameRole == MaterialRole.BodyLivery ? MaterialRole.BodyLivery : MaterialRole.BodyPaint;

        if (hasGlass)
            return MaterialRole.Glass;

        if (hasSecondaryPaint)
        {
            if (nameRole is MaterialRole.BodyPaint or MaterialRole.BodyLivery)
                return nameRole;
            if (!IsNonBodySecondaryPaintPart(sourceName, materialName))
                return MaterialRole.BodyPaint;
        }

        return nameRole;
    }

    private static List<ParsedMaterial> ParseMaterials(GrubContainer grub, ReadOnlySpan<byte> raw, string sourceName)
    {
        var list = new List<ParsedMaterial>();
        var idx = 0;
        foreach (var blob in grub.GetBlobs("MatI"))
        {
            var id = (int)(blob.TryGetId(raw) ?? (uint)idx);
            var name = blob.TryGetName(raw) ?? $"Material_{id}";
            string? badgeTex = null;
            string? badgeAlphaTex = null;
            string? badgeTexPath = null;
            string? badgeAlphaPath = null;
            string? badgeRmaoPath = null;
            string? badgeNormalPath = null;
            uint? badgeTintRgb = null;

            var blobData = blob.GetDataSpan(raw);
            var ascii = Encoding.ASCII.GetString(blobData);
            var role = RefineRoleByShader(ascii, sourceName, name, ClassifyMaterial(name));
            var normalized = ascii.Replace('/', '\\');
            var isExplicitBadgeShader = ascii.Contains("mfr_badge", StringComparison.OrdinalIgnoreCase)
                                        || ascii.Contains("mfr_wheel_badge", StringComparison.OrdinalIgnoreCase);
            var hasBadgeFolder = IsBadgeFolderPath(normalized);
            var hasSymbolsFolder = IsSymbolsFolderPath(normalized);
            var isBadgeNamed = IsBadgeNamedMaterial(name);

            // 车身车漆与涂装材质始终优先受保护，禁止被徽标扫描规则覆写为 Badge
            var shouldSkipForPaint = role is (MaterialRole.BodyPaint or MaterialRole.BodyLivery);
            var shouldScan = !shouldSkipForPaint && (
                isExplicitBadgeShader
                || hasBadgeFolder
                || (hasSymbolsFolder && (isBadgeNamed
                                         || ascii.Contains("wheelpaint_ch1", StringComparison.OrdinalIgnoreCase)
                                         || ascii.Contains("detail_metallic_ch1", StringComparison.OrdinalIgnoreCase)
                                         || ascii.Contains("paintedmetal_ch1", StringComparison.OrdinalIgnoreCase)
                                         || ascii.Contains("label_", StringComparison.OrdinalIgnoreCase))));

            if (shouldScan)
            {
                string? badgeBasePath = null;
                string? surfaceBasePath = null;
                string? foundAlphaPath = null;
                string? foundRmaoPath = null;
                string? foundNormalPath = null;

                foreach (Match match in SwatchbinPathRegex.Matches(ascii))
                {
                    var rawPath = match.Groups[1].Value.Replace('/', '\\');
                    var fileName = Path.GetFileName(rawPath);
                    if (string.IsNullOrWhiteSpace(fileName)) continue;
                    if (fileName.Contains("flat_texture", StringComparison.OrdinalIgnoreCase)) continue;
                    if (IsExcludedDetailFolderPath(rawPath)) continue;

                    var relPath = NormalizeRelativeTexturePath(rawPath);
                    var fn = fileName.ToLowerInvariant();
                    var inBadgeOrSymbols = IsBadgeFolderPath(rawPath) || IsSymbolsFolderPath(rawPath);

                    var isNormal = fn.Contains("_nrml_") || fn.Contains("_normal_") || fn.Contains("_nrm_");
                    var isRmao = fn.Contains("_rmao_") || fn.Contains("_glos_");
                    var isMask = (fn.Contains("_alpha_") || fn.Contains("_opac_") || fn.Contains("_mask_"))
                                 && !fn.Contains("basecoloralpha");
                    var isColor = !isNormal && !isRmao && !isMask
                                  && !fn.Contains("_rough") && !fn.Contains("_metal") && !fn.Contains("_ao_")
                                  && (fn.Contains("basecolor")
                                      || fn.Contains("_diff")
                                      || fn.Contains("_albedo")
                                      || fn.Contains("_col_")
                                      || fn.Contains("_color")
                                      || fn.Contains("_bc_"));

                    if (inBadgeOrSymbols)
                    {
                        if (badgeBasePath is null && isColor)
                            badgeBasePath = relPath;
                        else if (foundAlphaPath is null && isMask)
                            foundAlphaPath = relPath;
                        else if (foundRmaoPath is null && isRmao)
                            foundRmaoPath = relPath;
                        else if (foundNormalPath is null && isNormal)
                            foundNormalPath = relPath;
                    }
                    else if (surfaceBasePath is null && (isColor || fn.Contains("_chrome_")))
                    {
                        surfaceBasePath = relPath;
                    }
                }

                if (badgeBasePath is not null)
                {
                    badgeTexPath = badgeBasePath;
                    badgeTex = Path.GetFileName(badgeBasePath);
                    badgeAlphaPath = foundAlphaPath;
                    badgeAlphaTex = foundAlphaPath is null ? null : Path.GetFileName(foundAlphaPath);
                    badgeRmaoPath = foundRmaoPath;
                    badgeNormalPath = foundNormalPath;
                    badgeTintRgb = TryExtractMtprTintRgb(blobData);
                    role = MaterialRole.Badge;
                }
                else if (foundAlphaPath is not null)
                {
                    badgeTexPath = surfaceBasePath;
                    badgeTex = surfaceBasePath is null ? null : Path.GetFileName(surfaceBasePath);
                    badgeAlphaPath = foundAlphaPath;
                    badgeAlphaTex = Path.GetFileName(foundAlphaPath);
                    badgeRmaoPath = foundRmaoPath;
                    badgeNormalPath = foundNormalPath;
                    badgeTintRgb = TryExtractMtprTintRgb(blobData);
                    role = MaterialRole.Badge;
                }
                else if ((foundRmaoPath is not null || foundNormalPath is not null)
                         && (isExplicitBadgeShader || hasBadgeFolder))
                {
                    badgeTexPath = surfaceBasePath;
                    badgeTex = surfaceBasePath is null ? null : Path.GetFileName(surfaceBasePath);
                    badgeRmaoPath = foundRmaoPath;
                    badgeNormalPath = foundNormalPath;
                    badgeTintRgb = TryExtractMtprTintRgb(blobData);
                    role = MaterialRole.Badge;
                }
            }

            list.Add(new ParsedMaterial(
                id,
                name,
                role,
                badgeTex,
                badgeAlphaTex,
                badgeTexPath,
                badgeAlphaPath,
                badgeRmaoPath,
                badgeNormalPath,
                badgeTintRgb));
            idx++;
        }

        return list;
    }


    public static MaterialRole ClassifyMaterial(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return MaterialRole.Other;
        var n = name.ToLowerInvariant();
        if (n.Contains("livery")) return MaterialRole.BodyLivery;
        if (n.Contains("carpaint") || n.Contains("car_paint")) return MaterialRole.BodyPaint;

        // 仅按 '|' 前的主材质名分类，防止 '|steeringwheel_a' 等部件后缀误触发 'wheel' → Rim
        var pipeIdx = n.IndexOf('|');
        var primary = pipeIdx >= 0 ? n[..pipeIdx] : n;

        if (primary.Contains("glass") || primary.Contains("gls_") || primary.Contains("windshield") || primary.Contains("windsheild") || primary.Contains("window")) return MaterialRole.Glass;
        if (primary.Contains("chrome")) return MaterialRole.Chrome;
        if (primary.Contains("tire") || primary.Contains("tyre") || primary.Contains("rubber") || primary.Contains("tread") || primary.Contains("scaling_text") || primary.Contains("sidewall")) return MaterialRole.Tire;
        if (primary.Contains("leather") || primary.Contains("fabric") || primary.Contains("carpet") || primary.Contains("alcantara") ||
            primary.Contains("suede") || primary.Contains("stitch") || primary.Contains("interior") || primary.Contains("speaker") ||
            primary.Contains("seat") || primary.Contains("dash"))
            return MaterialRole.Interior;
        if (primary.Contains("plastic") || primary.Contains("carbon") || primary.Contains("grille") || primary.Contains("grill") ||
            primary.Contains("trim") || primary.Contains("painted_metal") || primary.Contains("undercarriage") ||
            primary.Contains("frame") || primary.Contains("backfacing") || primary.Contains("backface"))
            return MaterialRole.Trim;
        if (primary.Contains("rotor"))
            return MaterialRole.BrakeRotor;
        if (primary.Contains("caliper"))
            return MaterialRole.BrakeCaliper;
        if (primary.Contains("wheellip") || primary.Contains("rim_lip") ||
            primary == "lip" || primary.EndsWith("_lip") || primary.StartsWith("lip_") ||
            primary.Contains("lug") || primary.Contains("bolt"))
            return MaterialRole.RimLip;
        if (primary.Contains("barrel") || primary.Contains("rim_inner") ||
            primary.Contains("wheel_inner") || primary.Contains("drum"))
            return MaterialRole.RimInner;
        if (primary.Contains("rim") ||
            (primary.Contains("wheel") && !primary.Contains("steeringwheel")) ||
            primary.Contains("hub"))
            return MaterialRole.Rim;
        if (primary.Contains("light") || primary.Contains("lamp") || primary.Contains("emit") || primary.Contains("bulb") || primary.Contains("digitalgauge")) return MaterialRole.Light;
        return MaterialRole.Other;
    }

}
