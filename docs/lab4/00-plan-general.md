# Lab 4 — Plan general (Aplicația în nori)

> Lucrarea cere să **mutăm sistemul din Lab 3 în Cloud**. Nu se scrie funcționalitate nouă:
> se împachetează, se desfășoară și se automatizează ce avem deja.
>
> Fișierele pe persoane: [`01-infra-aws-A.md`](01-infra-aws-A.md) ·
> [`02-cicd-B.md`](02-cicd-B.md) · [`03-deploy-cloud-C.md`](03-deploy-cloud-C.md)

---

## 1. Cum se face nota

Sarcina de bază e obligatorie și are două variante. **Doar varianta 2 poate fi combinată cu
sarcinile adiționale**, fiecare valorând `+1`.

| Sarcină | Notă | Alegem? |
|---|---|---|
| Opțiunea 1 — „Hello World" pe Elastic Beanstalk | 6 | **Nu.** Blochează toate `+1`-urile și nu are legătură cu proiectul nostru |
| **Opțiunea 2 — Migrarea proiectului în Cloud** | **8** | **Da** |
| `+` CI/CD | +1 | **Da** — avem deja 95 de teste, lipsește doar pipeline-ul |
| `+` Integrarea unui serviciu Cloud | +1 | **Da** — Redis → ElastiCache, e o variabilă de mediu |
| `+` Containere pe un serviciu Cloud (ECS) | +1 | Rezervă, dacă rămâne timp |
| `+` Automatizarea provizionării (Terraform) | +1 | Ultima, doar dacă merge totul |

**Ținta: 8 + 2 = 10.** Facem a treia sarcină (ECS) ca **marjă de siguranță**, nu ca să adunăm
peste 10: dacă profa taie puncte la una, rămânem tot la 10.

> Ordinea nu e întâmplătoare: primele două `+1` se sprijină pe lucruri care **există deja** în
> repo (testele, `PAD_REDIS`). Celelalte două cer infrastructură nouă.

---

## 2. Ce cere exact sarcina de bază

Din enunț, patru puncte:

1. Cel puțin o instanță virtuală la un Cloud provider;
2. Aplicațiile copiate pe instanțele corespunzătoare;
3. Aplicațiile pornite **și un reverse proxy configurat**;
4. Sistemul reprezentat ca **diagramă**.

Punctul 3 ne avantajează: **avem deja un reverse proxy scris de noi** (`src/proxy`, documentat în
[ADR-004](../../decisions/adr-004-proxy-si-caching.md)). Nu instalăm nginx degeaba — proxy-ul
nostru e exact piesa cerută, și putem și argumenta de ce e „smart", nu doar „reverse".

### Câte instanțe

Enunțul spune: între `2` și `M`, unde `M` = numărul total de instanțe de servicii.

La noi `M = 8`: `broker1`, `broker2`, `cassandra`, `redis`, `warehouse-1/2/3`, `proxy`.

**Propunem 3 instanțe**, suficient ca să se vadă distribuția reală și destul de ieftin:

| Instanță | Ce rulează | Tip | De ce |
|---|---|---|---|
| `pad-edge` | `proxy` | `t3.micro` (1 GB) | Singura cu port public (`8080`). Are nevoie de puțin |
| `pad-app` | `warehouse-1/2/3`, `broker1`, `broker2` | `t3.small` (2 GB) | 5 containere .NET, ~150 MB fiecare |
| `pad-data` | `cassandra` (+ `redis`, până trece pe ElastiCache) | `t3.small`/`t3.medium` | Vezi riscul de mai jos |

---

## 3. Riscul numărul unu: Cassandra nu încape pe free tier

**Citiți asta înainte de orice.** O instanță `t3.micro` are **1 GB RAM**. Cassandra 4.1 nu pornește
sănătos acolo — în `docker-compose.yml` noi i-am pus deja `MAX_HEAP_SIZE: 512M` tocmai ca să
pornească pe un laptop, și tot e la limită. Pe 1 GB va fi omorâtă de OOM killer, probabil chiar în
timpul demonstrației.

Trei ieșiri, în ordinea în care le recomandăm:

| Variantă | Ce înseamnă | Verdict |
|---|---|---|
| **Instanță mai mare doar pentru date** (`t3.small` 2 GB, ideal `t3.medium` 4 GB) | Costă, dar o oprim când nu lucrăm | **Recomandat.** Simplu, sigur, nu atingem codul |
| **Amazon Keyspaces** (Cassandra gestionat) | Ar fi și `+1` la „servicii Cloud" | **Verificați întâi.** Keyspaces e un *subset* de CQL. Noi folosim `USING TIMESTAMP`, `INSERT ... IF NOT EXISTS`, `now()` și `maxTimeuuid()` — nu toate există acolo, iar tabelele se creează asincron. Poate costa două zile |
| **Pornit fără Cassandra** (`PAD_CASSANDRA_HOST` nesetată) | Cele 3 noduri au fiecare datele lui | **Nu.** Distruge demonstrația: același `GET` dă `200` sau `404` după nodul nimerit |

**Decizia practică:** Cassandra rămâne pe o instanță EC2 cu RAM suficient, iar `+1`-ul de servicii
Cloud îl luăm pe **Redis → ElastiCache**, care e o schimbare de o linie.

---

