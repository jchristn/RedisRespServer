// Proves dashboard sessions: cookie flags, the target allow list, redaction, per-session connections, and idle expiry.
// Run with: npm test
import { test } from 'node:test';
import assert from 'node:assert/strict';
import {
  createSessionStore,
  isTargetAllowed,
  describeAllowList,
  parseAllowList,
  parseTarget,
  readSessionId,
  redact,
  sessionCookie,
  SESSION_COOKIE,
} from './sessions.js';

function fakeClientFactory(log, { failWith = null } = {}) {
  return async (options) => {
    log.push({ ...options });
    if (failWith) throw new Error(failWith);
    return {
      options,
      status: 'ready',
      closed: false,
      async quit() { this.closed = true; this.status = 'end'; },
      disconnect() { this.closed = true; this.status = 'end'; },
    };
  };
}

test('session cookie is HttpOnly, SameSite=Strict, path-wide, and Secure on request', () => {
  const cookie = sessionCookie('a'.repeat(64));
  assert.match(cookie, new RegExp(`^${SESSION_COOKIE}=a{64}; `));
  assert.ok(cookie.includes('HttpOnly'));
  assert.ok(cookie.includes('SameSite=Strict'));
  assert.ok(cookie.includes('Path=/'));
  assert.ok(!cookie.includes('Secure'));
  assert.ok(sessionCookie('x', { secure: true }).includes('Secure'));
  assert.ok(sessionCookie('', { maxAgeSeconds: 0 }).includes('Max-Age=0'));
});

test('readSessionId accepts only 256-bit hex ids from the session cookie', () => {
  const id = 'ab'.repeat(32);
  assert.equal(readSessionId(`theme=dark; ${SESSION_COOKIE}=${id}; other=1`), id);
  assert.equal(readSessionId(`${SESSION_COOKIE}=short`), null);
  assert.equal(readSessionId(`${SESSION_COOKIE}=${'zz'.repeat(32)}`), null);
  assert.equal(readSessionId(undefined), null);
});

test('session ids are random 256-bit hex', async () => {
  const store = createSessionStore({ createClient: fakeClientFactory([]) });
  const target = parseTarget('localhost:6379');
  const a = await store.create({ target });
  const b = await store.create({ target });
  assert.match(a.id, /^[0-9a-f]{64}$/);
  assert.notEqual(a.id, b.id);
});

test('targets parse from host:port, host, and redis:// URLs', () => {
  assert.deepEqual(parseTarget('LocalHost:6380'), { host: 'localhost', port: 6380 });
  assert.deepEqual(parseTarget('redish'), { host: 'redish', port: 6379 });
  assert.deepEqual(parseTarget('redis://user:secret@redish:6390'), { host: 'redish', port: 6390 });
  assert.deepEqual(parseTarget('[::1]:6379'), { host: '::1', port: 6379 });
  assert.throws(() => parseTarget(''));
  assert.throws(() => parseTarget('host:99999'));
});

test('the allow list defaults to local servers and honours REDISH_DASHBOARD_TARGETS', () => {
  const defaults = parseAllowList(undefined);
  assert.ok(isTargetAllowed(parseTarget('localhost:6379'), defaults));
  assert.ok(isTargetAllowed(parseTarget('127.0.0.1:6379'), defaults));
  assert.ok(!isTargetAllowed(parseTarget('10.0.0.5:6379'), defaults));
  assert.ok(!isTargetAllowed(parseTarget('localhost:6380'), defaults));

  const compose = parseAllowList('redish:6379');
  assert.ok(isTargetAllowed(parseTarget('redish'), compose));
  assert.ok(!isTargetAllowed(parseTarget('localhost:6379'), compose));

  const any = parseAllowList(' * ');
  assert.ok(isTargetAllowed(parseTarget('example.com:7000'), any));
});

test('redact removes credentials from URLs and AUTH arguments', () => {
  assert.equal(redact('connect redis://app:s3cret@host:6379 failed'), 'connect redis://***@host:6379 failed');
  assert.equal(redact('rediss://:pw@h'), 'rediss://***@h');
  assert.equal(redact('AUTH app s3cret'), 'AUTH ***');
  assert.equal(redact('auth s3cret'), 'auth ***');
  assert.equal(redact('WRONGPASS invalid username-password pair or user is disabled.'),
    'WRONGPASS invalid username-password pair or user is disabled.');
});

test('each session gets its own connection with its own credentials', async () => {
  const log = [];
  const store = createSessionStore({ createClient: fakeClientFactory(log) });
  const target = parseTarget('localhost:6379');
  const a = await store.create({ target, username: 'app', password: 'p1' });
  const b = await store.create({ target, username: 'viewer', password: 'p2' });
  assert.notEqual(a.client, b.client);
  assert.deepEqual(log.map((o) => [o.username, o.password]), [['app', 'p1'], ['viewer', 'p2']]);
  assert.equal(a.user, 'app');
  assert.equal(a.target, 'localhost:6379');
  assert.equal(store.size, 2);
  assert.ok(!('password' in a), 'the session does not keep the password');
});

test('a failed login creates no session and reports the server error', async () => {
  const store = createSessionStore({
    createClient: fakeClientFactory([], { failWith: 'WRONGPASS invalid username-password pair or user is disabled.' }),
  });
  await assert.rejects(store.create({ target: parseTarget('localhost:6379'), username: 'app', password: 'bad' }), /WRONGPASS/);
  assert.equal(store.size, 0);
});

test('an idle session expires and closes its connection; use keeps it alive', async () => {
  let clock = 0;
  const store = createSessionStore({ createClient: fakeClientFactory([]), idleMs: 1000, now: () => clock });
  const target = parseTarget('localhost:6379');
  const kept = await store.create({ target });
  const idle = await store.create({ target });

  clock = 900;
  assert.ok(store.get(kept.id), 'used at 900');
  clock = 1500;
  assert.ok(store.get(kept.id), 'still alive: last used at 900');
  assert.equal(store.get(idle.id), null, 'idle since 0');
  assert.ok(idle.client.closed, 'idle connection closed');

  clock = 3000;
  assert.equal(store.sweep(), 1);
  assert.equal(store.size, 0);
  assert.ok(kept.client.closed);
});

test('logout destroys the session and closes its connection', async () => {
  const store = createSessionStore({ createClient: fakeClientFactory([]) });
  const session = await store.create({ target: parseTarget('localhost:6379') });
  assert.ok(store.destroy(session.id));
  assert.equal(store.get(session.id), null);
  assert.ok(session.client.closed);
  assert.equal(store.destroy(session.id), false);
});

test('the login page is offered the allowed servers, or free entry for *', () => {
  assert.deepEqual(describeAllowList(parseAllowList('redish:6379')), { any: false, targets: ['redish:6379'] });
  assert.deepEqual(describeAllowList(parseAllowList(undefined)).targets, ['localhost:6379', '127.0.0.1:6379']);
  assert.deepEqual(describeAllowList(parseAllowList('*')), { any: true, targets: [] });
});
