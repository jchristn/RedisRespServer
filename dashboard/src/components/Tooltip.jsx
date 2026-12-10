import { useEffect, useRef, useState } from 'react';
import { createPortal } from 'react-dom';
import './Tooltip.css';

// One tooltip layer for the whole app. Any element with data-tip="..." shows it on hover (after a short delay) and on
// keyboard focus, positioned above the element (below when there is no room) and kept inside the viewport. It renders
// in a portal, so table scroll containers and overflow never clip it. Icon-only controls also carry aria-label.
export default function TooltipLayer() {
  const [tip, setTip] = useState(null);
  const timer = useRef(null);
  const current = useRef(null);

  useEffect(() => {
    const show = (el, immediate) => {
      clearTimeout(timer.current);
      current.current = el;
      const run = () => {
        if (current.current !== el || !el.isConnected) return;
        const text = el.getAttribute('data-tip');
        if (!text) return;
        setTip({ text, rect: el.getBoundingClientRect() });
      };
      if (immediate) run();
      else timer.current = setTimeout(run, 250);
    };
    const hide = () => {
      clearTimeout(timer.current);
      current.current = null;
      setTip(null);
    };
    const onOver = (e) => {
      const el = e.target.closest?.('[data-tip]');
      if (el && el !== current.current) show(el, false);
      else if (!el && current.current) hide();
    };
    const onFocus = (e) => {
      const el = e.target.closest?.('[data-tip]');
      if (el && e.target.matches?.(':focus-visible')) show(el, true);
    };
    document.addEventListener('mouseover', onOver);
    document.addEventListener('focusin', onFocus);
    document.addEventListener('focusout', hide);
    document.addEventListener('mousedown', hide);
    const onKey = (e) => { if (e.key === 'Escape') hide(); };
    document.addEventListener('keydown', onKey);
    window.addEventListener('scroll', hide, true);
    return () => {
      document.removeEventListener('mouseover', onOver);
      document.removeEventListener('focusin', onFocus);
      document.removeEventListener('focusout', hide);
      document.removeEventListener('mousedown', hide);
      document.removeEventListener('keydown', onKey);
      window.removeEventListener('scroll', hide, true);
    };
  }, []);

  if (!tip) return null;
  return createPortal(<Bubble tip={tip} />, document.body);
}

function Bubble({ tip }) {
  const ref = useRef(null);
  const [pos, setPos] = useState({ top: -9999, left: -9999, below: false });

  useEffect(() => {
    const el = ref.current;
    if (!el) return;
    const { rect } = tip;
    const w = el.offsetWidth;
    const h = el.offsetHeight;
    const below = rect.top - h - 8 < 4;
    const top = below ? rect.bottom + 8 : rect.top - h - 8;
    const left = Math.min(Math.max(4, rect.left + rect.width / 2 - w / 2), window.innerWidth - w - 4);
    setPos({ top, left, below });
  }, [tip]);

  return (
    <div ref={ref} role="tooltip" className={`tooltip ${pos.below ? 'below' : ''}`} style={{ top: pos.top, left: pos.left }}>
      {tip.text}
    </div>
  );
}
