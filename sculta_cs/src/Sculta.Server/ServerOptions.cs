using System;
using System.Globalization;

namespace Sculta.Server;

internal sealed record ServerOptions(
    string BindAddress,
    int Workers,
    int MaxBodyBytes = ServerOptions.DefaultMaxBodyBytes,
    int QueueMultiplier = 8)
{
    public const string ServerVersion = "0.6.0";
    public const int DefaultMaxBodyBytes = 16 * 1024 * 1024; // 16 MiB
    public const int MaxHeaderBytes = 16 * 1024;             // 16 KiB
    public const int MaxHeaderCount = 64;

    public int MaxQueuedJobs => checked(Workers * QueueMultiplier);

    public string Url => BindAddress.Contains("://", StringComparison.Ordinal)
        ? BindAddress
        : $"http://{BindAddress}";

    public static ServerOptions Parse(string[] args, Func<string, string?>? getEnv = null)
    {
        Func<string, string?> env = getEnv ?? Environment.GetEnvironmentVariable;
        string bind = env("SCULTA_BIND") is { Length: > 0 } envBind
            ? envBind.Trim()
            : "127.0.0.1:8080";

        int workers = Math.Clamp(Environment.ProcessorCount, 1, 8);
        if (env("SCULTA_WORKERS") is { Length: > 0 } envWorkers &&
            int.TryParse(envWorkers.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedEnvW))
        {
            workers = Math.Clamp(parsedEnvW, 1, 64);
        }

        int i = 0;
        while (i < args.Length)
        {
            string arg = args[i];
            switch (arg)
            {
                case "--bind" or "-b":
                    if (i + 1 >= args.Length || string.IsNullOrWhiteSpace(args[i + 1]))
                    {
                        throw new ArgumentException($"{arg} requires a host:port value.");
                    }

                    bind = args[i + 1].Trim();
                    i += 2;
                    break;

                case "--workers" or "-w":
                    if (i + 1 >= args.Length ||
                        !int.TryParse(args[i + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int w))
                    {
                        throw new ArgumentException($"{arg} requires an integer worker count (1..64).");
                    }

                    workers = Math.Clamp(w, 1, 64);
                    i += 2;
                    break;

                default:
                    throw new ArgumentException($"Unknown argument '{arg}'. Expected --bind or --workers.");
            }
        }

        return new ServerOptions(bind, workers);
    }
}

