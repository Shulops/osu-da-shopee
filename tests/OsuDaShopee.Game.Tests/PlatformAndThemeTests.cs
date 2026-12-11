using System.Numerics;
using OsuDaShopee.Core.Settings;
using OsuDaShopee.Game.Platform;
using OsuDaShopee.Game.Rendering;
using Raylib_cs;

namespace OsuDaShopee.Game.Tests;

public class PlatformAndThemeTests
{
    [Fact]
    public void CursorTrailRenderer_RingBufferCapsAt24AndResetsOnBackwardTime()
    {
        var trail = new CursorTrailRenderer();
        Assert.Equal(0, trail.ActivePointCount);

        for (int i = 0; i < 40; i++)
            trail.Push(new Vector2(100f + i * 10f, 200f), i * 0.01);

        Assert.Equal(CursorTrailRenderer.Capacity, trail.ActivePointCount);

        // Non-finite values are ignored safely
        trail.Push(new Vector2(float.NaN, 100f), 1.0);
        Assert.Equal(CursorTrailRenderer.Capacity, trail.ActivePointCount);

        // Backward time resets stale trail and records the fresh point
        trail.Push(new Vector2(50f, 50f), 0.1);
        Assert.Equal(1, trail.ActivePointCount);

        trail.Reset();
        Assert.Equal(0, trail.ActivePointCount);
    }

    [Fact]
    public void InputManager_GetKeyDisplayName_FormatsCommonGameplayKeys()
    {
        Assert.Equal("Z", InputManager.GetKeyDisplayName((int)KeyboardKey.Z));
        Assert.Equal("X", InputManager.GetKeyDisplayName((int)KeyboardKey.X));
        Assert.Equal("ESC", InputManager.GetKeyDisplayName((int)KeyboardKey.Escape));
        Assert.Equal("`", InputManager.GetKeyDisplayName((int)KeyboardKey.Grave));
        Assert.Equal("SPACE", InputManager.GetKeyDisplayName((int)KeyboardKey.Space));
        Assert.Equal("LSHIFT", InputManager.GetKeyDisplayName((int)KeyboardKey.LeftShift));
    }

    [Fact]
    public void UiTheme_WrapsComboColorsAndTransformsAlpha()
    {
        var theme = new UiTheme(ThemeCatalog.Get(VisualThemeId.NeonGlass));
        Assert.Equal(theme.ComboColors[0], theme.GetComboColor(0));
        Assert.Equal(theme.ComboColors[0], theme.GetComboColor(4));
        Assert.Equal(theme.ComboColors[3], theme.GetComboColor(-1));

        Color half = UiTheme.WithAlpha(new Color(100, 150, 200, 200), 0.5f);
        Assert.Equal(100, half.A);

        Color mid = UiTheme.LerpColor(new Color(0, 100, 200, 0), new Color(100, 200, 0, 200), 0.5f);
        Assert.Equal((byte)50, mid.R);
        Assert.Equal((byte)150, mid.G);
        Assert.Equal((byte)100, mid.B);
        Assert.Equal((byte)100, mid.A);
    }
}
