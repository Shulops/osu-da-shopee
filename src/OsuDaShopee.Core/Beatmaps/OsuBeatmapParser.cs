using System.Globalization;
using System.Numerics;
using OsuDaShopee.Core.Gameplay;
using OsuDaShopee.Core.Generator;

namespace OsuDaShopee.Core.Beatmaps;

public sealed record ParsedOsuBeatmap(
    Beatmap Beatmap,
    string AudioFilename,
    string? BackgroundFilename,
    string Title,
    string Artist,
    string Creator,
    string Version,
    double PreviewTimeMs,
    int Mode);

/// <summary>
/// Pure C# parser for official osu! .osu beatmap files (v5-v14, osu!standard Mode == 0).
/// Supports [General], [Metadata], [Difficulty], [Events], red/green [TimingPoints],
/// and [HitObjects] (HitCircles, Linear/Bezier/PerfectCircle/Catmull Sliders, Spinners).
/// </summary>
public static class OsuBeatmapParser
{
    private readonly record struct RawTimingPoint(double TimeMs, double BeatLength, bool Uninherited);

    public static ParsedOsuBeatmap Parse(string osuFileContent, string? beatmapIdOverride = null)
    {
        if (string.IsNullOrWhiteSpace(osuFileContent))
            throw new FormatException("Empty .osu beatmap content.");

        string section = string.Empty;
        string audioFilename = string.Empty;
        string? backgroundFilename = null;
        double previewTimeMs = -1.0;
        int mode = 0;

        string title = string.Empty;
        string titleUnicode = string.Empty;
        string artist = string.Empty;
        string artistUnicode = string.Empty;
        string creator = string.Empty;
        string version = "Normal";

        float hp = 5.0f;
        float cs = 4.0f;
        float od = 6.0f;
        float? ar = null;
        double sliderMultiplier = 1.4;
        double sliderTickRate = 1.0;

        var rawTimingPoints = new List<RawTimingPoint>();
        var rawHitObjectLines = new List<string>();

        using var reader = new StringReader(osuFileContent);
        string? rawLine;
        while ((rawLine = reader.ReadLine()) is not null)
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith("//", StringComparison.Ordinal))
                continue;

            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                section = line[1..^1].Trim();
                continue;
            }

            switch (section)
            {
                case "General":
                    if (TrySplitKeyValue(line, out string gk, out string gv))
                    {
                        if (gk.Equals("AudioFilename", StringComparison.OrdinalIgnoreCase)) audioFilename = gv;
                        else if (gk.Equals("PreviewTime", StringComparison.OrdinalIgnoreCase) && TryParseDouble(gv, out double pt)) previewTimeMs = pt;
                        else if (gk.Equals("Mode", StringComparison.OrdinalIgnoreCase) && int.TryParse(gv, NumberStyles.Integer, CultureInfo.InvariantCulture, out int m)) mode = m;
                    }
                    break;

                case "Metadata":
                    if (TrySplitKeyValue(line, out string mk, out string mv))
                    {
                        if (mk.Equals("Title", StringComparison.OrdinalIgnoreCase)) title = mv;
                        else if (mk.Equals("TitleUnicode", StringComparison.OrdinalIgnoreCase)) titleUnicode = mv;
                        else if (mk.Equals("Artist", StringComparison.OrdinalIgnoreCase)) artist = mv;
                        else if (mk.Equals("ArtistUnicode", StringComparison.OrdinalIgnoreCase)) artistUnicode = mv;
                        else if (mk.Equals("Creator", StringComparison.OrdinalIgnoreCase)) creator = mv;
                        else if (mk.Equals("Version", StringComparison.OrdinalIgnoreCase)) version = mv;
                    }
                    break;

                case "Difficulty":
                    if (TrySplitKeyValue(line, out string dk, out string dv) && TryParseDouble(dv, out double dvNum))
                    {
                        if (dk.Equals("HPDrainRate", StringComparison.OrdinalIgnoreCase)) hp = (float)System.Math.Clamp(dvNum, 0.0, 10.0);
                        else if (dk.Equals("CircleSize", StringComparison.OrdinalIgnoreCase)) cs = (float)System.Math.Clamp(dvNum, 0.0, 10.0);
                        else if (dk.Equals("OverallDifficulty", StringComparison.OrdinalIgnoreCase)) od = (float)System.Math.Clamp(dvNum, 0.0, 10.0);
                        else if (dk.Equals("ApproachRate", StringComparison.OrdinalIgnoreCase)) ar = (float)System.Math.Clamp(dvNum, 0.0, 10.0);
                        else if (dk.Equals("SliderMultiplier", StringComparison.OrdinalIgnoreCase) && dvNum > 0.05) sliderMultiplier = System.Math.Clamp(dvNum, 0.1, 10.0);
                        else if (dk.Equals("SliderTickRate", StringComparison.OrdinalIgnoreCase) && dvNum > 0.1) sliderTickRate = System.Math.Clamp(dvNum, 0.25, 8.0);
                    }
                    break;

                case "Events":
                    if (backgroundFilename is null)
                    {
                        // Background event: 0,0,"filename.jpg",0,0
                        string[] evParts = line.Split(',');
                        if (evParts.Length >= 3 && (evParts[0].Trim() == "0" || evParts[0].Trim().Equals("Background", StringComparison.OrdinalIgnoreCase)))
                        {
                            string candidate = evParts[2].Trim().Trim('"');
                            if (!string.IsNullOrWhiteSpace(candidate))
                                backgroundFilename = candidate;
                        }
                    }
                    break;

                case "TimingPoints":
                    ParseTimingPointLine(line, rawTimingPoints);
                    break;

                case "HitObjects":
                    rawHitObjectLines.Add(line);
                    break;
            }
        }

        // Sort raw timing points preserving relative order at identical timestamps
        var uninheritedPoints = new List<TimingPoint>();
        var sortedTiming = rawTimingPoints
            .Select((tp, idx) => (tp, idx))
            .OrderBy(x => x.tp.TimeMs)
            .ThenBy(x => x.tp.Uninherited ? 0 : 1)
            .ThenBy(x => x.idx)
            .Select(x => x.tp)
            .ToList();

        foreach (RawTimingPoint tp in sortedTiming)
        {
            if (tp.Uninherited && tp.BeatLength > 10.0 && double.IsFinite(tp.BeatLength))
                uninheritedPoints.Add(new TimingPoint(tp.TimeMs, tp.BeatLength));
        }

        if (uninheritedPoints.Count == 0)
            uninheritedPoints.Add(new TimingPoint(0.0, 500.0));

        var hitObjects = new List<HitObject>(rawHitObjectLines.Count);
        int comboNumber = 0;
        int comboColor = 0;
        bool forceNewComboAfterSpinner = true;

        foreach (string objLine in rawHitObjectLines)
        {
            HitObject? parsedObj = ParseHitObjectLine(
                objLine,
                sortedTiming,
                uninheritedPoints,
                sliderMultiplier,
                sliderTickRate,
                ref comboNumber,
                ref comboColor,
                ref forceNewComboAfterSpinner);

            if (parsedObj is not null)
                hitObjects.Add(parsedObj);
        }

        hitObjects.Sort(static (a, b) => a.StartTimeMs.CompareTo(b.StartTimeMs));

        string displayTitle = !string.IsNullOrWhiteSpace(titleUnicode) ? titleUnicode : title;
        string displayArtist = !string.IsNullOrWhiteSpace(artistUnicode) ? artistUnicode : artist;
        string cleanVersion = string.IsNullOrWhiteSpace(version) ? "Normal" : version;

        var beatmap = new Beatmap
        {
            Id = string.IsNullOrWhiteSpace(beatmapIdOverride)
                ? $"osu-{SanitizeId(cleanVersion)}-{Guid.NewGuid().ToString("N")[..6]}"
                : beatmapIdOverride,
            DifficultyName = cleanVersion,
            IsImportedOsu = true,
            Creator = creator,
            Ar = ar ?? od,
            Cs = cs,
            Od = od,
            Hp = hp,
            SliderVelocity = (float)sliderMultiplier,
            TimingPoints = uninheritedPoints,
            Objects = hitObjects
        };

        var srCalc = new StarRatingCalculator();
        beatmap.StarRating = srCalc.ComputeStarRating(beatmap);
        beatmap.Difficulty = InferDifficultyPreset(cleanVersion, beatmap.StarRating);
        beatmap.HpDrainMultiplier = HpSystem.CalibrateDrainMultiplier(beatmap);

        return new ParsedOsuBeatmap(
            beatmap,
            audioFilename,
            backgroundFilename,
            string.IsNullOrWhiteSpace(displayTitle) ? "Untitled" : displayTitle,
            string.IsNullOrWhiteSpace(displayArtist) ? "Unknown Artist" : displayArtist,
            creator,
            cleanVersion,
            previewTimeMs,
            mode);
    }

    private static void ParseTimingPointLine(string line, List<RawTimingPoint> target)
    {
        string[] parts = line.Split(',');
        if (parts.Length < 2)
            return;

        if (!TryParseDouble(parts[0], out double timeMs) || !TryParseDouble(parts[1], out double beatLength))
            return;

        bool uninherited = beatLength > 0.0;
        if (parts.Length >= 7 && int.TryParse(parts[6].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int uninhFlag))
            uninherited = uninhFlag != 0 && beatLength > 0.0;

        target.Add(new RawTimingPoint(timeMs, beatLength, uninherited));
    }

    private static HitObject? ParseHitObjectLine(
        string line,
        List<RawTimingPoint> allTiming,
        List<TimingPoint> redTiming,
        double baseSliderMult,
        double sliderTickRate,
        ref int comboNumber,
        ref int comboColor,
        ref bool forceNewComboAfterSpinner)
    {
        string[] parts = line.Split(',');
        if (parts.Length < 5)
            return null;

        if (!TryParseDouble(parts[0], out double x)
            || !TryParseDouble(parts[1], out double y)
            || !TryParseDouble(parts[2], out double startTimeMs)
            || !int.TryParse(parts[3].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int typeMask)
            || !int.TryParse(parts[4].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int hitSoundMask))
        {
            return null;
        }

        Vector2 pos = new((float)x, (float)y);
        bool isSpinner = (typeMask & 8) != 0;
        bool isSlider = (typeMask & 2) != 0;
        bool isCircle = (typeMask & 1) != 0;
        bool newComboFlag = (typeMask & 4) != 0 || forceNewComboAfterSpinner;
        int colorSkip = (typeMask >> 4) & 7;

        HitSoundFlags hs = MapHitSoundMask(hitSoundMask);

        if (isSpinner)
        {
            double endTimeMs = startTimeMs + 1000.0;
            if (parts.Length >= 6 && TryParseDouble(parts[5], out double parsedEnd) && parsedEnd > startTimeMs)
                endTimeMs = parsedEnd;

            forceNewComboAfterSpinner = true;
            return new Spinner
            {
                StartTimeMs = startTimeMs,
                EndTimeMs = endTimeMs,
                Position = new Vector2(256f, 192f),
                NewCombo = true,
                ComboNumber = 1,
                ComboColorIndex = comboColor,
                HitSound = hs
            };
        }

        if (newComboFlag || comboNumber == 0)
        {
            if (comboNumber > 0)
                comboColor = (comboColor + 1 + colorSkip) % 4;
            comboNumber = 1;
            forceNewComboAfterSpinner = false;
        }
        else
        {
            comboNumber++;
        }

        if (isSlider && parts.Length >= 8)
        {
            string curveSpec = parts[5].Trim();
            if (!int.TryParse(parts[6].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int repeats) || repeats < 1)
                repeats = 1;
            if (!TryParseDouble(parts[7], out double pixelLength) || pixelLength <= 0.0)
                pixelLength = 100.0;

            (SliderCurveType curveType, List<Vector2> controlPoints) = ParseCurveSpec(pos, curveSpec);

            double beatLengthMs = GetRedBeatLengthAt(redTiming, startTimeMs);
            double svMult = GetInheritedSvMultiplierAt(allTiming, startTimeMs);
            double pixelsPerBeat = System.Math.Max(1.0, baseSliderMult * 100.0 * svMult);
            double singleSpanMs = System.Math.Max(30.0, (pixelLength / pixelsPerBeat) * beatLengthMs);
            double endTimeMs = startTimeMs + singleSpanMs * repeats;

            var tickTimes = BuildSliderTicks(startTimeMs, singleSpanMs, repeats, beatLengthMs, sliderTickRate);
            var edgeSounds = ParseEdgeHitSounds(parts.Length >= 9 ? parts[8] : null, repeats, hs);

            return new Slider
            {
                StartTimeMs = startTimeMs,
                EndTimeMs = endTimeMs,
                Position = pos,
                NewCombo = newComboFlag,
                ComboNumber = comboNumber,
                ComboColorIndex = comboColor,
                HitSound = hs,
                CurveType = curveType,
                ControlPoints = controlPoints,
                Repeats = repeats,
                PixelLength = pixelLength,
                TickTimesMs = tickTimes,
                EdgeHitSounds = edgeSounds
            };
        }

        if (isCircle || !isSlider)
        {
            return new HitCircle
            {
                StartTimeMs = startTimeMs,
                Position = pos,
                NewCombo = newComboFlag,
                ComboNumber = comboNumber,
                ComboColorIndex = comboColor,
                HitSound = hs
            };
        }

        return null;
    }

    private static (SliderCurveType CurveType, List<Vector2> Points) ParseCurveSpec(Vector2 head, string spec)
    {
        var points = new List<Vector2> { head };
        string[] tokens = spec.Split('|', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0)
            return (SliderCurveType.Linear, points);

        SliderCurveType curveType = tokens[0].Trim().ToUpperInvariant() switch
        {
            "L" => SliderCurveType.Linear,
            "B" => SliderCurveType.Bezier,
            "P" => SliderCurveType.PerfectCircle,
            "C" => SliderCurveType.CatmullRom,
            _ => SliderCurveType.Bezier
        };

        for (int i = 1; i < tokens.Length; i++)
        {
            string[] xy = tokens[i].Split(':');
            if (xy.Length == 2 && TryParseDouble(xy[0], out double px) && TryParseDouble(xy[1], out double py))
                points.Add(new Vector2((float)px, (float)py));
        }

        if (curveType == SliderCurveType.PerfectCircle && points.Count != 3)
            curveType = SliderCurveType.Bezier;

        return (curveType, points);
    }

    private static List<double> BuildSliderTicks(
        double startTimeMs,
        double singleSpanMs,
        int repeats,
        double beatLengthMs,
        double tickRate)
    {
        var ticks = new List<double>();
        double tickIntervalMs = beatLengthMs / System.Math.Max(0.25, tickRate);
        if (!double.IsFinite(tickIntervalMs) || tickIntervalMs < 20.0)
            return ticks;

        // osu! places ticks on each span, excluding ticks within 10ms of span endpoints
        for (int span = 0; span < repeats; span++)
        {
            double spanStart = startTimeMs + span * singleSpanMs;
            bool reverse = (span & 1) == 1;

            var spanOffsets = new List<double>();
            for (double d = tickIntervalMs; d < singleSpanMs - 10.0; d += tickIntervalMs)
                spanOffsets.Add(d);

            if (reverse)
            {
                for (int i = spanOffsets.Count - 1; i >= 0; i--)
                    ticks.Add(spanStart + (singleSpanMs - spanOffsets[i]));
            }
            else
            {
                for (int i = 0; i < spanOffsets.Count; i++)
                    ticks.Add(spanStart + spanOffsets[i]);
            }
        }

        return ticks;
    }

    private static List<HitSoundFlags> ParseEdgeHitSounds(string? rawEdgeSounds, int repeats, HitSoundFlags fallback)
    {
        int expected = repeats + 1;
        var list = new List<HitSoundFlags>(expected);
        if (!string.IsNullOrWhiteSpace(rawEdgeSounds))
        {
            string[] tokens = rawEdgeSounds.Split('|');
            for (int i = 0; i < expected; i++)
            {
                if (i < tokens.Length && int.TryParse(tokens[i].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int mask))
                    list.Add(MapHitSoundMask(mask));
                else
                    list.Add(fallback);
            }
            return list;
        }

        for (int i = 0; i < expected; i++)
            list.Add(fallback);
        return list;
    }

    private static HitSoundFlags MapHitSoundMask(int mask)
    {
        HitSoundFlags flags = HitSoundFlags.Normal;
        if ((mask & 2) != 0) flags |= HitSoundFlags.Whistle;
        if ((mask & 4) != 0) flags |= HitSoundFlags.Finish;
        if ((mask & 8) != 0) flags |= HitSoundFlags.Clap;
        return flags;
    }

    private static double GetRedBeatLengthAt(List<TimingPoint> redTiming, double timeMs)
    {
        double beatLen = redTiming[0].BeatLengthMs;
        for (int i = 0; i < redTiming.Count; i++)
        {
            if (redTiming[i].StartTimeMs <= timeMs + 1.0)
                beatLen = redTiming[i].BeatLengthMs;
            else
                break;
        }
        return beatLen;
    }

    private static double GetInheritedSvMultiplierAt(List<RawTimingPoint> allTiming, double timeMs)
    {
        double mult = 1.0;
        for (int i = 0; i < allTiming.Count; i++)
        {
            RawTimingPoint tp = allTiming[i];
            if (tp.TimeMs > timeMs + 1.0)
                break;

            if (tp.Uninherited)
                mult = 1.0;
            else if (tp.BeatLength < 0.0)
                mult = System.Math.Clamp(-100.0 / tp.BeatLength, 0.1, 10.0);
        }
        return mult;
    }

    private static DifficultyPreset InferDifficultyPreset(string version, double starRating)
    {
        string v = version.ToLowerInvariant();
        if (v.Contains("easy") || v.Contains("beginner") || v.Contains("novice"))
            return DifficultyPreset.Easy;
        if (v.Contains("hard") || v.Contains("insane") || v.Contains("extra") || v.Contains("expert"))
            return DifficultyPreset.Hard;
        if (starRating < 2.6)
            return DifficultyPreset.Easy;
        if (starRating < 4.1)
            return DifficultyPreset.Normal;
        return DifficultyPreset.Hard;
    }

    private static bool TrySplitKeyValue(string line, out string key, out string value)
    {
        int colon = line.IndexOf(':');
        if (colon <= 0)
        {
            key = string.Empty;
            value = string.Empty;
            return false;
        }

        key = line[..colon].Trim();
        value = line[(colon + 1)..].Trim();
        return true;
    }

    private static bool TryParseDouble(string s, out double value) =>
        double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);

    private static string SanitizeId(string text)
    {
        Span<char> buf = stackalloc char[System.Math.Min(text.Length, 24)];
        int n = 0;
        foreach (char c in text)
        {
            if (n >= buf.Length) break;
            if (char.IsLetterOrDigit(c)) buf[n++] = char.ToLowerInvariant(c);
            else if (n > 0 && buf[n - 1] != '-') buf[n++] = '-';
        }
        return n > 0 ? new string(buf[..n]).Trim('-') : "diff";
    }
}
