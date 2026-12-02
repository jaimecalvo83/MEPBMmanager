# Mercado MEPBM - Simulación completa (10 jugadores, varios turnos)

## Configuración inicial de la partida

### Precio Unitario Original (PUO) por producto

| Producto | PUO | Suelo (30%) |
|----------|-----|-------------|
| Cuero    | 7   | 3 |
| Bronce   | 10  | 3 |
| Acero    | 13  | 4 |
| Mithril  | 80  | 24 |
| Comida   | 3   | 1 |
| Madera   | 10  | 3 |
| Monturas | 19  | 6 |

### Producto Ofrecido Original (POO)

El POO = 10% de la producción total de todas las naciones al inicio.

**Para BRONCE:** 10 naciones producen 5,000 → **POO = 500**.

**PUO y POO son fijos, nunca cambian.** El suelo se calcula siempre sobre PUO.

---

## Redondeo

`floor(valor + 0.45)` → .5 baja, .6 sube.

---

## Fórmulas (relativas al inicio del turno)

```
POP = POI - compras(310+315) + ventas(320+325), mínimo 0
PUP = PUI × (1 - (POP - POI) / POI), redondeado, suelo = ceil(PUO × 0.3)
```

Resolución:
- 310 no resuelve si precio < PUP
- 320 no resuelve si precio > PUP
- 315 y 325 siempre resuelven

Reparto de compras si la demanda supera el stock: mayor precio primero, empates equitativos.

```
POR = POP + compras_310_no_resueltas - ventas_320_no_resueltas, mínimo 0
PUR = PUI × (1 - (POR - POI) / POI), redondeado, suelo = ceil(PUO × 0.3)
```

Siguiente turno: PUI = PUR, POI = POR. Turno 1: PUI = PUO, POI = POO.

---

## TURNO 1: Bronce, exceso de demanda

PUI = 10, POI = 500, PUO = 10, POO = 500.

| Jugador | Orden | Cant. | Precio |
|---------|-------|-------|--------|
| P1 | 310 | 30 | 15 |
| P2 | 310 | 25 | 16 |
| P3 | 310 | 20 | 14 |
| P4 | 315 | 40 | — |
| P5 | 315 | 50 | — |
| P6 | 320 | 20 | 13 |
| P7 | 320 | 30 | 12 |
| P8 | 320 | 25 | 10 |
| P9 | 325 | 15 | — |
| P10 | 960 | 0 | — |

```
Compras = 165, Ventas = 90
POP = 500 - 165 + 90 = 425
PUP = 10 × (1 - (425-500)/500) = 10 × 1.15 = 11.5 → 11
Suelo 3. PUP = 11.
```

Resolución (PUP = 11): todas las 310 resuelven (≥11). P6 (13>11) NO, P7 (12>11) NO. Resto sí.

```
No res. compras = 0, No res. ventas = 50
POR = 425 + 0 - 50 = 375
PUR = 10 × (1 - (375-500)/500) = 12.5 → 12
Suelo 3. PUR = 12.
```

**→ Turno 2: PUI = 12, POI = 375.**

---

## TURNO 2: Bronce, equilibrio

PUI = 12, POI = 375, PUO = 10.

| Jugador | Orden | Cant. | Precio |
|---------|-------|-------|--------|
| P1 | 310 | 20 | 14 |
| P2 | 315 | 30 | — |
| P3 | 315 | 25 | — |
| P4 | 320 | 25 | 12 |
| P5 | 320 | 20 | 11 |
| P6 | 320 | 30 | 10 |
| P7 | 325 | 20 | — |
| P8 | 320 | 15 | 9 |
| P9 | 320 | 10 | 8 |
| P10 | 310 | 10 | 13 |

```
Compras = 85, Ventas = 120
POP = 375 - 85 + 120 = 410
PUP = 12 × (1 - (410-375)/375) = 12 × 0.9067 = 10.88 → 11
Suelo 3. PUP = 11.
```

Resolución (PUP = 11): todas resuelven (310 ≥ 11, 320 ≤ 11).

```
POR = 410. PUR = 12 × (1 - (410-375)/375) = 10.88 → 11.
```

**→ Turno 3: PUI = 11, POI = 410.**

---

## TURNO 3: Bronce, exceso de oferta

PUI = 11, POI = 410, PUO = 10.

| Jugador | Orden | Cant. | Precio |
|---------|-------|-------|--------|
| P1 | 315 | 10 | — |
| P2 | 310 | 15 | 6 |
| P3 | 310 | 10 | 7 |
| P4 | 320 | 50 | 12 |
| P5 | 320 | 60 | 11 |
| P6 | 325 | 40 | — |
| P7 | 320 | 30 | 10 |
| P8 | 320 | 25 | 9 |
| P9 | 320 | 20 | 8 |
| P10 | 315 | 15 | — |

```
Compras = 50, Ventas = 225
POP = 410 - 50 + 225 = 585
PUP = 11 × (1 - (585-410)/410) = 11 × 0.573 = 6.3 → 6
Suelo 3. PUP = 6.
```

Resolución (PUP = 6): P2 (6≥6) SÍ, P3 (7≥6) SÍ. P4-P9 con precio > 6 NO (50+60+30+25 = 165). P6 (325) SÍ 40, P9 (8>6) NO 20.

