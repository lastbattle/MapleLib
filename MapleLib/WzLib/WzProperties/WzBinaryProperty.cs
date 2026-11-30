using System.IO;
using System;
using System.Linq;
using MapleLib.WzLib.Util;
using NAudio.Wave;
using MapleLib.Helpers;
using System.Text;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.CompilerServices;
using MapleLib.PacketLib;

namespace MapleLib.WzLib.WzProperties
{
    public enum WzBinaryPropertyType
    {
        Raw, // could be anything.. 
        MP3,
        WAV,
    }

    /// <summary>
    /// A property that contains data for an MP3, WAV, or other binary file
    /// </summary>
    public class WzBinaryProperty : WzExtended
    {
        #region Constants
        private static readonly byte[] _riff_waveHeader = {  // RIFF`(�WAVEfmt �����"V��D¬����datað_(
            0x52, 0x49, 0x46, 0x46, // 'RIFF'
            0x14, 0x60, 0x28, 0x00, // chunk size
            0x57, 0x41, 0x56, 0x45, // 'WAVE' id
            0x66, 0x6D, 0x74, // 'fmt'
            0x20, 0x10, 0x00, 0x00, // chunk size
            0x00, 0x01, // wFormatTag
            0x00, 0x01, // nChannels
            0x00, 0x22, 0x56, 0x00, 0x00, // nSamplesPerSec
            //0x44, 0xAC, 0x00, 0x00, 0x02, // nAvgBytesPerSec
            //0x00, 0x10, // nBlockAlign
            //0x00, 0x64, // cbSize
            //0x61, 0x74, // wValidBitsPerSample
            //0x61, 0xF0, 0x5F, 0x28 // dwChannelMask
        };

        public static readonly byte[] soundHeader = new byte[] {
            0x02,
            0x83, 0xEB, 0x36, 0xE4, 0x4F, 0x52, 0xCE, 0x11, 0x9F, 0x53, 0x00, 0x20, 0xAF, 0x0B, 0xA7, 0x70,
            0x8B, 0xEB, 0x36, 0xE4, 0x4F, 0x52, 0xCE, 0x11, 0x9F, 0x53, 0x00, 0x20, 0xAF, 0x0B, 0xA7, 0x70,
            0x00,
            0x01,
            0x81, 0x9F, 0x58, 0x05, 0x56, 0xC3, 0xCE, 0x11, 0xBF, 0x01, 0x00, 0xAA, 0x00, 0x55, 0x59, 0x5A };
        #endregion

        #region Fields
        internal string name;
        internal byte[] fileBytes = null;
        internal WzObject parent;
        internal int len_ms;
        internal byte[] header;
        //internal WzImage imgParent;
        internal WzBinaryReader wzReader;

        /// <summary>
        /// List.wz, header is encrypted
        /// </summary>
        internal bool headerEncrypted = false;

        internal long offs;
        internal int soundDataLen;
        private long? _blockEnd;

        internal WaveFormat wavFormat;

        private static void EnsurePayloadAvailable(WzBinaryReader reader, int length, string description)
        {
            if (length < 0 || length > MemoryLimits.MAX_WZ_PAYLOAD_BYTES || !reader.BaseStream.CanSeek)
                throw new InvalidDataException($"Invalid {description} length: {length}.");

            long remaining = reader.BaseStream.Length - reader.BaseStream.Position;
            if (remaining < 0 || length > remaining)
                throw new InvalidDataException($"{description} exceeds the containing stream: {length} bytes.");
        }
        #endregion

        #region Inherited Members

        public override WzImageProperty DeepClone()
        {
            WzBinaryProperty clone = new WzBinaryProperty(this);
            return clone;
        }

        public override object WzValue { get { return GetBytes(false); } }

