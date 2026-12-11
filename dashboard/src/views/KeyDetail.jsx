import { useState, useEffect, useCallback } from 'react';
import { useApp } from '../context/AppContext';
import { useLocale } from '../i18n';
import { errorText } from '../i18n/errors';
import { formatDuration, formatNumber } from '../i18n/format';
import { getTypeColor } from '../utils/api';
import IconButton from '../components/IconButton';
import './KeyDetail.css';

export default function KeyDetail({ keyName, keyType, onClose, onDelete, onRefresh }) {
  const { api } = useApp();
  const { t, intlLocale } = useLocale();
  const [value, setValue] = useState(null);
  const [ttl, setTtl] = useState(-1);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState(null);
  const [actionError, setActionError] = useState(null);
  const [editMode, setEditMode] = useState(false);
  const [editValue, setEditValue] = useState('');
  const [newTtl, setNewTtl] = useState('');

  const loadValue = useCallback(async () => {
    if (!api || !keyName) return;
    setLoading(true);
    setError(null);

    try {
      const [valueData, ttlData] = await Promise.all([
        api.getKeyValue(keyName, keyType),
        api.getKeyTTL(keyName).catch(() => -1),
      ]);

      setValue(valueData);
      setTtl(ttlData?.ttl ?? ttlData ?? -1);
      setEditValue(typeof valueData === 'string' ? valueData : JSON.stringify(valueData, null, 2));
    } catch (err) {
      setError(err);
    } finally {
      setLoading(false);
    }
  }, [api, keyName, keyType]);

  useEffect(() => {
    loadValue();
  }, [loadValue]);

  // Runs a mutation; failures show inline in the panel instead of a browser alert.
  const run = async (action, messageKey) => {
    setActionError(null);
    try {
      await action();
      return true;
    } catch (err) {
      setActionError(t(messageKey, { error: errorText(t, err) }));
      return false;
    }
  };

  const handleSave = async () => {
    const ok = await run(async () => {
      if (keyType === 'json') await api.setJson(keyName, JSON.parse(editValue));
      else await api.setString(keyName, editValue);
    }, 'keyDetail.saveFailed');
    if (ok) {
      setEditMode(false);
      loadValue();
      onRefresh?.();
    }
  };

  const handleSetTTL = async () => {
    const seconds = parseInt(newTtl, 10);
    if (!seconds || seconds < 1) return;
    if (await run(() => api.setKeyTTL(keyName, seconds), 'keyDetail.ttlFailed')) {
      setNewTtl('');
      loadValue();
    }
  };

  const handleRemoveTTL = async () => {
    if (await run(() => api.removeKeyTTL(keyName), 'keyDetail.ttlFailed')) loadValue();
  };

  const editor = (rows, original) => (
    <div className="edit-string">
      <textarea
        className="textarea code-block"
        value={editValue}
        onChange={(e) => setEditValue(e.target.value)}
        rows={rows}
        aria-label={t('keyDetail.valueEditor')}
        data-tip={t('keyDetail.valueEditorTooltip')}
        dir="ltr"
      />
      <div className="edit-actions">
        <button className="btn btn-primary btn-sm" onClick={handleSave} data-tip={t('keyDetail.saveTooltip')}>
          {t('common.save')}
        </button>
        <button
          className="btn btn-secondary btn-sm"
          data-tip={t('common.cancelTooltip')}
          onClick={() => {
            setEditMode(false);
            setEditValue(original);
          }}
        >
          {t('common.cancel')}
        </button>
      </div>
    </div>
  );

  const viewer = (text) => (
    <div className="string-value">
      <pre className="code-block" dir="ltr">{typeof text === 'string' ? text : JSON.stringify(text, null, 2)}</pre>
      <button className="btn btn-secondary btn-sm mt-2" onClick={() => setEditMode(true)} data-tip={t('keyDetail.editTooltip')}>
        {t('common.edit')}
      </button>
    </div>
  );

  const renderValue = () => {
    if (loading) {
      return <div className="loading" role="status"><div className="loading-spinner"></div><span className="sr-only">{t('common.loading')}</span></div>;
    }
    if (error) return <div className="text-danger">{errorText(t, error)}</div>;
    if (value === null || value === undefined) return <div className="text-muted">{t('keyDetail.noValue')}</div>;

    const props = { value, keyName, api, onRefresh: loadValue, run };
    switch (keyType?.toLowerCase()) {
      case 'string':
        return editMode ? editor(10, value) : viewer(value);
      case 'json':
        return editMode ? editor(15, JSON.stringify(value, null, 2)) : viewer(JSON.stringify(value, null, 2));
      case 'hash':
        return <HashValue {...props} />;
      case 'list':
        return <ListValue {...props} />;
      case 'set':
        return <SetValue {...props} />;
      case 'zset':
        return <SortedSetValue {...props} />;
      case 'stream':
        return <StreamValue value={value} />;
      default:
        return <pre className="code-block" dir="ltr">{typeof value === 'object' ? JSON.stringify(value, null, 2) : String(value)}</pre>;
    }
  };

  return (
    <div className="key-detail">
      <div className="key-detail-header">
        <div className="key-detail-title">
          <span className={`type-badge ${getTypeColor(keyType)}`}>
            {t(`types.${keyType || 'unknown'}`, { defaultValue: keyType })}
          </span>
          <h3 className="key-name mono" data-tip={keyName} dir="ltr">{keyName}</h3>
        </div>
        <IconButton icon="close" label={t('keyDetail.close')} onClick={onClose} />
      </div>

      <div className="key-detail-meta">
        <div className="ttl-info" data-tip={t('keyDetail.ttlTooltip')}>
          <span className="ttl-label">{t('keyDetail.ttl')}</span>
          {ttl === -1 ? (
            <span className="ttl-value">{t('keyDetail.noExpiration')}</span>
          ) : ttl === -2 ? (
            <span className="ttl-value text-danger">{t('keyDetail.missing')}</span>
          ) : (
            <span className="ttl-value">{formatDuration(intlLocale, ttl)}</span>
          )}
        </div>

        <div className="ttl-actions">
          <input
            type="number"
            className="input ttl-input"
            placeholder={t('keyDetail.ttlPlaceholder')}
            aria-label={t('keyDetail.ttlInput')}
            data-tip={t('keyDetail.ttlInputTooltip')}
            value={newTtl}
            onChange={(e) => setNewTtl(e.target.value)}
            min="1"
          />
          <button className="btn btn-secondary btn-sm" onClick={handleSetTTL} disabled={!newTtl} data-tip={t('keyDetail.setTtlTooltip')}>
            {t('keyDetail.setTtl')}
          </button>
          {ttl > 0 && (
            <button className="btn btn-secondary btn-sm" onClick={handleRemoveTTL} data-tip={t('keyDetail.removeTtlTooltip')}>
              {t('keyDetail.removeTtl')}
            </button>
          )}
        </div>
      </div>

      {actionError && <div className="notice notice-error" role="alert"><span>{actionError}</span>
        <IconButton icon="close" size={14} label={t('common.dismiss')} onClick={() => setActionError(null)} /></div>}

      <div className="key-detail-value">{renderValue()}</div>

      <div className="key-detail-footer">
        <IconButton icon="refresh" label={t('keyDetail.refreshTooltip')} onClick={loadValue} spin={loading} />
        <button className="btn btn-danger btn-sm" onClick={onDelete} data-tip={t('keyDetail.deleteTooltip')}>
          {t('keyDetail.delete')}
        </button>
      </div>
    </div>
  );
}

