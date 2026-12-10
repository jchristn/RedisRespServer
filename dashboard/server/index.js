import express from 'express';
import Redis from 'ioredis';
import { fileURLToPath } from 'url';
import { dirname, join } from 'path';
import { existsSync } from 'fs';
import { createTelemetry } from './telemetry.js';
import {
  createSessionStore,
  describeAllowList,
  isTargetAllowed,
  parseAllowList,
  parseTarget,
  readSessionId,
  redact,
  sessionCookie,
  DEFAULT_IDLE_MS,
} from './sessions.js';

const __filename = fileURLToPath(import.meta.url);
const __dirname = dirname(__filename);

const app = express();
const PORT = process.env.PORT || 3002;

// Telemetry: HTTP server spans/metrics and Redis client spans/metrics (see server/telemetry.js, TELEMETRY.md)
const telemetry = createTelemetry();
if (telemetry.enabled) {
  console.log(`Telemetry enabled${telemetry.scrapeUrl ? `, metrics at ${telemetry.scrapeUrl}` : ''}`);
}

app.use(telemetry.httpMiddleware);
// The UI is served from this origin (or proxied to it by Vite in development), so no CORS: the session cookie is
// SameSite=Strict and never sent by other sites.
app.use(express.json());

// Serve static files from dist directory in production
const distPath = join(__dirname, '..', 'dist');
if (existsSync(distPath)) {
  app.use(express.static(distPath));
}

// Servers a session may connect to (REDISH_DASHBOARD_TARGETS), and how long an idle session lives.
const allowList = parseAllowList(process.env.REDISH_DASHBOARD_TARGETS);
const idleMinutes = Number.parseInt(process.env.REDISH_DASHBOARD_IDLE_MINUTES ?? '', 10);
const idleMs = Number.isInteger(idleMinutes) && idleMinutes > 0 ? idleMinutes * 60 * 1000 : DEFAULT_IDLE_MS;
const secureCookies = process.env.REDISH_DASHBOARD_SECURE_COOKIES === 'true';

// Each browser session owns one Redis connection, authenticated as the user who logged in.
async function connectRedis({ host, port, username, password }) {
  const client = new Redis({
    host,
    port,
    username,
    password,
    lazyConnect: true,
    enableOfflineQueue: false,
    retryStrategy: () => null, // Don't auto-retry: a dropped session logs in again
    maxRetriesPerRequest: 0,
  });
  // ioredis reports a refused login (WRONGPASS, NOAUTH) on its error event and then closes the connection, so the
  // first error is the one to show.
  let firstError = null;
  client.on('error', (err) => { if (!firstError) firstError = err; });
  telemetry.instrumentRedisClient(client);
  try {
    await client.connect();
    await client.ping();
  } catch (err) {
    client.disconnect();
    throw firstError ?? err;
  }
  return client;
}

const sessions = createSessionStore({ createClient: connectRedis, idleMs });
telemetry.setPoolSizeProvider(() => sessions.size);
setInterval(() => sessions.sweep(), 60 * 1000).unref();

function errorMessage(err) {
  return redact(err?.message ?? String(err));
}

// Error bodies carry a stable code the UI localizes; `error` is English (or the Redis server's own text) for logs and
// for codes the UI does not know. See dashboard/I18N.md, "Server-authored text".
function errorBody(code, err, params) {
  const body = { code, error: typeof err === 'string' ? err : errorMessage(err) };
  if (params) body.params = params;
  return body;
}

// Requires a live session and gives the route its Redis connection.
function withRedis(req, res, next) {
  const session = sessions.get(readSessionId(req.headers.cookie));
  if (!session || session.client.status !== 'ready') {
    if (session) sessions.destroy(session.id);
    return res.status(401).json(errorBody('SESSION_EXPIRED', 'Session expired. Log in again.'));
  }
  req.session = session;
  req.redis = session.client;
  next();
}

// Log in: connect to an allowed server with the given credentials and start a session.
app.post('/api/session', async (req, res) => {
  const { connection, username, password } = req.body ?? {};
  let target;
  try {
    target = parseTarget(connection);
  } catch (err) {
    return res.status(400).json(errorBody('BAD_TARGET', err));
  }

  if (!isTargetAllowed(target, allowList)) {
    const shown = `${target.host}:${target.port}`;
    return res.status(403).json(errorBody('TARGET_NOT_ALLOWED', `Server ${shown} is not in REDISH_DASHBOARD_TARGETS.`, { target: shown }));
  }

  try {
    // A failed login leaves the current session alone; a successful one replaces it.
    const session = await sessions.create({ target, username, password });
    const previous = readSessionId(req.headers.cookie);
    if (previous) sessions.destroy(previous);
    res.setHeader('Set-Cookie', sessionCookie(session.id, { secure: secureCookies }));
    res.json({ connection: session.target, user: session.user });
  } catch (err) {
    res.status(401).json(errorBody('LOGIN_FAILED', err));
  }
});