        public override void SetValue(object value)
        {
            return;
        }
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
        public override string Name { get { return name; } set { name = value; } }
        /// <summary>
        /// The WzPropertyType of the property
        /// </summary>
        public override WzPropertyType PropertyType { get { return WzPropertyType.Sound; } }
        public override void WriteValue(WzBinaryWriter writer)
        {
            byte[] data = GetBytesOrEmpty();

            // The reader always consumes the fixed GUID header, one unknown
            // byte and the wave-format length before the payload. A sound whose
            // header is gone (or too short to hold that envelope) still needs
            // those bytes or the reparsed payload is misaligned.
            byte[] headerBytes;
            if (header == null || header.Length < soundHeader.Length + 1)
            {
                // One trailing zero doubles as the unknown byte and the
                // zero-length wave-format field the reader peeks at.
                headerBytes = new byte[soundHeader.Length + 1];
                soundHeader.CopyTo(headerBytes, 0);
            }
            else
            {
                headerBytes = header;
            }

            writer.WriteStringValue("Sound_DX8", WzImage.WzImageHeaderByte_WithoutOffset, WzImage.WzImageHeaderByte_WithOffset);
            writer.Write((byte)0);
            writer.WriteCompressedInt(data.Length);
            writer.WriteCompressedInt(len_ms);
            writer.Write(headerBytes);
            writer.Write(data);
        }
        public override void ExportXml(StreamWriter writer, int level)
        {
            writer.WriteLine(XmlUtil.Indentation(level) + XmlUtil.EmptyNamedTag("WzSound", this.Name));
        }
        /// <summary>
        /// Disposes the object
        /// </summary>
        public override void Dispose()
        {
            name = null;
            fileBytes = null;
        }
        #endregion

        #region Custom Members
        /// <summary>
        /// The data of the audio header
        /// </summary>
        public byte[] Header { get { return header; } set { header = value; } }
        /// <summary>
        /// Length of the audio file in milliseconds
        /// </summary>
        public int Length { get { return len_ms; } set { len_ms = value; } }
        /// <summary>
        /// Frequency of the mp3 file in Hz
        /// </summary>
        public int Frequency
        {
            get { return wavFormat != null ? wavFormat.SampleRate : 0; }
        }
        /// <summary>
        /// Length of the encoded payload in bytes.  Reading this value does
        /// not force a lazy WZ sound payload to be materialized.
        /// </summary>
        public int SoundDataLength => soundDataLen;
        public WaveFormat WavFormat
        {
            get { return wavFormat; }
            private set { }
        }
        public WzBinaryPropertyType SoundType
        {
            get
            {
                return wavFormat?.Encoding switch
                {
                    WaveFormatEncoding.MpegLayer3 => WzBinaryPropertyType.MP3,
                    WaveFormatEncoding.Pcm => WzBinaryPropertyType.WAV,
                    _ => WzBinaryPropertyType.Raw,
                };
            }
        }
        public bool IsWaveFile => SoundType == WzBinaryPropertyType.WAV;
        public string FileExtension => IsWaveFile ? ".wav" : ".mp3";
        /// <summary>
        /// BPS of the mp3 file
        /// </summary>
        //public byte BPS { get { return bps; } set { bps = value; } }
        /// <summary>
        /// Creates a WzSoundProperty with the specified name
        /// </summary>
        /// <param name="name">The name of the property</param>
        /// <param name="reader">The wz reader</param>
        /// <param name="parseNow">Indicating whether to parse the property now</param>
        public WzBinaryProperty(string name, WzBinaryReader reader, bool parseNow, long? blockEnd = null)
        {
            this.name = name;
            wzReader = reader;
            if (blockEnd.HasValue && blockEnd.Value - reader.BaseStream.Position < 1)
            {
                // Confined extended-block leg: the type marker must sit inside
                // the declared block, not on the sibling that follows it.
                throw new InvalidDataException("WZ sound prologue exceeds its declared block.");
            }

            reader.BaseStream.Position++;

            //note - soundDataLen does NOT include the length of the header.
            soundDataLen = reader.ReadCompressedInt();
            if (soundDataLen < 0)
                throw new InvalidDataException($"Invalid sound data length: {soundDataLen}.");
            len_ms = reader.ReadCompressedInt();

            if (blockEnd.HasValue && reader.BaseStream.Position > blockEnd.Value)
            {
                // A length leg spanning the boundary would silently feed the
                // sibling's bytes into the envelope below.
                throw new InvalidDataException("WZ sound prologue lengths exceed their declared block.");
            }

            long headerOff = reader.BaseStream.Position;
            EnsurePayloadAvailable(reader, soundHeader.Length + 2, "Sound header");
            reader.BaseStream.Position += soundHeader.Length; //skip GUIDs
            int wavFormatLen = reader.ReadByte();
            reader.BaseStream.Position = headerOff;

            // ReadBytes truncates silently at end of stream. Pin the whole
            // declared envelope, prologue plus wave-format leg, before the
            // header is assembled from partial reads.
            EnsurePayloadAvailable(reader, soundHeader.Length + 1 + wavFormatLen, "Sound envelope");
            if (blockEnd.HasValue)
            {
                // The wave-format leg must end inside the declared block too,
                // or the header is assembled from the sibling that follows it.
                long envelopeRemaining = blockEnd.Value - reader.BaseStream.Position;
                if (envelopeRemaining < 0 || soundHeader.Length + 1 + wavFormatLen > envelopeRemaining)
                {
                    throw new InvalidDataException($"Sound envelope of {soundHeader.Length + 1 + wavFormatLen} bytes exceeds its declared block.");
                }
            }

            byte[] soundHeaderBytes = reader.ReadBytes(soundHeader.Length);
            byte[] unk1 = reader.ReadBytes(1);
            byte[] waveFormatBytes = reader.ReadBytes(wavFormatLen);

            header = new byte[soundHeaderBytes.Length + unk1.Length + waveFormatBytes.Length];
            soundHeaderBytes.AsSpan().CopyTo(header);
            unk1.AsSpan().CopyTo(header.AsSpan(soundHeaderBytes.Length));
            waveFormatBytes.AsSpan().CopyTo(header.AsSpan(soundHeaderBytes.Length + unk1.Length));

            //Debug.WriteLine(HexTool.ByteArrayToString(soundHeaderBytes));
            //Debug.WriteLine(HexTool.ByteArrayToString(unk1));
            //Debug.WriteLine(HexTool.ByteArrayToString(waveFormatBytes));

            ParseWzSoundPropertyHeader();

            //sound file offs
            this.offs = reader.BaseStream.Position;
            _blockEnd = blockEnd;
            EnsurePayloadAvailable(reader, soundDataLen, "Sound data");
            if (blockEnd.HasValue)
            {
                // Confined extended-block leg: the payload must end inside the
                // declared block, not spill into the sibling following it.
                long remainingInBlock = blockEnd.Value - reader.BaseStream.Position;
                if (remainingInBlock < 0 || soundDataLen > remainingInBlock)
                    throw new InvalidDataException($"Sound data exceeds its declared block: {soundDataLen} bytes.");
            }
            if (parseNow)
            {
                fileBytes = reader.ReadBytes(soundDataLen);
                if (fileBytes.Length != soundDataLen)
                    throw new InvalidDataException("Sound data is truncated.");
            }
            else
                reader.BaseStream.Position += soundDataLen;
        }