function HashValue({ value, keyName, api, onRefresh, run }) {
  const { t } = useLocale();
  const [newField, setNewField] = useState({ key: '', value: '' });
  const entries = value ? Object.entries(value).map(([k, v]) => ({ field: k, value: v })) : [];

  const handleAddField = async () => {
    if (!newField.key.trim()) return;
    if (await run(() => api.setHashField(keyName, newField.key, newField.value), 'keyDetail.addFieldFailed')) {
      setNewField({ key: '', value: '' });
      onRefresh();
    }
  };

  const handleDeleteField = async (field) => {
    if (await run(() => api.deleteHashField(keyName, field), 'keyDetail.removeFailed')) onRefresh();
  };

  return (
    <div className="hash-value">
      <table className="table">
        <thead>
          <tr>
            <th>{t('keyDetail.field')}</th>
            <th>{t('keyDetail.value')}</th>
            <th style={{ width: '44px' }}><span className="sr-only">{t('common.actions')}</span></th>
          </tr>
        </thead>
        <tbody>
          {entries.map(({ field, value: fieldValue }) => (
            <tr key={field}>
              <td className="mono" dir="ltr">{field}</td>
              <td className="mono truncate" dir="ltr" data-tip={String(fieldValue)}>{fieldValue}</td>
              <td>
                <IconButton icon="trash" size={15} danger label={t('keyDetail.removeFieldTooltip', { field })} onClick={() => handleDeleteField(field)} />
              </td>
            </tr>
          ))}
        </tbody>
      </table>

      <div className="add-field-form">
        <input type="text" className="input" placeholder={t('keyDetail.field')} aria-label={t('keyDetail.newField')}
          data-tip={t('keyDetail.newFieldTooltip')} value={newField.key}
          onChange={(e) => setNewField({ ...newField, key: e.target.value })} />
        <input type="text" className="input" placeholder={t('keyDetail.value')} aria-label={t('keyDetail.newFieldValue')}
          data-tip={t('keyDetail.newFieldValueTooltip')} value={newField.value}
          onChange={(e) => setNewField({ ...newField, value: e.target.value })} />
        <button className="btn btn-primary btn-sm" onClick={handleAddField} data-tip={t('keyDetail.addFieldTooltip')}>
          {t('common.add')}
        </button>
      </div>
    </div>
  );
}

