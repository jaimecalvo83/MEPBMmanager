import { useState } from 'react';
import { gamesApi } from '../../api/client';
import { useLang } from '../../i18n/lang';
import {
  downloadTextFile,
  snapshotFilename,
  toSnapshotHtml,
  toSnapshotMarkdown,
  type SnapshotDoc,
} from '../../utils/nationSnapshotExport';

// ═══════════════════════════════════════════
// EXPORT SNAPSHOT BUTTON — descarga el snapshot
// de la nación activa (MD / JSON / Print-PDF).
// ═══════════════════════════════════════════
export default function ExportSnapshotButton({ gameId, nationId, turnId }: {
  gameId?: string; nationId?: string; turnId?: string;
}) {
  const { t, lang } = useLang();
  const [open, setOpen] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  if (!gameId || !nationId) return null;

  const fetchSnapshot = async (): Promise<SnapshotDoc> => {
    const { data } = await gamesApi.getNationSnapshot(gameId, nationId, turnId);
    return data as SnapshotDoc;
  };

  const run = async (kind: 'md' | 'json' | 'print') => {
    setBusy(true);
    setError(null);
    setOpen(false);
    try {
      const snap = await fetchSnapshot();
      if (kind === 'json') {
        downloadTextFile(snapshotFilename(snap, 'json'), JSON.stringify(snap, null, 2), 'application/json');
      } else {
        const md = toSnapshotMarkdown(snap, lang);
        if (kind === 'md') {
          downloadTextFile(snapshotFilename(snap, 'md'), md, 'text/markdown');
        } else {
          const html = toSnapshotHtml(snap, lang, md);
          const win = window.open('', '_blank');
          if (!win) throw new Error('popup');
          win.document.write(html);
          win.document.close();
          win.focus();
          setTimeout(() => win.print(), 300);
        }
      }
    } catch {
      setError(t('export.failed'));
    } finally {
      setBusy(false);
    }
  };

  return (
    <div className="relative">
      <button
        onClick={() => setOpen((v) => !v)}
        disabled={busy}
        className="px-4 py-2 bg-gray-700 text-white text-sm font-bold rounded hover:bg-gray-600 transition disabled:opacity-50"
        title={t('export.button')}
      >
        {busy ? t('export.loading') : `⤓ ${t('export.button')}`}
      </button>
      {open && !busy && (
        <div className="absolute right-0 mt-1 w-44 bg-gray-800 border border-gray-700 rounded shadow-xl z-20 overflow-hidden">
          {(['md', 'json', 'print'] as const).map((k) => (
            <button
              key={k}
              onClick={() => run(k)}
              className="w-full text-left px-4 py-2 text-sm text-gray-200 hover:bg-gray-700 transition"
            >
              {k === 'md' ? t('export.markdown') : k === 'json' ? t('export.json') : t('export.print')}
            </button>
          ))}
        </div>
      )}
      {error && <span className="ml-2 text-red-400 text-xs">{error}</span>}
    </div>
  );
}
