# ADR-005: AWS cu trei instante EC2 si containere, nu un serviciu gestionat de containere

**Status:** acceptat
**Data:** 2026-12-06

## Context

Lab 4 cere mutarea sistemului din Lab 3 in Cloud. Enuntul da doua variante pentru sarcina de baza:
un "Hello World" pe Elastic Beanstalk (nota 6) sau **migrarea proiectului** (nota 8). Doar a doua
poate fi combinata cu sarcinile aditionale, deci alegerea era deja facuta de regulamentul lucrarii.

Sistemul de mutat are 8 servicii: `proxy`, `warehouse-1/2/3`, `broker1`, `broker2`, `cassandra`,
`redis`. Enuntul permite intre 2 si 8 instante virtuale.

Restrictia reala nu a fost tehnica, ci de buget si de timp: un cont pe planul gratuit AWS, cu
100 $ credit, 6 luni, si o prezentare cu termen.

## Decizie

### 1. AWS, cu EC2

Am ales AWS pentru ca e primul provider din enunt si cel mai des intalnit in materialele de curs.
Planul gratuit da 100 $ credit pe 6 luni, suficient cu mult pentru laborator.

Regiunea este `eu-north-1` (Stockholm), cea mai apropiata dintre cele disponibile. **Nu a fost o
alegere:** pe planul gratuit contul primeste o singura regiune si nu exista selector. Accesul la
mai multe regiuni se deblocheaza doar prin "Activate advanced features", care este ireversibila si
opreste acumularea creditelor suplimentare — deci am evitat-o.

### 2. Trei instante din opt posibile

| Instanta | Tip | Ce ruleaza | De ce acolo |
|---|---|---|---|
| `pad-edge` | `t3.micro` | `proxy` | Singura cu port public. Un proxy are nevoie de putina memorie |
| `pad-app` | `t3.small` | 3 × warehouse + 2 × broker | Cinci containere .NET, ~150 MB fiecare |
| `pad-data` | `t3.small` | `cassandra` | Vezi mai jos |

Opt instante ar fi insemnat de doua ori mai mult credit ars si de trei ori mai multa configurare,
fara sa demonstreze nimic in plus: distributia pe noduri si failover-ul se vad la fel de clar cu
trei masini. Gruparea nu e arbitrara — urmeaza straturile: intrare, aplicatie, date.

**`pad-data` nu poate fi `t3.micro`.** Cassandra pe 1 GB RAM este omorata de OOM killer. Chiar si
cu `MAX_HEAP_SIZE: 512M`, cum e setat in compose, are nevoie de 2 GB.

### 3. Containere pe EC2, nu ECS si nu Beanstalk

Imaginile Docker exista deja din Lab 3 si sunt construite automat in CI. Pe EC2 ele ruleaza cu
acelasi `docker compose` pe care il folosim local, cu un singur fisier
(`docker-compose.cloud.yml`) si cate un profil pe instanta.

### 4. Doar proxy-ul e public

In `docker-compose.cloud.yml` si in security group-uri, singurul port deschis spre internet este
`8080`. Warehouse-urile accepta trafic doar de la security group-ul lui `pad-edge`, Cassandra doar
de la cel al lui `pad-app`, iar ElastiCache doar de la `pad-edge`.

Nu e doar curatenie: un `PUT` facut direct pe un nod ar ocoli invalidarea cache-ului din proxy,
iar clientii ar primi date vechi pana la expirarea TTL-ului.

### 5. Deploy prin SSH, nu prin credentiale AWS

Pipeline-ul se conecteaza cu o cheie dedicata (`pad-ci`), restrictionata prin optiuni in
`authorized_keys`: pe `pad-edge` are voie doar sa deschida un tunel catre SSH-ul lui `pad-app`, pe
`pad-app` doar sa execute comenzi. `pad-app` si `pad-data` nu au port `22` deschis spre internet.

## Alternative respinse

