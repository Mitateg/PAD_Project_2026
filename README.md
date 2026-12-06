# PAD Laborator

[![Pipeline main](https://github.com/Mitateg/PAD_Project_2026/actions/workflows/images.yml/badge.svg?branch=main)](https://github.com/Mitateg/PAD_Project_2026/actions/workflows/images.yml)

> Laboratoarele 1–2: agentul de mesaje (mai jos). Lab 3: [warehouse](#warehouse-lab-3) și [proxy](#proxy-lab-3-etapa-2).
> Lab 4: [sistemul în cloud (AWS) și CI/CD](#cloud-lab-4).

Un agent de mesaje publish/subscribe în .NET 8, cu trei aplicații de consolă: **sender**, **broker** și **receiver**.

Comunicarea se face prin **gRPC**, cu mesajele descrise în [`src/common/Protos/broker.proto`](src/common/Protos/broker.proto) și serializate cu **protobuf**. (În prima parte a laboratorului totul mergea peste socket-uri TCP scrise de mână, cu mesaje JSON delimitate prin linii; acel nivel a fost înlocuit de RPC-uri, dar comportamentul sistemului a rămas același.)

- **Sender** construiește mesaje și le trimite broker-ului. Un mesaj e considerat trimis abia după ce broker-ul răspunde `ACK`, iar acel `ACK` înseamnă că mesajul este **salvat pe disc** (vezi [Persistență](#persistență-write-ahead-log)).
- **Broker** validează fiecare mesaj, îl scrie în jurnalul de pe disc (WAL) și îl pune într-o coadă după `messageType`. Un worker pentru fiecare tip îl împarte receiver-ilor abonați, iar fiecare receiver are propriul fir de livrare, cu confirmare (ACK), retry și dead-letter.
- **Receiver** se abonează la tipuri de mesaje, afișează și salvează mesajele primite, ignoră duplicatele și trimite ACK pentru fiecare.

Garanția de livrare este **at-least-once**: un mesaj acceptat de broker nu se pierde (nici la `kill -9`), dar poate ajunge de mai multe ori la același receiver. Receiver-ul deduplică după `messageId`.

## Cum funcționează

```
 ┌──────────┐   mesaj      ┌────────────────────────────┐   mesaj     ┌────────────┐
 │  Sender  │ ───────────► │           Broker           │ ──────────► │ Receiver 1 │
 │          │ ◄─────────── │                            │ ◄────────── │ (ion-1)    │
 └──────────┘  ACK / NACK  │  WAL pe disc + o coadă     │    ACK      └────────────┘
                           │  pentru fiecare tip,       │   mesaj     ┌────────────┐
                           │  retry, apoi dead-letter   │ ──────────► │ Receiver 2 │
                           └────────────────────────────┘ ◄────────── │ (ana-1)    │
                                                              ACK     └────────────┘
```

### Tipuri de mesaje și canale

| Fel | Exemple | Cine primește mesajul |
|-----|---------|-----------------------|
| **Tip public** | `Anunt`, `Alerta` | Toți receiver-ii abonați la acel tip |
| **Canal privat** | `ion-1`, `ana-1` | Doar receiver-ul cu acel nume |

Fiecare receiver este abonat automat la propriul canal privat și nu se poate dezabona de la el. Broker-ul face numele unice adăugând un număr (`ion` devine `ion-1`, al doilea `ion` devine `ion-2`). Orice alt `messageType` este respins cu `NACK unknown_type`.

## Arhitectura broker-ului

Broker-ul are patru părți care lucrează împreună:

```
 Sender ──► ClientHandler ──► BrokerState.Enqueue ──► WAL (fsync) ──► coada tipului
                                      │                                  │
                              ACK către sender                  Worker per tip (Examine)
                           (abia după scrierea pe disc)                   │
                                                          ┌───────────────┼───────────────┐
                                                          ▼               ▼               ▼
                                                   Outbox ion-1     Outbox ana-1     Outbox ...
                                                          │               │
                                                   fir de livrare   fir de livrare    (câte unul
                                                   trimite, așteaptă ACK, retry       per receiver)
```

### 1. Un worker pentru fiecare tip de mesaj

Workerul parcurge coada tipului și **examinează fiecare mesaj o dată pe tur**. Pentru fiecare mesaj:

| Situație | Ce face workerul |
|----------|------------------|
| Există abonați care nu l-au primit încă | Îl pune în `Outbox`-ul fiecăruia și readaugă mesajul la coada cozii |
| Livrări în curs sau în așteptarea unui retry | Readaugă mesajul la coada cozii |
| Cel puțin un receiver a confirmat (sau am renunțat la unul) și nu mai e nimic în curs | Mesajul este **terminat** și iese din WAL |
| Nu l-a primit nimeni pentru că nu există abonați | Îl păstrează în coadă; după `MessageTtl` merge în dead-letter |

Un mesaj nu rămâne niciodată blocat în capul cozii. Dacă așteaptă un abonat, mesajele din spatele lui trec mai departe.

### 2. Un fir de livrare pentru fiecare receiver

Fiecare receiver conectat are un `Outbox` și un fir care îl golește pe rând: trimite mesajul, așteaptă ACK-ul (maxim `AckTimeout`) și, dacă nu vine, reîncearcă după `RetryDelay`. Un receiver lent sau mort își întârzie doar propriile mesaje, nu pe ale celorlalți.

- Retry-ul se face fără să blocheze firul (`Task.Delay`).
- După `MaxDeliveryAttempts` eșecuri la același receiver, broker-ul renunță la el pentru acel mesaj și îl scrie în `deadletter.log`.
- Dacă receiver-ul **se deconectează**, încercarea nu se numără ca eșec. Mesajul rămâne în coadă și este livrat dacă receiver-ul revine.

### 3. Abonat nou și backlog

Un mesaj pe care nu l-a primit nimeni rămâne în coadă până la TTL, deci un abonat care apare mai târziu primește tot backlog-ul acumulat. Mesajele deja livrate cuiva nu se mai retrimit unui abonat nou.

## Persistență (write-ahead log)

Broker-ul scrie fiecare mesaj acceptat în `data/broker.wal`, un fișier doar de adăugat (append-only), **înainte** de a trimite ACK sender-ului.

```
ENQUEUE: {json-ul mesajului}   mesaj acceptat (cu fsync)
ACK: {messageId} {receiver}    receiver-ul a confirmat mesajul
DONE: {messageId}              mesaj terminat: livrat sau dead-letter
```

La pornire, broker-ul citește fișierul și pune înapoi în cozi mesajele care au `ENQUEUE` și nu au `DONE`, cu confirmările deja primite. Apoi rescrie fișierul compact, doar cu mesajele rămase. Fișierul se compactează și la fiecare 500 de mesaje terminate.

| Eveniment | Ce se întâmplă |
|-----------|----------------|
| `kill -9` cu mesaje necitite | La repornire mesajele sunt reîncărcate și livrate |
| `kill -9` în timpul scrierii | Ultima linie ruptă este ignorată |
| Cădere după procesare, înainte de ACK | Mesajul se retrimite; receiver-ul îl ignoră după `messageId` |
| Pierderea curentului | `ENQUEUE` are fsync și rezistă; `ACK`/`DONE` pot lipsi, ceea ce duce doar la o retrimitere |

Limite: persistența este locală, pe un singur nod, fără replicare. După o repornire, termenul TTL al mesajelor recuperate pornește de la zero.

## Pornire rapidă

### Cerințe

- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)
- Opțional: Docker cu Docker Compose

### Rulare locală (trei terminale)

```bash
# Terminal 1: broker-ul (pornește-l primul sau lasă clienții să aștepte)
dotnet run --project src/broker

# Terminal 2: un receiver
dotnet run --project src/receivers -- --name ion --subscribe Anunt,Alerta

# Terminal 3: un sender
dotnet run --project src/sender
```

Poți porni oricâți senderi și receiveri vrei, fiecare în propriul terminal. Broker-ul creează singur folderele `logs/` și `data/` în directorul din care îl pornești.

### Load balancing (mai multe brokere)

Sistemul poate rula cu mai multe brokere. Sender-ul și receiver-ul primesc o **listă de adrese** și trec singuri la următorul când cel curent răspunde `UNAVAILABLE`.

```bash
# Terminal 1 și 2: două brokere, fiecare cu portul și WAL-ul lui
dotnet run --project src/broker -- --port 4242 --name broker-1
dotnet run --project src/broker -- --port 4243 --name broker-2

# Terminal 3 și 4: clienții primesc ambele adrese, în ordinea în care le încearcă
dotnet run --project src/sender    -- --brokers localhost:4242,localhost:4243
dotnet run --project src/receivers -- --brokers localhost:4242,localhost:4243 --name ion --subscribe Anunt
```

Aceeași listă se poate da și prin variabila de mediu `PAD_BROKER_ADDRESSES`.

Lista fiind **ordonată**, al doilea broker se comportă natural ca o rezervă: toți clienții pornesc de la prima adresă și ajung la a doua abia când prima nu mai răspunde.

Cum se comportă la o cădere:

- **La pornire** — dacă primul broker nu răspunde, clientul trece imediat la următorul. Abia după ce le-a încercat pe toate fără succes face o pauză și reia turul.
- **În timpul rulării** — sender-ul comută pe următorul broker și se reînregistrează acolo (deci poate primi alt nume, de exemplu `sender-2`). Receiver-ul se reconectează la alt broker și își reface abonările.
- **Un `NACK` nu declanșează comutarea**: mesajul a fost refuzat pe fond (câmp lipsă, tip necunoscut), deci ar fi refuzat la fel de orice broker.

Brokerele **nu își împart starea între ele**. Fiecare are coada și WAL-ul lui, deci un mesaj trimis către `broker-1` nu ajunge la receiverii conectați doar la `broker-2`. Pentru demonstrație, conectează clienții la aceeași listă de adrese.

### Rulare cu Docker Compose

```bash
docker compose up -d --build broker1 broker2   # pornește ambii brokeri în fundal
docker compose run --rm sender                  # sender interactiv
docker compose run --rm receiver --name ion --subscribe Anunt,Alerta
docker compose logs -f broker1 broker2          # urmărește logurile brokerilor
docker compose down                             # oprește tot
```

Note:

- Compose definește două brokere, `broker1` (`4242`) și `broker2` (`4243`). Sender-ul și receiver-ul primesc ambele adrese prin `--brokers broker1:4242,broker2:4243` și trec singuri la al doilea dacă primul cade. `PAD_BROKER_HOST=broker1` rămâne doar ca valoare implicită.
- Folderul `./logs` de pe calculatorul tău este montat în fiecare container, deci logurile și dead letters rămân după oprirea containerelor.
- Folderele `./data/broker1` și `./data/broker2` sunt montate în containerele brokerilor. Acolo trăiește `broker.wal` al fiecăruia, deci mesajele necomplet livrate supraviețuiesc repornirii sau ștergerii containerului. Dacă ștergi `./data`, ștergi și mesajele salvate.
- Serviciile sender și receiver folosesc profilul `interactiv`, așa că `docker compose up` nu le pornește. Le pornești cu `run` când ai nevoie.

### Rulare a unei singure imagini

Construiește din rădăcina repository-ului, pentru că fiecare imagine are nevoie și de `src/common`:

```bash
docker build -f src/broker/Dockerfile    -t pad-broker .
docker build -f src/sender/Dockerfile    -t pad-sender .
docker build -f src/receivers/Dockerfile -t pad-receiver .

docker run --rm -it -p 4242:4242 -v "$(pwd)/logs:/app/logs" -v "$(pwd)/data:/app/data" pad-broker
docker run --rm -it --network host pad-sender
docker run --rm -it --network host pad-receiver --name ion --subscribe Anunt,Alerta
```

## Opțiuni din linia de comandă

### Broker

| Opțiune | Implicit | Descriere |
|---------|----------|-----------|
| `--port` | `4242` | Portul gRPC pe care ascultă |
| `--name` | `broker` | Numele din loguri, deci și fișierul `logs/<name>.log` |
| `--wal` | `data/<name>.wal` | Fișierul write-ahead log |

Fiecare instanță primește automat un WAL după numele ei, deci două brokere pornite cu `--name` diferit nu se bat pe același fișier.

### Sender

| Opțiune | Implicit | Descriere |
|---------|----------|-----------|
| `--brokers` | `PAD_BROKER_ADDRESSES`, altfel `--host:--port` | Listă de brokere separate prin virgulă, ex. `localhost:4242,localhost:4243`. Vezi [Load balancing](#load-balancing-mai-multe-brokere) |
| `--host` | `PAD_BROKER_HOST`, altfel `127.0.0.1` | Adresa broker-ului (IP sau nume de host) |
| `--port` | `4242` | Portul broker-ului |
| `--name` | `sender` | Numele cerut; broker-ul îl face unic (`sender-1`, `sender-2`, ...) |

### Receiver

| Opțiune | Implicit | Descriere |
|---------|----------|-----------|
| `--name` | întrebat interactiv | Numele cerut; broker-ul îl face unic (`ion` devine `ion-1`) |
| `--brokers` | `PAD_BROKER_ADDRESSES`, altfel `--host:--port` | Listă de brokere separate prin virgulă. Vezi [Load balancing](#load-balancing-mai-multe-brokere) |
| `--host` | `PAD_BROKER_HOST`, altfel `localhost` | Adresa broker-ului (IP sau nume de host) |
| `--port` | `4242` | Portul broker-ului |
| `--subscribe` | niciunul | Tipuri publice separate prin virgulă, ex. `Anunt,Alerta` |
| `--no-dedup` | oprit | Dezactivează deduplicarea (pentru demonstrații) |
| `--crash-before-ack` | oprit | Procesează primul mesaj, apoi se oprește fără să trimită ACK (pentru demonstrații) |

## Parametri de livrare

Valorile sunt în `src/common/Constants.cs` și se aplică tuturor componentelor.

| Constantă | Valoare | Rol |
|-----------|---------|-----|
| `MaxDeliveryAttempts` | 3 | Încercări de livrare pentru fiecare pereche mesaj–receiver, înainte de dead-letter. Sender-ul folosește aceeași valoare pentru retry-ul lui. |
| `RetryDelay` | 2 s | Pauza între două încercări |
| `AckTimeout` | 5 s | Cât așteptăm un ACK înainte să socotim încercarea eșuată |
| `MessageTtl` | 5 min | Cât păstrăm un mesaj pe care nu l-a primit nimeni (fără abonați) înainte de dead-letter |

## Folosirea aplicațiilor

### Meniul sender-ului

```
=== SENDER "sender-1" ===
  1. Trimite mesaje automate (câte unul pentru fiecare destinație)
  2. Scriu eu mesajul
  0. Ieșire
```

- **Opțiunea 1** trimite câte un mesaj de probă către fiecare tip public și către fiecare receiver conectat. Toate au același `correlationId`.
- **Opțiunea 2** cere un text, apoi arată o listă numerotată de destinații (`Anunt`, `Alerta` și numele privat al fiecărui receiver conectat).

Sender-ul afișează `ACK primit` când broker-ul a acceptat mesajul. Asta înseamnă că mesajul este salvat pe disc la broker, nu că un receiver l-a procesat deja.

### Meniul receiver-ului

```
=== RECEIVER "ion-1" === mesaje primite: 3
abonat la: [privat: ion-1, Anunt]
  1. Abonează-mă la un tip
  2. Dezabonează-mă de la un tip
  0. Ieșire
```

- **1** listează tipurile publice la care nu ești încă abonat.
- **2** listează abonările tale publice. Canalul privat nu apare niciodată aici.
- **0** închide conexiunea corect.

Mesajele noi se afișează deasupra meniului, iar meniul este reafișat după fiecare.

Dacă broker-ul cade, receiver-ul afișează o notificare și se reconectează la fiecare 2 secunde. La reconectare trimite din nou abonările curente într-un `HELLO` nou.

## Scenarii de eșec (demonstrații)

Fiecare scenariu poate fi reprodus în câteva minute. Logurile menționate sunt în `logs/`.

### 1. Broker-ul cade cu mesaje necitite (`kill -9`)

1. Pornește broker-ul și un sender. Nu porni niciun receiver.
2. Trimite 5 mesaje către `Anunt` (opțiunea 1 sau 2 din meniul sender-ului). Fiecare primește `ACK`.
3. Oprește brusc broker-ul:
   - local: `kill -9 <pid>`
   - Docker: `docker kill -s KILL <container-broker>`
4. Repornește broker-ul. În `logs/broker.log` apare `wal_loaded` și `wal_recovered 5 messages re-queued`.
5. Pornește un receiver abonat la `Anunt`. Cele 5 mesaje ajung la el.

### 2. Receiver-ul cade după procesare, înainte de ACK

1. Pornește un receiver cu `--crash-before-ack` și unul normal, ambii abonați la `Anunt`.
2. Trimite un mesaj `Anunt`. Primul receiver îl afișează și se oprește fără ACK; cel normal confirmă.
3. În `broker.log` apare `delivery_interrupted` pentru receiver-ul căzut, iar mesajul se termină (`message_complete`) pentru cel rămas.
4. Repornește un receiver cu același nume: nu primește mesajul din nou dacă broker-ul l-a terminat, iar dacă îl primește, apare `DUPLICAT ignorat` (deduplicare după `messageId`).

### 3. Un abonat dispare în timpul retry-ului

Cazul în care coada unui tip ar fi rămas blocată.

1. Pornește doi receiveri abonați la `Anunt`; al doilea cu `--crash-before-ack`.
2. Trimite mai multe mesaje `Anunt`.
3. Receiver-ul sănătos le primește pe toate, fără să aștepte după cel căzut. În `broker.log` nu rămân mesaje blocate.

### 4. Receiver lent sau care nu confirmă

Un receiver care nu trimite ACK își consumă cele 3 încercări (`delivery_failed attempt=1/3`, `2/3`, `3/3`), apoi mesajul pentru el ajunge în `logs/deadletter.log`. Ceilalți receiveri nu sunt întârziați.

### 5. Abonat care apare târziu

1. Trimite mesaje `Alerta` cât timp nu e niciun abonat. Ele rămân în coadă și în WAL.
2. Pornește un receiver abonat la `Alerta`: primește tot backlog-ul.
3. Dacă nu apare niciun abonat în `MessageTtl`, mesajele merg în `deadletter.log` cu motivul `expired`.

## Loguri și fișiere generate

| Fișier | Conținut |
|--------|----------|
| `logs/broker.log` | Evenimentele broker-ului: `message_received`, `message_delivered`, `delivery_failed`, `message_complete`, `dead_letter`, `wal_loaded`, `wal_recovered` etc. |
| `logs/deadletter.log` | Mesajele care nu au putut fi livrate, cu motivul (`no ack from ... after max attempts` sau `expired: ...`) |
| `logs/<sender>.log` | Evenimentele fiecărui sender (`message_acked`, `ack_timeout`, `message_failed`) |
| `logs/<receiver>.log` | Evenimentele tehnice ale receiver-ului |
| `logs/processed-<receiver>.log` | Mesajele procesate de receiver; din el se reface deduplicarea după repornire |
| `data/<broker>.wal` | Jurnalul mesajelor necomplet livrate, câte unul pentru fiecare broker (nu se editează manual) |

Format de log: `timestamp | nivel | componentă | eveniment | corr | msg | type | rezultat | durată`. Folderele `data/` și `logs/` sunt deja în `.gitignore`, deci artefactele de rulare nu ajung în git.

## Warehouse (Lab 3)

Un nod HTTP (`src/warehouse`) care ține datele angajaților. Are trei straturi, ca în enunț:

```
Controllers/EmployeeController.cs   cererea HTTP -> apel la serviciu -> răspuns HTTP (fără logică, fără stare)
Services/EmployeeService.cs         validări, reguli de paginare
Data/IEmployeeRepository.cs         interfața de stocare
Data/InMemoryEmployeeRepository.cs  date în memorie (pentru dezvoltare și teste)
Data/CassandraEmployeeRepository.cs date în Cassandra, partajate de toate nodurile
```

Stocarea se alege la pornire, într-un singur loc (`Program.cs`): dacă `PAD_CASSANDRA_HOST` este setat se folosește Cassandra, altfel memoria. Controller-ul și serviciul nu se schimbă.

### Endpoint-uri

Contractul complet este în [`contracts/warehouse-v1.md`](contracts/warehouse-v1.md).

| Metodă | Cale | Rol | Răspunsuri |
|--------|------|-----|------------|
| `GET` | `/employee/?id=1` | Un angajat | `200`, `404`, `400` |
| `GET` | `/employees/?offset=0&limit=10` | O pagină de angajați | `200` (lista poate fi goală), `400` |
| `PUT` | `/employee/` | Creare sau înlocuire (idempotent) | `201` prima dată, `200` după, `400`, `415` |
| `POST` | `/employee/?id=1` | Modificare parțială: doar câmpurile trimise | `200`, `404`, `400` |
| `GET` | `/update/employees/` cu antetul `If-Modified-Since: Sat, 29 Oct 2014 19:43:31 GMT` | Ce s-a schimbat după acel moment (pull-request, ca în enunț) | `200`, `304`, `400` |
| `GET` | `/health` | `200` doar dacă stocarea chiar răspunde | `200`, `503` |

- **JSON sau XML:** clientul alege prin `Accept: application/json` sau `Accept: application/xml`. Un `Accept` pe care nu-l putem produce (ex. `text/plain`) primește `406`. Corpul unui `PUT` poate fi la fel JSON sau XML (după `Content-Type`).
- **Pull-request:** momentul se trimite în antetul `If-Modified-Since` (dată HTTP, ca în enunț; se acceptă și ISO-8601). Ca variantă, merge și `?since=2026-11-09T10:00:00Z`; dacă vin amândouă, câștigă antetul. Dacă nu s-a schimbat nimic, varianta cu antet răspunde `304 Not Modified`, fără corp (varianta `?since=` răspunde `200` cu listă goală). Un antet care nu e dată dă `400`; fără niciunul dintre ele, tot `400`. Data HTTP are rezoluție de o secundă, iar ziua săptămânii se ignoră (exemplul din enunț, „Sat, 29 Oct 2014", are ziua greșită: a fost miercuri). Antetul `From` (ex. `nodename@hostdomain`) apare în log, ca să se vadă cine a cerut.
- **Paginare:** `limit` implicit `10`, maxim `100`. Un `limit` mai mare **nu dă eroare, este redus la 100**. `offset` negativ sau `limit` sub 1 dau `400`.
- **`PUT` este idempotent:** același `PUT` de două ori dă `201` și apoi `200`, fără eroare și fără dublură. Contează, pentru că proxy-ul reîncearcă pe alt nod când unul cade.
- **`POST` nu șterge ce nu trimiți:** `{"name":"X"}` schimbă doar numele.
- **Mesaje în altă ordine:** dacă un `PUT` poartă `updatedAt`, acela este momentul scrierii. O schimbare mai veche nu mai suprascrie una mai nouă, chiar dacă ajunge după ea. În Cassandra asta se face cu `USING TIMESTAMP`, iar bridge-ul pune `OccurredAt`-ul mesajului din broker în `updatedAt` (vezi [Bridge](#bridge-sender--broker--warehouse)).

### Variabile de mediu

| Variabilă | Implicit | Rol |
|-----------|----------|-----|
| `PAD_PORT` | `5000` | Portul HTTP |
| `PAD_CASSANDRA_HOST` | nesetată | Adresa Cassandra. Fără ea, datele stau în memorie |
| `PAD_WAREHOUSE_NAME` | `warehouse` | Numele din loguri (`logs/<nume>.log`), util cu mai multe noduri |

### Pornire

```bash
# Local, cu date în memorie
dotnet run --project src/warehouse

# Cu Docker: Cassandra + 3 noduri (Cassandra are nevoie de 30-60 s să pornească)
docker compose up -d --build cassandra warehouse-1 warehouse-2 warehouse-3

# Un nod expus temporar pe localhost:5000
docker compose run --rm -p 5000:5000 warehouse-1
```

Porturile nodurilor din Docker **nu sunt publicate**: din exterior se ajunge la ele doar prin proxy (portul `8080`).

Verificare cu `curl`:

```bash
curl -i -X PUT -H "Content-Type: application/json" \
     -d '{"id":1,"name":"Ana","position":"Dev","department":"IT"}' http://localhost:5000/employee/   # 201
curl -i -X PUT -H "Content-Type: application/json" \
     -d '{"id":1,"name":"Ana","position":"Dev","department":"IT"}' http://localhost:5000/employee/   # 200
curl -i -X POST -H "Content-Type: application/json" -d '{"name":"Ana B"}' "http://localhost:5000/employee/?id=1"
curl -H "Accept: application/xml"  "http://localhost:5000/employee/?id=1"
curl -i -H "Accept: text/plain"    "http://localhost:5000/employee/?id=1"                            # 406
curl -H "If-Modified-Since: Sat, 29 Oct 2014 19:43:31 GMT" -H "From: nodename@hostdomain" \
     http://localhost:5000/update/employees/                                                        # pull-request
```

### Procesare concurentă

Kestrel servește fiecare cerere pe un fir din pool (un fir pe cerere). Controller-ele nu țin stare între cereri, iar starea partajată este thread-safe (`ConcurrentDictionary` în memorie, Cassandra în cealaltă variantă). Fiecare cerere scrie în `logs/<nume>.log` o linie `http_request ... thread=<id>`: la mai mulți clienți simultani apar multe id-uri diferite.

### Limitări

- **Cassandra nu are `OFFSET`.** Pentru `offset=o&limit=l` se citesc primele `o+l` rânduri și se sar primele `o`. La scara laboratorului este acceptabil, dar la offset-uri mari ar fi lent. Ordinea paginilor este cea a token-urilor cheii primare: stabilă între cereri, dar nu sortată după `id` (în varianta din memorie, lista e sortată după `id`).
- **`/update/employees/`** folosește tabelul `employee_changes`, partiționat pe zi (`bucket = 2026-11-14`) și cu TTL de 7 zile (`CassandraSession.ChangeRetentionDays`): tabelul are mărime mărginită și nu există o partiție unică, tot mai mare. Un pull-request cu o dată mai veche de 7 zile primește doar ce s-a păstrat (cererea cu data din enunț, 2014, nu face mii de interogări: citește cel mult ultimele 8 zile).
- **`201` vs `200` la `PUT`** se decide atomic: tabelul mic `employee_ids` primește `INSERT ... IF NOT EXISTS`, iar rezultatul `[applied]` spune dacă id-ul e nou. Așa, mai multe `PUT`-uri simultane pentru același id nou dau exact un `201`, chiar și pe noduri diferite. (`IF NOT EXISTS` nu se poate pune direct pe `employees`: Cassandra nu acceptă `USING TIMESTAMP` pe instrucțiuni condiționale.)
- **Schimbarea schemei.** `CREATE TABLE IF NOT EXISTS` nu modifică tabele existente: la o bază Cassandra mai veche se rulează o dată `docker compose down -v` (șterge volumul), ca să se creeze schema nouă.
- **`X-Correlation-Id`** (de la proxy/client) se scrie în câmpul `corr=` al logului și se returnează în răspuns, după ce e curățat (doar litere, cifre, `.`, `_`, `-`, maximum 64 de caractere).

### Bridge (sender → broker → warehouse)

Pe lângă calea directă (client → proxy → warehouse), o schimbare de angajat poate veni și prin
agentul de mesaje: sender-ul publică un mesaj de tip `EmployeeChange`, iar un receiver pornit cu
`--bridge` îl duce mai departe la warehouse, **prin proxy**, ca orice alt client.

```
 sender ──EmployeeChange──► broker1/broker2 ──► receiver --bridge ──PUT /employee/──► proxy ──► warehouse
```

- Payload-ul mesajului este `{"op":"upsert","employee":{...}}`. Bridge-ul trimite `employee` ca `PUT`
  și pune `OccurredAt`-ul mesajului în `updatedAt`, deci o schimbare care ajunge mai târziu nu o
  suprascrie pe una mai nouă.
- **Când confirmă (`ACK`):** la `2xx`, dar și la `4xx` și la payload stricat, pentru că acestea nu
  se repară prin reîncercare. **Când nu confirmă:** la `5xx` sau când proxy-ul nu răspunde, așa că
  broker-ul reîncearcă livrarea (și, după `MaxDeliveryAttempts`, mută mesajul în dead-letter).
- Un mesaj deja aplicat (același `messageId`) e ignorat. Id-ul se notează abia după un `ACK`, ca o
  reîncercare după `5xx` să treacă din nou prin `PUT`.
- Adresa proxy-ului: `--proxy-url`, altfel `PAD_PROXY_URL`, altfel `http://localhost:8080`.

```bash
docker compose up -d --build broker1 broker2 cassandra warehouse-1 warehouse-2 warehouse-3 redis proxy bridge
docker compose run --rm sender        # trimite un EmployeeChange din meniu
docker compose logs -f bridge
```

## Proxy (Lab 3, etapa 2)

Proxy-ul (`src/proxy`) este **singura poartă de intrare** spre nodurile warehouse: cerința etapei 2 este ca „comunicarea acestuia cu orice client să fie prin aplicația proxy". În `docker-compose.yml` doar portul `8080` al proxy-ului este publicat; warehouse-urile, Cassandra și Redis folosesc `expose`, deci sunt vizibile numai în rețeaua compose.

Motivele din spatele alegerilor (proxy scris de mână în loc de YARP/nginx, `Accept` în cheia de cache, invalidare la scriere în loc de TTL scurt) sunt în [ADR-004](docs/decisions/adr-004-proxy-si-caching.md). Măsurătorile sunt în [`docs/evidence/lab3-loadtest.md`](docs/evidence/lab3-loadtest.md).

### Ce face cu o cerere

1. **Alege un nod** prin round-robin, sărind peste nodurile aflate în cooldown.
2. **Reîncearcă pe alt nod** dacă nodul ales răspunde `5xx` sau nu răspunde deloc, în cadrul *aceleiași* cereri HTTP. Clientul nu vede eroarea. Nodul care a eșuat este ocolit timp de `NodeFailureCooldown` (10 s).
3. **Răspunde `502`** doar când toate nodurile au fost încercate și au eșuat.
4. **Pune răspunsul în cache** dacă e un `GET` cu status `200`, și **îl șterge** după un `PUT`/`POST` reușit.

Antetele `Accept`, `If-Modified-Since` și `From` sunt transmise către warehouse, deci formatul și pull-request-ul funcționează identic prin proxy și direct pe un nod.

### Cache

| Aspect | Cum e |
|---|---|
| Cheia | `GET` + cale + query + **antetul `Accept`** |
| TTL | `Constants.CacheTtl` = **30 s**, ca plasă de siguranță; mecanismul principal e invalidarea la scriere |
| Ce se cachează | numai `GET` cu status `200`; erorile (`404`, `400`, `406`) nu |
| Ce nu se cachează | `/update/employees/` — pull-request-ul e corect doar în momentul în care a fost dat |
| Invalidare | după `PUT`/`POST` reușit, se șterg intrările angajaților |

`Accept` face parte din cheie pentru că warehouse-ul alege formatul după el: fără asta, un client care cere XML ar primi JSON-ul pus în cache de altul. Consecința practică, utilă la demonstrație: **același angajat cerut ca JSON și ca XML sunt două intrări diferite**, deci prima cerere în formatul nou e întotdeauna `MISS`.

### Antetele de răspuns

Fără ele nu s-ar vedea nimic din ce face proxy-ul:

| Antet | Valori | Ce arată |
|---|---|---|
| `X-Cache` | `HIT` / `MISS` | dacă răspunsul a venit din cache sau de la un nod |
| `X-Served-By` | `warehouse-1..3` | care nod l-a produs |

> **Atenție la citirea lor:** un răspuns servit din cache păstrează `X-Served-By` al nodului care l-a produs *inițial*. Deci distribuția pe noduri văzută de client este deformată de HIT-uri. Distribuția reală se citește din `/proxy/stats`.

### Endpoint-uri proprii

| Cale | Ce întoarce |
|---|---|
| `GET /health` | starea proxy-ului, dacă Redis e conectat și lista nodurilor configurate |
| `GET /proxy/stats` | `totalRequests`, `cacheHits`, `cacheMisses`, `requestsPerNode`, `sickNodes` |
| `GET /proxy/clients` | clienții activi din Redis: `firstSeen`, `lastSeen`, `requests`, `lastPath`, `ttlSeconds` |

`requestsPerNode` numără **încercări**, nu reușite: un nod care a eșuat apare cu cererea la activ, deși răspunsul a venit de la altul.

Orice altă cale este redirecționată către warehouse.

### Evidența clienților (Redis)

Pentru fiecare client, proxy-ul ține în Redis un hash `client:{id}` cu primul și ultimul moment văzut, numărul de cereri și ultima cale, cu expirare după `ClientRecordTtl` (10 min). Clientul se identifică prin antetul `X-Client-Id`; dacă nu-l trimite, prin adresa IP.

Redis este **opțional**: dacă `PAD_REDIS` nu e setată sau Redis nu răspunde, proxy-ul pornește și funcționează normal, iar `/proxy/clients` întoarce `{"error":"Redis unavailable"}`. Conexiunea are timeout-uri scurte special ca o problemă la Redis să nu devină indisponibilitatea proxy-ului.

### Variabile de mediu

| Variabilă | Implicit | Rol |
|---|---|---|
| `PAD_WAREHOUSE_NODES` | `http://localhost:5001,http://localhost:5002,http://localhost:5003` | lista nodurilor warehouse, separate prin virgulă |
| `PAD_REDIS` | nesetată | adresa Redis (ex. `redis:6379`). Fără ea, evidența clienților e oprită |

Portul proxy-ului este `Constants.ProxyPort` = `8080`. Timeout-ul unei cereri către un nod este `ProxyRequestTimeout` = 3 s.

### Pornire

```bash
# Tot, în Docker: Cassandra + 3 warehouse + Redis + proxy
docker compose up -d --build cassandra warehouse-1 warehouse-2 warehouse-3 redis proxy

# Local, fără Docker: 3 noduri în memorie, apoi proxy peste ele
PAD_PORT=5001 PAD_WAREHOUSE_NAME=warehouse-1 dotnet run --project src/warehouse &
PAD_PORT=5002 PAD_WAREHOUSE_NAME=warehouse-2 dotnet run --project src/warehouse &
PAD_PORT=5003 PAD_WAREHOUSE_NAME=warehouse-3 dotnet run --project src/warehouse &
PAD_WAREHOUSE_NODES="http://localhost:5001,http://localhost:5002,http://localhost:5003" dotnet run --project src/proxy
```

Verificare rapidă — aceeași cerere de două ori trebuie să dea `MISS`, apoi `HIT`:

```bash
curl -i -H "Accept: application/json" "http://localhost:8080/employee/?id=1"   # X-Cache: MISS
curl -i -H "Accept: application/json" "http://localhost:8080/employee/?id=1"   # X-Cache: HIT
curl -s http://localhost:8080/proxy/stats
```

> **Fără Cassandra, datele nu sunt comune.** Cele 3 noduri în memorie au fiecare datele lui, deci round-robin-ul face ca același `GET` să dea `200` sau `404` după nodul nimerit. Pentru demonstrație se pornește cu Cassandra; varianta locală e pentru dezvoltare.

## Client HTTP și load test

### Client (`src/client`)

Piesa de demonstrație: un meniu în consolă care vorbește **doar cu proxy-ul**, niciodată direct cu un warehouse. După fiecare cerere afișează codul de stare, durata, `X-Cache` și `X-Served-By`, apoi corpul formatat (JSON sau XML indentat).

```bash
dotnet run --project src/client
dotnet run --project src/client -- --url http://localhost:8080 --format xml --id client-ana
```

| Opțiune | Implicit | Rol |
|---|---|---|
| `--url` | `PAD_PROXY_URL`, altfel `http://localhost:8080` | adresa proxy-ului |
| `--format` | `json` | `json` sau `xml` (se schimbă și din meniu, opțiunea 3) |
| `--id` | `client-<numele mașinii>` | antetul `X-Client-Id`, ca proxy-ul să te numere în Redis |
| `--from` | `client@pad.local` | antetul `From`, ca în schema din enunț |

Meniul: caută după id, listează cu offset/limit, schimbă formatul, pull-request („ce s-a schimbat de la un moment dat"), și `PUT` — ultimul e util ca să se vadă invalidarea cache-ului: după el, același `GET` redevine `MISS`.

### Load test (`tools/loadtest`)

```bash
dotnet run --project tools/loadtest -- --clients 20 --requests 10 --path "/employee/?id=1" --accept json
```

Pornește `--clients` sarcini în paralel, fiecare trimite `--requests` cereri prin proxy, și raportează: durata, cereri/s, latențele (p50, p95, max), codurile de stare, raportul `HIT`/`MISS` și distribuția pe noduri.

| Opțiune | Implicit |
|---|---|
| `--url` | `PAD_PROXY_URL`, altfel `http://localhost:8080` |
| `--path` | `/employee/?id=1` |
| `--clients` / `--requests` | `10` / `10` |
| `--accept` | `json` (sau `xml`) |

Rulările cerute — cache gol, cache cald, și cu un warehouse oprit în timpul rulării — sunt făcute și comentate în [`docs/evidence/lab3-loadtest.md`](docs/evidence/lab3-loadtest.md).

## Cloud (Lab 4)

Sistemul din Lab 3 rulează pe **AWS**, pe trei instanțe EC2 și un Redis gestionat (ElastiCache).
Nu s-a scris funcționalitate nouă: aceleași imagini Docker, configurate prin variabile de mediu.

### Arhitectura

```
                      Internet
                         │  doar :8080
                         ▼
 ┌─────────────────────────────────────┐       ┌───────────────────────┐
 │ pad-edge                            │──────►│ ElastiCache (Redis)   │
 │   proxy :8080                       │ :6379 │ evidența clienților   │
 └──────────────────┬──────────────────┘       └───────────────────────┘
                    │ :5001-5003 (rețea privată)
                    ▼
 ┌─────────────────────────────────────┐
 │ pad-app                             │
 │   warehouse-1/2/3  :5001-5003       │
 │   broker1 :4242, broker2 :4243      │
 └──────────────────┬──────────────────┘
                    │ :9042 (rețea privată)
                    ▼
 ┌─────────────────────────────────────┐
 │ pad-data                            │
 │   cassandra :9042, volum persistent │
 └─────────────────────────────────────┘

 GitHub Actions ──push imagini──► ghcr.io ◄──docker pull── pad-app, pad-edge
       └──────────SSH (prin pad-edge)──────────► deploy
```

| Instanță | Profil compose | Servicii |
|---|---|---|
| `pad-edge` | `edge` | `proxy` — singurul port public |
| `pad-app` | `app` | `warehouse-1/2/3`, `broker1`, `broker2` |
| `pad-data` | `data` | `cassandra` |
| ElastiCache | — | Redis pentru `/proxy/clients` ([ADR-006](docs/decisions/adr-006-elasticache.md)) |

Toate serviciile sunt în [`docker-compose.cloud.yml`](docker-compose.cloud.yml), fiecare cu profilul
instanței pe care rulează. Imaginile nu se construiesc pe instanțe: vin gata făcute din
`ghcr.io/mitateg/pad-*`, publicate de pipeline.

### Porturi (security groups)

| Instanță | Port | Acces permis de la |
|---|---|---|
| `pad-edge` | `8080` | oricine (clienții) |
| `pad-edge` | `22` | oricine, doar cu cheie (runner-ele GitHub nu au IP-uri fixe) |
| `pad-app` | `22`, `5001-5003` | doar `pad-edge` |
| `pad-app` | `4242-4243` | doar de unde rulează sender-ii și receiver-ii |
| `pad-data` | `9042` | doar `pad-app` |

### Configurare

Adresele diferă de la o rulare la alta, deci nu stau în repo. Pe fiecare instanță există
`~/pad/.env`, **același** pe toate, pornit din [`.env.example`](.env.example):

| Variabilă | Exemplu | Folosită de |
|---|---|---|
| `PAD_REGISTRY` | `ghcr.io/mitateg` | toate imaginile |
| `PAD_TAG` | `latest` | toate imaginile; deploy-ul automat îl înlocuiește cu `sha-<commit>` |
| `PAD_CASSANDRA_HOST` | IP-ul privat al `pad-data` | warehouse |
| `PAD_WAREHOUSE_NODES` | `http://<IP privat pad-app>:5001,...:5002,...:5003` | proxy |
| `PAD_REDIS` | endpoint-ul ElastiCache, `host:6379` (cu `,ssl=true` dacă e criptat) | proxy |

### Pornire manuală

```bash
# pe fiecare instanță, în ~/pad, cu profilul ei
docker compose -f docker-compose.cloud.yml --profile data up -d   # pad-data, primul
docker compose -f docker-compose.cloud.yml --profile app  up -d   # pad-app
docker compose -f docker-compose.cloud.yml --profile edge up -d   # pad-edge, ultimul
```

### Deploy automat (CI/CD)

| Când | Ce rulează |
|---|---|
| PR către `dev` sau `main` | build în `Release` și toate testele ([`ci.yml`](.github/workflows/ci.yml)); pe `main` și build-ul celor 5 imagini |
| merge în `main` | teste → build + push imagini în `ghcr.io` (tag `latest` și `sha-<commit>`) → deploy pe `pad-app` și `pad-edge` → verificare din internet ([`images.yml`](.github/workflows/images.yml), [`deploy.yml`](.github/workflows/deploy.yml)) |
| manual | *Actions → Deploy → Run workflow* cu un tag; așa se face și rollback-ul |

Un pas care pică le oprește pe cele de după, deci în cloud nu ajunge cod netestat. Pe `main` nu se
poate face merge fără CI verde și un review. `pad-data` nu e atins de deploy: acolo rulează doar
imaginea publică a Cassandrei. Configurarea completă (secrete, chei, ruleset): [`docs/lab4/cicd.md`](docs/lab4/cicd.md).

### Verificare

```bash
curl -s http://<IP-public-pad-edge>:8080/health
curl -i -H "Accept: application/json" "http://<IP-public-pad-edge>:8080/employee/?id=1"   # de 2 ori: MISS, apoi HIT
curl -s http://<IP-public-pad-edge>:8080/proxy/stats      # distribuția pe cele 3 noduri
curl -s http://<IP-public-pad-edge>:8080/proxy/clients    # clienții, din ElastiCache
dotnet run --project tools/loadtest -- --url http://<IP-public-pad-edge>:8080 --clients 20 --requests 10
```

### Limitări în cloud

- **Bridge-ul nu rulează încă în cloud.** Funcționează local (vezi [Bridge](#bridge-sender--broker--warehouse)),
  dar nu are serviciu în `docker-compose.cloud.yml`.
- **Cassandra are un singur nod** (`replication_factor: 1`): dacă `pad-data` cade, warehouse-urile
  nu mai pot citi sau scrie date până revine, iar `/health` al lor răspunde `503`. E o alegere de
  cost, nu de arhitectură.
- **Brokerele nu își împart starea**, la fel ca local: un mesaj ajunge doar la receiverii
  conectați la broker-ul care l-a primit.

## Teste

Rulezi tot cu o singură comandă:

```bash
dotnet test
```

Aceleași teste rulează automat, în `Release`, pe fiecare PR (vezi [Deploy automat](#deploy-automat-cicd)); un test picat blochează merge-ul în `main`.

Sunt patru proiecte de test:

| Proiect | Ce acoperă |
|---------|------------|
| `tests/unit/Pad.Common.Tests` | serializarea protobuf și validarea mesajelor |
| `tests/unit/Pad.Warehouse.Tests` | regulile serviciului warehouse (id invalid, paginare, `PUT` idempotent, `POST` parțial) |
| `tests/contract/Pad.Contract.Tests` | exemplele din contract rămân valide |
| `tests/integration/Pad.Integration.Tests` | sistemul întreg: un broker gRPC adevărat și un warehouse HTTP adevărat |

**Testele de integrare** pornesc un broker real pe un port liber, îi conectează sender-ul adevărat (`Pad.Sender.BrokerClient`) și un receiver de test, apoi verifică:

| Test | Ce demonstrează |
|------|-----------------|
| `FluxComplet_MesajulAjungeLaReceiverSiEsteConfirmat` | drumul complet sender → broker → receiver, cu `ACK` și `correlationId` păstrat |
| `ReceiverDeconectatInainteDeAck_MesajulEsteRelivrat` | un receiver care cade înainte de `ACK` primește mesajul din nou la reconectare |
| `BrokerRepornit_MesajeleSuntRecuperateDinWal` | mesajele nelivrate supraviețuiesc opririi broker-ului și sunt livrate după repornire |
| `AcelasiMessageIdTrimisDeDouaOri_NuProduceDublura` | retrimiterea aceluiași `messageId` primește `ACK`, dar receiver-ul îl vede o singură dată |

Fiecare test își are propriul port și propriul fișier WAL, într-un folder temporar șters la final, deci testele nu se influențează între ele.

**Testele warehouse-ului** (`WarehouseFlowTests`) pornesc un warehouse real pe un port liber și îi trimit cereri HTTP:

| Test | Ce demonstrează |
|------|-----------------|
| `Put_PrimaOaraDa201_ApoiAceeasiCerere200_FaraDublura` | `PUT` idempotent: `201`, apoi `200`, un singur angajat |
| `Put_ScriereMaiVeche_NuSuprascrieCeaMaiNoua` | o schimbare ajunsă în altă ordine nu strică datele mai noi |
| `Accept_Json_...`, `Accept_Xml_...`, `Accept_Nesuportat_Da406` | formatul îl alege clientul; un `Accept` necunoscut primește `406` |
| `CereriInvalide_Dau400`, `Get_Inexistent_Da404`, `Put_ContentTypeNesuportat_Da415` | codurile de eroare din contract |
| `List_FaraParametri_Da10_SiLimitPesteMaxim_EsteRedusLa100` | regulile de paginare |
| `Post_DoarNumele_PastreazaPozitiaSiDepartamentul` | `POST` modifică doar câmpurile trimise |
| `Put_50DeCereriInParalel_ToateSuntSalvate` | concurență: 50 de `PUT`-uri simultane, toate salvate |
| `Since_AntetIfModifiedSince_...`, `Since_ExempluDinEnunt_...`, `Since_AntetInvalid_Da400` | pull-request cu antetul `If-Modified-Since` (inclusiv exemplul din enunț și antetul invalid) |

Testele rulează pe repository-ul din memorie. Varianta Cassandra se verifică manual (Docker Compose, vezi mai sus): datele supraviețuiesc unui `docker compose restart warehouse-2`, iar nodurile `warehouse-1` și `warehouse-2` văd aceleași date.

## Decizii de arhitectură

Motivele din spatele alegerilor tehnice sunt în [`docs/decisions/`](docs/decisions/):

| ADR | Decizie | Status |
|-----|---------|--------|
| [001](docs/decisions/adr-001-tcp-si-framing.md) | Socket TCP brut, mesaje JSON pe linii | înlocuit de 002 |
| [002](docs/decisions/adr-002-grpc-si-protobuf.md) | gRPC peste HTTP/2, contract protobuf | acceptat |
| [003](docs/decisions/adr-003-load-balancing.md) | Failover pe client, cu listă ordonată de brokere | acceptat |
| [004](docs/decisions/adr-004-proxy-si-caching.md) | Proxy scris de mână, cu cache pe răspunsurile `GET` | acceptat |
| [006](docs/decisions/adr-006-elasticache.md) | Redis gestionat (ElastiCache) în loc de container Redis | acceptat |

ADR-001 descrie Partea 1 și se păstrează ca înregistrare istorică: arată de ce s-a ales atunci socketul brut. Nu se rescrie când codul se schimbă.

Comportamentul broker-ului (persistență, retry, dead-letter) se verifică manual cu scenariile din secțiunea [Scenarii de eșec](#scenarii-de-eșec-demonstrații).