        /// <summary>
        /// Creates a WzSoundProperty with the specified name and data from another WzSoundProperty Object
        /// </summary>
        /// <param name="name"></param>
        /// <param name="wavFormat"></param>
        /// <param name="len_ms"></param>
        /// <param name="soundDataLen"></param>
        /// <param name="headerClone"></param>
        /// <param name="data"></param>
        /// <param name="headerEncrypted"></param>
        public WzBinaryProperty(WzBinaryProperty otherProperty)
        {
            this.name = otherProperty.name;
            this.wavFormat = otherProperty.wavFormat;
            this.len_ms = otherProperty.len_ms;
            this.soundDataLen = otherProperty.soundDataLen;
            this.offs = otherProperty.offs;

            if (otherProperty.header == null) // not initialized yet
            {
                otherProperty.ParseWzSoundPropertyHeader();
            }
            // A header that is still null after the parse attempt (missing
            // backing reader) stays null; WriteValue synthesizes the envelope.
            if (otherProperty.header == null)
            {
                this.header = null;
            }
            else
            {
                this.header = new byte[otherProperty.header.Length];
                Array.Copy(otherProperty.header, this.header, otherProperty.header.Length);
            }

            if (otherProperty.fileBytes == null)
                this.fileBytes = otherProperty.GetBytes(false);
            else
            {
                this.fileBytes = new byte[otherProperty.fileBytes.Length];
                Array.Copy(otherProperty.fileBytes, fileBytes, otherProperty.fileBytes.Length);
            }
            this.headerEncrypted = otherProperty.headerEncrypted;
        }

        /// <summary>
        /// Creates a WzSoundProperty with the specified name and data
        /// </summary>
        /// <param name="name"></param>
        /// <param name="len_ms"></param>
        /// <param name="headerClone"></param>
        /// <param name="data"></param>
        public WzBinaryProperty(string name, int len_ms, byte[] headerClone, byte[] data)
        {
            this.name = name;
            this.len_ms = len_ms;

            this.header = new byte[headerClone.Length];
            Array.Copy(headerClone, this.header, headerClone.Length);

            this.fileBytes = new byte[data.Length];
            Array.Copy(data, fileBytes, data.Length);
            soundDataLen = data.Length;

            ParseWzSoundPropertyHeader();
        }

