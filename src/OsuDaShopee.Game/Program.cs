using System.Diagnostics;
using OsuDaShopee.Audio;
using OsuDaShopee.Core.Settings;
using OsuDaShopee.Core.Storage;
using OsuDaShopee.Game.Platform;
using OsuDaShopee.Game.Rendering;
using OsuDaShopee.Game.Screens;
using Raylib_cs;

namespace OsuDaShopee.Game;

internal static class Program
{
    private const int InitialWindowWidth = 1280;
    private const int InitialWindowHeight = 720;
    private const int MinWindowWidth = 960;
    private const int MinWindowHeight = 600;

    [STAThread]
    private static int Main(string[] args)
    {
        bool isSmokeTest = args.Any(a => string.Equals(a, "--smoke-test", StringComparison.OrdinalIgnoreCase));
        return isSmokeTest ? RunSmokeTest() : RunApplication();
    }

    private static int RunApplication()
    {
        Raylib.SetConfigFlags(ConfigFlags.Msaa4xHint | ConfigFlags.ResizableWindow);
        Raylib.InitWindow(InitialWindowWidth, InitialWindowHeight, "OSU DA SHOPEE");
        Raylib.SetWindowMinSize(MinWindowWidth, MinWindowHeight);
        CenterWindowOnCurrentMonitor(InitialWindowWidth, InitialWindowHeight);

        // Disable Raylib's default Esc-closes-window key so Esc pauses gameplay or closes overlays!
        Raylib.SetExitKey(KeyboardKey.Null);

        var store = new LibraryStore(AppContext.BaseDirectory);
        UserSettings settings = store.LoadSettings();
        ApplyFpsCap(settings.FpsCap);

        AudioEngine? audio = null;
        ShaderLibrary? shaders = null;
        FontManager? fonts = null;
        SliderRenderer? sliders = null;
        SongSelectScreen? songSelect = null;
        ScreenManager? screens = null;

        try
        {
            string skinDir = Path.Combine(AppContext.BaseDirectory, "assets", "skin");
            audio = new AudioEngine(skinOverrideDir: skinDir);
            audio.ApplySettings(settings);

            var themes = new ThemeManager(settings.Theme);
            shaders = new ShaderLibrary();
            fonts = new FontManager();
            sliders = new SliderRenderer(shaders);
            var cursorTrail = new CursorTrailRenderer();
            var input = new InputManager();
            screens = new ScreenManager(themes);

            SettingsOverlay? settingsOverlay = null;
            settingsOverlay = new SettingsOverlay(
                settings,
                store,
                themes,
                fonts,
                audio,
                sliders,
                ApplyFpsCap,
                () => screens.CloseOverlay());

            songSelect = new SongSelectScreen(
                store,
                audio,
                settings,
                themes,
                shaders,
                fonts,
                sliders,
                cursorTrail,
                input,
                screens,
                () => screens.OpenOverlay(settingsOverlay));

            screens.SetScreenImmediate(songSelect);

            long prevTicks = Stopwatch.GetTimestamp();
            while (!Raylib.WindowShouldClose())
            {
                long nowTicks = Stopwatch.GetTimestamp();
                double dtSec = (double)(nowTicks - prevTicks) / Stopwatch.Frequency;
                prevTicks = nowTicks;
                if (!double.IsFinite(dtSec) || dtSec < 0.0)
                    dtSec = 0.0;

                screens.Update(dtSec);

                Raylib.BeginDrawing();
                Raylib.ClearBackground(themes.Current.BackgroundBase);
                screens.Render();
                Raylib.EndDrawing();
            }

            return 0;
        }
        finally
        {
            screens?.Shutdown();
            try
            {
                store.SaveSettings(settings);
            }
            catch
            {
                // Ignore persistence errors during teardown.
            }

            songSelect?.Dispose();
            sliders?.Dispose();
            fonts?.Dispose();
            shaders?.Dispose();
            audio?.Dispose();

            if (Raylib.IsWindowReady())
                Raylib.CloseWindow();
        }
    }

    private static int RunSmokeTest()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"OsuDaShopee_Smoke_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        AudioEngine? audio = null;
        ShaderLibrary? shaders = null;
        FontManager? fonts = null;
        SliderRenderer? sliders = null;
        SongSelectScreen? songSelect = null;
        ScreenManager? screens = null;

