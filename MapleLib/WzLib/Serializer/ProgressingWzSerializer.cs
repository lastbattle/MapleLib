using System;
using System.Collections.Generic;
using System.Buffers;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace MapleLib.WzLib.Serializer
{
    public abstract class ProgressingWzSerializer
    {
        protected int total = 0;
        protected int curr = 0;
        public int Total { get { return total; } }
        public int Current { get { return curr; } }

        protected static void CreateDirSafe(ref string path)
        {
            // A bare output name has no directory part, and a root-relative
            // path can trim down to nothing; both need a usable base for the
            // collision loop and CreateDirectory.
            if (path.Length > 0 && path[path.Length - 1] == '\\')
                path = path.Substring(0, path.Length - 1);
            if (path.Length == 0)
                path = ".";

            string basePath = path;
            int curridx = 0;
            while (Directory.Exists(path) || File.Exists(path))
            {
                curridx++;
                path = basePath + curridx;
            }
            Directory.CreateDirectory(path);
        }

        private static readonly SearchValues<char> InvalidPathCharacters = SearchValues.Create(
            (":" + new string(Path.GetInvalidFileNameChars()) + new string(Path.GetInvalidPathChars())).AsSpan());
        /// <summary>
        /// Escapes invalid file name and paths (if nexon uses any illegal character that causes issue during saving)
        /// </summary>
        /// <param name="path"></param>
        public static string EscapeInvalidFilePathNames(string path)
        {
            // A nameless node still needs an output stem; the empty escape
            // below yields "_".
            path ??= string.Empty;

            ReadOnlySpan<char> input = path.AsSpan();
            int invalidIndex = input.IndexOfAny(InvalidPathCharacters);
            string escaped;
            if (invalidIndex < 0)
            {
                escaped = path.Substring(0, input.TrimEnd(" .").Length);
            }
            else
            {
                Span<char> buffer = path.Length <= 256 ? stackalloc char[path.Length] : new char[path.Length];
                int written = 0;
                do
                {
                    input.Slice(0, invalidIndex).CopyTo(buffer.Slice(written));
                    written += invalidIndex;
                    input = input.Slice(invalidIndex + 1);
                    invalidIndex = input.IndexOfAny(InvalidPathCharacters);
                } while (invalidIndex >= 0);

                input.CopyTo(buffer.Slice(written));
                written += input.Length;
                escaped = new string(buffer.Slice(0, written).TrimEnd(" ."));
            }
            if (escaped.Length == 0)
                return "_";

            int dotIndex = escaped.IndexOf('.');
            ReadOnlySpan<char> deviceName = dotIndex < 0 ? escaped.AsSpan() : escaped.AsSpan(0, dotIndex);
            if (deviceName.Equals("CON", StringComparison.OrdinalIgnoreCase) ||
                deviceName.Equals("PRN", StringComparison.OrdinalIgnoreCase) ||
                deviceName.Equals("AUX", StringComparison.OrdinalIgnoreCase) ||
                deviceName.Equals("NUL", StringComparison.OrdinalIgnoreCase) ||
                (deviceName.Length == 4 &&
                 (deviceName.StartsWith("COM", StringComparison.OrdinalIgnoreCase) ||
                  deviceName.StartsWith("LPT", StringComparison.OrdinalIgnoreCase)) &&
                 deviceName[3] is >= '1' and <= '9'))
            {
                escaped = "_" + escaped;
            }

            return escaped;
        }

        /// <summary>
        /// Composes an output path under <paramref name="baseDirectory"/> from
        /// a parser-derived name.  <see cref="EscapeInvalidFilePathNames"/>
        /// strips separators instead of enforcing containment, so the composed
        /// path is canonicalized, verified to stay below the root, and
        /// collapsed to its final segment when it does not.
        /// </summary>
        public static string GetBoundOutputPath(string baseDirectory, string fileName)
        {
            string root = Path.GetFullPath(baseDirectory);
            string candidate = Path.GetFullPath(Path.Combine(root, fileName));
            string rootPrefix = root.EndsWith(Path.DirectorySeparatorChar) ||
                                root.EndsWith(Path.AltDirectorySeparatorChar)
                ? root
                : root + Path.DirectorySeparatorChar;

            if (!candidate.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                return Path.Combine(root, Path.GetFileName(fileName));

            // A reparse point planted at an archive-derived segment silently
            // redirects the write outside the root; the extraction path
            // already refuses such layouts. Rebuild the path without any
            // reparse level, so the export lands beside the real segments
            // instead of inside the link target.
            string? collapsed = CollapseReparseComponents(candidate);
            if (collapsed != null)
                return collapsed;

            return candidate;
        }

        private static string? CollapseReparseComponents(string candidate)
        {
            string? root = Path.GetPathRoot(candidate);
            if (string.IsNullOrEmpty(root))
            {
                return null;
            }

            string remainder = candidate[root.Length..].Trim(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            while (remainder.Length > 0)
            {
                int separatorIndex = remainder.IndexOfAny(
                    new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar });
                string segment = separatorIndex < 0 ? remainder : remainder[..separatorIndex];
                string segmentPath = Path.Combine(root, segment);

                bool isReparse = false;
                if (Directory.Exists(segmentPath) || File.Exists(segmentPath))
                {
                    try
                    {
                        isReparse = (File.GetAttributes(segmentPath) & FileAttributes.ReparsePoint) != 0;
                    }
                    catch (FileNotFoundException)
                    {
                    }
                    catch (DirectoryNotFoundException)
                    {
                    }
                    catch (IOException)
                    {
                        isReparse = true;
                    }
                    catch (UnauthorizedAccessException)
                    {
                        isReparse = true;
                    }
                }

                if (!isReparse)
                {
                    if (separatorIndex < 0)
                    {
                        return null;
                    }

                    root = segmentPath;
                    remainder = remainder[(separatorIndex + 1)..];
                    continue;
                }

                if (separatorIndex < 0)
                {
                    return null;
                }

                string suffix = remainder[(separatorIndex + 1)..];
                return suffix.Length > 0 ? Path.Combine(root, suffix) : null;
            }

            return null;
        }

        internal static bool ContainsReparsePointBelowRoot(string rootPath, string relativePath)
        {
            string currentPath = rootPath;
            string[] segments = relativePath.Split(
                new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
                StringSplitOptions.RemoveEmptyEntries);

            foreach (string segment in segments)
            {
                if (segment == ".")
                    continue;

                // Reject parent segments even when lexical normalization would
                // keep the result below root; otherwise a symlink in an
                // intermediate segment could be traversed before "..".
                if (segment == "..")
                    return true;

                currentPath = Path.Combine(currentPath, segment);
                if (!Directory.Exists(currentPath) && !File.Exists(currentPath))
                    break;

                try
                {
                    if ((File.GetAttributes(currentPath) & FileAttributes.ReparsePoint) != 0)
                        return true;
                }
                catch (FileNotFoundException)
                {
                    break;
                }
                catch (DirectoryNotFoundException)
                {
                    break;
                }
                catch (IOException)
                {
                    return true;
                }
                catch (UnauthorizedAccessException)
                {
                    return true;
                }
            }

            return false;
        }
    }
}
