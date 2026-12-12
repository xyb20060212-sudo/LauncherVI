'use strict';

const assert = require('node:assert/strict');
const crypto = require('node:crypto');
const fs = require('node:fs/promises');
const http = require('node:http');
const path = require('node:path');
const test = require('node:test');
const { createLauncherServer, createRuntimeOptions, originIsAllowed } = require('../server');
const { LauncherConfigStore, validateLauncherConfig } = require('../config-store');

const FIXTURE = path.join(__dirname, 'fixtures', 'launcher-defaults.json');
const TEMP_ROOT = path.join(__dirname, '..', '.test-tmp');

async function startService(t, { enabled = true, adminKey = crypto.randomBytes(32).toString('base64url'), publicOrigin = '' } = {}) {
  await fs.mkdir(TEMP_ROOT, { recursive: true });
  const dataDir = await fs.mkdtemp(path.join(TEMP_ROOT, 'launcher-test-'));
  const service = await createLauncherServer({
    host: '127.0.0.1',
    port: 0,
    adminKey: enabled ? adminKey : '',
    publicOrigin,
    defaultsFile: FIXTURE,
    dataDir,
  });
  await new Promise((resolve, reject) => {
    service.server.once('error', reject);
    service.server.listen(0, '127.0.0.1', resolve);
  });
  const address = service.server.address();
  const origin = `http://127.0.0.1:${address.port}`;
  t.after(async () => {
    await new Promise(resolve => {
      service.server.close(() => resolve());
      service.server.closeAllConnections?.();
    });
    const resolvedTempRoot = await fs.realpath(TEMP_ROOT);
    const resolvedDataDir = await fs.realpath(dataDir);
    assert.equal(resolvedTempRoot, path.join(await fs.realpath(path.join(__dirname, '..')), '.test-tmp'));
    assert.equal(path.dirname(resolvedDataDir), resolvedTempRoot, 'test cleanup must remain inside server/.test-tmp');
    await fs.rm(resolvedDataDir, { recursive: true, force: true });
  });
  return {
    ...service,
    dataDir,
    origin,
    async request(route, options = {}) {
      const headers = new Headers(options.headers || {});
      if (options.origin !== false && !headers.has('Origin')) headers.set('Origin', origin);
      return fetch(`${origin}${route}`, { ...options, headers });
    },
  };
}

async function login(service, key) {
  const response = await service.request('/api/launcher/admin/session', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ key }),
  });
  assert.equal(response.status, 200);
  const cookie = response.headers.get('set-cookie');
  assert.ok(cookie);
  assert.match(cookie, /; HttpOnly/u);
  assert.match(cookie, /; SameSite=Strict/u);
  return cookie.split(';', 1)[0];
}

test('anonymous config exposes only enabled entries and supports ETag revalidation', async t => {
  const service = await startService(t, { enabled: false });
  const first = await service.request('/api/launcher/config', { origin: false });
  assert.equal(first.status, 200);
  const config = await first.json();
  assert.deepEqual(Object.keys(config), ['version', 'repositories', 'greetings', 'background']);
  assert.equal(config.version, 1);
  assert.deepEqual(config.repositories.map(item => item.id), ['rockstar']);
  assert.deepEqual(config.greetings.map(item => item.id), ['weekend-morning']);
  assert.deepEqual(config.greetings[0].days, [6]);
  assert.equal(config.greetings[0].start, '07:00');
  assert.deepEqual(Object.keys(config.greetings[0]), ['id', 'text', 'translations', 'days', 'start', 'end', 'enabled']);
  assert.equal(config.background.color, '#FFF7FA');

  const etag = first.headers.get('etag');
  assert.ok(etag);
  const unchanged = await service.request('/api/launcher/config', {
    origin: false,
    headers: { 'If-None-Match': `"another", W/${etag}` },
  });
  assert.equal(unchanged.status, 304);
  assert.equal(unchanged.headers.get('etag'), etag);
  const write = await service.request('/api/launcher/config', { method: 'PUT' });
  assert.equal(write.status, 405);
  assert.equal(write.headers.get('allow'), 'GET, HEAD');
});

