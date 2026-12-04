# Lab 4 — CI/CD (partea lui B)

> Ce s-a construit, cum se pornește și ce trebuie setat o singură dată.
> Planul inițial: [`02-cicd-B.md`](02-cicd-B.md). Acolo unde implementarea diferă de plan,
> diferența e spusă explicit mai jos, cu motivul.

---

## 1. Fluxul, pe scurt

```
 PR către dev/main ──► CI: restore → build Release → 95 teste → rezumat + .trx
                       Images (doar PR către main): build pentru cele 5 imagini, fără push
                       └─ oricare pică ⇒ ruleset-ul blochează merge-ul

 merge în main ──► Images:  CI (aceleași teste, pe commit-ul de după merge)
                              │ trece
                              ▼
                            build + push 5 imagini în ghcr.io   (tag: latest + sha-<commit>)
                              │ trec toate 5
                              ▼
                            Deploy (dacă DEPLOY_ENABLED = true)
                              ├─ verifică că imaginile cu tag-ul ăsta există
                              ├─ pad-app:  compose pull + up --wait  (brokere, warehouse-uri)
                              ├─ pad-edge: compose pull + up --wait  (proxy)
                              └─ GET http://<IP public>:8080/health și /employees, din internet
```

Fiecare săgeată e o dependență `needs:` în GitHub Actions: dacă un pas pică, cei de după **nu
pornesc**. Așa e îndeplinită condiția „deploy doar dacă build-ul și testele au trecut”, prin
structura pipeline-ului, nu printr-o convenție.

---

## 2. Fișierele

| Fișier | Rol |
|---|---|
| `.github/workflows/ci.yml` | Build + teste. PR către `main`/`dev`, push pe `dev`, apelat din `images.yml` pe `main` |
| `.github/workflows/images.yml` | Pe PR: build de verificare. Pe `main`: CI → push imagini → deploy |
| `.github/workflows/deploy.yml` | Deploy prin SSH. Apelat automat sau pornit manual (`workflow_dispatch`) cu un tag |
| `.github/scripts/test-summary.py` | Tabelul cu teste pe pagina rulării + garda `MIN_TESTS` |
| `.github/scripts/deploy-host.sh` | Pe runner: trimite compose-ul, login ghcr, pornește scriptul de pe instanță |
| `.github/scripts/remote-deploy.sh` | Pe instanță: `pull` + `up --wait`, rollback automat la eșec |
| `.github/dependabot.yml` | PR-uri săptămânale cu versiuni noi ale acțiunilor folosite |
| `.gitattributes` | Forțează LF pe scripturi; cu CRLF de pe Windows bash pică pe runner și pe EC2 |

> Dacă repo-ul are deja `.gitattributes`, adăugați liniile, nu înlocuiți fișierul.

---

## 3. Cerințe → unde sunt îndeplinite

| Cerință (enunț + slide-uri) | Unde |
|---|---|
| Teste unit/integration în proiect | `tests/`, existente; CI le rulează pe toate |
| CI: build din repo + teste | `ci.yml`, job-ul **Build & test** |
| CI integrat cu Git, pe branch-ul principal | declanșat de PR și de push; pe `main` prin `images.yml` |
| CD: deploy în cloud doar dacă build + teste trec | `images.yml`: `ci` → `images` → `deploy`, legate prin `needs` |
| Pipeline-ul blochează PR-urile la eșec | ruleset pe `main`, cu **Build & test** ca check obligatoriu (secțiunea 4.1) |
| Cel puțin un review | același ruleset, 1 aprobare |
| Acoperirea testelor nu scade | **parțial**, vezi secțiunea 8: e păzit numărul de teste, nu procentul de acoperire |

---

## 4. De setat o singură dată

### 4.1 Ruleset pe `main` (B, după primul PR care aduce `ci.yml`)

GitHub lasă un check să fie ales ca obligatoriu doar după ce a rulat cel puțin o dată. Deci:
întâi PR-ul cu workflow-urile, apoi ruleset-ul.

