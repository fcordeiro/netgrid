# Compila o NetGrid.exe. Uso: .\build.ps1 [-Wireshark <pasta extraída do MSI oficial>] [-Zip]
param([string]$Wireshark, [switch]$Zip)
$ErrorActionPreference = 'Stop'; $root = $PSScriptRoot; $out = "$root\dist\NetGrid"
$csc = Get-ChildItem "${env:ProgramFiles(x86)}\Microsoft Visual Studio", "$env:ProgramFiles\Microsoft Visual Studio" -Recurse -Filter csc.exe -ErrorAction SilentlyContinue | Where-Object FullName -like '*Roslyn*' | Select-Object -First 1 -Expand FullName
if (!$csc) { throw 'Instale o Visual Studio Build Tools (compilador C#).' }
New-Item -ItemType Directory -Force $out | Out-Null
$fw = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$refs = 'mscorlib','System','System.Core','System.Management','System.Web.Extensions','System.Xml','System.Xml.Linq','System.Xaml','System.IO.Compression','System.IO.Compression.FileSystem','Microsoft.CSharp','System.Windows.Forms','System.Drawing','WPF\WindowsBase','WPF\PresentationCore','WPF\PresentationFramework' | ForEach-Object { "/r:$fw\$_.dll" }
$res = @("/res:$root\src\jogos.json,jogos.json"); if (Test-Path "$root\src\main.xaml") { $res += "/res:$root\src\main.xaml,main.xaml" }
if (Test-Path "$root\src\sobre.mp3") { $res += "/res:$root\src\sobre.mp3,sobre.mp3" }
$icon = @(); if (Test-Path "$root\src\netgrid.ico") { $icon = "/win32icon:$root\src\netgrid.ico"; $res += "/res:$root\src\netgrid.ico,netgrid.ico" }
# Compila à parte e só então troca: uma falha ou um NetGrid aberto não deixa a pasta sem o programa.
$new = Join-Path ([IO.Path]::GetTempPath()) "NetGrid-build-$PID.exe"
& $csc /nologo /noconfig /nostdlib /target:winexe /platform:anycpu /optimize+ /langversion:latest /utf8output /nowarn:1701,1702 "/win32manifest:$root\src\app.manifest" "/out:$new" $icon $refs $res (Get-ChildItem "$root\src\*.cs" | ForEach-Object FullName)
if ($LASTEXITCODE) { throw 'Falha na compilação' }
try { Copy-Item $new "$out\NetGrid.exe" -Force } catch { throw 'Compilou, mas o NetGrid.exe está aberto. Feche-o e rode de novo.' } finally { Remove-Item $new -ErrorAction SilentlyContinue }
Copy-Item "$root\src\jogos.json" $out -Force
if ($Wireshark) {
  $w = "$out\wireshark"; if (Test-Path $w) { Remove-Item $w -Recurse -Force }
  Copy-Item $Wireshark $w -Recurse; Remove-Item "$w\Wireshark User's Guide", "$w\*.html", "$w\extcap" -Recurse -Force -ErrorAction SilentlyContinue
  # Runtime C++ ao lado do tshark: máquinas limpas podem não ter o redistribuível.
  $crt = Get-ChildItem "${env:ProgramFiles(x86)}\Microsoft Visual Studio\*\*\VC\Redist\MSVC\*\x64\Microsoft.VC*.CRT" -Directory | Select-Object -Last 1
  Copy-Item "$($crt.FullName)\*.dll" $w -Force
}
Copy-Item "$root\LEIA-ME.txt", "$root\LICENSE.md" $out -Force
if ($Zip) {
  # Monta numa pasta limpa: relatórios e configurações gerados ao testar em dist nunca entram no pacote.
  if (!(Test-Path "$out\wireshark\tshark.exe")) { throw 'Falta o Wireshark em dist: rode com -Wireshark.' }
  $tar = "$env:WINDIR\System32\tar.exe"; $files = 'NetGrid.exe', 'jogos.json', 'LEIA-ME.txt', 'LICENSE.md'
  $full = "$root\dist\NetGrid-portatil.zip"; $upd = "$root\dist\NetGrid-atualizacao.zip"; Remove-Item $full, $upd -ErrorAction SilentlyContinue
  & $tar -a -c -f $full -C "$root\dist" ($files + 'wireshark' | ForEach-Object { "NetGrid/$_" }); if ($LASTEXITCODE) { throw 'Falha ao compactar' }
  & $tar -a -c -f $upd -C $out $files; if ($LASTEXITCODE) { throw 'Falha ao compactar' }
  $full, $upd | ForEach-Object { "{0}: {1:N1} MB" -f (Split-Path $_ -Leaf), ((Get-Item $_).Length/1MB) }
}
'OK'
