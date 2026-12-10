import { useState, useEffect, useCallback } from 'react';
import { useNavigate } from 'react-router-dom';
import { useApp } from '../context/AppContext';
import { useLocale } from '../i18n';
import { errorText } from '../i18n/errors';
import { formatBytes, formatDuration, formatNumber, formatPercent, formatTime } from '../i18n/format';
import { parseRedisInfo } from '../utils/api';
import ExternalServicesCard from '../components/ExternalServicesCard';
import CopyableText from '../components/CopyableText';
import IconButton from '../components/IconButton';
import PageHeader from '../components/PageHeader';
import Icon from '../components/Icon';
import './Overview.css';

const num = (v) => (v === undefined || v === null || v === '' ? null : Number(v));

export default function Overview() {
  const { api } = useApp();
  const { t, intlLocale } = useLocale();
  const navigate = useNavigate();
  const [info, setInfo] = useState(null);
  const [raw, setRaw] = useState('');
  const [loading, setLoading] = useState(true);
  const [refreshing, setRefreshing] = useState(false);
  const [error, setError] = useState(null);
  const [updatedAt, setUpdatedAt] = useState(null);

  const loadData = useCallback(async () => {
    if (!api) return;
    setRefreshing(true);
    try {
      const data = await api.getInfo();
      const text = typeof data === 'string' ? data : '';
      setRaw(text);
      setInfo(typeof data === 'string' ? parseRedisInfo(data) : data);
      setUpdatedAt(new Date());
      setError(null);
    } catch (err) {
      setError(err);
    } finally {
      setLoading(false);
      setRefreshing(false);
    }
  }, [api]);

  useEffect(() => {
    loadData();
    const interval = setInterval(loadData, 5000);
    return () => clearInterval(interval);
  }, [loadData]);

  const na = t('common.notAvailable');
  const n = (v) => formatNumber(intlLocale, num(v)) ?? na;
  const bytes = (v) => formatBytes(intlLocale, num(v)) ?? na;

  if (loading) {
    return (
      <div className="loading" role="status">
        <div className="loading-spinner"></div>
        <span>{t('overview.loading')}</span>
      </div>
    );
  }

  if (error && !info) {
    return (
      <div className="empty-state">
        <Icon name="warning" size={32} className="empty-state-icon" />
        <h3 className="empty-state-title">{t('common.loadFailed')}</h3>
        <p className="empty-state-description">{errorText(t, error)}</p>
        <button className="btn btn-primary mt-4" onClick={loadData} data-tip={t('common.retryTooltip')}>
          {t('common.retry')}
        </button>
      </div>
    );
  }

  const server = info?.server || {};
  const memory = info?.memory || {};
  const clients = info?.clients || {};
  const stats = info?.stats || {};
  const keyspace = info?.keyspace || {};
  const cpu = info?.cpu || {};
  const persistence = info?.persistence || {};

  const isRedish = server.redish_version !== undefined;
  const mode = persistence.redish_storage_mode; // 'ram' | 'sqlite' | undefined (not Redish)
  const totalKeys = Object.values(keyspace).reduce((sum, v) => {
    const m = /keys=(\d+)/.exec(String(v));
    return sum + (m ? Number(m[1]) : 0);
  }, 0);

  const modeLabel = mode === 'sqlite' ? t('storage.modeSqlite') : mode === 'ram' ? t('storage.modeRam') : t('storage.modeUnknown');
  const modeSub = mode === 'sqlite'
    ? t('storage.modeSqliteSub', { size: bytes(persistence.redish_sqlite_file_bytes) })
    : mode === 'ram' ? t('storage.modeRamSub') : t('storage.modeUnknownSub');

  return (
    <div className="overview">
      <PageHeader title={t('overview.title')} subtitle={t('overview.subtitle')}>
        {updatedAt && (
          <span className="updated-at" data-tip={t('common.autoRefreshTooltip', { seconds: 5 })}>
            {t('common.updatedAt', { time: formatTime(intlLocale, updatedAt) })}
          </span>
        )}
        <IconButton icon="refresh" label={t('common.refresh')} onClick={loadData} spin={refreshing} />
      </PageHeader>

      {error && <div className="inline-warning" role="alert">{errorText(t, error)}</div>}

      <div className="metric-grid">
        <Kpi
          label={t('overview.kpiVersion')}
          value={isRedish ? server.redish_version : (server.redis_version || na)}
          sub={isRedish ? t('overview.kpiVersionSub', { version: server.redis_version }) : t('overview.kpiVersionRedisSub')}
          tip={t('overview.kpiVersionTooltip')}
          mono
        />
        <Kpi label={t('overview.kpiStorage')} value={modeLabel} sub={modeSub} tip={t('overview.kpiStorageTooltip')}
          onClick={() => document.getElementById('storage-section')?.scrollIntoView({ behavior: 'smooth' })} />
        <Kpi label={t('overview.kpiUptime')} value={formatDuration(intlLocale, num(server.uptime_in_seconds) || 0)}
          tip={t('overview.kpiUptimeTooltip')} />
        <Kpi label={t('overview.kpiClients')} value={n(clients.connected_clients ?? 0)} tip={t('overview.kpiClientsTooltip')}
          onClick={() => navigate('/clients')} />
        <Kpi label={t('overview.kpiKeys')} value={n(totalKeys)} sub={t('overview.kpiKeysSub', { count: Object.keys(keyspace).length })}
          tip={t('overview.kpiKeysTooltip')} onClick={() => navigate('/databases')} />
        <Kpi label={t('overview.kpiCommands')} value={n(stats.total_commands_processed ?? 0)} tip={t('overview.kpiCommandsTooltip')} />
        <Kpi label={t('overview.kpiMemory')} value={bytes(memory.used_memory ?? 0)} tip={t('overview.kpiMemoryTooltip')} />
      </div>

      <section className="info-section" id="storage-section">
        <h2 className="info-section-title">{t('storage.title')}</h2>
        {mode === 'sqlite' ? (
          <>
            <div className="storage-path">
              <span className="info-key">{t('storage.databaseFile')}</span>
              <CopyableText text={persistence.redish_sqlite_path || ''} />
            </div>
            <CacheBar
              used={num(persistence.redish_cache_used_bytes)}
              max={num(persistence.redish_cache_max_bytes)}
              label={t('storage.cacheUsage', {
                used: bytes(persistence.redish_cache_used_bytes),
                max: bytes(persistence.redish_cache_max_bytes),
              })}
              tip={t('storage.cacheUsageTooltip')}
            />
            <div className="info-grid">
              <InfoItem label={t('storage.fileSize')} tip={t('storage.fileSizeTooltip')} value={bytes(persistence.redish_sqlite_file_bytes)} />
              <InfoItem label={t('storage.walSize')} tip={t('storage.walSizeTooltip')} value={bytes(persistence.redish_sqlite_wal_bytes)} />
              <InfoItem label={t('storage.storedKeys')} tip={t('storage.storedKeysTooltip')} value={n(persistence.redish_sqlite_stored_keys)} />
              <InfoItem label={t('storage.pendingWrites')} tip={t('storage.pendingWritesTooltip')} value={n(persistence.redish_sqlite_pending_writes)} />
              <InfoItem label={t('storage.synchronous')} tip={t('storage.synchronousTooltip')}
                value={persistence.redish_sqlite_synchronous === 'full' ? t('storage.synchronousFull') : t('storage.synchronousNormal')} />
              <InfoItem label={t('storage.cacheEntries')} tip={t('storage.cacheEntriesTooltip')} value={n(persistence.redish_cache_entries)} />
              <InfoItem label={t('storage.cacheHitRatio')} tip={t('storage.cacheHitRatioTooltip')}
                value={formatPercent(intlLocale, num(persistence.redish_cache_hit_ratio)) ?? na} />
              <InfoItem label={t('storage.cacheHits')} tip={t('storage.cacheHitsTooltip')} value={n(persistence.redish_cache_hits)} />
              <InfoItem label={t('storage.cacheMisses')} tip={t('storage.cacheMissesTooltip')} value={n(persistence.redish_cache_misses)} />
              <InfoItem label={t('storage.cacheEvictions')} tip={t('storage.cacheEvictionsTooltip')} value={n(persistence.redish_cache_evictions)} />
              <InfoItem label={t('storage.cacheShards')} tip={t('storage.cacheShardsTooltip')} value={n(persistence.redish_cache_shards)} />
            </div>
          </>
        ) : (
          <p className={`storage-note ${mode === 'ram' ? 'warning' : ''}`}>
            <Icon name={mode === 'ram' ? 'warning' : 'help'} size={16} />
            {mode === 'ram' ? t('storage.ramNote') : t('storage.unknownNote')}
          </p>
        )}
      </section>

      <section className="info-section">
        <h2 className="info-section-title">{t('overview.sectionServer')}</h2>
        <div className="info-grid">
          {isRedish && <InfoItem label={t('overview.redishVersion')} tip={t('overview.redishVersionTooltip')} value={server.redish_version} mono />}
          <InfoItem label={t('overview.redisVersion')} tip={t('overview.redisVersionTooltip')} value={server.redis_version} mono />
          <InfoItem label={t('overview.mode')} tip={t('overview.modeTooltip')} value={server.redis_mode} />
          <InfoItem label={t('overview.tcpPort')} tip={t('overview.tcpPortTooltip')} value={server.tcp_port} mono />
          <InfoItem label={t('overview.processId')} tip={t('overview.processIdTooltip')} value={server.process_id} mono />
          <InfoItem label={t('overview.os')} tip={t('overview.osTooltip')} value={server.os} />
          <InfoItem label={t('overview.architecture')} tip={t('overview.architectureTooltip')}
            value={server.arch_bits ? t('overview.bits', { bits: server.arch_bits }) : null} />
          <InfoItem label={t('overview.uptime')} tip={t('overview.uptimeTooltip')}
            value={formatDuration(intlLocale, num(server.uptime_in_seconds) || 0)} />
        </div>
      </section>

      <section className="info-section">
        <h2 className="info-section-title">{t('overview.sectionMemory')}</h2>
        <div className="info-grid">
          <InfoItem label={t('overview.usedMemory')} tip={t('overview.usedMemoryTooltip')} value={bytes(memory.used_memory)} />
          <InfoItem label={t('overview.peakMemory')} tip={t('overview.peakMemoryTooltip')} value={num(memory.used_memory_peak) ? bytes(memory.used_memory_peak) : null} />
          <InfoItem label={t('overview.systemMemory')} tip={t('overview.systemMemoryTooltip')} value={memory.total_system_memory ? bytes(memory.total_system_memory) : null} />
          <InfoItem label={t('overview.fragmentation')} tip={t('overview.fragmentationTooltip')} value={memory.mem_fragmentation_ratio ? n(memory.mem_fragmentation_ratio) : null} />
        </div>
      </section>

      {(cpu.used_cpu_sys || cpu.used_cpu_user) && (
        <section className="info-section">
          <h2 className="info-section-title">{t('overview.sectionCpu')}</h2>
          <div className="info-grid">
            <InfoItem label={t('overview.cpuSystem')} tip={t('overview.cpuSystemTooltip')} value={n(cpu.used_cpu_sys)} />
            <InfoItem label={t('overview.cpuUser')} tip={t('overview.cpuUserTooltip')} value={n(cpu.used_cpu_user)} />
          </div>
        </section>
      )}

      <section className="info-section">
        <h2 className="info-section-title">{t('overview.sectionStats')}</h2>
        <div className="info-grid">
          <InfoItem label={t('overview.totalConnections')} tip={t('overview.totalConnectionsTooltip')} value={n(stats.total_connections_received)} />
          <InfoItem label={t('overview.totalCommands')} tip={t('overview.totalCommandsTooltip')} value={n(stats.total_commands_processed)} />
          <InfoItem label={t('overview.opsPerSec')} tip={t('overview.opsPerSecTooltip')} value={n(stats.instantaneous_ops_per_sec)} />
          <InfoItem label={t('overview.expiredKeys')} tip={t('overview.expiredKeysTooltip')} value={n(stats.expired_keys)} />
          <InfoItem label={t('overview.evictedKeys')} tip={t('overview.evictedKeysTooltip')} value={n(stats.evicted_keys)} />
        </div>
      </section>

      <section className="info-section">
        <h2 className="info-section-title">{t('overview.sectionKeyspace')}</h2>
        {Object.keys(keyspace).length === 0 ? (
          <p className="text-muted">{t('overview.keyspaceEmpty')}</p>
        ) : (
          <div className="keyspace-list">
            {Object.entries(keyspace).map(([db, value]) => {
              const keys = /keys=(\d+)/.exec(String(value));
              const index = db.replace(/^db/, '');
              return (
                <button key={db} type="button" className="keyspace-item" onClick={() => navigate('/databases')}
                  data-tip={t('overview.keyspaceItemTooltip', { db: index })}>
                  <span className="keyspace-db">{t('common.dbName', { db: index })}</span>
                  <span className="keyspace-value">{t('common.keyCount', { count: keys ? Number(keys[1]) : 0, formatted: n(keys ? keys[1] : 0) })}</span>
                </button>
              );
            })}
          </div>
        )}
      </section>

      <ExternalServicesCard />

      {raw && (
        <details className="raw-info-details">
          <summary className="raw-info-summary" data-tip={t('overview.rawInfoTooltip')}>{t('overview.rawInfo')}</summary>
          <pre className="code-block" dir="ltr">{raw}</pre>
        </details>
      )}
    </div>
  );
}

