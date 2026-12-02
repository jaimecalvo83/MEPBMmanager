// ═══════════════════════════════════════════
// Export del snapshot de nación a documento.
// El backend ya devuelve todo estructurado por nación; aquí solo se
// formatea a Markdown / HTML imprimible y se descarga.
// ═══════════════════════════════════════════

import { parseBattleResult } from './battleReport';

export interface SnapshotDoc {
  exportedAt?: string;
  lang?: string;
  game?: any;
  turn?: any;
  nation?: any;
  totals?: any;
  treasury?: any;
  populationCentres?: any[];
  armies?: any[];
  navies?: any[];
  characters?: any[];
  companies?: any[];
  prisoners?: any[];
  looseArtifacts?: any[];
  messages?: any[];
  relations?: any[];
  incomingRelations?: any[];
  market?: any[];
  standings?: any[];
  report?: any;
}

const pick = (obj: any, ...keys: string[]) => {
  for (const k of keys) {
    if (obj && obj[k] !== undefined && obj[k] !== null) return obj[k];
  }
  return undefined;
};

const str = (v: any, fallback = '—') =>
  v === undefined || v === null || v === '' ? fallback : String(v);

const terrainText = (t: any): string | null => {
  if (!t) return null;
  const feats = [
    t.HasBridge ?? t.hasBridge ? 'bridge' : null,
    t.HasFord ?? t.hasFord ? 'ford' : null,
    t.HasMajorRiver ?? t.hasMajorRiver ? 'MjRiv' : null,
    t.HasMinorRiver ?? t.hasMinorRiver ? 'MnRiv' : null,
    t.HasRoad ?? t.hasRoad ? 'road' : null,
  ].filter(Boolean);
  const base = str(t.Terrain ?? t.terrain, '');
  return base + (feats.length > 0 ? ` (${feats.join(',')})` : '');
};

export function snapshotFilename(snap: SnapshotDoc, ext: 'md' | 'json' | 'html'): string {
  const nation = str(pick(snap.nation, 'name', 'Name'), 'nacion')
    .toLowerCase()
    .normalize('NFD')
    .replace(/[\u0300-\u036f]/g, '')
    .replace(/[^a-z0-9]+/g, '-')
    .replace(/^-+|-+$/g, '')
    .slice(0, 40) || 'nacion';
  const turnNum = pick(snap.turn, 'number', 'Number') ?? pick(snap.game, 'currentTurn', 'CurrentTurn') ?? 0;
  return `snapshot-${nation}-t${turnNum}.${ext}`;
}

