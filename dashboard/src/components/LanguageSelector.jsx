import { useLocale, setActiveLocale, pseudoEnabled } from '../i18n';
import { selectableLocales } from '../i18n/locales';
import Icon from './Icon';
import './LanguageSelector.css';

// Language picker: autonyms, applies immediately, persisted. Used on the login page and in the top bar.
export default function LanguageSelector() {
  const { t, locale } = useLocale();
  const locales = selectableLocales(pseudoEnabled());

  return (
    <label className="lang-select" data-tip={t('language.tooltip')}>
      <Icon name="globe" size={16} />
      <span className="sr-only">{t('language.label')}</span>
      <select
        value={locale}
        onChange={(e) => setActiveLocale(e.target.value)}
        aria-label={t('language.label')}
        data-tip={t('language.tooltip')}
      >
        {locales.map((l) => (
          <option key={l.code} value={l.code} lang={l.pseudo ? undefined : l.code} dir={l.dir}>
            {l.native}
          </option>
        ))}
      </select>
    </label>
  );
}
