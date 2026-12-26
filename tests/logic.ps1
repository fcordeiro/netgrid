# Testa a limpeza (em pasta descartável) e as conclusões do diagnóstico em cenários simulados.
param([string]$Exe = "$PSScriptRoot\..\dist\NetGrid\NetGrid.exe")
$ErrorActionPreference='Stop'; $script:bad=0
$asm=[Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Resolve-Path $Exe)))
function Check($n,$ok){ if($ok){"ok    $n"}else{"ERRO  $n";$script:bad++} }
$nf=[Reflection.BindingFlags]'NonPublic,Public,Static,Instance'
# --- limpeza ---
$t=Join-Path $env:TEMP ("ngt-"+[guid]::NewGuid().ToString('N').Substring(0,6)); $a="$t\alvo"; $f="$t\fora"; New-Item -ItemType Directory "$a\sub",$f | Out-Null
foreach($p in "$a\velho.tmp","$a\sub\velho.tmp","$a\novo.tmp","$f\intocavel.txt"){ Set-Content $p 'x' }
foreach($p in "$a\velho.tmp","$a\sub\velho.tmp","$f\intocavel.txt"){ $i=Get-Item $p; $i.CreationTime=$i.LastWriteTime=(Get-Date).AddDays(-9) }
cmd /c mklink /J "$a\atalho" "$f" | Out-Null
$tt=$asm.GetType('NetGrid.Maintenance+Target'); $tg=[Activator]::CreateInstance($tt,$true); $tt.GetField('Dirs').GetValue($tg).Add($a); $tt.GetField('MinHours').SetValue($tg,24)
$it=[Activator]::CreateInstance($asm.GetType('NetGrid.Item')); $it.Name='teste'; $it.Tag=$tg
$li=[Activator]::CreateInstance([Collections.Generic.List`1].MakeGenericType($asm.GetType('NetGrid.Item'))); $li.Add($it)
$asm.GetType('NetGrid.Maintenance').GetMethod('Cleanup',$nf).Invoke($null,@($li,[Action[string]]{param($s)},[Threading.CancellationToken]::None)) | Out-Null
Check 'apaga arquivo antigo' (!(Test-Path "$a\velho.tmp") -and !(Test-Path "$a\sub\velho.tmp"))
Check 'mantém arquivo recente' (Test-Path "$a\novo.tmp")
Check 'não atravessa junção' (Test-Path "$f\intocavel.txt")
New-Item -ItemType Directory "$a\projeto\sub","$a\lixo","$a\repo\.git" | Out-Null
foreach($p in "$a\projeto\sub\peca.stl","$a\projeto\nota.tmp","$a\lixo\a.tmp","$a\repo\.git\HEAD","$a\solto.docx","$a\solto.tmp"){ Set-Content $p 'x'; $i=Get-Item $p; $i.CreationTime=$i.LastWriteTime=(Get-Date).AddDays(-9) }
$tt.GetField('Work').SetValue($tg,$false); $asm.GetType('NetGrid.Maintenance').GetMethod('Cleanup',$nf).Invoke($null,@($li,[Action[string]]{param($s)},[Threading.CancellationToken]::None)) | Out-Null
Check 'preserva pasta com trabalho' ((Test-Path "$a\projeto\sub\peca.stl") -and (Test-Path "$a\projeto\nota.tmp") -and (Test-Path "$a\repo\.git\HEAD") -and (Test-Path "$a\solto.docx"))
Check 'apaga sobra comum' (!(Test-Path "$a\lixo\a.tmp") -and !(Test-Path "$a\solto.tmp"))
Check 'junção segue intocada' (Test-Path "$f\intocavel.txt")
cmd /c rmdir "$a\atalho"; Remove-Item $t -Recurse -Force
# --- diagnóstico ---
function New-T($n){ [Activator]::CreateInstance($asm.GetType("NetGrid.$n")) }
function Ping($avg,$loss,$jit=1){ $p=New-T PingStats; $p.Target='x';$p.Label='x';$p.Sent=100;$p.Received=100-$loss;$p.Avg=$avg;$p.Min=$avg;$p.P95=$avg+$jit*2;$p.Jitter=$jit; $p }
function Base($kind){ $r=New-T Report; $l=$r.Link; $l.Connected=$true;$l.Kind=$kind;$l.LinkMbps=1000;$l.Gateway='192.168.0.1';$l.AutoTuning='normal'; if($kind -eq 'Wi-Fi'){$l.Rssi=-50;$l.Band='5 GHz'}
  $r.Gateway=Ping 2 0; $r.Internet.Add((Ping 12 0)); $r.Speed.Ok=$true;$r.Speed.DownMbps=300;$r.Speed.UpMbps=150;$r.Speed.DownPing=Ping 25 0;$r.Speed.UpPing=Ping 25 0;$r.Speed.GatewayLoad=Ping 3 0;$r.Speed.GatewayLoadUp=Ping 3 0; $r.Nat.UdpOk=$true;$r.Mtu=1500;$r.Machine.RamUsedPct=50
  $d=New-T DnsStats;$d.Configured=$true;$d.Sent=12;$d.Ok=12;$d.Avg=15;$d.Label='c';$r.Dns.Add($d); $s=New-T ServiceResult;$s.Name='PSN';$s.Status='Conectado';$r.Services.Add($s)
  $c=$r.Capture;$c.Ran=$true;$c.Tcp=20000;$c.InSegs=20000;$c.SegsIdle=5000;$c.SegsLoad=15000;$c.DnsCount=30; $r }
function Diag($r){ $asm.GetType('NetGrid.Diagnosis').GetMethod('Build').Invoke($null,@($r)) | Out-Null; $r }
function Retr($r,$idle,$load){ $r.Capture.RetransIn=$idle+$load;$r.Capture.RetransIdle=$idle;$r.Capture.RetransLoad=$load }
function Why($r){ ($r.Findings | Where-Object Id -eq 'retransmissao').What }
$r=Diag (Base 'Cabo'); Check 'rede saudável sem achados' ($r.Findings.Count -eq 0)
$r=Base 'Wi-Fi'; $r.Link.Rssi=-79; $r.Gateway=Ping 20 5 25; $r.Internet[0]=Ping 40 5 25; Retr $r 200 500; $r=Diag $r; Check 'retransmissão por Wi-Fi ruim' ((Why $r) -match 'Wi-Fi ruim'); Check 'aponta Wi-Fi fraco' ($r.Findings.Id -contains 'wifi-fraco'); Check 'não culpa o provedor' ($r.Findings.Id -notcontains 'perda-provedor')
$r=Base 'Cabo'; $r.Link.ErrorsDelta=80; Retr $r 200 500; Check 'retransmissão por hardware' ((Why (Diag $r)) -match 'hardware')
$r=Base 'Cabo'; $r.Speed.DownPing=Ping 220 1; Retr $r 10 700; Check 'retransmissão por congestionamento' ((Why (Diag $r)) -match 'congestionamento')
$r=Base 'Cabo'; $r.Internet[0]=Ping 30 6; Retr $r 200 500; $r=Diag $r; Check 'retransmissão no provedor' ((Why $r) -match 'provedor'); Check 'perda no provedor' ($r.Findings.Id -contains 'perda-provedor')
$r=Base 'Cabo'; $r.Gateway=Ping 3 30; $r=Diag $r; Check 'roteador que ignora ping não vira problema' ($r.Findings.Count -eq 0)
$r=Base 'Cabo'; Retr $r 1 5; Check 'retransmissão normal não vira problema' ((Diag $r).Findings.Count -eq 0)
$r=Base 'Cabo'; $r.Capture.WindowFullByRemote=60; $r.Machine.CpuPct=95; Check 'computador não dá conta' ((Diag $r).Findings.Id -contains 'janela')
$r=Base 'Cabo'; $r.Dns[0].Avg=700; $r.Dns[0].Slow=9; Check 'DNS lento' ((Diag $r).Findings.Id -contains 'dns-lento')
$r=Base 'Cabo'; $r.Capture.OutOfOrder=1500; Check 'fora de ordem' ((Diag $r).Findings.Id -contains 'fora-de-ordem')
$r=Base 'Cabo'; $r.Link.Connected=$false; Check 'sem conexão' ((Diag $r).Findings.Id -contains 'sem-link')
# --- conclusões tiradas dos pacotes ---
function Ids($r){ ,@((Diag $r).Findings | % Id) }
function Srv($h,$n,$con,$rep){ $s=New-T ServerTime; $s.Host=$h;$s.Ip='203.0.113.9';$s.Process='p';$s.Port=443;$s.Conns=$n;$s.ConnectMs=$con;$s.ReplyMs=$rep; $s }
function Fail($p,$ip,$n,$ref=$false){ $f=New-T FailedConn; $f.Process=$p;$f.Host=$ip;$f.Ip=$ip;$f.Port=443;$f.Count=$n;$f.Refused=$ref; $f }
$r=Base 'Cabo'; $r.Capture.Servers.Add((Srv 'longe' 4 700 50)); $r.Capture.Servers.Add((Srv 'perto' 9 20 15)); $r=Diag $r; Check 'servidor lento é culpa dele, sem alarme' ((@($r.Findings)[0].Id -eq 'servidor-lento') -and [int]$r.Worst -eq 1)
$r=Base 'Cabo'; $r.Capture.Servers.Add((Srv 'longe' 2 900 50)); Check 'poucas conexões não acusam servidor' ((Ids $r).Count -eq 0)
$r=Base 'Cabo'; 1..6|%{ $r.Capture.Servers.Add((Srv "s$_" 5 700 50)) }; Check 'tudo lento não é culpa de um servidor' ((Ids $r) -notcontains 'servidor-lento')
$r=Base 'Cabo'; $r.Capture.Connects=40; $r.Capture.Failed.Add((Fail 'jogo' '203.0.113.1' 3)); $r=Diag $r; Check 'programa bloqueado é citado pelo nome' (@($r.Findings)[0].Title -match '^jogo não consegue')
$r=Base 'Cabo'; $r.Capture.Connects=40; $r.Capture.Failed.Add((Fail 'x' '203.0.113.1' 1)); Check 'uma falha isolada não vira achado' ((Ids $r).Count -eq 0)
$r=Base 'Cabo'; $r.Capture.Connects=20; 1..6|%{ $r.Capture.Failed.Add((Fail "p$_" "203.0.113.$_" 2)) }; Check 'muitos destinos mudos viram alerta' ([int](Diag $r).Worst -eq 2)
$r=Base 'Cabo'; $r.Capture.V6Connects=5; $r.Capture.V6Dead=5; $r.Capture.Failed.Add((Fail 'x' '2001:db8::1' 5)); $i=Ids $r; Check 'IPv6 quebrado explica as falhas dele' ($i -contains 'ipv6-mudo' -and $i -notcontains 'conexoes-falhas')
$r=Base 'Cabo'; $r.Capture.DnsServFail=8; Check 'DNS com erros' ((Ids $r) -contains 'dns-erros'); $r=Base 'Cabo'; $r.Capture.DnsNx=20; Check 'nome inexistente não é defeito' ((Ids $r).Count -eq 0)
$r=Base 'Cabo'; $k=New-T IpConflict; $k.Ip='192.168.0.10'; $k.Own=$true; $k.Macs.Add('AA'); $r.Capture.Conflicts.Add($k); $r.Capture.DhcpServers.Add('a'); $r.Capture.DhcpServers.Add('b'); $i=Ids $r; Check 'conflito de IP e DHCP duplo' ($i -contains 'conflito-ip' -and $i -contains 'dhcp-duplo')
exit $script:bad
