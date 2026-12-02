import { create } from 'zustand';
import { persist } from 'zustand/middleware';

// El backend manda dos conceptos parecidos: roleId ("test_admin") y
// role ("Test Admin", display name; ausente en /register).
// Aquí se normaliza una sola vez: roleId manda, role se deriva.
export interface AuthUser {
  id: string;
  email: string;
  username: string;
  roleId: string;
  role: string;
  preferredLanguage?: string;
}

const ROLE_IDS = ['test_admin', 'game_admin', 'game_user', 'test_user'];

const ROLE_NAMES: Record<string, string> = {
  test_admin: 'Test Admin',
  game_admin: 'Game Admin',
  game_user: 'Game User',
  test_user: 'Test User',
};

export function normalizeUser(raw: any): AuthUser {
  let roleId: string | undefined = typeof raw?.roleId === 'string' ? raw.roleId : undefined;
  // Compat: sesiones viejas donde role traía el id ("test_admin").
  if (!roleId && typeof raw?.role === 'string' && ROLE_IDS.includes(raw.role)) roleId = raw.role;
  // Compat: sesiones viejas con solo display name ("Test Admin").
  if (!roleId && typeof raw?.role === 'string') {
    const hit = Object.keys(ROLE_NAMES).find((id) => ROLE_NAMES[id].toLowerCase() === raw.role.toLowerCase());
    if (hit) roleId = hit;
  }
  roleId ??= 'game_user';
  const role =
    typeof raw?.role === 'string' && raw.role && !ROLE_IDS.includes(raw.role)
      ? raw.role
      : (ROLE_NAMES[roleId] ?? roleId);
  return {
    id: raw?.id ?? '',
    email: raw?.email ?? '',
    username: raw?.username ?? '',
    roleId,
    role,
    preferredLanguage: raw?.preferredLanguage,
  };
}

// Único chequeo de super-admin en el front (tolera sesiones viejas sin normalizar).
export function isTestAdmin(user: { roleId?: string; role?: string } | null | undefined): boolean {
  if (!user) return false;
  if (user.roleId === 'test_admin') return true;
  const r = (user.role ?? '').toLowerCase();
  return r === 'test_admin' || r === 'test admin';
}

interface AuthState {
  token: string | null;
  user: AuthUser | null;
  setAuth: (token: string, user: any) => void;
  logout: () => void;
}

export const useAuthStore = create<AuthState>()(
  persist(
    (set) => ({
      token: null,
      user: null,
      setAuth: (token, rawUser) => set({ token, user: rawUser ? normalizeUser(rawUser) : null }),
      logout: () => set({ token: null, user: null }),
    }),
    { name: 'mepbm-auth' }
  )
);
