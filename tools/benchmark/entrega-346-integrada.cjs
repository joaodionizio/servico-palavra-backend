// Validação real do navegador, proxy Next.js e PostgreSQL descartável.
const { chromium } = require("playwright");
const { readFileSync } = require("node:fs");
const { execFileSync } = require("node:child_process");
const path = require("node:path");
const config = JSON.parse(readFileSync("/private/tmp/sp346-lab/private.json", "utf8"));
const lab = path.join(__dirname, "entrega-346-lab.py");
function control(action) {
  return execFileSync("python3", [lab, action], { encoding: "utf8", timeout: 90000 }).trim();
}
function check(value, message) { if (!value) throw new Error(message); }
function emit(stage, details = {}) { console.log(JSON.stringify({ stage, ...details })); }
(async () => {
  const browser = await chromium.launch({ headless: true });
  const context = await browser.newContext({ baseURL: `https://127.0.0.1:${config.web}`, ignoreHTTPSErrors: true });
  const page = await context.newPage();
  let stopped = false;
  try {
    await page.goto("/login", { waitUntil: "networkidle", timeout: 120000 });
    check(await page.getByText("Esqueci minha senha").count() === 0, "Recuperação visível");
    await page.getByLabel("Endereço de e-mail").fill(config.email);
    await page.getByLabel("Senha", { exact: true }).fill(config.password);
    await page.getByRole("button", { name: "Entrar", exact: true }).click();
    await page.waitForURL(url => url.pathname === "/app" || url.pathname.startsWith("/app/"), { timeout: 30000 });
    await page.goto("/app/dashboard", { waitUntil: "networkidle", timeout: 120000 });
    const get = (p) => page.evaluate(async (url) => {
      const r = await fetch(url, { cache: "no-store" });
      let data = null;
      if (r.headers.get("content-type")?.includes("application/json")) data = await r.json();
      return { status: r.status, data };
    }, "/api/backend/" + p);
    const me = await get("auth/me");
    const dashboard = await get("dashboard/me");
    const active = await get("planos-biblicos/me/ativo");
    check(me.status === 200 && dashboard.status === 200 && active.status === 200, "Leituras autenticadas falharam");
    const plan = active.data.data.id;
    const days = await get(`planos-biblicos/${plan}/dias`);
    const delays = await get(`planos-biblicos/${plan}/calendario/atrasos`);
    const simulation = await get(`planos-biblicos/${plan}/calendario/simulacao`);
    check(days.status === 200 && delays.status === 200 && simulation.status === 200, "Calendário indisponível");
    check(days.data.data.length === 365, "Calendário sintético incompleto");
    const csrf = await get("auth/csrf");
    const token = csrf.data.data.token;
    const post = (p, body) => page.evaluate(async ({ p, body, token }) => {
      const r = await fetch("/api/backend/" + p, { method: "POST", headers: {
        "content-type": "application/json", "X-CSRF-TOKEN": token
      }, body: JSON.stringify(body) });
      return r.status;
    }, { p, body, token });
    const recovery = await post("auth/password/forgot", { email: config.email });
    check(recovery === 503, "Recuperação de senha deveria estar desabilitada");
    const bad = await fetch(`http://127.0.0.1:${config.api}/api/auth/me`, {
      headers: { "X-ServicoPalavra-Client-Identity": "invalid" }
    });
    check(bad.status === 403, "HMAC inválido não foi rejeitado");
    const spoof = await page.evaluate(async () => (await fetch("/api/backend/auth/me", {
      headers: { "X-ServicoPalavra-Client-Identity": "invalid" }
    })).status);
    check(spoof === 200, "Proxy não removeu identidade fornecida pelo cliente");
    const cookie = (await context.cookies()).find(c => c.name === "__Host-ServicoPalavra");
    check(!!cookie, "Cookie de sessão ausente");
    const before = JSON.parse(control("snapshot"));
    emit("authenticated_navigation", { login: 200, dashboard: dashboard.status, active: active.status,
      days: days.data.data.length, delays: delays.status, simulation: simulation.status,
      password_recovery: recovery, invalid_hmac: bad.status, spoof_stripped: spoof });
    control("stop-db"); stopped = true;
    const unavailable = await get("auth/me");
    check(unavailable.status === 503, "Indisponibilidade não retornou 503");
    const failedWrite = await post(`planos-biblicos/dias/${days.data.data[1].id}/concluir`, {});
    check(failedWrite === 503, "Escrita durante indisponibilidade não foi bloqueada");
    await page.reload({ waitUntil: "domcontentloaded", timeout: 120000 });
    await page.waitForTimeout(2500);
    check(!new URL(page.url()).pathname.startsWith("/login"), "Redirecionamento indevido ao login");
    check((await context.cookies()).some(c => c.name === cookie.name && c.value === cookie.value), "Cookie foi removido");
    control("resume-db"); stopped = false;
    const after = JSON.parse(control("snapshot"));
    check(before.hash === after.hash && before.progress === after.progress, "Calendário ou progresso alterado durante falha");
    const recovered = await get("auth/me");
    check(recovered.status === 200, "Sessão não recuperou");
    await page.goto("/app/dashboard", { waitUntil: "networkidle", timeout: 120000 });
    check(!new URL(page.url()).pathname.startsWith("/login"), "Sessão redirecionada após recuperação");
    emit("outage_recovery", { unavailable: unavailable.status, failed_write: failedWrite,
      recovered: recovered.status, same_cookie: true, unchanged_snapshot: true, redirected: false });
    control("revoke");
    const revoked = await get("auth/me");
    check(revoked.status === 401, "Revogação não retornou 401");
    emit("revocation", { status: revoked.status });
  } finally {
    if (stopped) control("resume-db");
    await browser.close();
  }
})().catch(error => { console.error(error.message); process.exitCode = 1; });
