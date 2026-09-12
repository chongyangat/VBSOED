param(
    [string]$ProjectPath = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path,
    [string]$UnityEditorPath = 'D:/Program Files/unity/2022.3.62f3/Editor',
    [Parameter(Mandatory = $true)]
    [string]$FreshCompileRoot,
    [ValidateSet('Desktop', 'Android', 'Both')]
    [string]$Profile = 'Both'
)

# Run the repository's actual Mirror IL postprocessor in memory. Never overwrite
# the compiler inputs or Library/ScriptAssemblies; retain outputs only under Temp.
$ErrorActionPreference = 'Stop'
$projectRoot = (Resolve-Path -LiteralPath $ProjectPath).Path
$freshRoot = (Resolve-Path -LiteralPath $FreshCompileRoot).Path
$profiles = if ($Profile -eq 'Both') { @('Desktop', 'Android') } else { @($Profile) }
$runId = (Get-Date).ToUniversalTime().ToString('yyyyMMddTHHmmssfffZ') + '_' + [Guid]::NewGuid().ToString('N')
$runRoot = Join-Path $projectRoot ('Temp/EyeMotionCalibrationWeaver/' + $runId)
$null = New-Item -ItemType Directory -Path $runRoot
$utf8 = New-Object System.Text.UTF8Encoding($false)
$results = New-Object System.Collections.Generic.List[object]
$loads = @(
    (Join-Path $UnityEditorPath 'Data/Managed/Unity.CompilationPipeline.Common.dll'),
    (Join-Path $projectRoot 'Assets/Mirror/Plugins/Mono.Cecil/Mono.CecilX.dll'),
    (Join-Path $projectRoot 'Assets/Mirror/Plugins/Mono.Cecil/Mono.CecilX.Rocks.dll'),
    (Join-Path $UnityEditorPath 'Data/Managed/UnityEngine/UnityEngine.CoreModule.dll'),
    (Join-Path $UnityEditorPath 'Data/Managed/UnityEngine/UnityEditor.CoreModule.dll'),
    (Join-Path $projectRoot 'Library/ScriptAssemblies/Mirror.dll'),
    (Join-Path $projectRoot 'Library/ScriptAssemblies/Unity.Mirror.CodeGen.dll')
)
foreach ($assemblyPath in $loads) {
    [void][Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $assemblyPath).Path)
}

