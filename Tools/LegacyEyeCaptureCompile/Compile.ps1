param(
    [string]$ProjectPath = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path,
    [string]$UnityEditorPath = 'D:/Program Files/unity/2022.3.62f3/Editor',
    [ValidateSet('Desktop', 'Android', 'Both')]
    [string]$Profile = 'Both'
)

# Compile production sources against Unity's cached, real reference assemblies.
# No Unity editor, asset import, Mirror Weaver, IL2CPP, or runtime tests are run.
# Only this run's unique Temp folder receives response files, logs, or assemblies.
$ErrorActionPreference = 'Stop'
$projectRoot = (Resolve-Path -LiteralPath $ProjectPath).Path
$compiler = Join-Path $UnityEditorPath 'Data/DotNetSdkRoslyn/csc.dll'
$runtime = Join-Path $UnityEditorPath 'Data/NetCoreRuntime/dotnet.exe'
if (!(Test-Path -LiteralPath $compiler) -or !(Test-Path -LiteralPath $runtime)) {
    throw 'Unity bundled Roslyn compiler/runtime was not found.'
}
$runId = (Get-Date).ToUniversalTime().ToString('yyyyMMddTHHmmssfffZ') + '_' + [Guid]::NewGuid().ToString('N')
$runRoot = Join-Path $projectRoot ('Temp/LegacyEyeCaptureCompile/' + $runId)
$null = New-Item -ItemType Directory -Path $runRoot
$assemblyRoots = [ordered]@{
    'MetaQuestProEyeGazeUDP' = 'Packages/MetaQuestPro/EyeGaze/UDP'
    'GameMain.Runtime' = 'Assets/GameScripts/Runtime'
    'GameLogic' = 'Assets/GameScripts/HotFix/GameLogic'
}
$profiles = if ($Profile -eq 'Both') { @('Desktop', 'Android') } else { @($Profile) }
$utf8 = New-Object System.Text.UTF8Encoding($false)
$results = New-Object System.Collections.Generic.List[object]

