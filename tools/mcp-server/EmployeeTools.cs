using System.ComponentModel;
using System.Globalization;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace Pad.McpServer;

/// <summary>
/// Instrumentele pe care le vede asistentul AI. Cate unul pentru fiecare lucru pe care il cere
/// un utilizator, nu cate unul pentru fiecare ruta.
///
/// Modelul NU vede codul. Vede doar trei lucruri, si pe ele le scriem pentru el:
///   - Name: numele instrumentului (verb + substantiv);
///   - Description: ce face, cand sa-l foloseasca, de unde vin argumentele;
///   - tipurile si descrierile parametrilor: int => trimite un numar; cu valoare implicita => optional.
/// Fiecare instrument intoarce JSON-ul primit de la proxy, ca text.
/// </summary>
[McpServerToolType]
public static class EmployeeTools
{
    [McpServerTool(Name = "get_employee")]
    [Description("Intoarce toate detaliile unui angajat dupa id. Daca angajatul nu exista, intoarce found=false.")]
    public static async Task<string> GetEmployee(
        [Description("Id-ul angajatului, numar intreg pozitiv")] int employeeId,
        CancellationToken cancellationToken)
    {
        string? employee = await Gateway.SendAsync(HttpMethod.Get, $"employee/?id={employeeId}",
            cancellationToken: cancellationToken);
        return employee ?? NotFound(employeeId);
    }

    [McpServerTool(Name = "list_employees")]
    [Description("Intoarce o pagina din lista de angajati. Pentru pagina urmatoare, creste offset cu limit. " +
                 "Ordinea nu este sortata dupa id.")]
    public static async Task<string> ListEmployees(
        [Description("Cati angajati se sar de la inceput (implicit 0)")] int offset = 0,
        [Description("Cati angajati pe pagina, intre 1 si 100 (implicit 10)")] int limit = 10,
        CancellationToken cancellationToken = default)
    {
        return await Gateway.SendAsync(HttpMethod.Get, $"employees/?offset={offset}&limit={limit}",
            cancellationToken: cancellationToken) ?? "[]";
    }

    [McpServerTool(Name = "recent_changes")]
    [Description("Intoarce angajatii adaugati sau modificati in ultimele N minute (cel mult 7 zile in urma). " +
                 "Pentru intrebari precum 'ce s-a schimbat azi?'.")]
    public static async Task<string> RecentChanges(
        [Description("Cate minute in urma (implicit 60)")] int minutes = 60,
        CancellationToken cancellationToken = default)
    {
        // Momentul "acum - minutes", in UTC, trimis ca ?since=. Warehouse-ul accepta si antetul
        // If-Modified-Since, dar parametrul intoarce mereu 200 cu o lista, nu 304 fara corp.
        string since = DateTime.UtcNow.AddMinutes(-minutes)
            .ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        return await Gateway.SendAsync(HttpMethod.Get, $"update/employees/?since={Uri.EscapeDataString(since)}",
            cancellationToken: cancellationToken) ?? "[]";
    }

    [McpServerTool(Name = "save_employee")]
    [Description("MODIFICA DATE. Adauga un angajat nou sau il inlocuieste complet pe cel cu acelasi id. " +
                 "Apeleaza doar cand utilizatorul cere clar sa adauge sau sa inlocuiasca un angajat. " +
                 "Pentru a schimba doar unele campuri ale unui angajat existent, foloseste update_employee.")]
    public static async Task<string> SaveEmployee(
        [Description("Id-ul angajatului, numar intreg pozitiv")] int employeeId,
        [Description("Numele complet (obligatoriu)")] string name,
        [Description("Functia, de exemplu Tester")] string position = "",
        [Description("Departamentul, de exemplu QA")] string department = "",
        CancellationToken cancellationToken = default)
    {
        var body = new { id = employeeId, name, position, department };
        return await Gateway.SendAsync(HttpMethod.Put, "employee/", body, cancellationToken)
            ?? NotFound(employeeId);
    }

    [McpServerTool(Name = "update_employee")]
    [Description("MODIFICA DATE. Schimba doar campurile date ale unui angajat existent; celelalte raman. " +
                 "Apeleaza doar cand utilizatorul cere clar o modificare. Daca angajatul nu exista, intoarce found=false.")]
    public static async Task<string> UpdateEmployee(
        [Description("Id-ul angajatului de modificat")] int employeeId,
        [Description("Numele nou (lipsa = nu se schimba)")] string? name = null,
        [Description("Functia noua (lipsa = nu se schimba)")] string? position = null,
        [Description("Departamentul nou (lipsa = nu se schimba)")] string? department = null,
        CancellationToken cancellationToken = default)
    {
        // Trimitem doar campurile date: null inseamna "nu schimba".
        var body = new Dictionary<string, string>();
        if (name is not null) body["name"] = name;
        if (position is not null) body["position"] = position;
        if (department is not null) body["department"] = department;

        if (body.Count == 0)
            throw new McpException("Nu s-a dat niciun camp de modificat (name, position sau department).");

        return await Gateway.SendAsync(HttpMethod.Post, $"employee/?id={employeeId}", body, cancellationToken)
            ?? NotFound(employeeId);
    }

    [McpServerTool(Name = "system_status")]
    [Description("Starea sistemului: daca proxy-ul si Redis raspund, cate cereri a primit fiecare nod warehouse, " +
                 "rata de cache (HIT/MISS) si nodurile marcate ca picate (sickNodes).")]
    public static async Task<string> SystemStatus(CancellationToken cancellationToken)
    {
        string health = await Gateway.SendAsync(HttpMethod.Get, "health", cancellationToken: cancellationToken) ?? "null";
        string stats = await Gateway.SendAsync(HttpMethod.Get, "proxy/stats", cancellationToken: cancellationToken) ?? "null";
        return $"{{\"health\":{health},\"stats\":{stats}}}";
    }

    private static string NotFound(int employeeId) => $"{{\"found\":false,\"employeeId\":{employeeId}}}";
}
