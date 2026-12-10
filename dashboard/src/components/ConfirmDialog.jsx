import { useState } from 'react';
import Modal from './Modal';
import { useLocale } from '../i18n';

// Confirmation for destructive actions. onConfirm may be async; the dialog stays open (and disabled) until it settles.
export default function ConfirmDialog({ isOpen, title, message, confirmLabel, onConfirm, onClose, danger = true }) {
  const { t } = useLocale();
  const [busy, setBusy] = useState(false);

  const confirm = async () => {
    setBusy(true);
    try {
      await onConfirm();
    } finally {
      setBusy(false);
    }
  };

  return (
    <Modal isOpen={isOpen} onClose={busy ? () => {} : onClose} title={title}>
      <p className="confirm-message">{message}</p>
      <div className="modal-footer">
        <button type="button" className="btn btn-secondary" onClick={onClose} disabled={busy} data-tip={t('common.cancelTooltip')}>
          {t('common.cancel')}
        </button>
        <button type="button" className={`btn ${danger ? 'btn-danger' : 'btn-primary'}`} onClick={confirm} disabled={busy} data-tip={confirmLabel}>
          {confirmLabel}
        </button>
      </div>
    </Modal>
  );
}
