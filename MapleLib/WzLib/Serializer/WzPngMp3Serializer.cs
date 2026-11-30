using MapleLib.WzLib.WzProperties;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace MapleLib.WzLib.Serializer
{
    /// <summary>
    /// Serialiser for PNG and audio files
    /// </summary>
    public class WzPngMp3Serializer : ProgressingWzSerializer, IWzImageSerializer, IWzObjectSerializer
    {
        //List<WzImage> imagesToUnparse = new List<WzImage>();
        private string outPath;

        public void SerializeObject(WzObject obj, string outPath)
        {
            //imagesToUnparse.Clear();
            total = 0; curr = 0;
            this.outPath = outPath;
            if (!Directory.Exists(outPath))
            {
                CreateDirSafe(ref outPath);
            }

            if (outPath.Substring(outPath.Length - 1, 1) != @"\")
                outPath += @"\";

            total = CalculateTotal(obj);
            ExportRecursion(obj, outPath);
            /*foreach (WzImage img in imagesToUnparse)
                img.UnparseImage();
            imagesToUnparse.Clear();*/
        }

        public void SerializeFile(WzFile file, string path)
        {
            SerializeObject(file, path);
        }

        public void SerializeDirectory(WzDirectory file, string path)
        {
            SerializeObject(file, path);
        }

        public void SerializeImage(WzImage file, string path)
        {
            SerializeObject(file, path);
        }

        private int CalculateTotal(WzObject currObj)
        {
            int result = 0;
            if (currObj is WzFile file)
            {
                result += file.WzDirectory.CountImages();
            }
            else if (currObj is WzDirectory directory)
            {
                result += directory.CountImages();
            }
            return result;
        }

        private void ExportRecursion(WzObject currObj, string outPath)
        {
            if (currObj is WzFile wzFile)
            {
                ExportRecursion(wzFile.WzDirectory, outPath);
            }
            else if (currObj is WzDirectory directoryProperty)
            {
                outPath = GetBoundOutputPath(outPath, EscapeInvalidFilePathNames(currObj.Name)) + @"\";
                if (!Directory.Exists(outPath))
                    Directory.CreateDirectory(outPath);

                foreach (WzDirectory subdir in directoryProperty.WzDirectories)
                {
                    ExportRecursion(subdir, outPath);
                }
                foreach (WzImage subimg in directoryProperty.WzImages)
                {
                    ExportRecursion(subimg, outPath);
                }
            }
            else if (currObj is WzCanvasProperty canvasProperty)
            {
                Bitmap? bmp = canvasProperty.GetLinkedWzCanvasBitmap();
                if (bmp == null)
                {
                    // A crafted canvas can reference a broken link and carry
                    // no resolvable bitmap; skip the node instead of faulting
                    // the whole export run.
                    Helpers.ErrorLogger.Log(Helpers.ErrorLevel.IncorrectStructure,
                        $"Canvas '{canvasProperty.FullPath}' has no resolvable bitmap; skipped.");
                    return;
                }

                string path = GetBoundOutputPath(
                    outPath,
                    EscapeInvalidFilePathNames(currObj.Name) + ".png");

                // Encode in memory and publish through the shared staging
                // helper: the final name is replaced atomically only after
                // the encode succeeds, so an occupant of the name (or a
                // hard link pointing at it) is replaced by name instead of
                // being truncated in place.
                using (MemoryStream pngStream = new MemoryStream())
                {
                    bmp.Save(pngStream, ImageFormat.Png);
                    MapleLib.Helpers.AtomicFile.WriteAllBytes(path, pngStream.ToArray());
                }
                //curr++;
            }
            else if (currObj is WzBinaryProperty binProperty)
            {
                string fileName = EscapeInvalidFilePathNames(currObj.Name);
                if (!fileName.EndsWith(binProperty.FileExtension, StringComparison.OrdinalIgnoreCase))
                    fileName += binProperty.FileExtension;
                string path = GetBoundOutputPath(outPath, fileName);

                binProperty.SaveToFile(path);
            }
            else if (currObj is WzImage wzImage)
            {
                outPath = GetBoundOutputPath(outPath, EscapeInvalidFilePathNames(currObj.Name)) + @"\";
                if (!Directory.Exists(outPath))

                    Directory.CreateDirectory(outPath);

                bool parse = wzImage.Parsed || wzImage.Changed;
                if (!parse)
                {
                    wzImage.ParseImage();
                }
                foreach (WzImageProperty subprop in wzImage.WzProperties)
                {
                    ExportRecursion(subprop, outPath);
                }
                if (!parse)
                {
                    wzImage.UnparseImage();
                }
                curr++;
            }
            else if (currObj is IPropertyContainer container)
            {
                // The bound-path helper eats a trailing dot, so the legacy
                // "name." prefix retargeted children into an uncreated
                // "name" directory; bind a real directory like the image leg.
                outPath = GetBoundOutputPath(outPath, EscapeInvalidFilePathNames(currObj.Name)) + @"\";
                if (!Directory.Exists(outPath))
                    Directory.CreateDirectory(outPath);

                foreach (WzImageProperty subprop in container.WzProperties)
                {
                    ExportRecursion(subprop, outPath);
                }
            }
            else if (currObj is WzUOLProperty property)
            {
                WzObject linkValue = property.LinkValue;

                if (linkValue is WzCanvasProperty canvas)
                {
                    ExportRecursion(canvas, outPath);
                }
            }
        }

    }
}
