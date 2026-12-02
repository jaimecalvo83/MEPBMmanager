import { useEffect, useState } from 'react';
import { useQuery } from 'react-query';
import { gamesApi } from '../../../api/client';
import { orderName } from '../../Orders/OrderInfoTip';
import { parseBattleResult, myBattleVictory } from '../../../utils/battleReport';
import { useLang, nationName as trNation, seasonLabel, statusLabel } from '../../../i18n/lang';

// ═══════════════════════════════════════════
// REPORTS TAB — informe de TURNO por nación.
// No repite otras pestañas: economía del turno, miscelánea, mercado,
// avisos, batallas, especiales y órdenes por personaje.
// ═══════════════════════════════════════════
function Section({ title, children }: { title: string; children: any }) {
  return (
    <div className="bg-gray-800 rounded-lg p-4 border border-gray-700">
      <h3 className="text-md font-bold text-mepbm-gold mb-3">{title}</h3>
      {children}
    </div>
  );
}

function sectionTitle(key: string | undefined, fallback: string, tr: any): string {
  switch (key) {
    case 'economy': return tr('rep.secEconomy');
    case 'misc': return tr('rep.secMisc');
    case 'market': return tr('rep.secMarket');
    case 'warnings': return tr('rep.secWarnings');
    case 'battles': return tr('rep.secBattles');
    case 'specials': return tr('rep.secSpecials');
    case 'orders': return tr('rep.secOrders');
    default: return fallback || key || '';
  }
}

function warnLabel(kind: string | undefined, tr: any): string {
  switch (kind) {
    case 'sieged': return tr('rep.warnSieged');
    case 'loyalty': return tr('rep.warnLoyalty');
    case 'hunger': return tr('rep.warnHunger');
    case 'forced': return tr('rep.warnForced');
    case 'eliminated': return tr('rep.warnEliminated');
    default: return kind || '';
  }
}

