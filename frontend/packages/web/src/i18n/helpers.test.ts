import { describe, expect, it } from 'vitest';
import { en } from './dict-en';
import { es } from './dict-es';
import {
  nationName,
  ordinal,
  roleLabel,
  sideLabel,
} from './helpers';
import type { TFunc } from './LangContext';

const tEn: TFunc = (key: string) => (en as Record<string, string>)[key] ?? key;
const tEs: TFunc = (key: string) => (es as Record<string, string>)[key] ?? key;

describe('ordinal', () => {
  it('ordinals ingleses con 11-13th especial', () => {
    expect(ordinal(1, 'en')).toBe('1st');
    expect(ordinal(2, 'en')).toBe('2nd');
    expect(ordinal(3, 'en')).toBe('3rd');
    expect(ordinal(4, 'en')).toBe('4th');
    expect(ordinal(11, 'en')).toBe('11th');
    expect(ordinal(12, 'en')).toBe('12th');
    expect(ordinal(13, 'en')).toBe('13th');
    expect(ordinal(21, 'en')).toBe('21st');
    expect(ordinal(22, 'en')).toBe('22nd');
    expect(ordinal(111, 'en')).toBe('111th');
  });

  it('ordinales españoles con punto', () => {
    expect(ordinal(1, 'es')).toBe('1.º');
    expect(ordinal(4, 'es')).toBe('4.º');
  });
});

describe('roleLabel', () => {
  it('traduce los 4 roles por id o display', () => {
    expect(roleLabel('test_admin', tEs)).toBe('Admin de pruebas');
    expect(roleLabel('Test Admin', tEs)).toBe('Admin de pruebas');
    expect(roleLabel('game_admin', tEs)).toBe('Admin de partida');
    expect(roleLabel('Game Admin', tEs)).toBe('Admin de partida');
    expect(roleLabel('game_user', tEs)).toBe('Jugador');
    expect(roleLabel('test_user', tEs)).toBe('Usuario de pruebas');
    expect(roleLabel('game_admin', tEn)).toBe('Game Admin');
  });

  it('pasa lo desconocido tal cual', () => {
    expect(roleLabel('boss', tEs)).toBe('boss');
    expect(roleLabel(undefined, tEs)).toBe('');
  });
});

describe('nationName', () => {
  it('traduce al español y respeta inglés', () => {
    expect(nationName('Woodmen', 'es')).toBe('Hombres del Bosque');
    expect(nationName('The Woodmen', 'es')).toBe('Hombres del Bosque');
    expect(nationName('Easterlings', 'es')).toBe('Orientales');
    expect(nationName('Woodmen', 'en')).toBe('Woodmen');
  });

  it('devuelve el original si no hay traducción', () => {
    expect(nationName('No Such Nation', 'es')).toBe('No Such Nation');
    expect(nationName(undefined, 'es')).toBe('');
  });
});

describe('sideLabel', () => {
  it('bandos en ambos idiomas', () => {
    expect(sideLabel('free_peoples', tEs)).toBe(tEs('game.freeP'));
    expect(sideLabel('dark_servants', tEs)).toBe(tEs('game.darkP'));
    expect(sideLabel('neutral', tEs)).toBe(tEs('game.neut'));
    expect(sideLabel('???', tEs)).toBe('???');
  });
});
