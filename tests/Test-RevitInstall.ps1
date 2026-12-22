# Installs and removes the real MSI packages. The machine scope needs administrator rights.
# Meant for CI: it refuses to run where the add-in of that Revit year is already present.
param(
    [Parameter(Mandatory)][ValidateRange(2020, 2027)][int]$Year,
    [Parameter(Mandatory)][string]$Version,
    [ValidateSet('user', 'machine')][string[]]$Scope = @('user', 'machine')
)

$ErrorActionPreference = 'Stop'
if ($Version -notmatch '^\d+\.\d+\.\d+$') {
    Write-Host "Only stable X.Y.Z packages are checked. Skipping $Version."
    return
}

$root = Split-Path $PSScriptRoot
$allUsersRoot = if ($Year -ge 2027) { $env:ProgramFiles } else { $env:ProgramData }
$packages = @{
    user    = @{ Suffix = ''; Root = $env:APPDATA; Key = "HKCU:\Software\mahach666\RevitIntelligentChat\$Year" }
    machine = @{ Suffix = '-AllUsers'; Root = $allUsersRoot; Key = "HKLM:\Software\mahach666\RevitIntelligentChat\$Year" }
}

function Get-Addin([string]$Name) { "$($packages[$Name].Root)\Autodesk\Revit\Addins\$Year\RevitIntelligentChat" }

function Test-Installed([string]$Name) {
    $files = @(
        "$(Get-Addin $Name).addin"
        "$(Get-Addin $Name)\RevitIntelligentChat.dll"
        "$(Get-Addin $Name)\bridge\nic-bridge.exe"
        $packages[$Name].Key
    )
    $found = @($files | Where-Object { Test-Path -LiteralPath $_ })
    if ($found.Count -ne 0 -and $found.Count -ne $files.Count) { throw "The $Name installation is incomplete: $($found -join ', ')" }
    $found.Count -ne 0
}

function Invoke-Msi([string]$Action, [string]$Name) {
    $msi = [IO.Path]::GetFullPath("$root\installer\bin\x64\Release\RevitIntelligentChat-$Version-R$($Year % 100)$($packages[$Name].Suffix).msi")
    if (!(Test-Path -LiteralPath $msi)) { throw "Missing $msi" }
    $process = Start-Process msiexec.exe -Wait -PassThru -ArgumentList @($Action, "`"$msi`"", '/qn', '/norestart')
    if ($process.ExitCode -ne 0) { throw "msiexec $Action returned $($process.ExitCode) for the $Name package." }
}

foreach ($name in $Scope) {
    if (Test-Installed $name) { throw "The $name installation for Revit $Year already exists. Nothing was changed." }
}

$installed = @()
try {
    # Both packages can be installed side by side, and removing one keeps the other.
    foreach ($name in $Scope) {
        Invoke-Msi '/i' $name
        $installed += $name
        foreach ($other in $Scope) {
            if ((Test-Installed $other) -ne ($other -in $installed)) { throw "Wrong state of the $other installation after installing $name." }
        }
        $file = [Diagnostics.FileVersionInfo]::GetVersionInfo("$(Get-Addin $name)\RevitIntelligentChat.dll").FileVersion
        if (!$file.StartsWith($Version)) { throw "The $name package installed version $file." }
    }
} finally {
    foreach ($name in @($installed)) {
        Invoke-Msi '/x' $name
        $installed = @($installed | Where-Object { $_ -ne $name })
        foreach ($other in $Scope) {
            if ((Test-Installed $other) -ne ($other -in $installed)) { throw "Wrong state of the $other installation after removing $name." }
        }
    }
}
Write-Host "Installed and removed for Revit ${Year}: $($Scope -join ', ')."
