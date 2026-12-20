# Guia Final — API Windows + Alexa Skill no Debian + Checklist

Tudo o que você precisa para colocar em produção o que ficou pronto no código (seguindo o [ADR-001](adr/001-arquitetura-alexa-debian.md)).

---

## 1. Ativar a `ControlCenter.Api` como Serviço no Windows

No PC (`RENANBOOK`):
- **Jeito rápido**: abra o painel do Control Center → **Configurações → API remota → Instalar** (aceite o UAC).
- **Ou via PowerShell (Administrador)** dentro de `C:\Users\renan\Projects\control-center`:
  ```powershell
  .\tools\instalar-servico.ps1
  ```
- **Anote a senha gerada** (só o hash fica em `%ProgramData%\ControlCenter\api.settings.json`).
- **Teste a partir do Debian**:
  ```powershell
  debian "curl -s http://RENANBOOK.local:5080/health/pronto"
  ```
  Deve responder **`Healthy`** (ou `Degraded` se o `WinControl.exe` estiver fechado).

---

## 2. Subir o Alexa Skill Adapter no Debian (`notebook-srv`)

Copie `tools/alexa-adapter/server.mjs` para `/opt/alexa-adapter/server.mjs` no Debian (Node.js ≥ 20, zero dependências):

```bash
sudo mkdir -p /opt/alexa-adapter
sudo cp server.mjs /opt/alexa-adapter/server.mjs
```

Crie `/etc/systemd/system/alexa-adapter.service`:
```ini
[Unit]
Description=Alexa Skill Adapter (Control Center)
After=network-online.target

[Service]
Type=simple
User=renan
Environment=PORT=5090
Environment=ROKU_IP=192.168.15.3
Environment=PC_API_URL=http://RENANBOOK.local:5080
Environment=PC_API_USER=admin
Environment=PC_API_PASS=SUA_SENHA_DA_API
Environment=ALEXA_SKILL_ID=
ExecStart=/usr/bin/node /opt/alexa-adapter/server.mjs
Restart=always
RestartSec=3

[Install]
WantedBy=multi-user.target
```

Ative e teste localmente:
```bash
sudo systemctl daemon-reload
sudo systemctl enable --now alexa-adapter
curl -s http://127.0.0.1:5090/health
```

### Expor via Cloudflare Tunnel (no Debian)
No `/etc/cloudflared/config.yml` (ou painel Zero Trust da Cloudflare), adicione a rota:
```yaml
- hostname: alexa.renanabade.com
  service: http://127.0.0.1:5090
```
Reinicie `cloudflared` (`sudo systemctl restart cloudflared`). A `ControlCenter.Api` no Windows **continua isolada só na LAN**.

---

## 3. Cadastrar na Amazon Alexa Developer Console

1. Crie uma **Custom Skill** (pt-BR), Endpoint **HTTPS** → `https://alexa.renanabade.com` (certificado: *"My development endpoint is a sub-domain of a domain that has a wildcard certificate"*).
2. Copie a **Skill ID** e preencha `ALEXA_SKILL_ID` no serviço `systemd` do Debian (para recusar chamadas fora da sua Skill).
3. Cadastre os intents (com frases de exemplo):
   - **Casa (funciona 24/7 mesmo sem o PC)**:
     - `TvLigarIntent` — *"ligar a tv"*
     - `TvDesligarIntent` — *"desligar a tv"*
     - `TvHdmiIntent` (slot `entrada`) — *"mudar tv para {entrada}"* (`pc` / `hdmi 2` / `firestick`)
     - `TvVolumeIntent` (slot `acao`) — *"{acao} volume da tv"* (`subir` / `baixar` / `mudo`)
   - **PC (via `ControlCenter.Api`, timeout 2,5 s + `Idempotency-Key = requestId`)**:
     - `ModoTvIntent` — *"modo tv"* / *"modo só tv"*
     - `ModoConsoleIntent` (slot `launcher`) — *"abrir {launcher} na tv"* (`xbox` / `steam` / `alternar` / `sair`)
     - `AplicarCenaIntent` (slot `cena`) — *"cena {cena}"* (`Trabalho` / `Noite` / `Filme`)
     - `TrocarAudioIntent` (slot `saida`, opcional) — *"trocar áudio"* / *"som no {saida}"*
     - `LampadaIntent` (slot `acao`) — *"{acao} a lâmpada"* (`ligar` / `desligar`)

---

## 4. Webhooks (opcional) e SSE em tempo real

- **SSE (Server-Sent Events)**: conecte em `GET http://RENANBOOK.local:5080/api/v1/eventos` com `Authorization: Bearer <token>`. Recebe `event: estado` inicial e `event: comando` a cada alteração.
- **Webhooks assinados (`HMAC-SHA256`)**: adicione em `%ProgramData%\ControlCenter\api.settings.json` e reinicie o serviço:
  ```json
  "Webhooks": {
    "Destinos": [
      {
        "Url": "http://192.168.15.10:8090/webhook/pc",
        "Segredo": "troque-por-um-segredo-forte",
        "Eventos": []
      }
    ]
  }
  ```
  Cada `POST` envia os headers `X-ControlCenter-Event` e `X-ControlCenter-Signature: sha256=<hmac>`.

---

## 5. Checklist final local
- [ ] **SMB `/mnt/projetos` (`backup-srv`) no Debian**: faça um login no Windows usando a **senha da Conta Microsoft** (em vez do PIN) para cachear a credencial e confira `debian "ls -la /mnt/projetos"`. Se ainda der `Permission denied`, atualize `/etc/win-credentials` com `debian -t "sudo nano /etc/win-credentials"`.
- [ ] **Bluetooth**: pareie `Echo Dot`, `JBL TUNE770NC` e `Buds3 FE` no Windows para o `AudioSel` alternar entre todos.
- [ ] **Escala da TV**: deixe a escala da TV em **`100%`** no Windows (evita jogos borderless/Discord borrados) e na TV (HDMI 2 → `*`) deixe **Tamanho da imagem = `Direto`**, **Nitidez = `0`** e **Modo Jogo = Ligado**.
