using LZ4;
using MapleLib.WzLib.WzProperties;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

/// <summary>
/// The code was modified from https://github.com/angelsl/wz2nx
/// </summary>
namespace MapleLib.WzLib.Serializer
{
    internal static class Extension
    {
        private static readonly byte[] ZeroPadding = new byte[8];

        public static void EnsureMultiple(this Stream s, int multiple)
        {
            int skip = (int)(multiple - s.Position % multiple);
            if (skip == multiple)
                return;
            if (skip <= 8)
            {
                s.Write(ZeroPadding, 0, skip);
                return;
            }

            // Preserve support for unusually large alignment values.
            s.Write(new byte[skip], 0, skip);
        }


        public static T[] SubArray<T>(this T[] array, int offset, int length)
        {
            T[] result = new T[length];
            Array.Copy(array, offset, result, 0, length);
            return result;
        }
    }

    public class WzToNxSerializer : ProgressingWzSerializer, IWzFileSerializer
    {
        private static readonly byte[] PKG4 = { 0x50, 0x4B, 0x47, 0x34 }; // PKG4
        private static readonly bool _is64bit = nint.Size == 8;


        public void SerializeFile(WzFile file, string path)
        {
            // The WZ name is package/renamer controlled: escape it before it
            // reaches the output path, and ensure the target dir exists.
            string escapedName = ProgressingWzSerializer.EscapeInvalidFilePathNames(file.Name ?? string.Empty);
            string filename = escapedName.Replace(".wz", ".nx");
            string outputDirectory = Path.GetDirectoryName(path) ?? string.Empty;
            if (outputDirectory.Length > 0)
                Directory.CreateDirectory(outputDirectory);

            string outputPath = ProgressingWzSerializer.GetBoundOutputPath(outputDirectory, filename);
            string temporaryPath = $"{outputPath}.{Guid.NewGuid():N}.tmp";
            try
            {
                using (FileStream fs = new FileStream(temporaryPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
                {
                    WritePayload(file, fs);
                }

                if (File.Exists(outputPath))
                    File.Replace(temporaryPath, outputPath, destinationBackupFileName: null);
                else
                    File.Move(temporaryPath, outputPath);
            }
            finally
            {
                try
                {
                    if (File.Exists(temporaryPath))
                        File.Delete(temporaryPath);
                }
                catch (IOException)
                {
                    // Cleanup must not mask the export result.
                }
            }
        }

        private void WritePayload(WzFile file, FileStream fs)
        {
            using (BinaryWriter bw = new BinaryWriter(fs))
            {
                DumpState state = new DumpState();
                bw.Write(PKG4);
                bw.Write(new byte[(4 + 8) * 4]);
                fs.EnsureMultiple(4);
                ulong nodeOffset = (ulong)bw.BaseStream.Position;
                List<WzObject> nodeLevel = new List<WzObject> { file.WzDirectory };
                while (nodeLevel.Count > 0)
                    WriteNodeLevel(ref nodeLevel, state, bw);

                ulong stringOffset;
                uint stringCount = (uint)state.Strings.Count;
                {
                    string[] strings = new string[checked((int)stringCount)];
                    foreach (KeyValuePair<string, uint> pair in state.Strings)
                        strings[checked((int)pair.Value)] = pair.Key;
                    ulong[] offsets = new ulong[stringCount];
                    for (uint idx = 0; idx < stringCount; ++idx)
                    {
                        fs.EnsureMultiple(2);
                        offsets[idx] = (ulong)bw.BaseStream.Position;
                        WriteString(strings[idx], bw);
                    }

                    fs.EnsureMultiple(8);
                    stringOffset = (ulong)bw.BaseStream.Position;
                    for (uint idx = 0; idx < stringCount; ++idx)
                        bw.Write(offsets[idx]);
                }

                ulong bitmapOffset = 0UL;
                uint bitmapCount = 0U;
                bool flag = true;
                if (flag)
                {
                    bitmapCount = (uint)state.Canvases.Count;
                    ulong[] offsets = new ulong[bitmapCount];
                    long cId = 0;
                    foreach (WzCanvasProperty cNode in state.Canvases)
                    {
                        fs.EnsureMultiple(8);
                        offsets[cId++] = (ulong)bw.BaseStream.Position;
                        WriteBitmap(cNode, bw);
                    }
                    fs.EnsureMultiple(8);
                    bitmapOffset = (ulong)bw.BaseStream.Position;
                    for (uint idx3 = 0U; idx3 < bitmapCount; idx3 += 1U)
                    {
                        bw.Write(offsets[(int)idx3]);
                    }
                }
                ulong soundOffset = 0UL;
                uint soundCount = 0U;
                bool flag2 = true;
                if (flag2)
                {
                    soundCount = (uint)state.MP3s.Count;
                    ulong[] offsets = new ulong[soundCount];
                    long cId = 0L;
                    foreach (Func<byte[]> getBlob in state.MP3s)
                    {
                        fs.EnsureMultiple(8);
                        offsets[cId++] = (ulong)bw.BaseStream.Position;
                        WriteMP3(getBlob(), bw);
                    }
                    fs.EnsureMultiple(8);
                    soundOffset = (ulong)bw.BaseStream.Position;
                    for (uint idx4 = 0U; idx4 < soundCount; idx4 += 1U)
                    {
                        bw.Write(offsets[(int)idx4]);
                    }
                }
                byte[] uolReplace = new byte[16];
                foreach (KeyValuePair<WzUOLProperty, Action<BinaryWriter, byte[]>> pair in state.UOLs)
                {
                    WzObject result = pair.Key.LinkValue;
                    // LinkValue caches its first resolution, so a target removed
                    // after that first read is resolved yet absent from the node
                    // set. A bare indexer lookup killed the whole export; leave
                    // the zero link words in place instead.
                    if (result != null && state.Nodes.TryGetValue(result, out uint targetId))
                    {
                        bw.BaseStream.Position = (long)(nodeOffset + targetId * 20U + 4UL);
                        bw.BaseStream.ReadExactly(uolReplace);
                        pair.Value(bw, uolReplace);
                    }
                }
                bw.Seek(4, SeekOrigin.Begin);
                bw.Write((uint)state.Nodes.Count);
                bw.Write(nodeOffset);
                bw.Write(stringCount);
                bw.Write(stringOffset);
                bw.Write(bitmapCount);
                bw.Write(bitmapOffset);
                bw.Write(soundCount);
                bw.Write(soundOffset);


            }

        }


        private byte[] GetCompressedBitmap(Bitmap b)
        {
            BitmapData bd = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                int inLen = Math.Abs(bd.Stride) * bd.Height;
                byte[] rgbValues = new byte[inLen];
                Marshal.Copy(bd.Scan0, rgbValues, 0, inLen);

                return LZ4Codec.WrapHC(rgbValues);
            }
            finally
            {
                b.UnlockBits(bd);
            }
        }

        private void WriteBitmap(WzCanvasProperty node, BinaryWriter bw)
        {
            using Bitmap? b = node.PngProperty.GetBitmap();
            // Empty or undecodable canvas payloads have no bitmap view; keep
            // the bitmap slot (with an empty LZ4 envelope) instead of faulting
            // the whole NX export.
            byte[] compressed = b == null
                ? LZ4Codec.WrapHC(Array.Empty<byte>())
                : GetCompressedBitmap(b);
            int payloadLength = compressed.Length - 8;
            if (payloadLength < 0)
            {
                // Preserve the previous SubArray exception behavior for malformed
                // compressor output while avoiding its normal-path copy.
                compressed.SubArray(8, payloadLength);
            }
            bw.Write((uint)payloadLength);
            bw.Write(compressed, 8, payloadLength);
        }

        private void WriteMP3(byte[] data, BinaryWriter bw)
        {
            bw.Write(data);
        }

        private void WriteString(string s, BinaryWriter bw)
        {
            if (s == null)
                throw new InvalidDataException("NX strings cannot be null.");
            int encodedLength = Encoding.UTF8.GetByteCount(s);
            if (encodedLength > ushort.MaxValue)
                throw new InvalidDataException("NX UTF-8 string exceeds the 16-bit length field.");

            bool flag = false;
            foreach (char character in s)
            {
                if (char.IsControl(character))
                {
                    flag = true;
                    break;
                }
            }
            if (flag)
            {
                Console.WriteLine("Warning; control character in string. Perhaps toggle /wzn?");
            }
            bw.Write((ushort)encodedLength);
            if (encodedLength <= 256)
            {
                Span<byte> utf8 = stackalloc byte[encodedLength];
                Encoding.UTF8.GetBytes(s.AsSpan(), utf8);
                bw.Write(utf8);
            }
            else
            {
                byte[] utf8 = Encoding.UTF8.GetBytes(s);
                bw.Write(utf8);
            }
        }

        private void WriteNodeLevel(ref List<WzObject> nodeLevel, DumpState ds, BinaryWriter bw)
        {
            uint nextChildId = (uint)(ds.GetNextNodeID() + (ulong)(long)nodeLevel.Count);
            int nextLevelCount = 0;
            foreach (WzObject levelNode in nodeLevel)
            {
                bool flag = levelNode is WzUOLProperty;
                if (flag)
                {
                    WriteUOL((WzUOLProperty)levelNode, ds, bw);
                }
                else
                {
                    WriteNode(levelNode, ds, bw, nextChildId);
                }
                int childCount = GetChildCount(levelNode);
                nextChildId += (uint)childCount;
                nextLevelCount = checked(nextLevelCount + childCount);
            }
            List<WzObject> @out = new List<WzObject>(nextLevelCount);
            foreach (WzObject levelNode2 in nodeLevel)
            {
                AppendChildObjects(levelNode2, @out);
            }
            nodeLevel.Clear();
            nodeLevel = @out;
        }

        private static void AppendChildObjects(WzObject node, List<WzObject> destination)
        {
            if (node is WzDirectory directory)
            {
                destination.AddRange(directory.WzImages);
                destination.AddRange(directory.WzDirectories);
            }
            else if (node is WzImage image)
            {
                destination.AddRange(image.WzProperties);
            }
            else if (node is WzImageProperty property && node is not WzUOLProperty &&
                     property.WzProperties is { } properties)
            {
                destination.AddRange(properties);
            }
        }

        private void WriteUOL(WzUOLProperty node, DumpState ds, BinaryWriter bw)
        {
            ds.AddNode(node);
            bw.Write(ds.AddString(node.Name));
            ds.AddUOL(node, bw.BaseStream.Position);
            bw.Write(0L);
            bw.Write(0L);
        }

        public List<WzObject> GetChildObjects(WzObject node)
        {
            bool flag = node is WzDirectory;
            if (flag)
            {
                WzDirectory directory = (WzDirectory)node;
                List<WzObject> childs = new List<WzObject>(directory.WzImages.Count + directory.WzDirectories.Count);
                childs.AddRange(directory.WzImages);
                childs.AddRange(directory.WzDirectories);
                return childs;
            }
            if (node is WzImage image)
            {
                if (image.WzProperties is not { } imgProperties)
                    return new List<WzObject>();

                List<WzObject> childs = new List<WzObject>(imgProperties.Count);
                childs.AddRange(imgProperties);
                return childs;
            }
            if (node is WzImageProperty property && node is not WzUOLProperty && property.WzProperties is { } properties)
            {
                List<WzObject> childs = new List<WzObject>(properties.Count);
                childs.AddRange(properties);
                return childs;
            }
            return new List<WzObject>();
        }
        private int GetChildCount(WzObject node)
        {
            if (node is WzDirectory directory)
                return directory.WzImages.Count + directory.WzDirectories.Count;
            if (node is WzImage image)
                return image.WzProperties?.Count ?? 0;
            if (node is WzImageProperty property && node is not WzUOLProperty)
                return property.WzProperties?.Count ?? 0;
            return 0;
        }
        private void WriteNode(WzObject node, DumpState ds, BinaryWriter bw, uint nextChildID)
        {
            ds.AddNode(node);
            bw.Write(ds.AddString(node.Name));
            bw.Write(nextChildID);
            int childCount = GetChildCount(node);
            if (childCount > ushort.MaxValue)
                throw new InvalidDataException("NX node child count exceeds the 16-bit field.");
            bw.Write((ushort)childCount);

            ushort type;

            if (node is WzDirectory || node is WzImage || node is WzSubProperty || node is WzConvexProperty || node is WzNullProperty)
                type = 0; // no data; children only (8)
            else if (node is WzIntProperty || node is WzShortProperty || node is WzLongProperty)
                type = 1; // int32 (4)
            else if (node is WzDoubleProperty || node is WzFloatProperty)
                type = 2; // Double (0)
            else if (node is WzStringProperty || node is WzLuaProperty)
                type = 3; // String (4)
            else if (node is WzVectorProperty)
                type = 4; // (0)
            else if (node is WzCanvasProperty)
                type = 5; // (4)
            else if (node is WzBinaryProperty)
                type = 6; // (4)
            else if (node is WzRawDataProperty || node is WzVideoProperty)
                type = 6; // opaque blob; NX has no dedicated raw/video type
            else
                throw new InvalidOperationException("Unhandled WZ node type [1]");

            bw.Write(type);
            if (node is WzIntProperty)
            {
                bw.Write((long)((WzIntProperty)node).Value);
            }
            else if (node is WzShortProperty)
            {
                bw.Write((long)((WzShortProperty)node).Value);
            }
            else if (node is WzLongProperty)
            {
                bw.Write(((WzLongProperty)node).Value);
            }
            else if (node is WzFloatProperty)
            {
                bw.Write((double)((WzFloatProperty)node).Value);
            }
            else if (node is WzDoubleProperty)
            {
                bw.Write(((WzDoubleProperty)node).Value);
            }
            else if (node is WzStringProperty)
            {
                bw.Write(ds.AddString(((WzStringProperty)node).Value));
            }
            else if (node is WzLuaProperty luaProperty)
            {
                // Lua shares the string node type; without the script id the
                // entry comes up four bytes short and later nodes desync
                // from the fixed twenty byte stride.
                bw.Write(ds.AddString(luaProperty.GetString() ?? string.Empty));
            }
            else if (node is WzVectorProperty)
            {
                Point pNode = ((WzVectorProperty)node).Pos;
                bw.Write(pNode.X);
                bw.Write(pNode.Y);
            }
            else if (node is WzCanvasProperty)
            {
                WzCanvasProperty wzcp = (WzCanvasProperty)node;
                bw.Write(ds.AddCanvas(wzcp));
                bool flag16 = true; // export canvas
                if (flag16)
                {
                    bw.Write((ushort)wzcp.PngProperty.Width);
                    bw.Write((ushort)wzcp.PngProperty.Height);
                }
                else
                {
                    bw.Write(0);
                }
            }
            else if (node is WzBinaryProperty)
            {
                WzBinaryProperty wzmp = (WzBinaryProperty)node;
                byte[] soundBytes = wzmp.GetBytes() ?? Array.Empty<byte>();
                bw.Write(ds.AddBlob(soundBytes));
                bool flag18 = true;
                if (flag18)
                {
                    bw.Write((uint)soundBytes.Length);
                }
                else
                {
                    bw.Write(0);
                }
            }
            else if (node is WzRawDataProperty rawProperty)
            {
                // The NX schema has no raw/video node type. Store the payload
                // in the same blob table the sound nodes use so it survives
                // instead of aborting the whole export.
                byte[] rawBytes = rawProperty.GetBytes(false) ?? Array.Empty<byte>();
                bw.Write(ds.AddBlob(rawBytes));
                bw.Write((uint)rawBytes.Length);
            }
            else if (node is WzVideoProperty videoProperty)
            {
                byte[] videoBytes = videoProperty.GetBytes(false) ?? Array.Empty<byte>();
                bw.Write(ds.AddBlob(videoBytes));
                bw.Write((uint)videoBytes.Length);
            }
            switch (type)
            {
                case 0:
                    bw.Write(0L);
                    break;
                case 3:
                    bw.Write(0);
                    break;
            }
        }

        private sealed class DumpState
        {
            public DumpState()
            {
                Canvases = new List<WzCanvasProperty>();
                Strings = new Dictionary<string, uint>(StringComparer.Ordinal) { { "", 0 } };
                MP3s = new List<Func<byte[]>>();
                UOLs = new Dictionary<WzUOLProperty, Action<BinaryWriter, byte[]>>();
                Nodes = new Dictionary<WzObject, uint>();
            }

            public List<WzCanvasProperty> Canvases { get; }

            public Dictionary<string, uint> Strings { get; }

            public List<Func<byte[]>> MP3s { get; }

            public Dictionary<WzUOLProperty, Action<BinaryWriter, byte[]>> UOLs { get; }

            public Dictionary<WzObject, uint> Nodes { get; }

            public uint AddCanvas(WzCanvasProperty node)
            {
                uint ret = (uint)Canvases.Count;
                Canvases.Add(node);
                return ret;
            }

            public uint AddBlob(byte[] data)
            {
                uint ret = (uint)MP3s.Count;
                MP3s.Add(() => data);
                return ret;
            }

            public uint AddString(string str)
            {
                // A newly-created WzFile has an unnamed root directory.  NX
                // already reserves string index 0 for the empty string, so
                // represent that valid root name without passing null to the
                // dictionary comparer.
                str ??= string.Empty;
                if (Strings.TryGetValue(str, out uint existing))
                    return existing;
                uint ret = (uint)Strings.Count;
                Strings.Add(str, ret);
                return ret;
            }

            public void AddNode(WzObject node)
            {
                uint ret = (uint)Nodes.Count;
                Nodes.Add(node, ret);
            }

            public uint GetNodeID(WzObject node)
            {
                return Nodes[node];
            }

            public uint GetNextNodeID()
            {
                return (uint)Nodes.Count;
            }

            public void AddUOL(WzUOLProperty node, long currentPosition)
            {
                UOLs.Add(node, (bw, data) =>
                {
                    bw.BaseStream.Position = currentPosition;
                    bw.Write(data);
                });
            }
        }
    }
}
