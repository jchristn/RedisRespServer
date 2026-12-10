import { useEffect, useState } from 'react';
import { useLocale } from '../i18n';
import CopyableText from './CopyableText';
import Icon from './Icon';
import './ExternalServicesCard.css';

// Links operators to Grafana and the rest of the observability stack, with browser-reachable URLs and local
// development credentials. The list comes from the dashboard backend (env-configurable). Each service has a stable
// id; its name and description are localized here (services.<id>.*), falling back to the backend's English text.
export default function ExternalServicesCard() {
  const { t } = useLocale();
  const [services, setServices] = useState(null);
  const [error, setError] = useState(false);

  useEffect(() => {
    let cancelled = false;
    fetch('/api/observability/services')
      .then((res) => (res.ok ? res.json() : Promise.reject(new Error(`HTTP ${res.status}`))))
      .then((data) => {
        if (!cancelled) setServices(Array.isArray(data) ? data : []);
      })
      .catch(() => {
        if (!cancelled) setError(true);
      });
    return () => {
      cancelled = true;
    };
  }, []);

  const nameOf = (svc) => t(`services.${svc.id}.name`, { defaultValue: svc.name });
  const descriptionOf = (svc) => t(`services.${svc.id}.description`, { defaultValue: svc.description || '' });

  return (
    <section className="info-section external-services">
      <h2 className="info-section-title">{t('services.title')}</h2>
      {error && <p className="external-services-empty">{t('services.unavailable')}</p>}
      {!error && services === null && <p className="external-services-empty">{t('common.loading')}</p>}
      {!error && services !== null && services.length === 0 && (
        <p className="external-services-empty">{t('services.none')}</p>
      )}
      {!error && services !== null && services.length > 0 && (
        <div className="external-services-list">
          {services.map((svc) => (
            <div key={svc.id || svc.name} className="external-service">
              <div className="external-service-header">
                <a className="external-service-name" href={svc.url} target="_blank" rel="noopener noreferrer"
                  data-tip={t('services.openTooltip', { name: nameOf(svc) })}>
                  {nameOf(svc)} <Icon name="external" size={12} className="icon-flip-rtl" />
                </a>
                <span className="external-service-description">{descriptionOf(svc)}</span>
              </div>
              <div className="external-service-details">
                <CopyableText text={svc.url} />
                {svc.username && (
                  <span className="external-service-credentials">
                    <span className="external-service-label">{t('services.user')}</span>
                    <code className="external-service-token">{svc.username}</code>
                    <span className="external-service-label">{t('services.password')}</span>
                    <code className="external-service-token">{svc.password}</code>
                  </span>
                )}
              </div>
            </div>
          ))}
          <p className="external-services-note">{t('services.credentialsNote')}</p>
        </div>
      )}
    </section>
  );
}
