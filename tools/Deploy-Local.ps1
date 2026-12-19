#requires -Version 7
<#
.SYNOPSIS
  Baut HaNotes und spielt es als lokales Add-on auf die HA-Test-VM (/addons/hanotes).
.DESCRIPTION
  1. Prüft, dass csproj-Version und config.yaml-Version übereinstimmen.
  2. dotnet publish (framework-abhängig, plattformunabhängig) nach hanotes/app.
  3. Kopiert das Add-on per scp auf die VM, lädt den Store neu und installiert / aktualisiert / baut neu.
  4. Zeigt die letzten Protokollzeilen.
#>
param(
    [string]$HaHost = '192.168.188.4',
    [string]$User = 'root',
    [string]$Key = 'D:\Claude\Auth\hanotes-ha-ssh',
    # Nur in Ausnahmefällen: ohne vorherigen Testlauf einspielen
    [switch]$SkipTests,
    # Auch einspielen, wenn auf dem HA die veröffentlichte Version (aus dem GitHub-Repo) läuft
    [switch]$Force
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$addon = Join-Path $root 'hanotes'
$appOut = Join-Path $addon 'app'
# Windows-OpenSSH: ohne AES-GCM kommt „Corrupted MAC on input“.
$sshOpts = @('-i', $Key, '-c', 'aes256-gcm@openssh.com', '-o', 'BatchMode=yes', '-o', 'IdentitiesOnly=yes')

# Seit 0.9.1 läuft auf dem Haupt-HA die veröffentlichte Version (Repo-Add-on, Updates per Tag/Release).
# Ein lokales Add-on hätte eigene, getrennte Daten und würde die HA-Erweiterung aus dem Marketplace überschreiben.
$published = ssh @sshOpts "${User}@${HaHost}" "ha store --raw-json | jq -r '.data.addons[]? // .data.apps[]? | select(.installed and (.slug|endswith(""_hanotes"")) and .repository != ""local"") | .slug'"
if ($published -and -not $Force) {
    throw "Auf $HaHost ist die veröffentlichte Version installiert ($published). Releases gehen per Tag v<Version> über GitHub; " +
          'lokal nur mit -Force einspielen (getrennte Daten, überschreibt die Marketplace-Integration).'
}

$csproj = [xml](Get-Content (Join-Path $root 'src\HaNotes\HaNotes.csproj') -Raw)
$projVersion = ($csproj.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version
$cfgVersion = (Select-String -Path (Join-Path $addon 'config.yaml') -Pattern '^version:\s*"?([^"\s]+)"?').Matches[0].Groups[1].Value
$intVersion = (Get-Content (Join-Path $root 'custom_components\hanotes\manifest.json') -Raw | ConvertFrom-Json).version
if ($projVersion -ne $cfgVersion -or $projVersion -ne $intVersion) { throw "Version passt nicht: csproj $projVersion, config.yaml $cfgVersion, manifest.json $intVersion" }
Write-Host "HaNotes $projVersion" -ForegroundColor Cyan

if (-not $SkipTests) {
    Write-Host 'Tests …'
    dotnet test (Join-Path $root 'HaNotes.slnx') --nologo -v quiet
    if ($LASTEXITCODE) { throw 'Tests fehlgeschlagen – nicht eingespielt.' }
}

if (Test-Path $appOut) { Remove-Item $appOut -Recurse -Force }
dotnet publish (Join-Path $root 'src\HaNotes') -c Release -o $appOut --nologo -v quiet
if ($LASTEXITCODE) { throw 'dotnet publish fehlgeschlagen' }
Get-ChildItem $appOut -Filter 'hanotes-dev.db*' | Remove-Item -Force

$tar = Join-Path ([IO.Path]::GetTempPath()) 'hanotes-addon.tgz'
tar -czf $tar -C $addon .
if ($LASTEXITCODE) { throw 'tar fehlgeschlagen' }
scp @sshOpts -q $tar "${User}@${HaHost}:/tmp/hanotes-addon.tgz"
if ($LASTEXITCODE) { throw 'scp fehlgeschlagen' }
Remove-Item $tar

$remote = @'
set -e
rm -rf /addons/hanotes && mkdir -p /addons/hanotes
tar -xzf /tmp/hanotes-addon.tgz -C /addons/hanotes && rm /tmp/hanotes-addon.tgz
# Lokale Variante: auf HA bauen statt das veröffentlichte Image zu laden
sed -i '/^image:/d' /addons/hanotes/config.yaml
ha store reload >/dev/null
info=$(ha apps info local_hanotes --raw-json)
installed=$(echo "$info" | jq -r '.data.version // empty')
latest=$(echo "$info" | jq -r '.data.version_latest')
if [ -z "$installed" ]; then
  echo "Installiere $latest ..."; ha apps install local_hanotes; ha apps start local_hanotes
elif [ "$installed" != "$latest" ]; then
  echo "Aktualisiere $installed -> $latest ..."; ha apps update local_hanotes
else
  echo "Baue $installed neu ..."; ha apps rebuild local_hanotes
fi
sleep 3
ha apps info local_hanotes --raw-json | jq -r '"Status: \(.data.state), Version \(.data.version)"'
ha apps logs local_hanotes | tail -n 15
'@
# PowerShell hängt beim Pipen an native Programme CRLF an – auf der VM wegfiltern.
$remote | ssh @sshOpts "${User}@${HaHost}" "tr -d '\r' | sh -s"
if ($LASTEXITCODE) { throw "Deploy auf $HaHost fehlgeschlagen" }

# HA-Erweiterung „HaNotes“ (To-do-Listen für Assist) nach /config/custom_components – nur bei Änderung,
# denn sie wird erst mit einem Neustart von HA Core aktiv.
$comp = Join-Path $root 'custom_components\hanotes'
$localHash = (Get-ChildItem $comp -Recurse -File -Exclude '*.pyc' | Where-Object FullName -notmatch '__pycache__' | Sort-Object FullName |
    ForEach-Object { "$($_.FullName.Substring($comp.Length).Replace('\','/')) $((Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLower())" }) -join "`n"
$remoteHash = ssh @sshOpts "${User}@${HaHost}" "cd /config/custom_components/hanotes 2>/dev/null && find . -type f ! -path '*__pycache__*' | sort | sed 's|^\.||' | while read f; do echo `"`$f `$(sha256sum .`$f | cut -d' ' -f1)`"; done"
if (($remoteHash -join "`n") -ne $localHash) {
    Write-Host 'HA-Erweiterung geändert – kopiere und starte HA Core neu …' -ForegroundColor Cyan
    $ctar = Join-Path ([IO.Path]::GetTempPath()) 'hanotes-component.tgz'
    tar -czf $ctar --exclude=__pycache__ -C $comp .
    scp @sshOpts -q $ctar "${User}@${HaHost}:/tmp/hanotes-component.tgz"
    if ($LASTEXITCODE) { throw 'scp (Erweiterung) fehlgeschlagen' }
    Remove-Item $ctar
    $cremote = @'
set -e
rm -rf /config/custom_components/hanotes && mkdir -p /config/custom_components/hanotes
tar -xzf /tmp/hanotes-component.tgz -C /config/custom_components/hanotes && rm /tmp/hanotes-component.tgz
ha core check >/dev/null && ha core restart >/dev/null && echo 'HA Core neu gestartet.'
'@
    $cremote | ssh @sshOpts "${User}@${HaHost}" "tr -d '\r' | sh -s"
    if ($LASTEXITCODE) { throw 'Erweiterung einspielen fehlgeschlagen' }
} else { Write-Host 'HA-Erweiterung unverändert.' }
