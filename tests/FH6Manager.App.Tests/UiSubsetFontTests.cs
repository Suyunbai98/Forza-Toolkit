using System.Collections;
using System.IO;
using System.IO.Packaging;
using System.Resources;
using System.Windows;
using System.Windows.Media;
using Xunit;

namespace FH6Manager.App.Tests;

public sealed class UiSubsetFontTests
{
    private static readonly string[] ExpectedFontResourceKeys =
    [
        "assets/fonts/ui/notosanscjksc-uisubset-regular.otf",
        "assets/fonts/ui/notosanscjksc-uisubset-medium.otf",
        "assets/fonts/ui/notosanscjksc-uisubset-bold.otf",
    ];

    private static readonly string[] RequiredBrandAndSidebarStrings =
    [
        "FH6 工具箱",
        "V1.0.9 · FORZA TOOLKIT",
        "涂装库",
        "调校库",
        "备份",
        "遥测",
        "设置",
        "本地存档工具 · 只读为主",
    ];

    [Fact]
    public void SubsetFontResources_AreEmbeddedAsWpfResources()
    {
        var appAssembly = typeof(MainWindow).Assembly;
        using var stream = appAssembly.GetManifestResourceStream("FH6Manager.g.resources");
        Assert.NotNull(stream);

        using var reader = new ResourceReader(stream);
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (DictionaryEntry entry in reader)
        {
            if (entry.Key is string key)
                keys.Add(key);
        }

        foreach (var expected in ExpectedFontResourceKeys)
            Assert.Contains(expected, keys);
    }

    [Fact]
    public void SubsetFontFamily_LoadsThreeDistinctWeights_WithZeroMissingGlyphs()
    {
        _ = PackUriHelper.UriSchemePack;

        // Ensure WPF's Application type initializer registers the pack://application URI parser.
        _ = Application.ResourceAssembly;
        if (!UriParser.IsKnownScheme("pack"))
        {
            Assert.Fail("WPF pack URI scheme is not registered.");
        }

        var baseUri = new Uri("pack://application:,,,/FH6Manager;component/Assets/Fonts/Ui/");
        var families = Fonts.GetFontFamilies(baseUri);

        var notoFamily = Assert.Single(families);
        Assert.Contains("Noto Sans CJK SC", notoFamily.Source, StringComparison.Ordinal);

        var family = new FontFamily(baseUri, "./#Noto Sans CJK SC");
        var requiredChars = RequiredBrandAndSidebarStrings.SelectMany(s => s).Distinct().ToArray();
        var resolvedUris = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var weight in new[] { FontWeights.Normal, FontWeights.Medium, FontWeights.Bold })
        {
            var typeface = new Typeface(family, FontStyles.Normal, weight, FontStretches.Normal);
            Assert.True(typeface.TryGetGlyphTypeface(out var glyphTypeface), $"Failed to resolve {weight}");
            Assert.NotNull(glyphTypeface);
            resolvedUris.Add(glyphTypeface.FontUri.AbsoluteUri);

            foreach (var ch in requiredChars)
            {
                Assert.True(
                    glyphTypeface.CharacterToGlyphMap.ContainsKey(ch),
                    $"Missing glyph U+{(int)ch:X4} ('{ch}') in weight {weight}.");
            }
        }

        Assert.Equal(3, resolvedUris.Count);
    }
}