test('public config reuses one snapshot and refreshes only after a committed write', async t => {
  const { store, request } = await startService(t);
  const snapshot = store.snapshot.bind(store);
  let reads = 0;
  store.snapshot = () => { reads++; return snapshot(); };
  const route = '/api/launcher/config';
  const first = await request(route);
  const original = await first.text();
  const etag = first.headers.get('etag');
  const head = await request(route, { method: 'HEAD' });
  assert.equal(Number(head.headers.get('content-length')), Buffer.byteLength(original));
  assert.equal(await head.text(), '');
  const revalidate = () => request(route, { headers: { 'If-None-Match': etag } });
  assert.equal((await revalidate()).status, 304);
  assert.equal(await (await request(route)).text(), original);
  assert.equal(reads, 1);

  const updated = snapshot();
  updated.background.color = '#121212';
  await assert.rejects(store.save(updated, '"stale"'), { code: 'etag_mismatch' });
  assert.equal((await revalidate()).status, 304);
  assert.equal(reads, 1);
  await store.save(updated, store.etag);
  const changed = await revalidate();
  assert.equal(changed.status, 200);
  assert.notEqual(changed.headers.get('etag'), etag);
  assert.equal((await changed.json()).background.color, '#121212');
});

test('no management key keeps admin data and writes unavailable', async t => {
  const service = await startService(t, { enabled: false });
  const session = await service.request('/api/launcher/admin/session', { origin: false });
  assert.deepEqual(await session.json(), { enabled: false, authenticated: false });

  const read = await service.request('/api/launcher/admin/config', { method: 'GET', origin: false });
  assert.equal(read.status, 503);
  assert.doesNotMatch(await read.text(), /未上架仓库|内部草稿/u);

  const write = await service.request('/api/launcher/admin/config', {
    method: 'PUT',
    headers: { 'Content-Type': 'application/json', 'If-Match': '"anything"' },
    body: JSON.stringify({ version: 1 }),
  });
  assert.equal(write.status, 503);
  await assert.rejects(fs.stat(path.join(service.dataDir, 'config.json')), { code: 'ENOENT' });
});

test('login is origin-checked; admin reads require a session; atomic writes reject stale versions', async t => {
  const key = crypto.randomBytes(32).toString('base64url');
  const service = await startService(t, { adminKey: key });

  const hiddenRead = await service.request('/api/launcher/admin/config', { origin: false });
  assert.equal(hiddenRead.status, 401);
  assert.doesNotMatch(await hiddenRead.text(), /未上架仓库|内部草稿/u);

  const rejectedLogin = await service.request('/api/launcher/admin/session', {
    method: 'POST',
    headers: { Origin: 'https://attacker.example', 'Content-Type': 'application/json' },
    body: JSON.stringify({ key }),
  });
  assert.equal(rejectedLogin.status, 403);

  const cookie = await login(service, key);
  const sessionCookie = (await service.request('/api/launcher/admin/session', {
    origin: false,
    headers: { Cookie: cookie },
  })).headers.get('set-cookie');
  assert.equal(sessionCookie, null);
  assert.match(cookie, /^launcher_vi_session=[a-f0-9]{64}$/u);

  const adminRead = await service.request('/api/launcher/admin/config', {
    origin: false,
    headers: { Cookie: cookie },
  });
  assert.equal(adminRead.status, 200);
  const adminConfig = await adminRead.json();
  assert.equal(adminConfig.repositories.length, 2);
  const originalEtag = adminRead.headers.get('etag');

  const missingPrecondition = await service.request('/api/launcher/admin/config', {
    method: 'PUT',
    headers: { Cookie: cookie, 'Content-Type': 'application/json' },
    body: JSON.stringify(adminConfig),
  });
  assert.equal(missingPrecondition.status, 428);

  const wrongOrigin = await service.request('/api/launcher/admin/config', {
    method: 'PUT',
    headers: { Cookie: cookie, Origin: 'https://attacker.example', 'Content-Type': 'application/json', 'If-Match': originalEtag },
    body: JSON.stringify(adminConfig),
  });
  assert.equal(wrongOrigin.status, 403);

  const firstDraft = structuredClone(adminConfig);
  firstDraft.background.color = '#F4E6EC';
  const secondDraft = structuredClone(adminConfig);
  secondDraft.background.color = '#EADDE3';
  for (const draft of [firstDraft, secondDraft]) {
    draft.repositories.unshift({ id: 'mirror', name: 'Mirror', url: '', enabled: true });
    draft.greetings.unshift({ ...draft.greetings[0], id: 'better-match', days: [], start: '', end: '' });
  }
  const putOptions = draft => ({
    method: 'PUT',
    headers: { Cookie: cookie, 'Content-Type': 'application/json', 'If-Match': originalEtag },
    body: JSON.stringify(draft),
  });
  const [firstSave, secondSave] = await Promise.all([
    service.request('/api/launcher/admin/config', putOptions(firstDraft)),
    service.request('/api/launcher/admin/config', putOptions(secondDraft)),
  ]);
  assert.deepEqual([firstSave.status, secondSave.status].sort(), [200, 412]);

  const winnerResponse = firstSave.status === 200 ? firstSave : secondSave;
  const savedEtag = winnerResponse.headers.get('etag');
  assert.ok(savedEtag && savedEtag !== originalEtag);
  const diskConfig = JSON.parse(await fs.readFile(path.join(service.dataDir, 'config.json'), 'utf8'));
  const winnerConfig = await winnerResponse.json();
  assert.deepEqual(diskConfig, winnerConfig);
  const temporaryFiles = (await fs.readdir(service.dataDir)).filter(name => name.endsWith('.tmp'));
  assert.deepEqual(temporaryFiles, []);

  const publicRead = await service.request('/api/launcher/config', { origin: false });
  const publicConfig = await publicRead.json();
  assert.equal(publicConfig.background.color, winnerConfig.background.color);
  assert.deepEqual(publicConfig.repositories.map(item => item.id), ['mirror', 'rockstar']);
  assert.deepEqual(publicConfig.greetings.map(item => item.id), ['better-match', 'weekend-morning']);

  const restarted = await new LauncherConfigStore({ dataDir: service.dataDir, defaultsFile: FIXTURE }).initialize();
  assert.equal(restarted.source, 'persistent');
  assert.equal(restarted.etag, savedEtag);
  assert.deepEqual(restarted.snapshot(), diskConfig);
});

