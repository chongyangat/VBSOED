param(
    [string]$ProjectPath = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path,
    [string]$UnityEditorPath = 'D:/Program Files/unity/2022.3.62f3/Editor',
    [ValidateSet('Desktop', 'Android', 'Both')]
    [string]$Profile = 'Both',
    [string]$FreshCompileRoot = ''
)

# Validate the real default assembly, not a hand-picked bridge-only stub.
# Keep its cached source list; fail loudly if any cached source disappeared.
# Outputs are confined to a fresh Temp directory. Library files are read-only.
$ErrorActionPreference = 'Stop'
$projectRoot = (Resolve-Path -LiteralPath $ProjectPath).Path
$compiler = Join-Path $UnityEditorPath 'Data/DotNetSdkRoslyn/csc.dll'
$runtime = Join-Path $UnityEditorPath 'Data/NetCoreRuntime/dotnet.exe'
if (!(Test-Path -LiteralPath $compiler) -or !(Test-Path -LiteralPath $runtime)) {
    throw 'Unity bundled Roslyn compiler/runtime was not found.'
}
$profiles = if ($Profile -eq 'Both') { @('Desktop', 'Android') } else { @($Profile) }
$freshNames = @('MetaQuestProEyeGazeUDP', 'GameMain.Runtime', 'GameLogic')
$bridgeSources = @(
    'Assets/GameScripts/TopAssembly/BridgeBaseAssembly/Network/EyeMotionCalibrationAlignmentGuard.cs',
    'Assets/GameScripts/TopAssembly/BridgeBaseAssembly/Network/EyeMotionCalibrationNokovBridge.cs'
)

function Test-CompleteFreshBuild([string]$directory) {
    $manifest = Join-Path $directory 'results.json'
    if (!(Test-Path -LiteralPath $manifest)) { return $false }
    try { $entries = @(Get-Content -LiteralPath $manifest -Raw | ConvertFrom-Json) }
    catch { return $false }
    foreach ($currentProfile in $profiles) {
        foreach ($assemblyName in $freshNames) {
            $matching = @($entries | Where-Object {
                $_.Profile -eq $currentProfile -and $_.Assembly -eq $assemblyName -and $_.ExitCode -eq 0
            })
            if ($matching.Count -ne 1) { return $false }
            foreach ($suffix in @('.dll', '.ref.dll')) {
                if (!(Test-Path -LiteralPath (Join-Path $directory ($currentProfile + '/' + $assemblyName + $suffix)))) {
                    return $false
                }
            }
        }
    }
    return $true
}

if ([string]::IsNullOrWhiteSpace($FreshCompileRoot)) {
    $freshBuilds = Join-Path $projectRoot 'Temp/LegacyEyeCaptureCompile'
    if (Test-Path -LiteralPath $freshBuilds) {
        foreach ($candidate in (Get-ChildItem -LiteralPath $freshBuilds -Directory | Sort-Object LastWriteTime -Descending)) {
            if (Test-CompleteFreshBuild $candidate.FullName) { $FreshCompileRoot = $candidate.FullName; break }
        }
    }
}
if ([string]::IsNullOrWhiteSpace($FreshCompileRoot) -or !(Test-CompleteFreshBuild $FreshCompileRoot)) {
    throw 'No complete fresh dependency build found. Run Tools/LegacyEyeCaptureCompile/Compile.ps1 -Profile Both first.'
}
$freshRoot = (Resolve-Path -LiteralPath $FreshCompileRoot).Path
$runId = (Get-Date).ToUniversalTime().ToString('yyyyMMddTHHmmssfffZ') + '_' + [Guid]::NewGuid().ToString('N')
$runRoot = Join-Path $projectRoot ('Temp/EyeMotionCalibrationCompile/' + $runId)
$null = New-Item -ItemType Directory -Path $runRoot
$utf8 = New-Object System.Text.UTF8Encoding($false)
$results = New-Object System.Collections.Generic.List[object]

