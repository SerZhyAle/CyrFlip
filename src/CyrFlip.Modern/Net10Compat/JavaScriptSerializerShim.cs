#if !NETFRAMEWORK
using System;
using System.Collections.Generic;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace System.Web.Script.Serialization
{
    /// <summary>
    /// Minimal <c>ScriptIgnoreAttribute</c> compatibility shim for .NET 10 so shared DTOs keep one attribute.
    /// </summary>
    [AttributeUsage(AttributeTargets.Property | AttributeTargets.Field)]
    public sealed class ScriptIgnoreAttribute : Attribute
    {
    }

    /// <summary>
    /// Minimal <c>JavaScriptSerializer</c> compatibility shim over <c>System.Text.Json</c> for shared
    /// non-UI code between net48 and net10.0-windows (CYRFLP-0164).
    /// </summary>
    public class JavaScriptSerializer
    {
        private sealed class ObjectDictionaryConverter : JsonConverter<object>
        {
            public override object? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            {
                using JsonDocument doc = JsonDocument.ParseValue(ref reader);
                return ConvertElement(doc.RootElement);
            }

            public override void Write(Utf8JsonWriter writer, object value, JsonSerializerOptions options)
            {
                JsonSerializer.Serialize(writer, value, value.GetType(), options);
            }
        }

        private static readonly JsonConverter<object> ObjectConverter = new ObjectDictionaryConverter();

        public int MaxJsonLength { get; set; } = 2097152;
        public int RecursionLimit { get; set; } = 100;

        public string Serialize(object? obj)
        {
            string result = obj == null
                ? "null"
                : JsonSerializer.Serialize(obj, obj.GetType(), CreateOptions());
            if (result.Length > MaxJsonLength)
                throw new InvalidOperationException("Error during serialization or deserialization using the JSON JavaScriptSerializer. The length of the string exceeds the value set on the maxJsonLength property.");
            return result;
        }

        public object? DeserializeObject(string input)
        {
            if (input == null) throw new ArgumentNullException(nameof(input));
            if (input.Length > MaxJsonLength)
                throw new InvalidOperationException("Error during serialization or deserialization using the JSON JavaScriptSerializer. The length of the string exceeds the value set on the maxJsonLength property.");
            if (string.IsNullOrWhiteSpace(input))
                return null;

            try
            {
                var docOptions = new JsonDocumentOptions { MaxDepth = Math.Max(1, RecursionLimit) };
                using JsonDocument doc = JsonDocument.Parse(input, docOptions);
                return ConvertElement(doc.RootElement);
            }
            catch (JsonException ex)
            {
                throw TranslateJsonException(ex);
            }
        }

        public T Deserialize<T>(string input)
        {
            if (input == null) throw new ArgumentNullException(nameof(input));
            if (input.Length > MaxJsonLength)
                throw new InvalidOperationException("Error during serialization or deserialization using the JSON JavaScriptSerializer. The length of the string exceeds the value set on the maxJsonLength property.");

            Type target = typeof(T);
            if (target == typeof(object)
                || target == typeof(Dictionary<string, object>)
                || target == typeof(Dictionary<string, object?>)
                || target == typeof(IDictionary<string, object>)
                || target == typeof(IDictionary<string, object?>)
                || target == typeof(object[])
                || target == typeof(object?[]))
            {
                object? untyped = DeserializeObject(input);
                if (untyped == null) return default!;
                return (T)untyped;
            }

            if (string.IsNullOrWhiteSpace(input))
                return default!;

            try
            {
                T? value = JsonSerializer.Deserialize<T>(input, CreateOptions());
                return value!;
            }
            catch (JsonException ex)
            {
                throw TranslateJsonException(ex);
            }
        }

        public T ConvertToType<T>(object? obj)
        {
            if (obj == null) return default!;
            if (obj is T direct) return direct;
            string json = Serialize(obj);
            return Deserialize<T>(json);
        }

        private JsonSerializerOptions CreateOptions()
        {
            var resolver = new DefaultJsonTypeInfoResolver();
            resolver.Modifiers.Add(IgnoreScriptIgnoreMembers);
            var options = new JsonSerializerOptions
            {
                IncludeFields = true,
                PropertyNameCaseInsensitive = true,
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
                MaxDepth = Math.Max(1, RecursionLimit),
                TypeInfoResolver = resolver,
            };
            options.Converters.Add(ObjectConverter);
            return options;
        }

        private static void IgnoreScriptIgnoreMembers(JsonTypeInfo typeInfo)
        {
            if (typeInfo.Kind != JsonTypeInfoKind.Object) return;
            for (int i = typeInfo.Properties.Count - 1; i >= 0; i--)
            {
                JsonPropertyInfo prop = typeInfo.Properties[i];
                if (prop.AttributeProvider != null && prop.AttributeProvider.IsDefined(typeof(ScriptIgnoreAttribute), inherit: true))
                {
                    typeInfo.Properties.RemoveAt(i);
                }
            }
        }

        private static object? ConvertElement(JsonElement element)
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.Object:
                {
                    var dict = new Dictionary<string, object?>(StringComparer.Ordinal);
                    foreach (JsonProperty prop in element.EnumerateObject())
                        dict[prop.Name] = ConvertElement(prop.Value);
                    return dict;
                }
                case JsonValueKind.Array:
                {
                    int count = element.GetArrayLength();
                    var arr = new object?[count];
                    int i = 0;
                    foreach (JsonElement item in element.EnumerateArray())
                        arr[i++] = ConvertElement(item);
                    return arr;
                }
                case JsonValueKind.String:
                    return element.GetString();
                case JsonValueKind.Number:
                    if (element.TryGetInt32(out int i32)) return i32;
                    if (element.TryGetInt64(out long i64)) return i64;
                    if (element.TryGetDecimal(out decimal dec)) return dec;
                    return element.GetDouble();
                case JsonValueKind.True:
                    return true;
                case JsonValueKind.False:
                    return false;
                case JsonValueKind.Null:
                case JsonValueKind.Undefined:
                default:
                    return null;
            }
        }

        private static Exception TranslateJsonException(JsonException ex)
        {
            string msg = ex.Message;
            if (msg.IndexOf("depth", StringComparison.OrdinalIgnoreCase) >= 0)
                return new InvalidOperationException(msg, ex);
            return new ArgumentException(msg, ex);
        }
    }
}
#endif
