using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MapleLib.WzLib.Util;

namespace MapleLib.WzLib.WzProperties
{
	/// <summary>
	/// A property that contains several WzExtendedPropertys
	/// </summary>
    public class WzConvexProperty : WzExtended, IPropertyContainer
	{
		#region Fields
		internal WzPropertyCollection properties;
		internal string name;
		internal WzObject parent;
		//internal WzImage imgParent;
		#endregion

		#region Inherited Members
        public override void SetValue(object value)
        {
            throw new NotImplementedException();
        }

        public override WzImageProperty DeepClone()
        {
            WzConvexProperty clone = new WzConvexProperty(name);
            foreach (WzImageProperty prop in properties)
                clone.AddProperty(prop.DeepClone());
            return clone;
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
		/// The WzPropertyType of the property
		/// </summary>
		public override WzPropertyType PropertyType { get { return WzPropertyType.Convex; } }
		/// <summary>
		/// The properties contained in the property
		/// </summary>
		public override WzPropertyCollection WzProperties
		{
			get
			{
                return properties; //properties.ConvertAll<IWzImageProperty>(new Converter<IExtended, IWzImageProperty>(delegate(IExtended source) { return (IWzImageProperty)source; }));
			}
		}
		/// <summary>
		/// The name of this property
		/// </summary>
		public override string Name { get { return name; } set { name = value; } }
		/// <summary>
		/// Gets a wz property by it's name
		/// </summary>
		/// <param name="name">The name of the property</param>
		/// <returns>The wz property with the specified name</returns>
		public override WzImageProperty this[string name]
		{
			get
			{
                return properties.FindByName(name);
			}
		}

        public WzImageProperty GetProperty(string name)
        {
            return properties.FindByName(name);
        }

		/// <summary>
		/// Gets a wz property by a path name
		/// </summary>
		/// <param name="path">path to property</param>
		/// <returns>the wz property with the specified name</returns>
		public override WzImageProperty GetFromPath(string path)
		{
            if (string.IsNullOrWhiteSpace(path))
            {
                return null;
            }
            ReadOnlySpan<char> remainingPath = path.AsSpan();
            WzImageProperty ret = this;
            bool isFirstSegment = true;
            while (!remainingPath.IsEmpty)
            {
                int separatorIndex = remainingPath.IndexOf('/');
                ReadOnlySpan<char> segment = separatorIndex < 0
                    ? remainingPath
                    : remainingPath[..separatorIndex];
                remainingPath = separatorIndex < 0
                    ? default
                    : remainingPath[(separatorIndex + 1)..];
                if (segment.IsEmpty)
                    continue;

                if (isFirstSegment && segment.SequenceEqual(".."))
                    return GetFromParentPath(Parent, path);

                isFirstSegment = false;
                // Scalars in the middle of a path have no child collection.
                ret = ret.WzProperties?.Find(segment);
                if (ret == null)
                    return null;
            }

			return ret == this && isFirstSegment ? null : ret;
		}
		public override void WriteValue(WzBinaryWriter writer)
		{
            List<WzExtended> extendedProps = new List<WzExtended>(properties.Count);
            foreach (WzImageProperty prop in properties) 
				if (prop is WzExtended extended) 
					extendedProps.Add(extended);
			writer.WriteStringValue("Shape2D#Convex2D", WzImage.WzImageHeaderByte_WithoutOffset, WzImage.WzImageHeaderByte_WithOffset);
            writer.WriteCompressedInt(extendedProps.Count);

			foreach (WzImageProperty imgProperty in properties) 
			{
				imgProperty.WriteValue(writer);
			}
		}
		public override void ExportXml(StreamWriter writer, int level)
		{
			writer.WriteLine(XmlUtil.Indentation(level) + XmlUtil.OpenNamedTag("WzConvex", this.Name, true));
			WzImageProperty.DumpPropertyList(writer, level, WzProperties);
			writer.WriteLine(XmlUtil.Indentation(level) + XmlUtil.CloseTag("WzConvex"));
		}
		public override void Dispose()
		{
			name = null;
            foreach (WzImageProperty exProp in properties)
				exProp.Dispose();
			properties.Clear();
			properties = null;
		}
		#endregion

		#region Custom Members
		/// <summary>
		/// Creates a blank WzConvexProperty
		/// </summary>
		public WzConvexProperty() {
            this.properties = new WzPropertyCollection(this);
        }
		/// <summary>
		/// Creates a WzConvexProperty with the specified name
		/// </summary>
		/// <param name="name">The name of the property</param>
		public WzConvexProperty(string name)
		{
			this.name = name;

            this.properties = new WzPropertyCollection(this);
        }
		/// <summary>
		/// Adds a WzExtendedProperty to the list of properties
		/// </summary>
		/// <param name="prop">The property to add</param>
        public void AddProperty(WzImageProperty prop)
		{
            if (!(prop is WzExtended))
                throw new InvalidDataException("Property is not IExtended");
            prop.Parent = this;
            properties.Add((WzExtended)prop);
		}

        public void AddProperties(WzPropertyCollection properties)
        {
			foreach (WzImageProperty property in properties)
			{
				AddProperty(property);
			}
        }

		/// <summary>
		/// Remove a property by the property object
		/// </summary>
		/// <param name="prop"></param>
        public void RemoveProperty(WzImageProperty prop)
        {
            prop.Parent = null;
            properties.Remove(prop);
        }

        /// <summary>
        /// Remove a property by its name
        /// </summary>
        /// <param name="name">Name of Property</param>
        public void RemoveProperty(string propertyName)
        {
            WzImageProperty prop = this[propertyName];
            if (prop != null)
            {
                RemoveProperty(prop);
            }
        }

        public void ClearProperties()
		{
            foreach (WzImageProperty prop in properties) prop.Parent = null;
			properties.Clear();
		}

		#endregion
	}
}
