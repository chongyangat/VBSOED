using System;
using GameMain;
using Point = GameMain.ProductOpenHandReleasePolicy.Point;
using Finger = GameMain.ProductOpenHandReleasePolicy.Finger;
using HandPose = GameMain.ProductOpenHandReleasePolicy.HandPose;

internal static class Program
{
    private static int s_Passed;
    private static void Check(bool result, string message) { if (!result) throw new Exception(message); }
    private static void Test(string name, Action test) { test(); ++s_Passed; Console.WriteLine("PASS " + name); }
    private static Finger Straight(float x, float y) => new Finger(new Point(x, y, 0),
        new Point(x, y + 0.04f, 0), new Point(x, y + 0.065f, 0), new Point(x, y + 0.085f, 0));
    private static HandPose Open() => new HandPose {
        Wrist = new Point(0, 0, 0), Index = Straight(-0.025f, 0.07f),
        Middle = Straight(0, 0.075f), Ring = Straight(0.02f, 0.07f), Pinky = Straight(0.04f, 0.055f),
        ThumbProximal = new Point(-0.035f, 0.035f, 0), ThumbDistal = new Point(-0.06f, 0.05f, 0),
        ThumbTip = new Point(-0.08f, 0.062f, 0)
    };
    private static bool Feed(ProductOpenHandReleasePolicy policy, int firstVersion = 1, double start = 0)
    {
        bool released = false;
        for (int i = 0; i <= 6; ++i) released |= policy.Observe(firstVersion + i, start + i * 0.05, true, true);
        return released;
    }
    private static Point Transform(Point p, float scale, bool mirror)
        => new Point((mirror ? -p.Y : p.Y) * scale + 1, p.Z * scale + 2, p.X * scale - 3);
    private static Finger Transform(Finger f, float scale, bool mirror) => new Finger(
        Transform(f.Proximal, scale, mirror), Transform(f.Intermediate, scale, mirror),
        Transform(f.Distal, scale, mirror), Transform(f.Tip, scale, mirror));
    private static HandPose Transform(HandPose p, float scale, bool mirror) => new HandPose {
        Wrist = Transform(p.Wrist, scale, mirror), ThumbProximal = Transform(p.ThumbProximal, scale, mirror),
        ThumbDistal = Transform(p.ThumbDistal, scale, mirror), ThumbTip = Transform(p.ThumbTip, scale, mirror),
        Index = Transform(p.Index, scale, mirror), Middle = Transform(p.Middle, scale, mirror),
        Ring = Transform(p.Ring, scale, mirror), Pinky = Transform(p.Pinky, scale, mirror)
    };

