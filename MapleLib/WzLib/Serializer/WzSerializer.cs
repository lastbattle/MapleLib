using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using MapleLib.WzLib.Util;
using MapleLib.WzLib.WzProperties;
using System.IO;
using System.Drawing.Imaging;
using System.Globalization;
using System.Xml;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Text.RegularExpressions;
using System.Text.Json;

namespace MapleLib.WzLib.Serializer
{
    public abstract class WzSerializer : ProgressingWzSerializer
    {
        protected string indent;
        protected string lineBreak;
        public static NumberFormatInfo formattingInfo;
        protected bool bExportBase64Data = false;

        protected static char[] amp = "&amp;".ToCharArray();
        protected static char[] lt = "&lt;".ToCharArray();
        protected static char[] gt = "&gt;".ToCharArray();
        protected static char[] apos = "&apos;".ToCharArray();
        protected static char[] quot = "&quot;".ToCharArray();

        static WzSerializer()
        {
            formattingInfo = new NumberFormatInfo
            {
                NumberDecimalSeparator = ".",
                NumberGroupSeparator = ","
            };
        }

        public WzSerializer(int indentation, LineBreak lineBreakType)
        {
            switch (lineBreakType)
            {
                case LineBreak.None:
                    lineBreak = "";
                    break;
                case LineBreak.Windows:
                    lineBreak = "\r\n";
                    break;
                case LineBreak.Unix:
                    lineBreak = "\n";
                    break;
            }
            indent = new string(' ', indentation);
        }

