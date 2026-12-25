#!/usr/bin/env node
// Smoke test of a built image: node tests/smoke/smoke.mjs [image]
//
// Starts the image with an empty PostGIS and a test identity provider, all in containers and a network of its own,
// and removes them at the end. The service runs as in production: no development sign-in, HTTPS to the provider.
import assert from "node:assert/strict";
import {execFile} from "node:child_process";
import {createSign, generateKeyPairSync, randomBytes} from "node:crypto";
import {chmodSync, copyFileSync, mkdtempSync, rmSync} from "node:fs";
import {tmpdir} from "node:os";
import {join} from "node:path";
import {setTimeout as pause} from "node:timers/promises";
import {fileURLToPath} from "node:url";
import {promisify} from "node:util";

const image = process.argv[2] ?? "wkp:local";
const id = randomBytes(4).toString("hex");
const network = `wkp-smoke-${id}`;
const [database, identity, platform] = ["db", "identity", "platform"].map(name => `${network}-${name}`);
const issuer = `https://${identity}`;
const audience = "wkp";
const agents = "https://weather.example/mcp";
const password = randomBytes(12).toString("hex");

const run = promisify(execFile);
const docker = async (...args) => (await run("docker", args, {maxBuffer: 16 << 20})).stdout.trim();
const passed = text => console.log(`ok  ${text}`);

async function until(what, probe, seconds) {
  const end = Date.now() + seconds * 1000;
  let last;
  while (Date.now() < end) {
    try {
      if (await probe()) return;
    } catch (error) {
      last = error;
    }
    await pause(300);
  }
  throw new Error(`Timed out: ${what}. ${last?.message ?? ""}`);
}

const {publicKey, privateKey} = generateKeyPairSync("rsa", {modulusLength: 2048});
const jwks = JSON.stringify({keys: [{...publicKey.export({format: "jwk"}), kid: id, use: "sig", alg: "RS256"}]});
function token(permission, claims = {}) {
  const part = value => Buffer.from(JSON.stringify(value)).toString("base64url");
  const now = Math.floor(Date.now() / 1000);
  const content = `${part({alg: "RS256", typ: "JWT", kid: id})}.${part(
    {iss: issuer, aud: audience, sub: "smoke", name: "Smoke Test", iat: now, exp: now + 600, permission, ...claims})}`;
  return `${content}.${createSign("RSA-SHA256").update(content).sign(privateKey, "base64url")}`;
}

let origin;
// The random port changes with every start of the container.
const findOrigin = async () => { origin = `http://127.0.0.1:${(await docker("port", platform, "8080/tcp")).split("\n")[0].split(":").pop()}`; };
const get = (path, bearer) => fetch(origin + path, {headers: bearer ? {authorization: `Bearer ${bearer}`} : {}, redirect: "manual"});
async function json(response, status) {
  const text = await response.text();
  assert.equal(response.status, status, `${response.url}: ${text.slice(0, 500)}`);
  return JSON.parse(text);
}