        /// <summary>
        /// Creates a WzSoundProperty with the specified name from a file
        /// </summary>
        /// <param name="name">The name of the property</param>
        /// <param name="file">The path to the sound file</param>
        public WzBinaryProperty(string name, string file)
        {
            this.name = name;
            if (string.Equals(Path.GetExtension(file), ".wav", StringComparison.OrdinalIgnoreCase))
            {
                using WaveFileReader reader = new WaveFileReader(file);
                if (reader.WaveFormat.Encoding != WaveFormatEncoding.Pcm)
                {
                    throw new NotSupportedException($"Only PCM WAV files are supported, but this file uses {reader.WaveFormat.Encoding}.");
                }

                this.wavFormat = reader.WaveFormat;
                this.len_ms = (int)reader.TotalTime.TotalMilliseconds;
                using MemoryStream data = new MemoryStream();
                reader.CopyTo(data);
                this.fileBytes = data.ToArray();
            }
            else
            {
                using Mp3FileReader reader = new Mp3FileReader(file);
                this.wavFormat = reader.Mp3WaveFormat;
                this.len_ms = (int)((double)reader.Length * 1000d / (double)reader.WaveFormat.AverageBytesPerSecond);
                this.fileBytes = File.ReadAllBytes(file);
            }

            this.soundDataLen = this.fileBytes.Length;
            RebuildHeader();
        }

        private void RebuildHeader()
        {
            using (BinaryWriter bw = new BinaryWriter(new MemoryStream()))
            {
                bw.Write(soundHeader);
                byte[] wavHeader = StructToBytes(wavFormat);
                if (headerEncrypted)
                {
                    for (int i = 0; i < wavHeader.Length; i++)
                    {
                        wavHeader[i] ^= this.wzReader.WzKey[i];
                    }
                }
                bw.Write((byte)wavHeader.Length);
                bw.Write(wavHeader, 0, wavHeader.Length);
                header = ((MemoryStream)bw.BaseStream).ToArray();
            }
        }

        private static byte[] StructToBytes<T>(T obj)
        {
            byte[] result = new byte[Marshal.SizeOf(obj)];
            GCHandle handle = GCHandle.Alloc(result, GCHandleType.Pinned);
            try
            {
                Marshal.StructureToPtr(obj, handle.AddrOfPinnedObject(), false);
                return result;
            }
            finally
            {
                handle.Free();
            }
        }

        private static T BytesToStruct<T>(byte[] data) where T : new()
        {
            GCHandle handle = GCHandle.Alloc(data, GCHandleType.Pinned);
            try
            {
                return Marshal.PtrToStructure<T>(handle.AddrOfPinnedObject());
            }
            finally
            {
                handle.Free();
            }
        }

