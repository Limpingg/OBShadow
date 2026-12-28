# grabs the latest release and runs it
$ErrorActionPreference = 'Stop'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

$url = 'https://github.com/Limpingg/OBShadow/releases/latest/download/OBShadow.exe'
$dir = Join-Path $env:TEMP ("obshadow-" + [guid]::NewGuid())
New-Item -ItemType Directory -Path $dir | Out-Null

try {
    $exe = Join-Path $dir 'OBShadow.exe'
    Invoke-WebRequest -Uri $url -OutFile $exe -UseBasicParsing
    # waits for setup only, not the tray it starts, which runs until sign-out
    $p = Start-Process -FilePath $exe -ArgumentList '--setup' -PassThru
    $p.WaitForExit()
}
finally {
    Remove-Item -Path $dir -Recurse -Force -ErrorAction SilentlyContinue
}
