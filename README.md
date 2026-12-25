<div align="center">

<img src="docs/img/sobre.gif" alt="Abertura animada do NetGrid: um disco de luz se fecha e o nome do autor é desenhado em traço de neon" width="820">

# NetGrid

**Descubra por que a internet está ruim, em cerca de um minuto e em português claro.**

Diagnóstico de rede portátil para Windows, com Wireshark incluído e nada para instalar.

[![Baixar](https://img.shields.io/github/v/release/fcordeiro/netgrid?label=baixar&color=8debff&labelColor=02070b&style=for-the-badge)](https://github.com/fcordeiro/netgrid/releases/latest)
[![Windows](https://img.shields.io/badge/Windows-10%20%7C%2011-ff9d2e?labelColor=02070b&style=for-the-badge)](#requisitos)
[![Licença](https://img.shields.io/badge/licen%C3%A7a-uso%20n%C3%A3o%20comercial-8debff?labelColor=02070b&style=for-the-badge)](LICENSE.md)

[Começar](#comece-em-3-passos) · [Como ler o relatório](#como-ler-o-relatório) · [O que ele testa](#o-que-ele-testa) · [Manutenção](#manutenção-do-computador) · [Dúvidas](#dúvidas-comuns)

</div>

---

## Para que serve

"A internet está lenta" pode ser Wi-Fi fraco, roteador sobrecarregado, provedor, DNS ou o próprio computador. O NetGrid mede cada trecho do caminho e aponta **onde** está o problema, **o que ele causa** e **o que fazer**.

![Tela de diagnóstico concluído, com o disco indicando os problemas encontrados](docs/img/diagnostico.png)

<sub>As telas deste documento usam dados fictícios.</sub>

## Comece em 3 passos

1. **Baixe** o [`NetGrid-portatil.zip`](https://github.com/fcordeiro/netgrid/releases/latest) e extraia a pasta inteira, no computador ou em um pendrive.
2. **Abra** o `NetGrid.exe` e clique em **Reabrir como administrador**. Sem isso, a análise de pacotes não roda; o restante do diagnóstico funciona.
3. **Clique** em **Iniciar diagnóstico** e espere cerca de um minuto.

O relatório abre na tela e uma cópia em HTML fica na pasta `Relatorios`, pronta para enviar.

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

O botão **Avançado** mostra as medições, o grau de confiança de cada conclusão e abre a captura no Wireshark já filtrada.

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

A causa das retransmissões é uma dedução a partir das medições, por isso o relatório informa a confiança.

## Manutenção do computador

- **Limpeza:** memória, arquivos temporários e limpeza profunda do Windows.
- **Discos:** otimização ou desfragmentação, conforme o tipo, TRIM e verificação de erros.
- **Atualizações:** programas, pelo winget, e drivers, pelo Windows Update.
- **Reparos:** DNS, endereço IP, ajustes de rede e arquivos do Windows.

Nada é executado sem um clique seu. Na limpeza de temporários, pastas que contêm documentos, projetos ou mídia ficam separadas e **desmarcadas**.

## Atualizações

Uma vez por semana, ao ser aberto, o NetGrid consulta esta página do GitHub. Se houver versão nova, um aviso aparece no menu **Sobre**, e ela só é instalada se você clicar. Ali também fica a **busca manual**. O arquivo baixado é conferido por SHA-256 antes de substituir o programa.

## Privacidade

- O NetGrid não tem telemetria e não envia relatórios a ninguém.
- Os testes acessam servidores públicos: Cloudflare, CacheFly, Vultr, servidores STUN, DNS públicos e os próprios serviços de jogos.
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
python tests\run.py

# Gera os dois arquivos de uma versão
.\build.ps1 -Zip
```

| Pasta | Conteúdo |
|---|---|
| `src` | Código, interface e lista de jogos |
| `tests` | Testes e gerador de capturas |
| `docs` | Imagens e relatório fictício |

Para publicar uma versão, mude `Version` em `src/App.cs`, gere os arquivos e anexe os dois a uma versão do GitHub com a etiqueta `vX.Y.Z`.

## Licença

© 2026 **Fernando J. Cordeiro** · [fernandojcordeiro.com.br/software/netgrid](https://fernandojcordeiro.com.br/software/netgrid)

O NetGrid usa a [PolyForm Noncommercial 1.0.0](LICENSE.md). Você pode baixar, usar, modificar e compartilhar para **fins não comerciais**, mantendo os créditos. Uso comercial, incluindo produtos e serviços pagos, exige autorização do autor.

O pacote traz o [Wireshark](https://www.wireshark.org) 5.0.1 sem modificações no código, um programa separado sob a GPL v2 ou posterior. O texto da licença está em `wireshark\COPYING.txt` e o código-fonte em [wireshark-5.0.1.tar.xz](https://www.wireshark.org/download/src/all-versions/wireshark-5.0.1.tar.xz). Wireshark é marca registrada da Wireshark Foundation, que não tem vínculo com este projeto.

O NetGrid é um projeto independente, sem vínculo com as empresas de jogos citadas.