function ListValue({ value, keyName, api, onRefresh, run }) {
  const { t, intlLocale } = useLocale();
  const [newItem, setNewItem] = useState('');
  const items = Array.isArray(value) ? value : [];

  const handlePush = async (position) => {
    if (!newItem.trim()) return;
    if (await run(() => api.pushToList(keyName, [newItem], position), 'keyDetail.pushFailed')) {
      setNewItem('');
      onRefresh();
    }
  };

  return (
    <div className="list-value">
      <div className="list-items">
        {items.map((item, index) => (
          <div key={index} className="list-item">
            <span className="list-index" data-tip={t('keyDetail.indexTooltip')}>{formatNumber(intlLocale, index)}</span>
            <span className="list-item-value mono" dir="ltr">{item}</span>
          </div>
        ))}
      </div>

      <div className="add-item-form">
        <input type="text" className="input" placeholder={t('keyDetail.newItem')} aria-label={t('keyDetail.newItem')}
          data-tip={t('keyDetail.newItemTooltip')} value={newItem} onChange={(e) => setNewItem(e.target.value)} />
        <button className="btn btn-secondary btn-sm" onClick={() => handlePush('left')} data-tip={t('keyDetail.pushHeadTooltip')}>
          {t('keyDetail.pushHead')}
        </button>
        <button className="btn btn-primary btn-sm" onClick={() => handlePush('right')} data-tip={t('keyDetail.pushTailTooltip')}>
          {t('keyDetail.pushTail')}
        </button>
      </div>
    </div>
  );
}

function SetValue({ value, keyName, api, onRefresh, run }) {
  const { t } = useLocale();
  const [newMember, setNewMember] = useState('');
  const members = Array.isArray(value) ? value : [];

  const handleAdd = async () => {
    if (!newMember.trim()) return;
    if (await run(() => api.addToSet(keyName, [newMember]), 'keyDetail.addMemberFailed')) {
      setNewMember('');
      onRefresh();
    }
  };

  const handleRemove = async (member) => {
    if (await run(() => api.removeFromSet(keyName, [member]), 'keyDetail.removeFailed')) onRefresh();
  };

  return (
    <div className="set-value">
      <div className="set-members">
        {members.map((member, index) => (
          <div key={index} className="set-member">
            <span className="mono" dir="ltr">{member}</span>
            <IconButton icon="close" size={14} danger label={t('keyDetail.removeMemberTooltip', { member })} onClick={() => handleRemove(member)} />
          </div>
        ))}
      </div>

      <div className="add-member-form">
        <input type="text" className="input" placeholder={t('keyDetail.newMember')} aria-label={t('keyDetail.newMember')}
          data-tip={t('keyDetail.newMemberTooltip')} value={newMember} onChange={(e) => setNewMember(e.target.value)} />
        <button className="btn btn-primary btn-sm" onClick={handleAdd} data-tip={t('keyDetail.addMemberTooltip')}>
          {t('keyDetail.addMember')}
        </button>
      </div>
    </div>
  );
}

