using SkiaSharp;

namespace FH6Manager.App.Hud.Rendering;

internal static class HudFonts
{
    private static readonly Lazy<SKTypeface> BoldLazy = new(() => Load("Rajdhani-Bold.ttf", SKFontStyleWeight.Bold));
    private static readonly Lazy<SKTypeface> SemiBoldLazy = new(() => Load("Rajdhani-SemiBold.ttf", SKFontStyleWeight.SemiBold));
    private static readonly Lazy<SKTypeface> MediumLazy = new(() => Load("Rajdhani-Medium.ttf", SKFontStyleWeight.Medium));
    private static readonly Lazy<SKTypeface> StencilLazy = new(() => Load("SairaStencilOne-Regular.ttf", SKFontStyleWeight.Normal));
    private static readonly Lazy<SKTypeface> BarlowExtraBoldLazy = new(() => Load("BarlowCondensed-ExtraBold.ttf", SKFontStyleWeight.ExtraBold));
    private static readonly Lazy<SKTypeface> BarlowBoldLazy = new(() => Load("BarlowCondensed-Bold.ttf", SKFontStyleWeight.Bold));
    private static readonly Lazy<SKTypeface> BarlowSemiBoldLazy = new(() => Load("BarlowCondensed-SemiBold.ttf", SKFontStyleWeight.SemiBold));
    private static readonly Lazy<SKTypeface> YaHeiLazy = new(() =>
        SKTypeface.FromFamilyName("Microsoft YaHei UI", SKFontStyleWeight.Normal, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright)
        ?? SKTypeface.Default);

    public static SKTypeface Bold => BoldLazy.Value;
    public static SKTypeface SemiBold => SemiBoldLazy.Value;
    public static SKTypeface Medium => MediumLazy.Value;
    public static SKTypeface Stencil => StencilLazy.Value;
    public static SKTypeface BarlowExtraBold => BarlowExtraBoldLazy.Value;
    public static SKTypeface BarlowBold => BarlowBoldLazy.Value;
    public static SKTypeface BarlowSemiBold => BarlowSemiBoldLazy.Value;
    public static SKTypeface YaHei => YaHeiLazy.Value;

    private static SKTypeface Load(string fileName, SKFontStyleWeight weight)
    {
        var assembly = typeof(HudFonts).Assembly;
        var resourceName = "FH6Manager.App.Assets.Fonts." + fileName;

        using var stream = assembly.GetManifestResourceStream(resourceName);
        if (stream is not null)
        {
            var typeface = SKTypeface.FromStream(stream);
            if (typeface is not null) return typeface;
        }

        return SKTypeface.FromFamilyName("Segoe UI", weight, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright)
               ?? SKTypeface.Default;
    }
}
