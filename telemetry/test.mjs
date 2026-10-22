// node telemetry/test.mjs: exercises the Worker against an in-memory R2 stand-in.
import assert from "node:assert/strict";
import { gzipSync } from "node:zlib";
import worker from "./src/index.js";

class MemoryBucket {
  constructor() { this.objects = new Map(); }
  async put(key, body, opts) { this.objects.set(key, { body, ...opts }); }
  async get(key) { const o = this.objects.get(key); return o ? { body: o.body } : null; }
  async delete(keys) { for (const k of [].concat(keys)) this.objects.delete(k); }
  async list({ prefix, limit = 1000 }) {
    const objects = [...this.objects.keys()].filter((k) => k.startsWith(prefix)).slice(0, limit)
      .map((key) => ({ key, size: 1, uploaded: new Date(), customMetadata: this.objects.get(key).customMetadata }));
    return { objects, truncated: false };
  }
}

const env = { BUCKET: new MemoryBucket(), ADMIN_TOKEN: "secret-token" };
const id = "0123456789abcdef0123456789abcdef";
const call = (method, path, { headers = {}, body } = {}) =>
  worker.fetch(new Request("https://t.example" + path, { method, headers, body }), env);
const bundle = gzipSync(JSON.stringify({ schema: 1, meta: {}, files: { "zones.csv": "zone\n" } }));
const upload = (headers, body = bundle) => call("POST", "/v1/sessions", { headers: { "X-BrakeCue-Version": "0.2.0", ...headers }, body });

assert.equal((await upload({ "X-BrakeCue-Install": id })).status, 201);
assert.equal((await upload({ "X-BrakeCue-Install": id })).status, 201);
assert.equal((await upload({ "X-BrakeCue-Install": "nope" })).status, 400);
assert.equal((await upload({ "X-BrakeCue-Install": id }, "not gzip")).status, 415);
assert.equal(env.BUCKET.objects.size, 2);

assert.equal((await call("GET", "/v1/admin/list")).status, 401);
assert.equal((await call("GET", "/v1/admin/list", { headers: { Authorization: "Bearer wrong-token!" } })).status, 401);
const listed = await (await call("GET", "/v1/admin/list", { headers: { Authorization: "Bearer secret-token" } })).json();
assert.equal(listed.objects.length, 2);
const got = await call("GET", "/v1/admin/object/" + encodeURIComponent(listed.objects[0].key), { headers: { Authorization: "Bearer secret-token" } });
assert.equal(got.status, 200);

const del = await (await call("DELETE", "/v1/installs/" + id)).json();
assert.equal(del.deleted, 2);
assert.equal(env.BUCKET.objects.size, 0);
console.log("telemetry worker: all checks passed");