**Settings → Rules → Rulesets → New branch ruleset**

- *Enforcement status*: **Active**
- *Target branches*: `main` (Include default branch)
- ☑ **Restrict deletions**
- ☑ **Block force pushes**
- ☑ **Require a pull request before merging** — *Required approvals*: **1**
- ☑ **Require status checks to pass** — adaugă **`Build & test`**
  (opțional și cele 5 `Docker image (…)`, ca un Dockerfile stricat să blocheze și el merge-ul)

> **Atenție, repo privat:** pe planul GitHub Free, regulile de branch pe repo-uri **private**
> **nu se aplică**. Merge-ul nu e blocat, deci demo-ul de la punctul 7 nu
> funcționează. Soluții: repo-ul public, sau GitHub Pro pe contul **proprietarului** repo-ului.
> Pro vine gratuit cu Student Pack, pe care oricum îl cerem (punctul 2 din planul general).

### 4.2 Variabila care pornește deploy-ul

**Settings → Secrets and variables → Actions → Variables → New repository variable**

`DEPLOY_ENABLED` = `true`, **doar după** ce sunt îndeplinite secțiunile 4.3–4.5 și
`docker-compose.cloud.yml` e în `main`. Până atunci, la merge, pipeline-ul face teste + imagini
și se oprește fără eroare, iar job-ul **Deploy** apare ca *skipped*.

### 4.3 Cheia de deploy și secretele (A)

Cheie **separată**, folosită doar de CI. Nu cheia EC2 creată la lansarea instanțelor și nu cheia
personală a cuiva: dacă scapă, o scoatem din `authorized_keys` fără să ne blocăm accesul.

```bash
ssh-keygen -t ed25519 -C pad-ci -N "" -f pad-ci      # pad-ci (privată) și pad-ci.pub
```

Pe instanțe, în `~/.ssh/authorized_keys` al utilizatorului de deploy:

```text
# pad-edge: poate rula comenzi și poate deschide tunel DOAR către SSH-ul lui pad-app
restrict,port-forwarding,permitopen="<IP_PRIVAT_PAD_APP>:22" ssh-ed25519 AAAA... pad-ci

# pad-app
restrict ssh-ed25519 AAAA... pad-ci
```

Amprentele host-urilor (`known_hosts`), ca deploy-ul să refuze un server care nu e al nostru:

```bash
ssh-keyscan -t ed25519 <IP_PUBLIC_PAD_EDGE>  > known_hosts
ssh <user>@<IP_PUBLIC_PAD_EDGE> ssh-keyscan -t ed25519 <IP_PRIVAT_PAD_APP> >> known_hosts
ssh-keygen -lf known_hosts   # compară cu: ssh-keygen -lf /etc/ssh/ssh_host_ed25519_key.pub, rulat pe fiecare instanță
```

**Settings → Secrets and variables → Actions → Secrets**:

| Secret | Valoare |
|---|---|
| `DEPLOY_SSH_KEY` | conținutul fișierului `pad-ci` (cu tot cu liniile `-----BEGIN/END-----`) |
| `DEPLOY_KNOWN_HOSTS` | conținutul fișierului `known_hosts` de mai sus |
| `DEPLOY_USER` | `ubuntu` pe Ubuntu, `ec2-user` pe Amazon Linux |
| `EDGE_HOST` | IP-ul **public** al `pad-edge` |
| `APP_HOST` | IP-ul **privat** al `pad-app` |

După asta, ștergeți `pad-ci` de pe laptop. Nimic din tabelul de mai sus nu se pune în repo,
nici în `.env`, nici comentat.

### 4.4 Pe fiecare instanță deployată (`pad-edge`, `pad-app`) (A)

- Docker Engine + plugin-ul `compose` **v2.17 sau mai nou** (`docker compose version`);
  `--wait-timeout` nu există înainte.
