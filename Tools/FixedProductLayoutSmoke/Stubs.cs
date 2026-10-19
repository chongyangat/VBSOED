namespace UnityEngine
{
    public struct Vector3
    {
        public float x, y, z;
        public Vector3(float x, float y, float z) { this.x = x; this.y = y; this.z = z; }
    }
}
namespace cfg
{
    public struct vector3
    {
        public readonly float X, Y, Z;
        public vector3(float[] v) { X = v[0]; Y = v[1]; Z = v[2]; }
    }
    public class ObjBase
    {
        public readonly string Name, PrefabPath;
        public readonly vector3 Position, Rotation;
        public ObjBase(string name, string prefab, float[] position, float[] rotation)
        { Name = name; PrefabPath = prefab; Position = new vector3(position); Rotation = new vector3(rotation); }
    }
}