const files = mkdtempSync(join(tmpdir(), "wkp-smoke-"));
try {
  // The image itself
  assert.notEqual(await docker("run", "--rm", "--entrypoint", "id", image, "-u"), "0", "the image runs as root");
  passed("the image does not run as root");

  // Everything around it
  await run("openssl", ["req", "-x509", "-newkey", "rsa:2048", "-nodes", "-days", "2", "-subj", `/CN=smoke`, "-addext", `subjectAltName=DNS:${identity}`,
    "-keyout", join(files, "tls.key"), "-out", join(files, "tls.crt")]);
  copyFileSync(fileURLToPath(new URL("identity.mjs", import.meta.url)), join(files, "identity.mjs"));
  // Read by the users of the containers.
  chmodSync(files, 0o755);
  chmodSync(join(files, "tls.key"), 0o644);
  await docker("network", "create", network);
  await docker("run", "-d", "--name", identity, "--network", network, "-v", `${files}:/identity:ro`, "-e", `ISSUER=${issuer}`, "-e", `JWKS=${jwks}`,
    "node:22-slim", "node", "/identity/identity.mjs");

  // The service starts before its database: it lives, but is not ready.
  await docker("run", "-d", "--name", platform, "--network", network, "-p", "127.0.0.1::8080", "-v", `${files}/tls.crt:/identity.crt:ro`,
    "-e", "SSL_CERT_FILE=/identity.crt",
    "-e", `ConnectionStrings__Weather=Host=${database};Username=postgres;Password=${password};Database=wkp`,
    "-e", `Auth__Authority=${issuer}`, "-e", `Auth__Audience=${audience}`, "-e", "Auth__ClientId=wkp", "-e", "Auth__ClientSecret=smoke",
    "-e", `Auth__Agents__Address=${agents}`,
    image);
  await findOrigin();
  await until("the service lives", async () => (await get("/health/live")).status === 200, 30);
  assert.equal((await get("/health/ready")).status, 503, "ready without a database");
  passed("without a database the service lives and is not ready");

  await docker("run", "-d", "--name", database, "--network", network, "-e", `POSTGRES_PASSWORD=${password}`, "-e", "POSTGRES_DB=wkp",
    "imresamu/postgis:18-3.6.1-alpine3.23");
  const ready = () => until("the service is ready", async () => (await get("/health/ready")).status === 200, 90);
  await ready();
  await until("Docker sees that the service is healthy",
    async () => (await docker("inspect", "--format", "{{.State.Health.Status}}", platform)) === "healthy", 60);
  passed("ready with an empty database");

  // Who may do what
  const reader = token("wkp:read");
  assert.equal((await get("/api/v1/me")).status, 401, "without a token");
  assert.equal((await get("/api/v1/me", token("wkp:edit", {aud: "other"}))).status, 401, "with a token for another service");
  assert.equal((await get("/api/v1/me", token("wkp:edit", {exp: 1}))).status, 401, "with an expired token");
  assert.deepEqual((await json(await get("/api/v1/me", reader), 200)).permissions, ["read"]);
  passed("401 without a valid token");

  // The store has no data, and the service says so.
  const data = async () => json(await get("/health/data", reader), 200);
  assert.equal((await data()).status, "empty");
  const known = ["dwd-climat", "dwd-mosmix", "ecmwf-open-data", "ghcn-daily", "ghcn-days"];
  assert.deepEqual((await json(await get("/api/v1/reference", reader), 200)).sources.map(source => source.key), known);

  // From the intake to an answer, with the command that an operator uses.
  const last = new Date().getUTCFullYear() - 1;
  await docker("exec", database, "psql", "-U", "postgres", "-d", "wkp", "-v", "ON_ERROR_STOP=1", "-c",
    `insert into intake.delivery (source_key, release, tool, retrieved_at) values ('dwd-climat', 'example', 'smoke', now());
     insert into intake.point values (1, 'a', 'station', 'Example', 48, 16, 200);
     insert into intake.typical values (1, 'a', 'temperature_max', array_fill(21.5::real, array[12]), ${last - 9}, ${last}, 10);
     update intake.delivery set completed_at = now(), point_count = 1, value_count = 1`);
  await docker("exec", platform, "dotnet", "Wkp.Platform.dll", "publish", "--source", "dwd-climat");
  const year = await json(await get("/api/v1/climate?lat=48.1&lon=16&elevation=210", reader), 200);
  assert.deepEqual(year.months.map(month => month.values.temperatureMax), Array(12).fill(21.5));
  const found = await json(await get("/api/v1/climate/search?month=5&minTemperatureMax=20", reader), 200);
  assert.deepEqual(found.results.map(result => result.station), ["Example"]);
  passed("answers from its store");

  // Agents
  const ask = bearer => fetch(`${origin}/mcp`, {
    method: "POST",
    headers: {
      accept: "application/json, text/event-stream", "content-type": "application/json", "mcp-protocol-version": "2025-11-25",
      ...(bearer ? {authorization: `Bearer ${bearer}`} : {}),
    },
    body: JSON.stringify({jsonrpc: "2.0", id: 1, method: "tools/call", params: {name: "get_coverage", arguments: {}}}),
  });
  const refused = await ask();
  assert.equal(refused.status, 401, "an agent without a token");
  const metadata = refused.headers.get("www-authenticate").match(/resource_metadata="([^"]+)"/)[1];
  const {authorization_servers, resource} = await json(await fetch(metadata), 200);
  assert.deepEqual([authorization_servers, resource], [[issuer], agents]);
  const agent = token("wkp:read", {aud: agents});
  assert.equal((await get("/api/v1/me", agent)).status, 401, "the API with a token for agents");
  const answer = await ask(agent);
  assert.equal(answer.status, 200);
  const {result} = JSON.parse((await answer.text()).match(/^data: (.+)$/m)[1]);
  assert.deepEqual(result.structuredContent.sources.map(source => source.name), ["DWD CLIMAT", "DWD MOSMIX", "ECMWF Open Data", "GHCN-Daily", "GHCN-Daily, single days"]);
  passed("an agent finds the sign-in, and with a token the sources");

  // The user interface
  const page = await get("/");
  assert.equal(page.status, 200);
  assert.match(page.headers.get("content-type"), /^text\/html/);
  const script = (await page.text()).match(/src="(\/assets\/[^"]+\.js)"/)?.[1];
  assert.ok(script, "the page has no script");
  const scripts = (await docker("exec", platform, "ls", "wwwroot/assets")).split("\n").filter(name => /\.m?js$/.test(name)).map(name => `/assets/${name}`);
  assert.ok(scripts.includes(script), "the script of the page is not in the image");
  assert.ok(scripts.some(name => name.endsWith(".mjs")), "the image misses the worker of the map");
  // The browser refuses a script with any other type, and the map stays empty.
  for (const name of scripts) assert.match((await get(name)).headers.get("content-type"), /javascript/, name);
  assert.match((await get("/some/page")).headers.get("content-type"), /^text\/html/);
  assert.doesNotMatch((await get("/api/v1/unknown", reader)).headers.get("content-type") ?? "", /html/);
  passed("serves the user interface, but not in place of the API");

  await docker("restart", platform);
  await findOrigin();
  await ready();
  assert.deepEqual((await data()).sources.map(source => source.release), ["example", ...Array(4).fill(undefined)]);
  passed("keeps its data over a restart");
} catch (error) {
  console.error(`\nFAILED: ${error.stack}`);
  for (const container of [platform, identity]) {
    // Both streams: the console logger may write to either.
    const logs = await run("docker", ["logs", "--tail", "60", container]).catch(() => undefined);
    if (logs) console.error(`\n--- ${container}\n${logs.stdout}${logs.stderr}`);
  }
  process.exitCode = 1;
} finally {
  await docker("rm", "-f", "-v", platform, identity, database).catch(() => {});
  await docker("network", "rm", network).catch(() => {});
  rmSync(files, {recursive: true, force: true});
}
