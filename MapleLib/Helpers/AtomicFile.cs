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
            string directory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            string temporaryPath = $"{fullPath}.{Guid.NewGuid():N}.tmp";
            try
            {
                using (FileStream stream = new FileStream(
                    temporaryPath,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    bufferSize: 4096,
                    FileOptions.WriteThrough))
                using (StreamWriter writer = new(
                    stream,
                    new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                    4096,
                    leaveOpen: true))
                {
                    writer.Write(contents);
                    writer.Flush();
                    stream.Flush(flushToDisk: true);
                }

                if (File.Exists(fullPath))
                    File.Replace(temporaryPath, fullPath, destinationBackupFileName: null);
                else
                    File.Move(temporaryPath, fullPath);
            }
            finally
            {
                TryDelete(temporaryPath);
            }
        }

        public static void WriteAllBytes(string path, byte[] contents)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(path);
            ArgumentNullException.ThrowIfNull(contents);

            string fullPath = Path.GetFullPath(path);
            string directory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            string temporaryPath = $"{fullPath}.{Guid.NewGuid():N}.tmp";
            try
            {
                using (FileStream stream = new FileStream(
                    temporaryPath,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    bufferSize: 4096,
                    FileOptions.WriteThrough))
                {
                    stream.Write(contents, 0, contents.Length);
                    stream.Flush(flushToDisk: true);
                }

                if (File.Exists(fullPath))
                    File.Replace(temporaryPath, fullPath, destinationBackupFileName: null);
                else
                    File.Move(temporaryPath, fullPath);
            }
            finally
            {
                TryDelete(temporaryPath);
            }
        }

        /// <summary>
        /// Opens the staging stream for a later atomic replace: one
        /// FileMode.CreateNew handle on an unguessable name beside the final
        /// path. A lost naming race retries with a fresh name instead of
        /// truncating the occupant, matching the save and import stagers.
        /// </summary>
        public static FileStream CreateStagingStream(string finalPath, out string temporaryPath)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(finalPath);

            string fullPath = Path.GetFullPath(finalPath);
            string directory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            while (true)
            {
                string candidate = $"{fullPath}.{Guid.NewGuid():N}.tmp";
                FileStream stream;
                try
                {
                    stream = new FileStream(candidate, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
                }
                catch (IOException) when (File.Exists(candidate))
                {
                    continue;
                }

                temporaryPath = candidate;
                return stream;
            }
        }

        private static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch (IOException)
            {
                // Cleanup must not mask the write result.
            }
        }
    }
}
