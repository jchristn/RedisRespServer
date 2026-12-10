import { useState, useEffect, useCallback, useMemo } from 'react';
import { useApp } from '../context/AppContext';
import { useLocale } from '../i18n';
import { errorText } from '../i18n/errors';
import { formatDuration, formatNumber } from '../i18n/format';
import DataTable from '../components/DataTable';
import IconButton from '../components/IconButton';
import ConfirmDialog from '../components/ConfirmDialog';
import PageHeader from '../components/PageHeader';
import './Clients.css';

const int = (v) => (v === undefined || v === '' ? null : Number(v));

export default function Clients() {
  const { api } = useApp();
  const { t, intlLocale } = useLocale();
  const [clients, setClients] = useState([]);
  const [loading, setLoading] = useState(true);
  const [refreshing, setRefreshing] = useState(false);
  const [error, setError] = useState(null);
  const [target, setTarget] = useState(null);
  const [notice, setNotice] = useState(null);

  const loadClients = useCallback(async () => {
    if (!api) return;
    setRefreshing(true);
    try {
      const data = await api.getClients();
      setClients(Array.isArray(data) ? data : []);
      setError(null);
    } catch (err) {
      setError(err);
    } finally {
      setLoading(false);
      setRefreshing(false);
    }
  }, [api]);

  useEffect(() => {
    loadClients();
    const interval = setInterval(loadClients, 5000);
    return () => clearInterval(interval);
  }, [loadClients]);

  const kick = async () => {
    try {
      await api.killClient(target.id);
      setNotice({ kind: 'success', text: t('clients.kicked', { id: target.id }) });
      setTarget(null);
      loadClients();
    } catch (err) {
      setNotice({ kind: 'error', text: errorText(t, err) });
      setTarget(null);
    }
  };

  const dash = t('common.none');
  const n = (v) => formatNumber(intlLocale, v) ?? dash;

  const columns = useMemo(() => [
    { id: 'id', header: t('clients.colId'), tooltip: t('clients.colIdTooltip'), pinned: true, mono: true, width: 70,
      value: (c) => int(c.id), render: (c) => n(int(c.id)) },
    { id: 'name', header: t('clients.colName'), tooltip: t('clients.colNameTooltip'), value: (c) => c.name || '',
      render: (c) => (
        <span className="client-name">
          {c.name || <span className="text-muted">{dash}</span>}
          {c.self && <span className="self-chip" data-tip={t('clients.selfTooltip')}>{t('clients.self')}</span>}
        </span>
      ) },
    { id: 'addr', header: t('clients.colAddress'), tooltip: t('clients.colAddressTooltip'), pinned: true, mono: true, value: (c) => c.addr || '' },
    { id: 'user', header: t('clients.colUser'), tooltip: t('clients.colUserTooltip'), value: (c) => c.user || 'default' },
    { id: 'db', header: t('clients.colDb'), tooltip: t('clients.colDbTooltip'), width: 70, value: (c) => int(c.db),
      render: (c) => t('common.dbName', { db: c.db ?? 0 }) },
    { id: 'age', header: t('clients.colAge'), tooltip: t('clients.colAgeTooltip'), value: (c) => int(c.age),
      render: (c) => formatDuration(intlLocale, int(c.age) || 0) },
    { id: 'idle', header: t('clients.colIdle'), tooltip: t('clients.colIdleTooltip'), value: (c) => int(c.idle),
      render: (c) => formatDuration(intlLocale, int(c.idle) || 0) },
    { id: 'cmd', header: t('clients.colLastCommand'), tooltip: t('clients.colLastCommandTooltip'), mono: true, value: (c) => c.cmd || '',
      render: (c) => c.cmd || <span className="text-muted">{dash}</span> },
    { id: 'lib', header: t('clients.colLibrary'), tooltip: t('clients.colLibraryTooltip'),
      value: (c) => [c['lib-name'], c['lib-ver']].filter(Boolean).join(' '),
      render: (c) => [c['lib-name'], c['lib-ver']].filter(Boolean).join(' ') || <span className="text-muted">{dash}</span> },
    { id: 'resp', header: t('clients.colResp'), tooltip: t('clients.colRespTooltip'), width: 70, value: (c) => int(c.resp) },
    { id: 'flags', header: t('clients.colFlags'), tooltip: t('clients.colFlagsTooltip'), mono: true, hidden: true, value: (c) => c.flags || '' },
    { id: 'actions', header: t('common.actions'), pinned: true, width: 70, align: 'end',
      render: (c) => (
        <IconButton
          icon="kick"
          danger
          size={16}
          disabled={c.self}
          label={c.self ? t('clients.kickSelfTooltip') : t('clients.kickTooltip', { id: c.id })}
          onClick={() => setTarget(c)}
        />
      ) },
  // eslint-disable-next-line react-hooks/exhaustive-deps
  ], [t, intlLocale]);

  return (
    <div className="clients-view">
      <PageHeader title={t('clients.title')} subtitle={t('clients.subtitle')} />

      {notice && (
        <div className={`notice notice-${notice.kind}`} role="status">
          <span>{notice.text}</span>
          <IconButton icon="close" size={14} label={t('common.dismiss')} onClick={() => setNotice(null)} />
        </div>
      )}

      <DataTable
        storageKey="clients"
        columns={columns}
        rows={clients}
        rowKey={(c) => c.id}
        loading={loading}
        error={error ? errorText(t, error) : null}
        onRefresh={loadClients}
        refreshing={refreshing}
        filterPlaceholder={t('clients.filterPlaceholder')}
        filterTooltip={t('clients.filterTooltip')}
        emptyTitle={t('clients.emptyTitle')}
        emptyText={t('clients.emptyText')}
        rowClassName={(c) => (c.self ? 'row-self' : '')}
        defaultSort={{ id: 'id', dir: 'asc' }}
      />

      <ConfirmDialog
        isOpen={target !== null}
        title={t('clients.kickTitle')}
        message={target ? t('clients.kickMessage', { id: target.id, addr: target.addr || '', user: target.user || 'default' }) : ''}
        confirmLabel={t('clients.kickConfirm')}
        onConfirm={kick}
        onClose={() => setTarget(null)}
      />
    </div>
  );
}