        /// <summary>
        /// 
        /// </summary>
        /// <param name="tw"></param>
        /// <param name="depth"></param>
        /// <param name="prop"></param>
        /// <param name="exportFilePath"></param>
        protected void WritePropertyToXML(TextWriter tw, string depth, WzImageProperty prop, string exportFilePath)
        {
            if (prop is WzCanvasProperty)
            {
                WzCanvasProperty property3 = (WzCanvasProperty)prop;
                string pngBase64 = null;
                if (bExportBase64Data)
                {
                    using (MemoryStream stream = new MemoryStream())
                    using (Bitmap canvasImage = property3.PngProperty?.GetImage(false))
                    {
                        // An empty or undecodable payload has no bitmap view;
                        // omit basedata rather than faulting the whole export.
                        if (canvasImage != null)
                        {
                            canvasImage.Save(stream, ImageFormat.Png);
                            pngBase64 = EncodeStreamBase64(stream);
                        }
                    }
                }

                tw.Write(depth);
                tw.Write("<canvas name=\"");
                tw.Write(XmlUtil.SanitizeText(property3.Name));
                tw.Write("\" width=\"");
                tw.Write(property3.PngProperty.Width);
                tw.Write("\" height=\"");
                tw.Write(property3.PngProperty.Height);
                if (pngBase64 != null)
                {
                    tw.Write("\" basedata=\"");
                    tw.Write(pngBase64);
                }
                tw.Write("\">");
                tw.Write(lineBreak);
                string newDepth = depth + indent;
                foreach (WzImageProperty property in property3.WzProperties)
                {
                    WritePropertyToXML(tw, newDepth, property, exportFilePath);
                }
                tw.Write(depth + "</canvas>" + lineBreak);
            }
            else if (prop is WzIntProperty)
            {
                WzIntProperty property4 = (WzIntProperty)prop;
                tw.Write(depth);
                tw.Write("<int name=\"");
                tw.Write(XmlUtil.SanitizeText(property4.Name));
                tw.Write("\" value=\"");
                tw.Write(property4.Value);
                tw.Write("\"/>");
                tw.Write(lineBreak);
            }
            else if (prop is WzDoubleProperty)
            {
                WzDoubleProperty property5 = (WzDoubleProperty)prop;
                tw.Write(depth);
                tw.Write("<double name=\"");
                tw.Write(XmlUtil.SanitizeText(property5.Name));
                tw.Write("\" value=\"");
                tw.Write(property5.Value);
                tw.Write("\"/>");
                tw.Write(lineBreak);
            }
            else if (prop is WzNullProperty)
            {
                WzNullProperty property6 = (WzNullProperty)prop;
                tw.Write(depth);
                tw.Write("<null name=\"");
                tw.Write(XmlUtil.SanitizeText(property6.Name));
                tw.Write("\"/>");
                tw.Write(lineBreak);
            }
            else if (prop is WzBinaryProperty)
            {
                WzBinaryProperty property7 = (WzBinaryProperty)prop;
                if (bExportBase64Data)
                {
                    tw.Write(depth);
                    tw.Write("<sound name=\"");
                    tw.Write(XmlUtil.SanitizeText(property7.Name));
                    tw.Write("\" length=\"");
                    tw.Write(property7.Length);
                    tw.Write("\" basehead=\"");
                    // A sound without a recovered header exports as an empty
                    // basehead; the binary writer rebuilds the fixed envelope.
                    tw.Write(Convert.ToBase64String(property7.Header ?? Array.Empty<byte>()));
                    tw.Write("\" basedata=\"");
                    // A lazy payload whose backing reader is gone reports as
                    // null; export it as an empty payload.
                    tw.Write(Convert.ToBase64String(property7.GetBytes(false) ?? Array.Empty<byte>()));
                    tw.Write("\"/>");
                    tw.Write(lineBreak);
                }
                else
                {
                    tw.Write(depth);
                    tw.Write("<sound name=\"");
                    tw.Write(XmlUtil.SanitizeText(property7.Name));
                    tw.Write("\"/>");
                    tw.Write(lineBreak);
                }
            }
            else if (prop is WzStringProperty)
            {
                WzStringProperty property8 = (WzStringProperty)prop;
                string str = XmlUtil.SanitizeText(property8.Value);
                tw.Write(depth);
                tw.Write("<string name=\"");
                tw.Write(XmlUtil.SanitizeText(property8.Name));
                tw.Write("\" value=\"");
                tw.Write(str);
                tw.Write("\"/>");
                tw.Write(lineBreak);
            }
            else if (prop is WzSubProperty)
            {
                WzSubProperty property9 = (WzSubProperty)prop;
                tw.Write(depth);
                tw.Write("<imgdir name=\"");
                tw.Write(XmlUtil.SanitizeText(property9.Name));
                tw.Write("\">");
                tw.Write(lineBreak);
                string newDepth = depth + indent;
                foreach (WzImageProperty property in property9.WzProperties)
                {
                    WritePropertyToXML(tw, newDepth, property, exportFilePath);
                }
                tw.Write(depth);
                tw.Write("</imgdir>");
                tw.Write(lineBreak);
            }
            else if (prop is WzShortProperty)
            {
                WzShortProperty property10 = (WzShortProperty)prop;
                tw.Write(depth);
                tw.Write("<short name=\"");
                tw.Write(XmlUtil.SanitizeText(property10.Name));
                tw.Write("\" value=\"");
                tw.Write(property10.Value);
                tw.Write("\"/>");
                tw.Write(lineBreak);
            }
            else if (prop is WzLongProperty)
            {
                WzLongProperty long_prop = (WzLongProperty)prop;
                tw.Write(depth);
                tw.Write("<long name=\"");
                tw.Write(XmlUtil.SanitizeText(long_prop.Name));
                tw.Write("\" value=\"");
                tw.Write(long_prop.Value);
                tw.Write("\"/>");
                tw.Write(lineBreak);
            }
            else if (prop is WzUOLProperty)
            {
                WzUOLProperty property11 = (WzUOLProperty)prop;
                tw.Write(depth);
                tw.Write("<uol name=\"");
                tw.Write(XmlUtil.SanitizeText(property11.Name));
                tw.Write("\" value=\"");
                tw.Write(XmlUtil.SanitizeText(property11.Value));
                tw.Write("\"/>");
                tw.Write(lineBreak);
            }
            else if (prop is WzVectorProperty)
            {
                WzVectorProperty property12 = (WzVectorProperty)prop;
                tw.Write(depth);
                tw.Write("<vector name=\"");
                tw.Write(XmlUtil.SanitizeText(property12.Name));
                tw.Write("\" x=\"");
                tw.Write(property12.X.Value);
                tw.Write("\" y=\"");
                tw.Write(property12.Y.Value);
                tw.Write("\"/>");
                tw.Write(lineBreak);
            }
            else if (prop is WzFloatProperty)
            {
                WzFloatProperty property13 = (WzFloatProperty)prop;
                string str2 = Convert.ToString(property13.Value, formattingInfo);
                // Only a bare integer takes the ".0" suffix: the default
                // render of extreme magnitudes is exponent form ("1E-08"),
                // and suffixing that yields "1E-08.0", which no float
                // grammar accepts when the dump is reimported.
                bool isBareInteger = !string.IsNullOrEmpty(str2);
                int digitStart = isBareInteger && (str2[0] == '-' || str2[0] == '+') ? 1 : 0;
                if (digitStart >= str2.Length)
                    isBareInteger = false;
                for (int i = digitStart; i < str2.Length && isBareInteger; i++)
                    isBareInteger = char.IsDigit(str2[i]);
                if (isBareInteger)
                    str2 = str2 + ".0";
                tw.Write(depth);
                tw.Write("<float name=\"");
                tw.Write(XmlUtil.SanitizeText(property13.Name));
                tw.Write("\" value=\"");
                tw.Write(str2);
                tw.Write("\"/>");
                tw.Write(lineBreak);
            }
            else if (prop is WzConvexProperty)
            {
                tw.Write(depth);
                tw.Write("<extended name=\"");
                tw.Write(XmlUtil.SanitizeText(prop.Name));
                tw.Write("\">");
                tw.Write(lineBreak);

                WzConvexProperty property14 = (WzConvexProperty)prop;
                string newDepth = depth + indent;
                foreach (WzImageProperty property in property14.WzProperties)
                {
                    WritePropertyToXML(tw, newDepth, property, exportFilePath);
                }
                tw.Write(depth);
                tw.Write("</extended>");
                tw.Write(lineBreak);
            }
            else if (prop is WzLuaProperty propertyLua)
            {
                // A detached clone has no parent; fall back to the property
                // name so the sidecar file still gets a usable stem.
                string parentName = propertyLua.Parent?.Name ?? propertyLua.Name ?? "lua";

                // The sidecar alone is not enough: the XML element is what the
                // importer sees, so the script also travels in the element.
                tw.Write(depth);
                tw.Write("<lua name=\"");
                tw.Write(XmlUtil.SanitizeText(prop.Name));
                tw.Write("\" value=\"");
                tw.Write(XmlUtil.SanitizeText(propertyLua.ToString()));
                tw.Write("\"/>");
                tw.Write(lineBreak);

                tw.Write(depth);
                tw.Write(lineBreak);
                if (bExportBase64Data)
                {

                }
                // Export the standalone script beside the XML. Keep the name
                // to one path component and force its extension so crafted
                // names cannot traverse outside or become executable artifacts.
                string luaDirectory = Path.GetFullPath(Path.GetDirectoryName(exportFilePath) ?? string.Empty);
                string luaFileName = Path.GetFileName(ProgressingWzSerializer.EscapeInvalidFilePathNames(parentName));
                // Siblings under one parent share the parent stem, so the
                // plain parent name alone would make the second sidecar
                // replace the first. Disambiguate with the property name.
                if (CountLuaSiblingsUnderParent(propertyLua) > 1)
                {
                    string propertyStem = Path.GetFileName(ProgressingWzSerializer.EscapeInvalidFilePathNames(propertyLua.Name ?? string.Empty));
                    if (propertyStem.Length > 0)
                        luaFileName = $"{luaFileName}.{propertyStem}";
                }
                if (!luaFileName.EndsWith(".lua", StringComparison.OrdinalIgnoreCase))
                    luaFileName += ".lua";
                string luaPath = Path.Combine(luaDirectory, luaFileName);
                string luaTemporaryPath = string.Empty;
                try
                {
                    using (TextWriter twLua = new StreamWriter(MapleLib.Helpers.AtomicFile.CreateStagingStream(luaPath, out luaTemporaryPath)))
                    {
                        twLua.Write(propertyLua.ToString());
                    }

                    if (File.Exists(luaPath))
                        File.Replace(luaTemporaryPath, luaPath, destinationBackupFileName: null);
                    else
                        File.Move(luaTemporaryPath, luaPath);
                }
                finally
                {
                    try
                    {
                        if (File.Exists(luaTemporaryPath))
                            File.Delete(luaTemporaryPath);
                    }
                    catch (IOException)
                    {
                        // Cleanup must not mask the export result.
                    }
                }
            }
            else if (prop is WzPngProperty propertyPng)
            {
                // A standalone PNG node (not wrapped by a canvas) had no
                // branch here and was silently dropped from the dump.
                tw.Write(depth);
                tw.Write("<png name=\"");
                tw.Write(XmlUtil.SanitizeText(prop.Name));
                tw.Write("\" width=\"");
                tw.Write(propertyPng.Width.ToString(CultureInfo.InvariantCulture));
                tw.Write("\" height=\"");
                tw.Write(propertyPng.Height.ToString(CultureInfo.InvariantCulture));
                tw.Write("\" format=\"");
                tw.Write(((int)propertyPng.Format).ToString(CultureInfo.InvariantCulture));
                if (bExportBase64Data)
                {
                    tw.Write("\" basedata=\"");
                    tw.Write(Convert.ToBase64String(propertyPng.GetCompressedBytesForExtraction(false) ?? Array.Empty<byte>()));
                }
                tw.Write("\"/>");
                tw.Write(lineBreak);
            }
        }