function SortedSetValue({ value, keyName, api, onRefresh, run }) {
  const { t, intlLocale } = useLocale();
  const [newMember, setNewMember] = useState({ member: '', score: '0' });

  const entries = Array.isArray(value)
    ? value.map((item, i) =>
        Array.isArray(item) ? { member: item[0], score: item[1] } : typeof item === 'object' ? item : { member: item, score: i })
    : [];

  const handleAdd = async () => {
    if (!newMember.member.trim()) return;
    const ok = await run(
      () => api.addToSortedSet(keyName, [{ member: newMember.member, score: parseFloat(newMember.score) || 0 }]),
      'keyDetail.addMemberFailed');
    if (ok) {
      setNewMember({ member: '', score: '0' });
      onRefresh();
    }
  };

  const handleRemove = async (member) => {
    if (await run(() => api.removeFromSortedSet(keyName, [member]), 'keyDetail.removeFailed')) onRefresh();
  };

  return (
    <div className="zset-value">
      <table className="table">
        <thead>
          <tr>
            <th>{t('keyDetail.score')}</th>
            <th>{t('keyDetail.member')}</th>
            <th style={{ width: '44px' }}><span className="sr-only">{t('common.actions')}</span></th>
          </tr>
        </thead>
        <tbody>
          {entries.map(({ member, score }, index) => (
            <tr key={index}>
              <td className="mono">{formatNumber(intlLocale, Number(score)) ?? score}</td>
              <td className="mono truncate" dir="ltr" data-tip={String(member)}>{member}</td>
              <td>
                <IconButton icon="trash" size={15} danger label={t('keyDetail.removeMemberTooltip', { member })} onClick={() => handleRemove(member)} />
              </td>
            </tr>
          ))}
        </tbody>
      </table>

      <div className="add-zset-form">
        <input type="number" className="input score-input" placeholder={t('keyDetail.score')} aria-label={t('keyDetail.score')}
          data-tip={t('keyDetail.scoreTooltip')} value={newMember.score}
          onChange={(e) => setNewMember({ ...newMember, score: e.target.value })} />
        <input type="text" className="input" placeholder={t('keyDetail.member')} aria-label={t('keyDetail.newMember')}
          data-tip={t('keyDetail.newMemberTooltip')} value={newMember.member}
          onChange={(e) => setNewMember({ ...newMember, member: e.target.value })} />
        <button className="btn btn-primary btn-sm" onClick={handleAdd} data-tip={t('keyDetail.addMemberTooltip')}>
          {t('common.add')}
        </button>
      </div>
    </div>
  );
}

function StreamValue({ value }) {
  const { t } = useLocale();
  const entries = Array.isArray(value) ? value : [];

  return (
    <div className="stream-value">
      {entries.length === 0 ? (
        <div className="text-muted">{t('keyDetail.noEntries')}</div>
      ) : (
        <div className="stream-entries">
          {entries.map((entry, index) => (
            <div key={index} className="stream-entry">
              <div className="stream-entry-id mono" dir="ltr">{entry.id || entry[0] || index}</div>
              <div className="stream-entry-fields">
                {typeof entry === 'object' &&
                  Object.entries(entry.fields || entry[1] || {}).map(([field, val]) => (
                    <div key={field} className="stream-field" dir="ltr">
                      <span className="field-name">{field}:</span>
                      <span className="field-value mono">{val}</span>
                    </div>
                  ))}
              </div>
            </div>
          ))}
        </div>
      )}
    </div>
  );
}
