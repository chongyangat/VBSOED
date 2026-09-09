using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using GameMain;

internal static class Program
{
    private static readonly DateTime FixedNow = new DateTime(2026, 9, 9, 16, 18, 21, 123);
    private static readonly string Timestamp = FixedNow.ToString("yyyy-MM-dd_HH-mm-ss-fff", CultureInfo.InvariantCulture);
    private static readonly string Artifacts = Path.Combine(AppContext.BaseDirectory, "smoke-artifacts", DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N"));
    private static int passed;

    private static int Main()
    {
        try
        {
            Run("Calibration and next recording share a directory", CalibrationThenRecord);
            Run("Repeated calibrations reuse the reservation", RepeatedCalibration);
            Run("Later recordings never reuse a consumed session", SubsequentRecordings);
            Run("Changed root abandons old reservation without deleting data", ChangedRoot);
            Run("Returning to an old root does not revive its reservation", ReturnToOldRoot);
            Run("Browse A to B to A abandons the original reservation", SelectDifferentRoot);
            Run("Selecting an equivalent root keeps its reservation", SelectEquivalentRoot);
            Run("Selecting a root alone creates no directory", SelectWithoutCreating);
            Run("Invalid root selection preserves an existing reservation", SelectInvalidRoot);
            Run("Clear abandons reservation without deleting calibration data", ClearReservation);
            Run("Directory and file name collisions are skipped", NameCollisions);
            Run("Trailing separators and dot segments preserve reservation", NormalizeRoot);
            Run("Windows root comparison is case-insensitive", WindowsCase);
            Run("Relative roots return absolute paths", RelativeRoot);
            Run("Empty and invalid save roots are rejected", InvalidRoot);
            Run("Save root occupied by a file is rejected", FileRoot);
            Run("File replacing pending path is preserved and skipped", ReplacedPendingPath);
            Run("Running calibration can join its reserved recording only once", PreflightCalibrationThenRecord);
            Run("Completed calibration unlocks later recording without preflight allocation", PreflightNoRunningCalibration);
            Run("Preflight accepts equivalent roots and rejects a new root without mutation", PreflightEquivalentAndChangedRoot);
            Run("Preflight rejects missing or mismatched reservations", PreflightReservationOwnership);
            Run("Preflight never recreates missing directories or overwrites files", PreflightMissingDirectory);
            Run("Invalid preflight paths return reasons and preserve reservations", PreflightInvalidPaths);
            Run("Concurrent recordings use distinct directories", ConcurrentRecordings);
            Run("Multiple instances avoid same-process timestamp collisions", MultipleInstances);
            Console.WriteLine("PASS: " + passed + " tests. Artifacts: " + Artifacts);
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception);
            Console.Error.WriteLine("Artifacts retained: " + Artifacts);
            return 1;
        }
    }

    private static void Run(string name, Action test)
    {
        test();
        passed++;
        Console.WriteLine("PASS " + name);
    }

    private static string Root(string name) => Path.Combine(Artifacts, name);
    private static ExperimentRecordingDirectory NewDirectory() => new ExperimentRecordingDirectory(() => FixedNow);

    private static void CalibrationThenRecord()
    {
        var directory = NewDirectory();
        string calibration = directory.PrepareCalibration(Root("first"));
        Check(Path.IsPathRooted(calibration) && Directory.Exists(calibration), "Prepare must create an absolute session directory.");
        File.WriteAllText(Path.Combine(calibration, "calibration-marker.txt"), "preserve");
        Equal(calibration, directory.BeginRecording(Root("first")), "Record must consume the calibration session.");
        Equal("preserve", File.ReadAllText(Path.Combine(calibration, "calibration-marker.txt")), "Record must preserve calibration files.");
        Equal(Timestamp, Path.GetFileName(calibration), "Session timestamp format changed.");
    }

    private static void RepeatedCalibration()
    {
        var directory = NewDirectory();
        string first = directory.PrepareCalibration(Root("repeat"));
        for (int index = 0; index < 3; index++)
            Equal(first, directory.PrepareCalibration(Root("repeat")), "Calibration retry should reuse its session.");
        Equal(1, Directory.GetDirectories(Root("repeat")).Length, "Retry created extra sessions.");
    }

