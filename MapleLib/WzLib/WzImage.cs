using System.Collections.Generic;
using System.Buffers;
using System.IO;
using System;
using MapleLib.WzLib.Util;
using MapleLib.WzLib.WzProperties;
using System.Linq;
using System.Threading.Tasks;
using System.Diagnostics;

namespace MapleLib.WzLib
{
    /// <summary>
    /// A .img contained in a wz directory
    /// </summary>
    public class WzImage : WzObject, IPropertyContainer
    {
        //TODO: nest wzproperties in a wzsubproperty inside of WzImage

        /// <summary>
        /// bExistID_0x73
        /// </summary>
        public const int WzImageHeaderByte_WithoutOffset = 0x73;
        /// <summary>
        /// bNewID_0x1b
        /// </summary>
        public const int WzImageHeaderByte_WithOffset = 0x1B;
        /// <summary>
        /// bLuaID_0x01
        /// </summary>
        public const int WzImageHeaderByte_Lua = 0x01;
        /// <summary>
        /// '#Property' text-encoded image header (newer .ms packs)
        /// </summary>
        public const int WzImageHeaderByte_TextEncoded = 0x23;

        #region Fields
        internal bool parsed = false;
        internal bool bIsImageChanged = false;

        internal string name;
        internal int size;
        private int checksum;
        internal long offset = 0;
        internal WzBinaryReader reader; // could be a WzBinaryReader or a WzBinaryConcurrentReader
        private readonly bool ownsReader;
        internal byte[] WzIv;
        internal WzPropertyCollection properties;
        internal WzObject parent;
        internal int blockStart = 0;
        internal long tempFileStart = 0;
        internal long tempFileEnd = 0;
        internal string BackingFilePath { get; set; }

        private bool parseEverything = false;

        /// <summary>
        /// Wz image embedding .lua file.
        /// </summary>
        public bool IsLuaWzImage
        {
            get { return Name.EndsWith(".lua", StringComparison.OrdinalIgnoreCase); } // TODO: find some ways to avoid user from adding a new image with .lua name
        }
        #endregion

        #region Constructors\Destructors
        /// <summary>
        /// Creates a blank WzImage
        /// </summary>
        public WzImage() {

            this.properties = new WzPropertyCollection(this);
        }
        /// <summary>
        /// Creates a WzImage with the given name
        /// </summary>
        /// <param name="name">The name of the image</param>
        public WzImage(string name)
        {
            this.name = name;
            this.Changed = true; // default for new item.

            this.properties = new WzPropertyCollection(this);
        }
        public WzImage(string name, Stream dataStream, WzMapleVersion mapleVersion)
        {
            ArgumentNullException.ThrowIfNull(dataStream);
            if (!dataStream.CanRead || !dataStream.CanSeek)
                throw new ArgumentException("Standalone WZ images require a readable, seekable stream.", nameof(dataStream));
            long remainingLength = dataStream.Length - dataStream.Position;
            if (remainingLength < 0 || remainingLength > int.MaxValue)
                throw new ArgumentOutOfRangeException(nameof(dataStream), "Standalone WZ image data is too large.");

            this.name = name;
            this.WzIv = WzTool.GetIvByMapleVersion(mapleVersion);
            this.reader = new WzBinaryReader(dataStream, WzIv);
            this.ownsReader = true;
            this.offset = dataStream.Position;
            this.blockStart = checked((int)dataStream.Position);
            this.size = (int)remainingLength;

            this.properties = new WzPropertyCollection(this);
        }
        internal WzImage(string name, WzBinaryReader reader)
        {
            this.name = name;
            this.reader = reader;
            this.ownsReader = true;
            this.blockStart = (int)reader.BaseStream.Position;
            this.checksum = 0;

            this.properties = new WzPropertyCollection(this);
        }

        /// <summary>
        /// WzImage Constructor
        /// </summary>
        /// <param name="name"></param>
        /// <param name="reader"></param>
        /// <param name="checksum"></param>
        /// <param name="unk_GMS230"></param>
        internal WzImage(string name, WzBinaryReader reader, int checksum)
        {
            this.name = name;
            this.reader = reader;
            this.ownsReader = false;
            this.blockStart = (int)reader.BaseStream.Position;
            this.checksum = checksum;

            this.properties = new WzPropertyCollection(this);
        }