## 4. De rezolvat înainte să începem (blocante)

| # | Ce | Cine | De ce blochează |
|---|---|---|---|
| 1 | **Merge `dev` → `main`** (6 commit-uri în așteptare) și tag `lab3-v1.0` | A | Precondiția din enunț e „Executați proiectul Nr. 2". CI-ul se leagă de `main`, deci `main` trebuie să fie codul bun |
| 2 | **GitHub Student Pack** — [education.github.com/pack](https://education.github.com/pack) | A | Precondiție în enunț. **Nu mai dă credite AWS** (creditul de cloud de acolo e Azure) — creditele AWS vin din planul gratuit al AWS. **Verificarea poate dura zile**, cereți-l azi |
| 3 | **Alarmă de buget în AWS** (AWS Budgets, prag mic, ex. 5 $) | A | Singura plasă de siguranță. Planurile AWS s-au schimbat în ultimii ani — nu vă bazați pe ce scrie într-un tutorial vechi, verificați ce primiți efectiv la înregistrare |
| 4 | **Decizie: bridge-ul lui C** — 5 commit-uri pe `feature/reciver`, nemerge-uite | C + echipa | Dacă intră, lanțul `sender → broker → bridge → proxy → warehouse` merge și în cloud, și demo-ul e complet. Dacă nu, îl scoatem din planuri și din README |

Punctul 4 are o consecință de care să nu uităm: serviciul `bridge` a fost **scos** din
`docker-compose.yml` fiindcă receiver-ul nu accepta `--bridge`. Pe `feature/reciver` acum îl
acceptă. Dacă facem merge, serviciul se pune înapoi în compose **și** se corectează bulletul din
README care spune „Bridge-ul nu există încă".

---

## 5. Împărțirea muncii

Infrastructura și contul AWS sunt la **A** (el face și hosting-ul). Restul se împarte în trei.

| Cine | Partea lui | Fișier |
|---|---|---|
| **A** | Cont AWS, rețea și securitate, cele 3 instanțe, deployment, **diagrama**, integrare + README | [`01-infra-aws-A.md`](01-infra-aws-A.md) |
| **B** | **CI/CD**: GitHub Actions — build, cele 95 de teste, imagini Docker în registru, deploy la merge | [`02-cicd-B.md`](02-cicd-B.md) |
| **C** | **Pregătirea pentru cloud**: `docker-compose.cloud.yml`, configurare prin mediu, **Redis → ElastiCache**, ADR-005 | [`03-deploy-cloud-C.md`](03-deploy-cloud-C.md) |

Sarcinile de rezervă, dacă rămâne timp: **ECS** (B, pleacă de la imaginile din CI) și
**Terraform** (A, pleacă de la infrastructura deja ridicată manual).

---

## 6. Ordinea de lucru

Dependențele contează — nu puteți porni toți trei deodată pe tot.

```
 ZIUA 1   A: Student Pack + cont AWS + alarmă buget + merge dev→main + tag
          C: docker-compose.cloud.yml (local, fără AWS)
          B: workflow de build + teste (merge fără AWS)
             ^ B și C nu au nevoie de cloud ca să înceapă

 ZIUA 2   A: 3 instanțe EC2 + security groups + Docker instalat
          C: predă compose-ul cloud lui A; porniți stiva manual pe instanțe
          B: build și push imagini într-un registru

 ZIUA 3   A: totul pornit, port 8080 public, test din afară
          C: Redis → ElastiCache
          B: deploy automat la merge în main

 ZIUA 4   A: diagrama + README + repetiția demonstrației, cu toți trei
```

**Primul obiectiv real: sistemul pornit manual pe EC2 și accesibil de pe alt calculator.** Asta e
nota 8. Tot restul se adaugă peste.

---

## 7. Ce arătăm la prezentare

Scenariul, în ordine (aceleași lucruri ca la Lab 3, dar peste internet):

1. `curl` către IP-ul public al proxy-ului, de pe un laptop care nu e al nostru → `200`;
2. Aceeași cerere de două ori → `X-Cache: MISS`, apoi `HIT`;
3. `/proxy/stats` → distribuția reală pe cele 3 noduri warehouse;
4. `/proxy/clients` → clienții din ElastiCache;
5. Oprim un container warehouse → cererile continuă, nodul apare în `sickNodes`;
6. `tools/loadtest` rulat de pe laptop către cloud;
7. Un PR cu un test stricat → pipeline-ul blochează merge-ul.

Punctul 7 e cel care demonstrează CI/CD-ul mai convingător decât orice captură de ecran.

---

## 8. Gata când (bifează)

- [ ] `main` conține Lab 3, tag-ul `lab3-v1.0` există
- [ ] Cont AWS cu alarmă de buget activă
- [ ] Minimum 2 (noi: 3) instanțe pornite, aplicațiile rulează pe ele
- [ ] Doar portul proxy-ului e public; se ajunge la sistem din afara rețelei noastre
- [ ] Diagrama sistemului, în repo
- [ ] CI: build + 95 teste pe fiecare PR, blochează la eșec
- [ ] CD: merge în `main` → deploy automat
- [ ] Redis înlocuit cu ElastiCache, documentat în ADR-005
- [ ] README actualizat cu secțiunea de cloud
- [ ] Demonstrația repetată o dată, cronometrată
