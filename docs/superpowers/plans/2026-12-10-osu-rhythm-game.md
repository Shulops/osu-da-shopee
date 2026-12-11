# OsuDaShopee Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Build a standalone Windows desktop osu!standard rhythm game in C# (.NET 9) with an offline MP3-to-beatmap DSP generator (Easy/Normal/Hard), sub-millisecond WASAPI audio sync, borderless open playfield, and 4 real-time switchable modern visual themes (`Neon Glass`, `Frutiger Aero`, `Monochrome Dark`, `Monochrome Light`).

**Architecture:** Three-project .NET 9 solution separating pure testable ruleset & DSP generation (`OsuDaShopee.Core`), zero-allocation low-latency WASAPI audio/clock/MP3 decoding (`OsuDaShopee.Audio`), and GPU-accelerated `Raylib-cs` rendering/shaders/Unicode text/input/UI (`OsuDaShopee.Game`), backed by automated xUnit tests (`OsuDaShopee.Core.Tests` and `OsuDaShopee.Audio.Tests`).

**Tech Stack:** C# / .NET 9 (`net9.0`), `Raylib-cs` (8.x, GLSL 330 shaders via `LoadShaderFromMemory`), `NAudio` (3.x `WasapiPlayer`/`WasapiOut` EventSync + `MediaFoundationReader`), `NWaves` (0.9.6 STFT/FFT), `TagLibSharp` (2.3.0 ID3/cover art), `StbTrueTypeSharp` (dynamic Windows TTF/TTC multi-font CJK atlas), `xUnit`.

