using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace OsuDaShopee.Core.Skins;

public readonly record struct RgbColor(byte R, byte G, byte B);

public sealed class OsuSkinIni
{
    public string Name { get; set; } = string.Empty;
    public string Author { get; set; } = string.Empty;
    public bool CursorExpand { get; set; } = true;
    public bool CursorRotate { get; set; } = true;
    public bool CursorCentre { get; set; } = true;
    public bool HitCircleOverlayAboveNumber { get; set; } = true;
    public bool SliderBallFlip { get; set; } = true;
    public string HitCirclePrefix { get; set; } = "default";
    public int HitCircleOverlap { get; set; } = -2;
    public List<RgbColor> ComboColors { get; } = new();
    public RgbColor? SliderBorder { get; set; }
    public RgbColor? SliderTrackOverride { get; set; }
}

public sealed record InstalledSkinInfo(
    string SkinId,
    string DisplayName,
    string Author,
    string FolderPath,
    OsuSkinIni Ini);

/// <summary>
/// Parses standard osu! <c>skin.ini</c> configuration files ([General], [Colours], [Fonts]).
/// </summary>
public static class OsuSkinIniParser
{
    public static OsuSkinIni Parse(string? content)
    {
        var ini = new OsuSkinIni();
        if (string.IsNullOrWhiteSpace(content))
            return ini;

        string section = string.Empty;
        var comboByIndex = new SortedDictionary<int, RgbColor>();

        using var reader = new StringReader(content);
        string? rawLine;
        while ((rawLine = reader.ReadLine()) is not null)
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith("//", StringComparison.Ordinal) || line.StartsWith('#') || line.StartsWith(';'))
                continue;