Push-Location -LiteralPath $projectRoot
try {
    foreach ($currentProfile in $profiles) {
        $outputDirectory = Join-Path $runRoot $currentProfile
        $null = New-Item -ItemType Directory -Path $outputDirectory
        $freshReferences = @{}
        foreach ($assemblyName in $assemblyRoots.Keys) {
            $candidates = Get-ChildItem -LiteralPath (Join-Path $projectRoot 'Library/Bee/artifacts') -Directory |
                Where-Object { $_.Name -like '*E.dag' } |
                ForEach-Object { Get-Item -LiteralPath (Join-Path $_.FullName ($assemblyName + '.rsp')) -ErrorAction SilentlyContinue } |
                Sort-Object LastWriteTime -Descending
            $cachedResponse = $null
            foreach ($candidate in $candidates) {
                $candidateLines = [IO.File]::ReadAllLines($candidate.FullName)
                $isAndroid = $candidateLines -contains '-define:UNITY_ANDROID'
                $isDesktopServer = $candidateLines -contains '-define:MANAGER_SERVER'
                if (($currentProfile -eq 'Android' -and $isAndroid) -or
                    ($currentProfile -eq 'Desktop' -and !$isAndroid -and $isDesktopServer)) {
                    $cachedResponse = $candidate
                    break
                }
            }
            if ($null -eq $cachedResponse) { throw "No cached $currentProfile response file for $assemblyName." }

            $outputAssembly = Join-Path $outputDirectory ($assemblyName + '.dll')
            $outputReference = Join-Path $outputDirectory ($assemblyName + '.ref.dll')
            $responseLines = New-Object System.Collections.Generic.List[string]
            foreach ($line in [IO.File]::ReadAllLines($cachedResponse.FullName)) {
                if ($line -match '^[-/]out:') { $responseLines.Add('-out:"' + $outputAssembly + '"'); continue }
                if ($line -match '^[-/]refout:') { $responseLines.Add('-refout:"' + $outputReference + '"'); continue }
                # Regenerate the source list from the owned asmdef root, so a Git
                # rollback cannot accidentally retain deleted sources in the rsp.
                if ($line -match '^"[^\"]+\.cs"$') { continue }
                if ($line -match '^[-/](?:r|reference):"([^\"]+)"$') {
                    $referenceName = [IO.Path]::GetFileName($Matches[1])
                    if ($freshReferences.ContainsKey($referenceName)) {
                        $responseLines.Add('-r:"' + $freshReferences[$referenceName] + '"')
                        continue
                    }
                }
                $responseLines.Add($line)
            }
            # The calibration-only render scope now explicitly references URP in
            # GameMain.Runtime.asmdef. A pre-change cached rsp lacks that new ref;
            # resolve its real reference DLL from the SAME Unity target cache.
            if ($assemblyName -eq 'GameMain.Runtime' -and
                !($responseLines | Where-Object { $_ -match '^[-/](?:r|reference):.*Unity\.RenderPipelines\.Universal\.Runtime(?:\.ref)?\.dll' })) {
                $urpReference = Join-Path $cachedResponse.DirectoryName 'Unity.RenderPipelines.Universal.Runtime.ref.dll'
                if (!(Test-Path -LiteralPath $urpReference)) { throw "Missing cached URP reference: $urpReference" }
                $responseLines.Add('-r:"' + $urpReference + '"')
            }
            # VisionSimulation uses URP's public RTHandle/Blitter/XR types from Core Runtime.
            if ($assemblyName -eq 'GameMain.Runtime' -and
                !($responseLines | Where-Object { $_ -match '^[-/](?:r|reference):.*Unity\.RenderPipelines\.Core\.Runtime(?:\.ref)?\.dll' })) {
                $coreReference = Join-Path $cachedResponse.DirectoryName 'Unity.RenderPipelines.Core.Runtime.ref.dll'
                if (!(Test-Path -LiteralPath $coreReference)) { throw "Missing cached Core reference: $coreReference" }
                $responseLines.Add('-r:"' + $coreReference + '"')
            }
            $sourceRoot = Join-Path $projectRoot $assemblyRoots[$assemblyName]
            $nestedAsmdefs = @(Get-ChildItem -LiteralPath $sourceRoot -Recurse -Filter '*.asmdef' |
                Where-Object { $_.DirectoryName -ne $sourceRoot })
            if ($nestedAsmdefs.Count -ne 0) { throw "Nested asmdefs need explicit source ownership: $sourceRoot" }
            $sources = @(Get-ChildItem -LiteralPath $sourceRoot -Recurse -Filter '*.cs' | Sort-Object FullName)
            foreach ($source in $sources) { $responseLines.Add('"' + $source.FullName + '"') }
            $responsePath = Join-Path $outputDirectory ($assemblyName + '.rsp')
            [IO.File]::WriteAllLines($responsePath, $responseLines, $utf8)

            Write-Host "Compiling $currentProfile $assemblyName ($($sources.Count) sources) using $($cachedResponse.FullName)"
            $compilerOutput = (& $runtime $compiler ('@' + $responsePath) 2>&1 | Out-String)
            $compilerExitCode = $LASTEXITCODE
            [IO.File]::WriteAllText((Join-Path $outputDirectory ($assemblyName + '.log')), $compilerOutput, $utf8)
            if ($compilerOutput) { Write-Host $compilerOutput }
            $results.Add([pscustomobject]@{ Profile = $currentProfile; Assembly = $assemblyName; Sources = $sources.Count; ExitCode = $compilerExitCode; CachedResponse = $cachedResponse.FullName })
            if ($compilerExitCode -ne 0) { throw "Compilation failed: $currentProfile $assemblyName ($compilerExitCode). See $outputDirectory" }
            $freshReferences[$assemblyName + '.dll'] = $outputAssembly
            $freshReferences[$assemblyName + '.ref.dll'] = $outputReference
        }
    }
    $results | Format-Table Profile, Assembly, Sources, ExitCode
    Write-Host "Compiler verification output: $runRoot"
}
finally {
    [IO.File]::WriteAllText((Join-Path $runRoot 'results.json'), ($results | ConvertTo-Json -Depth 4), $utf8)
    Pop-Location
}
