<# Update the last public release to this build, the way its own updater does, and remove it again.
   For a disposable Windows user profile (the Windows CI runner): it installs Agmen for the current user. #>
[CmdletBinding()]
param([Parameter(Mandatory)][string]$From, [Parameter(Mandatory)][string]$Setup, [Parameter(Mandatory)][string]$PublishedApp)
$ErrorActionPreference = 'Stop'
$From = (Resolve-Path -LiteralPath $From).ProviderPath
$Setup = (Resolve-Path -LiteralPath $Setup).ProviderPath
$PublishedApp = (Resolve-Path -LiteralPath $PublishedApp).ProviderPath.TrimEnd('\')
$key = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\Agmen_is1'
if (Test-Path -LiteralPath $key) { throw 'This check needs a profile without a registered Agmen installation.' }

function Invoke-Setup([string]$Name, [string]$File, [string[]]$Arguments) {
    $log = Join-Path ([IO.Path]::GetTempPath()) "agmen-$Name.log"
    $result = Start-Process -FilePath $File -ArgumentList ($Arguments + ('/LOG="' + $log + '"')) -WindowStyle Hidden -PassThru -Wait
    if ($result.ExitCode -ne 0) { Get-Content -LiteralPath $log -Tail 40 | Write-Host; throw "$Name returned $($result.ExitCode)." }
}

function Get-Target([string]$Shortcut) {
    if (Test-Path -LiteralPath $Shortcut) { (New-Object -ComObject WScript.Shell).CreateShortcut($Shortcut).TargetPath }
}

$programs = [Environment]::GetFolderPath('Programs')
$startup = [Environment]::GetFolderPath('Startup')
$data = Join-Path ([Environment]::GetFolderPath('ApplicationData')) 'Agmen'
$saved = Join-Path $data 'update-check.txt'
New-Item -ItemType Directory -Force -Path $data | Out-Null
Set-Content -LiteralPath $saved -Value 'kept'

Invoke-Setup 'last-release' $From @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART')
$before = Get-ItemProperty -LiteralPath $key
$app = $before.InstallLocation.TrimEnd('\')
$exe = Join-Path $app 'Agmen.exe'
if (-not (Test-Path -LiteralPath $exe)) { throw 'The last release did not install.' }

# The arguments Updater.Script passes: no folder, so the setup has to find the installed copy itself.
Invoke-Setup 'update' $Setup @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/SP-', '/TASKS="startup"')
$after = Get-ItemProperty -LiteralPath $key
$version = ([version](Get-Item -LiteralPath (Join-Path $PublishedApp 'Agmen.exe')).VersionInfo.FileVersion).ToString(3)
if ($after.DisplayVersion -ne $version -or $after.InstallLocation.TrimEnd('\') -ne $app) {
    throw "Windows lists Agmen $($after.DisplayVersion) in $($after.InstallLocation), not $version in $app."
}

$shipped = @(Get-ChildItem -LiteralPath $PublishedApp -File -Recurse | ForEach-Object { $_.FullName.Substring($PublishedApp.Length + 1) })
foreach ($file in $shipped) {
    if ((Get-FileHash -LiteralPath (Join-Path $app $file)).Hash -ne (Get-FileHash -LiteralPath (Join-Path $PublishedApp $file)).Hash) {
        throw "The update left the last release's $file."
    }
}
$stale = @(Get-ChildItem -LiteralPath $app -File -Recurse | ForEach-Object { $_.FullName.Substring($app.Length + 1) } |
    Where-Object { $shipped -notcontains $_ -and $_ -notlike 'unins*' })
if ($stale) { throw "The update left files this version doesn't ship: $($stale -join ', ')" }

$shortcuts = (Join-Path $programs 'Agmen.lnk'), (Join-Path $startup 'Agmen.lnk')
foreach ($shortcut in $shortcuts) {
    if ((Get-Target $shortcut) -ne $exe) { throw "$shortcut doesn't open the updated Agmen." }
}

Invoke-Setup 'uninstall' $after.UninstallString.Trim('"') @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART')
if ((Test-Path -LiteralPath $exe) -or (Test-Path -LiteralPath $key) -or ($shortcuts | Where-Object { Test-Path -LiteralPath $_ })) {
    throw 'Uninstalling left Agmen, its entry in Windows or its shortcuts behind.'
}
if ((Get-Content -LiteralPath $saved -Raw).Trim() -ne 'kept') { throw 'The saved data was changed.' }
Remove-Item -LiteralPath $saved
Write-Host "Updated Agmen $($before.DisplayVersion) to $version and removed it again; its data stayed."
