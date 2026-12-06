# Lab 4 — Runbook AWS (partea lui A), pas cu pas

> Tot ce are A de făcut, în ordinea în care trebuie făcut. B și C și-au terminat partea:
> pipeline-ul ([`cicd.md`](cicd.md)) și `docker-compose.cloud.yml` sunt pe `main` și funcționează.
> Singurul lucru care lipsește este infrastructura.
>
> Bifează pe măsură ce avansezi. Nu sări faze: fiecare depinde de cea dinainte.

---

## Ce construim

```
 internet ──8080──► pad-edge (t3.micro)      proxy
                        │ 5001-5003
                        ▼
                    pad-app  (t3.small)      warehouse-1/2/3, broker1, broker2
                        │ 9042
                        ▼
                    pad-data (t3.small+)     cassandra

 pad-edge ──6379──► ElastiCache (Redis gestionat, nu rulează în container)
```

Doar portul `8080` al lui `pad-edge` este public. Restul se vorbește prin IP-uri **private**.

---

## Faza 1 — Security groups (întâi ele, apoi instanțele)

EC2 → Security Groups → Create. Patru grupuri, în aceeași regiune și același VPC.
La „Source" alegi **alt security group**, nu un IP, acolo unde scrie `sg-...`.

| Grup | Tip | Port | Sursă | Pentru |
|---|---|---|---|---|
| `sg-edge` | Custom TCP | `8080` | `0.0.0.0/0` | clienți, load test, smoke test-ul din pipeline |
| `sg-edge` | SSH | `22` | `0.0.0.0/0` | runner-ele GitHub n-au IP-uri fixe (vezi nota) |
| `sg-app` | Custom TCP | `5001-5003` | `sg-edge` | proxy → cele 3 noduri warehouse |
| `sg-app` | SSH | `22` | `sg-edge` | deploy prin `pad-edge` |
| `sg-data` | Custom TCP | `9042` | `sg-app` | warehouse → Cassandra |
| `sg-data` | SSH | `22` | `sg-edge` | administrare |
| `sg-cache` | Custom TCP | `6379` | `sg-edge` | proxy → ElastiCache (doar proxy-ul folosește Redis) |

Creează mai întâi `sg-edge` gol, apoi celelalte — altfel nu-l poți selecta ca sursă.

> **De ce `22` e public pe `pad-edge`:** runner-ele GitHub n-au adrese fixe. Ce limitează riscul:
> doar autentificare cu cheie (parolele sunt dezactivate pe AMI-urile EC2), o cheie dedicată cu
> `restrict`, iar `pad-app` și `pad-data` nu au `22` public.

- [ ] Cele 4 grupuri create
- [ ] `9042` și `6379` **nu** sunt deschise spre `0.0.0.0/0`

---

## Faza 2 — Cele trei instanțe

EC2 → Launch instance. **Ubuntu Server 24.04 LTS**, arhitectură **x86_64** (nu ARM/Graviton —
imaginile se construiesc pe runnere x86 și nu pornesc pe ARM).

| Nume | Tip | Disc | Security group |
|---|---|---|---|
| `pad-edge` | `t3.micro` | 10 GB | `sg-edge` |
| `pad-app` | `t3.small` | 20 GB | `sg-app` |
| `pad-data` | `t3.small` (ideal `t3.medium`) | 30 GB | `sg-data` |

`pad-data` **nu** poate fi `t3.micro`: Cassandra pe 1 GB RAM e omorâtă de OOM killer.
`pad-app` are nevoie de 20 GB pentru că rulează 5 containere .NET și imaginile se adună.

Folosește **aceeași pereche de chei** pentru toate trei, e mai simplu.

**Elastic IP pentru `pad-edge`:** EC2 → Elastic IPs → Allocate → Associate cu `pad-edge`.
Fără el, IP-ul public se schimbă la fiecare stop/start și trebuie refăcute două secrete GitHub
de fiecare dată.

Notează acum, îți trebuie peste tot mai jos:

```
pad-edge  IP public (Elastic):  ___________
pad-app   IP privat:            ___________
pad-data  IP privat:            ___________
```

IP-urile private **rămân aceleași** după stop/start. Cel public nu, de aceea Elastic IP.

- [ ] 3 instanțe pornite
- [ ] Elastic IP asociat cu `pad-edge`
- [ ] IP-urile notate

---

## Faza 3 — Docker pe fiecare instanță

Pe **toate trei**, prin SSH. Repo-ul oficial Docker, nu pachetul din Ubuntu: scriptul de deploy
folosește `--wait-timeout`, care cere **compose v2.17 sau mai nou**.

