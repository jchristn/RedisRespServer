import { useState, useEffect } from 'react';
import { useNavigate } from 'react-router-dom';
import { useApp } from '../context/AppContext';
import { allowedTargets } from '../utils/api';
import './Login.css';

export default function Login() {
  const navigate = useNavigate();
  const { connect, isConnecting, error, theme, toggleTheme, redisConnection: savedConnection } = useApp();
  const [connection, setConnection] = useState(savedConnection || 'localhost:6379');
  // The servers the backend allows. A fixed list is offered as a dropdown, so the address never has to be guessed.
  const [targets, setTargets] = useState(null);

  useEffect(() => {
    allowedTargets().then((allowed) => {
      if (!allowed || allowed.any || allowed.targets.length === 0) return;
      setTargets(allowed.targets);
      setConnection((current) => (allowed.targets.includes(current) ? current : allowed.targets[0]));
    });
  }, []);
  const [username, setUsername] = useState('');
  const [password, setPassword] = useState('');

  const handleSubmit = async (e) => {
    e.preventDefault();
    if (!connection.trim()) return;

    const success = await connect(connection.trim(), username.trim(), password);
    setPassword('');
    if (success) {
      navigate('/overview');
    }
  };

  return (
    <div className="login-container">
      <div className="login-header">
        <button
          className="btn-icon theme-toggle"
          onClick={toggleTheme}
          title={theme === 'light' ? 'Switch to dark mode' : 'Switch to light mode'}
        >
          {theme === 'light' ? '🌙' : '☀️'}
        </button>
      </div>

      <div className="login-card">
        <div className="login-logo">
          <span className="logo-icon">R</span>
          <h1 className="logo-text">Redish Dashboard</h1>
        </div>

        <p className="login-description">
          Connect to your Redis or Redish server to manage keys, monitor performance, and execute commands.
        </p>

        <form onSubmit={handleSubmit} className="login-form">
          <div className="form-group">
            <label htmlFor="connection" className="form-label">Server</label>
            {targets ? (
              <select
                id="connection"
                className="input"
                value={connection}
                onChange={(e) => setConnection(e.target.value)}
              >
                {targets.map((target) => (
                  <option key={target} value={target}>{target}</option>
                ))}
              </select>
            ) : (
              <input
                type="text"
                id="connection"
                className="input"
                placeholder="localhost:6379"
                value={connection}
                onChange={(e) => setConnection(e.target.value)}
                required
                autoFocus
              />
            )}
          </div>

          <div className="form-group">
            <label htmlFor="username" className="form-label">Username (optional)</label>
            <input
              type="text"
              id="username"
              className="input"
              placeholder="default"
              autoComplete="username"
              value={username}
              onChange={(e) => setUsername(e.target.value)}
            />
          </div>

          <div className="form-group">
            <label htmlFor="password" className="form-label">Password (optional)</label>
            <input
              type="password"
              id="password"
              className="input"
              autoComplete="current-password"
              value={password}
              onChange={(e) => setPassword(e.target.value)}
            />
            <p className="form-hint">Leave both empty unless the server requires authentication.</p>
          </div>

          {error && (
            <div className="login-error">
              {error}
            </div>
          )}

          <button
            type="submit"
            className="btn btn-primary login-btn"
            disabled={isConnecting || !connection.trim()}
          >
            {isConnecting ? (
              <>
                <span className="loading-spinner"></span>
                Connecting...
              </>
            ) : (
              'Connect'
            )}
          </button>
        </form>

        <div className="login-footer">
          <p className="login-footer-text">
            Need help? Check the{' '}
            <a href="https://redis.io/docs/" target="_blank" rel="noopener noreferrer">
              Redis documentation
            </a>
          </p>
        </div>
      </div>

      <div className="login-features">
        <div className="feature">
          <span className="feature-icon">🔑</span>
          <span className="feature-text">Browse & manage keys</span>
        </div>
        <div className="feature">
          <span className="feature-icon">📊</span>
          <span className="feature-text">Monitor performance</span>
        </div>
        <div className="feature">
          <span className="feature-icon">💻</span>
          <span className="feature-text">Execute commands</span>
        </div>
        <div className="feature">
          <span className="feature-icon">👥</span>
          <span className="feature-text">View connections</span>
        </div>
      </div>
    </div>
  );
}
