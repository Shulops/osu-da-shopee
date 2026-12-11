using System.Numerics;
using OsuDaShopee.Core.Gameplay;
using OsuDaShopee.Core.Settings;

namespace OsuDaShopee.Core.Tests;

public class InputAndThemeTests
{
    [Fact]
    public void InputChannelTracker_MouseLockoutBlocksGameplayOnly()
    {
        var tracker = new InputChannelTracker();
        var cursor = new Vector2(256f, 192f);

        // Lockout enabled: mouse buttons must not emit presses, holds, or increment counts
        GameplayInputState s1 = tracker.Update(
            cursor,
            key1Down: false,
            key2Down: false,
            mouseLeftDown: true,
            mouseRightDown: true,
            disableMouseButtonsInGameplay: true);

        Assert.Equal(cursor, s1.CursorPlayfieldPos);
        Assert.Equal(0, s1.PressEventsThisFrame);
        Assert.False(s1.AnyHoldActive);
        Assert.False(tracker.GetChannel(InputChannelId.MouseLeft).IsDown);
        Assert.False(tracker.GetChannel(InputChannelId.MouseLeft).JustPressed);
        Assert.Equal(0, tracker.GetChannel(InputChannelId.MouseLeft).TotalPresses);
        Assert.False(tracker.GetChannel(InputChannelId.MouseRight).IsDown);
        Assert.Equal(0, tracker.GetChannel(InputChannelId.MouseRight).TotalPresses);

        // Key1 and Key2 still work under mouse lockout
        GameplayInputState s2 = tracker.Update(
            cursor,
            key1Down: true,
            key2Down: false,
            mouseLeftDown: true,
            mouseRightDown: false,
            disableMouseButtonsInGameplay: true);

        Assert.Equal(1, s2.PressEventsThisFrame);
        Assert.True(s2.AnyHoldActive);
        Assert.True(tracker.GetChannel(InputChannelId.Key1).IsDown);
        Assert.True(tracker.GetChannel(InputChannelId.Key1).JustPressed);
        Assert.Equal(1, tracker.GetChannel(InputChannelId.Key1).TotalPresses);
        Assert.Equal(0, tracker.GetChannel(InputChannelId.MouseLeft).TotalPresses);

        // Alternating Key1 -> Key2 -> release Key1 preserves continuous AnyHoldActive
        GameplayInputState s3 = tracker.Update(
            cursor,
            key1Down: true,
            key2Down: true,
            mouseLeftDown: false,
            mouseRightDown: false,
            disableMouseButtonsInGameplay: true);

        Assert.Equal(1, s3.PressEventsThisFrame);
        Assert.True(s3.AnyHoldActive);
        Assert.False(tracker.GetChannel(InputChannelId.Key1).JustPressed);
        Assert.True(tracker.GetChannel(InputChannelId.Key2).JustPressed);
        Assert.Equal(1, tracker.GetChannel(InputChannelId.Key2).TotalPresses);

        GameplayInputState s4 = tracker.Update(
            cursor,
            key1Down: false,
            key2Down: true,
            mouseLeftDown: false,
            mouseRightDown: false,
            disableMouseButtonsInGameplay: true);

        Assert.Equal(0, s4.PressEventsThisFrame);
        Assert.True(s4.AnyHoldActive);
        Assert.False(tracker.GetChannel(InputChannelId.Key1).IsDown);
        Assert.True(tracker.GetChannel(InputChannelId.Key2).IsDown);

        // Lockout disabled: all 4 channels work
        tracker.Reset();
        GameplayInputState s5 = tracker.Update(
            cursor,
            key1Down: true,
            key2Down: true,
            mouseLeftDown: true,
            mouseRightDown: true,
            disableMouseButtonsInGameplay: false);

        Assert.Equal(4, s5.PressEventsThisFrame);
        Assert.True(s5.AnyHoldActive);
        Assert.Equal(1, tracker.GetChannel(InputChannelId.Key1).TotalPresses);
        Assert.Equal(1, tracker.GetChannel(InputChannelId.Key2).TotalPresses);
        Assert.Equal(1, tracker.GetChannel(InputChannelId.MouseLeft).TotalPresses);
        Assert.Equal(1, tracker.GetChannel(InputChannelId.MouseRight).TotalPresses);

        // Enabling lockout while mouse was held releases mouse hold without incrementing count
        GameplayInputState s6 = tracker.Update(
            cursor,
            key1Down: false,
            key2Down: false,
            mouseLeftDown: true,
            mouseRightDown: true,
            disableMouseButtonsInGameplay: true);

        Assert.Equal(0, s6.PressEventsThisFrame);
        Assert.False(s6.AnyHoldActive);
        Assert.False(tracker.GetChannel(InputChannelId.MouseLeft).IsDown);
        Assert.False(tracker.GetChannel(InputChannelId.MouseRight).IsDown);
        Assert.Equal(1, tracker.GetChannel(InputChannelId.MouseLeft).TotalPresses);
        Assert.Equal(1, tracker.GetChannel(InputChannelId.MouseRight).TotalPresses);

        // ResetPressCounts zeroes counters
        tracker.ResetPressCounts();
        Assert.Equal(0, tracker.GetChannel(InputChannelId.Key1).TotalPresses);
        Assert.Equal(0, tracker.GetChannel(InputChannelId.MouseLeft).TotalPresses);
    }

