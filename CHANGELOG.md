# Histórico de versões

Os pacotes estão em [Releases](https://github.com/renanabade/control-center/releases). O que está em aberto fica nas
[issues](https://github.com/renanabade/control-center/issues).

## Próxima versão

- **Painel refeito:** você escolhe os blocos e a ordem, cada um mostra o estado, todas as cenas aparecem e tudo rola. O que
  falta configurar leva direto à tela certa.
- **Atalhos livres:** qualquer ação (cena, saída de som, app da TV, volume, brilho, comando seu) em qualquer combinação do teclado
  ou do DualSense, que ganhou `Mute + ○` e `Mute + ✕`. Os atalhos antigos são convertidos sozinhos.
- **Meus comandos:** abra programa, pasta ou site por atalho, controle, painel ou bandeja.
- **TV e som sem editar arquivo:** o app acha a TV e preenche endereço, entradas e aplicativos; as saídas de som vêm do Windows.
- **Controle remoto da TV** no painel, com direcional, volume, reprodução, entradas e aplicativos.
- **Ligar e desligar uma tela:** cada tela no cabo tem a sua chave em **Projetar**, no painel e no menu da bandeja. É o
  "Desconectar esta tela" do Windows: a TV ou o monitor continua no cabo, mas não recebe janelas nem o cursor, mesmo
  quando é ligado de novo. Um atalho opcional liga e desliga a tela escolhida em **Configurações → Aparelhos**.
  Inclui fallback seguro ao religar telas (erro 87) e ao desligar o monitor principal no modo **Só TV**.
- **TV Roku e Modo Console:** vigia automático do HDMI via ECP (porta 8060, SSDP e Wake-on-LAN), modo **Só TV** com
  troca instantânea (áudio/ECP fora do lock) e alternância rápida entre **Xbox (modo console)** e **Steam Big Picture**
  na TV.
- **Seletor de Áudio:** troca de saídas padrão do Windows pelo painel, bandeja, atalho global ou
  DualSense, com handoff Bluetooth via SSH para caixas compartilhadas (ex.: Echo Dot) e `sleep` reduzido no `disconnect`.
- **DualSense:** modo desktop (mouse, rolagem e teclado virtual), opção `luz_dualsense`, cola rápida `?` na
  `DualSensePage` (com `ScrollViewer` e controles de luz desabilitados quando a opção está desligada) e novos atalhos
  mascarados para não vazar para o jogo: `Mute + R1/L1` (Alt+Tab), `Mute + △` (puxar janela/jogo para a TV),
  `Mute + □` (Xbox ↔ Steam na TV) e toque duplo no `Mute` (450 ms) para alternar saída de áudio.
- **UX do painel:** abre no monitor onde está o cursor (`DisplayArea.GetFromPoint`), atalho global para o painel,
  link `Configurar lâmpada →` quando nenhuma lâmpada está configurada, e `Editar cenas e agenda` abrindo a aba de
  Configurações em vez do Bloco de Notas.
- **API REST:** novos endpoints `/api/v1/dispositivos/tv`, `/api/v1/dispositivos/audio`, `/api/v1/dispositivos/console`,
  **SSE em tempo real** (`GET /api/v1/eventos`), **Webhooks assinados** (`HMAC-SHA256` com retry/backoff via `Channel<T>`),
  suporte a **`Idempotency-Key`** persistido em SQLite (migration EF Core `Idempotencia`), [guia final](docs/guia-final-alexa-debian.md) e
  [ADR-001](docs/adr/001-arquitetura-alexa-debian.md).
- **Alexa, TV e lâmpadas no servidor:** a API atende a Alexa Skill em `POST /alexa`, conferindo a assinatura da Amazon, o id da
  skill e o horário, e fala com as lâmpadas Tuya e a TV Roku sem depender do PC (`Casa` e `Ponte:Modo=Nenhuma`). Novo
  `POST /api/v1/casa/tv`. O modelo de voz está em `tools/alexa/modelo-pt-BR.json`. Veja o
  [ADR-002](docs/adr/002-api-no-servidor.md).
- **PC conectado ao servidor:** o app abre uma conexão segura com a API no servidor e reconecta sozinho, sem porta aberta no PC.
  Por ela, a Alexa também troca cenas e áudio e abre o Xbox ou a Steam. Liga em **Configurações → Servidor e API**.
- **Alexa:** acorda a TV que some da rede ao desligar e entende os sinônimos cadastrados na skill.
- **Correções:** navegadores e o NVIDIA App não são mais tratados como jogo pelo modo automático do DualSense; resolvido warning `CS8848` em `SettingsWindow.xaml.cs` e atualizado `Microsoft.Bcl.Cryptography` (`NU1903`).

## 1.1.0 (2026-11-04)

O que varia de um PC para outro passou a se ajustar nas configurações.

- **Girar monitor:** escolha qual monitor e o sentido em **Configurações → Aparelhos**. Com mais de uma tela, é preciso
  escolher uma vez.
- **Atalhos de teclado:** podem ser trocados ou desligados. O atalho oculto `Ctrl+Alt+O` saiu.
- **Cenas, agenda e predefinições:** editor na aba **Cenas e agenda**.
- **Agenda:** em instalação nova, vem desligada e vazia. Antes, ela punha as telas a 0% às 18:30.
- **Luz Noturna:** dá para escolher se ela ajusta as lâmpadas acesas, e para quanto.
- **Periféricos:** dá para adicionar outro modelo de mesmo protocolo pelo identificador.
- **Jogos:** outras pastas e o modo padrão ficam na tela.

## 1.0.1 (2026-11-04)

- **Log:** tentativas de conexão que passavam do limite não aparecem mais como erro.
- **Instalador da API:** não diz mais que o serviço não respondeu quando ele está no ar, e os acentos aparecem certos.
- **Pacote:** passa a incluir o arquivo `LICENSE` (MIT).

## 1.0.0 (2026-11-04)

Primeira versão fechada.

- **Várias lâmpadas Tuya**, protocolos 3.3 e 3.5: o painel mostra só as da rede em que o PC está, com seleção de quais
  controlar.
- **Configurações** numa janela com guia, e **arquivo com senha** para levar tudo a outro PC.
- **API REST opcional** em ASP.NET Core, desligada por padrão.
- **DualSense:** luz, emulação de Xbox 360 e PS4, modo automático por jogo.
- **Periféricos:** Razer DeathAdder V2 e Redragon Kumara V2 e Pro com controle direto. Os outros ficam com a Iluminação
  Dinâmica do Windows.
