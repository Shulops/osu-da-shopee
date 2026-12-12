using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using OsuDaShopee.Core.Gameplay;
using OsuDaShopee.Core.Settings;
using OsuDaShopee.Game.Platform;
using OsuDaShopee.Game.Rendering;
using OsuDaShopee.Game.Screens;
using OsuDaShopee.Game.UI;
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

    [Fact]
    public void ShaderLibrary_AllSmoothstepCalls_UseStrictlyAscendingEdges()
    {
        string[] sources =
        [
            ShaderLibrary.SdfCircleFragmentSource,
            ShaderLibrary.SdfRingFragmentSource,
            ShaderLibrary.SliderDepthVertexSource,
            ShaderLibrary.SliderDepthFragmentSource,
            ShaderLibrary.BlurFragmentSource,
            ShaderLibrary.BackgroundFragmentSource
        ];

        var numericPairRegex = new Regex(
            @"smoothstep\(\s*([+-]?\d+(?:\.\d+)?)\s*,\s*([+-]?\d+(?:\.\d+)?)\s*,",
            RegexOptions.CultureInvariant);

        foreach (string src in sources)
        {
            foreach (Match m in numericPairRegex.Matches(src))
            {
                double edge0 = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                double edge1 = double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
                Assert.True(edge0 < edge1, $"Found GLSL smoothstep with edge0 >= edge1: {m.Value}");
            }

            Assert.DoesNotContain("smoothstep(borderInner, borderInner * 0.25", src, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void InputManager_StepVirtualCursor_ClampsAndSanitizesSensitivityAndDelta()
    {
        Assert.Equal(1.0f, InputManager.SanitizeSensitivity(float.NaN));
        Assert.Equal(1.0f, InputManager.SanitizeSensitivity(float.PositiveInfinity));
        Assert.Equal(0.4f, InputManager.SanitizeSensitivity(-5f));
        Assert.Equal(3.0f, InputManager.SanitizeSensitivity(99f));
        Assert.Equal(1.75f, InputManager.SanitizeSensitivity(1.75f));

        // Non-finite sensitivity falls back to 1.0f
        Vector2 p1 = InputManager.StepVirtualCursor(new Vector2(100f, 100f), new Vector2(10f, -20f), float.NaN, 1920f, 1080f);
        Assert.Equal(new Vector2(110f, 80f), p1);

        // Out-of-range sensitivity clamps to [0.4, 3.0]
        Vector2 p2 = InputManager.StepVirtualCursor(new Vector2(100f, 100f), new Vector2(10f, 5f), 50f, 1920f, 1080f);
        Assert.Equal(new Vector2(130f, 115f), p2);

        Vector2 p3 = InputManager.StepVirtualCursor(new Vector2(100f, 100f), new Vector2(10f, 5f), 0.01f, 1920f, 1080f);
        Assert.Equal(new Vector2(104f, 102f), p3);

        // Non-finite delta leaves cursor intact and finite
        Vector2 p4 = InputManager.StepVirtualCursor(new Vector2(100f, 100f), new Vector2(float.NaN, 5f), 1.5f, 1920f, 1080f);
        Assert.Equal(new Vector2(100f, 100f), p4);

        // Clamps within screen viewport
        Vector2 p5 = InputManager.StepVirtualCursor(new Vector2(1910f, 5f), new Vector2(50f, -20f), 1.0f, 1920f, 1080f);
        Assert.Equal(new Vector2(1920f, 0f), p5);
    }

    [Fact]
    public void NativeFileDialog_ResolveOwnerHwnd_RespectsExplicitOwnerAndSafeWhenNoWindow()
    {
        var explicitOwner = new IntPtr(0x123456);
        Assert.Equal(explicitOwner, NativeFileDialog.ResolveOwnerHwnd(explicitOwner));
        Assert.Equal(IntPtr.Zero, NativeFileDialog.ResolveOwnerHwnd(null));
    }

    [Fact]
    public void SliderRenderer_ComputeViewportClampedBounds_PreservesVisibleSpanOfFarOffscreenSlider()
    {
        // Slider spans far left (-5000) into visible viewport (right edge at 400) on 1920x1080
        bool visible = SliderRenderer.ComputeViewportClampedBounds(
            minX: -5000f,
            minY: 120f,
            maxX: 400f,
            maxY: 340f,
            pad: 40f,
            screenW: 1920,
            screenH: 1080,
            out int originX,
            out int originY,
            out int boxW,
            out int boxH);

        Assert.True(visible);
        Assert.Equal(0, originX);
        Assert.Equal(80, originY);
        Assert.Equal(440, boxW);
        Assert.Equal(300, boxH);

        // Completely offscreen left slider should be skipped cleanly
        bool offscreen = SliderRenderer.ComputeViewportClampedBounds(
            minX: -1200f,
            minY: 100f,
            maxX: -100f,
            maxY: 300f,
            pad: 40f,
            screenW: 1920,
            screenH: 1080,
            out _,
            out _,
            out _,
            out _);

        Assert.False(offscreen);

        // Barely touching right edge (1px inside) still yields valid >=4px FBO inside viewport
        bool edge = SliderRenderer.ComputeViewportClampedBounds(
            minX: 1959f,
            minY: 100f,
            maxX: 2200f,
            maxY: 200f,
            pad: 40f,
            screenW: 1920,
            screenH: 1080,
            out int edgeX,
            out _,
            out int edgeW,
            out _);

        Assert.True(edge);
        Assert.True(edgeW >= 4);
        Assert.True(edgeX >= 0 && edgeX + edgeW <= 1920);
    }

    [Fact]
    public void InputManager_PrepareTrackerForGameplay_PreservesCountsOnResumeAndClearsOnStart()
    {
        var input = new InputManager();
        var pos = new Vector2(256f, 192f);

        input.Tracker.Update(pos, key1Down: true, key2Down: false, mouseLeftDown: true, mouseRightDown: false, disableMouseButtonsInGameplay: false);
        Assert.Equal(1, input.GetChannel(InputChannelId.Key1).TotalPresses);
        Assert.Equal(1, input.GetChannel(InputChannelId.MouseLeft).TotalPresses);
        Assert.True(input.GetChannel(InputChannelId.Key1).IsDown);

        // Resume path (resetPressCounts: false): clears held state, keeps press counts
        input.PrepareTrackerForGameplay(resetPressCounts: false);
        Assert.False(input.GetChannel(InputChannelId.Key1).IsDown);
        Assert.False(input.GetChannel(InputChannelId.MouseLeft).IsDown);
        Assert.Equal(1, input.GetChannel(InputChannelId.Key1).TotalPresses);
        Assert.Equal(1, input.GetChannel(InputChannelId.MouseLeft).TotalPresses);

        // Start / Retry path (resetPressCounts: true): resets everything to zero
        input.PrepareTrackerForGameplay(resetPressCounts: true);
        Assert.Equal(0, input.GetChannel(InputChannelId.Key1).TotalPresses);
        Assert.Equal(0, input.GetChannel(InputChannelId.MouseLeft).TotalPresses);
    }

    [Fact]
    public void InputManager_SuppressedUntilRelease_BlocksHeldMouseLeftUntilReleasedAndRePressed()
    {
        var input = new InputManager();
        var pos = new Vector2(256f, 192f);

        // Simulate 2 prior M1 clicks before pausing
        input.SampleFromRawState(pos, false, false, true, false, false);
        input.SampleFromRawState(pos, false, false, false, false, false);
        input.SampleFromRawState(pos, false, false, true, false, false);
        input.SampleFromRawState(pos, false, false, false, false, false);
        Assert.Equal(2, input.GetChannel(InputChannelId.MouseLeft).TotalPresses);

        // Resume gameplay while MouseLeft is still physically held down (e.g. clicking "Continuar")
        input.PrepareTrackerForGameplay(resetPressCounts: false);
        input.SetSuppressedUntilRelease(key1Held: false, key2Held: false, mouseLeftHeld: true, mouseRightHeld: false);

        // Held across consecutive frames -> emits 0 presses and keeps TotalPresses == 2
        GameplayInputState heldFrame1 = input.SampleFromRawState(pos, false, false, true, false, false);
        Assert.Equal(0, heldFrame1.PressEventsThisFrame);
        Assert.False(heldFrame1.AnyHoldActive);
        Assert.False(input.GetChannel(InputChannelId.MouseLeft).IsDown);
        Assert.Equal(2, input.GetChannel(InputChannelId.MouseLeft).TotalPresses);

        GameplayInputState heldFrame2 = input.SampleFromRawState(pos, false, false, true, false, false);
        Assert.Equal(0, heldFrame2.PressEventsThisFrame);
        Assert.False(heldFrame2.AnyHoldActive);
        Assert.Equal(2, input.GetChannel(InputChannelId.MouseLeft).TotalPresses);

        // Unsuppressed channel (Key1) still works immediately while MouseLeft remains suppressed
        GameplayInputState keyWhileMouseSuppressed = input.SampleFromRawState(pos, true, false, true, false, false);
        Assert.Equal(1, keyWhileMouseSuppressed.PressEventsThisFrame);
        Assert.True(keyWhileMouseSuppressed.AnyHoldActive);
        Assert.Equal(1, input.GetChannel(InputChannelId.Key1).TotalPresses);
        Assert.Equal(2, input.GetChannel(InputChannelId.MouseLeft).TotalPresses);

        // Releasing both clears the MouseLeft suppress flag without emitting a press
        GameplayInputState releaseFrame = input.SampleFromRawState(pos, false, false, false, false, false);
        Assert.Equal(0, releaseFrame.PressEventsThisFrame);
        Assert.Equal(2, input.GetChannel(InputChannelId.MouseLeft).TotalPresses);

        // Re-pressing MouseLeft after release emits a normal press and increments TotalPresses
        GameplayInputState repressFrame = input.SampleFromRawState(pos, false, false, true, false, false);
        Assert.Equal(1, repressFrame.PressEventsThisFrame);
        Assert.True(repressFrame.AnyHoldActive);
        Assert.True(input.GetChannel(InputChannelId.MouseLeft).IsDown);
        Assert.Equal(3, input.GetChannel(InputChannelId.MouseLeft).TotalPresses);
    }

    [Fact]
    public void UiMotion_AndParallaxController_EaseSmoothlyAndComputeOverscan()
    {
        Assert.Equal(0f, UiMotion.OutQuint(0f), 4);
        Assert.Equal(1f, UiMotion.OutQuint(1f), 4);
        Assert.True(UiMotion.OutQuint(0.5f) > 0.95f); // Fast ease-out curve

        // Frame-rate-independent damping: after 1 halfTime, closes exactly 50% of the gap
        float mid = UiMotion.Damp(0f, 100f, halfTimeSec: 0.1f, dtSec: 0.1f);
        Assert.Equal(50f, mid, 2);

        var parallax = new ParallaxController();
        for (int i = 0; i < 60; i++)
            parallax.Update(new Vector2(1920f, 0f), 1920f, 1080f, 1.0 / 60.0);

        Assert.True(parallax.NormalizedOffset.X > 0.45f);
        Assert.True(parallax.NormalizedOffset.Y < -0.45f);

        Vector2 bgShift = parallax.GetLayerOffset(30f, 1.0f, invert: true);
        Assert.True(bgShift.X < -25f);
        Assert.True(bgShift.Y > 25f);

        // Zero intensity completely disables offset and overscan
        Assert.Equal(Vector2.Zero, parallax.GetLayerOffset(30f, 0.0f));
        Assert.Equal(1.0f, ParallaxController.ComputeOverscanScale(30f, 0.0f, 1920f, 1080f), 4);
        Assert.True(ParallaxController.ComputeOverscanScale(30f, 1.5f, 1920f, 1080f) > 1.05f);
    }

    [Fact]
    public void SettingsOverlay_MatchesSearch_IsCaseAndAccentInsensitive()
    {
        Assert.True(SettingsOverlay.MatchesSearch("audio", "Offset Global de Áudio", "sincronia"));
        Assert.True(SettingsOverlay.MatchesSearch("PARALAXE", "Intensidade do Paralaxe", "parallax fundo"));
        Assert.True(SettingsOverlay.MatchesSearch("approach rate", "Approach Rate (AR)", "ar velocidade"));
        Assert.True(SettingsOverlay.MatchesSearch("musica 4x", "Velocidade da Música", "speed 4x"));
        Assert.False(SettingsOverlay.MatchesSearch("inexistente", "Volume Master", "som audio"));

        // Parallelogram hit-test verification
        var rect = new Rectangle(100f, 100f, 200f, 60f);
        Assert.True(UiPrimitives.CheckPointInParallelogram(new Vector2(200f, 130f), rect, 16f));
        Assert.False(UiPrimitives.CheckPointInParallelogram(new Vector2(102f, 102f), rect, 16f)); // clipped top-left corner
        Assert.True(UiPrimitives.CheckPointInParallelogram(new Vector2(102f, 158f), rect, 16f));  // inside bottom-left corner
    }

    [Fact]
    public void FlyingMissXPool_ParabolicGravityArc_PopScale_FadeOutAndRecycling()
    {
        var pool = new FlyingMissXPool();
        Assert.Equal(0, pool.ActiveCount);

        Vector2 spawnPos = new(640f, 360f);
        pool.Spawn(spawnPos, sizeScale: 1.0f);
        Assert.Equal(1, pool.ActiveCount);

        var initial = pool.Items[0];
        Assert.True(initial.Active);
        Assert.True(initial.Velocity.Y < -100f, "Initial impulse must launch upward");
        Assert.InRange(initial.DurationSec, FlyingMissXPool.MinDurationSec, FlyingMissXPool.MaxDurationSec);
        Assert.Equal(1.25f, FlyingMissXPool.EvaluateScale(0f, initial.DurationSec), precision: 3);
        Assert.Equal(1.00f, FlyingMissXPool.EvaluateScale(initial.DurationSec, initial.DurationSec), precision: 3);
        Assert.Equal(1.00f, FlyingMissXPool.EvaluateAlpha(0f, initial.DurationSec), precision: 3);
        Assert.Equal(0.00f, FlyingMissXPool.EvaluateAlpha(initial.DurationSec, initial.DurationSec), precision: 3);

        // Early frames: rises upward (smaller Y in screen space) and rotates
        pool.Update(0.05f);
        var rising = pool.Items[0];
        Assert.True(rising.ScreenPos.Y < spawnPos.Y);
        Assert.NotEqual(initial.RotationDeg, rising.RotationDeg);

        // Later frames: gravity pulls downward velocity positive (parabolic arc)
        for (int i = 0; i < 8; i++)
            pool.Update(0.05f);
        var falling = pool.Items[0];
        Assert.True(falling.Active);
        Assert.True(falling.Velocity.Y > 0f, "Gravity must accelerate the X downward");

        // After full duration, particle expires and is recycled automatically
        for (int i = 0; i < 10; i++)
            pool.Update(0.05f);
        Assert.Equal(0, pool.ActiveCount);

        // Ring buffer caps active count at Capacity without throwing or allocating
        for (int i = 0; i < FlyingMissXPool.Capacity + 10; i++)
            pool.Spawn(spawnPos, 1.0f);
        Assert.Equal(FlyingMissXPool.Capacity, pool.ActiveCount);
    }
}