```bash
sudo apt-get update
sudo apt-get install -y ca-certificates curl
sudo install -m 0755 -d /etc/apt/keyrings
sudo curl -fsSL https://download.docker.com/linux/ubuntu/gpg -o /etc/apt/keyrings/docker.asc
sudo chmod a+r /etc/apt/keyrings/docker.asc
echo "deb [arch=$(dpkg --print-architecture) signed-by=/etc/apt/keyrings/docker.asc] https://download.docker.com/linux/ubuntu $(. /etc/os-release && echo $VERSION_CODENAME) stable" \
  | sudo tee /etc/apt/sources.list.d/docker.list > /dev/null
sudo apt-get update
sudo apt-get install -y docker-ce docker-ce-cli containerd.io docker-compose-plugin
sudo usermod -aG docker ubuntu
```

**Ieși și reintră pe SSH**, altfel grupul `docker` nu se aplică. Apoi verifică:

```bash
docker compose version    # trebuie v2.17 sau mai nou
docker ps                 # trebuie să meargă fără sudo
```

- [ ] Docker pe toate trei, `docker ps` fără `sudo`
- [ ] `docker compose version` ≥ 2.17 pe toate trei

---

## Faza 4 — ElastiCache

ElastiCache → Redis → Create, cu setările astea:

- **Cluster mode: dezactivat.** `/proxy/clients` listează cheile printr-un `GetServer(...)`, care
  pe cluster mode se comportă altfel sau pică.
- Node type: cel mai mic (`cache.t3.micro`)
- Replici: `0`
- Security group: **`sg-cache`**
- Subnet group: același VPC cu instanțele
- Criptare în tranzit: **dezactivată** (mai simplu). Dacă o activezi, adaugi `,ssl=true` la
  sfârșitul lui `PAD_REDIS`.

Copiază **Primary endpoint**-ul.

> **Atenție la cost:** ElastiCache **nu se poate opri**, cum se oprește o instanță EC2. Se
> facturează continuu cât există. Dacă iei pauză câteva zile, **șterge-l** și recreează-l la
> nevoie — durează câteva minute și e singura metodă de a opri costul.

- [ ] ElastiCache creat, cluster mode dezactivat
- [ ] Endpoint notat

---

## Faza 5 — `~/pad/.env` pe fiecare instanță

**Același fișier, identic, pe toate trei.** Compose verifică variabilele obligatorii pentru
*întreg* fișierul, inclusiv pentru serviciile care nu rulează pe instanța aia — deci un `.env`
incomplet pică deploy-ul chiar dacă serviciul lipsă nu te interesează acolo.

Pe fiecare instanță:

```bash
mkdir -p ~/pad && nano ~/pad/.env
```

Conținut, cu valorile tale:

```
PAD_REGISTRY=ghcr.io/mitateg
PAD_TAG=latest
PAD_CASSANDRA_HOST=<IP privat pad-data>
PAD_WAREHOUSE_NODES=http://<IP privat pad-app>:5001,http://<IP privat pad-app>:5002,http://<IP privat pad-app>:5003
PAD_REDIS=<endpoint ElastiCache>:6379
```

**Nu pune `COMPOSE_PROFILES` în el** — profilul îl alege deploy-ul, iar verificarea din
`remote-deploy.sh` ar pica.

- [ ] `~/pad/.env` identic pe toate trei
- [ ] Fără `COMPOSE_PROFILES`

---

## Faza 6 — Cassandra pe `pad-data` (manual, o singură dată)

Pipeline-ul **nu** atinge `pad-data`: acolo rulează doar imagini publice pe care nu le construim
noi, iar un `up` automat ar reporni Cassandra la fiecare merge. Deci o pornești tu.

Pe `pad-data`:

```bash
cd ~/pad
curl -fsSL -o docker-compose.cloud.yml \
  https://raw.githubusercontent.com/Mitateg/PAD_Project_2026/main/docker-compose.cloud.yml
docker compose -f docker-compose.cloud.yml --profile data up -d
docker compose -f docker-compose.cloud.yml --profile data ps
```

Cassandra are nevoie de **60-90 de secunde** până devine `healthy`. Așteaptă până vezi `healthy`
în `ps` înainte de a merge mai departe — altfel warehouse-urile pornesc și nu găsesc baza.

- [ ] Cassandra `healthy` pe `pad-data`

---

## Faza 7 — Cheia de deploy și secretele GitHub

**Pe laptopul tău**, o cheie dedicată doar pentru CI (nu cea de EC2, nu cea personală):

```bash
ssh-keygen -t ed25519 -C pad-ci -N "" -f pad-ci
```

Pune partea publică (`pad-ci.pub`) în `~/.ssh/authorized_keys` pe `pad-edge` și `pad-app`:

```text
# pe pad-edge — poate deschide tunel DOAR către SSH-ul lui pad-app
restrict,port-forwarding,permitopen="<IP_PRIVAT_PAD_APP>:22" ssh-ed25519 AAAA... pad-ci

# pe pad-app
restrict ssh-ed25519 AAAA... pad-ci
```

Amprentele serverelor, ca deploy-ul să refuze un server care nu e al nostru:

```bash
ssh-keyscan -t ed25519 <IP_PUBLIC_PAD_EDGE> > known_hosts
ssh ubuntu@<IP_PUBLIC_PAD_EDGE> ssh-keyscan -t ed25519 <IP_PRIVAT_PAD_APP> >> known_hosts
```

