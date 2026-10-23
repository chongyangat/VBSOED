# Windows native child-process regression smoke

The test executable links the production `DesktopChildProcess.cs` and defines
`UNITY_STANDALONE_WIN`, so it exercises the Win32 process path on Windows even
though the harness itself runs on .NET. It is complementary to, and does not
replace, a real Unity IL2CPP player check.

```powershell
dotnet build Tools/DesktopChildProcessSmoke/DesktopChildProcessSmoke.csproj -c Release
& Tools/DesktopChildProcessSmoke/bin/Release/net9.0/DesktopChildProcessSmoke.exe
```

Optional read-only check of a particular bundled ADB:

```powershell
& Tools/DesktopChildProcessSmoke/bin/Release/net9.0/DesktopChildProcessSmoke.exe --adb 'C:\path\platform-tools\adb.exe'
```

Fixtures are child modes of this executable. Tests cover argument quoting and
Unicode executable paths, large concurrent stdout/stderr, exit codes, native
creation errors, timeout/cancellation ownership, pre-cancellation, concurrent
commands, inherited pipes held by a grandchild, and explicit process lifecycles.
Only fixture processes started by this harness are terminated. The ADB check
only executes `devices -l`; it never restarts ADB or launches a Quest activity.

The linked production Quest launcher also runs with an injected fake ADB runner.
This validates unique authorized Quest Pro selection, exact launch arguments,
unauthorized/offline/multiple/non-Quest rejection, ADB errors and timeouts,
invalid serials, the `Status: ok` acknowledgement, and cancellation guards.
These launcher checks never execute an actual Quest launch command.
