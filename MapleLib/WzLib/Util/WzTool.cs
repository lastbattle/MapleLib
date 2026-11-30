using System;
using System.Buffers;
using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Numerics;
using System.Runtime.CompilerServices;
using MapleLib.Configuration;
using MapleLib.MapleCryptoLib;
using MapleLib.PacketLib;

namespace MapleLib.WzLib.Util
{
    public class WzTool
    {
        public const int WZ_HEADER = 0x31474B50; // "PKG1" as int representation


        public static Hashtable StringCache = new();

        public static UInt32 RotateLeft(UInt32 x, byte n)
        {
            return BitOperations.RotateLeft(x, n);
        }

        public static UInt32 RotateRight(UInt32 x, byte n)
        {
            return BitOperations.RotateRight(x, n);
        }

        public static int GetCompressedIntLength(int i)
        {
            if (i > 127 || i < -127)
                return 5;
            return 1;
        }

        public static int GetEncodedStringLength(string s)
        {
            if (string.IsNullOrEmpty(s))
                return 1;

            int length = s.Length;

            // WzBinaryWriter widens at U+0080 (its ASCII leg is 7-bit);
            // reserve the same two bytes per char or the layout shifts.
            bool unicode = s.AsSpan().IndexOfAnyInRange((char)(sbyte.MaxValue + 1), char.MaxValue) >= 0;
            int prefixLength = length > (unicode ? 126 : 127) ? 5 : 1;
            int encodedLength = unicode ? length * 2 : length;

            return prefixLength + encodedLength;
        }

        public static int GetWzObjectValueLength(string s, byte type)
        {
            s ??= string.Empty;
            string storeName = type + "_" + s;
            if (s.Length > 4 && StringCache.ContainsKey(storeName))
            {
                return 5;
            }
            else
            {
                StringCache[storeName] = 1;
                return 1 + GetEncodedStringLength(s);
            }
        }

        /// <summary>
        /// Get WZ encryption IV from maple version 
        /// </summary>
        /// <param name="ver"></param>
        /// <param name="fallbackCustomIv">The custom bytes to use as IV</param>
        /// <returns></returns>
        public static byte[] GetIvByMapleVersion(WzMapleVersion ver)
        {
            switch (ver)
            {
                case WzMapleVersion.EMS:
                    return WzAESConstant.WZ_MSEAIV;//?
                case WzMapleVersion.GMS:
                    return WzAESConstant.WZ_GMSIV;
                case WzMapleVersion.CUSTOM: // custom WZ encryption bytes from stored app setting
                    {
                        ConfigurationManager config = new ConfigurationManager();
                        return config.GetCusomWzIVEncryption(); // fallback with BMS
                    }
                case WzMapleVersion.GENERATE: // dont fill anything with GENERATE, it is not supposed to load anything
                    return new byte[4]; 

                case WzMapleVersion.BMS:
                case WzMapleVersion.CLASSIC:
                default:
                    return WzAESConstant.WZ_BMSCLASSIC;
            }
        }

        internal static int GetRecognizedCharacters(string source) {
            int recognized = 0;
            foreach (char c in source)
            {
                if (c >= 0x20 && c <= 0x7E)
                {
                    recognized++;
                }
            }

            return recognized;
        }

        /// <summary>
        /// Attempts to bruteforce the WzKey with a given WZ file
        /// </summary>
        /// <param name="wzPath"></param>
        /// <param name="wzIvKey"></param>
        /// <returns>The probability. Normalized to 100</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool TryBruteforcingWzIVKey(string wzPath, byte[] wzIvKey)
        {
            using (WzFile wzf = new WzFile(wzPath, wzIvKey))
            {
                string parseErrorMessage = string.Empty;
                WzFileParseStatus parseStatus = wzf.ParseMainWzDirectory(true);
                if (parseStatus != WzFileParseStatus.Success)
                {
                    wzf.Dispose();
                    return false;
                }
                if (wzf.WzDirectory.WzImages.Count > 0)
                {
                    string wzDirName = wzf.WzDirectory.WzImages[0].Name;
                    if (wzDirName.EndsWith(".img"))
                    {
                        wzf.Dispose();
                        return true;
                    }
                }
                wzf.Dispose();
            }
            return false;
        }

