# Testa as ferramentas de Desempenho, Estabilidade, Proteção do Windows e Aparelhos na rede.
# Sem opção: só a lógica, com casos montados. Com -Medir (administrador): roda as leituras neste computador e testa o desfazer numa chave própria.
param([string]$Exe = "$PSScriptRoot\..\dist\NetGrid\NetGrid.exe", [switch]$Medir)
$ErrorActionPreference='Stop'; $script:bad=0; function Check($n,$ok){ if($ok){"ok    $n"}else{"ERRO  $n";$script:bad++} }
Add-Type -AssemblyName System.Xml.Linq; $asm=[Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Resolve-Path $Exe))); function T($n){ $asm.GetType("NetGrid.$n") }
function New-List($t){ ,[Activator]::CreateInstance([Collections.Generic.List`1].MakeGenericType($t)) }
function Has($l,$re){ [bool](@($l) | ? { $_.Name -match $re -or $_.Detail -match $re }) }
function Top($l){ (@($l) | % { [int]$_.Sev } | measure -Max).Maximum }

# --- o que está pesando agora ---
$U=T 'Perf+Use'; function Use($n,$cpu,$io=0,$f=0,$p=1e8){ $u=[Activator]::CreateInstance($U); $u.Name=$n;$u.Cpu=$cpu;$u.Io=$io;$u.Faults=$f;$u.Private=$p; $u }
function Slow($uses,$cpu=10,$hot=0,$drv=.5,$free=50,$busy=3,$ms=1,$lim=100,$heat=$false,$temp=60,$gpu=5){ $l=New-List $U; $uses|%{$l.Add($_)}; (T Perf)::Verdict($l,$cpu,$cpu,$hot,$drv,$free,$busy,$ms,'X',$lim,$heat,$temp,$gpu,'jogo',16) }
$r=Slow @((Use a 2),(Use b 1)); Check 'computador folgado não acusa ninguém' ((Has $r 'Nada está segurando') -and (Top $r) -lt 2)
$r=Slow @((Use a 60),(Use b 25)) -cpu 95 -hot 90; Check 'processador cheio cita o maior consumidor' ((Has $r 'limite') -and (Has $r 'a \(60%\)') -and (Top $r) -eq 3)
Check 'um núcleo preso é só informação' ((Top (Slow @((Use preso 6.2)) -cpu 9)) -eq 1)
Check 'driver pesado aponta para a medição de drivers' (Has (Slow @((Use a 1)) -drv 9) 'Travadinhas')
Check 'calor é diferenciado de energia' ((Has (Slow @((Use a 1)) -lim 60 -heat $true) 'calor') -and (Has (Slow @((Use a 1)) -lim 60) 'plano de energia'))
Check 'pouca memória cita quem ocupa mais' (Has (Slow @((Use leve 1 0 0 1e7),(Use gordo 1 0 0 9e9)) -free 5) 'mais ocupa: gordo')
Check 'disco sobrecarregado cita quem mais grava' (Has (Slow @((Use a 1),(Use copia 1 9e7)) -busy 98 -ms 80) 'grava: copia')

# --- peças ---
$P=T Parts; Check 'velocidade escrita no pente' ($P::Rated('CMK16GX4M2B3200C16') -eq 3200 -and $P::Rated('F4-3600C16-8GVK') -eq 3600 -and $P::Rated('KHX2666C15D4/8G') -eq 2666)
Check 'código sem velocidade não vira palpite' ($P::Rated('ZMS5WMC8C2J0B46SPG') -eq 0 -and $P::Rated('M471A1K43CB1-CTD') -eq 0 -and $P::Rated($null) -eq 0)

# --- inicialização ---
$G=T 'Boot+Prog'; $l=New-List $G; $x=[Activator]::CreateInstance($G); $x.Name='A'; $x.File='C:\p\a.exe'; $l.Add($x); $y=[Activator]::CreateInstance($G); $y.Name='B'; $y.File='C:\p\b.exe'; $l.Add($y)
(T Boot)::Fill($l,[Xml.Linq.XDocument]::Parse('<StartupData><Process Name="C:\p\A.EXE" PID="1"><DiskUsage Units="bytes">4000000</DiskUsage><CpuUsage Units="us">1500000</CpuUsage></Process><Process Name="c:\p\a.exe"><DiskUsage>1000000</DiskUsage><CpuUsage>500000</CpuUsage></Process></StartupData>'))
Check 'soma os processos do mesmo programa' ($x.Cpu -eq 2 -and $x.Disk -eq 5e6 -and $x.Measured -and !$y.Measured)

# --- latência ---
$W=T 'Latency+Row'; function Row($n,$m){ $w=[Activator]::CreateInstance($W); $w.Name=$n;$w.File="C:\x\$n";$w.Max=$m;$w.Slow=1; $w }
function Lat($a){ $l=New-List $W; $a|%{$l.Add($_)}; (T Latency)::Verdict($l,30) }
Check 'latência baixa não acusa driver' (@(Lat @((Row a.sys 300))).Count -eq 1); $r=Lat @((Row nvlddmkm.sys 5200),(Row b.sys 90)); Check 'latência alta aponta o driver e o conserto' ((Top $r) -eq 3 -and (Has $r 'nvlddmkm.*5[,.]2 ms') -and (Has $r 'NVIDIA') -and !(Has $r '^b\.sys'))

# --- telas azuis ---
$C=T Crash; Check 'explica códigos conhecidos, inclusive a variante 0x1000007E' (($C::Explain(0x1A))[1] -match 'RAM' -and ($C::Explain(0x1000007E))[0] -eq ($C::Explain(0x7E))[0] -and ($C::Explain(0xABCD))[0] -match '0xABCD')
$f=[IO.Path]::GetTempFileName(); $b=New-Object byte[] 0x9000; [Text.Encoding]::ASCII.GetBytes('PAGEDU64').CopyTo($b,0); function P32($o,$v){ [BitConverter]::GetBytes([int]$v).CopyTo($b,$o) }; $n=25;$st=0xA0; P32 0x2028 0x3000; P32 0x202C 0x100; P32 0x2030 0x3200; P32 0x2034 $n; P32 0x2038 0x6000; P32 0x203C 0x2000
0..($n-1)|%{ $e=0x3200+$_*$st; $s=0x6000+$_*64; $nm=if($_ -eq 7){'ngteste7.sys'}else{"mod$_.sys"}; P32 $e $s; P32 $s $nm.Length; [Text.Encoding]::Unicode.GetBytes($nm).CopyTo($b,$s+4); [BitConverter]::GetBytes([int64](-8796093022208+$_*0x100000)).CopyTo($b,$e+56); P32 ($e+72) 0x8000 }; [BitConverter]::GetBytes([int64](-8796093022208+7*0x100000+0x1234)).CopyTo($b,0x3010); [IO.File]::WriteAllBytes($f,$b)
Check 'minidump montado: acha o driver na pilha' ((@($C::Suspects($f)) -join ',') -eq 'ngteste7.sys'); P32 (0x3200+3*$st) 0x10; [IO.File]::WriteAllBytes($f,$b); Check 'minidump incoerente não acusa ninguém' (@($C::Suspects($f)).Count -eq 0); Remove-Item $f

Check 'data da falha vem do arquivo, não do reenvio' ($C::DumpDate('\\?\C:\x\WATCHDOG-20261102-1842.dmp') -eq [datetime]'2026-11-02 18:42' -and $null -eq $C::DumpDate('x.xml'))

# --- histórico ---
$K=T 'History+Change'; function Chg($d,$t){ $c=[Activator]::CreateInstance($K); $c.When=$d;$c.Text=$t;$c }; $l=New-List $K; $now=Get-Date; $l.Add((Chg $now.AddDays(-11) 'driver')); $l.Add((Chg $now.AddDays(-30) 'velho')); $l.Add((Chg $now.AddDays(-9) 'depois'))
Check 'liga o problema só ao que veio logo antes' ((@((T History)::Before($now.AddDays(-10),$l,$now.AddDays(-60))) | % Text) -join ',' -eq 'driver'); Check 'problema antigo não ganha culpado' (@((T History)::Before($now.AddDays(-58),$l,$now.AddDays(-60))).Count -eq 0)

# --- saúde dos discos ---
$H=T DiskHealth; $I=T 'DiskHealth+Info'; function Disk($k='SSD'){ $i=[Activator]::CreateInstance($I); $i.Name='D';$i.Kind=$k; $i }
function NvDisk($set){ $d=New-Object byte[] 512; [BitConverter]::GetBytes([uint16]313).CopyTo($d,1); $d[3]=100;$d[4]=10;$d[5]=7; & $set $d; $i=Disk; $H::FromNvme($i,$d); $H::Judge($i) }
$j=NvDisk {}; Check 'NVMe saudável' ([int]$j.Sev -eq 0 -and $j.Detail -match '93%' -and $j.Detail -match '40 °C'); $j=NvDisk { param($d) $d[0]=4 }; Check 'NVMe com alerta pede cópia dos arquivos' ([int]$j.Sev -eq 3 -and $j.Detail -match 'Copie'); $j=NvDisk { param($d) $d[5]=93 }; Check 'NVMe gasto avisa antes do fim' ([int]$j.Sev -eq 2)
function Ata($id,$raw){ $v=New-Object byte[] 512; $v[2]=$id; $v[5]=100; [BitConverter]::GetBytes([uint32]$raw).CopyTo($v,7); $i=Disk 'HD mecânico'; $H::FromSmart($i,$v); $H::Judge($i) }
Check 'HD com setor pendente é grave' ([int](Ata 197 3).Sev -eq 3); Check 'HD com poucos setores trocados é alerta' ([int](Ata 5 2).Sev -eq 2); Check 'HD sem erros' ([int](Ata 5 0).Sev -eq 0)

# --- certificados ---
$S=T Guard; $o='Microsoft Windows Production PCA 2011 Microsoft Corporation UEFI CA 2011 '; $n4='Windows UEFI CA 2023 Microsoft UEFI CA 2023 Microsoft Option ROM UEFI CA 2023'
Check 'certificados completos' ((Top ($S::CertVerdict($o+$n4,'Microsoft Corporation KEK 2K CA 2023','Updated',0))) -eq 0); Check 'certificados ausentes' ((Top ($S::CertVerdict($o,'Microsoft Corporation KEK CA 2011','NotStarted',0))) -eq 2 -and (Has ($S::CertVerdict($o,'x','',5)) '0x5'))
Check 'PC que só aceita Windows não precisa dos de terceiros' ((Top ($S::CertVerdict('Windows UEFI CA 2023','Microsoft Corporation KEK 2K CA 2023','Updated',0))) -eq 0)
Check 'separa rede local de internet' (!(@('8.8.8.8','172.32.0.1','2606:4700::1111','100.128.0.1')|?{$S::Local([Net.IPAddress]$_)}) -and @('10.1.1.1','172.16.0.1','192.168.0.9','127.0.0.1','100.64.0.1','fe80::1','fd00::1'|?{$S::Local([Net.IPAddress]$_)}).Count -eq 7)
Check 'nome de quem assina' ($S::Signer('CN=Discord Inc., O=Discord Inc., L=SF') -eq 'Discord Inc.' -and $S::Signer('CN=x, O="Valve, Corp", C=US') -eq 'Valve, Corp')

# --- drivers vulneráveis: a lista real deste Windows ---
$D=T BadDrivers; $pf="$env:windir\System32\CodeIntegrity\driversipolicy.p7b"; if(Test-Path $pf){ $raw=[IO.File]::ReadAllBytes($pf); $p=$D::Parse($raw); Check "lista da Microsoft lida ($($p.Hashes.Count) arquivos, $($p.Names.Count) nomes)" ($p.Hashes.Count -gt 500 -and $p.Names.Count -gt 50)
  $no=[string[]]@(); $hw=$p.Names | ? Name -eq 'HWiNFO32.SYS' | select -First 1; $nm=[string[]]@('HWiNFO32.SYS'); $above=New-Object Version ($hw.Max.Major+1),0,0,0
  Check 'versão dentro da faixa é apontada e a corrigida não' ($D::Match($p,$no,$nm,$hw.Max) -eq $false -and $null -eq $D::Match($p,$no,$nm,$above)); Check 'arquivo idêntico é apontado' ($D::Match($p,[string[]]@(@($p.Hashes)[5]),$no,[version]'1.0.0.0') -eq $true); Check 'lista cortada é recusada' ($null -eq $D::Parse([byte[]]$raw[0..60000]))
  # a assinatura embutida num arquivo traz a impressão digital dele: a calculada aqui tem de aparecer lá dentro
  $own=@("$env:windir\System32\drivers\tcpip.sys","$env:windir\System32\drivers\ntfs.sys","$env:windir\System32\ntoskrnl.exe" | ? { $h=@($D::Hash($_))[1]; [BitConverter]::ToString([IO.File]::ReadAllBytes($_)).Contains($h) }); Check 'impressão digital igual à da assinatura do arquivo' ($own.Count -ge 1) }

# --- aparelhos na rede ---
$L=T Lan; $g=$L::Range([Net.IPAddress]'192.168.1.77',24); Check 'faixa /24 e corte de rede enorme' ($g.Count -eq 254 -and "$($g[0])" -eq '192.168.1.1' -and "$($g[253])" -eq '192.168.1.254' -and $L::Range([Net.IPAddress]'10.5.6.7',8).Count -eq 1022)
$b=New-Object byte[] 93; $b[56]=2; [Text.Encoding]::ASCII.GetBytes('GRUPO          ').CopyTo($b,57); $b[73]=0x80; [Text.Encoding]::ASCII.GetBytes('SALA-PC        ').CopyTo($b,75); Check 'nome NetBIOS ignora o grupo' ($L::NetBios($b) -eq 'SALA-PC' -and $null -eq $L::NetBios([byte[]](1,2,3)))
$q=[byte[]](0,0,0x84,0,0,0,0,1,0,0,0,0)+[byte[]](1,49,1,48,1,48,2,49,48,7)+[Text.Encoding]::ASCII.GetBytes('in-addr')+[byte[]](,4)+[Text.Encoding]::ASCII.GetBytes('arpa')+[byte[]](0,0,12,0,1,0,0,0,9,0,11,2,84,86,5)+[Text.Encoding]::ASCII.GetBytes('local')+[byte[]](0,0); Check 'nome anunciado por mDNS' ($L::Ptr($q) -eq 'TV.local')
$z=[byte[]](0,0,0,0,0,0,0,1,0,0,0,0,0xC0,12,0,12,0,1,0,0,0,0,0,2,0xC0,12); $null=$L::Ptr($z); Check 'resposta em laço não trava' $true

function Dev($ip,$known){ $d=[Activator]::CreateInstance((T LanDevice)); $d.Ip=$ip; $d.Mac="AA:BB:CC:00:00:$ip"; $d.Kind=''; $d.Known=$known; $d }
$l=New-List (T LanDevice); $l.Add((Dev '1' $false)); $l.Add((Dev '2' $false)); Check 'primeira busca não trata tudo como intruso' ((Top ((T Lan)::Items($l))) -lt 2); $l[0].Known=$true; Check 'depois, o não marcado é novo' ((Top ((T Lan)::Items($l))) -eq 2 -and (Has ((T Lan)::Items($l)) '^Novo'))

if($Medir){
  $none=[Threading.CancellationToken]::None; $say=[Action[string]]{param($m)}; $un=T Undo; $key='HKCU\Software\NetGridTeste'
  try { $nst=[Reflection.BindingFlags]'NonPublic,Static'; reg add $key /v A /t REG_DWORD /d 7 /f | Out-Null
    foreach($c in @('A',9),@('B',1)){ $s=$un::Dword('teste',"t$($c[0])",$key,$c[0],$c[1]); $a=[Array]::CreateInstance((T Step),1); $a.SetValue($s,0); $un::Do($a) }
    Check 'aplica no registro' ($un::Int($key,'A',-1) -eq 9 -and $un::Int($key,'B',-1) -eq 1 -and $un::Items('teste').Count -eq 2); $un::Back('teste','tA'); $un::Back('teste','tB'); Check 'desfaz: valor antigo volta e o novo some' ($un::Int($key,'A',-1) -eq 7 -and $un::Int($key,'B',-1) -eq -1 -and $un::Items('teste').Count -eq 0)
    $pr=[Activator]::CreateInstance((T "Boot+Prog")); $pr.Path='HKCU\Software\NetGridTeste\Run'; $pr.Value='X'; $en=(T Boot).GetMethod('Enabled',$nst); (T Boot)::Set($pr,$false); $o1=$en.Invoke($null,@($pr.Path,'X')); (T Boot)::Set($pr,$true); Check 'interruptor da inicialização liga e desliga' (!$o1 -and $en.Invoke($null,@($pr.Path,'X')))
  } finally { reg delete $key /f | Out-Null }
}
exit $script:bad
