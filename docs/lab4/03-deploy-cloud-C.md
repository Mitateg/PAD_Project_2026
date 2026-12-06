# Lab 4 — Partea lui C (Compose pentru cloud, ElastiCache, bridge)

> **Tu ești C.** Faci legătura între infrastructura lui A și pipeline-ul lui B: fișierele de
> desfășurare și configurarea. Plus `+1`-ul cel mai ieftin din tot laboratorul — mutarea lui Redis
> pe ElastiCache, care la noi e aproape o variabilă de mediu. Poți începe local, fără AWS.
>
> Planul comun: [`00-plan-general.md`](00-plan-general.md)

---

## 1. Problema de rezolvat: compose-ul nostru nu merge pe mai multe calculatoare

În Lab 3, proxy-ul găsea nodurile prin `http://warehouse-1:5000` — DNS-ul intern al rețelei
compose. În cloud, warehouse-urile sunt pe **altă instanță EC2**. Numele `warehouse-1` nu mai
înseamnă nimic acolo.

Ce se schimbă concret:

| Lab 3 (un calculator) | Lab 4 (3 instanțe) |
|---|---|
| warehouse-urile folosesc `expose: 5000` | trebuie să **publice** `5001:5000`, `5002:5000`, `5003:5000` pe gazdă |
| `PAD_WAREHOUSE_NODES=http://warehouse-1:5000,...` | `PAD_WAREHOUSE_NODES=http://<ip-privat-app>:5001,...` |
| `PAD_CASSANDRA_HOST=cassandra` | `PAD_CASSANDRA_HOST=<ip-privat-data>` |
| `PAD_REDIS=redis:6379` | endpoint-ul ElastiCache |
| un singur `docker compose up` | câte o pornire pe fiecare instanță, cu serviciile ei |

**IP-urile private rămân aceleași după un restart de instanță**, deci se pot scrie într-un `.env`
o singură dată. Cele publice se schimbă — nu le folosi în configurare.

---

## 2. `docker-compose.cloud.yml`

Un fișier, cu `profiles` pentru fiecare instanță, ca A să poată porni doar ce îi trebuie:

```bash
docker compose -f docker-compose.cloud.yml --profile edge up -d    # pe pad-edge
docker compose -f docker-compose.cloud.yml --profile app  up -d    # pe pad-app
docker compose -f docker-compose.cloud.yml --profile data up -d    # pe pad-data
```

Ce trebuie să fie diferit față de `docker-compose.yml`:

- **toate adresele din `.env`**, niciun IP scris în fișier (`.env` intră în `.gitignore`, iar în
  repo rămâne un `.env.example` cu valori false);
- **imagini din registru**, nu `build:` — altfel fiecare instanță compilează .NET pe un `t3.micro`;
  ia tag-urile de la B (`ghcr.io/mitateg/pad-*`);
- **fără `./logs` și `./data` montate de pe gazdă.** Logger-ul nostru scrie deja și pe consolă,
  deci `docker logs` arată tot, iar la o eroare de scriere în fișier aplicația nu cade. Singurul
  volum care chiar trebuie păstrat e cel cu datele Cassandra;
- `restart: unless-stopped` pe serviciile care trebuie să revină după un reboot de instanță;
- `sender` și `receiver` rămân cu profilul `interactiv` — se rulează manual, la demo.

Testează-l **local întâi**, pe un singur calculator, cu `127.0.0.1` în loc de IP-urile private.
Dacă merge local cu porturi publicate în loc de nume de servicii, va merge și în cloud.

---

## 3. `+1` — Redis înlocuit cu ElastiCache

Partea bună: proxy-ul citește adresa din `PAD_REDIS` și tratează deja Redis ca **opțional** —
dacă nu răspunde, pornește oricum și `/proxy/clients` întoarce `Redis unavailable`. Deci schimbarea
e de o linie, iar riscul e mic.

Pași:

1. ElastiCache for Redis, **cluster mode dezactivat**, un singur nod, nodul cel mai mic.
2. Security group care permite `6379` **doar** din `sg-app` și `sg-edge`.
3. `PAD_REDIS=<endpoint>.cache.amazonaws.com:6379`.

Trei capcane, în ordinea în care te vor lovi:

- **Criptare în tranzit.** Dacă o activezi, trebuie `ssl=true` în șirul de conexiune:
  `endpoint:6379,ssl=true`. Codul nostru folosește `ConfigurationOptions.Parse`, deci acceptă
  opțiunea fără modificări.
- **Cluster mode.** `/proxy/clients` face `redis.GetServer(redis.GetEndPoints().First())` ca să
  listeze cheile `client:*`. Pe un ElastiCache cu cluster mode activat, asta se comportă altfel
  sau pică. **Lasă cluster mode dezactivat** — nu ne trebuie, și ne păstrează endpoint-ul.
- **Nu se vede de pe laptop.** ElastiCache e accesibil doar din VPC. Testezi de pe o instanță, prin
  SSH, nu de acasă.

Verificare, de pe `pad-edge`:

```bash
curl -s http://localhost:8080/health      # trebuie: "redis":"connected"
curl -s http://localhost:8080/proxy/clients
```

`"redis":"connected"` e tot ce trebuie să vezi ca să știi că `+1`-ul e luat.

### ADR-006

Scrie `docs/decisions/adr-006-elasticache.md`, în stilul celorlalte (**fără diacritice**): ce am
înlocuit, de ce un serviciu gestionat în loc de un container Redis, ce am pierdut (nu mai merge pe
laptop fără Redis local), ce am câștigat. A scrie separat ADR-005 despre platformă, nu vă călcați.

---

## 4. Bridge-ul: decizia ta

Ai 5 commit-uri pe `feature/reciver` care implementează `--bridge`, `--proxy-url`,
`IMessageHandler`, `WarehouseBridgeHandler` și deduplicarea după `messageId`. Nu sunt merge-uite.
Am verificat: **nu dau conflict cu `dev`** și nu ating `docker-compose.yml`.

Dacă le merge-uiți — și merită, pentru că face lanțul complet demonstrabil în cloud — mai sunt
două lucruri de dus până la capăt, altfel documentația contrazice codul:

1. serviciul `bridge` se pune **înapoi** în compose (l-am scos când `--bridge` nu exista);
2. bulletul din [`README.md:389`](../../../README.md) care spune „**Bridge-ul nu există încă**"
   devine fals și trebuie rescris.

Dacă nu le merge-uiți, spune-o echipei acum, ca să nu apară în diagramă o săgeată care nu există.

---

## 5. Ordinea în care lucrezi

| # | Ce | Depinde de AWS? |
|---|---|---|
| 1 | `docker-compose.cloud.yml` + `.env.example`, testat local | **Nu**, începe azi |
| 2 | Decizia și merge-ul bridge-ului | Nu |
| 3 | Predai compose-ul lui A, porniți manual pe instanțe | Da |
| 4 | ElastiCache + `PAD_REDIS` + ADR-006 | Da |

---

## 6. Gata când

- [ ] `docker-compose.cloud.yml` merge local, cu porturi publicate în loc de nume de servicii
- [ ] `.env.example` în repo, `.env` în `.gitignore`, niciun IP sau secret comis
- [ ] Imaginile vin din registru, nu se construiesc pe instanțe
- [ ] Stiva pornește pe cele 3 instanțe cu cele 3 profiluri
- [ ] `/health` arată `"redis":"connected"` către ElastiCache
- [ ] `/proxy/clients` întoarce clienți reali
- [ ] ADR-006 scris
- [ ] Bridge: decis, și dus până la capăt în cod + compose + README
