using System.IO.Compression;
using OsuDaShopee.Core.Skins;

namespace OsuDaShopee.Core.Tests;

public class OsuSkinTests
{
    private const string SampleSkinIni = """
        // Classic osu! skin.ini
        [General]
        Name: WhiteCat 2.0 (CK)
        Author: cyperdark
        Version: latest
        CursorExpand: 0
        CursorRotate: 1
        CursorCentre: 1
        HitCircleOverlayAboveNumer: 0

        [Colours]
        Combo1: 255, 110, 199
        Combo2: 64, 210, 255
        Combo3: 180, 255, 120 // lime accent
        SliderBorder: 240, 240, 255
        SliderTrackOverride: 16, 18, 28

        [Fonts]
        HitCirclePrefix: digits/default
        HitCircleOverlap: 4
        """;

    [Fact]
    public void ParseSkinIni_ExtractsGeneralColoursAndFonts()
    {
        OsuSkinIni ini = OsuSkinIniParser.Parse(SampleSkinIni);

        Assert.Equal("WhiteCat 2.0 (CK)", ini.Name);
        Assert.Equal("cyperdark", ini.Author);
        Assert.False(ini.CursorExpand);
        Assert.True(ini.CursorRotate);
        Assert.True(ini.CursorCentre);
        Assert.False(ini.HitCircleOverlayAboveNumber);

        Assert.Equal(3, ini.ComboColors.Count);
        Assert.Equal(new RgbColor(255, 110, 199), ini.ComboColors[0]);
        Assert.Equal(new RgbColor(64, 210, 255), ini.ComboColors[1]);
        Assert.Equal(new RgbColor(180, 255, 120), ini.ComboColors[2]);
        Assert.Equal(new RgbColor(240, 240, 255), ini.SliderBorder);
        Assert.Equal(new RgbColor(16, 18, 28), ini.SliderTrackOverride);

        Assert.Equal("digits/default", ini.HitCirclePrefix);
        Assert.Equal(4, ini.HitCircleOverlap);
    }

    [Fact]
    public void OsuSkinStore_ImportOsk_FlattensSingleRootFolderAndBlocksZipSlip()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"ods-skin-store-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            string oskPath = Path.Combine(tempRoot, "my-skin.osk");
            using (ZipArchive zip = ZipFile.Open(oskPath, ZipArchiveMode.Create))
            {
                void AddEntry(string path, string content)
                {
                    ZipArchiveEntry entry = zip.CreateEntry(path);
                    using var sw = new StreamWriter(entry.Open());
                    sw.Write(content);
                }

                AddEntry("WrappedSkin/skin.ini", SampleSkinIni);
                AddEntry("WrappedSkin/hitcircle@2x.png", "PNGDATA");
                AddEntry("WrappedSkin/normal-hitnormal.wav", "WAVDATA");
                AddEntry("../../escape.txt", "SHOULD_NOT_ESCAPE");
            }

            var store = new OsuSkinStore(tempRoot);
            InstalledSkinInfo imported = store.ImportOsk(oskPath);

            Assert.Equal("WhiteCat 2.0 (CK)", imported.DisplayName);
            Assert.Equal("cyperdark", imported.Author);
            Assert.True(File.Exists(Path.Combine(imported.FolderPath, "skin.ini")));
            Assert.True(File.Exists(Path.Combine(imported.FolderPath, "hitcircle@2x.png")));
            Assert.True(File.Exists(Path.Combine(imported.FolderPath, "normal-hitnormal.wav")));
            Assert.False(File.Exists(Path.Combine(tempRoot, "escape.txt")));

            List<InstalledSkinInfo> all = store.LoadInstalledSkins();
            Assert.Single(all);
            Assert.Equal(imported.SkinId, store.FindById(imported.SkinId)?.SkinId);

            Assert.True(store.DeleteSkin(imported.SkinId));
            Assert.Empty(store.LoadInstalledSkins());
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void OsuSkinStore_ImportSkinFolder_ViaSkinIniPath_CopiesCleanly()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"ods-skin-dir-{Guid.NewGuid():N}");
        string sourceSkin = Path.Combine(tempRoot, "SourcePack");
        Directory.CreateDirectory(sourceSkin);

        try
        {
            string iniPath = Path.Combine(sourceSkin, "skin.ini");
            File.WriteAllText(iniPath, SampleSkinIni);
            File.WriteAllBytes(Path.Combine(sourceSkin, "cursor.png"), [1, 2, 3, 4]);

            var store = new OsuSkinStore(Path.Combine(tempRoot, "AppRoot"));
            InstalledSkinInfo imported = store.ImportSkinFolder(iniPath);

            Assert.Equal("WhiteCat 2.0 (CK)", imported.DisplayName);
            Assert.True(File.Exists(Path.Combine(imported.FolderPath, "cursor.png")));
            Assert.Equal(3, imported.Ini.ComboColors.Count);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void OsuSkinStore_ImportOsk_ResilientToMacOsMetadataAndInvalidWindowsChars()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"ods-skin-weird-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            string oskPath = Path.Combine(tempRoot, "WeirdSkin.osk");
            using (var archive = ZipFile.Open(oskPath, ZipArchiveMode.Create))
            {
                var macEntry = archive.CreateEntry("__MACOSX/._skin.ini");
                using (var w = new StreamWriter(macEntry.Open())) w.Write("junk");

                var weirdEntry = archive.CreateEntry("extras/readme:info?.txt");
                using (var w = new StreamWriter(weirdEntry.Open())) w.Write("sanitized");

                var iniEntry = archive.CreateEntry("skin.ini");
                using (var w = new StreamWriter(iniEntry.Open())) w.Write(SampleSkinIni);

                var hcEntry = archive.CreateEntry("hitcircle.png");
                using (var s = hcEntry.Open()) s.Write([137, 80, 78, 71]);
            }

            var store = new OsuSkinStore(Path.Combine(tempRoot, "AppRoot"));
            InstalledSkinInfo imported = store.ImportOsk(oskPath);

            Assert.Equal("WhiteCat 2.0 (CK)", imported.DisplayName);
            Assert.True(File.Exists(Path.Combine(imported.FolderPath, "hitcircle.png")));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }
}
