# ADR-006: Redis gestionat (ElastiCache) in loc de container Redis

Status: acceptat
Data: 2026-12-04

## Context

In Lab 3, proxy-ul folosea un container Redis din compose (`redis:6379`), accesibil doar prin
reteaua compose. In Lab 4 serviciile ruleaza pe trei instante EC2 (pad-edge, pad-app, pad-data),
iar containerul Redis ar trebui pornit, actualizat si pastrat de noi pe una dintre ele.
Proxy-ul citeste adresa din `PAD_REDIS` si trateaza Redis ca optional: daca nu raspunde, porneste
oricum, iar `/proxy/clients` intoarce `Redis unavailable`.

## Decizie

Inlocuim containerul Redis cu Amazon ElastiCache for Redis: cluster mode dezactivat, un singur
nod, cel mai mic tip disponibil. Accesul pe portul 6379 este permis doar din `sg-app` si
`sg-edge`. Schimbarea in aplicatie este doar valoarea `PAD_REDIS=<endpoint>:6379`; daca se
activeaza criptarea in tranzit, se adauga `,ssl=true`.

Cluster mode ramane dezactivat deliberat: `/proxy/clients` listeaza cheile `client:*` de pe
primul endpoint (`GetServer(GetEndPoints().First())`), ceea ce nu se comporta corect pe un
cluster cu shard-uri. Nu avem nevoie de sharding, iar astfel pastram un singur endpoint stabil.

## Alternative luate in considerare

- Container Redis pe una dintre instante: fara cost suplimentar, dar il administram noi
  (backup, actualizari, disponibilitate), iar datele se pierd daca instanta este inlocuita.
- ElastiCache cu cluster mode activat: nepotrivit pentru listarea cheilor (vezi mai sus) si
  inutil la volumul nostru.

## Consecinte

Castigat:
- nu mai administram noi procesul Redis (instalare, restart, actualizari);
- adresa ramane aceeasi dupa un restart de instanta;
- schimbarea in aplicatie este o variabila de mediu, fara cod nou;
- accesul este limitat prin security group la instantele aplicatiei.

Pierdut:
- Redis nu mai este accesibil de pe laptop: ElastiCache este vizibil doar din VPC, deci se
  testeaza de pe o instanta, prin SSH;
- un cost mic in plus fata de un container;
- dezvoltarea locala depinde in continuare de un Redis local (`docker-compose.yml`, serviciul
  `redis`), deci avem doua configuratii de mentinut.

Riscuri ramase:
- cache-ul este optional pentru proxy: daca ElastiCache cade, proxy-ul continua sa serveasca,
  dar fara caching, iar `/health` arata `redis` ca neconectat.