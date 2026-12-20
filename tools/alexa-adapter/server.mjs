import http from "node:http";

// Adapter leve para Alexa Skill (Node.js >= 20, zero dependências).
// Roda 24/7 no servidor Debian (notebook-srv) atrás do Cloudflare Tunnel:
// - Comandos da casa (TV Roku ECP :8060): executados direto na LAN, mesmo com o PC desligado.
// - Comandos do PC: delegados para ControlCenter.Api na LAN com JWT, timeout de 2.5s e Idempotency-Key.

const PORT = Number(process.env.PORT || 5090);
const ROKU_IP = process.env.ROKU_IP || "192.168.15.3";
const PC_API_URL = (process.env.PC_API_URL || "http://RENANBOOK.local:5080").replace(/\/+$/, "");
const PC_API_USER = process.env.PC_API_USER || "admin";
const PC_API_PASS = process.env.PC_API_PASS || "";
const ALEXA_SKILL_ID = process.env.ALEXA_SKILL_ID || "";

let tokenCache = { token: null, expMs: 0 };

function fala(texto, encerrar = true) {
  return {
    version: "1.0",
    response: {
      outputSpeech: { type: "PlainText", text: texto },
      shouldEndSession: encerrar,
    },
  };
}

async function rokuPost(path) {
  const res = await fetch(`http://${ROKU_IP}:8060${path}`, {
    method: "POST",
    signal: AbortSignal.timeout(2500),
  });
  if (!res.ok) throw new Error(`Roku ECP HTTP ${res.status}`);
}

async function obterJwt() {
  if (tokenCache.token && Date.now() < tokenCache.expMs) return tokenCache.token;
  if (!PC_API_PASS) throw new Error("PC_API_PASS não configurado");
  const res = await fetch(`${PC_API_URL}/api/v1/auth/login`, {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify({ usuario: PC_API_USER, senha: PC_API_PASS }),
    signal: AbortSignal.timeout(2500),
  });
  if (!res.ok) throw new Error(`Login na API do PC falhou (${res.status})`);
  const data = await res.json();
  tokenCache = { token: data.token, expMs: Date.now() + 10 * 60 * 60 * 1000 }; // renova antes das 12h
  return data.token;
}

async function chamarPc(metodo, caminho, body, requestId) {
  const token = await obterJwt();
  const headers = {
    Authorization: `Bearer ${token}`,
    "Content-Type": "application/json",
  };
  if (requestId) headers["Idempotency-Key"] = requestId;

  const res = await fetch(`${PC_API_URL}${caminho}`, {
    method: metodo,
    headers,
    body: body === undefined ? undefined : JSON.stringify(body),
    signal: AbortSignal.timeout(2500),
  });
  if (res.status === 401) {
    tokenCache = { token: null, expMs: 0 };
    throw new Error("Token expirado, tente novamente.");
  }
  if (!res.ok) throw new Error(`API do PC respondeu ${res.status}`);
  return res.status === 204 ? null : res.json();
}

function slot(intent, nome) {
  return intent?.slots?.[nome]?.value?.trim().toLowerCase() || "";
}

