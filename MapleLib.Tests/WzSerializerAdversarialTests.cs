using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using MapleLib.WzLib;
using MapleLib.WzLib.Serializer;
using MapleLib.WzLib.WzProperties;
using MapleLib.WzLib.Util;
using Xunit;
using Assert = Xunit.Assert;

namespace MapleLib.Tests;

public sealed class WzSerializerAdversarialTests
{
    [Theory]
    [InlineData(0, 18, null)]
    [InlineData(600000, 600034, "4E95C25558169415FBF28B5131A57589320F0833F0270BB43CDA4DE195D00301")]
    [InlineData(1100000, 1100034, "1B7B52FA3211174F64B0159F4E54B20BC8A93021F24EDC1218F4D9BA64B938B3")]
    public void ImgFileSerializationPreservesPartialBytesAndReleasesFileOnPropertyFailure(
        int paddingLength, int expectedLength, string? expectedHash)
    {
        string path = Path.Combine(Path.GetTempPath(), $"maple-img-partial-{Guid.NewGuid():N}.img");
        using var image = new WzImage("invalid.img") { BlockSize = 123 };
        if (paddingLength > 0)
            image.AddProperty(new WzStringProperty("padding", new string('A', paddingLength)));
        // A PNG node can only be written through its owning canvas.
        image.AddProperty(new WzPngProperty());
        byte[] expected = [0x73, 0xF8, 0xFA, 0xD9, 0xC3, 0xDD, 0xCB, 0xDD, 0xC4, 0xC8,
            0, 0, 1, 0, 0xFD, 0xFA, 0xE5, 0xEB];
        try
        {
            Assert.Throws<NotImplementedException>(() =>
                new WzImgSerializer(new byte[4]).SerializeImage(image, path));
            byte[] actual = File.ReadAllBytes(path);
            Assert.Equal(expectedLength, actual.Length);
            if (expectedHash is null)
                Assert.Equal(expected, actual);
            else
                // The pinned digest covers the masked ASCII payload, its
                // long-length marker, and the failing PNG property name.
                Assert.Equal(expectedHash, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(actual)));
            Assert.Equal(123, image.BlockSize);
            using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ImgFileSerializationSuppliesFileContextToCustomPropertyWriter()
    {
        string path = Path.Combine(Path.GetTempPath(), $"maple-img-context-{Guid.NewGuid():N}.img");
        using var image = new WzImage("extension.img");
        var property = new FileContextIntProperty("id", 314);
        var group = new WzSubProperty("nested");
        group.AddProperty(property);
        image.AddProperty(group);
        try
        {
            new WzImgSerializer(new byte[4]).SerializeImage(image, path);
            Assert.NotNull(property.OutputPath);
            // The serializer stages the image beside the target and renames it
            // into place, so writers observe the staging path until completion.
            Assert.StartsWith(Path.GetFullPath(path), property.OutputPath);
            var deserializer = new WzImgDeserializer(freeResources: true);
            using var decoded = deserializer.WzImageFromIMGFile(path, new byte[4], "decoded.img", out bool parsed);
            Assert.True(parsed);
            Assert.Equal(314, Assert.IsType<WzIntProperty>(decoded.GetFromPath("nested/id")).Value);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private sealed class FileContextIntProperty(string name, int value) : WzIntProperty(name, value)
    {
        public string? OutputPath { get; private set; }

        public override void WriteValue(WzBinaryWriter writer)
        {
            if (writer.BaseStream is not FileStream file)
                throw new InvalidOperationException("The extension requires its file output context.");
            OutputPath = file.Name;
            base.WriteValue(writer);
        }
    }

    [Theory]
    [InlineData(WzMapleVersion.BMS)]
    [InlineData(WzMapleVersion.GMS)]
    public void ImgFileSerializationClosesCompleteNestedStringImage(WzMapleVersion version)
    {
        string path = Path.Combine(Path.GetTempPath(), $"maple-img-wire-{Guid.NewGuid():N}.img");
        byte[] iv = WzTool.GetIvByMapleVersion(version);
        using var image = new WzImage("strings.img");
        const string rootText = "ASCII and 漢字 😀\uFFFF";
        string longText = new string('漢', 127) + "😀";
        image.AddProperty(new WzStringProperty("description", rootText));
        var group = new WzSubProperty("nested");
        group.AddProperty(new WzStringProperty("description", longText));
        group.AddProperty(new WzIntProperty("value", -12345));
        image.AddProperty(group);
        try
        {
            new WzImgSerializer(iv).SerializeImage(image, path);
            using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
            var deserializer = new WzImgDeserializer(freeResources: true);
            using WzImage decoded = deserializer.WzImageFromIMGFile(path, iv, "decoded.img", out bool parsed);
            Assert.True(parsed);
            Assert.Equal(rootText, Assert.IsType<WzStringProperty>(decoded["description"]).Value);
            WzSubProperty decodedGroup = Assert.IsType<WzSubProperty>(decoded["nested"]);
            Assert.Equal(longText, Assert.IsType<WzStringProperty>(decodedGroup["description"]).Value);
            Assert.Equal(-12345, Assert.IsType<WzIntProperty>(decodedGroup["value"]).Value);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData("con.multi.img", "_con.multi.img")]
    [InlineData("LPT9.img", "_LPT9.img")]
    [InlineData("COM0.img", "COM0.img")]
    [InlineData("COM10.img", "COM10.img")]
    [InlineData(".CON.img", ".CON.img")]
    [InlineData("normal.multi.img. ", "normal.multi.img")]
    [InlineData("A:U?X.img", "_AUX.img")]
    [InlineData("", "_")]
    public void EscapeInvalidFilePathNames_PreservesFirstComponentDeviceRules(string value, string expected)
    {
        Assert.Equal(expected, ProgressingWzSerializer.EscapeInvalidFilePathNames(value));
    }

    [Fact]
    public void EscapeInvalidFilePathNames_RemovesPlatformInvalidCharactersAndPreservesUnicode()
    {
        string invalid = ":" + new string(Path.GetInvalidFileNameChars()) + new string(Path.GetInvalidPathChars());
        Assert.Equal("Unicode_日本語", ProgressingWzSerializer.EscapeInvalidFilePathNames("Unicode_" + invalid + "日本語. "));
        Assert.Equal("_", ProgressingWzSerializer.EscapeInvalidFilePathNames(invalid + " ."));

        string longName = new string('a', 300) + invalid + "日本語.img. ";
        Assert.Equal(new string('a', 300) + "日本語.img", ProgressingWzSerializer.EscapeInvalidFilePathNames(longName));
    }

    [Theory]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("CON")]
    [InlineData("name. ")]
    public void EscapeInvalidFilePathNames_ProducesSafeSingleComponent(string value)
    {
        string escaped = ProgressingWzSerializer.EscapeInvalidFilePathNames(value);

        Assert.NotEqual(".", escaped);
        Assert.NotEqual("..", escaped);
        Assert.DoesNotContain(Path.DirectorySeparatorChar, escaped);
        Assert.DoesNotContain(Path.AltDirectorySeparatorChar, escaped);
        Assert.NotEqual("CON", escaped, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void PngMp3Serializer_DoesNotUseRawChildNamesOrEscapeOutputRoot()
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        string output = Path.Combine(root, "output");
        string outside = Path.Combine(root, "escaped.img");
        Directory.CreateDirectory(output);

        try
        {
            var safeDirectory = new WzDirectory("SafeDir");
            safeDirectory.AddImage(new WzImage("safe.img"));
            new WzPngMp3Serializer().SerializeDirectory(safeDirectory, output);

            Assert.True(Directory.Exists(Path.Combine(output, "SafeDir", "safe.img")));
            Assert.False(Directory.Exists(Path.Combine(output, "SafeDir", "safe.img", "safe.img")));

            var maliciousDirectory = new WzDirectory("..");
            maliciousDirectory.AddImage(new WzImage("escaped.img"));
            new WzPngMp3Serializer().SerializeDirectory(maliciousDirectory, output);

            Assert.False(Directory.Exists(outside));
            Assert.True(Directory.Exists(Path.Combine(output, "_", "escaped.img")));
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ClassicXmlSerializer_IntPropertyPreservesEscapingAndFormatting()
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        string output = Path.Combine(root, "output.xml");
        var image = new WzImage("image<&.img");
        image.AddProperty(new WzIntProperty("value<&\"'", int.MinValue));

        try
        {
            new WzClassicXmlSerializer(0, LineBreak.None, exportbase64: false)
                .SerializeImage(image, output);

            string serialized = File.ReadAllText(output);
            Assert.Equal(
                "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><imgdir name=\"image&lt;&amp;.img\"><int name=\"value&lt;&amp;&quot;&apos;\" value=\"-2147483648\"/></imgdir>",
                serialized);
        }
        finally
        {
            image.Dispose();
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ClassicXmlSerializer_ScalarPropertiesPreserveGoldenOutput()
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        string output = Path.Combine(root, "output.xml");
        var image = new WzImage("scalars.img");
        image.AddProperty(new WzShortProperty("short", short.MinValue));
        image.AddProperty(new WzLongProperty("long", long.MaxValue));
        image.AddProperty(new WzDoubleProperty("double", 1.5));
        image.AddProperty(new WzVectorProperty("vector", -2, 3));

        try
        {
            new WzClassicXmlSerializer(0, LineBreak.None, exportbase64: false)
                .SerializeImage(image, output);

            Assert.Equal(
                "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><imgdir name=\"scalars.img\"><short name=\"short\" value=\"-32768\"/><long name=\"long\" value=\"9223372036854775807\"/><double name=\"double\" value=\"1.5\"/><vector name=\"vector\" x=\"-2\" y=\"3\"/></imgdir>",
                File.ReadAllText(output));
        }
        finally
        {
            image.Dispose();
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void WzFileExporter_ReportsMalformedInputAndSkipsSerializer()
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        string input = Path.Combine(root, "malformed.wz");
        string output = Path.Combine(root, "output");
        // PKG1 avoids the list-file fast path; the zero FStart is malformed.
        File.WriteAllBytes(input, [0x50, 0x4B, 0x47, 0x31, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0]);
        var serializer = new CountingFileSerializer();

        try
        {
            bool result = WzFileExporter.RunWzFilesExtraction(
                [input], output, WzMapleVersion.BMS, serializer);

            Assert.False(result);
            Assert.Equal(0, serializer.SerializeCount);
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void NxSerializer_RejectsUtf8StringLengthOverflow()
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        string output = Path.Combine(root, "out");
        Directory.CreateDirectory(output);
        try
        {
            using var file = new WzFile(1, WzMapleVersion.BMS) { Name = "test.wz" };
            file.WzDirectory.AddImage(new WzImage(new string('x', ushort.MaxValue + 1)));

            Assert.Throws<InvalidDataException>(() => new WzToNxSerializer().SerializeFile(file, output));
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void NxSerializer_RejectsNodeChildCountOverflow()
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        string output = Path.Combine(root, "out");
        Directory.CreateDirectory(output);
        try
        {
            using var file = new WzFile(1, WzMapleVersion.BMS) { Name = "test.wz" };
            foreach (int index in Enumerable.Range(0, ushort.MaxValue + 1))
                file.WzDirectory.AddImage(new WzImage($"{index}.img"));

            Assert.Throws<InvalidDataException>(() => new WzToNxSerializer().SerializeFile(file, output));
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("payload.cmd", "payload.cmd.nx")]
    [InlineData("catalog.wz", "catalog.nx")]
    [InlineData("catalog.WZ", "catalog.nx")]
    [InlineData("already.nx", "already.nx")]
    public void NxSerializer_ForcesNxOutputExtension(string archiveName, string expectedFileName)
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        string output = Path.Combine(root, "out");
        Directory.CreateDirectory(output);
        try
        {
            using var file = new WzFile(1, WzMapleVersion.BMS) { Name = archiveName };

            new WzToNxSerializer().SerializeFile(file, output);

            string artifactPath = Path.Combine(root, expectedFileName);
            Assert.True(File.Exists(artifactPath));
            Assert.EndsWith(".nx", artifactPath, StringComparison.OrdinalIgnoreCase);
            Assert.Single(Directory.EnumerateFiles(root, "*.nx", SearchOption.TopDirectoryOnly));
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ClassicXml_RoundTripsLuaPropertyWithNewlines()
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        string xmlPath = Path.Combine(root, "lua.xml");
        try
        {
            using var image = new WzImage("lua.img") { Changed = true };
            var lua = new WzLuaProperty("Script", Array.Empty<byte>());
            lua.SetString("print('a')\r\nprint('b')");
            image.AddProperty(lua);

            new WzClassicXmlSerializer(1, LineBreak.Windows, exportbase64: true).SerializeImage(image, xmlPath);

            var imported = new WzXmlDeserializer(false, new byte[16]).ParseXML(xmlPath);
            var roundTripped = Assert.IsType<WzLuaProperty>(
                Assert.IsType<WzImage>(Assert.Single(imported)).WzProperties.Single());
            Assert.Equal("print('a')\r\nprint('b')", roundTripped.GetString());
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void XmlImporter_AcceptsPropertyExporterLuaTag()
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        string xmlPath = Path.Combine(root, "lua.xml");
        try
        {
            using var image = new WzImage("lua.img") { Changed = true };
            var lua = new WzLuaProperty("Script", Array.Empty<byte>());
            lua.SetString("print('tag')");
            image.AddProperty(lua);

            using (var writer = new StreamWriter(File.Create(xmlPath)))
            {
                writer.WriteLine("<imgdir name=\"lua.img\">");
                lua.ExportXml(writer, 1);
                writer.WriteLine("</imgdir>");
            }

            var imported = new WzXmlDeserializer(false, new byte[16]).ParseXML(xmlPath);
            var roundTripped = Assert.IsType<WzLuaProperty>(
                Assert.IsType<WzImage>(Assert.Single(imported)).WzProperties.Single());
            Assert.Equal("print('tag')", roundTripped.GetString());
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void NxSerializer_SurvivesStaleUolTarget()
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        string output = Path.Combine(root, "out");
        Directory.CreateDirectory(output);
        try
        {
            using var file = new WzFile(1, WzMapleVersion.BMS) { Name = "test.wz" };
            var image = new WzImage("a.img") { Changed = true };
            file.WzDirectory.AddImage(image);
            var target = new WzIntProperty("a", 5);
            image.AddProperty(target);
            var link = new WzUOLProperty("u", "../a.img/a");
            image.AddProperty(link);
            _ = link.LinkValue;
            image.RemoveProperty(target);

            new WzToNxSerializer().SerializeFile(file, output);

            Assert.True(File.Exists(Path.Combine(root, "test.nx")));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void BareAndZeroDimensionCanvas_SaveAndReparse()
    {
        using var image = new WzImage("bare.img") { Changed = true };
        image.AddProperty(new WzCanvasProperty("bare"));
        image.AddProperty(new WzCanvasProperty("zero") { PngProperty = new WzPngProperty() });

        byte[] bytes;
        using (var ms = new MemoryStream())
        {
            using (var writer = new WzBinaryWriter(ms, WzTool.GetIvByMapleVersion(WzMapleVersion.BMS)))
                image.SaveImage(writer);
            bytes = ms.ToArray();
        }

        using var parsed = new WzImgDeserializer(false, false)
            .WzImageFromIMGBytes(bytes, WzMapleVersion.BMS, "bare.img", freeResources: true);
        var bare = Assert.IsType<WzCanvasProperty>(parsed["bare"]);
        var zero = Assert.IsType<WzCanvasProperty>(parsed["zero"]);
        Assert.Equal(1, bare.PngProperty.Width);
        Assert.Equal(1, zero.PngProperty.Width);
    }

    [Fact]
    public void ClassicXmlSerializer_AcceptsEmptyOutputPath()
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        string previousDirectory = Environment.CurrentDirectory;
        try
        {
            Environment.CurrentDirectory = root;
            var directory = new WzDirectory("root");
            var image = new WzImage("a.img") { Changed = true };
            directory.AddImage(image);
            image.AddProperty(new WzStringProperty("p", "x"));

            new WzClassicXmlSerializer(1, LineBreak.Windows, true).SerializeDirectory(directory, "");

            Assert.NotEmpty(Directory.GetFiles(root, "*", SearchOption.AllDirectories));
        }
        finally
        {
            Environment.CurrentDirectory = previousDirectory;
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void SoundWithNullHeader_SavesAndReparsesPayload()
    {
        using var image = new WzImage("sound.img") { Changed = true };
        var sound = new WzBinaryProperty("sfx", 10, Array.Empty<byte>(), new byte[] { 1, 2, 3 });
        sound.Header = null!;
        image.AddProperty(sound);

        byte[] bytes;
        using (var ms = new MemoryStream())
        {
            using (var writer = new WzBinaryWriter(ms, WzTool.GetIvByMapleVersion(WzMapleVersion.BMS)))
                image.SaveImage(writer);
            bytes = ms.ToArray();
        }

        using var parsed = new WzImgDeserializer(false, false)
            .WzImageFromIMGBytes(bytes, WzMapleVersion.BMS, "sound.img", freeResources: true);
        var roundTripped = Assert.IsType<WzBinaryProperty>(parsed["sfx"]);
        Assert.Equal(new byte[] { 1, 2, 3 }, roundTripped.GetBytes(false));
        Assert.Equal(WzBinaryProperty.soundHeader.Length + 1, roundTripped.Header.Length);

        var clone = Assert.IsType<WzBinaryProperty>(sound.DeepClone());
        Assert.Null(clone.Header);
    }

    [Fact]
    public void NamelessNodesAndNullUolValue_SaveAndReparse()
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        string path = Path.Combine(root, "names.wz");
        try
        {
            using var file = new WzFile(1, WzMapleVersion.BMS) { Name = "names.wz" };
            var image = new WzImage { Changed = true };
            image.AddProperty(new WzUOLProperty("link", null!));
            file.WzDirectory.AddImage(image);
            file.WzDirectory.AddDirectory(new WzDirectory());

            file.SaveToDisk(path);

            using var parsed = new WzFile(path, WzMapleVersion.BMS);
            Assert.Equal(WzFileParseStatus.Success, parsed.ParseWzFile());
            Assert.Single(parsed.WzDirectory.WzImages);
            Assert.Single(parsed.WzDirectory.WzDirectories);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void JsonSerializer_ToleratesNullHeaderAndNamelessNode()
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        string path = Path.Combine(root, "dump.json");
        try
        {
            using var image = new WzImage("json.img") { Changed = true };
            var sound = new WzBinaryProperty("sfx", 5, Array.Empty<byte>(), new byte[] { 1, 2, 3 });
            sound.Header = null!;
            image.AddProperty(sound);
            image.AddProperty(new WzIntProperty { Value = 7 });

            new WzJsonBsonSerializer(1, LineBreak.Windows, true, true).SerializeImage(image, path);

            using var document = JsonDocument.Parse(File.ReadAllText(path));
            Assert.Equal("5", document.RootElement.GetProperty("sfx").GetProperty("_length").GetString());
            Assert.Equal(7, document.RootElement.GetProperty("").GetProperty("_value").GetInt32());
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ClassicXmlSerializer_ExportsNamelessNodes()
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var directory = new WzDirectory("root");
            var image = new WzImage { Changed = true };
            image.AddProperty(new WzStringProperty("p", "x"));
            directory.AddImage(image);
            directory.AddDirectory(new WzDirectory());

            new WzClassicXmlSerializer(1, LineBreak.Windows, false).SerializeDirectory(directory, root);

            Assert.NotEmpty(Directory.GetFiles(root, "*.xml", SearchOption.AllDirectories));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void AddedDirectory_InheritsIvForUnicodeSave()
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        string path = Path.Combine(root, "nested.wz");
        try
        {
            using var file = new WzFile(1, WzMapleVersion.BMS) { Name = "nested.wz" };
            var nested = new WzDirectory("nested");
            var image = new WzImage("text.img") { Changed = true };
            const string unicode = "메이플스토리 é 日本語";
            image.AddProperty(new WzStringProperty("unicode", unicode));
            file.WzDirectory.AddDirectory(nested);
            nested.AddImage(image);

            file.SaveToDisk(path);

            using var parsed = new WzFile(path, WzMapleVersion.BMS);
            Assert.Equal(WzFileParseStatus.Success, parsed.ParseWzFile());
            Assert.Equal(unicode, parsed.WzDirectory["nested"]?["text.img"]?["unicode"]?.GetString());
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ClassicXml_RoundTripsStandalonePngNode()
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        string path = Path.Combine(root, "png.xml");
        try
        {
            using var image = new WzImage("png.img") { Changed = true };
            var png = new WzPngProperty();
            using (var bitmap = new System.Drawing.Bitmap(2, 2, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            {
                bitmap.SetPixel(1, 1, System.Drawing.Color.FromArgb(255, 10, 200, 30));
                png.PNG = bitmap;
            }
            image.AddProperty(png);

            new WzClassicXmlSerializer(1, LineBreak.Windows, true).SerializeImage(image, path);

            var imported = new WzXmlDeserializer(false, new byte[16]).ParseXML(path);
            var roundTripped = Assert.IsType<WzPngProperty>(
                Assert.IsType<WzImage>(Assert.Single(imported))["PNG"]);
            Assert.Equal(2, roundTripped.Width);
            Assert.Equal(2, roundTripped.Height);
            using var decoded = roundTripped.GetImage(false);
            Assert.NotNull(decoded);
            Assert.InRange(decoded!.GetPixel(1, 1).G, 192, 208);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void NewXmlSerializer_PublishesByReplacementWithoutClobberingHardLinkPartner()
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        string victimPath = Path.Combine(root, "victim.txt");
        string xmlPath = Path.Combine(root, "combined.xml");
        byte[] original = "original"u8.ToArray();

        try
        {
            File.WriteAllBytes(victimPath, original);
            Assert.True(CreateHardLink(xmlPath, victimPath, IntPtr.Zero));

            using var image = new WzImage("image.img") { Changed = true };
            image.AddProperty(new WzStringProperty("payload", "value"));

            new WzNewXmlSerializer(0, LineBreak.None)
                .ExportCombinedXml(new List<WzObject> { image }, xmlPath);

            Assert.Equal(original, File.ReadAllBytes(victimPath));
            Assert.StartsWith("<?xml", File.ReadAllText(xmlPath), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateHardLink(string fileName, string existingFileName, IntPtr securityAttributes);

    private sealed class CountingFileSerializer : IWzFileSerializer
    {
        public int SerializeCount { get; private set; }

        public void SerializeFile(WzFile file, string path)
        {
            SerializeCount++;
        }
    }
}
