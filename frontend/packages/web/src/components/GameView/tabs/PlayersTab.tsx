import { useQuery } from 'react-query';
import { gamesApi } from '../../../api/client';
import { useLang, nationName as trNation, sideLabel } from '../../../i18n/lang';


// ═══════════════════════════════════════════
// PLAYERS TAB — quién juega y con qué nación.
// ═══════════════════════════════════════════
export default function PlayersTab({ gameId, allNations }: { gameId: string; allNations: any[] }) {
  const { t: tr, lang } = useLang();
  const { data, isLoading } = useQuery(
    ['game-players', gameId],
    async () => {
      const { data } = await gamesApi.getPlayers(gameId);
      return data as { players: any[] };
    },
    { enabled: !!gameId }
  );

  if (isLoading) return <div className="text-gray-400">{tr('rep.loading')}</div>;
  const players = data?.players ?? [];
  if (players.length === 0) return <div className="text-gray-400">{tr('players.none')}</div>;

  const colorOf = (nationId: string | null) =>
    (allNations || []).find((n: any) => n.id === nationId)?.color ?? '#6b7280';

  return (
    <div className="bg-gray-800 rounded-lg border border-gray-700 overflow-hidden">
      <table className="w-full">
        <thead>
          <tr className="text-left text-xs text-gray-500 uppercase">
            <th className="px-4 py-2">{tr('players.thUser')}</th>
            <th className="px-4 py-2">{tr('players.thNation')}</th>
            <th className="px-4 py-2">{tr('players.thSide')}</th>
          </tr>
        </thead>
        <tbody className="divide-y divide-gray-700">
          {players.map((p: any) => (
            <tr key={p.id} className="hover:bg-gray-750">
              <td className="px-4 py-2 text-sm text-white">
                {p.username ?? p.email}
                {!p.isReady && (
                  <span className="ml-2 text-xs text-yellow-400">({tr('players.unconfirmed')})</span>
                )}
              </td>
              <td className="px-4 py-2 text-sm text-gray-200">
                {p.nationName ? (
                  <span className="flex items-center gap-2">
                    <span className="w-3 h-3 rounded-full inline-block" style={{ backgroundColor: colorOf(p.nationId) }} />
                    {trNation(p.nationName, lang)}
                  </span>
                ) : (
                  <span className="text-gray-500 italic">{tr('players.noNation')}</span>
                )}
              </td>
              <td className="px-4 py-2 text-sm text-gray-400">
                {p.allegiance ? sideLabel(p.allegiance, tr) : '—'}
              </td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  );
}
