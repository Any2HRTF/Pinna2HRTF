param(
    [string]$AppDirectory,
    [string]$OutputDirectory,
    [string]$InnoSetupCompiler
)

$ErrorActionPreference = "Stop"

$root = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$app = [IO.Path]::GetFullPath($(if ($AppDirectory) { $AppDirectory } else { Join-Path $root "dist\windows\Pinna2HRTF" }))
$output = [IO.Path]::GetFullPath($(if ($OutputDirectory) { $OutputDirectory } else { Join-Path $root "dist" }))
$compiler = if ($InnoSetupCompiler) { $InnoSetupCompiler } else {
    @("$env:LOCALAPPDATA\Programs\Inno Setup 7\ISCC.exe", "$env:ProgramFiles\Inno Setup 7\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 7\ISCC.exe") |
        Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
}
if (-not $compiler -or -not (Test-Path -LiteralPath $compiler)) { throw "Inno Setup 7 is required to build the Windows installer." }
$executable = Join-Path $app "Pinna2HRTF.exe"
if (-not (Test-Path -LiteralPath $executable)) { throw "Build the app with Scripts\build_windows_port.ps1 first. Missing: $executable" }

$version = (Get-Item -LiteralPath $executable).VersionInfo.ProductVersion.Trim()
$installer = Join-Path $output "Pinna2HRTF-$version-Windows_x64.exe"
New-Item -ItemType Directory -Path $output -Force | Out-Null
& $compiler /Qp "/DAppDirectory=$app" "/DOutputDirectory=$output" (Join-Path $PSScriptRoot "windows\Pinna2HRTF.iss")
if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed with exit code $LASTEXITCODE." }
if (-not (Test-Path -LiteralPath $installer)) { throw "Inno Setup did not create $installer" }

$checksum = (Get-FileHash -LiteralPath $installer -Algorithm SHA256).Hash.ToLowerInvariant()
[IO.File]::WriteAllText("$installer.sha256", "$checksum  $(Split-Path $installer -Leaf)`n")
Write-Host "Installer is not signed."
Write-Output $installer
