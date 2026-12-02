import { useEffect } from 'react';
import { useLang } from '../../i18n/lang';

export interface InvalidItem {
  heading: string;
  details?: string;
  errors: string[];
}

// Ventana emergente con los datos invalidados: la usa el submit rechazado
// por el servidor y el botón Validar todo.
export default function ValidationModal({ title, items, onClose }: {
  title: string;
  items: InvalidItem[];
  onClose: () => void;
}) {
  const { t } = useLang();

  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if (e.key === 'Escape') onClose();
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [onClose]);

  return (
    <div className="fixed inset-0 z-50 flex items-center justify-center p-4" role="dialog" aria-modal="true">
      <div className="absolute inset-0 bg-black/70" onClick={onClose} />
      <div className="relative w-full max-w-lg max-h-[80vh] overflow-y-auto bg-gray-900 rounded-lg border-2 border-red-500 p-5 shadow-xl">
        <div className="flex items-center justify-between mb-3">
          <h3 className="text-base font-bold text-red-400">{title}</h3>
          <button
            type="button"
            onClick={onClose}
            aria-label={t('ord.close')}
            className="px-2 py-1 text-gray-400 hover:text-white text-xl leading-none"
          >
            ×
          </button>
        </div>
        <div className="space-y-3">
          {items.map((it, i) => (
            <div key={i} className="bg-gray-800 rounded p-3 border border-gray-700">
              <p className="text-sm font-bold text-gray-200">{it.heading}</p>
              {it.details && <p className="text-xs text-gray-400 mt-1">{it.details}</p>}
              <ul className="mt-2 space-y-1">
                {it.errors.map((e, j) => (
                  <li key={j} className="text-sm text-red-400">• {e}</li>
                ))}
              </ul>
            </div>
          ))}
        </div>
        <button
          type="button"
          onClick={onClose}
          className="mt-4 px-4 py-2 bg-gray-700 text-white text-sm rounded hover:bg-gray-600 transition"
        >
          {t('ord.close')}
        </button>
      </div>
    </div>
  );
}