        private static T BytesToStructConstructorless<T>(byte[] data) where T : class
        {
            if (data == null)
                throw new ArgumentNullException(nameof(data));

            int objectSize = Marshal.SizeOf<T>();
            if (data.Length < objectSize)
                throw new ArgumentException($"The byte array must be at least {objectSize} bytes long to contain the entire object.", nameof(data));

            GCHandle handle = GCHandle.Alloc(data, GCHandleType.Pinned);
            try
            {
                T obj = (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
                Marshal.PtrToStructure<T>(handle.AddrOfPinnedObject(), obj);
                return (T)obj;
            }
            finally
            {
                handle.Free();
            }
        }

        private void ParseWzSoundPropertyHeader()
        {
            if (header == null || header.Length < soundHeader.Length + 1)
            {
                // Truncated attacker headers previously produced a negative
                // sized scratch array inside the constructor.
                ErrorLogger.Log(ErrorLevel.MissingFeature, "Sound header is truncated; skipping wave format parse.");
                return;
            }

            byte[] wavHeader = new byte[header.Length - soundHeader.Length - 1];
            Buffer.BlockCopy(header, soundHeader.Length + 1, wavHeader, 0, wavHeader.Length);

            if (wavHeader.Length < Marshal.SizeOf<WaveFormat>())
                return;

            WaveFormat wavFmt = BytesToStruct<WaveFormat>(wavHeader);
            if (Marshal.SizeOf<WaveFormat>() + wavFmt.ExtraSize != wavHeader.Length)
            {
                if (wzReader == null)
                {
                    // Headers built without a backing reader (XML import and
                    // clones) have no WZ key; skip the retry instead of
                    // dereferencing null.
                    ErrorLogger.Log(ErrorLevel.Critical, "parse sound header failed: no key source for encrypted header");
                    return;
                }

                //try decrypt
                for (int i = 0; i < wavHeader.Length; i++)
                {
                    wavHeader[i] ^= this.wzReader.WzKey[i];
                }
                wavFmt = BytesToStruct<WaveFormat>(wavHeader);

                if (Marshal.SizeOf<WaveFormat>() + wavFmt.ExtraSize != wavHeader.Length)
                {
                    ErrorLogger.Log(ErrorLevel.Critical, "parse sound header failed");
                    return;
                }
                // Normalize the stored envelope to its decrypted form.  WriteValue
                // emits the header verbatim, so an encrypted envelope would only
                // re-parse when the repack target reuses the source key; the
                // plaintext form probes clean under every version key.
                wavHeader.AsSpan().CopyTo(header.AsSpan(soundHeader.Length + 1));
                headerEncrypted = true;
            }

            if (!HasPlausiblePlaybackFormat(wavFmt))
            {
                // Playback consumers divide by the average rate and configure
                // native decoders from these fields; keep zeros out here.
                ErrorLogger.Log(ErrorLevel.MissingFeature, "Sound header has a degenerate wave format; skipping playback setup.");
                return;
            }

            // parse to mp3 header
            if (wavFmt.Encoding == WaveFormatEncoding.MpegLayer3 && wavHeader.Length >= Marshal.SizeOf<Mp3WaveFormat>())
            {
                this.wavFormat = BytesToStructConstructorless<Mp3WaveFormat>(wavHeader);
            }
            else if (wavFmt.Encoding == WaveFormatEncoding.Pcm)
            {
                this.wavFormat = wavFmt;
            }
            else
            {
                ErrorLogger.Log(ErrorLevel.MissingFeature, string.Format("Unknown wave encoding {0}", wavFmt.Encoding.ToString()));
            }
        }

        private static bool HasPlausiblePlaybackFormat(WaveFormat format)
        {
            return format != null
                && format.Channels >= 1
                && format.SampleRate >= 1
                && format.BlockAlign >= 1
                && format.AverageBytesPerSecond >= 1;
        }
        #endregion

        #region Parsing Methods
        public byte[] GetBytesForWAVPlayback()
        {
            if (!IsWaveFile)
                throw new InvalidOperationException("Only PCM audio can be converted to a WAV stream.");

            // A lazy payload whose backing reader is gone reports as null;
            // export it as an empty payload instead of aborting.
            byte[] soundBytes = GetBytesOrEmpty();
            using MemoryStream wavStream = new MemoryStream();
            using (WaveFileWriter writer = new WaveFileWriter(wavStream, wavFormat))
            {
                writer.Write(soundBytes, 0, soundBytes.Length);
            }

            return wavStream.ToArray();
        }

        public byte[] GetBytes(bool saveInMemory)
        {
            if (fileBytes != null)
                return fileBytes;

            try
            {
                if (wzReader == null)
                    return null;

                lock (wzReader)
                {
                    long currentPos = wzReader.BaseStream.Position;
                    try
                    {
                        if (offs < 0 || offs > wzReader.BaseStream.Length)
                            throw new InvalidDataException("Sound data offset is outside the containing stream.");

                        wzReader.BaseStream.Position = offs;
                        EnsurePayloadAvailable(wzReader, soundDataLen, "Sound data");
                        if (_blockEnd.HasValue)
                        {
                            long payloadEnd = wzReader.BaseStream.Position + soundDataLen;
                            if (payloadEnd > _blockEnd.Value)
                                throw new InvalidDataException($"Sound data exceeds its declared block on lazy reload: {soundDataLen} bytes.");
                        }
                        fileBytes = wzReader.ReadBytes(soundDataLen);
                        if (fileBytes.Length != soundDataLen)
                            throw new InvalidDataException("Sound data is truncated.");
                    }
                    finally
                    {
                        wzReader.BaseStream.Position = currentPos;
                    }
                }
            }
            catch (ObjectDisposedException)
            {
                // Parsed eagerly with the reader closed afterwards; the
                // payload source no longer exists.
                return null;
            }

            if (saveInMemory)
                return fileBytes;
            else
                        {
                byte[] result = fileBytes;
                fileBytes = null;
                return result;
                    }
        }

        public void SaveToFile(string file)
        {
            MapleLib.Helpers.AtomicFile.WriteAllBytes(file, IsWaveFile ? GetBytesForWAVPlayback() : (GetBytes(false) ?? Array.Empty<byte>()));
        }
        #endregion

        #region Cast Values
        public override byte[] GetBytes()
        {
            return GetBytes(false);
        }

        public override byte[] GetBytesOrEmpty()
        {
            return GetBytes(false) ?? Array.Empty<byte>();
        }
        #endregion
    }
}
