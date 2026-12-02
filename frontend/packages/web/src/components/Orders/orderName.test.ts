import { describe, expect, it } from 'vitest';
import { ORDER_DEFINITIONS, ORDER_ES } from '@MEPBMmanager/shared';
import { orderName } from './OrderInfoTip';

describe('orderName', () => {
  it('la 100 automática ya no cae a #100', () => {
    expect(orderName(100, 'en')).toBe('Hold Position');
    expect(orderName(100, 'es')).toBe('Mantener posición');
  });

  it('códigos conocidos en ambos idiomas', () => {
    expect(orderName(230, 'en')).toBe('Attack Enemy');
    expect(orderName(230, 'es')).toBe('Atacar enemigo');
  });

  it('desconocidos caen a #código', () => {
    expect(orderName(9999, 'en')).toBe('#9999');
    expect(orderName(9999, 'es')).toBe('#9999');
  });
});

describe('catálogos compartidos', () => {
  it('toda definición tiene texto ES', () => {
    expect(ORDER_DEFINITIONS.length).toBeGreaterThan(100);
    const codes = new Set(ORDER_DEFINITIONS.map((o) => o.code));
    expect(codes.size).toBe(ORDER_DEFINITIONS.length);
    for (const def of ORDER_DEFINITIONS) {
      expect(ORDER_ES[def.code]?.name, `ORDER_ES sin ${def.code}`).toBeTruthy();
    }
  });
});
