
using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using MapleLib.Helpers;
using MapleLib.WzLib.Util;
using Microsoft.Xna.Framework.Graphics;

namespace MapleLib.WzLib.WzProperties
{
    /// <summary>
    /// A property that contains the information for a bitmap
    /// https://docs.microsoft.com/en-us/windows/win32/direct3d9/compressed-texture-resources
    /// http://www.sjbrown.co.uk/2006/01/19/dxt-compression-techniques/
    /// https://en.wikipedia.org/wiki/S3_Texture_Compression
    /// </summary>
    public class WzPngProperty : WzImageProperty
    {
        #region Fields
        private int width, height;
        private WzPngFormat format;
        internal byte[] compressedImageBytes;
        internal Bitmap png;
        internal WzObject parent;
        //internal WzImage imgParent;
        internal bool listWzUsed = false;

        internal WzBinaryReader wzReader;
        internal long offs;
        private readonly long? _blockEnd;
        private readonly object imageLock = new();

        private static void EnsureAvailable(WzBinaryReader reader, long byteCount, string description)
        {
            if (byteCount < 0 || !reader.BaseStream.CanSeek)
                throw new InvalidDataException($"Invalid {description} length.");

            long remaining = reader.BaseStream.Length - reader.BaseStream.Position;
            if (remaining < 0 || byteCount > remaining)
                throw new InvalidDataException($"{description} exceeds the containing stream.");
        }

        private static int ReadPayloadLength(WzBinaryReader reader, string description)
        {
            // The length integer is consumed after the four metadata
            // bytes, so its own window is checked here; a canvas or IMG
            // truncated inside those bytes escaped the image parse as a
            // raw EndOfStreamException from BinaryReader.
            if (!reader.BaseStream.CanSeek || reader.BaseStream.Length - reader.BaseStream.Position < sizeof(int))
                throw new InvalidDataException($"{description} length is truncated.");

            int encodedLength = reader.ReadInt32();
            long payloadLength = (long)encodedLength - 1L;
            if (payloadLength < 0 || payloadLength > MemoryLimits.MAX_WZ_PAYLOAD_BYTES)
                throw new InvalidDataException($"Invalid {description} length: {encodedLength}.");

            return (int)payloadLength;
        }

        internal void ValidateDimensions()
        {
            if (width <= 0 || height <= 0)
                throw new InvalidDataException("PNG dimensions must be positive.");
            if (width > WzPngFormatExtensions.MaxDimension || height > WzPngFormatExtensions.MaxDimension)
                throw new InvalidDataException("PNG dimensions exceed the supported limit.");

            // GDI+ uses at least four bytes per pixel for the formats decoded
            // by this class. The dimension cap makes this multiplication safe.
            long bitmapBytes = (long)width * height * 4L;
            if (bitmapBytes > WzPngFormatExtensions.MaxDecodedSize)
                throw new InvalidDataException("PNG bitmap size exceeds the supported limit.");

            _ = format.GetDecodedSize(width, height);
        }
        #endregion

        #region Inherited Members
        public override void SetValue(object value)
        {
            if (value is Bitmap)
                PNG = (Bitmap)value;
            else compressedImageBytes = (byte[])value;
        }

        public override WzImageProperty DeepClone()
        {
            WzPngProperty clone = new()
            {
                width = this.width,
                height = this.height,
                format = this.format,
                listWzUsed = this.listWzUsed
            };

            // Try to copy compressed bytes directly (most efficient)
            if (compressedImageBytes != null)
            {
                clone.compressedImageBytes = (byte[])compressedImageBytes.Clone();
            }
            else if (wzReader != null)
            {
                // Try to get compressed bytes from reader
                try
                {
                    byte[] bytes = GetCompressedBytes(true);
                    if (bytes != null)
                    {
                        clone.compressedImageBytes = (byte[])bytes.Clone();
                    }
                    else
                    {
                        Debug.WriteLine($"[WzPngProperty.DeepClone] GetCompressedBytes returned null for {width}x{height} {format}");
                    }
                }
                catch (Exception ex)
                {
                    // Fall back to bitmap copy if reader fails
                    Debug.WriteLine($"[WzPngProperty.DeepClone] Reader failed, falling back to bitmap: {ex.Message}");
                    var bmp = GetImage(false);
                    if (bmp != null)
                    {
                        clone.PNG = (Bitmap)bmp.Clone();
                    }
                }
            }
            else if (png != null)
            {
                // Copy existing bitmap - this will re-compress!
                Debug.WriteLine($"[WzPngProperty.DeepClone] No compressed bytes or reader, using bitmap copy for {width}x{height}");
                clone.PNG = (Bitmap)png.Clone();
            }
            else
            {
                Debug.WriteLine($"[WzPngProperty.DeepClone] WARNING: No data available for {width}x{height} {format}");
            }

            return clone;
        }