        /// <summary>
        /// Writes WzImageProperty to Json
        /// </summary>
        /// <param name="json"></param>
        /// <param name="depth"></param>
        /// <param name="prop"></param>
        /// <param name="exportFilePath"></param>
        private static int CountLuaSiblingsUnderParent(WzLuaProperty property)
        {
            return property.Parent switch
            {
                WzImage image => image.WzProperties?.OfType<WzLuaProperty>().Count() ?? 0,
                WzImageProperty container => container.WzProperties?.OfType<WzLuaProperty>().Count() ?? 0,
                _ => 0
            };
        }

        protected void WritePropertyToJsonBson(Dictionary<string, object> json, WzImageProperty prop, string exportFilePath)
        {
            const string FIELD_TYPE_NAME = "_dirType"; // avoid the same naming as anything in the WZ to avoid exceptions
            //const string FIELD_DEPTH_NAME = "_depth";
            const string FIELD_NAME_NAME = "_dirName";

            const string FIELD_WIDTH_NAME = "_width";
            const string FIELD_HEIGHT_NAME = "_height";

            const string FIELD_X_NAME = "_x";
            const string FIELD_Y_NAME = "_y";

            const string FIELD_BASEDATA_NAME = "_image";

            const string FIELD_VALUE_NAME = "_value";

            const string FIELD_LENGTH_NAME = "_length";
            const string FIELD_FILENAME_NAME = "_fileName";

            // Reserve room for the common type/name pair and one payload field;
            // this avoids the first resize for the common scalar properties.
            var propJson = new Dictionary<string, object>(capacity: 3)
            {
                { FIELD_NAME_NAME, prop.Name },
                { FIELD_TYPE_NAME, prop.PropertyType.ToString() }
            };

            switch (prop)
            {
                case WzCanvasProperty canvasProp:
                    propJson[FIELD_TYPE_NAME] = "canvas";
                    propJson[FIELD_WIDTH_NAME] = canvasProp.PngProperty.Width;
                    propJson[FIELD_HEIGHT_NAME] = canvasProp.PngProperty.Height;
                    if (bExportBase64Data)
                    {
                        using (MemoryStream stream = new MemoryStream())
                        {
                            canvasProp.PngProperty.GetImage(false)?.Save(stream, ImageFormat.Png);
                            propJson[FIELD_BASEDATA_NAME] = EncodeStreamBase64(stream);
                        }
                    }
                    foreach (WzImageProperty subProp in canvasProp.WzProperties)
                    {
                        WritePropertyToJsonBson(propJson, subProp, exportFilePath);
                    }
                    break;

                case WzIntProperty intProp:
                    propJson[FIELD_VALUE_NAME] = intProp.Value;
                    break;

                case WzDoubleProperty doubleProp:
                    propJson[FIELD_VALUE_NAME] = doubleProp.Value;
                    break;

                case WzNullProperty _:
                    // No additional data needed for null property
                    break;

                case WzBinaryProperty binaryProp:
                    propJson[FIELD_TYPE_NAME] = "binary";
                    propJson[FIELD_LENGTH_NAME] = binaryProp.Length.ToString();
                    if (bExportBase64Data)
                    {
                        propJson["basehead"] = Convert.ToBase64String(binaryProp.Header ?? Array.Empty<byte>());
                        propJson["basedata"] = Convert.ToBase64String(binaryProp.GetBytes(false) ?? Array.Empty<byte>());
                    }
                    break;

                case WzStringProperty stringProp:
                    propJson[FIELD_VALUE_NAME] = stringProp.Value;
                    break;

                case WzSubProperty subProp:
                    propJson[FIELD_TYPE_NAME] = "sub";
                    foreach (WzImageProperty subSubProp in subProp.WzProperties)
                    {
                        WritePropertyToJsonBson(propJson, subSubProp, exportFilePath);
                    }
                    break;

                case WzShortProperty shortProp:
                    propJson[FIELD_VALUE_NAME] = shortProp.Value;
                    break;

                case WzLongProperty longProp:
                    propJson[FIELD_VALUE_NAME] = longProp.Value;
                    break;

                case WzUOLProperty uolProp:
                    propJson[FIELD_TYPE_NAME] = "uol";
                    propJson[FIELD_VALUE_NAME] = uolProp.Value;
                    break;

                case WzVectorProperty vectorProp:
                    propJson[FIELD_TYPE_NAME] = "vector";
                    propJson[FIELD_X_NAME] = vectorProp.X.Value;
                    propJson[FIELD_Y_NAME] = vectorProp.Y.Value;
                    break;

                case WzFloatProperty floatProp:
                    propJson[FIELD_VALUE_NAME] = floatProp.Value;
                    break;

                case WzConvexProperty convexProp:
                    propJson[FIELD_TYPE_NAME] = "convex";
                    foreach (WzImageProperty subProp in convexProp.WzProperties)
                    {
                        WritePropertyToJsonBson(propJson, subProp, exportFilePath);
                    }
                    break;

                case WzLuaProperty luaProp:
                    propJson[FIELD_TYPE_NAME] = "lua";
                    propJson[FIELD_FILENAME_NAME] = luaProp.Parent?.Name ?? luaProp.Name ?? "lua";
                    if (bExportBase64Data)
                    {
                        propJson[FIELD_BASEDATA_NAME] = luaProp.ToString();
                    }
                    break;

                default:
                    propJson[FIELD_VALUE_NAME] = prop.ToString();
                    break;
            }

            // Parameterless nodes carry no name; a null dictionary key is not
            // allowed and the value already uses the same empty spelling.
            string jPropertyName = prop.Name ?? string.Empty;

            // making the assumption that only the first wz image will be used, everything is dropped since its not going to be read in wz anyway
            // FullPath = "Item.wz\\Install\\0380.img\\03800572\\info\\icon\\foothold\\foothold" <<< double 'foothold' here :( 
            // Preserve duplicate-name behavior (the first property wins) with one
            // lookup instead of ContainsKey followed by an indexer write.
            json.TryAdd(jPropertyName, propJson);
        }

        private static string EncodeStreamBase64(MemoryStream stream)
        {
            if (stream.TryGetBuffer(out ArraySegment<byte> segment) && segment.Array != null)
                return Convert.ToBase64String(segment.Array, segment.Offset, checked((int)stream.Length));

            return Convert.ToBase64String(stream.ToArray());
        }
    }

    public interface IWzFileSerializer
    {
        void SerializeFile(WzFile file, string path);
    }

    public interface IWzDirectorySerializer : IWzFileSerializer
    {
        void SerializeDirectory(WzDirectory dir, string path);
    }

    public interface IWzImageSerializer : IWzDirectorySerializer
    {
        void SerializeImage(WzImage img, string path);
    }

    public interface IWzObjectSerializer
    {
        void SerializeObject(WzObject file, string path);
    }

    public enum LineBreak
    {
        None,
        Windows,
        Unix
    }

    public class NoBase64DataException : Exception
    {
        public NoBase64DataException() : base() { }
        public NoBase64DataException(string message) : base(message) { }
        public NoBase64DataException(string message, Exception inner) : base(message, inner) { }
        protected NoBase64DataException(System.Runtime.Serialization.SerializationInfo info,
            System.Runtime.Serialization.StreamingContext context)
        { }
    }

}
