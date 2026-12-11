import { useState, useEffect, useCallback } from 'react';
import { useApp } from '../context/AppContext';
import { useLocale } from '../i18n';
import { errorText } from '../i18n/errors';
import { formatNumber } from '../i18n/format';
import { getTypeColor } from '../utils/api';
import Modal from '../components/Modal';
import ConfirmDialog from '../components/ConfirmDialog';
import CopyableText from '../components/CopyableText';
import IconButton from '../components/IconButton';
import PageHeader from '../components/PageHeader';
import Icon from '../components/Icon';
import KeyDetail from './KeyDetail';
import './Keys.css';

export const KEY_TYPES = ['string', 'hash', 'list', 'set', 'zset'];

export default function Keys() {
  const { api, selectedDb, selectDatabase } = useApp();
  const { t, intlLocale } = useLocale();
  const [keys, setKeys] = useState([]);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState(null);
  const [pattern, setPattern] = useState('*');
  const [searchInput, setSearchInput] = useState('*');
  const [dbSize, setDbSize] = useState(0);
  const [selectedKey, setSelectedKey] = useState(null);
  const [showAddModal, setShowAddModal] = useState(false);
  const [newKey, setNewKey] = useState({ key: '', type: 'string', value: '' });
  const [keyTypes, setKeyTypes] = useState({});
  const [pendingDelete, setPendingDelete] = useState(null);
  const [notice, setNotice] = useState(null);

  const loadKeys = useCallback(async () => {
    if (!api) return;
    setLoading(true);
    setError(null);

    try {
      const [keysData, sizeData] = await Promise.all([
        api.getKeys(pattern),
        api.getDatabaseSize().catch(() => ({ size: 0 })),
      ]);

      const keyList = Array.isArray(keysData) ? keysData : keysData?.keys || [];
      setKeys(keyList);
      const size = typeof sizeData === 'object' ? sizeData?.size : sizeData;
      setDbSize(size ?? 0);

      if (keyList.length > 0 && keyList.length <= 100) {
        const types = {};
        await Promise.all(
          keyList.map(async (key) => {
            try {
              const type = await api.getKeyType(key);
              types[key] = type?.type || type || 'unknown';
            } catch {
              types[key] = 'unknown';
            }
          })
        );
        setKeyTypes(types);
      }
    } catch (err) {
      setError(err);
    } finally {
      setLoading(false);
    }
  }, [api, pattern]);

  useEffect(() => {
    loadKeys();
  }, [loadKeys, selectedDb]);

  const handleSearch = (e) => {
    e.preventDefault();
    setPattern(searchInput || '*');
  };

  const deleteKey = async () => {
    const key = pendingDelete;
    try {
      await api.deleteKey(key);
      setKeys((list) => list.filter((k) => k !== key));
      if (selectedKey === key) setSelectedKey(null);
      setNotice({ kind: 'success', text: t('keys.deleted', { key }) });
    } catch (err) {
      setNotice({ kind: 'error', text: t('keys.deleteFailed', { error: errorText(t, err) }) });
    }
    setPendingDelete(null);
  };

  const handleAddKey = async (e) => {
    e.preventDefault();
    if (!newKey.key.trim()) return;

    try {
      switch (newKey.type) {
        case 'hash':
          await api.setHashField(newKey.key, 'field1', newKey.value || 'value');
          break;
        case 'list':
          await api.pushToList(newKey.key, [newKey.value || 'item']);
          break;
        case 'set':
          await api.addToSet(newKey.key, [newKey.value || 'member']);
          break;
        case 'zset':
          await api.addToSortedSet(newKey.key, [{ member: newKey.value || 'member', score: 0 }]);
          break;
        default:
          await api.setString(newKey.key, newKey.value);
      }
      setShowAddModal(false);
      setNewKey({ key: '', type: 'string', value: '' });
      loadKeys();
    } catch (err) {
      setNotice({ kind: 'error', text: t('keys.createFailed', { error: errorText(t, err) }) });
    }
  };

  return (
    <div className="keys-view">
      <PageHeader title={t('keys.title')} subtitle={t('keys.subtitle')}>
        <span className="key-count" data-tip={t('keys.totalTooltip')}>
          {t('keys.total', { count: dbSize, formatted: formatNumber(intlLocale, dbSize) })}
        </span>
        <IconButton icon="refresh" label={t('common.refresh')} onClick={loadKeys} spin={loading} />
        <button className="btn btn-primary btn-sm" onClick={() => setShowAddModal(true)} data-tip={t('keys.addTooltip')}>
          <Icon name="plus" size={14} /> {t('keys.add')}
        </button>
      </PageHeader>

      {notice && (
        <div className={`notice notice-${notice.kind}`} role="status">
          <span>{notice.text}</span>
          <IconButton icon="close" size={14} label={t('common.dismiss')} onClick={() => setNotice(null)} />
        </div>
      )}

      <div className="keys-toolbar">
        <div className="db-selector">
          <label className="form-label" htmlFor="keys-db">{t('keys.database')}</label>
          <select
            id="keys-db"
            className="select db-select"
            value={selectedDb}
            onChange={(e) => selectDatabase(parseInt(e.target.value, 10))}
            data-tip={t('keys.databaseTooltip')}
          >
            {[...Array(16)].map((_, i) => (
              <option key={i} value={i}>{t('common.dbName', { db: i })}</option>
            ))}
          </select>
        </div>

        <form className="search-form" onSubmit={handleSearch}>
          <label className="form-label" htmlFor="keys-pattern">{t('keys.pattern')}</label>
          <div className="search-row">
            <div className="search-field">
              <Icon name="search" size={15} />
              <input
                id="keys-pattern"
                type="text"
                className="input search-input mono"
                placeholder={t('keys.patternPlaceholder')}
                value={searchInput}
                onChange={(e) => setSearchInput(e.target.value)}
                aria-describedby="keys-pattern-help"
                data-tip={t('keys.patternTooltip')}
                spellCheck="false"
                autoCapitalize="off"
                dir="ltr"
              />
            </div>
            <button type="submit" className="btn btn-secondary btn-sm" data-tip={t('keys.searchTooltip')}>
              {t('keys.search')}
            </button>
            <button
              type="button"
              className="btn btn-secondary btn-sm"
              data-tip={t('keys.resetTooltip')}
              onClick={() => {
                setSearchInput('*');
                setPattern('*');
              }}
            >
              {t('keys.reset')}
            </button>
          </div>
          <p id="keys-pattern-help" className="pattern-help">
            <span><code>*</code> {t('keys.globStar')}</span>
            <span><code>?</code> {t('keys.globQuestion')}</span>
            <span><code>[abc]</code> {t('keys.globSet')}</span>
            <span><code>[a-z]</code> {t('keys.globRange')}</span>
            <span><code>\</code> {t('keys.globEscape')}</span>
            <span className="pattern-example">{t('keys.globExample')} <code>user:*</code>, <code>*:session</code>, <code>order:202?</code></span>
          </p>
        </form>
      </div>

      <div className="keys-content">
        <div className="keys-list-container">
          {loading && keys.length === 0 ? (
            <div className="loading" role="status">
              <div className="loading-spinner"></div>
              <span>{t('keys.loading')}</span>
            </div>
          ) : error ? (
            <div className="empty-state">
              <Icon name="warning" size={32} className="empty-state-icon" />
              <h3 className="empty-state-title">{t('common.loadFailed')}</h3>
              <p className="empty-state-description">{errorText(t, error)}</p>
              <button className="btn btn-primary mt-4" onClick={loadKeys} data-tip={t('common.retryTooltip')}>
                {t('common.retry')}
              </button>
            </div>
          ) : keys.length === 0 ? (
            <div className="empty-state">
              <Icon name="key" size={32} className="empty-state-icon" />
              <h3 className="empty-state-title">{t('keys.emptyTitle')}</h3>
              <p className="empty-state-description">
                {pattern === '*' ? t('keys.emptyDatabase') : t('keys.emptyPattern', { pattern })}
              </p>
            </div>
          ) : (
            <table className="table keys-table">
              <thead>
                <tr>
                  <th data-tip={t('keys.colKeyTooltip')}>{t('keys.colKey')}</th>
                  <th style={{ width: '110px' }} data-tip={t('keys.colTypeTooltip')}>{t('keys.colType')}</th>
                  <th style={{ width: '84px', textAlign: 'end' }}>{t('common.actions')}</th>
                </tr>
              </thead>
              <tbody>
                {keys.map((key) => (
                  <tr
                    key={key}
                    className={selectedKey === key ? 'selected' : ''}
                    onClick={(e) => { if (!e.target.closest('button')) setSelectedKey(key); }}
                  >
                    <td>
                      <CopyableText text={key} truncate />
                    </td>
                    <td>
                      <span className={`type-badge ${getTypeColor(keyTypes[key])}`} data-tip={t('keys.typeTooltip')}>
                        {keyTypes[key] ? t(`types.${keyTypes[key]}`, { defaultValue: keyTypes[key] }) : '…'}
                      </span>
                    </td>
                    <td>
                      <div className="key-actions">
                        <IconButton icon="eye" size={16} label={t('keys.viewTooltip', { key })} onClick={() => setSelectedKey(key)} />
                        <IconButton icon="trash" size={16} danger label={t('keys.deleteTooltip', { key })} onClick={() => setPendingDelete(key)} />
                      </div>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          )}
        </div>

        {selectedKey && (
          <div className="key-detail-panel">
            {/* Keyed by name and type: a new key starts with fresh state instead of rendering the previous key's value. */}
            <KeyDetail
              key={`${selectedKey}\u0000${keyTypes[selectedKey] ?? ''}`}
              keyName={selectedKey}
              keyType={keyTypes[selectedKey]}
              onClose={() => setSelectedKey(null)}
              onDelete={() => setPendingDelete(selectedKey)}
              onRefresh={loadKeys}
            />
          </div>
        )}
      </div>

      <ConfirmDialog
        isOpen={pendingDelete !== null}
        title={t('keys.deleteTitle')}
        message={t('keys.deleteMessage', { key: pendingDelete || '' })}
        confirmLabel={t('keys.deleteConfirm')}
        onConfirm={deleteKey}
        onClose={() => setPendingDelete(null)}
      />

      <Modal isOpen={showAddModal} onClose={() => setShowAddModal(false)} title={t('keys.addTitle')}>
        <form onSubmit={handleAddKey}>
          <div className="form-group">
            <label className="form-label" htmlFor="new-key-name">{t('keys.newName')}</label>
            <input
              id="new-key-name"
              type="text"
              className="input mono"
              placeholder={t('keys.newNamePlaceholder')}
              value={newKey.key}
              onChange={(e) => setNewKey({ ...newKey, key: e.target.value })}
              data-tip={t('keys.newNameTooltip')}
              required
              autoFocus
              dir="ltr"
            />
          </div>

          <div className="form-group">
            <label className="form-label" htmlFor="new-key-type">{t('keys.newType')}</label>
            <select
              id="new-key-type"
              className="select"
              value={newKey.type}
              onChange={(e) => setNewKey({ ...newKey, type: e.target.value })}
              data-tip={t('keys.newTypeTooltip')}
            >
              {KEY_TYPES.map((type) => <option key={type} value={type}>{t(`types.${type}`)}</option>)}
            </select>
          </div>

          <div className="form-group">
            <label className="form-label" htmlFor="new-key-value">{t(`keys.newValue_${newKey.type}`)}</label>
            <input
              id="new-key-value"
              type="text"
              className="input"
              placeholder={t('keys.newValuePlaceholder')}
              value={newKey.value}
              onChange={(e) => setNewKey({ ...newKey, value: e.target.value })}
              data-tip={t('keys.newValueTooltip')}
            />
          </div>

          <div className="modal-footer">
            <button type="button" className="btn btn-secondary" onClick={() => setShowAddModal(false)} data-tip={t('common.cancelTooltip')}>
              {t('common.cancel')}
            </button>
            <button type="submit" className="btn btn-primary" data-tip={t('keys.createTooltip')}>
              {t('keys.create')}
            </button>
          </div>
        </form>
      </Modal>
    </div>
  );
}
