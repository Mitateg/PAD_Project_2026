# Server MCP pentru sistemul PAD (sarcina bonus, Lab 4)

Un asistent AI (Claude Desktop) poate folosi sistemul nostru de angajați: caută, listează,
adaugă și modifică angajați și verifică starea sistemului, cu date reale. Serverul e un program
de consolă **nou**, în C#, separat de restul, și vorbește **doar cu proxy-ul**, care e gateway-ul nostru.

```
 Claude Desktop ──stdio──► Pad.McpServer ──HTTP──► proxy :8080 ──► warehouse-1/2/3 ──► Cassandra
     (gazda)              (acest folder)          (gateway)        (API)                (baza de date)
```

- **stdio:** Claude Desktop pornește programul ca proces copil și îi vorbește prin intrarea și
  ieșirea standard. Serverul nu deschide niciun port.
- **HTTP:** fiecare apel de instrument devine o cerere HTTP la proxy, ca la `curl` sau `src/client`.
  Serverul nu știe adresele warehouse-urilor și nici de Cassandra: proxy-ul face rutarea,
  load balancing-ul și cache-ul, exact ca pentru orice alt client.

SDK: [`ModelContextProtocol`](https://www.nuget.org/packages/ModelContextProtocol) 2.4.1, SDK-ul
oficial C#, pe `net8.0`, ca restul proiectului.

## Fișierele

| Fișier | Ce conține |
|---|---|
| `Program.cs` | Pornirea: serverul MCP, transportul stdio, logurile pe stderr |
| `Gateway.cs` | **Singurul** cod care face HTTP: adresa proxy-ului, antetele, tratarea răspunsurilor |
| `EmployeeTools.cs` | Cele 6 instrumente pe care le vede modelul |

## Instrumentele

Câte unul pentru fiecare lucru pe care îl cere un utilizator, nu câte unul pentru fiecare rută.

| Instrument | Cererea către proxy | Ce face |
|---|---|---|
| `get_employee(employeeId)` | `GET /employee/?id=` | Un angajat după id; `found: false` dacă nu există |
| `list_employees(offset, limit)` | `GET /employees/?offset=&limit=` | O pagină (1–100, implicit 10) |
| `recent_changes(minutes)` | `GET /update/employees/?since=` | Ce s-a adăugat sau schimbat în ultimele N minute |
| `save_employee(employeeId, name, position, department)` | `PUT /employee/` | **Modifică date:** adaugă sau înlocuiește complet |
| `update_employee(employeeId, name?, position?, department?)` | `POST /employee/?id=` | **Modifică date:** schimbă doar câmpurile date |
| `system_status()` | `GET /health` + `GET /proxy/stats` | Proxy, Redis, distribuția pe noduri, cache, noduri picate |

Nu există instrument de ștergere: API-ul nu are una, iar enunțul spune să nu se ofere fără nevoie.

## Build

Din rădăcina repo-ului:

```powershell
dotnet build tools/mcp-server -c Release
```

Rezultatul: `tools\mcp-server\bin\Release\net8.0\Pad.McpServer.dll`.

## Înregistrarea în Claude Desktop

Pentru C# nu există comanda `mcp install` (aceea e doar în SDK-ul Python), deci se adaugă o intrare
în `%APPDATA%\Claude\claude_desktop_config.json`. În Claude Desktop: *Settings → Developer → Edit Config*
deschide fișierul. Dacă e gol, pune tot blocul; dacă are deja `mcpServers`, adaugă doar intrarea `"PAD Angajati"`.

```json
{
  "mcpServers": {
    "PAD Angajati": {
      "command": "dotnet",
      "args": ["C:\\Users\\User\\source\\repos\\Mitateg\\PAD_Project_2026\\tools\\mcp-server\\bin\\Release\\net8.0\\Pad.McpServer.dll"],
      "env": { "GATEWAY_URL": "http://<IP-public-pad-edge>:8080" }
    }
  }
}
```

- Calea e **absolută**, cu `\\` (în JSON un `\` simplu e caracter special). Pune calea ta reală.
- `GATEWAY_URL` se dă aici, pentru că Claude Desktop pornește serverul fără variabilele din
  terminalul tău. Pentru sistemul pornit local: `http://localhost:8080`.
- **Se pornește `.dll`-ul compilat, nu `dotnet run`.** `dotnet run` scrie mesajele de build pe stdout,
  exact pe canalul protocolului, iar conexiunea se strică.

Apoi **închide complet** Claude Desktop (și din system tray, nu doar fereastra) și deschide-l din nou.
Serverul apare ca **„PAD Angajati”** în meniul de instrumente.

**Întâi testează adresa cu curl:** `curl.exe -s http://<adresa>:8080/health`. Dacă asta nu merge,
nici serverul nu va merge.

## Întrebări de încercat

- „Cum stă sistemul? Ce noduri au primit cereri?” → `system_status`
- „Cine este angajatul 1?” → `get_employee`
- „Arată-mi primii 5 angajați.” → `list_employees`
- „Adaugă-l pe Ion Popescu, id 42, tester în QA.” → `save_employee` (Claude cere permisiunea)
- „Mută-l pe 42 în departamentul R&D.” → `update_employee`
- „Ce s-a schimbat în ultima oră?” → `recent_changes`

După câteva apeluri, `curl http://<adresa>:8080/proxy/clients` arată clientul **`mcp-server`**
în Redis: pentru sistem, asistentul AI e un client ca oricare altul.

## Cum funcționează codul (pentru susținere)

**`Program.cs`.** Trei lucruri:
- `AddMcpServer()` creează serverul;
- `WithStdioServerTransport()` îl leagă de stdin/stdout;
- `WithToolsFromAssembly()` caută clasele marcate `[McpServerToolType]` și înregistrează fiecare
  metodă `[McpServerTool]` ca instrument.

Linia `LogToStandardErrorThreshold = LogLevel.Trace` trimite **toate** logurile pe stderr: pe stdout
circulă protocolul, iar orice alt text scris acolo strică conexiunea. De aceea în tot proiectul nu
există niciun `Console.WriteLine`.

**`Gateway.cs`.**
- **`Url`:** adresa proxy-ului, din variabila `GATEWAY_URL`, cu `localhost:8080` implicit. Local
  sau în cloud se schimbă doar ea, codul nu.
- **Un singur `HttpClient` static,** pentru tot procesul, ca să se refolosească conexiunile. Antetele
  lui:
  - `Accept: application/json`, pentru că warehouse-ul poate răspunde și XML;
  - `X-Client-Id: mcp-server`, după care proxy-ul ne numără în Redis;
  - `From`, ca în schema din enunțul Lab 3.
- **`SendAsync`** e singura metodă care trimite cereri. Tratează răspunsul așa:
  - **404** → `null`, iar instrumentul îl transformă în `found: false`. „Nu există” e un răspuns
    normal, nu o eroare.
  - **alt cod ≥ 400** → `McpException` cu corpul răspunsului. Warehouse-ul explică 400-urile
    (ex. `id must be a positive integer`), iar modelul își poate corecta argumentele.
  - **proxy-ul nu răspunde** → `McpException` cu adresa.

  De ce `McpException`: SDK-ul trimite modelului **doar** mesajul unei `McpException`. La orice alt
  tip de excepție, modelul primește doar „An error occurred invoking …” și nu poate corecta nimic.

**`EmployeeTools.cs`.** Modelul nu vede codul, doar trei lucruri, și pe ele le scriem pentru model:
- **`Name`** din `[McpServerTool(Name = "get_employee")]`: numele instrumentului, verb + substantiv;
- **`[Description]`** pe metodă: ce face, când să-l folosească. Instrumentele care schimbă date încep
  cu **MODIFICA DATE** și spun „doar când utilizatorul cere clar”;
- **tipurile și `[Description]` pe parametri:** `int employeeId` → modelul trimite un număr; un
  parametru cu valoare implicită (`int limit = 10`) devine opțional.

`CancellationToken` nu e un argument pentru model: SDK-ul îl completează singur, ca să se oprească
cererea HTTP dacă gazda anulează apelul. Instrumentele întorc JSON-ul de la proxy ca text.

- **`UpdateEmployee`** trimite doar câmpurile date: `null` înseamnă „nu schimba”. Fără niciun câmp,
  refuză înainte de a trimite ceva.
- **`RecentChanges`** calculează `acum − minutes` în UTC și îl trimite ca `?since=`. Warehouse-ul
  acceptă și antetul `If-Modified-Since`, dar parametrul întoarce mereu `200` cu o listă, nu `304` fără corp.
- **`HttpClient`-ul nu e primit ca parametru**, deși SDK-ul poate injecta servicii în parametri. Un
  serviciu neînregistrat ar fi tratat ca argument cerut de la model, iar varianta statică e mai ușor de explicat.

## Modificări pe loc (exersați înainte)

**Un instrument nou**, de exemplu angajații dintr-un departament. API-ul nu filtrează după
departament, deci luăm o pagină și filtrăm în server. În `EmployeeTools.cs`, plus
`using System.Text.Json;` sus:

```csharp
[McpServerTool(Name = "employees_in_department")]
[Description("Intoarce angajatii dintr-un departament (cauta in primii 100 de angajati).")]
public static async Task<string> EmployeesInDepartment(
    [Description("Numele departamentului, de exemplu IT")] string department,
    CancellationToken cancellationToken)
{
    string page = await Gateway.SendAsync(HttpMethod.Get, "employees/?offset=0&limit=100",
        cancellationToken: cancellationToken) ?? "[]";
    var matches = JsonDocument.Parse(page).RootElement.EnumerateArray()
        .Where(e => string.Equals(e.GetProperty("department").GetString(), department,
                                  StringComparison.OrdinalIgnoreCase));
    return JsonSerializer.Serialize(matches);
}
```

**Un parametru nou:** de exemplu, valoarea implicită a lui `minutes` din `RecentChanges` din 60 în
1440 (o zi), sau un parametru opțional `department` pe `ListEmployees`, cu filtrul de mai sus.

După orice modificare: `dotnet build tools/mcp-server -c Release`, apoi **închide complet și
redeschide Claude Desktop**. Config-ul nu se schimbă.

## Probleme frecvente

| Ce vezi | Cauza | Ce faci |
|---|---|---|
| Serverul nu apare în Claude Desktop | Aplicația n-a fost închisă complet, sau JSON-ul config-ului e greșit | Ieși și din system tray; verifică `\\` și virgulele |
| „Server disconnected” imediat | Calea către `.dll` e greșită sau proiectul nu e compilat | `dotnet build ... -c Release`, apoi verifică calea |
| „Proxy-ul … nu poate fi contactat” | Adresă greșită, sistemul oprit, portul 8080 închis | `curl.exe -s <adresa>/health`; verifică `GATEWAY_URL` în config |
| `502`/`503` | Proxy-ul nu ajunge la warehouse-uri sau Cassandra e oprită | `system_status`, apoi `sickNodes` |

Logurile serverului (tot ce scrie pe stderr) sunt în `%APPDATA%\Claude\logs\`, în fișierul care
are în nume „PAD Angajati”.

CORS nu contează aici: doar browserele îl aplică, iar serverul nu e un browser.
