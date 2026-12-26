# Testa o reparo do registro (só na chave HKCU\Software\NetGridTeste) e as regras da inspeção de ameaças.
# Os exemplos de comandos são inofensivos de propósito: amostras reais fazem o antivírus barrar o teste.
param([string]$Exe = "$PSScriptRoot\..\dist\NetGrid\NetGrid.exe")
$ErrorActionPreference = 'Stop'; $script:bad = 0
$asm = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Resolve-Path $Exe)))
function Check($n, $ok) { if ($ok) { "ok    $n" } else { "ERRO  $n"; $script:bad++ } }
$rf = $asm.GetType('NetGrid.RegFix'); $th = $asm.GetType('NetGrid.Threats'); $rc = $asm.GetType('NetGrid.RegChange'); $it = $asm.GetType('NetGrid.Item'); $none = [Threading.CancellationToken]::None
function New-List($t) { , [Activator]::CreateInstance([Collections.Generic.List`1].MakeGenericType($t)) }
function New-Change($path, $value, $tree, $new) { $c = [Activator]::CreateInstance($rc); $c.Path = $path; if ($null -ne $value) { $c.Value = $value }; $c.Tree = $tree; if ($null -ne $new) { $c.New = $new }; $c }

# --- registro ---
[string]$kb = Join-Path $env:TEMP ("ngr-" + [guid]::NewGuid().ToString('N').Substring(0, 6)); New-Item -ItemType Directory $kb | Out-Null; $cu = [Microsoft.Win32.Registry]::CurrentUser; $kind = [Microsoft.Win32.RegistryValueKind]
$k = $cu.CreateSubKey('Software\NetGridTeste\Alvo\Item\Sub'); $k.SetValue('', 'padrão "ção" \ barra'); $k.SetValue('exp', '%TEMP%\x', $kind::ExpandString); $k.SetValue('multi', [string[]]('a', 'b c'), $kind::MultiString); $k.SetValue('bin', [byte[]](0, 255, 10)); $k.SetValue('dw', -1, $kind::DWord); $k.SetValue('qw', [long]5000000000, $kind::QWord); $k.Close()
$k = $cu.OpenSubKey('Software\NetGridTeste\Alvo\Item', $true); $k.SetValue('apagar', 'C:\um "dado".exe'); $k.SetValue('manter', 'ok'); $k.SetValue('trocar', 'velho'); $k.Close()
function Get-Dump { reg.exe export HKCU\Software\NetGridTeste "$kb\d.txt" /y | Out-Null; [IO.File]::ReadAllText("$kb\d.txt") }
try {
  $antes = Get-Dump; $kr = 'HKCU\Software\NetGridTeste\Alvo\Item'; $lc = New-List $rc
  $lc.Add((New-Change $kr 'apagar' $false $null)); $lc.Add((New-Change $kr 'trocar' $false 'novo')); $lc.Add((New-Change $kr 'criado' $false 'x')); $lc.Add((New-Change "$kr\Sub" $null $true $null))
  $ri = [Activator]::CreateInstance($it); $ri.Name = 'teste'; $ri.Tag = $lc; $rl = New-List $it; $rl.Add($ri)
  $rf.GetMethod('Fix').Invoke($null, @([object]$rl.PSObject.BaseObject, 'teste', $kb.ToString(), [Action[string]] { param($s) }, $none)) | Out-Null
  $k = $cu.OpenSubKey('Software\NetGridTeste\Alvo\Item'); Check 'registro: aplica só o pedido' (($null -eq $k.GetValue('apagar')) -and $k.GetValue('trocar') -eq 'novo' -and $k.GetValue('manter') -eq 'ok' -and $k.SubKeyCount -eq 0); $k.Close()
  [string]$bk = [IO.Directory]::GetFiles($kb, '*.reg')[0]; $rf.GetMethod('Import').Invoke($null, @($bk)) | Out-Null; Check 'registro: o backup devolve tudo idêntico' ((Get-Dump) -ceq $antes)
} finally { $cu.DeleteSubKeyTree('Software\NetGridTeste', $false); Remove-Item $kb -Recurse -Force }
function Get-Target($c) { $rf.GetMethod('Target').Invoke($null, @([string]$c)) }; function Test-Gone($c) { $rf.GetMethod('Gone').Invoke($null, @([string]$c)) }
Check 'registro: entende linhas de comando' ((Get-Target '"C:\Pasta X\a.exe" /s') -eq 'C:\Pasta X\a.exe' -and (Get-Target "$env:WINDIR\System32\cmd.exe /c x") -eq "$env:WINDIR\System32\cmd.exe" -and (Get-Target 'C:\Nao Existe\b.exe -k') -eq 'C:\Nao Existe\b.exe' -and $null -eq (Get-Target 'solto.exe'))
Check 'registro: na dúvida, mantém' (!(Test-Gone '\\servidor\x\a.exe') -and !(Test-Gone 'B:\x\a.exe') -and !(Test-Gone "$env:WINDIR\nao-existe-ng.exe") -and !(Test-Gone "$env:ProgramFiles\desktop.ini") -and (Test-Gone "$env:SystemDrive\nao-existe-ng\a.exe"))

# --- ameaças ---
function Test-Cmd($c) { $th.GetMethod('BadCommand').Invoke($null, @([string]$c)) }; function Test-Note($c) { $th.GetMethod('RansomNote').Invoke($null, @([string]$c)) }
Check 'ameaças: script em pasta temporária' (Test-Cmd 'wscript.exe "C:\Users\x\AppData\Local\Temp\a.vbs"')
Check 'ameaças: comando comum passa' (!(Test-Cmd 'powershell.exe -File C:\x\backup.ps1') -and !(Test-Cmd 'rundll32.exe C:\Windows\System32\shell32.dll,Control_RunDLL') -and !(Test-Cmd '"C:\Program Files\App\a.exe" --encoding utf8'))
Check 'ameaças: nome de aviso de resgate' ((Test-Note 'HOW_TO_DECRYPT_FILES.txt') -and (Test-Note '_readme.txt') -and !(Test-Note 'README.txt') -and !(Test-Note 'recuperar-notas.txt') -and !(Test-Note 'restore.txt'))
Check 'ameaças: nenhum processo oculto falso' ($th.GetMethod('Hidden').Invoke($null, @($none)).Count -eq 0)
$pc = $asm.GetType('NetGrid.Maintenance').GetMethod('Pct'); Check 'lê porcentagens do Windows' ($pc.Invoke($null, @('[===  12.3%  ]')) -eq 12 -and $pc.Invoke($null, @('Estágio: 88%; Total: 37%; ETA')) -eq 37 -and $pc.Invoke($null, @('sem número')) -eq -1)
if ($script:bad) { "$($script:bad) falha(s)"; exit 1 } else { 'Tudo certo.' }
