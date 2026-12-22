param(
    [Parameter(Mandatory)][ValidateRange(2020, 2027)][int]$Year,
    [Parameter(Mandatory)][string]$Version,
    [ValidateSet('user', 'machine')][string]$Scope = 'user'
)

$ErrorActionPreference = 'Stop'
if ($Version -notmatch '^\d+\.\d+\.\d+$') {
    Write-Host "The updater only consumes stable X.Y.Z releases. Skipping $Version."
    return
}

$root = Split-Path $PSScriptRoot
$suffix = "R$($Year % 100)"
$dll = "$root/src/RevitIntelligentChat.Plugin/bin/Release/$Year/RevitIntelligentChat.dll"
$helper = "$root/src/RevitIntelligentChat.Updater/bin/Release $suffix/RevitIntelligentChat.Updater.exe"
$package = if ($Scope -eq 'machine') { "$suffix-AllUsers" } else { $suffix }
$msi = "$root/installer/bin/x64/Release/RevitIntelligentChat-$Version-$package.msi"
$assembly = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($dll))
$config = $assembly.GetCustomAttributes([Reflection.AssemblyConfigurationAttribute], $false)[0].Configuration
$check = $assembly.GetType('RevitIntelligentChat.Core.Updates.RevitRelease', $true).GetMethod(
    'IsReleaseBuild', [Reflection.BindingFlags]'NonPublic,Static')
if (!$check.Invoke($null, @($Year, $config)) -or $assembly.GetName().Version.ToString(3) -ne $Version) {
    throw "The plugin build does not match Revit $Year / $Version."
}

$resource = $assembly.GetManifestResourceStream('RevitIntelligentChat.Updater.exe')
if (!$resource) { throw 'Missing embedded updater.' }
try {
    if ((Get-FileHash -InputStream $resource).Hash -ne (Get-FileHash -LiteralPath $helper).Hash) {
        throw 'The embedded updater differs from the helper build.'
    }
} finally {
    $resource.Dispose()
}

# Both manual upgrades and updates to previously published packages must replace a differently versioned bridge.
$updater = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($helper))
$arguments = $updater.GetType('RevitIntelligentChat.Updater.Program', $true).GetMethod(
    'InstallerArguments', [Reflection.BindingFlags]'NonPublic,Static')
if ($arguments.Invoke($null, @($msi)) -cne ('/i "' + $msi + '" /norestart REINSTALLMODE=dmus')) {
    throw 'Unexpected installer arguments for existing releases.'
}
$installer = New-Object -ComObject WindowsInstaller.Installer
$database = $installer.OpenDatabase([IO.Path]::GetFullPath($msi), 0)
function Get-MsiAction([string]$Table, [string]$Action) {
    $view = $database.OpenView(('SELECT * FROM `{0}` WHERE `Action`=''{1}''' -f $Table, $Action))
    try {
        $view.Execute()
        $record = $view.Fetch()
        if (!$record) { throw "Missing $Action in $Table." }
        if ($Table -eq 'CustomAction') {
            return @{ Property = $record.StringData(3); Value = $record.StringData(4) }
        }
        return @{ Condition = $record.StringData(2); Sequence = $record.IntegerData(3) }
    } finally {
        $view.Close()
    }
}
function Get-MsiValue([string]$Query) {
    $view = $database.OpenView($Query)
    try {
        [void]$view.Execute()
        $record = $view.Fetch()
        if ($record) { return $record.StringData(1) }
    } finally {
        [void]$view.Close()
    }
}
# The scope decides whether Windows asks for administrator rights (bit 8 of the word count: no elevation) and where Revit finds the add-in.
$allUsers = Get-MsiValue 'SELECT `Value` FROM `Property` WHERE `Property`=''ALLUSERS'''
$noElevation = ($database.SummaryInformation(0).Property(15) -band 8) -ne 0
$folder = if ($Scope -eq 'user') { 'AppDataFolder' } elseif ($Year -ge 2027) { 'ProgramFiles64Folder' } else { 'CommonAppDataFolder' }
$parent = Get-MsiValue 'SELECT `Directory_Parent` FROM `Directory` WHERE `Directory`=''AUTODESKFOLDER'''
$hive = Get-MsiValue 'SELECT `Root` FROM `Registry`'
if ($parent -cne $folder) { throw "The $Scope package installs to $parent, expected $folder." }
if ($Scope -eq 'machine') {
    if ($allUsers -ne '1' -or $noElevation -or $hive -ne '2') { throw 'The all-users package is not a per-machine installation.' }
} elseif ($allUsers -or !$noElevation -or $hive -ne '1') {
    throw 'The per-user package is not a per-user installation without elevation.'
}

$mode = Get-MsiAction CustomAction SetREINSTALLMODE
if ($mode.Property -cne 'REINSTALLMODE' -or $mode.Value -cne 'dmus') {
    throw 'Incorrect MSI upgrade file replacement policy.'
}
foreach ($table in 'InstallUISequence', 'InstallExecuteSequence') {
    $set = Get-MsiAction $table SetREINSTALLMODE
    if ($set.Condition -cne 'WIX_UPGRADE_DETECTED AND NOT REINSTALLMODE' -or
        $set.Sequence -le (Get-MsiAction $table FindRelatedProducts).Sequence -or
        $set.Sequence -ge (Get-MsiAction $table CostInitialize).Sequence) {
        throw "Incorrect upgrade file replacement condition or order in $table."
    }
}

# Verification mode opens the MSI database read-only. It never launches installation.
$expected = (Get-FileHash -LiteralPath $msi).Hash
$other = if ($Scope -eq 'user') { 'machine' } else { 'user' }
foreach ($case in @(@($expected, $Scope, 0), @(('0' * 64), $Scope, 1), @($expected, $other, 2))) {
    $digest, $askedScope, $expectedExit = $case
    $process = Start-Process -FilePath $helper -WindowStyle Hidden -PassThru -Wait -ArgumentList @(
        '--verify', $Year, $Version, $digest, ('"' + $msi + '"'), $askedScope)
    if ($process.ExitCode -ne $expectedExit) {
        throw "Unexpected MSI verification result for $package as $askedScope ($($process.ExitCode), expected $expectedExit)."
    }
}
Write-Host "Verified $config, embedded updater, file replacement policy, MSI identity and scope ($Scope), digest rejection."
