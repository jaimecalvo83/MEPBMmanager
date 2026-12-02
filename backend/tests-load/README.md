# Carga HTTP (k6)

Humo del camino caliente `register → login → list games → me`:

```bash
k6 run -e API_URL=http://localhost:5171 backend/tests-load/k6-smoke.js
```

Estrés corto (50 VUs, 5 min):

```bash
k6 run -e API_URL=http://localhost:5171 -e VUS=50 -e DURATION=5m backend/tests-load/k6-smoke.js
```

Umbrales: `http_req_failed < 1%`, `p95 < 800ms`. Cada VU usa un email
único (`load-VU-ITER-ts@x.com`) para no chocar con la unicidad de `Users.Email`.
Requiere la API levantada; no toca el turno (sin `process-turn` bajo carga).
