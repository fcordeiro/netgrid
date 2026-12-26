# Testa o Gravador de falhas com vigias montadas. Com -Gravar (administrador): grava 25 s de verdade e confere filtros, pacotes e limpeza.
param([string]$Exe = "$PSScriptRoot\..\dist\NetGrid\NetGrid.exe", [switch]$Gravar)
$ErrorActionPreference='Stop'; $script:bad=0; function Check($n,$ok){ if($ok){"ok    $n"}else{"ERRO  $n";$script:bad++} }
[AppDomain]::CurrentDomain.SetData('APPBASE',(Split-Path (Resolve-Path $Exe))+'\') # o programa procura o Wireshark ao lado dele
$asm=[Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Resolve-Path $Exe))); function T($n){ $asm.GetType("NetGrid.$n") }; $R=T Recorder; $SM=T 'Recorder+Sample'
function New-List($t){ ,[Activator]::CreateInstance([Collections.Generic.List`1].MakeGenericType($t)) }
# roteiro: "quantidade:estado" separados por espaço. o=ok p=placa r=roteador i=provedor d=dns l=lento m=ping do roteador perdido z=pausa de 60 s
function Tape($script,[switch]$mute){ $l=New-List $SM; $t=1000.0; foreach($p in $script.Split(' ')){ $n,$k=$p.Split(':'); if($k -eq 'z'){$t+=60;continue}; 1..[int]$n|%{ $s=[Activator]::CreateInstance($SM); $s.T=$t;$s.Link=$k -ne 'p'; $s.Gw=if($mute){-1}elseif($k -eq 'p'){-2}elseif($k -in 'r','m'){-1}else{2}; $s.Net=if($k -in 'p','r','i'){-1}elseif($k -eq 'l'){900}else{15}; $s.Dns=if($k -eq 'd'){-1}else{20}; $l.Add($s); $t+=1 } }; ,$l }
function Ev($s,[switch]$mute){ ,@($R::Detect((Tape $s -mute:$mute))) }
function Kinds($s,[switch]$mute){ ((Ev $s -mute:$mute) | % Kind) -join ',' }
Check 'conexão boa não tem falhas' ((Ev '300:o').Count -eq 0)
$e=Ev '60:o 40:r 60:o'; Check 'roteador mudo por 40 s' ($e.Count -eq 1 -and $e[0].Kind -eq 'roteador' -and $e[0].Seconds -ge 39 -and $e[0].Seconds -le 41 -and !$e[0].Open)
Check 'provedor, com o roteador respondendo' ((Kinds '60:o 20:i 60:o') -eq 'provedor')
Check 'cabo solto: a causa é a placa, o resto é consequência' ((Kinds '60:o 10:p 8:r 15:i 60:o') -eq 'placa')
Check 'roteador que ignora ping não é acusado' ((Kinds '60:o 20:r 60:o' -mute) -eq 'internet')
Check 'perda de 1 ou 2 respostas não é queda' ((Ev '60:o 2:i 60:o 1:r 60:o').Count -eq 0); Check 'ping do roteador perdido com internet boa não é falha' ((Ev '60:o 30:m 60:o').Count -eq 0)
Check 'volta curta não divide a queda' ((Ev '60:o 10:i 2:o 10:i 60:o').Count -eq 1); Check 'duas quedas separadas' ((Ev '60:o 10:i 30:o 10:r 60:o').Count -eq 2)
Check 'suspensão não conta como queda' ((Ev '60:o 1:z 60:o').Count -eq 0); $e=Ev '60:o 5:i 1:z 60:o'; Check 'suspensão encerra a queda' ($e.Count -eq 1 -and $e[0].Seconds -lt 6)
Check 'DNS e lentidão' ((Kinds '60:o 12:d 60:o 10:l 60:o') -eq 'dns,lento'); $e=Ev '60:o 20:i'; Check 'queda em andamento no fim' ($e[0].Open)
$SS=T 'Recorder+Session'; $s=[Activator]::CreateInstance($SS); $s.Start=1000;$s.Link.Kind='Cabo'; (Tape '60:o 5:i 1:z 60:o')|%{$s.Samples.Add($_)}; Check 'tempo de vigia desconta a suspensão' ($s.Watched -lt 140)
$w=$R::Windows($R::Detect((Tape '300:o 10:i 60:o 10:i 900:o 10:r 60:o'))); Check 'trechos próximos se unem' ($w.Count -eq 2 -and $w[0].Item1 -eq 1180)
$MK=T 'Tshark+NetMark'; $m=New-List $MK; 1..4|%{ $x=[Activator]::CreateInstance($MK); $x.T=1060+$_*5; $x.Kind='arp?'; $m.Add($x) }; $e=@($R::Detect((Tape '60:o 40:r 60:o')))[0]; $R::Explain($e,$m,(New-List (T 'Recorder+Note'))); Check 'evidência: chamou o roteador e ninguém respondeu' ("$($e.Evidence)" -match 'chamou o roteador 4 vezes')
$s=[Activator]::CreateInstance($SS); $s.Start=1000;$s.End=1160;$s.Link.Kind='Cabo'; (Tape '60:o 40:r 60:o')|%{$s.Samples.Add($_)}; $s.Events=$R::Detect($s.Samples); $i=@($R::Items($s)); Check 'resultado: 1 queda, com conserto' ($i[0].Name -match '^1 queda em 2 min' -and $i[0].Detail -match 'cabo' -and $i[1].Name -match 'roteador parou')
$f=[IO.Path]::GetTempFileName(); $s.Machine='<b>&'; $R::Save($s,$f); $h=[IO.File]::ReadAllText($f); Remove-Item $f; Check 'arquivo salvo protege o texto' ($h.Contains('&lt;b&gt;&amp;') -and !$h.Contains('<b>&') -and $h.Contains("fill='#ff6a4d'"))
# recorte da captura: 10 pacotes, um por segundo; guarda só os trechos pedidos
$d=(T Util).GetProperty('Session').GetValue($null); $pc="$d\a.pcap"; $o=New-Object IO.MemoryStream; $bw=New-Object IO.BinaryWriter $o; [uint32]2712847316,[uint16]2,[uint16]4,0,0,65535,1|%{$bw.Write($_)}; 0..9|%{ $bw.Write([uint32](1000+$_)); $bw.Write([uint32]0); $bw.Write(60); $bw.Write(60); $bw.Write((New-Object byte[] 60)) }; [IO.File]::WriteAllBytes($pc,$o.ToArray())
$tp=[Tuple[double,double]]; $wl=New-List $tp; $wl.Add([Tuple]::Create(1001.5,1003.5)); $wl.Add([Tuple]::Create(1007.0,1008.0)); $q=(T Tshark)::Slice($pc,"$d\b.pcap",$wl); $n=if($q){((Get-Item $q).Length-24)/76}; Check "recorte guarda só os trechos das falhas ($n de 10 pacotes)" ($n -eq 4)
$wl=New-List $tp; $wl.Add([Tuple]::Create(1.0,2.0)); Check 'recorte vazio não gera arquivo' ($null -eq (T Tshark)::Slice($pc,"$d\c.pcap",$wl)); if(!$Gravar){ (T Util)::CleanupSession() }
if($Gravar){
  $say=[Action[string]]{param($m) "      $m" | Out-Host}; $cts=New-Object Threading.CancellationTokenSource; $cts.CancelAfter(25000)
  $web=Start-Job { Start-Sleep 5; 1..3|%{ try{ (New-Object Net.WebClient).DownloadString('http://example.com')|Out-Null }catch{}; curl.exe -s -m 5 http://192.0.2.1:81; try{ [Net.Dns]::GetHostAddresses("ng$(Get-Random).example.com")|Out-Null }catch{}; Start-Sleep 1 } }
  $i=@($R::Watch($say,$cts.Token)); $c=$R::Last.Capture; $i|%{ "      $($_.Name) | $($_.Detail)" }; "      pacotes $($c.Seen) tcp $($c.Tcp) conexões $($c.Connects) dns $($c.DnsCount) dhcp $($c.DhcpServers -join ' ') método $($c.Method)"
  Check 'gravou pacotes' ($c.Ran -and $c.Seen -gt 20); Check 'viu DNS e conexões abrindo' ($c.DnsCount -gt 0 -and $c.Connects -gt 0 -and $c.Servers.Count -gt 0); Check 'só o essencial: nenhum dado de conexão' ($c.InSegs + $c.OutSegs -lt 20)
  Check 'destino mudo foi notado' ([bool]($c.Failed|? Ip -eq '192.0.2.1')); Check 'respondeu ao menos um servidor DHCP' ($c.DhcpServers.Count -gt 0); Check 'filtros do pktmon removidos' (!((pktmon filter list) -match 'NetGrid')); Check 'pktmon parado' (!(Get-ChildItem "$env:TEMP\NetGrid-*" -Recurse -Filter vigia.pcap -EA 0)); (T Util)::CleanupSession(); Remove-Job $web -Force
}
exit $script:bad