    public static void Main()
    {
        Test("fully extended, separated hand is open", () => Check(ProductOpenHandReleasePolicy.IsFullyOpen(Open()), "open hand rejected"));
        Test("Meta v72 default open skeleton is accepted", () => {
            // Wrist-space positions reconstructed from parent-local poses in the
            // installed SDK OVRHandPrimitives.HandSkeleton.DefaultLeftSkeleton.
            var pose = new HandPose {
                Wrist = new Point(0, 0, 0),
                ThumbProximal = new Point(-0.05921866f, 0.03430764f, -0.04495573f),
                ThumbDistal = new Point(-0.08312329f, 0.04371182f, -0.06691260f),
                ThumbTip = new Point(-0.09689635f, 0.05140439f, -0.08581597f),
                Index = new Finger(new Point(-0.09599624f, 0.00731646f, -0.02355068f),
                    new Point(-0.13375447f, 0.01055046f, -0.02202193f), new Point(-0.15792006f, 0.01276904f, -0.02069162f),
                    new Point(-0.18003035f, 0.01057346f, -0.01793965f)),
                Middle = new Finger(new Point(-0.09564661f, 0.00254316f, -0.00172591f),
                    new Point(-0.13811552f, 0.00702145f, 0.00264029f), new Point(-0.16535562f, 0.00979278f, 0.00568592f),
                    new Point(-0.18986251f, 0.00659139f, 0.00940073f)),
                Ring = new Finger(new Point(-0.08869380f, 0.00652931f, 0.01746524f),
                    new Point(-0.12631444f, 0.01088481f, 0.02676108f), new Point(-0.15188791f, 0.01416862f, 0.03319218f),
                    new Point(-0.17568831f, 0.01420778f, 0.03847926f)),
                Pinky = new Finger(new Point(-0.07789586f, 0.01369118f, 0.03505407f),
                    new Point(-0.10740295f, 0.01811726f, 0.04236746f), new Point(-0.12640320f, 0.02097189f, 0.04895485f),
                    new Point(-0.14762875f, 0.02119369f, 0.05457246f))
            };
            Check(ProductOpenHandReleasePolicy.IsFullyOpen(pose), "SDK authored open pose rejected");
            Check(ProductOpenHandReleasePolicy.IsFullyOpen(Transform(pose, 1, true)), "mirrored SDK pose rejected");
        });
        Test("opening is invariant to left/right hand, rotation, translation and ordinary hand scale", () => {
            foreach (float scale in new[] { 0.8f, 1f, 1.2f }) foreach (bool mirror in new[] { false, true })
                Check(ProductOpenHandReleasePolicy.IsFullyOpen(Transform(Open(), scale, mirror)), "transformed open hand rejected");
        });
        Test("one curled finger rejects full opening even without pinch", () => {
            var pose = Open(); var f = pose.Middle;
            f.Distal = new Point(0, 0.105f, 0.025f); f.Tip = new Point(0, 0.085f, 0.04f); pose.Middle = f;
            Check(!ProductOpenHandReleasePolicy.IsFullyOpen(pose), "power grip treated as open");
        });
        Test("straight fingers folded at MCP around a wide bag remain a grip", () => {
            var pose = Open(); var f = pose.Index;
            f.Intermediate = new Point(-0.025f, 0.07f, 0.04f); f.Distal = new Point(-0.025f, 0.07f, 0.065f);
            f.Tip = new Point(-0.025f, 0.07f, 0.085f); pose.Index = f;
            Check(!ProductOpenHandReleasePolicy.IsFullyOpen(pose), "MCP flexion ignored");
        });
        Test("curled thumb rejects opening", () => {
            var pose = Open(); pose.ThumbTip = new Point(-0.055f, 0.03f, 0.025f);
            Check(!ProductOpenHandReleasePolicy.IsFullyOpen(pose), "thumb curl ignored");
        });
        Test("extended thumb against the palm is insufficient", () => {
            var pose = Open(); pose.ThumbProximal = new Point(-0.06f, 0.07f, 0);
            pose.ThumbDistal = new Point(-0.04f, 0.07f, 0); pose.ThumbTip = new Point(-0.025f, 0.07f, 0);
            Check(!ProductOpenHandReleasePolicy.IsFullyOpen(pose), "thumb separation ignored");
        });
        Test("missing, degenerate and non-finite joints fail closed", () => {
            Check(!ProductOpenHandReleasePolicy.IsFullyOpen(default), "empty pose accepted");
            var pose = Open(); pose.Index.Tip = pose.Index.Distal;
            Check(!ProductOpenHandReleasePolicy.IsFullyOpen(pose), "zero bone accepted");
            pose = Open(); pose.ThumbTip.X = float.NaN;
            Check(!ProductOpenHandReleasePolicy.IsFullyOpen(pose), "NaN accepted");
            pose = Open(); pose.Pinky.Intermediate.Z = float.PositiveInfinity;
            Check(!ProductOpenHandReleasePolicy.IsFullyOpen(pose), "infinite joint accepted");
        });
        Test("fresh open evidence releases once after the hold interval", () => {
            var policy = new ProductOpenHandReleasePolicy();
            for (int i = 0; i < 5; ++i) Check(!policy.Observe(i, i * 0.05, true, true), "early release");
            Check(policy.Observe(5, 0.25, true, true), "no release");
            Check(!policy.Observe(6, 0.3, true, true), "repeated release");
        });
        Test("duplicate data versions cannot use elapsed wall time to release", () => {
            var policy = new ProductOpenHandReleasePolicy();
            for (int i = 0; i < 30; ++i) Check(!policy.Observe(1, i * 0.05, true, true), "stale pose released");
            Check(Feed(policy, 2, 2), "fresh recovery failed");
        });
        Test("out-of-order data cannot advance release", () => {
            var policy = new ProductOpenHandReleasePolicy(); policy.Observe(100, 0, true, true);
            for (int i = 0; i < 10; ++i) Check(!policy.Observe(90 + i, 0.05 + i * 0.05, true, true), "old data released");
            Check(Feed(policy, 101, 1), "new data failed after stale samples");
        });
        Test("invalid/low confidence tracking breaks continuity", () => {
            var policy = new ProductOpenHandReleasePolicy();
            policy.Observe(1, 0, true, true); policy.Observe(2, 0.05, true, true); policy.Observe(3, 0.10, true, true);
            Check(!policy.Observe(4, 0.15, false, true), "invalid sample released");
            for (int i = 0; i < 5; ++i) Check(!policy.Observe(5 + i, 0.2 + i * 0.05, true, true), "invalid gap bridged");
            Check(policy.Observe(10, 0.46, true, true), "valid new interval failed");
        });
        Test("brief opening then re-grip cannot accumulate a release", () => {
            var policy = new ProductOpenHandReleasePolicy();
            for (int i = 0; i < 30; ++i)
                Check(!policy.Observe(i, i * 0.05, true, i % 4 != 3), "partial openings accumulated");
        });
        Test("tracking provider version restart needs fresh evidence but can recover", () => {
            var policy = new ProductOpenHandReleasePolicy();
            policy.Observe(1000, 0, true, true); policy.Observe(1001, 0.05, true, true);
            Check(!policy.Observe(0, 0.1, false, false), "tracking loss released");
            Check(!policy.Observe(1, 1, true, true), "restarted provider released immediately");
            Check(Feed(policy, 2, 1.05), "version restart prevented recovery");
        });
        Test("a tracking outage requires a new uninterrupted opening", () => {
            var policy = new ProductOpenHandReleasePolicy();
            policy.Observe(1, 0, true, true); policy.Observe(2, 0.05, true, true); policy.Observe(3, 0.1, true, true);
            Check(!policy.Observe(4, 1, true, true), "outage credited as open time");
            Check(!policy.Observe(5, 1.05, true, true), "early release after outage");
            Check(Feed(policy, 6, 1.1), "recovered tracking failed");
        });
        Test("backwards or non-finite clocks cannot satisfy a hold", () => {
            var policy = new ProductOpenHandReleasePolicy(); policy.Observe(1, 1, true, true);
            Check(!policy.Observe(2, 0.5, true, true), "backwards clock released");
            Check(!policy.Observe(3, double.NaN, true, true), "NaN clock released");
            Check(!policy.Observe(4, double.PositiveInfinity, true, true), "infinite clock released");
            Check(Feed(policy, 5, 2), "clock recovery failed");
        });
        Test("new selection starts fresh and permits another normal recovery", () => {
            var policy = new ProductOpenHandReleasePolicy(); Check(Feed(policy), "first recovery failed");
            policy.Reset(); Check(!policy.Observe(10, 5, true, true), "old opening carried into new selection");
            Check(Feed(policy, 11, 5.05), "second recovery failed");
        });
        Test("left and right hand selection evidence stays independent", () => {
            var left = new ProductOpenHandReleasePolicy(); var right = new ProductOpenHandReleasePolicy();
            Check(Feed(left), "left did not release");
            for (int i = 0; i < 20; ++i) Check(!right.Observe(i, i * 0.05, true, false), "left released right");
            Check(Feed(right, 20, 1), "right could not release later");
        });
        Test("version counter wrapping is still fresh data", () => {
            var policy = new ProductOpenHandReleasePolicy();
            bool result = false;
            for (int i = 0; i < 7; ++i) result |= policy.Observe(unchecked(int.MaxValue - 2 + i), i * 0.05, true, true);
            Check(result, "counter wrapping blocked release");
        });
        Console.WriteLine("Passed " + s_Passed + "/" + s_Passed + " product grab recovery checks.");
    }
}