// The servers a login may choose from (REDISH_DASHBOARD_TARGETS), so the login page offers them.
app.get('/api/session/targets', (req, res) => {
  res.json(describeAllowList(allowList));
});

// The current session, for a reloaded page.
app.get('/api/session', (req, res) => {
  const session = sessions.get(readSessionId(req.headers.cookie));
  if (!session) return res.status(401).json(errorBody('SESSION_EXPIRED', 'Not logged in.'));
  res.json({ connection: session.target, user: session.user });
});

// Log out: close the session's connection and clear the cookie.
app.delete('/api/session', (req, res) => {
  const id = readSessionId(req.headers.cookie);
  if (id) sessions.destroy(id);
  res.setHeader('Set-Cookie', sessionCookie('', { secure: secureCookies, maxAgeSeconds: 0 }));
  res.status(204).end();
});

// External services (Grafana and the observability stack) shown on the Overview page. URLs are the
// browser-reachable, host-published addresses; credentials are local development defaults.
function externalService(id, name, envPrefix, defaultUrl, description, username, password) {
  const url = process.env[`${envPrefix}_URL`] ?? defaultUrl;
  if (!url) return null;
  return {
    id,
    name,
    url,
    description,
    username: process.env[`${envPrefix}_USERNAME`] ?? username,
    password: process.env[`${envPrefix}_PASSWORD`] ?? password,
  };
}

app.get('/api/observability/services', (req, res) => {
  const services = [
    externalService('grafana', 'Grafana', 'GRAFANA', 'http://localhost:3000', 'Dashboards (Redish folder): overview, commands, connections, expiration, runtime, dashboard backend', 'admin', 'admin'),
    externalService('prometheus', 'Prometheus', 'PROMETHEUS', 'http://localhost:9090', 'Metrics store and PromQL', null, null),
    externalService('tempo', 'Tempo', 'TEMPO', 'http://localhost:3200', 'Trace store API (browse traces from Grafana Explore)', null, null),
    externalService('loki', 'Loki', 'LOKI', 'http://localhost:3100', 'Log store API (browse logs from Grafana Explore)', null, null),
    externalService('redishMetrics', 'Redish metrics', 'REDISH_METRICS', 'http://localhost:9464/metrics', 'Redish server Prometheus scrape endpoint', null, null),
    externalService('dashboardMetrics', 'Dashboard metrics', 'DASHBOARD_METRICS', 'http://localhost:9465/metrics', 'Dashboard backend Prometheus scrape endpoint', null, null),
  ].filter((s) => s !== null && s.url !== '');
  res.json(services);
});

// Health check / ping
app.get('/api/ping', withRedis, async (req, res) => {
  try {
    const result = await req.redis.ping();
    res.json(result);
  } catch (err) {
    res.status(500).json(errorBody('SERVER_ERROR', err));
  }
});

// Server info
app.get('/api/info', withRedis, async (req, res) => {
  try {
    const section = req.query.section;
    const result = section ? await req.redis.info(section) : await req.redis.info();
    res.json(result);
  } catch (err) {
    res.status(500).json(errorBody('SERVER_ERROR', err));
  }
});

// Server stats
app.get('/api/stats', withRedis, async (req, res) => {
  try {
    const info = await req.redis.info();
    res.json({ info });
  } catch (err) {
    res.status(500).json(errorBody('SERVER_ERROR', err));
  }
});

// Database size
app.get('/api/database/size', withRedis, async (req, res) => {
  try {
    const size = await req.redis.dbsize();
    res.json({ size });
  } catch (err) {
    res.status(500).json(errorBody('SERVER_ERROR', err));
  }
});

// Select database
app.post('/api/database/select', withRedis, async (req, res) => {
  try {
    const { db } = req.body;
    await req.redis.select(db);
    res.json({ success: true });
  } catch (err) {
    res.status(500).json(errorBody('SERVER_ERROR', err));
  }
});

// Flush database
app.post('/api/database/flush', withRedis, async (req, res) => {
  try {
    await req.redis.flushdb();
    res.json({ success: true });
  } catch (err) {
    res.status(500).json(errorBody('SERVER_ERROR', err));
  }
});