    private static void SubsequentRecordings()
    {
        var directory = NewDirectory();
        string first = directory.PrepareCalibration(Root("consecutive"));
        Equal(first, directory.BeginRecording(Root("consecutive")), "First recording should use reservation.");
        string second = directory.BeginRecording(Root("consecutive"));
        string third = directory.BeginRecording(Root("consecutive"));
        Check(first != second && first != third && second != third, "Consecutive recordings reused a session.");
        Equal(Timestamp + "-01", Path.GetFileName(second), "First collision suffix changed.");
        Equal(Timestamp + "-02", Path.GetFileName(third), "Second collision suffix changed.");
        string newCalibration = directory.PrepareCalibration(Root("consecutive"));
        Check(newCalibration != third, "Calibration after a recording must reserve the next experiment.");
    }

    private static void ChangedRoot()
    {
        var directory = NewDirectory();
        string original = directory.PrepareCalibration(Root("root-a"));
        File.WriteAllText(Path.Combine(original, "keep.txt"), "keep");
        string recorded = directory.BeginRecording(Root("root-b"));
        Equal(Path.GetFullPath(Root("root-b")), Path.GetDirectoryName(recorded), "Recording used previous save root.");
        Equal("keep", File.ReadAllText(Path.Combine(original, "keep.txt")), "Root change removed original files.");
    }

    private static void ReturnToOldRoot()
    {
        var directory = NewDirectory();
        string original = directory.PrepareCalibration(Root("return-a"));
        directory.PrepareCalibration(Root("return-b"));
        string next = directory.PrepareCalibration(Root("return-a"));
        Check(original != next, "Old reservation revived after selecting another root.");
        Check(Directory.Exists(original), "Old directory was deleted.");
    }

    private static void ClearReservation()
    {
        var directory = NewDirectory();
        string original = directory.PrepareCalibration(Root("clear"));
        File.WriteAllText(Path.Combine(original, "keep.txt"), "keep");
        directory.ClearPendingCalibration();
        directory.ClearPendingCalibration();
        string next = directory.BeginRecording(Root("clear"));
        Check(original != next, "Clear did not abandon reservation.");
        Equal("keep", File.ReadAllText(Path.Combine(original, "keep.txt")), "Clear removed existing calibration data.");
    }

    private static void SelectDifferentRoot()
    {
        var directory = NewDirectory();
        string rootA = Root("select-a");
        string rootB = Root("select-b");
        string original = directory.PrepareCalibration(rootA);
        File.WriteAllText(Path.Combine(original, "keep.txt"), "keep");
        directory.SelectSaveRoot(rootB);
        directory.SelectSaveRoot(rootA);
        string next = directory.BeginRecording(rootA);
        Check(original != next, "Browse A to B to A revived the abandoned reservation.");
        Equal("keep", File.ReadAllText(Path.Combine(original, "keep.txt")), "Browse removed existing calibration data.");
        Check(!Directory.Exists(rootB), "Browse created an unused directory.");
    }

    private static void SelectEquivalentRoot()
    {
        var directory = NewDirectory();
        string root = Root("select-equivalent");
        string original = directory.PrepareCalibration(root);
        string equivalent = Path.Combine(root, "ignored", "..", ".") + Path.DirectorySeparatorChar;
        directory.SelectSaveRoot(equivalent);
        if (Path.DirectorySeparatorChar == '\\')
            directory.SelectSaveRoot(root.ToUpperInvariant());
        Equal(original, directory.BeginRecording(root), "Selecting equivalent root cleared its reservation.");
    }

    private static void SelectWithoutCreating()
    {
        var directory = NewDirectory();
        string root = Root("select-only");
        directory.SelectSaveRoot(root);
        Check(!Directory.Exists(root), "Selecting a root must not create it.");
    }

