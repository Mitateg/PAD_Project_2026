# Dovezi: load test prin proxy, din internet catre AWS (Lab 4)

Aceleasi trei scenarii ca la [Lab 3](lab3-loadtest.md), dar de data asta **sistemul ruleaza in
cloud**, iar cererile pleaca de pe un laptop din Chisinau catre AWS. Diferenta fata de rularea
locala nu e doar decorativa: apare latenta reala de retea, iar datele sunt in Cassandra partajata,
nu in memoria fiecarui nod.

**Data:** 6 decembrie 2026 · **Unealta:** `tools/loadtest` · **Regiune:** `eu-north-1` (Stockholm)

---

## Ce rula

| Instanta | Tip | Servicii |
|---|---|---|
| `pad-edge` | `t3.micro` | `proxy` — singurul port public (`8080`), pe Elastic IP |
| `pad-app` | `t3.small` | `warehouse-1/2/3`, `broker1`, `broker2` |
| `pad-data` | `t3.small` | `cassandra` |
| ElastiCache | `cache.t4g.micro` | Redis gestionat, pentru evidenta clientilor |

Spre deosebire de Lab 3, unde nodurile aveau fiecare datele lui in memorie si trebuiau semanate
manual, aici **cele 3 noduri citesc din aceeasi Cassandra**. Se vede direct: un `PUT` servit de
`warehouse-2` a fost citit imediat de `warehouse-3`, cu acelasi continut.

Toate cererile de mai jos pleaca de pe un laptop, prin internet, catre IP-ul public al proxy-ului.

---

## Scenariul 1 — cache gol

```bash
dotnet run --project tools/loadtest -- --url http://<ip-public> \
  --clients 20 --requests 10 --path "/employee/?id=1" --accept json
```

`/proxy/stats` inainte: `{"totalRequests":14,"cacheHits":1,"cacheMisses":3,"requestsPerNode":{"warehouse-1":1,"warehouse-3":1,"warehouse-2":2},"sickNodes":[]}`

```
Total      : 200 cereri in 0.9 s  ->  232 cereri/s
Latenta    : p50 = 59 ms   p95 = 270 ms   max = 274 ms
Coduri     : 200 200 (100%)
Cache      : HIT 180 (90%)  ·  MISS 20 (10%)
Noduri     : warehouse-2 186 (93%)  ·  warehouse-3 7 (4%)  ·  warehouse-1 7 (4%)
```

`/proxy/stats` dupa: `{"totalRequests":215,"cacheHits":181,"cacheMisses":23,"requestsPerNode":{"warehouse-1":8,"warehouse-3":8,"warehouse-2":8},"sickNodes":[]}`

**Ce se citeste:**

- **Exact 20 de MISS pentru 20 de clienti.** Fiecare a ratat prima cerere si a lovit cache-ul la
  urmatoarele noua. Toti au pornit deodata pe un cache gol, deci au mers toti la noduri pentru
  *acelasi* angajat: proxy-ul nu are coalescing.
- Cele 20 de MISS se regasesc 1:1 in `requestsPerNode`: de la `1 / 1 / 2` la `8 / 8 / 8`, adica
  `+7 / +7 / +6`. **Round-robin-ul imparte perfect egal.**
- Distributia raportata de client (93% / 4% / 4%) **nu** este cea reala: un raspuns din cache
  pastreaza `X-Served-By` al nodului care l-a produs initial, deci cele 180 de HIT-uri arata toate
  acelasi nod. Distributia reala e in `/proxy/stats`.

---

## Scenariul 2 — cache cald

Incalzire cu **acelasi** `Accept` ca load test-ul (altfel se umple o alta intrare de cache), apoi
rulare identica:

```bash
curl -s -D - -H "Accept: application/json" "http://<ip-public>/employee/?id=1"   # X-Cache: HIT
dotnet run --project tools/loadtest -- --url http://<ip-public> \
  --clients 20 --requests 10 --path "/employee/?id=1" --accept json
```

```
Total      : 200 cereri in 0.7 s  ->  267 cereri/s
Latenta    : p50 = 60 ms   p95 = 171 ms   max = 175 ms
Coduri     : 200 200 (100%)
Cache      : HIT 200 (100%)
Noduri     : warehouse-2 200 (100%)
```

`/proxy/stats`, inainte si dupa: `requestsPerNode` **neschimbat**, `{"warehouse-1":8,"warehouse-3":8,"warehouse-2":8}`;
`cacheMisses` a ramas `23`.

**Cele 200 de cereri au fost servite integral din cache, fara nicio cerere catre warehouse.**
Asta e dovada cache-ului: nu diferenta de timp, ci **200 de cereri si 0 catre noduri**.

> Latenta ramane ~60 ms si la 100% HIT, pentru ca e dominata de drumul Chisinau-Stockholm, nu de
> ce face proxy-ul. Castigul cache-ului se vede in sarcina de pe noduri si pe Cassandra, nu in
> timpul perceput de client.

