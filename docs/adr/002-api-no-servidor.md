# ADR-002: A API sai do PC e vai para o servidor

- **Status**: Aceito, em andamento
- **Data**: 2026-12-27
- **Substitui**: no [ADR-001](001-arquitetura-alexa-debian.md), o adapter separado e a API no Windows. A divisão entre
  comandos da casa e comandos do PC continua valendo.

## Contexto

O ADR-001 previa um adapter em Node no Debian e a `ControlCenter.Api` como serviço no Windows. Na prática:

- O adapter não conferia a assinatura da Amazon, mandava a lâmpada pelo PC e respondia a qualquer falha com "o notebook
  parece desligado".
- A API no Windows não faz nada com o app da bandeja fechado, e pede serviço, porta aberta e .NET SDK para instalar.
- Eram duas linguagens e dois lugares para as mesmas regras.

## Decisão

```text
Alexa ──► Cloudflare Tunnel (só /alexa) ──► ControlCenter.Api no Debian ──► TV e lâmpadas, direto na rede
                                                     ▲
                                                     └── WebSocket aberto pelo WinControl ──► telas, áudio, cenas
```

1. Uma API só, em C#, no Debian. A Alexa é uma rota dela (`POST /alexa`).
2. O protocolo Tuya fica em `ControlCenter.Aparelhos`, usado pelo app e pela API.
3. O WinControl abre a conexão com o servidor. O PC deixa de precisar de porta aberta e serviço instalado.

## Etapas

1. **Feita:** Alexa, TV e lâmpadas dentro da API.
2. **Feita:** WebSocket entre o PC e o servidor (`Ponte:Modo=WebSocket`). O PC se identifica com uma chave própria, que só
   vale para essa conexão, e reconecta sozinho. Com ele desligado, os comandos do PC falham na hora.
3. Remover o serviço do Windows e o named pipe.

## Consequências

- Lâmpada e TV funcionam por voz com o PC desligado.
- O servidor não acorda lâmpada pelo Bluetooth: isso continua só no app.
- Ligar a lâmpada pelo servidor não usa o ajuste que uma cena do PC deixou combinado: ela volta como estava.
