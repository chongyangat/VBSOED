// Host-only substitutes. These are never copied to the production project.
// Native Unity tests remain necessary for actual JsonUtility field behavior.
using System.Text.Json;
namespace Mirror { public interface NetworkMessage { } }
namespace UnityEngine
{
    public static class JsonUtility
    {
        private static readonly JsonSerializerOptions Options = new JsonSerializerOptions
        { IncludeFields = true, IgnoreReadOnlyProperties = true };
        public static string ToJson(object value) => JsonSerializer.Serialize(value, value.GetType(), Options);
        public static T FromJson<T>(string value) => JsonSerializer.Deserialize<T>(value, Options);
    }
}
