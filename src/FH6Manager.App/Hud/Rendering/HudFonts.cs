using SkiaSharp;

namespace FH6Manager.App.Hud.Rendering;

internal static class HudFonts
{
    private static readonly Lazy<SKTypeface> BoldLazy = new(() => Load("Rajdhani-Bold.ttf", SKFontStyleWeight.Bold));
    private static readonly Lazy<SKTypeface> SemiBoldLazy = new(() => Load("Rajdhani-SemiBold.ttf", SKFontStyleWeight.SemiBold));
    private static readonly Lazy<SKTypeface> MediumLazy = new(() => Load("Rajdhani-Medium.ttf", SKFontStyleWeight.Medium));
    private static readonly Lazy<SKTypeface> StencilLazy = new(() => Load("SairaStencilOne-Regular.ttf", SKFontStyleWeight.Normal));

    public static SKTypeface Bold => BoldLazy.Value;
    public static SKTypeface SemiBold => SemiBoldLazy.Value;
    public static SKTypeface Medium => MediumLazy.Value;
    public static SKTypeface Stencil => StencilLazy.Value;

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
