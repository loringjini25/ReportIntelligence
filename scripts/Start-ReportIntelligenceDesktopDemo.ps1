[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
if ($env:OS -ne 'Windows_NT') {
    throw 'The desktop credential setup requires Windows. Use an environment token on other platforms.'
}

Add-Type -AssemblyName System.Security
$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$credentialFolder = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'ReportIntelligence'
$credentialFile = Join-Path $credentialFolder 'mcp-demo.dpapi'
$bytes = New-Object byte[] 32
$generator = [Security.Cryptography.RandomNumberGenerator]::Create()
$credentialLock = $null
$stagedFile = $null
$previousToken = $env:Workspace__DemoToken
try {
    $generator.GetBytes($bytes)
    [void][IO.Directory]::CreateDirectory($credentialFolder)
    $credentialLock = [IO.File]::Open(
        (Join-Path $credentialFolder 'mcp-demo.lock'), 'OpenOrCreate', 'ReadWrite', 'None')
    $stagedFile = Join-Path $credentialFolder ([Guid]::NewGuid().ToString() + '.dpapi')
    $encrypted = [Security.Cryptography.ProtectedData]::Protect(
        $bytes, $null, [Security.Cryptography.DataProtectionScope]::CurrentUser)
    [IO.File]::WriteAllBytes($stagedFile, $encrypted)
    if ([IO.File]::Exists($credentialFile)) {
        [IO.File]::Replace($stagedFile, $credentialFile, [NullString]::Value)
    } else {
        [IO.File]::Move($stagedFile, $credentialFile)
    }
    $env:Workspace__DemoToken = [Convert]::ToBase64String($bytes)
    Write-Host 'Starting the synthetic demo on 127.0.0.1:5074. Keep this terminal open while using the local plugin.'
    dotnet run --project (Join-Path $repo 'src/ReportIntelligence.Web') --launch-profile 'Local demo'
    if ($LASTEXITCODE) { exit $LASTEXITCODE }
} finally {
    [Array]::Clear($bytes, 0, $bytes.Length)
    $generator.Dispose()
    $env:Workspace__DemoToken = $previousToken
    if ($credentialLock) { $credentialLock.Dispose() }
    if ($stagedFile -and [IO.File]::Exists($stagedFile)) { [IO.File]::Delete($stagedFile) }
}