        public override object WzValue { get { return GetImage(false); } }
        /// <summary>
        /// The parent of the object
        /// </summary>
        public override WzObject Parent { get { return parent; } internal set { parent = value; } }
        /*/// <summary>
        /// The image that this property is contained in
        /// </summary>
        public override WzImage ParentImage { get { return imgParent; } internal set { imgParent = value; } }*/
        /// <summary>
        /// The name of the property
        /// </summary>
        public override string Name { get { return "PNG"; } set { } }
        /// <summary>
        /// The WzPropertyType of the property
        /// </summary>
        public override WzPropertyType PropertyType { get { return WzPropertyType.PNG; } }
        public override void WriteValue(WzBinaryWriter writer)
        {
            throw new NotImplementedException("Cannot write a PngProperty");
        }
        /// <summary>
        /// Disposes the object
        /// </summary>
        public override void Dispose()
        {
            compressedImageBytes = null;
            if (png != null)
            {
                png.Dispose();
                png = null;
            }
            //this.wzReader.Close(); // closes at WzFile
            this.wzReader = null;
        }
        #endregion

        #region Custom Members
        /// <summary>
        /// The width of the bitmap
        /// </summary>
        public int Width { get { return width; } set { width = value; } }
        /// <summary>
        /// The height of the bitmap
        /// </summary>
        public int Height { get { return height; } set { height = value; } }
        /// <summary>
        /// The format of the bitmap
        /// </summary>
        public WzPngFormat Format
        {
            get => format;
            set => format = value;
        }

        public bool ListWzUsed
        {
            get
            {
                lock (imageLock)
                {
                    return listWzUsed;
                }
            }
            set
            {
                lock (imageLock)
                {
                    if (value != listWzUsed)
                    {
                        listWzUsed = value;
                        CompressPng(GetImage(false));
                    }
                }
            }
        }
        /// <summary>
        /// The actual bitmap
        /// </summary>
        public Bitmap PNG
        {
            set
            {
                lock (imageLock)
                {
                    if (png != null && !ReferenceEquals(png, value))
                    {
                        png.Dispose();
                    }

                    CompressPng(value);
                    png = null;
                }
            }
        }

        /// <summary>
        /// Creates a blank WzPngProperty
        /// </summary>
        public WzPngProperty() { }

        /// <summary>
        /// Sets the compressed image bytes directly, along with dimensions and format.
        /// This allows copying image data from one canvas to another without decompression/recompression.
        /// </summary>
        /// <param name="bytes">The compressed image bytes</param>
        /// <param name="width">Image width</param>
        /// <param name="height">Image height</param>
        /// <param name="format">Image format</param>
        public void SetCompressedBytes(byte[] bytes, int width, int height, WzPngFormat format)
        {
            if (bytes == null)
                throw new ArgumentNullException(nameof(bytes));

            // Validate metadata before retaining caller-supplied data so an
            // invalid canvas cannot become a later allocation bomb.
            int previousWidth = this.width;
            int previousHeight = this.height;
            WzPngFormat previousFormat = this.format;
            this.width = width;
            this.height = height;
            this.format = format;
            try
            {
                ValidateDimensions();
            }
            catch
            {
                this.width = previousWidth;
                this.height = previousHeight;
                this.format = previousFormat;
                throw;
            }

            lock (imageLock)
            {
                this.compressedImageBytes = bytes;

                // Clear any cached bitmap since we're replacing the data
                if (this.png != null)
                {
                    this.png.Dispose();
                    this.png = null;
                }

                // Clear reader reference since we now have the data in memory
                this.wzReader = null;
            }
        }

