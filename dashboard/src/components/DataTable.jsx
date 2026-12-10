import { useEffect, useMemo, useRef, useState } from 'react';
import { useLocale } from '../i18n';
import { formatNumber } from '../i18n/format';
import Icon from './Icon';
import IconButton from './IconButton';
import './DataTable.css';

const PAGE_SIZES = [10, 25, 50, 100];

function readPrefs(storageKey) {
  try {
    return JSON.parse(localStorage.getItem(`redish_table_${storageKey}`)) || {};
  } catch {
    return {};
  }
}

// Table for bounded, already-fetched record sets (CLIENT LIST, key members): sort, filter, paging, column choice,
// a toolbar above the table, and loading/empty/error states. Columns:
//   { id, header, tooltip, value(row) -> sortable/filterable value, render(row), mono, pinned, hidden, align, width }
export default function DataTable({
  storageKey, columns, rows, rowKey, loading, error, onRefresh, refreshing,
  filterPlaceholder, filterTooltip, emptyTitle, emptyText, toolbar, rowClassName, onRowClick, defaultSort = null,
}) {
  const { t, intlLocale } = useLocale();
  const prefs = useMemo(() => readPrefs(storageKey), [storageKey]);
  const [pageSize, setPageSize] = useState(prefs.pageSize || 25);
  const [hidden, setHidden] = useState(() => new Set(prefs.hidden || columns.filter((c) => c.hidden).map((c) => c.id)));
  const [sort, setSort] = useState(prefs.sort !== undefined ? prefs.sort : defaultSort);
  const [filter, setFilter] = useState('');
  const [page, setPage] = useState(1);
  const [chooserOpen, setChooserOpen] = useState(false);
  const chooserRef = useRef(null);

  useEffect(() => {
    try {
      localStorage.setItem(`redish_table_${storageKey}`, JSON.stringify({ pageSize, hidden: [...hidden], sort }));
    } catch {
      // preferences are a convenience
    }
  }, [storageKey, pageSize, hidden, sort]);

  useEffect(() => {
    if (!chooserOpen) return undefined;
    const close = (e) => { if (!chooserRef.current?.contains(e.target)) setChooserOpen(false); };
    document.addEventListener('mousedown', close);
    return () => document.removeEventListener('mousedown', close);
  }, [chooserOpen]);

  const visible = columns.filter((c) => c.pinned || !hidden.has(c.id));

  const filtered = useMemo(() => {
    const needle = filter.trim().toLocaleLowerCase(intlLocale);
    if (!needle) return rows;
    return rows.filter((row) => columns.some((c) => {
      const v = c.value ? c.value(row) : null;
      return v !== null && v !== undefined && String(v).toLocaleLowerCase(intlLocale).includes(needle);
    }));
  }, [rows, columns, filter, intlLocale]);

  const sorted = useMemo(() => {
    if (!sort) return filtered;
    const col = columns.find((c) => c.id === sort.id);
    if (!col?.value) return filtered;
    const collator = new Intl.Collator(intlLocale, { numeric: true, sensitivity: 'base' });
    const out = [...filtered].sort((a, b) => {
      const va = col.value(a);
      const vb = col.value(b);
      if (typeof va === 'number' && typeof vb === 'number') return va - vb;
      return collator.compare(String(va ?? ''), String(vb ?? ''));
    });
    return sort.dir === 'desc' ? out.reverse() : out;
  }, [filtered, sort, columns, intlLocale]);

  const total = sorted.length;
  const pageCount = Math.max(1, Math.ceil(total / pageSize));
  const current = Math.min(page, pageCount);
  const start = (current - 1) * pageSize;
  const pageRows = sorted.slice(start, start + pageSize);

  useEffect(() => { setPage(1); }, [filter, sort, pageSize]);

  const toggleSort = (id) => {
    setSort((s) => (s?.id !== id ? { id, dir: 'asc' } : s.dir === 'asc' ? { id, dir: 'desc' } : null));
  };

  const n = (v) => formatNumber(intlLocale, v);

  return (
    <div className="data-table">
      <div className="table-toolbar">
        <div className="table-toolbar-start">
          <div className="table-filter">
            <Icon name="search" size={15} />
            <input
              type="search"
              className="input input-sm"
              placeholder={filterPlaceholder || t('table.filterPlaceholder')}
              aria-label={filterPlaceholder || t('table.filterPlaceholder')}
              data-tip={filterTooltip || t('table.filterTooltip')}
              value={filter}
              onChange={(e) => setFilter(e.target.value)}
            />
          </div>
          {toolbar}
        </div>
        <div className="table-toolbar-end">
          <span className="table-range" aria-live="polite">
            {total === 0
              ? t('table.noRecords')
              : t('table.range', { from: n(start + 1), to: n(Math.min(start + pageSize, total)), total: n(total), count: total })}
          </span>
          <select
            className="select select-sm"
            value={pageSize}
            onChange={(e) => setPageSize(Number(e.target.value))}
            aria-label={t('table.pageSize')}
            data-tip={t('table.pageSizeTooltip')}
          >
            {PAGE_SIZES.map((s) => <option key={s} value={s}>{t('table.perPage', { size: n(s) })}</option>)}
          </select>
          <div className="table-pager">
            <IconButton icon="first" size={15} className="icon-flip-rtl" label={t('table.firstPage')} onClick={() => setPage(1)} disabled={current === 1} />
            <IconButton icon="prev" size={15} className="icon-flip-rtl" label={t('table.prevPage')} onClick={() => setPage(current - 1)} disabled={current === 1} />
            <span className="table-page">{t('table.pageOf', { page: n(current), pages: n(pageCount) })}</span>
            <IconButton icon="next" size={15} className="icon-flip-rtl" label={t('table.nextPage')} onClick={() => setPage(current + 1)} disabled={current >= pageCount} />
            <IconButton icon="last" size={15} className="icon-flip-rtl" label={t('table.lastPage')} onClick={() => setPage(pageCount)} disabled={current >= pageCount} />
          </div>
          <div className="column-chooser" ref={chooserRef}>
            <IconButton icon="overview" size={16} label={t('table.columns')} onClick={() => setChooserOpen((o) => !o)} />
            {chooserOpen && (
              <div className="column-chooser-menu" role="menu">
                {columns.map((c) => (
                  <label key={c.id} className="column-chooser-item" data-tip={c.pinned ? t('table.pinnedColumn') : t('table.toggleColumn', { column: c.header })}>
                    <input
                      type="checkbox"
                      checked={c.pinned || !hidden.has(c.id)}
                      disabled={c.pinned}
                      data-tip={c.pinned ? t('table.pinnedColumn') : t('table.toggleColumn', { column: c.header })}
                      onChange={() => setHidden((h) => {
                        const next = new Set(h);
                        if (next.has(c.id)) next.delete(c.id); else next.add(c.id);
                        return next;
                      })}
                    />
                    {c.header}
                  </label>
                ))}
              </div>
            )}
          </div>
          {onRefresh && <IconButton icon="refresh" label={t('common.refresh')} onClick={onRefresh} spin={refreshing} />}
        </div>
      </div>

      <div className="table-scroll">
        {loading && rows.length === 0 ? (
          <div className="loading"><div className="loading-spinner"></div><span>{t('common.loading')}</span></div>
        ) : error ? (
          <div className="empty-state">
            <Icon name="warning" size={28} className="empty-state-icon" />
            <h3 className="empty-state-title">{t('common.loadFailed')}</h3>
            <p className="empty-state-description">{error}</p>
            {onRefresh && <button className="btn btn-primary mt-4" onClick={onRefresh} data-tip={t('common.retryTooltip')}>{t('common.retry')}</button>}
          </div>
        ) : total === 0 ? (
          <div className="empty-state">
            <h3 className="empty-state-title">{filter ? t('table.noMatchesTitle') : emptyTitle}</h3>
            <p className="empty-state-description">{filter ? t('table.noMatches', { filter }) : emptyText}</p>
          </div>
        ) : (
          <table className="table">
            <thead>
              <tr>
                {visible.map((c) => {
                  const active = sort?.id === c.id;
                  const ariaSort = active ? (sort.dir === 'asc' ? 'ascending' : 'descending') : 'none';
                  return (
                    <th key={c.id} style={{ width: c.width, textAlign: c.align }} aria-sort={c.value ? ariaSort : undefined}>
                      {c.value ? (
                        <button type="button" className="th-sort" onClick={() => toggleSort(c.id)} data-tip={c.tooltip ? `${c.tooltip}\n${t('table.sortTooltip')}` : t('table.sortTooltip')}>
                          {c.header}
                          <Icon name={active ? (sort.dir === 'asc' ? 'chevronUp' : 'chevronDown') : 'chevronsUpDown'} size={12} className={active ? '' : 'faint'} />
                        </button>
                      ) : (
                        <span data-tip={c.tooltip}>{c.header}</span>
                      )}
                    </th>
                  );
                })}
              </tr>
            </thead>
            <tbody>
              {pageRows.map((row) => (
                <tr
                  key={rowKey(row)}
                  className={`${rowClassName ? rowClassName(row) : ''} ${onRowClick ? 'clickable' : ''}`}
                  onClick={onRowClick ? (e) => { if (!e.target.closest('button, a, input, select, [data-no-row-click]')) onRowClick(row); } : undefined}
                >
                  {visible.map((c) => (
                    <td key={c.id} className={c.mono ? 'mono' : ''} style={{ textAlign: c.align }}>
                      {c.render ? c.render(row) : (c.value ? c.value(row) : null)}
                    </td>
                  ))}
                </tr>
              ))}
            </tbody>
          </table>
        )}
      </div>
    </div>
  );
}