// Get keys
app.get('/api/keys', withRedis, async (req, res) => {
  try {
    const pattern = req.query.pattern || '*';
    const cursor = req.query.cursor || '0';
    const count = parseInt(req.query.count) || 100;

    // Use SCAN for production safety
    const [newCursor, keys] = await req.redis.scan(cursor, 'MATCH', pattern, 'COUNT', count);
    res.json({ cursor: newCursor, keys });
  } catch (err) {
    res.status(500).json(errorBody('SERVER_ERROR', err));
  }
});

// Get key type
app.get('/api/keys/:key/type', withRedis, async (req, res) => {
  try {
    const type = await req.redis.type(req.params.key);
    res.json({ type });
  } catch (err) {
    res.status(500).json(errorBody('SERVER_ERROR', err));
  }
});

// Get key TTL
app.get('/api/keys/:key/ttl', withRedis, async (req, res) => {
  try {
    const ttl = await req.redis.ttl(req.params.key);
    res.json({ ttl });
  } catch (err) {
    res.status(500).json(errorBody('SERVER_ERROR', err));
  }
});

// Set key TTL
app.put('/api/keys/:key/ttl', withRedis, async (req, res) => {
  try {
    const { seconds } = req.body;
    await req.redis.expire(req.params.key, seconds);
    res.json({ success: true });
  } catch (err) {
    res.status(500).json(errorBody('SERVER_ERROR', err));
  }
});

// Remove key TTL
app.delete('/api/keys/:key/ttl', withRedis, async (req, res) => {
  try {
    await req.redis.persist(req.params.key);
    res.json({ success: true });
  } catch (err) {
    res.status(500).json(errorBody('SERVER_ERROR', err));
  }
});

// Delete key
app.delete('/api/keys/:key', withRedis, async (req, res) => {
  try {
    const deleted = await req.redis.del(req.params.key);
    res.json({ deleted });
  } catch (err) {
    res.status(500).json(errorBody('SERVER_ERROR', err));
  }
});

// Rename key
app.post('/api/keys/:key/rename', withRedis, async (req, res) => {
  try {
    const { newKey } = req.body;
    await req.redis.rename(req.params.key, newKey);
    res.json({ success: true });
  } catch (err) {
    res.status(500).json(errorBody('SERVER_ERROR', err));
  }
});

// String operations
app.get('/api/strings/:key', withRedis, async (req, res) => {
  try {
    const value = await req.redis.get(req.params.key);
    res.json(value);
  } catch (err) {
    res.status(500).json(errorBody('SERVER_ERROR', err));
  }
});

app.put('/api/strings/:key', withRedis, async (req, res) => {
  try {
    const { value, ttl } = req.body;
    if (ttl) {
      await req.redis.setex(req.params.key, ttl, value);
    } else {
      await req.redis.set(req.params.key, value);
    }
    res.json({ success: true });
  } catch (err) {
    res.status(500).json(errorBody('SERVER_ERROR', err));
  }
});

// Hash operations
app.get('/api/hashes/:key', withRedis, async (req, res) => {
  try {
    const value = await req.redis.hgetall(req.params.key);
    res.json(value);
  } catch (err) {
    res.status(500).json(errorBody('SERVER_ERROR', err));
  }
});

app.put('/api/hashes/:key', withRedis, async (req, res) => {
  try {
    const { field, value } = req.body;
    await req.redis.hset(req.params.key, field, value);
    res.json({ success: true });
  } catch (err) {
    res.status(500).json(errorBody('SERVER_ERROR', err));
  }
});

app.delete('/api/hashes/:key/:field', withRedis, async (req, res) => {
  try {
    const deleted = await req.redis.hdel(req.params.key, req.params.field);
    res.json({ deleted });
  } catch (err) {
    res.status(500).json(errorBody('SERVER_ERROR', err));
  }
});

// List operations
app.get('/api/lists/:key', withRedis, async (req, res) => {
  try {
    const start = parseInt(req.query.start) || 0;
    const stop = parseInt(req.query.stop) || -1;
    const value = await req.redis.lrange(req.params.key, start, stop);
    res.json(value);
  } catch (err) {
    res.status(500).json(errorBody('SERVER_ERROR', err));
  }
});

app.post('/api/lists/:key', withRedis, async (req, res) => {
  try {
    const { values, position } = req.body;
    let length;
    if (position === 'left') {
      length = await req.redis.lpush(req.params.key, ...values);
    } else {
      length = await req.redis.rpush(req.params.key, ...values);
    }
    res.json({ length });
  } catch (err) {
    res.status(500).json(errorBody('SERVER_ERROR', err));
  }
});