- Utilizatorul de deploy în grupul `docker`: `sudo usermod -aG docker <user>`, apoi re-login.
- `~/pad/.env` cu valorile specifice instanței (IP privat Cassandra, endpoint ElastiCache,
  lista nodurilor warehouse pentru proxy). **Nu pune `COMPOSE_PROFILES` în el**: profilul îl
  alege deploy-ul, iar verificarea de mai jos ar pica.

### 4.5 Rețea (A)

| Instanță | Port | Sursă | Pentru |
|---|---|---|---|
| `pad-edge` | 8080 | `0.0.0.0/0` | clienți + smoke test-ul din pipeline |
| `pad-edge` | 22 | `0.0.0.0/0` | runner-ele GitHub (vezi mai jos) |
| `pad-app` | 22 | security group-ul lui `pad-edge` | SSH prin `pad-edge` (ProxyJump) |

**De ce 22 e deschis spre internet pe `pad-edge`.** Runner-ele găzduite de GitHub nu au IP-uri
fixe (sunt mii de intervale Azure, care se schimbă), deci nu le putem pune pe o listă albă.
Ce limitează riscul: autentificare doar cu cheie (parolele sunt dezactivate implicit pe AMI-urile
EC2), cheie dedicată cu `restrict`, iar `pad-app` și `pad-data` **nu** au 22 public. Alternativa
fără port 22 deschis e AWS Systems Manager (Run Command), dar cere credențiale AWS în GitHub
(OIDC + rol IAM); am ales SSH ca fiind mai simplu în timpul pe care îl avem.

**IP-ul public se schimbă** la fiecare stop/start al instanței, iar `EDGE_HOST` și
`DEPLOY_KNOWN_HOSTS` devin greșite. Ori `pad-edge` primește un **Elastic IP**, ori se actualizează
cele două secrete după fiecare pornire. IP-ul privat al lui `pad-app` rămâne același la stop/start.

---

## 5. Contractul cu `docker-compose.cloud.yml` (C)

Deploy-ul presupune trei lucruri despre fișierul lui C. Dacă unul nu e respectat, deploy-ul
pică cu un mesaj clar, nu pornește ceva greșit.

1. **Fiecare serviciu are exact un profil**: `edge` (proxy), `app` (brokere, warehouse-uri,
   bridge-ul dacă intră), `data` (cassandra, redis). Un serviciu fără profil ar porni pe toate
   instanțele. `remote-deploy.sh` verifică asta înainte de orice `pull`.
2. **Imaginile noastre folosesc `PAD_IMAGE_TAG`**, cu `latest` ca valoare implicită pentru
   pornirea manuală.
3. **Configurația specifică instanței vine din `.env`**, nu e scrisă în compose.

Exemplu, doar pentru forma așteptată:

```yaml
services:
  warehouse-1:
    image: ghcr.io/mitateg/pad-warehouse:${PAD_IMAGE_TAG:-latest}
    profiles: [app]
    environment:
      PAD_WAREHOUSE_NAME: warehouse-1
      PAD_CASSANDRA_HOST: ${PAD_CASSANDRA_HOST}
    restart: unless-stopped

  proxy:
    image: ghcr.io/mitateg/pad-proxy:${PAD_IMAGE_TAG:-latest}
    profiles: [edge]
    ports: ["8080:8080"]
    environment:
      PAD_WAREHOUSE_NODES: ${PAD_WAREHOUSE_NODES}
      PAD_REDIS: ${PAD_REDIS}
    restart: unless-stopped
```

O notă pentru healthcheck-uri: imaginile `mcr.microsoft.com/dotnet/aspnet:8.0` **nu au** nici
`curl`, nici `wget`. Un `healthcheck` cu `curl` va pica mereu, iar `up --wait` va raporta
serviciul ca nesănătos. Fără healthcheck, `--wait` așteaptă doar ca containerul să fie pornit;
smoke test-ul de la final verifică oricum calea reală, din internet.

**De ce nu se deployează pe `pad-data`**, deși planul spunea „pe fiecare instanță”: acolo rulează
doar imagini publice (`cassandra`, `redis`) pe care nu le construim noi, deci un merge nu are ce
schimba pe ele. Un `up` acolo putea doar să repornească Cassandra, cu 30–60 s de indisponibilitate.
`pad-data` se administrează manual de A.