        public override void Dispose()
        {
            name = null;
            string backingFilePath = BackingFilePath;
            BackingFilePath = null;
            if (properties != null)
            {
                foreach (WzImageProperty prop in properties)
                {
                    prop.Dispose();
                }
                properties.Clear();
                properties = null;
            }
            if (ownsReader && reader != null)
            {
                reader.Dispose();
            }
            reader = null;
            if (backingFilePath != null)
            {
                try
                {
                    File.Delete(backingFilePath);
                }
                catch (IOException)
                {
                    // Best-effort cleanup; the image no longer owns the stream.
                }
            }
        }
        #endregion

        #region Inherited Members
        /// <summary>
		/// The parent of the object
		/// </summary>
		public override WzObject Parent { get { return parent; } internal set { parent = value; } }

        /// <summary>
        /// The name of the image
        /// </summary>
        public override string Name { get { return name; } set { name = value; } }
        public override WzFile WzFileParent { get { return Parent != null ? Parent.WzFileParent : null; } }

        /// <summary>
        /// Is the object parsed
        /// </summary>
        public bool Parsed { get { return parsed; } set { parsed = value; } }

        /// <summary>
        /// Set the property if the image should be fully parsed
        /// </summary>
        public bool ParseEverything { get { return parseEverything; } set { this.parseEverything = value; } } 

        /// <summary>
        /// Was the image changed
        /// </summary>
        public bool Changed { get { return bIsImageChanged; } set { bIsImageChanged = value; } }
        /// <summary>
        /// The size in the wz file of the image
        /// </summary>
        public int BlockSize { get { return size; } set { size = value; } }
        /// <summary>
        /// The checksum of the image
        /// </summary>
        public int Checksum { 
            get { return this.checksum; }
            private set {  } 
        }
        /// <summary>
        /// The offset of the start of this image
        /// </summary>
        public long Offset { get { return offset; } set { offset = value; } }
        public int BlockStart { get { return blockStart; } }
        /// <summary>
        /// The WzObjectType of the image
        /// </summary>
        public override WzObjectType ObjectType
        {
            get
            {
                if (reader != null)
                    if (!parsed)
                        ParseImage();
                return WzObjectType.Image;
            }
        }

        /// <summary>
        /// The properties contained in the image
        /// </summary>
        public WzPropertyCollection WzProperties
        {
            get
            {
                if (reader != null && !parsed)
                {
                    ParseImage();
                }
                return properties;
            }
        }

        public WzImage DeepClone()
        {
            if (reader != null && !parsed) ParseImage();
            WzImage clone = new(name)
            {
                bIsImageChanged = true
            };
            clone.WzProperties.Capacity = properties.Count;
            foreach (WzImageProperty prop in properties)
                // Deep cloning source data must preserve duplicate names.
                // WzPropertyCollection intentionally supports them for
                // malformed/legacy exports, while AddProperty is the strict
                // authoring API and rejects duplicates.
                clone.WzProperties.Add(prop.DeepClone());
            return clone;
        }

        /// <summary>
        /// Gets a wz property by it's name
        /// </summary>
        /// <param name="name">The name of the property</param>
        /// <returns>The wz property with the specified name</returns>
        public new WzImageProperty this[string name]
        {
            get
            {
                if (reader != null) 
                    if (!parsed) 
                        ParseImage();
                
                return properties.FindByName(name);
            }
            set
            {
                if (value != null)
                {
                    value.Name = name;
                    AddProperty(value);
                }
            }
        }
        #endregion 

        #region Custom Members
        /// <summary>
		/// Gets a WzImageProperty from a path
		/// </summary>
		/// <param name="path">path to object</param>
		/// <returns>the selected WzImageProperty</returns>
        public WzImageProperty GetFromPath(string path)
        {
            if (reader != null) if (!parsed) ParseImage();

            if (string.IsNullOrWhiteSpace(path))
                return null;

            WzImageProperty ret = null;
            WzPropertyCollection currentProperties = properties;
            ReadOnlySpan<char> remainingPath = path.AsSpan();
            bool isFirstSegment = true;
            while (!remainingPath.IsEmpty)
            {
                int separatorIndex = remainingPath.IndexOf('/');
                ReadOnlySpan<char> segment = separatorIndex < 0 ? remainingPath : remainingPath[..separatorIndex];
                remainingPath = separatorIndex < 0 ? default : remainingPath[(separatorIndex + 1)..];
                if (segment.IsEmpty)
                    continue;
                if (isFirstSegment && segment.SequenceEqual(".."))
                    return null;
                isFirstSegment = false;

                ret = null;
                foreach (WzImageProperty property in currentProperties)
                {
                    if (property.Name.AsSpan().SequenceEqual(segment))
                    {
                        ret = property;
                        break;
                    }
                }
                if (ret == null)
                    return null;
                // Only descend when another segment follows. Fetching
                // WzProperties for the final node resolves a UOL target, so a
                // cyclic UOL used to throw even though the path itself was
                // complete.
                if (!remainingPath.IsEmpty)
                {
                    try
                    {
                        currentProperties = ret.WzProperties;
                    }
                    catch (InvalidDataException)
                    {
                        // A cyclic UOL in the middle of the path has no
                        // reachable child view; the whole lookup is unknown.
                        return null;
                    }
                    if (currentProperties == null)
                        return null;
                }
            }

            return ret;
        }