        /// <summary>
        /// Creates a blank WzPngProperty 
        /// </summary>
        /// <param name="reader"></param>
        /// <param name="parseNow"></param>
        internal WzPngProperty(WzBinaryReader reader, bool parseNow, long? blockEnd = null)
        {
            // Keep reader available during eager parse.
            // In ParseEverything mode we decode inside this constructor, before Parent is assigned.
            // list.wz-formatted PNGs require WzKey from reader, so set it upfront.
            this.wzReader = reader;
            _blockEnd = blockEnd;

            // Read compressed bytes
            width = reader.ReadCompressedInt();
            if (blockEnd.HasValue && reader.BaseStream.Position > blockEnd.Value)
            {
                // A width leg spanning the boundary would silently feed
                // the sibling's bytes into the geometry legs below.
                throw new InvalidDataException("WZ PNG width exceeds its declared block.");
            }

            height = reader.ReadCompressedInt();
            if (blockEnd.HasValue && reader.BaseStream.Position > blockEnd.Value)
            {
                // A height leg spanning the boundary would silently feed
                // the sibling's bytes into the format legs below.
                throw new InvalidDataException("WZ PNG height exceeds its declared block.");
            }

            int format1 = reader.ReadCompressedInt();
            int format2 = reader.ReadCompressedInt();
            if (blockEnd.HasValue && reader.BaseStream.Position > blockEnd.Value)
            {
                // A format leg spanning the boundary would silently feed
                // the sibling's bytes into the metadata skip below.
                throw new InvalidDataException("WZ PNG format value exceeds its declared block.");
            }

            // Reconstruct the original format using bit shifting
            long formatValue = (long)format1 + ((long)format2 << 8);

            if (formatValue < int.MinValue || formatValue > int.MaxValue)
                throw new InvalidDataException("PNG format value is invalid.");
            format = (WzPngFormat)formatValue;

            if (blockEnd.HasValue && blockEnd.Value - reader.BaseStream.Position < 4)
            {
                // The metadata window must sit inside the block too, or the
                // skip below walks into the sibling that follows it.
                throw new InvalidDataException("WZ PNG metadata exceeds its declared block.");
            }

            EnsureAvailable(reader, 4, "PNG metadata");
            reader.BaseStream.Position += 4;
            offs = reader.BaseStream.Position;
            int len = ReadPayloadLength(reader, "PNG payload");
            if (blockEnd.HasValue && reader.BaseStream.Position > blockEnd.Value)
            {
                // A length leg spanning the boundary would silently feed the
                // sibling's bytes into the payload below.
                throw new InvalidDataException("WZ PNG payload length exceeds its declared block.");
            }

            // An empty canvas carries no intrinsic dimensions. Newly built
            // nodes write 0x0 with an empty payload, so give that shape the
            // same degenerate 1x1 view a bare canvas gets; a payload still
            // requires real dimensions.
            if (len == 0 && (width <= 0 || height <= 0))
            {
                width = 1;
                height = 1;
            }
            ValidateDimensions();
            EnsureAvailable(reader, 1, "PNG payload marker");
            reader.BaseStream.Position += 1;
            EnsureAvailable(reader, len, "PNG payload");
            if (blockEnd.HasValue)
            {
                // Confined extended-block leg: the payload must end inside the
                // declared canvas block, not spill into the sibling following it.
                long remainingInBlock = blockEnd.Value - reader.BaseStream.Position;
                if (remainingInBlock < 0 || len > remainingInBlock)
                    throw new InvalidDataException($"PNG payload exceeds its declared block: {len} bytes.");
            }

            lock (reader) // lock WzBinaryReader, allowing it to be loaded from multiple threads at once
            {
                if (len > 0)
                {
                    if (parseNow)
                    {
                        if (wzReader == null) // when saving the WZ file to a new encryption
                        {
                            compressedImageBytes = reader.ReadBytes(len);
                        }
                        else // when opening the Wz property
                        {
                            compressedImageBytes = wzReader.ReadBytes(len);
                        }
                        if (compressedImageBytes.Length != len)
                            throw new InvalidDataException("PNG payload is truncated.");
                        ParsePng(true);
                    }
                    else
                        reader.BaseStream.Position += len;
                }
            }
        }
        #endregion

        #region Parsing Methods
        public byte[] GetCompressedBytes(bool saveInMemory)
        {
            lock (imageLock)
            {
                if (compressedImageBytes == null)
                {
                    try
                    {
                        if (wzReader == null)
                            return null;

                        lock (wzReader)// lock WzBinaryReader, allowing it to be loaded from multiple threads at once
                        {
                            long pos = this.wzReader.BaseStream.Position;
                            try
                            {
                                if (offs < 0 || offs > this.wzReader.BaseStream.Length - sizeof(int))
                                    throw new InvalidDataException("PNG payload offset is outside the containing stream.");

                                this.wzReader.BaseStream.Position = offs;
                                int len = ReadPayloadLength(this.wzReader, "PNG payload");
                                EnsureAvailable(this.wzReader, 1, "PNG payload marker");
                                this.wzReader.BaseStream.Position += 1;
                                EnsureAvailable(this.wzReader, len, "PNG payload");
                                if (_blockEnd.HasValue)
                                {
                                    long payloadEnd = this.wzReader.BaseStream.Position + len;
                                    if (payloadEnd > _blockEnd.Value)
                                        throw new InvalidDataException($"PNG payload exceeds its declared block on lazy reload: {len} bytes.");
                                }

                                if (len > 0)
                                {
                                    compressedImageBytes = this.wzReader.ReadBytes(len);
                                    if (compressedImageBytes.Length != len)
                                        throw new InvalidDataException("PNG payload is truncated.");
                                }
                            }
                            finally
                            {
                                this.wzReader.BaseStream.Position = pos;
                            }
                        }
                    }
                    catch (ObjectDisposedException)
                    {
                        // The image was parsed eagerly and its backing reader
                        // closed afterwards; an un-retained payload has no
                        // source anymore, so report it as absent.
                        return null;
                    }

                    if (!saveInMemory)
                    {
                        //were removing the reference to compressedBytes, so a backup for the ret value is needed
                        byte[] returnBytes = compressedImageBytes;
                        compressedImageBytes = null;
                        return returnBytes;
                    }
                }
                return compressedImageBytes;
            }
        }