Push-Location -LiteralPath $projectRoot
try {
    foreach ($currentProfile in $profiles) {
        $inputDirectory = Join-Path $freshRoot $currentProfile
        $outputDirectory = Join-Path $runRoot $currentProfile
        $null = New-Item -ItemType Directory -Path $outputDirectory
        $inputAssembly = Join-Path $inputDirectory 'GameMain.Runtime.dll'
        $assembly = [Mirror.Weaver.CompiledAssemblyFromFile]::new($inputAssembly)
        $references = New-Object System.Collections.Generic.List[string]
        $defines = New-Object System.Collections.Generic.List[string]
        foreach ($line in [IO.File]::ReadAllLines((Join-Path $inputDirectory 'GameMain.Runtime.rsp'))) {
            if ($line -match '^[-/](?:r|reference):"([^\"]+)"$') {
                $reference = $Matches[1]
                # Unity's ILPP receives implementation DLL names; the csc cache
                # normally uses *.ref.dll. Keep the exact profile/dependency path.
                if ($reference -match '\.ref\.dll$') {
                    $implementation = $reference -replace '\.ref\.dll$', '.dll'
                    if (!(Test-Path -LiteralPath $implementation)) {
                        throw "Implementation DLL missing for ILPP reference: $reference"
                    }
                    $reference = $implementation
                }
                $references.Add((Resolve-Path -LiteralPath $reference).Path)
            }
            if ($line -match '^[-/]define:(.+)$') { $defines.Add($Matches[1]) }
        }
        $assembly.References = $references.ToArray()
        $assembly.Defines = $defines.ToArray()
        $hook = [Mirror.Weaver.ILPostProcessorHook]::new()
        if (!$hook.WillProcess($assembly)) { throw "Mirror refused to process $currentProfile GameMain.Runtime." }
        $before = (Get-FileHash -LiteralPath $inputAssembly -Algorithm SHA256).Hash
        $result = $hook.Process($assembly)
        $messages = @($result.Diagnostics | ForEach-Object { $_.DiagnosticType.ToString() + ': ' + $_.MessageData })
        [IO.File]::WriteAllLines((Join-Path $outputDirectory 'diagnostics.log'), [string[]]$messages, $utf8)
        foreach ($message in $messages) { Write-Host $message }
        $errors = @($result.Diagnostics | Where-Object { $_.DiagnosticType.ToString() -eq 'Error' })
        if ($errors.Count -gt 0) { throw "Mirror returned $($errors.Count) errors for $currentProfile. See $outputDirectory" }
        if ($before -ne (Get-FileHash -LiteralPath $inputAssembly -Algorithm SHA256).Hash) {
            throw 'The compiler input changed during processing; do not trust this run.'
        }

        $stream = [IO.MemoryStream]::new([byte[]]$result.InMemoryAssembly.PeData)
        $woven = [Mono.CecilX.AssemblyDefinition]::ReadAssembly($stream)
        try {
            $generated = @($woven.MainModule.Types | Where-Object { $_.FullName -eq 'Mirror.GeneratedNetworkCode' })
            if ($generated.Count -ne 1) { throw 'GeneratedNetworkCode was not found in the woven assembly.' }
            $methodNames = @($generated[0].Methods | ForEach-Object { $_.Name })
            $requiredTypes = @('EyeMotionCalibrationControl', 'EyeMotionCalibrationStatus',
                'EyeMotionCalibrationBatch', 'EyeMotionCalibrationSample',
                'SceneLightIntensityRequest', 'SceneLightIntensityState',
                'EyeTrackingValidationControl', 'EyeTrackingValidationStatus',
                'EyeTrackingValidationBatch', 'EyeTrackingValidationSample',
                'VisionSimulationControl', 'VisionSimulationStatus')
            $verified = New-Object System.Collections.Generic.List[string]
            foreach ($typeName in $requiredTypes) {
                foreach ($direction in @('Read', 'Write')) {
                    $found = @($methodNames | Where-Object { $_ -eq ('_' + $direction + '_GameMain.' + $typeName) })
                    if ($found.Count -ne 1) { throw "Expected one generated $direction method for $typeName; found $($found.Count)." }
                    $verified.Add($found[0])
                }
            }
            [IO.File]::WriteAllLines((Join-Path $outputDirectory 'generated-eye-motion-methods.txt'), $verified, $utf8)
            [IO.File]::WriteAllBytes((Join-Path $outputDirectory 'GameMain.Runtime.dll'), $result.InMemoryAssembly.PeData)
            [IO.File]::WriteAllBytes((Join-Path $outputDirectory 'GameMain.Runtime.pdb'), $result.InMemoryAssembly.PdbData)
            $results.Add([pscustomobject]@{
                Profile = $currentProfile; Errors = $errors.Count; VerifiedGeneratedMethods = @($verified)
                InputAssembly = $inputAssembly; InputSha256 = $before; OutputBytes = $result.InMemoryAssembly.PeData.Length
            })
            Write-Host "PASS ${currentProfile}: zero Weaver errors; all $($verified.Count) calibration/lighting/vision reader/writer methods generated."
        }
        finally { $woven.Dispose(); $stream.Dispose() }
    }
    Write-Host "Weaver verification output: $runRoot"
}
finally {
    [IO.File]::WriteAllText((Join-Path $runRoot 'results.json'), ($results | ConvertTo-Json -Depth 5), $utf8)
    Pop-Location
}
