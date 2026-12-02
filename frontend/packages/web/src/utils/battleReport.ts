// ═══════════════════════════════════════════
// Parseo de informes de batalla a bloques legibles.
// Los Result son texto libre histórico (inglés): desenlace + detalle.
// Se extrae: desenlace, cabecera, rondas y notas, sin inventar nada.
// ═══════════════════════════════════════════

export interface ParsedBattle {
  outcome: string;
  winner: string | null;
  loser: string | null;
  isDuel: boolean;
  header: string[];
  rounds: string[];
  notes: string[];
}

const ROUND_RE = /^R\d+\s*:/;
const OUTCOME_RE = /defeats|wins after|Mutual destruction|Naval draw|Siege (successful|repelled)/;

function splitDuelGlue(lines: string[]): string[] {
  const out: string[] = [];
  for (const line of lines) {
    const idx = line.indexOf('Duel:');
    if (idx > 0) {
      const before = line.slice(0, idx).trim();
      const after = line.slice(idx).trim();
      if (before) out.push(before);
      if (after) out.push(after);
    } else {
      out.push(line);
    }
  }
  return out;
}

export function parseBattleResult(result: string | null | undefined): ParsedBattle {
  const empty: ParsedBattle = { outcome: '', winner: null, loser: null, isDuel: false, header: [], rounds: [], notes: [] };
  if (!result || !result.trim()) return empty;
  const lines = splitDuelGlue(result.split(/\r?\n/).map((l) => l.trim()).filter(Boolean));
  if (lines.length === 0) return empty;

  const rounds = lines.filter((l) => ROUND_RE.test(l));
  const outcomeIdx = lines.findIndex((l) => OUTCOME_RE.test(l));
  const outcome = outcomeIdx >= 0 ? lines[outcomeIdx] : lines[0];

  const header: string[] = [];
  const notes: string[] = [];
  lines.forEach((l, i) => {
    if (i === outcomeIdx || ROUND_RE.test(l)) return;
    if (/^Outcome:\s*/.test(l)) {
      const rest = l.replace(/^Outcome:\s*/, '').trim();
      if (rest && rest !== outcome) notes.push(rest);
      return;
    }
    // Cabecera descriptiva (fuerzas, terreno) vaya donde vaya.
    if (/^(Duel|Naval battle of|Battle of)\b/i.test(l)) {
      header.push(l);
      return;
    }
    if (l === outcome && i !== 0) return;
    if (i === 0 && outcomeIdx !== 0) {
      header.push(l);
      return;
    }
    // El desenlace ya va destacado arriba; si se repite, no duplicar.
    if (l === outcome) return;
    (i < (outcomeIdx < 0 ? 0 : outcomeIdx) ? header : notes).push(l);
  });

  let winner: string | null = null;
  let loser: string | null = null;
  let m = outcome.match(/^(.*?)\s+defeats\s+(.*?)(?:\s+\(|$)/);
  if (m) {
    winner = m[1].trim() || null;
    loser = m[2].trim() || null;
  } else if ((m = outcome.match(/^Attacker\s+(.*?)\s+wins after/)) !== null) {
    winner = m[1].trim() || null;
  } else if ((m = outcome.match(/^Defender\s+(.*?)\s+wins after/)) !== null) {
    winner = m[1].trim() || null;
  } else if ((m = outcome.match(/^(.*?)\s+navy wins after/)) !== null) {
    winner = m[1].trim() || null;
  }
  const isDuel = winner !== null && /defeats/.test(outcome);

  return { outcome, winner, loser, isDuel, header, rounds, notes };
}

// Victoria desde mi punto de vista (solo fiable en duelos: el ganador es
// un personaje). En batallas de ejércitos el texto nombra ejércitos.
export function myBattleVictory(
  parsed: ParsedBattle,
  side: string | undefined,
  character: string | null | undefined
): boolean | null {
  if (!parsed.isDuel || !parsed.winner || !character) return null;
  const mine = parsed.winner === character;
  return side === 'defense' ? !mine : mine;
}
