import Icon from './Icon';

// An icon-only control. `label` is required: it is the accessible name and the hover/focus tooltip.
export default function IconButton({ icon, label, onClick, href, danger = false, disabled = false, spin = false, size = 18, className = '', type = 'button' }) {
  const classes = `btn-icon ${danger ? 'btn-icon-danger' : ''} ${spin ? 'spinning' : ''} ${className}`;
  if (href) {
    return (
      <a className={classes} href={href} target="_blank" rel="noopener noreferrer" aria-label={label} data-tip={label}>
        <Icon name={icon} size={size} />
      </a>
    );
  }
  return (
    <button type={type} className={classes} onClick={onClick} disabled={disabled} aria-label={label} data-tip={label}>
      <Icon name={icon} size={size} />
    </button>
  );
}