    private static void SelectInvalidRoot()
    {
        var directory = NewDirectory();
        string root = Root("select-valid");
        string original = directory.PrepareCalibration(root);
        string file = Root("select-file");
        File.WriteAllText(file, "keep");
        Throws<ArgumentException>(() => directory.SelectSaveRoot(null));
        Throws<ArgumentException>(() => directory.SelectSaveRoot(" \t"));
        Throws<IOException>(() => directory.SelectSaveRoot(file));
        Equal(original, directory.BeginRecording(root), "Invalid selection cleared the existing reservation.");
    }

    private static void NameCollisions()
    {
        string root = Root("collisions");
        Directory.CreateDirectory(Path.Combine(root, Timestamp));
        File.WriteAllText(Path.Combine(root, Timestamp + "-01"), "collision");
        Directory.CreateDirectory(Path.Combine(root, Timestamp + "-02"));
        string next = NewDirectory().BeginRecording(root);
        Equal(Timestamp + "-03", Path.GetFileName(next), "Existing directory/file names were reused.");
        Equal("collision", File.ReadAllText(Path.Combine(root, Timestamp + "-01")), "Collision file overwritten.");
    }

    private static void NormalizeRoot()
    {
        string root = Root("normalize");
        var directory = NewDirectory();
        string original = directory.PrepareCalibration(root + Path.DirectorySeparatorChar);
        string equivalent = Path.Combine(root, "ignored", "..", ".") + Path.DirectorySeparatorChar;
        Equal(original, directory.BeginRecording(equivalent), "Equivalent normalized root did not reuse reservation.");
    }

    private static void WindowsCase()
    {
        if (Path.DirectorySeparatorChar != '\\')
            return;
        string root = Root("case-check");
        var directory = NewDirectory();
        string original = directory.PrepareCalibration(root);
        Equal(original, directory.BeginRecording(root.ToUpperInvariant()), "Windows case variants did not share reservation.");
    }

    private static void RelativeRoot()
    {
        string root = Root("relative");
        string relative = Path.GetRelativePath(Environment.CurrentDirectory, root);
        string recorded = NewDirectory().BeginRecording(relative);
        Check(Path.IsPathRooted(recorded), "Relative input returned relative session path.");
        Equal(Path.GetFullPath(root), Path.GetDirectoryName(recorded), "Relative root resolved incorrectly.");
    }

    private static void InvalidRoot()
    {
        var directory = NewDirectory();
        Throws<ArgumentException>(() => directory.PrepareCalibration(null));
        Throws<ArgumentException>(() => directory.BeginRecording(""));
        Throws<ArgumentException>(() => directory.BeginRecording(" \t"));
        Throws<ArgumentException>(() => directory.BeginRecording(Root("invalid\0")));
        Throws<ArgumentNullException>(() => new ExperimentRecordingDirectory(null));
    }

    private static void FileRoot()
    {
        string root = Root("file-root");
        Directory.CreateDirectory(Artifacts);
        File.WriteAllText(root, "preserve");
        Throws<IOException>(() => NewDirectory().PrepareCalibration(root));
        Equal("preserve", File.ReadAllText(root), "Root file overwritten.");
    }

    private static void ReplacedPendingPath()
    {
        var directory = NewDirectory();
        string root = Root("replaced");
        string first = directory.PrepareCalibration(root);
        // Only this test's newly created, empty directory is removed, non-recursively.
        Directory.Delete(first);
        File.WriteAllText(first, "external file");
        string next = directory.BeginRecording(root);
        Check(first != next, "Pending path occupied by a file was reused.");
        Equal("external file", File.ReadAllText(first), "Pending path file overwritten.");
    }

