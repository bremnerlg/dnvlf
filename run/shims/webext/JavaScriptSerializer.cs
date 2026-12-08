using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;

namespace System.Web.Script.Serialization
{
    /// <summary>
    /// Base class for custom JSON converters, with the .NET Framework System.Web.Extensions surface that the
    /// application uses: it converts between an object and a dictionary of its JSON properties.
    /// </summary>
    public abstract class JavaScriptConverter
    {
        /// <summary>Types this converter handles.</summary>
        public abstract IEnumerable<Type> SupportedTypes { get; }

        /// <summary>Builds an object of <paramref name="type"/> from the JSON properties in <paramref name="dictionary"/>.</summary>
        /// <param name="dictionary">Property name to parsed JSON value.</param>
        /// <param name="type">Requested type.</param>
        /// <param name="serializer">The calling serializer, usable for converting nested values.</param>
        /// <returns>The new object.</returns>
        public abstract object Deserialize(IDictionary<string, object> dictionary, Type type, JavaScriptSerializer serializer);

        /// <summary>Turns <paramref name="obj"/> into a dictionary of JSON properties.</summary>
        /// <param name="obj">Object to serialize.</param>
        /// <param name="serializer">The calling serializer.</param>
        /// <returns>Property name to value.</returns>
        public abstract IDictionary<string, object> Serialize(object obj, JavaScriptSerializer serializer);
    }

    /// <summary>
    /// Minimal implementation of the .NET Framework <c>JavaScriptSerializer</c>: JSON text to and from .NET objects with
    /// registered <see cref="JavaScriptConverter"/>s. Parsed objects are dictionaries, arrays are <see cref="ArrayList"/>s.
    /// </summary>
    public class JavaScriptSerializer
    {
        /// <summary>Registered converters.</summary>
        private readonly List<JavaScriptConverter> converters = new List<JavaScriptConverter>();

        /// <summary>Adds converters for custom types.</summary>
        /// <param name="newConverters">Converters to register.</param>
        public void RegisterConverters(IEnumerable<JavaScriptConverter> newConverters)
        {
            converters.AddRange(newConverters);
        }

        /// <summary>Parses JSON text into an object of type <typeparamref name="T"/>.</summary>
        /// <typeparam name="T">Target type.</typeparam>
        /// <param name="input">JSON text.</param>
        /// <returns>The converted object.</returns>
        public T Deserialize<T>(string input)
        {
            return (T)ConvertToType(DeserializeObject(input), typeof(T));
        }

        /// <summary>Parses JSON text into dictionaries, <see cref="ArrayList"/>s and primitives.</summary>
        /// <param name="input">JSON text.</param>
        /// <returns>The parsed tree.</returns>
        public object DeserializeObject(string input)
        {
            using (JsonDocument doc = JsonDocument.Parse(input))
            {
                return FromElement(doc.RootElement);
            }
        }

        /// <summary>Converts a parsed JSON value to <paramref name="type"/>.</summary>
        /// <param name="obj">Parsed value (dictionary, ArrayList, string, number, bool or null).</param>
        /// <param name="type">Target type.</param>
        /// <returns>The converted value.</returns>
        public object ConvertToType(object obj, Type type)
        {
            Type target = Nullable.GetUnderlyingType(type) ?? type;
            if (obj == null)
            {
                return target.IsValueType && Nullable.GetUnderlyingType(type) == null ? Activator.CreateInstance(type) : null;
            }
            if (obj is IDictionary<string, object> dict)
            {
                foreach (JavaScriptConverter c in converters)
                {
                    foreach (Type supported in c.SupportedTypes)
                    {
                        if (supported == target)
                        {
                            return c.Deserialize(dict, target, this);
                        }
                    }
                }
                if (target.IsGenericType && target.GetGenericTypeDefinition() == typeof(Dictionary<,>))
                {
                    IDictionary map = (IDictionary)Activator.CreateInstance(target);
                    Type valueType = target.GetGenericArguments()[1];
                    foreach (KeyValuePair<string, object> kv in dict)
                    {
                        map[kv.Key] = ConvertToType(kv.Value, valueType);
                    }
                    return map;
                }
                if (target == typeof(object) || target == typeof(IDictionary<string, object>))
                {
                    return dict;
                }
                object instance = Activator.CreateInstance(target);
                foreach (KeyValuePair<string, object> kv in dict)
                {
                    PropertyInfo p = target.GetProperty(kv.Key, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
                    if (p != null && p.CanWrite)
                    {
                        p.SetValue(instance, ConvertToType(kv.Value, p.PropertyType));
                        continue;
                    }
                    FieldInfo f = target.GetField(kv.Key, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
                    if (f != null)
                    {
                        f.SetValue(instance, ConvertToType(kv.Value, f.FieldType));
                    }
                }
                return instance;
            }
            if (obj is IList list)
            {
                if (target.IsArray)
                {
                    Type element = target.GetElementType();
                    Array array = Array.CreateInstance(element, list.Count);
                    for (int i = 0; i < list.Count; i++)
                    {
                        array.SetValue(ConvertToType(list[i], element), i);
                    }
                    return array;
                }
                if (target.IsGenericType)
                {
                    Type element = target.GetGenericArguments()[0];
                    IList result = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(element));
                    foreach (object item in list)
                    {
                        result.Add(ConvertToType(item, element));
                    }
                    return result;
                }
                return list;
            }
            if (target.IsEnum)
            {
                return obj is string name ? Enum.Parse(target, name, true) : Enum.ToObject(target, obj);
            }
            if (target == typeof(object) || target.IsInstanceOfType(obj))
            {
                return obj;
            }
            return Convert.ChangeType(obj, target, CultureInfo.InvariantCulture);
        }