        /// <summary>
        /// Adds a property to the WzImage
        /// </summary>
        /// <param name="prop">Property to add</param>
        public void AddProperty(WzImageProperty prop)
        {
            ArgumentNullException.ThrowIfNull(prop);
            if (this[prop.Name] != null)
            {
                throw new InvalidOperationException(string.Format("Trying to add a WzImageProperty with a name ['{0}'] that is already being used by another property.", prop.Name));
            }
            if (reader != null && !parsed)
            {
                ParseImage();
            }
            properties.Add(prop); // parent is set to 'prop' here
            Changed = true; // Mark image as changed when property is added
        }
        /// <summary>
        /// Add a list of properties to the WzImage
        /// </summary>
        /// <param name="props"></param>
        public void AddProperties(WzPropertyCollection props)
        {
            foreach (WzImageProperty prop in props)
            {
                AddProperty(prop);
            }
        }
        /// <summary>
        /// Removes a property by its child object
        /// </summary>
        /// <param name="name">The name of the property to remove</param>
        public void RemoveProperty(WzImageProperty prop)
        {
            if (reader != null && !parsed)
            {
                if (!properties.Contains(prop))
                    return;
                ParseImage();
            }

            int index = properties.IndexOf(prop);
            if (index < 0)
                return;

            prop.Parent = null;
            properties.RemoveAt(index);
            Changed = true; // Mark image as changed when property is removed
        }

        /// <summary>
        /// Removes a property by name
        /// </summary>
        /// <param name="propertyName"></param>
        public void RemoveProperty(string propertyName)
        {             
            WzImageProperty prop = this[propertyName];
            if (prop != null)
            {
                RemoveProperty(prop);
            }
        }

        public void ClearProperties()
        {
            foreach (WzImageProperty prop in properties)
                prop.Parent = null;
            properties.Clear();
            Changed = true; // Mark image as changed when properties are cleared
        }

        public override void Remove()
        {
            if (Parent is WzDirectory parent)
                parent.RemoveImage(this);
        }
        #endregion

        #region Parsing Methods
        /// <summary>
        /// Calculates and set the image header checksum
        /// </summary>
        /// <param name="memStream"></param>
        internal void CalculateAndSetImageChecksum(byte[] bytes)
        {
            this.checksum = 0;
            foreach (byte b in bytes)
            {
                this.checksum += b;
            }
        }