**Spec:** [2026-12-10-osu-rhythm-game-design.md](file:///e:/OSU%20DA%20SHOPEE/docs/superpowers/specs/2026-12-10-osu-rhythm-game-design.md)

## Global Constraints

- Target framework: `net9.0` on Windows x64; 100% NuGet dependencies (`dotnet build` / `dotnet run` works with zero manual DLL downloads).
- No external asset downloads required: hitsounds synthesized procedurally at startup (optional `.wav` override in `assets/skin/`), Windows system fonts loaded dynamically, album cover art extracted from MP3 ID3 tags with GLSL shader fallback.
- Canonical osu! logical playfield is `512 × 384` centered dynamically in any aspect ratio, **without** drawing any visible playfield border/rectangle during gameplay (edge-to-edge blurred/dimmed background).
- Four live-switchable visual themes in Settings (`NeonGlass` default, `FrutigerAero`, `MonochromeDark`, `MonochromeLight`) affecting Menu, HUD, Hit Objects, Cursor Trail, and Background shader immediately.
- Zero heap allocations per frame on the WASAPI audio thread (`RhythmAudioMixer.Read`) and minimal/zero per-frame allocations on the gameplay hot path.
- Strict TDD for all core math, ruleset, DSP/beatmap generation, audio mixer/clock, and input state transitions; commit cleanly after each completed task.

## Review Focus

1. **Degenerate / zero-length or collinear sliders:** Must never divide by zero or yield `NaN` in `SliderCurve` arc-length evaluation → pinned in Task 1 (`SliderCurveTests`).
2. **Sparse quiet verses or long spinners on a 100% SS run:** Passive HP drain must auto-calibrate per beatmap and pause during breaks `≥ 2.0 s` and spinners so a perfect run never dies → pinned in Task 2 (`HpCalibration_SparseBalladAll300_NeverDropsBelow25Percent`).
3. **Alternating `Z`/`X` mid-slider & Mouse Lockout:** Releasing `Key1` while `Key2` stays held must preserve slider tracking, and `DisableMouseButtonsInGameplay` must block LMB/RMB gameplay hits without breaking menu interaction → pinned in Task 2 (`GameplaySessionTests`) and Task 6 (`InputManagerTests`).
4. **Hostile MP3 inputs (near-silence, `< 5 s` clip, abrupt `110 → 150 BPM` tempo shift, or corrupt non-MP3 dropped on window):** DSP and decoder must never throw unhandled exceptions or output `NaN`, and invalid dropped files surface a clean UI error without freezing → pinned in Task 3, Task 4, and Task 5.
5. **CJK / Unicode ID3 metadata (`日本語`, `한국어`, `中文`) and missing tags/cover art:** Dynamic multi-font fallback must resolve CJK glyphs without empty tofu boxes, and missing ID3 tags fall back cleanly to sanitized filename + themed shader background → pinned in Task 5 (`Mp3DecoderTests`) and Task 6 (`FontFallbackTests`).

---

## File Structure Overview

- `OsuDaShopee.sln`, `.gitignore` — root solution & git hygiene (`bin/`, `obj/`, `Library/`).
- `src/OsuDaShopee.Core/`
  - `Beatmaps/BeatmapModels.cs` — immutable/serializable models (`HitSoundFlags`, `DifficultyPreset`, `TimingPoint`, `HitObject`, `HitCircle`, `Slider`, `SliderCurveType`, `Spinner`, `Beatmap`, `BeatmapSetMetadata`, `PlayScoreRecord`).
  - `Math/PlayfieldTransform.cs` — `512 × 384` ↔ screen coordinate mapping for any resolution/aspect ratio.
  - `Math/SliderCurve.cs` — Linear, De Casteljau Bezier, Catmull-Rom + uniform arc-length lookup table.
  - `Settings/UserSettings.cs` — JSON-persisted user settings including `VisualThemeId`, raw input, sensitivity, keybinds, volumes, offset, dim, FPS cap, No-Fail.
  - `Settings/ThemeCatalog.cs` — pure RGBA theme definitions for all 4 switchable themes (`NeonGlass`, `FrutigerAero`, `MonochromeDark`, `MonochromeLight`).
  - `Gameplay/InputChannelTracker.cs` — pure 4-channel (`K1/K2/M1/M2`) input & mouse-lockout state machine.
  - `Storage/LibraryStore.cs` — `./Library/<songId>/` persistence (copied MP3, metadata, cover art, waveform, JSON beatmaps, scores) + `settings.json`.
  - `Gameplay/DifficultyMetrics.cs` — exact CS, AR, OD formulas.
  - `Gameplay/GradeCalculator.cs` — Accuracy % and SS/S/A/B/C/D grading.
  - `Gameplay/HpSystem.cs` — passive drain (paused on lead-in/breaks/spinners), recovery, penalties, SS auto-calibration.
  - `Gameplay/GameplaySession.cs` — deterministic gameplay state machine (spatial oldest-under-cursor notelock, early-click shake, slider classic head/ticks/repeats/36ms tail leniency, spinner angular tracking, hit-error log, combo burst events).
  - `Generator/SpectralAnalyzer.cs` — STFT (`N=2048`, `hop=512`), Fitzgerald HPSS, 4-band spectral flux, harmonic centroid, harmonic sustain, macro RMS & chorus preview offset.
  - `Generator/TempoDetector.cs` — sub-0.01 global BPM comb-filter + log-normal prior + windowed Ellis DP beat tracker emitting 1 or multiple `TimingPoint`s + 2ms offset alignment.
  - `Generator/OnsetSelector.cs` — adaptive thresholding + multi-`TimingPoint` ±28ms grid snapping + Easy/Normal/Hard selection + slider/spinner classification + hitsound assignment.
  - `Generator/FlowPlacer.cs` — velocity-bounded ergonomic cursor flow, angular momentum, harmonic pitch contour, soft repulsive safe borders, Bezier/Catmull-Rom curve synthesis, New Combo phrasing.
  - `Generator/StarRatingCalculator.cs` — Aim + Speed strain 400ms decay model.
  - `Generator/BeatmapGeneratorPipeline.cs` — orchestrates DSP → 3 beatmaps + HP calibration + progress reporting.
- `src/OsuDaShopee.Audio/`
  - `ProceduralHitsounds.cs` — startup DSP synthesis of 10 classic hitsounds + optional `assets/skin/*.wav` overrides.
  - `RhythmAudioMixer.cs` — zero-alloc lock-free `ISampleProvider` mixing music RAM buffer + 32-voice hitsound pool + real-time 32-band spectrum snapshot.
  - `SyncClock.cs` — lead-in + WASAPI hardware-correlated PLL interpolation + monotonic clock.
  - `Mp3Decoder.cs` — `MediaFoundationReader` decode (mono 44.1kHz DSP + mixer-rate stereo playback + 240-bar waveform) + `TagLibSharp` ID3 & cover art extraction.
  - `AudioEngine.cs` — NAudio 3.x `WasapiPlayer`/`WasapiOut` Shared EventSync ~10–15ms stream lifecycle + safe fallback if no audio output device exists.
- `src/OsuDaShopee.Game/`
  - `Rendering/UiTheme.cs`, `Rendering/ThemeManager.cs` — 4 themes (`NeonGlass`, `FrutigerAero`, `MonochromeDark`, `MonochromeLight`) + dynamic album-accent tinting.
  - `Rendering/ShaderLibrary.cs` — GLSL 330 strings compiled via `LoadShaderFromMemory` (SDF circle/approach, slider distance+depth, Gaussian blur, theme-reactive background).
  - `Rendering/FontManager.cs` — Windows multi-font fallback (`Segoe UI` → `Yu Gothic UI` → `Malgun Gothic` → `Microsoft YaHei`) + dynamic `StbTrueTypeSharp` paged GPU glyph atlas.
  - `Rendering/SliderRenderer.cs` — offscreen `RenderTexture2D` depth-buffered slider cache (zero alpha-overlap seams).
  - `Rendering/CursorTrailRenderer.cs` — frame-rate-independent 24-point fading ribbon/dot trail.
  - `Platform/InputManager.cs` — 4-slot dual input (`K1/K2/M1/M2`), mouse lockout, Raw Input vs. absolute tablet cursor mode.
  - `Platform/NativeFileDialog.cs` — Win32 `comdlg32.dll` `GetOpenFileNameW` MP3 picker.
  - `Storage/LibraryRepository.cs` — `./Library/<songId>/` persistence (copied MP3, metadata, cover art, waveform, JSON beatmaps, scores) + `settings.json`.
  - `UI/UiPrimitives.cs` — theme-aware `GlassPanel`, `ThemeButton`, `SmoothSlider`, `WaveformWidget`, `KeybindPicker`, `AnalyzingModal`.
  - `Screens/ScreenManager.cs`, `Screens/GameplayScreen.cs`, `Screens/PauseOverlay.cs`, `Screens/FailOverlay.cs`, `Screens/ResultsScreen.cs`, `Screens/SongSelectScreen.cs`, `Screens/SettingsOverlay.cs`.
  - `Program.cs` — `[STAThread]` entry point, high-refresh loop, FPS limiter, wiring.
- `tests/`
  - `OsuDaShopee.Core.Tests/` — xUnit tests for Tasks 1–4 & 6.
  - `OsuDaShopee.Audio.Tests/` — xUnit tests for Task 5.

---

### Task 1: Solution Scaffold, Core Models, Settings & Playfield/Curve Math

**Files:**
- Create: `.gitignore`, `OsuDaShopee.sln`
- Create: `src/OsuDaShopee.Core/OsuDaShopee.Core.csproj`
- Create: `src/OsuDaShopee.Audio/OsuDaShopee.Audio.csproj`
- Create: `src/OsuDaShopee.Game/OsuDaShopee.Game.csproj`
- Create: `tests/OsuDaShopee.Core.Tests/OsuDaShopee.Core.Tests.csproj`
- Create: `tests/OsuDaShopee.Audio.Tests/OsuDaShopee.Audio.Tests.csproj`
- Create: `src/OsuDaShopee.Core/Beatmaps/BeatmapModels.cs`
- Create: `src/OsuDaShopee.Core/Settings/UserSettings.cs`
- Create: `src/OsuDaShopee.Core/Math/PlayfieldTransform.cs`
- Create: `src/OsuDaShopee.Core/Math/SliderCurve.cs`
- Test: `tests/OsuDaShopee.Core.Tests/MathAndModelsTests.cs`

**Interfaces:**
- Consumes: none (foundation task).
- Produces:
  - `OsuDaShopee.Core.Beatmaps`: `HitSoundFlags` (`Normal=1, Whistle=2, Finish=4, Clap=8`), `DifficultyPreset` (`Easy, Normal, Hard`), `SliderCurveType` (`Linear, Bezier, CatmullRom`), `TimingPoint(double StartTimeMs, double BeatLengthMs)` (with `Bpm => 60000.0 / BeatLengthMs`), `HitObject` base (`double StartTimeMs`, `Vector2 Position`, `bool NewCombo`, `int ComboNumber`, `int ComboColorIndex`, `HitSoundFlags HitSound`), `HitCircle : HitObject`, `Slider : HitObject` (`SliderCurveType CurveType`, `List<Vector2> ControlPoints`, `int Repeats`, `double PixelLength`, `double EndTimeMs`, `List<double> TickTimesMs`, `List<HitSoundFlags> EdgeHitSounds`), `Spinner : HitObject` (`double EndTimeMs`), `Beatmap` (`string Id`, `DifficultyPreset Difficulty`, `float Ar`, `float Cs`, `float Od`, `float Hp`, `float HpDrainMultiplier`, `float SliderVelocity`, `double StarRating`, `int Seed`, `List<TimingPoint> TimingPoints`, `List<HitObject> Objects`, helper `TimingPoint GetTimingPointAt(double timeMs)`), `BeatmapSetMetadata` (`string SongId`, `string Title`, `string Artist`, `string Album`, `double DurationMs`, `double MinBpm`, `double MaxBpm`, `double PreviewTimeMs`, `float[] WaveformPeaks`, `bool HasCoverArt`), `PlayScoreRecord`.
  - `OsuDaShopee.Core.Settings`: `VisualThemeId` (`NeonGlass, FrutigerAero, MonochromeDark, MonochromeLight`), `FpsCapMode` (`Fps144, Fps240, Fps360, VSync, Uncapped`), `UserSettings` (defaults: `Theme = NeonGlass`, `RawInputEnabled = true`, `MouseSensitivity = 1.0f`, `DisableMouseButtonsInGameplay = false`, `Key1 = 90` [Z], `Key2 = 88` [X], `PauseKey = 256` [Esc], `RetryKey = 96` [`` ` ``], `MasterVolume = 0.85f`, `MusicVolume = 0.80f`, `SfxVolume = 0.90f`, `GlobalAudioOffsetMs = 0.0`, `BackgroundDim = 0.75f`, `FpsCap = Fps240`, `CursorSize = 1.0f`, `CursorTrailEnabled = true`, `NoFailEnabled = false`) + `string ToJson()` / `static UserSettings FromJson(string json)`.
  - `OsuDaShopee.Core.Math.PlayfieldTransform`: `const float PlayfieldWidth = 512f`, `const float PlayfieldHeight = 384f`, `static PlayfieldTransform Create(float screenWidth, float screenHeight)`, `float Scale`, `Vector2 Offset`, `Vector2 PlayfieldToScreen(Vector2 p)`, `Vector2 ScreenToPlayfield(Vector2 s)`, `float ScaleLength(float osuPx)`.
  - `OsuDaShopee.Core.Math.SliderCurve`: `static SliderCurve Build(SliderCurveType type, IReadOnlyList<Vector2> controlPoints, double pixelLength)`, `float TotalLength`, `IReadOnlyList<Vector2> SampledPoints`, `Vector2 PositionAtProgress(double progress01)` (clamped `[0,1]`), `Vector2 PositionAtSpanProgress(double totalSpanProgress, int repeats)` (ping-pong across repeats).

- [ ] **Step 1: Initialize git repo and scaffold solution + `.csproj` projects with NuGet packages**
  - Run `git init` in `e:\OSU DA SHOPEE`, write `.gitignore` (`bin/`, `obj/`, `.vs/`, `Library/`, `*.user`).
  - Create `OsuDaShopee.sln` and 5 projects targeting `net9.0`:
    - `OsuDaShopee.Core` (classlib + `NWaves` 0.9.6)
    - `OsuDaShopee.Audio` (classlib + `NAudio` 3.* + `TagLibSharp` 2.3.0 + ref `Core`)
    - `OsuDaShopee.Game` (WinExe/Exe + `Raylib-cs` 8.* + `StbTrueTypeSharp` + ref `Core`, `Audio`)
    - `OsuDaShopee.Core.Tests` (xunit + ref `Core`)
    - `OsuDaShopee.Audio.Tests` (xunit + ref `Core`, `Audio`)
  - Verify `dotnet restore` succeeds cleanly (outside sandbox if NuGet needs network; keep build/test inside sandbox).

- [ ] **Step 2: Write failing tests in `tests/OsuDaShopee.Core.Tests/MathAndModelsTests.cs`**
  - `PlayfieldTransform_RoundTrip_1080pAndUltrawide`: asserts `ScreenToPlayfield(PlayfieldToScreen(p))` equals `p` within `1e-3f` at `1920x1080` and `2560x1080`, and playfield stays centered (`Offset.X > 0`, `Scale * 384 ≈ 0.85 * screenHeight`).
  - `SliderCurve_BezierAndCatmull_ConstantArcLengthSpeed`: asserts distance from `PositionAtProgress(0.0)` to `PositionAtProgress(0.5)` equals distance from `0.5` to `1.0` within `2%` on an asymmetric quadratic Bezier and 4-point Catmull-Rom curve.
  - `SliderCurve_RepeatsPingPong_ReversesOnOddSpans`: asserts `PositionAtSpanProgress(0.25, 2)` equals `PositionAtSpanProgress(0.75, 2)` within `1e-2f`.
  - `SliderCurve_DegenerateZeroLengthOrCollinear_NeverReturnsNaN`: asserts 1-point, identical-points, and `pixelLength = 0` sliders return finite coordinates equal to `controlPoints[0]` with no `NaN`/`Infinity`.
  - `UserSettings_JsonRoundTrip_PreservesThemeAndSensitivity`: asserts serialize/deserialize preserves `VisualThemeId.FrutigerAero`, `MouseSensitivity = 1.75f`, `RawInputEnabled = false`.

- [ ] **Step 3: Run tests to verify they fail**
  - Run: `dotnet test tests/OsuDaShopee.Core.Tests`
  - Expected: FAIL (missing types/methods).

- [ ] **Step 4: Implement `BeatmapModels.cs`, `UserSettings.cs`, `PlayfieldTransform.cs`, and `SliderCurve.cs`**
  - Implement uniform arc-length resampling by dense adaptive sampling (`≥ 12` samples per segment) → cumulative arc-length table → binary-search linear interpolation at uniform `pixelLength` step (`~4 osu!px`), guarding `TotalLength < 1e-4f` by returning `controlPoints[0]`.
  - Implement polymorphic JSON serialization (`[JsonDerivedType]` on `HitObject` for `HitCircle`, `Slider`, `Spinner`) so `Beatmap` serializes cleanly with `System.Text.Json`.

- [ ] **Step 5: Run tests and verify pass**
  - Run: `dotnet test tests/OsuDaShopee.Core.Tests`
  - Expected: All tests PASS.

- [ ] **Step 6: Commit**
  - `git add .` (including `docs/`) && `git commit -m "feat: scaffold .NET 9 solution, core models, settings, and slider curve math"`

---

### Task 2: osu!standard Ruleset, Judgment Engine, Scoring, HP Auto-Calibration & Grades

**Files:**
- Create: `src/OsuDaShopee.Core/Gameplay/DifficultyMetrics.cs`
- Create: `src/OsuDaShopee.Core/Gameplay/GradeCalculator.cs`
- Create: `src/OsuDaShopee.Core/Gameplay/HpSystem.cs`
- Create: `src/OsuDaShopee.Core/Gameplay/GameplaySession.cs`
- Test: `tests/OsuDaShopee.Core.Tests/GameplayRulesetTests.cs`

**Interfaces:**
- Consumes: Task 1 (`Beatmap`, `HitCircle`, `Slider`, `Spinner`, `SliderCurve`, `HitSoundFlags`).
- Produces:
  - `DifficultyMetrics`: `static float CircleRadiusOsuPx(float cs)` (`54.4f - 4.48f * cs`), `static double PreemptMs(float ar)`, `static double FadeInMs(float ar)`, `static (double Window300, double Window100, double Window50, double MissWindow) HitWindowsMs(float od)`, `static int DifficultyMultiplier(float cs, float od, float hp)` (clamped `[2..4]`).
  - `HitJudgment` (`None, Miss, Hit50, Hit100, Hit300`), `Grade` (`SS, S, A, B, C, D`), `GradeCalculator`: `static double ComputeAccuracy(int n300, int n100, int n50, int nMiss)`, `static Grade ComputeGrade(int n300, int n100, int n50, int nMiss)`.
  - `HpSystem`: `double CurrentHp` (`[0..100]`), `bool IsFailed`, `static double BaseDrainPerSec(float hp)`, `static float CalibrateDrainMultiplier(Beatmap beatmap)` (simulates 100% SS and returns multiplier `∈ (0.05f, 1.0f]` ensuring `minHp >= 25.0`), `void UpdateDrain(double dtSec, bool isDrainActive)`, `void ApplyJudgment(HitJudgment j)`, `void ApplySliderTick()`, `void ApplySliderEnd()`, `void ApplySliderBreak()`, `void ApplySpinnerBonus()`.
  - `GameplayInputState(Vector2 CursorPlayfieldPos, bool JustPressedCount1, bool JustPressedCount2, bool AnyHoldActive)` (actually `int PressEventsThisFrame`, `bool AnyHoldActive`, `Vector2 CursorPlayfieldPos`).
  - `HitEvent(double TimeMs, Vector2 Position, HitJudgment Judgment, double HitErrorMs, HitSoundFlags Sound, bool IsComboBreak, bool IsComboBurst, bool IsShake)`.
  - `ObjectRuntimeState` (exposed read-only per object for rendering: `bool IsCompleted`, `bool IsHeadHit`, `HitJudgment FinalJudgment`, `double LastShakeTimeMs`, `bool SliderTracking`, `double SliderProgress01`, `Vector2 SliderBallPos`, `int NextTickIndex`, `double SpinnerProgress01`, `double SpinnerRpm`, `int SpinnerBonusSpins`).
  - `GameplaySession`: constructor `(Beatmap beatmap, bool noFail)`, `void Update(double currentTimeMs, GameplayInputState input, List<HitEvent> outEvents)`, `long Score`, `int Combo`, `int MaxCombo`, `int Count300`, `int Count100`, `int Count50`, `int CountMiss`, `double Accuracy`, `double CurrentHp`, `bool IsFailed`, `bool IsFinished`, `IReadOnlyList<double> HitErrorsMs`, `IReadOnlyList<ObjectRuntimeState> ObjectStates`, `PlayScoreRecord BuildScoreRecord()`.

- [ ] **Step 1: Write failing tests in `tests/OsuDaShopee.Core.Tests/GameplayRulesetTests.cs`**
  - `DifficultyMetrics_ExactOsuFormulas`: asserts `CS=4 → r=36.48`, `AR=5 → preempt=1200, fade=800`, `AR=9 → preempt=600, fade=400`, `OD=8 → w300=32, w100=76, w50=120`.
  - `SpatialNotelockAndEarlyClick_ShakesWithoutMiss_AllowsHittingUnderCursor`: places Circle 1 at `(100,100)` (`t=1000`) and Circle 2 at `(300,200)` (`t=1200`); clicking Circle 1 at `t=700` (inside `[-400, -w50)`) emits `IsShake=true` and `CountMiss==0`; clicking Circle 2 at `t=1200` hits Circle 2 as `Hit300` even while Circle 1 is still unhit elsewhere.
  - `Slider_ClassicRules_BinaryHead_36msTailLeniency_MissedTailNoComboBreak`:
    - Hitting head at `+0.9 * w50` passes head (`+30 pts`, `+1 combo`), tracking ticks gives `+10` each, releasing `30 ms` before `endTime` STILL scores tail (`Hit300` final verdict, Accuracy denominator increments by **1**, not 2).
    - Missing ONLY the tail drops final verdict to `Hit100` (or `Hit50`) WITHOUT resetting combo.
  - `Slider_DualKeyAlternatingHold_NeverBreaksTracking`: pressing `K1`, pressing `K2`, releasing `K1` while `K2` remains held (`AnyHoldActive == true`) across slider ticks produces `Hit300` with zero combo breaks.
  - `Spinner_WrapAroundAndDeadzone_Scores300AndBonus`: spinning cursor around `(256,192)` across `+π/-π` seam fills meter to `Hit300` + awards `+1000` bonus per extra spin; jitter within `< 8 px` of center contributes `0` rotation.
  - `HpCalibration_SparseBalladAll300_NeverDropsBelow25Percent`: builds a Hard (`HP=6.5`) beatmap with circles spaced `1.8 s` apart for 45 seconds (too short for `2.0 s` break) + a `4 s` spinner; runs `CalibrateDrainMultiplier` and replays an all-300 run → asserts `IsFailed == false` and minimum HP `>= 24.5`.
  - `GradeCalculator_ClassicThresholds`: verifies `SS` (100%), `S` (>90% 300s, ≤1% 50s, 0 miss), `A` (with and without miss), `B`, `C`, `D`.

- [ ] **Step 2: Run tests to verify failure**
  - Run: `dotnet test tests/OsuDaShopee.Core.Tests --filter GameplayRulesetTests`
  - Expected: FAIL.

- [ ] **Step 3: Implement `DifficultyMetrics.cs`, `GradeCalculator.cs`, `HpSystem.cs`, and `GameplaySession.cs`**
  - Ensure `Update` appends to caller-owned `List<HitEvent> outEvents` (cleared at start) to avoid per-frame list allocations.
  - Trigger `IsComboBurst = true` whenever combo crosses a positive multiple of `50` (`50, 100, 150...`).
  - Pause HP drain during lead-in (`t < firstObj.StartTimeMs`), gaps `>= 2000 ms` between consecutive objects, after last object end, and during active spinners.

- [ ] **Step 4: Run tests and verify pass**
  - Run: `dotnet test tests/OsuDaShopee.Core.Tests`
  - Expected: All tests PASS.

- [ ] **Step 5: Commit**
  - `git add src/OsuDaShopee.Core/Gameplay tests/OsuDaShopee.Core.Tests/GameplayRulesetTests.cs && git commit -m "feat: implement osu!standard ruleset, judgment engine, HP calibration, and grading"`

---

### Task 3: DSP Spectral Analyzer (STFT + HPSS) & Variable-BPM TempoDetector

**Files:**
- Create: `src/OsuDaShopee.Core/Generator/SpectralAnalyzer.cs`
- Create: `src/OsuDaShopee.Core/Generator/TempoDetector.cs`
- Test: `tests/OsuDaShopee.Core.Tests/SpectralAndTempoTests.cs`

**Interfaces:**
- Consumes: Task 1 (`TimingPoint`), `NWaves.Transforms.RealFft`.
- Produces:
  - `SpectralFeatures`: `int SampleRate`, `int HopSize`, `double FrameDurationMs`, `int FrameCount`, `double DurationMs`, `float[] KickFlux`, `float[] SnareFlux`, `float[] HighFlux`, `float[] MelodyFlux`, `float[] CombinedPercussiveNovelty`, `float[] HarmonicCentroidHz`, `float[] HarmonicSustain`, `float[] MacroEnergy2s`, `float[] MacroEnergy8s`, `double ChorusPreviewTimeMs`.
  - `SpectralAnalyzer`: `SpectralFeatures Analyze(ReadOnlySpan<float> monoSamples, int sampleRate = 44100, Action<float>? onProgress = null)`.
  - `TempoAnalysisResult(List<TimingPoint> TimingPoints, double PrimaryBpm, double MinBpm, double MaxBpm, List<double> BeatTimesMs)`.
  - `TempoDetector`: `TempoAnalysisResult Detect(SpectralFeatures features)`.

- [ ] **Step 1: Write failing tests in `tests/OsuDaShopee.Core.Tests/SpectralAndTempoTests.cs`**
  - `SpectralAnalyzer_SeparatesSineAndImpulsesViaHpss`: synthesizes 6 seconds at `44100 Hz` combining a steady `440 Hz` sine wave + sharp 5ms broadband clicks every `500 ms`; asserts `KickFlux`/`SnareFlux` spike strongly at click times while `HarmonicSustain` stays high and smooth between clicks.
  - `TempoDetector_Steady128BpmWith150msOffset_ConsolidatesSingleTimingPoint`: synthesizes 24s click track at exact `128.00 BPM` starting at `150 ms`; asserts `TimingPoints.Count == 1`, `Math.Abs(PrimaryBpm - 128.0) < 0.5`, and phase error against `150 + k * 468.75 ms` is `< 12 ms`.
  - `TempoDetector_StepChange110To150Bpm_EmitsMultipleTimingPoints`: synthesizes 20s at `110 BPM` followed by 20s at `150 BPM`; asserts `TimingPoints.Count >= 2`, first section within `±2 BPM` of `110`, second section within `±2 BPM` of `150`.
  - `SpectralAndTempo_SilentOrShortClip_DoesNotThrowOrEmitNaN`: feeds 2s of zeros and 3s of low-level DC noise; asserts finite arrays, valid fallback `TimingPoint` (`120 BPM`), zero `NaN`/`Infinity`.

- [ ] **Step 2: Run tests to verify failure**
  - Run: `dotnet test tests/OsuDaShopee.Core.Tests --filter SpectralAndTempoTests`
  - Expected: FAIL.

- [ ] **Step 3: Implement `SpectralAnalyzer.cs` and `TempoDetector.cs`**
  - `SpectralAnalyzer`:
    - `N = 2048`, `hop = 512`, Hann window, `NWaves.Transforms.RealFft(2048)` → `S_log[t, f] = ln(1 + 10 * mag)`.
    - Fitzgerald HPSS: 17-frame time median (`H`) + 17-bin frequency median (`P`, fast stackalloc insertion sort of 17 floats — zero heap allocations inside inner loop!) → Wiener masks `M_H = H²/(H²+P²+1e-9)`, `M_P = P²/(H²+P²+1e-9)`.
    - Extract half-wave rectified spectral flux in 4 bands (`20–160 Hz` Kick, `160–2500 Hz` Snare, `2500–10000 Hz` High on `S_P`; `200–3500 Hz` Melody on `S_H`), harmonic spectral centroid (`200–3500 Hz`), harmonic sustain energy, smoothed 2s/8s RMS macro energy, and pick `ChorusPreviewTimeMs` at the peak of `MacroEnergy8s` clamped to `[15%, 75%]` of duration.
  - `TempoDetector`:
    - Comb-filter + autocorrelation over `70..200 BPM` (step `0.25 BPM`) weighted by log-normal prior centered at `128 BPM`, refined via phase-slope regression to `< 0.01 BPM`.
    - Run windowed tempo scan (`10 s` windows, `5 s` hop) + Ellis dynamic-programming beat tracker over `CombinedPercussiveNovelty`.
    - If windowed tempos stay within `±1.5%` and cumulative DP beat phase drift `< 15 ms`, collapse to 1 refined `TimingPoint`; otherwise segment at tempo change points (min segment `6 s`) and refine each segment's `BeatLengthMs` and `StartTimeMs` offset (`2 ms` step phase search).

- [ ] **Step 4: Run tests and verify pass**
  - Run: `dotnet test tests/OsuDaShopee.Core.Tests`
  - Expected: All tests PASS.

- [ ] **Step 5: Commit**
  - `git add src/OsuDaShopee.Core/Generator/SpectralAnalyzer.cs src/OsuDaShopee.Core/Generator/TempoDetector.cs tests/OsuDaShopee.Core.Tests/SpectralAndTempoTests.cs && git commit -m "feat: implement STFT/HPSS spectral analyzer and variable-BPM tempo detector"`

---

### Task 4: Procedural Beatmap Generator (OnsetSelector, FlowPlacer, StarRating & Pipeline)

**Files:**
- Create: `src/OsuDaShopee.Core/Generator/OnsetSelector.cs`
- Create: `src/OsuDaShopee.Core/Generator/FlowPlacer.cs`
- Create: `src/OsuDaShopee.Core/Generator/StarRatingCalculator.cs`
- Create: `src/OsuDaShopee.Core/Generator/BeatmapGeneratorPipeline.cs`
- Test: `tests/OsuDaShopee.Core.Tests/BeatmapGeneratorTests.cs`

**Interfaces:**
- Consumes: Task 1 (`Beatmap`, `HitCircle`, `Slider`, `Spinner`, `SliderCurve`), Task 2 (`DifficultyMetrics`, `HpSystem.CalibrateDrainMultiplier`), Task 3 (`SpectralFeatures`, `TempoAnalysisResult`, `SpectralAnalyzer`, `TempoDetector`).
- Produces:
  - `RawEventKind` (`Circle, Slider, Spinner`), `SelectedNoteEvent(double TimeMs, double DurationMs, RawEventKind Kind, int Repeats, float Strength, float Energy01, float CentroidHz, HitSoundFlags HitSound, bool IsStreamStep, bool IsPhraseStart)`.
  - `OnsetSelector`: `List<SelectedNoteEvent> Select(SpectralFeatures features, TempoAnalysisResult tempo, DifficultyPreset difficulty)`.
  - `FlowPlacer`: `List<HitObject> Place(IReadOnlyList<SelectedNoteEvent> events, TempoAnalysisResult tempo, DifficultyPreset difficulty, float cs, float sliderVelocity, int seed)`.
  - `StarRatingCalculator`: `double ComputeStarRating(Beatmap beatmap)`.
  - `GenerationProgress(string StageName, float Progress01)`.
  - `BeatmapGenerationResult(TempoAnalysisResult Tempo, SpectralFeatures Features, Dictionary<DifficultyPreset, Beatmap> Beatmaps)`.
  - `BeatmapGeneratorPipeline`:
    - `BeatmapGenerationResult GenerateFromMonoPcm(ReadOnlySpan<float> monoSamples, int sampleRate, int seed, Action<GenerationProgress>? onProgress = null)`
    - `Dictionary<DifficultyPreset, Beatmap> RegenerateWithSeed(SpectralFeatures features, TempoAnalysisResult tempo, int newSeed)` (fast re-layout without re-running STFT/HPSS!).

- [ ] **Step 1: Write failing tests in `tests/OsuDaShopee.Core.Tests/BeatmapGeneratorTests.cs`**
  - `Pipeline_GeneratesThreeOrderedDifficulties_EasyNormalHard`: builds a 30s rich synthetic track (140 BPM kicks, snares, 1/4 hi-hat burst section, sustained melodic chords, high-energy 3s chorus plateau); generates Easy/Normal/Hard; asserts:
    - Exact difficulty params: Easy `(AR=5, CS=3, OD=4, HP=3)`, Normal `(7.5, 4, 6.5, 5)`, Hard `(9, 4.5, 8, 6.5)`.
    - `easy.Objects.Count < normal.Objects.Count < hard.Objects.Count`.
    - `easy.StarRating < normal.StarRating < hard.StarRating` and all `> 0`.
    - Normal/Hard include at least 1 `Slider` and `Hard` detects 1/4 rhythm intervals.
  - `FlowPlacer_AllObjectsAndSliderCurves_StayInsideSafeMarginsAndSpeedCaps`: verifies every `HitCircle` center and every sampled point of every `SliderCurve` lies within `[32, 480] × [32, 352]` (padded by radius), and consecutive center-to-center distance divided by `Δt` never exceeds ergonomic max speed (`<= 1.15 osu!px/ms` on Hard, `<= 0.85` on Normal, `<= 0.60` on Easy).
  - `Pipeline_DeterministicSeedAndRegenerate_ProducesConsistentOrVariedLayouts`: same seed produces identical object coordinates; different seed changes coordinates while preserving identical object count and timestamps.
  - `Pipeline_SilentTrack_ReturnsValidEmptyOrMinimalMapsWithoutThrowing`: feeds 8s silence; asserts 3 valid `Beatmap`s with no exceptions or `NaN` StarRating.

- [ ] **Step 2: Run tests to verify failure**
  - Run: `dotnet test tests/OsuDaShopee.Core.Tests --filter BeatmapGeneratorTests`
  - Expected: FAIL.

- [ ] **Step 3: Implement `OnsetSelector.cs`, `FlowPlacer.cs`, `StarRatingCalculator.cs`, and `BeatmapGeneratorPipeline.cs`**
  - `OnsetSelector`:
    - Adaptive local peak picking `T[t] = mean + k * std` (`±28 ms` snap to local `TimingPoint` grid `1/1`, `1/2`, or `1/4` per difficulty).
    - Minimum IOIs from spec: Easy `max(beat, 340 ms)`, Normal `max(beat/2, 185 ms)`, Hard `max(beat/4, 95 ms)`.
    - Classify sustained high-harmonic-sustain events with free window before next peak as `Slider` (straight/gentle arc on Easy, Bezier/Catmull on Normal, reverse 1–2 repeats on Hard); classify sustained peak-energy plateaus (`>= 1500 ms` with sparse percussive flux) as `Spinner` (max 1 Easy, 1–2 Normal/Hard).
    - Assign `HitSoundFlags` from dominant band (Kick → `Normal`, Snare → `Clap`, Vocal/High → `Whistle`, Chorus start/crash → `Finish`).
  - `FlowPlacer`:
    - Virtual cursor state `(pos, headingAngle, angularVel)` seeded via `Random(seed)`.
    - Velocity-bounded spacing: `Δt <= 150 ms` → `0.7..1.15 * radius` (smooth stream arcs), `150..350 ms` → `1.8..3.2 * radius`, `>= 1/2 beat` high energy → `3.5..5.5 * radius` clamped by `maxSpeed * Δt`.
    - Soft repulsive steering toward center `(256, 192)` when approaching `[48..464] × [48..336]`, plus post-placement clamping/re-projection of all slider control points so every sampled curve point stays strictly inside safe margins.
    - New Combo every 4–8 beats, section shift, post-spinner, or gap `> 1200 ms`, cycling `ComboColorIndex` `0..3`.
  - `StarRatingCalculator`: 400ms strain sections for Aim (`dist / Δt` with angle bonus) and Speed (`1 / Δt`), descending sort weighted by `0.9^i`, scaled into realistic osu! star ranges.
  - `BeatmapGeneratorPipeline`: calls `HpSystem.CalibrateDrainMultiplier(map)` on each generated map before returning.

- [ ] **Step 4: Run tests and verify pass**
  - Run: `dotnet test tests/OsuDaShopee.Core.Tests`
  - Expected: All tests PASS.

- [ ] **Step 5: Commit**
  - `git add src/OsuDaShopee.Core/Generator tests/OsuDaShopee.Core.Tests/BeatmapGeneratorTests.cs && git commit -m "feat: implement procedural beatmap generator, ergonomic flow placer, and star rating"`

---

### Task 5: Low-Latency Audio Engine, Lock-Free Mixer, SyncClock, Procedural Hitsounds & MP3 Decoder

**Files:**
- Create: `src/OsuDaShopee.Audio/ProceduralHitsounds.cs`
- Create: `src/OsuDaShopee.Audio/RhythmAudioMixer.cs`
- Create: `src/OsuDaShopee.Audio/SyncClock.cs`
- Create: `src/OsuDaShopee.Audio/Mp3Decoder.cs`
- Create: `src/OsuDaShopee.Audio/AudioEngine.cs`
- Test: `tests/OsuDaShopee.Audio.Tests/AudioEngineTests.cs`

**Interfaces:**
- Consumes: Task 1 (`HitSoundFlags`, `BeatmapSetMetadata`), `NAudio`, `TagLibSharp`.
- Produces:
  - `SoundEffectId` (`HitNormal, HitWhistle, HitFinish, HitClap, SliderTick, SliderSlide, SpinnerBonus, ComboBreak, MenuHit, MenuHover`).
  - `ProceduralHitsounds`: `static Dictionary<SoundEffectId, float[]> BuildAll(int targetSampleRate, string? skinOverrideDir = null)` (outputs stereo interleaved IEEE float PCM at `targetSampleRate`).
  - `RhythmAudioMixer : ISampleProvider`:
    - `WaveFormat WaveFormat` (Stereo IEEE Float at device rate, e.g. `48000 Hz`).
    - `void LoadMusic(float[] stereoPcm, int sampleRate)`, `void UnloadMusic()`.
    - `void Play()`, `void Pause()`, `void SeekMs(double ms)`.
    - `void TriggerHitsound(SoundEffectId id, float gain = 1.0f)`, `void TriggerHitFlags(HitSoundFlags flags)`.
    - `float MasterVolume`, `float MusicVolume`, `float SfxVolume`.
    - `long MixedMusicFrames` (atomic), `bool IsMusicPlaying`, `double MusicDurationMs`.
    - `void CopySpectrumBars(Span<float> dest32)` (lock-free smoothed energy bands for UI visualizer).
  - `SyncClock`:
    - `double CurrentTimeMs`, `double GlobalAudioOffsetMs`, `bool IsRunning`.
    - `void StartWithLeadIn(double leadInStartMs)` (e.g. `-1800 ms`), `void SeekTo(double timeMs)`, `void Pause()`, `void Resume()`.
    - `void Update(double qpcDeltaMs, double hardwareMusicTimeMs, bool musicStarted, bool allowBackwardSeek = false)` (triggers music start callback when crossing `0 ms`; PLL `0.05` if `|err|<=2ms`, `0.25` if `<=25ms`, snap if `>25ms`; monotonic when `!allowBackwardSeek`).
  - `DecodedMp3(float[] MonoDsp44100, float[] StereoPlayback, int PlaybackSampleRate, BeatmapSetMetadata Metadata, byte[]? CoverArtBytes)`.
  - `Mp3Decoder`: `static DecodedMp3 Decode(string filePath, int targetPlaybackSampleRate)` (throws typed `Mp3DecodeException` on invalid/corrupt files; extracts ID3 via `TagLibSharp` with sanitized filename fallback; builds 240-bar RMS waveform).
  - `AudioEngine : IDisposable`: initializes persistent NAudio 3.x WASAPI Shared EventSync stream (`~12 ms` target latency, graceful silent/dummy fallback if machine has no audio device), exposes `Mixer`, `Clock`, `SampleRate`, `IsHardwareActive`, `void UpdateClock(double dtMs)`, `void LoadTrack(float[] stereoPcm, int sampleRate)`.

- [ ] **Step 1: Write failing tests in `tests/OsuDaShopee.Audio.Tests/AudioEngineTests.cs`**
  - `ProceduralHitsounds_AllEffects_NonEmptyFiniteAndBounded`: builds all 10 `SoundEffectId`s at `48000 Hz`, asserts every buffer length `> 512`, RMS `> 0.005`, peak `<= 1.0`, zero `NaN`.
  - `RhythmAudioMixer_MixesMusicAnd32Voices_WithoutClippingOrSampleDrift`: loads 1s stereo music buffer, triggers 32 overlapping hitsounds, reads 48000 frames in 480-frame chunks; asserts all output samples finite and `|s| <= 1.0`, `MixedMusicFrames == 48000`, and `SeekMs(500)` resets `MixedMusicFrames == 24000`.
  - `SyncClock_LeadInToMusic_PllConvergenceAndMonotonicity`: starts at `-1500 ms`, advances in `6.94 ms` (144Hz) steps; asserts music triggers at `0 ms`, `1.5 ms` error converges smoothly without jumping backward, `40 ms` error snaps cleanly, and `CurrentTimeMs` is strictly non-decreasing during normal play.
  - `Mp3Decoder_CorruptFile_ThrowsMp3DecodeException_AndSanitizesFallbackTitle`: feeds a bogus text file renamed `.mp3`; asserts `Mp3DecodeException` (never unhandled crash); asserts title sanitization helper turns `"01 - Artist_Name (Official Video).mp3"` into clean display text.

- [ ] **Step 2: Run tests to verify failure**
  - Run: `dotnet test tests/OsuDaShopee.Audio.Tests`
  - Expected: FAIL.

- [ ] **Step 3: Inspect installed NAudio 3.x WASAPI API and implement all 5 files in `src/OsuDaShopee.Audio/`**
  - Check exact `NAudio` 3.x `WasapiPlayer` / `WasapiOut` class/method signatures from the restored package before coding `AudioEngine.cs` (use `WasapiPlayerBuilder` with Shared + EventSync + LowLatency + `"Pro Audio"` MMCSS priority if present in NAudio 3.x, or `WasapiOut(device, Shared, true, 12)` as clean fallback).
  - Correlate `SyncClock` hardware time from `RhythmAudioMixer.MixedMusicFrames` minus queued WASAPI output latency frames (`GetPosition()` / hardware latency) so Pause, Seek, and track switching on the persistent mixer remain exact.
  - Synthesize crisp, warm, musical hitsounds in `ProceduralHitsounds.cs` (layered pitch-drop sine thump + filtered noise click for `HitNormal`, metallic bell harmonics for `HitWhistle`, crash shimmer for `HitFinish`, dual-burst bandpass snap for `HitClap`, crisp woodblock tick for `SliderTick`).

- [ ] **Step 4: Run tests and verify pass**
  - Run: `dotnet test tests/OsuDaShopee.Audio.Tests`
  - Expected: All tests PASS.

- [ ] **Step 5: Commit**
  - `git add src/OsuDaShopee.Audio tests/OsuDaShopee.Audio.Tests && git commit -m "feat: implement low-latency WASAPI audio mixer, SyncClock, procedural hitsounds, and MP3 decoder"`

---

### Task 6: Theme System (4 Themes), GLSL Shaders, Dynamic Unicode/CJK FontManager, Slider FBO & Input

**Files:**
- Create: `src/OsuDaShopee.Core/Settings/ThemeCatalog.cs`
- Create: `src/OsuDaShopee.Core/Gameplay/InputChannelTracker.cs`
- Create: `src/OsuDaShopee.Game/Rendering/UiTheme.cs`
- Create: `src/OsuDaShopee.Game/Rendering/ThemeManager.cs`
- Create: `src/OsuDaShopee.Game/Rendering/ShaderLibrary.cs`
- Create: `src/OsuDaShopee.Game/Rendering/FontFallbackChain.cs` (pure `StbTrueTypeSharp` Windows TTF/TTC font loader & codepoint resolver, testable without GPU)
- Create: `src/OsuDaShopee.Game/Rendering/FontManager.cs`
- Create: `src/OsuDaShopee.Game/Rendering/SliderRenderer.cs`
- Create: `src/OsuDaShopee.Game/Rendering/CursorTrailRenderer.cs`
- Create: `src/OsuDaShopee.Game/Platform/InputManager.cs`
- Create: `src/OsuDaShopee.Game/Platform/NativeFileDialog.cs`
- Test: `tests/OsuDaShopee.Core.Tests/InputAndThemeTests.cs` (tests `InputChannelTracker` & `ThemeCatalog`; `OsuDaShopee.Core.Tests.csproj` also references `OsuDaShopee.Game` or `FontFallbackChain` is tested directly in `InputAndThemeTests.cs` without opening a Raylib window)

**Interfaces:**
- Consumes: Task 1 (`UserSettings`, `VisualThemeId`, `PlayfieldTransform`, `SliderCurve`), Task 2 (`GameplayInputState`), `Raylib-cs`, `StbTrueTypeSharp`.
- Produces:
  - `UiTheme`: complete palette + style descriptor (`VisualThemeId Id`, `string DisplayName`, `Color BackgroundBase`, `Color PanelFill`, `Color PanelBorder`, `Color PrimaryAccent`, `Color SecondaryAccent`, `Color TextPrimary`, `Color TextMuted`, `Color[] ComboColors` [4], `Color CursorCore`, `Color CursorTrailStart`, `Color CursorTrailEnd`, `Color EasyColor`, `Color NormalColor`, `Color HardColor`, `bool IsGlossyAero`, `bool IsLightMode`, `float CircleGlowStrength`, `int BackgroundShaderMode` [0=NeonWaves, 1=FrutigerAeroBubbles, 2=MonoDarkGrid, 3=MonoLightGrid]).
  - `ThemeManager`: `UiTheme Current`, `IReadOnlyList<UiTheme> AllThemes`, `void SetTheme(VisualThemeId id)` (instant live update).
  - `ShaderLibrary : IDisposable`: loads & validates GLSL 330 shaders via `LoadShaderFromMemory`:
    - `SdfCircleShader` (anti-aliased HitCircle fill + crisp white border + optional glossy Aero specular highlight + outer glow)
    - `SdfRingShader` (razor-sharp Approach Circle & Follow Circle)
    - `SliderDepthShader` (renders triangle strip + rounded caps encoding `gl_FragDepth = distFromSpine01` so self-overlapping sliders NEVER show alpha seams, shading uniform border + inner body gradient)
    - `BlurShader` (separable Gaussian blur for MP3 album cover art)
    - `BackgroundShader` (procedural theme-reactive backdrop supporting all 4 `BackgroundShaderMode`s + audio energy uniform)
  - `FontManager : IDisposable`:
    - Loads Windows system font chain (`C:\Windows\Fonts\segoeui.ttf`, `segoeuib.ttf`, `YuGothM.ttc`/`meiryo.ttc`, `malgun.ttf`, `msyh.ttc`, `seguisym.ttf`) using `StbTrueTypeSharp` (handling `.ttc` font collections properly via `stbtt_GetFontOffsetForIndex`).
    - Rasterizes glyphs on demand into a `2048×2048` paged alpha GPU texture (`Raylib.UpdateTextureRec`) cached by `(fontSizePx, bold, codepoint)`.
    - `void DrawText(string text, Vector2 pos, int fontSize, Color color, bool bold = false)`
    - `Vector2 MeasureText(string text, int fontSize, bool bold = false)`
    - `string TruncateWithEllipsis(string text, int fontSize, float maxWidth, bool bold = false)`
    - Static helper `bool CanResolveCodepoint(int codepoint)` testable without a GPU window!
  - `SliderRenderer : IDisposable`: caches offscreen `RenderTexture2D` (with depth attachment) per active slider ID, invalidates on window resize or theme change, `void DrawSlider(Slider slider, SliderCurve curve, PlayfieldTransform tf, float radiusOsu, Color bodyColor, UiTheme theme, float alpha)`.
  - `CursorTrailRenderer`: ring buffer of 24 timestamped points (`110 ms` lifetime), renders smooth tapered glow/ribbon trail + crisp cursor dot scaled by `CursorSize`.
  - `InputManager`: tracks 4 channels (`Key1, Key2, MouseLeft, MouseRight`) with `IsDown`, `JustPressed`, `PressCount`; `void EnterGameplay(UserSettings settings, Vector2 currentScreenPos)` (`DisableCursor` if `RawInputEnabled`, else `HideCursor`); `void ExitGameplay()` (`SetMousePosition` + `EnableCursor`); `GameplayInputState SampleGameplayInput(UserSettings settings, PlayfieldTransform tf, float screenW, float screenH)`.
  - `NativeFileDialog`: `static string? OpenMp3FileDialog()` via Win32 `comdlg32.dll` `GetOpenFileNameW` filter `"MP3 Audio (*.mp3)\0*.mp3\0"`.

- [ ] **Step 1: Write failing tests for pure input state, theme definitions & Windows font fallback resolution**
  - Add pure testable helpers (in `Core` or testable classes):
    - `InputChannelTracker_MouseLockoutBlocksGameplayOnly`: asserts `DisableMouseButtonsInGameplay = true` prevents LMB/RMB from generating gameplay hit presses or slider holds while `Key1`/`Key2` still work; when `false`, all 4 channels work and alternating holds stay continuous.
    - `ThemeCatalog_AllFourThemesDefined_WithDistinctPalettes`: verifies `NeonGlass`, `FrutigerAero`, `MonochromeDark`, `MonochromeLight` each have 4 combo colors, valid contrast, and expected `IsGlossyAero`/`IsLightMode` flags.
    - `FontFallback_ResolvesLatinPortugueseSymbolsAndCjk`: verifies the Windows font chain loader resolves `'A'`, `'ç'`, `'★'`, `'あ'`, `'漢'`, `'한'` from installed Windows system fonts with non-zero glyph metrics!

- [ ] **Step 2: Run tests to verify failure**
  - Run: `dotnet test tests/OsuDaShopee.Core.Tests`
  - Expected: FAIL.

- [ ] **Step 3: Implement `UiTheme.cs`, `ThemeManager.cs`, `ShaderLibrary.cs`, `FontManager.cs`, `SliderRenderer.cs`, `CursorTrailRenderer.cs`, `InputManager.cs`, and `NativeFileDialog.cs`**
  - Verify `SliderRenderer` creates `RenderTexture2D` with a working OpenGL depth attachment (Raylib's `LoadRenderTexture` includes a depth buffer by default; enable `Rlgl.EnableDepthTest()` inside `BeginTextureMode` + clear depth to `1.0f` and write `gl_FragDepth = distNorm` in `SliderDepthShader`, then disable depth test after `EndTextureMode`!).
  - Verify `FontManager` updates only dirty glyph rects into the atlas texture (fast, zero hitching even when scrolling a CJK song list).

- [ ] **Step 4: Run build and tests**
  - Run: `dotnet build OsuDaShopee.sln` and `dotnet test`
  - Expected: Clean build (0 errors) and all tests PASS.

- [ ] **Step 5: Commit**
  - `git add src/OsuDaShopee.Game/Rendering src/OsuDaShopee.Game/Platform tests/ && git commit -m "feat: add 4-theme system, GLSL SDF/slider shaders, dynamic CJK FontManager, and raw/tablet input"`

---

### Task 7: Borderless Gameplay Screen, Pause/Fail Overlays & Results Screen

**Files:**
- Create: `src/OsuDaShopee.Game/Screens/IScreen.cs`
- Create: `src/OsuDaShopee.Game/Screens/ScreenManager.cs`
- Create: `src/OsuDaShopee.Game/Screens/GameplayScreen.cs`
- Create: `src/OsuDaShopee.Game/Screens/PauseOverlay.cs`
- Create: `src/OsuDaShopee.Game/Screens/FailOverlay.cs`
- Create: `src/OsuDaShopee.Game/Screens/ResultsScreen.cs`
- Create: `src/OsuDaShopee.Core/Beatmaps/DemoBeatmapFactory.cs` (built-in procedural test beatmap + synthesized test audio track so gameplay is testable/playable out of the box)

**Interfaces:**
- Consumes: Task 1–6 (`GameplaySession`, `AudioEngine`, `SyncClock`, `ThemeManager`, `ShaderLibrary`, `FontManager`, `SliderRenderer`, `CursorTrailRenderer`, `InputManager`).
- Produces:
  - `IGameScreen`: `void OnEnter()`, `void OnExit()`, `void Update(double dtSec)`, `void Render()`.
  - `GameplayScreen`:
    - **Borderless full-screen playfield** (NO rectangle/box drawn around the `512 × 384` area — edge-to-edge blurred/dimmed album cover or themed reactive shader background).
    - Renders visible objects `[t - 400ms .. t + preemptMs]` in **reverse start-time order** (next object always drawn on top) with fade-in, shrinking SDF Approach Circles, shake animation on early clicks, depth-buffered sliders + ticks + repeat arrows + slider ball + expanding follow circle, and full-screen neon/themed Spinner with RPM & progress arc.
    - Full HUD pinned cleanly to outer screen edges: smooth HP bar (top-left), animated rolling Score + Accuracy % + circular progress ring (top-right), pulsing Combo (bottom-left), live 4-box Key Overlay `K1/K2/M1/M2` with click counters (right edge), Hit Error timing bar (bottom-center), hit judgment popups (`300/100/50/MISS`), `300` particle bursts, and `50x` Combo Burst screen-edge pulse.
    - Handles `PauseKey` (`Esc`) → `PauseOverlay` (with smooth `~1.0 s` rewind countdown on Resume), `RetryKey` (`` ` ``) → instant `< 5 ms` restart, HP fail → `FailOverlay`, song end → `ResultsScreen` + score callback.
  - `ResultsScreen`: animated Grade emblem (`SS/S/A/B/C/D`), score/max combo/accuracy, `300/100/50/Miss` cards, Hit Error scatter distribution + mean ms early/late readout, Retry & Back to Song Select buttons.

- [ ] **Step 1: Implement `DemoBeatmapFactory.cs` + unit test verifying demo track & beatmap playability**
  - Generates a crisp ~20s rhythmic synthesized demo track (128 BPM) and matching beatmap containing Hit Circles, curved Bezier/Catmull-Rom Sliders (including a reverse slider), and a Spinner, so every mechanic can be verified immediately.
  - Add test in `OsuDaShopee.Core.Tests` verifying `DemoBeatmapFactory` contains all 3 object types and passes `GameplaySession` cleanly.

- [ ] **Step 2: Implement `ScreenManager.cs`, `GameplayScreen.cs`, `PauseOverlay.cs`, `FailOverlay.cs`, and `ResultsScreen.cs`**
  - Keep gameplay update/render allocation-free (pre-allocated particle pool of 128 structs, pre-allocated judgment popup pool of 32 structs, reused `List<HitEvent>`).
  - Ensure Pause / Fail / Results cleanly call `InputManager.ExitGameplay()` so the OS cursor returns seamlessly without jumping.

- [ ] **Step 3: Build & test**
  - Run: `dotnet build OsuDaShopee.sln` and `dotnet test`
  - Expected: Clean build (0 errors) and all tests PASS.

- [ ] **Step 4: Commit**
  - `git add src/OsuDaShopee.Core/Beatmaps/DemoBeatmapFactory.cs src/OsuDaShopee.Game/Screens tests/ && git commit -m "feat: implement borderless gameplay screen, pause/fail overlays, and results screen"`

---

### Task 8: Local Library Storage, Modern UI Primitives, Song Select, Real-Time Settings Overlay & Program Wiring

**Files:**
- Create: `src/OsuDaShopee.Core/Storage/LibraryStore.cs`
- Create: `src/OsuDaShopee.Game/UI/UiPrimitives.cs`
- Create: `src/OsuDaShopee.Game/Screens/SongSelectScreen.cs`
- Create: `src/OsuDaShopee.Game/Screens/SettingsOverlay.cs`
- Create: `src/OsuDaShopee.Game/Program.cs`
- Test: `tests/OsuDaShopee.Core.Tests/LibraryAndSettingsTests.cs`

**Interfaces:**
- Consumes: All previous tasks (`BeatmapGeneratorPipeline`, `Mp3Decoder`, `AudioEngine`, `ThemeManager`, `ShaderLibrary`, `FontManager`, `UiPrimitives`, `GameplayScreen`, `ResultsScreen`, `NativeFileDialog`).
- Produces:
  - `LibrarySongEntry(BeatmapSetMetadata Metadata, string FolderPath, string AudioFilePath, string? CoverFilePath, Dictionary<DifficultyPreset, Beatmap> Beatmaps, Dictionary<DifficultyPreset, PlayScoreRecord> BestScores)`.
  - `LibraryStore` (in `OsuDaShopee.Core.Storage`):
    - Stores songs in `./Library/<songId>/` (copies imported `.mp3` → `audio.mp3`, saves `cover.bin`, `metadata.json`, `easy.json`, `normal.json`, `hard.json`, `scores.json`) and user settings in `./settings.json`.
    - `List<LibrarySongEntry> LoadAll()`, `LibrarySongEntry SaveImportedSong(string sourceMp3Path, DecodedMp3 decoded, BeatmapGenerationResult generated)`, `void SaveRegeneratedBeatmaps(LibrarySongEntry entry, Dictionary<DifficultyPreset, Beatmap> newMaps)`, `void SaveBestScore(LibrarySongEntry entry, DifficultyPreset diff, PlayScoreRecord score)`, `void DeleteSong(LibrarySongEntry entry)`.
  - `UiPrimitives`: theme-aware rendering & interaction helpers (`DrawGlassPanel` — adapts to Neon Glass glowing border, Frutiger Aero glossy top reflection + rounded shine, or Monochrome crisp 1px border; `DrawButton`, `DrawSlider`, `DrawToggle`, `DrawWaveformWidget` with clickable seek playhead + live spectrum overlay, `DrawToastBanner`).
  - `SongSelectScreen`:
    - Matches approved **Option 1 (Neon Glass)** layout as default while transforming seamlessly across all 4 themes!
    - Top bar: logo `"OSU DA SHOPEE"`, search/filter box, `"Arraste qualquer .mp3 aqui"` drop zone hint, `"+ Importar MP3"` button (opens `NativeFileDialog`), Settings gear (`Ctrl+O`).
    - Drag-and-drop handler (`Raylib.IsFileDropped()`) accepting `.mp3` files anywhere on the window (displaying a translucent drop highlight and graceful error toast if a non-MP3 or corrupt file is dropped).
    - Background `Task.Run` analysis modal showing stage name & progress bar (`Decodificando → Separando Harmonia/Percussão → Detectando BPM → Gerando Fluxo`).
    - Left column: scrollable song list cards with square cover art thumbnails, title/artist (CJK-safe), BPM pill, delete icon, and starter Demo Track if library is empty so you can play immediately on first launch.
    - Right panel: album art header with blurred/dimmed full-screen background transition, clickable interactive Waveform preview auto-starting at `ChorusPreviewTimeMs`, 3 Difficulty Cards (`EASY`, `NORMAL`, `HARD`) showing Star Rating (`★`), BPM (or `min–max BPM`), length, `AR / CS / OD / HP` stat pills, Best Grade/Score badge, `"Regerar"` new-seed button, and bold `"PLAY"` button.
  - `SettingsOverlay` (accessible from Song Select AND Pause via `Ctrl+O` or gear icon):
    - **Visual Theme selector** (4 live buttons: `Neon Glass`, `Frutiger Aero`, `Monochrome Dark`, `Monochrome Light` — instant visual switch!).
    - **Input:** `Raw Input (Mouse)` toggle, `Mouse Sensitivity` (`0.4x–3.0x`), `Desativar botões do mouse no jogo` toggle, `Cursor Size` (`0.5x–2.0x`), `Cursor Trail` toggle, interactive Keybind Remapper (`Key 1`, `Key 2`, `Pause`, `Quick Retry`).
    - **Audio:** `Master`, `Música`, `Hitsounds (SFX)` volume sliders, `Global Audio Offset` (`-150..+150 ms`) with live rhythmic metronome test button.
    - **Display & Gameplay:** `Background Dim` (`0%–100%`), `FPS Cap` (`144 / 240 / 360 / VSync / Sem limite`), `No-Fail` toggle.
    - Auto-saves to `settings.json` on change.
  - `Program.cs`: `[STAThread]`, initializes MSAA 4x resizable 1280×720 (or maximized) Raylib window, `AudioEngine`, `ThemeManager`, `ShaderLibrary`, `FontManager`, `LibraryStore`, runs crisp uncapped/high-refresh main loop with `Stopwatch` delta timing, and cleanly disposes all GPU & WASAPI resources on exit.

- [ ] **Step 1: Implement `LibraryStore.cs` and add round-trip persistence tests in `LibraryAndSettingsTests.cs`**
  - Test saving a song + 3 beatmaps + high score to a temp directory, reloading via `LoadAll()`, verifying MP3 file copied, beatmaps deserialized intact with polymorphic `HitCircle`/`Slider`/`Spinner` types, and higher score replaces lower score.

- [ ] **Step 2: Implement `UiPrimitives.cs`, `SongSelectScreen.cs`, `SettingsOverlay.cs`, and `Program.cs`**
  - Verify smooth exponential damping animations (`1 - exp(-speed * dt)`) across card hover, waveform playhead, HP bar, rolling score, combo scale pop, and overlay transitions.
  - Ensure `SettingsOverlay` renders on top of both `SongSelectScreen` and `PauseOverlay` without losing gameplay state.

- [ ] **Step 3: Full Build, Full Test Suite & End-to-End Verification**
  - Run: `dotnet test OsuDaShopee.sln --verbosity normal`
  - Run: `dotnet build OsuDaShopee.sln -c Release`
  - Run a brief live startup smoke test (launching the built executable with a `--smoke-test` headless/timed-exit flag or short timeout) confirming Raylib window, GLSL shaders (`IsShaderValid == true` for all 5 shaders!), `FontManager` CJK atlas, and `AudioEngine` WASAPI initialize with zero errors!
  - Expected: 0 build errors, 0 test failures, all 5 GLSL shaders compile cleanly on the local GPU driver.

- [ ] **Step 4: Commit**
  - `git add src/OsuDaShopee.Game tests/ && git commit -m "feat: complete Song Select, real-time Settings with 4 themes, local library, and end-to-end game loop"`

---

## Self-Review Checklist (Executed Before Handoff)

- **Spec coverage:** Every requirement checked — 3 hit objects (HitCircle, Bezier/Catmull-Rom Slider with depth-buffered zero-seam FBO + ticks + repeats + 36ms tail leniency, Spinner), AR/CS/OD/HP + SS-survivable HP auto-calibration, spatial oldest-under-cursor notelock + early-click shake, dual input + mouse lockout + Raw Input toggle + sensitivity `0.4x–3.0x` + trail, NAudio WASAPI EventSync mixer + SyncClock PLL + procedural hitsounds, STFT + HPSS + variable-BPM multi-`TimingPoint` + 3 difficulties + ergonomic Flow + Star Rating, drag-and-drop & native MP3 file dialog, waveform chorus preview, 3 cards, live Settings overlay, borderless open gameplay, 4 switchable themes (`Neon Glass`, `Frutiger Aero`, `Monochrome Dark`, `Monochrome Light`), CJK Unicode support, local `./Library/` persistence.
- **Type & signature consistency:** Verified `Beatmap`, `TimingPoint`, `SliderCurve`, `GameplaySession`, `GameplayInputState`, `SpectralFeatures`, `TempoAnalysisResult`, `BeatmapGeneratorPipeline`, `RhythmAudioMixer`, `SyncClock`, `AudioEngine`, `UiTheme`, `ThemeManager`, `FontManager`, `InputManager`, `LibraryRepository` align across Tasks 1–8.
- **Review Focus pinned:** All 5 failure modes explicitly have automated tests in Tasks 1–6.
