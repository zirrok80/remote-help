$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    $cert = Get-ChildItem Cert:\CurrentUser\My | Where-Object {
        $_.FriendlyName -eq 'Remote Help - Helfer' -and $_.HasPrivateKey -and $_.NotAfter -gt (Get-Date)
    } | Sort-Object NotAfter -Descending | Select-Object -First 1
    if (!$cert) {
        $cert = New-SelfSignedCertificate -Subject 'CN=RemoteHelp' -FriendlyName 'Remote Help - Helfer' -CertStoreLocation Cert:\CurrentUser\My -KeyAlgorithm RSA -KeyLength 3072 -KeyExportPolicy NonExportable -NotAfter (Get-Date).AddYears(5)
    }
    $sha = [Security.Cryptography.SHA256]::Create()
    $pin = [BitConverter]::ToString($sha.ComputeHash($cert.RawData)).Replace('-', '')
    foreach ($role in 'Hilfe-geben','Hilfe-erhalten') {
        dotnet publish src/RemoteHelp.App -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true "-p:HelpRole=$role" "-p:HelpPin=$pin" "-p:HelpHost=$env:COMPUTERNAME" -o "dist/$role" -v quiet
        if ($LASTEXITCODE) {throw "Build fehlgeschlagen: $role"}
        Copy-Item "dist/$role/$role.exe" "dist/$role.exe" -Force
    }
} finally { Pop-Location }
