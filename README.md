# control-center

[![CI](https://github.com/renanabade/control-center/actions/workflows/ci.yml/badge.svg)](https://github.com/renanabade/control-center/actions/workflows/ci.yml)
[![Versão](https://img.shields.io/github/v/release/renanabade/control-center)](https://github.com/renanabade/control-center/releases/latest)
[![Licença: MIT](https://img.shields.io/badge/licen%C3%A7a-MIT-blue)](LICENSE)

Central de controle do Windows que mora na bandeja, ao lado do relógio. Feita em C# com WinUI 3.

> Também existe uma versão para Linux/Hyprland em Rust: [control-center-rust](https://github.com/renanabade/control-center-rust).

![Painel de lâmpadas do Control Center, com cinco lâmpadas e os controles de brilho e temperatura](docs/imagens/painel.png)

- **Lâmpadas Tuya** (G-Light) pela rede local, sem nuvem: ligar/desligar, brilho, temperatura, cor e timer, todas juntas
  ou uma por uma. Mostra só as da rede em que o PC está, sem precisar escolher. Se o Wi-Fi de uma dormir, ela acorda
  pelo **Bluetooth**.
- **Brilho dos monitores**: DDC/CI para monitores externos e WMI para a tela do notebook.
- **Tema claro/escuro** e **Luz Noturna**.
- **Cenas** (Trabalho, Noite, Filme...) que ajustam tudo de uma vez, e uma **agenda** por horário.
- **Projetar** (o mesmo do Win+P), **ligar e desligar cada tela** (a TV que fica no cabo, por exemplo) e **girar um
  monitor** por atalho.
- **TV Roku e Modo Console**: vigia automático do HDMI via ECP (porta 8060, com redescoberta SSDP e Wake-on-LAN),
  modo **Só TV** (desliga os outros monitores e promove a TV a principal) e troca rápida entre **Xbox (modo console)**
  e **Steam Big Picture** direto na TV.
- **Seletor de Áudio**: alterna saídas de som padrão do Windows pelo painel, bandeja, atalho global ou DualSense, com
  handoff Bluetooth via SSH para caixas compartilhadas (ex.: Echo Dot no servidor).
- **DualSense** por USB ou Bluetooth: cor e intensidade da luz (`luz_dualsense` opcional), emulação de **Xbox 360** ou
  **PS4** (ViGEmBus), troca automática do modo conforme o jogo, **modo desktop** (mouse/rolagem/teclado virtual) e
  atalhos globais (`Mute + R1/L1` Alt+Tab, `Mute + △` puxar janela para a TV, `Mute + □` Xbox ↔ Steam, toque duplo no
  `Mute` áudio e `Share + Options` TV/Só TV).
- **Periféricos**: luz do mouse Razer DeathAdder V2 e dos teclados Redragon Kumara V2 e Pro, sem os programas dos
  fabricantes. Os outros aparelhos ficam com a Iluminação Dinâmica do Windows.
- **Configurações** numa janela própria, sem editar arquivos: lâmpadas, cenas, agenda, predefinições, monitor do giro,
  atalhos de teclado, periféricos, pastas de jogos e API.
- **API REST** opcional (ASP.NET Core) para controlar cenas, lâmpada, telas, aparência, DualSense, TV, áudio e modo
  console por outros dispositivos da rede, com suporte a **`Idempotency-Key`** no SQLite: vem desligada e se liga nas
  configurações. Veja [docs/api.md](docs/api.md).

Leve parado: cerca de 0,2% de um núcleo e 95 MB, porque reage a eventos do Windows em vez de ficar consultando. A
medição é sem controle virtual ativo: veja [docs/desempenho.md](docs/desempenho.md).

## Instalar

Precisa de Windows 11 22H2 ou mais novo, em x64. Não precisa instalar o .NET.

Baixe a versão mais recente em [Releases](https://github.com/renanabade/control-center/releases), extraia e abra
`WinControl.exe`. O executável não é assinado, então o Windows pode mostrar um aviso na primeira vez. Já tem a
configuração de outro PC? Veja [como levá-la](docs/outro-pc.md).

## Começo rápido, a partir do código

1. **Instale o [.NET 10 SDK](https://dotnet.microsoft.com/download).** Pelo winget:
   ```powershell
   winget install Microsoft.DotNet.SDK.10
   ```
2. **Compile:**
   ```powershell
   cd src\WinControl
   dotnet build -c Release
   ```
3. **Rode** `src\WinControl\bin\Release\net10.0-windows10.0.26100.0\win-x64\WinControl.exe` com dois cliques ou num
   terminal normal. Veja o [aviso sobre isolamento](docs/problemas.md#nada-do-que-eu-mudo-tem-efeito) antes de abrir
   o app de dentro de outro programa.
4. **Configure as lâmpadas** em bandeja → **Configurações** → **Lâmpada**, que tem o passo a passo. Para buscar todas
   as da conta, basta rodar `tools/pegar_chave.py` e escanear um QR code no Smart Life. Detalhes no
   [guia das lâmpadas](docs/lampada.md).

Sem a lâmpada configurada, o resto (telas, tema, cenas, projetar) funciona normalmente. O painel avisa
"Não configurada" e diz o que falta.

## Usando

| Onde | O quê |
|---|---|
| Clique no ícone da bandeja | Abre o painel no **monitor onde está o cursor**. Clicar fora ou apertar Esc fecha. |
| Botão direito no ícone | Menu completo: cenas, predefinições, timer, projetar, **TV e Console**, **Áudio**, tema, agenda, configurações. |
| Botão direito numa cena (no painel) | Escolher o tema da cena, ligar ou não a Luz Noturna, ou **salvar o estado atual na cena**. |
| `Ctrl+Alt+R` | Gira o monitor escolhido em **Configurações → Aparelhos**. |
| `Win+Ctrl+Shift+D` | Alterna o tema claro/escuro. |
| Outros atalhos | Em **Configurações → Atalhos e comandos**, qualquer ação do app, ou um comando seu, em qualquer combinação. Os de cima também podem ser trocados. |
| Botão direito num bloco do painel | Mudar de lugar ou tirar. Os blocos são escolhidos em **Configurações → Painel**. |
| Atalhos do DualSense (de fábrica, todos trocáveis menos o Alt+Tab) | `Share+Options` (toque = TV, segurar = Só TV), `Mute` duplo (áudio), `Mute+R1/L1` (Alt+Tab), `Mute+△` (mover janela para a TV), `Mute+□` (Xbox ↔ Steam), `Mute+Setas` (emulação). |

### Como as cenas funcionam

- Uma cena aplica **tema**, **Luz Noturna**, **brilho das telas** e **lâmpada**. Cada parte é opcional. A parte da
  lâmpada vale para todas as da rede em que o PC está, e as regras abaixo valem para cada uma delas.
- A cena **nunca acende uma lâmpada apagada**. Com a lâmpada ligada, ela ajusta na hora. Com a lâmpada apagada, o
  ajuste fica combinado para o **próximo "ligar"** e vale só para ele.
- Ligar a lâmpada sem cena pendente **mantém o último estado**: brilho, temperatura e cor de quando ela apagou.
- A **agenda** nunca liga nem desliga a lâmpada. Vem desligada e vazia em instalação nova.
- Quando uma cena muda a Luz Noturna, o "tema segue a Luz Noturna" não desfaz o tema escolhido pela cena.

Detalhes e formato dos arquivos: [docs/configuracao.md](docs/configuracao.md).

## Limites atuais

- **Lâmpadas:** só Tuya, protocolos 3.3 e 3.5, com o mapa de comandos mais comum (DPs 20 a 26).
- **Chaves das lâmpadas:** buscá-las exige Python. Quem já tem a chave pode digitá-la nas configurações.
- **API:** instalar exige a pasta do projeto e o .NET 10 SDK.
- **Periféricos:** controle direto só para os modelos citados e outros de mesmo protocolo.
- **Interface:** só em português.

O que falta melhorar ou testar com o aparelho na mão está nas
[issues](https://github.com/renanabade/control-center/issues).

## Documentação

- [CHANGELOG.md](CHANGELOG.md): o que mudou em cada versão.
- [docs/configuracao.md](docs/configuracao.md): o que há em cada aba das configurações e a referência dos arquivos.
- [docs/lampada.md](docs/lampada.md): configurar a lâmpada (chave, IP, Bluetooth).
- [docs/outro-pc.md](docs/outro-pc.md): levar a configuração para outro PC.
- [docs/api.md](docs/api.md): a API REST: como rodar, rotas, erros e segurança.
- [docs/dualsense.md](docs/dualsense.md): controle DualSense, luz, emulação, modo automático, drivers e periféricos.
- [docs/problemas.md](docs/problemas.md): solução de problemas.
- [docs/arquitetura.md](docs/arquitetura.md): como o código está organizado e como testar.
- [docs/adr/001](docs/adr/001-arquitetura-alexa-debian.md) e [docs/adr/002](docs/adr/002-api-no-servidor.md): decisões de arquitetura (casa e PC separados, e a API no servidor).
- [docs/guia-final-alexa-debian.md](docs/guia-final-alexa-debian.md): passo a passo para subir a API no Debian, configurar a Alexa e o Cloudflare Tunnel, webhooks e checklist final.
- [docs/desempenho.md](docs/desempenho.md): o que deixa o app leve, medições e pendências.

## Onde ficam os dados

Tudo fica em `%APPDATA%\win-control`, **fora do repositório**, porque ali está a chave da lâmpada:

| Arquivo | Conteúdo |
|---|---|
| `lamp_config.json` | id, IP, chave, MAC Bluetooth e redes de cada lâmpada |
| `conforto.json` | cenas, agenda e opções |
| `dualsense.json`, `jogos.json`, `perifericos.json` | controle, modo por jogo e periféricos |
| `tv.json`, `audio.json` | TV Roku (IP, MAC, HDMI, tela) e saídas de áudio (com handoff Bluetooth SSH opcional) |
| `win-control.log` | log. A primeira linha de cada início diz **qual pasta de config está em uso**. |

O menu da bandeja tem **Abrir pasta de configuração** e **Abrir log**.

## Tecnologias

| Parte | Tecnologias |
|---|---|
| App da bandeja | C#, .NET 10, WinUI 3 (Windows App SDK), HidSharp, ViGEm Client, CoreAudio COM, Roku ECP |
| **API opcional** | ASP.NET Core (minimal APIs), JWT, FluentValidation, EF Core com SQLite (histórico + `Idempotency-Key`), SSE (`/api/v1/eventos`), Webhooks (`HMAC-SHA256`), OpenAPI e Swagger, health checks, serviço do Windows, named pipes |
| Testes e entrega | xUnit, WebApplicationFactory, Docker, GitHub Actions |
| Ferramenta das lâmpadas | Python, para buscar as chaves na conta do Smart Life |

## Licença

[MIT](LICENSE). Os protocolos dos periféricos foram estudados a partir do [OpenRGB](https://gitlab.com/CalcProgrammer1/OpenRGB),
que tem licença própria.
