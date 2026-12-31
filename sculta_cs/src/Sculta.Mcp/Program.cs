using System;
using Sculta.Mcp;

McpCliOptions options;
try
{
    options = McpCliOptions.Parse(args);
}
catch (ArgumentException ex)
{
    Console.Error.WriteLine($"error: {ex.Message}");
    return 2;
}

if (options.ShowHelp)
{
    Console.WriteLine(McpCliOptions.Usage);
    return 0;
}

if (options.ShowVersion)
{
    Console.WriteLine($"{McpCliOptions.ServerName} {McpCliOptions.ServerVersion}");
    return 0;
}

var server = new McpServerLoop(options, Console.Error);
return server.Run(Console.In, Console.Out);
