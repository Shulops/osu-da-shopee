using System.Diagnostics;
using System.Runtime.InteropServices;
using OsuDaShopee.Audio;
using OsuDaShopee.Core.Settings;
using OsuDaShopee.Core.Skins;
using OsuDaShopee.Core.Storage;
using OsuDaShopee.Game.Platform;
using OsuDaShopee.Game.Rendering;
using OsuDaShopee.Game.Screens;
using Raylib_cs;

namespace OsuDaShopee.Game;

internal static class Program
{
    private const int FullHdWidth = 1920;
    private const int FullHdHeight = 1080;
    private const int HdWidth = 1280;
    private const int HdHeight = 720;
    private const int MinWindowWidth = 960;
    private const int MinWindowHeight = 600;

    private static readonly IntPtr DpiAwarenessContextPerMonitorAwareV2 = new(-4);

    [DllImport("user32.dll")]
    private static extern bool SetProcessDpiAwarenessContext(IntPtr value);

    [DllImport("user32.dll")]
    private static extern bool SetProcessDPIAware();

    [STAThread]
    private static int Main(string[] args)
    {
        EnablePerMonitorDpiAwareness();
        bool isSmokeTest = args.Any(a => string.Equals(a, "--smoke-test", StringComparison.OrdinalIgnoreCase));
        return isSmokeTest ? RunSmokeTest() : RunApplication();
    }

    private static void EnablePerMonitorDpiAwareness()
    {
        try
        {
            if (!SetProcessDpiAwarenessContext(DpiAwarenessContextPerMonitorAwareV2))
                SetProcessDPIAware();
        }
        catch
        {
            // Ignore on platforms/hosts where DPI awareness is already locked by manifest.
        }
    }

