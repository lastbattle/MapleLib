// Nullable annotations are adopted file by file; see docs/safety-contracts.md.
#nullable enable

using System;
using System.Drawing;
using System.IO;
using System.Collections.Generic;
using MapleLib.WzLib.Util;
using MapleLib.WzLib.WzProperties;
using System.Diagnostics;
using MapleLib.PacketLib;
using System.Text;
using MapleLib.MapleCryptoLib;
using System.Threading.Tasks;

namespace MapleLib.WzLib
{
    /// <summary>
    /// An interface for wz img properties
    /// </summary>
    public abstract class WzImageProperty : WzObject
    {
        private const int MaxPropertyCount = 100_000;
        internal const int MaxPropertyNestingDepth = 128;
        private const int MaxLuaPropertyLength = 64 * 1024 * 1024;

        #region Virtual\Abstrcat Members
        public virtual WzPropertyCollection? WzProperties { get { return null; } }

        public virtual new WzImageProperty? this[string name] { get { return null; } set { throw new NotImplementedException(); } }

        public virtual WzImageProperty? GetFromPath(string path)
        {
            return null;
        }

        /// <summary>
        /// Resolves a leading ".." path segment against this property's parent.
        /// The parent of a root-level property is the WzImage itself, which is
        /// not a WzImageProperty, so the former hard cast threw
        /// InvalidCastException on the most common image layout. The ".."
        /// segment is stripped before delegating so parent resolution consumes
        /// it instead of looking up a literal "../name" child.
        /// </summary>
        internal static WzImageProperty? GetFromParentPath(WzObject parent, string path)
        {
            if (parent == null || string.IsNullOrEmpty(path))
                return null;

            int separatorIndex = path.IndexOf('/');
            string remainingPath = separatorIndex < 0 ? string.Empty : path.Substring(separatorIndex + 1);

            switch (parent)
            {
                case WzImageProperty parentProperty:
                    return remainingPath.Length == 0
                        ? parentProperty
                        : parentProperty.GetFromPath(remainingPath);
                case WzImage parentImage:
                    return remainingPath.Length == 0
                        ? null
                        : parentImage.GetFromPath(remainingPath);
                default:
                    return null;
            }
        }

        /// <summary>
        /// Safe child lookup for consumer code: scalar properties have no
        /// child view, and a UOL with a broken or cyclic link reports no
        /// child instead of raising InvalidDataException from the accessors.
        /// </summary>
        public WzImageProperty? GetChildOrDefault(string name)
        {
            try
            {
                return this[name];
            }
            catch (InvalidDataException)
            {
                return null;
            }
        }

        /// <summary>
        /// Child collection with the same tolerance as
        /// GetChildOrDefault(string): non-container properties and
        /// unresolvable links report no children.
        /// </summary>
        public WzPropertyCollection? GetChildrenOrDefault()
        {
            try
            {
                return WzProperties;
            }
            catch (InvalidDataException)
            {
                return null;
            }
        }

        /// <summary>
        /// Payload bytes for export paths. A lazy payload whose backing reader
        /// is gone, and properties without a byte payload, report as empty
        /// instead of null so callers cannot miss the check.
        /// </summary>
        public virtual byte[] GetBytesOrEmpty()
        {
            return Array.Empty<byte>();
        }

        public abstract WzPropertyType PropertyType { get; }

        /// <summary>
        /// The image that this property is contained in
        /// </summary>
        public WzImage? ParentImage
        {
            get
            {
                WzObject parent = Parent;
                while (parent != null)
                {
                    if (parent is WzImage) return (WzImage)parent;
                    else parent = parent.Parent;
                }
                return null;
            }
        }

        public override WzObjectType ObjectType { get { return WzObjectType.Property; } }

        public abstract void WriteValue(WzBinaryWriter writer);

        public abstract WzImageProperty DeepClone();

        public abstract void SetValue(object value);

        public override void Remove()
        {
            // DeepClone detaches a property; removing it again is a no-op
            // rather than a null/cast failure in the delete action.
            if (Parent is IPropertyContainer container)
                container.RemoveProperty(this);
        }

