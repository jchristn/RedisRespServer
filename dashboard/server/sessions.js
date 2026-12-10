// Browser sessions for the dashboard backend. Each login gets its own Redis connection, authenticated with the
// user's credentials, and a random 256-bit session id carried in an HttpOnly, SameSite=Strict cookie. Credentials
// never reach the browser's storage, request headers, logs, or telemetry.
import { randomBytes } from 'node:crypto';

export const SESSION_COOKIE = 'redish_session';
export const DEFAULT_IDLE_MS = 30 * 60 * 1000;
export const DEFAULT_TARGETS = 'localhost:6379,127.0.0.1:6379';

// Parses "host:port", "host", or "redis://[user[:password]@]host[:port]" into { host, port }. Credentials in a URL
// are ignored: they belong in the login form.
export function parseTarget(connection) {
  if (typeof connection !== 'string' || connection.trim() === '') {
    throw new Error('Enter a server as host:port');
  }

  const text = connection.trim();
  let host;
  let port = 6379;
  if (text.startsWith('redis://') || text.startsWith('rediss://')) {
    const url = new URL(text);
    host = url.hostname;
    if (url.port) port = Number.parseInt(url.port, 10);
  } else {
    const separator = text.lastIndexOf(':');
    if (separator > 0) {
      host = text.slice(0, separator);
      port = Number.parseInt(text.slice(separator + 1), 10);
    } else {
      host = text;
    }
  }

  if (host.startsWith('[') && host.endsWith(']')) host = host.slice(1, -1);
  if (!host || !Number.isInteger(port) || port < 1 || port > 65535) {
    throw new Error('Enter a server as host:port');
  }

  return { host: host.toLowerCase(), port };
}

// The allow list from REDISH_DASHBOARD_TARGETS: comma-separated host:port entries, or "*" for any server.
export function parseAllowList(value) {
  const text = value === undefined || value === null ? DEFAULT_TARGETS : String(value);
  const entries = text.split(',').map((entry) => entry.trim()).filter((entry) => entry !== '');
  if (entries.includes('*')) return { any: true, targets: new Set() };
  return { any: false, targets: new Set(entries.map((entry) => formatTarget(parseTarget(entry)))) };
}

export function formatTarget(target) {
  return target.host.includes(':') ? `[${target.host}]:${target.port}` : `${target.host}:${target.port}`;
}

// What the login page may offer: a fixed list of servers, or free entry when any server is allowed.
export function describeAllowList(allowList) {
  return { any: allowList.any, targets: [...allowList.targets] };
}

export function isTargetAllowed(target, allowList) {
  return allowList.any || allowList.targets.has(formatTarget(target));
}

// Removes credentials from text before it is logged or returned: user:password@ in URLs, and AUTH arguments.
export function redact(text) {
  if (text === undefined || text === null) return text;
  return String(text)
    .replace(/(rediss?:\/\/)[^@/\s]*@/gi, '$1***@')
    .replace(/\b(AUTH)\s+\S+(\s+\S+)?/gi, '$1 ***');
}

// The Set-Cookie value for a session id; maxAgeSeconds 0 clears the cookie.
export function sessionCookie(id, { secure = false, maxAgeSeconds = null } = {}) {
  const parts = [`${SESSION_COOKIE}=${id}`, 'Path=/', 'HttpOnly', 'SameSite=Strict'];
  if (secure) parts.push('Secure');
  if (maxAgeSeconds !== null) parts.push(`Max-Age=${maxAgeSeconds}`);
  return parts.join('; ');
}

export function readSessionId(cookieHeader) {
  if (typeof cookieHeader !== 'string') return null;
  for (const part of cookieHeader.split(';')) {
    const [name, ...rest] = part.trim().split('=');
    if (name === SESSION_COOKIE) {
      const value = rest.join('=');
      return /^[0-9a-f]{64}$/.test(value) ? value : null;
    }
  }
  return null;
}

// createClient({ host, port, username, password }) returns a connected client or rejects with the server's error.
// The client must offer quit() or disconnect().
export function createSessionStore({ createClient, idleMs = DEFAULT_IDLE_MS, now = () => Date.now() }) {
  const sessions = new Map();

  function close(session) {
    try {
      const done = session.client.quit ? session.client.quit() : session.client.disconnect();
      if (done && typeof done.catch === 'function') done.catch(() => session.client.disconnect?.());
    } catch {
      try { session.client.disconnect?.(); } catch { /* ignore */ }
    }
  }

  async function create({ target, username, password }) {
    const client = await createClient({
      host: target.host,
      port: target.port,
      username: username || undefined,
      password: password || undefined,
    });

    const id = randomBytes(32).toString('hex');
    sessions.set(id, {
      id,
      client,
      target: formatTarget(target),
      user: username || 'default',
      lastUsed: now(),
    });
    return sessions.get(id);
  }

  // Returns the live session and refreshes its idle timer, or null when unknown or idle too long.
  function get(id) {
    if (!id) return null;
    const session = sessions.get(id);
    if (!session) return null;
    if (now() - session.lastUsed > idleMs) {
      destroy(id);
      return null;
    }
    session.lastUsed = now();
    return session;
  }

  function destroy(id) {
    const session = sessions.get(id);
    if (!session) return false;
    sessions.delete(id);
    close(session);
    return true;
  }

  // Closes sessions idle longer than the timeout; returns how many were closed.
  function sweep() {
    let closed = 0;
    for (const session of [...sessions.values()]) {
      if (now() - session.lastUsed > idleMs) {
        destroy(session.id);
        closed++;
      }
    }
    return closed;
  }

  function closeAll() {
    for (const id of [...sessions.keys()]) destroy(id);
  }

  return { create, get, destroy, sweep, closeAll, get size() { return sessions.size; } };
}
