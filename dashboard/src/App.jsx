import { useEffect } from 'react';
import { Routes, Route, Navigate, useLocation } from 'react-router-dom';
import { useApp } from './context/AppContext';
import { useLocale } from './i18n';
import ErrorBoundary from './components/ErrorBoundary';
import TooltipLayer from './components/Tooltip';
import Login from './views/Login';
import Dashboard from './views/Dashboard';
import Overview from './views/Overview';
import Databases from './views/Databases';
import Keys from './views/Keys';
import Clients from './views/Clients';
import Console from './views/Console';

const ROUTE_TITLES = {
  '/overview': 'nav.overview',
  '/databases': 'nav.databases',
  '/keys': 'nav.keys',
  '/clients': 'nav.clients',
  '/console': 'nav.console',
};

// document.title follows the route and the language.
function DocumentTitle() {
  const { t } = useLocale();
  const { pathname } = useLocation();
  useEffect(() => {
    const key = ROUTE_TITLES[pathname];
    document.title = key ? t('app.pageTitle', { page: t(key) }) : t('app.title');
  }, [t, pathname]);
  return null;
}

export default function App() {
  const { isConnected } = useApp();

  return (
    <ErrorBoundary>
      <DocumentTitle />
      <TooltipLayer />
      <Routes>
        <Route
          path="/"
          element={isConnected ? <Navigate to="/overview" replace /> : <Login />}
        />
        <Route path="/" element={<Dashboard />}>
          <Route path="overview" element={<ErrorBoundary><Overview /></ErrorBoundary>} />
          <Route path="databases" element={<ErrorBoundary><Databases /></ErrorBoundary>} />
          <Route path="keys" element={<ErrorBoundary><Keys /></ErrorBoundary>} />
          <Route path="clients" element={<ErrorBoundary><Clients /></ErrorBoundary>} />
          <Route path="console" element={<ErrorBoundary><Console /></ErrorBoundary>} />
        </Route>
        <Route path="*" element={<Navigate to="/" replace />} />
      </Routes>
    </ErrorBoundary>
  );
}
