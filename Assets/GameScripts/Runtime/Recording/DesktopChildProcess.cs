using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace GameMain
{
    internal sealed class DesktopProcessResult
    {
        internal int ExitCode;
        internal bool TimedOut;
        internal string StandardOutput = "";
        internal string StandardError = "";
    }

    /// <summary>
    /// Windows child processes without System.Diagnostics.Process.Start, whose
    /// creation icalls are not implemented by the project's IL2CPP runtime.
    /// Owns only the process it creates; never searches for or kills a process tree.
    /// </summary>
    internal sealed class DesktopChildProcess : IDisposable
    {
        private const uint WaitObject0 = 0;
        private const uint WaitTimeout = 258;
        private const uint CreateNoWindow = 0x08000000;
        private const uint ExtendedStartupInfoPresent = 0x00080000;
        private const uint StartfUseStdHandles = 0x00000100;
        private const uint HandleFlagInherit = 1;
        private const int ErrorBrokenPipe = 109;
        private const int ErrorNoData = 232;
        private const int MaximumCapturedBytes = 16 * 1024 * 1024;
        private static readonly IntPtr InvalidHandle = new IntPtr(-1);
        private static readonly EnumWindowsCallback FindWindowCallback = FindMainWindow;
        private readonly object gate = new object();
        private IntPtr handle;
        private readonly uint processId;

        private DesktopChildProcess(IntPtr handle, uint processId)
        {
            this.handle = handle;
            this.processId = processId;
        }

        internal static DesktopChildProcess Start(string executable, string[] arguments,
            string workingDirectory = null, bool createNoWindow = true)
        {
            RequireWindows();
            IntPtr output;
            IntPtr error;
            return StartNative(executable, arguments, workingDirectory, createNoWindow, false, out output, out error);
        }

        internal bool HasExited
        {
            get { return WaitForExit(0); }
        }

        internal int ExitCode
        {
            get
            {
                lock (gate)
                {
                    RequireHandle();
                    if (!WaitForExit(0)) throw new InvalidOperationException("Child process has not exited.");
                    uint exitCode;
                    if (!GetExitCodeProcess(handle, out exitCode)) ThrowLastError("Read child process exit code");
                    return unchecked((int)exitCode);
                }
            }
        }

        internal bool WaitForExit(int milliseconds)
        {
            if (milliseconds < -1) throw new ArgumentOutOfRangeException(nameof(milliseconds));
            lock (gate)
            {
                RequireHandle();
                uint result = WaitForSingleObject(handle, milliseconds == -1 ? uint.MaxValue : (uint)milliseconds);
                if (result == WaitObject0) return true;
                if (result == WaitTimeout) return false;
                ThrowLastError("Wait for child process");
                return false;
            }
        }

        internal void Kill()
        {
            lock (gate)
            {
                RequireHandle();
                if (WaitForExit(0)) return;
                if (!TerminateProcess(handle, 1))
                {
                    int error = Marshal.GetLastWin32Error();
                    // The process can finish between the wait and termination.
                    if (!WaitForExit(0)) throw new Win32Exception(error, "Terminate owned child process failed.");
                }
            }
        }

        internal bool CloseMainWindow()
        {
            lock (gate)
            {
                RequireHandle();
                if (WaitForExit(0)) return false;
                var search = new WindowSearch { ProcessId = processId };
                GCHandle context = GCHandle.Alloc(search);
                try { EnumWindows(FindWindowCallback, GCHandle.ToIntPtr(context)); }
                finally { context.Free(); }
                return search.Window != IntPtr.Zero && PostMessageW(search.Window, 0x0010, IntPtr.Zero, IntPtr.Zero);
            }
        }

        public void Dispose()
        {
            lock (gate) { Close(ref handle); }
            GC.SuppressFinalize(this);
        }

        ~DesktopChildProcess() { Close(ref handle); }

        internal static Task<DesktopProcessResult> RunAsync(string executable, string[] arguments,
            int timeoutMilliseconds, CancellationToken cancellationToken)
        {
            return Task.Run(() => Run(executable, arguments, timeoutMilliseconds, cancellationToken), cancellationToken);
        }

        internal static DesktopProcessResult Run(string executable, string[] arguments,
            int timeoutMilliseconds, CancellationToken cancellationToken)
        {
            RequireWindows();
            if (timeoutMilliseconds < 1) throw new ArgumentOutOfRangeException(nameof(timeoutMilliseconds));
            cancellationToken.ThrowIfCancellationRequested();
            IntPtr outputPipe = IntPtr.Zero;
            IntPtr errorPipe = IntPtr.Zero;
            DesktopChildProcess process = null;
            using (var output = new MemoryStream())
            using (var error = new MemoryStream())
            {
                bool outputTruncated = false;
                bool errorTruncated = false;
                var buffer = new byte[16384];
                try
                {
                    process = StartNative(executable, arguments, null, true, true, out outputPipe, out errorPipe);
                    var elapsed = Stopwatch.StartNew();
                    bool timedOut = false;
                    while (true)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        // Bounded reads from BOTH streams before waiting: a full
                        // stderr pipe must not block a command writing stdout.
                        Drain(outputPipe, output, buffer, ref outputTruncated, 256 * 1024);
                        Drain(errorPipe, error, buffer, ref errorTruncated, 256 * 1024);
                        if (process.WaitForExit(0)) break;
                        if (elapsed.ElapsedMilliseconds >= timeoutMilliseconds)
                        {
                            timedOut = true;
                            process.Kill();
                            process.WaitForExit(1000);
                            break;
                        }
                        Thread.Sleep(10);
                    }
                    cancellationToken.ThrowIfCancellationRequested();
                    // ADB's separate daemon may inherit a pipe. Consume already
                    // buffered data, but never wait for that daemon to close EOF.
                    var drainTime = Stopwatch.StartNew();
                    do
                    {
                        int bytes = Drain(outputPipe, output, buffer, ref outputTruncated, 256 * 1024);
                        bytes += Drain(errorPipe, error, buffer, ref errorTruncated, 256 * 1024);
                        if (bytes == 0) break;
                        cancellationToken.ThrowIfCancellationRequested();
                    } while (drainTime.ElapsedMilliseconds < 250);
                    return new DesktopProcessResult {
                        ExitCode = process.HasExited ? process.ExitCode : -1,
                        TimedOut = timedOut,
                        StandardOutput = Decode(output, outputTruncated),
                        StandardError = Decode(error, errorTruncated)
                    };
                }
                finally
                {
                    if (process != null)
                    {
                        try
                        {
                            if (!process.HasExited) { process.Kill(); process.WaitForExit(1000); }
                        }
                        finally { process.Dispose(); Close(ref outputPipe); Close(ref errorPipe); }
                    }
                    else { Close(ref outputPipe); Close(ref errorPipe); }
                }
            }
        }

        internal static string QuoteArgument(string argument)
        {
            if (argument == null) throw new ArgumentNullException(nameof(argument));
            if (argument.IndexOf('\0') >= 0) throw new ArgumentException("A Windows command argument cannot contain NUL.", nameof(argument));
            var quoted = new StringBuilder("\"");
            int slashes = 0;
            foreach (char character in argument)
            {
                if (character == '\\') { slashes++; continue; }
                quoted.Append('\\', character == '"' ? slashes * 2 + 1 : slashes);
                quoted.Append(character);
                slashes = 0;
            }
            return quoted.Append('\\', slashes * 2).Append('"').ToString();
        }

        private static DesktopChildProcess StartNative(string executable, string[] arguments,
            string workingDirectory, bool createNoWindow, bool redirect, out IntPtr outputRead, out IntPtr errorRead)
        {
            if (string.IsNullOrWhiteSpace(executable)) throw new ArgumentException("Executable path is required.", nameof(executable));
            string fullExecutable = Path.GetFullPath(executable);
            var command = new StringBuilder(QuoteArgument(fullExecutable));
            foreach (string argument in arguments ?? new string[0]) command.Append(' ').Append(QuoteArgument(argument));
            if (command.Length >= 32767) throw new ArgumentException("Windows child command line exceeds 32766 characters.");
            outputRead = IntPtr.Zero;
            errorRead = IntPtr.Zero;
            IntPtr outputWrite = IntPtr.Zero;
            IntPtr errorWrite = IntPtr.Zero;
            IntPtr input = IntPtr.Zero;
            IntPtr attributes = IntPtr.Zero;
            IntPtr handleList = IntPtr.Zero;
            bool attributesInitialized = false;
            var info = new StartupInfoEx();
            var processInfo = new ProcessInformation();
            try
            {
                uint flags = createNoWindow ? CreateNoWindow : 0;
                info.StartupInfo.Size = (uint)Marshal.SizeOf(typeof(StartupInfo));
                if (redirect)
                {
                    CreateRedirectPipe(out outputRead, out outputWrite);
                    CreateRedirectPipe(out errorRead, out errorWrite);
                    var security = InheritableSecurity();
                    input = CreateFileW("NUL", 0x80000000, 3, ref security, 3, 0, IntPtr.Zero);
                    if (input == InvalidHandle) { input = IntPtr.Zero; ThrowLastError("Open child standard input"); }
                    info.StartupInfo.Flags = StartfUseStdHandles;
                    info.StartupInfo.StandardInput = input;
                    info.StartupInfo.StandardOutput = outputWrite;
                    info.StartupInfo.StandardError = errorWrite;

                    // HANDLE_LIST isolates concurrent ADB invocations: inheriting
                    // only these three handles prevents cross-command pipe leaks.
                    IntPtr size = IntPtr.Zero;
                    InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size);
                    if (size == IntPtr.Zero) ThrowLastError("Size child handle attribute list");
                    attributes = Marshal.AllocHGlobal(size);
                    if (!InitializeProcThreadAttributeList(attributes, 1, 0, ref size)) ThrowLastError("Initialize child handle attribute list");
                    attributesInitialized = true;
                    handleList = Marshal.AllocHGlobal(IntPtr.Size * 3);
                    Marshal.WriteIntPtr(handleList, 0, input);
                    Marshal.WriteIntPtr(handleList, IntPtr.Size, outputWrite);
                    Marshal.WriteIntPtr(handleList, IntPtr.Size * 2, errorWrite);
                    if (!UpdateProcThreadAttribute(attributes, 0, new IntPtr(0x00020002), handleList,
                        new IntPtr(IntPtr.Size * 3), IntPtr.Zero, IntPtr.Zero)) ThrowLastError("Set child inherited handles");
                    info.AttributeList = attributes;
                    info.StartupInfo.Size = (uint)Marshal.SizeOf(typeof(StartupInfoEx));
                    flags |= ExtendedStartupInfoPresent;
                }
                string directory = string.IsNullOrWhiteSpace(workingDirectory)
                    ? Path.GetDirectoryName(fullExecutable) : Path.GetFullPath(workingDirectory);
                if (!CreateProcessW(fullExecutable, command, IntPtr.Zero, IntPtr.Zero, redirect, flags,
                    IntPtr.Zero, directory, ref info, out processInfo))
                {
                    int nativeError = Marshal.GetLastWin32Error();
                    throw new Win32Exception(nativeError, "Cannot start child executable '" + fullExecutable +
                        "' (Win32 " + nativeError + "): " + new Win32Exception(nativeError).Message);
                }
                var result = new DesktopChildProcess(processInfo.Process, processInfo.ProcessId);
                processInfo.Process = IntPtr.Zero;
                return result;
            }
            catch
            {
                Close(ref outputRead);
                Close(ref errorRead);
                throw;
            }
            finally
            {
                Close(ref processInfo.Thread);
                Close(ref processInfo.Process);
                Close(ref outputWrite);
                Close(ref errorWrite);
                Close(ref input);
                if (attributesInitialized) DeleteProcThreadAttributeList(attributes);
                if (attributes != IntPtr.Zero) Marshal.FreeHGlobal(attributes);
                if (handleList != IntPtr.Zero) Marshal.FreeHGlobal(handleList);
            }
        }

        private static SecurityAttributes InheritableSecurity()
        {
            return new SecurityAttributes { Size = (uint)Marshal.SizeOf(typeof(SecurityAttributes)), InheritHandle = 1 };
        }

        private static void CreateRedirectPipe(out IntPtr read, out IntPtr write)
        {
            var security = InheritableSecurity();
            if (!CreatePipe(out read, out write, ref security, 0)) ThrowLastError("Create child output pipe");
            if (!SetHandleInformation(read, HandleFlagInherit, 0)) ThrowLastError("Protect parent output pipe");
        }

        private static int Drain(IntPtr pipe, MemoryStream destination, byte[] buffer, ref bool truncated, int budget)
        {
            int total = 0;
            while (total < budget)
            {
                uint available;
                if (!PeekNamedPipe(pipe, IntPtr.Zero, 0, IntPtr.Zero, out available, IntPtr.Zero))
                {
                    int error = Marshal.GetLastWin32Error();
                    if (error == ErrorBrokenPipe || error == ErrorNoData) break;
                    throw new Win32Exception(error, "Inspect child output pipe failed.");
                }
                if (available == 0) break;
                uint count = (uint)Math.Min(buffer.Length, Math.Min((long)available, budget - total));
                uint received;
                if (!ReadFile(pipe, buffer, count, out received, IntPtr.Zero))
                {
                    int error = Marshal.GetLastWin32Error();
                    if (error == ErrorBrokenPipe || error == ErrorNoData) break;
                    throw new Win32Exception(error, "Read child output pipe failed.");
                }
                if (received == 0) break;
                int keep = (int)Math.Min(received, MaximumCapturedBytes - destination.Length);
                if (keep > 0) destination.Write(buffer, 0, keep);
                if (keep < received) truncated = true;
                total += (int)received;
            }
            return total;
        }

        private static string Decode(MemoryStream stream, bool truncated)
        {
            string text = Encoding.UTF8.GetString(stream.GetBuffer(), 0, (int)stream.Length);
            return truncated ? text + "\n[Child process output truncated after 16 MiB.]" : text;
        }

        private static void RequireWindows()
        {
            if (Environment.OSVersion.Platform != PlatformID.Win32NT)
                throw new PlatformNotSupportedException("Desktop child-process control requires Windows.");
        }

        private void RequireHandle()
        {
            if (handle == IntPtr.Zero) throw new ObjectDisposedException(nameof(DesktopChildProcess));
        }

        private static void ThrowLastError(string action)
        {
            int error = Marshal.GetLastWin32Error();
            throw new Win32Exception(error, action + " failed (Win32 " + error + "): " + new Win32Exception(error).Message);
        }

        private static void Close(ref IntPtr value)
        {
            IntPtr closing = value;
            value = IntPtr.Zero;
            if (closing != IntPtr.Zero && closing != InvalidHandle) CloseHandle(closing);
        }

        private sealed class WindowSearch
        {
            internal uint ProcessId;
            internal IntPtr Window;
        }

