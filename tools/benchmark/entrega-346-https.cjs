// TLS e assinatura de ingresso exclusivos do laboratório local.
const https = require("node:https");
const http = require("node:http");
const fs = require("node:fs");
const { createHmac, randomUUID } = require("node:crypto");
const next = require("next");
const home = process.env.SP346_HOME;
const gateway = http.createServer((request, response) => {
  const fields = ["v1", String(Math.floor(Date.now() / 1000)), randomUUID().replaceAll("-", ""), "127.0.0.1"];
  const signature = createHmac("sha256", Buffer.from(process.env.SP346_KEY, "hex"))
    .update([...fields, request.method, request.url].join("\n")).digest("hex");
  const headers = { ...request.headers, "x-servicopalavra-client-identity": [...fields, signature].join("|") };
  delete headers.host;
  const upstream = http.request({ hostname: "127.0.0.1", port: Number(process.env.SP346_API),
    path: request.url, method: request.method, headers }, result => {
    response.writeHead(result.statusCode, result.headers);
    result.pipe(response);
  });
  upstream.on("error", () => { if (!response.headersSent) response.writeHead(503); response.end(); });
  request.pipe(upstream);
});
gateway.listen(Number(process.env.SP346_GATEWAY), "127.0.0.1");
const app = next({ dev: false, dir: process.env.SP346_FRONT, hostname: "127.0.0.1", port: Number(process.env.SP346_PORT) });
app.prepare().then(() => {
  https.createServer({ key: fs.readFileSync(home + "/tls-key.pem"), cert: fs.readFileSync(home + "/tls-cert.pem") }, app.getRequestHandler())
    .listen(Number(process.env.SP346_PORT), "127.0.0.1");
}).catch(() => { process.exitCode = 1; gateway.close(); });
