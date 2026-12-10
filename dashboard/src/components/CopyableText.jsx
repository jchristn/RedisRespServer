import { useState } from 'react';
import { useLocale } from '../i18n';
import Icon from './Icon';
import './CopyableText.css';

// A value with a copy control. The icon swaps to a check for 1.5s; the button keeps its size, so nothing shifts.
export default function CopyableText({ text, truncate = false }) {
  const { t } = useLocale();
  const [copied, setCopied] = useState(false);

  const handleCopy = async (e) => {
    e.stopPropagation();
    try {
      await navigator.clipboard.writeText(text);
      setCopied(true);
      setTimeout(() => setCopied(false), 1500);
    } catch {
      // clipboard needs a secure context or permission; the value stays selectable
    }
  };

  const label = copied ? t('common.copied') : t('common.copyTooltip', { value: text });
  return (
    <span className={`copyable-text ${truncate ? 'truncate' : ''}`}>
      <span className="copyable-value mono" dir="ltr" data-tip={truncate ? text : undefined}>{text}</span>
      <button type="button" className={`copy-btn ${copied ? 'copied' : ''}`} onClick={handleCopy} aria-label={label} data-tip={label}>
        <Icon name={copied ? 'check' : 'copy'} size={13} />
      </button>
    </span>
  );
}
