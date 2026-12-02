using System;
using System.Linq;
using Microsoft.Xrm.Sdk;
using Newtonsoft.Json;

namespace XrmRun.Host
{
    /// <summary>
    /// Writes Dataverse values as plain JSON for ctx.Json (spec 5): an Entity as <c>{logicalName, id, attributes}</c>, an
    /// EntityReference as <c>{logicalName, id, name}</c> (name only when set), a choice as <c>{option}</c>, choices as
    /// <c>{options}</c>, money as <c>{money}</c>, an aliased value as its value, an EntityCollection as its entities.
    /// The same shapes as tracked.json.
    /// </summary>
    sealed class SdkJson : JsonConverter
    {
        public static readonly JsonSerializerSettings Settings = new JsonSerializerSettings
        {
            Formatting = Formatting.Indented,
            ReferenceLoopHandling = ReferenceLoopHandling.Error,
            Converters = { new SdkJson() }
        };

        public override bool CanRead => false;

        public override bool CanConvert(Type type) =>
            typeof(Entity).IsAssignableFrom(type) || type == typeof(EntityReference) || type == typeof(OptionSetValue) || type == typeof(OptionSetValueCollection)
            || type == typeof(Money) || type == typeof(AliasedValue) || type == typeof(EntityCollection);

        public override void WriteJson(JsonWriter writer, object value, JsonSerializer serializer)
        {
            switch (value)
            {
                case Entity entity:
                    writer.WriteStartObject();
                    writer.WritePropertyName("logicalName");
                    writer.WriteValue(entity.LogicalName);
                    writer.WritePropertyName("id");
                    writer.WriteValue(entity.Id);
                    writer.WritePropertyName("attributes");
                    writer.WriteStartObject();
                    foreach (var attribute in entity.Attributes)
                    {
                        writer.WritePropertyName(attribute.Key);
                        serializer.Serialize(writer, attribute.Value);
                    }
                    writer.WriteEndObject();
                    writer.WriteEndObject();
                    break;
                case EntityReference reference:
                    writer.WriteStartObject();
                    writer.WritePropertyName("logicalName");
                    writer.WriteValue(reference.LogicalName);
                    writer.WritePropertyName("id");
                    writer.WriteValue(reference.Id);
                    if (reference.Name != null)
                    {
                        writer.WritePropertyName("name");
                        writer.WriteValue(reference.Name);
                    }
                    writer.WriteEndObject();
                    break;
                case OptionSetValue option:
                    WriteOne(writer, "option", option.Value);
                    break;
                case OptionSetValueCollection options:
                    writer.WriteStartObject();
                    writer.WritePropertyName("options");
                    serializer.Serialize(writer, options.Select(o => o.Value).ToArray());
                    writer.WriteEndObject();
                    break;
                case Money money:
                    WriteOne(writer, "money", money.Value);
                    break;
                case AliasedValue aliased:
                    serializer.Serialize(writer, aliased.Value);
                    break;
                case EntityCollection collection:
                    serializer.Serialize(writer, collection.Entities.ToArray());
                    break;
            }
        }

        static void WriteOne(JsonWriter writer, string name, object value)
        {
            writer.WriteStartObject();
            writer.WritePropertyName(name);
            writer.WriteValue(value);
            writer.WriteEndObject();
        }

        public override object ReadJson(JsonReader reader, Type type, object existing, JsonSerializer serializer) => throw new NotSupportedException();
    }
}
