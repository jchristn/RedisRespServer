import { createContext, useContext, useState, useEffect, useMemo, useCallback } from 'react';
import { RedisApi, ApiError, login, logout, currentSession } from '../utils/api';

const AppContext = createContext(null);

// Only the last server address and preferences are kept in localStorage; credentials live in the backend session.
const STORAGE_KEYS = {
  REDIS_CONNECTION: 'redish_connection',
  THEME: 'redish_theme',
};

export function AppProvider({ children }) {
  const [redisConnection, setRedisConnection] = useState(() =>
    localStorage.getItem(STORAGE_KEYS.REDIS_CONNECTION) || ''
  );
  const [user, setUser] = useState(null);
  const [theme, setTheme] = useState(() =>
    localStorage.getItem(STORAGE_KEYS.THEME) || 'dark'
  );
  const [selectedDb, setSelectedDb] = useState(0);
  const [isConnected, setIsConnected] = useState(false);
  const [isConnecting, setIsConnecting] = useState(true);
  // An ApiError (or null). Kept as an object, not text, so it re-renders in the current language.
  const [error, setError] = useState(null);
  const [serverInfo, setServerInfo] = useState(null);

  // A session that expires (idle timeout, backend restart) returns the UI to the login page.
  const handleExpired = useCallback(() => {
    setIsConnected(false);
    setUser(null);
    setServerInfo(null);
    setSelectedDb(0);
    setError(new ApiError('SESSION_EXPIRED'));
  }, []);

  const api = useMemo(() => (isConnected ? new RedisApi(handleExpired) : null), [isConnected, handleExpired]);

  // Apply theme to document
  useEffect(() => {
    document.documentElement.setAttribute('data-theme', theme);
    localStorage.setItem(STORAGE_KEYS.THEME, theme);
  }, [theme]);

  // Resume the session on load when the cookie is still valid.
  useEffect(() => {
    let cancelled = false;
    (async () => {
      const session = await currentSession();
      if (cancelled) return;
      if (session) {
        await startSession(session);
      }
      setIsConnecting(false);
    })();
    return () => { cancelled = true; };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  const toggleTheme = () => {
    setTheme(prev => prev === 'light' ? 'dark' : 'light');
  };

  const startSession = async (session) => {
    setRedisConnection(session.connection);
    setUser(session.user);
    localStorage.setItem(STORAGE_KEYS.REDIS_CONNECTION, session.connection);
    setSelectedDb(0);
    setIsConnected(true);
    try {
      setServerInfo(await new RedisApi(handleExpired).getInfo());
    } catch {
      // Server info is optional (the user may not be allowed to run INFO)
    }
  };

  const connect = async (connection, username, password) => {
    setIsConnecting(true);
    setError(null);
    try {
      const session = await login(connection, username, password);
      await startSession(session);
      return true;
    } catch (err) {
      setError(err);
      setIsConnected(false);
      return false;
    } finally {
      setIsConnecting(false);
    }
  };

  const disconnect = async () => {
    await logout();
    setIsConnected(false);
    setUser(null);
    setServerInfo(null);
    setSelectedDb(0);
  };

  const selectDatabase = async (db) => {
    if (!api) return;
    try {
      await api.selectDatabase(db);
      setSelectedDb(db);
    } catch (err) {
      setError(err);
    }
  };

  const refreshServerInfo = async () => {
    if (!api) return;
    try {
      const info = await api.getInfo();
      setServerInfo(info);
    } catch (err) {
      console.error('Failed to refresh server info:', err);
    }
  };

  const value = {
    // State
    serverUrl: redisConnection, // Keep for backward compatibility
    redisConnection,
    user,
    theme,
    isConnected,
    isConnecting,
    error,
    api,
    serverInfo,
    selectedDb,

    // Actions
    toggleTheme,
    connect,
    disconnect,
    setError,
    selectDatabase,
    refreshServerInfo,
  };

  return (
    <AppContext.Provider value={value}>
      {children}
    </AppContext.Provider>
  );
}

export function useApp() {
  const context = useContext(AppContext);
  if (!context) {
    throw new Error('useApp must be used within an AppProvider');
  }
  return context;
}

export default AppContext;