        /// <summary>
        /// Gets compressed bytes in standard zlib format, converting from listWz format if necessary.
        /// This is used for IMG filesystem extraction to ensure PNG data can be read without
        /// the original WZ encryption key.
        /// </summary>
        /// <param name="saveInMemory">Whether to cache the bytes</param>
        /// <returns>Compressed bytes in standard zlib format</returns>
        public byte[] GetCompressedBytesForExtraction(bool saveInMemory)
        {
            byte[] rawBytes = GetCompressedBytes(saveInMemory);
            if (rawBytes == null || rawBytes.Length < 2)
                return rawBytes;

            // Check if this is listWz format (non-standard zlib header)
            ushort header = (ushort)(rawBytes[0] | (rawBytes[1] << 8));
            bool isListWzFormat = !IsStandardZlibHeader(header);

            if (!isListWzFormat)
                return rawBytes;

            // Convert listWz format to standard zlib format by XOR decrypting
            // and re-compressing the raw pixel data
            // Get the WzKey - prefer wzReader (set during parsing), fall back to ParentImage.reader
            var wzKey = this.wzReader?.WzKey ?? ParentImage?.reader?.WzKey;
            if (wzKey == null)
                return rawBytes; // Return as-is, may fail on read

            try
            {
                byte[] decryptedBytes = new byte[rawBytes.Length];
                int decryptedLength = DecryptListWzBlocks(rawBytes, wzKey, decryptedBytes);
                if (decryptedLength <= 2)
                {
                    return rawBytes;
                }

                int uncompressedSize = GetUncompressedSize();
                byte[] decompressed = new byte[uncompressedSize];
                using (MemoryStream decryptedStream = new MemoryStream(decryptedBytes, 2, decryptedLength - 2, writable: false))
                using (DeflateStream deflate = new DeflateStream(decryptedStream, CompressionMode.Decompress))
                {
                    ReadExactlyAndValidateEnd(deflate, decompressed);
                }

                using (MemoryStream outputStream = new MemoryStream(decompressed.Length))
                {
                    outputStream.WriteByte(0x78);
                    outputStream.WriteByte(0x9C);

                    using (DeflateStream deflateOut = new DeflateStream(outputStream, CompressionLevel.Optimal, leaveOpen: true))
                    {
                        deflateOut.Write(decompressed, 0, decompressed.Length);
                    }

                    return outputStream.ToArray();
                }
            }
            catch
            {
                return rawBytes; // Return original on failure
            }
        }

        /// <summary>
        /// Gets the uncompressed size based on format and dimensions
        /// </summary>
        private int GetUncompressedSize()
        {
            return Format.GetDecodedSize(width, height);
        }

        public Bitmap GetImage(bool saveInMemory)
        {
            lock (imageLock)
            {
                if (png != null)
                {
                    if (saveInMemory)
                    {
                        return png;
                    }

                    return (Bitmap)png.Clone();
                }

                Bitmap decodedBitmap = DecodeBitmap(saveInMemory);
                if (saveInMemory)
                {
                    png = decodedBitmap;
                }

                return decodedBitmap;
            }
        }

        internal static byte[] Decompress(byte[] compressedBuffer, int decompressedSize)
        {
            ArgumentNullException.ThrowIfNull(compressedBuffer);
            if (decompressedSize < 0 || decompressedSize > WzPngFormatExtensions.MaxDecodedSize)
                throw new InvalidDataException("PNG decoded size exceeds the supported limit.");
            if (compressedBuffer.Length < 2)
                throw new InvalidDataException("PNG compressed data is missing its zlib header.");

            using (MemoryStream memStream = new MemoryStream(compressedBuffer, 2, compressedBuffer.Length - 2, writable: false))
            using (DeflateStream zip = new DeflateStream(memStream, CompressionMode.Decompress))
            {
                byte[] buffer = new byte[decompressedSize];
                ReadExactlyAndValidateEnd(zip, buffer);
                return buffer;
            }
        }

        internal static byte[] Compress(byte[] decompressedBuffer)
        {
            using (MemoryStream memStream = new MemoryStream())
            {
                memStream.WriteByte(0x78);
                memStream.WriteByte(0x9C);

                using (DeflateStream zip = new DeflateStream(memStream, CompressionMode.Compress, true))
                {
                    zip.Write(decompressedBuffer, 0, decompressedBuffer.Length);
                }

                return memStream.ToArray();
            }
        }

        public void ParsePng(bool saveInMemory, Texture2D texture2d = null)
        {
            lock (imageLock)
            {
                Bitmap decodedBitmap = DecodeBitmap(saveInMemory, texture2d);

                if (saveInMemory)
                {
                    png = decodedBitmap;
                }
                else if (decodedBitmap == null)
                {
                    png = null;
                }
            }
        }

