// Configuração de validação com Next em desenvolvimento, como na suíte do frontend.
const path = require("node:path");
const root = process.env.SP346_WEB_ROOT || path.resolve(__dirname,
  "../../../servico-palavra-frontend/servico-palavra/apps/web");
const { defineConfig, devices } = require(path.join(root, "node_modules/@playwright/test"));
const disabled = process.env.TEST_PASSWORD_RECOVERY_DISABLED === "true";
module.exports = defineConfig({
  testDir: path.join(root, "tests/e2e"),
  testMatch: disabled ? "**/password-recovery-disabled.spec.ts" : "**/*.spec.ts",
  testIgnore: disabled ? [] : "**/password-recovery-disabled.spec.ts",
  fullyParallel: true, workers: 1, retries: 0, reporter: "line",
  outputDir: path.join(require("node:os").tmpdir(), "sp346-e2e-results"),
  use: { baseURL: "http://127.0.0.1:3000", trace: "retain-on-failure", screenshot: "only-on-failure" },
  projects: [{ name: "chromium", use: { ...devices["Desktop Chrome"] } }],
  webServer: [
    { cwd: root, command: "NEXT_PUBLIC_PASSWORD_RECOVERY_ENABLED=" + !disabled +
      " NEXT_PUBLIC_API_URL=/mock-api NEXT_TELEMETRY_DISABLED=1 node_modules/.bin/next dev --webpack --hostname 127.0.0.1 --port 3000",
      url: "http://127.0.0.1:3000/login", reuseExistingServer: false, timeout: 120000 },
    { cwd: root, command: "NEXT_PUBLIC_API_URL=/api/backend API_BACKEND_URL=http://127.0.0.1:3104 NEXT_TELEMETRY_DISABLED=1 node_modules/.bin/next dev tests/fixtures/session-app --webpack --hostname 127.0.0.1 --port 3103",
      url: "http://127.0.0.1:3103", reuseExistingServer: false, timeout: 120000 }
  ]
});
