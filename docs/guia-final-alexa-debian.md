# Guia final: API no Debian, Alexa Skill e checklist

Como colocar no ar o que está pronto no código, seguindo o [ADR-002](adr/002-api-no-servidor.md).

| Comando | Precisa do PC? | Situação |
|---|---|---|
| TV: ligar, desligar, entrada, volume | não | pronto |
| Lâmpadas: acender, apagar | não | pronto |
| Modo TV, Xbox/Steam, cenas, áudio | sim | pronto. Com o PC desligado, a Alexa responde que ele não está conectado. |

## 1. Subir a API no Debian

No servidor, com Docker:

```bash
git clone https://github.com/renanabade/control-center.git
cd control-center
cp .env.example .env
```

Preencha o `.env`: usuário, hash da senha e chave do JWT, como explicado nele, e as linhas do final:

```bash
COMPOSE_FILE=docker-compose.yml:docker-compose.casa.yml
CC_PONTE_MODO=WebSocket
CC_CHAVE_PC=            # openssl rand -hex 32
CC_CASA_LAMPADAS=true
CC_ROKU_IP=192.168.0.30
CC_ROKU_MAC=            # acorda a TV que some da rede ao desligar
CC_ALEXA_SKILL_ID=
```

Copie para o servidor o `lamp_config.json` do PC (bandeja → **Abrir pasta de configuração**). Ele tem as chaves das
lâmpadas: não o coloque no repositório. Deixe nele só as lâmpadas desta casa, cada uma com o `ip` preenchido. O
`docker-compose.casa.yml` usa a rede do host, então a API percebe sozinha quando esse IP muda.

```bash
docker compose up -d --build
docker compose cp lamp_config.json api:/data/lamp_config.json
docker compose exec -u root api chown app:app /data/lamp_config.json
docker compose restart api
curl -s http://127.0.0.1:5080/health/pronto
```

Responde `Degraded` enquanto o PC não se conecta ao servidor. É o esperado.

### Ligar o PC ao servidor

O PC se conecta por HTTPS, então o servidor precisa de um nome com certificado. No nginx, só para a rede local:

```nginx
server {
    listen 443 ssl;
    server_name server.exemplo.com;
    ssl_certificate     /etc/letsencrypt/live/server.exemplo.com/fullchain.pem;
    ssl_certificate_key /etc/letsencrypt/live/server.exemplo.com/privkey.pem;
    allow 192.168.0.0/16;
    deny all;

    location / {
        proxy_pass http://127.0.0.1:5080;
        proxy_http_version 1.1;
        proxy_set_header Upgrade $http_upgrade;
        proxy_set_header Connection "upgrade";
        proxy_set_header Host $host;
        proxy_read_timeout 1h;
    }
}
```

No PC, em **Configurações → Servidor e API**, ligue **Conectar ao servidor** e preencha o endereço (`server.exemplo.com`) e a
chave (`CC_CHAVE_PC`). O estado muda para **Conectado**, e `/health/pronto` passa a responder `Healthy`.

## 2. Expor só a rota da Alexa

No `/etc/cloudflared/config.yml`, libere **apenas** `/alexa`. O login e o resto da API ficam só na rede de casa:

```yaml
- hostname: alexa.renanabade.com
  path: ^/alexa$
  service: http://127.0.0.1:5080
- hostname: alexa.renanabade.com
  service: http_status:404
```

Se o adapter antigo em Node (`alexa-adapter`) estiver instalado, desligue-o: ele aceitava pedidos sem conferir a origem.

```bash
sudo systemctl disable --now alexa-adapter
sudo systemctl restart cloudflared
```

## 3. Criar a skill

1. No [console da Alexa](https://developer.amazon.com/alexa/console/ask), crie uma **Custom Skill** em português (Brasil).
2. Em **JSON Editor**, importe `tools/alexa/modelo-pt-BR.json`. Ajuste nele as cenas e as saídas de áudio para os seus nomes.
3. Em **Endpoint**, escolha HTTPS, `https://alexa.renanabade.com/alexa`, e o tipo de certificado que corresponde ao do seu
   domínio.
4. Copie o **Skill ID** para `CC_ALEXA_SKILL_ID` e rode `docker compose up -d`. Sem ele, a rota `/alexa` nem existe.
5. Compile o modelo e teste: *"Alexa, abrir minha central"* e depois *"acender a luz"*.

A API recusa com `400` o que não vier assinado pela Amazon, tiver mais de 150 segundos ou for de outra skill. O motivo
aparece em `docker compose logs api`, e os comandos aceitos ficam no histórico com o usuário `alexa`.

---

## 4. Webhooks (opcional) e SSE em tempo real

- **SSE (Server-Sent Events)**: conecte em `GET http://<endereço da API>:5080/api/v1/eventos` com `Authorization: Bearer <token>`. Recebe `event: estado` inicial e `event: comando` a cada alteração.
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
