import { NavLink } from 'react-router-dom';
import { useLocale } from '../i18n';
import Icon from './Icon';
import './Sidebar.css';

/* global __APP_VERSION__ */

export const NAV_ITEMS = [
  { path: '/overview', icon: 'overview', key: 'overview' },
  { path: '/databases', icon: 'database', key: 'databases' },
  { path: '/keys', icon: 'key', key: 'keys' },
  { path: '/clients', icon: 'users', key: 'clients' },
  { path: '/console', icon: 'terminal', key: 'console' },
];

export default function Sidebar() {
  const { t } = useLocale();

  return (
    <aside className="sidebar" aria-label={t('nav.label')}>
      <nav className="sidebar-nav">
        {NAV_ITEMS.map((item) => (
          <NavLink
            key={item.path}
            to={item.path}
            className={({ isActive }) => `sidebar-link ${isActive ? 'active' : ''}`}
            data-tip={t(`nav.${item.key}Tooltip`)}
          >
            <Icon name={item.icon} size={16} />
            <span className="sidebar-label">{t(`nav.${item.key}`)}</span>
          </NavLink>
        ))}
      </nav>

      <div className="sidebar-footer">
        <a
          className="sidebar-link"
          href="https://redis.io/docs/latest/commands/"
          target="_blank"
          rel="noopener noreferrer"
          data-tip={t('nav.docsTooltip')}
        >
          <Icon name="book" size={15} />
          <span className="sidebar-label">{t('nav.docs')}</span>
          <Icon name="external" size={12} className="icon-flip-rtl" />
        </a>
        <div className="sidebar-version" dir="ltr">v{__APP_VERSION__}</div>
      </div>
    </aside>
  );
}
