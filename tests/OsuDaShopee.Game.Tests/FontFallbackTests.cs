using System.Text;
using OsuDaShopee.Core.Settings;
using OsuDaShopee.Game.Rendering;

namespace OsuDaShopee.Game.Tests;

public class FontFallbackTests
{
    [Fact]
    public void FontFallbackChain_ResolvesLatinPortugueseSymbolsAndCjk()
    {
        using var chain = new FontFallbackChain();

        var requiredRunes = new[]
        {
            new Rune('A'),
            new Rune('ç'),
            new Rune('\u2605'), // ★
            new Rune('あ'),
            new Rune('漢'),
            new Rune('한')
        };

        foreach (bool bold in new[] { false, true })
        {
            foreach (Rune rune in requiredRunes)
            {
                Assert.True(
                    chain.CanResolveCodepoint(rune.Value, bold),
                    $"Expected CanResolveCodepoint=true for '{rune}' (U+{rune.Value:X4}, bold={bold})");

                GlyphBitmap? bitmap = chain.RasterizeGlyph(rune.Value, pixelHeight: 28, bold: bold);
                Assert.NotNull(bitmap);
                Assert.True(bitmap.Width > 0, $"Expected Width > 0 for '{rune}' (bold={bold})");
                Assert.True(bitmap.Height > 0, $"Expected Height > 0 for '{rune}' (bold={bold})");
                Assert.True(bitmap.AdvanceWidth > 0f, $"Expected AdvanceWidth > 0 for '{rune}' (bold={bold})");
                Assert.Equal(bitmap.Width * bitmap.Height, bitmap.AlphaPixels.Length);
                Assert.Contains(bitmap.AlphaPixels, px => px > 0);
            }
        }
    }

    [Fact]
    public void FontFallbackChain_HandlesWhitespaceAndMissingCodepointsCleanly()
    {
        using var chain = new FontFallbackChain();

        Assert.True(chain.CanResolveCodepoint(' ', bold: false));
        GlyphBitmap? space = chain.RasterizeGlyph(' ', pixelHeight: 24, bold: false);
        Assert.NotNull(space);
        Assert.Equal(0, space.Width);
        Assert.Equal(0, space.Height);
        Assert.True(space.AdvanceWidth > 0f);

        const int unmappedCodepoint = 0x10FFFE;
        Assert.False(chain.CanResolveCodepoint(unmappedCodepoint, bold: false));
        Assert.Null(chain.RasterizeGlyph(unmappedCodepoint, pixelHeight: 24, bold: false));
    }

    [Fact]
    public void ThemeManager_SwitchesAllFourThemesAndNotifiesSubscribers()
    {
        var manager = new ThemeManager();
        Assert.Equal(VisualThemeId.NeonGlass, manager.Current.Id);
        Assert.Equal(4, manager.AllThemes.Count);

        var observed = new List<VisualThemeId>();
        manager.OnThemeChanged += theme => observed.Add(theme.Id);

        manager.SetTheme(VisualThemeId.FrutigerAero);
        manager.SetTheme(VisualThemeId.MonochromeDark);
        manager.SetTheme(VisualThemeId.MonochromeLight);
        manager.SetTheme(VisualThemeId.MonochromeLight); // setting same theme should not spam redundant events

        Assert.Equal(VisualThemeId.MonochromeLight, manager.Current.Id);
        Assert.True(manager.Current.IsLightMode);
        Assert.Equal(
            [VisualThemeId.FrutigerAero, VisualThemeId.MonochromeDark, VisualThemeId.MonochromeLight],
            observed);
    }
}
