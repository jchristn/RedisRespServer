import { useState, useEffect, useCallback } from 'react';
import { useNavigate } from 'react-router-dom';
import { useApp } from '../context/AppContext';
import { useLocale } from '../i18n';
import { errorText } from '../i18n/errors';
import { formatNumber } from '../i18n/format';
import ConfirmDialog from '../components/ConfirmDialog';
import IconButton from '../components/IconButton';
import PageHeader from '../components/PageHeader';
import Icon from '../components/Icon';
import './Databases.css';

// Keyspace lines look like db0:keys=123,expires=45,avg_ttl=6789
export function parseKeyspace(info) {
  const result = {};
  const text = typeof info === 'string' ? info : '';
  for (const match of text.matchAll(/db(\d+):keys=(\d+)(?:,expires=(\d+))?/g)) {
    result[Number(match[1])] = { keys: Number(match[2]) || 0, expires: Number(match[3]) || 0 };
  }
  return result;
}

export default function Databases() {
  const { api, selectedDb, selectDatabase } = useApp();
  const { t, intlLocale } = useLocale();
  const navigate = useNavigate();
  const [databases, setDatabases] = useState([]);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState(null);
  const [dbCount, setDbCount] = useState(16);
  const [pendingFlush, setPendingFlush] = useState(null);
  const [notice, setNotice] = useState(null);

  const loadDatabases = useCallback(async () => {
    if (!api) return;
    setLoading(true);
    setError(null);

    try {
      let configured = 16;
      try {
        const config = await api.executeCommand('CONFIG GET databases');
        if (Array.isArray(config) && config.length >= 2) configured = parseInt(config[1], 10) || 16;
      } catch {
        // CONFIG may be refused; Redis and Redish both default to 16
      }
      setDbCount(configured);

      const keyspace = parseKeyspace(await api.getInfo('keyspace').catch(() => ''));
      const list = [];
      for (let i = 0; i < configured; i++) {
        list.push({ index: i, keys: keyspace[i]?.keys || 0, expires: keyspace[i]?.expires || 0 });
      }
      setDatabases(list);
    } catch (err) {
      setError(err);
    } finally {
      setLoading(false);
    }
  }, [api]);

  useEffect(() => {
    loadDatabases();
  }, [loadDatabases]);

  const browse = async (index) => {
    await selectDatabase(index);
    navigate('/keys');
  };

  const flush = async () => {
    const index = pendingFlush;
    try {
      await api.selectDatabase(index);
      await api.flushDatabase();
      await api.selectDatabase(selectedDb);
      setNotice({ kind: 'success', text: t('databases.flushed', { db: index }) });
      loadDatabases();
    } catch (err) {
      setNotice({ kind: 'error', text: t('databases.flushFailed', { error: errorText(t, err) }) });
    }
    setPendingFlush(null);
  };

  const n = (v) => formatNumber(intlLocale, v);
  const totalKeys = databases.reduce((sum, db) => sum + db.keys, 0);
  const used = databases.filter((db) => db.keys > 0).length;

  if (loading && databases.length === 0) {
    return <div className="loading" role="status"><div className="loading-spinner"></div><span>{t('databases.loading')}</span></div>;
  }

  if (error) {
    return (
      <div className="empty-state">
        <Icon name="warning" size={32} className="empty-state-icon" />
        <h3 className="empty-state-title">{t('common.loadFailed')}</h3>
        <p className="empty-state-description">{errorText(t, error)}</p>
        <button className="btn btn-primary mt-4" onClick={loadDatabases} data-tip={t('common.retryTooltip')}>{t('common.retry')}</button>
      </div>
    );
  }

  return (
    <div className="databases-view">
      <PageHeader title={t('databases.title')} subtitle={t('databases.subtitle', { max: dbCount - 1 })}>
        <IconButton icon="refresh" label={t('common.refresh')} onClick={loadDatabases} spin={loading} />
      </PageHeader>

      {notice && (
        <div className={`notice notice-${notice.kind}`} role="status">
          <span>{notice.text}</span>
          <IconButton icon="close" size={14} label={t('common.dismiss')} onClick={() => setNotice(null)} />
        </div>
      )}

      <div className="metric-grid databases-summary">
        <div className="metric-card" data-tip={t('databases.configuredTooltip')}>
          <div className="metric-label">{t('databases.configured')}</div>
          <div className="metric-value">{n(dbCount)}</div>
        </div>
        <div className="metric-card" data-tip={t('databases.inUseTooltip')}>
          <div className="metric-label">{t('databases.inUse')}</div>
          <div className="metric-value">{n(used)}</div>
        </div>
        <div className="metric-card" data-tip={t('databases.totalKeysTooltip')}>
          <div className="metric-label">{t('databases.totalKeys')}</div>
          <div className="metric-value">{n(totalKeys)}</div>
        </div>
      </div>

      <div className="databases-grid">
        {databases.map((db) => (
          <div key={db.index} className={`database-card ${selectedDb === db.index ? 'selected' : ''} ${db.keys > 0 ? 'has-data' : ''}`}>
            <div className="database-header">
              <span className="database-name">{t('common.dbName', { db: db.index })}</span>
              {selectedDb === db.index && (
                <span className="database-badge" data-tip={t('databases.currentTooltip')}>{t('databases.current')}</span>
              )}
            </div>

            <div className="database-stats">
              <div className="database-stat" data-tip={t('databases.keysTooltip')}>
                <span className="stat-value">{n(db.keys)}</span>
                <span className="stat-label">{t('databases.keysLabel', { count: db.keys })}</span>
              </div>
              {db.expires > 0 && (
                <div className="database-stat" data-tip={t('databases.expiringTooltip')}>
                  <span className="stat-value">{n(db.expires)}</span>
                  <span className="stat-label">{t('databases.expiringLabel', { count: db.expires })}</span>
                </div>
              )}
            </div>

            <div className="database-actions">
              {selectedDb !== db.index ? (
                <button className="btn btn-secondary btn-sm" onClick={() => selectDatabase(db.index)} data-tip={t('databases.selectTooltip', { db: db.index })}>
                  {t('databases.select')}
                </button>
              ) : (
                <span />
              )}
              <IconButton icon="key" size={16} label={t('databases.browseTooltip', { db: db.index })} onClick={() => browse(db.index)} />
              {db.keys > 0 && (
                <IconButton icon="eraser" size={16} danger label={t('databases.flushTooltip', { db: db.index })} onClick={() => setPendingFlush(db.index)} />
              )}
            </div>
          </div>
        ))}
      </div>

      <ConfirmDialog
        isOpen={pendingFlush !== null}
        title={t('databases.flushTitle', { db: pendingFlush ?? 0 })}
        message={t('databases.flushMessage', {
          db: pendingFlush ?? 0,
          count: databases[pendingFlush]?.keys || 0,
          formatted: n(databases[pendingFlush]?.keys || 0),
        })}
        confirmLabel={t('databases.flushConfirm')}
        onConfirm={flush}
        onClose={() => setPendingFlush(null)}
      />
    </div>
  );
}
