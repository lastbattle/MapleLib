using System.Collections.Generic;
using System.IO;
using System;
using System.Buffers;
using System.Runtime.InteropServices;
using MapleLib.WzLib.Util;
using MapleLib.WzLib.WzProperties;

namespace MapleLib.WzLib
{
	/// <summary>
	/// A class that parses and contains the data of a wz list file
	/// </summary>
	public static class ListFileParser
	{
        /// <summary>
		/// Parses the List.wz file on the disk
		/// </summary>
		/// <param name="filePath">Path to the wz file</param>
        public static List<string> ParseListFile(string filePath, WzMapleVersion version)
        {
            return ParseListFile(filePath, WzTool.GetIvByMapleVersion(version));
        }

        /// <summary>
		/// Parses the List.wz file on the disk
		/// </summary>
		/// <param name="filePath">Path to the wz file</param>
        private static List<string> ParseListFile(string filePath, byte[] WzIv)
        {
            int fileLength = checked((int)new FileInfo(filePath).Length);
            byte[] fileBuffer = ArrayPool<byte>.Shared.Rent(fileLength);
            char[] charBuffer = ArrayPool<char>.Shared.Rent(64);
            int estimatedEntryCount = Math.Min(fileLength / 48, 65536);
            List<string> listEntries = new List<string>(estimatedEntryCount);
            try
            {
                using (FileStream fileStream = File.OpenRead(filePath))
                    fileStream.ReadExactly(fileBuffer, 0, fileLength);
                using MemoryStream memoryStream = new MemoryStream(fileBuffer, 0, fileLength, writable: false, publiclyVisible: true);
                using WzBinaryReader wzParser = new WzBinaryReader(memoryStream, WzIv);
                while (wzParser.BaseStream.Position < wzParser.BaseStream.Length) {
                    // One to three trailing bytes used to escape as a raw
                    // BinaryReader EndOfStreamException; name the boundary like
                    // every other leg of this loop.
                    if (wzParser.BaseStream.Length - wzParser.BaseStream.Position < sizeof(int))
                        throw new InvalidDataException("List.wz string length is truncated.");
                    int len = wzParser.ReadInt32();
                    if (len < 0)
                        throw new InvalidDataException("List.wz contains a negative string length.");

                    // Each entry contains len UTF-16 code units followed by an
                    // encrypted null terminator.  Validate against the bytes
                    // still present before renting an attacker-controlled array.
                    long remaining = wzParser.BaseStream.Length - wzParser.BaseStream.Position;
                    if (remaining < sizeof(ushort) || (long)len > (remaining - sizeof(ushort)) / sizeof(short))
                        throw new InvalidDataException("List.wz string length exceeds the remaining file data.");

                    if (len > charBuffer.Length)
                    {
                        ArrayPool<char>.Shared.Return(charBuffer);
                        charBuffer = ArrayPool<char>.Shared.Rent(len);
                    }
                    Span<char> strChrs = charBuffer.AsSpan(0, len);
                    if (BitConverter.IsLittleEndian)
                    {
                        wzParser.BaseStream.ReadExactly(MemoryMarshal.AsBytes(strChrs));
                    }
                    else
                    {
                        for (int i = 0; i < len; i++)
                            strChrs[i] = (char)wzParser.ReadInt16();
                    }
                    wzParser.ReadUInt16(); //encrypted null

                    string decryptedStr = wzParser.DecryptString(strChrs);
                    listEntries.Add(decryptedStr);
                }
            }
            finally
            {
                ArrayPool<char>.Shared.Return(charBuffer);
                ArrayPool<byte>.Shared.Return(fileBuffer);
            }
            if (listEntries.Count == 0)
                return listEntries;

            int lastIndex = listEntries.Count - 1;
            string lastEntry = listEntries[lastIndex];
            // A malformed/truncated list can legally decode to an empty final
            // entry.  Keep it as-is instead of slicing at -1.
            if (lastEntry.Length > 0)
                listEntries[lastIndex] = lastEntry.Substring(0, lastEntry.Length - 1) + "g";
            return listEntries;
        }

        public static void SaveToDisk(string path, WzMapleVersion version, List<string> listEntries)
        {
            SaveToDisk(path, WzTool.GetIvByMapleVersion(version), listEntries);
        }

		public static void SaveToDisk(string path, byte[] WzIv, List<string> listEntries)
		{
            string temporaryPath = string.Empty;
            try
            {
                using (WzBinaryWriter wzWriter = new WzBinaryWriter(
                           MapleLib.Helpers.AtomicFile.CreateStagingStream(path, out temporaryPath), WzIv))
                {
                    // BaseStream flushes the writer; capture it before buffering entries.
                    Stream output = wzWriter.BaseStream;

                    for (int i = 0; i < listEntries.Count; i++)
                    {
                        string listEntry = listEntries[i];
                        if (i == listEntries.Count - 1 && listEntry.Length > 0)
                            listEntry = listEntry.Substring(0, listEntry.Length - 1) + "/";

                        wzWriter.Write((int)listEntry.Length);
                        char[] encryptedChars = wzWriter.EncryptString(listEntry + (char)0);
                        if (BitConverter.IsLittleEndian)
                        {
                            output.Write(MemoryMarshal.AsBytes(encryptedChars.AsSpan()));
                        }
                        else
                        {
                            for (int j = 0; j < encryptedChars.Length; j++)
                                wzWriter.Write((short)encryptedChars[j]);
                        }
                    }
                }

                if (File.Exists(path))
                    File.Replace(temporaryPath, path, destinationBackupFileName: null);
                else
                    File.Move(temporaryPath, path);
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
                    // Cleanup must not mask the save result.
                }
            }
		}
    }
}
