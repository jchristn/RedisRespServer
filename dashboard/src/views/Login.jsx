import { useState, useEffect } from 'react';
import { useNavigate } from 'react-router-dom';
import { useApp } from '../context/AppContext';
import { useLocale } from '../i18n';
import { errorText } from '../i18n/errors';
import { allowedTargets } from '../utils/api';
import { UtilityIcons } from '../components/Topbar';
import Icon from '../components/Icon';
import './Login.css';

const FEATURES = [
  { icon: 'key', key: 'featureKeys' },
  { icon: 'overview', key: 'featureMonitor' },
  { icon: 'terminal', key: 'featureConsole' },
  { icon: 'users', key: 'featureClients' },
];

export default function Login() {
  const navigate = useNavigate();
  const { t } = useLocale();
  const { connect, isConnecting, error, redisConnection: savedConnection } = useApp();
  const [connection, setConnection] = useState(savedConnection || 'localhost:6379');
  // The servers the backend allows. A fixed list is offered as a dropdown, so the address never has to be guessed.
  const [targets, setTargets] = useState(null);
  const [username, setUsername] = useState('');
  const [password, setPassword] = useState('');

  useEffect(() => {
    allowedTargets().then((allowed) => {
      if (!allowed || allowed.any || allowed.targets.length === 0) return;
      setTargets(allowed.targets);
      setConnection((current) => (allowed.targets.includes(current) ? current : allowed.targets[0]));
    });
  }, []);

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
        <UtilityIcons showLogout={false} />
      </div>

      <div className="login-card">
        <div className="login-logo">
          <span className="logo-icon" aria-hidden="true">R</span>
          <h1 className="logo-text">{t('app.name')}</h1>
        </div>

        <p className="login-description">{t('login.description')}</p>

        <form onSubmit={handleSubmit} className="login-form">
          <div className="form-group">
            <label htmlFor="connection" className="form-label">{t('login.server')}</label>
            {targets ? (
              <select
                id="connection"
                className="input mono"
                value={connection}
                onChange={(e) => setConnection(e.target.value)}
                data-tip={t('login.serverSelectTooltip')}
                dir="ltr"
              >
                {targets.map((target) => (
                  <option key={target} value={target}>{target}</option>
                ))}
              </select>
            ) : (
              <input
                type="text"
                id="connection"
                className="input mono"
                placeholder={t('login.serverPlaceholder')}
                value={connection}
                onChange={(e) => setConnection(e.target.value)}
                data-tip={t('login.serverTooltip')}
                required
                autoFocus
                dir="ltr"
              />
            )}
          </div>

          <div className="form-group">
            <label htmlFor="username" className="form-label">{t('login.username')}</label>
            <input
              type="text"
              id="username"
              className="input"
              placeholder={t('login.usernamePlaceholder')}
              autoComplete="username"
              value={username}
              onChange={(e) => setUsername(e.target.value)}
              data-tip={t('login.usernameTooltip')}
              dir="ltr"
            />
          </div>

          <div className="form-group">
            <label htmlFor="password" className="form-label">{t('login.password')}</label>
            <input
              type="password"
              id="password"
              className="input"
              autoComplete="current-password"
              value={password}
              onChange={(e) => setPassword(e.target.value)}
              data-tip={t('login.passwordTooltip')}
              aria-describedby="login-hint"
            />
            <p className="form-hint" id="login-hint">{t('login.hint')}</p>
          </div>

          {error && <div className="login-error" role="alert">{errorText(t, error)}</div>}

          <button
            type="submit"
            className="btn btn-primary login-btn"
            disabled={isConnecting || !connection.trim()}
            data-tip={t('login.connectTooltip')}
          >
            {isConnecting ? (
              <>
                <span className="loading-spinner"></span>
                {t('common.connecting')}
              </>
            ) : (
              t('login.connect')
            )}
          </button>
        </form>

        <div className="login-footer">
          <p className="login-footer-text">
            <a href="https://redis.io/docs/latest/commands/" target="_blank" rel="noopener noreferrer" data-tip={t('nav.docsTooltip')}>
              {t('login.docs')}
            </a>
          </p>
        </div>
      </div>

      <div className="login-features">
        {FEATURES.map((f) => (
          <div className="feature" key={f.key}>
            <Icon name={f.icon} size={16} className="feature-icon" />
            <span className="feature-text">{t(`login.${f.key}`)}</span>
          </div>
        ))}
      </div>
    </div>
  );
}
