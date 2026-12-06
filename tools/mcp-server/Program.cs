using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

// Punctul de intrare. Claude Desktop porneste acest program ca proces copil si vorbeste cu el
// prin stdio: cererile vin pe stdin, raspunsurile pleaca pe stdout.
//
//   Claude Desktop --stdio--> Pad.McpServer --HTTP--> proxy :8080 --> warehouse-1/2/3 --> Cassandra
//
// Instrumentele sunt in EmployeeTools.cs, iar singurul cod care face HTTP e in Gateway.cs.

var builder = Host.CreateApplicationBuilder(args);

// Pe stdout circula protocolul MCP: orice alt text scris acolo strica conexiunea.
// De aceea TOATE logurile merg pe stderr, iar in cod nu exista Console.WriteLine.
builder.Logging.AddConsole(options => options.LogToStandardErrorThreshold = LogLevel.Trace);

builder.Services
    .AddMcpServer()                 // serverul MCP
    .WithStdioServerTransport()     // comunica prin stdin/stdout, fara port
    .WithToolsFromAssembly();       // gaseste clasele [McpServerToolType] si metodele [McpServerTool]

await builder.Build().RunAsync();
