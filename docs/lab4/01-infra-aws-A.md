# Lab 4 — Partea lui A (Cont AWS, instanțe, deployment, diagramă)

> **Tu ești A.** Ai contul AWS și faci hosting-ul, deci toată echipa depinde de tine ca să aibă
> unde desfășura. Începe cu capitolul 1 **azi**: verificarea GitHub Student poate dura zile.
>
> Planul comun: [`00-plan-general.md`](00-plan-general.md)

---

## 1. Precondiții (azi, nu mâine)

### 1.1 GitHub Student Pack — cu emailul de facultate

[education.github.com/pack](https://education.github.com/pack), cu adresa **`@isa.utm.md`**: un
domeniu academic se verifică mult mai repede decât o poză la legitimație.

**Atenție, s-a schimbat:** pachetul **nu mai conține ofertă AWS**. Creditul de cloud de acolo este
Azure (≈100 $). Îl cerem oricum, pentru că e precondiție explicită în enunț, dar **creditele
pentru AWS vin din planul gratuit al AWS**, nu de aici. Dacă înregistrarea la AWS pică (cardul e
problema obișnuită), Azure prin Student Pack e varianta de rezervă — enunțul acceptă oricare
provider.

### 1.2 Cont AWS — cu emailul personal, nu cel de facultate

Emailul contului AWS este **proprietarul contului**: pe el se face resetarea parolei și
recuperarea accesului. Adresa `@isa.utm.md` dispare după absolvire, și odată cu ea controlul
asupra unui cont la care e legat un card bancar. Deci: **Student Pack pe emailul de facultate,
AWS pe Gmail-ul personal.**

Îți trebuie: un **card** (debit merge; AWS face o autorizare temporară de ~1 $, care se întoarce)
și un **telefon** pentru verificare.

La înregistrare alegi între **Free plan** și **Paid plan** — alege Free. Ce primești, pe scurt, la
noiembrie 2026: 100 $ credit la creare, plus până la 100 $ din activități făcute în consolă; planul
gratuit se termină după 6 luni sau când se consumă creditele. **EC2 nu mai e „gratis 12 luni"**
pentru conturi noi — consumă din credite. Citește ce scrie pe pagina de înregistrare, condițiile
s-au schimbat de două ori în doi ani.

### 1.3 Primele patru lucruri, imediat după creare

În ordinea asta, înainte de a porni orice instanță:

1. **MFA pe contul root** (Google Authenticator sau Authy). E un cont cu card legat.
2. **Alarmă de buget** — AWS Budgets, prag 5 $ și încă unul la 20 $, alertă pe email. Una dintre
   activitățile care îți aduc credit suplimentar e chiar „creează un budget", deci o faci oricum.
3. **Un utilizator IAM pentru lucrul zilnic.** Root-ul se folosește doar pentru facturare și
   setări de cont, nu ca să pornești instanțe.
4. **Alege regiunea și nu o mai schimba.** Pe planul gratuit s-ar putea să fii limitat la o
   singură regiune — verifică în consolă ce regiune ți-a dat proiectul și lucrează acolo.
   Dacă poți alege, `eu-central-1` (Frankfurt) sau `eu-north-1` (Stockholm) sunt cele mai
   apropiate de noi. Resursele sunt *per regiune* — ce pornești în altă regiune nu se mai vede
   în consolă, dar se facturează în continuare.
5. **NU apăsa „Activate advanced features".** Este **ireversibilă** (nu te mai poți întoarce pe
   planul gratuit) și, după ea, **nu mai poți câștiga creditele suplimentare**. Deblochează
   lucruri de care nu avem nevoie: mai multe regiuni, servicii enterprise, AWS Organizations.
   Atenție și la faptul că intrarea contului într-un AWS Organizations trece automat pe planul
   plătit.
6. **Câștigă restul creditelor.** Pe lângă cei 100 $ de la creare, mai poți primi până la 100 $
   completând activități în consolă. Una dintre ele este chiar „creează un budget", pe care
   oricum o faci la punctul 2.
4. **Închide Lab 3:** merge `dev` → `main` (6 commit-uri în așteptare), apoi tag-ul:
   ```bash
   git checkout main && git pull
   git tag -a lab3-v1.0 -m "Lab 3: warehouse, proxy, cache, load balancing"
   git push origin lab3-v1.0
   ```

