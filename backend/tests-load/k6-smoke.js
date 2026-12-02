// Carga ligera del camino caliente: register → login → list games → me.
// Uso: k6 run -e API_URL=http://localhost:5171 backend/tests-load/k6-smoke.js
// Humo por defecto (10 VUs, 1 min). Para estrés: k6 run -e VUS=50 -e DURATION=5m ...
import http from 'k6/http';
import { check, sleep } from 'k6';

const BASE = __ENV.API_URL || 'http://localhost:5171';
const VUS = Number(__ENV.VUS || 10);
const DURATION = __ENV.DURATION || '1m';

export const options = {
  vus: VUS,
  duration: DURATION,
  thresholds: {
    http_req_failed: ['rate<0.01'],
    http_req_duration: ['p(95)<800'],
  },
};

export default function () {
  const tag = `${__VU}-${__ITER}-${Date.now()}`;
  const email = `load-${tag}@x.com`;

  const reg = http.post(`${BASE}/api/auth/register`, JSON.stringify({
    email, username: `load${__VU}x${__ITER}`, password: 'secret12',
  }), { headers: { 'Content-Type': 'application/json' } });
  check(reg, { 'register 200': (r) => r.status === 200 });
  const token = reg.json('token');
  if (!token) return;

  const auth = { headers: { Authorization: `Bearer ${token}` } };
  const me = http.get(`${BASE}/api/auth/me`, auth);
  check(me, { 'me 200': (r) => r.status === 200 });
  const games = http.get(`${BASE}/api/games`, auth);
  check(games, { 'games 200': (r) => r.status === 200 });
  sleep(1);
}