```
No res. compras = 0, No res. ventas = 185
POR = 585 - 185 = 400
PUR = 11 × (1 - (400-410)/410) = 11 × 1.024 = 11.27 → 11
```

**→ Turno 4: PUI = 11, POI = 400.**

---

## TURNO 4: Bronce, suelo activado en PUP

PUI = 11, POI = 400, PUO = 10.

| Jugador | Orden | Cant. | Precio |
|---------|-------|-------|--------|
| P1 | 315 | 5 | — |
| P2 | 310 | 10 | 3 |
| P3-P10 | 320+325 | 500 | ≤ 10 |

```
Compras = 15, Ventas = 500
POP = 400 - 15 + 500 = 885
PUP = 11 × (1 - (885-400)/400) = 11 × (-0.2125) = -2.34 → -3
Suelo 3. PUP = 3 (activado).
```

Resolución (PUP = 3): P2 (3≥3) SÍ. Ventas con precio ≤ 3 resuelven. Supongamos 50 de 500.

```
No res. compras = 0, No res. ventas = 450
POR = 885 - 450 = 435
PUR = 11 × (1 - (435-400)/400) = 11 × 0.9125 = 10.04 → 10
```

**→ Turno 5: PUI = 10, POI = 435.**

---

## TURNO 5: Bronce, recuperación

PUI = 10, POI = 435, PUO = 10.

| Jugador | Orden | Cant. | Precio |
|---------|-------|-------|--------|
| P1 | 315 | 50 | — |
| P2 | 310 | 40 | 10 |
| P3 | 310 | 30 | 11 |
| P4 | 315 | 60 | — |
| P5 | 320 | 20 | 9 |
| P6 | 325 | 30 | — |
| P7 | 320 | 25 | 8 |
| P8 | 315 | 20 | — |
| P9 | 310 | 15 | 12 |
| P10 | 320 | 10 | 7 |

```
Compras = 215, Ventas = 85
POP = 435 - 215 + 85 = 305
PUP = 10 × (1 - (305-435)/435) = 10 × 1.299 = 12.99 → 13
PUP = 13.
```

Resolución (PUP = 13): P2 (10<13) NO 40, P3 (11<13) NO 30, P9 (12<13) NO 15. Todas las ventas resuelven.

```
No res. compras = 85, No res. ventas = 0
POR = 305 + 85 = 390
PUR = 10 × (1 - (390-435)/435) = 10 × 1.103 = 11.03 → 11
```

**→ Turno 6: PUI = 11, POI = 390.**

---

## TURNO 6: Escasez con reparto por prioridad

PUI = 11, POI = 100, PUO = 10.

| Jugador | Orden | Cant. | Precio |
|---------|-------|-------|--------|
| P1 | 310 | 30 | 15 |
| P2 | 310 | 30 | 20 |
| P3 | 315 | 20 | — |

```
Compras = 80, Ventas = 0
POP = 100 - 80 = 20
PUP = 11 × (1 - (20-100)/100) = 11 × 1.8 = 19.8 → 20
```

Resolución (PUP = 20, stock = 20): P2 (20≥20) precio más alto → compra primero. P2 quiere 30 pero solo hay 20 → se lleva 20. P1 y P3 no reciben nada.

```
P2 resuelve 20 de 30. P1 y P3 resuelven 0.
No res. compras = 10 + 30 + 20 = 60
POR = 20 + 60 = 80
PUR = 11 × (1 - (80-100)/100) = 11 × 1.2 = 13.2 → 13
```

**→ Turno 7: PUI = 13, POI = 80.**

---

## Resumen de la evolución

| Turno | POI | POP | PUP | POR | PUR |
|-------|-----|-----|-----|-----|-----|
| 1 | 500 | 425 | 11 | 375 | 12 |
| 2 | 375 | 410 | 11 | 410 | 11 |
| 3 | 410 | 585 | 6 | 400 | 11 |
| 4 | 400 | 885 | **3** | 435 | 10 |
| 5 | 435 | 305 | 13 | 390 | 11 |
| 6 | 100 | 20 | 20 | 80 | 13 |

- Turno 4: suelo activado en PUP.
- Turno 6: reparto por prioridad (P2 primero por pujar más alto).
- Cada PUI/POI viene del turno anterior. Todo coherente.

---

## Reglas finales

1. **PUO y POO** fijos en BBDD, nunca cambian. Suelo = ceil(PUO × 0.3).
2. **PUI = PUR** anterior (turno 1 = PUO). **POI = POR** anterior (turno 1 = POO).
3. **POP** = POI - compras + ventas, mínimo 0.
4. **PUP** = PUI × (1 - (POP - POI) / POI), redondeado, suelo 30% PUO.
5. 310 no resuelve si precio < PUP. 320 no resuelve si precio > PUP.
6. Reparto: mayor precio primero, empates equitativos. Stock nunca negativo.
7. **POR** = POP + no_resueltas_compras - no_resueltas_ventas, mínimo 0.
8. **PUR** = PUI × (1 - (POR - POI) / POI), redondeado, suelo 30% PUO.
9. Redondeo floor(x + 0.45). 960/965 afectan al turno siguiente.
