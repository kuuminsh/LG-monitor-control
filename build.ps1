# Uzbūvē MonCtl ar Windows iebūvēto C# kompilatoru (.NET Framework 4.8).
# Nekas nav jāinstalē un nekas netiek lejupielādēts.
$ErrorActionPreference = 'Stop'
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe' }

$src = (Get-ChildItem (Join-Path $PSScriptRoot 'src') -Filter *.cs).FullName
$out = Join-Path $PSScriptRoot 'bin'
New-Item -ItemType Directory -Force $out | Out-Null

$common = @('-nologo', '-optimize+', '-codepage:65001', '-platform:anycpu',
            '-r:System.Windows.Forms.dll', '-r:System.Drawing.dll')

& $csc @common -target:winexe -main:MonCtl.Program "-win32manifest:$PSScriptRoot\app.manifest" "-out:$out\MonCtl.exe" @src
if ($LASTEXITCODE -ne 0) { throw 'MonCtl.exe kompilācija neizdevās' }

& $csc @common -target:exe -main:MonCtl.Cli "-out:$out\MonCtlCli.exe" @src
if ($LASTEXITCODE -ne 0) { throw 'MonCtlCli.exe kompilācija neizdevās' }

Get-ChildItem $out -Filter *.exe | Select-Object Name, @{n='KB'; e={[math]::Round($_.Length / 1KB)}}
