using System;
using GameMain;

internal static class PreviewResolutionTests
{
    internal static void LetterboxedWindows()
    {
        int normal = Select(1280d, 720d);
        Equal(1600, normal, "720p display receives a modest resolution margin");
        Equal(normal, Select(3440d, 720d), "ultrawide letterbox bars do not consume render pixels");
        Equal(normal, Select(1280d, 1600d), "tall window bars do not consume render pixels");
        Equal(1280, Select(900d, 1600d), "portrait window remains constrained by visible image width");
    }

    internal static void MinimumAndMaximum()
    {
        Equal(1280, Select(320d, 180d), "small thumbnail retains a 720p backing image");
        Equal(1920, Select(1536d, 864d), "larger operator view gets a 1080p backing image");
        Equal(2560, Select(1920d, 1080d), "full HD monitor uses the bounded resolution margin");
        Equal(2560, Select(3840d, 2160d), "4K display does not request an unbounded texture");
        Equal(2560, Select(7680d, 4320d), "8K display has the same 1440p ceiling");
    }

    internal static void HardwareLimits()
    {
        foreach (int limit in new[] { 16, 255, 1000, 1024, 2048, 4096 })
        {
            int width = EyeMotionCalibrationPreviewResolution.SelectWidth(3840d, 2160d, limit);
            int height = width * 9 / 16;
            Check(width <= limit && height <= limit, "both dimensions fit GPU limit " + limit);
            Check(width > 0 && height > 0, "GPU fallback remains usable");
            Equal(width * 9, height * 16, "GPU fallback preserves exact aspect ratio");
            Check(width <= 2560, "hardware capacity cannot bypass the preview budget");
        }
        Equal(1024, EyeMotionCalibrationPreviewResolution.SelectWidth(1920d, 1080d, 1024),
            "GPU limit takes precedence over the normal 720p minimum");
    }

    internal static void UnavailableLayout()
    {
        var layouts = new (double Width, double Height)[] {
            (0d, 0d), (0d, 1080d), (1920d, 0d), (-20d, 1080d), (1920d, -20d),
            (double.NaN, 1080d), (1920d, double.NaN),
            (double.PositiveInfinity, double.PositiveInfinity),
            (double.NegativeInfinity, 1080d), (1920d, double.NegativeInfinity)
        };
        foreach (var layout in layouts)
            Equal(1280, Select(layout.Width, layout.Height), "unavailable layout falls back to a bounded baseline");
    }

    internal static void BoundaryJitter()
    {
        // Repeated one-pixel drags straddle quality tiers. A small downward
        // request must retain the last texture rather than alternate allocations.
        foreach (double boundary in new[] { 1024d, 1280d, 1536d, 1792d })
        {
            int current = Select(boundary - 1d, 2000d);
            int changes = 0;
            for (int i = 0; i < 20; i++)
            {
                int request = Select(boundary + (i % 2 == 0 ? 1d : -1d), 2000d);
                if (!EyeMotionCalibrationPreviewResolution.ShouldResize(current, request)) continue;
                current = request;
                changes++;
            }
            Equal(1, changes, "boundary drag upgrades once and does not churn render textures");
        }
    }

    internal static void GrowAndShrink()
    {
        int thumbnail = Select(320d, 180d);
        int fullScreen = Select(3840d, 2160d);
        int narrowWindow = Select(1536d, 864d);
        Check(EyeMotionCalibrationPreviewResolution.ShouldResize(0, thumbnail), "initial view obtains a texture");
        Check(EyeMotionCalibrationPreviewResolution.ShouldResize(thumbnail, fullScreen), "expansion immediately gains resolution");
        Check(!EyeMotionCalibrationPreviewResolution.ShouldResize(fullScreen, fullScreen), "steady size keeps its allocation");
        Check(EyeMotionCalibrationPreviewResolution.ShouldResize(fullScreen, narrowWindow), "substantial shrink releases the 1440p texture");
        Check(EyeMotionCalibrationPreviewResolution.ShouldResize(narrowWindow, thumbnail), "return to a thumbnail releases remaining excess pixels");
    }

    private static int Select(double width, double height) =>
        EyeMotionCalibrationPreviewResolution.SelectWidth(width, height, 16384);

    private static void Check(bool value, string message)
    { if (!value) throw new InvalidOperationException(message); }

    private static void Equal(int expected, int actual, string message)
    {
        if (expected != actual)
            throw new InvalidOperationException(message + ": expected " + expected + ", actual " + actual);
    }
}
