# Configuração

Quase tudo se ajusta em bandeja → **Configurações**, sem editar arquivo.

| Aba | O que tem |
|---|---|
| **Geral** | Iniciar com o Windows, tema seguindo a Luz Noturna, telas juntas, agenda ativa, [levar para outro PC](outro-pc.md), abrir a pasta e o log. |
| **Painel** | Quais blocos o painel mostra e em que ordem. |
| **Atalhos e comandos** | Qualquer ação em qualquer combinação do teclado ou do DualSense, e os seus comandos (abrir programa, pasta ou site). |
| **Lâmpadas** | Guia para buscar as lâmpadas da conta, adicionar, editar ou remover, a rede de cada uma, testar a conexão. Veja [lampada.md](lampada.md). |
| **Cenas e agenda** | Editor de cenas, horários da agenda, predefinições da lâmpada e o que a Luz Noturna faz com as lâmpadas. |
| **TV e som** | Achar a TV Roku na rede, dizer qual tela e entrada são dela, e escolher as saídas de som. |
| **Aparelhos** | Monitor do giro e sentido, tela que liga e desliga, modelos extras de periféricos, pastas de jogos e modo padrão. |
| **Servidor e API** | Conectar este PC ao servidor da casa (`servidor.json`). API neste PC: instalar, ligar, desligar, deixar sempre ligada, trocar a senha e remover. Veja [api.md](api.md). |

## Arquivos

Ficam em `%APPDATA%\win-control`. Pela bandeja: **Abrir pasta de configuração**.

## `lamp_config.json`

```json
{
  "lampadas": [
    {
      "id": "id do dispositivo",
      "nome": "Sala",
      "ip": "192.168.0.20",
      "local_key": "16 caracteres",
      "version": 3.3,
      "ble_mac": "AA:BB:CC:11:22:33",
      "redes": ["gw:0A1B2C3D4E5F"]
    }
  ]
}
```

| Chave | O que é |
|---|---|
| `nome` | Vem do Smart Life. Dá para trocar na tela de configurações. |
| `ip`, `version` | O app descobre e mantém sozinho. `version` é `3.3` ou `3.5`. |
| `redes` | Os lugares onde a lâmpada mora, pelo MAC do roteador. Sem a chave, ela fica na rede atual. Vazia, ela fica escondida até dar sinal de vida. |

Veja [lampada.md](lampada.md). O formato antigo, de uma lâmpada só, é convertido sozinho ao abrir o app.

## `conforto.json`

Cenas, agenda e opções. Tudo isto se ajusta em **Configurações**, nas abas **Cenas e agenda** e **Aparelhos**. Se preferir
editar à mão, use bandeja → **Editar cenas e agenda**: o app percebe quando o arquivo muda e recarrega sozinho.

```json
{
  "tema_automatico": true,
  "telas_juntas": false,
  "agenda_ativa": true,
  "agenda": [
    { "hora": "05:00", "telas": 85 },
    { "hora": "18:30", "telas": 0 },
    { "hora": "22:00", "cena": "Noite" }
  ],
  "cenas": [
    { "nome": "Trabalho", "lampada": { "ligada": true, "brilho": 50, "temperatura": 50 },
      "telas": 85, "tema": "escuro", "luz_noturna": false },
    { "nome": "Noite", "lampada": { "ligada": true, "brilho": 1, "temperatura": 0 },
      "telas": 0, "tema": "escuro", "luz_noturna": true },
    { "nome": "Filme", "lampada": { "ligada": false }, "telas": 40, "tema": "escuro" }
  ]
}
```

### Opções

| Chave | Efeito |
|---|---|
| `tema_automatico` | O tema acompanha a Luz Noturna: escuro quando ela liga, claro quando desliga. Se a mudança da Luz Noturna veio de uma cena, vale o tema da cena. |
| `telas_juntas` | Mexer no brilho de uma tela mexe em todas. |
| `agenda_ativa` | Liga ou desliga a agenda. Em instalação nova, vem desligada e vazia. |
| `monitor_girar`, `girar_sentido` | Qual monitor gira (ID do EDID) e para que lado (`90` ou `270`). Vazio com uma tela só: gira ela. |
| `atalhos` | Lista de `{"teclas": "Ctrl+Alt+R", "acao": "tela.girar"}`. As chaves antigas (`atalho_girar` e as outras quatro) são convertidas ao abrir o app. |
| `painel` | Os blocos do painel, na ordem, pelo id da ação. |
| `comandos` | Os seus comandos: `nome`, `alvo` (programa, pasta ou endereço) e `argumentos`. |
| `tela_alternar` | Qual tela a ação "Ligar ou desligar uma tela" usa (ID do EDID). |
| `predefinicoes` | Os botões da lâmpada: `nome`, `brilho`, `temperatura`. |
| `luz_noturna_lampada`, `luz_noturna_brilho`, `luz_noturna_temperatura` | Se as lâmpadas acesas se ajustam quando a Luz Noturna liga, e para quanto. |
| `api_ativa` | O app abre o pipe da [API](api.md). Sem esta chave, vale se o serviço está instalado. |
| `api_usuario` | Usuário da API, para a tela de configurações sugerir ao trocar a senha. |

### Partes de uma cena ou item da agenda

Todas são opcionais. O que não aparece não é alterado.

| Chave | Valores | Observação |
|---|---|---|
| `lampada` | `{"ligada": true, "brilho": 1-100, "temperatura": 0-100}` ou `{"ligada": false}` | Vale para todas as lâmpadas da rede em que o PC está. Temperatura: 0 é a mais quente (2700K), 100 a mais fria (6500K). Nunca acende uma lâmpada apagada: guarda o ajuste para o próximo "ligar" de cada uma. `ligada: false` apaga só quando você escolhe a cena, nunca pela agenda. |
| `telas` | `40` (todas) ou `{"Monitor externo": 40, "Notebook": 20}` | O nome é o que aparece no painel. |
| `tema` | `"escuro"` ou `"claro"` | |
| `luz_noturna` | `true` ou `false` | Liga ou desliga a Luz Noturna do Windows. |
| `cena` | nome de uma cena | Só na agenda: aplica a cena inteira. |

Todas as cenas aparecem no painel e no menu da bandeja. Os ícones conhecidos são Trabalho,
Noite e Filme; as outras cenas usam um ícone genérico.

## Outros arquivos

| Arquivo | Conteúdo | Referência |
|---|---|---|
| `dualsense.json` | Cor, intensidade e modo do controle | [dualsense.md](dualsense.md#configuração) |
| `jogos.json` | Pastas extras, modo padrão e o modo aprendido de cada jogo | [dualsense.md](dualsense.md#automático-por-jogo) |
| `perifericos.json` | Cor e brilho do mouse e do teclado, cor por tecla, modelos extras | [dualsense.md](dualsense.md#periféricos-mouse-e-teclado) |