| Alternativa | De ce nu |
|---|---|
| **Optiunea 1 — "Hello World" pe Elastic Beanstalk** | Nota maxima 6 si nu se poate combina cu nicio sarcina aditionala. In plus, nu are nicio legatura cu proiectul nostru: am fi livrat un tutorial, nu sistemul |
| **ECS / Fargate** | Este sarcina aditionala de rezerva, nu baza. Cere VPC, subnets, task definitions, service discovery si load balancer, iar Cassandra pe Fargate ar avea nevoie de stocare persistenta — mult peste timpul ramas. Imaginile din `ghcr.io` raman punctul de plecare daca se reia |
| **Amazon Keyspaces** (Cassandra gestionat) | Ar fi rezolvat si problema de memorie, si ar fi fost un al doilea serviciu Cloud integrat. Dar Keyspaces este un *subset* de CQL: folosim `USING TIMESTAMP`, `INSERT ... IF NOT EXISTS`, `now()` si `maxTimeuuid()`, iar tabelele se creeaza asincron. Riscul de a pierde doua zile pe incompatibilitati, inainte de prezentare, nu merita |
| **O singura instanta cu tot** | Permis de enunt (minimul e 2), dar ar fi ascuns exact ce trebuie aratat: ca proxy-ul vorbeste prin retea cu noduri aflate pe alta masina |
| **Fara IP public pe `pad-app` si `pad-data`** | Mai curat ca securitate, dar atunci le-ar trebui un NAT Gateway ca sa poata trage imaginile Docker, iar un NAT Gateway costa mai mult decat toate cele trei instante la un loc. Security group-urile oricum nu lasa pe nimeni sa intre |
| **Deploy prin AWS Systems Manager (OIDC + rol IAM)** | Ar fi evitat portul `22` deschis pe `pad-edge`. Dar cere credentiale AWS in GitHub si configurare IAM; SSH cu o cheie restrictionata a fost mai simplu in timpul disponibil |

## Consecinte

- **Clientul nu poate ocoli proxy-ul.** Verificat din internet: `8080` raspunde, restul porturilor
  nu sunt rutabile din afara.
- **Cele 3 noduri vad aceleasi date,** pentru ca scriu in aceeasi Cassandra. Masurat: un `PUT`
  servit de `warehouse-2` a fost citit imediat de `warehouse-3`
  (vezi [`docs/evidence/lab4-cloud-loadtest.md`](../evidence/lab4-cloud-loadtest.md)).
- **Failover-ul tine si in cloud.** Cu `warehouse-2` oprit la jumatatea unei rulari de 2400 de
  cereri, toate au primit `200`; noua incercari au fost reluate pe alt nod.
- **`pad-edge` are Elastic IP.** Fara el, IP-ul public s-ar schimba la fiecare oprire a instantei,
  iar secretele `EDGE_HOST` si `DEPLOY_KNOWN_HOSTS` ar trebui refacute de fiecare data. IP-urile
  private raman stabile la stop/start, deci `.env` si `APP_HOST` nu se ating.
- **Costul se controleaza oprind instantele.** O instanta oprita nu genereaza ore de calcul.

## Limite cunoscute

- **Proxy-ul este punct unic de esec.** O singura instanta `pad-edge`. Replicarea ar cere un load
  balancer in fata (modelul stratificat din curs: L7 LB → mai multe reverse proxy-uri), ceea ce
  depaseste ce cere lucrarea.
- **Nu exista TLS.** Proxy-ul asculta pe `http://`. Pentru HTTPS ar trebui un certificat si un
  Application Load Balancer, sau terminare TLS in proxy.
- **Portul `22` este deschis spre internet pe `pad-edge`,** pentru ca runnerele GitHub nu au
  adrese fixe. Riscul e limitat de autentificarea doar cu cheie si de optiunile `restrict` din
  `authorized_keys`, dar ramane o suprafata expusa.
- **`pad-edge` este in zona `eu-north-1b`, celelalte in `1c`.** Functioneaza, dar traficul intre
  zone de disponibilitate se taxeaza separat si adauga putina latenta.
- **ElastiCache nu se poate opri,** spre deosebire de EC2: se factureaza cat timp exista. Intre
  sesiuni de lucru trebuie sters si recreat, daca se vrea cost zero.
- **Infrastructura este creata manual, din consola.** Automatizarea cu Terraform este sarcina
  aditionala pe care nu am inceput-o; pana atunci, refacerea mediului de la zero inseamna refacerea
  acelorasi clickuri, cu riscul de a obtine altceva.