---

## 6. Demo, punctul 7: „un PR cu un test stricat e blocat”

Pregătit dinainte, ca să nu depindem de viteza runner-ului în fața profesoarei:

1. Branch `demo/test-stricat` din `main`; într-un test simplu din `tests/` se schimbă valoarea
   așteptată (ex. `Assert.Equal(200, …)` → `Assert.Equal(201, …)`). Commit, push.
2. PR către `main`. După ~2 minute: **Build & test** roșu, butonul de merge blocat cu
   „Required status check … failing”.
3. La prezentare: deschidem PR-ul, arătăm check-ul roșu, rezumatul rulării (tabelul cu testul
   picat, numit explicit) și butonul blocat.
4. Opțional, live: revert la commit, push → check verde → merge permis după review.

Argumentul de spus: în Lab 3 am comis `PAD.sln` cu markeri de conflict și soluția nu se mai
deschidea. Pasul **Restore** din CI ar fi picat în primele secunde, pe PR, înainte de merge.

---

## 7. Rollback

- **Automat, pe instanță:** dacă noua versiune nu trece de `up --wait`, `remote-deploy.sh` repornește
  tag-ul de dinainte (salvat în `~/pad/.deployed-tag-<profil>`) și job-ul iese roșu.
- **Manual:** *Actions → Deploy → Run workflow*, cu tag-ul unei versiuni bune
  (`sha-<commit complet>`, vizibil în *Packages* sau în rezumatul deploy-ului anterior).
  Pipeline-ul verifică întâi că imaginile cu acel tag există.

Rollback-ul automat acoperă cazul „containerul nu pornește”. Nu acoperă „pornește, dar smoke
test-ul din internet pică” (ex. security group greșit), unde rollback-ul nu ar repara nimic.

---

## 8. Limite cunoscute

- **Acoperirea testelor nu e măsurată.** Nu am putut verifica dacă proiectele de teste au
  `coverlet.collector`; fără el, colectarea de acoperire nu produce niciun raport.
  Ce e implementat în loc: CI-ul pică dacă rulează mai puțin de `MIN_TESTS` (95) teste, deci un
  proiect de teste scos din soluție nu trece neobservat. Pentru procent: `coverlet.collector` în
  fiecare proiect de teste + `--collect:"XPlat Code Coverage"` la `dotnet test`.
- **Doar `linux/amd64`.** Pe instanțe ARM (`t4g`) imaginile nu pornesc. Planul folosește `t3`.
- **ECS (`+1` de rezervă)** nu e început. Imaginile din ghcr.io sunt punctul de plecare.

---

## 9. Starea verificării

| Verificat | Cum |
|---|---|
| Sintaxa și semantica celor 3 workflow-uri | `actionlint` (include `shellcheck` pe toți pașii `run`), fără erori |
| Scripturile shell | `shellcheck`, fără erori |
| `test-summary.py` | 3 cazuri cu fișiere `.trx` construite: 95 teste OK, 60 teste (pică), zero fișiere (pică) |
| `remote-deploy.sh` | 5 cazuri cu un `docker` simulat: primul deploy, al doilea, eșec cu rollback, serviciu fără profil, `.env` lipsă |
| Nume, căi, porturi | luate din Dockerfile-urile și `Program.cs` reale (`src/receivers`, proxy pe 8080, `/health`, `/employees`) |

| **Neverificat încă** (de bifat la prima rulare) |
|---|
| O rulare reală pe GitHub (nimic nu a rulat încă pe un runner) |
| `dotnet build/test -c Release` pe soluție; până acum s-a rulat doar `Debug` |
| Că `dotnet test` raportează exact 95; dacă e altfel, se corectează `MIN_TESTS` |
| Push-ul în ghcr.io și deploy-ul pe EC2: așteaptă infrastructura lui A și compose-ul lui C |
