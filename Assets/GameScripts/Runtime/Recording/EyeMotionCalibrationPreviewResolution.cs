using System;

namespace GameMain
{
    /// <summary>Pixel budget for the PC monitor; independent of acquisition and Quest rendering.</summary>
    internal static class EyeMotionCalibrationPreviewResolution
    {
        public const int MinimumWidth = 1280;
        public const int MaximumWidth = 2560;
        private const int WidthStep = 320;
        private const double Supersampling = 1.25;

        public static int SelectWidth(double availableWidth, double availableHeight, int textureSizeLimit)
        {
            // Fit the same 16:9 image as the UI, rather than oversizing for its letterbox bars.
            double fittedWidth = Math.Min(availableWidth, availableHeight * 16d / 9d);
            if (double.IsNaN(fittedWidth) || double.IsInfinity(fittedWidth) || fittedWidth < 0d)
                fittedWidth = 0d;
            double requested = Math.Min(MaximumWidth, Math.Max(MinimumWidth, fittedWidth * Supersampling));
            int width = (int)Math.Ceiling(requested / WidthStep) * WidthStep;
            // Multiples of 16 retain an exact integer 16:9 height, including hardware fallback.
            int limit = Math.Max(16, Math.Min(MaximumWidth, textureSizeLimit) / 16 * 16);
            return Math.Min(width, limit);
        }

        public static bool ShouldResize(int currentWidth, int requestedWidth) =>
            currentWidth <= 0 || requestedWidth > currentWidth || requestedWidth <= currentWidth * 0.75;
    }
}