export function toSnapshotMarkdown(snap: SnapshotDoc, lang: string): string {
  const es = lang === 'es';
  const L = (enText: string, esText: string) => (es ? esText : enText);
  const game = snap.game ?? {};
  const turn = snap.turn ?? {};
  const nation = snap.nation ?? {};
  const totals = snap.totals ?? {};
  const treasury = snap.treasury ?? {};
  const pcs = snap.populationCentres ?? [];
  const armies = snap.armies ?? [];
  const navies = snap.navies ?? [];
  const characters = snap.characters ?? [];
  const companies = snap.companies ?? [];
  const prisoners = snap.prisoners ?? [];
  const looseArtifacts = snap.looseArtifacts ?? [];
  const messages = snap.messages ?? [];
  const relations = snap.relations ?? [];
  const incomingRelations = snap.incomingRelations ?? [];
  const market = snap.market ?? [];
  const standings = snap.standings ?? [];
  const sections: any[] = pick(snap.report, 'sections', 'Sections') ?? [];
  const byKey = (k: string) => sections.find((s: any) => (s.key ?? s.Key) === k);
  const entriesOf = (s: any) => s?.entries ?? s?.Entries ?? [];

  const lines: string[] = [];
  const nationName = str(pick(nation, 'name', 'Name'), '?');
  const gameName = str(pick(game, 'name', 'Name'), '?');
  const turnNum = pick(turn, 'number', 'Number') ?? '?';
  const season = str(pick(turn, 'season', 'Season'), '');
  lines.push(`# ${nationName} — ${gameName} (T${turnNum}${season ? ` · ${season}` : ''})`);
  lines.push('');
  lines.push(
    es
      ? `Snapshot exportado el ${str(snap.exportedAt)} · Turno ${str(turnNum)} (${str(pick(turn, 'status', 'Status'))}) · Bando ${str(pick(nation, 'allegiance', 'Allegiance'))} · Límite ${str(pick(turn, 'deadline', 'Deadline'))}`
      : `Snapshot exported at ${str(snap.exportedAt)} · Turn ${str(turnNum)} (${str(pick(turn, 'status', 'Status'))}) · Allegiance ${str(pick(nation, 'allegiance', 'Allegiance'))} · Deadline ${str(pick(turn, 'deadline', 'Deadline'))}`
  );
  lines.push('');

  // 1. Resumen + balance
  lines.push(es ? '## 1. Resumen y balance' : '## 1. Overview and balance');
  lines.push(`- ${L('Tax rate', 'Impuestos')}: ${pick(nation, 'taxRate', 'TaxRate') ?? '—'}%`);
  lines.push(`- ${L('Victory points', 'Puntos de victoria')}: ${pick(nation, 'victoryPoints', 'VictoryPoints') ?? 0} · ${L('Warship strength', 'Fuerza naval')}: ${pick(nation, 'warshipStrength', 'WarshipStrength') ?? '—'}`);
  lines.push(`- ${L('Expected income', 'Ingreso previsto')}: +${pick(totals, 'expectedRevenue', 'ExpectedRevenue') ?? 0} (minado +${pick(totals, 'minedGold', 'MinedGold') ?? 0}) · ${L('Upkeep', 'Mantenimiento')}: -${pick(totals, 'upkeep', 'Upkeep') ?? 0} · ${L('Armies eat', 'Ejércitos comen')}: ${pick(totals, 'foodPerTurn', 'FoodPerTurn') ?? 0} ${L('food/turn', 'comida/turno')}`);
  lines.push(`- ${L('Troops', 'Tropas')}: ${pick(totals, 'totalTroops', 'TotalTroops') ?? 0} · ${L('Warships', 'Galeones')}: ${pick(totals, 'totalWarships', 'TotalWarships') ?? 0} + ${pick(totals, 'totalTransports', 'TotalTransports') ?? 0} ${L('transports', 'transportes')}`);
  const abilities: any[] = pick(nation, 'abilities', 'Abilities') ?? [];
  if (abilities.length > 0) {
    lines.push(`- ${L('Special abilities', 'Habilidades especiales')}: ${abilities.map((a: any) => str(pick(a, lang === 'es' ? 'name' : 'nameEn', 'name'))).join('; ')}`);
  }
  lines.push(`- ${L('Population centres', 'Centros')}: ${pcs.length} · ${L('Armies', 'Ejércitos')}: ${armies.length} · ${L('Navies', 'Armadas')}: ${navies.length} · ${L('Characters', 'Personajes')}: ${characters.length} (${L('dead', 'muertos')}: ${pick(totals, 'charactersDead', 'CharactersDead') ?? 0}) · ${L('Prisoners', 'Prisioneros')}: ${prisoners.length} · ${L('Loose artifacts', 'Artefactos sueltos')}: ${looseArtifacts.length}`);
  lines.push('');

  // 2. Tesoro
  lines.push(es ? '## 2. Tesoro nacional' : '## 2. National treasury');
  lines.push(`| ${L('Resource', 'Recurso')} | ${L('Amount', 'Cantidad')} |`);
  lines.push('| --- | ---: |');
  for (const k of ['gold', 'food', 'timber', 'leather', 'bronze', 'steel', 'mithril', 'mounts']) {
    const v = pick(treasury, k, k[0].toUpperCase() + k.slice(1)) ?? 0;
    lines.push(`| ${k} | ${v} |`);
  }
  lines.push('');

  // 3. Centros de población
  lines.push(es ? '## 3. Centros de población' : '## 3. Population centres');
  if (pcs.length === 0) {
    lines.push(es ? '_Sin centros._' : '_None._');
  } else {
    for (const pc of pcs) {
      const name = str(pick(pc, 'name', 'Name'));
      const star = pick(pc, 'isCapital', 'IsCapital') ? '★ ' : '';
      const terr = terrainText(pick(pc, 'terrain', 'Terrain'));
      lines.push(`### ${star}${name} (${str(pick(pc, 'size', 'Size'))} @ ${str(pick(pc, 'locationHex', 'LocationHex'))}${terr ? ` · ${terr}` : ''})`);
      const flags = [
        `${L('Loyalty', 'Lealtad')} ${pick(pc, 'loyalty', 'Loyalty') ?? '—'}`,
        `${L('Gold/turn', 'Oro/turno')} ${pick(pc, 'taxIncome', 'TaxIncome') ?? 0} (${L('mined', 'minado')} ${pick(pc, 'production', 'Production') ?? 0})`,
        `${L('Stores', 'Almacén')} ${pick(pc, 'stores', 'Stores') ?? 0}`,
        pick(pc, 'fortification', 'Fortification') ? `${L('Fort', 'Fortificación')}: ${pick(pc, 'fortification', 'Fortification')} (Nv ${pick(pc, 'fortLevel', 'FortLevel') ?? 0})` : null,
        (pick(pc, 'hasPort', 'HasPort') ? L('port', 'puerto') : pick(pc, 'hasHarbour', 'HasHarbour') ? L('harbour', 'embarcadero') : null),
        (pick(pc, 'isSieged', 'IsSieged') ? (es ? '¡ASEDIADO!' : 'BESIEGED!') : null),
        (pick(pc, 'isHidden', 'IsHidden') ? L('hidden', 'oculto') : null),
      ].filter(Boolean);
      lines.push(flags.join(' · '));
      lines.push('');
    }
  }

  // 4. Ejércitos
  lines.push(es ? '## 4. Ejércitos' : '## 4. Armies');
  if (armies.length === 0) {
    lines.push(es ? '_Sin ejércitos._' : '_None._');
  } else {
    for (const a of armies) {
      const terr = terrainText(pick(a, 'terrain', 'Terrain'));
      lines.push(`### ${str(pick(a, 'name', 'Name'))} @ ${str(pick(a, 'locationHex', 'LocationHex'))}${terr ? ` · ${terr}` : ''}`);
      lines.push(
        `HC ${pick(a, 'heavyCavalry', 'HeavyCavalry') ?? 0} · LC ${pick(a, 'lightCavalry', 'LightCavalry') ?? 0} · HI ${pick(a, 'heavyInfantry', 'HeavyInfantry') ?? 0} · LI ${pick(a, 'lightInfantry', 'LightInfantry') ?? 0} · AR ${pick(a, 'archers', 'Archers') ?? 0} · MA ${pick(a, 'menAtArms', 'MenAtArms') ?? 0} (${L('total', 'total')} ${pick(a, 'troops', 'Troops') ?? 0})`
      );
      const w = pick(a, 'weapons', 'Weapons') ?? {};
      const ar = pick(a, 'armour', 'Armour') ?? {};
      const tr = pick(a, 'training', 'Training') ?? {};
      const gw = (k: string, K: string) => pick(w, k, K) ?? 0;
      const ga = (k: string, K: string) => pick(ar, k, K) ?? 0;
      const gt = (k: string, K: string) => pick(tr, k, K) ?? 0;
      lines.push(`${L('Weapons', 'Armas')} W/A/T: HC ${gw('heavyCavalry', 'HeavyCavalry')}/${ga('heavyCavalry', 'HeavyCavalry')}/${gt('heavyCavalry', 'HeavyCavalry')} · LC ${gw('lightCavalry', 'LightCavalry')}/${ga('lightCavalry', 'LightCavalry')}/${gt('lightCavalry', 'LightCavalry')} · HI ${gw('heavyInfantry', 'HeavyInfantry')}/${ga('heavyInfantry', 'HeavyInfantry')}/${gt('heavyInfantry', 'HeavyInfantry')} · LI ${gw('lightInfantry', 'LightInfantry')}/${ga('lightInfantry', 'LightInfantry')}/${gt('lightInfantry', 'LightInfantry')} · AR ${gw('archers', 'Archers')}/${ga('archers', 'Archers')}/${gt('archers', 'Archers')} · MA ${gw('menAtArms', 'MenAtArms')}/${ga('menAtArms', 'MenAtArms')}/${gt('menAtArms', 'MenAtArms')}`);
      const cmd = pick(a, 'commander', 'Commander');
      lines.push(
        `${L('Commander', 'Mando')}: ${str(cmd)} · ${L('Morale', 'Moral')} ${pick(a, 'morale', 'Morale') ?? '—'} · ${L('Training', 'Entreno')} ${pick(tr, 'average', 'Average') ?? pick(a, 'training', 'Training') ?? '—'} · ${L('Food', 'Comida')} ${pick(a, 'food', 'Food') ?? 0} (${pick(a, 'foodPerTurn', 'FoodPerTurn') ?? 0}/turn) · ${L('Upkeep', 'Mantenimiento')} ${pick(a, 'upkeepGold', 'UpkeepGold') ?? 0} ${L('gold/turn', 'oro/turno')} · WM ${pick(a, 'warMachines', 'WarMachines') ?? 0}`
      );
      const spares: string[] = [];
      if (pick(a, 'spareWeapons', 'SpareWeapons')) spares.push(`${L('weapons', 'armas')}: ${pick(a, 'spareWeapons', 'SpareWeapons')} (${str(pick(a, 'spareWeaponsMaterial', 'SpareWeaponsMaterial'))})`);
      if (pick(a, 'spareArmour', 'SpareArmour')) spares.push(`${L('armour', 'armadura')}: ${pick(a, 'spareArmour', 'SpareArmour')} (${str(pick(a, 'spareArmourMaterial', 'SpareArmourMaterial'))})`);
      if (spares.length > 0) lines.push(`${L('Baggage', 'Bagaje')}: ${spares.join(' · ')}`);
      if (pick(a, 'isOnManoeuvres', 'IsOnManoeuvres')) lines.push(es ? '_En maniobras._' : '_On manoeuvres._');
      lines.push('');
    }
  }

  // 5. Armadas
  lines.push(es ? '## 5. Armadas' : '## 5. Navies');
  if (navies.length === 0) {
    lines.push(es ? '_Sin armadas._' : '_None._');
  } else {
    for (const n of navies) {
      const terr = terrainText(pick(n, 'terrain', 'Terrain'));
      lines.push(`- ⚓ ${str(pick(n, 'locationHex', 'LocationHex'))}${terr ? ` (${terr})` : ''}: ${pick(n, 'warships', 'Warships') ?? 0} ${L('warships', 'galeones')} + ${pick(n, 'transports', 'Transports') ?? 0} ${L('transports', 'transportes')} · ${L('strength', 'fuerza')} ${pick(n, 'strength', 'Strength') ?? '—'}${pick(n, 'commander', 'Commander') ? ` (${pick(n, 'commander', 'Commander')})` : ''}`);
    }
    lines.push('');
  }

  // 6. Personajes
  lines.push(es ? '## 6. Personajes' : '## 6. Characters');
  if (characters.length === 0) {
    lines.push(es ? '_Sin personajes._' : '_None._');
  } else {
    for (const c of characters) {
      const skills = pick(c, 'skills', 'Skills') ?? {};
      const terr = terrainText(pick(c, 'terrain', 'Terrain'));
      const tags = [
        pick(c, 'isChampion', 'IsChampion') ? (es ? 'campeón' : 'champion') : null,
        pick(c, 'isDead', 'IsDead') ? (es ? 'MUERTO' : 'DEAD') : null,
        pick(c, 'isKidnapped', 'IsKidnapped') ? (es ? 'secuestrado' : 'kidnapped') : null,
      ].filter(Boolean);
      lines.push(`### ${str(pick(c, 'name', 'Name'))} (${str(pick(c, 'type', 'Type'))} @ ${str(pick(c, 'locationHex', 'LocationHex'))}${terr ? ` · ${terr}` : ''})${tags.length > 0 ? ` [${tags.join(', ')}]` : ''}`);
      lines.push(
        `Cmd ${pick(skills, 'command', 'Command') ?? 0} · Agt ${pick(skills, 'agent', 'Agent') ?? 0} · Emi ${pick(skills, 'emissary', 'Emissary') ?? 0} · Mge ${pick(skills, 'mage', 'Mage') ?? 0} · HP ${pick(c, 'health', 'Health') ?? '—'}/${pick(c, 'maxHealth', 'MaxHealth') ?? '—'} · ${L('Stealth', 'Sigilo')} ${pick(c, 'stealth', 'Stealth') ?? 0} · ${L('Challenge', 'Desafío')} ${pick(c, 'challengeRank', 'ChallengeRank') ?? 0}`
      );
      const assign = [
        pick(c, 'commandsArmy', 'CommandsArmy') ? `${L('Commands', 'Manda')}: ${pick(c, 'commandsArmy', 'CommandsArmy')}` : null,
        pick(c, 'army', 'Army') ? `${L('in army', 'en ejército')}: ${pick(c, 'army', 'Army')}` : null,
        pick(c, 'commandsNavyAt', 'CommandsNavyAt') ? `⚓ ${pick(c, 'commandsNavyAt', 'CommandsNavyAt')}` : null,
        pick(c, 'company', 'Company') ? `${L('Company', 'Compañía')}: ${pick(c, 'company', 'Company')}` : null,
        pick(c, 'heldByNation', 'HeldByNation') ? `⛓ ${pick(c, 'heldByNation', 'HeldByNation')}` : null,
      ].filter(Boolean);
      if (assign.length > 0) lines.push(assign.join(' · '));
      const arts: any[] = pick(c, 'artifacts', 'Artifacts') ?? [];
      for (const a of arts) {
        const artName = str(pick(a, lang === 'es' && pick(a, 'nameEs', 'NameEs') ? 'nameEs' : 'name', 'Name'));
        const power = lang === 'es'
          ? (pick(a, 'primaryEs', 'PrimaryEs') ?? pick(a, 'primaryBenefit', 'PrimaryBenefit') ?? '')
          : (pick(a, 'primaryBenefit', 'PrimaryBenefit') ?? '');
        const bonus = pick(a, 'bonus', 'Bonus');
        lines.push(`- ◆ ${artName}${bonus ? ` (+${bonus})` : ''}${power ? ` — ${power}` : ''} [${str(pick(a, 'alignment', 'Alignment'))}]`);
      }
      const spells: any[] = pick(c, 'spells', 'Spells') ?? [];
      for (const s of spells) {
        const sName = str(pick(s, lang === 'es' && pick(s, 'nameEs', 'NameEs') ? 'nameEs' : 'name', 'Name'));
        const college = lang === 'es' ? (pick(s, 'collegeEs', 'CollegeEs') ?? pick(s, 'college', 'College') ?? '') : (pick(s, 'college', 'College') ?? '');
        const diff = pick(s, 'difficulty', 'Difficulty') ?? '';
        lines.push(`- ✦ ${sName} (r${pick(s, 'rank', 'Rank') ?? 0}${college ? ` · ${college}` : ''}${diff ? ` · ${diff}` : ''})`);
      }
      const orders: any[] = pick(c, 'orders', 'Orders') ?? [];
      for (const o of orders) {
        const code = pick(o, 'code', 'Code');
        const result = str(pick(o, 'result', 'Result'), '');
        const short = pick(o, 'summarized', 'Summarized') === true;
        const params = pick(o, 'parameters', 'Parameters');
        lines.push(`- [${code ?? '?'}] ${result}${short ? ` _(${es ? 'resumido, ver batallas' : 'summarized, see battles'})_` : ''}`);
        if (params && typeof params === 'object' && Object.keys(params).length > 0) {
          lines.push(`  \`${Object.entries(params).map(([k, v]) => `${k}=${JSON.stringify(v)}`).join(' ')}\``);
        }
      }
      lines.push('');
    }
  }

  // 7. Compañías
  if (companies.length > 0) {
    lines.push(es ? '## 7. Compañías' : '## 7. Companies');
    for (const co of companies) {
      const members: string[] = pick(co, 'members', 'Members') ?? [];
      const terr = terrainText(pick(co, 'terrain', 'Terrain'));
      lines.push(`- ${str(pick(co, 'name', 'Name'))} @ ${str(pick(co, 'locationHex', 'LocationHex'))}${terr ? ` (${terr})` : ''}: ${members.join(', ')}`);
    }
    lines.push('');
  }

  // 8. Prisioneros
  lines.push(es ? '## 8. Prisioneros en nuestro poder' : '## 8. Prisoners held');
  if (prisoners.length === 0) {
    lines.push(es ? '_Ninguno._' : '_None._');
  } else {
    for (const p of prisoners) {
      lines.push(`- ⛓ ${str(pick(p, 'name', 'Name'))} (${str(pick(p, 'type', 'Type'))} ${L('of', 'de')} ${str(pick(p, 'ownerNation', 'OwnerNation'))}) · HP ${pick(p, 'health', 'Health') ?? '—'}/${pick(p, 'maxHealth', 'MaxHealth') ?? '—'} · ${L('Stealth', 'Sigilo')} ${pick(p, 'stealth', 'Stealth') ?? 0} · ${L('Challenge', 'Desafío')} ${pick(p, 'challengeRank', 'ChallengeRank') ?? 0}`);
    }
  }
  lines.push('');

  // 9. Artefactos sueltos
  lines.push(es ? '## 9. Artefactos no portados' : '## 9. Unheld artifacts');
  if (looseArtifacts.length === 0) {
    lines.push(es ? '_Ninguno._' : '_None._');
  } else {
    for (const a of looseArtifacts) {
      const artName = str(pick(a, lang === 'es' && pick(a, 'nameEs', 'NameEs') ? 'nameEs' : 'name', 'Name'));
      const power = lang === 'es'
        ? (pick(a, 'primaryEs', 'PrimaryEs') ?? pick(a, 'primaryBenefit', 'PrimaryBenefit') ?? '')
        : (pick(a, 'primaryBenefit', 'PrimaryBenefit') ?? '');
      const where = pick(a, 'isAtCapital', 'IsAtCapital') ? (es ? 'capital' : 'capital') : str(pick(a, 'locationHex', 'LocationHex'));
      lines.push(`- ◆ ${artName}${power ? ` — ${power}` : ''} [${str(pick(a, 'alignment', 'Alignment'))}] (${where})`);
    }
  }
  lines.push('');

  // 10. Relaciones (salientes + entrantes)
  lines.push(es ? '## 10. Relaciones' : '## 10. Relations');
  const relName = (r: any) => `${str(pick(r, 'targetName', 'TargetName') ?? pick(r, 'sourceName', 'SourceName'))} (${str(pick(r, 'targetAllegiance', 'TargetAllegiance') ?? pick(r, 'sourceAllegiance', 'SourceAllegiance'))}): ${pick(r, 'level', 'Level') ?? 0}`;
  if (relations.length === 0 && incomingRelations.length === 0) {
    lines.push(es ? '_Sin relaciones._' : '_None._');
  } else {
    if (relations.length > 0) {
      lines.push(es ? `**Nuestra postura:**` : `**Our stance:**`);
      for (const r of relations) lines.push(`- ${relName(r)}`);
    }
    if (incomingRelations.length > 0) {
      lines.push(es ? `**Su postura hacia nosotros:**` : `**Their stance towards us:**`);
      for (const r of incomingRelations) lines.push(`- ${relName(r)}`);
    }
  }
  lines.push('');

  // 11. Mercado
  lines.push(es ? '## 11. Mercado' : '## 11. Market');
  if (market.length === 0) {
    lines.push(es ? '_Sin datos de mercado._' : '_No market data._');
  } else {
    lines.push(`| ${L('Product', 'Producto')} | ${L('Available', 'Disponible')} | ${L('Buy', 'Compra')} | ${L('Sell', 'Venta')} | ${L('Orig. price/qty', 'Precio/cant. orig.')} |`);
    lines.push('| --- | ---: | ---: | ---: | ---: |');
    for (const m of market) {
      lines.push(`| ${str(pick(m, 'product', 'Product'))} | ${pick(m, 'available', 'Available') ?? 0} | ${pick(m, 'buyPrice', 'BuyPrice') ?? '—'} | ${pick(m, 'sellPrice', 'SellPrice') ?? '—'} | ${pick(m, 'originalPrice', 'OriginalPrice') ?? '—'}/${pick(m, 'originalSupply', 'OriginalSupply') ?? '—'} |`);
    }
  }
  lines.push('');

  // 12. Clasificación general
  if (standings.length > 0) {
    lines.push(es ? '## 12. Clasificación general (PV del turno)' : '## 12. Standings (turn VP)');
    const ordered = [...standings].sort((a: any, b: any) => (pick(b, 'victoryPoints', 'VictoryPoints') ?? 0) - (pick(a, 'victoryPoints', 'VictoryPoints') ?? 0));
    for (const n of ordered) {
      const me = (pick(n, 'name', 'Name') === nationName) ? ' ←' : '';
      const elim = (pick(n, 'isEliminated', 'IsEliminated')) ? (es ? ' (eliminada)' : ' (eliminated)') : '';
      lines.push(`- ${str(pick(n, 'name', 'Name'))}: ${pick(n, 'victoryPoints', 'VictoryPoints') ?? 0} PV${elim}${me}`);
    }
    lines.push('');
  }

  // 13. Mensajes enviados
  if (messages.length > 0) {
    lines.push(es ? '## 13. Mensajes enviados' : '## 13. Messages sent');
    for (const m of messages) {
      lines.push(`### ${str(pick(m, 'subject', 'Subject'))} (${str(pick(m, 'createdAt', 'CreatedAt'))})`);
      const content = str(pick(m, 'content', 'Content'), '');
      if (content) lines.push(content);
      lines.push('');
    }
  }

  // 14. Informe del turno
  const eco = byKey('economy');
  const ecoEntry = entriesOf(eco)[0];
  if (ecoEntry && !(pick(ecoEntry, 'nodata', 'Nodata'))) {
    lines.push(es ? '## 14. Economía del turno' : '## 14. Turn economy');
    const open = pick(ecoEntry, 'opening', 'Opening') ?? {};
    const close = pick(ecoEntry, 'closing', 'Closing') ?? {};
    const prod = pick(ecoEntry, 'prod', 'Prod') ?? {};
    lines.push(`- ${L('Tax income', 'Impuestos')}: +${pick(ecoEntry, 'income', 'Income') ?? 0} · ${L('Market sales', 'Ventas')}: +${pick(ecoEntry, 'marketEarned', 'MarketEarned') ?? 0} · ${L('Upkeep', 'Mantenimiento')}: -${pick(ecoEntry, 'upkeep', 'Upkeep') ?? 0} · ${L('Market purchases', 'Compras')}: -${pick(ecoEntry, 'marketSpent', 'MarketSpent') ?? 0} · ${L('Other orders', 'Otras órdenes')}: ${pick(ecoEntry, 'otherOrders', 'OtherOrders') ?? 0}`);
    lines.push(`- ${L('Gold', 'Oro')}: ${pick(open, 'gold', 'Gold') ?? 0} → ${pick(close, 'gold', 'Gold') ?? 0} · ${L('Food', 'Comida')}: ${pick(open, 'food', 'Food') ?? 0} → ${pick(close, 'food', 'Food') ?? 0} · ${L('Timber', 'Madera')}: ${pick(open, 'timber', 'Timber') ?? 0} → ${pick(close, 'timber', 'Timber') ?? 0} · ${L('Mounts', 'Monturas')}: ${pick(open, 'mounts', 'Mounts') ?? 0} → ${pick(close, 'mounts', 'Mounts') ?? 0}`);
    lines.push(`- ${L('Base production', 'Producción base')}: timber +${pick(prod, 'timber', 'Timber') ?? 0} · leather +${pick(prod, 'leather', 'Leather') ?? 0} · bronze +${pick(prod, 'bronze', 'Bronze') ?? 0} · steel +${pick(prod, 'steel', 'Steel') ?? 0} · ${L('food eaten', 'comida consumida')}: ${pick(ecoEntry, 'foodUsed', 'FoodUsed') ?? 0}`);
    const forced = pick(ecoEntry, 'forced', 'Forced');
    if (forced) lines.push(`- ⚠ ${forced}`);
    lines.push('');
  }

  const misc = byKey('misc');
  const miscEntry = entriesOf(misc)[0];
  if (miscEntry) {
    lines.push(es ? '## 15. Miscelánea del turno' : '## 15. Turn miscellanea');
    lines.push(`- ${L('Tax', 'Impuestos')}: ${pick(miscEntry, 'taxRate', 'TaxRate') ?? '—'}% · ${L('Expected revenue', 'Ingreso previsto')}: ${pick(miscEntry, 'expectedRevenue', 'ExpectedRevenue') ?? 0} · ${L('Upkeep', 'Mantenimiento')}: ${pick(miscEntry, 'upkeep', 'Upkeep') ?? 0} · PV: ${pick(miscEntry, 'victoryPoints', 'VictoryPoints') ?? 0}`);
    lines.push('');
  }

  for (const key of ['warnings', 'battles', 'specials'] as const) {
    const sec = byKey(key);
    if (!sec) continue;
    const title = str(pick(sec, 'title', 'Title'), key);
    lines.push(`## ${title}`);
    const list = entriesOf(sec);
    if (list.length === 0) {
      lines.push(es ? '_Nada._' : '_None._');
    } else if (key === 'battles') {
      for (const e of list) {
        const who = str(pick(e, 'character', 'Character') ?? pick(e, 'name', 'Name'), '?');
        const side = pick(e, 'side', 'Side');
        const tag = side === 'defense' ? L('Defense', 'Defensa') : L('Attack', 'Ataque');
        const parsed = parseBattleResult(str(pick(e, 'result', 'Result'), ''));
        lines.push(`- ⚔ **${who}** [${tag}] ${parsed.outcome || ''}`);
        for (const h of parsed.header) lines.push(`  ${h}`);
        if (parsed.rounds.length > 0) {
          lines.push(`  ${L('Rounds', 'Rondas')} (${parsed.rounds.length}):`);
          for (const r of parsed.rounds) lines.push(`    \`${r}\``);
        }
        for (const n of parsed.notes) lines.push(`  _${n}_`);
      }
    } else {
      for (const e of list) {
        const msg =
          str(pick(e, 'message', 'Message'), '') ||
          str(pick(e, 'result', 'Result'), '') ||
          str(pick(e, 'detail', 'Detail'), '') ||
          str(pick(e, 'description', 'Description'), '') ||
          str(pick(e, 'data', 'Data'), '') ||
          `${str(pick(e, 'kind', 'Kind'))} ${str(pick(e, 'name', 'Name'), '')}`.trim();
        const who = pick(e, 'character', 'Character') ?? pick(e, 'name', 'Name');
        lines.push(`- ${who ? `**${who}**: ` : ''}${msg}`);
      }
    }
    lines.push('');
  }

  return lines.join('\n');
}