        try
        {
            Raylib.SetConfigFlags(ConfigFlags.HiddenWindow | ConfigFlags.Msaa4xHint);
            Raylib.InitWindow(InitialWindowWidth, InitialWindowHeight, "OSU DA SHOPEE - Smoke Test");
            Raylib.SetExitKey(KeyboardKey.Null);
            Raylib.SetTargetFPS(0);

            var store = new LibraryStore(tempRoot);
            UserSettings settings = store.LoadSettings();

            string skinDir = Path.Combine(AppContext.BaseDirectory, "assets", "skin");
            audio = new AudioEngine(skinOverrideDir: skinDir);
            audio.ApplySettings(settings);

            var themes = new ThemeManager(settings.Theme);
            shaders = new ShaderLibrary();
            if (!shaders.AllShadersValid)
            {
                Console.Error.WriteLine($"SMOKE_TEST_FAILED: Invalid shaders: {string.Join(", ", shaders.FailedShaders)}");
                return 1;
            }
            Console.WriteLine($"AllShadersValid: {shaders.AllShadersValid}");

            fonts = new FontManager();
            bool hasAscii = fonts.CanResolveCodepoint('A');
            bool hasCjk = fonts.CanResolveCodepoint('あ');
            Console.WriteLine($"FontManager ready (ASCII={hasAscii}, CJK={hasCjk})");

            sliders = new SliderRenderer(shaders);
            var cursorTrail = new CursorTrailRenderer();
            var input = new InputManager();
            screens = new ScreenManager(themes);

            var settingsOverlay = new SettingsOverlay(
                settings,
                store,
                themes,
                fonts,
                audio,
                sliders,
                ApplyFpsCap,
                () => screens.CloseOverlay());

            songSelect = new SongSelectScreen(
                store,
                audio,
                settings,
                themes,
                shaders,
                fonts,
                sliders,
                cursorTrail,
                input,
                screens,
                () => screens.OpenOverlay(settingsOverlay));

            screens.SetScreenImmediate(songSelect);

            // Step SongSelectScreen and SettingsOverlay across all 4 themes
            foreach (VisualThemeId themeId in Enum.GetValues<VisualThemeId>())
            {
                themes.SetTheme(themeId);
                sliders.InvalidateAll();

                for (int f = 0; f < 4; f++)
                {
                    StepAndRenderFrame(screens, themes, 1.0 / 60.0);
                }

                screens.OpenOverlay(settingsOverlay);
                for (int f = 0; f < 3; f++)
                {
                    StepAndRenderFrame(screens, themes, 1.0 / 60.0);
                }
                screens.CloseOverlay();
                Console.WriteLine($"Rendered theme cleanly: {themeId}");
            }

            // Transition to GameplayScreen with Demo track and render active objects + sliders
            themes.SetTheme(VisualThemeId.NeonGlass);
            if (!songSelect.LaunchSelectedGameplay())
            {
                Console.Error.WriteLine("SMOKE_TEST_FAILED: Failed to launch Demo GameplayScreen.");
                return 1;
            }

            // Step through ScreenManager transition until GameplayScreen has entered
            for (int f = 0; f < 25; f++)
            {
                StepAndRenderFrame(screens, themes, 1.0 / 60.0);
            }

            // Seek forward into active Demo chart objects (circles + approach rings + sliders)
            audio.Mixer.SeekMs(1700.0);
            audio.Mixer.Play();
            audio.Clock.SeekTo(1700.0, musicAlreadyStarted: true);

            for (int f = 0; f < 15; f++)
            {
                StepAndRenderFrame(screens, themes, 1.0 / 60.0);
            }

            if (sliders.CachedCount <= 0)
            {
                Console.Error.WriteLine("SMOKE_TEST_FAILED: Expected SliderRenderer to render and cache active Demo slider.");
                return 1;
            }
            Console.WriteLine($"GameplayScreen active: {screens.CurrentScreen is GameplayScreen}, CachedSliders: {sliders.CachedCount}");

            // Transition cleanly back to SongSelectScreen
            screens.TransitionTo(songSelect);
            for (int f = 0; f < 25; f++)
            {
                StepAndRenderFrame(screens, themes, 1.0 / 60.0);
            }
            Console.WriteLine($"Returned to SongSelectScreen: {screens.CurrentScreen is SongSelectScreen}");

            Console.WriteLine("SMOKE_TEST_OK");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"SMOKE_TEST_FAILED: {ex}");
            return 1;
        }
        finally
        {
            screens?.Shutdown();
            songSelect?.Dispose();
            sliders?.Dispose();
            fonts?.Dispose();
            shaders?.Dispose();
            audio?.Dispose();

            if (Raylib.IsWindowReady())
                Raylib.CloseWindow();

            try
            {
                if (Directory.Exists(tempRoot))
                    Directory.Delete(tempRoot, recursive: true);
            }
            catch
            {
                // Ignore temp folder cleanup errors.
            }
        }
    }

    private static void StepAndRenderFrame(ScreenManager screens, ThemeManager themes, double dtSec)
    {
        screens.Update(dtSec);
        Raylib.BeginDrawing();
        Raylib.ClearBackground(themes.Current.BackgroundBase);
        screens.Render();
        Raylib.EndDrawing();
    }

    private static void ApplyFpsCap(FpsCapMode mode)
    {
        if (!Raylib.IsWindowReady())
            return;

        if (mode == FpsCapMode.VSync)
        {
            Raylib.SetWindowState(ConfigFlags.VSyncHint);
            Raylib.SetTargetFPS(0);
        }
        else
        {
            Raylib.ClearWindowState(ConfigFlags.VSyncHint);
            int targetFps = mode switch
            {
                FpsCapMode.Fps144 => 144,
                FpsCapMode.Fps240 => 240,
                FpsCapMode.Fps360 => 360,
                FpsCapMode.Uncapped => 0,
                _ => 240
            };
            Raylib.SetTargetFPS(targetFps);
        }
    }

    private static void CenterWindowOnCurrentMonitor(int width, int height)
    {
        int monitor = Raylib.GetCurrentMonitor();
        int monW = Raylib.GetMonitorWidth(monitor);
        int monH = Raylib.GetMonitorHeight(monitor);
        if (monW > width && monH > height)
        {
            Raylib.SetWindowPosition((monW - width) / 2, (monH - height) / 2);
        }
    }
}
