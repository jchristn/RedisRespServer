// Turns an error into localized text. Backend errors carry a stable code (errors.<CODE> in the catalogs); the Redis
// server's own reply text (WRONGPASS, NOPERM ...) is protocol output and is shown verbatim as the detail.
const DETAIL_CODES = new Set(['SERVER_ERROR', 'LOGIN_FAILED', 'BAD_TARGET']);

export function errorText(t, err) {
  if (!err) return '';
  if (typeof err === 'string') return err;
  const code = err.code;
  if (code) {
    const known = t(`errors.${code}`, { ...err.params, defaultValue: '' });
    if (known) {
      return DETAIL_CODES.has(code) && err.message && err.message !== code
        ? t('errors.withDetail', { message: known, detail: err.message })
        : known;
    }
  }
  return err.message || t('errors.UNKNOWN');
}
