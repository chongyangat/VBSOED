// This legacy-only harness represents an absent 13-point task. The sibling
// EyeTrackingValidationManagerSmoke links BOTH production managers and verifies
// their mutual exclusion; no production class is replaced there or in Unity.
namespace GameMain
{
    public sealed class EyeTrackingValidationManager
    {
        public static EyeTrackingValidationManager Instance => null;
        public bool IsRunning => false;
    }
}