        public virtual void ExportXml(StreamWriter writer, int level)
        {
            writer.WriteLine(XmlUtil.Indentation(level) + XmlUtil.OpenNamedTag(this.PropertyType.ToString(), this.Name, true));
            writer.WriteLine(XmlUtil.Indentation(level) + XmlUtil.CloseTag(this.PropertyType.ToString()));
        }

        public override WzFile? WzFileParent
        {
            get { return ParentImage?.WzFileParent; }
        }
        #endregion

        #region Extended Properties Parsing
        internal static void WritePropertyList(WzBinaryWriter writer, List<WzImageProperty> properties)
        {
            writer.Write((ushort)0);
            writer.WriteCompressedInt(properties.Count);
            foreach (WzImageProperty imgProperty in properties)
            {
                writer.WriteStringValue(imgProperty.Name, 0x00, 0x01);
                if (imgProperty is WzExtended extended)
                    WriteExtendedValue(writer, extended);
                else
                    imgProperty.WriteValue(writer);
            }
        }

        internal static void DumpPropertyList(StreamWriter writer, int level, List<WzImageProperty> properties)
        {
            foreach (WzImageProperty prop in properties)
            {
                prop.ExportXml(writer, level + 1);
            }
        }

        /// <summary>
        /// Parses .lua property
        /// </summary>
        /// <param name="offset"></param>
        /// <param name="reader"></param>
        /// <param name="parent"></param>
        /// <param name="parentImg"></param>
        /// <returns></returns>
        internal static WzLuaProperty ParseLuaProperty(long offset, WzBinaryReader reader, WzObject parent, WzImage parentImg)
        {
            // 28 71 4F EF 1B 65 F9 1F A7 48 8D 11 73 E7 F0 27 55 09 DD 3C 07 32 D7 38 21 57 84 70 C1 79 9A 3F 49 F7 79 03 41 F4 9D B9 1B 5F CF 26 80 3D EC 25 5F 9C 
            // [compressed int] [bytes]
            int length = reader.ReadCompressedInt();
            long remaining = reader.Available();
            if (parentImg.BlockSize > 0)
            {
                long imageEnd = GetImageEnd(reader, parentImg);
                if (reader.BaseStream.Position > imageEnd)
                {
                    // A length leg spanning the boundary would silently feed
                    // the following image's bytes into the payload check below.
                    throw new InvalidDataException("WZ lua length exceeds its declared block.");
                }
                remaining = Math.Min(remaining, imageEnd - reader.BaseStream.Position);
            }

            if (length < 0 || length > MaxLuaPropertyLength || remaining < 0 || length > remaining)
                throw new InvalidDataException($"Invalid Lua property length: {length}.");

            byte[] rawEncBytes = reader.ReadBytes(length);

            WzLuaProperty lua = new WzLuaProperty("Script", rawEncBytes) { Parent = parent };
            return lua;
        }

        internal static WzPropertyCollection ParsePropertyList(long offset, WzBinaryReader reader, WzObject parent, WzImage parentImg)
        {
            long imageEnd = GetImageEnd(reader, parentImg);

            return ParsePropertyList(offset, reader, parent, parentImg, 0, imageEnd);
        }

