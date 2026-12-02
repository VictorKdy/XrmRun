using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Microsoft.Xrm.Sdk;

namespace XrmRun.Host
{
    /// <summary>
    /// ctx.Csv's format (spec 5): UTF-8 with a BOM, the separator of the user's settings, CRLF, RFC 4180 quoting; the header is
    /// every column of every row in the order first seen; values are raw (<see cref="Ctx.Csv(string, IEnumerable{Entity})"/> lists the rules).
    /// </summary>
    static class CsvWriter
    {
        static readonly Encoding Utf8WithBom = new UTF8Encoding(true);

        /// <summary>The CSV of <paramref name="rows"/>, read once, whole, before anything is written.</summary>
        /// <param name="separator">Written between fields; a field that holds it is quoted.</param>
        /// <param name="count">The number of rows.</param>
        public static byte[] Write(IEnumerable<object> rows, char separator, out int count)
        {
            if (rows == null) throw new ArgumentNullException(nameof(rows), "Csv: rows is null.");
            var columns = new List<string>();
            var seen = new HashSet<string>();
            var cells = new List<IReadOnlyList<KeyValuePair<string, object>>>();
            foreach (var row in rows)
            {
                var values = Columns(row);
                foreach (var value in values)
                    if (seen.Add(value.Key)) columns.Add(value.Key);
                cells.Add(values);
            }
            count = cells.Count;
            var text = new StringBuilder();
            if (columns.Count > 0) Line(text, columns, separator);
            foreach (var row in cells)
            {
                var byName = new Dictionary<string, object>();
                foreach (var value in row) byName[value.Key] = value.Value;
                Line(text, columns.Select(c => byName.TryGetValue(c, out var value) ? Format(value) : string.Empty), separator);
            }
            return Utf8WithBom.GetPreamble().Concat(Utf8WithBom.GetBytes(text.ToString())).ToArray();
        }

        static void Line(StringBuilder text, IEnumerable<string> fields, char separator)
        {
            text.Append(string.Join(separator.ToString(), fields.Select(f => Quote(f, separator))));
            text.Append("\r\n");
        }

        // RFC 4180, and a leading or trailing space kept: Excel would trim it.
        static string Quote(string field, char separator) =>
            field.IndexOfAny(new[] { separator, '"', '\r', '\n' }) >= 0 || (field.Length > 0 && (char.IsWhiteSpace(field[0]) || char.IsWhiteSpace(field[field.Length - 1])))
                ? "\"" + field.Replace("\"", "\"\"") + "\""
                : field;

        // A row's columns: an Entity's attributes, a dictionary's entries, or an object's public properties.
        static IReadOnlyList<KeyValuePair<string, object>> Columns(object row)
        {
            switch (row)
            {
                case null: return new KeyValuePair<string, object>[0];
                case Entity entity: return entity.Attributes.ToList();
                case IDictionary<string, object> dictionary: return dictionary.ToList();
                case IDictionary dictionary: return dictionary.Keys.Cast<object>().Select(k => new KeyValuePair<string, object>(Convert.ToString(k, CultureInfo.InvariantCulture), dictionary[k])).ToList();
                default:
                    return row.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance)
                        .Where(p => p.CanRead && p.GetIndexParameters().Length == 0)
                        .Select(p => new KeyValuePair<string, object>(p.Name, p.GetValue(row))).ToList();
            }
        }

        static string Format(object value)
        {
            switch (value)
            {
                case null: return string.Empty;
                case string text: return text;
                case bool flag: return flag ? "true" : "false";
                // A time with no zone (Unspecified) is written without one.
                case DateTime date:
                    return date.Kind == DateTimeKind.Unspecified ? date.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture)
                        : date.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
                case Guid id: return id.ToString("D");
                case EntityReference reference: return reference.Id.ToString("D");
                case OptionSetValue option: return option.Value.ToString(CultureInfo.InvariantCulture);
                case OptionSetValueCollection options: return string.Join(";", options.Select(o => o.Value.ToString(CultureInfo.InvariantCulture)));
                case Money money: return money.Value.ToString(CultureInfo.InvariantCulture);
                case AliasedValue aliased: return Format(aliased.Value);
                case byte[] bytes: return Convert.ToBase64String(bytes);
                case IFormattable formattable: return formattable.ToString(null, CultureInfo.InvariantCulture);
                default: return value.ToString();
            }
        }
    }
}