---

## 2. Rețea și securitate

Un singur principiu, același ca la Lab 3: **doar proxy-ul e public.** Restul se vorbește doar
între instanțe, prin IP-uri private.

Fă **trei security group-uri** și pune reguli care referă *alt security group*, nu `0.0.0.0/0`:

| Security group | Port | Sursă permisă | Pentru ce |
|---|---|---|---|
| `sg-edge` | `8080` | `0.0.0.0/0` | Clienții și load test-ul, de oriunde |
| `sg-edge` | `22` | **doar IP-ul tău** | SSH |
| `sg-app` | `5001-5003` | `sg-edge` | Proxy-ul → cele 3 noduri warehouse |
| `sg-app` | `4242-4243` | **doar IP-urile voastre** | Sender/receiver rulați de pe laptopuri |
| `sg-app` | `22` | doar IP-ul tău | SSH |
| `sg-data` | `9042` | `sg-app` | Warehouse → Cassandra |
| `sg-data` | `6379` | `sg-app`, `sg-edge` | Proxy → Redis |
| `sg-data` | `22` | doar IP-ul tău | SSH |

> Dacă pui `9042` deschis spre internet, ai o bază de date Cassandra fără parolă expusă public.
> Se găsește cu scanere automate în ore. Nu o face nici „doar pentru 5 minute".

---

## 3. Instanțele

Trei instanțe, Amazon Linux 2023 sau Ubuntu, în **aceeași regiune și același VPC**:

| Nume | Tip | Rulează | SG |
|---|---|---|---|
| `pad-edge` | `t3.micro` | `proxy` | `sg-edge` |
| `pad-app` | `t3.small` | `warehouse-1/2/3`, `broker1`, `broker2` | `sg-app` |
| `pad-data` | `t3.small` sau `t3.medium` | `cassandra`, `redis` | `sg-data` |

**`pad-data` nu poate fi `t3.micro`.** Cassandra pe 1 GB RAM e omorâtă de OOM killer, exact în
timpul demonstrației. Vezi capitolul 3 din planul general.

Vestea bună: pentru conturile create după 15 iulie 2025, **`t3.small` este eligibil pe planul
gratuit** (alături de `t3.micro`, `t4g.micro`, `t4g.small`). Deci cei 2 GB pentru Cassandra nu
sunt o cheltuială în plus față de ce aveam oricum.

**Folosiți `t3`, nu `t4g`.** Instanțele `t4g` sunt ARM64. Imaginile noastre se construiesc pe
runnere GitHub x86, iar o imagine x86 nu pornește pe ARM. Ar trebui build multi-arhitectură —
muncă în plus, fără niciun câștig pentru noi.

Pe fiecare instanță, după primul SSH:

```bash
sudo dnf install -y docker          # Ubuntu: sudo apt install -y docker.io
sudo systemctl enable --now docker
sudo usermod -aG docker $USER       # apoi ieși și intră din nou pe SSH
docker compose version              # dacă lipsește: instalează plugin-ul docker-compose
```

### Două detalii care te vor încurca dacă nu le știi de la început

**1. Numele de servicii din compose nu mai funcționează între instanțe.** În Lab 3, proxy-ul
găsea `http://warehouse-1:5000` prin DNS-ul rețelei compose. Acum warehouse-urile sunt pe *alt
calculator*. Deci:

- pe `pad-app`, cele 3 containere warehouse trebuie să **publice porturi diferite** pe gazdă:
  `5001:5000`, `5002:5000`, `5003:5000`;
- pe `pad-edge`, proxy-ul primește IP-ul **privat** al lui `pad-app`:
  ```
  PAD_WAREHOUSE_NODES=http://10.0.1.23:5001,http://10.0.1.23:5002,http://10.0.1.23:5003
  ```

C se ocupă de `docker-compose.cloud.yml` care face asta — tu îi dai IP-urile private.

**2. IP-ul privat rămâne la restart, cel public nu.** Dacă oprești instanțele ca să nu plătești
(și ar trebui s-o faci), la pornire `pad-edge` primește alt IP public și toate linkurile voastre
mor. Soluție: **un Elastic IP, doar pentru `pad-edge`.** Adresele IPv4 publice se taxează orar, dar
sunt cenți pe zi — merită ca să nu refaci documentația de fiecare dată.

---