        private static WzPropertyCollection ParsePropertyList(long offset, WzBinaryReader reader, WzObject parent, WzImage parentImg, int depth, long endOfBlock)
        {
            ValidateNestingDepth(depth);
            EnsureWithinBlock(reader, endOfBlock, "property list");
            int entryCount = reader.ReadCompressedInt();
            if (reader.BaseStream.Position > endOfBlock)
            {
                // A count leg spanning the boundary would silently feed the
                // sibling's bytes into the entry loop below.
                throw new InvalidDataException("WZ property entry count exceeds its declared block.");
            }
            ValidateEntryCount(entryCount, reader, endOfBlock, "property");
            WzPropertyCollection properties = new WzPropertyCollection(parent);
            properties.Capacity = entryCount;
            for (int i = 0; i < entryCount; i++)
            {
                string name = reader.ReadStringBlock(offset);
                if (reader.BaseStream.Position > endOfBlock)
                {
                    // A name leg spanning the boundary would silently feed
                    // the sibling's bytes into the entry header below.
                    throw new InvalidDataException("WZ property name exceeds its declared block.");
                }
                EnsureWithinBlock(reader, endOfBlock, "property type byte", 1);
                byte ptype = reader.ReadByte();
                switch (ptype) // header value
                {
                    case 1: // lua
                        {
                            // A WzLuaProperty starts with this byte in both the
                            // image-level form and a list entry; the container
                            // header is no longer suppressed for a single lua
                            // child, so the entry is a normal list member.
                            EnsureWithinBlock(reader, endOfBlock, "lua length", 1);
                            int luaLength = reader.ReadCompressedInt();
                            long remainingForLua = endOfBlock - reader.BaseStream.Position;
                            if (luaLength < 0 || luaLength > MaxLuaPropertyLength ||
                                remainingForLua < 0 || luaLength > remainingForLua || luaLength > reader.Available())
                                throw new InvalidDataException($"Invalid Lua property length: {luaLength}.");

                            byte[] luaBytes = reader.ReadBytes(luaLength);
                            if (luaBytes.Length != luaLength)
                                throw new InvalidDataException("Lua property data is truncated.");

                            properties.Add(new WzLuaProperty(name, luaBytes) { Parent = parent });
                            break;
                        }
                    case 0:
                        properties.Add(new WzNullProperty(name) { Parent = parent });
                        break;
                    case 11:
                    case 2:
                        EnsureWithinBlock(reader, endOfBlock, "short value", sizeof(short));
                        properties.Add(new WzShortProperty(name, reader.ReadInt16()) { Parent = parent });
                        break;
                    case 3:
                    case 19:
                        int intValue = reader.ReadCompressedInt();
                        if (reader.BaseStream.Position > endOfBlock)
                        {
                            // A wide value leg spanning the boundary would
                            // silently feed the sibling's bytes into the value.
                            throw new InvalidDataException("WZ int value exceeds its declared block.");
                        }
                        properties.Add(new WzIntProperty(name, intValue) { Parent = parent });
                        break;
                    case 20:
                        long longValue = reader.ReadLong();
                        if (reader.BaseStream.Position > endOfBlock)
                        {
                            // A wide value leg spanning the boundary would
                            // silently feed the sibling's bytes into the value.
                            throw new InvalidDataException("WZ long value exceeds its declared block.");
                        }
                        properties.Add(new WzLongProperty(name, longValue) { Parent = parent });
                        break;
                    case 4:
                        EnsureWithinBlock(reader, endOfBlock, "float subtype", 1);
                        byte type = reader.ReadByte();
                        if (type == 0x80)
                        {
                            EnsureWithinBlock(reader, endOfBlock, "float value", sizeof(float));
                            properties.Add(new WzFloatProperty(name, reader.ReadSingle()) { Parent = parent });
                        }
                        else if (type == 0)
                            properties.Add(new WzFloatProperty(name, 0f) { Parent = parent });
                        else
                            throw new InvalidDataException($"Unsupported WZ float subtype: {type}.");
                        break;
                    case 5:
                        EnsureWithinBlock(reader, endOfBlock, "double value", sizeof(double));
                        properties.Add(new WzDoubleProperty(name, reader.ReadDouble()) { Parent = parent });
                        break;
                    case 8:
                        string stringValue = reader.ReadStringBlock(offset);
                        if (reader.BaseStream.Position > endOfBlock)
                        {
                            // A string value leg spanning the boundary would
                            // silently feed the sibling's bytes into the value.
                            throw new InvalidDataException("WZ string value exceeds its declared block.");
                        }
                        properties.Add(new WzStringProperty(name, stringValue) { Parent = parent });
                        break;
                    case 9:
                        EnsureWithinBlock(reader, endOfBlock, "extended property length", sizeof(uint));
                        uint blockLength = reader.ReadUInt32();
                        long remainingInBlock = endOfBlock - reader.BaseStream.Position;
                        if (remainingInBlock < 0 || blockLength > remainingInBlock || blockLength > reader.Available())
                            throw new InvalidDataException($"Extended property block exceeds the containing stream: {blockLength} bytes.");

                        long eob = reader.BaseStream.Position + blockLength;
                        WzImageProperty exProp = ParseExtendedProp(reader, offset, eob, name, parent, parentImg, depth);
                        // Sub-parsers can end past the declared block on real
                        // archives; resync while the overrun stays in the parent.
                        long afterProperty = reader.BaseStream.Position;
                        if (afterProperty > endOfBlock)
                            throw new InvalidDataException($"WZ extended property '{name}' reads {afterProperty - eob} bytes past its declared block (parent end {endOfBlock}).");
                        reader.BaseStream.Position = eob;
                        properties.Add(exProp);
                        break;
                    default:
                        throw new InvalidDataException($"Unknown WZ property type at ParsePropertyList: {ptype}.");
                }
                EnsureWithinBlock(reader, endOfBlock, "property entry");
            }
            return properties;
        }