        internal void CalculateAndSetImageChecksum(Stream stream)
        {
            ArgumentNullException.ThrowIfNull(stream);
            if (!stream.CanRead || !stream.CanSeek)
                throw new ArgumentException("Checksum calculation requires a readable, seekable stream.", nameof(stream));

            long originalPosition = stream.Position;
            byte[] buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
            try
            {
                stream.Position = 0;
                this.checksum = 0;
                int bytesRead;
                while ((bytesRead = stream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    for (int i = 0; i < bytesRead; i++)
                        this.checksum += buffer[i];
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
                stream.Position = originalPosition;
            }
        }

        /// <summary>
        /// Parses the image from the wz filetod
        /// </summary>
        /// <param name="wzReader">The BinaryReader that is currently reading the wz file</param>
        /// <returns>bool Parse status</returns>
        public bool ParseImage(bool forceReadFromData = false)
        {
            if (!forceReadFromData)
            { // only check if parsed or changed if its not false read
                if (Parsed)
                {
                    return true;
                }
                else if (Changed && reader == null)
                {
                    Parsed = true;
                    return true;
                }
            }
            
            if (reader == null)
                throw new InvalidOperationException("Cannot parse a WZ image without a backing reader.");

            ValidateDataBounds();

            lock (reader) // for multi threaded XMLWZ export. 
            {
                // Another caller may have completed parsing while this call was
                // waiting for the shared-reader lock. Re-check the state inside
                // the lock so properties are not appended twice.
                if (!forceReadFromData && Parsed)
                    return true;

                // A reparse replaces, never appends: clear any children left
                // by an earlier parse so a forced re-read cannot duplicate the
                // tree and a retry starts from an empty container.
                properties.Clear();

                long originalPos = reader.BaseStream.Position;
                try
                {
                    reader.BaseStream.Position = offset;

                    if (reader.BaseStream.Length - reader.BaseStream.Position < 1)
                        throw new InvalidDataException("WZ image block is truncated before its type header.");

                    byte b = reader.ReadByte();
                    switch (b)
                    {
                        case 0x1: // .lua
                            {
                                // The leading byte identifies the block, not the
                                // name; byte-imported images routinely arrive
                                // with a provisional name that lacks ".lua".
                                if (size == 0)
                                {
                                    // The marker and payload must fit inside the
                                    // declared block. An empty block cannot own
                                    // the marker, so reading it would consume the
                                    // following sibling's bytes.
                                    throw new InvalidDataException("WZ lua image prologue exceeds its empty declared block.");
                                }
                                WzLuaProperty lua = WzImageProperty.ParseLuaProperty(offset, reader, this, this);
                                properties.Add(lua);
                                parsed = true;
                                return true;
                            }
                        case WzImageHeaderByte_WithoutOffset:
                            {
                                if (size == 0)
                                {
                                    // The signature and version must end inside
                                    // the block. An empty declared block has no
                                    // room for either, so the legs would be read
                                    // from the region that follows it.
                                    throw new InvalidDataException("WZ image prologue exceeds its empty declared block.");
                                }

                                string prop = reader.ReadString();
                                long prologueBlockEnd = offset + size;
                                if (reader.BaseStream.Position > prologueBlockEnd)
                                {
                                    // A signature leg spanning the boundary would
                                    // silently feed the following image's bytes into
                                    // the name check below.
                                    throw new InvalidDataException("WZ image prologue name exceeds its declared block.");
                                }
                                if (reader.BaseStream.Length - reader.BaseStream.Position < sizeof(ushort))
                                    throw new InvalidDataException("WZ image prologue is truncated before the version field.");

                                ushort val = reader.ReadUInt16();
                                if (reader.BaseStream.Position > prologueBlockEnd)
                                {
                                    // A version leg spanning the boundary would
                                    // silently feed the following image's bytes into
                                    // the version field.
                                    throw new InvalidDataException("WZ image prologue version exceeds its declared block.");
                                }
                                if (prop != "Property" || val != 0)
                                    throw new InvalidDataException(
                                        $"WZ image prologue mismatch: name '{prop}', version {val}.");
                                break;
                            }
                        case WzImageHeaderByte_TextEncoded: // '#Property' text image (newer .ms packs)
                            {
                                // The leading marker byte is part of the declared block; the text
                                // body gets the remainder, so a size-exact image cannot swallow
                                // the first byte of the sibling image that follows it.
                                if (size == 0)
                                {
                                    // An empty declared block cannot hold even the marker the
                                    // dispatch consumed; mirror the 0x73 prologue's named rejection.
                                    throw new InvalidDataException("WZ text-image prologue exceeds its empty declared block.");
                                }
                                properties.AddRange(WzTextImageParser.ReadFrom(reader, size - 1));
                                parsed = true;
                                return true;
                            }

                        default:
                            {
                                string error = "[WzImage] New Wz image header found. b = " + b;
                                Helpers.ErrorLogger.Log(Helpers.ErrorLevel.MissingFeature, error);
                                Debug.WriteLine(error);
                                throw new InvalidDataException($"Unknown WZ image header byte 0x{b:X2}.");
                            }
                    }
                    List<WzImageProperty> images = WzImageProperty.ParsePropertyList(offset, reader, this, this);
                    properties.AddRange(images);

                    parsed = true;
                }
                finally
                {
                    reader.BaseStream.Position = originalPos;
                }
            }
            return true;
        }

        private void ValidateDataBounds()
        {
            if (!reader.BaseStream.CanSeek)
                throw new InvalidDataException("WZ image parsing requires a seekable stream.");
            if (offset < 0 || offset > reader.BaseStream.Length)
                throw new InvalidDataException("WZ image offset is outside the containing stream.");
            if (size < 0)
                throw new InvalidDataException("WZ image block size is negative.");
            if (size > 0 && size > reader.BaseStream.Length - offset)
                throw new InvalidDataException("WZ image block exceeds the containing stream.");
        }

        /// <summary>
        /// Marks this WzImage as parsed to avoid loading from file once again
        /// This function will be used exclusively for creating new Data.wz file for now :) 
        /// </summary>
        public void MarkWzImageAsParsed()
        {
            Parsed = true;
        }

        public byte[] DataBlock
        {
            get
            {
                if (reader == null || size <= 0)
                    return null;
                if (size > MemoryLimits.MAX_WZ_PAYLOAD_BYTES)
                    throw new InvalidDataException("WZ image data block exceeds the supported allocation limit.");

                ValidateDataBounds();
                lock (reader)
                {
                    long originalPosition = reader.BaseStream.Position;
                    try
                    {
                        reader.BaseStream.Position = offset;
                        byte[] blockData = new byte[size];
                        reader.BaseStream.ReadExactly(blockData);
                        return blockData;
                    }
                    finally
                    {
                        reader.BaseStream.Position = originalPosition;
                    }
                }
            }
        }

        public void UnparseImage()
        {
            parsed = false;
            this.properties.Clear();
            this.properties = new WzPropertyCollection(this);
        }

        /// <summary>
        /// Writes the WzImage object to the underlying WzBinaryWriter
        /// </summary>
        /// <param name="writer"></param>
        /// <param name="bIsWzUserKeyDefault">Uses the default MapleStory UserKey or a custom key.</param>
        /// <param name="forceReadFromData">Read from data regardless of base data that's changed or not.</param>
        public void SaveImage(WzBinaryWriter writer, bool bIsWzUserKeyDefault = true, bool forceReadFromData = false)
        {
            if (bIsImageChanged || !bIsWzUserKeyDefault || forceReadFromData || reader == null)
            {
                if (reader != null && !parsed)
                {
                    this.ParseEverything = true;
                    ParseImage(forceReadFromData);
                }

                WzSubProperty imgProp = new WzSubProperty();

                long startPos = writer.BaseStream.Position;

                if (WzProperties.Count == 1 && WzProperties[0] is WzLuaProperty luaOnly)
                {
                    // Keep the client's image-level lua form (0x01 <length>
                    // <bytes>); nested containers use the normal list entry.
                    luaOnly.WriteValue(writer);
                }
                else
                {
                    imgProp.AddPropertiesForWzImageDumping(WzProperties);
                    imgProp.WriteValue(writer);
                }

                writer.StringCache.Clear();

                long serializedLength = writer.BaseStream.Position - startPos;
                if ((ulong)serializedLength > int.MaxValue)
                    throw new InvalidDataException("Serialized WZ image exceeds the supported length.");

                size = (int)serializedLength;
            }
            else
            {
                // Unchanged images are copied verbatim from their source
                // block. Validate the recorded geometry against the live
                // stream first so a truncated or staged source is rejected at
                // the boundary instead of failing with a partial image
                // already written to the output.
                ValidateDataBounds();

                long pos = reader.BaseStream.Position;
                reader.BaseStream.Position = offset;
                Stream source = reader.BaseStream;
                bool copied = reader.GetType() == typeof(WzBinaryReader) &&
                    source.GetType() == typeof(MemoryStream) &&
                    offset <= source.Length && size >= source.Length - offset &&
                    writer != null && writer.TryWriteRemainingMemoryStream((MemoryStream)source);
                if (!copied)
                    writer.Write(reader.ReadBytes((int)size));

                reader.BaseStream.Position = pos; // reset
            }
        }

        public void ExportXml(StreamWriter writer, bool oneFile, int level)
        {
            if (oneFile)
            {
                writer.WriteLine(XmlUtil.Indentation(level) + XmlUtil.OpenNamedTag("WzImage", this.name, true));
                WzImageProperty.DumpPropertyList(writer, level, WzProperties);
                writer.WriteLine(XmlUtil.Indentation(level) + XmlUtil.CloseTag("WzImage"));
            }
            else
            {
                throw new Exception("Under Construction");
            }
        }
        #endregion

        #region Overrides
        public override string ToString()
        {
            string loggerSuffix = string.Format("WzImage: '{0}' {1}", Name,
                ((WzFileParent != null) ? (", ver. " + Enum.GetName(typeof(WzMapleVersion), WzFileParent.MapleVersion) + ", v" + WzFileParent.Version.ToString()) : ""));

            return loggerSuffix;
        }
        #endregion
    }
}
