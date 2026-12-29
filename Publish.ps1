$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    $cert = Get-ChildItem Cert:\CurrentUser\My | Where-Object {
        $_.FriendlyName -eq 'Remote Help - Helfer' -and $_.HasPrivateKey -and $_.NotAfter -gt (Get-Date)
    } | Sort-Object NotAfter -Descending | Select-Object -First 1
    if (!$cert) {
        $cert = New-SelfSignedCertificate -Subject 'CN=RemoteHelp' -FriendlyName 'Remote Help - Helfer' -CertStoreLocation Cert:\CurrentUser\My -KeyAlgorithm RSA -KeyLength 3072 -KeyExportPolicy NonExportable -NotAfter (Get-Date).AddYears(5)
    }
    $signer = Get-ChildItem Cert:\CurrentUser\My | Where-Object {
        $_.FriendlyName -eq 'Remote Help - Updates' -and $_.HasPrivateKey
    } | Sort-Object NotAfter -Descending | Select-Object -First 1
    if (!$signer) {
        $signer = New-SelfSignedCertificate -Subject 'CN=RemoteHelpUpdates' -Type CodeSigningCert -FriendlyName 'Remote Help - Updates' -CertStoreLocation Cert:\CurrentUser\My -KeyAlgorithm RSA -KeyLength 3072 -KeyExportPolicy NonExportable -NotAfter (Get-Date).AddYears(10)
    }
    $version = ([xml](Get-Content src/RemoteHelp.App/RemoteHelp.App.csproj -Raw)).Project.PropertyGroup[0].Version
    if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Ungültige Versionsnummer.' }
    $out = "dist/v$version"
    $key = [Security.Cryptography.X509Certificates.RSACertificateExtensions]::GetRSAPrivateKey($signer)
    $sha = [Security.Cryptography.SHA256]::Create()
    $pin = [BitConverter]::ToString($sha.ComputeHash($cert.RawData)).Replace('-', '')
    $updatePin = [BitConverter]::ToString($sha.ComputeHash($signer.RawData)).Replace('-', '')
    foreach ($role in 'Hilfe-geben','Hilfe-erhalten') {
        dotnet publish src/RemoteHelp.App -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true "-p:HelpRole=$role" "-p:UpdatePin=$updatePin" "-p:HelpPin=$pin" "-p:HelpHost=$env:COMPUTERNAME" -o "$out/$role" -v quiet
        if ($LASTEXITCODE) {throw "Build fehlgeschlagen: $role"}
        Copy-Item "$out/$role/$role.exe" "$out/$role.exe" -Force
        $hash = (Get-FileHash "$out/$role.exe" -Algorithm SHA256).Hash
        $payload = [Text.Encoding]::UTF8.GetBytes("RemoteHelp|$role|$version|$hash")
        $signature = $key.SignData($payload, [Security.Cryptography.HashAlgorithmName]::SHA256, [Security.Cryptography.RSASignaturePadding]::Pkcs1)
        @{
            Version = $version
            Hash = $hash
            Certificate = [Convert]::ToBase64String($signer.RawData)
            Signature = [Convert]::ToBase64String($signature)
        } | ConvertTo-Json | Set-Content "$out/$role.json" -Encoding ASCII
    }
    $key.Dispose()
} finally { Pop-Location }
