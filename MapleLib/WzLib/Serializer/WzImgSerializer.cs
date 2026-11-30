using MapleLib.WzLib.Util;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace MapleLib.WzLib.Serializer
{

    /// <summary>
    /// Serialiser for img
    /// </summary>
    public class WzImgSerializer : ProgressingWzSerializer, IWzImageSerializer
    {
        /// <summary>
        /// The IV to use for output. If null, uses the source WZ file's IV.
        /// For IMG filesystem extraction, use BMS IV (all zeroes) for plain/unencrypted output.
        /// </summary>
        private readonly byte[] _outputIv;

        /// <summary>
        /// Creates a serializer that uses the source WZ file's encryption
        /// </summary>
        public WzImgSerializer() : this(null)
        {
        }

        /// <summary>
        /// Creates a serializer with a specific output encryption IV
        /// </summary>
        /// <param name="outputIv">The IV to use for output, or null to use source encryption</param>
        public WzImgSerializer(byte[] outputIv)
        {
            _outputIv = outputIv;
        }

        /// <summary>
        /// Creates a serializer for IMG filesystem extraction (always uses BMS/no encryption)
        /// </summary>
        public static WzImgSerializer CreateForImgExtraction()
        {
            return new WzImgSerializer(WzAESConstant.WZ_BMSCLASSIC);
        }

        private byte[] GetOutputIv(WzImage img)
        {
            if (_outputIv != null)
                return _outputIv;

            if (img == null)
                throw new ArgumentNullException(nameof(img));

            if (img.Parent is WzDirectory dir && dir.WzIv != null)
                return dir.WzIv;

            if (img.WzFileParent?.WzIv != null)
                return img.WzFileParent.WzIv;

            if (img.WzIv != null)
                return img.WzIv;

            return WzAESConstant.WZ_BMSCLASSIC;
        }

        public byte[] SerializeImage(WzImage img)
        {
            total = 1; curr = 0;

            using (MemoryStream stream = new MemoryStream())
            {
                using (WzBinaryWriter wzWriter = new WzBinaryWriter(stream, GetOutputIv(img)))
                {
                    img.SaveImage(wzWriter);
                    byte[] result = stream.ToArray();

                    return result;
                }
            }
        }

        public void SerializeImage(WzImage img, string outPath)
        {
            total = 1; curr = 0;
            if (Path.GetExtension(outPath) != ".img")
            {
                outPath += ".img";
            }

            string temporaryPath = string.Empty;
            try
            {
                using (FileStream stream = MapleLib.Helpers.AtomicFile.CreateStagingStream(outPath, out temporaryPath))
                {
                    byte[] iv = GetOutputIv(img);
                    if (img != null && img.GetType() == typeof(WzImage) && img.Changed &&
                        (img.reader == null || img.parsed) && img.properties != null &&
                        CanStageProperties(img.properties, 0))
                    {
                        using var staging = new WzImgStagingStream(stream);
                        using var wzWriter = new WzImgFileWriter(staging, iv);
                        int previousSize = img.BlockSize;
                        img.SaveImage(wzWriter);
                        int serializedSize = img.BlockSize;
                        // SaveImage commits size only after its writes succeed.
                        // A failed materialization must leave the previous size.
                        img.BlockSize = previousSize;
                        staging.Complete();
                        img.BlockSize = serializedSize;
                    }
                    else
                    {
                        using var wzWriter = new WzImgFileWriter(stream, iv);
                        img.SaveImage(wzWriter);
                    }
                }

                if (File.Exists(outPath))
                {
                    File.Replace(temporaryPath, outPath, destinationBackupFileName: null);
                }
                else
                {
                    File.Move(temporaryPath, outPath);
                }
            }
            catch
            {
                // Preserve the partial image at the requested path when no
                // previous output exists so failures stay diagnosable.
                if (!File.Exists(outPath) && File.Exists(temporaryPath))
                    File.Move(temporaryPath, outPath);

                throw;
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
                    // Cleanup must not mask the serialization result.
                }
            }
        }

        private static bool CanStageProperties(WzPropertyCollection properties, int depth)
        {
            if (depth > 128)
                return false;
            foreach (WzImageProperty property in properties)
            {
                // External property extensions may need their FileStream context.
                if (property == null || property.GetType().Assembly != typeof(WzImageProperty).Assembly)
                    return false;
                WzPropertyCollection children = property.WzProperties;
                if (children != null && !CanStageProperties(children, depth + 1))
                    return false;
            }
            return true;
        }

        public void SerializeDirectory(WzDirectory dir, string outPath)
        {
            total = dir.CountImages();
            curr = 0;

            if (!Directory.Exists(outPath))
                CreateDirSafe(ref outPath);

            if (outPath.Substring(outPath.Length - 1, 1) != @"\")
            {
                outPath += @"\";
            }

            foreach (WzDirectory subdir in dir.WzDirectories)
            {
                SerializeDirectory(subdir, GetBoundOutputPath(outPath, EscapeInvalidFilePathNames(subdir.Name)) + @"\");
            }
            foreach (WzImage img in dir.WzImages)
            {
                SerializeImage(img, GetBoundOutputPath(outPath, EscapeInvalidFilePathNames(img.Name)));
            }
        }

        public void SerializeFile(WzFile f, string outPath)
        {
            SerializeDirectory(f.WzDirectory, outPath);
        }
    }
}
