using System;
using System.Collections.Generic;
using Sculta.Application.Policies;

namespace Sculta.Mcp;

internal sealed record McpCliOptions(
    bool ShowHelp,
    bool ShowVersion,
    string? LogPath,
    bool AllowFsImport,
    string? FsImportRoot,
    IReadOnlyList<string> Roots)
{
    public const string ServerName = "sculta-mcp";
    public const string ServerVersion = "0.6.0";
    public const string ProtocolVersion = "2024-11-05";

    public static string Usage =>
        $"""
        {ServerName} {ServerVersion} — stdio JSON-RPC 2.0 MCP server (4 tools, <800 tokens)

        USAGE:
          sculta-mcp [--log FILE] [--no-fs] [--allow-import-dir DIR] [--root DIR ...]

        OPTIONS:
          --log FILE              Append per-call JSONL session journal (env: SCULTA_MCP_LOG)
          --no-fs                 Disable filesystem mesh imports via load(...)
          --allow-import-dir DIR  Restrict load(...) filesystem imports to DIR (alias: --fs-root)
          --root DIR              Restrict read/write paths to DIR (repeatable; env: SCULTA_MCP_ROOT)
          --version, -V           Print server version and exit
          --help, -h              Print this help message and exit
        """;

    public static McpCliOptions Parse(string[] args, Func<string, string?>? getEnv = null)
    {
        Func<string, string?> env = getEnv ?? Environment.GetEnvironmentVariable;
        string? logPath = env("SCULTA_MCP_LOG");
        if (string.IsNullOrWhiteSpace(logPath))
        {
            logPath = null;
        }

        string? envRoot = env(FsRootsPolicy.RootEnv);
        bool allowFs = true;
        string? fsRoot = null;
        var rootArgs = new List<string>();

        int i = 0;
        while (i < args.Length)
        {
            string arg = args[i];
            switch (arg)
            {
                case "-h" or "--help":
                    return new McpCliOptions(ShowHelp: true, ShowVersion: false, logPath, allowFs, fsRoot, Array.Empty<string>());

                case "-V" or "--version":
                    return new McpCliOptions(ShowHelp: false, ShowVersion: true, logPath, allowFs, fsRoot, Array.Empty<string>());

                case "--log":
                    if (i + 1 >= args.Length || string.IsNullOrWhiteSpace(args[i + 1]))
                    {
                        throw new ArgumentException("--log requires a file path.");
                    }

                    logPath = args[i + 1];
                    i += 2;
                    break;

                case "--no-fs":
                    allowFs = false;
                    i++;
                    break;

                case "--allow-import-dir" or "--fs-root":
                    if (i + 1 >= args.Length || string.IsNullOrWhiteSpace(args[i + 1]))
                    {
                        throw new ArgumentException($"{arg} requires a directory path.");
                    }

                    fsRoot = args[i + 1];
                    i += 2;
                    break;

                case "--root":
                    if (i + 1 >= args.Length)
                    {
                        throw new ArgumentException("--root needs a folder");
                    }

                    rootArgs.Add("--root");
                    rootArgs.Add(args[i + 1]);
                    i += 2;
                    break;

                default:
                    if (arg.StartsWith("--root=", StringComparison.Ordinal))
                    {
                        rootArgs.Add(arg);
                        i++;
                        break;
                    }

                    throw new ArgumentException($"unknown flag '{arg}'. Run `sculta-mcp --help`.");
            }
        }

        IReadOnlyList<string> roots = FsRootsPolicy.ParseRootsFrom(rootArgs, envRoot);
        return new McpCliOptions(ShowHelp: false, ShowVersion: false, logPath, allowFs, fsRoot, roots);
    }
}