Push-Location -LiteralPath $projectRoot
try {
    foreach ($currentProfile in $profiles) {
        $outputDirectory = Join-Path $runRoot $currentProfile
        $null = New-Item -ItemType Directory -Path $outputDirectory
        $candidates = Get-ChildItem -LiteralPath (Join-Path $projectRoot 'Library/Bee/artifacts') -Directory |
            Where-Object { $_.Name -like '*E.dag' } |
            ForEach-Object { Get-Item -LiteralPath (Join-Path $_.FullName 'Assembly-CSharp.rsp') -ErrorAction SilentlyContinue } |
            Sort-Object LastWriteTime -Descending
        $cachedResponse = $null
        foreach ($candidate in $candidates) {
            $candidateLines = [IO.File]::ReadAllLines($candidate.FullName)
            $isAndroid = $candidateLines -contains '-define:UNITY_ANDROID'
            $isManager = $candidateLines -contains '-define:MANAGER_SERVER'
            if (($currentProfile -eq 'Android' -and $isAndroid -and !$isManager) -or
                ($currentProfile -eq 'Desktop' -and !$isAndroid -and $isManager)) {
                $cachedResponse = $candidate; break
            }
        }
        if ($null -eq $cachedResponse) { throw "No appropriate cached $currentProfile Assembly-CSharp.rsp." }

        $freshReferences = @{}
        foreach ($assemblyName in $freshNames) {
            foreach ($suffix in @('.dll', '.ref.dll')) {
                $freshReferences[$assemblyName + $suffix] = Join-Path $freshRoot ($currentProfile + '/' + $assemblyName + $suffix)
            }
        }
        $responseLines = New-Object System.Collections.Generic.List[string]
        $sources = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
        $replacedReferences = New-Object System.Collections.Generic.List[string]
        foreach ($line in [IO.File]::ReadAllLines($cachedResponse.FullName)) {
            if ($line -match '^[-/]out:') {
                $responseLines.Add('-out:"' + (Join-Path $outputDirectory 'Assembly-CSharp.dll') + '"'); continue
            }
            if ($line -match '^[-/]refout:') {
                $responseLines.Add('-refout:"' + (Join-Path $outputDirectory 'Assembly-CSharp.ref.dll') + '"'); continue
            }
            if ($line -match '^"([^\"]+\.cs)"$') {
                $source = $Matches[1]
                if (!(Test-Path -LiteralPath $source -PathType Leaf)) {
                    throw "Cached default-assembly source is missing: $source (from $($cachedResponse.FullName)). No source was silently removed."
                }
                $absoluteSource = (Resolve-Path -LiteralPath $source).Path
                $null = $sources.Add($absoluteSource)
                $responseLines.Add('"' + $absoluteSource + '"'); continue
            }
            if ($line -match '^[-/](?:r|reference):"([^\"]+)"$') {
                $referenceName = [IO.Path]::GetFileName($Matches[1])
                if ($freshReferences.ContainsKey($referenceName)) {
                    $responseLines.Add('-r:"' + $freshReferences[$referenceName] + '"')
                    $replacedReferences.Add($referenceName); continue
                }
            }
            $responseLines.Add($line)
        }
        if ($sources.Count -eq 0) { throw 'No quoted C# source list found; this cache format needs explicit support.' }
        foreach ($bridge in $bridgeSources) {
            $absoluteBridge = (Resolve-Path -LiteralPath $bridge).Path
            if ($sources.Add($absoluteBridge)) { $responseLines.Add('"' + $absoluteBridge + '"') }
        }
        foreach ($required in @('GameMain.Runtime.ref.dll', 'MetaQuestProEyeGazeUDP.ref.dll')) {
            if (!$replacedReferences.Contains($required)) { throw "Expected dependency was not replaced with a fresh build: $required" }
        }
        $responsePath = Join-Path $outputDirectory 'Assembly-CSharp.rsp'
        [IO.File]::WriteAllLines($responsePath, $responseLines, $utf8)
        Write-Host "Compiling $currentProfile Assembly-CSharp ($($sources.Count) sources), including both EyeMotion bridges."
        Write-Host "Dependency build: $freshRoot"
        $compilerOutput = (& $runtime $compiler ('@' + $responsePath) 2>&1 | Out-String)
        $compilerExitCode = $LASTEXITCODE
        [IO.File]::WriteAllText((Join-Path $outputDirectory 'Assembly-CSharp.log'), $compilerOutput, $utf8)
        if ($compilerOutput) { Write-Host $compilerOutput }
        $results.Add([pscustomobject]@{
            Profile = $currentProfile; Assembly = 'Assembly-CSharp'; Sources = $sources.Count
            ExitCode = $compilerExitCode; CachedResponse = $cachedResponse.FullName
            FreshCompileRoot = $freshRoot; ReplacedReferences = @($replacedReferences)
            BridgeSourceHashes = @($bridgeSources | ForEach-Object {
                [pscustomobject]@{ Path = $_; Sha256 = (Get-FileHash -LiteralPath $_ -Algorithm SHA256).Hash }
            })
        })
        if ($compilerExitCode -ne 0) { throw "Compilation failed: $currentProfile Assembly-CSharp. See $outputDirectory" }
    }
    $results | Format-Table Profile, Assembly, Sources, ExitCode
    Write-Host "Bridge verification output: $runRoot"
}
finally {
    [IO.File]::WriteAllText((Join-Path $runRoot 'results.json'), ($results | ConvertTo-Json -Depth 6), $utf8)
    Pop-Location
}