    [Fact]
    public void InputChannelTracker_ResetHeldStates_PreservesPressCountsAcrossPauseResume()
    {
        var tracker = new InputChannelTracker();
        var cursor = new Vector2(200f, 150f);

        // Accumulate presses while holding Key1 and MouseLeft
        tracker.Update(cursor, key1Down: true, key2Down: false, mouseLeftDown: true, mouseRightDown: false, disableMouseButtonsInGameplay: false);
        tracker.Update(cursor, key1Down: true, key2Down: true, mouseLeftDown: true, mouseRightDown: false, disableMouseButtonsInGameplay: false);

        Assert.Equal(1, tracker.GetChannel(InputChannelId.Key1).TotalPresses);
        Assert.Equal(1, tracker.GetChannel(InputChannelId.Key2).TotalPresses);
        Assert.Equal(1, tracker.GetChannel(InputChannelId.MouseLeft).TotalPresses);
        Assert.True(tracker.GetChannel(InputChannelId.Key1).IsDown);
        Assert.True(tracker.GetChannel(InputChannelId.Key2).JustPressed);

        // Simulate Pause -> Resume: clear held/edge flags without wiping TotalPresses
        tracker.ResetHeldStates();

        Assert.False(tracker.GetChannel(InputChannelId.Key1).IsDown);
        Assert.False(tracker.GetChannel(InputChannelId.Key2).IsDown);
        Assert.False(tracker.GetChannel(InputChannelId.Key2).JustPressed);
        Assert.False(tracker.GetChannel(InputChannelId.MouseLeft).IsDown);
        Assert.Equal(1, tracker.GetChannel(InputChannelId.Key1).TotalPresses);
        Assert.Equal(1, tracker.GetChannel(InputChannelId.Key2).TotalPresses);
        Assert.Equal(1, tracker.GetChannel(InputChannelId.MouseLeft).TotalPresses);

        // Next Key1 press increments from preserved count 1 -> 2 cleanly
        GameplayInputState resumed = tracker.Update(cursor, key1Down: true, key2Down: false, mouseLeftDown: false, mouseRightDown: false, disableMouseButtonsInGameplay: false);
        Assert.Equal(1, resumed.PressEventsThisFrame);
        Assert.Equal(2, tracker.GetChannel(InputChannelId.Key1).TotalPresses);
    }

    [Fact]
    public void ThemeCatalog_AllFourThemesDefined_WithDistinctPalettesAndFlags()
    {
        IReadOnlyList<ThemeDefinition> all = ThemeCatalog.All;
        Assert.Equal(4, all.Count);
        Assert.Equal(
            [
                VisualThemeId.NeonGlass,
                VisualThemeId.FrutigerAero,
                VisualThemeId.MonochromeDark,
                VisualThemeId.MonochromeLight
            ],
            all.Select(t => t.Id).ToArray());

        foreach (ThemeDefinition theme in all)
        {
            Assert.False(string.IsNullOrWhiteSpace(theme.DisplayName));
            Assert.Equal(4, theme.ComboColors.Length);
            Assert.Same(theme, ThemeCatalog.Get(theme.Id));
        }

        Assert.Equal([0, 1, 2, 3], all.Select(t => t.BackgroundShaderMode).ToArray());
        Assert.Equal(4, all.Select(t => t.BackgroundBase).Distinct().Count());
        Assert.Equal(4, all.Select(t => t.PrimaryAccent).Distinct().Count());

        ThemeDefinition neon = ThemeCatalog.Get(VisualThemeId.NeonGlass);
        ThemeDefinition aero = ThemeCatalog.Get(VisualThemeId.FrutigerAero);
        ThemeDefinition monoDark = ThemeCatalog.Get(VisualThemeId.MonochromeDark);
        ThemeDefinition monoLight = ThemeCatalog.Get(VisualThemeId.MonochromeLight);

        Assert.False(neon.IsGlossyAero);
        Assert.False(neon.IsLightMode);

        Assert.True(aero.IsGlossyAero);
        Assert.False(aero.IsLightMode);

        Assert.False(monoDark.IsGlossyAero);
        Assert.False(monoDark.IsLightMode);

        Assert.False(monoLight.IsGlossyAero);
        Assert.True(monoLight.IsLightMode);

        // Unknown enum falls back cleanly to NeonGlass
        Assert.Equal(VisualThemeId.NeonGlass, ThemeCatalog.Get((VisualThemeId)999).Id);
    }
}
