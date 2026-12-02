using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.Xrm.Sdk;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace XrmRun.Host
{
    /// <summary>
    /// Reads and writes a script's state file, <c>state@&lt;alias&gt;.json</c> (spec 6.3). Strings, bools and null are plain JSON; the types listed on
    /// <see cref="Ctx.State"/> are written as <c>{"$type": "Guid", "value": ...}</c> so they come back as the same type.
    /// </summary>
    static class StateFile
    {
        const string TypeKey = "$type", ValueKey = "value";
        static readonly Encoding Utf8 = new UTF8Encoding(false);
        // Newtonsoft's defaults, except that a self-reference is an error (never a silent cut).
        static readonly JsonSerializer Serializer = JsonSerializer.Create(new JsonSerializerSettings { ReferenceLoopHandling = ReferenceLoopHandling.Error });

        /// <summary>The saved values, or an empty dictionary when there is no state.json yet.</summary>
        /// <exception cref="StateException">The file is not a state.json XrmRun can read.</exception>
        public static Dictionary<string, object> Load(string path)
        {
            if (!File.Exists(path)) return new Dictionary<string, object>();
            try
            {
                using (var reader = new JsonTextReader(new StringReader(File.ReadAllText(path, Utf8))) { DateParseHandling = DateParseHandling.None, FloatParseHandling = FloatParseHandling.Double })
                {
                    if (!(JToken.ReadFrom(reader) is JObject root)) throw new FormatException("it does not hold a JSON object.");
                    return DecodeObject(root);
                }
            }
            // A value of the wrong shape (a string where an object belongs, a missing id) throws one of the argument or
            // operation exceptions; a locked or unreadable file, an IO one.
            catch (Exception error) when (error is JsonException || error is FormatException || error is InvalidCastException || error is OverflowException
                || error is ArgumentException || error is InvalidOperationException || error is IOException || error is UnauthorizedAccessException)
            {
                throw new StateException(Path.GetFileName(path) + " can't be read: " + error.Message + " Reset state in the Steps tab to start again.");
            }
        }

        /// <summary>Writes every value to state.json, or nothing when one of them can't be written.</summary>
        /// <returns>The values as a later run will read them back.</returns>
        /// <exception cref="StateException">A value does not serialize (the message names its key), or the file can't be written.</exception>
        public static Dictionary<string, object> Save(string path, IDictionary<string, object> state)
        {
            // A script that never stored anything leaves no file behind.
            if (state.Count == 0 && !File.Exists(path)) return new Dictionary<string, object>();
            var root = new JObject();
            foreach (var entry in state)
            {
                try { root[entry.Key] = Encode(entry.Value); }
                catch (Exception error) when (error is JsonException || error is NotSupportedException || error is InvalidOperationException || error is ArgumentException)
                {
                    throw new StateException("State \"" + entry.Key + "\" can't be saved: " + error.Message
                        + " Store strings, numbers, bools, Guids, EntityReferences, lists or dictionaries.");
                }
            }
            try { Write(path, Utf8.GetBytes(root.ToString(Formatting.Indented))); }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                throw new StateException(Path.GetFileName(path) + " can't be saved: " + error.Message);
            }
            return DecodeObject(root);
        }

        // Through a temporary file, so a crash never leaves half a state.json. Another program may hold state.json open
        // (a virus scanner, an editor) and keep it from being replaced: then it is overwritten in place.
        static void Write(string path, byte[] bytes)
        {
            var temp = path + ".tmp";
            File.WriteAllBytes(temp, bytes);
            try
            {
                if (!File.Exists(path)) { File.Move(temp, path); return; }
                File.Replace(temp, path, null);
            }
            catch (IOException)
            {
                using (var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
                    file.Write(bytes, 0, bytes.Length);
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
        }

        // A list or dictionary that holds itself would recurse until the stack overflows, which ends XrmToolBox.
        const int MaxDepth = 64;

        static JToken Encode(object value, int depth = 0)
        {
            if (depth > MaxDepth) throw new NotSupportedException("it nests more than " + MaxDepth + " levels deep (a list or dictionary that holds itself?).");
            switch (value)
            {
                case null: return JValue.CreateNull();
                case string text: return new JValue(text);
                case bool flag: return new JValue(flag);
                case int number: return Tagged("Int32", new JValue(number));
                case long number: return Tagged("Int64", new JValue(number));
                case double number: return Tagged("Double", new JValue(number));
                case decimal number: return Tagged("Decimal", new JValue(number.ToString(CultureInfo.InvariantCulture)));
                case Guid id: return Tagged("Guid", new JValue(id.ToString()));
                case DateTime time: return Tagged("DateTime", new JValue(time.ToString("o", CultureInfo.InvariantCulture)));
                case EntityReference reference:
                    return Tagged("EntityReference", new JObject { ["logicalName"] = reference.LogicalName, ["id"] = reference.Id.ToString(), ["name"] = reference.Name });
                case IDictionary dictionary:
                    var fields = new JObject();
                    foreach (DictionaryEntry entry in dictionary)
                    {
                        var key = Convert.ToString(entry.Key, CultureInfo.InvariantCulture);
                        if (key == TypeKey) throw new NotSupportedException("a dictionary key can't be " + TypeKey + ".");
                        fields[key] = Encode(entry.Value, depth + 1);
                    }
                    return fields;
                case IEnumerable items: return new JArray(items.Cast<object>().Select(item => Encode(item, depth + 1)));
                default: return JToken.FromObject(value, Serializer);
            }
        }

        static JObject Tagged(string type, JToken value) => new JObject { [TypeKey] = type, [ValueKey] = value };

        static object Decode(JToken token)
        {
            switch (token.Type)
            {
                case JTokenType.Null: return null;
                case JTokenType.String: return (string)token;
                case JTokenType.Boolean: return (bool)token;
                case JTokenType.Integer: return (long)token;
                case JTokenType.Float: return (double)token;
                case JTokenType.Array: return token.Select(Decode).ToList();
                case JTokenType.Object:
                    var fields = (JObject)token;
                    return fields[TypeKey] == null ? DecodeObject(fields) : DecodeTagged((string)fields[TypeKey], fields[ValueKey]);
                default: throw new FormatException("a value of JSON type " + token.Type + " is not a state value.");
            }
        }

        static Dictionary<string, object> DecodeObject(JObject fields) => fields.Properties().ToDictionary(p => p.Name, p => Decode(p.Value));

        static object DecodeTagged(string type, JToken value)
        {
            if (value == null) throw new FormatException(TypeKey + " " + type + " has no value.");
            switch (type)
            {
                case "Int32": return (int)value;
                case "Int64": return (long)value;
                case "Double": return (double)value;
                case "Decimal": return decimal.Parse((string)value, NumberStyles.Number, CultureInfo.InvariantCulture);
                case "Guid": return Guid.Parse((string)value);
                case "DateTime": return DateTime.Parse((string)value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
                case "EntityReference":
                    return new EntityReference((string)value["logicalName"], Guid.Parse((string)value["id"])) { Name = (string)value["name"] };
                default: throw new FormatException(TypeKey + " " + type + " is not a type XrmRun keeps in state.");
            }
        }
    }

    /// <summary>The state could not be read or saved; the message says why, for the user.</summary>
    sealed class StateException : Exception
    {
        public StateException(string message) : base(message) { }
    }
}
