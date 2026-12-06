# Decizii de arhitectura (ADR)

Fiecare fisier de aici inregistreaza **o decizie**: ce am ales, ce am respins si de ce.

Un ADR nu se rescrie cand codul se schimba. Daca o decizie nu mai este valabila, i se trece
statusul pe *inlocuit* si se adauga unul nou. Asa ramane vizibil **de ce** am ajuns aici,
nu doar unde am ajuns.

| ADR | Decizie | Status |
|-----|---------|--------|
| [001](adr-001-tcp-si-framing.md) | Socket TCP brut, mesaje JSON delimitate prin newline | inlocuit de 002 |
| [002](adr-002-grpc-si-protobuf.md) | gRPC peste HTTP/2, contract protobuf | acceptat |
| [003](adr-003-load-balancing.md) | Failover pe client, cu lista ordonata de brokere | acceptat |
| [004](adr-004-proxy-si-caching.md) | Proxy scris de mana, cu cache pe raspunsurile `GET` | acceptat |
| [005](adr-005-aws-ec2-containere.md) | AWS cu trei instante EC2 si containere, nu un serviciu gestionat | acceptat |
| [006](adr-006-elasticache.md) | Redis gestionat (ElastiCache) in loc de container Redis | acceptat |

ADR-001 descrie Partea 1 a laboratorului, 002 si 003 descriu Partea 2, 004 descrie Lab 3, iar 005 si 006 desfasurarea in Cloud din Lab 4.
