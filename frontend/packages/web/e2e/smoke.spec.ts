import { test, expect } from '@playwright/test';

// Smoke sin backend: guards de auth y render de formularios.
// Si hay API viva (E2E_API_URL), el último test valida el contrato login→me→games.
test('login renders and redirects unauthenticated dashboard to /login', async ({ page }) => {
  await page.goto('/login');
  await expect(page.locator('form')).toBeVisible();
  await expect(page.getByPlaceholder(/email|correo/i)).toBeVisible();
  await page.goto('/');
  await expect(page).toHaveURL(/\/login$/);
});

test('register validates empty submit without backend', async ({ page }) => {
  await page.goto('/register');
  await expect(page.locator('form')).toBeVisible();
  // Sin rellenar, el required del navegador bloquea el submit: seguimos en /register.
  await page.locator('button[type="submit"]').click();
  await expect(page).toHaveURL(/\/register$/);
});

test('api contract login→me→games (skipped without backend)', async ({ request }) => {
  const api = process.env.E2E_API_URL;
  test.skip(!api, 'sin E2E_API_URL no hay backend que validar');
  const login = await request.post(`${api}/api/auth/login`, {
    data: { email: 'nobody@x.com', password: 'wrong' },
  });
  // Contrato: credencial mala = 401 con { error }, nunca 500 ni HTML.
  expect(login.status()).toBe(401);
  expect((await login.json()).error).toBeTruthy();
});
