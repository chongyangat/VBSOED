// Only host substitutes: the production protocol, geometry codec and CSV writer
// are compiled unchanged through links in the project file.
namespace Mirror
{
    public interface NetworkMessage { }
}

namespace UnityEngine
{
    public struct Vector3
    {
        public float x, y, z;
        public Vector3(float x, float y, float z) { this.x = x; this.y = y; this.z = z; }
    }

    public struct Quaternion
    {
        public float x, y, z, w;
        public Quaternion(float x, float y, float z, float w)
        { this.x = x; this.y = y; this.z = z; this.w = w; }
    }
}

namespace GameMain
{
    public struct RigidPoseValue
    {
        public bool Valid;
        public float Px, Py, Pz;
        public float Qx, Qy, Qz, Qw;
    }
}
