import { describe, expect, it } from 'vitest';
import { myBattleVictory, parseBattleResult } from './battleReport';

const DUEL = [
  'Aragorn defeats Witch King (CR 90 vs 85, 3 rounds); Witch King slain, -40 health, +5 best skillDuel: Aragorn (CR 90, health 100) vs Witch King (CR 85, health 100). Each round: 1d100 + CR.',
  'R1: Aragorn 120 vs Witch King 100 → Witch King -15 (85 left)',
  'R2: Aragorn 110 vs Witch King 115 → Aragorn -5 (95 left)',
  'Outcome: Aragorn defeats Witch King (CR 90 vs 85, 3 rounds); Witch King slain, -40 health, +5 best skill',
].join('\n');

describe('parseBattleResult', () => {
  it('separa desenlace, cabecera y rondas del duelo pegado', () => {
    const p = parseBattleResult(DUEL);
    expect(p.outcome).toContain('Aragorn defeats Witch King');
    expect(p.winner).toBe('Aragorn');
    expect(p.loser).toBe('Witch King');
    expect(p.isDuel).toBe(true);
    expect(p.header).toHaveLength(1);
    expect(p.header[0].startsWith('Duel:')).toBe(true);
    expect(p.rounds).toHaveLength(2);
  });

  it('mi victoria solo se calcula en duelos', () => {
    const p = parseBattleResult(DUEL);
    expect(myBattleVictory(p, 'attack', 'Aragorn')).toBe(true);
    expect(myBattleVictory(p, 'attack', 'Witch King')).toBe(false);
    // En defensa el atacante es el rival: si gana él, pierdo yo.
    expect(myBattleVictory(p, 'defense', 'Aragorn')).toBe(false);
    const army = parseBattleResult('Attacker Gondor Army wins after 5 rounds (100 casualties vs 200); defender destroyed');
    expect(myBattleVictory(army, 'attack', 'Boromir')).toBe(null);
  });

  it('batalla de ejércitos sin rondas no rompe', () => {
    const p = parseBattleResult('Mutual destruction after 4 rounds (no survivors)');
    expect(p.outcome).toContain('Mutual destruction');
    expect(p.rounds).toHaveLength(0);
    expect(p.winner).toBe(null);
  });

  it('vacío no rompe', () => {
    expect(parseBattleResult('').outcome).toBe('');
    expect(parseBattleResult(null).rounds).toHaveLength(0);
  });
});