    private static void PreflightCalibrationThenRecord()
    {
        var directory = NewDirectory();
        string root = Root("preflight-calibration-first");
        string calibration = directory.PrepareCalibration(root);
        for (int index = 0; index < 3; index++)
        {
            Check(directory.CanBeginRecording(root, calibration, out string reason), "Running reserved calibration should allow Record: " + reason);
            Check(string.IsNullOrEmpty(reason), "Successful preflight must not retain a failure reason.");
        }
        Equal(1, Directory.GetDirectories(root).Length, "Preflight created additional recording directories.");
        Equal(calibration, directory.BeginRecording(root), "Preflight consumed the reservation before Record.");
        Check(!directory.CanBeginRecording(root, calibration, out string blocked), "Running calibration must not span a second recording after reservation consumption.");
        Check(!string.IsNullOrEmpty(blocked), "Consumed reservation refusal must explain the problem.");
        Equal(1, Directory.GetDirectories(root).Length, "Refused preflight allocated a recording directory.");
    }

    private static void PreflightNoRunningCalibration()
    {
        var directory = NewDirectory();
        string root = Root("preflight-no-calibration");
        Check(directory.CanBeginRecording(root, null, out string reason), "Ordinary recording should be allowed: " + reason);
        Check(directory.CanBeginRecording(root, "", out reason), "Empty running path should mean no calibration: " + reason);
        Check(!Directory.Exists(root), "Preflight without calibration must not create the save root.");
        string first = directory.PrepareCalibration(root);
        Equal(first, directory.BeginRecording(root), "Reserved session was not consumed.");
        Check(directory.CanBeginRecording(root, null, out reason), "Finishing or cancelling calibration should unlock the next recording: " + reason);
        Equal(1, Directory.GetDirectories(root).Length, "Unlocking preflight allocated a recording directory.");
        string next = directory.BeginRecording(root);
        Check(first != next, "Next recording reused a consumed session after calibration ended.");
    }

    private static void PreflightEquivalentAndChangedRoot()
    {
        var directory = NewDirectory();
        string root = Root("preflight-equivalent");
        string calibration = directory.PrepareCalibration(root);
        string equivalentRoot = Path.Combine(root, "ignored", "..", ".") + Path.DirectorySeparatorChar;
        string equivalentCalibration = Path.Combine(calibration, "ignored", "..", ".") + Path.DirectorySeparatorChar;
        Check(directory.CanBeginRecording(equivalentRoot, equivalentCalibration, out string reason), "Normalized equivalent paths should pass preflight: " + reason);
        if (Path.DirectorySeparatorChar == '\\')
            Check(directory.CanBeginRecording(root.ToUpperInvariant(), calibration.ToUpperInvariant(), out reason), "Windows case variants should pass preflight: " + reason);
        string newRoot = Root("preflight-different-root");
        Check(!directory.CanBeginRecording(newRoot, calibration, out reason), "Running calibration must not join a recording under a new save root.");
        Check(!string.IsNullOrEmpty(reason), "Root mismatch needs a failure reason.");
        Check(!Directory.Exists(newRoot), "Refused preflight created the new save root.");
        Check(directory.CanBeginRecording(root, calibration, out reason), "Checking another root must not clear the original reservation: " + reason);
        Equal(calibration, directory.BeginRecording(root), "Read-only root check abandoned the original reservation.");
    }

    private static void PreflightReservationOwnership()
    {
        var directory = NewDirectory();
        string root = Root("preflight-ownership");
        string orphan = Path.Combine(root, "orphan");
        Directory.CreateDirectory(orphan);
        File.WriteAllText(Path.Combine(orphan, "keep.txt"), "keep");
        Check(!directory.CanBeginRecording(root, orphan, out string reason), "An existing directory alone must not count as an in-memory reservation.");
        Check(!string.IsNullOrEmpty(reason), "Missing reservation needs a failure reason.");
        string calibration = directory.PrepareCalibration(root);
        Check(!directory.CanBeginRecording(root, orphan, out reason), "A different running calibration must not take another session's reservation.");
        Check(directory.CanBeginRecording(root, calibration, out reason), "Mismatched running path must not mutate reservation: " + reason);
        Equal(calibration, directory.BeginRecording(root), "Mismatched running path consumed the reservation.");
        string nextCalibration = directory.PrepareCalibration(root);
        directory.ClearPendingCalibration();
        Check(!directory.CanBeginRecording(root, nextCalibration, out reason), "Explicitly cleared reservation must not be revived by preflight.");
        Equal("keep", File.ReadAllText(Path.Combine(orphan, "keep.txt")), "Preflight changed existing calibration data.");
    }