function Kpi({ label, value, sub, tip, onClick, mono = false }) {
  const body = (
    <>
      <div className="metric-label">{label}</div>
      <div className={`metric-value ${mono ? 'mono' : ''}`}>{value}</div>
      {sub && <div className="metric-sub">{sub}</div>}
    </>
  );
  return onClick ? (
    <button type="button" className="metric-card" onClick={onClick} data-tip={tip}>{body}</button>
  ) : (
    <div className="metric-card" data-tip={tip}>{body}</div>
  );
}

function CacheBar({ used, max, label, tip }) {
  const ratio = max ? Math.min(1, (used || 0) / max) : 0;
  return (
    <div className="cache-bar" data-tip={tip}>
      <div className="cache-bar-label">{label}</div>
      <div className="cache-bar-track" role="meter" aria-valuemin={0} aria-valuemax={max || 0} aria-valuenow={used || 0} aria-label={label}>
        <div className="cache-bar-fill" style={{ width: `${ratio * 100}%` }} />
      </div>
    </div>
  );
}

function InfoItem({ label, value, tip, mono = false }) {
  const { t } = useLocale();
  const display = value === null || value === undefined || value === '' ? t('common.notAvailable') : value;
  return (
    <div className="info-item" data-tip={tip}>
      <span className="info-key">{label}</span>
      <span className={`info-value ${mono ? 'mono' : ''}`}>{display}</span>
    </div>
  );
}
