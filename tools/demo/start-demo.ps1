<#
  Opens SSH Manager with made-up hosts, for README screenshots.
  Uses its own config, keys and settings under C:\Demo and a fake ssh, so your real ~/.ssh,
  settings and servers are never read or contacted. Delete C:\Demo when you are done.
#>
param([ValidateSet('Dark', 'Light')] [string]$Theme = 'Dark', [string]$Demo = 'C:\Demo')
$ErrorActionPreference = 'Stop'
$root = Split-Path (Split-Path $PSScriptRoot)
$ssh = Join-Path $Demo '.ssh'
New-Item -ItemType Directory -Force $ssh | Out-Null
$fake = Join-Path $root 'artifacts\demo-ssh'
$app = Join-Path $root 'artifacts\demo-app'
dotnet build (Join-Path $PSScriptRoot 'FakeSsh') -c Release -o $fake --nologo -v q
if ($LASTEXITCODE) { throw 'Fake ssh build failed.' }
dotnet build (Join-Path $root 'src\SshManager.App') -c Release -o $app --nologo -v q
if ($LASTEXITCODE) { throw 'App build failed.' }

# Throwaway keys, used by nothing.
foreach ($k in @(@('id_ed25519', 'ed25519', '', 'demo@laptop'), @('deploy_key', 'ed25519', 'demo-only', 'deploy@example.com'), @('old_rsa', 'rsa', '', 'old-laptop'))) {
    $file = Join-Path $ssh $k[0]
    if (-not (Test-Path $file)) { ssh-keygen -q -t $k[1] -N $k[2] -C $k[3] -f $file }
}

$hosts = @(
    @('Production', 'shop-prod', '203.0.113.10', 'deploy', 'deploy_key'), @('Production', 'api-prod', '203.0.113.24', 'deploy', 'deploy_key'),
    @('Production', 'mail-prod', 'mail.example.com', 'admin', 'id_ed25519'), @('Staging', 'shop-staging', '198.51.100.7', 'deploy', 'deploy_key'),
    @('Staging', 'blog-staging', 'staging.example.net', 'deploy', 'id_ed25519'), @('Clients', 'bakery-site', 'bakery.example.org', 'bakery', 'id_ed25519'),
    @('Home', 'backup-box', '192.0.2.40', 'backup', 'id_ed25519'))
$config = foreach ($h in $hosts) {
    "# group: $($h[0])", "Host $($h[1])", "    HostName $($h[2])", "    User $($h[3])", "    IdentityFile ~/.ssh/$($h[4])", '    IdentitiesOnly yes', '    ServerAliveInterval 30', ''
}
Set-Content (Join-Path $ssh 'config') $config -Encoding utf8NoBOM

$now = Get-Date
$tests = [ordered]@{}
foreach ($h in $hosts) { $tests[$h[1]] = @{ Success = $true; When = $now.AddMinutes(-12).ToString('o'); Message = 'Login works.' } }
$types = [ordered]@{}
foreach ($h in $hosts) { $types[$h[1]] = 'Linux' }
$shop = @{ Name = 'shop.example.com'; Folder = '/var/www/shop'; Kinds = @('git', 'laravel', 'composer', 'node'); Source = 'nginx'; Owner = 'deploy'; Aliases = @() }
@{
    Favorites = @('shop-prod', 'mail-prod'); LastTests = $tests; DeviceTypes = $types; LastSelectedHost = 'shop-prod'
    Window = @{ Left = 60; Top = 40; Width = 1280; Height = 820; Maximized = $false }
    StartFolders = @{ 'shop-prod' = '/var/www/shop' }
    Sites = @{ 'shop-prod' = @($shop) }
    Commands = @{ 'shop-prod' = @(
        @{ Name = 'Deploy'; Command = "git pull --ff-only`nphp artisan migrate --force"; Folder = '/var/www/shop'; AskFirst = $true; InTerminal = $false },
        @{ Name = 'Clear caches'; Command = 'php artisan optimize:clear'; Folder = '/var/www/shop'; AskFirst = $false; InTerminal = $false }) }
    Settings = @{ Theme = $Theme; QuickConnectHotkey = $false; CheckForUpdates = $false; ReviewBeforeSave = $true }
} | ConvertTo-Json -Depth 8 | Set-Content (Join-Path $Demo 'state.json') -Encoding utf8NoBOM

$p = Start-Process (Join-Path $app 'SshManager.exe') -PassThru -ArgumentList '--config', "$ssh\config", '--state', "$Demo\state.json", '--ssh', "`"$fake\FakeSsh.exe`""
"Demo app started, process $($p.Id)"
