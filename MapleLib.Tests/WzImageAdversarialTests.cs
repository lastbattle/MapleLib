using System.IO;
using MapleLib.WzLib;
using MapleLib.WzLib.Serializer;
using MapleLib.WzLib.Util;
using MapleLib.WzLib.WzProperties;
using Xunit;
using Assert = Xunit.Assert;

namespace MapleLib.Tests;

public sealed class WzImageAdversarialTests
{
    [Fact]
    public void ParseImage_EmptyBlockLuaPrologueThrowsNamedInvalidDataException()
    {
        WzLuaProperty lua = new("Script", Array.Empty<byte>());
        lua.SetString("print('ok')");

        using MemoryStream stream = new();
        using (WzBinaryWriter writer = new(
            stream,
            WzTool.GetIvByMapleVersion(WzMapleVersion.BMS),
            leaveOpen: true))
        {
            lua.WriteValue(writer);
        }

        byte[] bytes = stream.ToArray();
        using WzImage image = new WzImgDeserializer(false, false)
            .WzImageFromIMGBytes(bytes, WzMapleVersion.BMS, "probe.lua", freeResources: false);
        image.BlockSize = 0;
        image.Offset = 0;

        InvalidDataException ex = Assert.Throws<InvalidDataException>(() => image.ParseImage());
        Assert.Contains("empty declared block", ex.Message, StringComparison.Ordinal);
    }
}