        internal static WzExtended ParseExtendedProp(WzBinaryReader reader, long offset, long endOfBlock, string name, WzObject parent, WzImage imgParent)
        {
            return ParseExtendedProp(reader, offset, endOfBlock, name, parent, imgParent, 0);
        }

        private static WzExtended ParseExtendedProp(WzBinaryReader reader, long offset, long endOfBlock, string name, WzObject parent, WzImage imgParent, int depth)
        {
            ValidateNestingDepth(depth);
            EnsureWithinBlock(reader, endOfBlock, "extended property", 1);
            switch (reader.ReadByte())
            {
                case 0x01:
                case WzImage.WzImageHeaderByte_WithOffset:
                    EnsureWithinBlock(reader, endOfBlock, "extended property name offset", sizeof(int));
                    return ExtractMore(reader, offset, endOfBlock, name, reader.ReadStringAtOffset(WzBinaryReader.AddOffset(offset, reader.ReadInt32())), parent, imgParent, depth);
                case 0x00:
                case WzImage.WzImageHeaderByte_WithoutOffset:
                    return ExtractMore(reader, offset, endOfBlock, name, "", parent, imgParent, depth);
                default:
                    throw new InvalidDataException("Invalid WZ extended-property header byte.");
            }
        }

        internal static WzExtended ExtractMore(WzBinaryReader reader, long offset, long eob, string name, string iname, WzObject parent, WzImage imgParent)
        {
            return ExtractMore(reader, offset, eob, name, iname, parent, imgParent, 0);
        }