test('invalid schedule values and non-HTTPS URLs are rejected without changing the saved config', async t => {
  const key = crypto.randomBytes(32).toString('base64url');
  const service = await startService(t, { adminKey: key });
  const cookie = await login(service, key);
  const read = await service.request('/api/launcher/admin/config', { origin: false, headers: { Cookie: cookie } });
  const original = await read.json();
  const etag = read.headers.get('etag');

  const invalid = structuredClone(original);
  invalid.repositories[0].url = 'http://example.com/repository';
  invalid.greetings[0].translations.ja = '';
  invalid.greetings[0].start = '08:00';
  invalid.greetings[0].end = '08:00';
  const response = await service.request('/api/launcher/admin/config', {
    method: 'PUT',
    headers: { Cookie: cookie, 'Content-Type': 'application/json', 'If-Match': etag },
    body: JSON.stringify(invalid),
  });
  assert.equal(response.status, 400);
  const body = await response.json();
  assert.ok(body.issues.some(issue => issue.includes('HTTPS')));
  assert.ok(body.issues.some(issue => issue.includes('不能相同')));
  assert.ok(body.issues.some(issue => issue.includes('translations.ja')));
  await assert.rejects(fs.stat(path.join(service.dataDir, 'config.json')), { code: 'ENOENT' });
});

test('console assets are served locally with restrictive security headers and responsive styles', async t => {
  const service = await startService(t, { enabled: false });
  const page = await service.request('/console');
  assert.equal(page.status, 200);
  assert.match(page.headers.get('content-security-policy'), /script-src 'self'/u);
  assert.equal(page.headers.get('x-frame-options'), 'DENY');
  assert.match(await page.text(), /管理密钥/u);

  const css = await service.request('/console/app.css', { origin: false });
  const stylesheet = await css.text();
  assert.match(stylesheet, /max-width: 540px/u);
  assert.match(stylesheet, /prefers-reduced-motion/u);
  assert.match(stylesheet, /cubic-bezier\(\.22, 1, \.36, 1\)/u);
  const icon = await service.request('/console/fluent.svg', { origin: false });
  assert.match(icon.headers.get('content-type'), /^image\/svg\+xml/u);
  assert.match(await icon.text(), /id="arrow-down"/u);
  assert.equal((await service.request('/data/config.json', { origin: false })).status, 404);
});

test('schedule supports cross-midnight windows and forbids equal endpoints', () => {
  const fixture = require('./fixtures/launcher-defaults.json');
  const overnight = structuredClone(fixture);
  overnight.greetings[0].start = '22:00';
  overnight.greetings[0].end = '02:00';
  assert.equal(validateLauncherConfig(overnight).greetings[0].end, '02:00');

  overnight.greetings[0].end = '22:00';
  assert.throws(() => validateLauncherConfig(overnight), error => {
    assert.equal(error.code, 'invalid_config');
    assert.ok(error.issues.some(issue => issue.includes('不能相同')));
    return true;
  });
});