---

## Scenariul 3 — un warehouse oprit in timpul rularii

Calea `/update/employees/` **nu se cacheaza niciodata** (exclusa explicit in proxy), deci fiecare
cerere ajunge la un nod. E calea potrivita ca sa se vada load balancing si failover.

```bash
dotnet run --project tools/loadtest -- --url http://<ip-public> \
  --clients 8 --requests 300 --path "/update/employees/?since=2026-01-01T00:00:00Z" --accept json &

sleep 7
ssh pad-app "docker stop pad-warehouse-2-1"
```

| Moment | `/proxy/stats` |
|---|---|
| inainte | `requestsPerNode: {w1: 8, w3: 8, w2: 8}`, `sickNodes: []` |
| la t=7 s, imediat dupa oprire | `requestsPerNode: {w1: 377, w3: 378, w2: 352}`, `sickNodes: ["warehouse-2"]` |
| final | `requestsPerNode: {w1: 1036, w3: 1037, w2: 352}`, `sickNodes: ["warehouse-2"]` |

```
Total      : 2400 cereri in 24.1 s  ->  100 cereri/s
Latenta    : p50 = 71 ms   p95 = 107 ms   max = 282 ms
Coduri     : 200 2400 (100%)
Cache      : MISS 2400 (100%)
Noduri     : warehouse-3 1029 (43%)  ·  warehouse-1 1028 (43%)  ·  warehouse-2 343 (14%)
```

**Ce se citeste:**

- **Nicio cerere nu a esuat.** Toate cele 2400 au primit `200`, desi un nod din trei a disparut la
  jumatatea rularii. Clientul nu a vazut niciun `502` si niciun timeout: proxy-ul a reluat cererea
  pe alt nod **in cadrul aceleiasi cereri HTTP**.
- **Nodul oprit a iesit din rotatie.** `requestsPerNode` pentru `warehouse-2` a inghetat la `352`
  si nu a mai crescut pana la final, iar `sickNodes` l-a raportat corect. Celelalte doua au
  preluat tot: 43% + 43% fata de 14% ramase la cel oprit.
- **Costul exact al caderii:** proxy-ul a numarat `352` de *incercari* catre `warehouse-2`, dar
  clientii au vazut doar `343` de raspunsuri servite de el. Diferenta de **9** sunt incercarile
  care au esuat si au fost reluate pe alt nod. Noua cereri din 2400, platite o singura data, nu la
  fiecare cerere, pentru ca nodul a intrat apoi in cooldown (`NodeFailureCooldown = 10 s`).
- **Fara degradare vizibila:** `p95 = 107 ms` cu doua noduri in loc de trei.
- `cacheHits` si `cacheMisses` **nu s-au miscat** (`383` / `23`) pe tot parcursul rularii, ceea ce
  confirma ca `/update/employees/` nu intra niciodata in cache.

Dupa `docker start pad-warehouse-2-1`, nodul a revenit si `sickNodes` s-a golit singur, fara nicio
interventie in proxy.

---

## Fata de Lab 3, ce s-a schimbat in cifre

| | Lab 3 (local) | Lab 4 (AWS, din internet) |
|---|---|---|
| `p50` | 0-1 ms | 59-71 ms |
| `p95` | 2.1 s (artefact de la prima conexiune) | 107-270 ms |
| Debit | ~90 cereri/s, dominat de pornire | 100-267 cereri/s, real |
| Stocare | in memorie, nodurile semanate manual | Cassandra partajata |
| Redis | indisponibil in masuratori | ElastiCache, `/proxy/clients` functional |

Artefactul de 2,1 s din Lab 3 a disparut: acolo era costul primei conexiuni pe `localhost`, aici
cifrele sunt latenta reala de retea. Concluzia practica nu se schimba — efectul cache-ului se
citeste pe **raportul HIT/MISS** si pe **numarul de cereri ajunse la noduri**, nu pe `p50`.

---

## Pe scurt

| Ce trebuia dovedit | Unde | Rezultat |
|---|---|---|
| Sistemul e accesibil din internet | toate 3 | `200` la toate, de pe un laptop din afara AWS |
| Cache-ul chiar serveste | Scenariul 2 | 200 de cereri, **0** spre noduri |
| Round-robin peste noduri | Scenariul 1 | `+7 / +7 / +6` din 20 de MISS |
| Stocare comuna intre noduri | Scenariul 1 | `PUT` pe `warehouse-2`, citit de pe `warehouse-3` |
| Un nod oprit nu doboara sistemul | Scenariul 3 | 2400 de cereri, **100% `200`**, 0 erori |
| Nodul mort iese din rotatie | Scenariul 3 | `sickNodes: ["warehouse-2"]`, inghetat la 352 |
| Pull-request-ul nu se cacheaza | Scenariul 3 | `MISS 2400 (100%)` |
| Redis gestionat functioneaza | `/proxy/clients` | clienti reali, cu `requests` si TTL |