        private static double GetDecryptionSuccessRate(string wzPath, WzMapleVersion encVersion, ref short? version)
        {
            WzFile wzf;
            if (version == null)
                wzf = new WzFile(wzPath, encVersion);
            else
                wzf = new WzFile(wzPath, (short)version, encVersion);

            WzFileParseStatus parseStatus = wzf.ParseWzFile();
            if (parseStatus != WzFileParseStatus.Success)
            {
                return 0.0d;
            }

            if (version == null) version = wzf.Version;
            int recognizedChars = 0;
            int totalChars = 0;
            foreach (WzDirectory wzdir in wzf.WzDirectory.WzDirectories)
            {
                recognizedChars += GetRecognizedCharacters(wzdir.Name);
                totalChars += wzdir.Name.Length;
            }
            foreach (WzImage wzimg in wzf.WzDirectory.WzImages)
            {
                recognizedChars += GetRecognizedCharacters(wzimg.Name);
                totalChars += wzimg.Name.Length;
            }
            wzf.Dispose();
            return (double)recognizedChars / (double)totalChars;
        }

        public static WzMapleVersion DetectMapleVersion(string wzFilePath, out short fileVersion)
        {
            Hashtable mapleVersionSuccessRates = new Hashtable();
            short? version = null;
            mapleVersionSuccessRates.Add(WzMapleVersion.GMS, GetDecryptionSuccessRate(wzFilePath, WzMapleVersion.GMS, ref version));
            mapleVersionSuccessRates.Add(WzMapleVersion.EMS, GetDecryptionSuccessRate(wzFilePath, WzMapleVersion.EMS, ref version));
            mapleVersionSuccessRates.Add(WzMapleVersion.BMS, GetDecryptionSuccessRate(wzFilePath, WzMapleVersion.BMS, ref version));
            // None of the three probes assigns a version when every parse
            // fails; the cast used to throw before the result could be
            // reported. -1 is the same "unknown" sentinel WzFile uses.
            fileVersion = version ?? -1;
            WzMapleVersion mostSuitableVersion = WzMapleVersion.GMS;
            double maxSuccessRate = 0;

            foreach (DictionaryEntry mapleVersionEntry in mapleVersionSuccessRates)
            {
                if ((double)mapleVersionEntry.Value > maxSuccessRate)
                {
                    mostSuitableVersion = (WzMapleVersion)mapleVersionEntry.Key;
                    maxSuccessRate = (double)mapleVersionEntry.Value;
                }
            }
            if (maxSuccessRate < 0.7 && File.Exists(Path.Combine(Path.GetDirectoryName(wzFilePath), "ZLZ.dll")))
                return WzMapleVersion.GETFROMZLZ;
            else return mostSuitableVersion;
        }

        public static bool IsListFile(string path)
        {
            using FileStream stream = File.OpenRead(path);
            // Files smaller than the signature cannot be list entries; report
            // false so the guarded WZ parse surfaces the real error for the
            // batch entry instead of EndOfStreamException from a blind
            // four-byte read.
            if (stream.Length < sizeof(int))
                return false;

            using BinaryReader reader = new BinaryReader(stream);
            int header = reader.ReadInt32();
            return header != WZ_HEADER;
        }

        /// <summary>
        /// Checks if the input file is Data.wz hotfix file [not to be mistaken for Data.wz for pre v4x!]
        /// </summary>
        /// <param name="path"></param>
        /// <returns></returns>
        public static bool IsDataWzHotfixFile(string path)
        {
            bool result = false;
            using (BinaryReader reader = new BinaryReader(File.OpenRead(path)))
            {
                byte firstByte = reader.ReadByte();

                result = firstByte == WzImage.WzImageHeaderByte_WithoutOffset; // check the first byte. It should be 0x73 that represends a WzImage
            }

            return result;
        }

        private static byte[] Combine(byte[] a, byte[] b)
        {
            byte[] result = new byte[a.Length + b.Length];
            Array.Copy(a, 0, result, 0, a.Length);
            Array.Copy(b, 0, result, a.Length, b.Length);
            return result;
        }
    }
}