    private static int RunApplication()
    {
        var store = new LibraryStore(AppContext.BaseDirectory);
        UserSettings settings = store.LoadSettings();

        // PerMonitorV2 DPI awareness (manifest + Win32) already provides 1:1 physical pixels without DWM scaling.
        // Do NOT set HighDpiWindow on Windows, or GLFW scales 1920x1080 by OS scale (e.g. 125% -> 2400x1350 overflow!).
        ConfigFlags initFlags = ConfigFlags.Msaa4xHint | ConfigFlags.ResizableWindow;
        if (settings.DisplayMode == DisplayMode.BorderlessFullscreen)
            initFlags |= ConfigFlags.UndecoratedWindow;

        int initW = settings.DisplayMode == DisplayMode.Windowed720p ? HdWidth : FullHdWidth;
        int initH = settings.DisplayMode == DisplayMode.Windowed720p ? HdHeight : FullHdHeight;

        Raylib.SetConfigFlags(initFlags);
        Raylib.InitWindow(initW, initH, "OSU DA SHOPEE");
        Raylib.SetWindowMinSize(MinWindowWidth, MinWindowHeight);
        ApplyDisplayMode(settings.DisplayMode);

        // Disable Raylib's default Esc-closes-window key so Esc pauses gameplay or closes overlays!
        Raylib.SetExitKey(KeyboardKey.Null);
        ApplyFpsCap(settings.FpsCap);

        AudioEngine? audio = null;
        ShaderLibrary? shaders = null;
        FontManager? fonts = null;
        SliderRenderer? sliders = null;
        OsuSkinManager? skins = null;
        SongSelectScreen? songSelect = null;
        ScreenManager? screens = null;

        try
        {
            string skinDir = EnsureDefaultHitsoundAvailable(Path.Combine(AppContext.BaseDirectory, "assets", "skin"));
            audio = new AudioEngine(skinOverrideDir: skinDir);
            audio.ApplySettings(settings);

            var themes = new ThemeManager(settings.Theme);
            shaders = new ShaderLibrary();
            fonts = new FontManager();
            sliders = new SliderRenderer(shaders);
            var skinStore = new OsuSkinStore(AppContext.BaseDirectory);
            skins = new OsuSkinManager(skinStore, audio, sliders, skinDir);
            if (!string.IsNullOrWhiteSpace(settings.ActiveSkinId) && !skins.ActivateSkin(settings.ActiveSkinId))
            {
                settings.ActiveSkinId = string.Empty;
            }
            var cursorTrail = new CursorTrailRenderer();
            var input = new InputManager();
            screens = new ScreenManager(themes, input);

            var importBrowser = new ImportBrowserOverlay(themes, fonts, audio);

            SettingsOverlay? settingsOverlay = null;
            settingsOverlay = new SettingsOverlay(
                settings,
                store,
                themes,
                fonts,
                audio,
                sliders,
                ApplyFpsCap,
                () => screens.CloseOverlay(),
                ApplyDisplayMode,
                skins,
                openSkinBrowser: onPicked =>
                {
                    importBrowser.Configure(
                        ImportBrowserFilter.OsuSkins,
                        "Importar Skin do osu! (.osk ou pasta com skin.ini)",
                        path =>
                        {
                            onPicked(path);
                        },
                        () => screens.OpenOverlay(settingsOverlay!));
                    screens.OpenOverlay(importBrowser);
                });

            bool exitRequested = false;
            MainMenuScreen? mainMenu = null;
            var updateChecker = new GitHubUpdateChecker();
            updateChecker.StartBackgroundCheck();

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
                () => screens.OpenOverlay(settingsOverlay),
                skins,
                importBrowser,
                onBackToMenu: () =>
                {
                    if (mainMenu is not null)
                        screens.TransitionTo(mainMenu);
                });

            mainMenu = new MainMenuScreen(
                settings,
                themes,
                shaders,
                fonts,
                audio,
                screens,
                onPlay: () => screens.TransitionTo(songSelect),
                onImport: () =>
                {
                    songSelect.RequestImportBrowserOnNextFrame();
                    screens.TransitionTo(songSelect);
                },
                onOpenSettings: () => screens.OpenOverlay(settingsOverlay),
                onQuit: () => exitRequested = true,
                getSongCount: () => songSelect.SongCount,
                updateChecker: updateChecker);

            screens.SetScreenImmediate(mainMenu);

            long prevTicks = Stopwatch.GetTimestamp();
            while (!exitRequested && !Raylib.WindowShouldClose())
            {
                long nowTicks = Stopwatch.GetTimestamp();
                double dtSec = (double)(nowTicks - prevTicks) / Stopwatch.Frequency;
                prevTicks = nowTicks;
                if (!double.IsFinite(dtSec) || dtSec < 0.0)
                    dtSec = 0.0;

                bool toggleFullscreen = Raylib.IsKeyPressed(KeyboardKey.F11)
                    || ((Raylib.IsKeyDown(KeyboardKey.LeftAlt) || Raylib.IsKeyDown(KeyboardKey.RightAlt))
                        && Raylib.IsKeyPressed(KeyboardKey.Enter));
                if (toggleFullscreen)
                {
                    settings.DisplayMode = settings.DisplayMode == DisplayMode.BorderlessFullscreen
                        ? DisplayMode.Windowed1080p
                        : DisplayMode.BorderlessFullscreen;
                    ApplyDisplayMode(settings.DisplayMode);
                    sliders.InvalidateAll();
                    try { store.SaveSettings(settings); } catch { }
                }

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
            skins?.Dispose();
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
        OsuSkinManager? skins = null;
        SongSelectScreen? songSelect = null;
        ScreenManager? screens = null;

        try
        {
            Raylib.SetConfigFlags(ConfigFlags.HiddenWindow | ConfigFlags.Msaa4xHint);
            Raylib.InitWindow(FullHdWidth, FullHdHeight, "OSU DA SHOPEE - Smoke Test");
            Raylib.SetExitKey(KeyboardKey.Null);
            Raylib.SetTargetFPS(0);

            var store = new LibraryStore(tempRoot);
            UserSettings settings = store.LoadSettings();

            string skinDir = EnsureDefaultHitsoundAvailable(Path.Combine(AppContext.BaseDirectory, "assets", "skin"));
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
            var skinStore = new OsuSkinStore(tempRoot);
            skins = new OsuSkinManager(skinStore, audio, sliders, skinDir);
            var cursorTrail = new CursorTrailRenderer();
            var input = new InputManager();
            screens = new ScreenManager(themes, input);

            var importBrowser = new ImportBrowserOverlay(themes, fonts, audio);
            var settingsOverlay = new SettingsOverlay(
                settings,
                store,
                themes,
                fonts,
                audio,
                sliders,
                ApplyFpsCap,
                () => screens.CloseOverlay(),
                ApplyDisplayMode,
                skins);

            MainMenuScreen? mainMenu = null;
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
                () => screens.OpenOverlay(settingsOverlay),
                skins,
                importBrowser,
                onBackToMenu: () =>
                {
                    if (mainMenu is not null)
                        screens.TransitionTo(mainMenu);
                });

            mainMenu = new MainMenuScreen(
                settings,
                themes,
                shaders,
                fonts,
                audio,
                screens,
                onPlay: () => screens.TransitionTo(songSelect),
                onImport: () => screens.TransitionTo(songSelect),
                onOpenSettings: () => screens.OpenOverlay(settingsOverlay),
                onQuit: () => { },
                getSongCount: () => songSelect.SongCount);

            // Step MainMenuScreen (interactive central emblem + slanted parallelogram buttons + parallax)
            screens.SetScreenImmediate(mainMenu);
            for (int f = 0; f < 10; f++)
            {
                StepAndRenderFrame(screens, themes, 1.0 / 60.0);
            }
            screens.OpenOverlay(settingsOverlay);
            settingsOverlay.SetSearchQuery("paralaxe");
            for (int f = 0; f < 8; f++)
            {
                StepAndRenderFrame(screens, themes, 1.0 / 60.0);
            }
            settingsOverlay.SetSearchQuery(string.Empty);
            screens.CloseOverlay();
            Console.WriteLine("Rendered MainMenuScreen + SettingsDrawer search cleanly");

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

            // Exercise built-in in-game ImportBrowserOverlay (zero Alt+Tab file browser)
            importBrowser.Configure(
                ImportBrowserFilter.AllSupported,
                "Smoke Test Import Browser",
                _ => { },
                () => screens.CloseOverlay());
            screens.OpenOverlay(importBrowser);
            for (int f = 0; f < 4; f++)
            {
                StepAndRenderFrame(screens, themes, 1.0 / 60.0);
            }
            screens.CloseOverlay();
            Console.WriteLine("Rendered ImportBrowserOverlay cleanly");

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
            skins?.Dispose();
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

    private static void ApplyDisplayMode(DisplayMode mode)
    {
        if (!Raylib.IsWindowReady())
            return;

        int monitor = Raylib.GetCurrentMonitor();
        int monW = Raylib.GetMonitorWidth(monitor);
        int monH = Raylib.GetMonitorHeight(monitor);
        if (monW <= 0) monW = FullHdWidth;
        if (monH <= 0) monH = FullHdHeight;
        System.Numerics.Vector2 monPos = Raylib.GetMonitorPosition(monitor);

        if (mode == DisplayMode.BorderlessFullscreen)
        {
            // Extending height by +1px prevents Windows/NVIDIA OpenGL from promoting the borderless window
            // into Exclusive Fullscreen (DirectFlip), keeping it 100% capturable by Zoom, Discord, OBS, and Teams.
            Raylib.SetWindowState(ConfigFlags.UndecoratedWindow);
            Raylib.SetWindowPosition((int)monPos.X, (int)monPos.Y);
            Raylib.SetWindowSize(monW, monH + 1);
        }
        else
        {
            Raylib.ClearWindowState(ConfigFlags.UndecoratedWindow);
            int targetW = mode == DisplayMode.Windowed1080p ? Math.Min(FullHdWidth, Math.Max(MinWindowWidth, monW - 40)) : Math.Min(HdWidth, monW);
            int targetH = mode == DisplayMode.Windowed1080p ? Math.Min(FullHdHeight, Math.Max(MinWindowHeight, monH - 80)) : Math.Min(HdHeight, monH);
            Raylib.SetWindowSize(targetW, targetH);
            Raylib.SetWindowPosition((int)monPos.X + Math.Max(0, (monW - targetW) / 2), (int)monPos.Y + Math.Max(0, (monH - targetH) / 2));
        }
    }

    private static string EnsureDefaultHitsoundAvailable(string preferredSkinDir)
    {
        try
        {
            string preferredFile = Path.Combine(preferredSkinDir, "hitnormal.wav");
            if (File.Exists(preferredFile))
                return preferredSkinDir;

            using Stream? res = typeof(Program).Assembly.GetManifestResourceStream("OsuDaShopee.Game.Assets.hitnormal.wav");
            if (res is null)
                return preferredSkinDir;

            try
            {
                Directory.CreateDirectory(preferredSkinDir);
                using FileStream fs = File.Create(preferredFile);
                res.CopyTo(fs);
                return preferredSkinDir;
            }
            catch
            {
                // Fallback to user temp dir if executable sits in a read-only folder
                string tempSkinDir = Path.Combine(Path.GetTempPath(), "OsuDaShopee_Skin");
                Directory.CreateDirectory(tempSkinDir);
                string tempFile = Path.Combine(tempSkinDir, "hitnormal.wav");
                if (!File.Exists(tempFile))
                {
                    res.Position = 0;
                    using FileStream fs = File.Create(tempFile);
                    res.CopyTo(fs);
                }
                return tempSkinDir;
            }
        }
        catch
        {
            return preferredSkinDir;
        }
    }
}