        private static WzExtended ExtractMore(WzBinaryReader reader, long offset, long eob, string name, string iname, WzObject parent, WzImage imgParent, int depth)
        {
            ValidateNestingDepth(depth);
            if (iname == "")
            {
                EnsureWithinBlock(reader, eob, "extended property name", 1);
                iname = reader.ReadString();
                if (reader.BaseStream.Position > eob)
                {
                    // A name leg spanning the boundary would silently feed
                    // the sibling's bytes into the type dispatch below.
                    throw new InvalidDataException("WZ extended property name exceeds its declared block.");
                }
            }
            switch (iname)
            {
                case "Property":
                    {
                        WzSubProperty subProp = new WzSubProperty(name) { Parent = parent };
                        EnsureWithinBlock(reader, eob, "property reserved bytes", 2);
                        reader.BaseStream.Position += 2; // Reserved?
                        subProp.AddProperties(ParsePropertyList(offset, reader, subProp, imgParent, depth + 1, eob));
                        return subProp;
                    }
                case "Canvas":
                    {
                        WzCanvasProperty canvasProp = new WzCanvasProperty(name) { Parent = parent };
                        EnsureWithinBlock(reader, eob, "canvas reserved bytes", 2);
                        reader.BaseStream.Position++;
                        if (reader.ReadByte() == 1)
                        {
                            EnsureWithinBlock(reader, eob, "canvas linked reserved bytes", 2);
                            reader.BaseStream.Position += 2;
                            canvasProp.AddProperties(ParsePropertyList(offset, reader, canvasProp, imgParent, depth + 1, eob));
                        }
                        canvasProp.PngProperty = new WzPngProperty(reader, imgParent.ParseEverything, eob) { Parent = canvasProp };
                        return canvasProp;
                    }
                case "Shape2D#Vector2D":
                    {
                        WzVectorProperty vecProp = new WzVectorProperty(name) { Parent = parent };
                        EnsureWithinBlock(reader, eob, "vector X operand", 1);
                        vecProp.X = new WzIntProperty("X", reader.ReadCompressedInt()) { Parent = vecProp };
                        if (reader.BaseStream.Position > eob)
                        {
                            // An operand escape spanning the boundary would
                            // silently feed the sibling's bytes into the value.
                            throw new InvalidDataException("WZ vector X operand exceeds its declared block.");
                        }
                        EnsureWithinBlock(reader, eob, "vector Y operand", 1);
                        vecProp.Y = new WzIntProperty("Y", reader.ReadCompressedInt()) { Parent = vecProp };
                        if (reader.BaseStream.Position > eob)
                        {
                            throw new InvalidDataException("WZ vector Y operand exceeds its declared block.");
                        }
                        return vecProp;
                    }
                case "Shape2D#Convex2D":
                    {
                        WzConvexProperty convexProp = new WzConvexProperty(name) { Parent = parent };
                        int convexEntryCount = reader.ReadCompressedInt();
                        if (reader.BaseStream.Position > eob)
                        {
                            // A count leg spanning the boundary would silently
                            // feed the sibling's bytes into the entry loop below.
                            throw new InvalidDataException("WZ convex entry count exceeds its declared block.");
                        }
                        ValidateEntryCount(convexEntryCount, reader, eob, "convex");
                        convexProp.WzProperties.Capacity = convexEntryCount;
                        for (int i = 0; i < convexEntryCount; i++)
                        {
                            convexProp.AddProperty(ParseExtendedProp(reader, offset, eob, name, convexProp, imgParent, depth + 1));
                        }
                        return convexProp;
                    }
                case "Sound_DX8":
                    {
                        WzBinaryProperty soundProp = new WzBinaryProperty(name, reader, imgParent.ParseEverything, eob) { Parent = parent };
                        return soundProp;
                    }
                case "UOL":
                    {
                        EnsureWithinBlock(reader, eob, "uol reserved bytes", 2);
                        reader.BaseStream.Position++;
                        switch (reader.ReadByte())
                        {
                            case 0:
                                EnsureWithinBlock(reader, eob, "uol linked path", 1);
                                string linkedPath = reader.ReadString();
                                if (reader.BaseStream.Position > eob)
                                {
                                    // A path leg spanning the boundary would silently
                                    // feed the sibling's bytes into the link value.
                                    throw new InvalidDataException("WZ UOL linked path exceeds its declared block.");
                                }
                                return new WzUOLProperty(name, linkedPath) { Parent = parent };
                            case 1:
                                EnsureWithinBlock(reader, eob, "UOL string offset", sizeof(int));
                                return new WzUOLProperty(name, reader.ReadStringAtOffset(WzBinaryReader.AddOffset(offset, reader.ReadInt32()))) { Parent = parent };
                        }
                        throw new InvalidDataException("Unsupported WZ UOL subtype.");
                    }
                case WzRawDataProperty.RAW_DATA_HEADER:  // GMS v220++
                    {
                        // GMS v255+
                        // UI_000.wz\Login.img\RaceSelect_new\Back0\3\skeleton.skel 
                        // UI_000.wz\Login.img\RaceSelect_new\Back0\16\skeleton.skel
                        // UI_000.wz\Login.img\RaceSelect_new\Back0\1005\Sia.skel
                        EnsureWithinBlock(reader, eob, "raw data type byte", 1);
                        var type = reader.ReadByte();

                        var rawDataProp = new WzRawDataProperty(name, reader, type) { Parent = parent };

                        // type 0: do nothing
                        // type 1: similar to CanvasProperty that has binary data (the PNG) and sub properties (the origin, _hash, etc.)
                        if (type == 1)
                        {
                            EnsureWithinBlock(reader, eob, "raw data link flag", 1);
                            if (reader.ReadByte() == 1)
                            {
                                EnsureWithinBlock(reader, eob, "raw data reserved bytes", 2);
                                reader.BaseStream.Position += 2; // Reserved?
                                rawDataProp.AddProperties(ParsePropertyList(offset, reader, rawDataProp, imgParent, depth + 1, eob));
                            }
                        }

                        // all types: parse the binary data (similar to parse WzPngProperty for WzCanvasProperty)
                        rawDataProp.Parse(imgParent.ParseEverything, eob); // TODO: be able to display this raw data in HaRepacker
                        return rawDataProp;
                    }
                case WzVideoProperty.CANVAS_VIDEO_HEADER: // KMST v1181
                    {
                        WzVideoProperty videoProperty = new WzVideoProperty(name, reader);
                        videoProperty.Parent = parent;
                        EnsureWithinBlock(reader, eob, "video reserved bytes", 2);

                        reader.BaseStream.Position++;
                        if (reader.ReadByte() == 1)
                        {
                            EnsureWithinBlock(reader, eob, "video linked reserved bytes", 2);
                            reader.BaseStream.Position += 2;
                            videoProperty.AddProperties(ParsePropertyList(offset, reader, videoProperty, imgParent, depth + 1, eob));
                        }
                        videoProperty.Parse(imgParent.ParseEverything, eob); // TODO:  be able to display this Canvas#Video in HaRepacker
                        return videoProperty;
                    }
                default:
                    throw new InvalidDataException($"Unknown WZ extended-property type: {iname}.");
            }
        }

