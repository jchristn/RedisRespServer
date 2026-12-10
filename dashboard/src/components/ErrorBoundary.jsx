import { Component } from 'react';
import i18next from '../i18n';
import Icon from './Icon';

// Render errors are caught here. Class components cannot use hooks, so text comes from i18next directly.
export default class ErrorBoundary extends Component {
  constructor(props) {
    super(props);
    this.state = { hasError: false, error: null, errorInfo: null };
  }

  static getDerivedStateFromError(error) {
    return { hasError: true, error };
  }

  componentDidCatch(error, errorInfo) {
    this.setState({ errorInfo });
    console.error('React Error Boundary caught an error:', error, errorInfo);
  }

  render() {
    if (!this.state.hasError) return this.props.children;
    const t = i18next.t.bind(i18next);
    return (
      <div className="error-boundary">
        <div className="empty-state">
          <Icon name="warning" size={32} className="empty-state-icon" />
          <h3 className="empty-state-title">{t('errors.renderTitle')}</h3>
          <p className="empty-state-description">{this.state.error?.message || t('errors.UNKNOWN')}</p>
          {this.state.errorInfo && (
            <details className="error-details">
              <summary data-tip={t('errors.detailsTooltip')}>{t('errors.details')}</summary>
              <pre className="code-block" dir="ltr">
                {this.state.error?.stack}
                {'\n\n'}
                {this.state.errorInfo.componentStack}
              </pre>
            </details>
          )}
          <button className="btn btn-primary mt-4" onClick={() => window.location.reload()} data-tip={t('errors.reloadTooltip')}>
            {t('errors.reload')}
          </button>
        </div>
      </div>
    );
  }
}
