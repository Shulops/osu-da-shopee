using System.Numerics;
using OsuDaShopee.Core.Settings;
using OsuDaShopee.Game.Rendering;
using OsuDaShopee.Game.Screens;

namespace OsuDaShopee.Game.Tests;

public class ScreenManagerTests
{
    [Fact]
    public void ScreenManager_TransitionsBetweenScreens_InvokingOnExitAndOnEnterInOrder()
    {
        var themes = new ThemeManager(VisualThemeId.NeonGlass);
        var manager = new ScreenManager(themes);
        var log = new List<string>();

        var screenA = new StubScreen("A", log);
        var screenB = new StubScreen("B", log);
        var screenC = new StubScreen("C", log);

        manager.SetScreenImmediate(screenA);
        Assert.Same(screenA, manager.CurrentScreen);
        Assert.False(manager.IsTransitioning);
        Assert.Equal(["A:Enter"], log);

        manager.TransitionTo(screenB);
        Assert.True(manager.IsTransitioning);

        // During fade-out, screen A remains current and is not updated during exit fade
        manager.Update(0.05);
        Assert.Same(screenA, manager.CurrentScreen);

        // Mid-transition override before fade-out completes switches pending target to C
        manager.TransitionTo(screenC);

        // Step past fade-out (0.14s total -> 0.05 + 0.05 + 0.05 = 0.15s in 0.05s clamped steps)
        manager.Update(0.05);
        manager.Update(0.05);

        Assert.Same(screenC, manager.CurrentScreen);
        Assert.Equal(["A:Enter", "A:Exit", "C:Enter"], log);

        // Step through fade-in (0.16s total) -> underlying screen receives updates cleanly
        for (int i = 0; i < 5; i++)
            manager.Update(0.04);

        Assert.False(manager.IsTransitioning);
        Assert.True(screenC.UpdateCount > 0);
        Assert.Equal(0, screenB.EnterCount);

        manager.Shutdown();
        Assert.Null(manager.CurrentScreen);
        Assert.Equal("C:Exit", log[^1]);
    }

    [Fact]
    public void ScreenManager_OverlaySlot_PausesUnderlyingScreenAndClearsOnCloseOrTransition()
    {
        var themes = new ThemeManager(VisualThemeId.FrutigerAero);
        var manager = new ScreenManager(themes);
        var log = new List<string>();

        var main = new StubScreen("Main", log);
        var overlay = new StubScreen("Settings", log);
        var next = new StubScreen("Next", log);

        manager.SetScreenImmediate(main);
        manager.Update(0.016);
        Assert.Equal(1, main.UpdateCount);

        manager.OpenOverlay(overlay);
        Assert.True(manager.HasOverlay);
        Assert.Same(overlay, manager.ActiveOverlay);

        manager.Update(0.016);
        manager.Update(0.016);
        Assert.Equal(1, main.UpdateCount);
        Assert.Equal(2, overlay.UpdateCount);

        manager.CloseOverlay();
        Assert.False(manager.HasOverlay);
        Assert.Null(manager.ActiveOverlay);

        manager.Update(0.016);
        Assert.Equal(2, main.UpdateCount);

        // Open overlay again and transition -> overlay must close automatically on screen switch
        manager.OpenOverlay(overlay);
        manager.TransitionTo(next);
        for (int i = 0; i < 6; i++)
            manager.Update(0.04);

        Assert.False(manager.HasOverlay);
        Assert.Same(next, manager.CurrentScreen);
    }

    [Fact]
    public void ScreenUiHelper_FormatsScoresAndClocksCleanly()
    {
        Assert.Equal("00,000,000", ScreenUiHelper.FormatScore8(0));
        Assert.Equal("00,482,910", ScreenUiHelper.FormatScore8(482_910));
        Assert.Equal("99,999,999", ScreenUiHelper.FormatScore8(123_456_789));
        Assert.Equal("00,000,000", ScreenUiHelper.FormatScore8(-50));

        Assert.Equal("00:00", ScreenUiHelper.FormatClockMmSs(-1500));
        Assert.Equal("00:00", ScreenUiHelper.FormatClockMmSs(double.NaN));
        Assert.Equal("00:20", ScreenUiHelper.FormatClockMmSs(20_625));
        Assert.Equal("02:05", ScreenUiHelper.FormatClockMmSs(125_400));
    }

    [Fact]
    public void ScreenUiHelper_TrackMouseMovement_IgnoresStationaryAndInitializesCleanly()
    {
        Vector2 lastPos = Vector2.Zero;
        bool hasLast = false;

        // First call initializes anchor and reports false so stationary hover does not steal keyboard focus
        Assert.False(ScreenUiHelper.TrackMouseMovement(new Vector2(500f, 300f), ref lastPos, ref hasLast));
        Assert.True(hasLast);

        // Sub-pixel / stationary poll remains false
        Assert.False(ScreenUiHelper.TrackMouseMovement(new Vector2(500.5f, 300.5f), ref lastPos, ref hasLast));

        // Actual movement (> 1px squared) returns true and updates lastPos
        Assert.True(ScreenUiHelper.TrackMouseMovement(new Vector2(510f, 300f), ref lastPos, ref hasLast));
        Assert.Equal(new Vector2(510f, 300f), lastPos);
    }

    private sealed class StubScreen(string name, List<string> log) : IGameScreen
    {
        public int EnterCount { get; private set; }
        public int UpdateCount { get; private set; }

        public void OnEnter()
        {
            EnterCount++;
            log.Add($"{name}:Enter");
        }

        public void OnExit()
        {
            log.Add($"{name}:Exit");
        }

        public void Update(double dtSec)
        {
            UpdateCount++;
        }

        public void Render()
        {
        }
    }
}
