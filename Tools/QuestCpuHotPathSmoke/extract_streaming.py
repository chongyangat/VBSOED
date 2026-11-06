"""Compile the exact marker pooling/accessor bodies without a Unity process.

Only the unrelated Unity/native SDK lifecycle is replaced by the host. The
callback integration is checked structurally; this is not a live SDK test.
"""
from pathlib import Path

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
source = (ROOT / 'Assets/NokovMotionCapture/Nokov/Scripts/StreamingClient.cs').read_text(encoding='utf-8-sig')


def block(signature):
    start = source.index(signature)
    opening = source.index('{', start)
    depth = 1
    cursor = opening + 1
    while depth:
        depth += (source[cursor] == '{') - (source[cursor] == '}')
        cursor += 1
    return source[start:cursor]


assert 'float[] unlabeledMarker = m_unlabeledMarkerCoordinates;' in source
assert 'Marshal.Copy(unlabeledMarkers, unlabeledMarker, 0, 3);' in source
assert 'sFrameOfMocapData pFrame = eventArgs.MarshaledFrame;' in source
assert 'm_latestMarkerStates.Clear();\n            m_latestUnlabeledMarkerStates.Clear();' in source
animator = (ROOT / 'Assets/NokovMotionCapture/Nokov/Scripts/NokovSkeletonAnimator.cs').read_text(encoding='utf-8-sig')
assert 'NokovPose bonePose = new NokovPose();' not in animator

fields = '''
    private readonly object m_frameDataUpdateLock = new object();
    private readonly Dictionary<int, NokovMarkerState> m_latestMarkerStates = new();
    private readonly Dictionary<int, NokovMarkerState> m_latestUnlabeledMarkerStates = new();
    private readonly List<NokovMarkerState> m_markerStatePool = new();
    private readonly List<NokovMarkerState> m_unlabeledMarkerStatePool = new();
    public void BeginFrame() { m_latestMarkerStates.Clear(); m_latestUnlabeledMarkerStates.Clear(); }
    public NokovMarkerState Rent(int id, bool unlabeled = false) => unlabeled ? GetOrCreateUnlabeledMarkerState(id) : GetOrCreateMarkerState(id);
    public int PeakCount => m_markerStatePool.Count;
    public int ActiveCount => m_latestMarkerStates.Count;
'''
methods = [
    'private NokovMarkerState GetOrCreateMarkerState(',
    'private NokovMarkerState GetOrCreateUnlabeledMarkerState(',
    'private static NokovMarkerState GetOrCreatePooledMarkerState(',
    'public List<NokovMarkerState> GetLatestMarkerStates()',
    'public List<NokovMarkerState> GetLatestUnlabeledMarkerStates()',
]
output = 'using System;\nusing System.Collections.Generic;\nusing UnityEngine;\n'
output += block('public class NokovMarkerState')
output += '\npublic sealed class StreamingSlice\n{\n' + fields + '\n'.join(block(m) for m in methods) + '\n}\n'
(HERE / 'obj').mkdir(exist_ok=True)
(HERE / 'obj/StreamingSlice.cs').write_text(output, encoding='utf-8')