app.post('/api/lists/:key/pop', withRedis, async (req, res) => {
  try {
    const position = req.query.position || 'right';
    let value;
    if (position === 'left') {
      value = await req.redis.lpop(req.params.key);
    } else {
      value = await req.redis.rpop(req.params.key);
    }
    res.json(value);
  } catch (err) {
    res.status(500).json(errorBody('SERVER_ERROR', err));
  }
});

// Set operations
app.get('/api/sets/:key', withRedis, async (req, res) => {
  try {
    const members = await req.redis.smembers(req.params.key);
    res.json(members);
  } catch (err) {
    res.status(500).json(errorBody('SERVER_ERROR', err));
  }
});

app.post('/api/sets/:key', withRedis, async (req, res) => {
  try {
    const { members } = req.body;
    const added = await req.redis.sadd(req.params.key, ...members);
    res.json({ added });
  } catch (err) {
    res.status(500).json(errorBody('SERVER_ERROR', err));
  }
});

app.post('/api/sets/:key/remove', withRedis, async (req, res) => {
  try {
    const { members } = req.body;
    const removed = await req.redis.srem(req.params.key, ...members);
    res.json({ removed });
  } catch (err) {
    res.status(500).json(errorBody('SERVER_ERROR', err));
  }
});

// Sorted set operations
app.get('/api/zsets/:key', withRedis, async (req, res) => {
  try {
    const start = parseInt(req.query.start) || 0;
    const stop = parseInt(req.query.stop) || -1;
    const withScores = req.query.withScores !== 'false';

    let result;
    if (withScores) {
      result = await req.redis.zrange(req.params.key, start, stop, 'WITHSCORES');
      // Convert to array of {member, score} objects
      const formatted = [];
      for (let i = 0; i < result.length; i += 2) {
        formatted.push({ member: result[i], score: parseFloat(result[i + 1]) });
      }
      res.json(formatted);
    } else {
      result = await req.redis.zrange(req.params.key, start, stop);
      res.json(result);
    }
  } catch (err) {
    res.status(500).json(errorBody('SERVER_ERROR', err));
  }
});

app.post('/api/zsets/:key', withRedis, async (req, res) => {
  try {
    const { members } = req.body;
    // members is array of {member, score}
    const args = [];
    for (const m of members) {
      args.push(m.score, m.member);
    }
    const added = await req.redis.zadd(req.params.key, ...args);
    res.json({ added });
  } catch (err) {
    res.status(500).json(errorBody('SERVER_ERROR', err));
  }
});

app.post('/api/zsets/:key/remove', withRedis, async (req, res) => {
  try {
    const { members } = req.body;
    const removed = await req.redis.zrem(req.params.key, ...members);
    res.json({ removed });
  } catch (err) {
    res.status(500).json(errorBody('SERVER_ERROR', err));
  }
});

// Stream operations
app.get('/api/streams/:key', withRedis, async (req, res) => {
  try {
    const start = req.query.start || '-';
    const end = req.query.end || '+';
    const count = parseInt(req.query.count) || 100;

    const result = await req.redis.xrange(req.params.key, start, end, 'COUNT', count);
    // Format entries
    const entries = result.map(([id, fields]) => {
      const fieldObj = {};
      for (let i = 0; i < fields.length; i += 2) {
        fieldObj[fields[i]] = fields[i + 1];
      }
      return { id, fields: fieldObj };
    });
    res.json(entries);
  } catch (err) {
    res.status(500).json(errorBody('SERVER_ERROR', err));
  }
});

app.post('/api/streams/:key', withRedis, async (req, res) => {
  try {
    const { id = '*', fields } = req.body;
    const args = [];
    for (const [k, v] of Object.entries(fields)) {
      args.push(k, v);
    }
    const newId = await req.redis.xadd(req.params.key, id, ...args);
    res.json({ id: newId });
  } catch (err) {
    res.status(500).json(errorBody('SERVER_ERROR', err));
  }
});

app.get('/api/streams/:key/info', withRedis, async (req, res) => {
  try {
    const info = await req.redis.xinfo('STREAM', req.params.key);
    res.json(info);
  } catch (err) {
    res.status(500).json(errorBody('SERVER_ERROR', err));
  }
});

app.post('/api/streams/:key/delete', withRedis, async (req, res) => {
  try {
    const { ids } = req.body;
    const deleted = await req.redis.xdel(req.params.key, ...ids);
    res.json({ deleted });
  } catch (err) {
    res.status(500).json(errorBody('SERVER_ERROR', err));
  }
});