#if ENABLE_IL2CPP
        [AOT.MonoPInvokeCallback(typeof(EnumWindowsCallback))]
#endif
        private static bool FindMainWindow(IntPtr window, IntPtr parameter)
        {
            // No exception may cross the unmanaged EnumWindows callback.
            try
            {
                var search = (WindowSearch)GCHandle.FromIntPtr(parameter).Target;
                uint id;
                GetWindowThreadProcessId(window, out id);
                if (id != search.ProcessId || !IsWindowVisible(window) || GetWindow(window, 4) != IntPtr.Zero) return true;
                search.Window = window;
                return false;
            }
            catch { return true; }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SecurityAttributes { internal uint Size; internal IntPtr Descriptor; internal int InheritHandle; }

        [StructLayout(LayoutKind.Sequential)]
        private struct StartupInfo
        {
            internal uint Size;
            internal IntPtr Reserved, Desktop, Title;
            internal uint X, Y, XSize, YSize, XCountChars, YCountChars, FillAttribute, Flags;
            internal ushort ShowWindow, Reserved2Size;
            internal IntPtr Reserved2, StandardInput, StandardOutput, StandardError;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct StartupInfoEx { internal StartupInfo StartupInfo; internal IntPtr AttributeList; }

        [StructLayout(LayoutKind.Sequential)]
        private struct ProcessInformation { internal IntPtr Process, Thread; internal uint ProcessId, ThreadId; }

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private delegate bool EnumWindowsCallback(IntPtr window, IntPtr parameter);

        [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CreateProcessW(string application, StringBuilder command,
            IntPtr processSecurity, IntPtr threadSecurity, [MarshalAs(UnmanagedType.Bool)] bool inheritHandles,
            uint flags, IntPtr environment, string currentDirectory, ref StartupInfoEx startupInfo, out ProcessInformation processInfo);
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CreatePipe(out IntPtr read, out IntPtr write, ref SecurityAttributes attributes, uint size);
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetHandleInformation(IntPtr handle, uint mask, uint flags);
        [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateFileW(string name, uint access, uint share, ref SecurityAttributes security,
            uint creation, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, uint flags, ref IntPtr size);
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UpdateProcThreadAttribute(IntPtr list, uint flags, IntPtr attribute, IntPtr value,
            IntPtr size, IntPtr previousValue, IntPtr returnSize);
        [DllImport("kernel32.dll")]
        private static extern void DeleteProcThreadAttributeList(IntPtr list);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetExitCodeProcess(IntPtr handle, out uint code);
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool TerminateProcess(IntPtr handle, uint code);
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool PeekNamedPipe(IntPtr pipe, IntPtr buffer, uint bufferSize, IntPtr read,
            out uint available, IntPtr left);
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ReadFile(IntPtr handle, [Out] byte[] buffer, uint count, out uint read, IntPtr overlapped);
        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool EnumWindows(EnumWindowsCallback callback, IntPtr parameter);
        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")]
        private static extern IntPtr GetWindow(IntPtr window, uint command);
        [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool PostMessageW(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
    }
}
