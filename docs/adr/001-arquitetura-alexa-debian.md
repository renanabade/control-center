# ADR-001: Arquitetura de Automação por Voz (Alexa) e Separação Casa vs. PC

- **Status**: Substituído em parte pelo [ADR-002](002-api-no-servidor.md)
- **Data**: 2026-12-20

## Contexto

O `control-center` controla recursos acoplados ao notebook Windows (telas/DDC-CI, projeção, tema, Luz Noturna, DualSense, cenas do PC, saída de áudio do Windows e modo Só-TV) e também integra dispositivos da rede local da casa (TV Philco Roku via ECP porta 8060, lâmpadas Tuya/G-Light via rede local e handoff Bluetooth da Echo Dot).

O objetivo é acionar esses comandos por voz via **Alexa Skill**, mantendo:
1. **Disponibilidade 24/7** para comandos da casa (ex.: controlar a TV Roku ou lâmpadas mesmo com o notebook desligado ou fora de casa).
2. **Superfície mínima de exposição na internet** para a `ControlCenter.Api`.
3. **Baixa latência** dentro do limite estrito de resposta da Alexa (< 8 segundos).
4. **Simplicidade operacional**, evitando infraestrutura distribuída desnecessária.

## Decisão

Adotar uma arquitetura em **duas camadas** separadas por responsabilidade e disponibilidade:

```text
[Alexa / Echo Dot]
        │  HTTPS (Cloudflare Tunnel)
        ▼
[Camada 1 — Servidor Debian 24/7 (notebook-srv)]  (Alexa Skill Adapter)
        ├──► Comandos da casa (direto na LAN, funcionam sem o PC):
        │      • TV Roku (ECP :8060 / Wake-on-LAN)
        │      • Lâmpadas Tuya (rede local)
        │      • Handoff Bluetooth local do servidor (Echo Dot)
        │
        └──► Comandos do PC (LAN privada, timeout curto 2–3s):
               http://RENANBOOK.local:5080/api/v1/...
               (JWT + header Idempotency-Key = requestId da Alexa)
                       ▼
             [Camada 2 — Windows (RENANBOOK)]
               ControlCenter.Api (Windows Service, somente rede Privada/LAN)
                       │  Named Pipe (PontePipe <-> ApiBridge)
                       ▼
                 WinControl.exe (hardware e SO locais)
```

### Regras da fronteira
1. **O que não depende do Windows roda direto no Debian**: comandos da TV Roku (ligar/desligar, trocar HDMI/app, volume), lâmpadas Tuya e Bluetooth local do servidor continuam operando normalmente quando o notebook está suspenso, desligado ou fora de casa.
2. **`ControlCenter.Api` permanece restrita à rede local (Private)**: nunca é exposta diretamente à internet; apenas o adapter da Alexa no Debian fica atrás do Cloudflare Tunnel validando as requisições da Amazon Alexa.
3. **Falha graciosa quando o PC está offline**: o adapter no Debian chama `RENANBOOK.local:5080` com timeout curto (2–3 s) e responde educadamente por voz caso o notebook não esteja acessível (com opção futura de Wake-on-LAN).
4. **Idempotência sem Redis**: a `ControlCenter.Api` receberá `Idempotency-Key` (preenchido com o `requestId` da Alexa) persistido no próprio SQLite (`HistoricoDb`), evitando execução duplicada em retries.

## Alternativas descartadas

- **Expor `ControlCenter.Api` diretamente via Cloudflare Tunnel para a Alexa**: aumentaria a superfície de ataque do PC pessoal e quebraria qualquer comando de voz sempre que o notebook estivesse desligado ou fechado.
- **Introduzir Redis, Distributed Locks ou mensageria externa (RabbitMQ/Kafka) na `ControlCenter.Api`**: *overengineering* para um serviço single-node acoplado a hardware físico único (USB/HID, DDC/CI, Named Pipe). `SemaphoreSlim`, `Channel<T>` e SQLite são suficientes, mais rápidos e não exigem infraestrutura extra.

## Consequências

- **Positivas**: comandos da casa disponíveis 24/7; API do Windows isolada na LAN; arquitetura limpa e fácil de testar (`PonteSimulada` + `WebApplicationFactory`).
- **Trade-offs**: exige manter o adapter leve no Debian e garantir que o contrato HTTP da `ControlCenter.Api` cubra os comandos de PC desejados (incluindo TV/Modo Só-TV e seletor de áudio).

## Próximos passos planejados

1. **PR 2**: expor endpoints de **TV** e **Áudio** + **`Idempotency-Key`** (SQLite) + testes de integração com `PonteSimulada`, e ativar o serviço `ControlCenter.Api` no Windows.
2. **PR 3**: expor controles de **TV**, **Áudio**, atalho global do painel e ajustes de UX no `WinControl`.
3. **PR 4**: implementar o **Alexa Skill Adapter** no `notebook-srv` atrás do Cloudflare Tunnel.
