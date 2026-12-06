# Lab 4 — Partea lui B (CI/CD)

> **Tu ești B.** Ai cea mai bună poziție din echipă: sarcina ta valorează `+1`, iar jumătate din
> muncă e deja făcută — **avem 95 de teste care trec** și `Dockerfile` pentru toate cele 5
> servicii. Lipsește doar pipeline-ul. Și poți începe **fără să aștepți AWS-ul**.
>
> Planul comun: [`00-plan-general.md`](00-plan-general.md)

---

## 1. Ce cere enunțul

Patru puncte:

1. Câteva teste unit/integration în proiect — **avem deja 95**;
2. Un proces **CI** care face build din repo și rulează testele;
3. CI integrat cu repo-ul Git, pe branch-ul principal;
4. Un proces **CD** care face deploy în Cloud, **doar dacă build-ul și testele au trecut**.

Slide-urile de la curs adaugă condiții pe care merită să le bifezi, pentru că le va căuta:
pipeline integrat cu Git, **pipeline-ul blochează PR-urile la eșec**, cel puțin un review cerut,
acoperirea testelor nu scade.

---

## 2. Ce avem deja (nu rescrie)

| Resursă | Unde | Stare |
|---|---|---|
| 95 de teste | `tests/` — 15 common, 6 contract, 39 warehouse, 35 integrare | trec, ~10 s în total |
| Soluția | `PAD.sln` | `dotnet build` curat, 0 warning |
| Imagini | `src/*/Dockerfile` ×5 | se construiesc **din rădăcina repo-ului** |
| Target | `net8.0` | peste tot |

Testele de integrare pornesc un broker și un warehouse reale pe porturi libere, dar **nu au nevoie
de Cassandra** — rulează pe repository-ul din memorie. Deci merg direct pe un runner GitHub, fără
servicii suplimentare.

---

## 3. Pipeline-ul CI

`.github/workflows/ci.yml`, declanșat la fiecare PR către `main` și `dev`, plus la push pe ele.

Pașii, în ordine:

1. `actions/checkout`
2. `actions/setup-dotnet` cu `8.0.x`
3. `dotnet restore PAD.sln`
4. `dotnet build PAD.sln --no-restore -c Release`
5. `dotnet test PAD.sln --no-build -c Release --logger trx`
6. publică rezultatele testelor ca artefact

Verifică **local, înainte de a împinge**, că merge și în `Release` (noi am rulat până acum doar
`Debug`):

```bash
dotnet build PAD.sln -c Release
dotnet test PAD.sln --no-build -c Release
```

### Ca să blocheze PR-urile

Pipeline-ul care rulează dar nu oprește nimic nu se punctează. În **Settings → Branches → Add
branch ruleset** pe `main`:

- `Require a pull request before merging`, cu minimum 1 review;
- `Require status checks to pass`, și selectezi job-ul de CI;
- `Block force pushes`.

> Ăsta e și singurul punct din tot laboratorul care ne-ar fi prins greșeala din Lab 3: `PAD.sln`
> cu markeri de conflict comiși, care făcea soluția să nu se deschidă. Un CI ar fi picat instant.
> Merită spus la prezentare, e un argument concret, nu teorie.

---

## 4. Imaginile Docker

`.github/workflows/images.yml`, la merge în `main`. Construiește cele 5 imagini și le publică
într-un registru.

**GitHub Container Registry (`ghcr.io`) e cel mai simplu:** nu cere credențiale AWS, merge cu
`GITHUB_TOKEN` și permisiunea `packages: write`. Amazon ECR e alternativa dacă vreți totul în AWS,
dar cere chei și un pas de login în plus.

Atenție la contextul de build — `Dockerfile`-ele copiază `src/common/`, deci se construiesc din
rădăcină:

```bash
docker build -f src/warehouse/Dockerfile -t ghcr.io/mitateg/pad-warehouse:latest .
```

Pune tag dublu: `latest` și SHA-ul commit-ului. Când ceva se strică în cloud, vrei să știi exact
ce versiune rulează, și să te poți întoarce la precedenta.

---

## 5. Pipeline-ul CD

`.github/workflows/deploy.yml`, **doar** după ce CI și imaginile au trecut. Pe fiecare instanță:

```bash
docker compose -f docker-compose.cloud.yml pull
docker compose -f docker-compose.cloud.yml up -d
```

Conexiunea se face prin SSH, cu o cheie pusă în **GitHub Secrets** (`Settings → Secrets and
variables → Actions`). Îți trebuie de la A: IP-urile publice și cheia SSH.

**Reguli pentru secrete, fără excepții:**

- cheia SSH, IP-urile și orice credențial AWS stau **numai** în GitHub Secrets;
- nimic din ele nu ajunge într-un fișier din repo, nici în `.env`, nici comentat, nici „temporar";
- nu le afișa cu `echo` în pași de depanare — logurile de Actions sunt vizibile.

Dacă deployment-ul automat se dovedește complicat în timpul rămas, **o variantă manuală bine
documentată e mai bună decât un pipeline pe jumătate**: un workflow cu `workflow_dispatch` pe care
îl apeși tu se punctează tot ca CD.

---

## 6. Ordinea în care lucrezi

| # | Ce | Depinde de AWS? |
|---|---|---|
| 1 | `ci.yml` — build + teste | **Nu**, începe azi |
| 2 | Branch protection pe `main` | Nu |
| 3 | `images.yml` — build + push în ghcr.io | Nu |
| 4 | `deploy.yml` — SSH + `compose pull && up` | Da, aștepți IP-urile de la A |

Primele trei sunt independente de restul echipei. Fă-le cât A se luptă cu contul AWS.

---

## 7. Sarcina de rezervă: containere pe ECS (`+1`)

Doar dacă pipeline-ul e gata și stabil. Atenție: **a rula `docker compose` pe o instanță EC2 nu
se punctează** la sarcina asta — aia e tot „instanță virtuală". Enunțul cere un *serviciu de
containere* al providerului: ECS cu Fargate, sau EKS.

Dacă te apuci, ia o felie mică: **doar cele 3 noduri warehouse pe ECS Fargate**, cu Cassandra
rămasă pe EC2. Tot sistemul pe ECS înseamnă VPC, subnets, task definitions, service discovery și
load balancer — e mult mai mult decât pare, iar Cassandra pe Fargate are nevoie de stocare
persistentă, ceea ce complică lucrurile încă o dată.

---

## 8. Gata când

- [ ] `ci.yml` rulează la fiecare PR și raportează cele 95 de teste
- [ ] Un PR cu un test stricat **nu se poate face merge** — demonstrabil, e punctul 7 din demo
- [ ] Branch protection pe `main`, cu review cerut
- [ ] Cele 5 imagini se publică automat la merge în `main`, cu tag `latest` + SHA
- [ ] Deploy automat (sau `workflow_dispatch` documentat) către instanțe
- [ ] Niciun secret în repo