## 4. Deployment

Două variante. Începe cu A, treci la B după ce B termină pipeline-ul.

**Varianta A — manual, pentru primul deployment.** Clonezi repo-ul pe fiecare instanță și
construiești local:

```bash
git clone https://github.com/Mitateg/PAD_Project_2026.git && cd PAD_Project_2026
docker compose -f docker-compose.cloud.yml up -d --build <serviciile de pe instanța asta>
```

Dezavantaj: construiește imaginile pe `t3.micro`, ceea ce e lent și poate rămâne fără memorie.

**Varianta B — imagini gata construite.** B publică imaginile din CI într-un registru
(GitHub Container Registry e cel mai simplu, Amazon ECR dacă vreți să rămâneți în AWS).
Instanțele doar fac `docker compose pull` și `up -d`. Ăsta e deployment-ul final.

---

## 5. Diagrama (cerută explicit în enunț)

Enunțul cere „sistemul obținut sub forma unei diagrame". Pune-o în repo, nu doar în prezentare —
`docs/diagrams/lab4-aws.md` ca diagramă mermaid, sau un PNG în `docs/diagrams/`.

Trebuie să se vadă:

- cele 3 instanțe EC2, cu tipul și ce rulează pe fiecare;
- **ce port e public** (doar `8080`) și ce e doar intern;
- fluxul: client → proxy → warehouse ×3 → Cassandra, și proxy → ElastiCache;
- unde intră brokerul și sender/receiver;
- dacă faceți CI/CD: GitHub → pipeline → registru → instanțe.

> Diagrama care arată „un dreptunghi cu AWS în mijloc" nu valorează nimic. Ce se notează e că se
> vede **ce rulează unde și ce e expus**.

---

## 6. Costuri — reguli simple

- **Oprește instanțele când nu lucrezi.** Instanță oprită = zero ore de calcul facturate (discul
  se plătește în continuare, dar e mărunt).
- Elastic IP-ul neatașat de o instanță pornită se taxează mai scump decât unul atașat. Dacă
  oprești instanțele pentru câteva zile, eliberează-l.
- `docker system prune -a` pe instanțe, dacă rămâi fără disc — pe un volum de 8-10 GB, imaginile
  .NET se adună repede.
- Uită-te în Cost Explorer o dată pe zi în primele zile. Alarma de buget e plasa, nu monitorul.

---

## 7. Partea ta de integrare (la final)

Ca și la Lab 3, tu aduni totul:

1. **README** — secțiune nouă „Desfășurare în Cloud": arhitectura, instanțele, variabilele de
   mediu, cum se pornește, cum se oprește.
2. **ADR-005** — de ce AWS, de ce EC2 cu containere și nu ECS/Beanstalk, de ce 3 instanțe și nu 8.
   Același stil ca [ADR-004](../../decisions/adr-004-proxy-si-caching.md), fără diacritice.
3. **Dovezi** — `docs/evidence/`: load test rulat **de pe laptop către cloud**, nu local. Acum ai
   și latență de rețea reală, deci cifrele chiar înseamnă ceva, spre deosebire de rularea de la
   Lab 3 unde totul era pe `localhost`.
4. Repetiția demonstrației, cu toți trei.

---

## 8. Sarcina de rezervă: Terraform (`+1`)

Doar după ce totul merge manual. Avantajul e că scrii Terraform pentru o infrastructură pe care
deja o înțelegi, nu ghicind.

Minimul care se punctează: VPC + security group-uri + cele 3 instanțe + Elastic IP, cu
`terraform apply` care ridică tot de la zero și `terraform destroy` care șterge tot.

**Nu pune credențialele AWS în repo.** Nici în `.tfvars`, nici în `main.tf`, nici „temporar".

---

## 9. Gata când

- [ ] Student Pack obținut, cont AWS creat, alarmă de buget activă
- [ ] `main` are Lab 3, tag-ul `lab3-v1.0` împins
- [ ] 3 instanțe pornite, Docker instalat pe fiecare
- [ ] Security group-urile configurate ca în tabel; `9042` și `6379` **nu** sunt publice
- [ ] Elastic IP pe `pad-edge`
- [ ] Stiva pornită, `curl http://<ip-public>:8080/health` răspunde de pe alt calculator
- [ ] Diagrama în repo
- [ ] README + ADR-005 + dovezi