    private static void PreflightMissingDirectory()
    {
        var directory = NewDirectory();
        string root = Root("preflight-missing-directory");
        string calibration = directory.PrepareCalibration(root);
        // These are only this test's new, empty directories; removal is non-recursive.
        Directory.Delete(calibration);
        Check(!directory.CanBeginRecording(root, calibration, out string reason), "Preflight must reject a missing running calibration directory.");
        Check(!string.IsNullOrEmpty(reason), "Missing running directory needs a failure reason.");
        Check(!Directory.Exists(calibration), "Preflight recreated a missing running calibration directory.");
        Directory.CreateDirectory(calibration);
        Check(directory.CanBeginRecording(root, calibration, out reason), "Missing-directory check must not clear the reservation: " + reason);
        Directory.Delete(calibration);
        File.WriteAllText(calibration, "external replacement");
        Check(!directory.CanBeginRecording(root, calibration, out reason), "Preflight must reject a running directory replaced by a file.");
        Check(!string.IsNullOrEmpty(reason), "Replaced running directory needs a failure reason.");
        Equal("external replacement", File.ReadAllText(calibration), "Preflight overwrote the replacement file.");
        Check(directory.CanBeginRecording(root, null, out reason), "Ended calibration should use normal recording allocation even after path replacement: " + reason);
        string next = directory.BeginRecording(root);
        Check(next != calibration, "BeginRecording no longer skips a reservation replaced by a file.");
        Equal("external replacement", File.ReadAllText(calibration), "BeginRecording overwrote the replacement file.");
    }

    private static void PreflightInvalidPaths()
    {
        var directory = NewDirectory();
        string root = Root("preflight-invalid");
        string calibration = directory.PrepareCalibration(root);
        string fileRoot = Root("preflight-file-root");
        File.WriteAllText(fileRoot, "keep");
        foreach (string invalid in new[] { null, "", " \t", Root("invalid-preflight\0"), fileRoot })
        {
            Check(!directory.CanBeginRecording(invalid, null, out string reason), "Invalid save root should fail preflight without throwing.");
            Check(!string.IsNullOrEmpty(reason), "Invalid save root must supply a failure reason.");
            Check(!directory.CanBeginRecording(invalid, calibration, out reason), "Running calibration must not bypass invalid save-root checks.");
        }
        foreach (string invalid in new[] { " \t", Root("invalid-running\0"), fileRoot })
        {
            Check(!directory.CanBeginRecording(root, invalid, out string reason), "Invalid running path should fail preflight without throwing.");
            Check(!string.IsNullOrEmpty(reason), "Invalid running path must supply a failure reason.");
        }
        Check(directory.CanBeginRecording(root, calibration, out string ready), "Invalid preflight must preserve the existing reservation: " + ready);
        Equal(calibration, directory.BeginRecording(root), "Invalid preflight mutated the pending reservation.");
        Equal("keep", File.ReadAllText(fileRoot), "Preflight changed the invalid root file.");
    }

    private static void ConcurrentRecordings()
    {
        var directory = NewDirectory();
        string root = Root("parallel");
        var results = new string[20];
        Parallel.For(0, results.Length, index => results[index] = directory.BeginRecording(root));
        Equal(results.Length, new HashSet<string>(results).Count, "Concurrent recordings shared directory.");
    }

    private static void MultipleInstances()
    {
        string root = Root("instances");
        var results = new string[20];
        Parallel.For(0, results.Length, index => results[index] = NewDirectory().BeginRecording(root));
        Equal(results.Length, new HashSet<string>(results).Count, "Separate helpers in same process shared directory.");
    }

    private static void Equal<T>(T expected, T actual, string message)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException(message + " Expected: " + expected + "; actual: " + actual);
    }

    private static void Check(bool value, string message)
    {
        if (!value)
            throw new InvalidOperationException(message);
    }

    private static void Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException("Expected " + typeof(T).Name);
    }
}
