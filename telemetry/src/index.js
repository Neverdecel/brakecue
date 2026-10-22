// BrakeCue telemetry ingest. Stores each uploaded session bundle (gzipped JSON, see TELEMETRY.md)
// in R2 under installs/<install id>/<date>/<uuid>.json.gz, so one install's data can be deleted on
// request with a single prefix.
//
//   POST   /v1/sessions              upload one bundle (X-BrakeCue-Install, X-BrakeCue-Version)
//   DELETE /v1/installs/<id>         delete everything from one install (the plugin's "delete my data")
//   GET    /v1/admin/list?cursor=    list bundles            (Authorization: Bearer ADMIN_TOKEN)
//   GET    /v1/admin/object/<key>    download one bundle     (Authorization: Bearer ADMIN_TOKEN)

const MAX_BUNDLE_BYTES = 10 * 1024 * 1024;
const INSTALL_ID = /^[0-9a-f]{32}$/;
const VERSION = /^\d{1,4}\.\d{1,4}\.\d{1,6}$/;

export default {
  async fetch(request, env) {
    const url = new URL(request.url);
    const path = url.pathname;
    try {
      if (request.method === "POST" && path === "/v1/sessions") return await upload(request, env);
      if (request.method === "DELETE" && path.startsWith("/v1/installs/")) return await deleteInstall(path.slice("/v1/installs/".length), env);
      if (path.startsWith("/v1/admin/")) {
        if (!authorized(request, env)) return text(401, "unauthorized");
        if (request.method === "GET" && path === "/v1/admin/list") return await list(url, env);
        if (request.method === "GET" && path.startsWith("/v1/admin/object/")) return await download(decodeURIComponent(path.slice("/v1/admin/object/".length)), env);
      }
      return text(404, "not found");
    } catch (err) {
      console.error(err);
      return text(500, "error");
    }
  },
};

async function upload(request, env) {
  const install = request.headers.get("X-BrakeCue-Install") || "";
  const version = request.headers.get("X-BrakeCue-Version") || "";
  if (!INSTALL_ID.test(install)) return text(400, "bad install id");
  if (!VERSION.test(version)) return text(400, "bad version");

  const length = Number(request.headers.get("Content-Length") || 0);
  if (length > MAX_BUNDLE_BYTES) return text(413, "too large");
  const body = await request.arrayBuffer();
  if (body.byteLength === 0 || body.byteLength > MAX_BUNDLE_BYTES) return text(413, "too large");

  // Only gzip is stored: the bundle is packed by the plugin, never by a browser.
  const head = new Uint8Array(body, 0, 2);
  if (head[0] !== 0x1f || head[1] !== 0x8b) return text(415, "expected gzip");

  const day = new Date().toISOString().slice(0, 10);
  const key = `installs/${install}/${day}/${crypto.randomUUID()}.json.gz`;
  await env.BUCKET.put(key, body, {
    httpMetadata: { contentType: "application/gzip" },
    customMetadata: { version, country: request.cf?.country || "" },
  });
  return json(201, { key });
}

async function deleteInstall(id, env) {
  if (!INSTALL_ID.test(id)) return text(400, "bad install id");
  let deleted = 0;
  let cursor;
  do {
    const page = await env.BUCKET.list({ prefix: `installs/${id}/`, cursor, limit: 1000 });
    const keys = page.objects.map((o) => o.key);
    if (keys.length) await env.BUCKET.delete(keys);
    deleted += keys.length;
    cursor = page.truncated ? page.cursor : undefined;
  } while (cursor);
  return json(200, { deleted });
}

async function list(url, env) {
  const page = await env.BUCKET.list({
    prefix: url.searchParams.get("prefix") || "installs/",
    cursor: url.searchParams.get("cursor") || undefined,
    limit: 1000,
    include: ["customMetadata"],
  });
  return json(200, {
    objects: page.objects.map((o) => ({ key: o.key, size: o.size, uploaded: o.uploaded, version: o.customMetadata?.version })),
    cursor: page.truncated ? page.cursor : null,
  });
}

async function download(key, env) {
  if (!key.startsWith("installs/")) return text(400, "bad key");
  const obj = await env.BUCKET.get(key);
  if (!obj) return text(404, "not found");
  return new Response(obj.body, { headers: { "Content-Type": "application/gzip" } });
}

function authorized(request, env) {
  const expected = `Bearer ${env.ADMIN_TOKEN || ""}`;
  const got = request.headers.get("Authorization") || "";
  if (!env.ADMIN_TOKEN || got.length !== expected.length) return false;
  // Constant time, so the token cannot be guessed byte by byte.
  let diff = 0;
  for (let i = 0; i < got.length; i++) diff |= got.charCodeAt(i) ^ expected.charCodeAt(i);
  return diff === 0;
}

function text(status, body) {
  return new Response(body, { status, headers: { "Content-Type": "text/plain" } });
}

function json(status, body) {
  return new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });
}