        /// <summary>Writes an object as JSON text.</summary>
        /// <param name="obj">Object to serialize.</param>
        /// <returns>JSON text.</returns>
        public string Serialize(object obj)
        {
            StringBuilder sb = new StringBuilder();
            Write(sb, obj);
            return sb.ToString();
        }

        /// <summary>Converts a JSON element to dictionaries, ArrayLists and primitives.</summary>
        private static object FromElement(JsonElement e)
        {
            switch (e.ValueKind)
            {
                case JsonValueKind.Object:
                    Dictionary<string, object> dict = new Dictionary<string, object>();
                    foreach (JsonProperty p in e.EnumerateObject())
                    {
                        dict[p.Name] = FromElement(p.Value);
                    }
                    return dict;
                case JsonValueKind.Array:
                    ArrayList list = new ArrayList();
                    foreach (JsonElement item in e.EnumerateArray())
                    {
                        list.Add(FromElement(item));
                    }
                    return list;
                case JsonValueKind.String:
                    return e.GetString();
                case JsonValueKind.Number:
                    int i;
                    long l;
                    if (e.TryGetInt32(out i))
                    {
                        return i;
                    }
                    if (e.TryGetInt64(out l))
                    {
                        return l;
                    }
                    return e.GetDecimal();
                case JsonValueKind.True:
                    return true;
                case JsonValueKind.False:
                    return false;
                default:
                    return null;
            }
        }

        /// <summary>Appends the JSON form of a value.</summary>
        private void Write(StringBuilder sb, object obj)
        {
            if (obj == null)
            {
                sb.Append("null");
                return;
            }
            Type type = obj.GetType();
            foreach (JavaScriptConverter c in converters)
            {
                foreach (Type supported in c.SupportedTypes)
                {
                    if (supported == type)
                    {
                        Write(sb, c.Serialize(obj, this));
                        return;
                    }
                }
            }
            if (obj is string s)
            {
                sb.Append(JsonSerializer.Serialize(s));
            }
            else if (obj is bool b)
            {
                sb.Append(b ? "true" : "false");
            }
            else if (obj is char ch)
            {
                sb.Append(JsonSerializer.Serialize(ch.ToString()));
            }
            else if (obj is DateTime dt)
            {
                sb.Append(JsonSerializer.Serialize(dt));
            }
            else if (type.IsEnum)
            {
                sb.Append(Convert.ToInt64(obj, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture));
            }
            else if (obj is IFormattable num && type.IsPrimitive || obj is decimal)
            {
                sb.Append(((IFormattable)obj).ToString(null, CultureInfo.InvariantCulture));
            }
            else if (obj is IDictionary dict)
            {
                sb.Append('{');
                bool first = true;
                foreach (DictionaryEntry kv in dict)
                {
                    if (!first)
                    {
                        sb.Append(',');
                    }
                    first = false;
                    sb.Append(JsonSerializer.Serialize(Convert.ToString(kv.Key, CultureInfo.InvariantCulture))).Append(':');
                    Write(sb, kv.Value);
                }
                sb.Append('}');
            }
            else if (obj is IEnumerable seq)
            {
                sb.Append('[');
                bool first = true;
                foreach (object item in seq)
                {
                    if (!first)
                    {
                        sb.Append(',');
                    }
                    first = false;
                    Write(sb, item);
                }
                sb.Append(']');
            }
            else
            {
                sb.Append('{');
                bool first = true;
                foreach (PropertyInfo p in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
                {
                    if (!p.CanRead || p.GetIndexParameters().Length > 0)
                    {
                        continue;
                    }
                    if (!first)
                    {
                        sb.Append(',');
                    }
                    first = false;
                    sb.Append(JsonSerializer.Serialize(p.Name)).Append(':');
                    Write(sb, p.GetValue(obj));
                }
                sb.Append('}');
            }
        }
    }
}
