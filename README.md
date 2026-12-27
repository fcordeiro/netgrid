<div align="center">

<img src="docs/img/sobre.gif" alt="Abertura animada do NetGrid: um disco de luz se fecha e o nome do autor é desenhado em traço de neon" width="820">

# NetGrid

**Descubra por que a internet está ruim, em cerca de um minuto e em português claro.**

Diagnóstico de rede portátil para Windows, com Wireshark incluído e nada para instalar.

[![Baixar](https://img.shields.io/github/v/release/fcordeiro/netgrid?label=baixar&color=8debff&labelColor=02070b&style=for-the-badge)](https://github.com/fcordeiro/netgrid/releases/latest)
[![Windows](https://img.shields.io/badge/Windows-10%20%7C%2011-ff9d2e?labelColor=02070b&style=for-the-badge)](#requisitos)
[![Licença](https://img.shields.io/badge/licen%C3%A7a-uso%20n%C3%A3o%20comercial-8debff?labelColor=02070b&style=for-the-badge)](LICENSE.md)

[Começar](#comece-em-3-passos) · [Como ler o relatório](#como-ler-o-relatório) · [O que ele testa](#o-que-ele-testa) · [Desempenho](#desempenho-e-estabilidade) · [Segurança](#segurança) · [Manutenção](#manutenção-do-computador) · [Ferramentas](#ferramentas) · [Dúvidas](#dúvidas-comuns)

</div>

---

## Para que serve

"A internet está lenta" pode ser Wi-Fi fraco, roteador sobrecarregado, provedor, DNS ou o próprio computador. O NetGrid mede cada trecho do caminho e aponta **onde** está o problema, **o que ele causa** e **o que fazer**.

![Tela de diagnóstico concluído, com o disco indicando os problemas encontrados](docs/img/diagnostico.png)

<sub>As telas deste documento usam dados fictícios.</sub>

## Comece em 3 passos

1. **Baixe** o [`NetGrid-portatil.zip`](https://github.com/fcordeiro/netgrid/releases/latest) e extraia a pasta inteira, no computador ou em um pendrive.
2. **Abra** o `NetGrid.exe` e clique em **Sim** quando o Windows pedir permissão de administrador. Se clicar em **Não**, ele abre em modo limitado, sem a análise de pacotes e sem parte da manutenção.
3. **Clique** em **Iniciar diagnóstico** e espere cerca de um minuto.

O relatório abre na tela e uma cópia em HTML fica na pasta `Relatorios`, pronta para enviar. Para ter um PDF, clique em **Salvar em PDF**: há uma versão para o cliente e outra completa, com os detalhes técnicos. O nome do técnico fica salvo para as próximas vezes.

> [!NOTE]
> O Windows pode avisar que o fornecedor é desconhecido, porque o programa não tem assinatura digital. Confira se você baixou desta página, clique em **Mais informações** e depois em **Executar assim mesmo**.

> [!WARNING]
> O teste de velocidade pode consumir até 800 MB. Tenha cuidado em internet móvel.

## Como ler o relatório

![Relatório com o caminho da conexão e os problemas explicados](docs/img/relatorio.png)

A linha no topo mostra o caminho dos dados, do computador até os jogos. O ponto vermelho é onde a falha está. Abaixo dela, cada problema traz três respostas:

| No relatório | Responde |
|---|---|
| **Título** | O que está errado? |
| **O que isso causa** | O que a pessoa sente no dia a dia? |
| **O que fazer** | Qual é o próximo passo? |

O botão **Avançado** mostra as medições, o grau de confiança de cada conclusão e abre a captura no Wireshark já filtrada, com menus, colunas, cores e botões de filtro em português.

## O que ele testa

- **Computador e conexão:** peças, Windows, cabo, Wi-Fi ou rede móvel, sinal, canal e driver.
- **Caminho até a internet:** perda, tempo de resposta, rota, MTU e DNS.
- **Velocidade:** download, upload e quanto a resposta piora com a rede ocupada.
- **Jogos:** PlayStation Network, Xbox, EA, Rockstar, Steam, Epic, Riot, Battle.net, Ubisoft, Nintendo, Roblox, Minecraft e Discord.
- **NAT e portas:** tipo de NAT, NAT duplo, CGNAT, UPnP e portas abertas no computador.

![Serviços de jogos testados e portas que cada um usa](docs/img/jogos.png)

### Os filtros do Wireshark, traduzidos

| Filtro | O que indica |
|---|---|
| `tcp.analysis.retransmission` | Dados que se perderam e foram reenviados. O NetGrid compara com o sinal, o roteador e a carga para sugerir se é Wi-Fi, congestionamento ou hardware. |
| `tcp.analysis.window_full` | Um dos lados não está dando conta de receber. |
| `tcp.analysis.duplicate_ack` | Pacotes perdidos ou fora de ordem. |
| `dns.time > 0.5` | A tradução de nomes de sites demorou mais de meio segundo. |
| `dns.flags.rcode > 0` | O DNS respondeu com erro. |
| `tcp.flags.syn == 1 && tcp.analysis.retransmission` | Um programa insistiu para se conectar e demorou a ter resposta, ou não teve. |
| `tcp.flags.reset == 1` | Conexão recusada ou encerrada à força. |

A mesma captura também mostra:

- **Servidor lento:** quando a demora está em um site ou serviço, e não na sua internet.
- **Programa sem conexão:** qual programa não consegue se conectar, e a qual destino.
- **IPv6 quebrado:** quando ele está ligado, mas ninguém responde.
- **Problemas na rede local:** dois aparelhos com o mesmo IP ou dois equipamentos distribuindo endereços.

A causa das retransmissões é uma dedução a partir das medições, por isso o relatório informa a confiança.

## Desempenho e estabilidade

| Ferramenta | O que responde |
|---|---|
| **O que está pesando agora** | Quem deixa o computador lento neste momento: programa, driver, memória, disco ou calor. |
| **Programas que atrasam o início** | Quanto cada programa pesa ao entrar no Windows, com opção de desligar e religar. |
| **Peças abaixo do potencial** | Se memória, tela, SSD ou processador estão configurados para render menos do que podem. |
| **Travadinhas e estalos de áudio** | Qual driver segura o processador e corta o som. |
| **Velocidade real do disco** | Se o disco entrega o esperado para o tipo dele. |
| **Telas azuis e desligamentos** | O que causou as falhas dos últimos 90 dias e o que fazer. |
| **Saúde dos discos** | Desgaste, temperatura e erros de cada SSD ou HD. |
| **Bateria e suspensão** | Quanto a bateria perdeu e o que liga o computador sozinho. |
| **Histórico de problemas** | O que mudou no computador logo antes de cada falha começar. |

O histórico mostra coincidências de data. É uma boa pista de onde olhar, não uma prova.

## Segurança

| Ferramenta | O que faz |
|---|---|
| **Nota de segurança** | Confere as principais proteções do Windows e liga as que faltam, com opção de desfazer. |
| **Certificados do Secure Boot** | Mostra se o computador já recebeu os certificados que substituem os de 2011, vencidos em 2026. |
| **Quem usa a internet** | Lista os programas conectados, com quem falam e quem os assina. Permite bloquear a saída no firewall. |
| **Drivers vulneráveis** | Compara os drivers com a lista de bloqueio da Microsoft que vem no Windows. |
| **Tudo o que inicia sozinho** | Reúne programas, serviços, tarefas, drivers e extensões, e permite desligar com volta. |

O mesmo menu traz a busca de vírus e ameaças, explicada a seguir.

### Como a busca de ameaças funciona

A **Inspeção de ameaças** procura rastros nos lugares onde trojans, rootkits e sequestradores de dados se instalam: processos ocultos, inicialização alterada, programas disfarçados, drivers sem assinatura e avisos de resgate. Ela aponta **indícios, não prova**, e nunca apaga arquivos. Quem reconhece e remove malware é o **Microsoft Defender**, acionado pelo próprio NetGrid. Nenhuma ferramenta garante que um computador está limpo.

### Além do Microsoft Defender

| Ferramenta | O que acrescenta |
|---|---|
| **Adware e navegadores** | Acha buscador e página inicial impostos, extensões forçadas, atalhos alterados e programas indesejados. |
| **Reputação na nuvem** | Consulta programas sem assinatura no [registro de malware da Team Cymru](https://www.team-cymru.com/mhr), que reúne mais de 30 antivírus. |
| **Segunda opinião** | Baixa o AdwCleaner (Malwarebytes), o Kaspersky Virus Removal Tool ou o ESET Online Scanner do site oficial, confere a assinatura digital e abre. |
| **Blindar o Defender** | Liga proteções que vêm desligadas no Windows e guarda a configuração anterior para desfazer. |

As ferramentas da segunda opinião têm licença própria, e o exame é feito na janela delas. O AdwCleaner é gratuito para uso pessoal e para assistências técnicas com até 10 pessoas; outras empresas precisam de uma licença paga.

## Manutenção do computador

- **Limpeza:** memória, com um gráfico ao vivo de quem a ocupa, arquivos temporários e limpeza profunda do Windows. No fim, um resumo mostra o que foi recuperado.
- **Discos:** o que ocupa o espaço, com limpeza por categorias, mapa de fragmentação, otimização conforme o tipo, TRIM e verificação de erros.
- **Atualizações:** programas, pelo winget, e drivers, pelo Windows Update.
- **Windows:** ponto de restauração, reparo dos arquivos do sistema e do registro, com backup automático e restauração.

Nada é executado sem um clique seu. Na limpeza de temporários, pastas que contêm documentos, projetos ou mídia ficam separadas e **desmarcadas**.

### Limpar o disco por categorias

Em **O que ocupa o disco**, o botão **Limpar** aparece depois da análise. Só são listadas as categorias que têm algo a limpar, e cada uma abre para escolher item por item.

| Categoria | Vem marcada | Observação |
|---|---|---|
| Instalações anteriores do Windows | Sim | Quem remove é a Limpeza de Disco do Windows. Se houver arquivos pessoais na instalação antiga, ela vem desmarcada. |
| Caches e temporários | Sim | Senhas, histórico e favoritos ficam. |
| Memória virtual e hibernação | Depende | Desliga a hibernação e a Inicialização Rápida (desmarcada em computador com bateria), e encolhe a memória virtual ao reiniciar (marcada só se o pico de uso couber na RAM mais 4 GB, com 20% de folga). As duas mudanças podem ser desfeitas ali mesmo. |
| Lixeira | Sim | |
| Área de Trabalho, Documentos e Downloads | **Não** | Atalhos da Área de Trabalho ficam. |
| Screenshots e vídeos | Sim | Capturas de tela e vídeos da pasta Vídeos. Pastas com um projeto de edição ou de código vêm desmarcadas. |
| Ferramentas de desenvolvimento | Sim | Caches do Claude Code, Codex, OpenCode, Antigravity, Visual Studio, VS Code, npm, pip e outros, e cópias de repositórios criadas por essas ferramentas. |
| Conversas antigas do Claude Code | **Não** | Só as paradas há mais de 7 dias em que tudo o que foi alterado já está em commits. |

- Os arquivos são apagados **sem passar pela Lixeira**. Se houver arquivos pessoais entre os marcados, é preciso digitar `APAGAR`.
- Uma cópia de repositório só entra se estiver parada há mais de 7 dias, sem alterações, sem commits que só existam nela e sem arquivos ignorados que não possam ser refeitos, como um `.env`. Tudo é conferido de novo na hora de apagar. Projetos seus que atendem a isso e já foram enviados ao servidor aparecem **desmarcados**.
- Uma conversa do Claude Code só entra se cada arquivo que ela alterou estiver em um repositório sem alterações pendentes, com um commit posterior à última edição. Apagada, ela não pode ser retomada. As que aparecem no aplicativo do Claude só saem com ele fechado.
- Memórias, configurações, arquivos não salvos e as conversas das outras ferramentas (Codex, OpenCode, Antigravity) nunca entram.

### Como o reparo do registro protege o computador

Só entram na lista entradas que apontam para programas que não existem mais e associações quebradas. Na dúvida, a entrada fica como está. Antes de mudar qualquer coisa, o NetGrid grava e confere um backup, que pode ser restaurado com um clique. O reparo elimina erros, mas não deixa o computador mais rápido.

## Ferramentas

- **Rede:** ver os aparelhos ligados à sua rede, definir DNS, gravar as falhas de uma internet que cai e volta, limpar o cache de DNS, renovar o endereço IP e restaurar os ajustes de rede.
- **Análise de tráfego:** raio X de um programa, qualidade de chamada, tráfego sem proteção e análise de capturas de outro PC.
- **Pendrives e arquivos:** vacina contra início automático, limpeza de pendrive infectado, recuperação de arquivos e apagamento sem volta.

### Aparelhos na rede

Mostra tudo o que está ligado ao mesmo roteador, com nome e fabricante quando o aparelho os informa. Marque os que você reconhece, e nas próximas buscas só os outros aparecem como novos. Celulares podem sortear outro endereço e voltar como novos. Use só em redes suas ou com autorização do dono.

### Gravador de falhas

Para a internet que cai e volta. Ele mede a conexão a cada segundo, por até 24 horas, e no fim mostra a hora e a duração de cada queda e em que trecho ela começou: **computador, roteador ou provedor**. O resultado pode ser salvo e enviado ao provedor.

Como administrador, ele grava também os pacotes que abrem conexões e os de DNS, DHCP, ARP e ICMP, nunca o conteúdo. Só os 2 minutos em volta de cada falha são guardados, e tudo é apagado ao fechar o NetGrid, menos o que você salvar.

### Análise de tráfego

As três primeiras gravam enquanto você usa o computador e pedem administrador.

| Ferramenta | O que mostra | Limite |
|---|---|---|
| **Raio X de um programa** | Com quais servidores um jogo ou aplicativo fala, de que empresa são, e se a demora está no caminho, no servidor ou na sua internet. | O país é o do **registro** do endereço, não o do servidor. Quando a resposta é rápida, o NetGrid informa a distância máxima possível. |
| **Qualidade de chamada** | Perda, variação e tempo de resposta em Teams, Zoom, Discord e parecidos, e em que trecho está a falha. | É uma estimativa do que chega até você. A voz que sai só pode ser avaliada no outro lado. |
| **Tráfego sem proteção** | Quem usa HTTP, FTP, Telnet, câmera ou e-mail sem criptografia, e se uma senha passou aberta. | Observa as portas usuais desses serviços. |
| **Abrir captura de outro PC** | O mesmo relatório do diagnóstico, em tela, HTML e PDF, a partir de um `.pcap`, `.pcapng` ou `.cap`. | Só há conclusões sobre a rede: nada sobre o computador ou o sinal do Wi-Fi. |

Privacidade: as gravações ficam no computador e são apagadas. Senhas são detectadas, mas nunca mostradas nem guardadas. Para identificar as empresas, o Raio X consulta por DNS a base pública da Team Cymru, enviando só os endereços dos servidores.

### Definir DNS

O DNS transforma nomes de sites em endereços. A ferramenta compara, na sua conexão, o DNS atual, o automático da rede, o **padrão do programa** e os públicos Google, Cloudflare, Quad9, OpenDNS, AdGuard e Control D. No fim, recomenda o mais rápido e deixa você escolher: usar o recomendado, manter o atual ou usar o padrão.

- O padrão vem como `8.8.8.8` e pode ser trocado, por exemplo, pelo DNS do seu provedor. Ele fica salvo ao lado do programa e acompanha o pendrive.
- Se a diferença for imperceptível, a recomendação é manter o atual.
- Depois da troca, o NetGrid confere se os sites abrem. Se não abrirem, o DNS anterior volta sozinho. Também há um botão para desfazer.
- A troca vale para este computador. Se o DNS atual usa criptografia (DoH) ou filtro de conteúdo, um aviso aparece antes.

### Recuperar e apagar arquivos

A recuperação funciona em NTFS, FAT32 e exFAT, só lê o disco de origem e exige outro disco para salvar. A **busca profunda** procura pelo conteúdo em discos formatados ou corrompidos, mas perde os nomes. Em SSD, o TRIM costuma eliminar os dados logo depois de apagados.

| Para apagar sem volta | O que faz |
|---|---|
| **Arquivos** | Sobrescreve os arquivos escolhidos, embaralha o nome e apaga. |
| **Pendrive** | Sobrescreve a unidade inteira, confere e formata. Discos internos nunca aparecem na lista. |
| **Espaço livre** | Sobrescreve só o que já foi apagado. Fica bloqueado em SSD, porque gastaria a vida útil sem benefício. |

> [!CAUTION]
> Em SSD e pendrive, a memória guarda uma reserva que nenhum programa alcança. O apagamento reduz muito a chance de recuperação, mas não a elimina.

## Atualizações

Uma vez por semana, ao ser aberto, o NetGrid consulta esta página do GitHub. Se houver versão nova, um aviso aparece no menu **Sobre**, e ela só é instalada se você clicar. Ali também fica a **busca manual**. O arquivo baixado é conferido por SHA-256 antes de substituir o programa.

## Privacidade

- O NetGrid não tem telemetria e não envia relatórios a ninguém.
- Os testes acessam servidores públicos: Cloudflare, CacheFly, Vultr, servidores STUN, DNS públicos e os próprios serviços de jogos.
- A **Reputação na nuvem**, só quando você a usa, envia à Team Cymru a impressão digital (SHA-1) de programas sem assinatura, por consultas DNS sem criptografia. Os arquivos não saem do computador.
- **Quem usa a internet** pergunta ao seu DNS o nome dos endereços com que os programas falam. **Aparelhos na rede** só conversa com a rede local.
- A captura guarda só o começo de cada pacote, fica em uma pasta temporária e é apagada ao fechar o programa, a menos que você a salve.
- O relatório contém dados da rede e do computador. Leia antes de publicar.

## Requisitos

Windows 11, ou Windows 10 versão 2004 ou mais nova, de 64 bits.

O programa foi testado no Windows 11 com Wi-Fi. No Windows 10 e em conexões por cabo ou móvel, ele ainda não foi testado. Se usar em um desses casos, [conte como foi](https://github.com/fcordeiro/netgrid/issues).

## Dúvidas comuns

<details>
<summary><b>Posso acrescentar um jogo?</b></summary>

Sim. Edite o `jogos.json`, ao lado do programa, no Bloco de Notas. As atualizações não sobrescrevem um arquivo que você editou.
</details>

<details>
<summary><b>O teste diz se uma porta está aberta para a internet?</b></summary>

Não com certeza. Ele mostra o que está aberto no computador e como o roteador se comporta. A confirmação só vem de um teste feito de fora da sua rede.
</details>

<details>
<summary><b>Preciso instalar o Wireshark ou o Npcap?</b></summary>

Não. A captura usa o `pktmon`, que já vem no Windows, e o Wireshark está no pacote.
</details>

## Para desenvolvedores

O NetGrid é feito em C# com WPF sobre o .NET Framework 4.8, que já faz parte do Windows. Para compilar, instale o Visual Studio Build Tools com o compilador C# e o runtime do C++.

```powershell
# Compila em dist\NetGrid; a pasta indicada é o Wireshark extraído do MSI oficial
.\build.ps1 -Wireshark C:\caminho\Wireshark

# Testes: conclusões e limpeza; depois, análise de capturas com contagem conhecida
.\tests\logic.ps1
.\tests\limpeza.ps1  # limpeza por categorias e repositórios Git, em pasta descartável
.\tests\system.ps1   # registro (numa chave de teste) e regras da inspeção
.\tests\ferramentas.ps1   # desempenho, estabilidade, proteção e aparelhos na rede; -Medir testa o desfazer (administrador)
.\tests\dns.ps1      # escolha do DNS; com -Trocar, troca o deste computador e devolve (administrador)
.\tests\disk.ps1     # recuperação, vacina e apagamento em discos virtuais; pede administrador
python tests\run.py
.\tests\trafego.ps1   # análise de tráfego; -Gravar grava 20 segundos de verdade em cada ferramenta (administrador)
.\tests\gravador.ps1  # gravador de falhas; -Gravar faz uma gravação real de 25 segundos (administrador)

# Gera os dois arquivos de uma versão
.\build.ps1 -Zip
```

| Pasta | Conteúdo |
|---|---|
| `src` | Código, interface e lista de jogos |
| `tests` | Testes e gerador de capturas |
| `tools` | Programa que compõe a trilha original da tela Sobre |
| `docs` | Imagens e relatório fictício |

Para publicar uma versão, mude `Version` em `src/App.cs`, gere os arquivos e anexe os dois a uma versão do GitHub com a etiqueta `vX.Y.Z`.

## Licença

© 2026 **Fernando J. Cordeiro** · [fernandojcordeiro.com.br/software/netgrid](https://fernandojcordeiro.com.br/software/netgrid)

O NetGrid usa a [PolyForm Noncommercial 1.0.0](LICENSE.md). Você pode baixar, usar, modificar e compartilhar para **fins não comerciais**, mantendo os créditos. Uso comercial, incluindo produtos e serviços pagos, exige autorização do autor.

O pacote traz o [Wireshark](https://www.wireshark.org) 5.0.1 sem modificações no código, um programa separado sob a GPL v2 ou posterior. O texto da licença está em `wireshark\COPYING.txt` e o código-fonte em [wireshark-5.0.1.tar.xz](https://www.wireshark.org/download/src/all-versions/wireshark-5.0.1.tar.xz). Wireshark é marca registrada da Wireshark Foundation, que não tem vínculo com este projeto.

O NetGrid é um projeto independente, sem vínculo com as empresas de jogos citadas.
