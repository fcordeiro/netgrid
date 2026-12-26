# Testa "Definir DNS". Sem administrador, só a escolha e a validação. Com -Trocar (administrador), troca o DNS deste computador por alguns segundos e devolve tudo no fim.
param([string]$Exe = "$PSScriptRoot\..\dist\NetGrid\NetGrid.exe", [switch]$Trocar)
$ErrorActionPreference='Stop'; $script:bad=0; function Check($n,$ok){ if($ok){"ok    $n"}else{"ERRO  $n";$script:bad++} }
$asm=[Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Resolve-Path $Exe))); $D=$asm.GetType('NetGrid.DnsSet'); $H=$asm.GetType('NetGrid.DnsHost'); $nf=[Reflection.BindingFlags]'NonPublic,Public,Static'
function Srv($n,$score,$cur=$false,$ok=38){ $h=[Activator]::CreateInstance($H); $h.Name=$n;$h.Known=$h.Fresh=$h.Score=$score;$h.Sent=38;$h.Ok=$ok;$h.Current=$cur; $h }
function Pick($a){ $l=[Activator]::CreateInstance([Collections.Generic.List`1].MakeGenericType($H)); $a|%{$l.Add($_)}; $r=$D::Pick($l); if($r){$r.Name} }
Check 'recomenda o mais rápido' ((Pick @((Srv a 40 $true),(Srv b 12),(Srv c 20))) -eq 'b')
Check 'empate mantém o atual' ((Pick @((Srv a 14 $true),(Srv b 12))) -eq 'a')
Check 'descarta quem falha muito' ((Pick @((Srv a 40 $true),(Srv b 5 $false 30))) -eq 'a')
Check 'atual sem resposta não é recomendado' ((Pick @((Srv a 1 $true 0),(Srv b 30))) -eq 'b')
Check 'ninguém respondeu' ($null -eq (Pick @((Srv a 1 $true 0))))
Check 'aceita só endereços úteis' ($D::Check(' 1.1.1.1 ',$false) -eq '1.1.1.1' -and !($D::Check('010.0.0.1',$false)) -and !($D::Check('8.8.8',$false)) -and !($D::Check('127.0.0.1',$false)) -and !($D::Check('fe80::1',$true)))
if($Trocar){
  $log=[Action[string]]{param($x) $script:said=$x; "      $x" | Out-Host}; $sf=$D.GetProperty('Saved',$nf).GetValue($null); $had=Test-Path $sf; if($had){$old=[IO.File]::ReadAllText($sf)}
  $nic=@($D.GetMethod('Nics',$nf).Invoke($null,@())); $orig=@($nic | %{ $D.GetMethod('Snap',$nf).Invoke($null,[object[]]@($_.PSObject.BaseObject)) }); $id=$nic[0].Id
  function Dump { $orig | %{ foreach($k in "Tcpip\Parameters\Interfaces\$($_.Id)","Tcpip6\Parameters\Interfaces\$($_.Id)"){ $p=Get-ItemProperty "HKLM:\SYSTEM\CurrentControlSet\Services\$k" -ea 0; "$k|$($p.NameServer)|$($p.ProfileNameServer)" }; (reg query "HKLM\SYSTEM\CurrentControlSet\Services\Dnscache\InterfaceSpecificParameters\$($_.Id)" /s 2>$null) -join "`n" } | Out-String }
  function Eff($v6=$false){ @($D.GetMethod('Effective',$nf).Invoke($null,@($id,$v6))) }
  function Fails($h){ try{ $D::Apply($h,$log); '' }catch{ $e=$_.Exception; while($e.InnerException){$e=$e.InnerException}; $e.Message } }
  $before=Dump
  try {
    $cf=$D::Public() | ? Name -eq 'Cloudflare'; $D::Apply($cf,$log); Check 'troca para Cloudflare' (((Eff) -join ',') -eq '1.1.1.1,1.0.0.1'); Check 'o Windows resolve nomes' ([bool](Resolve-DnsName www.example.com -Type A -DnsOnly -ea 0)); $mid=Dump
    $x=[Activator]::CreateInstance($H); $x.Name='x'; $x.V4.Add('192.0.2.1'); $m=Fails $x; "      $m"; Check 'recusa servidor mudo sem alterar' ($m -match 'Nada foi alterado' -and (Dump) -eq $mid)
    $x=[Activator]::CreateInstance($H); $x.Name='x'; $x.V4.Add('8.8.8.8'); $x.V4.Add('isto nao e ip'); $m=Fails $x; "      $m"; Check 'falha no meio devolve o anterior' ($m -match 'foi devolvido' -and (Dump) -eq $mid)
    $x=[Activator]::CreateInstance($H); $x.Name='auto'; $x.Auto=$true; $D::Apply($x,$log); $st=$D::State(); Check 'volta ao automático' ($st.Auto -and (Eff)[0] -eq ($st.Dhcp -split '[ ,]')[0])
    $D::Undo($log); Check 'desfazer devolve o anterior' ((Dump) -eq $mid)
  } finally {
    foreach($o in $orig){ $D.GetMethod('PutBack',$nf).Invoke($null,[object[]]@($o.PSObject.BaseObject)) }; ipconfig /flushdns | Out-Null; if($had){[IO.File]::WriteAllText($sf,$old)}elseif(Test-Path $sf){Remove-Item $sf}
    $after=Dump; Check 'configuração original intacta no fim' ($after -eq $before); if($after -ne $before){ "ANTES`n$before`nDEPOIS`n$after" }
  }
}
exit $script:bad
