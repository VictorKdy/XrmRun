using System.Globalization;
using System.Text;

namespace XrmRun.Core
{
    /// <summary>
    /// JSON for the bridge's lines and discovery file (spec 8.1, 8.2): string literals written by hand, since the framework's
    /// serializer escapes every slash; objects read with the framework's <c>DataContractJsonSerializer</c> (no package needed).
    /// </summary>
    static class JsonText
    {
        /// <summary>Reads one JSON object into a [DataContract] type.</summary>
        /// <exception cref="System.Runtime.Serialization.SerializationException">The text isn't that object.</exception>
        public static T Read<T>(string json) where T : class
        {
            using (var stream = new System.IO.MemoryStream(Encoding.UTF8.GetBytes(json)))
                return (T)new System.Runtime.Serialization.Json.DataContractJsonSerializer(typeof(T)).ReadObject(stream);
        }

        const char LineSeparator = (char)0x2028, ParagraphSeparator = (char)0x2029;

        /// <summary>The value as a JSON string literal, quotes included; <c>null</c> for null.</summary>
        public static string Quote(string value)
        {
            if (value == null) return "null";
            var text = new StringBuilder(value.Length + 2).Append('"');
            foreach (var c in value)
            {
                switch (c)
                {
                    case '"': text.Append("\\\""); break;
                    case '\\': text.Append("\\\\"); break;
                    case '\n': text.Append("\\n"); break;
                    case '\r': text.Append("\\r"); break;
                    case '\t': text.Append("\\t"); break;
                    default:
                        // Control characters, and the separators a reader may take for a line end.
                        if (c < ' ' || c == LineSeparator || c == ParagraphSeparator) text.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else text.Append(c);
                        break;
                }
            }
            return text.Append('"').ToString();
        }
    }
}