async function tratarIntent(intent, requestId) {
  const nome = intent?.name || "";

  // ---------------- Casa (direto na LAN, 24/7 sem depender do PC) ----------------
  if (nome === "TvLigarIntent") {
    await rokuPost("/keypress/PowerOn");
    return fala("Ligando a TV.");
  }
  if (nome === "TvDesligarIntent") {
    await rokuPost("/keypress/PowerOff");
    return fala("Desligando a TV.");
  }
  if (nome === "TvHdmiIntent") {
    const entrada = slot(intent, "entrada");
    const isPc = entrada.includes("pc") || entrada.includes("2") || entrada.includes("computador");
    await rokuPost(isPc ? "/launch/tvinput.hdmi2" : "/launch/tvinput.hdmi1");
    return fala(isPc ? "TV mudada para o PC." : "TV mudada para o Fire Stick.");
  }
  if (nome === "TvVolumeIntent") {
    const acao = slot(intent, "acao");
    if (acao.includes("mudo") || acao.includes("mute")) {
      await rokuPost("/keypress/VolumeMute");
      return fala("Alternando mudo da TV.");
    }
    const down = acao.includes("baix") || acao.includes("diminu") || acao.includes("menos");
    await rokuPost(down ? "/keypress/VolumeDown" : "/keypress/VolumeUp");
    return fala(down ? "Baixando volume da TV." : "Aumentando volume da TV.");
  }

  // ---------------- PC (LAN privada via ControlCenter.Api) ----------------
  try {
    if (nome === "ModoTvIntent") {
      await chamarPc("PUT", "/api/v1/dispositivos/tv", { ligada: true, soTv: true }, requestId);
      return fala("Modo só TV ativado no PC.");
    }
    if (nome === "ModoConsoleIntent") {
      const modo = slot(intent, "launcher") || "alternar";
      const launcher = modo.includes("xbox") ? "xbox"
        : modo.includes("steam") ? "steam"
        : modo.includes("sair") || modo.includes("fech") ? "sair"
        : "alternar";
      await chamarPc("POST", "/api/v1/dispositivos/console", { launcher, soTv: true }, requestId);
      return fala(
        launcher === "xbox" ? "Abrindo Xbox na TV."
          : launcher === "steam" ? "Abrindo Steam Big Picture na TV."
          : launcher === "sair" ? "Saindo do modo console."
          : "Alternando entre Xbox e Steam na TV."
      );
    }
    if (nome === "AplicarCenaIntent") {
      const cena = slot(intent, "cena") || "Noite";
      const cap = cena.charAt(0).toUpperCase() + cena.slice(1);
      await chamarPc("POST", `/api/v1/cenas/${encodeURIComponent(cap)}/aplicar`, undefined, requestId);
      return fala(`Cena ${cap} aplicada.`);
    }
    if (nome === "TrocarAudioIntent") {
      const saida = slot(intent, "saida");
      const payload = saida ? { saida } : { proxima: true };
      const r = await chamarPc("PUT", "/api/v1/dispositivos/audio", payload, requestId);
      return fala(r?.saidaAtual ? `Áudio em ${r.saidaAtual}.` : "Áudio alternado.");
    }
    if (nome === "LampadaIntent") {
      const acao = slot(intent, "acao");
      const ligar = !(acao.includes("deslig") || acao.includes("apag"));
      await chamarPc("PUT", "/api/v1/dispositivos/lampada/energia", { ligada: ligar }, requestId);
      return fala(ligar ? "Lâmpada ligada." : "Lâmpada desligada.");
    }
  } catch (err) {
    console.error(`[PC] ${nome}: ${err.message}`);
    return fala("O notebook parece desligado ou fora da rede agora.");
  }

  return fala("Não reconheci esse comando ainda.");
}

function lerJson(req) {
  return new Promise((resolve, reject) => {
    let body = "";
    req.on("data", (c) => {
      body += c;
      if (body.length > 256 * 1024) reject(new Error("payload muito grande"));
    });
    req.on("end", () => {
      try { resolve(body ? JSON.parse(body) : {}); }
      catch (e) { reject(e); }
    });
    req.on("error", reject);
  });
}

const server = http.createServer(async (req, res) => {
  if (req.method === "GET" && req.url === "/health") {
    res.writeHead(200, { "Content-Type": "application/json" });
    res.end(JSON.stringify({ ok: true, roku: ROKU_IP, pcApi: PC_API_URL }));
    return;
  }

  if (req.method !== "POST") {
    res.writeHead(404);
    res.end();
    return;
  }

  try {
    const payload = await lerJson(req);
    const appId = payload?.session?.application?.applicationId || payload?.context?.System?.application?.applicationId;
    if (ALEXA_SKILL_ID && appId !== ALEXA_SKILL_ID) {
      res.writeHead(403, { "Content-Type": "application/json" });
      res.end(JSON.stringify({ erro: "Skill ID inválida" }));
      return;
    }

    const r = payload?.request;
    let resposta;
    if (r?.type === "LaunchRequest") {
      resposta = fala("Control Center pronto. Diga modo TV, abrir Xbox, cena filme ou trocar áudio.", false);
    } else if (r?.type === "IntentRequest") {
      resposta = await tratarIntent(r.intent, r.requestId);
    } else {
      resposta = fala("Até mais.");
    }

    res.writeHead(200, { "Content-Type": "application/json" });
    res.end(JSON.stringify(resposta));
  } catch (err) {
    console.error("[Adapter]", err);
    res.writeHead(200, { "Content-Type": "application/json" });
    res.end(JSON.stringify(fala("Tive um erro ao processar o comando.")));
  }
});

server.listen(PORT, "127.0.0.1", () => {
  console.log(`alexa-adapter escutando em http://127.0.0.1:${PORT} (ROKU=${ROKU_IP}, PC=${PC_API_URL})`);
});
