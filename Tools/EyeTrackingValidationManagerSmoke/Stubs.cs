// Host-only additional substitutes. The field-based serializer stands in for
// Unity JsonUtility, so this harness does not verify Unity native serialization.
namespace UnityEngine
{
    public struct Vector2
    {
        public float x, y;
        public Vector2(float x, float y) { this.x = x; this.y = y; }
    }
    public static class Application
    {
        public static string version = "host-application";
        public static string unityVersion = "host-not-unity";
    }
    public static class JsonUtility
    {
        public static string ToJson(object value, bool prettyPrint = false) =>
            System.Text.Json.JsonSerializer.Serialize(value, new System.Text.Json.JsonSerializerOptions {
                IncludeFields = true, WriteIndented = prettyPrint
            });
    }
}
