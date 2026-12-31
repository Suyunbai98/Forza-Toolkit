using System.IO.Compression;
using FH6Manager.Render.Discovery;
using FH6Manager.Render.Models;
using SkiaSharp;
using Xunit;
using Xunit.Abstractions;

namespace FH6Manager.Render.Tests;

public sealed class WheelBadgeDiagnosticTests(ITestOutputHelper output)
{
    [Fact]
    [Trait("Category", "Diagnostic")]
    public void InspectWheelBadgesAcrossLocalGameCatalog()
    {
        var install = GameInstallLocator.Locate();
        if (install is null || !install.IsReadable)
        {
            output.WriteLine("Local FH6 install not found or unreadable; skipping diagnostic test.");
            return;
        }

        string[] targets =
        [
            "FIA_695Abarth_16",
            "HON_CivicTypeR_23",
            "MER_C63AMG_12",
            "DOD_ViperSRT10ACR_08",
            "ACU_Integra_23",
        ];

        foreach (var slug in targets)
        {
            var zipPath = Path.Combine(install.CarsDirectory, $"{slug}.zip");
            if (!File.Exists(zipPath))
            {
                output.WriteLine($"SKIP missing zip: {slug}");
                continue;
            }

            var scene = CarArchiveReader.LoadExterior(zipPath, bodyVariantIndex: 0);
            var badgeMeshes = scene.Parts
                .SelectMany(p => p.SubMeshes)
                .Where(sm => sm.MaterialRole == MaterialRole.Badge)
                .ToList();
            var wheelBadges = badgeMeshes
                .Where(sm => sm.Name.StartsWith("wheel_", StringComparison.OrdinalIgnoreCase))
                .ToList();

            output.WriteLine($"{slug}: totalBadgeMeshes={badgeMeshes.Count}, wheelBadgeMeshes={wheelBadges.Count}, embeddedTextures={scene.EmbeddedTextures.Count}, loadMs={scene.LoadElapsedMs}");
            Assert.NotEmpty(wheelBadges);

            foreach (var wb in wheelBadges
                         .GroupBy(m => ModelBinParser.BuildBadgeTextureKey(m) ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                         .Select(g => g.First()))
            {
                var key = ModelBinParser.BuildBadgeTextureKey(wb);
                Assert.False(string.IsNullOrWhiteSpace(key), $"{slug} wheel badge '{wb.Name}' has empty texture key.");
                Assert.True(scene.EmbeddedTextures.TryGetValue(key!, out var pngBytes) && pngBytes.Length > 0,
                    $"{slug} wheel badge key '{key}' missing embedded PNG.");

                if (slug is "FIA_695Abarth_16" && key!.Contains("abarth_004", StringComparison.OrdinalIgnoreCase)
                    || slug is "HON_CivicTypeR_23" && key!.Contains("hon_badge_005", StringComparison.OrdinalIgnoreCase))
                {
                    using var bmp = SKBitmap.Decode(pngBytes);
                    Assert.NotNull(bmp);
                    var redBgPixels = 0;
                    var brightSilverPixels = 0;
                    var maxRedBlueDiff = 0;
                    for (var y = 0; y < bmp.Height; y += 2)
                    {
                        for (var x = 0; x < bmp.Width; x += 2)
                        {
                            var px = bmp.GetPixel(x, y);
                            if (px.Alpha < 128) continue;
                            var rbDiff = px.Red - px.Blue;
                            if (rbDiff > maxRedBlueDiff) maxRedBlueDiff = rbDiff;
                            if (rbDiff > 120 && px.Red > 140) redBgPixels++;
                            if (px.Red > 200 && px.Green > 200 && px.Blue > 200) brightSilverPixels++;
                        }
                    }

                    output.WriteLine($"  COLOR CHECK {slug} ({key}): {bmp.Width}x{bmp.Height} max(R-B)={maxRedBlueDiff}, redBg={redBgPixels}, silver={brightSilverPixels}");
                    Assert.True(maxRedBlueDiff > 120, $"{slug} badge should have strong red tint contrast (max R-B={maxRedBlueDiff}).");
                    Assert.True(redBgPixels > 50, $"{slug} badge should have visible red background pixels (got {redBgPixels}).");
                    Assert.True(brightSilverPixels > 50, $"{slug} badge should have visible silver emblem pixels (got {brightSilverPixels}).");
                }
            }
        }

        // 抽样 80 辆车统计轮毂徽标覆盖率
        var allCars = Directory.GetFiles(install.CarsDirectory, "*.zip").OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
        var step = Math.Max(1, allCars.Count / 80);
        var scanned = 0;
        var withBadge = 0;
        var withKey = 0;
        for (var i = 0; i < allCars.Count && scanned < 80; i += step)
        {
            scanned++;
            using var z = ZipFile.OpenRead(allCars[i]);
            var we = z.Entries.FirstOrDefault(e =>
                e.Name.EndsWith(".modelbin", StringComparison.OrdinalIgnoreCase)
                && e.FullName.Replace('\\', '/').Contains("/wheels/", StringComparison.OrdinalIgnoreCase)
                && !e.Name.Contains("blur", StringComparison.OrdinalIgnoreCase)
                && !e.Name.EndsWith("__SLOD.modelbin", StringComparison.OrdinalIgnoreCase)
                && !e.Name.EndsWith("ProxyLOD.modelbin", StringComparison.OrdinalIgnoreCase)
                && !e.Name.EndsWith("_skeleton.modelbin", StringComparison.OrdinalIgnoreCase));
            if (we is null) continue;
            var parsed = ModelBinParser.Parse(CarArchiveReader.ReadEntryBytes(we), we.Name, lod0Only: true);
            var badges = parsed.SubMeshes.Where(s => s.MaterialRole == MaterialRole.Badge).ToList();
            if (badges.Count > 0)
            {
                withBadge++;
                if (badges.Any(s => ModelBinParser.BuildBadgeTextureKey(s) is not null))
                    withKey++;
            }
        }

        output.WriteLine($"80-car sample wheel badge coverage: detected={withBadge}/{scanned}, withKey={withKey}/{scanned}");
    }
}