// JSON operations (RedisJSON)
app.get('/api/json/:key', withRedis, async (req, res) => {
  try {
    const path = req.query.path || '.';
    const result = await req.redis.call('JSON.GET', req.params.key, path);
    res.json(result ? JSON.parse(result) : null);
  } catch {
    // If JSON module not available, return null
    res.json(null);
  }
});

app.put('/api/json/:key', withRedis, async (req, res) => {
  try {
    const { path = '.', value } = req.body;
    await req.redis.call('JSON.SET', req.params.key, path, JSON.stringify(value));
    res.json({ success: true });
  } catch (err) {
    res.status(500).json(errorBody('SERVER_ERROR', err));
  }
});

app.delete('/api/json/:key', withRedis, async (req, res) => {
  try {
    const path = req.query.path || '.';
    await req.redis.call('JSON.DEL', req.params.key, path);
    res.json({ success: true });
  } catch (err) {
    res.status(500).json(errorBody('SERVER_ERROR', err));
  }
});

// Client list
app.get('/api/clients', withRedis, async (req, res) => {
  try {
    const [result, selfId] = await Promise.all([
      req.redis.client('LIST'),
      req.redis.client('ID').catch(() => null),
    ]);
    // Parse "id=1 addr=... name=..." lines into objects; `self` marks the dashboard's own connection.
    const clients = result.split('\n').filter(Boolean).map(line => {
      const client = {};
      line.trim().split(' ').forEach(pair => {
        const eq = pair.indexOf('=');
        if (eq > 0) client[pair.slice(0, eq)] = pair.slice(eq + 1);
      });
      client.self = selfId !== null && String(selfId) === client.id;
      return client;
    });
    res.json(clients);
  } catch (err) {
    res.status(500).json(errorBody('SERVER_ERROR', err));
  }
});

// Disconnect a client (CLIENT KILL ID). Needs @admin permission on the server.
app.post('/api/clients/:id/kill', withRedis, async (req, res) => {
  const id = String(req.params.id);
  if (!/^[1-9][0-9]*$/.test(id)) return res.status(400).json(errorBody('BAD_CLIENT_ID', 'Client id must be a positive integer.'));
  try {
    const selfId = await req.redis.client('ID').catch(() => null);
    if (selfId !== null && String(selfId) === id) {
      return res.status(400).json(errorBody('KILL_SELF', 'The dashboard will not disconnect its own connection.'));
    }
    const killed = await req.redis.call('CLIENT', 'KILL', 'ID', id);
    if (Number(killed) === 0) return res.status(404).json(errorBody('CLIENT_NOT_FOUND', 'No such client.'));
    res.json({ killed: Number(killed) });
  } catch (err) {
    res.status(500).json(errorBody('SERVER_ERROR', err));
  }
});

// Execute raw command
app.post('/api/command', withRedis, async (req, res) => {
  try {
    const { command } = req.body;

    // Parse command string into parts
    const parts = parseCommand(command);
    if (parts.length === 0) {
      return res.json(errorBody('EMPTY_COMMAND', 'Empty command'));
    }

    const cmd = parts[0].toLowerCase();
    const args = parts.slice(1);

    const result = await req.redis.call(cmd, ...args);
    res.json(result);
  } catch (err) {
    res.status(500).json(errorBody('SERVER_ERROR', err));
  }
});

function parseCommand(command) {
  const parts = [];
  let current = '';
  let inQuote = false;
  let quoteChar = '';

  for (const c of command) {
    if (inQuote) {
      if (c === quoteChar) {
        inQuote = false;
      } else {
        current += c;
      }
    } else {
      if (c === '"' || c === "'") {
        inQuote = true;
        quoteChar = c;
      } else if (/\s/.test(c)) {
        if (current) {
          parts.push(current);
          current = '';
        }
      } else {
        current += c;
      }
    }
  }

  if (current) {
    parts.push(current);
  }

  return parts;
}

// Clean up connections and flush telemetry on exit
async function shutdown() {
  console.log('\nShutting down...');
  sessions.closeAll();
  await telemetry.shutdown();
  process.exit(0);
}

process.on('SIGINT', shutdown);
process.on('SIGTERM', shutdown);

// Serve index.html for client-side routing (SPA fallback)
if (existsSync(distPath)) {
  app.get('*', (req, res) => {
    res.sendFile(join(distPath, 'index.html'));
  });
}

app.listen(PORT, '0.0.0.0', () => {
  console.log(`Redish Dashboard server running on http://0.0.0.0:${PORT}`);
});