        private static void ValidateEntryCount(int entryCount, WzBinaryReader reader, long endOfBlock, string collectionName)
        {
            // Every encoded entry consumes at least two bytes. The hard cap also
            // prevents a very large, otherwise format-plausible file from forcing
            // a disproportionate collection allocation before entries are parsed.
            long remaining = Math.Min(reader.Available(), endOfBlock - reader.BaseStream.Position);
            if (entryCount < 0 || entryCount > MaxPropertyCount || remaining < 0 || entryCount > remaining / 2)
                throw new InvalidDataException($"Invalid {collectionName} entry count: {entryCount}.");
        }

        private static long GetImageEnd(WzBinaryReader reader, WzImage parentImg)
        {
            if (parentImg.BlockSize <= 0)
                return reader.BaseStream.Length;
            if (parentImg.Offset < 0 || parentImg.Offset > reader.BaseStream.Length ||
                parentImg.BlockSize > reader.BaseStream.Length - parentImg.Offset)
                throw new InvalidDataException("WZ image block exceeds the containing stream.");

            return parentImg.Offset + parentImg.BlockSize;
        }

        private static void EnsureWithinBlock(WzBinaryReader reader, long endOfBlock, string description, int requiredBytes = 0)
        {
            long position = reader.BaseStream.Position;
            if (endOfBlock < 0 || endOfBlock > reader.BaseStream.Length ||
                position < 0 || position > endOfBlock || requiredBytes > endOfBlock - position)
                throw new InvalidDataException($"WZ {description} exceeds its declared block.");
        }

        private static void ValidateNestingDepth(int depth)
        {
            if (depth > MaxPropertyNestingDepth)
                throw new InvalidDataException($"WZ property nesting exceeds the supported depth of {MaxPropertyNestingDepth}.");
        }

        internal static void WriteExtendedValue(WzBinaryWriter writer, WzExtended property)
        {
            writer.Write((byte)9);

            long beforePos = writer.BaseStream.Position;
            writer.Write((Int32)0); // Placeholder
            property.WriteValue(writer);

            long serializedLength = writer.BaseStream.Position - beforePos;
            if ((ulong)serializedLength > int.MaxValue)
                throw new InvalidDataException("Serialized WZ extended property exceeds the supported length.");

            int len = (int)serializedLength;
            long newPos = writer.BaseStream.Position;
            writer.BaseStream.Position = beforePos;
            writer.Write(checked(len - 4));
            writer.BaseStream.Position = newPos;
        }
        #endregion

        #region Custom Members
        /// <summary>
        /// Gets the linked WzImageProperty via WzUOLProperty
        /// </summary>
        /// <returns></returns>
        public WzImageProperty GetLinkedWzImageProperty()
        {
            if (this is not WzUOLProperty firstUol)
                return this;

            if (firstUol.LinkValue is not WzImageProperty firstTarget)
                return this;

            if (firstTarget is not WzUOLProperty)
                return firstTarget;

            WzImageProperty thisWzImage = firstTarget;
            HashSet<WzImageProperty> visited = new HashSet<WzImageProperty> { this };
            while (thisWzImage is WzUOLProperty uol)
            {
                if (!visited.Add(thisWzImage))
                {
                    // A cycle is just another broken link for a canvas
                    // resolver; the caller's fallback (usually this node's own
                    // bitmap) is preferable to aborting the whole export.
                    return this;
                }

                if (uol.LinkValue is WzImageProperty newWzImage)
                    thisWzImage = newWzImage;
                else // broken link
                    return this;
            }
            return thisWzImage;
        }
        #endregion
    }
}
