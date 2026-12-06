#nullable enable

using System;
using System.IO;
using System.Text;

namespace MapleLib.Helpers
{
    internal static class AtomicFile
    {
        public static void WriteAllText(string path, string contents)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(path);
            ArgumentNullException.ThrowIfNull(contents);

            string fullPath = Path.GetFullPath(path);
            string? directory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            using StagingFileStream stream = CreateStagingStream(fullPath, out _);
            using (StreamWriter writer = new(
                stream,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                4096,
                leaveOpen: true))
            {
                writer.Write(contents);
                writer.Flush();
            }
            stream.Commit();
        }

        public static void WriteAllBytes(string path, byte[] contents)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(path);
            ArgumentNullException.ThrowIfNull(contents);

            string fullPath = Path.GetFullPath(path);
            string? directory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            using StagingFileStream stream = CreateStagingStream(fullPath, out _);
            stream.Write(contents, 0, contents.Length);
            stream.Commit();
        }

        /// <summary>
        /// Opens a protected staging stream on an unguessable CreateNew name
        /// beside the final path. Call Commit after all bytes are flushed to
        /// publish the retained inode through its handle. A lost naming race
        /// retries with a fresh name instead of truncating the occupant.
        /// </summary>
        public static StagingFileStream CreateStagingStream(string finalPath, out string temporaryPath)
        {
            return AtomicStagingFile.Create(finalPath, out temporaryPath);
        }
    }
}