export function toSnapshotHtml(snap: SnapshotDoc, lang: string, markdown: string): string {
  const es = lang === 'es';
  const title = `${str(snap.nation?.name ?? snap.nation?.Name, '?')} — ${es ? 'snapshot turno' : 'turn snapshot'} ${str(snap.turn?.number ?? snap.turn?.Number, '?')}`;
  const esc = (s: string) => s.replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;');
  const body = esc(markdown)
    .replace(/^### (.+)$/gm, '<h3>$1</h3>')
    .replace(/^## (.+)$/gm, '<h2>$1</h2>')
    .replace(/^# (.+)$/gm, '<h1>$1</h1>')
    .replace(/^\- (.+)$/gm, '<li>$1</li>')
    .replace(/^([^<\n].+)$/gm, '<p>$1</p>')
    .replace(/(<li>.*<\/li>\n?)+/g, (m) => `<ul>${m}</ul>`);
  return `<!doctype html><html lang="${es ? 'es' : 'en'}"><head><meta charset="utf-8"><title>${esc(title)}</title><style>body{font-family:Georgia,serif;max-width:800px;margin:32px auto;padding:0 16px;color:#111}h1{font-size:22px;border-bottom:2px solid #333;padding-bottom:8px}h2{font-size:17px;color:#5b3a00;margin-top:28px;border-bottom:1px solid #ccc;padding-bottom:4px}h3{font-size:14px;margin-bottom:2px}ul{margin:6px 0 12px 18px}p,li{font-size:13px;line-height:1.5}table{border-collapse:collapse;font-size:13px}td,th{border:1px solid #ccc;padding:4px 8px}code{font-size:12px;background:#f0f0f0;padding:1px 4px;border-radius:3px}@media print{body{margin:0;max-width:none}}</style></head><body>${body}</body></html>`;
}

export function downloadTextFile(filename: string, content: string, mime: string): void {
  const blob = new Blob([content], { type: `${mime};charset=utf-8` });
  const url = URL.createObjectURL(blob);
  const link = document.createElement('a');
  link.href = url;
  link.download = filename;
  document.body.appendChild(link);
  link.click();
  link.remove();
  setTimeout(() => URL.revokeObjectURL(url), 1000);
}