**GitHub → Settings → Secrets and variables → Actions → Secrets:**

| Secret | Valoare |
|---|---|
| `DEPLOY_SSH_KEY` | conținutul fișierului `pad-ci`, cu tot cu liniile `-----BEGIN/END-----` |
| `DEPLOY_KNOWN_HOSTS` | conținutul fișierului `known_hosts` |
| `DEPLOY_USER` | `ubuntu` |
| `EDGE_HOST` | Elastic IP-ul lui `pad-edge` |
| `APP_HOST` | IP-ul **privat** al lui `pad-app` |

Apoi **șterge `pad-ci` de pe laptop**. Nimic din tabel nu intră în repo.

- [ ] Cele 5 secrete puse
- [ ] Cheia privată ștearsă de pe laptop

---

## Faza 8 — Probă manuală, înainte de automat

Verifică întâi pe mână că stiva pornește. Pe `pad-app`, apoi pe `pad-edge`:

```bash
cd ~/pad
curl -fsSL -o docker-compose.cloud.yml \
  https://raw.githubusercontent.com/Mitateg/PAD_Project_2026/main/docker-compose.cloud.yml
docker compose -f docker-compose.cloud.yml --profile app up -d    # pe pad-app
docker compose -f docker-compose.cloud.yml --profile edge up -d   # pe pad-edge
```

Dacă `pull` dă `unauthorized`, imaginile din `ghcr.io` sunt private: GitHub → **Packages** →
fiecare pachet `pad-*` → *Package settings* → **Change visibility: Public**. E cel mai simplu;
altfel îți trebuie `docker login ghcr.io` cu un token pe fiecare instanță.

**De pe laptopul tău:**

```bash
curl -s http://<IP_PUBLIC_PAD_EDGE>:8080/health
```

Trebuie să vezi `"redis":"connected"` și cele 3 noduri. Dacă scrie `"redis":"unavailable"`,
problema e la `sg-cache` sau la `PAD_REDIS`.

- [ ] `/health` răspunde din internet, cu Redis conectat

---

## Faza 9 — Pornește deploy-ul automat

**GitHub → Settings → Secrets and variables → Actions → Variables → New repository variable:**

`DEPLOY_ENABLED` = `true`

Apoi: Actions → **Deploy** → *Run workflow*, cu tag-ul `latest`. Dacă trece, orice merge în `main`
va deploya singur de acum.

- [ ] `DEPLOY_ENABLED=true`
- [ ] O rulare manuală de Deploy, verde

---

## Faza 10 — Verificarea completă (asta e demonstrația)

De pe laptop, către `http://<IP_PUBLIC_PAD_EDGE>:8080`:

```bash
curl -i -X PUT -H "Content-Type: application/json" \
  -d '{"id":1,"name":"Ana","position":"Dev","department":"IT"}' \
  http://<IP>:8080/employee/

curl -i -H "Accept: application/json" "http://<IP>:8080/employee/?id=1"   # X-Cache: MISS
curl -i -H "Accept: application/json" "http://<IP>:8080/employee/?id=1"   # X-Cache: HIT
curl -s http://<IP>:8080/proxy/stats
curl -s http://<IP>:8080/proxy/clients

dotnet run --project tools/loadtest -- --url http://<IP>:8080 --clients 20 --requests 10
```

- [ ] `MISS` apoi `HIT`
- [ ] `/proxy/stats` arată distribuție pe cele 3 noduri
- [ ] `/proxy/clients` întoarce clienți din ElastiCache
- [ ] Load test rulat **de pe laptop către cloud**

---

## Faza 11 — Documentația (tot a ta)

| Ce | Unde | Stare |
|---|---|---|
| **ADR-005** — de ce AWS, de ce EC2 cu containere și nu ECS, de ce 3 instanțe din 8 | `docs/decisions/adr-005-*.md` | lipsește (numerotarea sare de la 004 la 006) |
| **Secțiune cloud în README** | `README.md` | lipsește |
| **Corectează bulletul despre bridge** — spune că bridge-ul nu există, dar C l-a implementat și e în compose | [`README.md:389`](../../README.md) | **fals acum** |
| **Diagrama** — cerută explicit în enunț | `docs/diagrams/` | lipsește |
| **Dovezi** — load test din cloud | `docs/evidence/` | lipsește |

---

## Oprirea, ca să nu arzi creditul

```bash
# pe fiecare instanță, sau din consolă: Instance state → Stop
```

- Instanță **oprită** = zero ore de calcul. Discul rămâne, dar e mărunt.
- IP-urile **private** rămân la pornire, deci `.env` și `APP_HOST` nu se schimbă.
- `EDGE_HOST` rămâne valid **doar** dacă ai Elastic IP.
- **ElastiCache nu se oprește** — ori îl ștergi, ori plătești continuu.
- După pornire: Cassandra are nevoie iar de ~60 s până e `healthy`.