        private Bitmap DecodeBitmap(bool saveInMemory, Texture2D texture2d = null)
        {
            // Validate dimensions before reading/decompressing data or creating
            // the GDI+ bitmap. This keeps malformed metadata from causing a
            // large allocation even when the compressed payload is tiny.
            Bitmap? bmp = null;
            try
            {
                ValidateDimensions();
                byte[] rawBytes = GetRawImage(saveInMemory);
                if (rawBytes == null)
                {
                    return null;
                }
                bmp = new Bitmap(width, height, Format.GetPixelFormat());
                Rectangle rect_ = new(0, 0, width, height);
                byte[] textureBytes = rawBytes;

                switch (Format)
                {
                    case WzPngFormat.Format1:
                        {
                            BitmapData bmpData = bmp.LockBits(rect_, ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);

                            try
                            {
                                PngUtility.DecompressImage_PixelDataBgra4444(rawBytes.AsSpan(), width, height, bmp, bmpData);
                            }
                            finally
                            {
                                bmp.UnlockBits(bmpData);
                            }
                            break;
                        }
                    case WzPngFormat.Format2:
                        {
                            BitmapData bmpData = bmp.LockBits(rect_, ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);

                            try
                            {
                                // A crafted image can decode to more bytes than
                                // the bitmap holds; copy at most one bitmap, not
                                // the whole payload, or the native heap after the
                                // GDI buffer gets overwritten.
                                int copyBytes = Math.Min(rawBytes.Length, checked(width * height * 4));
                                Marshal.Copy(rawBytes, 0, bmpData.Scan0, copyBytes);
                            }
                            finally
                            {
                                bmp.UnlockBits(bmpData);
                            }
                            break;
                        }
                    case WzPngFormat.Format3:
                        {
                            // New format 黑白缩略图
                            // thank you Elem8100, http://forum.ragezone.com/f702/wz-png-format-decode-code-1114978/ 
                            // you'll be remembered forever <3 
                            BitmapData bmpData3 = bmp.LockBits(rect_, ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);

                            try
                            {
                                PngUtility.DecompressImageDXT3(rawBytes, width, height, bmpData3); // FullPath = "Map.wz\\Back\\blackHeaven.img\\back\\98"
                            }
                            finally
                            {
                                bmp.UnlockBits(bmpData3);
                            }
                            break;
                        }
                    case WzPngFormat.Format257: // http://forum.ragezone.com/f702/wz-png-format-decode-code-1114978/index2.html#post9053713
                        {
                            BitmapData bmpData = bmp.LockBits(rect_, ImageLockMode.WriteOnly, PixelFormat.Format16bppArgb1555);
                            // "Npc.wz\\2570101.img\\info\\illustration2\\face\\0"

                            try
                            {
                                PngUtility.CopyBmpDataWithStride(rawBytes, bmp.Width * 2, bmpData);
                            }
                            finally
                            {
                                bmp.UnlockBits(bmpData);
                            }
                            break;
                        }
                    case WzPngFormat.Format513: // nexon wizet logo
                        {
                            BitmapData bmpData = bmp.LockBits(rect_, ImageLockMode.WriteOnly, PixelFormat.Format16bppRgb565);

                            try
                            {
                                PngUtility.CopyBmpDataWithStride(rawBytes, bmp.Width * 2, bmpData);
                            }
                            finally
                            {
                                bmp.UnlockBits(bmpData);
                            }
                            break;
                        }
                    case WzPngFormat.Format517:
                        {
                            BitmapData bmpData = bmp.LockBits(rect_, ImageLockMode.WriteOnly, PixelFormat.Format16bppRgb565);

                            try
                            {
                                PngUtility.DecompressImage_PixelDataForm517(rawBytes, width, height, bmp, bmpData); // FullPath = "Map.wz\\Back\\midForest.img\\back\\0"
                            }
                            finally
                            {
                                bmp.UnlockBits(bmpData);
                            }
                            break;
                        }
                    case WzPngFormat.Format1026:
                        {
                            BitmapData bmpData1026 = bmp.LockBits(rect_, ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);

                            try
                            {
                                PngUtility.DecompressImageDXT3(rawBytes, width, height, bmpData1026);
                            }
                            finally
                            {
                                bmp.UnlockBits(bmpData1026);
                            }
                            break;
                        }
                    case WzPngFormat.Format2050: // new
                        {
                            BitmapData bmpData2050 = bmp.LockBits(rect_, ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);

                            try
                            {
                                PngUtility.DecompressImageDXT5(rawBytes, width, height, bmpData2050);
                            }
                            finally
                            {
                                bmp.UnlockBits(bmpData2050);
                            }
                            break;
                        }
                    case WzPngFormat.Format4098:
                        {
                            BitmapData bmpData4098 = bmp.LockBits(rect_, ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                            try
                            {
                                if (texture2d == null)
                                {
                                    PngUtility.DecompressImageBC7(rawBytes, width, height, bmpData4098);
                                }
                                else
                                {
                                    textureBytes = PngUtility.DecompressImageBC7(rawBytes, width, height);
                                    PngUtility.CopyBmpDataWithStride(textureBytes, width * 4, bmpData4098);
                                }
                            }
                            finally
                            {
                                bmp.UnlockBits(bmpData4098);
                            }
                            break;
                        }
                    default:
                        Helpers.ErrorLogger.Log(Helpers.ErrorLevel.MissingFeature, $"Unknown PNG format {Format}");
                        break;
                }
                if (bmp != null)
                {
                    if (texture2d != null)
                    {
                        // The GPU surface layout comes from GetXNASurfaceFormat,
                        // so the uploaded payload must match it byte for byte.
                        // Format 517 stores one RGB565 color per 16x16 block, which
                        // is never a full Bgr565 surface; expand it exactly like the
                        // GDI path does before handing it to SetData.
                        if (Format == WzPngFormat.Format517)
                        {
                            textureBytes = ExpandPixelDataForm517ForUpload(rawBytes, width, height);
                        }

                        Microsoft.Xna.Framework.Rectangle rect = new Microsoft.Xna.Framework.Rectangle(Microsoft.Xna.Framework.Point.Zero,
                            new Microsoft.Xna.Framework.Point(width, height));
                        texture2d.SetData(0, 0, rect, textureBytes, 0, textureBytes.Length);
                    }
                }

                return bmp;
            }
            catch (InvalidDataException)
            {
                bmp?.Dispose();
                return null;
            }
        }

        /// <summary>
        /// Expands a format 517 block payload (one RGB565 color per 16x16
        /// block) into a full Bgr565 surface, matching the layout of GPU
        /// textures created via WzPngFormatExtensions.GetXNASurfaceFormat.
        /// </summary>
        internal static byte[] ExpandPixelDataForm517ForUpload(byte[] payload, int width, int height)
        {
            int blockCountX = (int)(((long)width + 15) / 16);
            int blockCountY = (int)(((long)height + 15) / 16);
            int requiredPayload = checked(blockCountX * blockCountY * 2);
            if (payload == null || payload.Length < requiredPayload)
                throw new InvalidDataException("PNG 517 block payload is truncated.");

            long expandedLength = (long)width * height * 2;
            if (expandedLength > int.MaxValue)
                throw new InvalidDataException("Expanded PNG surface exceeds the supported limit.");
            byte[] expanded = new byte[(int)expandedLength];

            for (int blockY = 0; blockY < blockCountY; blockY++)
            {
                for (int blockX = 0; blockX < blockCountX; blockX++)
                {
                    int payloadOffset = (blockY * blockCountX + blockX) * 2;
                    byte lo = payload[payloadOffset];
                    byte hi = payload[payloadOffset + 1];

                    int startX = blockX * 16;
                    int startY = blockY * 16;
                    int copyWidth = Math.Min(16, width - startX);
                    int copyHeight = Math.Min(16, height - startY);
                    for (int y = 0; y < copyHeight; y++)
                    {
                        int rowStart = (startY + y) * width;
                        for (int x = 0; x < copyWidth; x++)
                        {
                            int pixelIndex = (rowStart + startX + x) * 2;
                            expanded[pixelIndex] = lo;
                            expanded[pixelIndex + 1] = hi;
                        }
                    }
                }
            }

            return expanded;
        }

        /// <summary>
        /// Parses the raw image bytes from WZ
        /// </summary>
        /// <returns></returns>
        internal byte[] GetRawImage(bool saveInMemory)
        {
            ValidateDimensions();
            byte[] rawImageBytes = GetCompressedBytes(saveInMemory);
            if (rawImageBytes == null || rawImageBytes.Length < 2)
            {
                return null;
            }

            ushort header = (ushort)(rawImageBytes[0] | (rawImageBytes[1] << 8));
            listWzUsed = !IsStandardZlibHeader(header);

            byte[] compressedBytes = rawImageBytes;
            int compressedLength = rawImageBytes.Length - 2;
            if (!listWzUsed)
            {
            }
            else
            {
                // Get the WzKey - prefer wzReader (set during parsing), fall back to ParentImage.reader
                var wzKey = this.wzReader?.WzKey ?? ParentImage?.reader?.WzKey;
                if (wzKey == null)
                {
                    // DecodeBitmap contains InvalidDataException as the house
                    // blank-image degrade; a raw Exception here would escape
                    // GetBitmap and kill the tree build or preview leg.
                    throw new InvalidDataException("Cannot decrypt listWz format PNG - no WzKey available. " +
                        $"wzReader={this.wzReader != null}, ParentImage={ParentImage != null}");
                }

                byte[] decryptedBytes = new byte[rawImageBytes.Length];
                int decryptedLength = DecryptListWzBlocks(rawImageBytes, wzKey, decryptedBytes);
                if (decryptedLength <= 2)
                {
                    return null;
                }

                compressedBytes = decryptedBytes;
                compressedLength = decryptedLength - 2;
            }

                MemoryStream compressedStream = new MemoryStream(compressedBytes, 2, compressedLength, writable: false);
                DeflateStream zlib = new DeflateStream(compressedStream, CompressionMode.Decompress);
                int uncompressedSize = 0;
                byte[] decBuf = null;

                switch (Format)
                {
                    case WzPngFormat.Format1: // 0x1
                        {
                            uncompressedSize = Format.GetDecodedSize(width, height);
                            decBuf = new byte[uncompressedSize];
                            break;
                        }
                    case WzPngFormat.Format2: // 0x2
                        {
                            uncompressedSize = Format.GetDecodedSize(width, height);
                            decBuf = new byte[uncompressedSize];
                            break;
                        }
                    case WzPngFormat.Format3: // 0x2 + 1?
                        {
                            // New format 黑白缩略图
                            // thank you Elem8100, http://forum.ragezone.com/f702/wz-png-format-decode-code-1114978/ 
                            // you'll be remembered forever <3 

                            uncompressedSize = Format.GetDecodedSize(width, height);
                            decBuf = new byte[uncompressedSize];
                            break;
                        }
                    case WzPngFormat.Format257: // 0x100 + 1?
                        {
                            // http://forum.ragezone.com/f702/wz-png-format-decode-code-1114978/index2.html#post9053713
                            // "Npc.wz\\2570101.img\\info\\illustration2\\face\\0"

                            uncompressedSize = Format.GetDecodedSize(width, height);
                            decBuf = new byte[uncompressedSize];
                            break;
                        }
                    case WzPngFormat.Format513: // 0x200 nexon wizet logo
                        {
                            uncompressedSize = Format.GetDecodedSize(width, height);
                            decBuf = new byte[uncompressedSize];
                            break;
                        }
                    case WzPngFormat.Format517: // 0x200 + 5
                        {
                            uncompressedSize = Format.GetDecodedSize(width, height);
                            decBuf = new byte[uncompressedSize];
                            break;
                        }
                    case WzPngFormat.Format1026: // 0x400 + 2?
                        {
                            uncompressedSize = Format.GetDecodedSize(width, height);
                            decBuf = new byte[uncompressedSize];
                            break;
                        }
                    case WzPngFormat.Format2050: // 0x800 + 2? new
                        {
                            uncompressedSize = Format.GetDecodedSize(width, height);
                            decBuf = new byte[uncompressedSize];
                            break;
                        }
                    case WzPngFormat.Format4098: // 0x1000 + 2, BC7
                        {
                            uncompressedSize = Format.GetDecodedSize(width, height);
                            decBuf = new byte[uncompressedSize];
                            break;
                        }
                    default:
                        Helpers.ErrorLogger.Log(Helpers.ErrorLevel.MissingFeature, string.Format("Unknown PNG format {0}", Format));
                        break;
                }

                if (decBuf != null)
                {
                    using (zlib)
                    {
                        // https://learn.microsoft.com/en-us/dotnet/api/System.IO.Compression.DeflateStream.Read?view=net-8.0#system-io-compression-deflatestream-read(system-byte()-system-int32-system-int32)
                        // https://learn.microsoft.com/en-us/dotnet/core/compatibility/core-libraries/6.0/partial-byte-reads-in-streams
                        // Some client IMG payloads declare the decoded buffer
                        // size smaller than the bytes emitted by the stream.
                        // Keep the exact-size check for the standalone helper
                        // and encrypted blocks, but consume only the declared
                        // image buffer for the native decoder path.
                        ReadExactlyAndValidateEnd(zlib, decBuf, validateEnd: false);
                        return decBuf;
                    }
                }
            return null;
        }

        private static bool IsStandardZlibHeader(ushort header)
        {
            return header == 0x9C78 || header == 0xDA78 || header == 0x0178 || header == 0x5E78;
        }

        private static void ReadExactlyAndValidateEnd(Stream stream, byte[] buffer, bool validateEnd = true)
        {
            int totalRead = 0;
            while (totalRead < buffer.Length)
            {
                int bytesRead = stream.Read(buffer.AsSpan(totalRead));
                if (bytesRead == 0)
                    throw new InvalidDataException("PNG decompressed data is truncated.");
                totalRead += bytesRead;
            }

            if (validateEnd && stream.ReadByte() != -1)
                throw new InvalidDataException("PNG decompressed data exceeds the expected size.");
        }

        private static int DecryptListWzBlocks(byte[] source, WzMutableKey wzKey, byte[] destination)
        {
            int sourceOffset = 0;
            int destinationOffset = 0;
            while (sourceOffset < source.Length)
            {
                if (source.Length - sourceOffset < sizeof(int))
                {
                    throw new InvalidDataException("Invalid listWz PNG block header.");
                }

                int blockSize = BitConverter.ToInt32(source, sourceOffset);
                sourceOffset += sizeof(int);

                if (blockSize < 0 || blockSize > source.Length - sourceOffset)
                {
                    throw new InvalidDataException("Invalid listWz PNG block size.");
                }
                if (destinationOffset >= destination.Length || blockSize > destination.Length - destinationOffset)
                {
                    throw new InvalidDataException("listWz PNG blocks exceed the decoded image size.");
                }

                wzKey.EnsureKeySize(blockSize);
                ReadOnlySpan<byte> key = wzKey.GetKeySpan();
                ReadOnlySpan<byte> encrypted = source.AsSpan(sourceOffset, blockSize);
                Span<byte> decrypted = destination.AsSpan(destinationOffset, blockSize);
                for (int i = 0; i < blockSize; i++)
                {
                    decrypted[i] = (byte)(encrypted[i] ^ key[i]);
                }

                sourceOffset += blockSize;
                destinationOffset += blockSize;
            }

            return destinationOffset;
        }

        internal void CompressPng(Bitmap bmp)
        {
            PngUtility.ValidateBitmapForCompression(bmp);
            width = bmp.Width;
            height = bmp.Height;

            // Lock the bitmap to access pixel data directly, improving performance over GetPixel
            BitmapData bmpData = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            byte[] pixels;
            try
            {
                int expectedSize = bmp.Width * bmp.Height * 4;
                pixels = new byte[expectedSize];

                // Handle stride properly - copy row by row if stride doesn't match expected width
                if (bmpData.Stride == bmp.Width * 4)
                {
                    // No padding, direct copy
                    Marshal.Copy(bmpData.Scan0, pixels, 0, expectedSize);
                }
                else
                {
                    // Copy row by row to remove stride padding
                    int rowSize = bmp.Width * 4;
                    for (int y = 0; y < bmp.Height; y++)
                    {
                        IntPtr rowPtr = bmpData.Scan0 + y * bmpData.Stride;
                        Marshal.Copy(rowPtr, pixels, y * rowSize, rowSize);
                    }
                }
            }
            finally
            {
                // Ensure the bitmap is unlocked even if an exception occurs
                bmp.UnlockBits(bmpData);
            }

            ////// Automatically detect the suitable format for each image. See UnitTest_WzFile/UnitTest_MapleLib.cs/TestImageSurfaceFormatDetection
            SurfaceFormat suggested_surfaceFormat = ImageFormatDetector.DetermineTextureFormat(pixels, bmp.Width, bmp.Height);
            //Debug.WriteLine(string.Format("Suggested SurfaceFormat: {0}", suggested_surfaceFormat.ToString()));

            ////// Optimise the image size
            // Create an EncoderParameters object to specify the PNG encoder and the desired compression level
            //EncoderParameters encoderParameters = new(1);
            //encoderParameters.Param[0] = new EncoderParameter(Encoder.Compression, (byte) CompressionLevel.Optimal);
            // Get the PNG codec information
            //ImageCodecInfo pngCodec = ImageCodecInfo.GetImageEncoders().First(codec => codec.FormatID == ImageFormat.Png.Guid);
            // Save the compressed image
            /*Bitmap newBitmap;
            using (MemoryStream stream = new MemoryStream())
            {
                bmp.Save(stream, pngCodec, encoderParameters);

                newBitmap = new Bitmap(stream);
            }*/

            (WzPngFormat format, byte[] compressedBytes) = PngUtility.CompressImageToPngFormat(bmp, suggested_surfaceFormat);

            this.Format = format;
            this.compressedImageBytes = Compress(compressedBytes);

            if (listWzUsed)
            {
                using (MemoryStream memStream = new MemoryStream())
                {
                    using (WzBinaryWriter writer = new WzBinaryWriter(memStream, WzTool.GetIvByMapleVersion(WzMapleVersion.GMS)))
                    {
                        writer.Write(2);
                        for (int i = 0; i < 2; i++)
                        {
                            writer.Write((byte)(compressedImageBytes[i] ^ writer.WzKey[i]));
                        }
                        writer.Write(compressedImageBytes.Length - 2);
                        for (int i = 2; i < compressedImageBytes.Length; i++)
                            writer.Write((byte)(compressedImageBytes[i] ^ writer.WzKey[i - 2]));
                        compressedImageBytes = memStream.ToArray();
                    }
                }
            }
        }
        #endregion

        #region Cast Values

        public override Bitmap GetBitmap()
        {
            return GetImage(false);
        }
        #endregion
    }
}
