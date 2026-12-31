using System;
using Sculta.Server;

ServerOptions options;
try
{
    options = ServerOptions.Parse(args);
}
catch (ArgumentException ex)
{
    Console.Error.WriteLine($"error: {ex.Message}");
    return 2;
}

using var app = ScultaServerApp.Build(options);
await app.RunAsync();
return 0;