test('production proxy mode rejects non-loopback bindings and insecure cookies', () => {
  const expectedOrigin = 'https://launcher.vi.ramirinko.top';
  const trustedRequest = {
    headers: {
      origin: expectedOrigin,
      host: 'launcher.vi.ramirinko.top',
      'x-forwarded-host': 'attacker.example',
      'x-forwarded-proto': 'http',
    },
    socket: { localPort: 8788 },
  };
  assert.equal(originIsAllowed(trustedRequest, expectedOrigin), true);
  assert.equal(originIsAllowed({ ...trustedRequest, headers: { ...trustedRequest.headers, host: 'attacker.example' } }, expectedOrigin), false);
  assert.equal(originIsAllowed({ ...trustedRequest, headers: { ...trustedRequest.headers, origin: 'https://attacker.example' } }, expectedOrigin), false);

  const secureOptions = createRuntimeOptions({
    LAUNCHER_HOST: '127.0.0.1',
    LAUNCHER_PORT: '8788',
    LAUNCHER_PUBLIC_ORIGIN: expectedOrigin,
  });
  assert.equal(secureOptions.host, '127.0.0.1');
  assert.equal(secureOptions.cookieSecure, true);
  assert.throws(() => createRuntimeOptions({ LAUNCHER_HOST: '0.0.0.0', LAUNCHER_PUBLIC_ORIGIN: expectedOrigin }), /LAUNCHER_HOST/u);
  assert.throws(() => createRuntimeOptions({ LAUNCHER_PUBLIC_ORIGIN: expectedOrigin, LAUNCHER_COOKIE_SECURE: 'false' }), /secure cookie/u);
});

test('proxy requests preserve the public host; secure logout revokes the session', async t => {
  const publicOrigin = 'https://launcher.example';
  const key = crypto.randomBytes(32).toString('base64url');
  const service = await startService(t, { adminKey: key, publicOrigin });
  const viaProxy = (route, method, headers = {}, body = '') => new Promise((resolve, reject) => {
    const request = http.request(`${service.origin}/api/launcher/admin/${route}`, {
      method,
      headers: {
        Host: 'launcher.example',
        ...(body ? { 'Content-Type': 'application/json', 'Content-Length': Buffer.byteLength(body) } : {}),
        ...headers,
      },
    }, response => {
      response.resume();
      response.on('end', () => resolve(response));
      response.on('error', reject);
    });
    request.on('error', reject);
    request.end(body);
  });
  const blocked = await viaProxy('session', 'POST', { Host: 'other.example', 'X-Forwarded-Host': 'launcher.example', Origin: publicOrigin });
  assert.equal(blocked.statusCode, 421);
  const missingOrigin = await viaProxy('session', 'POST', {}, JSON.stringify({ key }));
  assert.equal(missingOrigin.statusCode, 403);
  const loginResponse = await viaProxy('session', 'POST', { Origin: publicOrigin }, JSON.stringify({ key }));
  assert.equal(loginResponse.statusCode, 200);
  const session = loginResponse.headers['set-cookie'][0];
  assert.match(session, /^__Host-launcher_vi_session=[a-f0-9]{64}; Path=\/; HttpOnly; SameSite=Strict; Max-Age=28800; Secure$/u);
  const Cookie = session.split(';', 1)[0];
  assert.equal((await viaProxy('config', 'GET', { Cookie })).statusCode, 200);
  assert.equal((await viaProxy('session', 'DELETE', { Cookie, Origin: publicOrigin })).statusCode, 200);
  assert.equal((await viaProxy('config', 'GET', { Cookie })).statusCode, 401);
});

test('published configuration is capped at the launchers 384 KiB read limit', () => {
  const draft = structuredClone(require('./fixtures/launcher-defaults.json'));
  draft.repositories = Array.from({ length: 200 }, (_, index) => ({
    id: `repo-${index}`, name: 'Repository', url: `https://example.com/${'a'.repeat(2000)}`, enabled: true,
  }));
  assert.throws(() => validateLauncherConfig(draft), error => error.issues.some(issue => issue.includes('384 KiB')));
  draft.repositories.forEach(entry => { entry.enabled = false; });
  assert.equal(validateLauncherConfig(draft).repositories.length, 200);
});
