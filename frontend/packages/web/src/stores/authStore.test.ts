import { describe, expect, it } from 'vitest';
import { isTestAdmin, normalizeUser } from './authStore';

describe('normalizeUser', () => {
  it('roleId manda y deriva el display', () => {
    const user = normalizeUser({ id: '1', email: 'a@x.com', username: 'a', roleId: 'game_admin' });
    expect(user.roleId).toBe('game_admin');
    expect(user.role).toBe('Game Admin');
  });

  it('compat con sesiones viejas (id suelto o display)', () => {
    expect(normalizeUser({ role: 'test_admin' }).roleId).toBe('test_admin');
    expect(normalizeUser({ role: 'Test Admin' }).roleId).toBe('test_admin');
    expect(normalizeUser({ role: 'Game Admin' }).roleId).toBe('game_admin');
  });

  it('sin rol cae a game_user', () => {
    const user = normalizeUser({ id: '1' });
    expect(user.roleId).toBe('game_user');
    expect(user.role).toBe('Game User');
  });
});

describe('isTestAdmin', () => {
  it('solo el super-admin', () => {
    expect(isTestAdmin({ roleId: 'test_admin' })).toBe(true);
    expect(isTestAdmin({ role: 'Test Admin' })).toBe(true);
    expect(isTestAdmin({ roleId: 'game_admin' })).toBe(false);
    expect(isTestAdmin(null)).toBe(false);
    expect(isTestAdmin(undefined)).toBe(false);
  });
});