export default function ReportsTab({ gameId, turns, allNations, initialNationId }: {
  gameId: string; turns: any[]; allNations?: any[]; initialNationId?: string;
}) {
  const { t: tr, lang } = useLang();
  const nations = (allNations || []).slice().sort((a: any, b: any) =>
    String(a.name ?? '').localeCompare(String(b.name ?? '')));
  const [selectedTurnId, setSelectedTurnId] = useState<string | null>(turns[0]?.id ?? null);
  // La nación la marca la barra lateral (initialNationId); sin desplegable aquí.
  const selectedNationId = initialNationId ?? nations[0]?.id ?? null;
  useEffect(() => {
    if (!turns.some((t: any) => t.id === selectedTurnId)) setSelectedTurnId(turns[0]?.id ?? null);
  }, [turns, selectedTurnId]);

  const activeTurn = turns.find((t: any) => t.id === selectedTurnId) ?? turns[0] ?? null;
  const activeNation = nations.find((n: any) => n.id === selectedNationId) ?? nations[0] ?? null;

  const { data, isLoading, isError } = useQuery(
    ['turn-report', gameId, activeTurn?.id, activeNation?.id, lang],
    async () => {
      const { data } = await gamesApi.getTurnReport(gameId, activeTurn!.id, activeNation!.id);
      return data as { turn: any; game: any; nation: any; sections: any[] };
    },
    { enabled: !!gameId && !!activeTurn?.id && !!activeNation?.id, retry: false }
  );

  if (turns.length === 0) {
    return <div className="text-gray-400">{tr('rep.noTurns')}</div>;
  }

  const secByKey = (k: string) => data?.sections?.find((s: any) => s.key === k || s.Key === k);
  const res = ['timber', 'leather', 'bronze', 'steel', 'mithril', 'mounts', 'food'];

  return (
    <div className="space-y-4">
      {/* Turnos */}
      <div className="flex gap-3 flex-wrap items-center">
        <div className="flex gap-2 flex-wrap">
          {turns.map((t: any) => (
            <button
              key={t.id}
              onClick={() => setSelectedTurnId(t.id)}
              className={`px-4 py-2 rounded text-sm font-semibold transition ${
                t.id === activeTurn?.id
                  ? 'bg-mepbm-gold text-gray-900'
                  : 'bg-gray-800 text-gray-300 hover:bg-gray-700 border border-gray-700'
              }`}
            >
              {tr('rep.turnBtn', { n: t.number, s: seasonLabel(t.season, tr), st: statusLabel(t.status, tr) })}
            </button>
          ))}
        </div>
      </div>

      {isLoading && <div className="text-gray-400">{tr('rep.loading')}</div>}
      {activeNation && activeTurn && !isLoading && !isError && (
        <h2 className="text-lg font-bold text-white">
          {trNation(activeNation.name, lang)}
          <span className="ml-2 font-normal text-sm text-gray-400">
            {tr('rep.turnBtn', { n: activeTurn.number, s: seasonLabel(activeTurn.season, tr), st: statusLabel(activeTurn.status, tr) })}
          </span>
        </h2>
      )}
      {data && <p className="text-[11px] text-gray-600">{tr('rep.historyNote')}</p>}
      {isError && <div className="text-red-400">{tr('rep.loadFail')}</div>}
      {data && (!data.sections || data.sections.length === 0) && (
        <div className="text-gray-400">{tr('rep.noResults')}</div>
      )}

      {data && data.sections && (
        <div className="space-y-4">
          {/* 1. Economía del turno */}
          {(() => {
            const s = secByKey('economy');
            if (!s) return null;
            const e = s.entries?.[0] ?? s.Entries?.[0];
            if (!e) return null;
            if (e.nodata ?? e.Nodata) {
              return (
                <Section title={sectionTitle('economy', s.title ?? s.Title, tr)}>
                  <div className="text-gray-500 text-sm">{tr('rep.noLedger')}</div>
                </Section>
              );
            }
            const open = e.opening ?? e.Opening ?? {};
            const close = e.closing ?? e.Closing ?? {};
            const prod = e.prod ?? e.Prod ?? {};
            const bought = e.marketBought ?? e.MarketBought ?? [];
            const sold = e.marketSold ?? e.MarketSold ?? [];
            const glossary: Array<[string, number, string]> = [
              [tr('rep.incTax'), e.income ?? e.Income ?? 0, 'text-green-400'],
              [tr('rep.incMarket'), e.marketEarned ?? e.MarketEarned ?? 0, 'text-green-400'],
              [tr('rep.expUpkeep'), -(e.upkeep ?? e.Upkeep ?? 0), 'text-red-400'],
              [tr('rep.expMarket'), -(e.marketSpent ?? e.MarketSpent ?? 0), 'text-red-400'],
              [tr('rep.expOrders'), e.otherOrders ?? e.OtherOrders ?? 0, 'text-gray-300'],
            ];
            return (
              <Section title={sectionTitle('economy', s.title ?? s.Title, tr)}>
                <div className="grid md:grid-cols-2 gap-4">
                  <div>
                    {glossary.map(([label, v, cls], i) => (
                      <div key={i} className="flex justify-between border-b border-gray-700/50 py-1 text-sm">
                        <span className="text-gray-400">{label}</span>
                        <span className={`font-mono ${cls}`}>{v > 0 ? `+${v}` : `${v}`} {tr('rep.thGold')}</span>
                      </div>
                    ))}
                    {(e.forced ?? e.Forced) && (
                      <p className="text-xs text-yellow-400 mt-2">{e.forced ?? e.Forced}</p>
                    )}
                    <p className="text-xs text-gray-500 mt-2">
                      {tr('rep.prodBase')}: {['timber', 'leather', 'bronze', 'steel'].map((k) => `${k} +${prod[k] ?? 0}`).join(' · ')}
                    </p>
                    <p className="text-xs text-gray-500">
                      {tr('rep.foodUsed')}: {e.foodUsed ?? e.FoodUsed ?? 0}
                    </p>
                    {(bought.length > 0 || sold.length > 0) && (
                      <p className="text-xs text-gray-500 mt-1">
                        {sold.map((m: any) => `+${m.money ?? 0} (${m.amount ?? 0} ${m.product ?? ''})`).join(' · ')}
                        {bought.length > 0 && sold.length > 0 ? ' / ' : ''}
                        {bought.map((m: any) => `-${m.money ?? 0} (${m.amount ?? 0} ${m.product ?? ''})`).join(' · ')}
                      </p>
                    )}
                  </div>
                  <div>
                    <p className="text-xs text-gray-500 uppercase mb-1">{tr('rep.treasury')}</p>
                    <table className="w-full text-sm">
                      <tbody className="divide-y divide-gray-700">
                        {['gold', ...res].map((k) => (
                          <tr key={k} className="text-gray-200">
                            <td className="py-1 pr-3 capitalize">{k}</td>
                            <td className="py-1 pr-3 text-right font-mono text-gray-500">{open[k] ?? 0}</td>
                            <td className="py-1 text-right font-mono">{close[k] ?? 0}</td>
                          </tr>
                        ))}
                      </tbody>
                    </table>
                  </div>
                </div>
              </Section>
            );
          })()}

          {/* 2. Miscelánea */}
          {(() => {
            const s = secByKey('misc');
            if (!s) return null;
            const m = s.entries?.[0] ?? s.Entries?.[0];
            if (!m) return null;
            const rows: Array<[string, any]> = [
              [tr('rep.catTax'), `${m.taxRate ?? m.TaxRate ?? 0}%`],
              [tr('rep.expUpkeep'), m.upkeep ?? m.Upkeep ?? 0],
              [tr('rep.expRevenue'), m.expectedRevenue ?? m.ExpectedRevenue ?? 0],
              [tr('stand.vp'), m.victoryPoints ?? m.VictoryPoints ?? 0],
            ];
            return (
              <Section title={sectionTitle('misc', s.title ?? s.Title, tr)}>
                <div className="space-y-1 text-sm">
                  {rows.map(([label, v], i) => (
                    <div key={i} className="flex justify-between border-b border-gray-700/50 py-1">
                      <span className="text-gray-400">{label}</span>
                      <span className="text-gray-200 font-mono">{v}</span>
                    </div>
                  ))}
                </div>
              </Section>
            );
          })()}

          {/* 3. Mercado */}
          {(() => {
            const s = secByKey('market');
            if (!s) return null;
            const entries = s.entries ?? s.Entries ?? [];
            return (
              <Section title={sectionTitle('market', s.title ?? s.Title, tr)}>
                <table className="w-full text-sm">
                  <thead>
                    <tr className="text-left text-xs text-gray-500 uppercase">
                      <th className="py-1 pr-3">{tr('rep.thProduct')}</th>
                      <th className="py-1 pr-3 text-right">{tr('rep.thAvailable')}</th>
                      <th className="py-1 text-right">{tr('rep.thPrice')}</th>
                    </tr>
                  </thead>
                  <tbody className="divide-y divide-gray-700">
                    {entries.map((m: any, j: number) => (
                      <tr key={j} className="text-gray-200">
                        <td className="py-1 pr-3">{m.product ?? m.Product}</td>
                        <td className="py-1 pr-3 text-right font-mono text-gray-400">{m.available ?? m.Available}</td>
                        <td className="py-1 text-right font-mono">{m.price ?? m.Price ?? m.sell ?? m.Sell}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </Section>
            );
          })()}

          {/* 4. Avisos */}
          {(() => {
            const s = secByKey('warnings');
            if (!s) return null;
            const entries = s.entries ?? s.Entries ?? [];
            return (
              <Section title={sectionTitle('warnings', s.title ?? s.Title, tr)}>
                {entries.length === 0 && <div className="text-gray-500 text-sm">{tr('rep.noWarnings')}</div>}
                <div className="space-y-1">
                  {entries.map((w: any, j: number) => (
                    <div key={j} className="bg-yellow-900/20 rounded px-3 py-2 border border-yellow-800/50 text-sm flex gap-2 flex-wrap items-baseline">
                      <span className="font-bold text-yellow-300">{warnLabel(w.kind ?? w.Kind, tr)}</span>
                      {(w.name ?? w.Name) && <span className="text-white">{w.name ?? w.Name}</span>}
                      {(w.size ?? w.Size) && <span className="text-gray-500 text-xs">({w.size ?? w.Size})</span>}
                      {(w.loyalty ?? w.Loyalty) != null && <span className="text-gray-400 font-mono">{w.loyalty ?? w.Loyalty}</span>}
                      {(w.detail ?? w.Detail) && <span className="text-gray-300">— {w.detail ?? w.Detail}</span>}
                    </div>
                  ))}
                </div>
              </Section>
            );
          })()}

          {/* 5. Batallas */}
          {(() => {
            const s = secByKey('battles');
            if (!s) return null;
            const entries = s.entries ?? s.Entries ?? [];
            return (
              <Section title={sectionTitle('battles', s.title ?? s.Title, tr)}>
                {entries.length === 0 && <div className="text-gray-500 text-sm">{tr('rep.noBattles')}</div>}
                <div className="space-y-3">
                  {entries.map((b: any, j: number) => {
                    const character = b.character ?? b.Character ?? '?';
                    const code = b.code ?? b.Code;
                    const side = b.side ?? b.Side;
                    const parsed = parseBattleResult(b.result ?? b.Result ?? '');
                    const victory = myBattleVictory(parsed, side, character);
                    const banner = victory === true
                      ? 'border-green-700 bg-green-950/30'
                      : victory === false
                        ? 'border-red-800 bg-red-950/30'
                        : 'border-gray-700';
                    return (
                      <div key={j} className={`bg-gray-900 rounded-lg px-4 py-3 border ${banner}`}>
                        <div className="flex items-center gap-2 flex-wrap">
                          <span aria-hidden>⚔️</span>
                          <span className="font-bold text-white">{character}</span>
                          <span className="text-xs text-mepbm-gold">[{code}] {orderName(code, lang)}</span>
                          <span className={`text-[11px] font-bold px-1.5 py-0.5 rounded ${side === 'defense' ? 'bg-orange-900 text-orange-200' : 'bg-blue-900 text-blue-200'}`}>
                            {side === 'defense' ? tr('rep.defense') : tr('rep.attack')}
                          </span>
                        </div>
                        {parsed.outcome && (
                          <p className="mt-2 text-sm font-semibold text-amber-100">{parsed.outcome}</p>
                        )}
                        {parsed.header.map((h: string, k: number) => (
                          <p key={k} className="mt-1 text-xs text-gray-400">{h}</p>
                        ))}
                        {parsed.rounds.length > 0 && (
                          <details className="mt-2">
                            <summary className="cursor-pointer text-xs text-gray-400 hover:text-gray-200">
                              {tr('rep.rounds', { n: parsed.rounds.length })}
                            </summary>
                            <ol className="mt-1.5 space-y-0.5 font-mono text-[12px] text-gray-400 list-none pl-0">
                              {parsed.rounds.map((r: string, k: number) => (
                                <li key={k} className="border-l-2 border-gray-700 pl-2">{r}</li>
                              ))}
                            </ol>
                          </details>
                        )}
                        {parsed.notes.map((n: string, k: number) => (
                          <p key={k} className="mt-1 text-xs text-gray-500">{n}</p>
                        ))}
                      </div>
                    );
                  })}
                </div>
              </Section>
            );
          })()}

          {/* 6. Especiales */}
          {(() => {
            const s = secByKey('specials');
            if (!s) return null;
            const entries = s.entries ?? s.Entries ?? [];
            return (
              <Section title={sectionTitle('specials', s.title ?? s.Title, tr)}>
                {entries.length === 0 && <div className="text-gray-500 text-sm">{tr('rep.noSpecials')}</div>}
                <div className="space-y-2">
                  {entries.map((e: any, j: number) => (
                    <div key={j} className="bg-gray-900 rounded px-3 py-2 border border-gray-700 text-sm text-gray-300">
                      {(e.kind ?? e.Kind) === 'encounter' ? (
                        <span>◇ {e.locationHex ?? e.LocationHex} · {e.type ?? e.Type}: {e.description ?? e.Description}</span>
                      ) : (e.kind ?? e.Kind) === 'event' ? (
                        <span>◆ {e.type ?? e.Type}: {e.data ?? e.Data}</span>
                      ) : (
                        <span>{e.message ?? e.Message ?? ''}</span>
                      )}
                    </div>
                  ))}
                </div>
              </Section>
            );
          })()}

          {/* 7. Órdenes por personaje */}
          {(() => {
            const s = secByKey('orders');
            if (!s) return null;
            const entries = s.entries ?? s.Entries ?? [];
            return (
              <Section title={sectionTitle('orders', s.title ?? s.Title, tr)}>
                {entries.length === 0 && <div className="text-gray-500 text-sm">{tr('rep.noResults')}</div>}
                <div className="space-y-4">
                  {entries.map((c: any, i: number) => {
                    const list = ((c.orders ?? c.Orders) || []) as any[];
                    return (
                      <div key={i}>
                        <h4 className="text-sm font-bold text-white mb-1.5">
                          {c.character ?? c.Character ?? '?'}
                          <span className="ml-2 font-normal text-xs text-gray-500">{list.length}</span>
                        </h4>
                        <ol className="space-y-1.5">
                          {list.map((o: any, j: number) => {
                            const st = o.status ?? o.Status ?? '';
                            const badge = st === 'resolved'
                              ? 'bg-green-700 text-green-100'
                              : st === 'failed' ? 'bg-red-700 text-red-100' : null;
                            const text = o.result ?? o.Result ?? '';
                            return (
                              <li key={j} className="bg-gray-900 rounded px-3 py-2 border border-gray-700 flex gap-2.5 items-start">
                                <span className="text-xs font-mono text-gray-500 mt-0.5 w-6 shrink-0 text-right">
                                  {o.orderNum ?? o.OrderNum ?? j + 1}
                                </span>
                                <div className="flex-1 min-w-0">
                                  <div className="flex items-center gap-2 flex-wrap">
                                    {badge && (
                                      <span className={`text-xs font-bold px-1.5 py-0.5 rounded ${badge}`}>
                                        {st === 'resolved' ? '✓' : '✗'}
                                      </span>
                                    )}
                                    {(o.code ?? o.Code) > 0 && (
                                      <span className="text-sm text-mepbm-gold">[{o.code ?? o.Code}] {orderName(o.code ?? o.Code, lang)}</span>
                                    )}
                                  </div>
                                  {text ? (
                                    <>
                                      <p className="text-sm text-gray-300 mt-0.5 whitespace-pre-wrap">{text}</p>
                                      {(o.summarized ?? o.Summarized) === true && (
                                        <p className="text-xs text-gray-500 italic mt-0.5">{tr('rep.seeBattles')}</p>
                                      )}
                                    </>
                                  ) : (
                                    <p className="text-xs text-gray-600 italic mt-0.5">{tr('rep.hold')}</p>
                                  )}
                                </div>
                              </li>
                            );
                          })}
                        </ol>
                      </div>
                    );
                  })}
                </div>
              </Section>
            );
          })()}
        </div>
      )}
    </div>
  );
}
