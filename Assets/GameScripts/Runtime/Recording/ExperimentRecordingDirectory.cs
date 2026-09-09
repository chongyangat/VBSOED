using System;
using System.Globalization;
using System.IO;

namespace GameMain
{
    /// <summary>
    /// Reserves an experiment directory for calibration before Record is pressed.
    /// The next recording consumes that reservation; subsequent recordings get new directories.
    /// This class does not start recording, write samples, or move/delete existing data.
    /// </summary>
    public sealed class ExperimentRecordingDirectory
    {
        // Also prevents two instances in this process allocating the same timestamp directory.
        // Directory allocation is not intended to coordinate independent application processes.
        private static readonly object DirectoryGate = new object();
        private static readonly StringComparer RootComparer = Path.DirectorySeparatorChar == '\\'
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;

        private readonly Func<DateTime> now;
        private string pendingRoot;
        private string pendingDirectory;

        public ExperimentRecordingDirectory() : this(() => DateTime.Now)
        {
        }

        public ExperimentRecordingDirectory(Func<DateTime> now)
        {
            this.now = now ?? throw new ArgumentNullException(nameof(now));
        }

        /// <summary>
        /// Announces a save-root selection even when neither calibration nor recording starts.
        /// Switching away abandons the old reservation immediately without creating directories.
        /// </summary>
        public void SelectSaveRoot(string saveRoot)
        {
            string root = NormalizeRoot(saveRoot);
            lock (DirectoryGate)
                DiscardReservationForDifferentRoot(root);
        }

        /// <summary>
        /// Returns the session that the next Record will use. Repeated calibration attempts
        /// under the same save root share this session, but keep their own calibration files.
        /// </summary>
        public string PrepareCalibration(string saveRoot)
        {
            string root = NormalizeRoot(saveRoot);
            lock (DirectoryGate)
            {
                DiscardReservationForDifferentRoot(root);
                Directory.CreateDirectory(root);
                if (TryUsePendingDirectory(out string directory))
                    return directory;

                directory = CreateSessionDirectory(root);
                pendingRoot = root;
                pendingDirectory = directory;
                return directory;
            }
        }

        /// <summary>
        /// Returns and consumes a calibration reservation, or creates a fresh session.
        /// Consuming does not remove the directory or any files already written in it.
        /// </summary>
        public string BeginRecording(string saveRoot)
        {
            string root = NormalizeRoot(saveRoot);
            lock (DirectoryGate)
            {
                DiscardReservationForDifferentRoot(root);
                Directory.CreateDirectory(root);
                string directory;
                if (!TryUsePendingDirectory(out directory))
                    directory = CreateSessionDirectory(root);

                ClearPendingCalibrationCore();
                return directory;
            }
        }

        /// <summary>Abandons only the in-memory reservation; existing data is never deleted.</summary>
        public void ClearPendingCalibration()
        {
            lock (DirectoryGate)
                ClearPendingCalibrationCore();
        }

        private static string NormalizeRoot(string saveRoot)
        {
            if (string.IsNullOrWhiteSpace(saveRoot))
                throw new ArgumentException("The recording save root must not be empty.", nameof(saveRoot));

            string fullPath = Path.GetFullPath(saveRoot);
            string pathRoot = Path.GetPathRoot(fullPath);
            int rootLength = pathRoot == null ? 0 : pathRoot.Length;
            int length = fullPath.Length;
            while (length > rootLength && IsDirectorySeparator(fullPath[length - 1]))
                length--;
            string normalized = fullPath.Substring(0, length);
            if (File.Exists(normalized))
                throw new IOException("The recording save root is a file: " + normalized);
            return normalized;
        }

        private static bool IsDirectorySeparator(char value)
        {
            return value == Path.DirectorySeparatorChar || value == Path.AltDirectorySeparatorChar;
        }

        private void DiscardReservationForDifferentRoot(string root)
        {
            if (!RootComparer.Equals(root, pendingRoot))
                ClearPendingCalibrationCore();
        }

        private bool TryUsePendingDirectory(out string directory)
        {
            directory = pendingDirectory;
            if (directory == null || File.Exists(directory))
                return false;

            // If an empty reservation was removed externally, recreate it without touching
            // any other path. A file occupying this name is never overwritten.
            Directory.CreateDirectory(directory);
            return true;
        }

        private string CreateSessionDirectory(string root)
        {
            string timestamp = now().ToString("yyyy-MM-dd_HH-mm-ss-fff", CultureInfo.InvariantCulture);
            for (int suffix = 0; suffix < int.MaxValue; suffix++)
            {
                string name = suffix == 0 ? timestamp : timestamp + "-" + suffix.ToString("D2", CultureInfo.InvariantCulture);
                string candidate = Path.Combine(root, name);
                if (Directory.Exists(candidate) || File.Exists(candidate))
                    continue;

                Directory.CreateDirectory(candidate);
                return candidate;
            }
            throw new IOException("No unused experiment directory name is available under " + root);
        }

        private void ClearPendingCalibrationCore()
        {
            pendingRoot = null;
            pendingDirectory = null;
        }
    }
}
