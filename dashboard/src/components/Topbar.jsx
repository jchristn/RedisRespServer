import { useApp } from '../context/AppContext';
import { useLocale } from '../i18n';
import IconButton from './IconButton';
import LanguageSelector from './LanguageSelector';
import './Topbar.css';

export const GITHUB_URL = 'https://github.com/jchristn/redisrespserver';
export const DISCORD_URL = 'https://discord.gg/tRAN8HgvK5';

// Shell header: product and connection context on the start side, utility icons on the end side.
export function UtilityIcons({ showLogout }) {
  const { theme, toggleTheme, disconnect } = useApp();
  const { t } = useLocale();
  return (
    <div className="topbar-actions">
      <LanguageSelector />
      <IconButton
        icon={theme === 'dark' ? 'sun' : 'moon'}
        label={theme === 'dark' ? t('shell.themeLight') : t('shell.themeDark')}
        onClick={toggleTheme}
      />
      <IconButton icon="github" label={t('shell.github')} href={GITHUB_URL} />
      <IconButton icon="discord" label={t('shell.discord')} href={DISCORD_URL} />
      {showLogout && <IconButton icon="logout" label={t('shell.logout')} onClick={disconnect} className="icon-flip-rtl" />}
    </div>
  );
}

export default function Topbar() {
  const { redisConnection, user, isConnected, selectedDb } = useApp();
  const { t } = useLocale();
  const identity = user ? `${user}@${redisConnection}` : redisConnection;

  return (
    <header className="topbar">
      <div className="topbar-brand">
        <span className="topbar-logo" aria-hidden="true">R</span>
        <span className="topbar-title">{t('app.name')}</span>
        {isConnected && (
          <div className="topbar-context">
            <span className="topbar-server" data-tip={t('shell.connectedTo', { server: identity })}>
              <span className="server-indicator" aria-hidden="true"></span>
              <span className="topbar-server-text">{identity}</span>
            </span>
            <span className="server-db" data-tip={t('shell.selectedDbTooltip', { db: selectedDb })}>
              {t('common.dbName', { db: selectedDb })}
            </span>
            {!user && <span className="role-chip" data-tip={t('shell.defaultUserTooltip')}>{t('shell.defaultUser')}</span>}
          </div>
        )}
      </div>
      <UtilityIcons showLogout={isConnected} />
    </header>
  );
}