            // Strip inline // comments (outside section headers)
            int commentIdx = line.IndexOf("//", StringComparison.Ordinal);
            if (commentIdx >= 0)
                line = line[..commentIdx].Trim();
            if (line.Length == 0)
                continue;

            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                section = line[1..^1].Trim().ToLowerInvariant();
                continue;
            }

            int colon = line.IndexOf(':');
            if (colon <= 0)
                continue;

            string key = line[..colon].Trim();
            string val = line[(colon + 1)..].Trim();

            switch (section)
            {
                case "general":
                    if (key.Equals("Name", StringComparison.OrdinalIgnoreCase))
                        ini.Name = val;
                    else if (key.Equals("Author", StringComparison.OrdinalIgnoreCase))
                        ini.Author = val;
                    else if (key.Equals("CursorExpand", StringComparison.OrdinalIgnoreCase))
                        ini.CursorExpand = ParseBool(val, defaultValue: true);
                    else if (key.Equals("CursorRotate", StringComparison.OrdinalIgnoreCase))
                        ini.CursorRotate = ParseBool(val, defaultValue: true);
                    else if (key.Equals("CursorCentre", StringComparison.OrdinalIgnoreCase))
                        ini.CursorCentre = ParseBool(val, defaultValue: true);
                    else if (key.Equals("HitCircleOverlayAboveNumber", StringComparison.OrdinalIgnoreCase)
                             || key.Equals("HitCircleOverlayAboveNumer", StringComparison.OrdinalIgnoreCase))
                        ini.HitCircleOverlayAboveNumber = ParseBool(val, defaultValue: true);
                    else if (key.Equals("SliderBallFlip", StringComparison.OrdinalIgnoreCase))
                        ini.SliderBallFlip = ParseBool(val, defaultValue: true);
                    break;

                case "colours":
                case "colors":
                    if (key.StartsWith("Combo", StringComparison.OrdinalIgnoreCase)
                        && int.TryParse(key.AsSpan(5), NumberStyles.Integer, CultureInfo.InvariantCulture, out int comboIdx)
                        && comboIdx is >= 1 and <= 8
                        && TryParseRgb(val, out RgbColor comboRgb))
                    {
                        comboByIndex[comboIdx] = comboRgb;
                    }
                    else if (key.Equals("SliderBorder", StringComparison.OrdinalIgnoreCase) && TryParseRgb(val, out RgbColor borderRgb))
                    {
                        ini.SliderBorder = borderRgb;
                    }
                    else if (key.Equals("SliderTrackOverride", StringComparison.OrdinalIgnoreCase) && TryParseRgb(val, out RgbColor trackRgb))
                    {
                        ini.SliderTrackOverride = trackRgb;
                    }
                    break;

                case "fonts":
                    if (key.Equals("HitCirclePrefix", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(val))
                        ini.HitCirclePrefix = val.Replace('\\', '/').Trim('/');
                    else if (key.Equals("HitCircleOverlap", StringComparison.OrdinalIgnoreCase)
                             && int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out int overlap))
                        ini.HitCircleOverlap = System.Math.Clamp(overlap, -128, 128);
                    break;
            }
        }

        foreach (RgbColor c in comboByIndex.Values)
            ini.ComboColors.Add(c);

        return ini;
    }

    private static bool ParseBool(string val, bool defaultValue)
    {
        if (val == "1" || val.Equals("true", StringComparison.OrdinalIgnoreCase))
            return true;
        if (val == "0" || val.Equals("false", StringComparison.OrdinalIgnoreCase))
            return false;
        return defaultValue;
    }

    private static bool TryParseRgb(string val, out RgbColor color)
    {
        color = default;
        string[] parts = val.Split(',');
        if (parts.Length < 3)
            return false;

        if (!int.TryParse(parts[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int r)
            || !int.TryParse(parts[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int g)
            || !int.TryParse(parts[2].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int b))
        {
            return false;
        }

        color = new RgbColor(
            (byte)System.Math.Clamp(r, 0, 255),
            (byte)System.Math.Clamp(g, 0, 255),
            (byte)System.Math.Clamp(b, 0, 255));
        return true;
    }
}

/// <summary>
/// Manages local osu! skins stored under <c>./Skins/&lt;skinId&gt;/</c>, supporting native <c>.osk</c> archives
/// and unzipped skin folders.
/// </summary>
public sealed class OsuSkinStore
{
    private const string SkinsFolderName = "Skins";

    public OsuSkinStore(string rootDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootDirectory);
        RootDirectory = Path.GetFullPath(rootDirectory);
        SkinsDirectory = Path.Combine(RootDirectory, SkinsFolderName);
    }

    public string RootDirectory { get; }
    public string SkinsDirectory { get; }

    public List<InstalledSkinInfo> LoadInstalledSkins()
    {
        var result = new List<InstalledSkinInfo>();
        if (!Directory.Exists(SkinsDirectory))
            return result;

        string[] dirs;
        try
        {
            dirs = Directory.GetDirectories(SkinsDirectory);
        }
        catch
        {
            return result;
        }

        foreach (string dir in dirs)
        {
            InstalledSkinInfo? info = TryLoadSkinFromDirectory(dir);
            if (info is not null)
                result.Add(info);
        }

        result.Sort(static (a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.DisplayName, b.DisplayName));
        return result;
    }

    public InstalledSkinInfo? FindById(string? skinId)
    {
        if (string.IsNullOrWhiteSpace(skinId))
            return null;

        string safeId = Path.GetFileName(skinId.Trim());
        string dir = Path.Combine(SkinsDirectory, safeId);
        return Directory.Exists(dir) ? TryLoadSkinFromDirectory(dir) : null;
    }

    public InstalledSkinInfo ImportOsk(string oskPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(oskPath);
        if (!File.Exists(oskPath))
            throw new FileNotFoundException($"Arquivo de skin .osk não encontrado: '{oskPath}'.", oskPath);

        Directory.CreateDirectory(SkinsDirectory);

        string baseName = Path.GetFileNameWithoutExtension(oskPath);
        string tempExtract = Path.Combine(SkinsDirectory, $".tmp_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempExtract);

        try
        {
            ZipArchive archive;
            try
            {
                archive = ZipFile.OpenRead(oskPath);
            }
            catch (InvalidDataException)
            {
                throw new InvalidDataException("Arquivo .osk não é um pacote ZIP válido (pode estar corrompido ou em formato RAR/7z).");
            }

            using (archive)
            {
                if (archive.Entries.Count == 0)
                    throw new InvalidDataException("O arquivo .osk está vazio.");

                string fullRoot = Path.GetFullPath(tempExtract) + Path.DirectorySeparatorChar;
                int extractedFiles = 0;

                foreach (ZipArchiveEntry entry in archive.Entries)
                {
                    if (string.IsNullOrEmpty(entry.Name))
                        continue; // directory entry

                    string rawRel = entry.FullName.Replace('\\', '/').TrimStart('/');
                    if (string.IsNullOrWhiteSpace(rawRel) || rawRel.EndsWith('/'))
                        continue;

                    // Skip macOS archive metadata forks
                    if (rawRel.StartsWith("__MACOSX/", StringComparison.OrdinalIgnoreCase)
                        || entry.Name.StartsWith("._", StringComparison.Ordinal))
                        continue;

                    string? safeRel = SanitizeArchiveRelativePath(rawRel);
                    if (string.IsNullOrWhiteSpace(safeRel))
                        continue;

                    try
                    {
                        string destPath = Path.GetFullPath(Path.Combine(tempExtract, safeRel));
                        if (!destPath.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
                            continue; // zip-slip guard

                        if (Directory.Exists(destPath))
                            continue;

                        string? parent = Path.GetDirectoryName(destPath);
                        if (!string.IsNullOrEmpty(parent))
                        {
                            if (File.Exists(parent))
                                continue;
                            Directory.CreateDirectory(parent);
                        }

                        entry.ExtractToFile(destPath, overwrite: true);
                        extractedFiles++;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PathTooLongException or ArgumentException or NotSupportedException or InvalidDataException)
                    {
                        // Skip single malformed/locked non-critical entry instead of aborting the whole skin!
                    }
                }

                if (extractedFiles == 0)
                    throw new InvalidDataException("Nenhum arquivo válido encontrado dentro do .osk.");
            }

            // Many .osk archives wrap all skin files inside a single top-level folder — flatten it cleanly.
            string contentRoot = FlattenSingleSubdirectory(tempExtract);

            OsuSkinIni ini = ReadSkinIniFromFolder(contentRoot);
            string preferredName = !string.IsNullOrWhiteSpace(ini.Name) ? ini.Name : baseName;
            string skinId = ResolveUniqueSkinId(preferredName);
            string finalDir = Path.Combine(SkinsDirectory, skinId);

            MoveOrCopyDirectory(contentRoot, finalDir);
            if (!string.Equals(Path.GetFullPath(contentRoot), Path.GetFullPath(tempExtract), StringComparison.OrdinalIgnoreCase))
                TryDeleteDirectory(tempExtract);

            return TryLoadSkinFromDirectory(finalDir)
                ?? throw new InvalidDataException("Falha ao carregar a skin importada.");
        }
        catch
        {
            TryDeleteDirectory(tempExtract);
            throw;
        }
    }

    public InstalledSkinInfo ImportSkinFolder(string folderOrIniPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folderOrIniPath);

        string sourceDir = File.Exists(folderOrIniPath)
            ? (Path.GetDirectoryName(folderOrIniPath) ?? string.Empty)
            : folderOrIniPath;

        if (string.IsNullOrWhiteSpace(sourceDir) || !Directory.Exists(sourceDir))
            throw new DirectoryNotFoundException($"Pasta de skin não encontrada: '{sourceDir}'.");

        Directory.CreateDirectory(SkinsDirectory);

        OsuSkinIni ini = ReadSkinIniFromFolder(sourceDir);
        string folderName = new DirectoryInfo(sourceDir).Name;
        string preferredName = !string.IsNullOrWhiteSpace(ini.Name) ? ini.Name : folderName;
        string skinId = ResolveUniqueSkinId(preferredName);
        string finalDir = Path.Combine(SkinsDirectory, skinId);
        Directory.CreateDirectory(finalDir);

        try
        {
            CopyDirectoryRecursive(sourceDir, finalDir);
            return TryLoadSkinFromDirectory(finalDir)
                ?? throw new InvalidDataException("Falha ao carregar a pasta de skin importada.");
        }
        catch
        {
            TryDeleteDirectory(finalDir);
            throw;
        }
    }

    public bool DeleteSkin(string skinId)
    {
        if (string.IsNullOrWhiteSpace(skinId))
            return false;

        string dir = Path.Combine(SkinsDirectory, Path.GetFileName(skinId.Trim()));
        if (!Directory.Exists(dir))
            return false;

        return TryDeleteDirectory(dir);
    }

    private static InstalledSkinInfo? TryLoadSkinFromDirectory(string dir)
    {
        if (!Directory.Exists(dir))
            return null;

        string skinId = new DirectoryInfo(dir).Name;
        if (skinId.StartsWith('.'))
            return null;

        OsuSkinIni ini = ReadSkinIniFromFolder(dir);
        string displayName = !string.IsNullOrWhiteSpace(ini.Name) ? ini.Name.Trim() : skinId;
        string author = ini.Author?.Trim() ?? string.Empty;
        return new InstalledSkinInfo(skinId, displayName, author, dir, ini);
    }

    private static OsuSkinIni ReadSkinIniFromFolder(string dir)
    {
        try
        {
            string? iniPath = Directory.GetFiles(dir, "skin.ini", SearchOption.TopDirectoryOnly).FirstOrDefault();
            if (iniPath is null)
                return new OsuSkinIni();

            string content = File.ReadAllText(iniPath, Encoding.UTF8);
            return OsuSkinIniParser.Parse(content);
        }
        catch
        {
            return new OsuSkinIni();
        }
    }

    private static string FlattenSingleSubdirectory(string rootDir)
    {
        string current = rootDir;
        for (int depth = 0; depth < 3; depth++)
        {
            string[] files = Directory.GetFiles(current);
            string[] dirs = Directory.GetDirectories(current);
            if (files.Length == 0 && dirs.Length == 1)
                current = dirs[0];
            else
                break;
        }
        return current;
    }

    private string ResolveUniqueSkinId(string rawName)
    {
        string slug = SanitizeSlug(rawName);
        string candidate = slug;
        int suffix = 2;
        while (Directory.Exists(Path.Combine(SkinsDirectory, candidate)))
        {
            candidate = $"{slug}-{suffix}";
            suffix++;
        }
        return candidate;
    }

    private static string SanitizeSlug(string text)
    {
        var sb = new StringBuilder(36);
        foreach (char c in text)
        {
            if (sb.Length >= 32) break;
            if (char.IsLetterOrDigit(c))
                sb.Append(char.ToLowerInvariant(c));
            else if (sb.Length > 0 && sb[^1] != '-')
                sb.Append('-');
        }
        string cleaned = sb.ToString().Trim('-');
        return string.IsNullOrWhiteSpace(cleaned) ? $"osu-skin-{Guid.NewGuid().ToString("N")[..6]}" : cleaned;
    }

    private static string? SanitizeArchiveRelativePath(string rawRel)
    {
        string[] parts = rawRel.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
            return null;

        char[] invalidChars = Path.GetInvalidFileNameChars();
        var cleanParts = new List<string>(parts.Length);
        for (int i = 0; i < parts.Length; i++)
        {
            string seg = parts[i];
            if (seg == "." || seg == "..")
                return null;

            var sb = new StringBuilder(seg.Length);
            for (int c = 0; c < seg.Length; c++)
            {
                char ch = seg[c];
                if (ch < 32 || Array.IndexOf(invalidChars, ch) >= 0)
                    sb.Append('_');
                else
                    sb.Append(ch);
            }

            string cleaned = sb.ToString().Trim().TrimEnd('.');
            if (string.IsNullOrWhiteSpace(cleaned))
                continue;

            cleanParts.Add(cleaned);
        }

        return cleanParts.Count == 0 ? null : Path.Combine(cleanParts.ToArray());
    }

    private static void MoveOrCopyDirectory(string sourceDir, string destDir)
    {
        try
        {
            Directory.Move(sourceDir, destDir);
            return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Fallback when Windows Defender / filesystem temporarily locks the freshly extracted folder
            CopyDirectoryRecursive(sourceDir, destDir);
            TryDeleteDirectory(sourceDir);
        }
    }

    private static void CopyDirectoryRecursive(string srcDir, string dstDir)
    {
        Directory.CreateDirectory(dstDir);
        foreach (string file in Directory.GetFiles(srcDir))
        {
            string target = Path.Combine(dstDir, Path.GetFileName(file));
            File.Copy(file, target, overwrite: true);
        }
        foreach (string sub in Directory.GetDirectories(srcDir))
        {
            string targetSub = Path.Combine(dstDir, Path.GetFileName(sub));
            CopyDirectoryRecursive(sub, targetSub);
        }
    }

    private static bool TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
